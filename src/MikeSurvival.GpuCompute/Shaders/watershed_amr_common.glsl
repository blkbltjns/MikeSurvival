// Shared struct definitions, bit-packing, constants, and pure physical helpers
// for the six-level (0.5..16 m) Compact AMR + Synchronized LTS surface-water solver.
// Included after `#version 450` and local_size.

// ============================================================================
// 1. Unified 32-bit per-2m-parent directory `dir[P(i)]` (26 + 3 + 3 packing)
//    - 0u          : dry / inactive parent
//    - bits  0..25 : 1-based baseId (1 .. 67,108,863 -> full 4 GiB 64 B SSBO)
//    - bits 26..28 : LTS clock tier k in 0..4 (dt_k = baseDt * 2^k)
//    - bits 29..31 : spatial level L in 0..5 (width w = 0.5 * 2^L = 0.5..16 m)
// ============================================================================
const uint AMR_DIR_BASE_MASK = 0x03ffffffu;
const uint AMR_MAX_CELL_ID   = 0x03ffffffu;
const uint AMR_DRY_LEVEL     = 255u;

uint packDir(uint baseId, uint lvl, uint clk) {
    return ((lvl & 7u) << 29u) | ((clk & 7u) << 26u) | (baseId & AMR_DIR_BASE_MASK);
}

uint dirLevel(uint entry) { return entry >> 29u; }
uint dirClock(uint entry) { return (entry >> 26u) & 7u; }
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
//    - meta.z : bits 0..2=level, 3..5=clock, 6=outlet(0x40), 7=dryCollar(0x80),
//               8=mobilized(0x100), 9..14=rockCode(6b), 15=hasRelief(0x8000), 16=inBasin(0x10000)
//    - meta.w : bedStamp / donorSlot (bedload) / haloFlag (reclassify 11->13)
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
    uvec4 meta; // x=fx15|(fz15<<15), y=logicalParentIdx, z=packedMetaZ, w=bedStamp/donorSlot/haloFlag
};

uint packFineCoord(uint fx, uint fz) {
    return (fx & 0x7fffu) | ((fz & 0x7fffu) << 15u);
}

uint unpackFx(uint metaX) { return metaX & 0x7fffu; }
uint unpackFz(uint metaX) { return (metaX >> 15u) & 0x7fffu; }

uint packCellMetaZ(uint lvl, uint clk, uint flags, uint rockCode) {
    return (lvl & 7u) | ((clk & 7u) << 3u) | (flags & 0x181c0u) | ((rockCode & 0x3fu) << 9u);
}

uint cellLevel(uint metaZ)       { return metaZ & 7u; }
uint cellClock(uint metaZ)       { return (metaZ >> 3u) & 7u; }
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
//   stateA: bits 0..7=lvlA, 8..15=clkA, 16..23=mobA, 24..31=maxSpeed8 (outward speed m/s)
//   stateB: bits 0..7=lvlB, 8..15=clkB, 16..23=mobB, 24..31=minHRatio8 (0..255 -> minH/maxH)
struct ParentClass {
    uint  stateA;
    uint  stateB;
    float maxH; // parent max subcell depth (m)
    float maxQ; // parent max incident unit discharge (m^2/s)
};

const uint AMR_MOB_GRAIN    = 0x01u; // bit 0: Shields >= 0.60 * 0.0495 or stress > 0
const uint AMR_MOB_WET      = 0x02u; // bit 1: wet or will pond in upcoming window
const uint AMR_MOB_HARD_L0  = 0x04u; // bit 2: mandatory L0 safety guard
const uint AMR_MOB_DUE      = 0x08u; // bit 3: due for re-evaluation
const uint AMR_MOB_NB_MOB   = 0x10u; // bit 4: cardinal neighbor mobilizing
const uint AMR_MOB_PARTWET  = 0x20u; // bit 5: partly wet (meanH > 0 && minH == 0)
const uint AMR_MOB_ERODE_K0 = 0x40u; // bit 6: active/near-critical erosion (stress > 0 or Shields >= 0.85 * 0.0495)

uint classLevel(uint stateWord) { return stateWord & 0xffu; }
uint classClock(uint stateWord) { return (stateWord >> 8u) & 0xffu; }
uint classMob(uint stateWord)   { return (stateWord >> 16u) & 0xffu; }
uint classExtra(uint stateWord) { return stateWord >> 24u; }

uint packClassState(uint lvl, uint clk, uint mob, uint extra) {
    return (lvl & 0xffu) | ((clk & 0xffu) << 8u) | ((mob & 0xffu) << 16u) | ((extra & 0xffu) << 24u);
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
// 4. L3 (54 m / 27x27 parent) upstream-churn counter (8 B per L3 node)
// ============================================================================
struct L3Churn {
    uint activeParents;
    uint changedParents;
};

uint l3NodeOfParent(uint packedP, uint px, uint pz, uint pageCols, uint width) {
    if (pageCols != 0u) return packedP / 729u;
    uint denseCols = (width + 26u) / 27u;
    return (pz / 27u) * denseCols + (px / 27u);
}

// ============================================================================
// 5. Indirect dispatch + clock/histogram control block (`AmrControl`, 512 B)
//    Exact byte-for-byte mirror of C# `GpuAmrControl` (`BufAmrCtrl`, indirect).
// ============================================================================
struct AmrControl {
    uvec4 sweDisp[5];          // @0   (80 B): indirect (wgX, wgY, 1, count) for maxK=0..4
    uvec4 soilDisp[5];         // @80  (80 B): indirect (wgX, wgY, 1, count) for L0/L1 soil reduce maxK=0..4
    uvec4 bedDonorDisp;        // @160 (16 B): indirect (wgX, wgY, 1, count) for bedload:0 (8 parents/wg)
    uvec4 bedGatherDisp;       // @176 (16 B): indirect (wgX, wgY, 1, count) for bedload:1 (128 parents/wg)
    uvec4 nextCellDisp;        // @192 (16 B): indirect (wgX, wgY, 1, count) for reclassify transfer/halo scatter
    uint  clockCounts[5];      // @208 (20 B)
    uint  clockStart[5];       // @228 (20 B)
    uint  clockEnd[5];         // @248 (20 B)
    uint  clockCursor[5];      // @268 (20 B)
    uint  haloStart[4];        // @288 (16 B): clocks 1..4 sleeping boundary starts
    uint  haloCount[4];        // @304 (16 B): clocks 1..4 sleeping boundary counts
    uint  haloCursor[4];       // @320 (16 B): clocks 1..4 scatter cursors
    uint  fineParentCounts[5]; // @336 (20 B)
    uint  fineParentStart[5];  // @356 (20 B)
    uint  fineParentEnd[5];    // @376 (20 B)
    uint  fineParentCursor[5]; // @396 (20 B)
    uint  levelCounts[6];      // @416 (24 B): active cells per spatial level L0..L5
    uint  activeCells;         // @440
    uint  totalCellsNeeded;    // @444
    uint  bedDonorCount;       // @448
    uint  bedGatherCount;      // @452
    uint  activeParents;       // @456
    uint  changedParents;      // @460
    uint  urgentChanges;       // @464
    uint  dryCollarWetted;     // @468
    uint  deepestBits;         // @472
    uint  newPeak;             // @476
    uint  ticks;               // @480
    uint  tickOffset;          // @484
    uint  bedEpoch;            // @488
    uint  bedRequests;         // @492
    uint  erodibleL0Parents;   // @496 (L0 parents with soil > 0, bedSlot != 0, or outlet)
    uint  bedSlotsUsed;        // @500 (bedWords[3 * storageCount] mirrored on GPU)
    uint  maxWaveCflBits;      // @504
    uint  dryFrontierHits;     // @508 (total = 512 bytes)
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
// 6. Hydraulic & AMR parameters (`SweAmrParams`, 128 B)
//    Exact byte-for-byte mirror of C# `GpuSweAmrParams` (`BufSweParams`).
// ============================================================================
const uint AMR_FLAG_PROTECT_EROSION   = 0x01u;
const uint AMR_FLAG_BANK_GUARD        = 0x02u;
const uint AMR_FLAG_DRY_COLLAR_2RINGS = 0x04u;
const uint AMR_FLAG_USE_L3_DUE        = 0x08u;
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
    int   outletStepX;        // @40
    int   outletStepZ;        // @44
    float receiver_elevation; // @48  (exterior sill elevation, m ASL)
    float control_distance;   // @52
    float nominalDt;          // @56
    uint  nominalTicks;       // @60
    uint  maxLevel;           // @64  (5 -> 0.5..16 m)
    uint  maxClock;           // @68  (4 -> 16/8/4/2/1 Hz)
    float varT;               // @72  (0.002 m^2/s Fast setting [D])
    float varCGrad;           // @76  (0.5 m/s [D])
    float epsZ;               // @80  (0.15 m [D])
    uint  pageCols;           // @84  (0 for dense identity grid, (width+26)/27 when paged)
    uint  l3TileCount;        // @88  (L3 upstream-tree node count)
    uint  flags;              // @92  (AMR_FLAG_* bitmask)
    uint  cellCapacity;       // @96
    uint  haloCapacity;       // @100
    uint  bedCapacity;        // @104
    uint  bedDonorCapacity;   // @108
    uint  cellCount;          // @112 (packed 2m parent count)
    uint  dirLen;             // @116 (directory.Length for packedParentLogical)
    uint  pad1;               // @120
    uint  pad2;               // @124 (total = 128 bytes)
};

// ============================================================================
// 7. Fast variation constants & pure physical / dispatch helpers
// ============================================================================
const float AMR_VAR_T_FAST      = 0.002;    // m^2/s [D] Fast variation L1 threshold (L0 = 10x = 0.02)
const float AMR_VAR_C_GRAD      = 0.5;      // m/s [D] cardinal depth-gradient weight
const float AMR_VAR_DEADBAND    = 0.75;     // [D] downward coarsening deadband
const float AMR_EPS_Z           = 0.15;     // m [D] planar elevation residual limit for L3..L5 merge
const float AMR_SHIELDS_CRIT    = 0.0495;   // Wong & Parker (2006) critical Shields stress
const float AMR_SHIELDS_PROMOTE = 0.0297;   // 0.60 * 0.0495 pre-mobilization L0 promotion threshold (~0.77x v_crit)
const float AMR_SHIELDS_PIN_K0  = 0.042075; // 0.85 * 0.0495 near-critical k=0 clock pin threshold (~0.92x v_crit)
const float AMR_PARTWET_DEPTH_MIN = 0.01;   // m [D] minimum peak depth for partly-wet L0/k=0 promotion

float dtForClock(float baseDt, uint clk) {
    return baseDt * float(1u << clk);
}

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
