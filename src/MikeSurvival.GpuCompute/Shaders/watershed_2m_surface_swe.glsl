#version 450
// Six-level (0.5..16 m) Compact AMR + Synchronized 5-Clock LTS surface-water solver.
// Phases (selected via #define ROUTING_PHASE):
//   0 : 1-thread GPU clock / wave-refinement check + bedload epoch/indirect prep
//   1 : Predict (face momentum predictor + dry-frontier probe)
//   2 : Outlet volume credit into BufDyn[curr].lossAccum (@loss_ledger on binding 2)
//   3 : Resist (isotropic 2D vector Manning + rock frontal-area drag)
//   4 : DonorLimit + awake L0 grain Shields stress excess
//   5 : Continuity + open-outlet loss + per-2m Green-Ampt infiltration + bedload enrollment + wave check
//   6 : Race-free L0/L1 parent Green-Ampt soil + outlet ledger reduction
//   7 : SyncToDyn (syncFlags=0: sync to BufDyn[curr] & tile_active; syncFlags=1: race-free dry retirement)

#if ROUTING_PHASE == 0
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

struct Outlet {
    uint idx;
    float volume;
    float momentum;
    float sediment_m3;
    vec2 boundary[16];
};

layout(set = 0, binding = 1, std430) buffer DynInBuf                  { DynCell dyn_in[]; };
#if ROUTING_PHASE == 2
#define LOSS_BINDING 2
// @loss_ledger
#else
layout(set = 0, binding = 2, std430) readonly buffer Retired          { DynCell prior[]; };
#endif
layout(set = 0, binding = 3, std430) buffer SweParamsBuf              { SweAmrParams params; };
#define PAGE_WIDTH params.width
#define PAGE_BINDING 4
// @watershed_pages
layout(set = 0, binding = 5, std430) buffer MouthOutflowBuf           { Outlet mouth[]; };
layout(set = 0, binding = 6, std430) readonly buffer Profiles         { uint profile[]; };
layout(set = 0, binding = 7, std430) readonly buffer Bed              { uint bedWords[]; };
layout(set = 0, binding = 8, std430) buffer CellsBuf                  { Cell cells[]; };
layout(set = 0, binding = 9, std430) buffer DirBuf                    { uint dir[]; };
layout(set = 0, binding = 10, std430) buffer FluxAccumBuf             { float fluxAccum[]; };
layout(set = 0, binding = 11, std430) readonly buffer HaloBuf         { uint haloLists[]; };
layout(set = 0, binding = 12, std430) readonly buffer FineParentsBuf  { uint fineParents[]; };
layout(set = 0, binding = 13, std430) buffer ParentWorkBuf            { ParentWork parentWork[]; };
layout(set = 0, binding = 14, std430) buffer ControlBuf               { AmrControl ctrl; };
layout(set = 0, binding = 15, std430) buffer BedDonorBuf              { uint bedDonorList[]; };
layout(set = 0, binding = 16, std430) buffer BedGatherBuf             { uint bedGatherList[]; };
layout(set = 0, binding = 17, std430) buffer BedStampBuf              { uvec2 bedStamps[]; };
layout(set = 0, binding = 18, std430) buffer TileFlagsBuf             { uint tile_active[]; };
layout(set = 0, binding = 19, std430) readonly buffer ReclassParentsBuf { uint reclassParents[]; };
layout(set = 0, binding = 20, std430) readonly buffer ReclassControlBuf { ReclassControl rctrl; };

layout(push_constant) uniform SwePush {
    uint maxK;            // 0..4 (active LTS clock ceiling for current tick)
    uint tickIndex;       // host substep counter within current exchange window
    uint syncFlags;       // Phase 0: bit 0 = synchronized boundary; Phase 7: bit 0 = retire dry pass
    uint effectiveMaxClk; // 0 = uniform clock, else 1..4
};

#if ROUTING_PHASE == 2
void main() {
    uint f = flatGlobalId1D();
    if (f < uint(mouth.length()) && mouth[f].volume > 0.0) {
        uint a = P(mouth[f].idx);
        if (a != 0xffffffffu) {
            dyn_in[a].s1.w = accumulateLoss(a, dyn_in[a].s1.w, mouth[f].volume / (params.dx * params.dx));
        }
    }
}
#else

const uint WALL_IDX = 0xffffffffu;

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

// O(1) spatial + clock lookup via packed P_xz directory (26+3+3 encoding).
uint cellAt(int fx, int fz, out uint lvl, out uint clk) {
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
    uint entry = dir[pi];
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

// Zero-lookup same-parent fast path for L0 (75% of cardinal faces) and L1 (50% of cardinal faces).
uint cellAtNear(uint selfId, int selfFx, int selfFz, uint selfL, uint selfClk,
                int fx, int fz, out uint lvl, out uint clk) {
    if (selfL <= 1u && (((uint(fx) ^ uint(selfFx)) | (uint(fz) ^ uint(selfFz))) < 4u)) {
        lvl = selfL;
        clk = selfClk;
        if (selfL == 0u) {
            return uint(int(selfId) + (fx - selfFx) + ((fz - selfFz) << 2));
        }
        uint selfOff = (uint(selfFz) & 2u) | ((uint(selfFx) & 2u) >> 1u);
        uint nbOff   = (uint(fz) & 2u) | ((uint(fx) & 2u) >> 1u);
        return (selfId - selfOff) + nbOff;
    }
    return cellAt(fx, fz, lvl, clk);
}

float faceDt(uint cA, uint cB) {
    return (effectiveMaxClk == 0u) ? params.dt_sec : dtForClock(params.dt_sec, min(cA, cB));
}

uint resolveCell(uint gid, out bool isHalo) {
    if (effectiveMaxClk == 0u) {
        isHalo = false;
        if (gid >= ctrl.activeCells) return 0u;
        return gid + 1u;
    }
    uint nAwake = ctrl.clockEnd[maxK];
    if (gid < nAwake) {
        isHalo = false;
        return gid + 1u;
    }
    if (maxK >= 4u) {
        isHalo = false;
        return 0u;
    }
    uint haloIdx = gid - nAwake;
    if (haloIdx >= ctrl.haloCount[maxK]) {
        isHalo = false;
        return 0u;
    }
    isHalo = true;
    return haloLists[ctrl.haloStart[maxK] + haloIdx];
}

float getFlux(uint id, uint comp) {
    return uintBitsToFloat(cells[id].flux[comp]);
}

float readFaceAtomic(uint id, uint comp) {
    if (comp == 0u) return uintBitsToFloat(atomicOr(cells[id].flux.x, 0u));
    if (comp == 1u) return uintBitsToFloat(atomicOr(cells[id].flux.y, 0u));
    if (comp == 2u) return uintBitsToFloat(atomicOr(cells[id].flux.z, 0u));
    return uintBitsToFloat(atomicOr(cells[id].flux.w, 0u));
}

void writeFaceAtomic(uint id, uint comp, float v) {
    uint bits = floatBitsToUint(v);
    if (comp == 0u) atomicExchange(cells[id].flux.x, bits);
    else if (comp == 1u) atomicExchange(cells[id].flux.y, bits);
    else if (comp == 2u) atomicExchange(cells[id].flux.z, bits);
    else atomicExchange(cells[id].flux.w, bits);
}

void addSoilKahan(uint pi, float addDepth) {
    ParentWork pw = parentWork[pi];
    precise vec2 inc = vec2(addDepth) - pw.soil.zw;
    precise vec2 cur = pw.soil.xy;
    precise vec2 upd = cur + inc;
    precise vec2 cerr = (upd - cur) - inc;
    pw.soil = vec4(upd, cerr);
    parentWork[pi] = pw;
}

#if ROUTING_PHASE == 1 || ROUTING_PHASE == 3 || ROUTING_PHASE == 4
float sampleTanNeighbor(int nx, int nz, int coarseSpan, uint coarseLvl, bool tangX, out float zOut, out float hOut) {
    uint lvl0, c0;
    uint n0 = cellAt(nx, nz, lvl0, c0);
    if (n0 == 0u) { zOut = 0.0; hOut = 0.0; return 0.0; }
    float wCoarse = 0.5 * float(coarseSpan);
    float wNb = cellWidthM(lvl0);
    if (lvl0 >= coarseLvl) {
        hOut = cells[n0].geom.y;
        if (hOut <= 0.0) { zOut = 0.0; return 0.0; }
        zOut = cells[n0].geom.x;
        return 0.5 * (wCoarse + wNb);
    }
    int halfSpan = coarseSpan >> 1;
    uint lvl1, c1;
    uint n1 = tangX ? cellAt(nx, nz + halfSpan, lvl1, c1) : cellAt(nx + halfSpan, nz, lvl1, c1);
    float h0 = cells[n0].geom.y;
    if (n1 == 0u || h0 <= 0.0) { zOut = 0.0; hOut = 0.0; return 0.0; }
    float h1 = cells[n1].geom.y;
    if (h1 <= 0.0) { zOut = 0.0; hOut = 0.0; return 0.0; }
    zOut = 0.5 * (cells[n0].geom.x + cells[n1].geom.x);
    hOut = 0.5 * (h0 + h1);
    return 0.5 * (wCoarse + wNb);
}

// Minmod-limited tangential projection of coarse cell cId (level fineL+1) onto
// fine cell (fx, fz, level fineL) across a 2:1 mixed face.
// Preserves exact lake-at-rest (sEta = 0) and exact uniform planar slopes (zProj = zFine).
void projectCoarseMixed(uint cId, int fx, int fz, uint fineL, bool faceNormalX, out float zProj, out float hProj) {
    float zC = cells[cId].geom.x;
    float hC = cells[cId].geom.y;
    zProj = zC;
    hProj = hC;
    if (hC <= 0.0) return;

    uvec4 cMeta = cells[cId].meta;
    int cx = int(unpackFx(cMeta.x));
    int cz = int(unpackFz(cMeta.x));
    uint cL = fineL + 1u;
    int fSpan = int(1u << fineL);
    int cSpan = fSpan << 1;
    float fW = 0.5 * float(fSpan);

    bool tangX = !faceNormalX;
    float offset = tangX
        ? ((fx == cx) ? (-0.5 * fW) : (0.5 * fW))
        : ((fz == cz) ? (-0.5 * fW) : (0.5 * fW));

    float zM, hM, zP, hP;
    float dM = tangX
        ? sampleTanNeighbor(cx - 1, cz, cSpan, cL, true, zM, hM)
        : sampleTanNeighbor(cx, cz - 1, cSpan, cL, false, zM, hM);
    if (dM <= 0.0) return;

    float dP = tangX
        ? sampleTanNeighbor(cx + cSpan, cz, cSpan, cL, true, zP, hP)
        : sampleTanNeighbor(cx, cz + cSpan, cSpan, cL, false, zP, hP);
    if (dP <= 0.0) return;

    float etaC = zC + hC;
    float dzM = (zC - zM) / dM;
    float dzP = (zP - zC) / dP;
    float sZ = 0.5 * (sign(dzM) + sign(dzP)) * min(abs(dzM), abs(dzP));

    float detaM = (etaC - (zM + hM)) / dM;
    float detaP = ((zP + hP) - etaC) / dP;
    float sEta = 0.5 * (sign(detaM) + sign(detaP)) * min(abs(detaM), abs(detaP));

    float zCand = zC + offset * sZ;
    float etaCand = etaC + offset * sEta;
    if (etaCand > zCand) {
        zProj = zCand;
        hProj = etaCand - zCand;
    }
}
#endif

// ============================================================================
// PHASE 0: 1-thread GPU clock / wave-refinement check + bedload indirect reset
// ============================================================================
#if ROUTING_PHASE == 0
void main() {
    ctrl.bedEpoch += 1u;
    ctrl.bedDonorCount = 0u;
    ctrl.bedGatherCount = 0u;
    ctrl.bedRequests = 0u;
    ctrl.bedSlotsUsed = bedWords[3u * storageCount];
    uint donorWgY = max(1u, (((params.cellCount + 7u) / 8u) + 65534u) / 65535u);
    uint gatherWgY = max(1u, (((params.cellCount + 127u) / 128u) + 65534u) / 65535u);
    ctrl.bedDonorDisp = uvec4(0u, donorWgY, 1u, 0u);
    ctrl.bedGatherDisp = uvec4(0u, gatherWgY, 1u, 0u);

    if (ctrl.newPeak != 0u) {
        atomicMax(ctrl.deepestBits, ctrl.newPeak);
        ctrl.newPeak = 0u;
    }

    bool isSynced = ((syncFlags & 1u) != 0u)
        || (effectiveMaxClk == 0u)
        || (ctrl.clockEnd[0] == ctrl.activeCells);

    if (isSynced && ctrl.deepestBits != 0u) {
        float depth = uintBitsToFloat(ctrl.deepestBits);
        float interval = params.nominalDt;
        uint denominator = params.nominalTicks;
        float dl = 0.25 * params.dx;
        while (2.0 * params.gravity * depth * interval * interval >= dl * dl) {
            if (denominator > 0x3fffffffu) {
                denominator = 0xffffffffu;
                break;
            }
            interval *= 0.5;
            denominator *= 2u;
        }
        if (denominator > ctrl.ticks && ctrl.ticks > 0u) {
            uint factor = denominator / ctrl.ticks;
            ctrl.tickOffset += (tickIndex + ctrl.tickOffset) * (factor - 1u);
            ctrl.ticks = denominator;
            params.dt_sec = interval;
        }
    }
}
#endif

// ============================================================================
// PHASE 1: Unified 6-level + Sync LTS face momentum predictor
// ============================================================================
#if ROUTING_PHASE == 1
float predictFace(float zL, float hL, float zR, float hR, float priorQ, float dist, float dtF) {
    if (hL <= 0.0 && hR <= 0.0) return 0.0;
    float dz;
    float hf = faceDepthHydro(zL, hL, zR, hR, dz);
    if (hf <= 0.0) return 0.0;
    float force = priorQ + params.gravity * hf * dtF * ((dz + (hL - hR)) / dist);
    if (force > 0.0) return hL > max(0.0, -dz) ? force : 0.0;
    return hR > max(0.0, dz) ? force : 0.0;
}

void checkDryFrontier(int fx, int fz, float zA, float hA) {
    if (hA <= 0.0) return;
    int maxFx = int(params.width * 4u);
    int maxFz = int(params.height * 4u);
    if (fx < 0 || fz < 0 || fx >= maxFx || fz >= maxFz) return;
    uint nbPi = P_xz(uint(fx) >> 2u, uint(fz) >> 2u);
    if (nbPi == WALL_IDX || (terrainFlags(nbPi) & 0x01000000u) == 0u) return;
    bool hasRelief = (profile[0] != 0u) && ((profile[1u + 2u * (nbPi >> 5u)] & (1u << (nbPi & 31u))) != 0u);
    if (!hasRelief) {
        float elevNb = terrainHeight(nbPi) - params.datumMeters;
        if (zA + hA < 0.5 * (zA + elevNb)) return;
    }
    atomicAdd(ctrl.dryFrontierHits, 1u);
}

void main() {
    uint gid = flatGlobalId1D();
    bool isHalo;
    uint id = resolveCell(gid, isHalo);
    if (id == 0u) return;

    uvec4 mt = cells[id].meta;
    int fx = int(unpackFx(mt.x));
    int fz = int(unpackFz(mt.x));
    uint L = cellLevel(mt.z);
    uint myClk = (effectiveMaxClk == 0u) ? 0u : cellClock(mt.z);
    int span = int(1u << L);
    float w = 0.5 * float(span);

    float zA = cells[id].geom.x;
    float hA = cells[id].geom.y;
    uvec4 fl = cells[id].flux;

    // 1. East face (owned if nbE exists and lvlE >= L)
    float pQxE = uintBitsToFloat(fl.x);
    uint lvlE, cE;
    uint nbE = cellAtNear(id, fx, fz, L, myClk, fx + span, fz, lvlE, cE);
    if (nbE != 0u && lvlE >= L) {
        if (!isHalo || cE <= maxK) {
            float dist = (lvlE == L) ? w : (1.5 * w);
            float zE = cells[nbE].geom.x;
            float hE = cells[nbE].geom.y;
            if (lvlE > L) projectCoarseMixed(nbE, fx, fz, L, true, zE, hE);
            pQxE = predictFace(zA, hA, zE, hE, uintBitsToFloat(fl.x), dist, faceDt(myClk, cE));
        }
    } else if (!isHalo) {
        pQxE = 0.0;
        if (nbE == 0u) checkDryFrontier(fx + span, fz, zA, hA);
    }

    // 2. South face (owned if nbS exists and lvlS >= L)
    float pQzS = uintBitsToFloat(fl.y);
    uint lvlS, cS;
    uint nbS = cellAtNear(id, fx, fz, L, myClk, fx, fz + span, lvlS, cS);
    if (nbS != 0u && lvlS >= L) {
        if (!isHalo || cS <= maxK) {
            float dist = (lvlS == L) ? w : (1.5 * w);
            float zS = cells[nbS].geom.x;
            float hS = cells[nbS].geom.y;
            if (lvlS > L) projectCoarseMixed(nbS, fx, fz, L, false, zS, hS);
            pQzS = predictFace(zA, hA, zS, hS, uintBitsToFloat(fl.y), dist, faceDt(myClk, cS));
        }
    } else if (!isHalo) {
        pQzS = 0.0;
        if (nbS == 0u) checkDryFrontier(fx, fz + span, zA, hA);
    }

    // 3. West mixed face (owned ONLY if nbW is 1 level coarser: lvlW == L + 1)
    float pQW = uintBitsToFloat(fl.z);
    uint lvlW, cW;
    uint nbW = cellAtNear(id, fx, fz, L, myClk, fx - 1, fz, lvlW, cW);
    if (nbW != 0u && lvlW == L + 1u) {
        if (!isHalo || cW <= maxK) {
            float dist = 1.5 * w;
            float zW, hW;
            projectCoarseMixed(nbW, fx, fz, L, true, zW, hW);
            pQW = predictFace(zW, hW, zA, hA, uintBitsToFloat(fl.z), dist, faceDt(myClk, cW));
        }
    } else if (!isHalo) {
        pQW = 0.0;
        if (nbW == 0u) checkDryFrontier(fx - 1, fz, zA, hA);
    }

    // 4. North mixed face (owned ONLY if nbN is 1 level coarser: lvlN == L + 1)
    float pQN = uintBitsToFloat(fl.w);
    uint lvlN, cN;
    uint nbN = cellAtNear(id, fx, fz, L, myClk, fx, fz - 1, lvlN, cN);
    if (nbN != 0u && lvlN == L + 1u) {
        if (!isHalo || cN <= maxK) {
            float dist = 1.5 * w;
            float zN, hN;
            projectCoarseMixed(nbN, fx, fz, L, false, zN, hN);
            pQN = predictFace(zN, hN, zA, hA, uintBitsToFloat(fl.w), dist, faceDt(myClk, cN));
        }
    } else if (!isHalo) {
        pQN = 0.0;
        if (nbN == 0u) checkDryFrontier(fx, fz - 1, zA, hA);
    }

    vec4 newPred = vec4(pQxE, pQzS, pQW, pQN);
    if (cells[id].pred != newPred) {
        cells[id].pred = newPred;
    }
}
#endif

// ============================================================================
// PHASE 3: Unified 6-level + Sync LTS isotropic 2D vector Manning + rock drag
// ============================================================================
#if ROUTING_PHASE == 3
float activePredOrFlux(uint owner, uint comp, uint cA, uint cB) {
    if (effectiveMaxClk == 0u || min(cA, cB) <= maxK) {
        return cells[owner].pred[comp];
    }
    return getFlux(owner, comp);
}

float cellPredWest(uint cid, int cx, int cz, uint Lc, int sc, uint cSelf) {
    uint l0, cn0;
    uint n0 = cellAtNear(cid, cx, cz, Lc, cSelf, cx - 1, cz, l0, cn0);
    if (n0 == 0u) return 0.0;
    if (l0 == Lc) return activePredOrFlux(n0, 0u, cSelf, cn0);
    if (l0 == Lc + 1u) return activePredOrFlux(cid, 2u, cSelf, cn0);
    uint l1, cn1;
    uint n1 = cellAt(cx - 1, cz + (sc >> 1), l1, cn1);
    float f0 = activePredOrFlux(n0, 0u, cSelf, cn0);
    float f1 = (n1 != 0u) ? activePredOrFlux(n1, 0u, cSelf, cn1) : 0.0;
    return 0.5 * (f0 + f1);
}

float cellPredEast(uint cid, int cx, int cz, uint Lc, int sc, uint cSelf) {
    uint l0, cn0;
    uint n0 = cellAtNear(cid, cx, cz, Lc, cSelf, cx + sc, cz, l0, cn0);
    if (n0 == 0u) return 0.0;
    if (l0 >= Lc) return activePredOrFlux(cid, 0u, cSelf, cn0);
    uint l1, cn1;
    uint n1 = cellAt(cx + sc, cz + (sc >> 1), l1, cn1);
    float f0 = activePredOrFlux(n0, 2u, cSelf, cn0);
    float f1 = (n1 != 0u) ? activePredOrFlux(n1, 2u, cSelf, cn1) : 0.0;
    return 0.5 * (f0 + f1);
}

float cellPredNorth(uint cid, int cx, int cz, uint Lc, int sc, uint cSelf) {
    uint l0, cn0;
    uint n0 = cellAtNear(cid, cx, cz, Lc, cSelf, cx, cz - 1, l0, cn0);
    if (n0 == 0u) return 0.0;
    if (l0 == Lc) return activePredOrFlux(n0, 1u, cSelf, cn0);
    if (l0 == Lc + 1u) return activePredOrFlux(cid, 3u, cSelf, cn0);
    uint l1, cn1;
    uint n1 = cellAt(cx + (sc >> 1), cz - 1, l1, cn1);
    float f0 = activePredOrFlux(n0, 1u, cSelf, cn0);
    float f1 = (n1 != 0u) ? activePredOrFlux(n1, 1u, cSelf, cn1) : 0.0;
    return 0.5 * (f0 + f1);
}

float cellPredSouth(uint cid, int cx, int cz, uint Lc, int sc, uint cSelf) {
    uint l0, cn0;
    uint n0 = cellAtNear(cid, cx, cz, Lc, cSelf, cx, cz + sc, l0, cn0);
    if (n0 == 0u) return 0.0;
    if (l0 >= Lc) return activePredOrFlux(cid, 1u, cSelf, cn0);
    uint l1, cn1;
    uint n1 = cellAt(cx + (sc >> 1), cz + sc, l1, cn1);
    float f0 = activePredOrFlux(n0, 3u, cSelf, cn0);
    float f1 = (n1 != 0u) ? activePredOrFlux(n1, 3u, cSelf, cn1) : 0.0;
    return 0.5 * (f0 + f1);
}

float cellCenterPredZ(uint cid, uint cSelf) {
    uvec4 cm = cells[cid].meta;
    int cx = int(unpackFx(cm.x));
    int cz = int(unpackFz(cm.x));
    uint Lc = cellLevel(cm.z);
    int sc = int(1u << Lc);
    return 0.5 * (cellPredNorth(cid, cx, cz, Lc, sc, cSelf) + cellPredSouth(cid, cx, cz, Lc, sc, cSelf));
}

float cellCenterPredX(uint cid, uint cSelf) {
    uvec4 cm = cells[cid].meta;
    int cx = int(unpackFx(cm.x));
    int cz = int(unpackFz(cm.x));
    uint Lc = cellLevel(cm.z);
    int sc = int(1u << Lc);
    return 0.5 * (cellPredWest(cid, cx, cz, Lc, sc, cSelf) + cellPredEast(cid, cx, cz, Lc, sc, cSelf));
}

float resistFace(float zL, float hL, float zR, float hR, float force, float transverse, float dtF, uint rockA, uint rockB) {
    if (force == 0.0) return 0.0;
    float dz;
    float hf = faceDepthHydro(zL, hL, zR, hR, dz);
    float power = pow(hf, 7.0 / 3.0);
    if (power <= 0.0) return 0.0;
    float drag = params.gravity * dtF * params.manning_n * params.manning_n;
    if ((rockA | rockB) != 0u) {
        float area = frontalArea(rockA, hf) + frontalArea(rockB, hf);
        drag += 0.25 * dtF * area * power / (params.dx * params.dx * hf * hf);
    }
    float norm = length(vec2(force, transverse));
    float root = sqrt(power);
    return 2.0 * force * root / (root + sqrt(power + 4.0 * drag * norm));
}

void main() {
    uint gid = flatGlobalId1D();
    bool isHalo;
    uint id = resolveCell(gid, isHalo);
    if (id == 0u) return;

    uvec4 mt = cells[id].meta;
    int fx = int(unpackFx(mt.x));
    int fz = int(unpackFz(mt.x));
    uint L = cellLevel(mt.z);
    uint myClk = (effectiveMaxClk == 0u) ? 0u : cellClock(mt.z);
    uint rockA = cellRockCode(mt.z);
    int span = int(1u << L);

    float zA = cells[id].geom.x;
    float hA = cells[id].geom.y;
    vec4 pr = cells[id].pred;

    float cZ_A = 0.0;
    float cX_A = 0.0;
    bool haveCZ = false;
    bool haveCX = false;

    if (!isHalo) {
        float qxE = 0.0;
        if (pr.x != 0.0) {
            uint lvlE, cE;
            uint nbE = cellAtNear(id, fx, fz, L, myClk, fx + span, fz, lvlE, cE);
            if (nbE != 0u && lvlE >= L) {
                cZ_A = 0.5 * (cellPredNorth(id, fx, fz, L, span, myClk) + cellPredSouth(id, fx, fz, L, span, myClk));
                haveCZ = true;
                float tr = 0.5 * (cZ_A + cellCenterPredZ(nbE, cE));
                uint rockE = cellRockCode(cells[nbE].meta.z);
                float zE = cells[nbE].geom.x;
                float hE = cells[nbE].geom.y;
                if (lvlE > L) projectCoarseMixed(nbE, fx, fz, L, true, zE, hE);
                qxE = resistFace(zA, hA, zE, hE, pr.x, tr, faceDt(myClk, cE), rockA, rockE);
            }
        }

        float qzS = 0.0;
        if (pr.y != 0.0) {
            uint lvlS, cS;
            uint nbS = cellAtNear(id, fx, fz, L, myClk, fx, fz + span, lvlS, cS);
            if (nbS != 0u && lvlS >= L) {
                cX_A = 0.5 * (cellPredWest(id, fx, fz, L, span, myClk) + cellPredEast(id, fx, fz, L, span, myClk));
                haveCX = true;
                float tr = 0.5 * (cX_A + cellCenterPredX(nbS, cS));
                uint rockS = cellRockCode(cells[nbS].meta.z);
                float zS = cells[nbS].geom.x;
                float hS = cells[nbS].geom.y;
                if (lvlS > L) projectCoarseMixed(nbS, fx, fz, L, false, zS, hS);
                qzS = resistFace(zA, hA, zS, hS, pr.y, tr, faceDt(myClk, cS), rockA, rockS);
            }
        }

        float qW = 0.0;
        if (pr.z != 0.0) {
            uint lvlW, cW;
            uint nbW = cellAtNear(id, fx, fz, L, myClk, fx - 1, fz, lvlW, cW);
            if (nbW != 0u && lvlW == L + 1u) {
                if (!haveCZ) { cZ_A = 0.5 * (cellPredNorth(id, fx, fz, L, span, myClk) + cellPredSouth(id, fx, fz, L, span, myClk)); haveCZ = true; }
                float tr = 0.5 * (cellCenterPredZ(nbW, cW) + cZ_A);
                uint rockW = cellRockCode(cells[nbW].meta.z);
                float zW, hW;
                projectCoarseMixed(nbW, fx, fz, L, true, zW, hW);
                qW = resistFace(zW, hW, zA, hA, pr.z, tr, faceDt(myClk, cW), rockW, rockA);
            }
        }

        float qN = 0.0;
        if (pr.w != 0.0) {
            uint lvlN, cN;
            uint nbN = cellAtNear(id, fx, fz, L, myClk, fx, fz - 1, lvlN, cN);
            if (nbN != 0u && lvlN == L + 1u) {
                if (!haveCX) { cX_A = 0.5 * (cellPredWest(id, fx, fz, L, span, myClk) + cellPredEast(id, fx, fz, L, span, myClk)); haveCX = true; }
                float tr = 0.5 * (cellCenterPredX(nbN, cN) + cX_A);
                uint rockN = cellRockCode(cells[nbN].meta.z);
                float zN, hN;
                projectCoarseMixed(nbN, fx, fz, L, false, zN, hN);
                qN = resistFace(zN, hN, zA, hA, pr.w, tr, faceDt(myClk, cN), rockN, rockA);
            }
        }

        uvec4 newFlux = uvec4(
            floatBitsToUint(qxE),
            floatBitsToUint(qzS),
            floatBitsToUint(qW),
            floatBitsToUint(qN));
        if (cells[id].flux != newFlux) {
            cells[id].flux = newFlux;
        }
        return;
    }

    uint lvlE, cE;
    uint nbE = cellAtNear(id, fx, fz, L, myClk, fx + span, fz, lvlE, cE);
    if (nbE != 0u && lvlE >= L && cE <= maxK) {
        float qxE = 0.0;
        if (pr.x != 0.0) {
            cZ_A = 0.5 * (cellPredNorth(id, fx, fz, L, span, myClk) + cellPredSouth(id, fx, fz, L, span, myClk));
            haveCZ = true;
            float tr = 0.5 * (cZ_A + cellCenterPredZ(nbE, cE));
            uint rockE = cellRockCode(cells[nbE].meta.z);
            float zE = cells[nbE].geom.x;
            float hE = cells[nbE].geom.y;
            if (lvlE > L) projectCoarseMixed(nbE, fx, fz, L, true, zE, hE);
            qxE = resistFace(zA, hA, zE, hE, pr.x, tr, faceDt(myClk, cE), rockA, rockE);
        }
        uint bE = floatBitsToUint(qxE);
        if (cells[id].flux.x != bE) cells[id].flux.x = bE;
    }

    uint lvlS, cS;
    uint nbS = cellAtNear(id, fx, fz, L, myClk, fx, fz + span, lvlS, cS);
    if (nbS != 0u && lvlS >= L && cS <= maxK) {
        float qzS = 0.0;
        if (pr.y != 0.0) {
            cX_A = 0.5 * (cellPredWest(id, fx, fz, L, span, myClk) + cellPredEast(id, fx, fz, L, span, myClk));
            haveCX = true;
            float tr = 0.5 * (cX_A + cellCenterPredX(nbS, cS));
            uint rockS = cellRockCode(cells[nbS].meta.z);
            float zS = cells[nbS].geom.x;
            float hS = cells[nbS].geom.y;
            if (lvlS > L) projectCoarseMixed(nbS, fx, fz, L, false, zS, hS);
            qzS = resistFace(zA, hA, zS, hS, pr.y, tr, faceDt(myClk, cS), rockA, rockS);
        }
        uint bS = floatBitsToUint(qzS);
        if (cells[id].flux.y != bS) cells[id].flux.y = bS;
    }

    uint lvlW, cW;
    uint nbW = cellAtNear(id, fx, fz, L, myClk, fx - 1, fz, lvlW, cW);
    if (nbW != 0u && lvlW == L + 1u && cW <= maxK) {
        float qW = 0.0;
        if (pr.z != 0.0) {
            if (!haveCZ) { cZ_A = 0.5 * (cellPredNorth(id, fx, fz, L, span, myClk) + cellPredSouth(id, fx, fz, L, span, myClk)); haveCZ = true; }
            float tr = 0.5 * (cellCenterPredZ(nbW, cW) + cZ_A);
            uint rockW = cellRockCode(cells[nbW].meta.z);
            float zW, hW;
            projectCoarseMixed(nbW, fx, fz, L, true, zW, hW);
            qW = resistFace(zW, hW, zA, hA, pr.z, tr, faceDt(myClk, cW), rockW, rockA);
        }
        uint bW = floatBitsToUint(qW);
        if (cells[id].flux.z != bW) cells[id].flux.z = bW;
    }

    uint lvlN, cN;
    uint nbN = cellAtNear(id, fx, fz, L, myClk, fx, fz - 1, lvlN, cN);
    if (nbN != 0u && lvlN == L + 1u && cN <= maxK) {
        float qN = 0.0;
        if (pr.w != 0.0) {
            if (!haveCX) { cX_A = 0.5 * (cellPredWest(id, fx, fz, L, span, myClk) + cellPredEast(id, fx, fz, L, span, myClk)); haveCX = true; }
            float tr = 0.5 * (cellCenterPredX(nbN, cN) + cX_A);
            uint rockN = cellRockCode(cells[nbN].meta.z);
            float zN, hN;
            projectCoarseMixed(nbN, fx, fz, L, false, zN, hN);
            qN = resistFace(zN, hN, zA, hA, pr.w, tr, faceDt(myClk, cN), rockN, rockA);
        }
        uint bN = floatBitsToUint(qN);
        if (cells[id].flux.w != bN) cells[id].flux.w = bN;
    }
}
#endif

// ============================================================================
// PHASE 4: Unified 6-level + Sync LTS donor volume limiting + L0 Shields stress
// ============================================================================
#if ROUTING_PHASE == 4
float tractionFace(float qOut, float zA, float hA, float zB, float hB) {
    float dz;
    float hf = faceDepthHydro(zA, hA, zB, hB, dz);
    if (hf <= 0.0) return 0.0;
    float v = qOut / hf;
    return v * v / pow(hf, 1.0 / 3.0);
}

void main() {
    uint gid = flatGlobalId1D();
    bool isHalo;
    uint id = resolveCell(gid, isHalo);
    if (id == 0u) return;

    vec4 gA = cells[id].geom;
    if (!isHalo && gA.w != 0.0) cells[id].geom.w = 0.0;
    float hA = gA.y;
    if (hA <= 0.0) return;

    uvec4 mt = cells[id].meta;
    int fx = int(unpackFx(mt.x));
    int fz = int(unpackFz(mt.x));
    uint L = cellLevel(mt.z);
    uint myClk = (effectiveMaxClk == 0u) ? 0u : cellClock(mt.z);
    int span = int(1u << L);
    int halfSpan = span >> 1;
    float w = 0.5 * float(span);

    // East side
    uint lvlE0, cE0;
    uint nbE0 = cellAtNear(id, fx, fz, L, myClk, fx + span, fz, lvlE0, cE0);
    uint nbE1 = 0u;
    float outE0 = 0.0, outE1 = 0.0;
    float dtE0 = 0.0, dtE1 = 0.0;
    bool eSplit = false;
    if (nbE0 != 0u) {
        if (lvlE0 >= L) {
            if (!isHalo || cE0 <= maxK) {
                outE0 = max(readFaceAtomic(id, 0u), 0.0);
                dtE0 = faceDt(myClk, cE0);
            }
        } else {
            eSplit = true;
            if (!isHalo || cE0 <= maxK) {
                outE0 = max(readFaceAtomic(nbE0, 2u), 0.0);
                dtE0 = faceDt(myClk, cE0);
            }
            uint lvlE1, cE1;
            nbE1 = cellAt(fx + span, fz + halfSpan, lvlE1, cE1);
            if (nbE1 != 0u && (!isHalo || cE1 <= maxK)) {
                outE1 = max(readFaceAtomic(nbE1, 2u), 0.0);
                dtE1 = faceDt(myClk, cE1);
            }
        }
    }

    // West side
    uint lvlW0, cW0;
    uint nbW0 = cellAtNear(id, fx, fz, L, myClk, fx - 1, fz, lvlW0, cW0);
    uint nbW1 = 0u;
    float outW0 = 0.0, outW1 = 0.0;
    float dtW0 = 0.0, dtW1 = 0.0;
    bool wSplit = false;
    if (nbW0 != 0u) {
        if (lvlW0 == L) {
            if (!isHalo || cW0 <= maxK) {
                outW0 = max(-readFaceAtomic(nbW0, 0u), 0.0);
                dtW0 = faceDt(myClk, cW0);
            }
        } else if (lvlW0 == L + 1u) {
            if (!isHalo || cW0 <= maxK) {
                outW0 = max(-readFaceAtomic(id, 2u), 0.0);
                dtW0 = faceDt(myClk, cW0);
            }
        } else {
            wSplit = true;
            if (!isHalo || cW0 <= maxK) {
                outW0 = max(-readFaceAtomic(nbW0, 0u), 0.0);
                dtW0 = faceDt(myClk, cW0);
            }
            uint lvlW1, cW1;
            nbW1 = cellAt(fx - 1, fz + halfSpan, lvlW1, cW1);
            if (nbW1 != 0u && (!isHalo || cW1 <= maxK)) {
                outW1 = max(-readFaceAtomic(nbW1, 0u), 0.0);
                dtW1 = faceDt(myClk, cW1);
            }
        }
    }

    // South side
    uint lvlS0, cS0;
    uint nbS0 = cellAtNear(id, fx, fz, L, myClk, fx, fz + span, lvlS0, cS0);
    uint nbS1 = 0u;
    float outS0 = 0.0, outS1 = 0.0;
    float dtS0 = 0.0, dtS1 = 0.0;
    bool sSplit = false;
    if (nbS0 != 0u) {
        if (lvlS0 >= L) {
            if (!isHalo || cS0 <= maxK) {
                outS0 = max(readFaceAtomic(id, 1u), 0.0);
                dtS0 = faceDt(myClk, cS0);
            }
        } else {
            sSplit = true;
            if (!isHalo || cS0 <= maxK) {
                outS0 = max(readFaceAtomic(nbS0, 3u), 0.0);
                dtS0 = faceDt(myClk, cS0);
            }
            uint lvlS1, cS1;
            nbS1 = cellAt(fx + halfSpan, fz + span, lvlS1, cS1);
            if (nbS1 != 0u && (!isHalo || cS1 <= maxK)) {
                outS1 = max(readFaceAtomic(nbS1, 3u), 0.0);
                dtS1 = faceDt(myClk, cS1);
            }
        }
    }

    // North side
    uint lvlN0, cN0;
    uint nbN0 = cellAtNear(id, fx, fz, L, myClk, fx, fz - 1, lvlN0, cN0);
    uint nbN1 = 0u;
    float outN0 = 0.0, outN1 = 0.0;
    float dtN0 = 0.0, dtN1 = 0.0;
    bool nSplit = false;
    if (nbN0 != 0u) {
        if (lvlN0 == L) {
            if (!isHalo || cN0 <= maxK) {
                outN0 = max(-readFaceAtomic(nbN0, 1u), 0.0);
                dtN0 = faceDt(myClk, cN0);
            }
        } else if (lvlN0 == L + 1u) {
            if (!isHalo || cN0 <= maxK) {
                outN0 = max(-readFaceAtomic(id, 3u), 0.0);
                dtN0 = faceDt(myClk, cN0);
            }
        } else {
            nSplit = true;
            if (!isHalo || cN0 <= maxK) {
                outN0 = max(-readFaceAtomic(nbN0, 1u), 0.0);
                dtN0 = faceDt(myClk, cN0);
            }
            uint lvlN1, cN1;
            nbN1 = cellAt(fx + halfSpan, fz - 1, lvlN1, cN1);
            if (nbN1 != 0u && (!isHalo || cN1 <= maxK)) {
                outN1 = max(-readFaceAtomic(nbN1, 1u), 0.0);
                dtN1 = faceDt(myClk, cN1);
            }
        }
    }

    float demE = eSplit ? 0.5 * (outE0 * dtE0 + outE1 * dtE1) : (outE0 * dtE0);
    float demW = wSplit ? 0.5 * (outW0 * dtW0 + outW1 * dtW1) : (outW0 * dtW0);
    float demS = sSplit ? 0.5 * (outS0 * dtS0 + outS1 * dtS1) : (outS0 * dtS0);
    float demN = nSplit ? 0.5 * (outN0 * dtN0 + outN1 * dtN1) : (outN0 * dtN0);

    precise float demand = (demE + demW) + (demS + demN);
    if (demand == 0.0) return;

    float acc = (effectiveMaxClk == 0u) ? 0.0 : fluxAccum[id];
    float available = max(0.0, hA * w + acc);
    float scale = 1.0;
    if (demand > available) {
        scale = available / demand;
        if (eSplit) {
            if (outE0 > 0.0) writeFaceAtomic(nbE0, 2u, outE0 * scale);
            if (outE1 > 0.0) writeFaceAtomic(nbE1, 2u, outE1 * scale);
        } else if (outE0 > 0.0) {
            writeFaceAtomic(id, 0u, outE0 * scale);
        }

        if (wSplit) {
            if (outW0 > 0.0) writeFaceAtomic(nbW0, 0u, -(outW0 * scale));
            if (outW1 > 0.0) writeFaceAtomic(nbW1, 0u, -(outW1 * scale));
        } else if (outW0 > 0.0) {
            if (lvlW0 == L) writeFaceAtomic(nbW0, 0u, -(outW0 * scale));
            else writeFaceAtomic(id, 2u, -(outW0 * scale));
        }

        if (sSplit) {
            if (outS0 > 0.0) writeFaceAtomic(nbS0, 3u, outS0 * scale);
            if (outS1 > 0.0) writeFaceAtomic(nbS1, 3u, outS1 * scale);
        } else if (outS0 > 0.0) {
            writeFaceAtomic(id, 1u, outS0 * scale);
        }

        if (nSplit) {
            if (outN0 > 0.0) writeFaceAtomic(nbN0, 1u, -(outN0 * scale));
            if (outN1 > 0.0) writeFaceAtomic(nbN1, 1u, -(outN1 * scale));
        } else if (outN0 > 0.0) {
            if (lvlN0 == L) writeFaceAtomic(nbN0, 1u, -(outN0 * scale));
            else writeFaceAtomic(id, 3u, -(outN0 * scale));
        }
    }

    // Grain Shields stress excess (awake L0 = 0.5 m cells only).
    if (isHalo || L != 0u) return;
    uint pi = P_xz(uint(fx) >> 2u, uint(fz) >> 2u);
    if (pi == WALL_IDX) return;
    uint k = ((uint(fz) & 3u) << 2u) | (uint(fx) & 3u);
    if (terrainSoil(pi) + bedChangeAt(pi, k) <= 0.0) return;

    float zA = gA.x;
    float stress = 0.0;
    if (outE0 > 0.0 && nbE0 != 0u) {
        float zE = cells[nbE0].geom.x, hE = cells[nbE0].geom.y;
        if (lvlE0 > 0u) projectCoarseMixed(nbE0, fx, fz, 0u, true, zE, hE);
        stress += tractionFace(outE0 * scale, zA, hA, zE, hE);
    }
    if (outS0 > 0.0 && nbS0 != 0u) {
        float zS = cells[nbS0].geom.x, hS = cells[nbS0].geom.y;
        if (lvlS0 > 0u) projectCoarseMixed(nbS0, fx, fz, 0u, false, zS, hS);
        stress += tractionFace(outS0 * scale, zA, hA, zS, hS);
    }
    if (outW0 > 0.0 && nbW0 != 0u) {
        float zW = cells[nbW0].geom.x, hW = cells[nbW0].geom.y;
        if (lvlW0 > 0u) projectCoarseMixed(nbW0, fx, fz, 0u, true, zW, hW);
        stress += tractionFace(outW0 * scale, zA, hA, zW, hW);
    }
    if (outN0 > 0.0 && nbN0 != 0u) {
        float zN = cells[nbN0].geom.x, hN = cells[nbN0].geom.y;
        if (lvlN0 > 0u) projectCoarseMixed(nbN0, fx, fz, 0u, false, zN, hN);
        stress += tractionFace(outN0 * scale, zA, hA, zN, hN);
    }

    if (stress > 0.0) {
        float d50 = terrainGrain(pi);
        float grainN = min(params.manning_n, pow(d50, 1.0 / 6.0) / 21.1);
        cells[id].geom.w = max(0.0, grainN * grainN * stress / (1.65 * d50) - AMR_SHIELDS_CRIT);
    }
}
#endif

// ============================================================================
// PHASE 5: Continuity + Outlet Loss + Green-Ampt Infiltration + Bedload Enroll
// ============================================================================
#if ROUTING_PHASE == 5
float outletLoss(uint k, float zBed, float h, out float subMomentum, float interval) {
    subMomentum = 0.0;
    uint col = k & 3u, row = k >> 2u;
    if ((params.outletStepX < 0 && col != 0u) || (params.outletStepX > 0 && col != 3u) ||
        (params.outletStepZ < 0 && row != 0u) || (params.outletStepZ > 0 && row != 3u)) return 0.0;
    float head = (params.control_distance > 0.0)
        ? ((zBed - (params.receiver_elevation - params.datumMeters)) + h)
        : h;
    if (head <= 0.0 || h <= 0.0) return 0.0;
    float hc = 2.0 * min(head, h) / 3.0;
    float q = hc * sqrt(params.gravity * hc);
    if (params.control_distance > 0.0)
        q = min(q, pow(h, 5.0 / 3.0) * sqrt(head / params.control_distance) / params.manning_n);
    float dl = 0.25 * params.dx;
    float len = (params.outletStepX != 0 || params.outletStepZ != 0) ? dl : params.dx;
    float dh = min(min(h, head), q * interval / len);
    subMomentum = dh * dl * dl * (dh * len / interval) / hc;
    return dh;
}

void addGatherParent(uint q) {
    uint pq = P(q);
    if (pq == WALL_IDX || (terrainFlags(pq) & 0x01000000u) == 0u) return;
    uint epoch = ctrl.bedEpoch;
    if (atomicExchange(bedStamps[pq].y, epoch) != epoch) {
        uint slot = atomicAdd(ctrl.bedGatherCount, 1u);
        if (slot < params.cellCount) {
            bedGatherList[slot] = q;
            uint groups = (slot >> 7u) + 1u;
            uint wgY = max(1u, ctrl.bedGatherDisp.y);
            atomicMax(ctrl.bedGatherDisp.x, (groups + wgY - 1u) / wgY);
        }
        if ((params.flags & AMR_FLAG_SPARSE_BED) != 0u && bedSlotAt(pq) == 0u) {
            atomicAdd(ctrl.bedRequests, 1u);
        }
    }
}

void main() {
    uint gid = flatGlobalId1D();
    bool isHalo;
    uint id = resolveCell(gid, isHalo);
    if (id == 0u) return;

    uvec4 mt = cells[id].meta;
    int fx = int(unpackFx(mt.x));
    int fz = int(unpackFz(mt.x));
    uint L = cellLevel(mt.z);
    uint myClk = (effectiveMaxClk == 0u) ? 0u : cellClock(mt.z);
    int span = int(1u << L);
    int halfSpan = span >> 1;
    float w = 0.5 * float(span);
    float dtSelf = dtForClock(params.dt_sec, myClk);

    if (isHalo) {
        float dtH = dtForClock(params.dt_sec, maxK);
        precise float netDtQ = 0.0;

        uint lvlE0, cE0;
        uint nbE0 = cellAtNear(id, fx, fz, L, myClk, fx + span, fz, lvlE0, cE0);
        if (nbE0 != 0u) {
            if (lvlE0 >= L) {
                if (cE0 <= maxK) netDtQ -= getFlux(id, 0u) * dtH;
            } else {
                if (cE0 <= maxK) netDtQ -= 0.5 * getFlux(nbE0, 2u) * dtH;
                uint lvlE1, cE1;
                uint nbE1 = cellAt(fx + span, fz + halfSpan, lvlE1, cE1);
                if (nbE1 != 0u && cE1 <= maxK) netDtQ -= 0.5 * getFlux(nbE1, 2u) * dtH;
            }
        }

        uint lvlW0, cW0;
        uint nbW0 = cellAtNear(id, fx, fz, L, myClk, fx - 1, fz, lvlW0, cW0);
        if (nbW0 != 0u) {
            if (lvlW0 == L) {
                if (cW0 <= maxK) netDtQ += getFlux(nbW0, 0u) * dtH;
            } else if (lvlW0 == L + 1u) {
                if (cW0 <= maxK) netDtQ += getFlux(id, 2u) * dtH;
            } else {
                if (cW0 <= maxK) netDtQ += 0.5 * getFlux(nbW0, 0u) * dtH;
                uint lvlW1, cW1;
                uint nbW1 = cellAt(fx - 1, fz + halfSpan, lvlW1, cW1);
                if (nbW1 != 0u && cW1 <= maxK) netDtQ += 0.5 * getFlux(nbW1, 0u) * dtH;
            }
        }

        uint lvlS0, cS0;
        uint nbS0 = cellAtNear(id, fx, fz, L, myClk, fx, fz + span, lvlS0, cS0);
        if (nbS0 != 0u) {
            if (lvlS0 >= L) {
                if (cS0 <= maxK) netDtQ -= getFlux(id, 1u) * dtH;
            } else {
                if (cS0 <= maxK) netDtQ -= 0.5 * getFlux(nbS0, 3u) * dtH;
                uint lvlS1, cS1;
                uint nbS1 = cellAt(fx + halfSpan, fz + span, lvlS1, cS1);
                if (nbS1 != 0u && cS1 <= maxK) netDtQ -= 0.5 * getFlux(nbS1, 3u) * dtH;
            }
        }

        uint lvlN0, cN0;
        uint nbN0 = cellAtNear(id, fx, fz, L, myClk, fx, fz - 1, lvlN0, cN0);
        if (nbN0 != 0u) {
            if (lvlN0 == L) {
                if (cN0 <= maxK) netDtQ += getFlux(nbN0, 1u) * dtH;
            } else if (lvlN0 == L + 1u) {
                if (cN0 <= maxK) netDtQ += getFlux(id, 3u) * dtH;
            } else {
                if (cN0 <= maxK) netDtQ += 0.5 * getFlux(nbN0, 1u) * dtH;
                uint lvlN1, cN1;
                uint nbN1 = cellAt(fx + halfSpan, fz - 1, lvlN1, cN1);
                if (nbN1 != 0u && cN1 <= maxK) netDtQ += 0.5 * getFlux(nbN1, 1u) * dtH;
            }
        }

        if (netDtQ != 0.0) fluxAccum[id] += netDtQ;
        return;
    }

    // Awake cell (myClk <= maxK)
    precise float netE = 0.0;
    uint lvlE0, cE0;
    uint nbE0 = cellAtNear(id, fx, fz, L, myClk, fx + span, fz, lvlE0, cE0);
    if (nbE0 != 0u) {
        if (lvlE0 >= L) {
            netE = getFlux(id, 0u) * faceDt(myClk, cE0);
        } else {
            uint lvlE1, cE1;
            uint nbE1 = cellAt(fx + span, fz + halfSpan, lvlE1, cE1);
            float f0 = getFlux(nbE0, 2u) * faceDt(myClk, cE0);
            float f1 = (nbE1 != 0u) ? (getFlux(nbE1, 2u) * faceDt(myClk, cE1)) : 0.0;
            netE = 0.5 * (f0 + f1);
        }
    }

    precise float netW = 0.0;
    uint lvlW0, cW0;
    uint nbW0 = cellAtNear(id, fx, fz, L, myClk, fx - 1, fz, lvlW0, cW0);
    if (nbW0 != 0u) {
        if (lvlW0 == L) {
            netW = getFlux(nbW0, 0u) * faceDt(myClk, cW0);
        } else if (lvlW0 == L + 1u) {
            netW = getFlux(id, 2u) * faceDt(myClk, cW0);
        } else {
            uint lvlW1, cW1;
            uint nbW1 = cellAt(fx - 1, fz + halfSpan, lvlW1, cW1);
            float f0 = getFlux(nbW0, 0u) * faceDt(myClk, cW0);
            float f1 = (nbW1 != 0u) ? (getFlux(nbW1, 0u) * faceDt(myClk, cW1)) : 0.0;
            netW = 0.5 * (f0 + f1);
        }
    }

    precise float netS = 0.0;
    uint lvlS0, cS0;
    uint nbS0 = cellAtNear(id, fx, fz, L, myClk, fx, fz + span, lvlS0, cS0);
    if (nbS0 != 0u) {
        if (lvlS0 >= L) {
            netS = getFlux(id, 1u) * faceDt(myClk, cS0);
        } else {
            uint lvlS1, cS1;
            uint nbS1 = cellAt(fx + halfSpan, fz + span, lvlS1, cS1);
            float f0 = getFlux(nbS0, 3u) * faceDt(myClk, cS0);
            float f1 = (nbS1 != 0u) ? (getFlux(nbS1, 3u) * faceDt(myClk, cS1)) : 0.0;
            netS = 0.5 * (f0 + f1);
        }
    }

    precise float netN = 0.0;
    uint lvlN0, cN0;
    uint nbN0 = cellAtNear(id, fx, fz, L, myClk, fx, fz - 1, lvlN0, cN0);
    if (nbN0 != 0u) {
        if (lvlN0 == L) {
            netN = getFlux(nbN0, 1u) * faceDt(myClk, cN0);
        } else if (lvlN0 == L + 1u) {
            netN = getFlux(id, 3u) * faceDt(myClk, cN0);
        } else {
            uint lvlN1, cN1;
            uint nbN1 = cellAt(fx + halfSpan, fz - 1, lvlN1, cN1);
            float f0 = getFlux(nbN0, 1u) * faceDt(myClk, cN0);
            float f1 = (nbN1 != 0u) ? (getFlux(nbN1, 1u) * faceDt(myClk, cN1)) : 0.0;
            netN = 0.5 * (f0 + f1);
        }
    }

    float accDtQ = 0.0;
    if (effectiveMaxClk != 0u && myClk > 0u) {
        accDtQ = fluxAccum[id];
        if (accDtQ != 0.0) fluxAccum[id] = 0.0;
    }

    vec4 gSelf = cells[id].geom;
    float h = gSelf.y;
    float carry = gSelf.z;

    precise float totalDtQ = accDtQ + ((netW - netE) + (netN - netS));
    precise float div = (totalDtQ / w) - carry;
    precise float routed = h + div;
    precise float transportErr = (routed - h) - div;
    float hCur = max(0.0, routed);
    float err = routed > 0.0 ? transportErr : 0.0;

    uint p = mt.y;
    uint pxSelf = uint(fx) >> 2u;
    uint pzSelf = uint(fz) >> 2u;
    uint pi = P_xz(pxSelf, pzSelf);
    if (pi == WALL_IDX) return;
    uint flags = mt.z;
    bool isOutlet = (L == 0u) && cellIsOutlet(flags);
    uint kSub = ((uint(fz) & 3u) << 2u) | (uint(fx) & 3u);

    float outletDh = 0.0;
    float outletMom = 0.0;
    if (isOutlet) {
        float hPreOutlet = hCur;
        outletDh = outletLoss(kSub, gSelf.x, hCur, outletMom, dtSelf);
        float len = (params.outletStepX != 0 || params.outletStepZ != 0) ? (0.25 * params.dx) : params.dx;
        for (int f = 0; f < mouth.length(); f++) {
            if (mouth[f].idx == p) {
                mouth[f].boundary[kSub] = vec2(outletDh * len / dtSelf, hPreOutlet);
                break;
            }
        }
        precise float before = hCur;
        precise float after = before - outletDh;
        precise float off = (after - before) + outletDh;
        err += off;
        hCur = after;
    }

    float hFinal = 0.0;
    float carryFinal = 0.0;
    uint denomTicks = max(1u, ctrl.ticks);
    float tickFrac = float(1u << myClk) / float(denomTicks);

    // Exact permanent 2 m Green-Ampt infiltration + distributed interval supply
    if (L <= 2u) {
        float inputDepth = max(0.0, parentWork[pi].prev.z) * tickFrac;
        if (hCur <= 0.0 && inputDepth <= 0.0) {
            if (L <= 1u) {
                vec4 curPr = cells[id].pred;
                if (curPr.x != 0.0 || curPr.y != outletDh || curPr.z != outletMom) {
                    cells[id].pred.x = 0.0;
                    cells[id].pred.y = outletDh;
                    cells[id].pred.z = outletMom;
                }
            }
        } else {
            ParentWork pw = parentWork[pi];
            float regNow = max(0.0, terrainSoil(pi) + bedMeanAt(pi));
            float cap = infiltrationCapacity(regNow, pw.soil.x, pw.soil.y, dtSelf, params.k_sat_vert_mps, params.psi_f_m, params.theta_e);

            precise float priorH = hCur;
            precise float available = priorH + inputDepth;
            precise float take = min(available, cap);
            precise float change = (inputDepth - take) - err;
            precise float valueNow = priorH + change;
            precise float rounding = (valueNow - priorH) - change;
            hFinal = (take == available) ? 0.0 : max(0.0, valueNow);
            carryFinal = hFinal > 0.0 ? rounding : 0.0;

            if (L <= 1u) {
                cells[id].pred.x = take;
                cells[id].pred.y = outletDh;
                cells[id].pred.z = outletMom;
            } else if (take > 0.0) {
                addSoilKahan(pi, take);
            }
        }
    } else {
        // L3 / L4 / L5 supercell: exact per-2m-parent Green-Ampt uptake over all B x B parents
        uint B = 1u << (L - 2u);
        float invBB = 1.0 / float(B * B);
        uint px0 = pxSelf;
        uint pz0 = pzSelf;
        precise float sumRain = 0.0;
        precise float sumTake = 0.0;
        bool allDrained = true;
        for (uint dz = 0u; dz < B; dz++) {
            for (uint dx = 0u; dx < B; dx++) {
                uint pq = P_xz(px0 + dx, pz0 + dz);
                if (pq == WALL_IDX) continue;
                float rainQ = max(0.0, parentWork[pq].prev.z) * tickFrac;
                if (hCur <= 0.0 && rainQ <= 0.0) continue;
                ParentWork pw = parentWork[pq];
                sumRain += rainQ;
                float regQ = max(0.0, terrainSoil(pq) + bedMeanAt(pq));
                float capQ = infiltrationCapacity(regQ, pw.soil.x, pw.soil.y, dtSelf, params.k_sat_vert_mps, params.psi_f_m, params.theta_e);
                precise float availQ = hCur + rainQ;
                precise float takeQ = min(availQ, capQ);
                if (takeQ < availQ) allDrained = false;
                sumTake += takeQ;
                if (takeQ > 0.0) addSoilKahan(pq, takeQ);
            }
        }
        precise float meanRain = sumRain * invBB;
        precise float meanTake = sumTake * invBB;
        precise float priorH = hCur;
        precise float change = (meanRain - meanTake) - err;
        precise float valueNow = priorH + change;
        precise float rounding = (valueNow - priorH) - change;
        hFinal = allDrained ? 0.0 : max(0.0, valueNow);
        carryFinal = hFinal > 0.0 ? rounding : 0.0;
    }

    if (hFinal != h || carryFinal != carry) {
        cells[id].geom.y = hFinal;
        cells[id].geom.z = carryFinal;
    }

    if (cellIsDryCollar(flags) && hFinal > 0.0) {
        atomicOr(ctrl.dryCollarWetted, 1u);
        cells[id].meta.z = flags & ~AMR_META_DRYCOLLAR;
    }

    // Wave-speed dyadic refinement & peak CFL monitoring
    if (hFinal > 0.0) {
        float dl = 0.25 * params.dx;
        if (2.0 * params.gravity * hFinal * params.dt_sec * params.dt_sec >= dl * dl) {
            atomicMax(ctrl.newPeak, floatBitsToUint(hFinal));
        }
        float cfl = (2.0 * params.gravity * hFinal * dtSelf * dtSelf) / (w * w);
        if (cfl > uintBitsToFloat(ctrl.maxWaveCflBits)) {
            atomicMax(ctrl.maxWaveCflBits, floatBitsToUint(cfl));
        }
    }

    // Stress-compacted bedload enrollment (awake L0 cells with excess shear or active outlet sediment export)
    if (L == 0u) {
        bool enrollBed = (cells[id].geom.w > 0.0)
            || (isOutlet && outletDh > 0.0 && (terrainSoil(pi) + bedChangeAt(pi, kSub) > 0.0));
        if (enrollBed) {
            uint epoch = ctrl.bedEpoch;
            if (atomicExchange(bedStamps[pi].x, epoch) != epoch) {
                uint dSlot = atomicAdd(ctrl.bedDonorCount, 1u);
                if (dSlot < params.bedDonorCapacity) {
                    bedDonorList[dSlot] = p;
                    uint baseId = dirBase(dir[pi]);
                    cells[baseId].meta.w = dSlot;
                    uint groups = (dSlot >> 3u) + 1u;
                    uint wgY = max(1u, ctrl.bedDonorDisp.y);
                    atomicMax(ctrl.bedDonorDisp.x, (groups + wgY - 1u) / wgY);
                }
                addGatherParent(p);
                uint px = pxSelf;
                uint pz = pzSelf;
                if (px > 0u) addGatherParent(p - 1u);
                if (px + 1u < params.width) addGatherParent(p + 1u);
                if (pz > 0u) addGatherParent(p - params.width);
                if (pz + 1u < params.height) addGatherParent(p + params.width);
            }
        }
    }
}
#endif

// ============================================================================
// PHASE 6: Race-free L0/L1 parent Green-Ampt soil & outlet ledger reduction
// ============================================================================
#if ROUTING_PHASE == 6
void main() {
    uint gid = flatGlobalId1D();
    uint limit = (effectiveMaxClk == 0u) ? ctrl.fineParentEnd[0] : ctrl.fineParentEnd[maxK];
    if (gid >= limit) return;

    uint p = fineParents[gid];
    uint pi = P(p);
    if (pi == WALL_IDX) return;
    uint entry = dir[pi];
    if (entry == 0u) return;
    uint L = dirLevel(entry);
    uint baseId = dirBase(entry);
    uint cnt = (L == 0u) ? 16u : 4u;

    precise float absorbed = 0.0;
    for (uint k = 0u; k < cnt; k++) {
        absorbed += cells[baseId + k].pred.x;
    }
    if (absorbed > 0.0) {
        float meanTake = absorbed * ((L == 0u) ? 0.0625 : 0.25);
        addSoilKahan(pi, meanTake);
    }

    if (L == 0u && (terrainFlags(pi) & 0x02000000u) != 0u) {
        float lossSum = 0.0;
        float momSum = 0.0;
        for (uint k = 0u; k < 16u; k++) {
            lossSum += cells[baseId + k].pred.y;
            momSum += cells[baseId + k].pred.z;
        }
        if (lossSum > 0.0) {
            for (int f = 0; f < mouth.length(); f++) {
                if (mouth[f].idx == p) {
                    mouth[f].volume += (lossSum * 0.0625) * params.dx * params.dx;
                    mouth[f].momentum += momSum;
                    break;
                }
            }
        }
    }
}
#endif

// ============================================================================
// PHASE 7: SyncToDyn (syncFlags=0: write BufDyn[curr] & tile_active;
//                     syncFlags=1: race-free dry retirement in dir[])
// ============================================================================
#if ROUTING_PHASE == 7
float cellEastFlux(uint cid, int cx, int cz, uint Lc, int sc) {
    uint l0, c0;
    uint n0 = cellAt(cx + sc, cz, l0, c0);
    if (n0 == 0u) return 0.0;
    if (l0 >= Lc) return getFlux(cid, 0u);
    uint l1, c1;
    uint n1 = cellAt(cx + sc, cz + (sc >> 1), l1, c1);
    return 0.5 * (getFlux(n0, 2u) + (n1 != 0u ? getFlux(n1, 2u) : 0.0));
}

float cellWestFlux(uint cid, int cx, int cz, uint Lc, int sc) {
    uint l0, c0;
    uint n0 = cellAt(cx - 1, cz, l0, c0);
    if (n0 == 0u) return 0.0;
    if (l0 == Lc) return getFlux(n0, 0u);
    if (l0 == Lc + 1u) return getFlux(cid, 2u);
    uint l1, c1;
    uint n1 = cellAt(cx - 1, cz + (sc >> 1), l1, c1);
    return 0.5 * (getFlux(n0, 0u) + (n1 != 0u ? getFlux(n1, 0u) : 0.0));
}

float cellSouthFlux(uint cid, int cx, int cz, uint Lc, int sc) {
    uint l0, c0;
    uint n0 = cellAt(cx, cz + sc, l0, c0);
    if (n0 == 0u) return 0.0;
    if (l0 >= Lc) return getFlux(cid, 1u);
    uint l1, c1;
    uint n1 = cellAt(cx + (sc >> 1), cz + sc, l1, c1);
    return 0.5 * (getFlux(n0, 3u) + (n1 != 0u ? getFlux(n1, 3u) : 0.0));
}

float cellNorthFlux(uint cid, int cx, int cz, uint Lc, int sc) {
    uint l0, c0;
    uint n0 = cellAt(cx, cz - 1, l0, c0);
    if (n0 == 0u) return 0.0;
    if (l0 == Lc) return getFlux(n0, 1u);
    if (l0 == Lc + 1u) return getFlux(cid, 3u);
    uint l1, c1;
    uint n1 = cellAt(cx + (sc >> 1), cz - 1, l1, c1);
    return 0.5 * (getFlux(n0, 1u) + (n1 != 0u ? getFlux(n1, 1u) : 0.0));
}

void main() {
    if (gl_WorkGroupID == uvec3(0u) && gl_LocalInvocationID.x == 0u && (syncFlags & 1u) == 0u) {
        ctrl.activeParents = 0u;
    }
    uint idx = flatGlobalId1D();
    if (idx >= rctrl.parentCount) return;
    uint pi = reclassParents[idx];
    if (pi >= params.cellCount) return;
    if ((terrainFlags(pi) & 0x01000000u) == 0u) return;

    uint entry = dir[pi];
    if (entry == 0u) return;

    if ((syncFlags & 1u) != 0u) {
        if (parentWork[pi].prev.w <= 0.0) {
            dir[pi] = 0u;
        } else {
            atomicAdd(ctrl.activeParents, 1u);
        }
        return;
    }

    uint L = dirLevel(entry);
    uint base = dirBase(entry);
    uint px, pz;
    packedParentXZ(pi, params.dirLen, px, pz);

    float meanH = 0.0;
    float qxE = 0.0;
    float qzS = 0.0;

    if (L == 0u) {
        precise float vol = 0.0, carry = 0.0;
        for (uint k = 0u; k < 16u; k++) {
            precise float inc = cells[base + k].geom.y - carry;
            precise float upd = vol + inc;
            carry = (upd - vol) - inc;
            vol = upd;
        }
        meanH = vol * 0.0625;
        if (meanH > 0.0) {
            for (uint r = 0u; r < 4u; r++) {
                qxE += getFlux(base + r * 4u + 3u, 0u);
                qzS += getFlux(base + 12u + r, 1u);
            }
            qxE *= 0.25;
            qzS *= 0.25;
        }
    } else if (L == 1u) {
        meanH = 0.25 * ((cells[base].geom.y + cells[base + 1u].geom.y)
                      + (cells[base + 2u].geom.y + cells[base + 3u].geom.y));
        if (meanH > 0.0) {
            int fx0 = int(px * 4u);
            int fz0 = int(pz * 4u);
            qxE = 0.5 * (cellEastFlux(base + 1u, fx0 + 2, fz0, 1u, 2)
                       + cellEastFlux(base + 3u, fx0 + 2, fz0 + 2, 1u, 2));
            qzS = 0.5 * (cellSouthFlux(base + 2u, fx0, fz0 + 2, 1u, 2)
                       + cellSouthFlux(base + 3u, fx0 + 2, fz0 + 2, 1u, 2));
        }
    } else if (L == 2u) {
        meanH = cells[base].geom.y;
        if (meanH > 0.0) {
            int fx0 = int(px * 4u);
            int fz0 = int(pz * 4u);
            qxE = cellEastFlux(base, fx0, fz0, 2u, 4);
            qzS = cellSouthFlux(base, fx0, fz0, 2u, 4);
        }
    } else {
        meanH = cells[base].geom.y;
        if (meanH > 0.0) {
            uvec4 cm = cells[base].meta;
            int cx = int(unpackFx(cm.x));
            int cz = int(unpackFz(cm.x));
            int sc = int(1u << L);
            qxE = 0.5 * (cellWestFlux(base, cx, cz, L, sc) + cellEastFlux(base, cx, cz, L, sc));
            qzS = 0.5 * (cellNorthFlux(base, cx, cz, L, sc) + cellSouthFlux(base, cx, cz, L, sc));
        }
    }

    ParentWork pw = parentWork[pi];
    dyn_in[pi].s0.y = pw.soil.x;
    dyn_in[pi].s0.z = meanH;
    dyn_in[pi].s0.w = pw.soil.y;
    dyn_in[pi].s1.x = meanH > 0.0 ? qxE : 0.0;
    dyn_in[pi].s1.y = meanH > 0.0 ? qzS : 0.0;
    parentWork[pi].prev.w = meanH;

    if (meanH > 0.0) {
        uint tilesX = (params.width + 15u) >> 4u;
        atomicOr(tile_active[(pz >> 4u) * tilesX + (px >> 4u)], 1u);
    }
}
#endif

#endif // ROUTING_PHASE != 2
