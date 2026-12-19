using System;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>Named GPU pass identifiers for <c>stageb_basin_step.glsl</c> (exact values mirrored in <c>stageb_common.glsl</c>).</summary>
internal enum StageBPass : uint
{
    ProduceMaterial = 0u,
    CreepLegacy = 1u,
    FillInit = 5u,
    FillSweep = 6u,
    FlowInit = 7u,
    FlowSweep = 8u,
    DistributePower = 9u,
    SedimentSweep = 10u,
    IncisionInit = 11u,
    IncisionSweep = 12u,
    CommitIncision = 13u,
    CrossSection = 14u,
    AllocatePatch = 15u,
    ReconcileColumns = 16u,
    NormalDepth = 17u,
    SedimentInit = 20u,
    SettleSediment = 21u,
    SurveyFreeFace = 22u,
    ClastJournal = 23u,
    GravityInit = 24u,
    GravityRelax = 25u,
    PrepareGravity = 26u,
    PrepareSweep = 27u,
}

/// <summary>Named sub-pass identifiers for <c>stageb_creep.glsl</c>.</summary>
internal enum StageBCreepPass : uint
{
    FaceXEven = 0u,
    FaceXOdd = 1u,
    FaceZEven = 2u,
    FaceZOdd = 3u,
    InteriorMin = 4u,
    MapChunks = 8u,
}

/// <summary>Named word indices into the Stage B statistics and boundary-control SSBO (<c>SBuf</c>).</summary>
internal static class StageBStatIndex
{
    // Slots 0 and 1 double-buffer the gravity-relaxation active cell count (bank = epoch & 1);
    // sweeps also read slot 0 as ChangeCount, and both slots are cleared together before sweeps/gravity.
    internal const int ChangeCount = 0;
    internal const int GravityActiveCountOdd = 1;
    internal const int CoarsePairTransfers = 2;
    internal const int SingleOutletIncision = 4;
    internal const int AllocatedColumnChunks = 5;
    internal const int CoarseInterfaceTransfers = 6;
    internal const int EqualResolutionTransfers = 7;
    internal const int MixedResolutionTransfers = 8;
    internal const int MaxVolumeErrorM3 = 9;
    internal const int MaxParentErrorMeters = 10;
    internal const int NegativeStoreFlags = 11;
    internal const int OutletControlCount = 12;
    internal const int ErosionSteps = 13;
    internal const int SingleOutletDischarge = 14;
    internal const int MaxFluvialUndershoot = 15;
    internal const int ExportSeriesStart = 16;

    // Offsets within each competing-outlet control record (stride = 7 + 2 * ErosionSteps).
    internal const int ControlLogicalCellOffset = 0;
    internal const int ControlAxisOffset = 1;
    internal const int ControlHeadOffset = 2;
    internal const int ControlDistanceOffset = 3;
    internal const int ControlShareOffset = 4;
    internal const int ControlDischargeOffset = 5;
    internal const int ControlIncisionOffset = 6;
    internal const int ControlExportSeriesOffset = 7;
}

/// <summary>Named word indices into <c>PrepCfgBuf</c> (<c>stageb_basin_prepare.glsl</c>).</summary>
internal static class StageBPrepConfigIndex
{
    internal const int Width = 0;
    internal const int Height = 1;
    internal const int TotalPackedCells = 2;
    internal const int TilesX = 3;
    internal const int PatchWidth = 4;
    internal const int PatchHeight = 5;
    internal const int RibOffset = 6;
    internal const int RibCount = 7;
    internal const int FaultOffset = 8;
    internal const int FaultCount = 9;
    internal const int VoronoiSeed = 10;
    internal const int CellSpacingMeters = 12;
    internal const int InvResampleSpacing = 14;
    internal const int PatchOriginFloorX = 15;
    internal const int PatchOriginFracX = 16;
    internal const int PatchOriginFloorZ = 17;
    internal const int PatchOriginFracZ = 18;
    internal const int RefOffsetMeters = 20;
    internal const int RefHighMeters = 21;
    internal const int MinElevRelMeters = 22;
    internal const int InitialMobileDepthMeters = 23;
    internal const int InitialGrainDiameterMeters = 24;
    internal const int BaseJointPhaseRad = 25;
    internal const int NoiseLatticeBase = 64;
    internal const int GradDirXBase = 96;
    internal const int GradDirZBase = 112;
    internal const int StrikeCos = 128;
    internal const int StrikeSin = 129;
    internal const int PanelOriginU = 130;
    internal const int PanelOriginV = 131;
    internal const int PanelPitchMeters = 132;
    internal const int JointTransectRange = 133;
    internal const int JointTableStart = 136;
}

/// <summary>
/// Centralized Stage B GPU buffer layout constants, bit-packing helpers, and parity invariants
/// mirrored verbatim in <c>Shaders/stageb_common.glsl</c>.
/// </summary>
internal static class StageBLayout
{
    internal const int FloatFields = 22;
    internal const int PlanesPerBank = 11;
    internal const int UintFields = 2;
    internal const int TileSize = 16;
    internal const int TileCellCount = TileSize * TileSize;
    internal const int ColumnPageBytes = 64 * 1024 * 1024;
    internal const ulong ColumnChunkBytes = 256UL;
    internal const uint MaxWorkgroupsPerAxis = 65535u;
    internal const uint CreepInteriorMax = 8u;
    internal const int ErosionSteps = StageBPhysicsConstants.ErosionSteps;
    internal const int SegmentStrideFloats = 16;

    // Persistent float field indices (Bank 0, 0..10) & key transient indices (Bank 1, 11..21).
    internal const int FieldBedrockMeters = 0;
    internal const int FieldRegolithDepthMeters = 1;
    internal const int FieldSurfaceMeters = 2;
    internal const int FieldRetreatProgressMeters = 3;
    internal const int FieldJointSpacingLog2 = 4;
    internal const int FieldBedrockErodibility = 5;
    internal const int FieldRockWeakness = 6;
    internal const int FieldGrainD50Meters = 7;
    internal const int FieldDischargeM3PerSec = 8;
    internal const int FieldSedimentExportM3 = 12;
    internal const int FieldStageMeters = 13;
    internal const int FieldSlopeGrade = 15;
    internal const int FieldMobilityFrac = 18;

    // Cell flags in U[U_FLAGS].
    internal const uint FlagInBasin = 1u;
    internal const uint FlagActiveHalo = 2u;
    internal const uint FlagOutletCell = 8u;
    internal const uint FlagFinePatch8x8 = 32u;
    internal const int ColumnChunkShift = 6;

    // TileMeta flags & packed base mask.
    internal const uint TileHasHalo = 1u;
    internal const uint TileHasInBasin = 4u;
    internal const uint TileBaseMask = 0xFFFFFF00u;

    // Boundary ledger sizing.
    internal const int BoundaryCommandWord = (StageBStatIndex.ExportSeriesStart + 2 * ErosionSteps + 3) & ~3;
    internal const int FirstControlWord = BoundaryCommandWord + 5;
    internal const int ControlRecordStride = StageBStatIndex.ControlExportSeriesOffset + 2 * ErosionSteps;

    internal static readonly int[] Dx8 = [1, 1, 0, -1, -1, -1, 0, 1];
    internal static readonly int[] Dz8 = [0, 1, 1, 1, 0, -1, -1, -1];
    internal static readonly float[] GradDirX = BuildGradientDirections(isSin: false);
    internal static readonly float[] GradDirZ = BuildGradientDirections(isSin: true);

    static StageBLayout()
    {
        // Global checkerboard parity in hillslope creep and gravity relaxation derives cell parity
        // from L3 origin coordinates (originL3 & 1). This holds across L3 page boundaries only when
        // the number of 2 m cells per L3 axis (27) is odd.
        if ((StageBL3Container.SideL0 & 1) == 0)
            throw new InvalidOperationException(
                $"Stage B global parity alignment requires an odd L0-per-L3 cell count, found {StageBL3Container.SideL0}.");
    }

    internal static int BoundaryWords(int outletCount)
        => checked(FirstControlWord + (outletCount > 1 ? outletCount * ControlRecordStride : 0));

    internal static uint EncodeTileDirectoryEntry(int packedCellBase, uint tileFlags)
        => checked((uint)packedCellBase) | tileFlags;

    internal static int DecodeTileBase(uint tileMetaEntry)
        => (int)(tileMetaEntry & TileBaseMask);

    internal static bool HasColumns(uint cellFlags)
        => (cellFlags >> ColumnChunkShift) != 0u;

    internal static int DecodeColumnSide(uint cellFlags)
        => !HasColumns(cellFlags) ? 1 : (cellFlags & FlagFinePatch8x8) == 0u ? 4 : 8;

    internal static long DecodeColumnByteOffset(uint cellFlags)
        => ((cellFlags >> ColumnChunkShift) - 1L) * (long)ColumnChunkBytes;

    internal static void SetUInt(uint[] config, int index, uint value) => config[index] = value;
    internal static void SetInt(uint[] config, int index, int value) => config[index] = unchecked((uint)value);
    internal static void SetFloat(uint[] config, int index, double value)
        => config[index] = BitConverter.SingleToUInt32Bits((float)value);

    internal static void PopulateMaterialConfig(uint[] config)
    {
        SetFloat(config, StageBPrepConfigIndex.InitialMobileDepthMeters,
            StageBPhysicsConstants.InitialMobileDepthMeters.Meters().ToDisplayDouble());
        SetFloat(config, StageBPrepConfigIndex.InitialGrainDiameterMeters,
            StageBPhysicsConstants.InitialGrainDiameterMeters.Meters().ToDisplayDouble());
    }

    private static float[] BuildGradientDirections(bool isSin)
    {
        var dirs = new float[16];
        double stepRadians = 2.0 * Math.PI / 16.0;
        for (int i = 0; i < 16; i++)
            dirs[i] = (float)(isSin ? Math.Sin(stepRadians * i) : Math.Cos(stepRadians * i));
        return dirs;
    }
}
