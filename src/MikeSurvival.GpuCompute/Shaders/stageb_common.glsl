// Shared Stage B GPU layout, constants, bit-packing helpers, and physics utilities.
// Expanded via EmbeddedShaders (`// @stageb_common`).

// Persistent float field indices (Bank 0, F[field * total + packedCell], indices 0..10).
// Must match StageBLayout.cs verbatim.
#define F_ZBED             0u
#define F_HREG             1u
#define F_ZSURF            2u
#define F_RETREAT_PROGRESS 3u
#define F_JOINTS           4u
#define F_ERODF            5u
#define F_ROCK_WEAKNESS    6u
#define F_D50              7u
#define F_Q                8u
#define F_WSUM             9u
#define F_WSUM_LO          10u

// Uint field indices (U[field * total + packedCell]).
#define U_FLAGS 0u
#define U_ROUTE 1u

// Cell flags in U[U_FLAGS].
#define FLAG_IN_BASIN           1u
#define FLAG_ACTIVE_HALO        2u
#define FLAG_OUTLET_CELL        8u
#define FLAG_FINE_PATCH_8X8     32u
#define FLAG_COLUMN_CHUNK_SHIFT 6u

// Route-word auxiliary bit (bits 0..7 = steepest axis, 8..15 = outflow mask, 16 = flat flag).
#define ROUTE_FLAG_NEW_PATCH (1u << 17u)

// TileMeta flags & packed tile-base mask.
#define TILE_HAS_HALO    1u
#define TILE_HAS_INBASIN 4u
#define TILE_BASE_MASK   0xFFFFFF00u

uint tileBase(uint tileMetaEntry) { return tileMetaEntry & TILE_BASE_MASK; }
bool hasColumns(uint flags) { return (flags >> FLAG_COLUMN_CHUNK_SHIFT) != 0u; }
uint columnChunkIndex(uint flags) { return (flags >> FLAG_COLUMN_CHUNK_SHIFT) - 1u; }
uint firstColumn(uint flags) { return columnChunkIndex(flags) * 16u; }
uint sideCount(uint flags) { return (flags & FLAG_FINE_PATCH_8X8) != 0u ? 8u : 4u; }
uint resolution(uint flags) { return hasColumns(flags) ? sideCount(flags) : 1u; }
uint encodeColumnPatchFlags(uint chunk, bool fine8x8)
{
    return ((chunk + 1u) << FLAG_COLUMN_CHUNK_SHIFT) | (fine8x8 ? FLAG_FINE_PATCH_8X8 : 0u);
}

#ifndef STAGEB_PREPARE_SHADER

// Transient float bank X[(field - 11u) * total + packedCell], 11 physical slots (indices 11..21).
//
// Verified non-overlapping transient plane lifetime table across each erosion epoch:
//   Slot  Index  Canonical Name   Aliases & Live Phases
//   ----  -----  --------------   ---------------------------------------------------------------------
//    0     11    F_FILLED         Fill/Network (Pass 5..7); Gravity active list bank 0 (Pass 24..25)
//    1     12    F_SEDE           Weathering broken panel (Pass 0 -> Pass 23); Commit sediment source
//                                 (Pass 13 -> Pass 10); Gravity active list bank 1 (Pass 24..25)
//    2     13    F_MOMENT         F_STAGE: Hydraulics stage (Pass 14 -> Pass 23);
//                                 F_MOMENT: Commit grain log-moment (Pass 13 -> Pass 10)
//    3     14    F_IN             F_DEPTH: Free-face grade (Pass 22->0); Hydraulics depth (Pass 17->9);
//                                 F_LOSS_ROCK: Bed rock loss (Pass 11..13 -> Pass 23 fluvial plucking);
//                                 F_IN: Incoming sediment volume (Pass 20..21)
//    4     15    F_IN_MOMENT      F_GRADE: Slope grade (Pass 7 -> Pass 23 & Pass 9);
//                                 F_LOSS_SOIL: Bed soil loss (Pass 11..13);
//                                 F_IN_MOMENT: Incoming sediment log-moment (Pass 20..21)
//    5     16    F_PING_A         Free-face height (Pass 22->0); Creep chunk map (slots 5..8);
//                                 Discharge/Sediment/Incision ping A (Pass 7..12, 20..21);
//                                 Cross-section left dh (Pass 14..9)
//    6     17    F_PING_B         Joint spacing (Pass 22->0); Creep chunk map; Fill/Flow/Incision/
//                                 Sediment ping B (Pass 5..12, 20..10); Cross-section right dh (Pass 14..9)
//    7     18    F_RANK           Creep chunk map; Fill rank A (Pass 5..7);
//                                 F_MOBILITY: Shields mobility (Pass 9..12); Sediment low A (Pass 20..10)
//    8     19    F_RANK_B         Creep chunk map; Fill rank B (Pass 5..6); Sediment low B (Pass 20..10)
//    9     20    F_MASS_A         Discharge/Sediment moment A (Pass 7..8, 20..10);
//                                 F_AXIS: Dominant flow axis 0..7 (Pass 17..12)
//   10     21    F_MASS_B         Discharge/Sediment moment B (Pass 7..8, 20..10)
#define F_FILLED    11u
#define F_SEDE      12u
#define F_MOMENT    13u
#define F_IN        14u
#define F_IN_MOMENT 15u
#define F_PING_A    16u
#define F_PING_B    17u
#define F_RANK      18u
#define F_RANK_B    19u
#define F_MASS_A    20u
#define F_MASS_B    21u

#define F_STAGE     13u
#define F_DEPTH     14u
#define F_GRADE     15u
#define F_LOSS_SOIL 15u
#define F_LOSS_ROCK 14u
#define F_MOBILITY  18u
#define F_AXIS      20u

// Named Stage B step pass IDs (mirrored in StageBLayout.cs / StageBPass).
#define PASS_PRODUCE_MATERIAL  0u
#define PASS_CREEP_LEGACY      1u
#define PASS_FILL_INIT         5u
#define PASS_FILL_SWEEP        6u
#define PASS_FLOW_INIT         7u
#define PASS_FLOW_SWEEP        8u
#define PASS_DISTRIBUTE_POWER  9u
#define PASS_SEDIMENT_SWEEP    10u
#define PASS_INCISION_INIT     11u
#define PASS_INCISION_SWEEP    12u
#define PASS_COMMIT_INCISION   13u
#define PASS_CROSS_SECTION     14u
#define PASS_ALLOCATE_PATCH    15u
#define PASS_RECONCILE_COLUMNS 16u
#define PASS_NORMAL_DEPTH      17u
#define PASS_SEDIMENT_INIT     20u
#define PASS_SETTLE_SEDIMENT   21u
#define PASS_SURVEY_FREE_FACE  22u
#define PASS_CLAST_JOURNAL     23u
#define PASS_GRAVITY_INIT      24u
#define PASS_GRAVITY_RELAX     25u
#define PASS_PREPARE_GRAVITY   26u
#define PASS_PREPARE_SWEEP     27u

// Named creep sub-pass ranges (mirrored in StageBLayout.cs / StageBCreepPass & StageBLayout.CreepInteriorMax).
#define CREEP_PASS_INTERIOR_MIN 4u
#define CREEP_PASS_INTERIOR_MAX 8u
#define CREEP_PASS_MAP_CHUNKS   8u

// Named statistics / boundary ledger indices in SBuf (S[]).
// Slots 0 and 1 double-buffer the gravity-relaxation active cell count (bank = epoch & 1u);
// sweeps also accumulate into slot 0 (STAT_CHANGE_COUNT).
#define STAT_CHANGE_COUNT               0u
#define STAT_GRAVITY_ACTIVE_COUNT_ODD   1u
#define STAT_COARSE_PAIR_TRANSFERS      2u
#define STAT_SINGLE_OUTLET_INCISION    4u
#define STAT_ALLOCATED_COLUMN_CHUNKS   5u
#define STAT_COARSE_INTERFACE_TRANSFERS 6u
#define STAT_EQUAL_RESOLUTION_TRANSFERS 7u
#define STAT_MIXED_RESOLUTION_TRANSFERS 8u
#define STAT_MAX_VOLUME_ERROR_M3       9u
#define STAT_MAX_PARENT_ERROR_METERS   10u
#define STAT_NEGATIVE_STORE_FLAGS      11u
#define STAT_OUTLET_CONTROL_COUNT      12u
#define STAT_EROSION_STEPS             13u
#define STAT_SINGLE_OUTLET_DISCHARGE   14u
#define STAT_MAX_FLUVIAL_UNDERSHOOT    15u
#define STAT_EXPORT_SERIES_START       16u

// Competing-outlet control record word offsets (stride = 7 + 2 * erosionSteps).
#define CONTROL_AXIS_OFFSET          1u
#define CONTROL_HEAD_OFFSET          2u
#define CONTROL_DISTANCE_OFFSET      3u
#define CONTROL_SHARE_OFFSET         4u
#define CONTROL_DISCHARGE_OFFSET     5u
#define CONTROL_INCISION_OFFSET      6u
#define CONTROL_EXPORT_SERIES_OFFSET 7u

// Exact 37-scalar (148-byte) std430 layout matching GpuStageBCompute.GpuStepParams.
layout(set = 0, binding = 3, std430) readonly buffer StepParamsBuf
{
    uint W;
    uint H;
    uint total;
    uint tilesX;
    uint tilesZ;
    float dx;
    float invDx;
    float cellArea;
    float dtYears;
    float invHStarWeath;
    float wallRetreatMeters;
    float rockSoilDensityRatio;
    float minBedRel;
    float invHillScSq;
    float cellReposeRiseMeters;
    float invRefRunoffScale;
    float invAlluvHStar;
    float manningN;
    float rhoG;
    float invSubmergedRhoG;
    float critShields;
    float soilK;
    float depRatioG;
    float baseAslMeters;
    float strikeCos;
    float strikeSin;
    uint outletAxis;
    float outletControl;
    float outletDistance;
    float baseQ;
    float rockK;
    float bareProduction;
    float depletionBase;
    float depletionFault;
    float substrate;
    float creepTimeRatio;
    uint inBasinTileCount;
} sp;

uint commandWordOffsetForSteps(uint erosionSteps)
{
    return (STAT_EXPORT_SERIES_START + 2u * erosionSteps + 3u) & ~3u;
}

float mixGrain(float retained, float oldSize, float added, float incomingSize)
{
    if (added <= 0.0) return oldSize;
    if (retained <= 0.0) return incomingSize;
    return oldSize * exp((added / (retained + added)) * log(incomingSize / oldSize));
}

// Solve the integrated nonlinear Roering face law in log drop.
// The positive root is approached from its upper bound; the derivative stays positive.
float relaxedDrop(float drop, float duration, float spacing)
{
    float critical = spacing * inversesqrt(sp.invHillScSq);
    float d = min(drop, critical);
    float r = d / critical;
    float halfSquare = 0.5 * r * r;
    float u = duration + halfSquare;
    for (int k = 0; k < 16; ++k)
    {
        float endTerm = halfSquare * exp(-2.0 * u);
        float correction = ((u - duration) - (halfSquare - endTerm)) / (1.0 - 2.0 * endTerm);
        float next = u - correction;
        if (next >= u) break;
        u = next;
    }
    return d * exp(-u);
}

#endif
