#version 450
// Six-level (W0 = 0.5 m .. W5 = 16 m) adaptive grid classification & evaluation stages.
// Stages (selected via #define EVAL_STAGE):
//   0 : EvalPrep            (1-thread counter reset & indirect dispatch packing)
//   1 : Snapshot            (parent level + per-subcell traction & stats; initMode reconciles BufDyn & tick-0 wave depth)
//   2 : WetPromote          (ReclassEvalStage.WetPromote: wet-parent grain mobilization, Fast Variation rule & bank sill guard -> stateB)
//   3 : DryCollarAndCompact (ReclassEvalStage.DryCollarAndCompact: Ring-1/2 dry-collar admission reading post-promotion stateB -> stateA + reclassParents[])
//   4 : MergeUp             (bottom-up W2 -> W3 -> W4 -> W5 quadtree merge with depth & supply smoothness checks -> stateA)
//   5 : Balance2to1         (2:1 spatial balance clamp ping-ponging stateA <-> stateB)
//   6 : SuperBlockSync      (8x8 supercell block consistency sync)
//   7 : DirtyCheck          (workgroup-reduced activeParents, changedParents & totalCellsNeeded)

#if EVAL_STAGE == 2 || EVAL_STAGE == 3 || EVAL_STAGE == 4 || EVAL_STAGE == 6
layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;
#elif EVAL_STAGE == 0
layout(local_size_x = 1, local_size_y = 1, local_size_z = 1) in;
#else
layout(local_size_x = 128, local_size_y = 1, local_size_z = 1) in;
#endif

// @watershed_amr_common
// @watershed_terrain

struct DynCell {
    vec4 s0; // x=snowWaterEquiv_m, y=soilWater_m, z=surfaceDepth_m, w=cumInfil_m (or signed supply in prior[])
    vec4 s1; // x=qx_E_m2ps, y=qz_S_m2ps, z=canopyStore_m, w=lossAccum_m
};

layout(set = 0, binding = 1, std430) readonly buffer SurfaceFlowParamsBuf { SurfaceFlowParams params; };
#define PAGE_WIDTH params.width
#define PAGE_BINDING 2
// @watershed_pages
layout(set = 0, binding = 3, std430) readonly buffer ProfilesBuf          { uint profile[]; };
layout(set = 0, binding = 4, std430) readonly buffer BedBuf               { uint bedWords[]; };
layout(set = 0, binding = 5, std430) readonly buffer DynCurrBuf           { DynCell dyn_curr[]; };
// `prior[pi].s0.w` carries the signed interval water supply written by watershed_2m_vertical.glsl
// (> 0: ponding/surface supply; < 0: already-infiltrated unponded supply, unwound if floodwater arrives).
layout(set = 0, binding = 6, std430) readonly buffer RetiredDynBuf        { DynCell prior[]; };
layout(set = 0, binding = 7, std430) readonly buffer CellsCurBuf          { Cell cellsCur[]; };
layout(set = 0, binding = 8, std430) readonly buffer DirCurBuf            { uint dirCur[]; };
layout(set = 0, binding = 11, std430) buffer ParentWorkBuf                { ParentWork parentWork[]; };
layout(set = 0, binding = 12, std430) buffer ParentClassBuf               { ParentClass parentClass[]; };
layout(set = 0, binding = 13, std430) buffer ControlBuf                   { AdaptiveControl ctrl; };
layout(set = 0, binding = 15, std430) buffer ReclassParentsBuf            { uint reclassParents[]; };
layout(set = 0, binding = 16, std430) buffer ReclassBlocksBuf             { uint reclassBlocks[]; };
layout(set = 0, binding = 17, std430) buffer ReclassControlBuf            { ReclassControl rctrl; };
layout(set = 0, binding = 18, std430) readonly buffer TileListBuf         { uint tileList[]; };

layout(push_constant) uniform ReclassPush {
    uint stageArg;    // prep mode (Stage 0), tile-list dispatch flag (Stage 1), or ping-pong parity (Stages 5, 6)
    uint modeFlags;   // bit 0 = initMode, bit 1 = firstWindow
    uint currentTick; // host tick index within current exchange window
};

// @watershed_profiles

#if EVAL_STAGE == 1 || EVAL_STAGE == 2
#define BED_INCLUDE_SLOPE_HELPERS
#if EVAL_STAGE == 1
#define BED_INCLUDE_ACTIVE_SET
#endif
#endif
// @watershed_bed_common

uint blockCols8() { return (params.width + 7u) >> 3u; }
uint blockRows8() { return (params.height + 7u) >> 3u; }
uint totalBlocks8() { return blockCols8() * blockRows8(); }

// ============================================================================
// EVAL STAGE 0: 1-thread EvalPrep & indirect dispatch packing
//   stageArg:
//     1 : ResetEval          — reset eval counters & bump 8x8 block stamp epoch
//     2 : PackBlockDisp      — pack blockDisp from blockCount, reset parentCount/superBlockCount
//     3 : PackParentDisp     — pack parentDisp from parentCount
//     4 : PackSuperAndBal    — pack superBlockDisp & initialize 2:1 balance indirects
//     5 : UpdateBalanceLoop  — zero balance indirects when balChanged == 0, else reset balChanged
// ============================================================================
#if EVAL_STAGE == 0
void main() {
    switch (stageArg) {
        case 1u:
            ctrl.activeParents = 0u;
            ctrl.changedParents = 0u;
            ctrl.totalCellsNeeded = 0u;
            rctrl.blockCount = 0u;
            rctrl.superBlockCount = 0u;
            rctrl.blockEpoch += 1u;
            break;
        case 2u:
            rctrl.blockDisp = packIndirect2D(min(rctrl.blockCount, totalBlocks8()), 1u);
            rctrl.parentCount = 0u;
            rctrl.superBlockCount = 0u;
            break;
        case 3u:
            rctrl.parentDisp = packIndirect2D(min(rctrl.parentCount, params.cell_count), 128u);
            break;
        case 4u:
            rctrl.superBlockDisp = packIndirect2D(min(rctrl.superBlockCount, totalBlocks8()), 1u);
            rctrl.balParentDisp = rctrl.parentDisp;
            rctrl.balSuperBlockDisp = rctrl.superBlockDisp;
            rctrl.balChanged = 0u;
            break;
        case 5u:
            if (rctrl.balChanged == 0u) {
                rctrl.balParentDisp = uvec4(0u, 1u, 1u, 0u);
                rctrl.balSuperBlockDisp = uvec4(0u, 1u, 1u, 0u);
            } else {
                rctrl.balParentDisp = rctrl.parentDisp;
                rctrl.balSuperBlockDisp = rctrl.superBlockDisp;
                rctrl.balChanged = 0u;
            }
            break;
        default:
            break;
    }
}
#endif

// ============================================================================
// EVAL STAGE 1: Parent level + per-subcell traction & stats snapshot
// ============================================================================
#if EVAL_STAGE == 1

#define AMR_PREFIX cur_
#define AMR_WIDTH params.width
#define AMR_HEIGHT params.height
#define AMR_DIR_BUF dirCur
#define AMR_CELLS_BUF cellsCur
#define AMR_USE_NEAR_IN_FLUX
// @watershed_amr_access

void markCandidateBlock8(uint bx, uint bz, uint bCols, uint bTotal, uint epoch) {
    uint bIdx = bz * bCols + bx;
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

// Minmod-limited deformed bed rise per 0.5 m subcell (dx / 4), including bedMeanAt.
float deformedAxisGrade(uint logicalIdx, uint stride) {
    uint x = logicalIdx % params.width;
    if ((stride == 1u && (x == 0u || x + 1u == params.width))
        || logicalIdx < stride
        || logicalIdx + stride >= params.width * params.height) {
        return 0.0;
    }
    uint pL = packedParentIndex(logicalIdx - stride);
    if (pL == UNMAPPED_PARENT_IDX || (terrainFlags(pL) & TERRAIN_FLAG_IN_BASIN) == 0u) return 0.0;
    uint pR = packedParentIndex(logicalIdx + stride);
    if (pR == UNMAPPED_PARENT_IDX || (terrainFlags(pR) & TERRAIN_FLAG_IN_BASIN) == 0u) return 0.0;
    uint pC = packedParentIndex(logicalIdx);
    float zC = terrainHeight(pC) + bedMeanAt(pC);
    float riseBack = zC - (terrainHeight(pL) + bedMeanAt(pL));
    float riseFwd  = (terrainHeight(pR) + bedMeanAt(pR)) - zC;
    return 0.125 * (sign(riseBack) + sign(riseFwd)) * min(abs(riseBack), abs(riseFwd));
}

float terrainSlopeMag(uint logicalIdx) {
    float gx = deformedAxisGrade(logicalIdx, 1u);
    float gz = deformedAxisGrade(logicalIdx, params.width);
    return (4.0 / params.dx_m) * length(vec2(gx, gz));
}

float downhillSlopeMag(uint logicalIdx, uint packedParent) {
    float sInt = terrainSlopeMag(logicalIdx);
    uint w = params.width;
    uint px = logicalIdx % w;
    uint pz = logicalIdx / w;
    float zSelf = (terrainHeight(packedParent) - params.datum_asl_m) + bedMeanAt(packedParent);
    float invDx = 1.0 / params.dx_m;

    float sX = 0.0;
    if (px > 0u) {
        uint pW = packedParentIndex(logicalIdx - 1u);
        if (pW != UNMAPPED_PARENT_IDX && (terrainFlags(pW) & TERRAIN_FLAG_IN_BASIN) != 0u) {
            float zW = (terrainHeight(pW) - params.datum_asl_m) + bedMeanAt(pW);
            sX = max(sX, max(0.0, zSelf - zW) * invDx);
        }
    }
    if (px + 1u < w) {
        uint pE = packedParentIndex(logicalIdx + 1u);
        if (pE != UNMAPPED_PARENT_IDX && (terrainFlags(pE) & TERRAIN_FLAG_IN_BASIN) != 0u) {
            float zE = (terrainHeight(pE) - params.datum_asl_m) + bedMeanAt(pE);
            sX = max(sX, max(0.0, zSelf - zE) * invDx);
        }
    }

    float sZ = 0.0;
    if (pz > 0u) {
        uint pN = packedParentIndex(logicalIdx - w);
        if (pN != UNMAPPED_PARENT_IDX && (terrainFlags(pN) & TERRAIN_FLAG_IN_BASIN) != 0u) {
            float zN = (terrainHeight(pN) - params.datum_asl_m) + bedMeanAt(pN);
            sZ = max(sZ, max(0.0, zSelf - zN) * invDx);
        }
    }
    if (pz + 1u < params.height) {
        uint pS = packedParentIndex(logicalIdx + w);
        if (pS != UNMAPPED_PARENT_IDX && (terrainFlags(pS) & TERRAIN_FLAG_IN_BASIN) != 0u) {
            float zS = (terrainHeight(pS) - params.datum_asl_m) + bedMeanAt(pS);
            sZ = max(sZ, max(0.0, zSelf - zS) * invDx);
        }
    }

    return max(sInt, length(vec2(sX, sZ)));
}

void cellFluxStats(uint cid, out float maxAbsQ, out float outSumQ, out float outVecQ) {
    uvec4 cm = cellsCur[cid].meta;
    int cx = int(unpackFx(cm.x));
    int cz = int(unpackFz(cm.x));
    uint cellLvl = cellLevel(cm.z);
    int cellSpan = int(1u << cellLvl);
    float qw = cur_cellWestFlux(cid, cx, cz, cellLvl, cellSpan);
    float qe = cur_cellEastFlux(cid, cx, cz, cellLvl, cellSpan);
    float qn = cur_cellNorthFlux(cid, cx, cz, cellLvl, cellSpan);
    float qs = cur_cellSouthFlux(cid, cx, cz, cellLvl, cellSpan);
    maxAbsQ = max(max(abs(qw), abs(qe)), max(abs(qn), abs(qs)));
    float ow = max(-qw, 0.0);
    float oe = max(qe, 0.0);
    float on = max(-qn, 0.0);
    float os = max(qs, 0.0);
    outSumQ = (ow + oe) + (on + os);
    outVecQ = length(vec4(ow, oe, on, os));
}

// Unified stats reader for active parents (used by both initMode and live mid-window snapshot).
// Accumulates exact per-subcell peak traction qOutVec^2 / hk^(7/3) so shallow fast subcells
// cannot have their Shields shear diluted by deeper subcells in the same 2 m parent.
void sampleActiveParentStats(
    uint entry, uint curLvl, bool useKahanMean,
    out float meanH, out float maxH, out float minH,
    out float maxQ, out float outQ, out float maxOutV,
    out float maxTraction, out float maxStress)
{
    uint base = dirBase(entry);
    meanH = 0.0;
    maxH = 0.0;
    minH = 1e30;
    maxQ = 0.0;
    outQ = 0.0;
    maxOutV = 0.0;
    maxTraction = 0.0;
    maxStress = 0.0;

    if (curLvl >= 2u) {
        float hk = cellsCur[base].geom.y;
        meanH = hk;
        maxH = hk;
        minH = hk;
        float qAbs, qOutSum, qOutVec;
        cellFluxStats(base, qAbs, qOutSum, qOutVec);
        maxQ = qAbs;
        outQ = qOutVec;
        if (hk > 1e-4) {
            maxOutV = qOutSum / max(hk, 0.002);
            if (qOutVec > 0.0) maxTraction = (qOutVec * qOutVec) / pow(hk, 7.0 / 3.0);
        }
    } else if (curLvl == 1u) {
        float sumH = 0.0;
        for (uint k = 0u; k < 4u; k++) {
            float hk = cellsCur[base + k].geom.y;
            sumH += hk;
            maxH = max(maxH, hk);
            minH = min(minH, hk);
            float qAbs, qOutSum, qOutVec;
            cellFluxStats(base + k, qAbs, qOutSum, qOutVec);
            maxQ = max(maxQ, qAbs);
            outQ = max(outQ, qOutVec);
            if (hk > 1e-4) {
                maxOutV = max(maxOutV, qOutSum / max(hk, 0.002));
                if (qOutVec > 0.0) maxTraction = max(maxTraction, (qOutVec * qOutVec) / pow(hk, 7.0 / 3.0));
            }
        }
        meanH = 0.25 * sumH;
    } else {
        precise float vol = 0.0, carry = 0.0;
        for (uint k = 0u; k < 16u; k++) {
            float hk = cellsCur[base + k].geom.y;
            if (useKahanMean) {
                precise float inc = hk - carry;
                precise float upd = vol + inc;
                carry = (upd - vol) - inc;
                vol = upd;
            } else {
                vol += hk;
            }
            maxH = max(maxH, hk);
            minH = min(minH, hk);
            float qAbs, qOutSum, qOutVec;
            cellFluxStats(base + k, qAbs, qOutSum, qOutVec);
            maxQ = max(maxQ, qAbs);
            outQ = max(outQ, qOutVec);
            if (hk > 1e-4) {
                maxOutV = max(maxOutV, qOutSum / max(hk, 0.002));
                if (qOutVec > 0.0) maxTraction = max(maxTraction, (qOutVec * qOutVec) / pow(hk, 7.0 / 3.0));
            }
            maxStress = max(maxStress, cellsCur[base + k].geom.w);
        }
        meanH = vol * 0.0625;
    }
}

void main() {
    bool initMode = (modeFlags & 1u) != 0u;
    bool firstWindow = (modeFlags & 2u) != 0u;

    uint packedParent;
    if (initMode) {
        if (stageArg == 1u) {
            uint idx = flatGlobalId1D();
            uint tid = idx >> 8u;
            if (tid >= tileList[0]) return;
            uint packedTile = tileList[tid + 1u];
            uint pxT = (packedTile & 0xffffu) * 16u + (idx & 15u);
            uint pzT = (packedTile >> 16u) * 16u + ((idx >> 4u) & 15u);
            if (pxT >= params.width || pzT >= params.height) return;
            packedParent = packedParentIndexXZ(pxT, pzT);
            if (packedParent == UNMAPPED_PARENT_IDX || packedParent >= params.cell_count) return;
        } else {
            packedParent = flatGlobalId1D();
            if (packedParent >= params.cell_count) return;
        }
    } else {
        uint idx = flatGlobalId1D();
        if (idx >= rctrl.parentCount) return;
        packedParent = reclassParents[idx];
        if (packedParent >= params.cell_count) return;
    }

    uint dryState = packClassState(ADAPTIVE_DRY_LEVEL, 0u, 0u);
    uint tFlags = terrainFlags(packedParent);
    if ((tFlags & TERRAIN_FLAG_IN_BASIN) == 0u) {
        if (parentClass[packedParent].stateA != dryState || parentClass[packedParent].stateB != dryState) {
            parentClass[packedParent] = ParentClass(dryState, dryState, 0.0, 0.0);
        }
        return;
    }

    uint entry = dirCur[packedParent];
    uint curLvl = (entry != 0u) ? dirLevel(entry) : ADAPTIVE_DRY_LEVEL;

    if (initMode) {
        vec4 dynS0 = dyn_curr[packedParent].s0;
        float sup = prior[packedParent].s0.w;

        // Fast dry skip on initMode: ReclassRebuildStage.AllocateCells lazily initializes parentWork if admitted as collar.
        if (entry == 0u && dynS0.z <= 0.0 && sup <= 0.0) {
            if (parentClass[packedParent].stateA != dryState || parentClass[packedParent].stateB != dryState) {
                parentClass[packedParent] = ParentClass(dryState, dryState, 0.0, 0.0);
            }
            return;
        }

        parentWork[packedParent].soilWaterAndInfil = dynS0.yw;
        if (firstWindow || entry == 0u) {
            parentWork[packedParent].soilKahanCarry = vec2(0.0);
        }
        parentWork[packedParent].supplyAndDepth.x = sup;
    } else if (entry == 0u && parentWork[packedParent].supplyAndDepth.x <= 0.0) {
        parentWork[packedParent].supplyAndDepth.y = 0.0;
        if (parentClass[packedParent].stateA != dryState || parentClass[packedParent].stateB != dryState) {
            parentClass[packedParent] = ParentClass(dryState, dryState, 0.0, 0.0);
        }
        return;
    }

    uint px, pz;
    packedParentXZ(packedParent, px, pz);
    uint logicalParent = pz * params.width + px;
    float meanH = 0.0;
    float maxH = 0.0;
    float minH = 1e30;
    float maxQ = 0.0;
    float outQ = 0.0;
    float maxOutV = 0.0;
    float maxTraction = 0.0;
    float maxStress = 0.0;

    if (initMode) {
        float targetH = dyn_curr[packedParent].s0.z;
        if (entry != 0u) {
            float oldH, oldMaxH, oldMinH;
            sampleActiveParentStats(entry, curLvl, true,
                                    oldH, oldMaxH, oldMinH, maxQ, outQ, maxOutV, maxTraction, maxStress);
            if (targetH <= 0.0) {
                meanH = 0.0;
                maxH = 0.0;
                minH = 0.0;
                maxQ = 0.0;
                outQ = 0.0;
                maxOutV = 0.0;
                maxTraction = 0.0;
                maxStress = 0.0;
            } else if (oldH != targetH) {
                meanH = targetH;
                if (oldH > targetH) {
                    float depthScale = (oldH > 0.0) ? (targetH / oldH) : 0.0;
                    maxH = oldMaxH * depthScale;
                    minH = oldMinH * depthScale;
                    float velScale = max(targetH, 0.002) / max(oldH, 0.002);
                    if (velScale > 1e-4) maxOutV /= velScale;
                    if (maxTraction > 0.0) maxTraction *= pow(max(depthScale, 1e-4), -7.0 / 3.0);
                } else {
                    float add = targetH - oldH;
                    maxH = oldMaxH + add;
                    minH = oldMinH + add;
                }
            } else {
                meanH = oldH;
                maxH = oldMaxH;
                minH = oldMinH;
            }
        } else {
            meanH = targetH;
            if (targetH > 0.0) {
                uint reliefOff = reliefOffsetForPackedParent(packedParent);
                uint bedSlot = bedSlotAt(packedParent);
                vec2 slopes = parentGrades(logicalParent, reliefOff);
                if (reliefOff != 0u || bedSlot != 0u || slopes.x != 0.0 || slopes.y != 0.0) {
                    float floorZ;
                    float zRel[16];
                    float level = solveActiveSetLevel(packedParent, reliefOff, slopes, targetH, floorZ, zRel);
                    maxH = 0.0;
                    minH = 1e30;
                    for (uint k = 0u; k < 16u; k++) {
                        precise float hk = max(0.0, level - zRel[k]);
                        maxH = max(maxH, hk);
                        minH = min(minH, hk);
                    }
                } else {
                    maxH = targetH;
                    minH = targetH;
                }
                vec2 initQ = dyn_curr[packedParent].s1.xy;
                maxQ = max(abs(initQ.x), abs(initQ.y));
                outQ = length(initQ);
                maxOutV = (meanH > 1e-4) ? ((abs(initQ.x) + abs(initQ.y)) / max(meanH, 0.002)) : 0.0;
                if (targetH > 1e-4 && outQ > 0.0) {
                    maxTraction = (outQ * outQ) / pow(targetH, 7.0 / 3.0);
                }
            } else {
                maxH = 0.0;
                minH = 0.0;
            }
        }

        // Observe initial peak depth for exact tick-0 wave refinement
        if (maxH > 0.0) {
            float subcellWidthM = 0.25 * params.dx_m;
            if (2.0 * params.gravity_mps2 * maxH * params.dt_sec * params.dt_sec >= subcellWidthM * subcellWidthM) {
                atomicMax(ctrl.deepestBits, floatBitsToUint(maxH));
            }
        }
    } else if (entry != 0u) {
        sampleActiveParentStats(entry, curLvl, false,
                                meanH, maxH, minH, maxQ, outQ, maxOutV, maxTraction, maxStress);
    } else {
        minH = 0.0;
    }

    parentWork[packedParent].supplyAndDepth.y = meanH;

    bool willPond = (parentWork[packedParent].supplyAndDepth.x > 0.0);
    if (meanH <= 0.0 && !willPond) {
        parentClass[packedParent] = ParentClass(dryState, dryState, 0.0, 0.0);
        if (entry != 0u) {
            uint bCols = blockCols8();
            markCandidateBlock8(px >> 3u, pz >> 3u, bCols, bCols * blockRows8(), rctrl.blockEpoch);
        }
        return;
    }

    float regNow = max(0.0, terrainSoil(packedParent) + bedMeanAt(packedParent));
    bool grainMob = false;
    bool nearMotion = false;
    float hMobEval = max(maxH, max(0.0, parentWork[packedParent].supplyAndDepth.x));
    if (regNow > 0.0 && hMobEval > 0.0) {
        float d50 = terrainGrain(packedParent);
        float grainN = min(params.manning_n, pow(d50, 1.0 / 6.0) / 21.1);
        float thetaFlow = (maxTraction > 0.0)
            ? (grainN * grainN * maxTraction / (1.65 * d50))
            : 0.0;
        bool slopeRestMob = false;
        bool nearSlopeMotion = false;
        if (outQ == 0.0 && hMobEval >= PARTWET_DEPTH_MIN_M) {
            float slopeMag = downhillSlopeMag(logicalParent, packedParent);
            float skinRatio = grainN / params.manning_n;
            float thetaSlope = (skinRatio * skinRatio) * (hMobEval * slopeMag) / (1.65 * d50);
            slopeRestMob = (thetaSlope >= 0.75 * SHIELDS_CRIT);
            nearSlopeMotion = (thetaSlope >= SHIELDS_NEAR_CRIT);
        }
        grainMob = (thetaFlow >= SHIELDS_PROMOTE) || slopeRestMob || (maxStress > 0.0);
        nearMotion = (thetaFlow >= SHIELDS_NEAR_CRIT) || nearSlopeMotion || (maxStress > 0.0);
    }

    bool partlyWet = (meanH > 0.0 && minH <= 0.0);
    bool hasOutlet = (tFlags & TERRAIN_FLAG_OUTLET) != 0u;
    bool hasRelief = (reliefOffsetForPackedParent(packedParent) != 0u);
    bool hasBed = (bedSlotAt(packedParent) != 0u);
    bool partlyWetFine = partlyWet && (maxH >= PARTWET_DEPTH_MIN_M || maxQ >= params.flow_refine_threshold || hasOutlet || grainMob);
    bool forceW0 = (params.max_level == 0u || partlyWetFine || hasOutlet || hasRelief || hasBed || grainMob);

    uint parentFlags = (grainMob ? PARENT_FLAG_GRAIN_MOB : 0u)
                     | PARENT_FLAG_WET
                     | (forceW0 ? PARENT_FLAG_FORCE_W0_FINE : 0u)
                     | ((maxOutV >= 0.5) ? PARENT_FLAG_FAST_FLOW : 0u)
                     | (partlyWetFine ? PARENT_FLAG_PARTWET : 0u)
                     | (nearMotion ? PARENT_FLAG_ERODING : 0u);

    float t1 = params.flow_refine_threshold;
    float t0 = 10.0 * t1;
    uint qLvl = (maxQ >= t0 || (entry != 0u && curLvl == 0u && maxQ >= COARSEN_DEADBAND_FRAC * t0)) ? 0u
              : ((maxQ >= t1 || (entry != 0u && curLvl <= 1u && maxQ >= COARSEN_DEADBAND_FRAC * t1)) ? 1u
              : 2u);
    uint lvl = forceW0 ? 0u : min(qLvl, params.max_level);
    uint ratio8 = encodeMinHRatio8(minH, maxH);
    uint packedState = packClassState(lvl, parentFlags, ratio8);

    parentClass[packedParent] = ParentClass(packedState, packedState, maxH, maxQ);
    markBlockAndCollar8(px, pz);
}
#endif

// ============================================================================
// EVAL STAGE 2 (ReclassEvalStage.WetPromote): Wet-parent neighbor mobilization, Fast Variation rule
//                          & channel-bank sill guard.
//                          Reads stateA (read-only), writes stateB (self-only).
// ============================================================================
#if EVAL_STAGE == 2
bool isGrainMobAtA(int x, int z, int w, int h) {
    if (x < 0 || z < 0 || x >= w || z >= h) return false;
    uint pNb = packedParentIndexXZ(uint(x), uint(z));
    if (pNb == UNMAPPED_PARENT_IDX) return false;
    return (classFlags(parentClass[pNb].stateA) & PARENT_FLAG_GRAIN_MOB) != 0u;
}

float wetDepthDiffXZ(uint x, uint z, float selfH, float selfWidthM) {
    uint pNb = packedParentIndexXZ(x, z);
    if (pNb == UNMAPPED_PARENT_IDX || (terrainFlags(pNb) & TERRAIN_FLAG_IN_BASIN) == 0u) return 0.0;
    float hNb = parentWork[pNb].supplyAndDepth.y;
    if (hNb <= 0.0) return 0.0;
    uint eNb = dirCur[pNb];
    float wNb = max(2.0, cellWidthMeters((eNb != 0u) ? dirLevel(eNb) : 0u));
    return abs(selfH - hNb) * (4.0 / (selfWidthM + wNb));
}

bool checkBankNeighborXZ(uint x, uint z, float elevP, float maxHP, vec2 gP, float signX, float signZ) {
    uint pNb = packedParentIndexXZ(x, z);
    if (pNb == UNMAPPED_PARENT_IDX || (terrainFlags(pNb) & TERRAIN_FLAG_IN_BASIN) == 0u) return false;
    uint stNb = parentClass[pNb].stateA;
    if ((classFlags(stNb) & PARENT_FLAG_WET) == 0u) return false;
    if (bedSlotAt(pNb) != 0u) return true;
    float maxHNb = parentClass[pNb].maxDepthMeters;
    if (maxHNb < 0.05 || maxHNb <= maxHP + 0.02) return false;
    float elevNb = terrainHeight(pNb) - params.datum_asl_m;
    if (elevNb >= elevP && reliefOffsetForPackedParent(pNb) == 0u) return false;
    float zFaceMin = (signX != 0.0)
        ? (elevP + 1.5 * signX * gP.x - 1.5 * abs(gP.y))
        : (elevP + 1.5 * signZ * gP.y - 1.5 * abs(gP.x));
    float stageNb = elevNb + maxHNb;
    return (stageNb + 0.15 >= zFaceMin);
}

void main() {
    uint bIdx = flatGroupId1D();
    if (bIdx >= rctrl.blockCount) return;

    uint bTotal = totalBlocks8();
    uint packedBlock = reclassBlocks[bTotal + bIdx];
    uint pxU = (packedBlock & 0xffffu) * 8u + gl_LocalInvocationID.x;
    uint pzU = (packedBlock >> 16u) * 8u + gl_LocalInvocationID.y;
    uint w = params.width;
    uint h = params.height;
    if (pxU >= w || pzU >= h) return;

    uint packedParent = packedParentIndexXZ(pxU, pzU);
    if (packedParent == UNMAPPED_PARENT_IDX || packedParent >= params.cell_count
        || (terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) == 0u) {
        return;
    }

    uint stA = parentClass[packedParent].stateA;
    uint lvl = classLevel(stA);
    if (lvl == ADAPTIVE_DRY_LEVEL) return;

    uint pFlags = classFlags(stA);
    uint ratio8 = classExtra(stA);
    int px = int(pxU);
    int pz = int(pzU);
    int iw = int(w);
    int ih = int(h);

    bool nbMob = isGrainMobAtA(px - 1, pz, iw, ih) || isGrainMobAtA(px + 1, pz, iw, ih)
              || isGrainMobAtA(px, pz - 1, iw, ih) || isGrainMobAtA(px, pz + 1, iw, ih);
    if (nbMob) {
        lvl = 0u;
        pFlags |= PARENT_FLAG_FORCE_W0_FINE;
    } else {
        // Fast Variation spatial rule: varScore = max(Q, depth_grad_weight * dH) with 0.75x downward deadband
        if ((pFlags & PARENT_FLAG_FORCE_W0_FINE) == 0u) {
            float selfH = parentWork[packedParent].supplyAndDepth.y;
            float selfQ = parentClass[packedParent].maxIncidentFluxM2ps;
            uint entryP = dirCur[packedParent];
            uint lvlP = (entryP != 0u) ? dirLevel(entryP) : 0u;
            float selfWidthM = max(2.0, cellWidthMeters(lvlP));

            float dH = 0.0;
            if (px > 0)      dH = max(dH, wetDepthDiffXZ(pxU - 1u, pzU, selfH, selfWidthM));
            if (px + 1 < iw) dH = max(dH, wetDepthDiffXZ(pxU + 1u, pzU, selfH, selfWidthM));
            if (pz > 0)      dH = max(dH, wetDepthDiffXZ(pxU, pzU - 1u, selfH, selfWidthM));
            if (pz + 1 < ih) dH = max(dH, wetDepthDiffXZ(pxU, pzU + 1u, selfH, selfWidthM));

            float varScore = max(selfQ, params.depth_grad_weight_mps * dH);
            float t1 = params.flow_refine_threshold;
            float t0 = 10.0 * t1;
            uint nextLvl;
            if (entryP == 0u) {
                if (varScore >= t0)      nextLvl = 0u;
                else if (varScore >= t1) nextLvl = 1u;
                else                     nextLvl = 2u;
            } else {
                if (varScore >= t0 || (lvlP == 0u && varScore >= COARSEN_DEADBAND_FRAC * t0))      nextLvl = 0u;
                else if (varScore >= t1 || (lvlP <= 1u && varScore >= COARSEN_DEADBAND_FRAC * t1)) nextLvl = 1u;
                else                                                                               nextLvl = 2u;
            }
            lvl = min(nextLvl, params.max_level);
        }

        // Physical channel-bank sill guard
        if ((params.flags & ADAPTIVE_FLAG_BANK_GUARD) != 0u && lvl > 0u) {
            float elevP = terrainHeight(packedParent) - params.datum_asl_m;
            float maxHP = parentClass[packedParent].maxDepthMeters;
            vec2 gP = parentGrades(pzU * w + pxU, 0u);
            bool protectBank = false;
            if (px > 0)                        protectBank = protectBank || checkBankNeighborXZ(pxU - 1u, pzU, elevP, maxHP, gP, -1.0, 0.0);
            if (!protectBank && px + 1 < iw)   protectBank = protectBank || checkBankNeighborXZ(pxU + 1u, pzU, elevP, maxHP, gP,  1.0, 0.0);
            if (!protectBank && pz > 0)        protectBank = protectBank || checkBankNeighborXZ(pxU, pzU - 1u, elevP, maxHP, gP,  0.0, -1.0);
            if (!protectBank && pz + 1 < ih)   protectBank = protectBank || checkBankNeighborXZ(pxU, pzU + 1u, elevP, maxHP, gP,  0.0,  1.0);
            if (protectBank) {
                lvl = 0u;
                pFlags |= PARENT_FLAG_FORCE_W0_FINE;
            }
        }
    }

    uint newStB = packClassState(lvl, pFlags, ratio8);
    if (newStB != parentClass[packedParent].stateB) {
        parentClass[packedParent].stateB = newStB;
    }
}
#endif

// ============================================================================
// EVAL STAGE 3 (ReclassEvalStage.DryCollarAndCompact): Ring-1/Ring-2 dry-collar admission reading post-promotion
//                          stateB (read-only), writing final stateA (self-only) and
//                          compacting reclassParents[].
// ============================================================================
#if EVAL_STAGE == 3
uint wetLevelAtB(int x, int z, int w, int h) {
    if (x < 0 || z < 0 || x >= w || z >= h) return ADAPTIVE_DRY_LEVEL;
    uint pNb = packedParentIndexXZ(uint(x), uint(z));
    if (pNb == UNMAPPED_PARENT_IDX) return ADAPTIVE_DRY_LEVEL;
    uint stNb = parentClass[pNb].stateB;
    if ((classFlags(stNb) & PARENT_FLAG_WET) == 0u) return ADAPTIVE_DRY_LEVEL;
    return classLevel(stNb);
}

bool isActiveFrontDownhillB(int x, int z, int w, int h, float elevSelf) {
    if (x < 0 || z < 0 || x >= w || z >= h) return false;
    uint pNb = packedParentIndexXZ(uint(x), uint(z));
    if (pNb == UNMAPPED_PARENT_IDX) return false;
    uint stNb = parentClass[pNb].stateB;
    uint pFlags = classFlags(stNb);
    if ((pFlags & PARENT_FLAG_WET) == 0u) return false;
    bool fastOrActive = (pFlags & (PARENT_FLAG_GRAIN_MOB | PARENT_FLAG_PARTWET | PARENT_FLAG_ERODING | PARENT_FLAG_FAST_FLOW)) != 0u;
    if (!fastOrActive) return false;
    // A parent mean cannot exclude contact across a displaced or surveyed subcell bed.
    if (bedSlotAt(pNb) != 0u || reliefOffsetForPackedParent(pNb) != 0u) return true;
    float stageNb = (terrainHeight(pNb) - params.datum_asl_m) + parentClass[pNb].maxDepthMeters;
    return elevSelf <= stageNb + 0.5;
}

shared uint s_actCount;
shared uint s_actBase;

void main() {
    uint bIdx = flatGroupId1D();
    if (bIdx >= rctrl.blockCount) return;

    uint bTotal = totalBlocks8();
    uint packedBlock = reclassBlocks[bTotal + bIdx];
    uint pxU = (packedBlock & 0xffffu) * 8u + gl_LocalInvocationID.x;
    uint pzU = (packedBlock >> 16u) * 8u + gl_LocalInvocationID.y;
    uint w = params.width;
    uint h = params.height;

    if (gl_LocalInvocationIndex == 0u) s_actCount = 0u;
    barrier();

    uint packedParent = UNMAPPED_PARENT_IDX;
    bool keepParent = false;

    if (pxU < w && pzU < h) {
        packedParent = packedParentIndexXZ(pxU, pzU);
        if (packedParent != UNMAPPED_PARENT_IDX && packedParent < params.cell_count
            && (terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) != 0u) {
            uint stB = parentClass[packedParent].stateB;
            uint lvl = classLevel(stB);
            uint pFlags = classFlags(stB);
            uint ratio8 = classExtra(stB);

            if (lvl == ADAPTIVE_DRY_LEVEL) {
                int px = int(pxU);
                int pz = int(pzU);
                int iw = int(w);
                int ih = int(h);
                uint lW = wetLevelAtB(px - 1, pz, iw, ih);
                uint lE = wetLevelAtB(px + 1, pz, iw, ih);
                uint lN = wetLevelAtB(px, pz - 1, iw, ih);
                uint lS = wetLevelAtB(px, pz + 1, iw, ih);
                uint minNbWet = min(min(lW, lE), min(lN, lS));
                if (minNbWet != ADAPTIVE_DRY_LEVEL) {
                    uint minWetLvl = min(min(2u, params.max_level), minNbWet);
                    bool forceFine = (reliefOffsetForPackedParent(packedParent) != 0u)
                                  || (bedSlotAt(packedParent) != 0u)
                                  || ((terrainFlags(packedParent) & TERRAIN_FLAG_OUTLET) != 0u);
                    lvl = forceFine ? 0u : minWetLvl;
                    if (lvl == 0u) pFlags |= PARENT_FLAG_FORCE_W0_FINE;
                } else if ((params.flags & ADAPTIVE_FLAG_DRY_COLLAR_2RINGS) != 0u) {
                    bool ring2 = (wetLevelAtB(px - 2, pz, iw, ih) == 0u) || (wetLevelAtB(px + 2, pz, iw, ih) == 0u)
                              || (wetLevelAtB(px, pz - 2, iw, ih) == 0u) || (wetLevelAtB(px, pz + 2, iw, ih) == 0u)
                              || (wetLevelAtB(px - 1, pz - 1, iw, ih) == 0u) || (wetLevelAtB(px + 1, pz - 1, iw, ih) == 0u)
                              || (wetLevelAtB(px - 1, pz + 1, iw, ih) == 0u) || (wetLevelAtB(px + 1, pz + 1, iw, ih) == 0u);
                    if (ring2) {
                        bool forceFine = (reliefOffsetForPackedParent(packedParent) != 0u)
                                      || (bedSlotAt(packedParent) != 0u);
                        if (!forceFine) {
                            float elevSelf = terrainHeight(packedParent) - params.datum_asl_m;
                            forceFine = isActiveFrontDownhillB(px - 2, pz, iw, ih, elevSelf)
                                     || isActiveFrontDownhillB(px + 2, pz, iw, ih, elevSelf)
                                     || isActiveFrontDownhillB(px, pz - 2, iw, ih, elevSelf)
                                     || isActiveFrontDownhillB(px, pz + 2, iw, ih, elevSelf)
                                     || isActiveFrontDownhillB(px - 1, pz - 1, iw, ih, elevSelf)
                                     || isActiveFrontDownhillB(px + 1, pz - 1, iw, ih, elevSelf)
                                     || isActiveFrontDownhillB(px - 1, pz + 1, iw, ih, elevSelf)
                                     || isActiveFrontDownhillB(px + 1, pz + 1, iw, ih, elevSelf);
                        }
                        lvl = forceFine ? 0u : min(1u, params.max_level);
                        if (forceFine) pFlags |= PARENT_FLAG_FORCE_W0_FINE;
                    }
                }
            }

            uint finalStA = packClassState(lvl, pFlags, ratio8);
            if (finalStA != parentClass[packedParent].stateA) {
                parentClass[packedParent].stateA = finalStA;
            }
            keepParent = (lvl != ADAPTIVE_DRY_LEVEL) || (dirCur[packedParent] != 0u);
        }
    }

    uint localSlot = keepParent ? atomicAdd(s_actCount, 1u) : 0u;
    barrier();
    if (gl_LocalInvocationIndex == 0u && s_actCount > 0u) {
        s_actBase = atomicAdd(rctrl.parentCount, s_actCount);
    }
    barrier();
    if (keepParent) {
        uint gSlot = s_actBase + localSlot;
        if (gSlot < params.cell_count) reclassParents[gSlot] = packedParent;
    }
}
#endif

// ============================================================================
// EVAL STAGE 4: Bottom-up quadtree spatial merge-up (W2 -> W3 -> W4 -> W5)
//               Operates on disjoint 8x8 blocks: reads & updates stateA.
// ============================================================================
#if EVAL_STAGE == 4
shared uint  s_mergeLvl[8][8];
shared uint  s_canMerge[8][8]; // Wet with no rock drag, eligible for W >= 3
shared float s_mergeElev[8][8];
shared float s_mergeH[8][8];
shared float s_mergeMaxH[8][8];
shared float s_mergeMinH[8][8];
shared float s_mergeSupply[8][8];
shared uint  s_hasSuper;

void main() {
    uint bIdx = flatGroupId1D();
    if (bIdx >= rctrl.blockCount) return;

    uint bTotal = totalBlocks8();
    uint packedBlock = reclassBlocks[bTotal + bIdx];
    uint lx = gl_LocalInvocationID.x;
    uint lz = gl_LocalInvocationID.y;
    uint px = (packedBlock & 0xffffu) * 8u + lx;
    uint pz = (packedBlock >> 16u) * 8u + lz;
    uint w = params.width;
    uint h = params.height;

    if (gl_LocalInvocationIndex == 0u) s_hasSuper = 0u;

    uint packedParent = UNMAPPED_PARENT_IDX;
    bool inBasin = false;
    uint stA = packClassState(ADAPTIVE_DRY_LEVEL, 0u, 0u);

    if (px < w && pz < h) {
        packedParent = packedParentIndexXZ(px, pz);
        if (packedParent != UNMAPPED_PARENT_IDX && (terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) != 0u) {
            inBasin = true;
            stA = parentClass[packedParent].stateA;
        }
    }

    if (inBasin) {
        uint pFlags = classFlags(stA);
        bool canMergeUp = ((pFlags & PARENT_FLAG_WET) != 0u) && (terrainRockCode(terrainFlags(packedParent)) == 0u);
        s_mergeLvl[lz][lx] = classLevel(stA);
        s_canMerge[lz][lx] = canMergeUp ? 1u : 0u;
        s_mergeElev[lz][lx] = terrainHeight(packedParent) - params.datum_asl_m;
        float maxH = parentClass[packedParent].maxDepthMeters;
        vec2 supDepth = parentWork[packedParent].supplyAndDepth;
        s_mergeSupply[lz][lx] = max(0.0, supDepth.x);
        s_mergeH[lz][lx] = supDepth.y;
        s_mergeMaxH[lz][lx] = maxH;
        s_mergeMinH[lz][lx] = decodeMinH(stA, maxH);
    } else {
        s_mergeLvl[lz][lx] = ADAPTIVE_DRY_LEVEL;
        s_canMerge[lz][lx] = 0u;
        s_mergeElev[lz][lx] = 0.0;
        s_mergeSupply[lz][lx] = 0.0;
        s_mergeH[lz][lx] = 0.0;
        s_mergeMaxH[lz][lx] = 0.0;
        s_mergeMinH[lz][lx] = 0.0;
    }
    barrier();

    if (params.max_level >= 3u) {
        for (uint targetLvl = 3u; targetLvl <= params.max_level; targetLvl++) {
            uint sideParents = 1u << (targetLvl - 2u);
            uint halfSide = sideParents >> 1u;
            if (((lx & (sideParents - 1u)) == 0u) && ((lz & (sideParents - 1u)) == 0u)) {
                bool allReady = true;
                float z00 = 0.0, z10 = 0.0, z01 = 0.0, z11 = 0.0;
                for (uint dz = 0u; dz < sideParents; dz++) {
                    for (uint dx = 0u; dx < sideParents; dx++) {
                        if (s_mergeLvl[lz + dz][lx + dx] != targetLvl - 1u) { allReady = false; break; }
                        if (s_canMerge[lz + dz][lx + dx] == 0u) { allReady = false; break; }
                        float e = s_mergeElev[lz + dz][lx + dx];
                        if (dz < halfSide) {
                            if (dx < halfSide) z00 += e; else z10 += e;
                        } else {
                            if (dx < halfSide) z01 += e; else z11 += e;
                        }
                    }
                    if (!allReady) break;
                }
                if (allReady) {
                    float invQuad = 1.0 / float(halfSide * halfSide);
                    z00 *= invQuad; z10 *= invQuad; z01 *= invQuad; z11 *= invQuad;
                    float zMean = 0.25 * (z00 + z10 + z01 + z11);
                    float dzDx = 0.5 * ((z10 + z11) - (z00 + z01)) / float(halfSide);
                    float dzDz = 0.5 * ((z01 + z11) - (z00 + z10)) / float(halfSide);
                    float halfCenter = 0.5 * float(sideParents - 1u);
                    float maxDev = 0.0;
                    for (uint dz = 0u; dz < sideParents; dz++) {
                        float offZ = float(dz) - halfCenter;
                        for (uint dx = 0u; dx < sideParents; dx++) {
                            float offX = float(dx) - halfCenter;
                            float zPlane = zMean + dzDx * offX + dzDz * offZ;
                            maxDev = max(maxDev, abs(s_mergeElev[lz + dz][lx + dx] - zPlane));
                        }
                    }
                    bool fieldSmooth = false;
                    if (maxDev <= params.merge_plane_tol_m) {
                        float sumH = 0.0, bMaxH = 0.0, bMinH = 1e30;
                        float sumSup = 0.0, bMaxSup = 0.0, bMinSup = 1e30;
                        for (uint dz = 0u; dz < sideParents; dz++) {
                            for (uint dx = 0u; dx < sideParents; dx++) {
                                sumH += s_mergeH[lz + dz][lx + dx];
                                bMaxH = max(bMaxH, s_mergeMaxH[lz + dz][lx + dx]);
                                bMinH = min(bMinH, s_mergeMinH[lz + dz][lx + dx]);
                                float sup = s_mergeSupply[lz + dz][lx + dx];
                                sumSup += sup;
                                bMaxSup = max(bMaxSup, sup);
                                bMinSup = min(bMinSup, sup);
                            }
                        }
                        float invArea = 1.0 / float(sideParents * sideParents);
                        float meanH = sumH * invArea;
                        if (meanH > 0.0) {
                            fieldSmooth = (bMaxH - bMinH) <= 0.25 * meanH;
                        } else {
                            // Dry parents waking from interval supply: require uniform supply so
                            // localized 2 m groundwater spring seepage is not smeared across W3..W5.
                            float meanSup = sumSup * invArea;
                            fieldSmooth = (meanSup > 0.0) && ((bMaxSup - bMinSup) <= 0.25 * meanSup);
                        }
                    }
                    if (fieldSmooth) {
                        for (uint dz = 0u; dz < sideParents; dz++) {
                            for (uint dx = 0u; dx < sideParents; dx++) {
                                s_mergeLvl[lz + dz][lx + dx] = targetLvl;
                            }
                        }
                    }
                }
            }
            barrier();
        }
    }

    if (inBasin) {
        uint outLvl = s_mergeLvl[lz][lx];
        uint nextStA = packClassState(outLvl, classFlags(stA), classExtra(stA));
        if (nextStA != stA) parentClass[packedParent].stateA = nextStA;
        if (outLvl >= 3u && outLvl != ADAPTIVE_DRY_LEVEL) {
            atomicOr(s_hasSuper, 1u);
        }
    }
    barrier();
    if (gl_LocalInvocationIndex == 0u && s_hasSuper != 0u) {
        uint slot = atomicAdd(rctrl.superBlockCount, 1u);
        if (slot < bTotal) {
            reclassBlocks[2u * bTotal + slot] = packedBlock;
        }
    }
}
#endif

// ============================================================================
// EVAL STAGE 5: 2:1 spatial balance clamp (ping-pong stateA <-> stateB)
// ============================================================================
#if EVAL_STAGE == 5
shared uint s_balChanged;

uint readLvlPi(uint pNb, bool readB) {
    return classLevel(readB ? parentClass[pNb].stateB : parentClass[pNb].stateA);
}

uint readLvlXZ(uint x, uint z, bool readB) {
    uint pNb = packedParentIndexXZ(x, z);
    if (pNb == UNMAPPED_PARENT_IDX) return ADAPTIVE_DRY_LEVEL;
    return readLvlPi(pNb, readB);
}

void main() {
    if (gl_LocalInvocationID.x == 0u) s_balChanged = 0u;
    barrier();

    uint idx = flatGlobalId1D();
    bool changed = false;
    if (idx < rctrl.parentCount) {
        uint packedParent = reclassParents[idx];
        if (packedParent < params.cell_count) {
            bool readB = (stageArg & 1u) != 0u;
            uint origL = readLvlPi(packedParent, readB);
            uint myL = origL;
            if (myL != ADAPTIVE_DRY_LEVEL && myL > 0u) {
                if (pageColumns != 0u) {
                    uint rem = packedParent % PAGE_AREA_PARENTS;
                    uint lx = rem % PAGE_SIDE_PARENTS;
                    uint lz = rem / PAGE_SIDE_PARENTS;
                    if (lx > 0u && lx + 1u < PAGE_SIDE_PARENTS && lz > 0u && lz + 1u < PAGE_SIDE_PARENTS) {
                        uint nl = readLvlPi(packedParent - 1u, readB);
                        if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        nl = readLvlPi(packedParent + 1u, readB);
                        if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        nl = readLvlPi(packedParent - PAGE_SIDE_PARENTS, readB);
                        if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        nl = readLvlPi(packedParent + PAGE_SIDE_PARENTS, readB);
                        if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                    } else {
                        uint w = params.width;
                        uint h = params.height;
                        uint px, pz;
                        packedParentXZ(packedParent, px, pz);
                        if (lx > 0u) {
                            uint nl = readLvlPi(packedParent - 1u, readB);
                            if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        } else if (px > 0u) {
                            uint nl = readLvlXZ(px - 1u, pz, readB);
                            if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        }
                        if (lx + 1u < PAGE_SIDE_PARENTS) {
                            uint nl = readLvlPi(packedParent + 1u, readB);
                            if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        } else if (px + 1u < w) {
                            uint nl = readLvlXZ(px + 1u, pz, readB);
                            if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        }
                        if (lz > 0u) {
                            uint nl = readLvlPi(packedParent - PAGE_SIDE_PARENTS, readB);
                            if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        } else if (pz > 0u) {
                            uint nl = readLvlXZ(px, pz - 1u, readB);
                            if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        }
                        if (lz + 1u < PAGE_SIDE_PARENTS) {
                            uint nl = readLvlPi(packedParent + PAGE_SIDE_PARENTS, readB);
                            if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        } else if (pz + 1u < h) {
                            uint nl = readLvlXZ(px, pz + 1u, readB);
                            if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                        }
                    }
                } else {
                    uint w = params.width;
                    uint h = params.height;
                    uint px = packedParent % w;
                    uint pz = packedParent / w;
                    if (px > 0u) {
                        uint nl = readLvlPi(packedParent - 1u, readB);
                        if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                    }
                    if (px + 1u < w) {
                        uint nl = readLvlPi(packedParent + 1u, readB);
                        if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                    }
                    if (pz > 0u) {
                        uint nl = readLvlPi(packedParent - w, readB);
                        if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                    }
                    if (pz + 1u < h) {
                        uint nl = readLvlPi(packedParent + w, readB);
                        if (nl != ADAPTIVE_DRY_LEVEL) myL = min(myL, nl + 1u);
                    }
                }
            }

            changed = (myL != origL);
            if (readB) {
                uint curA = parentClass[packedParent].stateA;
                uint nxtA = (curA & ~0xffu) | (myL & 0xffu);
                if (nxtA != curA) parentClass[packedParent].stateA = nxtA;
            } else {
                uint curB = parentClass[packedParent].stateB;
                uint nxtB = (curB & ~0xffu) | (myL & 0xffu);
                if (nxtB != curB) parentClass[packedParent].stateB = nxtB;
            }
        }
    }

    if (changed) atomicOr(s_balChanged, 1u);
    barrier();
    if (gl_LocalInvocationID.x == 0u && s_balChanged != 0u) {
        atomicOr(rctrl.balChanged, 1u);
    }
}
#endif

// ============================================================================
// EVAL STAGE 6: Supercell spatial block sync (8x8 uniform barriers)
// ============================================================================
#if EVAL_STAGE == 6
shared uint s_syncLvl[8][8];
shared uint s_blockChanged;

void main() {
    if (params.max_level < 3u) return;
    uint bIdx = flatGroupId1D();
    if (bIdx >= rctrl.superBlockCount) return;
    uint bTotal = totalBlocks8();
    uint packedBlock = reclassBlocks[2u * bTotal + bIdx];
    bool onA = (stageArg & 1u) != 0u;
    uint lx = gl_LocalInvocationID.x;
    uint lz = gl_LocalInvocationID.y;
    uint px = (packedBlock & 0xffffu) * 8u + lx;
    uint pz = (packedBlock >> 16u) * 8u + lz;
    uint w = params.width;
    uint h = params.height;

    if (gl_LocalInvocationIndex == 0u) s_blockChanged = 0u;

    uint packedParent = UNMAPPED_PARENT_IDX;
    bool inBasin = false;
    if (px < w && pz < h) {
        packedParent = packedParentIndexXZ(px, pz);
        if (packedParent != UNMAPPED_PARENT_IDX && (terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) != 0u) {
            inBasin = true;
        }
    }

    uint origL = inBasin
        ? classLevel(onA ? parentClass[packedParent].stateA : parentClass[packedParent].stateB)
        : ADAPTIVE_DRY_LEVEL;
    s_syncLvl[lz][lx] = origL;
    barrier();

    for (uint checkLvl = params.max_level; checkLvl >= 3u; checkLvl--) {
        uint sideParents = 1u << (checkLvl - 2u);
        if (((lx & (sideParents - 1u)) == 0u) && ((lz & (sideParents - 1u)) == 0u)) {
            uint minL = ADAPTIVE_DRY_LEVEL;
            bool hasL = false;
            for (uint dz = 0u; dz < sideParents; dz++) {
                for (uint dx = 0u; dx < sideParents; dx++) {
                    uint v = s_syncLvl[lz + dz][lx + dx];
                    if (v == checkLvl) hasL = true;
                    if (v < minL) minL = v;
                }
            }
            if (hasL && minL < checkLvl) {
                for (uint dz = 0u; dz < sideParents; dz++) {
                    for (uint dx = 0u; dx < sideParents; dx++) {
                        if (s_syncLvl[lz + dz][lx + dx] == checkLvl) {
                            s_syncLvl[lz + dz][lx + dx] = checkLvl - 1u;
                        }
                    }
                }
            }
        }
        barrier();
    }

    if (inBasin) {
        uint myL = s_syncLvl[lz][lx] & 0xffu;
        if (myL != origL) {
            atomicOr(s_blockChanged, 1u);
            if (onA) parentClass[packedParent].stateA = (parentClass[packedParent].stateA & ~0xffu) | myL;
            else     parentClass[packedParent].stateB = (parentClass[packedParent].stateB & ~0xffu) | myL;
        }
    }
    barrier();
    if (gl_LocalInvocationIndex == 0u && s_blockChanged != 0u) {
        atomicOr(rctrl.balChanged, 1u);
    }
}
#endif

// ============================================================================
// EVAL STAGE 7: Workgroup-reduced Dirty-Check + totalCellsNeeded
// ============================================================================
#if EVAL_STAGE == 7
shared uint s_act[128];
shared uint s_chg[128];
shared uint s_cells[128];

void main() {
    uint idx = flatGlobalId1D();
    uint lid = gl_LocalInvocationID.x;

    uint act = 0u;
    uint chg = 0u;
    uint cellsNeeded = 0u;

    if (idx < rctrl.parentCount) {
        uint packedParent = reclassParents[idx];
        if (packedParent < params.cell_count && (terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) != 0u) {
            uint oldEntry = dirCur[packedParent];
            bool oldActive = (oldEntry != 0u);
            uint oldL = oldActive ? dirLevel(oldEntry) : ADAPTIVE_DRY_LEVEL;
            uint newL = classLevel(parentClass[packedParent].stateA);

            if (newL != ADAPTIVE_DRY_LEVEL) {
                if (newL == 0u) cellsNeeded = 16u;
                else if (newL == 1u) cellsNeeded = 4u;
                else if (newL == 2u) cellsNeeded = 1u;
                else {
                    uint px, pz;
                    packedParentXZ(packedParent, px, pz);
                    uint sideParents = 1u << (newL - 2u);
                    if (((px & (sideParents - 1u)) == 0u) && ((pz & (sideParents - 1u)) == 0u)) cellsNeeded = 1u;
                }
            }

            if (oldActive || (newL != ADAPTIVE_DRY_LEVEL)) act = 1u;
            if (newL != oldL) chg = 1u;
        }
    }

    s_act[lid] = act;
    s_chg[lid] = chg;
    s_cells[lid] = cellsNeeded;
    barrier();

    for (uint stride = 64u; stride > 0u; stride >>= 1u) {
        if (lid < stride) {
            s_act[lid] += s_act[lid + stride];
            s_chg[lid] += s_chg[lid + stride];
            s_cells[lid] += s_cells[lid + stride];
        }
        barrier();
    }

    if (lid == 0u) {
        if (s_act[0] != 0u) atomicAdd(ctrl.activeParents, s_act[0]);
        if (s_chg[0] != 0u) atomicAdd(ctrl.changedParents, s_chg[0]);
        if (s_cells[0] != 0u) atomicAdd(ctrl.totalCellsNeeded, s_cells[0]);
    }
}
#endif
