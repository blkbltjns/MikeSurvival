#version 450
// Six-level (W0 = 0.5 m .. W5 = 16 m) adaptive grid rebuild & state-transfer stages.
// Stages (selected via #define REBUILD_STAGE):
//   0 : RebuildPrep   (1-thread histogram/counter reset)
//   1 : CountLevels   (count active cells per level W0..W5 and W0/W1 fine parents)
//   2 : BuildIndirect (1-thread indirect dispatch packing for surface flow and soil reduce)
//   3 : AllocateCells (allocate cellsNext[], pack dirNext[], scatter fineParents[], activateSupply)
//   4 : TransferState (volume-conserving depth/carry & symmetric momentum transfer / initMode active-set leveling)

#if REBUILD_STAGE == 0 || REBUILD_STAGE == 2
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
layout(set = 0, binding = 5, std430) buffer DynCurrBuf                    { DynCell dyn_curr[]; };
layout(set = 0, binding = 6, std430) readonly buffer RetiredDynBuf        { DynCell prior[]; };
layout(set = 0, binding = 7, std430) readonly buffer CellsCurBuf          { Cell cellsCur[]; };
layout(set = 0, binding = 8, std430) readonly buffer DirCurBuf            { uint dirCur[]; };
layout(set = 0, binding = 9, std430) buffer CellsNextBuf                  { Cell cellsNext[]; };
layout(set = 0, binding = 10, std430) buffer DirNextBuf                   { uint dirNext[]; };
layout(set = 0, binding = 11, std430) buffer ParentWorkBuf                { ParentWork parentWork[]; };
layout(set = 0, binding = 12, std430) readonly buffer ParentClassBuf      { ParentClass parentClass[]; };
layout(set = 0, binding = 13, std430) buffer ControlBuf                   { AdaptiveControl ctrl; };
layout(set = 0, binding = 14, std430) buffer FineParentsBuf               { uint fineParents[]; };
layout(set = 0, binding = 15, std430) readonly buffer ReclassParentsBuf   { uint reclassParents[]; };
layout(set = 0, binding = 17, std430) readonly buffer ReclassControlBuf   { ReclassControl rctrl; };

layout(push_constant) uniform ReclassPush {
    uint stageArg;    // unused in rebuild stages (keeps shared 12 B pipeline push layout)
    uint modeFlags;   // bit 0 = initMode, bit 1 = firstWindow
    uint currentTick; // host tick index within current exchange window
};

// @watershed_profiles

#if REBUILD_STAGE == 4
#define BED_INCLUDE_SLOPE_HELPERS
#define BED_INCLUDE_ACTIVE_SET
#endif
// @watershed_bed_common

// ============================================================================
// REBUILD STAGE 0: 1-thread RebuildPrep counter reset
// ============================================================================
#if REBUILD_STAGE == 0
void main() {
    ctrl.activeCells = 0u;
    ctrl.dryCollarWetted = 0u;
    ctrl.dryFrontierHits = 0u;
    ctrl.erodibleW0Parents = 0u;
    ctrl.bedSlotsUsed = bedWords[3u * storageCount];
    for (uint i = 0u; i < 6u; i++) ctrl.levelCounts[i] = 0u;
    ctrl.fineParentCount = 0u;
}
#endif

// ============================================================================
// REBUILD STAGE 1: Count active cells per level (W0..W5) & W0/W1 fine parents
// ============================================================================
#if REBUILD_STAGE == 1
void main() {
    uint idx = flatGlobalId1D();
    if (idx >= rctrl.parentCount) return;
    uint packedParent = reclassParents[idx];
    if (packedParent >= params.cell_count) return;
    if ((terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) == 0u) return;

    uint lvl = classLevel(parentClass[packedParent].stateA);
    if (lvl == ADAPTIVE_DRY_LEVEL) return;

    if (lvl >= 3u) {
        uint px, pz;
        packedParentXZ(packedParent, px, pz);
        uint sideParents = 1u << (lvl - 2u);
        if (((px & (sideParents - 1u)) != 0u) || ((pz & (sideParents - 1u)) != 0u)) return;
    }

    uint cellCount = (lvl == 0u) ? 16u : ((lvl == 1u) ? 4u : 1u);
    atomicAdd(ctrl.levelCounts[lvl], cellCount);
    if (lvl <= 1u) {
        atomicAdd(ctrl.fineParentCount, 1u);
        if (lvl == 0u && (terrainSoil(packedParent) > 0.0
                       || bedSlotAt(packedParent) != 0u
                       || (terrainFlags(packedParent) & TERRAIN_FLAG_OUTLET) != 0u)) {
            atomicAdd(ctrl.erodibleW0Parents, 1u);
        }
    }
}
#endif

// ============================================================================
// REBUILD STAGE 2: Build indirect dispatches from spatial level counts
// ============================================================================
#if REBUILD_STAGE == 2
void main() {
    uint count = 0u;
    for (uint i = 0u; i < 6u; i++) count += ctrl.levelCounts[i];
    ctrl.cellCursor = 0u;
    ctrl.fineParentCursor = 0u;
    ctrl.activeCells = min(count, params.cell_capacity);
    ctrl.surfaceFlowDisp = packIndirect2D(ctrl.activeCells, 128u);
    ctrl.soilDisp = packIndirect2D(ctrl.fineParentCount, 128u);
}
#endif

// ============================================================================
// REBUILD STAGE 3: Allocate cellsNext[], pack dirNext[], scatter fineParents[],
//                  and run activateSupplyIfPending on newly admitted parents.
// ============================================================================
#if REBUILD_STAGE == 3
void activateSupplyIfPending(uint packedParent) {
    if (dirCur[packedParent] == 0u && (classFlags(parentClass[packedParent].stateA) & PARENT_FLAG_WET) == 0u) {
        vec4 dynS0 = dyn_curr[packedParent].s0;
        parentWork[packedParent].soilWaterAndInfil = dynS0.yw;
        parentWork[packedParent].soilKahanCarry = vec2(0.0);
        parentWork[packedParent].supplyAndDepth = vec2(prior[packedParent].s0.w, 0.0);
    }
    float sup = parentWork[packedParent].supplyAndDepth.x;
    if (sup >= 0.0) return;
    uint totalTicks = max(1u, ctrl.ticks);
    uint elapsedTicks = ctrl.tickOffset + currentTick;
    uint remTicks = (elapsedTicks < totalTicks) ? (totalTicks - elapsedTicks) : 0u;
    float fullSupply = -sup;
    float pending = fullSupply * float(remTicks) / float(totalTicks);
    parentWork[packedParent].soilWaterAndInfil.x = max(0.0, parentWork[packedParent].soilWaterAndInfil.x - pending);
    parentWork[packedParent].soilWaterAndInfil.y = max(0.0, parentWork[packedParent].soilWaterAndInfil.y - pending);
    parentWork[packedParent].supplyAndDepth.x = fullSupply;
}

void main() {
    uint idx = flatGlobalId1D();
    if (idx >= rctrl.parentCount) return;
    uint packedParent = reclassParents[idx];
    if (packedParent >= params.cell_count) return;
    if ((terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) == 0u) return;

    uint stA = parentClass[packedParent].stateA;
    uint lvl = classLevel(stA);
    if (lvl == ADAPTIVE_DRY_LEVEL) {
        if ((modeFlags & 1u) == 0u && dirCur[packedParent] != 0u) {
            // Parent retired mid-window: flush final soil state & zero depth/flux back to BufDyn[curr].
            ParentWork pw = parentWork[packedParent];
            dyn_curr[packedParent].s0.y = pw.soilWaterAndInfil.x;
            dyn_curr[packedParent].s0.z = 0.0;
            dyn_curr[packedParent].s0.w = pw.soilWaterAndInfil.y;
            dyn_curr[packedParent].s1.x = 0.0;
            dyn_curr[packedParent].s1.y = 0.0;
            parentWork[packedParent].supplyAndDepth.y = 0.0;
        }
        return;
    }

    uint px, pz;
    packedParentXZ(packedParent, px, pz);
    uint logicalParent = pz * params.width + px;
    if (lvl >= 3u) {
        uint sideParents = 1u << (lvl - 2u);
        if (((px & (sideParents - 1u)) != 0u) || ((pz & (sideParents - 1u)) != 0u)) return;
    }

    uint cellCount = (lvl == 0u) ? 16u : ((lvl == 1u) ? 4u : 1u);
    uint baseId = atomicAdd(ctrl.cellCursor, cellCount) + 1u;
    if (baseId + cellCount - 1u > params.cell_capacity) return;

    if (lvl <= 1u) {
        uint fpSlot = atomicAdd(ctrl.fineParentCursor, 1u);
        if (fpSlot < params.cell_count) fineParents[fpSlot] = logicalParent;
    }

    uint entry = packDir(baseId, lvl);
    uint fx0 = px * 4u;
    uint fz0 = pz * 4u;
    uint pFlags = classFlags(stA);
    uint collarFlag = ((pFlags & PARENT_FLAG_WET) == 0u) ? CELL_META_DRYCOLLAR : 0u;

    if (lvl == 0u) {
        dirNext[packedParent] = entry;
        activateSupplyIfPending(packedParent);
        uint tFlags = terrainFlags(packedParent);
        uint cellFlags = collarFlag | (((tFlags & TERRAIN_FLAG_OUTLET) != 0u) ? CELL_META_OUTLET : 0u);
        uint metaZ = packCellMetaZ(0u, cellFlags, terrainRockCode(tFlags));
        for (uint k = 0u; k < 16u; k++) {
            cellsNext[baseId + k].meta = uvec4(packFineCoord(fx0 + (k & 3u), fz0 + (k >> 2u)), logicalParent, metaZ, 0u);
        }
    } else if (lvl == 1u) {
        dirNext[packedParent] = entry;
        activateSupplyIfPending(packedParent);
        uint metaZ = packCellMetaZ(1u, collarFlag, terrainRockCode(terrainFlags(packedParent)));
        for (uint k = 0u; k < 4u; k++) {
            cellsNext[baseId + k].meta = uvec4(packFineCoord(fx0 + ((k & 1u) << 1u), fz0 + (k & 2u)), logicalParent, metaZ, 0u);
        }
    } else if (lvl == 2u) {
        dirNext[packedParent] = entry;
        activateSupplyIfPending(packedParent);
        uint metaZ = packCellMetaZ(2u, collarFlag, terrainRockCode(terrainFlags(packedParent)));
        cellsNext[baseId].meta = uvec4(packFineCoord(fx0, fz0), logicalParent, metaZ, 0u);
    } else {
        uint sideParents = 1u << (lvl - 2u);
        for (uint dz = 0u; dz < sideParents; dz++) {
            for (uint dx = 0u; dx < sideParents; dx++) {
                uint pq = packedParentIndexXZ(px + dx, pz + dz);
                if (pq != UNMAPPED_PARENT_IDX) {
                    dirNext[pq] = entry;
                    activateSupplyIfPending(pq);
                }
            }
        }
        uint metaZ = packCellMetaZ(lvl, collarFlag, 0u);
        cellsNext[baseId].meta = uvec4(packFineCoord(fx0, fz0), logicalParent, metaZ, 0u);
    }
}
#endif

// ============================================================================
// REBUILD STAGE 4: Exact volume-conserving depth & symmetric momentum transfer
// ============================================================================
#if REBUILD_STAGE == 4

#define AMR_PREFIX cur_
#define AMR_WIDTH params.width
#define AMR_HEIGHT params.height
#define AMR_DIR_BUF dirCur
#define AMR_CELLS_BUF cellsCur
#define AMR_USE_NEAR_IN_FLUX
// @watershed_amr_access

#define AMR_PREFIX next_
#define AMR_WIDTH params.width
#define AMR_HEIGHT params.height
#define AMR_DIR_BUF dirNext
#define AMR_CELLS_BUF cellsNext
#define AMR_NO_FLUX_HELPERS
// @watershed_amr_access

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

float sampleOldFluxX(int edgeFx, int fz0, int span) {
    float sum = 0.0;
    int z = fz0;
    int zEnd = fz0 + span;
    while (z < zEnd) {
        uint lvlW, lvlE;
        uint idW = cur_cellAt(edgeFx - 1, z, lvlW);
        uint idE = cur_cellAt(edgeFx, z, lvlE);
        int step = 1;
        float q = 0.0;
        if (idW != 0u && idE != 0u) {
            int minSpan = int(1u << min(lvlW, lvlE));
            step = min(minSpan, zEnd - z);
            if (idW == idE) {
                uvec4 cm = cellsCur[idW].meta;
                int cx = int(unpackFx(cm.x));
                int cz = int(unpackFz(cm.x));
                int sc = int(1u << lvlW);
                q = 0.5 * (cur_cellWestFlux(idW, cx, cz, lvlW, sc) + cur_cellEastFlux(idW, cx, cz, lvlW, sc));
            } else if (lvlW <= lvlE) {
                q = cur_getFlux(idW, 0u);
            } else {
                q = cur_getFlux(idE, 2u);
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
        uint lvlN, lvlS;
        uint idN = cur_cellAt(x, edgeFz - 1, lvlN);
        uint idS = cur_cellAt(x, edgeFz, lvlS);
        int step = 1;
        float q = 0.0;
        if (idN != 0u && idS != 0u) {
            int minSpan = int(1u << min(lvlN, lvlS));
            step = min(minSpan, xEnd - x);
            if (idN == idS) {
                uvec4 cm = cellsCur[idN].meta;
                int cx = int(unpackFx(cm.x));
                int cz = int(unpackFz(cm.x));
                int sc = int(1u << lvlN);
                q = 0.5 * (cur_cellNorthFlux(idN, cx, cz, lvlN, sc) + cur_cellSouthFlux(idN, cx, cz, lvlN, sc));
            } else if (lvlN <= lvlS) {
                q = cur_getFlux(idN, 1u);
            } else {
                q = cur_getFlux(idS, 3u);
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
    uint cellId = gid + 1u;

    uvec4 meta = cellsNext[cellId].meta;
    int fx = int(unpackFx(meta.x));
    int fz = int(unpackFz(meta.x));
    uint lvl = cellLevel(meta.z);
    int span = int(1u << lvl);
    uint logicalParent = meta.y;
    uint px = uint(fx) >> 2u;
    uint pz = uint(fz) >> 2u;
    uint packedParent = packedParentIndexXZ(px, pz);
    if (packedParent == UNMAPPED_PARENT_IDX) return;

    bool initMode = (modeFlags & 1u) != 0u;
    bool firstWindow = (modeFlags & 2u) != 0u;

    // 1. Datum-relative bed elevation for this level (honoring ChannelHypsometry relief & bedDelta)
    float zBed = terrainHeight(packedParent) - params.datum_asl_m;
    uint reliefOff = 0u;
    vec2 slopes = vec2(0.0);
    if (lvl == 0u) {
        uint subcellIdx = ((uint(fz) & 3u) << 2u) | (uint(fx) & 3u);
        reliefOff = reliefOffsetForPackedParent(packedParent);
        slopes = parentGrades(logicalParent, reliefOff);
        precise float localOff = subcellLocalBedOffset(subcellIdx, reliefOff, slopes);
        precise float baseElev = zBed + localOff;
        zBed = baseElev + bedChangeAt(packedParent, subcellIdx);
    } else if (lvl == 1u) {
        uint quadIdx = (uint(fz) & 2u) | ((uint(fx) & 2u) >> 1u);
        slopes = parentGrades(logicalParent, 0u);
        zBed = zBed + dot(slopes, vec2(float(quadIdx & 1u) * 2.0 - 1.0, float(quadIdx >> 1u) * 2.0 - 1.0)) + bedMeanAt(packedParent);
    } else if (lvl == 2u) {
        zBed += bedMeanAt(packedParent);
    } else {
        uint sideParents = 1u << (lvl - 2u);
        precise float sumZ = 0.0, carryZ = 0.0;
        for (uint dz = 0u; dz < sideParents; dz++) {
            for (uint dx = 0u; dx < sideParents; dx++) {
                uint pq = packedParentIndexXZ(px + dx, pz + dz);
                float zq = (terrainHeight(pq) - params.datum_asl_m) + bedMeanAt(pq);
                precise float inc = zq - carryZ;
                precise float upd = sumZ + inc;
                carryZ = (upd - sumZ) - inc;
                sumZ = upd;
            }
        }
        zBed = sumZ / float(sideParents * sideParents);
    }

    // 2. Exact volume-conserving depth & carry transfer (with initMode reconciliation / active-set leveling)
    uint oldEntry = dirCur[packedParent];
    uint oldLvl = (oldEntry != 0u) ? dirLevel(oldEntry) : 0u;
    uint oldId = resolveDirCellId(oldEntry, uint(fx), uint(fz));
    float hNew = 0.0;
    float carryNew = 0.0;

    if (initMode) {
        if (lvl == 0u) {
            float targetH = dyn_curr[packedParent].s0.z;
            if (oldEntry == 0u) {
                if (targetH > 0.0) {
                    uint subcellIdx = ((uint(fz) & 3u) << 2u) | (uint(fx) & 3u);
                    if (reliefOff != 0u || bedSlotAt(packedParent) != 0u || slopes.x != 0.0 || slopes.y != 0.0) {
                        float floorZ;
                        float zRel[16];
                        float level = solveActiveSetLevel(packedParent, reliefOff, slopes, targetH, floorZ, zRel);
                        precise float hSub = max(0.0, level - zRel[subcellIdx]);
                        hNew = hSub;
                    } else {
                        hNew = targetH;
                    }
                }
            } else {
                float oldMean = parentOldMeanH(oldEntry);
                float hSub = (oldId != 0u) ? cellsCur[oldId].geom.y : 0.0;
                float cSub = (oldId != 0u) ? cellsCur[oldId].geom.z : 0.0;
                if (targetH <= 0.0) {
                    hNew = 0.0;
                } else if (oldMean != targetH) {
                    hNew = (oldMean > targetH)
                        ? (oldMean > 0.0 ? hSub * (targetH / oldMean) : 0.0)
                        : (hSub + (targetH - oldMean));
                } else {
                    hNew = hSub;
                    carryNew = (firstWindow || hNew <= 0.0) ? 0.0 : cSub;
                }
            }
        } else if (lvl == 1u) {
            float targetH = dyn_curr[packedParent].s0.z;
            if (oldEntry == 0u) {
                hNew = targetH;
            } else {
                float oldMean = parentOldMeanH(oldEntry);
                float hSub = 0.0;
                float cSub = 0.0;
                if (oldId != 0u && oldLvl >= 1u) {
                    hSub = cellsCur[oldId].geom.y;
                    cSub = cellsCur[oldId].geom.z;
                } else {
                    // Direct W0 -> W1 coarsening within the same parent (zero page lookups).
                    uint oldBase = dirBase(oldEntry);
                    uint o00 = oldBase + ((uint(fz) & 2u) << 2u) + (uint(fx) & 2u);
                    hSub = 0.25 * ((cellsCur[o00].geom.y + cellsCur[o00 + 1u].geom.y)
                                 + (cellsCur[o00 + 4u].geom.y + cellsCur[o00 + 5u].geom.y));
                    cSub = 0.25 * ((cellsCur[o00].geom.z + cellsCur[o00 + 1u].geom.z)
                                 + (cellsCur[o00 + 4u].geom.z + cellsCur[o00 + 5u].geom.z));
                }
                if (targetH <= 0.0) {
                    hNew = 0.0;
                } else if (oldMean != targetH) {
                    hNew = (oldMean > targetH)
                        ? (oldMean > 0.0 ? hSub * (targetH / oldMean) : 0.0)
                        : (hSub + (targetH - oldMean));
                } else {
                    hNew = hSub;
                    carryNew = (firstWindow || hNew <= 0.0) ? 0.0 : cSub;
                }
            }
        } else if (lvl == 2u) {
            hNew = dyn_curr[packedParent].s0.z;
            if (!firstWindow && oldEntry != 0u && oldLvl == 2u && hNew > 0.0) {
                uint oldBase = dirBase(oldEntry);
                carryNew = (cellsCur[oldBase].geom.y == hNew) ? cellsCur[oldBase].geom.z : 0.0;
            }
        } else {
            uint sideParents = 1u << (lvl - 2u);
            precise float sumH = 0.0, carryH = 0.0;
            for (uint dz = 0u; dz < sideParents; dz++) {
                for (uint dx = 0u; dx < sideParents; dx++) {
                    uint pq = packedParentIndexXZ(px + dx, pz + dz);
                    precise float inc = dyn_curr[pq].s0.z - carryH;
                    precise float upd = sumH + inc;
                    carryH = (upd - sumH) - inc;
                    sumH = upd;
                }
            }
            hNew = sumH / float(sideParents * sideParents);
            if (!firstWindow && oldId != 0u && oldLvl == lvl && hNew > 0.0 && cellsCur[oldId].geom.y == hNew) {
                carryNew = cellsCur[oldId].geom.z;
            }
        }
    } else {
        // Live mid-window reclassify: exact conserved transfer from (cellsCur, dirCur)
        if (oldId != 0u && oldLvl >= lvl) {
            hNew = cellsCur[oldId].geom.y;
            carryNew = cellsCur[oldId].geom.z;
        } else if (lvl == 1u) {
            if (oldEntry != 0u) {
                uint oldBase = dirBase(oldEntry);
                uint o00 = oldBase + ((uint(fz) & 2u) << 2u) + (uint(fx) & 2u);
                hNew = 0.25 * ((cellsCur[o00].geom.y + cellsCur[o00 + 1u].geom.y)
                             + (cellsCur[o00 + 4u].geom.y + cellsCur[o00 + 5u].geom.y));
                carryNew = 0.25 * ((cellsCur[o00].geom.z + cellsCur[o00 + 1u].geom.z)
                                 + (cellsCur[o00 + 4u].geom.z + cellsCur[o00 + 5u].geom.z));
            }
        } else if (lvl >= 2u) {
            uint sideParents = 1u << (lvl - 2u);
            precise float sumH = 0.0, carryH = 0.0;
            precise float sumC = 0.0;
            float invArea = 1.0 / float(sideParents * sideParents * 16u);
            for (uint dz = 0u; dz < sideParents; dz++) {
                for (uint dx = 0u; dx < sideParents; dx++) {
                    uint pq = packedParentIndexXZ(px + dx, pz + dz);
                    if (pq == UNMAPPED_PARENT_IDX) continue;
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
                    precise float inc = pH - carryH;
                    precise float upd = sumH + inc;
                    carryH = (upd - sumH) - inc;
                    sumH = upd;
                    sumC += pC;
                }
            }
            hNew = sumH * invArea;
            carryNew = sumC * invArea;
        }
    }

    // 3. Exact face discharge transfer (symmetric across E/W and S/N; zeros stale momentum after freeze/drain).
    bool selfParentWetInit = (lvl <= 2u) ? (dyn_curr[packedParent].s0.z > 0.0) : (hNew > 0.0);
    float qxE = 0.0, qzS = 0.0, qW = 0.0, qN = 0.0;

    uint lvlE;
    uint nbE = next_cellAtNear(cellId, fx, fz, lvl, fx + span, fz, lvlE);
    if (nbE != 0u && lvlE >= lvl) {
        uint pE = packedParentIndexXZ(uint(fx + span) >> 2u, uint(fz) >> 2u);
        bool faceDryInit = initMode && !selfParentWetInit && (pE == UNMAPPED_PARENT_IDX || dyn_curr[pE].s0.z <= 0.0);
        if (!faceDryInit) {
            if (initMode && oldEntry == 0u) {
                qxE = dyn_curr[packedParent].s1.x;
            } else if (oldEntry != 0u && ((lvl == 0u && oldLvl == 0u && (fx & 3) < 3) || (lvl == 1u && oldLvl == 1u && (fx & 2) == 0))) {
                qxE = cur_getFlux(oldId, 0u);
            } else {
                qxE = sampleOldFluxX(fx + span, fz, span);
            }
        }
    }

    uint lvlS;
    uint nbS = next_cellAtNear(cellId, fx, fz, lvl, fx, fz + span, lvlS);
    if (nbS != 0u && lvlS >= lvl) {
        uint pS = packedParentIndexXZ(uint(fx) >> 2u, uint(fz + span) >> 2u);
        bool faceDryInit = initMode && !selfParentWetInit && (pS == UNMAPPED_PARENT_IDX || dyn_curr[pS].s0.z <= 0.0);
        if (!faceDryInit) {
            if (initMode && oldEntry == 0u) {
                qzS = dyn_curr[packedParent].s1.y;
            } else if (oldEntry != 0u && ((lvl == 0u && oldLvl == 0u && (fz & 3) < 3) || (lvl == 1u && oldLvl == 1u && (fz & 2) == 0))) {
                qzS = cur_getFlux(oldId, 1u);
            } else {
                qzS = sampleOldFluxZ(fx, fz + span, span);
            }
        }
    }

    uint lvlW;
    uint nbW = next_cellAtNear(cellId, fx, fz, lvl, fx - 1, fz, lvlW);
    if (nbW != 0u && lvlW == lvl + 1u) {
        uint pW = packedParentIndexXZ(uint(fx - 1) >> 2u, uint(fz) >> 2u);
        bool faceDryInit = initMode && !selfParentWetInit && (pW == UNMAPPED_PARENT_IDX || dyn_curr[pW].s0.z <= 0.0);
        if (!faceDryInit) {
            if (initMode && oldEntry == 0u) {
                qW = (pW != UNMAPPED_PARENT_IDX) ? dyn_curr[pW].s1.x : 0.0;
            } else {
                qW = sampleOldFluxX(fx, fz, span);
            }
        }
    }

    uint lvlN;
    uint nbN = next_cellAtNear(cellId, fx, fz, lvl, fx, fz - 1, lvlN);
    if (nbN != 0u && lvlN == lvl + 1u) {
        uint pN = packedParentIndexXZ(uint(fx) >> 2u, uint(fz - 1) >> 2u);
        bool faceDryInit = initMode && !selfParentWetInit && (pN == UNMAPPED_PARENT_IDX || dyn_curr[pN].s0.z <= 0.0);
        if (!faceDryInit) {
            if (initMode && oldEntry == 0u) {
                qN = (pN != UNMAPPED_PARENT_IDX) ? dyn_curr[pN].s1.y : 0.0;
            } else {
                qN = sampleOldFluxZ(fx, fz, span);
            }
        }
    }

    cellsNext[cellId].geom = vec4(zBed, hNew, carryNew, 0.0);
    cellsNext[cellId].flux = uvec4(
        floatBitsToUint(qxE),
        floatBitsToUint(qzS),
        floatBitsToUint(qW),
        floatBitsToUint(qN));
    cellsNext[cellId].pred = vec4(qxE, qzS, qW, qN);
}
#endif
