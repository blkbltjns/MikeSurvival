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
/// - Supports multi-watershed VRAM residency (active watershed + all overlapping solved watersheds within
///   the <c>Real Trees &amp; Real Water</c> radius, bounded by a configurable VRAM cap) and composites ALL
///   overlapping resident watersheds seamlessly into the shared 512 m RGBA16F clipmap and publishes resident physics.
/// - Preserves strict Vulkan indirect-dispatch barrier rules: BufIndirectTile is NEVER bound
///   as SHADER_READ inside any indirectly-dispatched ComputeList.
/// </summary>
public sealed partial class GpuWatershedCompute : IDisposable, IUnified2mHydrologySource, IWaterSectionSource
{
    /// <summary>Optional diagnostics. Time each complete weather minute separately.</summary>
    public Action<UnifiedSubBasinId, int, int, TimeSpan>? MinuteTiming { get; set; }

    /// <summary>Reports completed minutes at existing GPU synchronization points.</summary>
    public Action<UnifiedSubBasinId, int, int>? RoutingBatchCompleted { get; set; }

    public const int ClipmapSizePx = 256; // 256 x 256 @ 2.0 m/texel = 512 x 512 m world-locked clipmap
    public const uint DiskCacheMagic = 0x4D534757u; // "MSGW"
    public const int DiskCacheVersion = 38;
    public const long DefaultMaxResidentVramBytes = 2_500_000_000L; // 2.5 GB GPU working set target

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

    private sealed record BasinSnapshot(ResidentSubBasin Basin, GpuDynCell[] Data, byte[] BedDelta, WetSnapshot Wet,
        LiveWindow? Window=null,PublishedImage? Image=null,Dictionary<int,DepthEdit>? Edits=null)
    {
        public long DisplayTerrainRevision { get; init; }

        public GpuDynCell Dynamic(int i)
        {
            var cell=Image==null ? Data[i] : Image.Value<GpuDynCell>(Image.Dynamic+32L*i);
            if (Edits!=null && Edits.TryGetValue(i,out var edit)) cell.SurfaceDepth=edit.Mean;
            return cell;
        }

        public int BedIndex(int i) => Image==null ? BitConverter.ToInt32(BedDelta,4*i)
            : Image.Value<int>(Image.Bed+4L*i);
        public float Bed(int i) => BitConverter.Int32BitsToSingle(BedIndex(i));
        public uint Dir(int i) => Image==null ? Wet.Dir[i] : Image.Value<uint>(Image.Dir+4L*i);
        public GpuAmrCell Cell(int cellId) => Image==null
            ? Wet.Cell(cellId)
            : Image.Value<GpuAmrCell>(Image.Cells+(long)AmrCellBytes*(cellId-1));
    }

    private sealed class TerrainStamp { public long Revision; }

    private sealed partial class ResidentSubBasin
    {
        public BasinSnapshot? Published;
        public UnifiedSubBasinDescriptor Descriptor = null!;
        public GpuStaticCell[] CpuStatics = null!;
        public TerrainStamp DisplayTerrain = new();
        public ref long DisplayTerrainRevision => ref DisplayTerrain.Revision;
        public uint[] Profiles = null!;
        public VulkanComputeDevice.GpuBuffer? BufProfiles;
        public double OriginX;
        public double OriginZ;
        public double MaxX;
        public double MaxZ;
        public int Width;
        public int Height;
        public int CellCount;
        public float DatumMeters;
        public int ActiveBank;
        public int CellCapacity, HaloCapacity, BedCapacity, BedDonorCapacity;
        public int CommittedCells, CommittedBed, CommittedBedDonors;
        public int ActiveCellsCount;
        public bool ParentClassInitialized;
        public uint BedEpoch;
        public bool Sparse;
        public L3UpstreamTree UpstreamTree = null!;
        public int L3Count => UpstreamTree?.L3Count ?? 1;
        public int TilesX;
        public int TilesY;
        public int TileCount;
        public uint InBasinTileCount;
        public byte[] InBasinTileFlagsBytes = null!;
        public int CurrBuf;
        public int PrevBuf = 1;
        public long VramBytes;
        public long LastCanonicalMinute;

        public VulkanComputeDevice.GpuBuffer? BufStatic;
        public int TerrainStride;
        public VulkanComputeDevice.GpuBuffer? BufBedDelta;
        public readonly VulkanComputeDevice.GpuBuffer?[] BufDyn = new VulkanComputeDevice.GpuBuffer?[2];
        public readonly VulkanComputeDevice.GpuBuffer?[] BufCells = new VulkanComputeDevice.GpuBuffer?[2];
        public readonly VulkanComputeDevice.GpuBuffer?[] BufDir = new VulkanComputeDevice.GpuBuffer?[2];
        public readonly VulkanComputeDevice.GpuBuffer?[] BufFluxAccum = new VulkanComputeDevice.GpuBuffer?[2];
        public VulkanComputeDevice.GpuBuffer? BufHalo, BufFineParents;
        public VulkanComputeDevice.GpuBuffer? BufParentWork, BufParentClass;
        public VulkanComputeDevice.GpuBuffer? BufBedDonor, BufBedGather, BufBedStamps, BufBedStrips;
        public VulkanComputeDevice.GpuBuffer? BufAmrCtrl, BufL3Churn, BufL3Due;
        public VulkanComputeDevice.GpuBuffer? BufReclassParents, BufReclassBlocks, BufReclassCtrl;
        public VulkanComputeDevice.GpuBuffer? BufTileFlags, BufTileList, BufIndirectTile, BufInBasinTiles;
        public VulkanComputeDevice.GpuBuffer? BufClimateAccum, BufDirectory, BufLoss, BufMouthOutflow;
        public VulkanComputeDevice.GpuBuffer? BufVertParams, BufSweParams, BufTileParams, BufClipParams;

        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsVert = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];
        public VulkanComputeDevice.GpuDescriptorSet? UsResetInd, UsBuildTiles, UsResetMouth;
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsSwe = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[] UsCredit = new VulkanComputeDevice.GpuDescriptorSet?[2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[] UsBed = new VulkanComputeDevice.GpuDescriptorSet?[2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsReclass = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsLive = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsPackClip = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];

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
    internal struct GpuStaticCell
    {
        public float Elev;
        public float Regolith;
        public uint PackedNormShade;
        public uint PackedBioFlags;
        public float D50Meters;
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
        public float WeatherXOffset,WeatherZOffset,WeatherColumns;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuAmrCell
    {
        public float GeomX, GeomY, GeomZ, GeomW; // zBed_rel_datum_m, h_m, carry_m, stress_excess
        public uint FluxX, FluxY, FluxZ, FluxW;  // bit-packed FP32: qxE, qzS, qW_mix, qN_mix
        public float PredX, PredY, PredZ, PredW; // pQxE (also tempSoilTake L0/L1), pQzS, pQW_mix, pQN_mix
        public uint MetaX, MetaY, MetaZ, MetaW;  // fx15|(fz15<<15), logicalParentIdx, packedMetaZ, bedStamp/donorSlot/haloFlag
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuParentWork
    {
        public float SoilWater, CumInfil, SoilCarryX, SoilCarryY;
        public float PrevH, PrevQ, Supply, SurfaceDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuParentClass
    {
        public uint StateA;
        public uint StateB;
        public float MaxH;
        public float MaxQ;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GpuAmrControl
    {
        public fixed uint SweDisp[20];         // @0   (5 x uvec4, 80 B)
        public fixed uint SoilDisp[20];        // @80  (5 x uvec4, 80 B)
        public fixed uint BedDonorDisp[4];     // @160 (uvec4, 16 B)
        public fixed uint BedGatherDisp[4];    // @176 (uvec4, 16 B)
        public fixed uint NextCellDisp[4];     // @192 (uvec4, 16 B)
        public fixed uint ClockCounts[5];      // @208 (20 B)
        public fixed uint ClockStart[5];       // @228 (20 B)
        public fixed uint ClockEnd[5];         // @248 (20 B)
        public fixed uint ClockCursor[5];      // @268 (20 B)
        public fixed uint HaloStart[4];        // @288 (16 B)
        public fixed uint HaloCount[4];        // @304 (16 B)
        public fixed uint HaloCursor[4];       // @320 (16 B)
        public fixed uint FineParentCounts[5]; // @336 (20 B)
        public fixed uint FineParentStart[5];  // @356 (20 B)
        public fixed uint FineParentEnd[5];    // @376 (20 B)
        public fixed uint FineParentCursor[5]; // @396 (20 B)
        public fixed uint LevelCounts[6];      // @416 (24 B)
        public uint ActiveCells;               // @440
        public uint TotalCellsNeeded;          // @444
        public uint BedDonorCount;             // @448
        public uint BedGatherCount;            // @452
        public uint ActiveParents;             // @456
        public uint ChangedParents;            // @460
        public uint UrgentChanges;             // @464
        public uint DryCollarWetted;           // @468
        public uint DeepestBits;               // @472
        public uint NewPeak;                   // @476
        public uint Ticks;                     // @480
        public uint TickOffset;                // @484
        public uint BedEpoch;                  // @488
        public uint BedRequests;               // @492
        public uint ErodibleL0Parents;         // @496
        public uint BedSlotsUsed;              // @500
        public uint MaxWaveCflBits;            // @504
        public uint DryFrontierHits;           // @508 (total = 512 bytes)
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GpuReclassControl
    {
        public fixed uint ParentDisp[4];        // @0  (16 B)
        public fixed uint BlockDisp[4];         // @16 (16 B)
        public fixed uint SuperBlockDisp[4];    // @32 (16 B)
        public fixed uint BalParentDisp[4];     // @48 (16 B)
        public fixed uint BalSuperBlockDisp[4]; // @64 (16 B)
        public uint ParentCount;                // @80
        public uint BlockCount;                 // @84
        public uint SuperBlockCount;            // @88
        public uint BlockEpoch;                 // @92
        public uint BalChanged;                 // @96
        public uint Pad0;                       // @100
        public uint Pad1;                       // @104
        public uint Pad2;                       // @108 (total = 112 bytes)
    }

    private const uint AmrFlagProtectErosion = 0x01u;
    private const uint AmrFlagBankGuard = 0x02u;
    private const uint AmrFlagDryCollar2Rings = 0x04u;
    private const uint AmrFlagUseL3Due = 0x08u;
    private const uint AmrFlagSparseBed = 0x10u;

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuSweAmrParams
    {
        public uint Width;             // @0
        public uint Height;            // @4
        public float Dx;               // @8
        public float DtSec;            // @12
        public float ManningN;         // @16
        public float KSatVertMps;      // @20
        public float PsiFM;            // @24
        public float Gravity;          // @28
        public float ThetaE;           // @32
        public float DatumMeters;      // @36
        public int OutletStepX;        // @40
        public int OutletStepZ;        // @44
        public float ReceiverElevation;// @48
        public float ControlDistance;  // @52
        public float NominalDt;        // @56
        public uint NominalTicks;      // @60
        public uint MaxLevel;          // @64
        public uint MaxClock;          // @68
        public float VarT;             // @72
        public float VarCGrad;         // @76
        public float EpsZ;             // @80
        public uint PageCols;          // @84
        public uint L3TileCount;       // @88
        public uint Flags;             // @92
        public uint CellCapacity;      // @96
        public uint HaloCapacity;      // @100
        public uint BedCapacity;       // @104
        public uint BedDonorCapacity;  // @108
        public uint CellCount;         // @112
        public uint DirLen;            // @116 (directory.Length for packedParentLogical)
        public uint Pad1;              // @120
        public uint Pad2;              // @124 (total = 128 bytes)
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
        public int West, North, East, South;
        public uint Routing;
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

    private const ulong AmrSweDispStrideBytes = 16UL;
    private const ulong AmrSoilDispBaseOffset = 80UL;
    private const ulong AmrBedDonorDispOffset = 160UL;
    private const ulong AmrBedGatherDispOffset = 176UL;
    private const ulong AmrNextCellDispOffset = 192UL;
    private const ulong ReclassParentDispOffset = 0UL;
    private const ulong ReclassBlockDispOffset = 16UL;
    private const ulong ReclassSuperBlockDispOffset = 32UL;
    private const ulong ReclassBalParentDispOffset = 48UL;
    private const ulong ReclassBalSuperBlockDispOffset = 64UL;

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

    private const string ResetMouthGlsl = @"
#version 450
layout(local_size_x = 1, local_size_y = 1, local_size_z = 1) in;
struct Outlet { uint idx; float volume; float momentum; float sediment_m3; vec2 boundary[16]; };
layout(set = 0, binding = 0, std430) buffer MouthBuf { Outlet mouth[]; };
void main() { for(int i=0; i<mouth.length();++i){ mouth[i].volume=0.0; mouth[i].momentum=0.0; mouth[i].sediment_m3=0.0; } }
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
        public bool PublishHydrology;
        public bool DoClip;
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
    private volatile ExceptionDispatchInfo? _routingFault;
    private int _disposed;

    // Exclusive to Watershed2m-GPU thread
    private VulkanComputeDevice? _vk;
    private VulkanComputeDevice.GpuComputePipeline? _plVert;
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _plGwSeasonal = new VulkanComputeDevice.GpuComputePipeline?[2];
    private VulkanComputeDevice.GpuComputePipeline? _plBuildTiles;
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _plSweTile = new VulkanComputeDevice.GpuComputePipeline?[8];
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _plReclass = new VulkanComputeDevice.GpuComputePipeline?[16];
    private VulkanComputeDevice.GpuComputePipeline? _plResetInd;
    private VulkanComputeDevice.GpuComputePipeline? _plResetMouth;
    private VulkanComputeDevice.GpuComputePipeline? _plPackClip;
    private VulkanComputeDevice.GpuBuffer? _bufClipmapHalf;
    private long _sharedStagingVramBytes;

    private readonly Dictionary<UnifiedSubBasinId, ResidentSubBasin> _residentBasins = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinId, byte> _residentIdSet = new();
    private ResidentSubBasin? _primaryBasin;
    private bool _activeOnly;
    private long _publishedMinute = -1;
    private bool _unpublishedTerrainInput;

    // Cross-thread published read-only state (atomically swapped by worker, read lock-free by main thread)
    private volatile UnifiedSubBasinDescriptor? _publishedActiveDescriptor;
    private volatile BasinSnapshot[] _snapshots = Array.Empty<BasinSnapshot>();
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
        _routingFault?.Throw();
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
            _bufClipmapHalf = _vk.CreateStorageBuffer(clipBytes);
            _bufClipClear = _vk.CreateStorageBuffer(clipBytes,s_clipmapSentinelClearBytes);
            _bufLive = _vk.CreateStorageBuffer(LiveBytes);
            _sharedStagingVramBytes = (long)(_bufClipmapHalf.LocalBytes + _bufClipClear.LocalBytes
                + _bufLive.LocalBytes + _groundClock!.LocalBytes);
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
                        _routingFault?.Throw();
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
                        _routingFault?.Throw();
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
                        _routingFault?.Throw();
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
            Monitor.Pulse(_queueLock);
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
    /// publication, and clipmap flags so no tick or synchronization flag is ever dropped.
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
                    PublishHydrology = _pendingLiveRequest.PublishHydrology || request.PublishHydrology,
                    DoClip = _pendingLiveRequest.DoClip || request.DoClip,
                    BypassCache = request.BypassCache,
                    Terrain = request.Terrain,
                };
            }

            _pendingLiveHandler = handler;
            if (request.DeltaMinutes > 0) Monitor.Pulse(_queueLock);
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
            var sw = Stopwatch.StartNew();
            AdvanceSingleBasinMinutesOnWorker(b, 1, weather, worldTimeSec, UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
            double elapsed = sw.Elapsed.TotalMilliseconds;
            GpuAmrControl ctrl = default;
            vk.BufferGetData(b.BufAmrCtrl!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref ctrl, 1)));
            unsafe
            {
                return $"coupledMinute={elapsed:F2}ms hydraulicSteps={LastHydraulicSteps} activeParents={ctrl.ActiveParents} activeCells={ctrl.ActiveCells} L0={ctrl.LevelCounts[0]} L1={ctrl.LevelCounts[1]} L2={ctrl.LevelCounts[2]} L3={ctrl.LevelCounts[3]} L4={ctrl.LevelCounts[4]} L5={ctrl.LevelCounts[5]} bedDonors={ctrl.BedDonorCount} bedGathers={ctrl.BedGatherCount}";
            }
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

    // A single layout per family allows descriptor reuse between dispatches.
    // Fix the phase at compile time so discovery does not need to reserve
    // registers for face predictors or the infiltration update.
    private static void AddRoutingPhaseSpecs(
        List<VulkanComputeDevice.ComputeShaderSpec> specs,
        string glsl,
        string file,
        int bindings,
        int count)
    {
        int firstLine = glsl.IndexOf('\n') + 1; // after #version
        for (int i = 0; i < count; ++i)
        {
            string source = glsl.Insert(firstLine, $"#define ROUTING_PHASE {i}\n");
            specs.Add(new VulkanComputeDevice.ComputeShaderSpec(source, bindings, 16u, $"{file}:{i}"));
        }
    }

    private void CompileAllShadersOnWorker(string vertGlsl, string buildGlsl, string sweGlsl, string clipGlsl)
    {
        VulkanComputeDevice vk = _vk!;
        const int surfaceBindings = 21;
        const int bedBindings = 14;
        const int reclassBindings = 24;
        const int liveBindings = 8;
        const int clipBindings = 10;
        const uint sharedBytes = 16384u;
        vk.CheckComputeLimits(16, 16, sharedBytes, 24);
        _groundClock = vk.CreateStorageBuffer(32UL, indirect: true);

        string gwSeasonalGlsl = EmbeddedShaders.Load("watershed_2m_gw_seasonal.glsl");
        int gwFirstLine = gwSeasonalGlsl.IndexOf('\n') + 1;
        string reclassGlsl = EmbeddedShaders.Load("watershed_2m_reclassify.glsl");
        string liveGlsl = EmbeddedShaders.Load("watershed_2m_live.glsl");
        string bedGlsl = EmbeddedShaders.Load("watershed_2m_bedload.glsl");

        var specs = new List<VulkanComputeDevice.ComputeShaderSpec>(40)
        {
            new(vertGlsl, 11, 4u, "watershed_2m_vertical.glsl"),
        };
        for (int p = 0; p < _plGwSeasonal.Length; p++)
            specs.Add(new(gwSeasonalGlsl.Insert(gwFirstLine, $"#define SEASONAL_PHASE {p}\n"), 11, 16u, $"watershed_2m_gw_seasonal.glsl:{p}"));
        specs.Add(new(buildGlsl, 4, 0u, "watershed_2m_build_tiles.glsl"));
        AddRoutingPhaseSpecs(specs, sweGlsl, "watershed_2m_surface_swe.glsl", surfaceBindings, _plSweTile.Length);
        AddRoutingPhaseSpecs(specs, reclassGlsl, "watershed_2m_reclassify.glsl", reclassBindings, _plReclass.Length);
        specs.Add(new(liveGlsl, liveBindings, 20u, "watershed_2m_live.glsl"));
        specs.Add(new(clipGlsl, clipBindings, 0u, "watershed_2m_pack_clipmap.glsl"));
        specs.Add(new(ResetIndirectGlsl, 1, 0u, "reset_indirect"));
        AddRoutingPhaseSpecs(specs, bedGlsl, "watershed_2m_bedload.glsl", bedBindings, _plBed.Length);
        specs.Add(new(ResetMouthGlsl, 1, 0u, "reset_mouth"));

        VulkanComputeDevice.GpuComputePipeline[] compiled = vk.CompileComputeShadersParallel(CollectionsMarshal.AsSpan(specs));
        int cursor = 0;
        _plVert = compiled[cursor++];
        for (int p = 0; p < _plGwSeasonal.Length; p++) _plGwSeasonal[p] = compiled[cursor++];
        _plBuildTiles = compiled[cursor++];
        for (int i = 0; i < _plSweTile.Length; i++) _plSweTile[i] = compiled[cursor++];
        for (int i = 0; i < _plReclass.Length; i++) _plReclass[i] = compiled[cursor++];
        _plLive = compiled[cursor++];
        _plPackClip = compiled[cursor++];
        _plResetInd = compiled[cursor++];
        for (int i = 0; i < _plBed.Length; i++) _plBed[i] = compiled[cursor++];
        _plResetMouth = compiled[cursor++];
    }

    /// <summary>
    /// Loads a watershed into VRAM and sets it as the active primary watershed.
    /// When <paramref name="clearOthers"/> is true (default), frees all previously resident watersheds first.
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
    /// Loads an additional neighboring watershed into VRAM without unloading existing resident watersheds.
    /// </summary>
    public void LoadAdditionalSubBasin(
        UnifiedBasinStaticGrid staticGrid,
        UnifiedCell2mDynamic[]? initialState = null)
    {
        if (staticGrid == null) throw new ArgumentNullException(nameof(staticGrid));
        RunOnGpuThread(() => LoadSubBasinOnWorker(staticGrid, initialState, makePrimary: false, clearOthers: false));
    }

    private readonly record struct SeasonalStart(RockiesWeatherModel Weather, int StartDay,
        int TargetDay, double TargetHour, double WorldSeconds, bool RunStage2 = true);

    /// <summary>Load a new watershed and finish its weather history before publishing residency.</summary>
    public void LoadAndSpinUpWatershed(Func<UnifiedBasinStaticGrid> assemble, RockiesWeatherModel weather,
        int startDayOfYear, int targetDayOfYear, double targetHourOfDay, double targetWorldTimeSec,
        bool runStage2 = true)
    {
        ArgumentNullException.ThrowIfNull(assemble);
        ArgumentNullException.ThrowIfNull(weather);
        var input = PrepareFreshWatershed(assemble);
        if (input.Statics.Length >= 4_000_000)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var start = new SeasonalStart(weather, startDayOfYear, targetDayOfYear, targetHourOfDay, targetWorldTimeSec, runStage2);
        RunOnGpuThread(() =>
        {
            if (_residentBasins.ContainsKey(input.Descriptor.Id) || _pages.ContainsKey(input.Descriptor.Id))
                throw new InvalidOperationException("Seasonal initialization requires a new watershed.");
            LoadPreparedOnWorker(input, makePrimary: false, clearOthers: false, start);
        });
    }

    /// <summary>
    /// Switches the active primary watershed in O(1) if it is already resident in VRAM.
    /// </summary>
    public bool TrySetPrimaryResidentSubBasin(UnifiedSubBasinId id)
    {
        return RunOnGpuThread(() =>
        {
            if (_pages.ContainsKey(id)) RestoreOnWorker(id);
            if (!_residentBasins.TryGetValue(id, out ResidentSubBasin? found))
                return false;
            if (_activeOnly && _primaryBasin != found) WithdrawPublication();
            _primaryBasin = found;
            _publishedActiveDescriptor = found.Descriptor;
            Volatile.Write(ref _primaryTotalTileCount, found.TileCount);
            return true;
        });
    }

    /// <summary>
    /// Evicts resident non-primary watersheds outside <paramref name="keepIds"/> and enforces
    /// <paramref name="maxVramBytes"/> by evicting the farthest non-primary watersheds first.
    /// </summary>
    public void TrimResidentBasins(
        HashSet<UnifiedSubBasinId> keepIds,
        double playerX,
        double playerZ,
        long maxVramBytes = DefaultMaxResidentVramBytes)
    {
        RunOnGpuThread(() => TrimResidentBasinsOnWorker(keepIds, playerX, playerZ, maxVramBytes));
    }

    // Spill complete states across the VRAM boundary. CPU memory is storage only.
    private static int LossBytes(int cells) => checked(4*((cells+1)/2));

    private readonly Dictionary<UnifiedSubBasinId,(BasinSnapshot State,byte[] Tiles,byte[] Loss)> _pages = new();
    private readonly HashSet<UnifiedSubBasinId> _editedBasins = new();

    public void IncludeRetainedDependencies(HashSet<UnifiedSubBasinId> keepIds) =>
        RunOnGpuThread(() => keepIds.UnionWith(_editedBasins));

    public bool HasRoutingState(UnifiedSubBasinId id) =>
        RunOnGpuThread(() => _residentBasins.ContainsKey(id) || _pages.ContainsKey(id));

    /// <summary>Completed minutes since the initial epoch, or -1 for an unloaded watershed.</summary>
    public long GetCanonicalMinute(UnifiedSubBasinId id) => RunOnGpuThread(() =>
        _residentBasins.TryGetValue(id, out var basin) ? basin.LastCanonicalMinute :
        _pages.TryGetValue(id, out var page) ? page.State.Basin.LastCanonicalMinute : -1L);

    /// <summary>
    /// Withdraw an outgoing live view and release device storage before restoring or
    /// initializing the next outlet. Retain the exact clock and state of each old outlet.
    /// </summary>
    public void PreparePrimarySwitch(UnifiedSubBasinId target) => RunOnGpuThread(() =>
    {
        if (!_activeOnly || _primaryBasin?.Descriptor.Id != target)
        {
            _activeOnly = true;
            WithdrawPublication();
        }
        foreach (var id in new List<UnifiedSubBasinId>(_residentBasins.Keys))
            if (id != target) PageOutOnWorker(id);
    });

    private void WithdrawPublication()
    {
        _publishedMinute = -1;
        _snapshots = Array.Empty<BasinSnapshot>();
        _liveView = null;
        _latestClipmapSnapshot = null;
        _climateSummary = null;
        Interlocked.Increment(ref _publicationRevision);
    }

    // A superseded replay can stop between any two minutes. Its intermediate
    // state belongs to the solver until an actual publication makes it current.
    private bool MayEdit(ResidentSubBasin basin) => !_activeOnly ||
        (basin == _primaryBasin && _snapshots.Length == 1 && _snapshots[0].Basin == basin &&
            _publishedMinute == basin.LastCanonicalMinute);

    private void PageOutOnWorker(UnifiedSubBasinId id)
    {
        var basin = _residentBasins[id];
        var state = basin.Published ?? ReadBasinSnapshot(basin);
        _pages[id] = (state,_vk!.BufferGetData(basin.BufTileFlags!),
            _vk.BufferGetData(basin.BufLoss!,0UL,(ulong)LossBytes(basin.CellCount)));
        RemoveResidentBasinOnWorker(id);
    }

    private ResidentSubBasin RestoreOnWorker(UnifiedSubBasinId id)
    {
        if (_residentBasins.TryGetValue(id,out var current)) return current;
        var page = _pages[id];
        var old = page.State.Basin;
        var b = CreateResidentBasinBuffersOnWorker(old.Descriptor, old.CpuStatics,
            page.State.Image==null ? page.State.Data : null, page.Tiles, old.Profiles,
            page.State.Image==null ? page.State.BedDelta : null, page.State.Wet, old.Directory,
            image:page.State.Image);
        // Restored basins share CPU statics with retained pre-eviction readers.
        b.DisplayTerrain = old.DisplayTerrain;
        try
        {
            _vk!.BufferUpdate(b.BufLoss!,0UL,page.Loss);
            RestoreDepthEdits(b,page.State);
        }
        catch { FreeSingleBasinOnWorker(b); throw; }
        b.LastCanonicalMinute = old.LastCanonicalMinute;
        _pages.Remove(id);
        _residentBasins[id] = b;
        _residentIdSet[id] = 1;
        RecalcVramStatsOnWorker();
        return b;
    }

    public void DiscardRoutingStates()
    {
        lock (_queueLock)
        {
            _hasPendingLiveRequest = false;
            _pendingLiveRequest = default;
            _pendingLiveHandler = null;
            _bgQueue.Clear();
        }
        RunOnGpuThread(() =>
        {
            FreeAllBasinsOnWorker();
            WithdrawPublication();
        });
    }

    private void TrimResidentBasinsOnWorker(
        HashSet<UnifiedSubBasinId> keepIds,
        double playerX,
        double playerZ,
        long maxVramBytes)
    {
        var toRemove = new List<UnifiedSubBasinId>();
        if (keepIds != null)
        {
            keepIds = new HashSet<UnifiedSubBasinId>(keepIds);
            IncludeRetainedDependencies(keepIds);
            foreach (var id in new List<UnifiedSubBasinId>(_pages.Keys))
                if (!keepIds.Contains(id)) _pages.Remove(id);
        }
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
            PageOutOnWorker(farthestId);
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

        return LoadPreparedOnWorker(PrepareWatershed(staticGrid,initialState),makePrimary,clearOthers,null);
    }

    private sealed record PreparedWatershed(UnifiedSubBasinDescriptor Descriptor, GpuStaticCell[] Statics,
        GpuDynCell[]? Dynamics, byte[] TileFlags, uint[] Profiles, byte[]? Bed, int[] Directory);

    // Keep even debug JIT temporaries for the source grid off the caller's
    // stack before allocating the device-resident winter fields.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static PreparedWatershed PrepareFreshWatershed(Func<UnifiedBasinStaticGrid> assemble)
        => PrepareWatershed(assemble(), null);

    private static PreparedWatershed PrepareWatershed(UnifiedBasinStaticGrid staticGrid, UnifiedCell2mDynamic[]? initialState)
    {
        UnifiedSubBasinDescriptor desc = staticGrid.Descriptor;
        int width = desc.GridWidth;
        int height = desc.GridHeight;
        int cellCount = staticGrid.Count;
        int tilesX = (width + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tilesY = (height + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tileCount = tilesX * tilesY;

        var cpuStatics = new GpuStaticCell[cellCount];
        var outlets = new bool[cellCount];
        foreach (int index in staticGrid.OutletIndices)
            outlets[staticGrid.Pack(index)] = true;
        Parallel.For(0,cellCount,i =>
        {
            UnifiedCell2mStatic c = staticGrid.GetCell(i);
            uint flags = (c.InBasin ? 1u : 0u) | (outlets[i] ? 2u : 0u);
            cpuStatics[i] = new GpuStaticCell
            {
                Elev = (float)c.ElevAslMeters.Meters().ToDisplayDouble(),
                Regolith = (float)c.RegolithDepthMeters.Meters().ToDisplayDouble(),
                D50Meters = (float)c.D50Meters.Meters().ToDisplayDouble(),
                PackedNormShade = PackNormShade(
                    (float)c.NormalX.ToDisplayDouble(),
                    (float)c.NormalZ.ToDisplayDouble(),
                    (float)c.CanopyShadeFrac.ToDisplayDouble()),
                PackedBioFlags = PackBioFlags(
                    (float)c.TreeLai.Index().ToDisplayDouble(),
                    (float)c.RootDepthMeters.Meters().ToDisplayDouble(),
                    (float)c.CanopySnowPassFrac.ToDisplayDouble(),
                    flags),
            };
        });

        // Reduce continuous block positions before quantization. Preserve the shallow
        // frontal width and the fully submerged projected area (apart from pi/4).
        var projections = new Dictionary<int, (double WidthMeters, double WidthHeightM2)>();
        foreach (var block in staticGrid.SurfaceBlocks)
        {
            if (!staticGrid.Descriptor.TryWorldToCell(block.XMeters, block.ZMeters, out int col, out int row))
                continue;
            int index = staticGrid.Pack(row * width + col);
            if(index<0) continue;
            double diameterMeters = 2 * block.RadiusMeters.Meters().ToDisplayDouble();
            double heightMeters = block.ExposedHeightMeters.Meters().ToDisplayDouble();
            if (diameterMeters <= 0 || heightMeters <= 0) continue;
            projections.TryGetValue(index, out var sum);
            projections[index] = (sum.WidthMeters + diameterMeters, sum.WidthHeightM2 + diameterMeters * heightMeters);
        }
        // Log bins [D] reserve zero width for a bare bed. Bits 26..28 carry
        // total width (1/8..8 m), 29..31 width-weighted height (1/16..8 m).
        foreach (var (index, sum) in projections)
        {
            double effectiveHeightMeters = sum.WidthHeightM2 / sum.WidthMeters;
            int widthCode = Math.Clamp(4 + (int)Math.Round(Math.Log2(sum.WidthMeters)), 1, 7);
            int heightCode = Math.Clamp(4 + (int)Math.Round(Math.Log2(effectiveHeightMeters)), 0, 7);
            cpuStatics[index].PackedBioFlags |= (uint)widthCode << 26 | (uint)heightCode << 29;
        }

        var initDyn = initialState==null ? null : new GpuDynCell[cellCount];
        byte[]? bedBytes = initialState == null ? null : new byte[checked((3L * cellCount + 1L) * sizeof(float))];
        var initTileFlags = new uint[tileCount];
        if (initialState != null)
        {
            Span<float> columns = MemoryMarshal.Cast<byte, float>(bedBytes.AsSpan());
            int copyLen = Math.Min(cellCount, initialState.Length);
            for (int i = 0; i < copyLen; i++)
            {
                UnifiedCell2mDynamic d = initialState[i];
                columns[cellCount+i] = (float)d.IceThicknessMeters.Meters().ToDisplayDouble();
                float surfH = (float)d.SurfaceDepthMeters.Meters().ToDisplayDouble();
                float qx = (float)d.QxM2PerSec.ToDisplayDouble();
                float qz = (float)d.QzM2PerSec.ToDisplayDouble();
                initDyn![i] = new GpuDynCell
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
                if (surfH > 0 || qx != 0 || qz != 0)
                {
                    int logical = staticGrid.Logical(i);
                    int x = logical % width;
                    int y = logical / width;
                    initTileFlags[(y >> 4) * tilesX + (x >> 4)] = 1u;
                }
            }
        }

        return new PreparedWatershed(desc, cpuStatics, initDyn,
            ToBytes(initTileFlags), ChannelHypsometry.Pack(staticGrid), bedBytes,
            staticGrid.Directory);
    }

    private ResidentSubBasin LoadPreparedOnWorker(PreparedWatershed input,
        bool makePrimary, bool clearOthers, SeasonalStart? start)
    {
        var desc = input.Descriptor;
        ResidentSubBasin b = CreateResidentBasinBuffersOnWorker(desc, input.Statics, input.Dynamics,
            input.TileFlags, input.Profiles, input.Bed, directory: input.Directory, start: start);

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
            _snapshots = Array.Empty<BasinSnapshot>();
            _liveView = null;
            _climateSummary = null;
        }
        return b;
    }

    private ResidentSubBasin CreateResidentBasinBuffersOnWorker(
        UnifiedSubBasinDescriptor desc,
        GpuStaticCell[] cpuStatics,
        GpuDynCell[]? dynamics,
        byte[] bTileFlags, uint[] profiles, byte[]? bedDelta = null, WetSnapshot? wet = null, int[]? directory = null,
        SeasonalStart? start = null, PublishedImage? image=null)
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
            CellCount = cpuStatics.Length,
            TilesX = tilesX,
            TilesY = tilesY,
            TileCount = tileCount,
            CurrBuf = 0,
            PrevBuf = 1,
        };

        try
        {
            VulkanComputeDevice vk = _vk!;
            b.Profiles = profiles;
            b.InitializeDirectory(directory ?? Array.Empty<int>());
            int owned = 0;
            double sumElev = 0.0;
            foreach (ref readonly var cell in cpuStatics.AsSpan())
            {
                if ((cell.PackedBioFlags & 0x01000000u) != 0u)
                {
                    owned++;
                    sumElev += cell.Elev;
                }
            }
            b.DatumMeters = owned > 0 ? MathF.Floor((float)(sumElev / owned)) : 0f;
            b.UpstreamTree = L3UpstreamTree.Build(b.Width, b.Height, b.CellCount, b.Directory, cpuStatics);
            var terrain = TerrainUpload.Plan(cpuStatics);
            var relief = ChannelHypsometry.HydraulicRelief(profiles, b.CellCount);
            PlanStorage(b, owned, bedDelta, image, wet?.ActiveCells ?? 0, start.HasValue, terrain.Bytes, 4UL * (ulong)relief.Length);
            b.BufProfiles = CreateArray(relief);
            b.TerrainStride = terrain.Stride;
            b.BufStatic = terrain.Upload(vk, cpuStatics);
            InitializeSlotStorage(b, bedDelta, image);
            b.BufDirectory = CreateArray(b.PageTable());
            ulong dynamicBytes = (ulong)b.CellCount * (ulong)Marshal.SizeOf<GpuDynCell>();
            for (int i = 0; i < 2; i++)
            {
                bool shared = start is null && dynamicBytes > (ulong)Array.MaxLength;
                b.BufDyn[i] = dynamics == null ? Pool(dynamicBytes, dynamicBytes, null, shared) : CreateArray(dynamics, shared);
                if (image != null) image.Restore(this, b, image.Dynamic, (long)dynamicBytes, b.BufDyn[i]!);
            }

            uint tileBytes = (uint)tileCount * 4u;
            b.BufTileFlags = vk.CreateStorageBuffer(tileBytes, bTileFlags);
            b.BufTileList = vk.CreateStorageBuffer(tileBytes + 4);
            b.BufIndirectTile = vk.CreateStorageBuffer(
                16UL,
                StructToBytes(new GpuUint4 { A = 0u, B = 1u, C = 1u, D = 0u }),
                indirect: true);

            var inBasinList = new List<uint>(tileCount);
            var inBasinFlags = new uint[tileCount];
            uint[] mergedFlags = FromBytes<uint>(bTileFlags);
            for (int i=0; i<b.CellCount; i++)
            {
                if ((cpuStatics[i].PackedBioFlags & 0x01000000u)==0u) continue;
                int logical = b.Logical(i);
                int tx=(logical%w)>>4, ty=(logical/w)>>4;
                int tile = ty*tilesX+tx;
                if (inBasinFlags[tile]!=0u) continue;
                inBasinList.Add(((uint)ty << 16) | (uint)tx);
                inBasinFlags[tile] = 4u;
                mergedFlags[tile] |= 4u;
            }

            b.InBasinTileCount = (uint)inBasinList.Count;
            b.InBasinTileFlagsBytes = ToBytes(inBasinFlags);
            byte[] bMergedTileFlags = ToBytes(mergedFlags);
            vk.BufferUpdate(b.BufTileFlags, 0UL, bMergedTileFlags);
            uint[] inBasinArr = inBasinList.Count > 0 ? inBasinList.ToArray() : new uint[1];
            byte[] bInBasin = ToBytes(inBasinArr);
            b.BufInBasinTiles = vk.CreateStorageBuffer((ulong)bInBasin.Length, bInBasin);

            // Accumulation is enabled only during an explicit climate summary.
            b.BufClimateAccum = vk.CreateStorageBuffer(16);
            b.BufLoss = vk.CreateStorageBuffer((ulong)LossBytes(b.CellCount), preferHost: start is null && dynamicBytes > (ulong)Array.MaxLength);
            vk.BufferClear(b.BufLoss,0UL,(ulong)LossBytes(b.CellCount));

            var outlets = new uint[OutletWords*Math.Max(1,desc.OutflowCells.Length)];
            for(int face=0;face<desc.OutflowCells.Length;face++) outlets[OutletWords*face]=(uint)desc.OutflowCells[face];
            b.BufMouthOutflow = vk.CreateStorageBuffer((ulong)outlets.Length*4, ToBytes(outlets));

            b.BufVertParams = vk.CreateStorageBuffer((ulong)(Marshal.SizeOf<GpuVertParams>()+WeatherRows(b)*WeatherColumns(b)*32));
            b.BufSweParams = vk.CreateStorageBuffer((ulong)Marshal.SizeOf<GpuSweAmrParams>());
            b.BufTileParams = vk.CreateStorageBuffer(16UL, StructToBytes(new GpuUint4 { A = (uint)tilesX, B = (uint)tilesY }));
            b.BufClipParams = vk.CreateStorageBuffer((ulong)Marshal.SizeOf<GpuClipParams>());

            BindVerticalFields(b);
            void BeginRouting()
            {
                if (start.HasValue && dynamicBytes > (ulong)Array.MaxLength)
                {
                    // Gather the compact active fields after the vertical pass.
                    // The two snapshots remain exact for the weather and display.
                    for(int i=0;i<2;i++)
                    {
                        var shared = vk.CreateStorageBuffer(dynamicBytes,preferHost:true);
                        try
                        {
                            vk.BufferCopy(b.BufDyn[i]!,shared,0,0,dynamicBytes);
                            vk.SubmitAndSync();
                        }
                        catch { vk.FreeBuffer(shared); throw; }
                        vk.FreeBuffer(b.BufDyn[i]);
                        b.BufDyn[i]=shared;
                    }
                    var loss=vk.CreateStorageBuffer((ulong)LossBytes(b.CellCount),preferHost:true);
                    try
                    {
                        vk.BufferCopy(b.BufLoss,loss,0UL,0UL,(ulong)LossBytes(b.CellCount));
                        vk.SubmitAndSync();
                    }
                    catch { vk.FreeBuffer(loss); throw; }
                    vk.FreeBuffer(b.BufLoss);
                    b.BufLoss=loss;
                    BindVerticalFields(b);
                }
                PrepareAmrStorage(b, wet?.ActiveCells ?? 0);
                wet?.Upload(this, b);
                CountStorage(b);
                CreateBasinUniformSetsOnWorker(b);
            }
            if (start is { } climate)
            {
                int days = (climate.TargetDay - climate.StartDay + 365) % 365;
                RunSeasonalSpinupOnWorker(b, climate.Weather, climate.StartDay, days, climate.TargetHour,
                    readbackClimateSummary: false, runStage2CanonicalSwe: climate.RunStage2,
                    targetWorldTimeSec: climate.WorldSeconds, beginRouting: BeginRouting);
            }
            else BeginRouting();
            return b;
        }
        catch
        {
            FreeSingleBasinOnWorker(b);
            throw;
        }
    }

    private void BindVerticalFields(ResidentSubBasin b)
    {
        var vk = _vk!;
        for (int src = 0; src < 2; src++)
        {
            int dst = 1 - src;
            vk.FreeDescriptorSet(b.UsVert[src, dst]);
            b.UsVert[src, dst] = vk.CreateDescriptorSet(_plVert!, b.BufStatic!, b.BufDyn[src]!, b.BufDyn[dst]!,
                b.BufVertParams!, b.BufTileFlags!, b.BufClimateAccum!, b.BufInBasinTiles!, b.BufBedDelta!, b.BufDirectory!, b.BufLoss!, _groundClock!);
        }
    }

    private void CreateBasinUniformSetsOnWorker(ResidentSubBasin b)
    {
        VulkanComputeDevice vk = _vk!;

        VulkanComputeDevice.GpuDescriptorSet SurfaceSet(int bank, int dynCurr, VulkanComputeDevice.GpuBuffer binding2)
            => vk.CreateDescriptorSet(
                _plSweTile[0]!,
                b.BufStatic!,          // 0: terrain
                b.BufDyn[dynCurr]!,    // 1: current 2m dynamic state
                binding2,              // 2: retired 2m dynamic supply OR BufLoss (credit)
                b.BufSweParams!,       // 3: SweAmrParams (128 B)
                b.BufDirectory!,       // 4: watershed_pages
                b.BufMouthOutflow!,    // 5: Outlet[]
                b.BufProfiles!,        // 6: ChannelHypsometry relief
                b.BufBedDelta!,        // 7: mobile bed header + 64 B patches
                b.BufCells[bank]!,     // 8: compact 64 B active cells
                b.BufDir[bank]!,       // 9: 4 B per-parent directory (lvl3|clk3|baseId26)
                b.BufFluxAccum[bank]!, // 10: 4 B per-cell LTS flux accumulator
                b.BufHalo!,            // 11: fused sleeping-boundary halo lists
                b.BufFineParents!,     // 12: clock-sorted L0/L1 parents for Phase 5 soil reduce
                b.BufParentWork!,      // 13: 32 B per-parent soil/prev working state
                b.BufAmrCtrl!,         // 14: 512 B AmrControl (indirect)
                b.BufBedDonor!,        // 15: stress-compacted bedload donor parents
                b.BufBedGather!,       // 16: deduplicated bedload gather parents
                b.BufBedStamps!,       // 17: donor/gather bedEpoch stamps
                b.BufTileFlags!,       // 18: 16x16 parent tile flags
                b.BufReclassParents!,  // 19: compacted active parent indices
                b.BufReclassCtrl!);    // 20: compact reclassify/sync indirect control

        for (int dynCurr = 0; dynCurr < 2; dynCurr++)
        {
            b.UsCredit[dynCurr] = SurfaceSet(0, dynCurr, b.BufLoss!);
        }

        for (int bank = 0; bank < 2; bank++)
        {
            int nextBank = 1 - bank;
            b.UsBed[bank] = vk.CreateDescriptorSet(
                _plBed[0]!,
                b.BufStatic!,       // 0: terrain
                b.BufSweParams!,    // 1: SweAmrParams
                b.BufDirectory!,    // 2: watershed_pages
                b.BufProfiles!,     // 3: ChannelHypsometry relief
                b.BufBedDelta!,     // 4: mobile bed header + 64 B patches
                b.BufMouthOutflow!, // 5: Outlet[]
                b.BufCells[bank]!,  // 6: active cells
                b.BufDir[bank]!,    // 7: parent directory
                b.BufParentWork!,   // 8: 32 B per-parent working soil
                b.BufAmrCtrl!,      // 9: AmrControl
                b.BufBedDonor!,     // 10: bedDonorList[]
                b.BufBedGather!,    // 11: bedGatherList[]
                b.BufBedStamps!,    // 12: bedStamps[]
                b.BufBedStrips!);   // 13: cross-parent 16-float sediment strips

            for (int dynCurr = 0; dynCurr < 2; dynCurr++)
            {
                int dynOther = 1 - dynCurr;
                b.UsSwe[bank, dynCurr] = SurfaceSet(bank, dynCurr, b.BufDyn[dynOther]!);

                if (_plReclass[0] != null)
                {
                    b.UsReclass[bank, dynCurr] = vk.CreateDescriptorSet(
                        _plReclass[0]!,
                        b.BufStatic!,              // 0: terrain
                        b.BufSweParams!,           // 1: SweAmrParams
                        b.BufDirectory!,           // 2: watershed_pages
                        b.BufProfiles!,            // 3: ChannelHypsometry relief
                        b.BufBedDelta!,            // 4: mobile bed header + patches
                        b.BufDyn[dynCurr]!,        // 5: current 2m dynamic state
                        b.BufDyn[dynOther]!,       // 6: retired 2m dynamic supply
                        b.BufCells[bank]!,         // 7: cellsCur
                        b.BufDir[bank]!,           // 8: dirCur
                        b.BufFluxAccum[bank]!,     // 9: fluxAccumCur
                        b.BufCells[nextBank]!,     // 10: cellsNext
                        b.BufDir[nextBank]!,       // 11: dirNext
                        b.BufFluxAccum[nextBank]!, // 12: fluxAccumNext
                        b.BufParentWork!,          // 13: ParentWork (32 B/parent)
                        b.BufParentClass!,         // 14: ParentClass (16 B/parent)
                        b.BufAmrCtrl!,             // 15: AmrControl (512 B)
                        b.BufHalo!,                // 16: HaloLists
                        b.BufFineParents!,         // 17: FineParents
                        b.BufL3Due!,               // 18: L3 due flags (4 B/L3)
                        b.BufL3Churn!,             // 19: L3 churn counters (8 B/L3)
                        b.BufReclassParents!,      // 20: compacted active parent indices
                        b.BufReclassBlocks!,       // 21: 8x8 block stamps + candidate + supercell lists
                        b.BufReclassCtrl!,         // 22: compact reclassify indirect control
                        b.BufTileList!);           // 23: active + halo 16x16 tile list for sparse initMode
                }

                b.UsLive[bank, dynCurr] = vk.CreateDescriptorSet(
                    _plLive!,
                    b.BufDyn[dynCurr]!, // 0: Dyn
                    b.BufBedDelta!,     // 1: Bed
                    _bufLive!,          // 2: Display output
                    b.BufDirectory!,    // 3: watershed_pages
                    b.BufCells[bank]!,  // 4: active cells
                    b.BufDir[bank]!,    // 5: parent directory
                    b.BufParentWork!,   // 6: live ParentWork
                    b.BufAmrCtrl!);     // 7: AmrControl

                // Indexed by [bank, prevDyn] where currDyn = 1 - prevDyn.
                b.UsPackClip[bank, dynCurr] = vk.CreateDescriptorSet(
                    _plPackClip!,
                    b.BufStatic!,       // 0: terrain
                    b.BufDyn[dynCurr]!, // 1: dyn_prev
                    b.BufDyn[dynOther]!,// 2: dyn_curr
                    _bufClipmapHalf!,   // 3: RGBA16F clipmap output
                    b.BufClipParams!,   // 4: ClipParams
                    b.BufBedDelta!,     // 5: Bed
                    b.BufDirectory!,    // 6: watershed_pages
                    b.BufCells[bank]!,  // 7: active cells
                    b.BufDir[bank]!,    // 8: parent directory
                    b.BufParentWork!);  // 9: live ParentWork
            }
        }

        b.UsResetInd = vk.CreateDescriptorSet(_plResetInd!, b.BufIndirectTile!);
        b.UsResetMouth = vk.CreateDescriptorSet(_plResetMouth!, b.BufMouthOutflow!);
        b.UsBuildTiles = vk.CreateDescriptorSet(_plBuildTiles!, b.BufTileFlags!, b.BufTileList!, b.BufIndirectTile!, b.BufTileParams!);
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
                ulong dynBytes = (ulong)b.CellCount * (ulong)Marshal.SizeOf<GpuDynCell>();
                uint tileBytes = (uint)b.TileCount * 4u;
                for (int i = 0; i < 2; i++)
                {
                    vk.BufferClear(b.BufDyn[i]!, 0UL, dynBytes);
                    vk.BufferClear(b.BufDir[i]!, 0UL, 4UL * (ulong)b.CellCount);
                    if (b.CommittedCells > 0)
                        vk.BufferClear(b.BufFluxAccum[i]!, 0UL, AmrFluxAccumBytes * (ulong)(b.CommittedCells + 1));
                }
                vk.BufferClear(b.BufLoss!, 0UL, (ulong)LossBytes(b.CellCount));
                vk.BufferClear(b.BufBedDelta!, 0UL, (3UL * (ulong)b.CellCount + 1UL) * sizeof(float));
                vk.BufferClear(b.BufParentWork!, 0UL, AmrParentWorkBytes * (ulong)b.CellCount);
                vk.BufferClear(b.BufParentClass!, 0UL, AmrParentClassBytes * (ulong)b.CellCount);
                vk.BufferClear(b.BufBedStamps!, 0UL, AmrBedStampBytes * (ulong)b.CellCount);
                vk.BufferClear(b.BufAmrCtrl!, 0UL, AmrControlBytes);
                vk.BufferClear(b.BufL3Churn!, 0UL, 8UL * (ulong)b.L3Count);
                ulong blockCount8 = Math.Max(1UL, (ulong)((b.Width + 7) >> 3) * (ulong)((b.Height + 7) >> 3));
                vk.BufferClear(b.BufReclassBlocks!, 0UL, 4UL * blockCount8);
                vk.BufferClear(b.BufReclassCtrl!, 0UL, AmrReclassControlBytes);
                b.UpstreamTree.Reset();
                UploadL3DueOnWorker(b);
                if (b.InBasinTileFlagsBytes != null && b.InBasinTileFlagsBytes.Length == tileBytes)
                    vk.BufferUpdate(b.BufTileFlags!, 0UL, b.InBasinTileFlagsBytes);
                else
                    vk.BufferClear(b.BufTileFlags!, 0UL, tileBytes);
                b.Published = null;
                b.LastCanonicalMinute = 0;
                b.CurrBuf = 0;
                b.PrevBuf = 1;
                b.ActiveBank = 0;
                b.BedEpoch = 0u;
                b.ActiveCellsCount = 0;
            }
            vk.Submit();
            vk.Sync();
            _snapshots = Array.Empty<BasinSnapshot>();
            _liveView = null;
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
        if (days <= 0 && targetHourOfDay <= 0) return;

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
        if (days <= 0 && targetHourOfDay <= 0) return;

        RunOnGpuThread(() =>
        {
            EnsurePrimaryBasinOnWorker();
            foreach (ResidentSubBasin b in _residentBasins.Values)
            {
                RunSeasonalSpinupOnWorker(
                    b, weather, startDayOfYear, days, targetHourOfDay,
                    readbackClimateSummary: false, runStage2CanonicalSwe: true, targetWorldTimeSec: targetWorldTimeSec);
            }
        });
    }
    internal int LastSeasonalSubmissions { get; private set; }

    private UnifiedCell2mClimateSummary[]? RunSeasonalSpinupOnWorker(
        ResidentSubBasin b,
        RockiesWeatherModel weather,
        int startDayOfYear,
        int totalDays,
        double targetHourOfDay,
        bool readbackClimateSummary,
        bool runStage2CanonicalSwe,
        double targetWorldTimeSec = double.NaN,
        Action? beginRouting = null)
    {
        if (weather == null) throw new ArgumentNullException(nameof(weather));
        ThrowIfDisposed();

        if (readbackClimateSummary)
        {
            ulong bytes=checked((ulong)b.CellCount*(ulong)Marshal.SizeOf<GpuClimateAccumCell>());
            if (b.BufClimateAccum!.SizeBytes<bytes)
            {
                var next=_vk!.CreateStorageBuffer(bytes,preferHost:bytes>int.MaxValue/2);
                _vk.FreeBuffer(b.BufClimateAccum);
                b.BufClimateAccum=next;
                BindVerticalFields(b);
                CountStorage(b);
            }
            var initAccum = new GpuClimateAccumCell[b.CellCount];
            for (int i = 0; i < b.CellCount; i++)
                initAccum[i].MinSummerSat = 1.0f;
            byte[] bAccum = ToBytes(initAccum);
            _vk!.BufferUpdate(b.BufClimateAccum!, 0UL, bAccum);
        }

        int growingTicks = 0;
        int totalClimateTicks = 0;

        const uint DrainSurfaceExcessBit = 8u;
        double totalSec = totalDays * 86400.0 + Math.Clamp(targetHourOfDay, 0.0, 23.99) * 3600.0;
        double curSimSec = double.IsNaN(targetWorldTimeSec)
            ? weather.SimTimeSeconds.Seconds().ToDisplayDouble()
            : targetWorldTimeSec;
        bool isClimateSummaryMode = readbackClimateSummary;
        double spinupStartWtSec = isClimateSummaryMode ? curSimSec : (curSimSec - totalSec);
        double minuteSec = UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
        double routeEndSec = Math.Floor(curSimSec / minuteSec) * minuteSec;
        int minuteCount = runStage2CanonicalSwe
            ? (int)Math.Floor(Math.Clamp(routeEndSec - spinupStartWtSec, 0.0, 6 * 3600.0) / minuteSec)
            : 0;
        double routeStartSec = routeEndSec - minuteCount * minuteSec;
        double stage1EndSec = runStage2CanonicalSwe ? Math.Max(0, routeStartSec - spinupStartWtSec) : totalSec;
        ComputeWeatherEpoch(weather, out int solarAnchorDoy, out double solarAnchorHour);
        if (isClimateSummaryMode)
        {
            solarAnchorDoy = startDayOfYear;
            solarAnchorHour = 0.0;
        }

        // Never mutate weather.Override on worker threads . Pass explicit stateless weatherOverride to SampleAt!
        RockiesWeatherOverride? stage1Override = isClimateSummaryMode ? (RockiesWeatherOverride?)null : RockiesWeatherOverride.Auto;

        LastSeasonalSubmissions = 0;
        SeasonalFallbackCount = 0;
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
            uint cFlags = DrainSurfaceExcessBit
                | (readbackClimateSummary ? (1u | (isGrowing ? 2u : 0u) | (isSummer ? 4u : 0u)) : 0u);
            VulkanComputeDevice vk = _vk!;
            vk.BufferUpdate(b.BufVertParams!, 0UL, BuildWeatherGrid(b,weather,wt,solarAnchorDoy,solarAnchorHour,
                stage1Override,(float)stepSec,cFlags));

            vk.ComputeListBegin();
            RecordVerticalPass(b, (float)stepSec, seasonal: true);
            vk.ComputeListEnd();

            // One interval can stream a multi-gigabyte dynamic field across
            // the host bus. Finish it before queuing another whole survey.
            vk.SubmitAndSync();
            LastSeasonalSubmissions++;

            totalClimateTicks++;
            if (isGrowing) growingTicks++;
            cursorSec += stepSec;
        }

        beginRouting?.Invoke();
        if (minuteCount > 0)
        {
            AdvanceSingleBasinMinutesOnWorker(
                b, minuteCount, weather, WorldTimeSeconds.Seconds(routeStartSec),
                UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
        }
        else
        {
            ulong bytes = (ulong)b.CellCount * (ulong)Marshal.SizeOf<GpuDynCell>();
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
    /// Advances the active primary 2 m watershed using ONE fixed canonical cadence (1-minute vertical +
    /// sparse half-metre wet meshes with 0.0625 s hydraulic steps).
    /// </summary>
    public void AdvanceCanonicalMinutes(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute = UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute,
        UnifiedSubBasinId? basinId = null)
    {
        if (minuteCount <= 0) return;
        if (weather == null) throw new ArgumentNullException(nameof(weather));

        RunOnGpuThread(() =>
        {
            bool paged = basinId.HasValue && _pages.ContainsKey(basinId.Value);
            var target = basinId.HasValue ? RestoreOnWorker(basinId.Value) : EnsurePrimaryBasinOnWorker();
            try
            {
                if (_activeOnly || basinId.HasValue) CheckClock(target, startWorldTimeSec);
                AdvanceSingleBasinMinutesOnWorker(target, minuteCount, weather,
                    startWorldTimeSec, sweSubStepsPerMinute);
            }
            finally
            {
                if (paged && _routingFault == null) PageOutOnWorker(target.Descriptor.Id);
            }
        });
    }

    private static void CheckClock(ResidentSubBasin target, WorldTimeSeconds start)
    {
        if (start.Seconds().ToDisplayDouble() != target.LastCanonicalMinute *
            UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble())
            throw new InvalidOperationException($"Watershed {target.Descriptor.Id} needs replay starting at minute {target.LastCanonicalMinute}.");
    }

    public void AdvanceAllResidentCanonicalMinutes(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute)
    {
        if (minuteCount <= 0) return;
        if (weather == null) throw new ArgumentNullException(nameof(weather));

        RunOnGpuThread(() => AdvanceAllResidentCanonicalMinutesOnWorker(
            minuteCount, weather, startWorldTimeSec, sweSubStepsPerMinute));
    }

    private void AdvanceAllResidentCanonicalMinutesOnWorker(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute)
    {
        if (_residentBasins.Count == 0) return;
        var order = new List<UnifiedSubBasinId>(_residentBasins.Keys);
        order.AddRange(_pages.Keys);
        double dtVert = UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
        long start = (long)Math.Floor(startWorldTimeSec.Seconds().ToDisplayDouble()/dtVert);
        // Analysis only. Upload each spilled watershed once per batch.
        for(int offset=0;offset<minuteCount;offset+=360)
        {
            int count=Math.Min(360,minuteCount-offset);
            foreach (var id in order)
            {
                bool page = _pages.ContainsKey(id);
                var b = RestoreOnWorker(id);
                long first = Math.Max(start+offset,b.LastCanonicalMinute);
                long end = start+offset+count;
                if (first<end)
                {
                    AdvanceSingleBasinMinutesOnWorker(b,(int)(end-first),weather,WorldTimeSeconds.Seconds(first*dtVert),
                        sweSubStepsPerMinute);
                }
                if(page) PageOutOnWorker(id);
            }
        }
    }

    private void AdvanceSingleBasinMinutesOnWorker(
        ResidentSubBasin b,
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute,
        LiveRoutingPacer? pacer = null)
    {
        float dtVert = (float)UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
        if (sweSubStepsPerMinute < UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute)
            throw new ArgumentOutOfRangeException(nameof(sweSubStepsPerMinute), "Surface steps must cover the minute at 0.0625 s or finer.");
        double startSec = startWorldTimeSec.Seconds().ToDisplayDouble();
        ComputeWeatherEpoch(weather, out int solarAnchorDoy, out double solarAnchorHour);

        for (int m = 0; m < minuteCount; m++)
        {
            long started = Stopwatch.GetTimestamp();
            WorldTimeSeconds wt = WorldTimeSeconds.Seconds(startSec + m * dtVert);
            var forcing = BuildWeatherGrid(b,weather,wt,solarAnchorDoy,solarAnchorHour,null,dtVert,0u);
            AdvanceCoupledMinute(b,forcing,sweSubStepsPerMinute,pacer);
            b.LastCanonicalMinute = (long)Math.Floor(startSec / dtVert) + m + 1;
            pacer?.Display?.Capture(b,LastHydraulicSteps,true);
            MinuteTiming?.Invoke(b.Descriptor.Id,m+1,minuteCount,Stopwatch.GetElapsedTime(started));
            RoutingBatchCompleted?.Invoke(b.Descriptor.Id,m+1,minuteCount);
        }
    }

    public bool UploadTerrainDelta2m(Meter worldXMeters, Meter worldZMeters, Meter deltaElevMeters)
        => UploadSolidChange(worldXMeters, worldZMeters, deltaElevMeters, true);

    public bool ApplyObstacleHeight2m(Meter xMeters, Meter zMeters, Meter signedHeightMeters)
        => UploadSolidChange(xMeters, zMeters, signedHeightMeters, false);

    private bool UploadSolidChange(Meter worldXMeters, Meter worldZMeters, Meter deltaElevMeters, bool earth)
    {
        return RunOnGpuThread(() =>
        {
            VulkanComputeDevice vk = _vk!;
            foreach (ResidentSubBasin b in _residentBasins.Values)
            {
                if (!MayEdit(b)) continue;
                if (!b.Descriptor.TryWorldToCell(worldXMeters, worldZMeters, out int cx, out int cz))
                    continue;
                int idx = b.PublishPack(cz*b.Width+cx);
                if(idx<0) continue;
                if ((b.CpuStatics[idx].PackedBioFlags & 0x01000000u) == 0u)
                    continue;

                _editedBasins.Add(b.Descriptor.Id);
                _unpublishedTerrainInput = true;
                float change = (float)deltaElevMeters.Meters().ToDisplayDouble();
                Interlocked.Increment(ref b.DisplayTerrainRevision);
                b.CpuStatics[idx].Elev += change;
                if (earth)
                {
                    float dz = ReadBedChange(b,idx);
                    b.CpuStatics[idx].Regolith = Math.Max(-dz,b.CpuStatics[idx].Regolith+change);
                }
                // Both device layouts begin with the two editable FP32 words.
                ulong byteOffset = TerrainUpload.HeaderBytes + 4UL * (ulong)idx * (uint)b.TerrainStride;
                vk.BufferUpdate(b.BufStatic!, byteOffset, MemoryMarshal.AsBytes(b.CpuStatics.AsSpan(idx, 1))[..8]);

                int tidx = (cz >> 4) * b.TilesX + (cx >> 4);
                // Preserve in-basin bit 2 (4u) while marking tile wet (1u -> 5u).
                byte[] wetInBasin = StructToBytes(5u);
                vk.BufferUpdate(b.BufTileFlags!, (ulong)(tidx * 4), wetInBasin);
                return true;
            }
            if (_activeOnly) return false;
            foreach (var page in _pages.Values)
            {
                var b = page.State.Basin;
                if (!b.Descriptor.TryWorldToCell(worldXMeters,worldZMeters,out int cx,out int cz)) continue;
                int idx = b.PublishPack(cz*b.Width+cx);
                if(idx<0) continue;
                if ((b.CpuStatics[idx].PackedBioFlags & 0x01000000u)==0) continue;
                _editedBasins.Add(b.Descriptor.Id);
                float change = (float)deltaElevMeters.Meters().ToDisplayDouble();
                Interlocked.Increment(ref b.DisplayTerrainRevision);
                b.CpuStatics[idx].Elev += change;
                if (earth)
                {
                    float dz = ReadBedChange(b,idx);
                    b.CpuStatics[idx].Regolith = Math.Max(-dz,b.CpuStatics[idx].Regolith+change);
                }
                MemoryMarshal.Cast<byte,uint>(page.Tiles.AsSpan())[(cz >> 4)*b.TilesX+(cx >> 4)] |= 5u;
                return true;
            }
            return false;
        });
    }

    /// <summary>
    /// Packs a composited 256x256 (512x512 m @ 2.0 m/texel) RGBA16F clipmap across ALL overlapping
    /// resident watersheds on <c>Watershed2m-GPU</c> and returns the packed snapshot.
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
    /// Advances and publishes only the selected watershed on the GPU worker.
    /// The live clipmap leaves cells without a current solution unassigned.
    /// </summary>
    public void ExecuteAsyncLiveTickAndPack(
        double playerX,
        double playerZ,
        float interpAlpha,
        int canonicalMinutesToAdvance,
        RockiesWeatherModel weatherSnapshot,
        WorldTimeSeconds startWorldTimeSec,
        bool publishHydrology,
        bool repackClipmap,
        long routingDeadline = 0)
    {
        if (Thread.CurrentThread != _gpuThread)
            throw new InvalidOperationException("ExecuteAsyncLiveTickAndPack must run on Watershed2m-GPU worker thread.");

        if (_primaryBasin == null)
            return;

        var sw = Stopwatch.StartNew();
        var primary = _primaryBasin;
        if (!_activeOnly)
        {
            _activeOnly = true;
            WithdrawPublication();
            publishHydrology = true;
        }
        if (canonicalMinutesToAdvance > 0)
        {
            ArgumentNullException.ThrowIfNull(weatherSnapshot);
            CheckClock(primary,startWorldTimeSec);
            bool paced = canonicalMinutesToAdvance == 1 && routingDeadline > Stopwatch.GetTimestamp();
            if (paced && (_snapshots.Length != 1 || !ReferenceEquals(_snapshots[0],primary.Published)))
                PublishResidentHydrologyOnWorker();
            const int steps = UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute;
            var pacer = paced ? new LiveRoutingPacer(this,routingDeadline,steps,
                new LivePublisher(this,playerX,playerZ,repackClipmap)) : null;
            AdvanceSingleBasinMinutesOnWorker(primary,canonicalMinutesToAdvance,weatherSnapshot,
                startWorldTimeSec,steps,pacer);
        }

        // A page crossing requests synchronization even when both pages drain
        // to this same outlet. Do not invalidate water meshes just for motion.
        if (canonicalMinutesToAdvance > 0 || (publishHydrology &&
            (_unpublishedTerrainInput || _publishedMinute != primary.LastCanonicalMinute ||
             _snapshots.Length != 1 || !ReferenceEquals(_snapshots[0], primary.Published))))
            PublishResidentHydrologyOnWorker();

        if (repackClipmap)
        {
            LiveClipmapSnapshot snap = PackCompositedClipmapOnWorker(playerX, playerZ, interpAlpha, sw.Elapsed.TotalMilliseconds);
            _latestClipmapSnapshot = snap;
        }
    }

    // Production cell edges are odd world meters. Snapping to zero instead
    // shifts the readback by half a cell and rounds differently across basins.
    private static double WindowOrigin(double center, double basinEdge, double cellSize, int radius)
        => basinEdge + (Math.Floor((center - basinEdge) / cellSize) - radius) * cellSize;

    private LiveClipmapSnapshot PackCompositedClipmapOnWorker(
        double centerWorldXMeters,
        double centerWorldZMeters,
        float interpAlpha,
        double lastTickMs, ResidentSubBasin? routing=null)
    {
        ResidentSubBasin primary = EnsurePrimaryBasinOnWorker();
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double clipOriginWorldX = WindowOrigin(centerWorldXMeters, primary.OriginX, dx, ClipmapSizePx / 2);
        double clipOriginWorldZ = WindowOrigin(centerWorldZMeters, primary.OriginZ, dx, ClipmapSizePx / 2);
        double clipSpanM = ClipmapSizePx * dx;
        double clipMaxX = clipOriginWorldX + clipSpanM;
        double clipMaxZ = clipOriginWorldZ + clipSpanM;

        VulkanComputeDevice vk = _vk!;
        vk.BufferCopy(_bufClipClear!,_bufClipmapHalf!,0,0,(ulong)s_clipmapSentinelClearBytes.Length);

        float alpha = Math.Clamp(interpAlpha, 0.0f, 1.0f);
        float invSnowDensity = (float)(1000.0 / UnifiedWatershedConstants.SnowDensityKgM3.KgPerM3().ToDisplayDouble());
        float thetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble();

        var overlapping = new List<ResidentSubBasin>(_residentBasins.Count);
        foreach (ResidentSubBasin b in _residentBasins.Values)
        {
            if (_activeOnly && b != primary) continue;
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
                West = b.West, North = b.North, East = b.East, South = b.South,
                Routing = b==routing ? 1u : 0u,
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
                vk.BindDescriptorSet(b.UsPackClip[b.ActiveBank, b.PrevBuf]!);
                vk.Dispatch(groups, groups, 1u);
            }
            vk.ComputeListEnd();
        }

        int paged = 0;
        if (!_activeOnly)
        foreach (var page in _pages.Values)
        {
            var b = page.State.Basin;
            if (!b.OverlapsWorldBox(clipOriginWorldX, clipMaxX, clipOriginWorldZ, clipMaxZ)) continue;
            int originX = (int)Math.Round((clipOriginWorldX - b.OriginX) / dx);
            int originZ = (int)Math.Round((clipOriginWorldZ - b.OriginZ) / dx);
            if (PackPagedClipmap(page.State, originX, originZ, invSnowDensity, thetaE)) paged++;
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
            CompositedBasinCount = overlapping.Count + paged,
            ResidentBasinCount = _residentBasins.Count,
            LastTickMs = lastTickMs,
        };
    }

    // GPU worker publishes only completed states. Camera motion cannot change
    // which samples are authoritative. Keep the raw bytes to avoid another
    // full-size conversion or allocating unit structs for every dry cell.
    public void PublishResidentHydrology() => RunOnGpuThread(PublishResidentHydrologyOnWorker);

    private void PublishResidentHydrologyOnWorker()
    {
        var snapshots = new BasinSnapshot[_activeOnly ? (_primaryBasin == null ? 0 : 1) : _residentBasins.Count+_pages.Count];
        int k = 0;
        foreach (var b in _residentBasins.Values)
        {
            if (_activeOnly && b != _primaryBasin) continue;
            b.Published ??= ReadBasinSnapshot(b);
            snapshots[k++] = b.Published;
        }
        if (!_activeOnly)
            foreach (var page in _pages.Values) snapshots[k++] = page.State;
        // Edits and publication share this worker. Retained display windows keep
        // their own revision even when the dynamic buffers have not changed.
        for (int i=0; i<snapshots.Length; ++i)
        {
            var snap = snapshots[i];
            long revision = snap.Basin.DisplayTerrainRevision;
            if (revision != snap.DisplayTerrainRevision)
                snapshots[i] = snap with { DisplayTerrainRevision = revision };
        }
        Array.Sort(snapshots,(a,b)=>a.Basin.Descriptor.Id.Value.CompareTo(b.Basin.Descriptor.Id.Value));
        _publishedMinute = _primaryBasin?.LastCanonicalMinute ?? -1;
        _unpublishedTerrainInput = false;
        _snapshots = snapshots;
        _liveView = null;
        Interlocked.Increment(ref _publicationRevision);
    }

    private struct Sample
    {
        public bool UsesWetGrid;
        public float Ice, Snow, Saturation, Depth, Speed, X, Z, Qx, Qz, BedDelta;
        public double Stage, WetWeight;
    }

    private bool SampleResident(Meter xMeters, Meter zMeters, out Sample sample)
        => SampleResident(_snapshots,xMeters,zMeters,out sample);

    private static bool SampleResident(BasinSnapshot[] snapshots, Meter xMeters, Meter zMeters, out Sample sample, bool bedOnly = false, bool fine = false)
    {
        sample = default;
        if (snapshots.Length == 0) return false;
        double x = xMeters.Meters().ToDisplayDouble(), z = zMeters.Meters().ToDisplayDouble();
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        float theta = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        float total = 0;
        BasinSnapshot? owner = null;
        int index=0, subcell=0;
        foreach (var snap in snapshots)
        {
            var b = snap.Basin;
            double gx = (x-b.OriginX)/dx, gz = (z-b.OriginZ)/dx;
            if (gx < -0.5 || gz < -0.5 || gx >= b.Width+0.5 || gz >= b.Height+0.5) continue;
            int cx = (int)Math.Floor(gx), cz = (int)Math.Floor(gz);
            if ((uint)cx < b.Width && (uint)cz < b.Height && b.PublishPack(cz*b.Width+cx) is int packed && packed >= 0 &&
                (b.CpuStatics[packed].PackedBioFlags & 0x01000000u) != 0)
            {
                owner=snap;
                index=packed;
                subcell=4*Math.Min(3,(int)((gz-cz)*4))+Math.Min(3,(int)((gx-cx)*4));
            }
            int x0 = (int)Math.Floor(gx-0.5), z0 = (int)Math.Floor(gz-0.5);
            float tx = (float)(gx-0.5-x0), tz = (float)(gz-0.5-z0);
            for (int corner = 0; corner < 4; ++corner)
            {
                int ix = x0+(corner&1), iz = z0+(corner>>1);
                if ((uint)ix >= b.Width || (uint)iz >= b.Height) continue;
                int i = b.PublishPack(iz*b.Width+ix);
                if (i<0) continue;
                var stat = b.CpuStatics[i];
                if ((stat.PackedBioFlags & 0x01000000u) == 0) continue;
                float weight = ((corner&1)==0 ? 1-tx : tx) * (corner<2 ? 1-tz : tz);
                if (weight <= 0) continue;
                total += weight;
                int? offset = snap.Window?.Offset(b.Logical(i),b.Width);
                float dz = offset is int pos ? BitConverter.ToSingle(snap.Window!.Bytes,pos+32)
                    : snap.Bed(i);
                sample.BedDelta += weight*dz;
                if (bedOnly) continue;
                var d = offset is int start ? MemoryMarshal.Read<GpuDynCell>(snap.Window!.Bytes.AsSpan(start)) : snap.Dynamic(i);
                sample.Snow += weight*d.Swe;
                sample.Ice += weight*(offset is int p ? BitConverter.ToSingle(snap.Window!.Bytes,p+36)
                    : snap.Bed(b.CellCount+i));
                float capacity = (stat.Regolith+dz)*theta;
                if (capacity > 0) sample.Saturation += weight*Math.Clamp(d.SoilWater/capacity,0f,1f);
                sample.Depth += weight*d.SurfaceDepth;
                if (d.SurfaceDepth > 0)
                {
                    sample.WetWeight += weight;
                    sample.Stage += weight*((double)stat.Elev + dz + ChannelHypsometry.StageOffset(b.Profiles,i,d.SurfaceDepth));
                }
                if (d.SurfaceDepth <= 0) continue;
                sample.Qx += weight*d.QxE;
                sample.Qz += weight*d.QzS;
            }
        }
        if (owner is null || total <= 0) { sample = default; return false; }
        sample.Snow /= total;
        sample.Ice /= total;
        sample.Saturation /= total;
        sample.Depth /= total;
        sample.BedDelta /= total;
        if(fine || bedOnly)
            sample.BedDelta = InterpolateBed(snapshots,x,z,dx);
        sample.Qx /= total;
        sample.Qz /= total;
        if (fine && ReadSurface(owner,index,subcell,ref sample))
        {
            sample.UsesWetGrid = true;
            return true;
        }
        float norm = MathF.Sqrt(sample.Qx*sample.Qx + sample.Qz*sample.Qz);
        if (norm > 0 && sample.Depth > 0)
        {
            sample.Speed = norm / sample.Depth;
            sample.X = sample.Qx / norm;
            sample.Z = sample.Qz / norm;
        }
        return true;
    }

    public bool TrySampleAt(
        Meter xMeters, Meter zMeters, out Meter snowSweMeters, out Fraction soilSaturationFrac,
        out Meter surfaceDepthMeters, out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac, out Fraction flowDirZFrac)
    {
        bool found = SampleResident(xMeters,zMeters,out var sample);
        snowSweMeters = Meter.Create(sample.Snow);
        soilSaturationFrac = Fraction.Of(sample.Saturation);
        surfaceDepthMeters = Meter.Create(sample.Depth);
        flowSpeedMps = SpeedMps.Mps(Fraction.Of(sample.Speed));
        flowDirXFrac = Fraction.Of(sample.X);
        flowDirZFrac = Fraction.Of(sample.Z);
        return found;
    }

    public bool TrySampleSurfaceStageAt(Meter xMeters, Meter zMeters, out Meter waterSurfaceAslMeters)
    {
        waterSurfaceAslMeters = Meter.Zero;
        if (!SampleResident(_snapshots,xMeters,zMeters,out var sample,fine:true) || sample.WetWeight <= 0) return false;
        waterSurfaceAslMeters = Meter.Create(sample.Stage/sample.WetWeight);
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
        int idx = _primaryBasin?.PublishPack(cz * desc.GridWidth + cx) ?? -1;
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
            GpuDynCell[] raw = ReadDynamic(b);
            var result = new UnifiedCell2mDynamic[b.CellCount];
            var ice = FromBytes<float>(_vk!.BufferGetData(b.BufBedDelta!, (ulong)b.CellCount*4, (ulong)b.CellCount*4));
            for (int i = 0; i < b.CellCount; i++)
            {
                // The model constructor normalizes negative depths. A diagnostic
                // read must detect a negative store before that conversion.
                if (!float.IsFinite(raw[i].CanopyStore) || raw[i].CanopyStore < 0)
                    throw new InvalidOperationException($"Invalid canopy storage at parent {i}: {raw[i].CanopyStore} m.");
                result[i] = ToModelDynamic(raw[i], ice[i]);
            }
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
                    LeafAreaIndex.Of(Fraction.Of(bareRock ? 0.0 : 3.8)),
                    Meter.Create(1.2),
                    inBasin, Meter.Create(0.008));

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
            Meter.Zero, Meter.Zero,
            w, h, UnifiedWatershedConstants.CellSizeMeters,
            AreaM2.SquareMeters((w - 4) * (h - 4) * 4.0),
            AreaM2.SquareMeters((w - 4) * (h - 4) * 4.0),
            (long)(w - 4) * (h - 4),
            pourX, pourZ,
            Meter.Create(2800.0), Meter.Create(2900.0), Meter.Create(2805.0));
        var staticGrid = new UnifiedBasinStaticGrid(desc, cells);

        var vp = BuildConstantVertParams(
            w, h, 60.0f,
            precipRateMps: 12.0f / 3600000.0f,
            tempRefC: 8.5f, refElevM: 2800.0f, solarWm2: 620.0f,
            sunDirX: 0.35f, sunDirY: 0.80f, sunDirZ: 0.48f,
            windMps: 4.5f, vpdKpa: 0.85f, climateFlags: 0u);
        (GpuDynCell[] gpuOut, GpuStaticCell[] cpuStaticsSnap) = RunOnGpuThread(() =>
        {
            ResidentSubBasin b = LoadSubBasinOnWorker(staticGrid, initDyn, makePrimary: true, clearOthers: true);
            GpuStaticCell[] staticsSnap = (GpuStaticCell[])b.CpuStatics.Clone();
            AdvanceCoupledMinute(b,StructToBytes(vp),UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute,null);
            GpuDynCell[] outCells = ReadDynamic(b);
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
                    || !float.IsFinite(gpuOut[i].CanopyStore) || gpuOut[i].CanopyStore < 0f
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
    /// Verifies multi-watershed ridgeline clipmap compositing across two adjacent synthetic watersheds
    /// meeting at X = 256 m (standing on the ridgeline sees live snow/water from BOTH watersheds!).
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
                        Fraction.Of(0.2), Fraction.Of(0.8),
                        LeafAreaIndex.Of(Fraction.Of(2.0)), Meter.Create(0.8),
                        inBasin, Meter.Create(0.008));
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
                Meter.Create(originX), Meter.Zero,
                w, h, UnifiedWatershedConstants.CellSizeMeters,
                AreaM2.SquareMeters(w * h * 4.0),
                AreaM2.SquareMeters(w * h * 4.0),
                w * h,
                w / 2, h - 2,
                Meter.Create(2900.0), Meter.Create(2960.0), Meter.Create(2910.0));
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

    private float RecordVerticalPass(ResidentSubBasin b,float intervalSeconds,bool seasonal = false)
    {
        if (b.InBasinTileCount == 0u) return intervalSeconds;
        VulkanComputeDevice vk = _vk!;
        int src = b.CurrBuf;
        b.PrevBuf = src;
        int dst = 1-src;
        float duration = RecordGroundwaterPass(b,src,dst,seasonal,intervalSeconds);
        vk.BindPipeline(_plVert!);
        vk.BindDescriptorSet(b.UsVert[src, dst]!);
        ReadOnlySpan<uint> weather = stackalloc uint[] { 3 };
        vk.PushConstants(MemoryMarshal.AsBytes(weather));
        vk.Dispatch(Math.Min(b.InBasinTileCount,32768u), (b.InBasinTileCount+32767u)/32768u, 1u);
        vk.ComputeListAddBarrier();
        b.Published = null;
        b.CurrBuf = dst;
        return duration;
    }

    private void RecordBuildTileListSplit(ResidentSubBasin b)
    {
        VulkanComputeDevice vk = _vk!;
        vk.BufferClear(b.BufTileList!, 0UL, 4UL);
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

    /// <summary>Hydraulic passes dispatched for the most recent watershed minute.</summary>
    public int LastHydraulicSteps { get; private set; }

    private void AdvanceCoupledMinute(ResidentSubBasin b, byte[] forcing, int nominalSteps, LiveRoutingPacer? pacer)
    {
        var vk = _vk!;
        float minute = (float)UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
        double elapsed = 0;
        int refinement = 1;
        int planned = 0;
        LastHydraulicSteps = 0;
        pacer ??= new LiveRoutingPacer(this,0,nominalSteps,null);
        pacer.BeginBasin();
        // Round a base clock once. A requested dyadic refinement must
        // partition exactly the same physical steps as a wave refinement.
        int baseSteps = nominalSteps;
        while ((baseSteps & 1) == 0 && baseSteps / 2 >= UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute)
        {
            baseSteps /= 2;
            refinement *= 2;
        }
        try
        {
            while (elapsed < minute)
            {
                // The minute's atmospheric rates stay fixed. The GPU may
                // reject a groundwater trial and accept a shorter interval.
                float proposal = (float)Math.Min(minute / 4,minute - elapsed);
                MemoryMarshal.AsRef<GpuVertParams>(forcing.AsSpan()).DtSec = proposal;
                vk.BufferUpdate(b.BufVertParams!,0,forcing);
                vk.ComputeListBegin();
                if (elapsed == 0)
                {
                    vk.BindPipeline(_plResetMouth!);
                    vk.BindDescriptorSet(b.UsResetMouth!);
                    vk.Dispatch(1,1,1);
                    vk.ComputeListAddBarrier();
                }
                float duration = RecordVerticalPass(b,proposal);
                vk.ComputeListEnd();
                if (elapsed + duration <= elapsed || elapsed + duration > minute)
                    throw new InvalidOperationException("Groundwater clock exceeded the minute boundary.");
                int ticks = checked((int)Math.Ceiling((double)duration * baseSteps / minute) * refinement);
                int covered = checked(planned + ticks);
                if (covered > nominalSteps) pacer.Extend(covered - Math.Max(planned,nominalSteps));
                planned = covered;
                RecordBuildTileListSplit(b);
                int clockFactor = RouteWaterAndSediment(b,duration/ticks,ticks,pacer,elapsed==0);
                refinement = checked(refinement * clockFactor);
                elapsed += duration;
            }
            // Credit the total outlet volume once, including if the final
            // exchange was completely dry.
            if (b.Descriptor.OutflowCells.Length>0)
            {
                vk.ComputeListBegin();
                vk.BindPipeline(_plSweTile[2]!);
                vk.BindDescriptorSet(b.UsCredit[b.CurrBuf]!);
                vk.Dispatch(((uint)b.Descriptor.OutflowCells.Length+127u)/128u,1,1);
                vk.ComputeListEnd();
            }
            vk.SubmitAndSync();
            LastRoutingWait = pacer.WaitTime;
            LastPacedSubmissions = pacer.Submissions;
        }
        catch(Exception error)
        {
            // A partially advanced resident cannot be saved or resumed.
            // An unpublished startup candidate is freed by its own loader.
            if (_residentBasins.TryGetValue(b.Descriptor.Id,out var current) && current==b)
                _routingFault=ExceptionDispatchInfo.Capture(error);
            throw;
        }
    }

    private static (uint WgX, uint WgY) Grid1D(uint count, uint groupSize = 128u)
    {
        if (count == 0u) return (0u, 1u);
        uint groups = (count + groupSize - 1u) / groupSize;
        uint wgY = (groups + 65534u) / 65535u;
        uint wgX = (groups + wgY - 1u) / wgY;
        return (wgX, wgY);
    }

    private void Dispatch1D(uint count, uint groupSize = 128u)
    {
        if (count == 0u) return;
        var (wgX, wgY) = Grid1D(count, groupSize);
        _vk!.Dispatch(wgX, wgY, 1u);
    }

    private GpuAmrControl ReadAmrControl(ResidentSubBasin b)
    {
        GpuAmrControl ctrl = default;
        _vk!.BufferGetData(b.BufAmrCtrl!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref ctrl, 1)));
        return ctrl;
    }

    private GpuAmrControl EndListAndReadAmrControl(ResidentSubBasin b)
    {
        GpuAmrControl ctrl = default;
        _vk!.EndListAndRead(b.BufAmrCtrl!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref ctrl, 1)));
        return ctrl;
    }

    private static uint ComputeMaxK(uint localStepInMacro, uint maxClock)
    {
        if (maxClock == 0u) return 0u;
        uint ctz = (uint)BitOperations.TrailingZeroCount(localStepInMacro + 1u);
        return Math.Min(ctz, maxClock);
    }

    private static unsafe int HighestActiveClock(in GpuAmrControl ctrl, uint maxClock)
    {
        int hi = 0;
        for (int k = 1; k <= (int)maxClock; k++)
        {
            if (ctrl.ClockCounts[k] > 0u) hi = k;
        }
        return hi;
    }

    private void RecordReclassifyEval(
        ResidentSubBasin b,
        bool initMode,
        bool firstWindow,
        bool forceAllDue,
        uint currentTick,
        float checkDtSec,
        uint maxLevel,
        uint maxClock,
        uint activeTileCount = 0u,
        uint blockTicksForDt = 0u)
    {
        var vk = _vk!;
        var recSet = b.UsReclass[b.ActiveBank, b.CurrBuf]!;
        uint parentCount = (uint)b.CellCount;
        uint modeFlags = (initMode ? 1u : 0u)
            | (firstWindow ? 2u : 0u)
            | (forceAllDue ? 4u : 0u)
            | (blockTicksForDt > 0u ? 8u : 0u);
        uint dtBits = blockTicksForDt > 0u ? blockTicksForDt : BitConverter.SingleToUInt32Bits(checkDtSec);
        Span<uint> pc = stackalloc uint[] { 1u, modeFlags, currentTick, dtBits };

        // Stage 15 (stageArg=1): EvalPrep — reset eval counters & bump 8x8 block epoch
        vk.BindPipeline(_plReclass[15]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // Stage 0: parent spatial level + stats snapshot + mark active/collar 8x8 blocks
        // First initMode scans all parents once to establish drySt across the whole basin;
        // subsequent initModes scan only active+halo 16x16 tiles (BufTileList); mid-window scans reclassParents[].
        bool sparseInit = initMode && b.ParentClassInitialized && activeTileCount > 0u
            && (ulong)activeTileCount * 256UL < (ulong)parentCount;
        pc[0] = sparseInit ? 1u : 0u;
        vk.BindPipeline(_plReclass[0]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        if (initMode)
        {
            if (sparseInit)
            {
                Dispatch1D(activeTileCount * 256u, 128u);
            }
            else
            {
                Dispatch1D(parentCount, 128u);
                b.ParentClassInitialized = true;
            }
            vk.ComputeListAddBarrier();
        }
        else
        {
            vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
            vk.ComputeListAddBarrier(afterIndirect: true);
        }

        // Stage 15 (stageArg=2): pack blockDisp from blockCount & reset parentCount/superBlockCount
        pc[0] = 2u;
        vk.BindPipeline(_plReclass[15]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // On initMode, immediately refine base dt_sec & ctrl.ticks BEFORE Stage 5 selects LTS clocks
        // so dyadic wave refinement matches a directly requested finer clock bit-for-bit.
        if (initMode)
        {
            Span<uint> prepPc = stackalloc uint[] { 0u, 0u, 1u, 0u };
            vk.BindPipeline(_plSweTile[0]!);
            vk.BindDescriptorSet(b.UsSwe[b.ActiveBank, b.CurrBuf]!);
            vk.PushConstants(MemoryMarshal.AsBytes(prepPc));
            vk.Dispatch(1u, 1u, 1u);
            vk.ComputeListAddBarrier();
        }

        // Stage 1 (8x8 blocks): dry-collar admission + neighbor mobilize + Fast Variation + bank sill guard + compact reclassParents[]
        pc[0] = 0u;
        vk.BindPipeline(_plReclass[1]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBlockDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // Stage 15 (stageArg=3): pack parentDisp from parentCount
        pc[0] = 3u;
        vk.BindPipeline(_plReclass[15]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // Stage 2 (8x8 blocks): quadtree spatial merge-up (stateB -> stateA) + compact superBlocks8[]
        pc[0] = 0u;
        vk.BindPipeline(_plReclass[2]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBlockDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // Stage 15 (stageArg=4): pack superBlockDisp from superBlockCount
        pc[0] = 4u;
        vk.BindPipeline(_plReclass[15]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // Stages 3 + 4: 2:1 spatial balance (reclassParents[]) + supercell block sync (superBlocks8[])
        // 4 iterations is mathematically complete for maxLevel <= 5 (even -> ends on stateA);
        // Stage 15 (stageArg=5) zeroes balParentDisp/balSuperBlockDisp early once balChanged == 0.
        uint spatialIters = maxLevel >= 3u ? 4u : (maxLevel >= 1u ? 2u : 0u);
        for (uint it = 0u; it < spatialIters; it++)
        {
            uint parity = it & 1u;
            pc[0] = parity;
            vk.BindPipeline(_plReclass[3]!);
            vk.BindDescriptorSet(recSet);
            vk.PushConstants(MemoryMarshal.AsBytes(pc));
            vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBalParentDispOffset);
            vk.ComputeListAddBarrier(afterIndirect: maxLevel < 3u);

            if (maxLevel >= 3u)
            {
                pc[0] = parity;
                vk.BindPipeline(_plReclass[4]!);
                vk.BindDescriptorSet(recSet);
                vk.PushConstants(MemoryMarshal.AsBytes(pc));
                vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBalSuperBlockDispOffset);
                vk.ComputeListAddBarrier(afterIndirect: true);
            }

            if (it + 1u < spatialIters)
            {
                pc[0] = 5u;
                vk.BindPipeline(_plReclass[15]!);
                vk.BindDescriptorSet(recSet);
                vk.PushConstants(MemoryMarshal.AsBytes(pc));
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();
            }
        }

        // Stage 5: physical LTS clock selection using finalized spatial level L and live params.dt_sec
        pc[0] = 0u;
        vk.BindPipeline(_plReclass[5]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: maxClock > 0u);

        // Stages 6 + 7: supercell clock min-sync (superBlocks8[]) + 2:1 clock balance (reclassParents[])
        // 4 iterations is mathematically complete for maxClock <= 4 (2 for maxClock <= 2); early-exit on balChanged == 0.
        if (maxClock > 0u)
        {
            if (maxLevel >= 3u)
            {
                pc[0] = 1u; // sync stateA in-place
                vk.BindPipeline(_plReclass[6]!);
                vk.BindDescriptorSet(recSet);
                vk.PushConstants(MemoryMarshal.AsBytes(pc));
                vk.DispatchIndirect(b.BufReclassCtrl!, ReclassSuperBlockDispOffset);
                vk.ComputeListAddBarrier(afterIndirect: true);
            }

            pc[0] = 6u; // reset balParentDisp/balSuperBlockDisp & balChanged = 0
            vk.BindPipeline(_plReclass[15]!);
            vk.BindDescriptorSet(recSet);
            vk.PushConstants(MemoryMarshal.AsBytes(pc));
            vk.Dispatch(1u, 1u, 1u);
            vk.ComputeListAddBarrier();

            uint clockIters = maxClock <= 2u ? 2u : 4u;
            for (uint it = 0u; it < clockIters; it++)
            {
                uint parity = it & 1u;
                pc[0] = parity;
                vk.BindPipeline(_plReclass[7]!);
                vk.BindDescriptorSet(recSet);
                vk.PushConstants(MemoryMarshal.AsBytes(pc));
                vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBalParentDispOffset);
                vk.ComputeListAddBarrier(afterIndirect: maxLevel < 3u);

                if (maxLevel >= 3u)
                {
                    pc[0] = parity;
                    vk.BindPipeline(_plReclass[6]!);
                    vk.BindDescriptorSet(recSet);
                    vk.PushConstants(MemoryMarshal.AsBytes(pc));
                    vk.DispatchIndirect(b.BufReclassCtrl!, ReclassBalSuperBlockDispOffset);
                    vk.ComputeListAddBarrier(afterIndirect: true);
                }

                if (it + 1u < clockIters)
                {
                    pc[0] = 5u;
                    vk.BindPipeline(_plReclass[15]!);
                    vk.BindDescriptorSet(recSet);
                    vk.PushConstants(MemoryMarshal.AsBytes(pc));
                    vk.Dispatch(1u, 1u, 1u);
                    vk.ComputeListAddBarrier();
                }
            }
        }

        // Stage 14: dirty-check + totalCellsNeeded + per-L3 churn accumulation
        pc[0] = 0u;
        vk.BindPipeline(_plReclass[14]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);
    }

    private void RecordReclassifyRebuild(
        ResidentSubBasin b,
        bool initMode,
        bool firstWindow,
        uint currentTick,
        float checkDtSec,
        uint maxClock)
    {
        var vk = _vk!;
        var recSet = b.UsReclass[b.ActiveBank, b.CurrBuf]!;
        uint modeFlags = (initMode ? 1u : 0u) | (firstWindow ? 2u : 0u);
        uint dtBits = BitConverter.SingleToUInt32Bits(checkDtSec);
        Span<uint> pc = stackalloc uint[] { 0u, modeFlags, currentTick, dtBits };
        ReadOnlySpan<byte> pcBytes = MemoryMarshal.AsBytes(pc);

        // Stage 15 (stageArg=0): reset output counters
        vk.BindPipeline(_plReclass[15]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pcBytes);
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // Stage 8 (stageArg=0): count cells per clock bin, level, L0/L1 fine parents, and erodibleL0Parents
        vk.BindPipeline(_plReclass[8]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pcBytes);
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier();

        // Stage 9: prefix sums + soilDisp + nextCellDisp
        vk.BindPipeline(_plReclass[9]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pcBytes);
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        // Stage 10: allocate clock-sorted cellsNext[], pack dirNext[], scatter fineParents[], activateSupply
        vk.BindPipeline(_plReclass[10]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pcBytes);
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier();

        // Stage 11: volume-conserving transfer + halo detection
        vk.BindPipeline(_plReclass[11]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(pcBytes);
        vk.DispatchIndirect(b.BufAmrCtrl!, AmrNextCellDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // Stage 8 (stageArg=1): post-Stage-11 cleanup — clear old dirCur[] bank & retired ParentClass entries
        pc[0] = 1u;
        vk.BindPipeline(_plReclass[8]!);
        vk.BindDescriptorSet(recSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);
        pc[0] = 0u;

        if (maxClock > 0u)
        {
            // Stage 12: halo prefix sum + sweDisp[0..4]
            vk.BindPipeline(_plReclass[12]!);
            vk.BindDescriptorSet(recSet);
            vk.PushConstants(pcBytes);
            vk.Dispatch(1u, 1u, 1u);
            vk.ComputeListAddBarrier();

            // Stage 13: scatter HaloLists[0..3]
            vk.BindPipeline(_plReclass[13]!);
            vk.BindDescriptorSet(recSet);
            vk.PushConstants(pcBytes);
            vk.DispatchIndirect(b.BufAmrCtrl!, AmrNextCellDispOffset);
            vk.ComputeListAddBarrier(afterIndirect: true);
        }
    }

    private void RecordSyncToDyn(ResidentSubBasin b, uint executedTicks, uint effectiveMaxClock)
    {
        var vk = _vk!;
        var syncSet = b.UsSwe[b.ActiveBank, b.CurrBuf]!;

        // Pass 0: read active cells & ParentWork, write BufDyn[CurrBuf] & tile_active (resets activeParents = 0)
        Span<uint> pc0 = stackalloc uint[] { 0u, executedTicks, 0u, effectiveMaxClock };
        vk.BindPipeline(_plSweTile[7]!);
        vk.BindDescriptorSet(syncSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc0));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier();

        // Pass 1: race-free dry retirement in BufDir[ActiveBank] and count remaining wet parents
        Span<uint> pc1 = stackalloc uint[] { 0u, executedTicks, 1u, effectiveMaxClock };
        vk.BindPipeline(_plSweTile[7]!);
        vk.BindDescriptorSet(syncSet);
        vk.PushConstants(MemoryMarshal.AsBytes(pc1));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);

        // Pass 2 (Reclassify Stage 8 stageArg=2): reset ParentClass to drySt for every retired parent
        // so sparse initMode never sees stale non-dry ParentClass entries on re-wetted tiles.
        Span<uint> pc2 = stackalloc uint[] { 2u, 0u, executedTicks, 0u };
        vk.BindPipeline(_plReclass[8]!);
        vk.BindDescriptorSet(b.UsReclass[b.ActiveBank, b.CurrBuf]!);
        vk.PushConstants(MemoryMarshal.AsBytes(pc2));
        vk.DispatchIndirect(b.BufReclassCtrl!, ReclassParentDispOffset);
        vk.ComputeListAddBarrier(afterIndirect: true);
    }

    private unsafe int RouteWaterAndSediment(ResidentSubBasin b, float dtSec, int substeps, LiveRoutingPacer pacer, bool firstWindow)
    {
        var vk = _vk!;
        Span<uint> tileInd = stackalloc uint[4];
        vk.BufferGetData(b.BufIndirectTile!, 0UL, MemoryMarshal.AsBytes(tileInd));
        uint activeTileCount = tileInd[3];
        // No active tiles and no retained active surface cells means every hydraulic dispatch would be empty.
        if (tileInd[0] == 0u && b.ActiveCellsCount == 0)
        {
            pacer.Skip(substeps);
            return 1;
        }

        if (firstWindow)
        {
            b.UpstreamTree.Reset();
            UploadL3DueOnWorker(b);
            vk.BufferClear(b.BufL3Churn!, 0UL, 8UL * (ulong)b.L3Count);
        }
        else if (b.UpstreamTree.MarkAllEvaluated())
        {
            UploadL3DueOnWorker(b);
        }

        uint currentMaxClock = substeps < 16
            ? ((substeps & 1) != 0 ? 0u : Math.Min(4u, (uint)BitOperations.TrailingZeroCount((uint)substeps)))
            : 4u;

        var sweParams = BuildSweParams(b, dtSec, (uint)substeps);
        sweParams.MaxClock = currentMaxClock;
        vk.BufferUpdate(b.BufSweParams!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref sweParams, 1)));

        ReadOnlySpan<uint> ctrlTail = stackalloc uint[]
        {
            0u,                   // @472 DeepestBits
            0u,                   // @476 NewPeak
            (uint)substeps,       // @480 Ticks
            0u,                   // @484 TickOffset
            b.BedEpoch,           // @488 BedEpoch
            0u,                   // @492 BedRequests
            0u,                   // @496 ErodibleL0Parents
            0u,                   // @500 BedSlotsUsed
            0u,                   // @504 MaxWaveCflBits
            0u,                   // @508 DryFrontierHits
        };
        vk.BufferUpdate(b.BufAmrCtrl!, 472UL, MemoryMarshal.AsBytes(ctrlTail));

        // Initial discovery / reconciliation + pre-clock tick-0 wave check
        vk.ComputeListBegin();
        RecordReclassifyEval(b, initMode: true, firstWindow: firstWindow, forceAllDue: true,
            currentTick: 0u, checkDtSec: 0.25f, maxLevel: sweParams.MaxLevel, maxClock: currentMaxClock,
            activeTileCount: activeTileCount);
        GpuAmrControl ctrl = EndListAndReadAmrControl(b);
        if (ctrl.Ticks == uint.MaxValue)
            throw new InvalidOperationException("Hydraulic clock exceeded representable tick count.");
        if (ctrl.TotalCellsNeeded > (uint)b.CellCapacity)
            throw new InsufficientMemoryException($"Adaptive surface cells required {ctrl.TotalCellsNeeded} across {ctrl.ActiveParents} active parents, addressable {b.CellCapacity}.");
        if (b.Sparse && (int)ctrl.TotalCellsNeeded > b.CommittedCells)
            BackCells(b, (int)ctrl.TotalCellsNeeded);

        vk.ComputeListBegin();
        RecordReclassifyRebuild(b, initMode: true, firstWindow: firstWindow,
            currentTick: 0u, checkDtSec: 0.25f, maxClock: currentMaxClock);
        b.ActiveBank ^= 1;
        ctrl = EndListAndReadAmrControl(b);
        b.ActiveCellsCount = (int)ctrl.ActiveCells;
        b.BedEpoch = ctrl.BedEpoch;

        int totalHostTicks = checked((int)(ctrl.Ticks - ctrl.TickOffset));
        if (totalHostTicks > substeps)
            pacer.Extend(totalHostTicks - substeps);

        if (ctrl.ActiveCells == 0u)
        {
            pacer.Skip(totalHostTicks);
            return Math.Max(1, checked((int)(ctrl.Ticks / (uint)substeps)));
        }

        uint knownTicks = ctrl.Ticks;
        float currentDt = (float)((double)dtSec * substeps / knownTicks);
        uint activeL0Parents = ctrl.LevelCounts[0] / 16u;
        uint erodibleL0Parents = ctrl.ErodibleL0Parents;
        int knownBedUsed = (int)ctrl.BedSlotsUsed;
        int highestClk = HighestActiveClock(in ctrl, currentMaxClock);
        int syncPeriod = 1 << highestClk;
        int quarterSecTicks = Math.Max(1, (int)Math.Round(0.25 / currentDt));
        int calmCheckMult = 1;
        int checkPeriod = Math.Max(syncPeriod, ((quarterSecTicks + syncPeriod - 1) / syncPeriod) * syncPeriod);

        int executed = 0;
        Span<uint> stepPc = stackalloc uint[4];
        while (executed < totalHostTicks)
        {
            int remaining = totalHostTicks - executed;

            // Align any short tail (< syncPeriod, e.g. odd nominalSteps=961/1922) to an exact power-of-2 clock.
            if (remaining < syncPeriod)
            {
                uint tailMaxClk = (remaining & 1) != 0
                    ? 0u
                    : Math.Min(currentMaxClock, (uint)BitOperations.TrailingZeroCount((uint)remaining));
                if (tailMaxClk < currentMaxClock)
                {
                    currentMaxClock = tailMaxClk;
                    vk.BufferUpdate(b.BufSweParams!, 68UL,
                        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref currentMaxClock, 1)));

                    vk.ComputeListBegin();
                    RecordReclassifyEval(b, initMode: false, firstWindow: false, forceAllDue: true,
                        currentTick: (uint)executed, checkDtSec: 0.25f, maxLevel: sweParams.MaxLevel, maxClock: currentMaxClock);
                    ctrl = EndListAndReadAmrControl(b);
                    if (ctrl.TotalCellsNeeded > (uint)b.CellCapacity)
                        throw new InsufficientMemoryException($"Adaptive surface cells required {ctrl.TotalCellsNeeded}, addressable {b.CellCapacity}.");
                    if (b.Sparse && (int)ctrl.TotalCellsNeeded > b.CommittedCells)
                        BackCells(b, (int)ctrl.TotalCellsNeeded);

                    vk.ComputeListBegin();
                    RecordReclassifyRebuild(b, initMode: false, firstWindow: false,
                        currentTick: (uint)executed, checkDtSec: 0.25f, maxClock: currentMaxClock);
                    b.ActiveBank ^= 1;
                    ctrl = EndListAndReadAmrControl(b);
                    b.ActiveCellsCount = (int)ctrl.ActiveCells;
                    if (ctrl.ActiveCells == 0u)
                    {
                        pacer.Skip(remaining);
                        break;
                    }
                    activeL0Parents = ctrl.LevelCounts[0] / 16u;
                    erodibleL0Parents = ctrl.ErodibleL0Parents;
                    knownBedUsed = (int)ctrl.BedSlotsUsed;
                    highestClk = HighestActiveClock(in ctrl, currentMaxClock);
                    syncPeriod = 1 << highestClk;
                    calmCheckMult = 1;
                    checkPeriod = Math.Max(syncPeriod, ((quarterSecTicks + syncPeriod - 1) / syncPeriod) * syncPeriod);
                }
            }

            int blockTicks = Math.Min(remaining, checkPeriod);
            blockTicks = Math.Max(syncPeriod, (blockTicks / syncPeriod) * syncPeriod);
            if (blockTicks > remaining) blockTicks = remaining;

            long maxBlockBedNew = erodibleL0Parents == 0u
                ? 0L
                : Math.Min(5L * activeL0Parents, 5L * erodibleL0Parents * Math.Max(1L, (long)blockTicks));
            long needBedBound = (long)knownBedUsed + maxBlockBedNew;
            if (b.Sparse && b.CommittedBed < b.BedCapacity && erodibleL0Parents > 0u && needBedBound > b.CommittedBed)
            {
                int targetBed = (int)Math.Min(b.BedCapacity, needBedBound);
                // Pre-commit up to 32 MiB (524,288 slots = 2 sparse blocks) of headroom once before the block
                // so all substeps run fence-free without per-substep AdmitBed stalls.
                if ((long)targetBed - b.CommittedBed <= 524_288L)
                    BackBed(b, targetBed);
            }
            bool sparseBedNeedsCheck = b.Sparse && b.CommittedBed < b.BedCapacity && erodibleL0Parents > 0u
                && (needBedBound > b.CommittedBed);

            var sweSet = b.UsSwe[b.ActiveBank, b.CurrBuf]!;
            pacer.BeginBlock();
            vk.ComputeListBegin();
            bool listOpen = true;

            for (int local = 0; local < blockTicks; local++)
            {
                if (!listOpen)
                {
                    vk.ComputeListBegin();
                    listOpen = true;
                }

                int stepIdx = executed + local;
                uint maxK = ComputeMaxK((uint)local, (uint)highestClk);
                uint syncFlags = (local % syncPeriod) == 0 ? 1u : 0u;

                stepPc[0] = maxK;
                stepPc[1] = (uint)stepIdx;
                stepPc[2] = syncFlags;
                stepPc[3] = currentMaxClock;
                ReadOnlySpan<byte> pcBytes = MemoryMarshal.AsBytes(stepPc);
                ulong sweDispOff = (ulong)maxK * AmrSweDispStrideBytes;
                ulong soilDispOff = AmrSoilDispBaseOffset + (ulong)maxK * AmrSweDispStrideBytes;

                // Phase 0: GPU clock / wave-refinement check + bedload reset
                vk.BindPipeline(_plSweTile[0]!);
                vk.BindDescriptorSet(sweSet);
                vk.PushConstants(pcBytes);
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();

                // Phase 1: Predict
                vk.BindPipeline(_plSweTile[1]!);
                vk.BindDescriptorSet(sweSet);
                vk.PushConstants(pcBytes);
                vk.DispatchIndirect(b.BufAmrCtrl!, sweDispOff);
                vk.ComputeListAddBarrier();

                // Phase 3: Resist
                vk.BindPipeline(_plSweTile[3]!);
                vk.BindDescriptorSet(sweSet);
                vk.PushConstants(pcBytes);
                vk.DispatchIndirect(b.BufAmrCtrl!, sweDispOff);
                vk.ComputeListAddBarrier();

                // Phase 4: DonorLimit + L0 Shields Stress
                vk.BindPipeline(_plSweTile[4]!);
                vk.BindDescriptorSet(sweSet);
                vk.PushConstants(pcBytes);
                vk.DispatchIndirect(b.BufAmrCtrl!, sweDispOff);
                vk.ComputeListAddBarrier();

                // Phase 5: Continuity + Outlet Loss + Green-Ampt + Bedload Enrollment + Wave Check
                vk.BindPipeline(_plSweTile[5]!);
                vk.BindDescriptorSet(sweSet);
                vk.PushConstants(pcBytes);
                vk.DispatchIndirect(b.BufAmrCtrl!, sweDispOff);
                vk.ComputeListAddBarrier();

                // Phase 6: Race-free L0/L1 SoilReduce + Outlet ledger reduction
                vk.BindPipeline(_plSweTile[6]!);
                vk.BindDescriptorSet(sweSet);
                vk.PushConstants(pcBytes);
                vk.DispatchIndirect(b.BufAmrCtrl!, soilDispOff);
                vk.ComputeListAddBarrier(afterIndirect: erodibleL0Parents == 0u);

                if (erodibleL0Parents > 0u)
                {
                    if (sparseBedNeedsCheck)
                    {
                        AdmitBed(b, ref knownBedUsed);
                        long remBedNew = Math.Min(5L * activeL0Parents, 5L * erodibleL0Parents * Math.Max(1L, (long)(blockTicks - local)));
                        sparseBedNeedsCheck = b.CommittedBed < b.BedCapacity
                            && ((long)knownBedUsed + remBedNew > b.CommittedBed);
                    }
                    RecordBedload(b, stepPc);
                }

                bool finalStepOfBlock = (local + 1 == blockTicks);
                bool finalStepOfWindow = (stepIdx + 1 == totalHostTicks) && finalStepOfBlock;
                if (pacer.StepDue(finalStepOfWindow) && !(pacer.IsUnpaced && finalStepOfBlock))
                {
                    vk.ComputeListEnd();
                    listOpen = false;
                    vk.SubmitAndSync();
                    pacer.YieldToGraphics();
                    if ((local + 1) % syncPeriod == 0)
                        pacer.Display?.Capture(b, LastHydraulicSteps + stepIdx + 1, false);
                }
            }

            executed += blockTicks;

            // Synchronized boundary check: fuse Phase 0 wave-refinement check + live ReclassifyEval
            // + (Ctrl, L3Churn) readback into ONE GPU submission whenever more ticks remain in this window.
            bool evalFused = false;
            if (executed < totalHostTicks)
            {
                if (!listOpen)
                {
                    vk.ComputeListBegin();
                    listOpen = true;
                }
                stepPc[0] = 0u;
                stepPc[1] = (uint)executed;
                stepPc[2] = 1u;
                stepPc[3] = currentMaxClock;
                vk.BindPipeline(_plSweTile[0]!);
                vk.BindDescriptorSet(sweSet);
                vk.PushConstants(MemoryMarshal.AsBytes(stepPc));
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();

                RecordReclassifyEval(b, initMode: false, firstWindow: false, forceAllDue: false,
                    currentTick: (uint)executed, checkDtSec: 0f,
                    maxLevel: sweParams.MaxLevel, maxClock: currentMaxClock,
                    blockTicksForDt: (uint)blockTicks);
                vk.EndListAndReadPair(
                    b.BufAmrCtrl!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref ctrl, 1)),
                    b.BufL3Churn!, 0UL, MemoryMarshal.AsBytes(b.UpstreamTree.ReadbackScratch.AsSpan()));
                listOpen = false;
                evalFused = true;
            }
            else
            {
                ctrl = listOpen ? EndListAndReadAmrControl(b) : ReadAmrControl(b);
                listOpen = false;
            }
            pacer.EndBlockSynced();
            if (ctrl.Ticks == uint.MaxValue)
                throw new InvalidOperationException("Hydraulic clock exceeded representable tick count.");

            bool dtRefined = false;
            if (ctrl.Ticks > knownTicks)
            {
                knownTicks = ctrl.Ticks;
                int newTotal = checked((int)(ctrl.Ticks - ctrl.TickOffset));
                if (newTotal > totalHostTicks)
                {
                    pacer.Extend(newTotal - totalHostTicks);
                    totalHostTicks = newTotal;
                }
                currentDt = (float)((double)dtSec * substeps / knownTicks);
                quarterSecTicks = Math.Max(1, (int)Math.Round(0.25 / currentDt));
                checkPeriod = Math.Max(syncPeriod, ((quarterSecTicks + syncPeriod - 1) / syncPeriod) * syncPeriod);
                dtRefined = true;
            }

            knownBedUsed = (int)ctrl.BedSlotsUsed;

            if (executed >= totalHostTicks)
                break;

            if (!evalFused)
            {
                vk.ComputeListBegin();
                RecordReclassifyEval(b, initMode: false, firstWindow: false, forceAllDue: dtRefined,
                    currentTick: (uint)executed, checkDtSec: blockTicks * currentDt,
                    maxLevel: sweParams.MaxLevel, maxClock: currentMaxClock);
                vk.EndListAndReadPair(
                    b.BufAmrCtrl!, 0UL, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref ctrl, 1)),
                    b.BufL3Churn!, 0UL, MemoryMarshal.AsBytes(b.UpstreamTree.ReadbackScratch.AsSpan()));
            }

            uint elapsedQuarterTicks = (uint)Math.Max(1, (int)Math.Round((double)blockTicks * currentDt / 0.25));
            StepUpstreamTreeFromScratchOnWorker(b, forceAllDue: dtRefined, elapsedQuarterTicks: elapsedQuarterTicks);

            uint frontierHits = ctrl.DryFrontierHits;
            bool needRebuild = dtRefined
                || ctrl.ChangedParents != 0u
                || ctrl.UrgentChanges != 0u
                || ctrl.DryCollarWetted != 0u
                || frontierHits != 0u;

            if (needRebuild)
            {
                if (ctrl.TotalCellsNeeded > (uint)b.CellCapacity)
                    throw new InsufficientMemoryException($"Adaptive surface cells required {ctrl.TotalCellsNeeded}, addressable {b.CellCapacity}.");
                if (b.Sparse && (int)ctrl.TotalCellsNeeded > b.CommittedCells)
                    BackCells(b, (int)ctrl.TotalCellsNeeded);

                vk.ComputeListBegin();
                RecordReclassifyRebuild(b, initMode: false, firstWindow: false,
                    currentTick: (uint)executed, checkDtSec: blockTicks * currentDt, maxClock: currentMaxClock);
                b.ActiveBank ^= 1;
                ctrl = EndListAndReadAmrControl(b);
                b.ActiveCellsCount = (int)ctrl.ActiveCells;
                if (ctrl.ActiveCells == 0u)
                {
                    // Stage 10 already flushed every retiring parent back to BufDyn[CurrBuf].
                    pacer.Skip(totalHostTicks - executed);
                    break;
                }
                activeL0Parents = ctrl.LevelCounts[0] / 16u;
                erodibleL0Parents = ctrl.ErodibleL0Parents;
                knownBedUsed = (int)ctrl.BedSlotsUsed;
                highestClk = HighestActiveClock(in ctrl, currentMaxClock);
                syncPeriod = 1 << highestClk;
            }

            uint blockUnits = (uint)Math.Max(1, blockTicks / syncPeriod);
            if (highestClk == 4 && !dtRefined && frontierHits <= 16u * blockUnits)
                calmCheckMult = Math.Min(3, calmCheckMult + 1);
            else
                calmCheckMult = 1;
            int baseCheckPeriod = Math.Max(syncPeriod, ((quarterSecTicks + syncPeriod - 1) / syncPeriod) * syncPeriod);
            checkPeriod = highestClk == 4 ? baseCheckPeriod * calmCheckMult : baseCheckPeriod;
        }

        // End-of-window sync back to BufDyn[CurrBuf] & race-free dry retirement (if any cells remain active)
        if (b.ActiveCellsCount > 0)
        {
            vk.ComputeListBegin();
            RecordSyncToDyn(b, (uint)executed, currentMaxClock);
            ctrl = EndListAndReadAmrControl(b);
            b.ActiveCellsCount = ctrl.ActiveParents == 0u ? 0 : (int)ctrl.ActiveCells;
        }

        b.BedEpoch = ctrl.BedEpoch;
        LastHydraulicSteps += executed;
        int clockFactor = checked((int)(ctrl.Ticks / (uint)substeps));
        return Math.Max(1, clockFactor);
    }

    private const int OutletWords = 4 + 16 * 2; // Ledger followed by per-column (unit discharge, depth).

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

    // A fixed world lattice keeps precipitation identical at shared locations
    // across alternate partitions. Offsets stay small even in distant sectors.
    private static readonly double WeatherPitchMeters = WorldGrid.L6Meters.Meters().ToDisplayDouble();
    private static int WeatherColumns(ResidentSubBasin b) => 2+(int)Math.Ceiling((b.MaxX-b.OriginX)/WeatherPitchMeters);
    private static int WeatherRows(ResidentSubBasin b) => 2+(int)Math.Ceiling((b.MaxZ-b.OriginZ)/WeatherPitchMeters);
    private static byte[] BuildWeatherGrid(ResidentSubBasin b, RockiesWeatherModel weather,
        WorldTimeSeconds time, int anchorDay, double anchorHour, RockiesWeatherOverride? weatherOverride,
        float stepSec,uint flags)
    {
        int columns=WeatherColumns(b), rows=WeatherRows(b);
        double x0=Math.Floor(b.OriginX/WeatherPitchMeters)*WeatherPitchMeters;
        double z0=Math.Floor(b.OriginZ/WeatherPitchMeters)*WeatherPitchMeters;
        var payload = new byte[Marshal.SizeOf<GpuVertParams>()+columns*rows*32];
        var grid = MemoryMarshal.Cast<byte,float>(payload.AsSpan(Marshal.SizeOf<GpuVertParams>()));
        for(int j=0;j<rows;j++)
        for(int i=0;i<columns;i++)
        {
            var sample=SampleWeatherForcing(weather,Meter.Create(x0+i*WeatherPitchMeters),
                Meter.Create(z0+j*WeatherPitchMeters),Meter.Create(2800),time,anchorDay,anchorHour,weatherOverride,out float rh);
            var p=BuildVertParamsFromForcing(b,in sample,rh,stepSec,flags);
            int k=8*(j*columns+i);
            grid[k]=p.PrecipRateMps;
            grid[k+1]=p.TempRefC;
            grid[k+2]=p.SolarWm2;
            grid[k+3]=p.WindMps;
            grid[k+4]=p.VpdKpa;
            grid[k+5]=rh;
            if(k==0)
            {
                p.WeatherXOffset=(float)(b.OriginX-x0);
                p.WeatherZOffset=(float)(b.OriginZ-z0);
                p.WeatherColumns=columns;
                p.RelHumidityFrac=(float)WeatherPitchMeters;
                StructToBytes(p).CopyTo(payload,0);
            }
        }
        return payload;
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

    private static GpuSweAmrParams BuildSweParams(ResidentSubBasin b, float dtSec, uint nominalTicks)
    {
        uint flags = AmrFlagProtectErosion | AmrFlagBankGuard | AmrFlagDryCollar2Rings | AmrFlagUseL3Due
            | (b.Sparse ? AmrFlagSparseBed : 0u);
        return new GpuSweAmrParams
        {
            Width = (uint)b.Width,
            Height = (uint)b.Height,
            Dx = (float)UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble(),
            DtSec = dtSec,
            ManningN = (float)UnifiedWatershedConstants.ManningN.N().ToDisplayDouble(),
            KSatVertMps = (float)UnifiedWatershedConstants.KsMps.Mps().ToDisplayDouble(),
            PsiFM = (float)UnifiedWatershedConstants.PsiF.Meters().ToDisplayDouble(),
            Gravity = (float)UnifiedWatershedConstants.GravityMps2.ToDisplayDouble(),
            ThetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble(),
            DatumMeters = b.DatumMeters,
            OutletStepX = b.Descriptor.OutletStepX,
            OutletStepZ = b.Descriptor.OutletStepZ,
            ReceiverElevation = (float)(b.Descriptor.OutletControlAslMeters?.Meters().ToDisplayDouble() ?? 0),
            ControlDistance = (float)b.Descriptor.OutletControlDistanceMeters.Meters().ToDisplayDouble(),
            NominalDt = dtSec,
            NominalTicks = nominalTicks,
            MaxLevel = 5u,
            MaxClock = 4u,
            VarT = 0.002f,
            VarCGrad = 0.5f,
            EpsZ = 0.15f,
            PageCols = b.Directory.Length == 0 ? 0u : (uint)((b.Width + 26) / 27),
            L3TileCount = (uint)b.L3Count,
            Flags = flags,
            CellCapacity = (uint)b.CellCapacity,
            HaloCapacity = (uint)b.HaloCapacity,
            BedCapacity = (uint)b.BedCapacity,
            BedDonorCapacity = (uint)b.BedDonorCapacity,
            CellCount = (uint)b.CellCount,
            DirLen = (uint)b.Directory.Length,
        };
    }

    private static UnifiedCell2mDynamic ToModelDynamic(GpuDynCell c, float ice)
        => new UnifiedCell2mDynamic(
            Meter.Create(c.Swe),
            Meter.Create(c.SoilWater),
            Meter.Create(c.SurfaceDepth),
            Meter.Create(c.CumInfil),
            Fraction.Of(c.QxE),
            Fraction.Of(c.QzS),
            Meter.Create(c.CanopyStore),
            Meter.Create(c.LossAccum), Meter.Create(ice));

    private static uint PackNormShade(float nx, float nz, float shade)
    {
        int inx = Math.Clamp((int)MathF.Round(nx * 127f), -127, 127);
        int inz = Math.Clamp((int)MathF.Round(nz * 127f), -127, 127);
        uint b0 = (uint)(inx & 0xFF);
        uint b1 = (uint)(inz & 0xFF);
        uint b2 = (uint)Math.Clamp((int)MathF.Round(shade * 255f), 0, 255);
        return b0 | (b1 << 8) | (b2 << 16);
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
            throw new InvalidOperationException("No watershed is loaded in GpuWatershedCompute. Call LoadSubBasin first.");
        return _primaryBasin;
    }

    private void ThrowIfDisposed()
    {
        _routingFault?.Throw();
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
        _activeOnly = false;
        _pages.Clear();
        _editedBasins.Clear();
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
        for (int s = 0; s < 2; s++)
        {
            _vk.FreeDescriptorSet(b.UsCredit[s]);
            _vk.FreeDescriptorSet(b.UsBed[s]);
            b.UsCredit[s] = b.UsBed[s] = null;
            for (int d = 0; d < 2; d++)
            {
                _vk.FreeDescriptorSet(b.UsVert[s, d]);
                _vk.FreeDescriptorSet(b.UsSwe[s, d]);
                _vk.FreeDescriptorSet(b.UsReclass[s, d]);
                _vk.FreeDescriptorSet(b.UsLive[s, d]);
                _vk.FreeDescriptorSet(b.UsPackClip[s, d]);
                b.UsVert[s, d] = b.UsSwe[s, d] = b.UsReclass[s, d] = b.UsLive[s, d] = b.UsPackClip[s, d] = null;
            }
        }
        _vk.FreeDescriptorSet(b.UsResetInd);
        _vk.FreeDescriptorSet(b.UsBuildTiles);
        _vk.FreeDescriptorSet(b.UsResetMouth);
        b.UsResetInd = b.UsBuildTiles = b.UsResetMouth = null;

        foreach (var buffer in BasinBuffers(b)) _vk.FreeBuffer(buffer);
    }

    // Use the same ownership list for accounting and release. Every descriptor
    // set references only buffers in this list.
    private static VulkanComputeDevice.GpuBuffer?[] BasinBuffers(ResidentSubBasin b) =>
        [
            b.BufStatic, b.BufBedDelta, b.BufDyn[0], b.BufDyn[1],
            b.BufCells[0], b.BufCells[1], b.BufDir[0], b.BufDir[1],
            b.BufFluxAccum[0], b.BufFluxAccum[1], b.BufHalo, b.BufFineParents,
            b.BufParentWork, b.BufParentClass,
            b.BufBedDonor, b.BufBedGather, b.BufBedStamps, b.BufBedStrips,
            b.BufAmrCtrl, b.BufL3Churn, b.BufL3Due,
            b.BufReclassParents, b.BufReclassBlocks, b.BufReclassCtrl,
            b.BufTileFlags, b.BufTileList, b.BufIndirectTile, b.BufInBasinTiles,
            b.BufClimateAccum, b.BufDirectory, b.BufLoss, b.BufMouthOutflow, b.BufProfiles,
            b.BufVertParams, b.BufSweParams, b.BufTileParams, b.BufClipParams,
        ];

    private void CleanupAllResourcesOnWorker()
    {
        _snapshots=Array.Empty<BasinSnapshot>();
        _liveView=null;
        if (_vk == null) return;
        FreeAllBasinsOnWorker();
        _pagedClip?.Release(_vk);
        _pagedClip = null;
        _vk.FreeBuffer(_bufLive);
        _vk.FreeBuffer(_bufClipClear);
        _vk.FreePipeline(_plLive);
        _bufLive = _bufClipClear = null;
        _plLive = null;
        _vk.FreeBuffer(_bufClipmapHalf);
        _bufClipmapHalf = null;

        _vk.FreeBuffer(_groundClock);
        _vk.FreePipeline(_plVert);
        foreach (var pipeline in _plGwSeasonal) _vk.FreePipeline(pipeline);
        Array.Clear(_plGwSeasonal);
        _vk.FreePipeline(_plBuildTiles);
        foreach (var pipeline in _plSweTile) _vk.FreePipeline(pipeline);
        foreach (var pipeline in _plReclass) _vk.FreePipeline(pipeline);
        foreach (var pipeline in _plBed) _vk.FreePipeline(pipeline);
        Array.Clear(_plSweTile);
        Array.Clear(_plReclass);
        Array.Clear(_plBed);
        _vk.FreePipeline(_plResetInd);
        _vk.FreePipeline(_plResetMouth);
        _vk.FreePipeline(_plPackClip);
        _plVert = _plBuildTiles = _plResetInd = _plResetMouth = _plPackClip = null;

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
            Monitor.Pulse(_queueLock);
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
