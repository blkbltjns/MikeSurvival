#version 450

// Two-pass 2nd-Order Clipped Crank-Nicolson (Fused_ClipCN) 2D Tile-Schwarz
// solver for drained seasonal lateral groundwater & seepage.
// Zero extra VRAM: stages (bNew, theta, bOld, soilThick) in dyn_out.s1 between
// Phase 0 (26x26 Tile-Schwarz solve, h=5, up to 6 RB-GS sweeps with early
// tile-convergence exit, unified 8-iter safeguarded Newton) and Phase 1 (18x18
// exact symmetric conservative flux apply with Kahan compensation into
// dyn_out.s0). Shares UsVert[src, dst] (11 bindings).
// Compile-time specialized via SEASONAL_PHASE (0 = solve, 1 = apply).

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

// @watershed_terrain

struct DynCell {
    vec4 s0; // dyn_in: (swe, soilW, surfH, cumInfil); dyn_out during GW: (soilW, sepAccum, wRem, sepRem)
    vec4 s1; // dyn_out during GW scratch: (bNew, theta, bOld, soilThick)
};

layout(set = 0, binding = 1, std430) readonly buffer DynInBuf {
    DynCell dyn_in[];
};

layout(set = 0, binding = 2, std430) buffer DynOutBuf {
    DynCell dyn_out[];
};

layout(set = 0, binding = 3, std430) readonly buffer VertParamsBuf {
    uint width;
    uint height;
    float dx;
    float dt_sec;
    float precip_rate_mps;
    float temp_ref_c;
    float ref_elev_m;
    float solar_wm2;
    vec4 sun_dir_wind;
    vec4 hydro_consts_0;    // z = k_sat_lat_mps
    vec4 hydro_consts_1;    // x = theta_e, y = s_fc
    vec4 melt_consts;       // w = climate_mode_flags (bit3 = drained)
    vec4 hood_consts;
    vec4 met_extra;
    vec4 weather_nodes[];
};

// Bits 1 (2u) and 3 (8u) ping-pong per substep as race-free dry-tile skip
// flags during seasonal groundwater; vertical.glsl resets tile_active after.
layout(set = 0, binding = 4, std430) buffer TileFlagsBuf {
    uint tile_active[];
};

layout(set = 0, binding = 6, std430) readonly buffer InBasinTilesBuf {
    uint in_basin_tiles[];
};

layout(set = 0, binding = 7, std430) readonly buffer Bed {
    float delta[];
};

#define PAGE_WIDTH width
#define PAGE_BINDING 8
// @watershed_pages

layout(set = 0, binding = 10, std430) buffer GroundTime {
    uint gxDispatch, gyDispatch, gzDispatch, peakBits;
    float secondsLeft, substep;
    uint steps, invalid;
};

layout(push_constant) uniform SeasonalPush {
    uint phase;       // 0 = Tile-Schwarz solve, 1 = conservative flux apply
    uint substepIdx;  // 0 reads dyn_in.s0; >0 reads dyn_out.s0
    uint dtBits;      // floatBitsToUint(substepDtSec)
    uint unused;
};

bool anyNeighborTileActive(uint tx, uint ty, uint bitMask) {
    uint tilesX = (width + 15u) >> 4u;
    uint tilesY = (height + 15u) >> 4u;
    uint x0 = (tx > 0u) ? (tx - 1u) : 0u;
    uint x1 = min(tx + 1u, tilesX - 1u);
    uint y0 = (ty > 0u) ? (ty - 1u) : 0u;
    uint y1 = min(ty + 1u, tilesY - 1u);
    uint acc = 0u;
    for (uint ny = y0; ny <= y1; ny++) {
        uint row = ny * tilesX;
        for (uint nx = x0; nx <= x1; nx++) {
            acc |= tile_active[row + nx];
        }
    }
    return (acc & bitMask) != 0u;
}

#if SEASONAL_PHASE == 0

const int HALO = 5;
const int STRIDE = 26;       // 16 + 2 * 5
const int TILE_CELLS = 676;  // 26 * 26
const int PER_LANE = 3;      // ceil(676 / 256)

// Total shared memory: 32 + 6 * 676 * 4 = 16,256 bytes (<= 16 KiB).
shared uint s_tileActive;
shared uint s_anyMobile;
shared uint s_changed[6];
shared float s_elev[TILE_CELLS];
shared float s_regolith[TILE_CELLS];
shared float s_thick[TILE_CELLS];
shared float s_b[TILE_CELLS];
shared float s_theta[TILE_CELLS];
shared float s_wHalf[TILE_CELLS];

float donorOut(float ei, float ri, float bi, int nlk) {
    float bj = s_b[nlk];
    if (bj < 0.0) return 0.0;
    precise float baseDiff = (ei - s_elev[nlk]) - (ri - s_regolith[nlk]);
    precise float dh = baseDiff + (bi - bj);
    if (dh <= 0.0) return 0.0;
    float ap = bi + min(baseDiff, 0.0);
    if (ap <= 0.0) return 0.0;
    float C = min(ap, s_thick[nlk]);
    float E = ap - C;
    return C * dh + 0.5 * E * E;
}

float faceExplicitSoil(float ei, float ri, float Di, float bi, float thI, int nlk, float alpha) {
    float bj = s_b[nlk];
    if (bj < 0.0 || (bi == 0.0 && bj == 0.0)) return 0.0;
    precise float baseDiff = (ei - s_elev[nlk]) - (ri - s_regolith[nlk]);
    precise float dh = baseDiff + (bi - bj);
    if (dh == 0.0) return 0.0;
    float wExp = (1.0 - max(thI, s_theta[nlk])) * alpha;
    if (dh > 0.0) {
        float ap = bi + min(baseDiff, 0.0);
        if (ap <= 0.0) return 0.0;
        float C = min(ap, s_thick[nlk]);
        float E = ap - C;
        return -wExp * (C * dh + 0.5 * E * E);
    } else {
        float ap = bj - max(baseDiff, 0.0);
        if (ap <= 0.0) return 0.0;
        float C = min(ap, Di);
        return wExp * (C * (-dh));
    }
}

void accumNbr(float ei, float ri, float Di, float bi, float thI, int nlk, float alpha,
              inout float netOut, inout float dNetOut) {
    float bj = s_b[nlk];
    if (bj < 0.0 || (bi == 0.0 && bj == 0.0)) return;
    precise float baseDiff = (ei - s_elev[nlk]) - (ri - s_regolith[nlk]);
    precise float dh = baseDiff + (bi - bj);
    if (dh > 0.0) {
        float A = bi + min(baseDiff, 0.0);
        if (A <= 0.0) return;
        float aFace = alpha * max(thI, s_theta[nlk]);
        float Dj = s_thick[nlk];
        if (A < Dj) {
            netOut += aFace * (A * dh);
            dNetOut += aFace * (dh + A);
        } else {
            float E = A - Dj;
            netOut += aFace * (Dj * dh + 0.5 * E * E);
            dNetOut += aFace * (Dj + E);
        }
    } else if (dh < 0.0 && bj > 0.0) {
        float A = bj - max(baseDiff, 0.0);
        if (A <= 0.0) return;
        float aFace = alpha * max(thI, s_theta[nlk]);
        float C = min(A, Di);
        netOut -= aFace * (C * (-dh));
        dNetOut += aFace * C;
    }
}

void evalThetaRes(int lk, float ei, float ri, float Di, float fc, float wHalfI, float thI,
                  float bi, float alpha, float Y, out float f, out float df) {
    float netOut = 0.0;
    float dNetOut = 0.0;
    accumNbr(ei, ri, Di, bi, thI, lk - 1, alpha, netOut, dNetOut);
    accumNbr(ei, ri, Di, bi, thI, lk + 1, alpha, netOut, dNetOut);
    accumNbr(ei, ri, Di, bi, thI, lk - STRIDE, alpha, netOut, dNetOut);
    accumNbr(ei, ri, Di, bi, thI, lk + STRIDE, alpha, netOut, dNetOut);
    f = (fc + Y * bi) - wHalfI + netOut;
    df = Y + dNetOut;
}

// Unified single-loop safeguarded Newton for strictly increasing f(b) (df/db >= Y > 0).
// Eliminates SIMT warp divergence across dry/interior/saturated cells and exits on
// iteration 0 whenever bInit is already at a boundary or converged root.
float solveCellTheta(int lk, float bInit, float alpha, float thetaE, float sFc, float Y) {
    float Di = s_thick[lk];
    if (Di <= 0.0) return 0.0;
    float fc = sFc * (thetaE * Di);
    float wHalfI = s_wHalf[lk];

    // Fast skip for dry cells surrounded by dry neighbors inside a partially wet tile.
    if (bInit <= 0.0 && wHalfI <= fc
        && s_b[lk - 1] <= 0.0 && s_b[lk + 1] <= 0.0
        && s_b[lk - STRIDE] <= 0.0 && s_b[lk + STRIDE] <= 0.0) {
        return 0.0;
    }

    float ei = s_elev[lk];
    float ri = s_regolith[lk];
    float thI = s_theta[lk];
    float tolF = 1e-6 * (1.0 + Y * Di);
    float tolB = 1e-6 * (1.0 + Di);

    float lo = 0.0;
    float hi = Di;
    float bc = clamp(bInit, 0.0, Di);
    bool triedLo = false;
    bool triedHi = false;

    for (int it = 0; it < 10; it++) {
        float f, df;
        evalThetaRes(lk, ei, ri, Di, fc, wHalfI, thI, bc, alpha, Y, f, df);
        if (bc == 0.0) {
            if (f >= 0.0) return 0.0;
            triedLo = true;
        }
        if (bc == Di) {
            if (f <= 0.0) return Di;
            triedHi = true;
        }
        if (abs(f) <= tolF) return bc;

        if (f > 0.0) hi = bc;
        else lo = bc;

        float bNext = bc - f / df;
        if (!triedLo && lo == 0.0 && bNext <= 0.0) {
            bNext = 0.0;
        } else if (!triedHi && hi == Di && bNext >= Di) {
            bNext = Di;
        } else if (!(bNext > lo && bNext < hi)) {
            bNext = 0.5 * (lo + hi);
        }
        bc = bNext;
        if (hi - lo <= tolB) break;
    }
    return bc;
}

void main() {
    uint ti = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (ti >= uint(in_basin_tiles.length())) return;
    uint tile = in_basin_tiles[ti];
    uint tx = tile & 65535u;
    uint ty = tile >> 16u;
    uint tilesX = (width + 15u) >> 4u;
    uint tileIdx = ty * tilesX + tx;
    int t = int(gl_LocalInvocationIndex);

    uint prevBit = ((substepIdx & 1u) != 0u) ? 2u : 8u;
    uint curBit  = ((substepIdx & 1u) != 0u) ? 8u : 2u;

    // Exact 3x3 tile dry fast-skip on s > 0: zero BufStatic / BufDyn / BufDirectory reads!
    if (substepIdx > 0u) {
        if (t == 0) {
            bool active3x3 = anyNeighborTileActive(tx, ty, prevBit);
            s_tileActive = active3x3 ? 1u : 0u;
            if (!active3x3) atomicAnd(tile_active[tileIdx], ~curBit);
        }
        barrier();
        if (s_tileActive == 0u) return;
    }

    ivec2 tileBase = ivec2(tx, ty) * 16;
    ivec2 origin = tileBase - HALO;
    if (t == 0) {
        s_anyMobile = 0u;
    }
    barrier();

    float thetaE = hydro_consts_1.x;
    float sFc = hydro_consts_1.y;
    float Y = thetaE * (1.0 - sFc);
    float alpha = (hydro_consts_0.z / (dx * dx)) * uintBitsToFloat(dtBits);

    // Stage 1a: Load 26x26 neighborhood and compute bOld.
    // On substepIdx > 0, soilThick is already cached in dyn_out[i].s1.w (zero BufBedDelta reads!).
    bool anyMob = false;
    for (int j = 0; j < PER_LANE; j++) {
        int k = t + 256 * j;
        if (k >= TILE_CELLS) continue;
        int lx = k % STRIDE;
        int lz = k / STRIDE;
        ivec2 xy = origin + ivec2(lx, lz);
        bool inside = all(greaterThanEqual(xy, ivec2(0))) && all(lessThan(xy, ivec2(width, height)));
        uint i = inside ? P(uint(xy.y) * width + uint(xy.x)) : 0xffffffffu;
        if (i == 0xffffffffu || (terrainFlags(i) & 0x01000000u) == 0u) {
            s_b[k] = -1.0;
            s_theta[k] = 0.5;
            s_wHalf[k] = 0.0;
        } else {
            float regolith = terrainSoil(i);
            float soilThick;
            float wOld;
            float wRem;
            if (substepIdx == 0u) {
                soilThick = max(0.0, regolith + delta[i]);
                wOld = dyn_in[i].s0.y;
                wRem = 0.0;
            } else {
                DynCell dc = dyn_out[i];
                soilThick = dc.s1.w;
                wOld = dc.s0.x;
                wRem = dc.s0.z;
            }
            float soilCap = thetaE * soilThick;
            float b = min(soilThick, max(0.0, wOld - sFc * soilCap) / Y);
            s_elev[k] = terrainHeight(i);
            s_regolith[k] = regolith;
            s_thick[k] = soilThick;
            s_b[k] = b;
            s_theta[k] = 0.5;
            s_wHalf[k] = wOld;
            if (b > 0.0 || wOld > soilCap || (wOld == soilCap && wRem > 0.0)) anyMob = true;
        }
    }
    if (anyMob) atomicOr(s_anyMobile, 1u);
    barrier();

    if (t == 0) {
        if (substepIdx == 0u) {
            tile_active[tileIdx] = 4u | (s_anyMobile != 0u ? 2u : 0u);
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
            ivec2 ixy = tileBase + ivec2(gl_LocalInvocationID.xy);
            uint interiorIdx = P(uint(ixy.y) * width + uint(ixy.x));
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
        int m = t + 256 * j;
        if (m >= 576) continue;
        int lx = 1 + (m % 24);
        int lz = 1 + (m / 24);
        int lk = lz * STRIDE + lx;
        float bi = s_b[lk];
        if (bi <= 0.0) {
            s_theta[lk] = 0.5;
            continue;
        }
        float ei = s_elev[lk];
        float ri = s_regolith[lk];
        float outSum = donorOut(ei, ri, bi, lk - 1)
                     + donorOut(ei, ri, bi, lk + 1)
                     + donorOut(ei, ri, bi, lk - STRIDE)
                     + donorOut(ei, ri, bi, lk + STRIDE);
        float mob = Y * bi;
        float outDepth = alpha * outSum;
        s_theta[lk] = (outDepth <= 0.0) ? 0.5 : clamp(1.0 - 0.85 * mob / outDepth, 0.5, 1.0);
    }
    barrier();

    // Stage 1c: Compute explicit half-state wHalf on 22x22 [2..23]
    if (t < 6) s_changed[t] = 0u;
    for (int j = 0; j < 2; j++) {
        int m = t + 256 * j;
        if (m >= 484) continue;
        int lx = 2 + (m % 22);
        int lz = 2 + (m / 22);
        int lk = lz * STRIDE + lx;
        float bi = s_b[lk];
        if (bi < 0.0) continue;
        float ei = s_elev[lk];
        float ri = s_regolith[lk];
        float Di = s_thick[lk];
        float thI = s_theta[lk];
        float netSoil = faceExplicitSoil(ei, ri, Di, bi, thI, lk - 1, alpha)
                      + faceExplicitSoil(ei, ri, Di, bi, thI, lk + 1, alpha)
                      + faceExplicitSoil(ei, ri, Di, bi, thI, lk - STRIDE, alpha)
                      + faceExplicitSoil(ei, ri, Di, bi, thI, lk + STRIDE, alpha);
        s_wHalf[lk] += netSoil;
    }
    barrier();

    // Stage 1d: Up to 6 local RB-GS sweeps on 22x22 [2..23] (242 red + 242 black <= 256 threads).
    // Exact fixed-point early exit: if an entire Red+Black sweep changes zero cells,
    // all subsequent sweeps are mathematically a bit-identical no-op.
    int row22 = t / 11;
    int col11 = t - row22 * 11;
    int rbBaseLk = (2 + row22) * STRIDE + 2 + col11 * 2;
    int redOff = row22 & 1;
    int blkOff = redOff ^ 1;
    for (int sweep = 0; sweep < 6; sweep++) {
        bool changed = false;
        if (t < 242) {
            int lk = rbBaseLk + redOff;
            float bInit = s_b[lk];
            if (bInit >= 0.0) {
                float bNew = solveCellTheta(lk, bInit, alpha, thetaE, sFc, Y);
                s_b[lk] = bNew;
                if (bNew != bInit) changed = true;
            }
        }
        barrier();
        if (t < 242) {
            int lk = rbBaseLk + blkOff;
            float bInit = s_b[lk];
            if (bInit >= 0.0) {
                float bNew = solveCellTheta(lk, bInit, alpha, thetaE, sFc, Y);
                s_b[lk] = bNew;
                if (bNew != bInit) changed = true;
            }
        }
        if (changed) atomicOr(s_changed[sweep], 1u);
        barrier();
        if (s_changed[sweep] == 0u) break;
    }

    // Stage 1e: Publish 16x16 interior (bNew, theta, bOld, soilThick) into dyn_out.s1
    if (myBOld >= 0.0) {
        ivec2 ixy = tileBase + ivec2(gl_LocalInvocationID.xy);
        uint interiorIdx = P(uint(ixy.y) * width + uint(ixy.x));
        dyn_out[interiorIdx].s1 = vec4(s_b[interiorLk], s_theta[interiorLk], myBOld, s_thick[interiorLk]);
    }
}

#else

const int F_STRIDE = 18;     // 16 + 2 * 1
const int F_CELLS = 324;     // 18 * 18
const int F_PER_LANE = 2;    // ceil(324 / 256)

// Total shared memory: 8 + 6 * 324 * 4 = 7,784 bytes (7.6 KiB -> max SM occupancy).
shared uint s_tileActive;
shared uint s_anyMobile;
shared float s_elev[F_CELLS];
shared float s_regolith[F_CELLS];
shared float s_thick[F_CELLS];
shared float s_bNew[F_CELLS];
shared float s_theta[F_CELLS];
shared float s_bOld[F_CELLS];

void addStore(inout float store, inout float remainder, float deltaDepth) {
    precise float increment = deltaDepth + remainder;
    precise float sum = store + increment;
    precise float changed = sum - store;
    precise float error = (store - (sum - changed)) + (increment - changed);
    store = sum;
    remainder = error;
}

vec4 balance(vec4 v, float cap, float increment) {
    addStore(v.x, v.z, increment);
    if (v.x > cap || (v.x == cap && v.z > 0.0)) {
        precise float excess = (v.x - cap) + v.z;
        addStore(v.y, v.w, excess);
        v.x = cap;
        v.z = 0.0;
    }
    return v;
}

vec2 accumOneState(float baseDiff, float bi, float Di, float bj, float Dj, float aW) {
    if (bi == 0.0 && bj == 0.0) return vec2(0.0);
    precise float dh = baseDiff + (bi - bj);
    if (dh == 0.0) return vec2(0.0);
    if (dh > 0.0) {
        float ap = bi + min(baseDiff, 0.0);
        if (ap <= 0.0) return vec2(0.0);
        float C = min(ap, Dj);
        float E = ap - C;
        precise float mSoil = aW * (C * dh);
        precise float mSeep = aW * (0.5 * E * E);
        return vec2(-(mSoil + mSeep), 0.0);
    } else {
        float ap = bj - max(baseDiff, 0.0);
        if (ap <= 0.0) return vec2(0.0);
        float C = min(ap, Di);
        float E = ap - C;
        precise float mSoil = aW * (C * (-dh));
        precise float mSeep = aW * (0.5 * E * E);
        return vec2(mSoil, mSeep);
    }
}

vec2 applyFace(float ei, float ri, float Di, float bOldI, float bNewI, float thI, int nlk, float alpha) {
    float bNewJ = s_bNew[nlk];
    if (bNewJ < 0.0) return vec2(0.0);
    float bOldJ = s_bOld[nlk];
    if (bOldI == 0.0 && bOldJ == 0.0 && bNewI == 0.0 && bNewJ == 0.0) return vec2(0.0);
    float Dj = s_thick[nlk];
    float th = max(thI, s_theta[nlk]);
    precise float baseDiff = (ei - s_elev[nlk]) - (ri - s_regolith[nlk]);
    precise float aExp = (1.0 - th) * alpha;
    precise float aImp = th * alpha;
    precise vec2 fExp = accumOneState(baseDiff, bOldI, Di, bOldJ, Dj, aExp);
    precise vec2 fImp = accumOneState(baseDiff, bNewI, Di, bNewJ, Dj, aImp);
    return fExp + fImp;
}

void main() {
    uint ti = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (ti >= uint(in_basin_tiles.length())) return;
    uint tile = in_basin_tiles[ti];
    uint tx = tile & 65535u;
    uint ty = tile >> 16u;
    int t = int(gl_LocalInvocationIndex);

    uint curBit = ((substepIdx & 1u) != 0u) ? 8u : 2u;

    // Exact 3x3 tile dry fast-skip on s > 0: zero BufStatic / BufDyn / BufDirectory reads!
    if (substepIdx > 0u) {
        if (t == 0) {
            s_tileActive = anyNeighborTileActive(tx, ty, curBit) ? 1u : 0u;
        }
        barrier();
        if (s_tileActive == 0u) return;
    }

    ivec2 tileBase = ivec2(tx, ty) * 16;
    ivec2 fOrigin = tileBase - 1;
    if (t == 0) s_anyMobile = 0u;
    barrier();

    float thetaE = hydro_consts_1.x;
    float alpha = (hydro_consts_0.z / (dx * dx)) * uintBitsToFloat(dtBits);

    // Zero BufBedDelta reads: soilThick is staged directly in dyn_out[i].s1.w!
    bool anyAct = false;
    for (int j = 0; j < F_PER_LANE; j++) {
        int k = t + 256 * j;
        if (k >= F_CELLS) continue;
        int lx = k % F_STRIDE;
        int lz = k / F_STRIDE;
        ivec2 xy = fOrigin + ivec2(lx, lz);
        bool inside = all(greaterThanEqual(xy, ivec2(0))) && all(lessThan(xy, ivec2(width, height)));
        uint i = inside ? P(uint(xy.y) * width + uint(xy.x)) : 0xffffffffu;
        if (i == 0xffffffffu || (terrainFlags(i) & 0x01000000u) == 0u) {
            s_bNew[k] = -1.0;
        } else {
            vec4 staged = dyn_out[i].s1; // x=bNew, y=theta, z=bOld, w=soilThick
            s_elev[k] = terrainHeight(i);
            s_regolith[k] = terrainSoil(i);
            s_thick[k] = staged.w;
            s_bNew[k] = staged.x;
            s_theta[k] = staged.y;
            s_bOld[k] = staged.z;
            if (staged.x > 0.0 || staged.z > 0.0) anyAct = true;
        }
    }
    if (anyAct) atomicOr(s_anyMobile, 1u);
    barrier();

    int flk = (int(gl_LocalInvocationID.y) + 1) * F_STRIDE + (int(gl_LocalInvocationID.x) + 1);
    float bNewI = s_bNew[flk];
    if (bNewI < 0.0) return;

    float Di = s_thick[flk];
    float cap = thetaE * Di;

    if (s_anyMobile == 0u) {
        if (substepIdx == 0u) {
            ivec2 ixy = tileBase + ivec2(gl_LocalInvocationID.xy);
            uint interiorIdx = P(uint(ixy.y) * width + uint(ixy.x));
            vec4 dIn = dyn_in[interiorIdx].s0;
            vec4 water = vec4(dIn.y, dIn.z, 0.0, 0.0);
            if (water.x > cap) {
                water = balance(water, cap, 0.0);
            }
            dyn_out[interiorIdx].s0 = water;
        }
        return;
    }

    float ei = s_elev[flk];
    float ri = s_regolith[flk];
    float thI = s_theta[flk];
    float bOldI = s_bOld[flk];

    precise vec2 fx = applyFace(ei, ri, Di, bOldI, bNewI, thI, flk - 1, alpha)
                    + applyFace(ei, ri, Di, bOldI, bNewI, thI, flk + 1, alpha);
    precise vec2 fz = applyFace(ei, ri, Di, bOldI, bNewI, thI, flk - F_STRIDE, alpha)
                    + applyFace(ei, ri, Di, bOldI, bNewI, thI, flk + F_STRIDE, alpha);
    precise vec2 tot = fx + fz;

    if (substepIdx > 0u && tot.x == 0.0 && tot.y == 0.0) return;

    ivec2 ixy = tileBase + ivec2(gl_LocalInvocationID.xy);
    uint interiorIdx = P(uint(ixy.y) * width + uint(ixy.x));
    vec4 water;
    if (substepIdx == 0u) {
        vec4 dIn = dyn_in[interiorIdx].s0;
        water = vec4(dIn.y, dIn.z, 0.0, 0.0);
    } else {
        water = dyn_out[interiorIdx].s0;
    }

    float rawW = (water.x + water.z) + tot.x;
    if (isnan(rawW) || isinf(rawW) || isnan(tot.y) || isinf(tot.y) || rawW < -1e-5) {
        atomicOr(invalid, 1u);
    }

    water = balance(water, cap, tot.x);
    addStore(water.y, water.w, tot.y);
    if (water.x < 0.0) {
        water.x = 0.0;
        water.z = 0.0;
    }
    dyn_out[interiorIdx].s0 = water;
}

#endif
