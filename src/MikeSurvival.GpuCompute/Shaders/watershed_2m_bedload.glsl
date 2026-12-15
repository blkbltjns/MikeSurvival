#version 450
// Stress-compacted Wong & Parker (2006) bedload transport and Exner continuity
// coupled to the six-level Compact AMR + Synchronized LTS surface-water solver.
// Phases (selected via #define ROUTING_PHASE):
//   0 : Donor pass over BedDonorList (8 parents x 16 subcells/wg, indirect @160)
//   1 : Gather + Exner + 4-level binary mean + pore-water expulsion + zBed sync (128 parents/wg, indirect @176)

#if ROUTING_PHASE == 0
layout(local_size_x = 16, local_size_y = 8, local_size_z = 1) in;
#else
layout(local_size_x = 128, local_size_y = 1, local_size_z = 1) in;
#endif

// @watershed_amr_common
// @watershed_terrain

struct Outlet {
    uint idx;
    float volume;
    float momentum;
    float sediment_m3;
    vec2 boundary[16];
};

layout(set = 0, binding = 1, std430) readonly buffer SweParamsBuf     { SweAmrParams params; };
#define PAGE_WIDTH params.width
#define PAGE_BINDING 2
// @watershed_pages
layout(set = 0, binding = 3, std430) readonly buffer Profiles         { uint profile[]; };
layout(set = 0, binding = 4, std430) buffer Bed                       { uint bedWords[]; };
layout(set = 0, binding = 5, std430) buffer MouthOutflowBuf           { Outlet mouth[]; };
layout(set = 0, binding = 6, std430) buffer CellsBuf                  { Cell cells[]; };
layout(set = 0, binding = 7, std430) readonly buffer DirBuf           { uint dir[]; };
layout(set = 0, binding = 8, std430) buffer ParentWorkBuf             { ParentWork parentWork[]; };
layout(set = 0, binding = 9, std430) buffer ControlBuf                { AmrControl ctrl; };
layout(set = 0, binding = 10, std430) readonly buffer BedDonorBuf     { uint bedDonorList[]; };
layout(set = 0, binding = 11, std430) readonly buffer BedGatherBuf    { uint bedGatherList[]; };
layout(set = 0, binding = 12, std430) readonly buffer BedStampBuf     { uvec2 bedStamps[]; };
layout(set = 0, binding = 13, std430) buffer BedStripsBuf             { float bedStrips[]; };

layout(push_constant) uniform BedPush {
    uint maxK;
    uint tickIndex;
    uint syncFlags;
    uint effectiveMaxClk;
};

const uint WALL_IDX = 0xffffffffu;

bool validParent(uint i) {
    uint pi = P(i);
    return pi != WALL_IDX && (terrainFlags(pi) & 0x01000000u) != 0u;
}

uint patchStart(uint slot) {
    return 3u * storageCount + 1u + 16u * (slot - 1u);
}

float previousBed(uint slot, uint k) {
    return slot == 0u ? 0.0 : uintBitsToFloat(bedWords[patchStart(slot) + k]);
}

uint relief(uint i) {
    if (profile[0] == 0u) return 0u;
    uint id = P(i);
    if (id == WALL_IDX) return 0u;
    uint group = 1u + 2u * (id >> 5u);
    uint mask = profile[group], bit = 1u << (id & 31u);
    if ((mask & bit) == 0u) return 0u;
    uint rank = profile[group + 1u] + uint(bitCount(mask & (bit - 1u)));
    return profile[0] + 16u * rank;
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

// ============================================================================
// PHASE 0: Stress-compacted donor pass (8 parents x 16 subcells per workgroup)
// ============================================================================
#if ROUTING_PHASE == 0
uint cellAt(int fx, int fz, out uint lvl) {
    int maxFx = int(params.width * 4u);
    int maxFz = int(params.height * 4u);
    if (fx < 0 || fz < 0 || fx >= maxFx || fz >= maxFz) {
        lvl = 0u;
        return 0u;
    }
    uint logicalP = (uint(fz) >> 2u) * params.width + (uint(fx) >> 2u);
    uint pi = P(logicalP);
    if (pi == WALL_IDX) {
        lvl = 0u;
        return 0u;
    }
    uint entry = dir[pi];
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

float getFlux(uint id, uint comp) {
    return uintBitsToFloat(cells[id].flux[comp]);
}

float shearScale(float d, float diameter, float grainN) {
    return grainN * grainN / (1.65 * diameter * pow(d, 1.0 / 3.0));
}

float transfer(float normal, float transverse, float sScale, float volumeScale) {
    if (normal <= 0.0) return 0.0;
    float q2 = normal * normal + transverse * transverse;
    float excess = sScale * q2 - AMR_SHIELDS_CRIT;
    if (excess <= 0.0 || q2 == 0.0) return 0.0;
    return volumeScale * excess * sqrt(excess) * (normal / sqrt(q2));
}

shared vec4 transport[128];
shared float exportVolume[128];
shared uint changedMask[8];
shared uint destination[8];

void main() {
    uint row = gl_LocalInvocationID.y;
    uint k = gl_LocalInvocationID.x;
    uint pos = flatGroupId1D() * 8u + row;
    uint lane = gl_LocalInvocationIndex;

    uint p = 0u;
    uint pi = WALL_IDX;
    uint slot = 0u;
    int outlet = -1;
    vec4 face = vec4(0.0); // x=W, y=E, z=N, w=S outward sediment volumes (m^3 solid)
    float escaped = 0.0;
    float dl = 0.25 * params.dx;
    float solidArea = dl * dl * 0.65;

    if (k == 0u) changedMask[row] = 0u;

    uint donorLimit = min(ctrl.bedDonorCount, params.bedDonorCapacity);
    if (pos < donorLimit) {
        p = bedDonorList[pos];
        pi = P(p);
        if (pi != WALL_IDX) {
            uint px = p % params.width;
            uint pz = p / params.width;
            uint entry = dir[pi];
            slot = bedWords[2u * storageCount + pi];

            if ((terrainFlags(pi) & 0x02000000u) != 0u) {
                for (int f = 0; f < mouth.length(); ++f) {
                    if (mouth[f].idx == p) {
                        outlet = f;
                        break;
                    }
                }
            }

            if (entry != 0u && dirLevel(entry) == 0u) {
                uint baseId = dirBase(entry);
                uint id = baseId + k;
                uint clk = (effectiveMaxClk == 0u) ? 0u : dirClock(entry);
                float dtCell = dtForClock(params.dt_sec, clk);

                int fx = int(px * 4u + (k & 3u));
                int fz = int(pz * 4u + (k >> 2u));

                float excess = cells[id].geom.w;
                float soil0 = terrainSoil(pi);
                float dzPrev = previousBed(slot, k);
                float available = max(0.0, soil0 + dzPrev) * solidArea;

                if ((excess > 0.0 || outlet >= 0) && available > 0.0) {
                    float diameter = terrainGrain(pi);
                    float grainN = min(params.manning_n, pow(diameter, 1.0 / 6.0) / 21.1);
                    float scale = 3.97 * sqrt(1.65 * params.gravity * diameter * diameter * diameter) * dtCell * dl;

                    float qe = getFlux(id, 0u);
                    float qs = getFlux(id, 1u);

                    uint lvlW;
                    uint nbW = cellAt(fx - 1, fz, lvlW);
                    float qw = 0.0;
                    if (nbW != 0u) qw = (lvlW == 0u) ? getFlux(nbW, 0u) : getFlux(id, 2u);

                    uint lvlN;
                    uint nbN = cellAt(fx, fz - 1, lvlN);
                    float qn = 0.0;
                    if (nbN != 0u) qn = (lvlN == 0u) ? getFlux(nbN, 1u) : getFlux(id, 3u);

                    if (excess > 0.0) {
                        vec4 outgoing = max(vec4(-qw, qe, -qn, qs), vec4(0.0));
                        float norm = length(outgoing);
                        if (norm > 0.0) face = outgoing * (scale * excess * sqrt(excess) / norm);
                    }

                    if (outlet >= 0) {
                        vec2 flow = mouth[outlet].boundary[k];
                        if (flow.y > 0.0) {
                            escaped = transfer(flow.x / flow.y, 0.0, shearScale(flow.y, diameter, grainN),
                                (params.outletStepX != 0 || params.outletStepZ != 0) ? scale : scale * 0.25);
                        }
                    }

                    float demand = dot(face, vec4(1.0)) + escaped;
                    if (demand > available) {
                        float ratio = available / demand;
                        face *= ratio;
                        escaped *= ratio;
                    }
                }
            }
        }
    }

    transport[lane] = face;
    exportVolume[lane] = escaped;
    barrier();

    // Exact ascending-donor internal Exner exchange across the 4x4 subcells
    precise float net = 0.0;
    if (k >= 4u) net += transport[lane - 4u].w;
    if ((k & 3u) > 0u) net += transport[lane - 1u].y;
    net -= dot(face, vec4(1.0)) + escaped;
    if ((k & 3u) < 3u) net += transport[lane + 1u].x;
    if (k < 12u) net += transport[lane + 4u].z;

    if (pos < donorLimit && pi != WALL_IDX) {
        if (net != 0.0) atomicOr(changedMask[row], 1u);
        uint sBase = pos * 16u;
        if ((k & 3u) == 0u) bedStrips[sBase + (k >> 2u)] = face.x;
        if ((k & 3u) == 3u) bedStrips[sBase + 4u + (k >> 2u)] = face.y;
        if (k < 4u)         bedStrips[sBase + 8u + k] = face.z;
        if (k >= 12u)       bedStrips[sBase + k] = face.w;
        if (outlet >= 0 && k == 0u) {
            for (uint j = 0u; j < 16u; j++) {
                mouth[outlet].sediment_m3 += exportVolume[lane + j];
            }
        }
    }
    barrier();

    if (k == 0u && pos < donorLimit && pi != WALL_IDX && changedMask[row] != 0u) {
        uint next = slot;
        if (slot == 0u) {
            next = atomicAdd(bedWords[3u * storageCount], 1u) + 1u;
            if (next <= bedCapacity) bedWords[2u * storageCount + pi] = next;
        }
        destination[row] = next;
    }
    barrier();

    if (pos < donorLimit && pi != WALL_IDX && changedMask[row] != 0u && destination[row] <= bedCapacity) {
        float dz = previousBed(slot, k) + net / solidArea;
        bedWords[patchStart(destination[row]) + k] = floatBitsToUint(max(-terrainSoil(pi), dz));
    }
}
#endif

// ============================================================================
// PHASE 1: Gather + Exner + 4-level binary mean + pore-water expulsion + zBed
// ============================================================================
#if ROUTING_PHASE == 1
uint donorStripBase(uint nbLogical, uint sideOffset) {
    uint pNb = P(nbLogical);
    if (pNb == WALL_IDX) return WALL_IDX;
    if (bedStamps[pNb].x != ctrl.bedEpoch) return WALL_IDX;
    uint eNb = dir[pNb];
    if (eNb == 0u || dirLevel(eNb) != 0u) return WALL_IDX;
    uint dSlot = cells[dirBase(eNb)].meta.w;
    if (dSlot >= params.bedDonorCapacity) return WALL_IDX;
    return dSlot * 16u + sideOffset;
}

void main() {
    uint pos = flatGlobalId1D();
    if (pos >= ctrl.bedGatherCount) return;

    uint p = bedGatherList[pos];
    uint pi = P(p);
    if (pi == WALL_IDX || (terrainFlags(pi) & 0x01000000u) == 0u) return;

    uint px = p % params.width;
    uint pz = p / params.width;
    uint slot = bedWords[2u * storageCount + pi];

    float net[16];
    for (uint k = 0u; k < 16u; k++) net[k] = 0.0;

    uint baseW = (px > 0u) ? donorStripBase(p - 1u, 4u) : WALL_IDX;
    uint baseE = (px + 1u < params.width) ? donorStripBase(p + 1u, 0u) : WALL_IDX;
    uint baseN = (pz > 0u) ? donorStripBase(p - params.width, 12u) : WALL_IDX;
    uint baseS = (pz + 1u < params.height) ? donorStripBase(p + params.width, 8u) : WALL_IDX;

    for (uint j = 0u; j < 4u; j++) {
        if (baseW != WALL_IDX) net[4u * j]      += bedStrips[baseW + j];
        if (baseE != WALL_IDX) net[4u * j + 3u] += bedStrips[baseE + j];
        if (baseN != WALL_IDX) net[j]           += bedStrips[baseN + j];
        if (baseS != WALL_IDX) net[12u + j]     += bedStrips[baseS + j];
    }

    bool changed = false;
    for (uint k = 0u; k < 16u; k++) changed = changed || (net[k] != 0.0);
    if (!changed && slot == 0u) return;

    float dl = 0.25 * params.dx;
    float solidArea = dl * dl * 0.65;
    float soil0 = terrainSoil(pi);

    if (changed) {
        uint next = slot;
        if (slot == 0u) {
            next = atomicAdd(bedWords[3u * storageCount], 1u) + 1u;
            if (next <= bedCapacity) bedWords[2u * storageCount + pi] = next;
        }
        if (next > bedCapacity) return;
        for (uint k = 0u; k < 16u; k++) {
            float dz = previousBed(slot, k) + net[k] / solidArea;
            bedWords[patchStart(next) + k] = floatBitsToUint(max(-soil0, dz));
        }
        slot = next;
    }

    // 4-level balanced binary tree mean (span = 8, 4, 2, 1): exact regolith floor on exhaustion
    precise float tree[16];
    uint dBase = patchStart(slot);
    for (uint k = 0u; k < 16u; k++) tree[k] = uintBitsToFloat(bedWords[dBase + k]);
    for (uint span = 8u; span > 0u; span >>= 1u) {
        for (uint k = 0u; k < span; k++) {
            tree[k] = 0.5 * (tree[k] + tree[k + span]);
        }
    }
    float mean = tree[0];
    bedWords[pi] = floatBitsToUint(mean);

    // Pore-water expulsion on erosion
    float regNow = max(0.0, soil0 + mean);
    float poreCap = regNow * params.theta_e;
    float excess = max(0.0, parentWork[pi].soil.x - poreCap);
    uint entry = dir[pi];

    if (excess > 0.0) {
        parentWork[pi].soil.x -= excess;
        if (entry != 0u) {
            uint L = dirLevel(entry);
            uint cBase = dirBase(entry);
            if (L == 0u) {
                for (uint k = 0u; k < 16u; k++) {
                    float hNew = cells[cBase + k].geom.y + excess;
                    cells[cBase + k].geom.y = hNew;
                    if (2.0 * params.gravity * hNew * params.dt_sec * params.dt_sec >= dl * dl) {
                        atomicMax(ctrl.newPeak, floatBitsToUint(hNew));
                    }
                }
            } else if (L == 1u) {
                for (uint k = 0u; k < 4u; k++) {
                    float hNew = cells[cBase + k].geom.y + excess;
                    cells[cBase + k].geom.y = hNew;
                    if (2.0 * params.gravity * hNew * params.dt_sec * params.dt_sec >= dl * dl) {
                        atomicMax(ctrl.newPeak, floatBitsToUint(hNew));
                    }
                }
            } else if (L == 2u) {
                float hNew = cells[cBase].geom.y + excess;
                cells[cBase].geom.y = hNew;
                if (2.0 * params.gravity * hNew * params.dt_sec * params.dt_sec >= dl * dl) {
                    atomicMax(ctrl.newPeak, floatBitsToUint(hNew));
                }
            }
        }
    }

    // Immediately sync datum-relative bed elevations for active cell(s)
    if (entry != 0u) {
        uint L = dirLevel(entry);
        uint cBase = dirBase(entry);
        float elev0 = terrainHeight(pi) - params.datumMeters;
        if (L == 0u) {
            uint base = relief(p);
            vec2 slopes = grades(p, base);
            for (uint k = 0u; k < 16u; k++) {
                precise float lb = localBed(k, base, slopes);
                precise float z0 = elev0 + lb;
                cells[cBase + k].geom.x = z0 + uintBitsToFloat(bedWords[dBase + k]);
            }
        } else {
            if (L == 1u) {
                vec2 slopes = grades(p, 0u);
                for (uint k = 0u; k < 4u; k++) {
                    cells[cBase + k].geom.x = elev0 + dot(slopes, vec2(float(k & 1u) * 2.0 - 1.0, float(k >> 1u) * 2.0 - 1.0)) + mean;
                }
            } else if (L == 2u) {
                cells[cBase].geom.x = elev0 + mean;
            }
            if (changed) {
                // Promote coarser receiver to L0 on next synchronized reclassify
                atomicOr(ctrl.dryCollarWetted, 1u);
            }
        }
    }
}
#endif
