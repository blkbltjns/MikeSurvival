#version 450
// Six-level (0.5..16 m) Compact AMR + Synchronized 5-Clock LTS reclassification & rebuild.
// Stages (selected via #define ROUTING_PHASE):
//   0  : Parent spatial level + stats snapshot (initMode reconciles BufDyn & observes tick-0 wave depth)
//   1  : Dry-collar admission (2-ring) + neighbor mobilize + Fast Variation rule + channel-bank sill guard
//   2  : Bottom-up quadtree spatial merge-up (L2 -> L3 -> L4 -> L5) with uniform 8x8 barriers
//   3  : 2:1 spatial balance clamp (ping-pong stateA <-> stateB)
//   4  : Supercell spatial block sync (8x8 uniform barriers)
//   5  : Physical LTS clock selection (erosion/outlet pin, wetting front, 2D wave, advective, transient)
//   6  : Supercell clock min-sync (8x8 uniform barriers)
//   7  : 2:1 clock balance clamp (ping-pong stateA <-> stateB)
//   8  : Count active cells per clock bin (0..4), level (0..5), and L0/L1 fine parents
//   9  : 1-thread 5-bin prefix sums + soilDisp[0..4] + nextCellDisp
//   10 : Allocate clock-sorted cellsNext[], pack dirNext[], scatter fineParents[], run activateSupply
//   11 : Volume-conserving depth/momentum transfer (or initMode active-set leveling) + halo detection
//   12 : 1-thread halo prefix sum + sweDisp[0..4] + nextCellDisp for Stage 13
//   13 : Scatter compact HaloLists[0..3]
//   14 : Workgroup-reduced dirty-check + totalCellsNeeded + per-L3 upstream churn counters
//   15 : 1-thread RebuildPrep counter reset

#if ROUTING_PHASE == 1 || ROUTING_PHASE == 2 || ROUTING_PHASE == 4 || ROUTING_PHASE == 6
layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;
#elif ROUTING_PHASE == 9 || ROUTING_PHASE == 12 || ROUTING_PHASE == 15
layout(local_size_x = 1, local_size_y = 1, local_size_z = 1) in;
#else
layout(local_size_x = 128, local_size_y = 1, local_size_z = 1) in;
#endif

// @watershed_amr_common
// @watershed_terrain

struct DynCell {
    vec4 s0; // x=swe_m, y=soilWater_m, z=surfaceDepth_m, w=cumInfil_m
    vec4 s1; // x=qx_E_m2ps, y=qz_S_m2ps, z=canopyStore_m, w=lossAccum_m
};

layout(set = 0, binding = 1, std430) readonly buffer SweParamsBuf       { SweAmrParams params; };
#define PAGE_WIDTH params.width
#define PAGE_BINDING 2
// @watershed_pages
layout(set = 0, binding = 3, std430) readonly buffer Profiles           { uint profile[]; };
layout(set = 0, binding = 4, std430) readonly buffer Bed                { uint bedWords[]; };
layout(set = 0, binding = 5, std430) buffer DynInBuf                    { DynCell dyn_in[]; };
layout(set = 0, binding = 6, std430) readonly buffer Retired            { DynCell prior[]; };
layout(set = 0, binding = 7, std430) readonly buffer CellsCurBuf        { Cell cellsCur[]; };
layout(set = 0, binding = 8, std430) buffer DirCurBuf                   { uint dirCur[]; };
layout(set = 0, binding = 9, std430) readonly buffer FluxAccumCurBuf    { float fluxAccumCur[]; };
layout(set = 0, binding = 10, std430) buffer CellsNextBuf               { Cell cellsNext[]; };
layout(set = 0, binding = 11, std430) buffer DirNextBuf                 { uint dirNext[]; };
layout(set = 0, binding = 12, std430) buffer FluxAccumNextBuf           { float fluxAccumNext[]; };
layout(set = 0, binding = 13, std430) buffer ParentWorkBuf              { ParentWork parentWork[]; };
layout(set = 0, binding = 14, std430) buffer ParentClassBuf             { ParentClass parentClass[]; };
layout(set = 0, binding = 15, std430) buffer ControlBuf                 { AmrControl ctrl; };
layout(set = 0, binding = 16, std430) buffer HaloBuf                    { uint haloLists[]; };
layout(set = 0, binding = 17, std430) buffer FineParentsBuf             { uint fineParents[]; };
layout(set = 0, binding = 18, std430) readonly buffer L3DueBuf          { uint l3Due[]; };
layout(set = 0, binding = 19, std430) buffer L3ChurnBuf                 { L3Churn l3Churn[]; };
layout(set = 0, binding = 20, std430) buffer ReclassParentsBuf          { uint reclassParents[]; };
layout(set = 0, binding = 21, std430) buffer ReclassBlocksBuf           { uint reclassBlocks[]; };
layout(set = 0, binding = 22, std430) buffer ReclassControlBuf          { ReclassControl rctrl; };
layout(set = 0, binding = 23, std430) readonly buffer TileListBuf       { uint tileList[]; };

layout(push_constant) uniform ReclassPush {
    uint stageArg;    // parity (Stages 3,4,6,7), cleanup mode (Stage 8), or prep submode (Stage 15)
    uint modeFlags;   // bit 0 = initMode, bit 1 = firstWindow, bit 2 = forceAllDue
    uint currentTick; // host tick index within current exchange window
    uint checkDtBits; // floatBitsToUint(checkDtSec) for transient guard
};

const uint WALL_IDX = 0xffffffffu;

uint blockCols8() { return (params.width + 7u) >> 3u; }
uint blockRows8() { return (params.height + 7u) >> 3u; }
uint totalBlocks8() { return blockCols8() * blockRows8(); }

void markCandidateBlock8(uint bx, uint bz, uint bCols, uint bTotal, uint epoch) {
    uint bIdx = bz * bCols + bx;
    if (reclassBlocks[bIdx] == epoch) return;
    if (atomicExchange(reclassBlocks[bIdx], epoch) != epoch) {
        uint slot = atomicAdd(rctrl.blockCount, 1u);
        if (slot < bTotal) {
            reclassBlocks[bTotal + slot] = (bz << 16u) | bx;
        }
    }
}

void markBlockAndCollar8(uint px, uint pz) {
    uint bCols = blockCols8();
    uint bRows = blockRows8();
    uint bTotal = bCols * bRows;
    uint epoch = rctrl.blockEpoch;
    uint bx = px >> 3u;
    uint bz = pz >> 3u;
    markCandidateBlock8(bx, bz, bCols, bTotal, epoch);

    uint lx = px & 7u;
    uint lz = pz & 7u;
    bool nearW = (lx <= 1u) && (bx > 0u);
    bool nearE = (lx >= 6u) && (bx + 1u < bCols);
    bool nearN = (lz <= 1u) && (bz > 0u);
    bool nearS = (lz >= 6u) && (bz + 1u < bRows);
    if (nearW) markCandidateBlock8(bx - 1u, bz, bCols, bTotal, epoch);
    if (nearE) markCandidateBlock8(bx + 1u, bz, bCols, bTotal, epoch);
    if (nearN) markCandidateBlock8(bx, bz - 1u, bCols, bTotal, epoch);
    if (nearS) markCandidateBlock8(bx, bz + 1u, bCols, bTotal, epoch);
    if (lx == 0u && lz == 0u && bx > 0u && bz > 0u)
        markCandidateBlock8(bx - 1u, bz - 1u, bCols, bTotal, epoch);
    if (lx == 7u && lz == 0u && bx + 1u < bCols && bz > 0u)
        markCandidateBlock8(bx + 1u, bz - 1u, bCols, bTotal, epoch);
    if (lx == 0u && lz == 7u && bx > 0u && bz + 1u < bRows)
        markCandidateBlock8(bx - 1u, bz + 1u, bCols, bTotal, epoch);
    if (lx == 7u && lz == 7u && bx + 1u < bCols && bz + 1u < bRows)
        markCandidateBlock8(bx + 1u, bz + 1u, bCols, bTotal, epoch);
}

bool validParent(uint i) {
    uint pi = P(i);
    return pi != WALL_IDX && (terrainFlags(pi) & 0x01000000u) != 0u;
}

float bedMeanAt(uint pi) {
    return uintBitsToFloat(bedWords[pi]);
}

uint bedSlotAt(uint pi) {
    return bedWords[2u * storageCount + pi];
}

float bedChangeAt(uint pi, uint k) {
    uint slot = bedSlotAt(pi);
    return slot == 0u ? 0.0 : uintBitsToFloat(bedWords[3u * storageCount + 1u + 16u * (slot - 1u) + k]);
}

uint reliefPi(uint id) {
    if (profile[0] == 0u || id == WALL_IDX) return 0u;
    uint group = 1u + 2u * (id >> 5u);
    uint mask = profile[group], bit = 1u << (id & 31u);
    if ((mask & bit) == 0u) return 0u;
    uint rank = profile[group + 1u] + uint(bitCount(mask & (bit - 1u)));
    return profile[0] + 16u * rank;
}

uint relief(uint i) {
    if (profile[0] == 0u) return 0u;
    return reliefPi(P(i));
}

float grade(uint i, uint stride) {
    uint x = i % params.width;
    if ((stride == 1u && (x == 0u || x + 1u == params.width)) || i < stride || i + stride >= params.width * params.height ||
        !validParent(i - stride) || !validParent(i + stride)) return 0.0;
    float a = terrainHeight(P(i)) - terrainHeight(P(i - stride));
    float b = terrainHeight(P(i + stride)) - terrainHeight(P(i));
    return 0.125 * (sign(a) + sign(b)) * min(abs(a), abs(b));
}

vec2 grades(uint i, uint base) {
    return base == 0u ? vec2(grade(i, 1u), grade(i, params.width)) : vec2(0.0);
}

float localBed(uint k, uint base, vec2 slope) {
    return base != 0u ? uintBitsToFloat(profile[base + k]) : dot(slope, vec2(k & 3u, k >> 2u) - vec2(1.5));
}

float demSlopeMag(uint i) {
    float gx = grade(i, 1u);
    float gz = grade(i, params.width);
    return 2.0 * length(vec2(gx, gz));
}

float downhillSlopeMag(uint i, uint pi) {
    float sInt = demSlopeMag(i);

    uint w = params.width;
    uint px = i % w;
    uint pz = i / w;
    float zSelf = (terrainHeight(pi) - params.datumMeters) + bedMeanAt(pi);
    float invDx = 1.0 / params.dx;

    float sX = 0.0;
    if (px > 0u && validParent(i - 1u)) {
        uint pW = P(i - 1u);
        float zW = (terrainHeight(pW) - params.datumMeters) + bedMeanAt(pW);
        sX = max(sX, max(0.0, zSelf - zW) * invDx);
    }
    if (px + 1u < w && validParent(i + 1u)) {
        uint pE = P(i + 1u);
        float zE = (terrainHeight(pE) - params.datumMeters) + bedMeanAt(pE);
        sX = max(sX, max(0.0, zSelf - zE) * invDx);
    }

    float sZ = 0.0;
    if (pz > 0u && validParent(i - w)) {
        uint pN = P(i - w);
        float zN = (terrainHeight(pN) - params.datumMeters) + bedMeanAt(pN);
        sZ = max(sZ, max(0.0, zSelf - zN) * invDx);
    }
    if (pz + 1u < params.height && validParent(i + w)) {
        uint pS = P(i + w);
        float zS = (terrainHeight(pS) - params.datumMeters) + bedMeanAt(pS);
        sZ = max(sZ, max(0.0, zSelf - zS) * invDx);
    }

    return max(sInt, length(vec2(sX, sZ)));
}

uint cellAtCur(int fx, int fz, out uint lvl) {
    int maxFx = int(params.width * 4u);
    int maxFz = int(params.height * 4u);
    if (fx < 0 || fz < 0 || fx >= maxFx || fz >= maxFz) {
        lvl = 0u;
        return 0u;
    }
    uint pi = P_xz(uint(fx) >> 2u, uint(fz) >> 2u);
    if (pi == WALL_IDX) {
        lvl = 0u;
        return 0u;
    }
    uint entry = dirCur[pi];
    if (entry == 0u) {
        lvl = 0u;
        return 0u;
    }
    lvl = dirLevel(entry);
    uint base = dirBase(entry);
    if (lvl >= 2u) return base;
    if (lvl == 1u) return base + ((uint(fz) & 2u) | ((uint(fx) & 2u) >> 1u));
    return base + (((uint(fz) & 3u) << 2u) | (uint(fx) & 3u));
}

uint cellAtCurNear(uint selfId, int selfFx, int selfFz, uint selfL, int fx, int fz, out uint lvl) {
    if (selfL <= 1u && (((uint(fx) ^ uint(selfFx)) | (uint(fz) ^ uint(selfFz))) < 4u)) {
        lvl = selfL;
        if (selfL == 0u) return uint(int(selfId) + (fx - selfFx) + ((fz - selfFz) << 2));
        uint selfOff = (uint(selfFz) & 2u) | ((uint(selfFx) & 2u) >> 1u);
        uint nbOff   = (uint(fz) & 2u) | ((uint(fx) & 2u) >> 1u);
        return (selfId - selfOff) + nbOff;
    }
    return cellAtCur(fx, fz, lvl);
}

uint cellAtNext(int fx, int fz, out uint lvl, out uint clk) {
    int maxFx = int(params.width * 4u);
    int maxFz = int(params.height * 4u);
    if (fx < 0 || fz < 0 || fx >= maxFx || fz >= maxFz) {
        lvl = 0u;
        clk = 0u;
        return 0u;
    }
    uint pi = P_xz(uint(fx) >> 2u, uint(fz) >> 2u);
    if (pi == WALL_IDX) {
        lvl = 0u;
        clk = 0u;
        return 0u;
    }
    uint entry = dirNext[pi];
    if (entry == 0u) {
        lvl = 0u;
        clk = 0u;
        return 0u;
    }
    lvl = dirLevel(entry);
    clk = dirClock(entry);
    uint base = dirBase(entry);
    if (lvl >= 2u) return base;
    if (lvl == 1u) return base + ((uint(fz) & 2u) | ((uint(fx) & 2u) >> 1u));
    return base + (((uint(fz) & 3u) << 2u) | (uint(fx) & 3u));
}

uint cellAtNextNear(uint selfId, int selfFx, int selfFz, uint selfL, uint selfClk,
                    int fx, int fz, out uint lvl, out uint clk) {
    if (selfL <= 1u && (((uint(fx) ^ uint(selfFx)) | (uint(fz) ^ uint(selfFz))) < 4u)) {
        lvl = selfL;
        clk = selfClk;
        if (selfL == 0u) return uint(int(selfId) + (fx - selfFx) + ((fz - selfFz) << 2));
        uint selfOff = (uint(selfFz) & 2u) | ((uint(selfFx) & 2u) >> 1u);
        uint nbOff   = (uint(fz) & 2u) | ((uint(fx) & 2u) >> 1u);
        return (selfId - selfOff) + nbOff;
    }
    return cellAtNext(fx, fz, lvl, clk);
}

float getCurFlux(uint id, uint comp) {
    return uintBitsToFloat(cellsCur[id].flux[comp]);
}

float curCellWest(uint cid, int cx, int cz, uint Lc, int sc) {
    uint l0;
    uint n0 = cellAtCurNear(cid, cx, cz, Lc, cx - 1, cz, l0);
    if (n0 == 0u) return 0.0;
    if (l0 == Lc) return getCurFlux(n0, 0u);
    if (l0 == Lc + 1u) return getCurFlux(cid, 2u);
    uint l1;
    uint n1 = cellAtCur(cx - 1, cz + (sc >> 1), l1);
    return 0.5 * (getCurFlux(n0, 0u) + (n1 != 0u ? getCurFlux(n1, 0u) : 0.0));
}

float curCellEast(uint cid, int cx, int cz, uint Lc, int sc) {
    uint l0;
    uint n0 = cellAtCurNear(cid, cx, cz, Lc, cx + sc, cz, l0);
    if (n0 == 0u) return 0.0;
    if (l0 >= Lc) return getCurFlux(cid, 0u);
    uint l1;
    uint n1 = cellAtCur(cx + sc, cz + (sc >> 1), l1);
    return 0.5 * (getCurFlux(n0, 2u) + (n1 != 0u ? getCurFlux(n1, 2u) : 0.0));
}

float curCellNorth(uint cid, int cx, int cz, uint Lc, int sc) {
    uint l0;
    uint n0 = cellAtCurNear(cid, cx, cz, Lc, cx, cz - 1, l0);
    if (n0 == 0u) return 0.0;
    if (l0 == Lc) return getCurFlux(n0, 1u);
    if (l0 == Lc + 1u) return getCurFlux(cid, 3u);
    uint l1;
    uint n1 = cellAtCur(cx + (sc >> 1), cz - 1, l1);
    return 0.5 * (getCurFlux(n0, 1u) + (n1 != 0u ? getCurFlux(n1, 1u) : 0.0));
}

float curCellSouth(uint cid, int cx, int cz, uint Lc, int sc) {
    uint l0;
    uint n0 = cellAtCurNear(cid, cx, cz, Lc, cx, cz + sc, l0);
    if (n0 == 0u) return 0.0;
    if (l0 >= Lc) return getCurFlux(cid, 1u);
    uint l1;
    uint n1 = cellAtCur(cx + (sc >> 1), cz + sc, l1);
    return 0.5 * (getCurFlux(n0, 3u) + (n1 != 0u ? getCurFlux(n1, 3u) : 0.0));
}

// Active-set water-surface leveling over 16 subcells conserving 16 * meanH
float solveActiveSetLevel(uint i, uint pi, uint base, vec2 slopes, float meanH, out float floorZ) {
    floorZ = localBed(0u, base, slopes) + bedChangeAt(pi, 0u);
    for (uint kk = 1u; kk < 16u; kk++) {
        floorZ = min(floorZ, localBed(kk, base, slopes) + bedChangeAt(pi, kk));
    }
    float level = 16.0 * meanH;
    for (int pass = 0; pass < 16; pass++) {
        float sum = 16.0 * meanH;
        uint cnt = 0u;
        for (uint kk = 0u; kk < 16u; kk++) {
            float z = (localBed(kk, base, slopes) + bedChangeAt(pi, kk)) - floorZ;
            if (z < level) {
                sum += z;
                cnt++;
            }
        }
        if (cnt == 0u) break;
        float next = sum / float(cnt);
        if (next == level) break;
        level = next;
    }
    return level;
}

float parentOldMeanH(uint oldEntry) {
    if (oldEntry == 0u) return 0.0;
    uint oldL = dirLevel(oldEntry);
    uint oldBase = dirBase(oldEntry);
    if (oldL >= 2u) return cellsCur[oldBase].geom.y;
    if (oldL == 1u) {
        return 0.25 * ((cellsCur[oldBase].geom.y + cellsCur[oldBase + 1u].geom.y)
                     + (cellsCur[oldBase + 2u].geom.y + cellsCur[oldBase + 3u].geom.y));
    }
    precise float vol = 0.0, carry = 0.0;
    for (uint k = 0u; k < 16u; k++) {
        precise float inc = cellsCur[oldBase + k].geom.y - carry;
        precise float upd = vol + inc;
        carry = (upd - vol) - inc;
        vol = upd;
    }
    return vol * 0.0625;
}

// ============================================================================
// STAGE 0: Parent spatial level + stats snapshot (writes stateA & stateB)
// ============================================================================
#if ROUTING_PHASE == 0
void cellFluxStats(uint cid, out float maxAbsQ, out float outSumQ, out float outVecQ) {
    uvec4 cm = cellsCur[cid].meta;
    int cx = int(unpackFx(cm.x));
    int cz = int(unpackFz(cm.x));
    uint Lc = cellLevel(cm.z);
    int sc = int(1u << Lc);
    float qw = curCellWest(cid, cx, cz, Lc, sc);
    float qe = curCellEast(cid, cx, cz, Lc, sc);
    float qn = curCellNorth(cid, cx, cz, Lc, sc);
    float qs = curCellSouth(cid, cx, cz, Lc, sc);
    maxAbsQ = max(max(abs(qw), abs(qe)), max(abs(qn), abs(qs)));
    float ow = max(-qw, 0.0);
    float oe = max(qe, 0.0);
    float on = max(-qn, 0.0);
    float os = max(qs, 0.0);
    outSumQ = (ow + oe) + (on + os);
    outVecQ = length(vec4(ow, oe, on, os));
}

void main() {
    bool initMode = (modeFlags & 1u) != 0u;
    bool firstWindow = (modeFlags & 2u) != 0u;
    bool forceAllDue = (modeFlags & 4u) != 0u;

    uint pi;
    if (initMode) {
        if (stageArg == 1u) {
            uint idx = flatGlobalId1D();
            uint tid = idx >> 8u;
            if (tid >= tileList[0]) return;
            uint packedTile = tileList[tid + 1u];
            uint pxT = (packedTile & 0xffffu) * 16u + (idx & 15u);
            uint pzT = (packedTile >> 16u) * 16u + ((idx >> 4u) & 15u);
            if (pxT >= params.width || pzT >= params.height) return;
            pi = P_xz(pxT, pzT);
            if (pi == WALL_IDX || pi >= params.cellCount) return;
        } else {
            pi = flatGlobalId1D();
            if (pi >= params.cellCount) return;
        }
    } else {
        uint idx = flatGlobalId1D();
        if (idx >= rctrl.parentCount) return;
        pi = reclassParents[idx];
        if (pi >= params.cellCount) return;
    }

    uint drySt = packClassState(AMR_DRY_LEVEL, AMR_DRY_LEVEL, 0u, 0u);
    uint tFlags = terrainFlags(pi);
    if ((tFlags & 0x01000000u) == 0u) {
        if (parentClass[pi].stateA != drySt || parentClass[pi].stateB != drySt) {
            parentClass[pi] = ParentClass(drySt, drySt, 0.0, 0.0);
        }
        return;
    }

    uint entry = dirCur[pi];
    uint curLvl = (entry != 0u) ? dirLevel(entry) : AMR_DRY_LEVEL;
    uint curClk = (entry != 0u) ? dirClock(entry) : 0u;

    if (initMode) {
        vec4 dynS0 = dyn_in[pi].s0;
        float sup = prior[pi].s0.w;

        // Fast dry skip on initMode: avoid writing parentWork or touching cells/profiles on bone-dry parents.
        // Stage 10 lazily initializes parentWork from dyn_in/prior if a dry collar is admitted later.
        if (entry == 0u && dynS0.z <= 0.0 && sup <= 0.0) {
            if (parentClass[pi].stateA != drySt || parentClass[pi].stateB != drySt) {
                parentClass[pi] = ParentClass(drySt, drySt, 0.0, 0.0);
            }
            return;
        }

        parentWork[pi].soil.xy = dynS0.yw;
        if (firstWindow || entry == 0u) {
            parentWork[pi].soil.zw = vec2(0.0);
        }
        parentWork[pi].prev.z = sup;
    } else if (entry == 0u && parentWork[pi].prev.z <= 0.0) {
        parentWork[pi].prev.w = 0.0;
        if (parentClass[pi].stateA != drySt || parentClass[pi].stateB != drySt) {
            parentClass[pi] = ParentClass(drySt, drySt, 0.0, 0.0);
        }
        return;
    }

    uint px, pz;
    packedParentXZ(pi, params.dirLen, px, pz);
    uint i = pz * params.width + px;
    uint l3Node = l3NodeOfParent(pi, px, pz, params.pageCols, params.width);
    bool useL3Due = ((params.flags & AMR_FLAG_USE_L3_DUE) != 0u) && !initMode && !forceAllDue && (rctrl.pad1 == 0u);
    bool isDue = !useL3Due || (l3Due[l3Node] != 0u);

    // Fast path for non-due wet parents: read depths only, wake immediately on CFL, partly-wet, or active stress
    if (!isDue && entry != 0u) {
        uint base = dirBase(entry);
        float H = 0.0;
        float maxH = 0.0;
        float minH = 1e30;
        float maxStress = 0.0;
        if (curLvl >= 2u) {
            H = cellsCur[base].geom.y;
            maxH = H;
            minH = H;
        } else if (curLvl == 1u) {
            float sumH = 0.0;
            for (uint k = 0u; k < 4u; k++) {
                float hk = cellsCur[base + k].geom.y;
                sumH += hk;
                maxH = max(maxH, hk);
                minH = min(minH, hk);
            }
            H = 0.25 * sumH;
        } else {
            float sumH = 0.0;
            for (uint k = 0u; k < 16u; k++) {
                vec4 g = cellsCur[base + k].geom;
                float hk = g.y;
                sumH += hk;
                maxH = max(maxH, hk);
                minH = min(minH, hk);
                maxStress = max(maxStress, g.w);
            }
            H = 0.0625 * sumH;
        }

        float wCur = cellWidthM(curLvl);
        float dtCur = dtForClock(params.dt_sec, curClk);
        bool cflEmergency = (2.0 * params.gravity * maxH * dtCur * dtCur >= (0.75 * wCur) * (0.75 * wCur));
        bool partlyWetNow = (H > 0.0 && minH <= 0.0 && maxH >= AMR_PARTWET_DEPTH_MIN) && (curLvl > 0u);
        bool depthSurge = ((curLvl > 0u || curClk > 0u) && H > 1.25 * max(parentWork[pi].prev.x, 1e-4));
        bool stressWake = (curLvl == 0u && curClk > 0u && maxStress > 0.0);
        if (!cflEmergency && !partlyWetNow && !depthSurge && !stressWake && H > 0.0) {
            if (parentWork[pi].prev.w != H) parentWork[pi].prev.w = H;
            ParentClass prevCls = parentClass[pi];
            uint prevMob = classMob(prevCls.stateA);
            uint mob = (prevMob & (AMR_MOB_GRAIN | AMR_MOB_HARD_L0 | AMR_MOB_ERODE_K0))
                     | ((minH <= 0.0) ? (prevMob & AMR_MOB_PARTWET) : 0u)
                     | AMR_MOB_WET
                     | ((curLvl == 0u) ? AMR_MOB_HARD_L0 : 0u);
            uint prevSpeed8 = classExtra(prevCls.stateA);
            uint ratio8 = encodeMinHRatio8(minH, maxH);
            uint stA = packClassState(curLvl, curClk, mob, prevSpeed8);
            uint stB = packClassState(curLvl, curClk, mob, ratio8);
            if (prevCls.stateA != stA || prevCls.stateB != stB || prevCls.maxH != maxH) {
                parentClass[pi] = ParentClass(stA, stB, maxH, prevCls.maxQ);
            }
            markBlockAndCollar8(px, pz);
            return;
        }
        isDue = true;
    }

    float H = 0.0;
    float maxH = 0.0;
    float minH = 1e30;
    float Q = 0.0;
    float outQ = 0.0;
    float maxOutV = 0.0;
    float maxStress = 0.0;

    if (initMode) {
        float targetH = dyn_in[pi].s0.z;
        if (entry != 0u) {
            uint base = dirBase(entry);
            float oldH = 0.0;
            float oldMaxH = 0.0;
            float oldMinH = 1e30;
            if (curLvl >= 2u) {
                oldH = cellsCur[base].geom.y;
                oldMaxH = oldH;
                oldMinH = oldH;
                float qAbs, qOutSum, qOutVec;
                cellFluxStats(base, qAbs, qOutSum, qOutVec);
                Q = qAbs;
                outQ = qOutVec;
                if (oldH > 1e-4) maxOutV = qOutSum / max(oldH, 0.002);
            } else if (curLvl == 1u) {
                float sumH = 0.0;
                for (uint k = 0u; k < 4u; k++) {
                    float hk = cellsCur[base + k].geom.y;
                    sumH += hk;
                    oldMaxH = max(oldMaxH, hk);
                    oldMinH = min(oldMinH, hk);
                    float qAbs, qOutSum, qOutVec;
                    cellFluxStats(base + k, qAbs, qOutSum, qOutVec);
                    Q = max(Q, qAbs);
                    outQ = max(outQ, qOutVec);
                    if (hk > 1e-4) maxOutV = max(maxOutV, qOutSum / max(hk, 0.002));
                }
                oldH = 0.25 * sumH;
            } else {
                precise float vol = 0.0, carry = 0.0;
                for (uint k = 0u; k < 16u; k++) {
                    float hk = cellsCur[base + k].geom.y;
                    precise float inc = hk - carry;
                    precise float upd = vol + inc;
                    carry = (upd - vol) - inc;
                    vol = upd;
                    oldMaxH = max(oldMaxH, hk);
                    oldMinH = min(oldMinH, hk);
                    float qAbs, qOutSum, qOutVec;
                    cellFluxStats(base + k, qAbs, qOutSum, qOutVec);
                    Q = max(Q, qAbs);
                    outQ = max(outQ, qOutVec);
                    if (hk > 1e-4) maxOutV = max(maxOutV, qOutSum / max(hk, 0.002));
                    maxStress = max(maxStress, cellsCur[base + k].geom.w);
                }
                oldH = vol * 0.0625;
            }

            if (targetH <= 0.0) {
                H = 0.0;
                maxH = 0.0;
                minH = 0.0;
                Q = 0.0;
                outQ = 0.0;
                maxOutV = 0.0;
                maxStress = 0.0;
            } else if (oldH != targetH) {
                H = targetH;
                if (oldH > targetH) {
                    float sc = (oldH > 0.0) ? (targetH / oldH) : 0.0;
                    maxH = oldMaxH * sc;
                    minH = oldMinH * sc;
                    float scV = max(targetH, 0.002) / max(oldH, 0.002);
                    if (scV > 1e-4) maxOutV /= scV;
                } else {
                    float add = targetH - oldH;
                    maxH = oldMaxH + add;
                    minH = oldMinH + add;
                }
            } else {
                H = oldH;
                maxH = oldMaxH;
                minH = oldMinH;
            }
        } else {
            H = targetH;
            if (targetH > 0.0) {
                uint rBase = reliefPi(pi);
                uint bSlot = bedSlotAt(pi);
                if (rBase != 0u || bSlot != 0u) {
                    vec2 sl = grades(i, rBase);
                    float floorZ;
                    float level = solveActiveSetLevel(i, pi, rBase, sl, targetH, floorZ);
                    maxH = 0.0;
                    minH = 1e30;
                    for (uint k = 0u; k < 16u; k++) {
                        precise float hk = max(0.0, level - ((localBed(k, rBase, sl) + bedChangeAt(pi, k)) - floorZ));
                        maxH = max(maxH, hk);
                        minH = min(minH, hk);
                    }
                } else {
                    maxH = targetH;
                    minH = targetH;
                }
                Q = max(abs(dyn_in[pi].s1.x), abs(dyn_in[pi].s1.y));
                outQ = length(vec2(dyn_in[pi].s1.x, dyn_in[pi].s1.y));
                maxOutV = (H > 1e-4) ? ((abs(dyn_in[pi].s1.x) + abs(dyn_in[pi].s1.y)) / max(H, 0.002)) : 0.0;
            } else {
                maxH = 0.0;
                minH = 0.0;
                Q = 0.0;
                outQ = 0.0;
                maxOutV = 0.0;
            }
        }

        // Observe initial peak depth BEFORE clock selection for exact tick-0 wave refinement
        if (maxH > 0.0) {
            float dl = 0.25 * params.dx;
            if (2.0 * params.gravity * maxH * params.dt_sec * params.dt_sec >= dl * dl) {
                atomicMax(ctrl.deepestBits, floatBitsToUint(maxH));
            }
        }
    } else if (entry != 0u) {
        uint base = dirBase(entry);
        if (curLvl >= 2u) {
            H = cellsCur[base].geom.y;
            maxH = H;
            minH = H;
            float qAbs, qOutSum, qOutVec;
            cellFluxStats(base, qAbs, qOutSum, qOutVec);
            Q = qAbs;
            outQ = qOutVec;
            if (H > 1e-4) maxOutV = qOutSum / max(H, 0.002);
        } else if (curLvl == 1u) {
            float sumH = 0.0;
            for (uint k = 0u; k < 4u; k++) {
                float hk = cellsCur[base + k].geom.y;
                sumH += hk;
                maxH = max(maxH, hk);
                minH = min(minH, hk);
                float qAbs, qOutSum, qOutVec;
                cellFluxStats(base + k, qAbs, qOutSum, qOutVec);
                Q = max(Q, qAbs);
                outQ = max(outQ, qOutVec);
                if (hk > 1e-4) maxOutV = max(maxOutV, qOutSum / max(hk, 0.002));
            }
            H = 0.25 * sumH;
        } else {
            float sumH = 0.0;
            for (uint k = 0u; k < 16u; k++) {
                float hk = cellsCur[base + k].geom.y;
                sumH += hk;
                maxH = max(maxH, hk);
                minH = min(minH, hk);
                float qAbs, qOutSum, qOutVec;
                cellFluxStats(base + k, qAbs, qOutSum, qOutVec);
                Q = max(Q, qAbs);
                outQ = max(outQ, qOutVec);
                if (hk > 1e-4) maxOutV = max(maxOutV, qOutSum / max(hk, 0.002));
                maxStress = max(maxStress, cellsCur[base + k].geom.w);
            }
            H = 0.0625 * sumH;
        }
    } else {
        minH = 0.0;
    }

    parentWork[pi].prev.w = H;

    bool willPond = (parentWork[pi].prev.z > 0.0);
    if (H <= 0.0 && !willPond) {
        uint dryDueSt = packClassState(AMR_DRY_LEVEL, AMR_DRY_LEVEL, AMR_MOB_DUE, 0u);
        parentClass[pi] = ParentClass(dryDueSt, dryDueSt, 0.0, 0.0);
        if (entry != 0u) {
            uint bCols = blockCols8();
            markCandidateBlock8(px >> 3u, pz >> 3u, bCols, bCols * blockRows8(), rctrl.blockEpoch);
        }
        return;
    }

    float regNow = max(0.0, terrainSoil(pi) + bedMeanAt(pi));
    bool grainMob = false;
    bool erodeK0 = false;
    float hMobEval = max(maxH, max(0.0, parentWork[pi].prev.z));
    if (regNow > 0.0 && hMobEval > 0.0) {
        float d50 = terrainGrain(pi);
        float grainN = min(params.manning_n, pow(d50, 1.0 / 6.0) / 21.1);
        float thetaFlow = (maxH > 1e-4 && outQ > 0.0)
            ? (grainN * grainN * (outQ / maxH) * (outQ / maxH) / (1.65 * d50 * pow(maxH, 1.0 / 3.0)))
            : 0.0;
        bool slopeRestMob = false;
        bool slopeRestK0 = false;
        if (Q == 0.0 && hMobEval >= AMR_PARTWET_DEPTH_MIN) {
            float slopeMag = downhillSlopeMag(i, pi);
            float skinRatio = grainN / params.manning_n;
            float thetaSlope = (skinRatio * skinRatio) * (hMobEval * slopeMag) / (1.65 * d50);
            slopeRestMob = (thetaSlope >= 0.75 * AMR_SHIELDS_CRIT);
            slopeRestK0 = (thetaSlope >= AMR_SHIELDS_PIN_K0);
        }
        grainMob = (thetaFlow >= AMR_SHIELDS_PROMOTE)
                || slopeRestMob
                || (maxStress > 0.0);
        erodeK0 = (thetaFlow >= AMR_SHIELDS_PIN_K0)
               || slopeRestK0
               || (maxStress > 0.0);
    }

    bool partlyWet = (H > 0.0 && minH <= 0.0);
    bool hasOutlet = (tFlags & 0x02000000u) != 0u;
    bool hasRelief = (reliefPi(pi) != 0u);
    bool hasBed = (bedSlotAt(pi) != 0u);
    bool partlyWetFine = partlyWet && (maxH >= AMR_PARTWET_DEPTH_MIN || Q >= params.varT || hasOutlet || grainMob);
    bool hardL0 = (params.maxLevel == 0u || partlyWetFine || hasOutlet || hasRelief || hasBed || grainMob);

    uint mob = (grainMob ? AMR_MOB_GRAIN : 0u)
             | AMR_MOB_WET
             | (hardL0 ? AMR_MOB_HARD_L0 : 0u)
             | AMR_MOB_DUE
             | (partlyWetFine ? AMR_MOB_PARTWET : 0u)
             | (erodeK0 ? AMR_MOB_ERODE_K0 : 0u);
    float t1 = params.varT;
    float t0 = 10.0 * t1;
    uint qLvl = (Q >= t0 || (entry != 0u && curLvl == 0u && Q >= AMR_VAR_DEADBAND * t0)) ? 0u
              : ((Q >= t1 || (entry != 0u && curLvl <= 1u && Q >= AMR_VAR_DEADBAND * t1)) ? 1u
              : 2u);
    uint lvl = hardL0 ? 0u : min(qLvl, params.maxLevel);
    uint speed8 = encodeMaxSpeed8(maxOutV);
    uint ratio8 = encodeMinHRatio8(minH, maxH);

    uint stA = packClassState(lvl, curClk, mob, speed8);
    uint stB = packClassState(lvl, curClk, mob, ratio8);
    parentClass[pi] = ParentClass(stA, stB, maxH, Q);
    markBlockAndCollar8(px, pz);
}
#endif

// ============================================================================
// STAGE 1: Dry-collar admission + Neighbor mobilize + VarRule + Bank Sill Guard
//          Reads stateA (read-only), writes stateB (self-only) -> 100% race-free
// ============================================================================
#if ROUTING_PHASE == 1
uint wetLevelAt(int x, int z, int w, int h) {
    if (x < 0 || z < 0 || x >= w || z >= h) return AMR_DRY_LEVEL;
    uint pNb = P_xz(uint(x), uint(z));
    if (pNb == WALL_IDX) return AMR_DRY_LEVEL;
    uint stNb = parentClass[pNb].stateA;
    if ((classMob(stNb) & AMR_MOB_WET) == 0u) return AMR_DRY_LEVEL;
    return classLevel(stNb);
}

bool isGrainMobAt(int x, int z, int w, int h) {
    if (x < 0 || z < 0 || x >= w || z >= h) return false;
    uint pNb = P_xz(uint(x), uint(z));
    if (pNb == WALL_IDX) return false;
    return (classMob(parentClass[pNb].stateA) & AMR_MOB_GRAIN) != 0u;
}

uint effectiveWetLevelAt(int x, int z, int w, int h) {
    uint lv = wetLevelAt(x, z, w, h);
    if (lv == 0u || lv == AMR_DRY_LEVEL) return lv;
    if (isGrainMobAt(x - 1, z, w, h) || isGrainMobAt(x + 1, z, w, h)
     || isGrainMobAt(x, z - 1, w, h) || isGrainMobAt(x, z + 1, w, h)) {
        return 0u;
    }
    return lv;
}

bool isActiveFrontDownhill(int x, int z, int w, int h, float elevSelf) {
    if (x < 0 || z < 0 || x >= w || z >= h) return false;
    uint pNb = P_xz(uint(x), uint(z));
    if (pNb == WALL_IDX) return false;
    uint stNb = parentClass[pNb].stateA;
    uint mb = classMob(stNb);
    if ((mb & AMR_MOB_WET) == 0u) return false;
    bool fastOrActive = ((mb & (AMR_MOB_GRAIN | AMR_MOB_PARTWET | AMR_MOB_ERODE_K0)) != 0u)
                     || (decodeMaxSpeed(stNb) >= 0.5);
    if (!fastOrActive) return false;
    float stageNb = (terrainHeight(pNb) - params.datumMeters) + parentClass[pNb].maxH;
    return elevSelf <= stageNb + 0.5;
}

float wetDepthDiffXZ(uint x, uint z, float H, float wP) {
    uint pNb = P_xz(x, z);
    if (pNb == WALL_IDX || (terrainFlags(pNb) & 0x01000000u) == 0u) return 0.0;
    float hNb = parentWork[pNb].prev.w;
    if (hNb <= 0.0) return 0.0;
    uint eNb = dirCur[pNb];
    float wNb = max(2.0, cellWidthM((eNb != 0u) ? dirLevel(eNb) : 0u));
    return abs(H - hNb) * (4.0 / (wP + wNb));
}

bool checkBankNeighborXZ(uint x, uint z, uint nb, float elevP, float maxHP, vec2 gP, float signX, float signZ) {
    uint pNb = P_xz(x, z);
    if (pNb == WALL_IDX || (terrainFlags(pNb) & 0x01000000u) == 0u) return false;
    uint stNb = parentClass[pNb].stateA;
    if ((classMob(stNb) & AMR_MOB_WET) == 0u) return false;
    if (bedSlotAt(pNb) != 0u) return true;
    float maxHNb = parentClass[pNb].maxH;
    if (maxHNb < 0.05 || maxHNb <= maxHP + 0.02) return false;
    float elevNb = terrainHeight(pNb) - params.datumMeters;
    if (elevNb >= elevP && relief(nb) == 0u) return false;
    float zFaceMin = (signX != 0.0)
        ? (elevP + 1.5 * signX * gP.x - 1.5 * abs(gP.y))
        : (elevP + 1.5 * signZ * gP.y - 1.5 * abs(gP.x));
    float stageNb = elevNb + maxHNb;
    return (stageNb + 0.15 >= zFaceMin);
}

shared uint sActCount;
shared uint sActBase;

void main() {
    uint bIdx = flatGroupId1D();
    if (bIdx >= rctrl.blockCount) return;

    uint bTotal = totalBlocks8();
    uint packedBlock = reclassBlocks[bTotal + bIdx];
    uint pxU = (packedBlock & 0xffffu) * 8u + gl_LocalInvocationID.x;
    uint pzU = (packedBlock >> 16u) * 8u + gl_LocalInvocationID.y;
    uint w = params.width;
    uint h = params.height;

    if (gl_LocalInvocationIndex == 0u) sActCount = 0u;
    barrier();

    uint pi = WALL_IDX;
    bool keepParent = false;

    if (pxU < w && pzU < h) {
        uint i = pzU * w + pxU;
        pi = P_xz(pxU, pzU);
        if (pi != WALL_IDX && pi < params.cellCount && (terrainFlags(pi) & 0x01000000u) != 0u) {
            uint stA = parentClass[pi].stateA;
            uint stB = parentClass[pi].stateB;
            uint lvl = classLevel(stA);
            uint clk = classClock(stA);
            uint mob = classMob(stA);
            uint ratio8 = classExtra(stB);

            int px = int(pxU);
            int pz = int(pzU);
            int iw = int(w);
            int ih = int(h);

            if (lvl == AMR_DRY_LEVEL) {
                uint lW = effectiveWetLevelAt(px - 1, pz, iw, ih);
                uint lE = effectiveWetLevelAt(px + 1, pz, iw, ih);
                uint lN = effectiveWetLevelAt(px, pz - 1, iw, ih);
                uint lS = effectiveWetLevelAt(px, pz + 1, iw, ih);
                uint minNbWet = min(min(lW, lE), min(lN, lS));
                if (minNbWet != AMR_DRY_LEVEL) {
                    uint minWetLvl = min(min(2u, params.maxLevel), minNbWet);
                    bool forceFine = (reliefPi(pi) != 0u)
                                  || (bedSlotAt(pi) != 0u)
                                  || ((terrainFlags(pi) & 0x02000000u) != 0u);
                    lvl = forceFine ? 0u : minWetLvl;
                    if (lvl == 0u) mob |= AMR_MOB_HARD_L0;
                } else if ((params.flags & AMR_FLAG_DRY_COLLAR_2RINGS) != 0u) {
                    bool ring2 = (effectiveWetLevelAt(px - 2, pz, iw, ih) == 0u) || (effectiveWetLevelAt(px + 2, pz, iw, ih) == 0u)
                              || (effectiveWetLevelAt(px, pz - 2, iw, ih) == 0u) || (effectiveWetLevelAt(px, pz + 2, iw, ih) == 0u)
                              || (effectiveWetLevelAt(px - 1, pz - 1, iw, ih) == 0u) || (effectiveWetLevelAt(px + 1, pz - 1, iw, ih) == 0u)
                              || (effectiveWetLevelAt(px - 1, pz + 1, iw, ih) == 0u) || (effectiveWetLevelAt(px + 1, pz + 1, iw, ih) == 0u);
                    if (ring2) {
                        bool forceFine = (reliefPi(pi) != 0u) || (bedSlotAt(pi) != 0u);
                        if (!forceFine) {
                            float elevSelf = terrainHeight(pi) - params.datumMeters;
                            forceFine = isActiveFrontDownhill(px - 2, pz, iw, ih, elevSelf)
                                     || isActiveFrontDownhill(px + 2, pz, iw, ih, elevSelf)
                                     || isActiveFrontDownhill(px, pz - 2, iw, ih, elevSelf)
                                     || isActiveFrontDownhill(px, pz + 2, iw, ih, elevSelf)
                                     || isActiveFrontDownhill(px - 1, pz - 1, iw, ih, elevSelf)
                                     || isActiveFrontDownhill(px + 1, pz - 1, iw, ih, elevSelf)
                                     || isActiveFrontDownhill(px - 1, pz + 1, iw, ih, elevSelf)
                                     || isActiveFrontDownhill(px + 1, pz + 1, iw, ih, elevSelf);
                        }
                        lvl = forceFine ? 0u : min(1u, params.maxLevel);
                        if (forceFine) mob |= AMR_MOB_HARD_L0;
                    }
                }
                uint newStB = packClassState(lvl, clk, mob, ratio8);
                if (newStB != stB) parentClass[pi].stateB = newStB;
            } else {
                bool nbMob = isGrainMobAt(px - 1, pz, iw, ih) || isGrainMobAt(px + 1, pz, iw, ih)
                          || isGrainMobAt(px, pz - 1, iw, ih) || isGrainMobAt(px, pz + 1, iw, ih);
                if (nbMob) {
                    lvl = 0u;
                    mob |= AMR_MOB_HARD_L0 | AMR_MOB_NB_MOB;
                } else {
                    // Fast Variation spatial rule: varScore = max(Q, varCGrad * dH) with 0.75x downward deadband
                    if (((mob & AMR_MOB_DUE) != 0u) && ((mob & AMR_MOB_HARD_L0) == 0u)) {
                        float H = parentWork[pi].prev.w;
                        float Q = parentClass[pi].maxQ;
                        uint entryP = dirCur[pi];
                        uint lvlP = (entryP != 0u) ? dirLevel(entryP) : 0u;
                        float wP = max(2.0, cellWidthM(lvlP));

                        float dH = 0.0;
                        if (px > 0)      dH = max(dH, wetDepthDiffXZ(pxU - 1u, pzU, H, wP));
                        if (px + 1 < iw) dH = max(dH, wetDepthDiffXZ(pxU + 1u, pzU, H, wP));
                        if (pz > 0)      dH = max(dH, wetDepthDiffXZ(pxU, pzU - 1u, H, wP));
                        if (pz + 1 < ih) dH = max(dH, wetDepthDiffXZ(pxU, pzU + 1u, H, wP));

                        float varScore = max(Q, params.varCGrad * dH);
                        float t1 = params.varT;
                        float t0 = 10.0 * t1;
                        uint nextL;
                        if (entryP == 0u) {
                            if (varScore >= t0)      nextL = 0u;
                            else if (varScore >= t1) nextL = 1u;
                            else                     nextL = 2u;
                        } else {
                            if (varScore >= t0 || (lvlP == 0u && varScore >= AMR_VAR_DEADBAND * t0))      nextL = 0u;
                            else if (varScore >= t1 || (lvlP <= 1u && varScore >= AMR_VAR_DEADBAND * t1)) nextL = 1u;
                            else                                                                          nextL = 2u;
                        }
                        lvl = min(nextL, params.maxLevel);
                    }

                    // Physical channel-bank sill guard
                    if ((params.flags & AMR_FLAG_BANK_GUARD) != 0u && lvl > 0u) {
                        float elevP = terrainHeight(pi) - params.datumMeters;
                        float maxHP = parentClass[pi].maxH;
                        vec2 gP = grades(i, 0u);
                        bool protectBank = false;
                        if (px > 0)      protectBank = protectBank || checkBankNeighborXZ(pxU - 1u, pzU, i - 1u, elevP, maxHP, gP, -1.0, 0.0);
                        if (!protectBank && px + 1 < iw) protectBank = protectBank || checkBankNeighborXZ(pxU + 1u, pzU, i + 1u, elevP, maxHP, gP, 1.0, 0.0);
                        if (!protectBank && pz > 0)      protectBank = protectBank || checkBankNeighborXZ(pxU, pzU - 1u, i - w, elevP, maxHP, gP, 0.0, -1.0);
                        if (!protectBank && pz + 1 < ih) protectBank = protectBank || checkBankNeighborXZ(pxU, pzU + 1u, i + w, elevP, maxHP, gP, 0.0, 1.0);
                        if (protectBank) {
                            lvl = 0u;
                            mob |= AMR_MOB_HARD_L0;
                        }
                    }
                }
                uint newStB = packClassState(lvl, clk, mob, ratio8);
                if (newStB != stB) parentClass[pi].stateB = newStB;
            }

            keepParent = (lvl != AMR_DRY_LEVEL) || (dirCur[pi] != 0u);
        }
    }

    uint localSlot = keepParent ? atomicAdd(sActCount, 1u) : 0u;
    barrier();
    if (gl_LocalInvocationIndex == 0u && sActCount > 0u) {
        sActBase = atomicAdd(rctrl.parentCount, sActCount);
    }
    barrier();
    if (keepParent) {
        uint gSlot = sActBase + localSlot;
        if (gSlot < params.cellCount) reclassParents[gSlot] = pi;
    }
}
#endif

// ============================================================================
// STAGE 2: Bottom-up quadtree spatial merge-up (L2 -> L3 -> L4 -> L5)
//          Reads stateB, writes stateA. Uniform 8x8 barriers for arbitrary (w, h).
// ============================================================================
#if ROUTING_PHASE == 2
shared uint sMergeLvl[8][8];
shared uint sMergeFlags[8][8]; // bit 0: AMR_MOB_DUE, bit 1: wet && no rockCode (eligible for L >= 3)
shared float sMergeElev[8][8];
shared float sMergeH[8][8];
shared float sMergeMaxH[8][8];
shared float sMergeMinH[8][8];
shared uint sHasSuper;

void main() {
    uint bIdx = flatGroupId1D();
    if (bIdx >= rctrl.blockCount) return;

    uint bTotal = totalBlocks8();
    uint packedBlock = reclassBlocks[bTotal + bIdx];
    uint lx = gl_LocalInvocationID.x;
    uint ly = gl_LocalInvocationID.y;
    uint px = (packedBlock & 0xffffu) * 8u + lx;
    uint pz = (packedBlock >> 16u) * 8u + ly;
    uint w = params.width;
    uint h = params.height;

    if (gl_LocalInvocationIndex == 0u) sHasSuper = 0u;

    uint pi = WALL_IDX;
    bool inBasin = false;
    uint stB = packClassState(AMR_DRY_LEVEL, AMR_DRY_LEVEL, 0u, 0u);

    if (px < w && pz < h) {
        pi = P_xz(px, pz);
        if (pi != WALL_IDX && (terrainFlags(pi) & 0x01000000u) != 0u) {
            inBasin = true;
            stB = parentClass[pi].stateB;
        }
    }

    if (inBasin) {
        uint mobB = classMob(stB);
        bool canMergeUp = ((mobB & AMR_MOB_WET) != 0u) && ((terrainFlags(pi) >> 26u) == 0u);
        sMergeLvl[ly][lx] = classLevel(stB);
        sMergeFlags[ly][lx] = (((mobB & AMR_MOB_DUE) != 0u) ? 1u : 0u) | (canMergeUp ? 2u : 0u);
        sMergeElev[ly][lx] = terrainHeight(pi) - params.datumMeters;
        float maxH = parentClass[pi].maxH;
        sMergeH[ly][lx] = parentWork[pi].prev.w;
        sMergeMaxH[ly][lx] = maxH;
        sMergeMinH[ly][lx] = decodeMinH(stB, maxH);
    } else {
        sMergeLvl[ly][lx] = AMR_DRY_LEVEL;
        sMergeFlags[ly][lx] = 0u;
        sMergeElev[ly][lx] = 0.0;
        sMergeH[ly][lx] = 0.0;
        sMergeMaxH[ly][lx] = 0.0;
        sMergeMinH[ly][lx] = 0.0;
    }
    barrier();

    bool useL3Due = ((params.flags & AMR_FLAG_USE_L3_DUE) != 0u) && ((modeFlags & 5u) == 0u);
    if (params.maxLevel >= 3u) {
        for (uint L = 3u; L <= params.maxLevel; L++) {
            uint B = 1u << (L - 2u);
            uint B2 = B >> 1u;
            if (((lx & (B - 1u)) == 0u) && ((ly & (B - 1u)) == 0u)) {
                bool allReady = true;
                float z00 = 0.0, z10 = 0.0, z01 = 0.0, z11 = 0.0;
                for (uint dz = 0u; dz < B; dz++) {
                    for (uint dx = 0u; dx < B; dx++) {
                        if (sMergeLvl[ly + dz][lx + dx] != L - 1u) { allReady = false; break; }
                        uint mf = sMergeFlags[ly + dz][lx + dx];
                        if ((mf & 2u) == 0u) { allReady = false; break; }
                        if (useL3Due && (mf & 1u) == 0u) { allReady = false; break; }
                        float e = sMergeElev[ly + dz][lx + dx];
                        if (dz < B2) {
                            if (dx < B2) z00 += e; else z10 += e;
                        } else {
                            if (dx < B2) z01 += e; else z11 += e;
                        }
                    }
                    if (!allReady) break;
                }
                if (allReady) {
                    float invQ = 1.0 / float(B2 * B2);
                    z00 *= invQ; z10 *= invQ; z01 *= invQ; z11 *= invQ;
                    float zMean = 0.25 * (z00 + z10 + z01 + z11);
                    float dzDx = 0.5 * ((z10 + z11) - (z00 + z01)) / float(B2);
                    float dzDz = 0.5 * ((z01 + z11) - (z00 + z10)) / float(B2);
                    float halfCenter = 0.5 * float(B - 1u);
                    float maxDev = 0.0;
                    for (uint dz = 0u; dz < B; dz++) {
                        float offZ = float(dz) - halfCenter;
                        for (uint dx = 0u; dx < B; dx++) {
                            float offX = float(dx) - halfCenter;
                            float zPlane = zMean + dzDx * offX + dzDz * offZ;
                            maxDev = max(maxDev, abs(sMergeElev[ly + dz][lx + dx] - zPlane));
                        }
                    }
                    bool depthSmooth = false;
                    if (maxDev <= params.epsZ) {
                        float sumH = 0.0;
                        float bMaxH = 0.0;
                        float bMinH = 1e30;
                        for (uint dz = 0u; dz < B; dz++) {
                            for (uint dx = 0u; dx < B; dx++) {
                                sumH += sMergeH[ly + dz][lx + dx];
                                bMaxH = max(bMaxH, sMergeMaxH[ly + dz][lx + dx]);
                                bMinH = min(bMinH, sMergeMinH[ly + dz][lx + dx]);
                            }
                        }
                        float meanH = sumH / float(B * B);
                        depthSmooth = (bMaxH - bMinH) <= 0.25 * meanH;
                    }
                    if (depthSmooth) {
                        for (uint dz = 0u; dz < B; dz++) {
                            for (uint dx = 0u; dx < B; dx++) {
                                sMergeLvl[ly + dz][lx + dx] = L;
                            }
                        }
                    }
                }
            }
            barrier();
        }
    }

    if (inBasin) {
        uint outLvl = sMergeLvl[ly][lx];
        uint curA = parentClass[pi].stateA;
        uint speed8 = classExtra(curA);
        uint nxtA = packClassState(outLvl, classClock(stB), classMob(stB), speed8);
        if (nxtA != curA) parentClass[pi].stateA = nxtA;
        if (outLvl >= 3u && outLvl != AMR_DRY_LEVEL) {
            atomicOr(sHasSuper, 1u);
        }
    }
    barrier();
    if (gl_LocalInvocationIndex == 0u && sHasSuper != 0u) {
        uint slot = atomicAdd(rctrl.superBlockCount, 1u);
        if (slot < bTotal) {
            reclassBlocks[2u * bTotal + slot] = packedBlock;
        }
    }
}
#endif

// ============================================================================
// STAGE 3: 2:1 spatial balance clamp (ping-pong stateA <-> stateB)
// ============================================================================
#if ROUTING_PHASE == 3
shared uint sBalChanged;

uint readLvlPi(uint pNb, bool readB) {
    return classLevel(readB ? parentClass[pNb].stateB : parentClass[pNb].stateA);
}

uint readLvlXZ(uint x, uint z, bool readB) {
    uint pNb = P_xz(x, z);
    if (pNb == WALL_IDX) return AMR_DRY_LEVEL;
    return readLvlPi(pNb, readB);
}

void main() {
    if (gl_LocalInvocationID.x == 0u) sBalChanged = 0u;
    barrier();

    uint idx = flatGlobalId1D();
    bool changed = false;
    if (idx < rctrl.parentCount) {
        uint pi = reclassParents[idx];
        if (pi < params.cellCount) {
            bool readB = (stageArg & 1u) != 0u;
            uint origL = readLvlPi(pi, readB);
            uint myL = origL;
            if (myL != AMR_DRY_LEVEL && myL > 0u) {
                if (pageColumns != 0u) {
                    uint rem = pi % 729u;
                    uint lx = rem % 27u;
                    uint lz = rem / 27u;
                    if (lx > 0u && lx < 26u && lz > 0u && lz < 26u) {
                        uint nl = readLvlPi(pi - 1u, readB);
                        if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        nl = readLvlPi(pi + 1u, readB);
                        if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        nl = readLvlPi(pi - 27u, readB);
                        if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        nl = readLvlPi(pi + 27u, readB);
                        if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                    } else {
                        uint w = params.width;
                        uint h = params.height;
                        uint px, pz;
                        packedParentXZ(pi, params.dirLen, px, pz);
                        if (lx > 0u) {
                            uint nl = readLvlPi(pi - 1u, readB);
                            if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        } else if (px > 0u) {
                            uint nl = readLvlXZ(px - 1u, pz, readB);
                            if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        }
                        if (lx < 26u) {
                            uint nl = readLvlPi(pi + 1u, readB);
                            if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        } else if (px + 1u < w) {
                            uint nl = readLvlXZ(px + 1u, pz, readB);
                            if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        }
                        if (lz > 0u) {
                            uint nl = readLvlPi(pi - 27u, readB);
                            if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        } else if (pz > 0u) {
                            uint nl = readLvlXZ(px, pz - 1u, readB);
                            if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        }
                        if (lz < 26u) {
                            uint nl = readLvlPi(pi + 27u, readB);
                            if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        } else if (pz + 1u < h) {
                            uint nl = readLvlXZ(px, pz + 1u, readB);
                            if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                        }
                    }
                } else {
                    uint w = params.width;
                    uint h = params.height;
                    uint px = pi % w;
                    uint pz = pi / w;
                    if (px > 0u) {
                        uint nl = readLvlPi(pi - 1u, readB);
                        if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                    }
                    if (px + 1u < w) {
                        uint nl = readLvlPi(pi + 1u, readB);
                        if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                    }
                    if (pz > 0u) {
                        uint nl = readLvlPi(pi - w, readB);
                        if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                    }
                    if (pz + 1u < h) {
                        uint nl = readLvlPi(pi + w, readB);
                        if (nl != AMR_DRY_LEVEL) myL = min(myL, nl + 1u);
                    }
                }
            }

            changed = (myL != origL);
            if (readB) {
                uint curA = parentClass[pi].stateA;
                uint nxtA = (curA & ~0xffu) | (myL & 0xffu);
                if (nxtA != curA) parentClass[pi].stateA = nxtA;
            } else {
                uint curB = parentClass[pi].stateB;
                uint nxtB = (curB & ~0xffu) | (myL & 0xffu);
                if (nxtB != curB) parentClass[pi].stateB = nxtB;
            }
        }
    }

    if (changed) atomicOr(sBalChanged, 1u);
    barrier();
    if (gl_LocalInvocationID.x == 0u && sBalChanged != 0u) {
        atomicOr(rctrl.balChanged, 1u);
    }
}
#endif

// ============================================================================
// STAGE 4: Supercell spatial block sync (8x8 uniform barriers)
// ============================================================================
#if ROUTING_PHASE == 4
shared uint sSyncLvl[8][8];
shared uint sBlockChanged;

void main() {
    if (params.maxLevel < 3u) return;
    uint bIdx = flatGroupId1D();
    if (bIdx >= rctrl.superBlockCount) return;
    uint bTotal = totalBlocks8();
    uint packedBlock = reclassBlocks[2u * bTotal + bIdx];
    bool onA = (stageArg & 1u) != 0u;
    uint lx = gl_LocalInvocationID.x;
    uint ly = gl_LocalInvocationID.y;
    uint px = (packedBlock & 0xffffu) * 8u + lx;
    uint pz = (packedBlock >> 16u) * 8u + ly;
    uint w = params.width;
    uint h = params.height;

    if (gl_LocalInvocationIndex == 0u) sBlockChanged = 0u;

    uint pi = WALL_IDX;
    bool inBasin = false;
    if (px < w && pz < h) {
        pi = P_xz(px, pz);
        if (pi != WALL_IDX && (terrainFlags(pi) & 0x01000000u) != 0u) {
            inBasin = true;
        }
    }

    uint origL = inBasin
        ? classLevel(onA ? parentClass[pi].stateA : parentClass[pi].stateB)
        : AMR_DRY_LEVEL;
    sSyncLvl[ly][lx] = origL;
    barrier();

    for (uint L = params.maxLevel; L >= 3u; L--) {
        uint B = 1u << (L - 2u);
        if (((lx & (B - 1u)) == 0u) && ((ly & (B - 1u)) == 0u)) {
            uint minL = AMR_DRY_LEVEL;
            bool hasL = false;
            for (uint dz = 0u; dz < B; dz++) {
                for (uint dx = 0u; dx < B; dx++) {
                    uint v = sSyncLvl[ly + dz][lx + dx];
                    if (v == L) hasL = true;
                    if (v < minL) minL = v;
                }
            }
            if (hasL && minL < L) {
                for (uint dz = 0u; dz < B; dz++) {
                    for (uint dx = 0u; dx < B; dx++) {
                        if (sSyncLvl[ly + dz][lx + dx] == L) {
                            sSyncLvl[ly + dz][lx + dx] = L - 1u;
                        }
                    }
                }
            }
        }
        barrier();
    }

    if (inBasin) {
        uint myL = sSyncLvl[ly][lx] & 0xffu;
        if (myL != origL) {
            atomicOr(sBlockChanged, 1u);
            if (onA) parentClass[pi].stateA = (parentClass[pi].stateA & ~0xffu) | myL;
            else     parentClass[pi].stateB = (parentClass[pi].stateB & ~0xffu) | myL;
        }
    }
    barrier();
    if (gl_LocalInvocationIndex == 0u && sBlockChanged != 0u) {
        atomicOr(rctrl.balChanged, 1u);
    }
}
#endif

// ============================================================================
// STAGE 5: Physical LTS clock selection using finalized spatial level L
// ============================================================================
#if ROUTING_PHASE == 5
void main() {
    uint idx = flatGlobalId1D();
    if (idx >= rctrl.parentCount) return;
    uint pi = reclassParents[idx];
    if (pi >= params.cellCount) return;
    if ((terrainFlags(pi) & 0x01000000u) == 0u) return;

    uint stA = parentClass[pi].stateA;
    uint L = classLevel(stA);
    if (L == AMR_DRY_LEVEL) {
        uint nxtA = (stA & ~0xff00u) | (AMR_DRY_LEVEL << 8u);
        if (nxtA != stA) parentClass[pi].stateA = nxtA;
        return;
    }

    if (params.maxClock == 0u) {
        uint nxtA = (stA & ~0xff00u);
        if (nxtA != stA) parentClass[pi].stateA = nxtA;
        return;
    }

    bool initMode = (modeFlags & 1u) != 0u;
    uint mob = classMob(stA);
    uint entry = dirCur[pi];
    uint curLvl = (entry != 0u) ? dirLevel(entry) : AMR_DRY_LEVEL;
    uint curClk = (entry != 0u) ? dirClock(entry) : 0u;
    bool isDue = initMode || ((mob & AMR_MOB_DUE) != 0u);

    if (!isDue && entry != 0u && L == curLvl) {
        uint keepK = min(curClk, params.maxClock);
        uint nxtA = (stA & ~0xff00u) | (keepK << 8u);
        if (nxtA != stA) parentClass[pi].stateA = nxtA;
        return;
    }

    float H = parentWork[pi].prev.w;
    float H_max = parentClass[pi].maxH;
    float H_min = decodeMinH(parentClass[pi].stateB, H_max);
    float Q = parentClass[pi].maxQ;

    vec2 prevHQ = vec2(H, Q);
    if (isDue) {
        vec2 curHQ = vec2(H, Q);
        vec2 storedHQ = parentWork[pi].prev.xy;
        prevHQ = initMode ? curHQ : storedHQ;
        if (storedHQ != curHQ) parentWork[pi].prev.xy = curHQ;
    }

    uint k = (!isDue && entry != 0u) ? min(curClk, params.maxClock) : params.maxClock;

    // Rule 1: Active erosion & open outlet protection
    bool hasOutlet = (terrainFlags(pi) & 0x02000000u) != 0u;
    if (hasOutlet) {
        k = 0u;
    } else if ((params.flags & AMR_FLAG_PROTECT_EROSION) != 0u && L == 0u) {
        if ((mob & AMR_MOB_ERODE_K0) != 0u) {
            k = 0u;
        }
    }

    bool partlyWetFine = ((mob & AMR_MOB_PARTWET) != 0u)
                      || (H > 0.0 && H_min <= 0.0 && (H_max >= AMR_PARTWET_DEPTH_MIN || Q >= params.varT));

    if (H > 0.0) {
        // Rule 2: 2D gravity-wave guard (0.75 safety margin using live refined params.dt_sec)
        float w = cellWidthM(L);
        float wGuardSq = (0.75 * w) * (0.75 * w);
        while (k > 0u) {
            float dtK = dtForClock(params.dt_sec, k);
            if (2.0 * params.gravity * H_max * dtK * dtK >= wGuardSq) k--;
            else break;
        }

        // Rule 3: Advective turnover guard (per-subcell outward speed from Stage 0, < 50% turnover per step)
        if (isDue) {
            float maxOutV = decodeMaxSpeed(stA);
            while (k > 0u) {
                float dtK = dtForClock(params.dt_sec, k);
                if (maxOutV > 0.0 && maxOutV * dtK >= 0.5 * w) k--;
                else break;
            }
        }

        // Rule 4: Rapid transient guard & advancing partial-wet front protection
        // Uses each L3 page's true elapsed time since last evaluation.
        if (isDue && k > 0u) {
            if (initMode) {
                if (partlyWetFine && entry == 0u) {
                    k = 0u;
                }
            } else {
                float dtCheckRaw = ((modeFlags & 8u) != 0u)
                    ? (float(checkDtBits) * params.dt_sec)
                    : uintBitsToFloat(checkDtBits);
                uint l3Node;
                if (params.pageCols != 0u) {
                    l3Node = pi / 729u;
                } else {
                    uint iL3 = packedParentLogical(pi, params.dirLen);
                    l3Node = l3NodeOfParent(pi, iL3 % params.width, iL3 / params.width, 0u, params.width);
                }
                uint dueVal = ((params.flags & AMR_FLAG_USE_L3_DUE) != 0u) ? l3Due[l3Node] : 1u;
                float skippedSec = (dueVal > 1u) ? (0.25 * float(dueVal - 1u)) : 0.0;
                float dtCheckSec = max(0.25, dtCheckRaw + skippedSec);
                float dH = abs(H - prevHQ.x) / dtCheckSec;
                float dQ = abs(Q - prevHQ.y) / dtCheckSec;
                float refH = max(H, AMR_PARTWET_DEPTH_MIN);
                float refQ = max(Q, 5.0 * params.varT);
                if (partlyWetFine && (prevHQ.x <= 0.0 || dH > 0.15 * refH || dQ > 0.25 * refQ)) {
                    k = 0u;
                } else {
                    while (k > 0u) {
                        float dtK = dtForClock(params.dt_sec, k);
                        if (dH * dtK > 0.25 * refH || dQ * dtK > 0.25 * refQ) k--;
                        else break;
                    }
                }
            }
        }
    }

    uint nxtA = (stA & ~0xff00u) | ((k & 0xffu) << 8u);
    if (nxtA != stA) parentClass[pi].stateA = nxtA;
}
#endif

// ============================================================================
// STAGE 6: Supercell clock min-sync (8x8 uniform barriers)
// ============================================================================
#if ROUTING_PHASE == 6
shared uint sLvl[8][8];
shared uint sClk[8][8];
shared uint sBlockChanged;

void main() {
    if (params.maxLevel < 3u || params.maxClock == 0u) return;
    uint bIdx = flatGroupId1D();
    if (bIdx >= rctrl.superBlockCount) return;
    uint bTotal = totalBlocks8();
    uint packedBlock = reclassBlocks[2u * bTotal + bIdx];
    bool onA = (stageArg & 1u) != 0u;
    uint lx = gl_LocalInvocationID.x;
    uint ly = gl_LocalInvocationID.y;
    uint px = (packedBlock & 0xffffu) * 8u + lx;
    uint pz = (packedBlock >> 16u) * 8u + ly;
    uint w = params.width;
    uint h = params.height;

    if (gl_LocalInvocationIndex == 0u) sBlockChanged = 0u;

    uint pi = WALL_IDX;
    bool inBasin = false;
    if (px < w && pz < h) {
        pi = P_xz(px, pz);
        if (pi != WALL_IDX && (terrainFlags(pi) & 0x01000000u) != 0u) {
            inBasin = true;
        }
    }

    uint origK = AMR_DRY_LEVEL;
    if (inBasin) {
        sLvl[ly][lx] = classLevel(parentClass[pi].stateA);
        origK = classClock(onA ? parentClass[pi].stateA : parentClass[pi].stateB);
        sClk[ly][lx] = origK;
    } else {
        sLvl[ly][lx] = AMR_DRY_LEVEL;
        sClk[ly][lx] = AMR_DRY_LEVEL;
    }
    barrier();

    for (uint L = 3u; L <= params.maxLevel; L++) {
        uint B = 1u << (L - 2u);
        if (((lx & (B - 1u)) == 0u) && ((ly & (B - 1u)) == 0u) && sLvl[ly][lx] == L) {
            uint minK = AMR_DRY_LEVEL;
            for (uint dz = 0u; dz < B; dz++) {
                for (uint dx = 0u; dx < B; dx++) {
                    minK = min(minK, sClk[ly + dz][lx + dx]);
                }
            }
            for (uint dz = 0u; dz < B; dz++) {
                for (uint dx = 0u; dx < B; dx++) {
                    sClk[ly + dz][lx + dx] = minK;
                }
            }
        }
        barrier();
    }

    if (inBasin) {
        uint newK = sClk[ly][lx] & 0xffu;
        if (newK != origK) {
            atomicOr(sBlockChanged, 1u);
            uint kBits = newK << 8u;
            if (onA) parentClass[pi].stateA = (parentClass[pi].stateA & ~0xff00u) | kBits;
            else     parentClass[pi].stateB = (parentClass[pi].stateB & ~0xff00u) | kBits;
        }
    }
    barrier();
    if (gl_LocalInvocationIndex == 0u && sBlockChanged != 0u) {
        atomicOr(rctrl.balChanged, 1u);
    }
}
#endif

// ============================================================================
// STAGE 7: 2:1 clock balance clamp (ping-pong stateA <-> stateB)
// ============================================================================
#if ROUTING_PHASE == 7
shared uint sBalChanged;

uint readClkPi(uint pNb, bool readB) {
    return classClock(readB ? parentClass[pNb].stateB : parentClass[pNb].stateA);
}

uint readClkXZ(uint x, uint z, bool readB) {
    uint pNb = P_xz(x, z);
    if (pNb == WALL_IDX) return AMR_DRY_LEVEL;
    return readClkPi(pNb, readB);
}

void main() {
    if (params.maxClock == 0u) return;
    if (gl_LocalInvocationID.x == 0u) sBalChanged = 0u;
    barrier();

    uint idx = flatGlobalId1D();
    bool changed = false;
    if (idx < rctrl.parentCount) {
        uint pi = reclassParents[idx];
        if (pi < params.cellCount) {
            bool readB = (stageArg & 1u) != 0u;
            uint origK = readClkPi(pi, readB);
            uint myK = origK;
            if (myK != AMR_DRY_LEVEL && myK > 0u) {
                if (pageColumns != 0u) {
                    uint rem = pi % 729u;
                    uint lx = rem % 27u;
                    uint lz = rem / 27u;
                    if (lx > 0u && lx < 26u && lz > 0u && lz < 26u) {
                        uint nk = readClkPi(pi - 1u, readB);
                        if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        nk = readClkPi(pi + 1u, readB);
                        if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        nk = readClkPi(pi - 27u, readB);
                        if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        nk = readClkPi(pi + 27u, readB);
                        if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                    } else {
                        uint w = params.width;
                        uint h = params.height;
                        uint px, pz;
                        packedParentXZ(pi, params.dirLen, px, pz);
                        if (lx > 0u) {
                            uint nk = readClkPi(pi - 1u, readB);
                            if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        } else if (px > 0u) {
                            uint nk = readClkXZ(px - 1u, pz, readB);
                            if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        }
                        if (lx < 26u) {
                            uint nk = readClkPi(pi + 1u, readB);
                            if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        } else if (px + 1u < w) {
                            uint nk = readClkXZ(px + 1u, pz, readB);
                            if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        }
                        if (lz > 0u) {
                            uint nk = readClkPi(pi - 27u, readB);
                            if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        } else if (pz > 0u) {
                            uint nk = readClkXZ(px, pz - 1u, readB);
                            if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        }
                        if (lz < 26u) {
                            uint nk = readClkPi(pi + 27u, readB);
                            if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        } else if (pz + 1u < h) {
                            uint nk = readClkXZ(px, pz + 1u, readB);
                            if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                        }
                    }
                } else {
                    uint w = params.width;
                    uint h = params.height;
                    uint px = pi % w;
                    uint pz = pi / w;
                    if (px > 0u) {
                        uint nk = readClkPi(pi - 1u, readB);
                        if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                    }
                    if (px + 1u < w) {
                        uint nk = readClkPi(pi + 1u, readB);
                        if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                    }
                    if (pz > 0u) {
                        uint nk = readClkPi(pi - w, readB);
                        if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                    }
                    if (pz + 1u < h) {
                        uint nk = readClkPi(pi + w, readB);
                        if (nk != AMR_DRY_LEVEL) myK = min(myK, nk + 1u);
                    }
                }
            }

            changed = (myK != origK);
            uint kBits = (myK & 0xffu) << 8u;
            if (readB) {
                uint curA = parentClass[pi].stateA;
                uint nxtA = (curA & ~0xff00u) | kBits;
                if (nxtA != curA) parentClass[pi].stateA = nxtA;
            } else {
                uint curB = parentClass[pi].stateB;
                uint nxtB = (curB & ~0xff00u) | kBits;
                if (nxtB != curB) parentClass[pi].stateB = nxtB;
            }
        }
    }

    if (changed) atomicOr(sBalChanged, 1u);
    barrier();
    if (gl_LocalInvocationID.x == 0u && sBalChanged != 0u) {
        atomicOr(rctrl.balChanged, 1u);
    }
}
#endif

// ============================================================================
// STAGE 8: Count cells per clock bin (0..4), level (0..5), and L0/L1 fine parents
// ============================================================================
#if ROUTING_PHASE == 8
void main() {
    uint idx = flatGlobalId1D();
    if (idx >= rctrl.parentCount) return;
    uint pi = reclassParents[idx];
    if (pi >= params.cellCount) return;

    // stageArg == 1u: post-Stage-11 cleanup — zero old dirCur[] bank and reset retired ParentClass to drySt.
    if (stageArg == 1u) {
        dirCur[pi] = 0u;
        if (classLevel(parentClass[pi].stateA) == AMR_DRY_LEVEL) {
            uint drySt = packClassState(AMR_DRY_LEVEL, AMR_DRY_LEVEL, 0u, 0u);
            parentClass[pi] = ParentClass(drySt, drySt, 0.0, 0.0);
        }
        return;
    }

    // stageArg == 2u: post-SyncToDyn cleanup — reset ParentClass to drySt for every parent retired at window end.
    if (stageArg == 2u) {
        if (dirCur[pi] == 0u) {
            uint drySt = packClassState(AMR_DRY_LEVEL, AMR_DRY_LEVEL, 0u, 0u);
            if (parentClass[pi].stateA != drySt || parentClass[pi].stateB != drySt) {
                parentClass[pi] = ParentClass(drySt, drySt, 0.0, 0.0);
            }
        }
        return;
    }

    if ((terrainFlags(pi) & 0x01000000u) == 0u) return;

    uint stA = parentClass[pi].stateA;
    uint L = classLevel(stA);
    if (L == AMR_DRY_LEVEL) return;

    if (L >= 3u) {
        uint px, pz;
        packedParentXZ(pi, params.dirLen, px, pz);
        uint B = 1u << (L - 2u);
        if (((px & (B - 1u)) != 0u) || ((pz & (B - 1u)) != 0u)) return;
    }

    uint K = (params.maxClock == 0u) ? 0u : min(classClock(stA), params.maxClock);
    uint cnt = (L == 0u) ? 16u : ((L == 1u) ? 4u : 1u);
    atomicAdd(ctrl.levelCounts[L], cnt);
    atomicAdd(ctrl.clockCounts[K], cnt);
    if (L <= 1u) {
        atomicAdd(ctrl.fineParentCounts[K], 1u);
        if (L == 0u && (terrainSoil(pi) > 0.0 || bedSlotAt(pi) != 0u || (terrainFlags(pi) & 0x02000000u) != 0u)) {
            atomicAdd(ctrl.erodibleL0Parents, 1u);
        }
    }
}
#endif

// ============================================================================
// STAGE 9: 5-bin clock prefix sum for cellsNext[] and fineParents[] + soilDisp
// ============================================================================
#if ROUTING_PHASE == 9
void main() {
    uint run = 0u;
    uint fpRun = 0u;
    for (uint k = 0u; k < 5u; k++) {
        ctrl.clockStart[k] = run;
        ctrl.clockCursor[k] = run;
        run += ctrl.clockCounts[k];
        ctrl.clockEnd[k] = run;

        ctrl.fineParentStart[k] = fpRun;
        ctrl.fineParentCursor[k] = fpRun;
        fpRun += ctrl.fineParentCounts[k];
        ctrl.fineParentEnd[k] = fpRun;

        ctrl.soilDisp[k] = packIndirect2D(fpRun, 128u);
    }
    for (uint k = 0u; k < 4u; k++) {
        ctrl.haloCount[k] = 0u;
        ctrl.haloStart[k] = 0u;
        ctrl.haloCursor[k] = 0u;
    }

    uint n = min(run, params.cellCapacity);
    ctrl.activeCells = n;
    ctrl.nextCellDisp = packIndirect2D(n, 128u);

    if (params.maxClock == 0u) {
        uvec4 d0 = packIndirect2D(n, 128u);
        for (uint k = 0u; k < 5u; k++) ctrl.sweDisp[k] = d0;
    }
}
#endif

// ============================================================================
// STAGE 10: Allocate cells into clock-sorted cellsNext[], pack dirNext[],
//           scatter fineParents[], and run activateSupply on newly admitted parents
// ============================================================================
#if ROUTING_PHASE == 10
void activateSupplyIfPending(uint pi) {
    if (dirCur[pi] == 0u && (classMob(parentClass[pi].stateA) & AMR_MOB_WET) == 0u) {
        vec4 dynS0 = dyn_in[pi].s0;
        parentWork[pi].soil = vec4(dynS0.yw, 0.0, 0.0);
        parentWork[pi].prev.zw = vec2(prior[pi].s0.w, 0.0);
    }
    float sup = parentWork[pi].prev.z;
    if (sup >= 0.0) return;
    uint totalTicks = max(1u, ctrl.ticks);
    uint elapsedTicks = ctrl.tickOffset + currentTick;
    uint remTicks = (elapsedTicks < totalTicks) ? (totalTicks - elapsedTicks) : 0u;
    float fullSupply = -sup;
    float pending = fullSupply * float(remTicks) / float(totalTicks);
    parentWork[pi].soil.x = max(0.0, parentWork[pi].soil.x - pending);
    parentWork[pi].soil.y = max(0.0, parentWork[pi].soil.y - pending);
    parentWork[pi].prev.z = fullSupply;
}

void main() {
    uint idx = flatGlobalId1D();
    if (idx >= rctrl.parentCount) return;
    uint pi = reclassParents[idx];
    if (pi >= params.cellCount) return;
    if ((terrainFlags(pi) & 0x01000000u) == 0u) return;

    uint stA = parentClass[pi].stateA;
    uint L = classLevel(stA);
    if (L == AMR_DRY_LEVEL) {
        if ((modeFlags & 1u) == 0u && dirCur[pi] != 0u) {
            // Parent retired mid-window: flush final soil state & zero depth/flux back to BufDyn[curr].
            ParentWork pw = parentWork[pi];
            dyn_in[pi].s0.y = pw.soil.x;
            dyn_in[pi].s0.z = 0.0;
            dyn_in[pi].s0.w = pw.soil.y;
            dyn_in[pi].s1.x = 0.0;
            dyn_in[pi].s1.y = 0.0;
            parentWork[pi].prev.w = 0.0;
        }
        return;
    }

    uint w = params.width;
    uint px, pz;
    packedParentXZ(pi, params.dirLen, px, pz);
    uint i = pz * w + px;
    if (L >= 3u) {
        uint B = 1u << (L - 2u);
        if (((px & (B - 1u)) != 0u) || ((pz & (B - 1u)) != 0u)) return;
    }

    uint K = (params.maxClock == 0u) ? 0u : min(classClock(stA), params.maxClock);
    uint cnt = (L == 0u) ? 16u : ((L == 1u) ? 4u : 1u);
    uint baseId = atomicAdd(ctrl.clockCursor[K], cnt) + 1u;
    if (baseId + cnt - 1u > params.cellCapacity) return;

    if (L <= 1u) {
        uint fpSlot = atomicAdd(ctrl.fineParentCursor[K], 1u);
        if (fpSlot < params.cellCount) fineParents[fpSlot] = i;
    }

    uint entry = packDir(baseId, L, K);
    uint fx0 = px * 4u;
    uint fz0 = pz * 4u;
    uint mob = classMob(stA);
    uint baseFlags = AMR_META_INBASIN
        | (((mob & AMR_MOB_WET) == 0u) ? AMR_META_DRYCOLLAR : 0u)
        | (((mob & AMR_MOB_GRAIN) != 0u) ? AMR_META_MOBILIZED : 0u);

    if (L == 0u) {
        dirNext[pi] = entry;
        activateSupplyIfPending(pi);
        uint tFlags = terrainFlags(pi);
        uint cellFlags = baseFlags
            | (((tFlags & 0x02000000u) != 0u) ? AMR_META_OUTLET : 0u)
            | ((reliefPi(pi) != 0u) ? AMR_META_RELIEF : 0u);
        uint metaZ = packCellMetaZ(0u, K, cellFlags, tFlags >> 26u);
        for (uint k = 0u; k < 16u; k++) {
            cellsNext[baseId + k].meta = uvec4(packFineCoord(fx0 + (k & 3u), fz0 + (k >> 2u)), i, metaZ, 0u);
        }
    } else if (L == 1u) {
        dirNext[pi] = entry;
        activateSupplyIfPending(pi);
        uint tFlags = terrainFlags(pi);
        uint metaZ = packCellMetaZ(1u, K, baseFlags, tFlags >> 26u);
        for (uint k = 0u; k < 4u; k++) {
            cellsNext[baseId + k].meta = uvec4(packFineCoord(fx0 + ((k & 1u) << 1u), fz0 + (k & 2u)), i, metaZ, 0u);
        }
    } else if (L == 2u) {
        dirNext[pi] = entry;
        activateSupplyIfPending(pi);
        uint tFlags = terrainFlags(pi);
        uint metaZ = packCellMetaZ(2u, K, baseFlags, tFlags >> 26u);
        cellsNext[baseId].meta = uvec4(packFineCoord(fx0, fz0), i, metaZ, 0u);
    } else {
        uint B = 1u << (L - 2u);
        for (uint dz = 0u; dz < B; dz++) {
            for (uint dx = 0u; dx < B; dx++) {
                uint pq = P_xz(px + dx, pz + dz);
                if (pq != WALL_IDX) {
                    dirNext[pq] = entry;
                    activateSupplyIfPending(pq);
                }
            }
        }
        uint metaZ = packCellMetaZ(L, K, baseFlags, 0u);
        cellsNext[baseId].meta = uvec4(packFineCoord(fx0, fz0), i, metaZ, 0u);
    }
}
#endif

// ============================================================================
// STAGE 11: Exact volume-conserving transfer (or initMode active-set leveling)
//           + Halo detection via dirNext[]
// ============================================================================
#if ROUTING_PHASE == 11
float sampleOldFluxX(int edgeFx, int fz0, int span) {
    float sum = 0.0;
    int z = fz0;
    int zEnd = fz0 + span;
    while (z < zEnd) {
        uint lL, lR;
        uint idL = cellAtCur(edgeFx - 1, z, lL);
        uint idR = cellAtCur(edgeFx, z, lR);
        int step = 1;
        float q = 0.0;
        if (idL != 0u && idR != 0u) {
            int minSpan = int(1u << min(lL, lR));
            step = min(minSpan, zEnd - z);
            if (idL == idR) {
                uvec4 cm = cellsCur[idL].meta;
                int cx = int(unpackFx(cm.x));
                int cz = int(unpackFz(cm.x));
                int sc = int(1u << lL);
                q = 0.5 * (curCellWest(idL, cx, cz, lL, sc) + curCellEast(idL, cx, cz, lL, sc));
            } else if (lL <= lR) {
                q = getCurFlux(idL, 0u);
            } else {
                q = getCurFlux(idR, 2u);
            }
        }
        sum += q * float(step);
        z += step;
    }
    return sum / float(span);
}

float sampleOldFluxZ(int fx0, int edgeFz, int span) {
    float sum = 0.0;
    int x = fx0;
    int xEnd = fx0 + span;
    while (x < xEnd) {
        uint lT, lB;
        uint idT = cellAtCur(x, edgeFz - 1, lT);
        uint idB = cellAtCur(x, edgeFz, lB);
        int step = 1;
        float q = 0.0;
        if (idT != 0u && idB != 0u) {
            int minSpan = int(1u << min(lT, lB));
            step = min(minSpan, xEnd - x);
            if (idT == idB) {
                uvec4 cm = cellsCur[idT].meta;
                int cx = int(unpackFx(cm.x));
                int cz = int(unpackFz(cm.x));
                int sc = int(1u << lT);
                q = 0.5 * (curCellNorth(idT, cx, cz, lT, sc) + curCellSouth(idT, cx, cz, lT, sc));
            } else if (lT <= lB) {
                q = getCurFlux(idT, 1u);
            } else {
                q = getCurFlux(idB, 3u);
            }
        }
        sum += q * float(step);
        x += step;
    }
    return sum / float(span);
}

void main() {
    uint gid = flatGlobalId1D();
    if (gid >= ctrl.activeCells) return;
    uint id = gid + 1u;

    uvec4 mt = cellsNext[id].meta;
    int fx = int(unpackFx(mt.x));
    int fz = int(unpackFz(mt.x));
    uint L = cellLevel(mt.z);
    int span = int(1u << L);
    int halfSpan = span >> 1;
    uint p = mt.y;
    uint px = uint(fx) >> 2u;
    uint pz = uint(fz) >> 2u;
    uint pi = P_xz(px, pz);
    if (pi == WALL_IDX) return;
    uint w = params.width;

    bool initMode = (modeFlags & 1u) != 0u;
    bool firstWindow = (modeFlags & 2u) != 0u;

    // 1. Datum-relative bed elevation for this level (honoring ChannelHypsometry relief & bedDelta)
    float zBed = terrainHeight(pi) - params.datumMeters;
    uint rBase = 0u;
    vec2 sl = vec2(0.0);
    if (L == 0u) {
        uint k = ((uint(fz) & 3u) << 2u) | (uint(fx) & 3u);
        rBase = reliefPi(pi);
        sl = grades(p, rBase);
        precise float lb = localBed(k, rBase, sl);
        precise float z0 = zBed + lb;
        zBed = z0 + bedChangeAt(pi, k);
    } else if (L == 1u) {
        uint k = (uint(fz) & 2u) | ((uint(fx) & 2u) >> 1u);
        sl = grades(p, 0u);
        zBed = zBed + dot(sl, vec2(float(k & 1u) * 2.0 - 1.0, float(k >> 1u) * 2.0 - 1.0)) + bedMeanAt(pi);
    } else if (L == 2u) {
        zBed += bedMeanAt(pi);
    } else {
        uint B = 1u << (L - 2u);
        precise float sumZ = 0.0, cZ = 0.0;
        for (uint dz = 0u; dz < B; dz++) {
            for (uint dx = 0u; dx < B; dx++) {
                uint pq = P_xz(px + dx, pz + dz);
                float zq = (terrainHeight(pq) - params.datumMeters) + bedMeanAt(pq);
                precise float inc = zq - cZ;
                precise float upd = sumZ + inc;
                cZ = (upd - sumZ) - inc;
                sumZ = upd;
            }
        }
        zBed = sumZ / float(B * B);
    }

    // 2. Exact volume-conserving depth & carry transfer (with initMode reconciliation / active-set leveling)
    uint oldEntry = dirCur[pi];
    uint oldL = (oldEntry != 0u) ? dirLevel(oldEntry) : 0u;
    uint oldId = resolveDirCellId(oldEntry, uint(fx), uint(fz));
    float hNew = 0.0;
    float carryNew = 0.0;

    if (initMode) {
        if (L == 0u) {
            float targetH = dyn_in[pi].s0.z;
            if (oldEntry == 0u) {
                if (targetH > 0.0) {
                    uint k = ((uint(fz) & 3u) << 2u) | (uint(fx) & 3u);
                    if (rBase != 0u || bedSlotAt(pi) != 0u || sl.x != 0.0 || sl.y != 0.0) {
                        float floorZ;
                        float level = solveActiveSetLevel(p, pi, rBase, sl, targetH, floorZ);
                        precise float hSub = max(0.0, level - ((localBed(k, rBase, sl) + bedChangeAt(pi, k)) - floorZ));
                        hNew = hSub;
                    } else {
                        hNew = targetH;
                    }
                }
                carryNew = 0.0;
            } else {
                float oldMean = parentOldMeanH(oldEntry);
                float hSub = (oldId != 0u) ? cellsCur[oldId].geom.y : 0.0;
                float cSub = (oldId != 0u) ? cellsCur[oldId].geom.z : 0.0;
                if (targetH <= 0.0) {
                    hNew = 0.0;
                    carryNew = 0.0;
                } else if (oldMean != targetH) {
                    hNew = (oldMean > targetH)
                        ? (oldMean > 0.0 ? hSub * (targetH / oldMean) : 0.0)
                        : (hSub + (targetH - oldMean));
                    carryNew = 0.0;
                } else {
                    hNew = hSub;
                    carryNew = (firstWindow || hNew <= 0.0) ? 0.0 : cSub;
                }
            }
        } else if (L == 1u) {
            float targetH = dyn_in[pi].s0.z;
            if (oldEntry == 0u) {
                hNew = targetH;
                carryNew = 0.0;
            } else {
                float oldMean = parentOldMeanH(oldEntry);
                float hSub = 0.0;
                float cSub = 0.0;
                if (oldId != 0u && oldL >= 1u) {
                    hSub = cellsCur[oldId].geom.y;
                    cSub = cellsCur[oldId].geom.z;
                } else {
                    precise float sH = 0.0, sC = 0.0;
                    for (int dz = 0; dz < 2; dz++) {
                        for (int dx = 0; dx < 2; dx++) {
                            uint tl;
                            uint tid = cellAtCur(fx + dx, fz + dz, tl);
                            if (tid != 0u) { sH += cellsCur[tid].geom.y; sC += cellsCur[tid].geom.z; }
                        }
                    }
                    hSub = 0.25 * sH;
                    cSub = 0.25 * sC;
                }
                if (targetH <= 0.0) {
                    hNew = 0.0;
                    carryNew = 0.0;
                } else if (oldMean != targetH) {
                    hNew = (oldMean > targetH)
                        ? (oldMean > 0.0 ? hSub * (targetH / oldMean) : 0.0)
                        : (hSub + (targetH - oldMean));
                    carryNew = 0.0;
                } else {
                    hNew = hSub;
                    carryNew = (firstWindow || hNew <= 0.0) ? 0.0 : cSub;
                }
            }
        } else if (L == 2u) {
            hNew = dyn_in[pi].s0.z;
            if (!firstWindow && oldEntry != 0u && dirLevel(oldEntry) == 2u && hNew > 0.0) {
                uint oldBase = dirBase(oldEntry);
                carryNew = (cellsCur[oldBase].geom.y == hNew) ? cellsCur[oldBase].geom.z : 0.0;
            } else {
                carryNew = 0.0;
            }
        } else {
            uint B = 1u << (L - 2u);
            precise float sH = 0.0, cH = 0.0;
            for (uint dz = 0u; dz < B; dz++) {
                for (uint dx = 0u; dx < B; dx++) {
                    uint pq = P_xz(px + dx, pz + dz);
                    precise float inc = dyn_in[pq].s0.z - cH;
                    precise float upd = sH + inc;
                    cH = (upd - sH) - inc;
                    sH = upd;
                }
            }
            hNew = sH / float(B * B);
            if (!firstWindow && oldId != 0u && oldL == L && hNew > 0.0 && cellsCur[oldId].geom.y == hNew) {
                carryNew = cellsCur[oldId].geom.z;
            } else {
                carryNew = 0.0;
            }
        }
    } else {
        // Live mid-window reclassify: exact conserved transfer from (cellsCur, dirCur)
        if (oldId != 0u && oldL >= L) {
            hNew = cellsCur[oldId].geom.y;
            carryNew = cellsCur[oldId].geom.z;
        } else if (L == 1u) {
            precise float sH = 0.0, sC = 0.0;
            for (int dz = 0; dz < 2; dz++) {
                for (int dx = 0; dx < 2; dx++) {
                    uint tl;
                    uint tid = cellAtCur(fx + dx, fz + dz, tl);
                    if (tid != 0u) { sH += cellsCur[tid].geom.y; sC += cellsCur[tid].geom.z; }
                }
            }
            hNew = 0.25 * sH;
            carryNew = 0.25 * sC;
        } else if (L >= 2u) {
            uint B = 1u << (L - 2u);
            precise float sH = 0.0, cH = 0.0;
            precise float sC = 0.0;
            float invArea = 1.0 / float(B * B * 16u);
            for (uint dz = 0u; dz < B; dz++) {
                for (uint dx = 0u; dx < B; dx++) {
                    uint pq = P_xz(px + dx, pz + dz);
                    if (pq == WALL_IDX) continue;
                    uint eQ = dirCur[pq];
                    if (eQ == 0u) continue;
                    uint el = dirLevel(eQ);
                    uint eb = dirBase(eQ);
                    float pH = 0.0;
                    float pC = 0.0;
                    if (el >= 2u) {
                        pH = 16.0 * cellsCur[eb].geom.y;
                        pC = 16.0 * cellsCur[eb].geom.z;
                    } else if (el == 1u) {
                        for (uint k = 0u; k < 4u; k++) {
                            pH += 4.0 * cellsCur[eb + k].geom.y;
                            pC += 4.0 * cellsCur[eb + k].geom.z;
                        }
                    } else {
                        for (uint k = 0u; k < 16u; k++) {
                            pH += cellsCur[eb + k].geom.y;
                            pC += cellsCur[eb + k].geom.z;
                        }
                    }
                    precise float inc = pH - cH;
                    precise float upd = sH + inc;
                    cH = (upd - sH) - inc;
                    sH = upd;
                    sC += pC;
                }
            }
            hNew = sH * invArea;
            carryNew = sC * invArea;
        }
    }

    // 3. Exact face discharge transfer (and free neighbor clocks from dirNext!)
    uint myK = cellClock(mt.z);
    float qxE = 0.0, qzS = 0.0, qW = 0.0, qN = 0.0;
    uint lvlE, cE;
    uint nbE = cellAtNextNear(id, fx, fz, L, myK, fx + span, fz, lvlE, cE);
    if (nbE != 0u && lvlE >= L) {
        if (initMode && oldEntry == 0u) qxE = (hNew > 0.0) ? dyn_in[pi].s1.x : 0.0;
        else if (oldEntry != 0u && ((L == 0u && oldL == 0u && (fx & 3) < 3) || (L == 1u && oldL == 1u && (fx & 2) == 0)))
            qxE = getCurFlux(oldId, 0u);
        else qxE = sampleOldFluxX(fx + span, fz, span);
    }

    uint lvlS, cS;
    uint nbS = cellAtNextNear(id, fx, fz, L, myK, fx, fz + span, lvlS, cS);
    if (nbS != 0u && lvlS >= L) {
        if (initMode && oldEntry == 0u) qzS = (hNew > 0.0) ? dyn_in[pi].s1.y : 0.0;
        else if (oldEntry != 0u && ((L == 0u && oldL == 0u && (fz & 3) < 3) || (L == 1u && oldL == 1u && (fz & 2) == 0)))
            qzS = getCurFlux(oldId, 1u);
        else qzS = sampleOldFluxZ(fx, fz + span, span);
    }

    uint lvlW, cW;
    uint nbW = cellAtNextNear(id, fx, fz, L, myK, fx - 1, fz, lvlW, cW);
    if (nbW != 0u && lvlW == L + 1u) {
        if (initMode && oldEntry == 0u) {
            uint pW = P_xz(uint(fx - 1) >> 2u, uint(fz) >> 2u);
            qW = (pW != WALL_IDX && hNew > 0.0) ? dyn_in[pW].s1.x : 0.0;
        } else {
            qW = sampleOldFluxX(fx, fz, span);
        }
    }

    uint lvlN, cN;
    uint nbN = cellAtNextNear(id, fx, fz, L, myK, fx, fz - 1, lvlN, cN);
    if (nbN != 0u && lvlN == L + 1u) {
        if (initMode && oldEntry == 0u) {
            uint pN = P_xz(uint(fx) >> 2u, uint(fz - 1) >> 2u);
            qN = (pN != WALL_IDX && hNew > 0.0) ? dyn_in[pN].s1.y : 0.0;
        } else {
            qN = sampleOldFluxZ(fx, fz, span);
        }
    }

    cellsNext[id].geom = vec4(zBed, hNew, carryNew, 0.0);
    cellsNext[id].flux = uvec4(
        floatBitsToUint(qxE),
        floatBitsToUint(qzS),
        floatBitsToUint(qW),
        floatBitsToUint(qN));
    cellsNext[id].pred = vec4(qxE, qzS, qW, qN);

    fluxAccumNext[id] = 0.0;
    if (params.maxClock == 0u) return;

    // 4. Detect whether this cell belongs to HaloList[myK - 1]
    if (myK > 0u) {
        bool isHalo = false;

        if (nbE != 0u) {
            if (cE < myK) isHalo = true;
            if (!isHalo && lvlE < L) {
                uint tl, tc;
                uint nbE1 = cellAtNext(fx + span, fz + halfSpan, tl, tc);
                if (nbE1 != 0u && tc < myK) isHalo = true;
            }
        }
        if (!isHalo && nbW != 0u) {
            if (cW < myK) isHalo = true;
            if (!isHalo && lvlW < L) {
                uint tl, tc;
                uint nbW1 = cellAtNext(fx - 1, fz + halfSpan, tl, tc);
                if (nbW1 != 0u && tc < myK) isHalo = true;
            }
        }
        if (!isHalo && nbS != 0u) {
            if (cS < myK) isHalo = true;
            if (!isHalo && lvlS < L) {
                uint tl, tc;
                uint nbS1 = cellAtNext(fx + halfSpan, fz + span, tl, tc);
                if (nbS1 != 0u && tc < myK) isHalo = true;
            }
        }
        if (!isHalo && nbN != 0u) {
            if (cN < myK) isHalo = true;
            if (!isHalo && lvlN < L) {
                uint tl, tc;
                uint nbN1 = cellAtNext(fx + halfSpan, fz - 1, tl, tc);
                if (nbN1 != 0u && tc < myK) isHalo = true;
            }
        }

        if (isHalo) {
            atomicAdd(ctrl.haloCount[myK - 1u], 1u);
            cellsNext[id].meta.w = 1u;
        }
    }
}
#endif

// ============================================================================
// STAGE 12: Halo prefix sum + build all 5 indirect SWE dispatch quads
// ============================================================================
#if ROUTING_PHASE == 12
void main() {
    uint run = 0u;
    for (uint k = 0u; k < 4u; k++) {
        ctrl.haloStart[k] = run;
        ctrl.haloCursor[k] = run;
        run += ctrl.haloCount[k];
    }

    for (uint k = 0u; k < 5u; k++) {
        uint totalK = ctrl.clockEnd[k] + ((k < 4u) ? ctrl.haloCount[k] : 0u);
        ctrl.sweDisp[k] = packIndirect2D(totalK, 128u);
    }

    uint scanCnt = (ctrl.activeCells > ctrl.clockEnd[0]) ? (ctrl.activeCells - ctrl.clockEnd[0]) : 0u;
    ctrl.nextCellDisp = packIndirect2D(scanCnt, 128u);
}
#endif

// ============================================================================
// STAGE 13: Scatter compact HaloLists[0..3] (scans ONLY k >= 1 cells)
// ============================================================================
#if ROUTING_PHASE == 13
void main() {
    uint gid = flatGlobalId1D();
    uint id = ctrl.clockEnd[0] + 1u + gid;
    if (id > ctrl.activeCells) return;
    if (cellsNext[id].meta.w != 0u) {
        uint myK = cellClock(cellsNext[id].meta.z);
        if (myK > 0u && myK <= 4u) {
            uint hSlot = atomicAdd(ctrl.haloCursor[myK - 1u], 1u);
            if (hSlot < params.haloCapacity) {
                haloLists[hSlot] = id;
            }
        }
        cellsNext[id].meta.w = 0u;
    }
}
#endif

// ============================================================================
// STAGE 14: Workgroup-reduced Dirty-Check + totalCellsNeeded + L3 churn update
// ============================================================================
#if ROUTING_PHASE == 14
shared uint sAct[128];
shared uint sChg[128];
shared uint sUrg[128];
shared uint sCells[128];

void main() {
    uint idx = flatGlobalId1D();
    uint lid = gl_LocalInvocationID.x;
    uint w = params.width;
    bool initMode = (modeFlags & 1u) != 0u;

    uint act = 0u;
    uint chg = 0u;
    uint urg = 0u;
    uint cellsNeeded = 0u;

    if (idx < rctrl.parentCount) {
        uint pi = reclassParents[idx];
        if (pi < params.cellCount && (terrainFlags(pi) & 0x01000000u) != 0u) {
            uint oldEntry = dirCur[pi];
            bool oldActive = (oldEntry != 0u);
            uint oldL = oldActive ? dirLevel(oldEntry) : AMR_DRY_LEVEL;
            uint oldK = oldActive ? dirClock(oldEntry) : AMR_DRY_LEVEL;

            uint stA = parentClass[pi].stateA;
            uint newL = classLevel(stA);
            uint newK = (newL == AMR_DRY_LEVEL)
                ? AMR_DRY_LEVEL
                : ((params.maxClock == 0u) ? 0u : min(classClock(stA), params.maxClock));

            uint px = 0u;
            uint pz = 0u;
            if ((newL >= 3u && newL != AMR_DRY_LEVEL) || (params.pageCols == 0u && (oldActive || newL != AMR_DRY_LEVEL))) {
                packedParentXZ(pi, params.dirLen, px, pz);
            }

            if (newL != AMR_DRY_LEVEL) {
                if (newL == 0u) cellsNeeded = 16u;
                else if (newL == 1u) cellsNeeded = 4u;
                else if (newL == 2u) cellsNeeded = 1u;
                else {
                    uint B = 1u << (newL - 2u);
                    if (((px & (B - 1u)) == 0u) && ((pz & (B - 1u)) == 0u)) cellsNeeded = 1u;
                }
            }

            if (oldActive || (newL != AMR_DRY_LEVEL)) {
                act = 1u;
            }
            if ((newL != oldL) || (newK != oldK)) {
                chg = 1u;
                if (!oldActive && newL != AMR_DRY_LEVEL) {
                    urg = 1u;
                } else if (oldActive && newL == AMR_DRY_LEVEL) {
                    // Active parent fully dried out: rebuild to release storage
                    urg = 1u;
                } else if (oldActive && newL != AMR_DRY_LEVEL) {
                    uint mb = classMob(stA);
                    if (newL == 0u && oldL > 0u && ((mb & AMR_MOB_HARD_L0) != 0u)) {
                        urg = 1u;
                    }
                    if (urg == 0u && newK < oldK) {
                        float maxH = parentClass[pi].maxH;
                        float wOld = cellWidthM(oldL);
                        float dtOld = dtForClock(params.dt_sec, oldK);
                        if (2.0 * params.gravity * maxH * dtOld * dtOld >= (0.75 * wOld) * (0.75 * wOld)) {
                            urg = 1u;
                        } else if (newK == 0u && ((mb & AMR_MOB_PARTWET) != 0u)) {
                            urg = 1u;
                        } else if (newK == 0u && newL == 0u && ((params.flags & AMR_FLAG_PROTECT_EROSION) != 0u) &&
                                   ((mb & AMR_MOB_ERODE_K0) != 0u)) {
                            urg = 1u;
                        }
                    }
                }
            }

            if (!initMode && (act != 0u || chg != 0u)) {
                uint l3 = l3NodeOfParent(pi, px, pz, params.pageCols, w);
                if (act != 0u) atomicAdd(l3Churn[l3].activeParents, 1u);
                if (chg != 0u) atomicAdd(l3Churn[l3].changedParents, 1u);
            }
        }
    }

    sAct[lid] = act;
    sChg[lid] = chg;
    sUrg[lid] = urg;
    sCells[lid] = cellsNeeded;
    barrier();

    for (uint stride = 64u; stride > 0u; stride >>= 1u) {
        if (lid < stride) {
            sAct[lid] += sAct[lid + stride];
            sChg[lid] += sChg[lid + stride];
            sUrg[lid] += sUrg[lid + stride];
            sCells[lid] += sCells[lid + stride];
        }
        barrier();
    }

    if (lid == 0u) {
        if (sAct[0] != 0u) atomicAdd(ctrl.activeParents, sAct[0]);
        if (sChg[0] != 0u) atomicAdd(ctrl.changedParents, sChg[0]);
        if (sUrg[0] != 0u) atomicAdd(ctrl.urgentChanges, sUrg[0]);
        if (sCells[0] != 0u) atomicAdd(ctrl.totalCellsNeeded, sCells[0]);
    }
}
#endif

// ============================================================================
// STAGE 15: 1-thread Prep passes (selected by stageArg):
//   0 : RebuildPrep — reset output histogram/allocation counters
//   1 : EvalPrep — reset eval counters & bump 8x8 block stamp epoch
//   2 : BlockDispPrep — pack blockDisp from blockCount, reset parentCount/superBlockCount
//   3 : ParentDispPrep — pack parentDisp from parentCount
//   4 : SuperBlockDispPrep — pack superBlockDisp from superBlockCount
// ============================================================================
#if ROUTING_PHASE == 15
void main() {
    if (stageArg == 1u) {
        bool initMode = (modeFlags & 1u) != 0u;
        ctrl.activeParents = 0u;
        ctrl.changedParents = 0u;
        ctrl.urgentChanges = 0u;
        ctrl.totalCellsNeeded = 0u;
        rctrl.blockCount = 0u;
        rctrl.superBlockCount = 0u;
        rctrl.blockEpoch += 1u;
        rctrl.pad1 = (!initMode && ctrl.ticks > rctrl.pad0) ? 1u : 0u;
        rctrl.pad0 = ctrl.ticks;
        return;
    }
    if (stageArg == 2u) {
        rctrl.blockDisp = packIndirect2D(min(rctrl.blockCount, totalBlocks8()), 1u);
        rctrl.parentCount = 0u;
        rctrl.superBlockCount = 0u;
        return;
    }
    if (stageArg == 3u) {
        rctrl.parentDisp = packIndirect2D(min(rctrl.parentCount, params.cellCount), 128u);
        if ((modeFlags & 1u) != 0u) {
            rctrl.pad0 = ctrl.ticks;
        }
        return;
    }
    if (stageArg == 4u) {
        rctrl.superBlockDisp = packIndirect2D(min(rctrl.superBlockCount, totalBlocks8()), 1u);
        rctrl.balParentDisp = rctrl.parentDisp;
        rctrl.balSuperBlockDisp = rctrl.superBlockDisp;
        rctrl.balChanged = 0u;
        return;
    }
    if (stageArg == 5u) {
        if (rctrl.balChanged == 0u) {
            rctrl.balParentDisp = uvec4(0u, 1u, 1u, 0u);
            rctrl.balSuperBlockDisp = uvec4(0u, 1u, 1u, 0u);
        } else {
            rctrl.balParentDisp = rctrl.parentDisp;
            rctrl.balSuperBlockDisp = rctrl.superBlockDisp;
            rctrl.balChanged = 0u;
        }
        return;
    }
    if (stageArg == 6u) {
        rctrl.balParentDisp = rctrl.parentDisp;
        rctrl.balSuperBlockDisp = rctrl.superBlockDisp;
        rctrl.balChanged = 0u;
        return;
    }

    ctrl.activeCells = 0u;
    ctrl.nextCellDisp = uvec4(0u, 1u, 1u, 0u);
    ctrl.dryCollarWetted = 0u;
    ctrl.dryFrontierHits = 0u;
    ctrl.erodibleL0Parents = 0u;
    ctrl.bedSlotsUsed = bedWords[3u * storageCount];
    for (uint i = 0u; i < 6u; i++) ctrl.levelCounts[i] = 0u;
    for (uint i = 0u; i < 5u; i++) {
        ctrl.clockCounts[i] = 0u;
        ctrl.fineParentCounts[i] = 0u;
        ctrl.sweDisp[i] = uvec4(0u, 1u, 1u, 0u);
        ctrl.soilDisp[i] = uvec4(0u, 1u, 1u, 0u);
    }
    for (uint i = 0u; i < 4u; i++) {
        ctrl.haloCount[i] = 0u;
    }
}
#endif
