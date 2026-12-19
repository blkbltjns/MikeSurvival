#version 450
// Stress-compacted Wong & Parker (2006) bedload transport and Exner continuity
// coupled to the six-level (W0..W5) adaptive surface-water solver.
// Phases (selected via #define BEDLOAD_PHASE):
//   0 : Donor pass over BedDonorList (8 parents x 16 subcells/wg, indirect @32)
//   1 : Gather + Exner + 4-level binary mean + pore-water expulsion + zBed sync (128 parents/wg, indirect @48)

#if BEDLOAD_PHASE == 0
layout(local_size_x = 16, local_size_y = 8, local_size_z = 1) in;
#else
layout(local_size_x = 128, local_size_y = 1, local_size_z = 1) in;
#endif

// @watershed_amr_common
// @watershed_terrain

layout(set = 0, binding = 1, std430) readonly buffer SurfaceFlowParamsBuf { SurfaceFlowParams params; };
#define PAGE_WIDTH params.width
#define PAGE_BINDING 2
// @watershed_pages
layout(set = 0, binding = 3, std430) readonly buffer ProfilesBuf          { uint profile[]; };
layout(set = 0, binding = 4, std430) buffer BedBuf                        { uint bedWords[]; };
layout(set = 0, binding = 5, std430) buffer OutletsBuf                    { Outlet outlets[]; };
layout(set = 0, binding = 6, std430) buffer CellsBuf                      { Cell cells[]; };
layout(set = 0, binding = 7, std430) readonly buffer DirBuf               { uint dir[]; };
layout(set = 0, binding = 8, std430) buffer ParentWorkBuf                 { ParentWork parentWork[]; };
layout(set = 0, binding = 9, std430) buffer ControlBuf                    { AdaptiveControl ctrl; };
layout(set = 0, binding = 10, std430) readonly buffer BedDonorBuf         { uint bedDonorList[]; };
layout(set = 0, binding = 11, std430) readonly buffer BedGatherBuf        { uint bedGatherList[]; };
layout(set = 0, binding = 12, std430) readonly buffer BedStampBuf         { uvec2 bedStamps[]; };
layout(set = 0, binding = 13, std430) buffer BedStripsBuf                 { float bedStrips[]; };

// @watershed_profiles

#if BEDLOAD_PHASE == 1
#define BED_INCLUDE_SLOPE_HELPERS
#endif
// @watershed_bed_common

// Strip side offsets inside each 16-float donor boundary strip record (bedStrips[donorSlot * 16 + side + j]).
const uint STRIP_WEST  = 0u;
const uint STRIP_EAST  = 4u;
const uint STRIP_NORTH = 8u;
const uint STRIP_SOUTH = 12u;

const float BED_SOLID_FRACTION = 0.65; // 1 - bed porosity (0.35)

uint allocBedSlot() {
    uint cur = bedWords[3u * storageCount];
    while (cur < bedCapacity) {
        uint prev = atomicCompSwap(bedWords[3u * storageCount], cur, cur + 1u);
        if (prev == cur) return cur + 1u;
        cur = prev;
    }
    atomicOr(ctrl.overflowFlags, OVERFLOW_BED_POOL);
    return bedCapacity + 1u;
}

// ============================================================================
// PHASE 0: Stress-compacted donor pass (8 parents x 16 subcells per workgroup)
// ============================================================================
#if BEDLOAD_PHASE == 0

#define AMR_PREFIX amr_
#define AMR_WIDTH params.width
#define AMR_HEIGHT params.height
#define AMR_DIR_BUF dir
#define AMR_CELLS_BUF cells
// @watershed_amr_access

float outletSedimentExport(float flowSpeedMps, float depthMeters, float diameterMeters, float grainN, float volumeScale) {
    if (flowSpeedMps <= 0.0 || depthMeters <= 0.0) return 0.0;
    float shearScale = grainN * grainN / (1.65 * diameterMeters * pow(depthMeters, 1.0 / 3.0));
    float excess = shearScale * flowSpeedMps * flowSpeedMps - SHIELDS_CRIT;
    if (excess <= 0.0) return 0.0;
    return volumeScale * excess * sqrt(excess);
}

shared vec4  s_transport[128];
shared float s_exportVolume[128];
shared uint  s_changedMask[8];
shared uint  s_destination[8];

void main() {
    uint row = gl_LocalInvocationID.y;
    uint subcellIdx = gl_LocalInvocationID.x;
    uint pos = flatGroupId1D() * 8u + row;
    uint lane = gl_LocalInvocationIndex;

    if (pos == 0u && subcellIdx == 0u && ctrl.bedDonorCount > params.bed_donor_capacity) {
        atomicOr(ctrl.overflowFlags, OVERFLOW_BED_DONOR);
    }

    uint logicalParent = 0u;
    uint packedParent = UNMAPPED_PARENT_IDX;
    uint bedSlot = 0u;
    int outletIdx = -1;
    vec4 faceOutM3 = vec4(0.0); // x=W, y=E, z=N, w=S outward sediment volumes (m^3 solid)
    float escapedM3 = 0.0;
    float coverMeters = 0.0;
    float subcellWidthM = 0.25 * params.dx_m;
    float solidAreaM2 = subcellWidthM * subcellWidthM * BED_SOLID_FRACTION;

    if (subcellIdx == 0u) s_changedMask[row] = 0u;

    uint donorLimit = min(ctrl.bedDonorCount, params.bed_donor_capacity);
    if (pos < donorLimit) {
        logicalParent = bedDonorList[pos];
        packedParent = packedParentIndex(logicalParent);
        if (packedParent != UNMAPPED_PARENT_IDX) {
            uint px = logicalParent % params.width;
            uint pz = logicalParent / params.width;
            uint entry = dir[packedParent];
            bedSlot = bedSlotAt(packedParent);

            if ((terrainFlags(packedParent) & TERRAIN_FLAG_OUTLET) != 0u) {
                for (int f = 0; f < outlets.length(); ++f) {
                    if (outlets[f].logicalCellIdx == logicalParent) {
                        outletIdx = f;
                        break;
                    }
                }
            }

            if (entry != 0u && dirLevel(entry) == 0u) {
                uint baseId = dirBase(entry);
                uint cellId = baseId + subcellIdx;

                int fx = int(px * 4u + (subcellIdx & 3u));
                int fz = int(pz * 4u + (subcellIdx >> 2u));

                float excess = cells[cellId].geom.w;
                coverMeters = referenceCover(packedParent, reliefOffsetForPackedParent(packedParent), subcellIdx);
                float dzPrev = bedChangeForSlot(bedSlot, subcellIdx);
                float availableM3 = max(0.0, coverMeters + dzPrev) * solidAreaM2;

                if ((excess > 0.0 || outletIdx >= 0) && availableM3 > 0.0) {
                    float diameterMeters = terrainGrain(packedParent);
                    float grainN = min(params.manning_n, pow(diameterMeters, 1.0 / 6.0) / 21.1);
                    float volumeScale = 3.97 * sqrt(1.65 * params.gravity_mps2 * diameterMeters * diameterMeters * diameterMeters)
                                      * params.dt_sec * subcellWidthM;

                    float qEast  = amr_getFlux(cellId, 0u);
                    float qSouth = amr_getFlux(cellId, 1u);

                    uint lvlW;
                    uint nbW = amr_cellAtNear(cellId, fx, fz, 0u, fx - 1, fz, lvlW);
                    float qWest = 0.0;
                    if (nbW != 0u) qWest = (lvlW == 0u) ? amr_getFlux(nbW, 0u) : amr_getFlux(cellId, 2u);

                    uint lvlN;
                    uint nbN = amr_cellAtNear(cellId, fx, fz, 0u, fx, fz - 1, lvlN);
                    float qNorth = 0.0;
                    if (nbN != 0u) qNorth = (lvlN == 0u) ? amr_getFlux(nbN, 1u) : amr_getFlux(cellId, 3u);

                    if (excess > 0.0) {
                        vec4 outgoing = max(vec4(-qWest, qEast, -qNorth, qSouth), vec4(0.0));
                        float norm = length(outgoing);
                        if (norm > 0.0) faceOutM3 = outgoing * (volumeScale * excess * sqrt(excess) / norm);
                    }

                    if (outletIdx >= 0) {
                        vec2 outletFlow = outlets[outletIdx].boundary[subcellIdx];
                        if (outletFlow.y > 0.0) {
                            float outletScale = (outlets[outletIdx].stepX != 0 || outlets[outletIdx].stepZ != 0)
                                ? volumeScale
                                : (volumeScale * 0.25);
                            escapedM3 = outletSedimentExport(outletFlow.x / outletFlow.y, outletFlow.y,
                                                             diameterMeters, grainN, outletScale);
                        }
                    }

                    float demandM3 = dot(faceOutM3, vec4(1.0)) + escapedM3;
                    if (demandM3 > availableM3) {
                        float ratio = availableM3 / demandM3;
                        faceOutM3 *= ratio;
                        escapedM3 *= ratio;
                    }
                }
            }
        }
    }

    s_transport[lane] = faceOutM3;
    s_exportVolume[lane] = escapedM3;
    barrier();

    // Exact ascending-donor internal Exner exchange across the 4x4 subcells
    precise float netM3 = 0.0;
    if (subcellIdx >= 4u)         netM3 += s_transport[lane - 4u].w;
    if ((subcellIdx & 3u) > 0u)   netM3 += s_transport[lane - 1u].y;
    netM3 -= dot(faceOutM3, vec4(1.0)) + escapedM3;
    if ((subcellIdx & 3u) < 3u)   netM3 += s_transport[lane + 1u].x;
    if (subcellIdx < 12u)         netM3 += s_transport[lane + 4u].z;

    if (pos < donorLimit && packedParent != UNMAPPED_PARENT_IDX) {
        if (netM3 != 0.0) atomicOr(s_changedMask[row], 1u);
    }
    barrier();

    if (subcellIdx == 0u && pos < donorLimit && packedParent != UNMAPPED_PARENT_IDX) {
        uint nextSlot = 0u;
        if (s_changedMask[row] != 0u) {
            nextSlot = bedSlot;
            if (bedSlot == 0u) {
                nextSlot = allocBedSlot();
                if (nextSlot <= bedCapacity) bedWords[2u * storageCount + packedParent] = nextSlot;
            }
        }
        s_destination[row] = nextSlot;
    }
    barrier();

    if (pos < donorLimit && packedParent != UNMAPPED_PARENT_IDX) {
        uint stripBase = pos * 16u;
        if (s_changedMask[row] != 0u && s_destination[row] != 0u && s_destination[row] <= bedCapacity) {
            if ((subcellIdx & 3u) == 0u) bedStrips[stripBase + STRIP_WEST  + (subcellIdx >> 2u)] = faceOutM3.x;
            if ((subcellIdx & 3u) == 3u) bedStrips[stripBase + STRIP_EAST  + (subcellIdx >> 2u)] = faceOutM3.y;
            if (subcellIdx < 4u)         bedStrips[stripBase + STRIP_NORTH + subcellIdx]         = faceOutM3.z;
            if (subcellIdx >= 12u)       bedStrips[stripBase + STRIP_SOUTH + (subcellIdx - 12u)] = faceOutM3.w;
            if (outletIdx >= 0 && subcellIdx == 0u) {
                for (uint j = 0u; j < 16u; j++) {
                    outlets[outletIdx].sedimentM3 += s_exportVolume[lane + j];
                }
            }
            float dz = bedChangeForSlot(bedSlot, subcellIdx) + netM3 / solidAreaM2;
            bedWords[bedPatchStart(s_destination[row]) + subcellIdx] = floatBitsToUint(max(-coverMeters, dz));
        } else {
            if ((subcellIdx & 3u) == 0u) bedStrips[stripBase + STRIP_WEST  + (subcellIdx >> 2u)] = 0.0;
            if ((subcellIdx & 3u) == 3u) bedStrips[stripBase + STRIP_EAST  + (subcellIdx >> 2u)] = 0.0;
            if (subcellIdx < 4u)         bedStrips[stripBase + STRIP_NORTH + subcellIdx]         = 0.0;
            if (subcellIdx >= 12u)       bedStrips[stripBase + STRIP_SOUTH + (subcellIdx - 12u)] = 0.0;
        }
    }
}
#endif

// ============================================================================
// PHASE 1: Gather + Exner + 4-level binary mean + pore-water expulsion + zBed
// ============================================================================
#if BEDLOAD_PHASE == 1

uint donorStripBase(uint nbrLogical, uint sideOffset) {
    uint nbrPacked = packedParentIndex(nbrLogical);
    if (nbrPacked == UNMAPPED_PARENT_IDX) return UNMAPPED_PARENT_IDX;
    if (bedStamps[nbrPacked].x != ctrl.bedEpoch) return UNMAPPED_PARENT_IDX;
    uint nbrEntry = dir[nbrPacked];
    if (nbrEntry == 0u || dirLevel(nbrEntry) != 0u) return UNMAPPED_PARENT_IDX;
    uint donorSlot = cells[dirBase(nbrEntry)].meta.w;
    if (donorSlot >= params.bed_donor_capacity) return UNMAPPED_PARENT_IDX;
    return donorSlot * 16u + sideOffset;
}

void addCellDepthKahan(uint cellId, float addDepthMeters, float subcellWidthM) {
    precise float prevH = cells[cellId].geom.y;
    precise float inc = addDepthMeters - cells[cellId].geom.z;
    precise float nextH = prevH + inc;
    precise float nextCarry = (nextH - prevH) - inc;
    cells[cellId].geom.y = nextH;
    cells[cellId].geom.z = (nextH > 0.0) ? nextCarry : 0.0;
    if (2.0 * params.gravity_mps2 * nextH * params.dt_sec * params.dt_sec >= subcellWidthM * subcellWidthM) {
        atomicMax(ctrl.newPeak, floatBitsToUint(nextH));
    }
}

void main() {
    uint pos = flatGlobalId1D();
    if (pos >= ctrl.bedGatherCount) return;

    uint logicalParent = bedGatherList[pos];
    uint packedParent = packedParentIndex(logicalParent);
    if (packedParent == UNMAPPED_PARENT_IDX || (terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) == 0u) return;

    uint px = logicalParent % params.width;
    uint pz = logicalParent / params.width;
    uint bedSlot = bedSlotAt(packedParent);

    float netM3[16];
    for (uint k = 0u; k < 16u; k++) netM3[k] = 0.0;

    uint baseW = (px > 0u)                 ? donorStripBase(logicalParent - 1u, STRIP_EAST)            : UNMAPPED_PARENT_IDX;
    uint baseE = (px + 1u < params.width)  ? donorStripBase(logicalParent + 1u, STRIP_WEST)            : UNMAPPED_PARENT_IDX;
    uint baseN = (pz > 0u)                 ? donorStripBase(logicalParent - params.width, STRIP_SOUTH) : UNMAPPED_PARENT_IDX;
    uint baseS = (pz + 1u < params.height) ? donorStripBase(logicalParent + params.width, STRIP_NORTH) : UNMAPPED_PARENT_IDX;

    for (uint j = 0u; j < 4u; j++) {
        if (baseW != UNMAPPED_PARENT_IDX) netM3[4u * j]      += bedStrips[baseW + j];
        if (baseE != UNMAPPED_PARENT_IDX) netM3[4u * j + 3u] += bedStrips[baseE + j];
        if (baseN != UNMAPPED_PARENT_IDX) netM3[j]           += bedStrips[baseN + j];
        if (baseS != UNMAPPED_PARENT_IDX) netM3[12u + j]     += bedStrips[baseS + j];
    }

    bool changed = false;
    for (uint k = 0u; k < 16u; k++) changed = changed || (netM3[k] != 0.0);
    if (!changed && bedSlot == 0u) return;

    float subcellWidthM = 0.25 * params.dx_m;
    float solidAreaM2 = subcellWidthM * subcellWidthM * BED_SOLID_FRACTION;
    float baseSoilMeters = terrainSoil(packedParent);
    uint reliefOff = reliefOffsetForPackedParent(packedParent);

    if (changed) {
        uint nextSlot = bedSlot;
        if (bedSlot == 0u) {
            nextSlot = allocBedSlot();
            if (nextSlot <= bedCapacity) bedWords[2u * storageCount + packedParent] = nextSlot;
        }
        if (nextSlot == 0u || nextSlot > bedCapacity) return;
        for (uint k = 0u; k < 16u; k++) {
            float dz = bedChangeForSlot(bedSlot, k) + netM3[k] / solidAreaM2;
            bedWords[bedPatchStart(nextSlot) + k] = floatBitsToUint(max(-referenceCover(packedParent, reliefOff, k), dz));
        }
        bedSlot = nextSlot;
    }

    // 4-level balanced binary tree mean (span = 8, 4, 2, 1): exact regolith floor on exhaustion
    precise float tree[16];
    uint patchBase = bedPatchStart(bedSlot);
    for (uint k = 0u; k < 16u; k++) tree[k] = uintBitsToFloat(bedWords[patchBase + k]);
    for (uint span = 8u; span > 0u; span >>= 1u) {
        for (uint k = 0u; k < span; k++) {
            tree[k] = 0.5 * (tree[k] + tree[k + span]);
        }
    }
    float meanDeltaMeters = tree[0];
    bedWords[packedParent] = floatBitsToUint(meanDeltaMeters);

    // Pore-water expulsion on erosion: only clamp soil & clear Kahan carry when a surface cell is credited.
    float regNowMeters = max(0.0, baseSoilMeters + meanDeltaMeters);
    float poreCapMeters = regNowMeters * params.theta_e;
    ParentWork pw = parentWork[packedParent];
    precise float soilTotal = pw.soilWaterAndInfil.x - pw.soilKahanCarry.x;
    float excessMeters = max(0.0, soilTotal - poreCapMeters);
    uint entry = dir[packedParent];

    if (excessMeters > 0.0 && entry != 0u) {
        uint lvl = dirLevel(entry);
        if (lvl <= 2u) {
            uint cBase = dirBase(entry);
            pw.soilWaterAndInfil.x = poreCapMeters;
            pw.soilKahanCarry.x = 0.0;
            parentWork[packedParent] = pw;
            if (lvl == 0u) {
                for (uint k = 0u; k < 16u; k++) addCellDepthKahan(cBase + k, excessMeters, subcellWidthM);
            } else if (lvl == 1u) {
                for (uint k = 0u; k < 4u; k++) addCellDepthKahan(cBase + k, excessMeters, subcellWidthM);
            } else {
                addCellDepthKahan(cBase, excessMeters, subcellWidthM);
            }
        }
    }

    // Immediately sync datum-relative bed elevations for active cell(s)
    if (entry != 0u) {
        uint lvl = dirLevel(entry);
        uint cBase = dirBase(entry);
        float elevRelDatum = terrainHeight(packedParent) - params.datum_asl_m;
        if (lvl == 0u) {
            vec2 slopes = parentGrades(logicalParent, reliefOff);
            for (uint k = 0u; k < 16u; k++) {
                precise float localOff = subcellLocalBedOffset(k, reliefOff, slopes);
                precise float baseElev = elevRelDatum + localOff;
                cells[cBase + k].geom.x = baseElev + uintBitsToFloat(bedWords[patchBase + k]);
            }
        } else {
            if (lvl == 1u) {
                vec2 slopes = parentGrades(logicalParent, 0u);
                for (uint k = 0u; k < 4u; k++) {
                    cells[cBase + k].geom.x = elevRelDatum
                        + dot(slopes, vec2(float(k & 1u) * 2.0 - 1.0, float(k >> 1u) * 2.0 - 1.0))
                        + meanDeltaMeters;
                }
            } else if (lvl == 2u) {
                cells[cBase].geom.x = elevRelDatum + meanDeltaMeters;
            }
            if (changed) {
                // Promote coarser receiver to W0 on next synchronized reclassify
                atomicOr(ctrl.dryCollarWetted, 1u);
            }
        }
    }
}
#endif
