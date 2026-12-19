#version 450

// Two-pass 2nd-Order Clipped Crank-Nicolson (Fused_ClipCN) 2D Tile-Schwarz
// solver for drained seasonal lateral groundwater & seepage.
// Zero extra VRAM: stages (bNew, theta, bOld, soilThick) in dyn_out.s1 between
// Phase 0 (26x26 Tile-Schwarz solve, h=5, up to 6 RB-GS sweeps with early
// tile-convergence exit, unified 10-iter safeguarded Newton) and Phase 1 (18x18
// exact symmetric conservative flux apply with Kahan compensation into
// dyn_out.s0). Shares DescriptorSetVertical (11 bindings).
// Compile-time specialized via SEASONAL_PHASE (0 = solve, 1 = apply).

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

// @watershed_terrain
// @watershed_vert_common

layout(set = 0, binding = 1, std430) readonly buffer DynInBuf {
    DynCell dyn_in[];
};

layout(set = 0, binding = 2, std430) buffer DynOutBuf {
    DynCell dyn_out[];
};

// Bits 1 (2u) and 3 (8u) ping-pong per substep as race-free dry-tile skip
// flags during seasonal groundwater; watershed_2m_vertical.glsl resets tile_active after.
layout(set = 0, binding = 4, std430) buffer TileFlagsBuf {
    uint tile_active[];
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

layout(push_constant) uniform SeasonalPush {
    uint  substepIdx;    // 0 reads dyn_in.s0; >0 reads dyn_out.s0
    float substepDtSec;  // substep duration (s)
};

const uint TILE_FLAG_IN_BASIN = 4u;
const uint SEASONAL_PING_BIT  = 2u;
const uint SEASONAL_PONG_BIT  = 8u;

bool anyNeighborTileActive(uint tx, uint tz, uint bitMask) {
    uint tilesX = (width + 15u) >> 4u;
    uint tilesZ = (height + 15u) >> 4u;
    uint x0 = (tx > 0u) ? (tx - 1u) : 0u;
    uint x1 = min(tx + 1u, tilesX - 1u);
    uint z0 = (tz > 0u) ? (tz - 1u) : 0u;
    uint z1 = min(tz + 1u, tilesZ - 1u);
    uint acc = 0u;
    for (uint nz = z0; nz <= z1; nz++) {
        uint row = nz * tilesX;
        for (uint nx = x0; nx <= x1; nx++) {
            acc |= atomicAdd(tile_active[row + nx], 0u);
        }
    }
    return (acc & bitMask) != 0u;
}

// Evaluate one Darcy face exchange (soilFlux, seepageFlux) at a single state (bSelf, bNbr).
// Returns negative total outflow for donor, positive (soilInflow, seepageInflow) for receiver.
vec2 darcyFaceExchange(float baseDiff, float mobSelf, float thickSelf, float mobNbr, float thickNbr, float weight) {
    if (mobSelf == 0.0 && mobNbr == 0.0) return vec2(0.0);
    precise float dh = baseDiff + (mobSelf - mobNbr);
    if (dh == 0.0) return vec2(0.0);
    if (dh > 0.0) {
        float aperture = mobSelf + min(baseDiff, 0.0);
        if (aperture <= 0.0) return vec2(0.0);
        float contact = min(aperture, thickNbr);
        float openHeight = aperture - contact;
        precise float soilOut = weight * (contact * dh);
        precise float seepOut = weight * (0.5 * openHeight * openHeight);
        return vec2(-(soilOut + seepOut), 0.0);
    } else {
        float aperture = mobNbr - max(baseDiff, 0.0);
        if (aperture <= 0.0) return vec2(0.0);
        float contact = min(aperture, thickSelf);
        float openHeight = aperture - contact;
        precise float soilIn = weight * (contact * (-dh));
        precise float seepIn = weight * (0.5 * openHeight * openHeight);
        return vec2(soilIn, seepIn);
    }
}

#if SEASONAL_PHASE == 0

const int HALO       = 5;
const int STRIDE     = 26;   // 16 + 2 * 5
const int TILE_CELLS = 676;  // 26 * 26
const int PER_LANE   = 3;    // ceil(676 / 256)

// Total shared memory: 32 + 6 * 676 * 4 = 16,256 bytes (<= 16 KiB).
shared uint  s_tileActive;
shared uint  s_anyMobile;
shared uint  s_changed[6];
shared float s_elev[TILE_CELLS];
shared float s_regolith[TILE_CELLS];
shared float s_thick[TILE_CELLS];
shared float s_b[TILE_CELLS];
shared float s_theta[TILE_CELLS];
shared float s_wHalf[TILE_CELLS];

float donorOutflow(float elevSelf, float regolithSelf, float mobSelf, int nbrLk) {
    float mobNbr = s_b[nbrLk];
    if (mobNbr < 0.0) return 0.0;
    precise float baseDiff = (elevSelf - s_elev[nbrLk]) - (regolithSelf - s_regolith[nbrLk]);
    return max(0.0, -darcyFaceExchange(baseDiff, mobSelf, 0.0, mobNbr, s_thick[nbrLk], 1.0).x);
}

float faceExplicitSoil(float elevSelf, float regolithSelf, float thickSelf, float mobSelf, float thetaSelf, int nbrLk, float alpha) {
    float mobNbr = s_b[nbrLk];
    if (mobNbr < 0.0) return 0.0;
    precise float baseDiff = (elevSelf - s_elev[nbrLk]) - (regolithSelf - s_regolith[nbrLk]);
    float explicitWeight = (1.0 - max(thetaSelf, s_theta[nbrLk])) * alpha;
    return darcyFaceExchange(baseDiff, mobSelf, thickSelf, mobNbr, s_thick[nbrLk], explicitWeight).x;
}

void accumulateNeighborResidual(
    float elevSelf, float regolithSelf, float thickSelf, float mobSelf, float thetaSelf,
    int nbrLk, float alpha, inout float netOut, inout float dNetOut)
{
    float mobNbr = s_b[nbrLk];
    if (mobNbr < 0.0 || (mobSelf == 0.0 && mobNbr == 0.0)) return;
    precise float baseDiff = (elevSelf - s_elev[nbrLk]) - (regolithSelf - s_regolith[nbrLk]);
    precise float dh = baseDiff + (mobSelf - mobNbr);
    if (dh > 0.0) {
        float aperture = mobSelf + min(baseDiff, 0.0);
        if (aperture <= 0.0) return;
        float faceWeight = alpha * max(thetaSelf, s_theta[nbrLk]);
        float thickNbr = s_thick[nbrLk];
        if (aperture < thickNbr) {
            netOut += faceWeight * (aperture * dh);
            dNetOut += faceWeight * (dh + aperture);
        } else {
            float openHeight = aperture - thickNbr;
            netOut += faceWeight * (thickNbr * dh + 0.5 * openHeight * openHeight);
            dNetOut += faceWeight * (thickNbr + openHeight);
        }
    } else if (dh < 0.0 && mobNbr > 0.0) {
        float aperture = mobNbr - max(baseDiff, 0.0);
        if (aperture <= 0.0) return;
        float faceWeight = alpha * max(thetaSelf, s_theta[nbrLk]);
        float contact = min(aperture, thickSelf);
        netOut -= faceWeight * (contact * (-dh));
        dNetOut += faceWeight * contact;
    }
}

void evaluateThetaResidual(
    int lk, float elevSelf, float regolithSelf, float thickSelf, float fieldCap,
    float wHalfSelf, float thetaSelf, float mobSelf, float alpha, float drainablePorosity,
    out float residual, out float dResidual)
{
    float netOut = 0.0;
    float dNetOut = 0.0;
    accumulateNeighborResidual(elevSelf, regolithSelf, thickSelf, mobSelf, thetaSelf, lk - 1, alpha, netOut, dNetOut);
    accumulateNeighborResidual(elevSelf, regolithSelf, thickSelf, mobSelf, thetaSelf, lk + 1, alpha, netOut, dNetOut);
    accumulateNeighborResidual(elevSelf, regolithSelf, thickSelf, mobSelf, thetaSelf, lk - STRIDE, alpha, netOut, dNetOut);
    accumulateNeighborResidual(elevSelf, regolithSelf, thickSelf, mobSelf, thetaSelf, lk + STRIDE, alpha, netOut, dNetOut);
    residual = (fieldCap + drainablePorosity * mobSelf) - wHalfSelf + netOut;
    dResidual = drainablePorosity + dNetOut;
}

// Unified single-loop 10-iter safeguarded Newton for strictly increasing f(b) (df/db >= drainablePorosity > 0).
// Eliminates SIMT warp divergence across dry/interior/saturated cells and exits on
// iteration 0 whenever mobInit is already at a boundary or converged root.
float solveCellTheta(int lk, float mobInit, float alpha, float thetaE, float sFc, float drainablePorosity) {
    float thickSelf = s_thick[lk];
    if (thickSelf <= 0.0) return 0.0;
    float fieldCap = sFc * (thetaE * thickSelf);
    float wHalfSelf = s_wHalf[lk];

    // Fast skip for dry cells surrounded by dry neighbors inside a partially wet tile.
    if (mobInit <= 0.0 && wHalfSelf <= fieldCap
        && s_b[lk - 1] <= 0.0 && s_b[lk + 1] <= 0.0
        && s_b[lk - STRIDE] <= 0.0 && s_b[lk + STRIDE] <= 0.0) {
        return 0.0;
    }

    float elevSelf = s_elev[lk];
    float regolithSelf = s_regolith[lk];
    float thetaSelf = s_theta[lk];
    float tolF = 1e-6 * (1.0 + drainablePorosity * thickSelf);
    float tolB = 1e-6 * (1.0 + thickSelf);

    float lo = 0.0;
    float hi = thickSelf;
    float mobCurr = clamp(mobInit, 0.0, thickSelf);
    bool triedLo = false;
    bool triedHi = false;

    for (int iter = 0; iter < 10; iter++) {
        float residual, dResidual;
        evaluateThetaResidual(lk, elevSelf, regolithSelf, thickSelf, fieldCap, wHalfSelf, thetaSelf,
                              mobCurr, alpha, drainablePorosity, residual, dResidual);
        if (mobCurr == 0.0) {
            if (residual >= 0.0) return 0.0;
            triedLo = true;
        }
        if (mobCurr == thickSelf) {
            if (residual <= 0.0) return thickSelf;
            triedHi = true;
        }
        if (abs(residual) <= tolF) return mobCurr;

        if (residual > 0.0) hi = mobCurr;
        else lo = mobCurr;

        float mobNext = mobCurr - residual / dResidual;
        if (!triedLo && lo == 0.0 && mobNext <= 0.0) {
            mobNext = 0.0;
        } else if (!triedHi && hi == thickSelf && mobNext >= thickSelf) {
            mobNext = thickSelf;
        } else if (!(mobNext > lo && mobNext < hi)) {
            mobNext = 0.5 * (lo + hi);
        }
        mobCurr = mobNext;
        if (hi - lo <= tolB) break;
    }
    return mobCurr;
}

void main() {
    uint tileOrdinal = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (tileOrdinal >= in_basin_tile_count) return;
    uint tile = in_basin_tiles[tileOrdinal];
    uint tx = tile & 65535u;
    uint tz = tile >> 16u;
    uint tilesX = (width + 15u) >> 4u;
    uint tileIdx = tz * tilesX + tx;
    int lane = int(gl_LocalInvocationIndex);

    uint prevBit = ((substepIdx & 1u) != 0u) ? SEASONAL_PING_BIT : SEASONAL_PONG_BIT;
    uint curBit  = ((substepIdx & 1u) != 0u) ? SEASONAL_PONG_BIT : SEASONAL_PING_BIT;

    // Exact 3x3 tile dry fast-skip on s > 0: zero BufStatic / BufDyn / BufDirectory reads.
    if (substepIdx > 0u) {
        if (lane == 0) {
            bool active3x3 = anyNeighborTileActive(tx, tz, prevBit);
            s_tileActive = active3x3 ? 1u : 0u;
            if (!active3x3) atomicAnd(tile_active[tileIdx], ~curBit);
        }
        barrier();
        if (s_tileActive == 0u) return;
    }

    ivec2 tileBase = ivec2(tx, tz) * 16;
    ivec2 origin = tileBase - HALO;
    if (lane == 0) s_anyMobile = 0u;
    barrier();

    float thetaE = hydro_consts_1.x;
    float sFc = hydro_consts_1.y;
    float drainablePorosity = thetaE * (1.0 - sFc);
    float alpha = (hydro_consts_0.z / (dx_m * dx_m)) * substepDtSec;

    // Stage 1a: Load 26x26 neighborhood and compute bOld.
    // On substepIdx > 0, soilThick is already cached in dyn_out[packedIdx].s1.w (zero BufBedDelta reads).
    bool anyMob = false;
    for (int j = 0; j < PER_LANE; j++) {
        int k = lane + 256 * j;
        if (k >= TILE_CELLS) continue;
        int lx = k % STRIDE;
        int lz = k / STRIDE;
        ivec2 cellXZ = origin + ivec2(lx, lz);
        bool inside = all(greaterThanEqual(cellXZ, ivec2(0))) && all(lessThan(cellXZ, ivec2(width, height)));
        uint packedIdx = inside ? packedParentIndex(uint(cellXZ.y) * width + uint(cellXZ.x)) : UNMAPPED_PARENT_IDX;
        if (packedIdx == UNMAPPED_PARENT_IDX || (terrainFlags(packedIdx) & TERRAIN_FLAG_IN_BASIN) == 0u) {
            s_b[k] = -1.0;
            s_theta[k] = 0.5;
            s_wHalf[k] = 0.0;
        } else {
            float regolith = terrainSoil(packedIdx);
            float soilThick;
            float wOld;
            float wRem;
            if (substepIdx == 0u) {
                soilThick = max(0.0, regolith + delta[packedIdx]);
                wOld = dyn_in[packedIdx].s0.y;
                wRem = 0.0;
            } else {
                DynCell dc = dyn_out[packedIdx];
                soilThick = dc.s1.w;
                wOld = dc.s0.x;
                wRem = dc.s0.z;
            }
            float soilCap = thetaE * soilThick;
            float mobThick = mobileThickness(wOld, soilCap, soilThick);
            s_elev[k] = terrainHeight(packedIdx);
            s_regolith[k] = regolith;
            s_thick[k] = soilThick;
            s_b[k] = mobThick;
            s_theta[k] = 0.5;
            s_wHalf[k] = wOld;
            if (mobThick > 0.0 || wOld > soilCap || (wOld == soilCap && wRem > 0.0)) anyMob = true;
        }
    }
    if (anyMob) atomicOr(s_anyMobile, 1u);
    barrier();

    if (lane == 0) {
        if (substepIdx == 0u) {
            tile_active[tileIdx] = TILE_FLAG_IN_BASIN | (s_anyMobile != 0u ? SEASONAL_PING_BIT : 0u);
        } else if (s_anyMobile != 0u) {
            atomicOr(tile_active[tileIdx], curBit);
        } else {
            atomicAnd(tile_active[tileIdx], ~curBit);
        }
    }

    int interiorLk = (int(gl_LocalInvocationID.y) + HALO) * STRIDE + (int(gl_LocalInvocationID.x) + HALO);
    float myBOld = s_b[interiorLk];

    if (s_anyMobile == 0u) {
        if (myBOld >= 0.0) {
            ivec2 interiorXZ = tileBase + ivec2(gl_LocalInvocationID.xy);
            uint interiorIdx = packedParentIndex(uint(interiorXZ.y) * width + uint(interiorXZ.x));
            float myThick = s_thick[interiorLk];
            if (substepIdx == 0u) {
                dyn_out[interiorIdx].s1 = vec4(0.0, 0.5, 0.0, myThick);
            } else {
                uvec3 cur = floatBitsToUint(dyn_out[interiorIdx].s1.xyz);
                if (any(notEqual(cur, uvec3(0u, floatBitsToUint(0.5), 0u)))) {
                    dyn_out[interiorIdx].s1 = vec4(0.0, 0.5, 0.0, myThick);
                }
            }
        }
        return;
    }

    // Stage 1b: Compute Clipped-CN implicitness theta on 24x24 [1..24]
    for (int j = 0; j < 3; j++) {
        int m = lane + 256 * j;
        if (m >= 576) continue;
        int lx = 1 + (m % 24);
        int lz = 1 + (m / 24);
        int lk = lz * STRIDE + lx;
        float mobSelf = s_b[lk];
        if (mobSelf <= 0.0) {
            s_theta[lk] = 0.5;
            continue;
        }
        float elevSelf = s_elev[lk];
        float regolithSelf = s_regolith[lk];
        float outSum = donorOutflow(elevSelf, regolithSelf, mobSelf, lk - 1)
                     + donorOutflow(elevSelf, regolithSelf, mobSelf, lk + 1)
                     + donorOutflow(elevSelf, regolithSelf, mobSelf, lk - STRIDE)
                     + donorOutflow(elevSelf, regolithSelf, mobSelf, lk + STRIDE);
        float mobWater = drainablePorosity * mobSelf;
        float outDepth = alpha * outSum;
        s_theta[lk] = (outDepth <= 0.0) ? 0.5 : clamp(1.0 - 0.85 * mobWater / outDepth, 0.5, 1.0);
    }
    barrier();

    // Stage 1c: Compute explicit half-state wHalf on 22x22 [2..23]
    if (lane < 6) s_changed[lane] = 0u;
    for (int j = 0; j < 2; j++) {
        int m = lane + 256 * j;
        if (m >= 484) continue;
        int lx = 2 + (m % 22);
        int lz = 2 + (m / 22);
        int lk = lz * STRIDE + lx;
        float mobSelf = s_b[lk];
        if (mobSelf < 0.0) continue;
        float elevSelf = s_elev[lk];
        float regolithSelf = s_regolith[lk];
        float thickSelf = s_thick[lk];
        float thetaSelf = s_theta[lk];
        float netSoil = faceExplicitSoil(elevSelf, regolithSelf, thickSelf, mobSelf, thetaSelf, lk - 1, alpha)
                      + faceExplicitSoil(elevSelf, regolithSelf, thickSelf, mobSelf, thetaSelf, lk + 1, alpha)
                      + faceExplicitSoil(elevSelf, regolithSelf, thickSelf, mobSelf, thetaSelf, lk - STRIDE, alpha)
                      + faceExplicitSoil(elevSelf, regolithSelf, thickSelf, mobSelf, thetaSelf, lk + STRIDE, alpha);
        s_wHalf[lk] += netSoil;
    }
    barrier();

    // Stage 1d: Up to 6 local RB-GS sweeps on 22x22 [2..23] (242 red + 242 black <= 256 threads).
    // Exact fixed-point early exit: if an entire Red+Black sweep changes zero cells,
    // all subsequent sweeps are mathematically a bit-identical no-op.
    int row22 = lane / 11;
    int col11 = lane - row22 * 11;
    int rbBaseLk = (2 + row22) * STRIDE + 2 + col11 * 2;
    int redOff = row22 & 1;
    int blkOff = redOff ^ 1;
    for (int sweep = 0; sweep < 6; sweep++) {
        bool changed = false;
        if (lane < 242) {
            int lk = rbBaseLk + redOff;
            float mobInit = s_b[lk];
            if (mobInit >= 0.0) {
                float mobNew = solveCellTheta(lk, mobInit, alpha, thetaE, sFc, drainablePorosity);
                s_b[lk] = mobNew;
                if (mobNew != mobInit) changed = true;
            }
        }
        barrier();
        if (lane < 242) {
            int lk = rbBaseLk + blkOff;
            float mobInit = s_b[lk];
            if (mobInit >= 0.0) {
                float mobNew = solveCellTheta(lk, mobInit, alpha, thetaE, sFc, drainablePorosity);
                s_b[lk] = mobNew;
                if (mobNew != mobInit) changed = true;
            }
        }
        if (changed) atomicOr(s_changed[sweep], 1u);
        barrier();
        if (s_changed[sweep] == 0u) break;
    }

    // Stage 1e: Publish 16x16 interior (bNew, theta, bOld, soilThick) into dyn_out.s1
    if (myBOld >= 0.0) {
        ivec2 interiorXZ = tileBase + ivec2(gl_LocalInvocationID.xy);
        uint interiorIdx = packedParentIndex(uint(interiorXZ.y) * width + uint(interiorXZ.x));
        dyn_out[interiorIdx].s1 = vec4(s_b[interiorLk], s_theta[interiorLk], myBOld, s_thick[interiorLk]);
    }
}

#else

const int F_STRIDE   = 18;   // 16 + 2 * 1
const int F_CELLS    = 324;  // 18 * 18
const int F_PER_LANE = 2;    // ceil(324 / 256)

// Total shared memory: 8 + 6 * 324 * 4 = 7,784 bytes (7.6 KiB -> max SM occupancy).
shared uint  s_tileActive;
shared uint  s_anyMobile;
shared float s_elev[F_CELLS];
shared float s_regolith[F_CELLS];
shared float s_thick[F_CELLS];
shared float s_bNew[F_CELLS];
shared float s_theta[F_CELLS];
shared float s_bOld[F_CELLS];

vec2 applyFace(
    float elevSelf, float regolithSelf, float thickSelf,
    float mobOldSelf, float mobNewSelf, float thetaSelf, int nbrLk, float alpha)
{
    float mobNewNbr = s_bNew[nbrLk];
    if (mobNewNbr < 0.0) return vec2(0.0);
    float mobOldNbr = s_bOld[nbrLk];
    if (mobOldSelf == 0.0 && mobOldNbr == 0.0 && mobNewSelf == 0.0 && mobNewNbr == 0.0) return vec2(0.0);
    float thickNbr = s_thick[nbrLk];
    float faceTheta = max(thetaSelf, s_theta[nbrLk]);
    precise float baseDiff = (elevSelf - s_elev[nbrLk]) - (regolithSelf - s_regolith[nbrLk]);
    precise float wExplicit = (1.0 - faceTheta) * alpha;
    precise float wImplicit = faceTheta * alpha;
    precise vec2 fExp = darcyFaceExchange(baseDiff, mobOldSelf, thickSelf, mobOldNbr, thickNbr, wExplicit);
    precise vec2 fImp = darcyFaceExchange(baseDiff, mobNewSelf, thickSelf, mobNewNbr, thickNbr, wImplicit);
    return fExp + fImp;
}

void main() {
    uint tileOrdinal = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (tileOrdinal >= in_basin_tile_count) return;
    uint tile = in_basin_tiles[tileOrdinal];
    uint tx = tile & 65535u;
    uint tz = tile >> 16u;
    int lane = int(gl_LocalInvocationIndex);

    uint curBit = ((substepIdx & 1u) != 0u) ? SEASONAL_PONG_BIT : SEASONAL_PING_BIT;

    // Exact 3x3 tile dry fast-skip on s > 0: zero BufStatic / BufDyn / BufDirectory reads.
    if (substepIdx > 0u) {
        if (lane == 0) {
            s_tileActive = anyNeighborTileActive(tx, tz, curBit) ? 1u : 0u;
        }
        barrier();
        if (s_tileActive == 0u) return;
    }

    ivec2 tileBase = ivec2(tx, tz) * 16;
    ivec2 fOrigin = tileBase - 1;
    if (lane == 0) s_anyMobile = 0u;
    barrier();

    float thetaE = hydro_consts_1.x;
    float alpha = (hydro_consts_0.z / (dx_m * dx_m)) * substepDtSec;

    // Zero BufBedDelta reads: soilThick is staged directly in dyn_out[packedIdx].s1.w.
    bool anyActive = false;
    for (int j = 0; j < F_PER_LANE; j++) {
        int k = lane + 256 * j;
        if (k >= F_CELLS) continue;
        int lx = k % F_STRIDE;
        int lz = k / F_STRIDE;
        ivec2 cellXZ = fOrigin + ivec2(lx, lz);
        bool inside = all(greaterThanEqual(cellXZ, ivec2(0))) && all(lessThan(cellXZ, ivec2(width, height)));
        uint packedIdx = inside ? packedParentIndex(uint(cellXZ.y) * width + uint(cellXZ.x)) : UNMAPPED_PARENT_IDX;
        if (packedIdx == UNMAPPED_PARENT_IDX || (terrainFlags(packedIdx) & TERRAIN_FLAG_IN_BASIN) == 0u) {
            s_bNew[k] = -1.0;
        } else {
            vec4 staged = dyn_out[packedIdx].s1; // x=bNew, y=theta, z=bOld, w=soilThick
            s_elev[k] = terrainHeight(packedIdx);
            s_regolith[k] = terrainSoil(packedIdx);
            s_thick[k] = staged.w;
            s_bNew[k] = staged.x;
            s_theta[k] = staged.y;
            s_bOld[k] = staged.z;
            if (staged.x > 0.0 || staged.z > 0.0) anyActive = true;
        }
    }
    if (anyActive) atomicOr(s_anyMobile, 1u);
    barrier();

    int flk = (int(gl_LocalInvocationID.y) + 1) * F_STRIDE + (int(gl_LocalInvocationID.x) + 1);
    float mobNewSelf = s_bNew[flk];
    if (mobNewSelf < 0.0) return;

    float thickSelf = s_thick[flk];
    float cap = thetaE * thickSelf;

    if (s_anyMobile == 0u) {
        if (substepIdx == 0u) {
            ivec2 interiorXZ = tileBase + ivec2(gl_LocalInvocationID.xy);
            uint interiorIdx = packedParentIndex(uint(interiorXZ.y) * width + uint(interiorXZ.x));
            vec4 dIn = dyn_in[interiorIdx].s0;
            vec4 water = vec4(dIn.y, dIn.z, 0.0, 0.0);
            if (water.x > cap) {
                water = balanceSoilAndSeepage(water, cap, 0.0);
            }
            dyn_out[interiorIdx].s0 = water;
        }
        return;
    }

    float elevSelf = s_elev[flk];
    float regolithSelf = s_regolith[flk];
    float thetaSelf = s_theta[flk];
    float mobOldSelf = s_bOld[flk];

    precise vec2 fx = applyFace(elevSelf, regolithSelf, thickSelf, mobOldSelf, mobNewSelf, thetaSelf, flk - 1, alpha)
                    + applyFace(elevSelf, regolithSelf, thickSelf, mobOldSelf, mobNewSelf, thetaSelf, flk + 1, alpha);
    precise vec2 fz = applyFace(elevSelf, regolithSelf, thickSelf, mobOldSelf, mobNewSelf, thetaSelf, flk - F_STRIDE, alpha)
                    + applyFace(elevSelf, regolithSelf, thickSelf, mobOldSelf, mobNewSelf, thetaSelf, flk + F_STRIDE, alpha);
    precise vec2 tot = fx + fz;

    if (substepIdx > 0u && tot.x == 0.0 && tot.y == 0.0) return;

    ivec2 interiorXZ = tileBase + ivec2(gl_LocalInvocationID.xy);
    uint interiorIdx = packedParentIndex(uint(interiorXZ.y) * width + uint(interiorXZ.x));
    vec4 water;
    if (substepIdx == 0u) {
        vec4 dIn = dyn_in[interiorIdx].s0;
        water = vec4(dIn.y, dIn.z, 0.0, 0.0);
    } else {
        water = dyn_out[interiorIdx].s0;
    }

    float rawWater = (water.x + water.z) + tot.x;
    // Scale negative-moisture tolerance by local pore capacity so thin alpine soils
    // and bare bedrock cannot silently create water via clamp-to-zero.
    if (isnan(rawWater) || isinf(rawWater) || isnan(tot.y) || isinf(tot.y) || rawWater < -1e-6 * cap) {
        atomicOr(invalid, 1u);
    }

    water = balanceSoilAndSeepage(water, cap, tot.x);
    addStore(water.y, water.w, tot.y);
    if (water.x < 0.0) {
        water.x = 0.0;
        water.z = 0.0;
    }
    dyn_out[interiorIdx].s0 = water;
}

#endif
