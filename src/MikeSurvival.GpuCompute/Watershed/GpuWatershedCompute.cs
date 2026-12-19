using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Production standalone Vulkan GPU compute host (Silk.NET.Vulkan + Shaderc) for the
/// Unified 2 m Full-Watershed Hydrology Engine.
/// - Owns a dedicated background thread (<c>Watershed2m-GPU</c>) that creates and exclusively uses its
///   own <see cref="VulkanComputeDevice"/> (zero cross-thread Vulkan calls, zero GPU memory leaks, zero
///   main-thread sync stalls during live play).
/// - Supports multi-watershed GPU residency bounded by a configurable storage cap and composites all
///   overlapping resident watersheds seamlessly into the shared 512 m RGBA16F clipmap and resident physics.
/// </summary>
public sealed partial class GpuWatershedCompute : IDisposable, IUnified2mHydrologySource
{
    private volatile Action<UnifiedSubBasinId, int, int, TimeSpan>? _minuteTiming;

    /// <summary>Optional diagnostics callback timing each complete weather minute separately.</summary>
    public Action<UnifiedSubBasinId, int, int, TimeSpan>? MinuteTiming
    {
        get => _minuteTiming;
        set => _minuteTiming = value;
    }

    /// <summary>Thread-safe event reporting completed minutes at existing GPU synchronization points.</summary>
    public event Action<UnifiedSubBasinId, int, int>? RoutingBatchCompleted;

    public const int ClipmapSizePx = 256; // 256 x 256 @ 2.0 m/texel = 512 x 512 m world-locked clipmap
    public const uint DiskCacheMagic = 0x4D534757u; // "MSGW"
    public const int DiskCacheVersion = 48;
    public const long DefaultMaxResidentStorageBytes = 2_500_000_000L; // 2.5 GB GPU working set target

    private const uint InBasinFlagBit = 0x01000000u;
    private const uint OutletFlagBit = 0x02000000u;
    private const uint InBasinAndOutletFlags = InBasinFlagBit | OutletFlagBit;
    private const int DirLevelShift = 29;
    private const uint DirBaseIdMask = 0x03ffffffu;

    private const uint AdaptiveFlagBankGuard = 0x02u;
    private const uint AdaptiveFlagDryCollar2Rings = 0x04u;
    private const uint AdaptiveFlagSparseBed = 0x10u;

    private const uint OverflowFlagBedPool = 1u;
    private const uint OverflowFlagBedDonor = 2u;

    private const uint ClimateFlagAccum = 1u;
    private const uint ClimateFlagGrowing = 2u;
    private const uint ClimateFlagSummer = 4u;
    private const uint ClimateFlagDrained = 8u;

    private const ulong SurfaceFlowDispOffset = 0UL;
    private const ulong SoilDispOffset = 16UL;
    private const ulong BedDonorDispOffset = 32UL;
    private const ulong BedGatherDispOffset = 48UL;
    private const ulong ReclassParentDispOffset = 0UL;
    private const ulong ReclassBlockDispOffset = 16UL;
    private const ulong ReclassBalParentDispOffset = 48UL;
    private const ulong ReclassBalSuperBlockDispOffset = 64UL;

    private const ulong MaxPagedCpuBytes = 2UL * 1024UL * 1024UL * 1024UL;
    private const int OutletWords = 8 + 16 * 2; // Ledger, face control and per-subcell (unit discharge, depth).

    private enum GroundwaterClockStage : uint
    {
        Init = 0u,
        Advance = 1u,
    }

    private enum SurfaceFlowPhase : int
    {
        Predict = 0,
        Resist = 1,
        DonorLimitShields = 2,
        Continuity = 3,
        SoilReduce = 4,
    }

    private enum SurfaceUtilPhase : int
    {
        WaveClockPrep = 0,
        OutletCredit = 1,
        SyncToDyn = 2,
    }

    private enum ReclassEvalStage : int
    {
        EvalPrep = 0,
        Snapshot = 1,
        WetPromote = 2,
        DryCollarAndCompact = 3,
        MergeUp = 4,
        Balance2to1 = 5,
        SuperBlockSync = 6,
        DirtyCheck = 7,
    }

    private enum ReclassEvalPrepMode : uint
    {
        ResetEval = 1u,
        PackBlockDisp = 2u,
        PackParentDisp = 3u,
        PackSuperAndBalance = 4u,
        UpdateBalanceLoop = 5u,
    }

    private enum ReclassRebuildStage : int
    {
        RebuildPrep = 0,
        CountLevels = 1,
        BuildIndirect = 2,
        AllocateCells = 3,
        TransferState = 4,
    }

    private enum ReclassCleanupStage : int
    {
        CleanupOldBank = 0,
        CleanupRetiredWindowEnd = 1,
    }

    private enum BedloadPhase : int
    {
        Donor = 0,
        GatherAndExner = 1,
    }

    // Five-section layout of BufBedDelta (indexed by packed parent count N):
    //   Section 0 [0 .. N-1]                      : float mean bed elevation delta (m)
    //   Section 1 [N .. 2N-1]                     : float surface ice thickness (m)
    //   Section 2 [2N .. 3N-1]                    : uint 1-based persistent 4x4 patch slot (0 = unmodified)
    //   Section 3 [3N]                            : uint atomic count of allocated patch slots
    //   Section 4 [3N + 1 + 16*(slot-1) .. +15]   : 16 float subcell bed deltas (m) per slot >= 1
    internal static class BedDeltaLayout
    {
        public static int MeanDeltaWordIndex(int parentIndex) => parentIndex;
        public static int IceThicknessWordIndex(int cellCount, int parentIndex) => cellCount + parentIndex;
        public static int PatchSlotWordIndex(int cellCount, int parentIndex) => 2 * cellCount + parentIndex;
        public static int SlotCountByteOffset(int cellCount) => checked(12 * cellCount);
        public static long HeaderBytes(int cellCount) => 12L * cellCount + 4L;
        public static int PatchSubcellWordIndex(int cellCount, int slot, int subcellIndex)
            => 3 * cellCount + 1 + 16 * (slot - 1) + subcellIndex;
        public static long TotalBytes(int cellCount, int patchSlots) => HeaderBytes(cellCount) + 64L * patchSlots;
    }

    // 74-word per-parent display capture record written by watershed_2m_live.glsl.
    private static class LiveWindowLayout
    {
        public const int RecordWords = 74;
        public const int RecordBytes = RecordWords * 4;
        public const int DynByteOffset = 0;
        public const int SurfaceDepthByteOffset = 8;
        public const int BedMeanByteOffset = 32;
        public const int IceThicknessByteOffset = 36;
        public const int BedSubcellBaseByteOffset = 40;     // 16 floats [words 10..25]
        public const int SubcellDepthBaseByteOffset = 104;  // 16 floats [words 26..41]
        public const int SubcellFluxEBaseByteOffset = 168;  // 16 floats [words 42..57]
        public const int SubcellFluxSBaseByteOffset = 232;  // 16 floats [words 58..73]
        public const int SubcellSectionBytes = 48 * 4;
    }

    private const string ResetOutletsGlsl = @"
#version 450
layout(local_size_x = 1, local_size_y = 1, local_size_z = 1) in;
struct Outlet { uint logicalCellIdx; float volumeM3; float momentumM4PerSec; float sedimentM3; int stepX; int stepZ; float receiverElevAslMeters; float controlDistanceMeters; vec2 boundary[16]; };
layout(set = 0, binding = 0, std430) buffer OutletOutflowBuf { Outlet outlets[]; };
void main() { for(int i=0; i<outlets.length();++i){ outlets[i].volumeM3=0.0; outlets[i].momentumM4PerSec=0.0; outlets[i].sedimentM3=0.0; } }
";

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

    private sealed record BasinSnapshot(
        ResidentSubBasin Basin,
        GpuDynCell[] Data,
        byte[] BedDelta,
        WetSnapshot Wet,
        LiveWindow? Window = null,
        MappedSnapshotFile? Image = null,
        Dictionary<int, DepthEdit>? Edits = null)
    {
        public long DisplayTerrainRevision { get; init; }

        public GpuDynCell Dynamic(int parentIndex)
        {
            var cell = Image == null ? Data[parentIndex] : Image.Value<GpuDynCell>(Image.Dynamic + 32L * parentIndex);
            if (Edits != null && Edits.TryGetValue(parentIndex, out var edit))
            {
                cell.SurfaceDepth = edit.Mean;
                if (edit.Mean <= 0f)
                {
                    cell.QxE = 0f;
                    cell.QzS = 0f;
                }
            }
            return cell;
        }

        public int BedWord(int wordIndex) => Image == null
            ? BitConverter.ToInt32(BedDelta, 4 * wordIndex)
            : Image.Value<int>(Image.Bed + 4L * wordIndex);

        public float BedFloat(int wordIndex) => BitConverter.Int32BitsToSingle(BedWord(wordIndex));

        public float BedMeanMeters(int parentIndex) => BedFloat(BedDeltaLayout.MeanDeltaWordIndex(parentIndex));

        public float IceThicknessMeters(int parentIndex) => BedFloat(BedDeltaLayout.IceThicknessWordIndex(Basin.CellCount, parentIndex));

        public int BedPatchSlot(int parentIndex) => BedWord(BedDeltaLayout.PatchSlotWordIndex(Basin.CellCount, parentIndex));

        public float BedPatchSubcellMeters(int slot, int subcellIndex)
            => slot == 0 ? 0f : BedFloat(BedDeltaLayout.PatchSubcellWordIndex(Basin.CellCount, slot, subcellIndex));

        public uint Dir(int parentIndex) => Image == null
            ? Wet.Dir[parentIndex]
            : Image.Value<uint>(Image.Dir + 4L * parentIndex);

        public GpuAdaptiveSurfaceCell Cell(int cellId) => Image == null
            ? Wet.Cell(cellId)
            : Image.Value<GpuAdaptiveSurfaceCell>(Image.Cells + (long)AdaptiveCellBytes * (cellId - 1));
    }

    private sealed class TerrainStamp
    {
        public long Revision;
        private ConcurrentDictionary<int, float>? _originalElevations;

        // One worker edits the shared statics. Publish _originalElevations with release/acquire
        // semantics so concurrent display readers never observe a partially initialized dictionary.
        public void BeforeSolidEdit(int index, float elevation)
        {
            Interlocked.Increment(ref Revision);
            ConcurrentDictionary<int, float>? map = Volatile.Read(ref _originalElevations);
            if (map == null)
            {
                var created = new ConcurrentDictionary<int, float>();
                map = Interlocked.CompareExchange(ref _originalElevations, created, null) ?? created;
            }
            map.TryAdd(index, elevation);
        }

        public double SolidChangeMeters(int index, float elevation)
        {
            ConcurrentDictionary<int, float>? map = Volatile.Read(ref _originalElevations);
            return map != null && map.TryGetValue(index, out float original)
                ? (double)elevation - original
                : 0.0;
        }
    }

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
        public int CellCapacity, BedCapacity, BedDonorCapacity;
        public int CommittedCells, CommittedBed;
        public int ActiveCellsCount;
        public bool CellsZeroSlotInitialized;
        public bool ParentClassInitialized;
        public uint BedEpoch;
        public bool Sparse;
        public int TilesX;
        public int TilesZ;
        public int TileCount;
        public uint InBasinTileCount;
        public byte[] InBasinTileFlagsBytes = null!;
        public int CurrBuf;
        public int PrevBuf = 1;
        public long VramBytes;
        public ulong HostFallbackBytes;
        public long TotalStorageBytes => VramBytes + (long)HostFallbackBytes;
        public long LastUsedSeq;
        public long LastCanonicalMinute;

        public VulkanComputeDevice.GpuBuffer? BufStatic;
        public int TerrainStride;
        public VulkanComputeDevice.GpuBuffer? BufBedDelta;
        public readonly VulkanComputeDevice.GpuBuffer?[] BufDyn = new VulkanComputeDevice.GpuBuffer?[2];
        public readonly VulkanComputeDevice.GpuBuffer?[] BufCells = new VulkanComputeDevice.GpuBuffer?[2];
        public readonly VulkanComputeDevice.GpuBuffer?[] BufCellDirectory = new VulkanComputeDevice.GpuBuffer?[2];
        public VulkanComputeDevice.GpuBuffer? BufFineParents;
        public VulkanComputeDevice.GpuBuffer? BufParentWork, BufParentClass;
        public VulkanComputeDevice.GpuBuffer? BufBedDonor, BufBedGather, BufBedStamps, BufBedStrips;
        public VulkanComputeDevice.GpuBuffer? BufAdaptiveCtrl;
        public VulkanComputeDevice.GpuBuffer? BufReclassParents, BufReclassBlocks, BufReclassCtrl;
        public VulkanComputeDevice.GpuBuffer? BufTileFlags, BufTileList, BufInBasinTiles;
        public VulkanComputeDevice.GpuBuffer? BufClimateAccum, BufDirectory, BufLoss, BufOutletOutflow;
        public VulkanComputeDevice.GpuBuffer? BufVertParams, BufSurfaceFlowParams, BufTileParams, BufClipParams;

        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] DescriptorSetVertical = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];
        public VulkanComputeDevice.GpuDescriptorSet? DescriptorSetBuildTiles, DescriptorSetResetOutlets;
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] DescriptorSetSurfaceFlow = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[] DescriptorSetBedload = new VulkanComputeDevice.GpuDescriptorSet?[2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] DescriptorSetReclassify = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] DescriptorSetLive = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] DescriptorSetPackClipmap = new VulkanComputeDevice.GpuDescriptorSet?[2, 2];

        public VulkanComputeDevice.GpuDescriptorSet VerticalDescriptor(int srcDyn, int dstDyn) => DescriptorSetVertical[srcDyn, dstDyn]!;
        public VulkanComputeDevice.GpuDescriptorSet SurfaceFlowDescriptor(int bank, int currDyn) => DescriptorSetSurfaceFlow[bank, currDyn]!;
        public VulkanComputeDevice.GpuDescriptorSet ReclassifyDescriptor(int bank, int currDyn) => DescriptorSetReclassify[bank, currDyn]!;
        public VulkanComputeDevice.GpuDescriptorSet LiveDescriptor(int bank, int currDyn) => DescriptorSetLive[bank, currDyn]!;
        public VulkanComputeDevice.GpuDescriptorSet PackClipmapDescriptor(int bank, int prevDyn) => DescriptorSetPackClipmap[bank, prevDyn]!;
        public VulkanComputeDevice.GpuDescriptorSet BedloadDescriptor(int bank) => DescriptorSetBedload[bank]!;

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
        public float ElevAslMeters;
        public float RegolithDepthMeters;
        public uint PackedNormShade;
        public uint PackedBioFlags;
        public float D50Meters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuDynCell
    {
        public float SnowWaterEquivMeters;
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

    // Exact 144 B mirror of GLSL VertParamsBuf header in watershed_vert_common.glsl (16 B aligned before weather_nodes[]).
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuVertParams
    {
        public uint Width;                     // @0
        public uint Height;                    // @4
        public float DxMeters;                 // @8
        public float DtSeconds;                // @12
        public float PrecipRateMps;            // @16
        public float TempRefC;                 // @20
        public float RefElevAslMeters;         // @24
        public float SolarWm2;                 // @28
        public float SunDirX;                  // @32
        public float SunDirY;                  // @36
        public float SunDirZ;                  // @40
        public float WindMps;                  // @44
        public float VpdKpa;                   // @48
        public float KSatVertMps;              // @52
        public float KSatLatMps;               // @56
        public float PsiFMeters;               // @60
        public float ThetaE;                   // @64
        public float SFc;                      // @68
        public float SWp;                      // @72
        public float LapseCPerMeter;           // @76
        public float HockTMpsPerC;             // @80
        public float HockRadMpsPerCWm2;        // @84
        public float PtAlpha;                  // @88
        public float RelHumidityFrac;          // @92
        public float HoodSublBaseMpsPerKpa;    // @96
        public float CanStorePerLaiMeters;     // @100
        public float HoodSublWindCoeff;        // @104
        public float HoodSublMaxRateMps;       // @108
        public float WeatherGridPitchMeters;   // @112
        public float WeatherXOffsetMeters;     // @116
        public float WeatherZOffsetMeters;     // @120
        public float WeatherColumns;           // @124
        public float ManningN;                 // @128
        public float GravityMps2;              // @132
        public uint ClimateModeFlags;          // @136
        public uint InBasinTileCount;          // @140 (total = 144 bytes)
    }

    // Exact 32 B mirror of GLSL GroundTime in watershed_vert_common.glsl.
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuGroundClock
    {
        public uint GxDispatch;
        public uint GyDispatch;
        public uint GzDispatch;
        public uint PeakBits;
        public float SecondsLeft;
        public float Substep;
        public uint Steps;
        public uint Invalid;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuAdaptiveSurfaceCell
    {
        public float GeomX, GeomY, GeomZ, GeomW; // zBed_rel_datum_m, h_m, carry_m, shieldsExcess
        public uint FluxX, FluxY, FluxZ, FluxW;  // bit-packed FP32: qxE, qzS, qW_mix, qN_mix
        public float PredX, PredY, PredZ, PredW; // Predict->Resist fluxes; Continuity->SoilReduce (soilTake, outletDh, outletMom, -)
        public uint MetaX, MetaY, MetaZ, MetaW;  // fx15|(fz15<<15), logicalParentIdx, packedMetaZ, donorSlot
    }

    // Exact 24 B mirror of GLSL ParentWork (3 x vec2, 8 B aligned in std430).
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuParentWork
    {
        public float SoilWater;
        public float CumInfil;
        public float SoilCarryX;
        public float SoilCarryY;
        public float Supply;
        public float SurfaceDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuParentClass
    {
        public uint StateA;
        public uint StateB;
        public float MaxDepthMeters;
        public float MaxIncidentFluxM2ps;
    }

    // Exact 176 B mirror of GLSL AdaptiveControl in watershed_amr_common.glsl.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct GpuAdaptiveControl
    {
        public fixed uint SurfaceFlowDisp[4];   // @0  (uvec4, 16 B)
        public fixed uint SoilDisp[4];          // @16 (uvec4, 16 B)
        public fixed uint BedDonorDisp[4];      // @32 (uvec4, 16 B)
        public fixed uint BedGatherDisp[4];     // @48 (uvec4, 16 B)
        public uint CellCursor;                 // @64
        public uint FineParentCount;            // @68
        public uint FineParentCursor;           // @72
        public uint Pad76;                      // @76
        public fixed uint LevelCounts[6];       // @80 (24 B)
        public uint ActiveCells;                // @104
        public uint TotalCellsNeeded;           // @108
        public uint BedDonorCount;              // @112
        public uint BedGatherCount;             // @116
        public uint ActiveParents;              // @120
        public uint ChangedParents;             // @124
        public uint Pad128;                     // @128
        public uint DryCollarWetted;            // @132
        public uint DeepestBits;                // @136
        public uint NewPeak;                    // @140
        public uint Ticks;                      // @144
        public uint TickOffset;                 // @148
        public uint BedEpoch;                   // @152
        public uint BedRequests;                // @156
        public uint ErodibleHalfMeterParents;   // @160
        public uint BedSlotsUsed;               // @164
        public uint OverflowFlags;              // @168
        public uint DryFrontierHits;            // @172 (total = 176 bytes)
    }

    // Exact 112 B mirror of GLSL ReclassControl in watershed_amr_common.glsl.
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

    // Exact 80 B mirror of GLSL SurfaceFlowParams in watershed_amr_common.glsl.
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuAdaptiveSurfaceFlowParams
    {
        public uint Width;                    // @0
        public uint Height;                   // @4
        public float DxMeters;                // @8
        public float DtSeconds;               // @12
        public float ManningN;                // @16
        public float KSatVertMps;             // @20
        public float PsiFMeters;              // @24
        public float GravityMps2;             // @28
        public float ThetaE;                  // @32
        public float DatumAslMeters;          // @36
        public float NominalDtSeconds;        // @40
        public uint NominalTicks;             // @44
        public uint MaxLevel;                 // @48
        public float FlowRefineThreshold;     // @52
        public float DepthGradWeightMps;      // @56
        public float MergePlaneTolMeters;     // @60
        public uint Flags;                    // @64
        public uint CellCapacity;             // @68
        public uint BedDonorCapacity;         // @72
        public uint CellCount;                // @76 (total = 80 bytes)
    }

    // Exact 52 B mirror of GLSL ClipParamsBuf in watershed_2m_pack_clipmap.glsl.
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuClipParams
    {
        public uint GridWidth;
        public uint GridHeight;
        public int OriginCellX;
        public int OriginCellZ;
        public uint ClipSize;
        public float InterpAlpha;
        public float InvSnowDensity;
        public float ThetaE;
        public int West, North, East, South;
        public uint UseLiveRoutingCells;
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

    public struct CoalescedLiveRequest
    {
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

    private readonly record struct SeasonalStart(
        RockiesWeatherModel Weather,
        int StartDayOfYear,
        int TargetDayOfYear,
        double TargetHourOfDay,
        double WorldTimeSeconds,
        bool RunStage2 = true);

    private sealed record PreparedWatershed(
        UnifiedSubBasinDescriptor Descriptor,
        GpuStaticCell[] Statics,
        GpuDynCell[]? Dynamics,
        byte[] TileFlags,
        uint[] Profiles,
        byte[]? Bed,
        int[] Directory);

    private struct Sample
    {
        public bool UsesWetGrid;
        public float Ice, Snow, Saturation, Depth, Speed, X, Z, Qx, Qz, BedDelta;
        public double Stage, BedAslMeters, WetWeight;
    }

    private static readonly byte[] s_clipmapSentinelClearBytes = BuildClipmapSentinelBytes();
    // A fixed world lattice keeps precipitation identical at shared locations
    // across alternate partitions. Offsets stay small even in distant sectors.
    private static readonly double WeatherPitchMeters = WorldGrid.L6Meters.Meters().ToDisplayDouble();

    private static byte[] BuildClipmapSentinelBytes()
    {
        // IEEE-754 binary16 -1.0f = 0xBC00 (little-endian: 0x00, 0xBC), G/B/A = 0.0f.
        // Marks uncovered clipmap texels so terrain shaders fall back to u_snow_lut_tex without erasing winter snow.
        var bytes = new byte[ClipmapSizePx * ClipmapSizePx * 8];
        for (int i = 0; i < bytes.Length; i += 8)
            bytes[i + 1] = 0xBC;
        return bytes;
    }

    // Dedicated GPU worker thread & prioritized queues synchronized with _disposed and _wakeEvent under _queueLock.
    private readonly Thread _gpuThread;
    private readonly ManualResetEventSlim _initReady = new(false);
    private readonly ManualResetEventSlim _wakeEvent = new(false);
    private readonly object _queueLock = new();
    private readonly Queue<SyncWorkItem> _syncQueue = new();
    private bool _hasPendingLiveRequest;
    private CoalescedLiveRequest _pendingLiveRequest;
    private Action<CoalescedLiveRequest>? _pendingLiveHandler;
    private ExceptionDispatchInfo? _initError;
    private volatile ExceptionDispatchInfo? _backgroundFault;
    private volatile ExceptionDispatchInfo? _routingFault;
    private int _disposed;

    // Exclusive to Watershed2m-GPU thread.
    private VulkanComputeDevice? _vk;
    private VulkanComputeDevice.GpuComputePipeline? _pipelineVerticalWeather;
    private VulkanComputeDevice.GpuComputePipeline? _pipelineGwClock;
    private VulkanComputeDevice.GpuComputePipeline? _pipelineGwExplicit;
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _pipelineGwSeasonal = new VulkanComputeDevice.GpuComputePipeline?[2];
    private VulkanComputeDevice.GpuComputePipeline? _pipelineBuildTiles;
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _pipelineSurfaceFlow = new VulkanComputeDevice.GpuComputePipeline?[5];
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _pipelineSurfaceUtils = new VulkanComputeDevice.GpuComputePipeline?[3];
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _pipelineReclassEval = new VulkanComputeDevice.GpuComputePipeline?[8];
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _pipelineReclassRebuild = new VulkanComputeDevice.GpuComputePipeline?[5];
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _pipelineReclassCleanup = new VulkanComputeDevice.GpuComputePipeline?[2];
    private readonly VulkanComputeDevice.GpuComputePipeline?[] _pipelineBedload = new VulkanComputeDevice.GpuComputePipeline?[2];
    private VulkanComputeDevice.GpuComputePipeline? _pipelineResetOutlets;
    private VulkanComputeDevice.GpuComputePipeline? _pipelinePackClipmap;
    private VulkanComputeDevice.GpuBuffer? _bufClipmapHalf;
    private VulkanComputeDevice.GpuBuffer? _bufClipClear;
    private long _sharedStagingVramBytes;

    private readonly Dictionary<UnifiedSubBasinId, ResidentSubBasin> _residentBasins = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinId, byte> _residentIdSet = new();
    private ResidentSubBasin? _primaryBasin;
    private bool _activeOnly;
    private long _publishedMinute = -1;
    private bool _unpublishedTerrainInput;

    // Spill complete states across the GPU memory boundary. CPU memory is storage only.
    private long _pageSeq;
    private readonly Dictionary<UnifiedSubBasinId, (BasinSnapshot State, byte[] Tiles, byte[] Loss)> _pages = new();
    private readonly HashSet<UnifiedSubBasinId> _editedBasins = new();

    // Cross-thread published read-only state (atomically swapped by worker, read lock-free by main thread).
    private sealed record PrimaryPublication(
        ResidentSubBasin? Basin,
        UnifiedSubBasinDescriptor? Descriptor,
        UnifiedCell2mClimateSummary[]? ClimateSummary);

    private volatile PrimaryPublication? _publishedPrimary;
    private volatile BasinSnapshot[] _snapshots = Array.Empty<BasinSnapshot>();
    private volatile LiveClipmapSnapshot? _latestClipmapSnapshot;
    private long _clipmapRevisionCounter;
    private long _lastConsumedClipmapRevision;
    private long _allocatedVramBytes;
    private int _residentCount;
    private int _primaryTotalTileCount;

    private void PublishPrimary(ResidentSubBasin? basin, UnifiedCell2mClimateSummary[]? climateSummary = null)
    {
        _primaryBasin = basin;
        _publishedPrimary = basin == null ? null : new PrimaryPublication(basin, basin.Descriptor, climateSummary);
    }

    private void ClearPublishedClimateSummary()
    {
        if (_publishedPrimary is { ClimateSummary: not null } pub)
            _publishedPrimary = pub with { ClimateSummary = null };
    }

    public int TotalTileCount => Volatile.Read(ref _primaryTotalTileCount);
    public bool HasLoadedBasin => Volatile.Read(ref _residentCount) > 0 && _publishedPrimary?.Descriptor != null;
    public int ResidentSubBasinCount => Volatile.Read(ref _residentCount);
    public UnifiedSubBasinDescriptor? ActiveDescriptor => _publishedPrimary?.Descriptor;
    public long AllocatedVramBytes => Volatile.Read(ref _allocatedVramBytes);
    public string DeviceName { get; private set; } = "";
    /// <summary>Hydraulic passes dispatched for the most recent watershed minute.</summary>
    public int LastHydraulicSteps { get; private set; }

    private readonly WatershedGpuBudget? _budget;

    public GpuWatershedCompute() : this(null) { }

    public GpuWatershedCompute(WatershedGpuBudget? budget)
    {
        _budget = budget;
        _gpuThread = new Thread(GpuWorkerLoop)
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

    private static int LossBytes(int cells) => checked(4 * ((cells + 1) / 2));

    private static byte[] ToBytes<T>(T[] arr) where T : unmanaged
        => MemoryMarshal.AsBytes(arr.AsSpan()).ToArray();

    private static T[] FromBytes<T>(byte[] bytes) where T : unmanaged
    {
        int count = bytes.Length / Marshal.SizeOf<T>();
        var result = new T[count];
        MemoryMarshal.Cast<byte, T>(bytes.AsSpan()).CopyTo(result);
        return result;
    }
}
