// Shared struct definitions, bit-packing, constants, and pure physical helpers
// for the six-level (W0 = 0.5 m .. W5 = 16 m) adaptive surface-water solver.
// Included via `// @watershed_amr_common` (NEVER `#include`) after `#version 450` and local_size.
//
// Level convention:
//   W0 = 0.5 m, W1 = 1.0 m, W2 = 2.0 m, W3 = 4.0 m, W4 = 8.0 m, W5 = 16.0 m.
//   (WorldGrid levels L0..L9 are strictly reserved for the world tile hierarchy.)

// ============================================================================
// 1. Unified 32-bit per-2m-parent directory `dir[packedParentIndex]` (26 + 3 + 3 packing)
//    - 0u          : dry / inactive parent
//    - bits  0..25 : 1-based baseId (1 .. 67,108,863 -> full 4 GiB 64 B SSBO)
//    - bits 26..28 : reserved (zero)
//    - bits 29..31 : adaptive water level W in 0..5 (width = 0.5 * 2^W = 0.5..16 m)
// ============================================================================
const uint ADAPTIVE_DIR_BASE_MASK = 0x03ffffffu;
const uint ADAPTIVE_DRY_LEVEL     = 255u;

uint packDir(uint baseId, uint waterLevel) {
    return ((waterLevel & 7u) << 29u) | (baseId & ADAPTIVE_DIR_BASE_MASK);
}

uint dirLevel(uint entry) { return entry >> 29u; }
uint dirBase(uint entry)  { return entry & ADAPTIVE_DIR_BASE_MASK; }

uint resolveDirCellId(uint entry, uint fx, uint fz) {
    if (entry == 0u) return 0u;
    uint lvl = dirLevel(entry);
    uint base = dirBase(entry);
    if (lvl >= 2u) return base;
    if (lvl == 1u) return base + ((fz & 2u) | ((fx & 2u) >> 1u));
    return base + (((fz & 3u) << 2u) | (fx & 3u));
}

// ============================================================================
// 2. Compact 64-byte active surface-water cell (4 x 16 B, divides 16 MiB pages)
//    - meta.x : 15-bit fx (0..32767) | (15-bit fz << 15) -> covers up to 8192x8192 2m parents
//    - meta.y : logical 2 m parent index i = pz * width + px (origin parent for W3..W5)
//    - meta.z : bits 0..2=waterLevel (W0..W5), 3..5=reserved, 6=outlet(0x40),
//               7=dryCollar(0x80), 9..14=rockCode(6b)
//    - meta.w : donorSlot (bedload donor list index for W0 base cell; bedStamps[] is a separate SSBO)
//    - pred   : Predict -> Resist carries (pQxE, pQzS, pQW_mix, pQN_mix);
//               Continuity -> SoilReduce aliases pred.xyz to (soilTake, outletDh, outletMom) for W0/W1.
// ============================================================================
const uint CELL_META_OUTLET    = 0x0040u;
const uint CELL_META_DRYCOLLAR = 0x0080u;

struct Cell {
    vec4  geom; // x=zBed_rel_datum_m, y=depth_m, z=kahanCarry_m, w=shieldsExcess (W0)
    uvec4 flux; // bit-packed FP32 for atomic face limiting: x=qxE, y=qzS, z=qW_mix, w=qN_mix
    vec4  pred; // Predict->Resist: (pQxE, pQzS, pQW_mix, pQN_mix); Continuity->SoilReduce (W0/W1): (soilTake, outletDh, outletMom, -)
    uvec4 meta; // x=fx15|(fz15<<15), y=logicalParentIdx, z=packedMetaZ, w=donorSlot
};

uint packFineCoord(uint fx, uint fz) {
    return (fx & 0x7fffu) | ((fz & 0x7fffu) << 15u);
}

uint unpackFx(uint metaX) { return metaX & 0x7fffu; }
uint unpackFz(uint metaX) { return (metaX >> 15u) & 0x7fffu; }

uint packCellMetaZ(uint waterLevel, uint flags, uint rockCode) {
    return (waterLevel & 7u) | (flags & 0x00c0u) | ((rockCode & 0x3fu) << 9u);
}

uint cellLevel(uint metaZ)       { return metaZ & 7u; }
uint cellRockCode(uint metaZ)    { return (metaZ >> 9u) & 0x3fu; }
bool cellIsOutlet(uint metaZ)    { return (metaZ & CELL_META_OUTLET) != 0u; }
bool cellIsDryCollar(uint metaZ) { return (metaZ & CELL_META_DRYCOLLAR) != 0u; }

// ============================================================================
// 3. Per-2m-parent working state (`ParentWork`, 24 B = 3 x vec2, 8 B std430 aligned)
//    and classification scratch (`ParentClass`, 16 B) indexed by packed parent.
// ============================================================================
struct ParentWork {
    vec2 soilWaterAndInfil; // x = soilWater_m, y = cumInfil_m
    vec2 soilKahanCarry;    // x = soilWaterCarry_m, y = cumInfilCarry_m
    vec2 supplyAndDepth;    // x = signedIntervalSupply_m, y = meanSurfaceDepth_m
};

// Ping-pong words `stateA` and `stateB` occupy distinct 32-bit words so neighbor reads
// and self writes across reclassify stages are race-free:
//   bits  0..7  : adaptive water level W in 0..5, or ADAPTIVE_DRY_LEVEL (255)
//   bits  8..15 : reserved
//   bits 16..23 : PARENT_FLAG_* bitmask
//   bits 24..31 : minHRatio8 (0..255 -> minH / maxH for smooth W3..W5 merge test)
struct ParentClass {
    uint  stateA;
    uint  stateB;
    float maxDepthMeters;       // parent peak subcell depth (m)
    float maxIncidentFluxM2ps;  // parent peak incident unit discharge (m^2/s)
};

const uint PARENT_FLAG_GRAIN_MOB     = 0x01u; // bit 0: Shields >= 0.60 * 0.0495 or stress > 0
const uint PARENT_FLAG_WET           = 0x02u; // bit 1: wet or will pond in upcoming window
const uint PARENT_FLAG_FORCE_W0_FINE = 0x04u; // bit 2: mandatory W0 (0.5 m) safety guard
const uint PARENT_FLAG_FAST_FLOW     = 0x08u; // bit 3: outward advective speed >= 0.5 m/s
const uint PARENT_FLAG_PARTWET       = 0x20u; // bit 5: partly wet (meanH > 0 && minH == 0)
const uint PARENT_FLAG_ERODING       = 0x40u; // bit 6: active/near-critical erosion (>= 0.85 * 0.0495)

uint classLevel(uint stateWord) { return stateWord & 0xffu; }
uint classFlags(uint stateWord) { return (stateWord >> 16u) & 0xffu; }
uint classExtra(uint stateWord) { return stateWord >> 24u; }

uint packClassState(uint waterLevel, uint parentFlags, uint extra) {
    return (waterLevel & 0xffu) | ((parentFlags & 0xffu) << 16u) | ((extra & 0xffu) << 24u);
}

uint encodeMinHRatio8(float minDepthMeters, float maxDepthMeters) {
    if (maxDepthMeters <= 0.0 || minDepthMeters <= 0.0) return 0u;
    return uint(clamp(round((minDepthMeters / maxDepthMeters) * 255.0), 1.0, 255.0));
}

float decodeMinH(uint stateWord, float maxDepthMeters) {
    return maxDepthMeters * (float(stateWord >> 24u) * (1.0 / 255.0));
}

// ============================================================================
// 4. Indirect dispatch + histogram control block (`AdaptiveControl`, 176 B)
//    Exact byte-for-byte mirror of C# `GpuAdaptiveControl` (`BufAdaptiveCtrl`, indirect).
// ============================================================================
const uint OVERFLOW_BED_POOL  = 1u; // bit 0: persistent 4x4 mobile-bed patch pool exhausted
const uint OVERFLOW_BED_DONOR = 2u; // bit 1: per-tick bedload donor list capacity exhausted

struct AdaptiveControl {
    uvec4 surfaceFlowDisp;     // @0  : indirect (wgX, wgY, 1, count) for surface flow & remap
    uvec4 soilDisp;            // @16 : W0/W1 soil reduce
    uvec4 bedDonorDisp;        // @32 : 8 parents/wg
    uvec4 bedGatherDisp;       // @48 : 128 parents/wg
    uint  cellCursor;          // @64
    uint  fineParentCount;     // @68
    uint  fineParentCursor;    // @72
    uint  pad76;               // @76
    uint  levelCounts[6];      // @80 (24 B): active cells per water level W0..W5
    uint  activeCells;         // @104
    uint  totalCellsNeeded;    // @108
    uint  bedDonorCount;       // @112
    uint  bedGatherCount;      // @116
    uint  activeParents;       // @120
    uint  changedParents;      // @124
    uint  pad128;              // @128
    uint  dryCollarWetted;     // @132
    uint  deepestBits;         // @136
    uint  newPeak;             // @140
    uint  ticks;               // @144
    uint  tickOffset;          // @148
    uint  bedEpoch;            // @152
    uint  bedRequests;         // @156
    uint  erodibleW0Parents;   // @160 (W0 parents with soil > 0, bedSlot != 0, or outlet)
    uint  bedSlotsUsed;        // @164 (bedWords[3 * storageCount] mirrored on GPU)
    uint  overflowFlags;       // @168 (OVERFLOW_BED_POOL | OVERFLOW_BED_DONOR)
    uint  dryFrontierHits;     // @172 (total = 176 bytes)
};

// ============================================================================
// 5. Compact reclassification indirect-dispatch control (`ReclassControl`, 112 B)
//    Exact byte-for-byte mirror of C# `GpuReclassControl` (`BufReclassCtrl`, indirect).
// ============================================================================
struct ReclassControl {
    uvec4 parentDisp;        // @0  (16 B): indirect (wgX, wgY, 1, parentCount)
    uvec4 blockDisp;         // @16 (16 B): indirect (wgX, wgY, 1, blockCount) for 8x8 blocks
    uvec4 superBlockDisp;    // @32 (16 B): indirect (wgX, wgY, 1, superBlockCount) for W3..W5 8x8 blocks
    uvec4 balParentDisp;     // @48 (16 B): indirect dispatch for 2:1 balance passes (0 when converged)
    uvec4 balSuperBlockDisp; // @64 (16 B): indirect dispatch for superblock balance sync (0 when converged)
    uint  parentCount;       // @80
    uint  blockCount;        // @84
    uint  superBlockCount;   // @88
    uint  blockEpoch;        // @92
    uint  balChanged;        // @96
    uint  pad0;              // @100
    uint  pad1;              // @104
    uint  pad2;              // @108 (total = 112 bytes)
};

// ============================================================================
// 6. Hydraulic & adaptive grid parameters (`SurfaceFlowParams`, 80 B)
//    Exact byte-for-byte mirror of C# `GpuAdaptiveSurfaceFlowParams` (`BufSurfaceFlowParams`).
// ============================================================================
const uint ADAPTIVE_FLAG_BANK_GUARD        = 0x02u;
const uint ADAPTIVE_FLAG_DRY_COLLAR_2RINGS = 0x04u;
const uint ADAPTIVE_FLAG_SPARSE_BED        = 0x10u;

struct SurfaceFlowParams {
    uint  width;                  // @0
    uint  height;                 // @4
    float dx_m;                   // @8   (2.0 m)
    float dt_sec;                 // @12  (active base substep after wave refinement)
    float manning_n;              // @16
    float k_sat_vert_mps;         // @20
    float psi_f_m;                // @24
    float gravity_mps2;           // @28  (9.80665 m/s^2)
    float theta_e;                // @32  (0.412)
    float datum_asl_m;            // @36  (integer basin elevation datum, m ASL)
    float nominal_dt_sec;         // @40
    uint  nominal_ticks;          // @44
    uint  max_level;              // @48  (5 -> W0..W5 = 0.5..16 m)
    float flow_refine_threshold;  // @52  (0.002 m^2/s [D] W1 threshold; W0 = 10x)
    float depth_grad_weight_mps;  // @56  (0.5 m/s [D] cardinal depth-gradient weight)
    float merge_plane_tol_m;      // @60  (0.15 m [D] planar elevation residual limit for W3..W5 merge)
    uint  flags;                  // @64  (ADAPTIVE_FLAG_* bitmask)
    uint  cell_capacity;          // @68
    uint  bed_donor_capacity;     // @72
    uint  cell_count;             // @76  (packed 2 m parent count; total = 80 bytes)
};

// ============================================================================
// 7. Physical constants & pure hydraulic / dispatch helpers
// ============================================================================
const float COARSEN_DEADBAND_FRAC = 0.75;     // [D] downward coarsening deadband
const float SHIELDS_CRIT          = 0.0495;   // Wong & Parker (2006) critical Shields stress
const float SHIELDS_PROMOTE       = 0.0297;   // 0.60 * 0.0495 pre-mobilization W0 promotion (~0.77x v_crit)
const float SHIELDS_NEAR_CRIT     = 0.042075; // 0.85 * 0.0495 near-critical threshold (~0.92x v_crit)
const float PARTWET_DEPTH_MIN_M   = 0.01;     // m [D] minimum peak depth for partly-wet W0 promotion

float cellWidthMeters(uint waterLevel) {
    return 0.5 * float(1u << waterLevel);
}

// Audusse et al. (2004) hydrostatic face depth reconstruction relative to higher bed.
float faceDepthHydro(float zLeftMeters, float hLeftMeters, float zRightMeters, float hRightMeters, out float bedDiffMeters) {
    bedDiffMeters = zLeftMeters - zRightMeters;
    return bedDiffMeters > 0.0
        ? max(hLeftMeters, hRightMeters - bedDiffMeters)
        : max(hRightMeters, hLeftMeters + bedDiffMeters);
}

// Exact rock obstacle frontal area (m^2) for 6-bit log-binned (width3 | height3 << 3) code.
float rockFrontalAreaM2(uint rockCode, float depthMeters) {
    if (rockCode == 0u) return 0.0;
    float totalWidthMeters = exp2(float(rockCode & 7u) - 4.0);
    float effHeightMeters = exp2(float(rockCode >> 3u) - 4.0);
    return 0.78539816 * totalWidthMeters * min(effHeightMeters, depthMeters);
}

// Exact Green-Ampt infiltration capacity over elapsed interval (m).
float infiltrationCapacityMeters(
    float regolithMeters,
    float soilWaterMeters,
    float cumulativeInfilMeters,
    float intervalSec,
    float kSatVertMps,
    float psiFMeters,
    float thetaE)
{
    float poreCapMeters = regolithMeters * thetaE;
    if (soilWaterMeters >= poreCapMeters || kSatVertMps <= 0.0 || intervalSec <= 0.0) return 0.0;
    float kdt = kSatVertMps * intervalSec;
    float capillary = psiFMeters * thetaE * (1.0 - soilWaterMeters / poreCapMeters);
    float sum = cumulativeInfilMeters + kdt;
    float root = sqrt(sum * sum + 4.0 * kdt * capillary);
    return min(poreCapMeters - soilWaterMeters, kdt + 2.0 * kdt * capillary / (root + sum));
}

// Split large 1D dispatch counts (> 65,535 workgroups) across (wgX, wgY, 1, count).
uvec4 packIndirect2D(uint count, uint groupSize) {
    if (count == 0u) return uvec4(0u, 1u, 1u, 0u);
    uint groups = (count + groupSize - 1u) / groupSize;
    uint wgY = (groups + 65534u) / 65535u;
    uint wgX = (groups + wgY - 1u) / wgY;
    return uvec4(wgX, wgY, 1u, count);
}

uint flatGroupId1D() {
    return gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
}

uint flatGlobalId1D() {
    return flatGroupId1D() * gl_WorkGroupSize.x + gl_LocalInvocationID.x;
}

// One distinct exterior outlet control and its per-minute water/sediment totals (160 B).
// `boundary[16]` stores per-0.5m-subcell (outflow unit discharge m^2/s, pre-outlet depth m)
// written during Continuity (Phase 3) and consumed by Bedload (Phase 0) for sediment export.
struct Outlet {
    uint  logicalCellIdx;
    float volumeM3;
    float momentumM4PerSec;
    float sedimentM3;
    int   stepX;
    int   stepZ;
    float receiverElevAslMeters;
    float controlDistanceMeters;
    vec2  boundary[16];
};
