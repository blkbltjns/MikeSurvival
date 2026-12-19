#version 450

// Explicit 2D Lateral Groundwater Darcy Seepage + Stability Clock Pass.
// Compiled into two independent pipelines via GW_PHASE:
//   - GW_PHASE 0: single-thread clock init/advance (0 B shared memory, 4 B push constant)
//   - GW_PHASE 1: 4-stage overlapped 24x24 tile Darcy step (16x16 workgroup, 0 B push constants)
// Shares the 11-binding DescriptorSetVertical layout with watershed_2m_vertical.glsl and
// watershed_2m_gw_seasonal.glsl.

#if GW_PHASE == 0
layout(local_size_x = 1, local_size_y = 1, local_size_z = 1) in;
#else
layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;
#endif

// @watershed_terrain
// @watershed_vert_common

layout(set = 0, binding = 1, std430) readonly buffer DynInBuf {
    DynCell dyn_in[];
};

layout(set = 0, binding = 2, std430) buffer DynOutBuf {
    DynCell dyn_out[];
};

layout(set = 0, binding = 6, std430) readonly buffer InBasinTilesBuf {
    uint in_basin_tiles[];
};

layout(set = 0, binding = 7, std430) readonly buffer BedBuf {
    float delta[];
};

#define PAGE_WIDTH width
#define PAGE_BINDING 8
// @watershed_pages

const int COUNT_STEPS = 4;

#if GW_PHASE == 0

layout(push_constant) uniform GroundClockPush {
    uint clockStage; // 0 = initialize clock, 1 = advance clock after trial
};

void main() {
    bool drainedMode = isDrainedMode();
    float interval = drainedMode ? (dt_sec / float(COUNT_STEPS)) : dt_sec;
    if (clockStage == 0u) {
        uint tileCount = in_basin_tile_count;
        gxDispatch = min(tileCount, 32768u);
        gyDispatch = (tileCount + 32767u) / 32768u;
        gzDispatch = 1u;
        peakBits = 0u;
        secondsLeft = dt_sec;
        // Host seeds substep with the basin's previous seasonal substep hint
        // (or 0.0 on first step / live mode). Snap onto this interval's exact
        // binary32 dyadic grid so secondsLeft lands on exact 0.0.
        float startStep = interval;
        if (drainedMode && substep > 0.0 && substep < interval) {
            for (int j = 0; j < 24 && startStep > substep; j++) startStep *= 0.5;
        }
        substep = startStep;
        steps = 0u;
        invalid = 0u;
    } else if (secondsLeft > 0.0) {
        // Half the inverse maximum Jacobian rate prevents a negative
        // amplification factor for the fastest linear diffusion mode.
        float demand = 2.0 * uintBitsToFloat(peakBits);
        if (isnan(demand) || isinf(demand)) invalid = 1u;
        if (substep * demand <= 1.0) {
            // Live routing stops after one accepted Darcy step; the host routes
            // this duration before the next pressure evaluation.
            secondsLeft = drainedMode ? (secondsLeft - float(COUNT_STEPS) * substep) : 0.0;
            steps++;
        }
        if (invalid != 0u) { gxDispatch = 0u; return; }
        if (secondsLeft == 0.0) {
            if (drainedMode) {
                // Publish the unconstrained dyadic stability estimate for the next
                // seasonal interval so tail clamping never shrinks the hint.
                float nextEst = interval;
                for (int j = 0; j < 24 && nextEst * demand > 1.0; j++) nextEst *= 0.5;
                if (nextEst * demand <= 1.0) substep = nextEst;
            }
            gxDispatch = 0u;
            return;
        }
        float estimate = interval;
        // A binary32 significand has 24 bits; never keep subtracting intervals
        // too small to advance a clock on this dyadic grid.
        for (int j = 0; j < 24 && estimate * demand > 1.0; j++) estimate *= 0.5;
        if (estimate * demand > 1.0) {
            invalid = 1u;
            gxDispatch = 0u;
            return;
        }
        substep = drainedMode ? min(estimate, secondsLeft / float(COUNT_STEPS)) : estimate;
        peakBits = 0u;
    }
}

#else

// Each trial writes the opposite half of dyn_out. Accept by flipping parity
// only when all stages are safe across the entire watershed.
// Four layers of overlap give four nearest-neighbor updates per trial.
const int STRIDE   = 16 + 2 * COUNT_STEPS;
const int SIZE     = STRIDE * STRIDE;
const int PER_LANE = (SIZE + 255) / 256;

shared uint  s_peak;
shared uint  s_anyMobile;
shared float s_elev[SIZE];
shared float s_regolith[SIZE];
shared float s_soilThick[SIZE];
shared float s_standing[SIZE];
shared float s_pond[SIZE];
shared float s_mobile[2 * SIZE];

// x,y are soil and newly separated water; z,w retain their Kahan roundoff.
// The existing pond stays in dyn_in for live routing; only drained
// initialization includes it in the total removed from the column.
vec4 stateAt(uint packedIdx, bool drainedMode) {
    if (steps == 0u) return vec4(dyn_in[packedIdx].s0.y, drainedMode ? dyn_in[packedIdx].s0.z : 0.0, 0.0, 0.0);
    if ((steps & 1u) != 0u) return dyn_out[packedIdx].s0;
    return dyn_out[packedIdx].s1;
}

// Mobile water continuing downslope transmits over the thickness present on BOTH sides.
// Only excess donor thickness opens onto air or standing water; integrate pressure across
// that aperture. Returns (signed soil flux, seepage flux, Jacobian thickness); K/dx^2 applied in gather.
vec3 groundwaterFace(vec4 selfState, int here, int neighbor, int srcBase, bool drainedMode) {
    float nbrMobile = s_mobile[srcBase + neighbor];
    if (nbrMobile < 0.0 || (selfState.z == 0.0 && nbrMobile == 0.0)) return vec3(0.0);
    float nbrElev = s_elev[neighbor];
    float nbrRegolith = s_regolith[neighbor];
    float nbrPond = drainedMode ? 0.0 : s_pond[neighbor];
    precise float baseDiff = (selfState.x - nbrElev) - (selfState.y - nbrRegolith);
    precise float dh = (baseDiff + (selfState.z - nbrMobile)) + (selfState.w - nbrPond);
    bool isDonor = dh >= 0.0;
    float aperture = isDonor ? (selfState.z + min(baseDiff, 0.0)) : (nbrMobile - max(baseDiff, 0.0));
    if (aperture <= 0.0) return vec3(0.0);
    int receiver = isDonor ? neighbor : here;
    float recThick = s_soilThick[receiver];
    float contact = min(aperture, recThick);
    float transmitted = contact * abs(dh);
    float openHeight = aperture - contact;
    float discharge = 0.0;
    if (openHeight > 0.0) {
        float pond = isDonor ? selfState.w : nbrPond;
        float recStanding = drainedMode ? 0.0 : s_standing[receiver];
        float top = (isDonor ? (baseDiff + selfState.z) : (nbrMobile - baseDiff)) - recThick - recStanding;
        float air = clamp(top, 0.0, openHeight);
        discharge = air * (pond + 0.5 * air) + (openHeight - air) * max(0.0, top + pond);
    }
    return isDonor
        ? vec3(-(transmitted + discharge), 0.0, aperture + dh)
        : vec3(transmitted, discharge, aperture);
}

void main() {
    uint tileOrdinal = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (tileOrdinal >= in_basin_tile_count) return;
    uint tile = in_basin_tiles[tileOrdinal];
    bool drainedMode = isDrainedMode();
    int stages = drainedMode ? COUNT_STEPS : 1;
    int extent = 16 + 2 * stages;
    ivec2 origin = ivec2(tile & 65535u, tile >> 16u) * 16 - stages;
    int lane = int(gl_LocalInvocationIndex);
    if (lane == 0) {
        s_peak = 0u;
        s_anyMobile = 0u;
    }
    barrier();

    vec4 water[PER_LANE];
    float cap[PER_LANE];
    uint cellIdx[PER_LANE];
    bool anyMob = false;

    for (int j = 0; j < PER_LANE; j++) {
        cellIdx[j] = UNMAPPED_PARENT_IDX;
        int k = lane + 256 * j;
        if (k >= SIZE || k % STRIDE >= extent || k / STRIDE >= extent) continue;
        ivec2 cellXZ = origin + ivec2(k % STRIDE, k / STRIDE);
        bool inside = all(greaterThanEqual(cellXZ, ivec2(0))) && all(lessThan(cellXZ, ivec2(width, height)));
        uint packedIdx = inside ? packedParentIndex(uint(cellXZ.y) * width + uint(cellXZ.x)) : UNMAPPED_PARENT_IDX;
        if (packedIdx == UNMAPPED_PARENT_IDX || (terrainFlags(packedIdx) & TERRAIN_FLAG_IN_BASIN) == 0u) {
            s_mobile[k] = -1.0;
        } else {
            cellIdx[j] = packedIdx;
            float regolith = terrainSoil(packedIdx);
            float soilThick = max(0.0, regolith + delta[packedIdx]);
            float soilCap = hydro_consts_1.x * soilThick;
            vec4 w = stateAt(packedIdx, drainedMode);
            float mobileThick = mobileThickness(w.x, soilCap, soilThick);
            cap[j] = soilCap;
            water[j] = w;
            s_elev[k] = terrainHeight(packedIdx);
            s_regolith[k] = regolith;
            s_soilThick[k] = soilThick;
            if (!drainedMode) {
                float standing = dyn_in[packedIdx].s0.z;
                s_standing[k] = standing;
                s_pond[k] = (w.x >= soilCap) ? standing : 0.0;
            }
            s_mobile[k] = mobileThick;
            if (mobileThick > 0.0 || w.x > soilCap || (w.x == soilCap && w.z > 0.0)) anyMob = true;
        }
    }
    if (anyMob) atomicOr(s_anyMobile, 1u);
    barrier();

    if (s_anyMobile == 0u) {
        // Zero mobile water and zero cap overflow anywhere in the 24x24 neighborhood:
        // all Darcy fluxes and rates are identically 0.
        for (int j = 0; j < PER_LANE; j++) {
            uint packedIdx = cellIdx[j];
            if (packedIdx == UNMAPPED_PARENT_IDX) continue;
            int k = lane + 256 * j;
            ivec2 pos = ivec2(k % STRIDE, k / STRIDE);
            if (any(lessThan(pos, ivec2(stages))) || any(greaterThanEqual(pos, ivec2(16 + stages)))) continue;
            if (steps == 0u) {
                // Seed both parity halves once on step 0 so subsequent quiescent steps avoid dirtying dyn_out.
                dyn_out[packedIdx].s0 = water[j];
                dyn_out[packedIdx].s1 = water[j];
            } else if ((steps & 1u) == 0u) {
                if (any(notEqual(floatBitsToUint(dyn_out[packedIdx].s0), floatBitsToUint(water[j]))))
                    dyn_out[packedIdx].s0 = water[j];
            } else {
                if (any(notEqual(floatBitsToUint(dyn_out[packedIdx].s1), floatBitsToUint(water[j]))))
                    dyn_out[packedIdx].s1 = water[j];
            }
        }
        return;
    }

    float fastest = 0.0;
    float factor = hydro_consts_0.z / (dx_m * dx_m);
    float rateFactor = factor / (hydro_consts_1.x * (1.0 - hydro_consts_1.y));

    for (int stageIdx = 0; stageIdx < stages; stageIdx++) {
        if (stageIdx > 0) barrier();
        int srcBase = (stageIdx & 1) * SIZE;
        int dstBase = ((stageIdx + 1) & 1) * SIZE;
        for (int j = 0; j < PER_LANE; j++) {
            int k = lane + 256 * j;
            ivec2 pos = ivec2(k % STRIDE, k / STRIDE);
            if (any(lessThanEqual(pos, ivec2(stageIdx))) || any(greaterThanEqual(pos, ivec2(extent - 1 - stageIdx)))) continue;
            float selfMobile = s_mobile[srcBase + k];
            if (selfMobile < 0.0) {
                if (stageIdx + 1 < stages) s_mobile[dstBase + k] = selfMobile;
                continue;
            }
            vec4 selfState = vec4(s_elev[k], s_regolith[k], selfMobile, drainedMode ? 0.0 : s_pond[k]);
            precise vec3 fluxX = groundwaterFace(selfState, k, k - 1, srcBase, drainedMode)
                               + groundwaterFace(selfState, k, k + 1, srcBase, drainedMode);
            precise vec3 fluxZ = groundwaterFace(selfState, k, k - STRIDE, srcBase, drainedMode)
                               + groundwaterFace(selfState, k, k + STRIDE, srcBase, drainedMode);
            precise vec3 rhs = fluxX + fluxZ;
            float rate = rhs.z * rateFactor;
            fastest = max(fastest, rate);
            // The entire trial is rejected if this stage is inadmissible.
            if (2.0 * rate * substep <= 1.0) {
                water[j] = balanceSoilAndSeepage(water[j], cap[j], rhs.x * (factor * substep));
                addStore(water[j].y, water[j].w, rhs.y * (factor * substep));
            }
            if (stageIdx + 1 == stages) {
                uint packedIdx = cellIdx[j];
                if ((steps & 1u) == 0u) dyn_out[packedIdx].s0 = water[j];
                else dyn_out[packedIdx].s1 = water[j];
            } else {
                s_mobile[dstBase + k] = mobileThickness(water[j].x, cap[j], s_soilThick[k]);
            }
        }
    }

    if (fastest != 0.0) atomicMax(s_peak, floatBitsToUint(fastest));
    barrier();
    if (lane == 0 && s_peak != 0u) atomicMax(peakBits, s_peak);
}

#endif
