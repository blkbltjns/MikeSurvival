// Shared struct definitions, bit-packing, constants, and pure physical helpers
// for the six-level (0.5..16 m) Compact AMR surface-water solver.
// Included after `#version 450` and local_size.

// ============================================================================
// 1. Unified 32-bit per-2m-parent directory `dir[P(i)]` (26 + 3 + 3 packing)
//    - 0u          : dry / inactive parent
//    - bits  0..25 : 1-based baseId (1 .. 67,108,863 -> full 4 GiB 64 B SSBO)
//    - bits 26..28 : reserved (zero)
//    - bits 29..31 : spatial level L in 0..5 (width w = 0.5 * 2^L = 0.5..16 m)
// ============================================================================
const uint AMR_DIR_BASE_MASK = 0x03ffffffu;
const uint AMR_MAX_CELL_ID   = 0x03ffffffu;
const uint AMR_DRY_LEVEL     = 255u;

uint packDir(uint baseId, uint lvl) {
    return ((lvl & 7u) << 29u) | (baseId & AMR_DIR_BASE_MASK);
}

uint dirLevel(uint entry) { return entry >> 29u; }
uint dirBase(uint entry)  { return entry & AMR_DIR_BASE_MASK; }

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
//    - meta.x : 15-bit fx (0..32767) | (15-bit fz << 15) -> covers 8192x8192 2m parents
//    - meta.y : logical 2m parent index i = pz * width + px (origin parent for L3..L5)
//    - meta.z : bits 0..2=level, 3..5=reserved, 6=outlet(0x40), 7=dryCollar(0x80),
//               8=mobilized(0x100), 9..14=rockCode(6b), 15=hasRelief(0x8000), 16=inBasin(0x10000)
//    - meta.w : bedStamp / donorSlot (bedload)
// ============================================================================
const uint AMR_META_OUTLET    = 0x0040u;
const uint AMR_META_DRYCOLLAR = 0x0080u;
const uint AMR_META_MOBILIZED = 0x0100u;
const uint AMR_META_RELIEF    = 0x8000u;
const uint AMR_META_INBASIN   = 0x10000u;

struct Cell {
    vec4  geom; // x=zBed_rel_datum_m, y=h_m, z=carry_m, w=stress_excess (L0)
    uvec4 flux; // bit-packed FP32 for atomic face limiting: x=qxE, y=qzS, z=qW_mix, w=qN_mix
    vec4  pred; // x=pQxE (also tempSoilTake L0/L1 between SWE Phase 4 and 5), y=pQzS, z=pQW_mix, w=pQN_mix
    uvec4 meta; // x=fx15|(fz15<<15), y=logicalParentIdx, z=packedMetaZ, w=bedStamp/donorSlot
};

uint packFineCoord(uint fx, uint fz) {
    return (fx & 0x7fffu) | ((fz & 0x7fffu) << 15u);
}

uint unpackFx(uint metaX) { return metaX & 0x7fffu; }
uint unpackFz(uint metaX) { return (metaX >> 15u) & 0x7fffu; }

uint packCellMetaZ(uint lvl, uint flags, uint rockCode) {
    return (lvl & 7u) | (flags & 0x181c0u) | ((rockCode & 0x3fu) << 9u);
}

uint cellLevel(uint metaZ)       { return metaZ & 7u; }
uint cellRockCode(uint metaZ)    { return (metaZ >> 9u) & 0x3fu; }
bool cellIsOutlet(uint metaZ)    { return (metaZ & AMR_META_OUTLET) != 0u; }
bool cellIsDryCollar(uint metaZ) { return (metaZ & AMR_META_DRYCOLLAR) != 0u; }
bool cellIsMobilized(uint metaZ) { return (metaZ & AMR_META_MOBILIZED) != 0u; }
bool cellHasRelief(uint metaZ)   { return (metaZ & AMR_META_RELIEF) != 0u; }

// ============================================================================
// 3. Per-2m-parent working state (`ParentWork`, 32 B) and classification scratch
//    (`ParentClass`, 16 B) indexed by packed parent P(i)
// ============================================================================
struct ParentWork {
    vec4 soil; // x=soilWater_m, y=cumInfil_m, z=soilCarryX, w=soilCarryY
    vec4 prev; // x=prevH_m, y=prevQ_m2ps, z=supply_m, w=surfaceDepth_m (meanH synced)
};

// Ping-pong words `stateA` and `stateB` occupy distinct 32-bit words so all
// neighbor reads and self writes across reclassify stages are 100% race-free.
//   stateA: bits 0..7=lvlA, 8..15=reserved, 16..23=mobA, 24..31=maxSpeed8 (outward speed m/s)
//   stateB: bits 0..7=lvlB, 8..15=reserved, 16..23=mobB, 24..31=minHRatio8 (0..255 -> minH/maxH)
struct ParentClass {
    uint  stateA;
    uint  stateB;
    float maxH; // parent max subcell depth (m)
    float maxQ; // parent max incident unit discharge (m^2/s)
};

const uint AMR_MOB_GRAIN    = 0x01u; // bit 0: Shields >= 0.60 * 0.0495 or stress > 0
const uint AMR_MOB_WET      = 0x02u; // bit 1: wet or will pond in upcoming window
const uint AMR_MOB_HARD_L0  = 0x04u; // bit 2: mandatory L0 safety guard
const uint AMR_MOB_NB_MOB   = 0x10u; // bit 4: cardinal neighbor mobilizing
const uint AMR_MOB_PARTWET  = 0x20u; // bit 5: partly wet (meanH > 0 && minH == 0)
const uint AMR_MOB_ERODING = 0x40u; // bit 6: active/near-critical erosion (stress > 0 or Shields >= 0.85 * 0.0495)

uint classLevel(uint stateWord) { return stateWord & 0xffu; }
uint classMob(uint stateWord)   { return (stateWord >> 16u) & 0xffu; }
uint classExtra(uint stateWord) { return stateWord >> 24u; }

uint packClassState(uint lvl, uint mob, uint extra) {
    return (lvl & 0xffu) | ((mob & 0xffu) << 16u) | ((extra & 0xffu) << 24u);
}

uint encodeMinHRatio8(float minH, float maxH) {
    if (maxH <= 0.0 || minH <= 0.0) return 0u;
    return uint(clamp(round((minH / maxH) * 255.0), 1.0, 255.0));
}

float decodeMinH(uint stateB, float maxH) {
    return maxH * (float(stateB >> 24u) * (1.0 / 255.0));
}

// Conservative 8-bit encoding for parent peak subcell outward advective speed (m/s) in stateA[24..31].
uint encodeMaxSpeed8(float maxSpeed) {
    if (maxSpeed <= 0.0) return 0u;
    return uint(clamp(ceil(sqrt(maxSpeed) * 60.0), 1.0, 255.0));
}

float decodeMaxSpeed(uint stateA) {
    float s = float(stateA >> 24u) * (1.0 / 60.0);
    return s * s;
}

// ============================================================================
// 4. Indirect dispatch + histogram control block (`AmrControl`, 176 B)
//    Exact byte-for-byte mirror of C# `GpuAmrControl` (`BufAmrCtrl`, indirect).
// ============================================================================
struct AmrControl {
    uvec4 sweDisp;             // @0  : indirect (wgX, wgY, 1, count) for surface water & remap
    uvec4 soilDisp;            // @16 : L0/L1 soil reduce
    uvec4 bedDonorDisp;        // @32 : 8 parents/wg
    uvec4 bedGatherDisp;       // @48 : 128 parents/wg
    uint  cellCursor;          // @64
    uint  fineParentCount;     // @68
    uint  fineParentCursor;    // @72
    uint  pad76;               // @76
    uint  levelCounts[6];      // @80 (24 B): active cells per spatial level L0..L5
    uint  activeCells;         // @104
    uint  totalCellsNeeded;    // @108
    uint  bedDonorCount;       // @112
    uint  bedGatherCount;      // @116
    uint  activeParents;       // @120
    uint  changedParents;      // @124
    uint  urgentChanges;       // @128
    uint  dryCollarWetted;     // @132
    uint  deepestBits;         // @136
    uint  newPeak;             // @140
    uint  ticks;               // @144
    uint  tickOffset;          // @148
    uint  bedEpoch;            // @152
    uint  bedRequests;         // @156
    uint  erodibleL0Parents;   // @160 (L0 parents with soil > 0, bedSlot != 0, or outlet)
    uint  bedSlotsUsed;        // @164 (bedWords[3 * storageCount] mirrored on GPU)
    uint  maxWaveCflBits;      // @168
    uint  dryFrontierHits;     // @172 (total = 176 bytes)
};

// ============================================================================
// 5b. Compact reclassification indirect-dispatch control (`ReclassControl`, 112 B)
//     Exact byte-for-byte mirror of C# `GpuReclassControl` (`BufReclassCtrl`, indirect).
// ============================================================================
struct ReclassControl {
    uvec4 parentDisp;        // @0  (16 B): indirect (wgX, wgY, 1, parentCount)
    uvec4 blockDisp;         // @16 (16 B): indirect (wgX, wgY, 1, blockCount) for 8x8 blocks
    uvec4 superBlockDisp;    // @32 (16 B): indirect (wgX, wgY, 1, superBlockCount) for L3..L5 8x8 blocks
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
// 5. Hydraulic & AMR parameters (`SweAmrParams`, 128 B)
//    Exact byte-for-byte mirror of C# `GpuSweAmrParams` (`BufSweParams`).
// ============================================================================
const uint AMR_FLAG_PROTECT_EROSION   = 0x01u;
const uint AMR_FLAG_BANK_GUARD        = 0x02u;
const uint AMR_FLAG_DRY_COLLAR_2RINGS = 0x04u;
const uint AMR_FLAG_SPARSE_BED        = 0x10u;

struct SweAmrParams {
    uint  width;              // @0
    uint  height;             // @4
    float dx;                 // @8   (2.0 m)
    float dt_sec;             // @12  (active baseDt after wave refinement)
    float manning_n;          // @16
    float k_sat_vert_mps;     // @20
    float psi_f_m;            // @24
    float gravity;            // @28  (9.80665 m/s^2)
    float theta_e;            // @32  (0.412)
    float datumMeters;        // @36  (integer basin elevation datum, m ASL)
    uint  pad40, pad44, pad48, pad52; // @40..52
    float nominalDt;          // @56
    uint  nominalTicks;       // @60
    uint  maxLevel;           // @64  (5 -> 0.5..16 m)
    uint  pad68;              // @68
    float varT;               // @72  (0.002 m^2/s Fast setting [D])
    float varCGrad;           // @76  (0.5 m/s [D])
    float epsZ;               // @80  (0.15 m [D])
    uint  pad84;              // @84
    uint  pad88;              // @88
    uint  flags;              // @92  (AMR_FLAG_* bitmask)
    uint  cellCapacity;       // @96
    uint  pad100;             // @100
    uint  bedCapacity;        // @104
    uint  bedDonorCapacity;   // @108
    uint  cellCount;          // @112 (packed 2m parent count)
    uint  dirLen;             // @116 (directory.Length for packedParentLogical)
    uint  pad1;               // @120
    uint  pad2;               // @124 (total = 128 bytes)
};

// ============================================================================
// 6. Fast variation constants & pure physical / dispatch helpers
// ============================================================================
const float AMR_VAR_T_FAST      = 0.002;    // m^2/s [D] Fast variation L1 threshold (L0 = 10x = 0.02)
const float AMR_VAR_C_GRAD      = 0.5;      // m/s [D] cardinal depth-gradient weight
const float AMR_VAR_DEADBAND    = 0.75;     // [D] downward coarsening deadband
const float AMR_EPS_Z           = 0.15;     // m [D] planar elevation residual limit for L3..L5 merge
const float AMR_SHIELDS_CRIT    = 0.0495;   // Wong & Parker (2006) critical Shields stress
const float AMR_SHIELDS_PROMOTE = 0.0297;   // 0.60 * 0.0495 pre-mobilization L0 promotion threshold (~0.77x v_crit)
const float AMR_SHIELDS_NEAR  = 0.042075; // 0.85 * 0.0495 near-critical threshold (~0.92x v_crit)
const float AMR_PARTWET_DEPTH_MIN = 0.01;   // m [D] minimum peak depth for partly-wet L0 promotion

float cellWidthM(uint lvl) {
    return 0.5 * float(1u << lvl);
}

// Audusse et al. (2004) hydrostatic face depth reconstruction relative to higher bed.
float faceDepthHydro(float zL, float hL, float zR, float hR, out float dz) {
    dz = zL - zR;
    return dz > 0.0 ? max(hL, hR - dz) : max(hR, hL + dz);
}

// Exact rock obstacle frontal area for 6-bit log-binned (width3 | height3 << 3) code.
float frontalArea(uint rockCode, float depth) {
    if (rockCode == 0u) return 0.0;
    float totalWidth = exp2(float(rockCode & 7u) - 4.0);
    float effHeight = exp2(float(rockCode >> 3u) - 4.0);
    return 0.78539816 * totalWidth * min(effHeight, depth);
}

// Exact Green-Ampt infiltration capacity over elapsed interval (m).
float infiltrationCapacity(float reg, float soil, float cumulative, float interval, float kSat, float psiF, float thetaE) {
    float cap = reg * thetaE;
    if (soil >= cap || kSat <= 0.0 || interval <= 0.0) return 0.0;
    float kdt = kSat * interval;
    float capillary = psiF * thetaE * (1.0 - soil / cap);
    float sum = cumulative + kdt;
    float root = sqrt(sum * sum + 4.0 * kdt * capillary);
    return min(cap - soil, kdt + 2.0 * kdt * capillary / (root + sum));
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

// One distinct exterior control and its per-minute water and sediment totals.
struct Outlet {
    uint idx;
    float volume;
    float momentum;
    float sediment_m3;
    int stepX;
    int stepZ;
    float receiver;
    float distanceM;
    vec2 boundary[16];
};
