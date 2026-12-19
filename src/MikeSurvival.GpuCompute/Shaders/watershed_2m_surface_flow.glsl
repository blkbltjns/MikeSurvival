#version 450
// Six-level (W0 = 0.5 m .. W5 = 16 m) adaptive shallow-water hydraulic solver.
// Core hydraulic phases (selected via #define SURFACE_PHASE; zero push constants):
//   0 : Predict            (face momentum predictor + cross-slope-aware dry-frontier probe)
//   1 : Resist             (isotropic 2D vector Manning + rock frontal-area drag)
//   2 : DonorLimitShields  (donor volume limiting + W0 grain Shields stress excess)
//   3 : Continuity         (Kahan depth update + outlet loss + Green-Ampt + bedload enroll + wave check)
//   4 : SoilReduce         (race-free W0/W1 parent Green-Ampt soil & outlet ledger reduction)
// Non-hydraulic utility passes (WaveClockPrep, OutletCredit, SyncToDyn) live in watershed_2m_surface_utils.glsl.

layout(local_size_x = 128, local_size_y = 1, local_size_z = 1) in;

// @watershed_amr_common
// @watershed_terrain

layout(set = 0, binding = 3, std430) readonly buffer SurfaceFlowParamsBuf { SurfaceFlowParams params; };
#define PAGE_WIDTH params.width
#define PAGE_BINDING 4
// @watershed_pages
layout(set = 0, binding = 5, std430) buffer OutletsBuf                    { Outlet outlets[]; };
layout(set = 0, binding = 6, std430) readonly buffer ProfilesBuf          { uint profile[]; };
layout(set = 0, binding = 7, std430) readonly buffer BedBuf               { uint bedWords[]; };
layout(set = 0, binding = 8, std430) buffer CellsBuf                      { Cell cells[]; };
layout(set = 0, binding = 9, std430) readonly buffer DirBuf               { uint dir[]; };
layout(set = 0, binding = 10, std430) readonly buffer FineParentsBuf      { uint fineParents[]; };
layout(set = 0, binding = 11, std430) buffer ParentWorkBuf                { ParentWork parentWork[]; };
layout(set = 0, binding = 12, std430) buffer ControlBuf                   { AdaptiveControl ctrl; };
layout(set = 0, binding = 13, std430) buffer BedDonorBuf                  { uint bedDonorList[]; };
layout(set = 0, binding = 14, std430) buffer BedGatherBuf                 { uint bedGatherList[]; };
layout(set = 0, binding = 15, std430) buffer BedStampBuf                  { uvec2 bedStamps[]; };

// @watershed_profiles

#if SURFACE_PHASE == 0
#define BED_INCLUDE_SLOPE_HELPERS
#endif
// @watershed_bed_common

#define AMR_PREFIX amr_
#define AMR_WIDTH params.width
#define AMR_HEIGHT params.height
#define AMR_DIR_BUF dir
#define AMR_CELLS_BUF cells
#define AMR_USE_NEAR_IN_FLUX
#define AMR_NO_FLUX_HELPERS
// @watershed_amr_access

float getFlux(uint cellId, uint comp) {
    return uintBitsToFloat(cells[cellId].flux[comp]);
}

float readFaceAtomic(uint cellId, uint comp) {
    if (comp == 0u) return uintBitsToFloat(atomicOr(cells[cellId].flux.x, 0u));
    if (comp == 1u) return uintBitsToFloat(atomicOr(cells[cellId].flux.y, 0u));
    if (comp == 2u) return uintBitsToFloat(atomicOr(cells[cellId].flux.z, 0u));
    return uintBitsToFloat(atomicOr(cells[cellId].flux.w, 0u));
}

void writeFaceAtomic(uint cellId, uint comp, float value) {
    uint bits = floatBitsToUint(value);
    if (comp == 0u) atomicExchange(cells[cellId].flux.x, bits);
    else if (comp == 1u) atomicExchange(cells[cellId].flux.y, bits);
    else if (comp == 2u) atomicExchange(cells[cellId].flux.z, bits);
    else atomicExchange(cells[cellId].flux.w, bits);
}

void addSoilKahan(uint packedParent, float addDepthMeters) {
    ParentWork pw = parentWork[packedParent];
    precise vec2 inc = vec2(addDepthMeters) - pw.soilKahanCarry;
    precise vec2 cur = pw.soilWaterAndInfil;
    precise vec2 upd = cur + inc;
    precise vec2 cerr = (upd - cur) - inc;
    pw.soilWaterAndInfil = upd;
    pw.soilKahanCarry = cerr;
    parentWork[packedParent] = pw;
}

#if SURFACE_PHASE == 0 || SURFACE_PHASE == 1 || SURFACE_PHASE == 2
float sampleTanNeighbor(int nx, int nz, int coarseSpan, uint coarseLvl, bool tangX, out float zOut, out float hOut) {
    uint lvl0;
    uint n0 = amr_cellAt(nx, nz, lvl0);
    if (n0 == 0u) { zOut = 0.0; hOut = 0.0; return 0.0; }
    float wCoarse = 0.5 * float(coarseSpan);
    float wNbr = cellWidthMeters(lvl0);
    if (lvl0 >= coarseLvl) {
        hOut = cells[n0].geom.y;
        if (hOut <= 0.0) { zOut = 0.0; return 0.0; }
        zOut = cells[n0].geom.x;
        return 0.5 * (wCoarse + wNbr);
    }
    int halfSpan = coarseSpan >> 1;
    uint lvl1;
    uint n1 = tangX ? amr_cellAt(nx, nz + halfSpan, lvl1) : amr_cellAt(nx + halfSpan, nz, lvl1);
    float h0 = cells[n0].geom.y;
    if (n1 == 0u || h0 <= 0.0) { zOut = 0.0; hOut = 0.0; return 0.0; }
    float h1 = cells[n1].geom.y;
    if (h1 <= 0.0) { zOut = 0.0; hOut = 0.0; return 0.0; }
    zOut = 0.5 * (cells[n0].geom.x + cells[n1].geom.x);
    hOut = 0.5 * (h0 + h1);
    return 0.5 * (wCoarse + wNbr);
}

// Minmod-limited tangential projection of coarse cell coarseId (level fineLvl+1) onto
// fine cell (fx, fz, level fineLvl) across a 2:1 mixed face.
// Preserves exact lake-at-rest (sEta = 0) and exact uniform planar slopes (zProj = zFine).
void projectCoarseMixed(uint coarseId, int fx, int fz, uint fineLvl, bool faceNormalX, out float zProj, out float hProj) {
    float zC = cells[coarseId].geom.x;
    float hC = cells[coarseId].geom.y;
    zProj = zC;
    hProj = hC;
    if (hC <= 0.0) return;

    uvec4 cMeta = cells[coarseId].meta;
    int cx = int(unpackFx(cMeta.x));
    int cz = int(unpackFz(cMeta.x));
    uint coarseLvl = fineLvl + 1u;
    int fineSpan = int(1u << fineLvl);
    int coarseSpan = fineSpan << 1;
    float fineWidthM = 0.5 * float(fineSpan);

    bool tangX = !faceNormalX;
    float offset = tangX
        ? ((fx == cx) ? (-0.5 * fineWidthM) : (0.5 * fineWidthM))
        : ((fz == cz) ? (-0.5 * fineWidthM) : (0.5 * fineWidthM));

    float zMinus, hMinus, zPlus, hPlus;
    float distMinus = tangX
        ? sampleTanNeighbor(cx - 1, cz, coarseSpan, coarseLvl, true, zMinus, hMinus)
        : sampleTanNeighbor(cx, cz - 1, coarseSpan, coarseLvl, false, zMinus, hMinus);
    if (distMinus <= 0.0) return;

    float distPlus = tangX
        ? sampleTanNeighbor(cx + coarseSpan, cz, coarseSpan, coarseLvl, true, zPlus, hPlus)
        : sampleTanNeighbor(cx, cz + coarseSpan, coarseSpan, coarseLvl, false, zPlus, hPlus);
    if (distPlus <= 0.0) return;

    float etaC = zC + hC;
    float dzMinus = (zC - zMinus) / distMinus;
    float dzPlus  = (zPlus - zC) / distPlus;
    float slopeZ  = 0.5 * (sign(dzMinus) + sign(dzPlus)) * min(abs(dzMinus), abs(dzPlus));

    float detaMinus = (etaC - (zMinus + hMinus)) / distMinus;
    float detaPlus  = ((zPlus + hPlus) - etaC) / distPlus;
    float slopeEta  = 0.5 * (sign(detaMinus) + sign(detaPlus)) * min(abs(detaMinus), abs(detaPlus));

    float zCand = zC + offset * slopeZ;
    float etaCand = etaC + offset * slopeEta;
    if (etaCand > zCand) {
        zProj = zCand;
        hProj = etaCand - zCand;
    }
}
#endif

// ============================================================================
// PHASE 0: Unified 6-level face momentum predictor + dry-frontier probe
// ============================================================================
#if SURFACE_PHASE == 0
float predictFace(float zLeft, float hLeft, float zRight, float hRight, float priorFlux, float centerDistM, float dtSec) {
    if (hLeft <= 0.0 && hRight <= 0.0) return 0.0;
    float bedDiff;
    float faceDepth = faceDepthHydro(zLeft, hLeft, zRight, hRight, bedDiff);
    if (faceDepth <= 0.0) return 0.0;
    float predicted = priorFlux + params.gravity_mps2 * faceDepth * dtSec * ((bedDiff + (hLeft - hRight)) / centerDistM);
    if (predicted > 0.0) return hLeft > max(0.0, -bedDiff) ? predicted : 0.0;
    return hRight > max(0.0, bedDiff) ? predicted : 0.0;
}

// Conservative sill test against an inactive (dry) cardinal neighbor parent.
// Computes the lowest reconstructed subcell elevation along the neighbor's facing edge,
// accounting for BOTH normal slope (-1.5 * n . g) and perpendicular cross-slope (-1.5 * |g_perp|).
// Only skips frontier wake-up when water surface (zA + hA) lies at or below both the neighbor's
// parent mean and its lowest facing subcell elevation.
void checkDryFrontier(int fx, int fz, float zA, float hA, float normalSignX, float normalSignZ) {
    if (hA <= 0.0) return;
    int maxFx = int(params.width * 4u);
    int maxFz = int(params.height * 4u);
    if (fx < 0 || fz < 0 || fx >= maxFx || fz >= maxFz) return;
    uint nbPx = uint(fx) >> 2u;
    uint nbPz = uint(fz) >> 2u;
    uint nbPi = packedParentIndexXZ(nbPx, nbPz);
    if (nbPi == UNMAPPED_PARENT_IDX || (terrainFlags(nbPi) & TERRAIN_FLAG_IN_BASIN) == 0u) return;
    bool hasRelief = (profile[0] != 0u) && ((profile[1u + 2u * (nbPi >> 5u)] & (1u << (nbPi & 31u))) != 0u);
    if (!hasRelief && bedSlotAt(nbPi) == 0u) {
        float elevNb = terrainHeight(nbPi) - params.datum_asl_m;
        vec2 gNb = parentGrades(nbPz * params.width + nbPx, 0u);
        float zNbFaceMin = elevNb
            - 1.5 * (normalSignX * gNb.x + normalSignZ * gNb.y)
            - 1.5 * (normalSignX != 0.0 ? abs(gNb.y) : abs(gNb.x));
        if (zA + hA <= min(elevNb, zNbFaceMin)) return;
    }
    atomicAdd(ctrl.dryFrontierHits, 1u);
}

void main() {
    uint gid = flatGlobalId1D();
    if (gid >= ctrl.activeCells) return;
    uint cellId = gid + 1u;

    uvec4 meta = cells[cellId].meta;
    int fx = int(unpackFx(meta.x));
    int fz = int(unpackFz(meta.x));
    uint lvl = cellLevel(meta.z);
    int span = int(1u << lvl);
    float widthM = 0.5 * float(span);

    float zA = cells[cellId].geom.x;
    float hA = cells[cellId].geom.y;
    uvec4 fluxBits = cells[cellId].flux;

    // 1. East face (owned if nbE exists and lvlE >= lvl)
    float pQxE = 0.0;
    uint lvlE;
    uint nbE = amr_cellAtNear(cellId, fx, fz, lvl, fx + span, fz, lvlE);
    if (nbE != 0u && lvlE >= lvl) {
        float distM = (lvlE == lvl) ? widthM : (1.5 * widthM);
        float zE = cells[nbE].geom.x;
        float hE = cells[nbE].geom.y;
        if (lvlE > lvl) projectCoarseMixed(nbE, fx, fz, lvl, true, zE, hE);
        pQxE = predictFace(zA, hA, zE, hE, uintBitsToFloat(fluxBits.x), distM, params.dt_sec);
    } else if (nbE == 0u) {
        checkDryFrontier(fx + span, fz, zA, hA, 1.0, 0.0);
    }

    // 2. South face (owned if nbS exists and lvlS >= lvl)
    float pQzS = 0.0;
    uint lvlS;
    uint nbS = amr_cellAtNear(cellId, fx, fz, lvl, fx, fz + span, lvlS);
    if (nbS != 0u && lvlS >= lvl) {
        float distM = (lvlS == lvl) ? widthM : (1.5 * widthM);
        float zS = cells[nbS].geom.x;
        float hS = cells[nbS].geom.y;
        if (lvlS > lvl) projectCoarseMixed(nbS, fx, fz, lvl, false, zS, hS);
        pQzS = predictFace(zA, hA, zS, hS, uintBitsToFloat(fluxBits.y), distM, params.dt_sec);
    } else if (nbS == 0u) {
        checkDryFrontier(fx, fz + span, zA, hA, 0.0, 1.0);
    }

    // 3. West mixed face (owned ONLY if nbW is 1 level coarser: lvlW == lvl + 1)
    float pQW = 0.0;
    uint lvlW;
    uint nbW = amr_cellAtNear(cellId, fx, fz, lvl, fx - 1, fz, lvlW);
    if (nbW != 0u && lvlW == lvl + 1u) {
        float zW, hW;
        projectCoarseMixed(nbW, fx, fz, lvl, true, zW, hW);
        pQW = predictFace(zW, hW, zA, hA, uintBitsToFloat(fluxBits.z), 1.5 * widthM, params.dt_sec);
    } else if (nbW == 0u) {
        checkDryFrontier(fx - 1, fz, zA, hA, -1.0, 0.0);
    }

    // 4. North mixed face (owned ONLY if nbN is 1 level coarser: lvlN == lvl + 1)
    float pQN = 0.0;
    uint lvlN;
    uint nbN = amr_cellAtNear(cellId, fx, fz, lvl, fx, fz - 1, lvlN);
    if (nbN != 0u && lvlN == lvl + 1u) {
        float zN, hN;
        projectCoarseMixed(nbN, fx, fz, lvl, false, zN, hN);
        pQN = predictFace(zN, hN, zA, hA, uintBitsToFloat(fluxBits.w), 1.5 * widthM, params.dt_sec);
    } else if (nbN == 0u) {
        checkDryFrontier(fx, fz - 1, zA, hA, 0.0, -1.0);
    }

    vec4 newPred = vec4(pQxE, pQzS, pQW, pQN);
    if (cells[cellId].pred != newPred) {
        cells[cellId].pred = newPred;
    }
}
#endif

// ============================================================================
// PHASE 1: Unified 6-level isotropic 2D vector Manning + rock drag
// ============================================================================
#if SURFACE_PHASE == 1
float cellPredFace(uint cid, int cx, int cz, uint cellLvl, int cellSpan, uint faceDir) {
    uint id0, id1, comp;
    if (amr_resolveFace(cid, cx, cz, cellLvl, cellSpan, faceDir, id0, id1, comp)) {
        float f0 = (id0 != 0u) ? cells[id0].pred[comp] : 0.0;
        float f1 = (id1 != 0u) ? cells[id1].pred[comp] : 0.0;
        return 0.5 * (f0 + f1);
    }
    return (id0 != 0u) ? cells[id0].pred[comp] : 0.0;
}

float cellPredWest(uint cid, int cx, int cz, uint cellLvl, int cellSpan) {
    return cellPredFace(cid, cx, cz, cellLvl, cellSpan, 2u);
}

float cellPredEast(uint cid, int cx, int cz, uint cellLvl, int cellSpan) {
    return cellPredFace(cid, cx, cz, cellLvl, cellSpan, 0u);
}

float cellPredNorth(uint cid, int cx, int cz, uint cellLvl, int cellSpan) {
    return cellPredFace(cid, cx, cz, cellLvl, cellSpan, 3u);
}

float cellPredSouth(uint cid, int cx, int cz, uint cellLvl, int cellSpan) {
    return cellPredFace(cid, cx, cz, cellLvl, cellSpan, 1u);
}

float cellCenterPredZ(uint cid) {
    uvec4 cm = cells[cid].meta;
    int cx = int(unpackFx(cm.x));
    int cz = int(unpackFz(cm.x));
    uint cellLvl = cellLevel(cm.z);
    int cellSpan = int(1u << cellLvl);
    return 0.5 * (cellPredNorth(cid, cx, cz, cellLvl, cellSpan) + cellPredSouth(cid, cx, cz, cellLvl, cellSpan));
}

float cellCenterPredX(uint cid) {
    uvec4 cm = cells[cid].meta;
    int cx = int(unpackFx(cm.x));
    int cz = int(unpackFz(cm.x));
    uint cellLvl = cellLevel(cm.z);
    int cellSpan = int(1u << cellLvl);
    return 0.5 * (cellPredWest(cid, cx, cz, cellLvl, cellSpan) + cellPredEast(cid, cx, cz, cellLvl, cellSpan));
}

float resistFace(
    float zLeft, float hLeft, float zRight, float hRight,
    float normalPred, float transversePred, float dtSec, uint rockLeft, uint rockRight)
{
    if (normalPred == 0.0) return 0.0;
    float bedDiff;
    float faceDepth = faceDepthHydro(zLeft, hLeft, zRight, hRight, bedDiff);
    float depthPow = pow(faceDepth, 7.0 / 3.0);
    if (depthPow <= 0.0) return 0.0;
    float drag = params.gravity_mps2 * dtSec * params.manning_n * params.manning_n;
    if ((rockLeft | rockRight) != 0u) {
        float areaM2 = rockFrontalAreaM2(rockLeft, faceDepth) + rockFrontalAreaM2(rockRight, faceDepth);
        drag += 0.25 * dtSec * areaM2 * depthPow / (params.dx_m * params.dx_m * faceDepth * faceDepth);
    }
    float speedNorm = length(vec2(normalPred, transversePred));
    float rootPow = sqrt(depthPow);
    return 2.0 * normalPred * rootPow / (rootPow + sqrt(depthPow + 4.0 * drag * speedNorm));
}

void main() {
    uint gid = flatGlobalId1D();
    if (gid >= ctrl.activeCells) return;
    uint cellId = gid + 1u;

    uvec4 meta = cells[cellId].meta;
    int fx = int(unpackFx(meta.x));
    int fz = int(unpackFz(meta.x));
    uint lvl = cellLevel(meta.z);
    uint rockSelf = cellRockCode(meta.z);
    int span = int(1u << lvl);

    float zA = cells[cellId].geom.x;
    float hA = cells[cellId].geom.y;
    vec4 pred = cells[cellId].pred;

    float centerPredZ = 0.0;
    float centerPredX = 0.0;
    bool hasCenterZ = false;
    bool hasCenterX = false;

    float qxE = 0.0;
    if (pred.x != 0.0) {
        uint lvlE;
        uint nbE = amr_cellAtNear(cellId, fx, fz, lvl, fx + span, fz, lvlE);
        if (nbE != 0u && lvlE >= lvl) {
            centerPredZ = 0.5 * (cellPredNorth(cellId, fx, fz, lvl, span) + cellPredSouth(cellId, fx, fz, lvl, span));
            hasCenterZ = true;
            float transPred = 0.5 * (centerPredZ + cellCenterPredZ(nbE));
            uint rockE = cellRockCode(cells[nbE].meta.z);
            float zE = cells[nbE].geom.x;
            float hE = cells[nbE].geom.y;
            if (lvlE > lvl) projectCoarseMixed(nbE, fx, fz, lvl, true, zE, hE);
            qxE = resistFace(zA, hA, zE, hE, pred.x, transPred, params.dt_sec, rockSelf, rockE);
        }
    }

    float qzS = 0.0;
    if (pred.y != 0.0) {
        uint lvlS;
        uint nbS = amr_cellAtNear(cellId, fx, fz, lvl, fx, fz + span, lvlS);
        if (nbS != 0u && lvlS >= lvl) {
            centerPredX = 0.5 * (cellPredWest(cellId, fx, fz, lvl, span) + cellPredEast(cellId, fx, fz, lvl, span));
            hasCenterX = true;
            float transPred = 0.5 * (centerPredX + cellCenterPredX(nbS));
            uint rockS = cellRockCode(cells[nbS].meta.z);
            float zS = cells[nbS].geom.x;
            float hS = cells[nbS].geom.y;
            if (lvlS > lvl) projectCoarseMixed(nbS, fx, fz, lvl, false, zS, hS);
            qzS = resistFace(zA, hA, zS, hS, pred.y, transPred, params.dt_sec, rockSelf, rockS);
        }
    }

    float qW = 0.0;
    if (pred.z != 0.0) {
        uint lvlW;
        uint nbW = amr_cellAtNear(cellId, fx, fz, lvl, fx - 1, fz, lvlW);
        if (nbW != 0u && lvlW == lvl + 1u) {
            if (!hasCenterZ) {
                centerPredZ = 0.5 * (cellPredNorth(cellId, fx, fz, lvl, span) + cellPredSouth(cellId, fx, fz, lvl, span));
                hasCenterZ = true;
            }
            float transPred = 0.5 * (cellCenterPredZ(nbW) + centerPredZ);
            uint rockW = cellRockCode(cells[nbW].meta.z);
            float zW, hW;
            projectCoarseMixed(nbW, fx, fz, lvl, true, zW, hW);
            qW = resistFace(zW, hW, zA, hA, pred.z, transPred, params.dt_sec, rockW, rockSelf);
        }
    }

    float qN = 0.0;
    if (pred.w != 0.0) {
        uint lvlN;
        uint nbN = amr_cellAtNear(cellId, fx, fz, lvl, fx, fz - 1, lvlN);
        if (nbN != 0u && lvlN == lvl + 1u) {
            if (!hasCenterX) {
                centerPredX = 0.5 * (cellPredWest(cellId, fx, fz, lvl, span) + cellPredEast(cellId, fx, fz, lvl, span));
                hasCenterX = true;
            }
            float transPred = 0.5 * (cellCenterPredX(nbN) + centerPredX);
            uint rockN = cellRockCode(cells[nbN].meta.z);
            float zN, hN;
            projectCoarseMixed(nbN, fx, fz, lvl, false, zN, hN);
            qN = resistFace(zN, hN, zA, hA, pred.w, transPred, params.dt_sec, rockN, rockSelf);
        }
    }

    uvec4 newFlux = uvec4(
        floatBitsToUint(qxE),
        floatBitsToUint(qzS),
        floatBitsToUint(qW),
        floatBitsToUint(qN));
    if (cells[cellId].flux != newFlux) {
        cells[cellId].flux = newFlux;
    }
}
#endif

// ============================================================================
// PHASE 2: Unified 6-level donor volume limiting + W0 Shields stress
// ============================================================================
#if SURFACE_PHASE == 2
float tractionFace(float qOut, float zA, float hA, float zB, float hB) {
    float bedDiff;
    float faceDepth = faceDepthHydro(zA, hA, zB, hB, bedDiff);
    if (faceDepth <= 0.0) return 0.0;
    float velocity = qOut / faceDepth;
    return velocity * velocity / pow(faceDepth, 1.0 / 3.0);
}

void main() {
    uint gid = flatGlobalId1D();
    if (gid >= ctrl.activeCells) return;
    uint cellId = gid + 1u;

    vec4 geomSelf = cells[cellId].geom;
    if (geomSelf.w != 0.0) cells[cellId].geom.w = 0.0;
    float hA = geomSelf.y;
    if (hA <= 0.0) return;

    uvec4 meta = cells[cellId].meta;
    int fx = int(unpackFx(meta.x));
    int fz = int(unpackFz(meta.x));
    uint lvl = cellLevel(meta.z);
    int span = int(1u << lvl);
    int halfSpan = span >> 1;
    float widthM = 0.5 * float(span);

    // East side
    uint lvlE0;
    uint nbE0 = amr_cellAtNear(cellId, fx, fz, lvl, fx + span, fz, lvlE0);
    uint nbE1 = 0u;
    float outE0 = 0.0, outE1 = 0.0;
    bool eSplit = false;
    if (nbE0 != 0u) {
        if (lvlE0 >= lvl) {
            outE0 = max(readFaceAtomic(cellId, 0u), 0.0);
        } else {
            eSplit = true;
            outE0 = max(readFaceAtomic(nbE0, 2u), 0.0);
            uint lvlE1;
            nbE1 = amr_cellAt(fx + span, fz + halfSpan, lvlE1);
            if (nbE1 != 0u) outE1 = max(readFaceAtomic(nbE1, 2u), 0.0);
        }
    } else if (lvl >= 3u) {
        uint lvlE1;
        uint candE1 = amr_cellAt(fx + span, fz + halfSpan, lvlE1);
        if (candE1 != 0u && lvlE1 < lvl) {
            eSplit = true;
            nbE1 = candE1;
            outE1 = max(readFaceAtomic(nbE1, 2u), 0.0);
        }
    }

    // West side
    uint lvlW0;
    uint nbW0 = amr_cellAtNear(cellId, fx, fz, lvl, fx - 1, fz, lvlW0);
    uint nbW1 = 0u;
    float outW0 = 0.0, outW1 = 0.0;
    bool wSplit = false;
    if (nbW0 != 0u) {
        if (lvlW0 == lvl) {
            outW0 = max(-readFaceAtomic(nbW0, 0u), 0.0);
        } else if (lvlW0 == lvl + 1u) {
            outW0 = max(-readFaceAtomic(cellId, 2u), 0.0);
        } else {
            wSplit = true;
            outW0 = max(-readFaceAtomic(nbW0, 0u), 0.0);
            uint lvlW1;
            nbW1 = amr_cellAt(fx - 1, fz + halfSpan, lvlW1);
            if (nbW1 != 0u) outW1 = max(-readFaceAtomic(nbW1, 0u), 0.0);
        }
    } else if (lvl >= 3u) {
        uint lvlW1;
        uint candW1 = amr_cellAt(fx - 1, fz + halfSpan, lvlW1);
        if (candW1 != 0u && lvlW1 < lvl) {
            wSplit = true;
            nbW1 = candW1;
            outW1 = max(-readFaceAtomic(nbW1, 0u), 0.0);
        }
    }

    // South side
    uint lvlS0;
    uint nbS0 = amr_cellAtNear(cellId, fx, fz, lvl, fx, fz + span, lvlS0);
    uint nbS1 = 0u;
    float outS0 = 0.0, outS1 = 0.0;
    bool sSplit = false;
    if (nbS0 != 0u) {
        if (lvlS0 >= lvl) {
            outS0 = max(readFaceAtomic(cellId, 1u), 0.0);
        } else {
            sSplit = true;
            outS0 = max(readFaceAtomic(nbS0, 3u), 0.0);
            uint lvlS1;
            nbS1 = amr_cellAt(fx + halfSpan, fz + span, lvlS1);
            if (nbS1 != 0u) outS1 = max(readFaceAtomic(nbS1, 3u), 0.0);
        }
    } else if (lvl >= 3u) {
        uint lvlS1;
        uint candS1 = amr_cellAt(fx + halfSpan, fz + span, lvlS1);
        if (candS1 != 0u && lvlS1 < lvl) {
            sSplit = true;
            nbS1 = candS1;
            outS1 = max(readFaceAtomic(nbS1, 3u), 0.0);
        }
    }

    // North side
    uint lvlN0;
    uint nbN0 = amr_cellAtNear(cellId, fx, fz, lvl, fx, fz - 1, lvlN0);
    uint nbN1 = 0u;
    float outN0 = 0.0, outN1 = 0.0;
    bool nSplit = false;
    if (nbN0 != 0u) {
        if (lvlN0 == lvl) {
            outN0 = max(-readFaceAtomic(nbN0, 1u), 0.0);
        } else if (lvlN0 == lvl + 1u) {
            outN0 = max(-readFaceAtomic(cellId, 3u), 0.0);
        } else {
            nSplit = true;
            outN0 = max(-readFaceAtomic(nbN0, 1u), 0.0);
            uint lvlN1;
            nbN1 = amr_cellAt(fx + halfSpan, fz - 1, lvlN1);
            if (nbN1 != 0u) outN1 = max(-readFaceAtomic(nbN1, 1u), 0.0);
        }
    } else if (lvl >= 3u) {
        uint lvlN1;
        uint candN1 = amr_cellAt(fx + halfSpan, fz - 1, lvlN1);
        if (candN1 != 0u && lvlN1 < lvl) {
            nSplit = true;
            nbN1 = candN1;
            outN1 = max(-readFaceAtomic(nbN1, 1u), 0.0);
        }
    }

    float demE = eSplit ? 0.5 * (outE0 * params.dt_sec + outE1 * params.dt_sec) : (outE0 * params.dt_sec);
    float demW = wSplit ? 0.5 * (outW0 * params.dt_sec + outW1 * params.dt_sec) : (outW0 * params.dt_sec);
    float demS = sSplit ? 0.5 * (outS0 * params.dt_sec + outS1 * params.dt_sec) : (outS0 * params.dt_sec);
    float demN = nSplit ? 0.5 * (outN0 * params.dt_sec + outN1 * params.dt_sec) : (outN0 * params.dt_sec);

    precise float demand = (demE + demW) + (demS + demN);
    if (demand == 0.0) return;

    float available = max(0.0, hA * widthM);
    float scale = 1.0;
    if (demand > available) {
        scale = available / demand;
        if (eSplit) {
            if (outE0 > 0.0) writeFaceAtomic(nbE0, 2u, outE0 * scale);
            if (outE1 > 0.0) writeFaceAtomic(nbE1, 2u, outE1 * scale);
        } else if (outE0 > 0.0) {
            writeFaceAtomic(cellId, 0u, outE0 * scale);
        }

        if (wSplit) {
            if (outW0 > 0.0) writeFaceAtomic(nbW0, 0u, -(outW0 * scale));
            if (outW1 > 0.0) writeFaceAtomic(nbW1, 0u, -(outW1 * scale));
        } else if (outW0 > 0.0) {
            if (lvlW0 == lvl) writeFaceAtomic(nbW0, 0u, -(outW0 * scale));
            else writeFaceAtomic(cellId, 2u, -(outW0 * scale));
        }

        if (sSplit) {
            if (outS0 > 0.0) writeFaceAtomic(nbS0, 3u, outS0 * scale);
            if (outS1 > 0.0) writeFaceAtomic(nbS1, 3u, outS1 * scale);
        } else if (outS0 > 0.0) {
            writeFaceAtomic(cellId, 1u, outS0 * scale);
        }

        if (nSplit) {
            if (outN0 > 0.0) writeFaceAtomic(nbN0, 1u, -(outN0 * scale));
            if (outN1 > 0.0) writeFaceAtomic(nbN1, 1u, -(outN1 * scale));
        } else if (outN0 > 0.0) {
            if (lvlN0 == lvl) writeFaceAtomic(nbN0, 1u, -(outN0 * scale));
            else writeFaceAtomic(cellId, 3u, -(outN0 * scale));
        }
    }

    // Grain Shields stress excess (W0 = 0.5 m cells only).
    if (lvl != 0u) return;
    uint packedParent = packedParentIndexXZ(uint(fx) >> 2u, uint(fz) >> 2u);
    if (packedParent == UNMAPPED_PARENT_IDX) return;
    uint subcellIdx = ((uint(fz) & 3u) << 2u) | (uint(fx) & 3u);
    if (referenceCover(packedParent, reliefOffsetForPackedParent(packedParent), subcellIdx)
        + bedChangeAt(packedParent, subcellIdx) <= 0.0) return;

    float zA = geomSelf.x;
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
        float d50 = terrainGrain(packedParent);
        float grainN = min(params.manning_n, pow(d50, 1.0 / 6.0) / 21.1);
        cells[cellId].geom.w = max(0.0, grainN * grainN * stress / (1.65 * d50) - SHIELDS_CRIT);
    }
}
#endif

// ============================================================================
// PHASE 3: Continuity + Outlet Loss + Green-Ampt Infiltration + Bedload Enroll
// ============================================================================
#if SURFACE_PHASE == 3
float outletLoss(int outletIdx, uint subcellIdx, float zBedRelDatum, float depthMeters, out float subMomentum, float dtSec) {
    subMomentum = 0.0;
    uint col = subcellIdx & 3u, row = subcellIdx >> 2u;
    if ((outlets[outletIdx].stepX < 0 && col != 0u) || (outlets[outletIdx].stepX > 0 && col != 3u) ||
        (outlets[outletIdx].stepZ < 0 && row != 0u) || (outlets[outletIdx].stepZ > 0 && row != 3u)) return 0.0;
    float head = (outlets[outletIdx].controlDistanceMeters > 0.0)
        ? ((zBedRelDatum - (outlets[outletIdx].receiverElevAslMeters - params.datum_asl_m)) + depthMeters)
        : depthMeters;
    if (head <= 0.0 || depthMeters <= 0.0) return 0.0;
    float critDepth = 2.0 * min(head, depthMeters) / 3.0;
    float qOut = critDepth * sqrt(params.gravity_mps2 * critDepth);
    if (outlets[outletIdx].controlDistanceMeters > 0.0) {
        qOut = min(qOut, pow(depthMeters, 5.0 / 3.0)
                       * sqrt(head / outlets[outletIdx].controlDistanceMeters) / params.manning_n);
    }
    float subcellWidthM = 0.25 * params.dx_m;
    float flowLengthM = (outlets[outletIdx].stepX != 0 || outlets[outletIdx].stepZ != 0) ? subcellWidthM : params.dx_m;
    float dh = min(min(depthMeters, head), qOut * dtSec / flowLengthM);
    subMomentum = dh * subcellWidthM * subcellWidthM * (dh * flowLengthM / dtSec) / critDepth;
    return dh;
}

void addGatherParent(uint logicalParent) {
    uint packedParent = packedParentIndex(logicalParent);
    if (packedParent == UNMAPPED_PARENT_IDX || (terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) == 0u) return;
    uint epoch = ctrl.bedEpoch;
    if (atomicExchange(bedStamps[packedParent].y, epoch) != epoch) {
        uint slot = atomicAdd(ctrl.bedGatherCount, 1u);
        if (slot < params.cell_count) {
            bedGatherList[slot] = logicalParent;
            uint groups = (slot >> 7u) + 1u;
            uint wgY = max(1u, ctrl.bedGatherDisp.y);
            atomicMax(ctrl.bedGatherDisp.x, (groups + wgY - 1u) / wgY);
        }
        if ((params.flags & ADAPTIVE_FLAG_SPARSE_BED) != 0u && bedSlotAt(packedParent) == 0u) {
            atomicAdd(ctrl.bedRequests, 1u);
        }
    }
}

float cellNetFlux(uint cid, int cx, int cz, uint cellLvl, int cellSpan, uint faceDir, float dtSec) {
    uint id0, id1, comp;
    if (amr_resolveFace(cid, cx, cz, cellLvl, cellSpan, faceDir, id0, id1, comp)) {
        precise float f0 = (id0 != 0u) ? (getFlux(id0, comp) * dtSec) : 0.0;
        precise float f1 = (id1 != 0u) ? (getFlux(id1, comp) * dtSec) : 0.0;
        return 0.5 * (f0 + f1);
    }
    return (id0 != 0u) ? (getFlux(id0, comp) * dtSec) : 0.0;
}

void main() {
    uint gid = flatGlobalId1D();
    if (gid >= ctrl.activeCells) return;
    uint cellId = gid + 1u;

    uvec4 meta = cells[cellId].meta;
    int fx = int(unpackFx(meta.x));
    int fz = int(unpackFz(meta.x));
    uint lvl = cellLevel(meta.z);
    int span = int(1u << lvl);
    float widthM = 0.5 * float(span);
    float dtSec = params.dt_sec;

    // Multiply each face flux by dtSec before averaging on 2:1 mixed faces for exact pairwise conservation.
    precise float netE = cellNetFlux(cellId, fx, fz, lvl, span, 0u, dtSec);
    precise float netW = cellNetFlux(cellId, fx, fz, lvl, span, 2u, dtSec);
    precise float netS = cellNetFlux(cellId, fx, fz, lvl, span, 1u, dtSec);
    precise float netN = cellNetFlux(cellId, fx, fz, lvl, span, 3u, dtSec);

    vec4 geomSelf = cells[cellId].geom;
    float depthPrev = geomSelf.y;
    float carryPrev = geomSelf.z;

    precise float totalDtQ = (netW - netE) + (netN - netS);
    precise float div = (totalDtQ / widthM) - carryPrev;
    precise float routed = depthPrev + div;
    precise float transportErr = (routed - depthPrev) - div;
    float depthCur = max(0.0, routed);
    float err = routed > 0.0 ? transportErr : 0.0;

    uint logicalParent = meta.y;
    uint pxSelf = uint(fx) >> 2u;
    uint pzSelf = uint(fz) >> 2u;
    uint packedParent = packedParentIndexXZ(pxSelf, pzSelf);
    if (packedParent == UNMAPPED_PARENT_IDX) return;
    uint flags = meta.z;
    bool isOutlet = (lvl == 0u) && cellIsOutlet(flags);
    uint subcellIdx = ((uint(fz) & 3u) << 2u) | (uint(fx) & 3u);

    float outletDh = 0.0;
    float outletMom = 0.0;
    if (isOutlet) {
        float depthPreOutlet = depthCur;
        for (int f = 0; f < outlets.length(); f++) {
            if (outlets[f].logicalCellIdx == logicalParent) {
                outletDh = outletLoss(f, subcellIdx, geomSelf.x, depthCur, outletMom, dtSec);
                float flowLen = (outlets[f].stepX != 0 || outlets[f].stepZ != 0) ? (0.25 * params.dx_m) : params.dx_m;
                outlets[f].boundary[subcellIdx] = vec2(outletDh * flowLen / dtSec, depthPreOutlet);
                break;
            }
        }
        precise float before = depthCur;
        precise float after = before - outletDh;
        precise float off = (after - before) + outletDh;
        err += off;
        depthCur = after;
    }

    float depthFinal = 0.0;
    float carryFinal = 0.0;
    uint denomTicks = max(1u, ctrl.ticks);
    float tickFrac = 1.0 / float(denomTicks);

    // Exact permanent 2 m Green-Ampt infiltration + distributed interval supply
    if (lvl <= 2u) {
        float inputDepth = max(0.0, parentWork[packedParent].supplyAndDepth.x) * tickFrac;
        if (depthCur <= 0.0 && inputDepth <= 0.0) {
            if (lvl <= 1u) {
                vec4 curPred = cells[cellId].pred;
                if (curPred.x != 0.0 || curPred.y != outletDh || curPred.z != outletMom) {
                    cells[cellId].pred.x = 0.0;
                    cells[cellId].pred.y = outletDh;
                    cells[cellId].pred.z = outletMom;
                }
            }
        } else {
            ParentWork pw = parentWork[packedParent];
            float regNow = max(0.0, terrainSoil(packedParent) + bedMeanAt(packedParent));
            float cap = infiltrationCapacityMeters(
                regNow, pw.soilWaterAndInfil.x, pw.soilWaterAndInfil.y,
                dtSec, params.k_sat_vert_mps, params.psi_f_m, params.theta_e);

            precise float priorH = depthCur;
            precise float available = priorH + inputDepth;
            precise float take = min(available, cap);
            precise float change = (inputDepth - take) - err;
            precise float valueNow = priorH + change;
            precise float rounding = (valueNow - priorH) - change;
            depthFinal = (take == available) ? 0.0 : max(0.0, valueNow);
            carryFinal = depthFinal > 0.0 ? rounding : 0.0;

            if (lvl <= 1u) {
                cells[cellId].pred.x = take;
                cells[cellId].pred.y = outletDh;
                cells[cellId].pred.z = outletMom;
            } else if (take > 0.0) {
                addSoilKahan(packedParent, take);
            }
        }
    } else {
        // W3 / W4 / W5 supercell: exact per-2m-parent Green-Ampt uptake over all B x B parents
        uint sideParents = 1u << (lvl - 2u);
        float invArea = 1.0 / float(sideParents * sideParents);
        precise float sumRain = 0.0;
        precise float sumTake = 0.0;
        bool allDrained = true;
        for (uint dz = 0u; dz < sideParents; dz++) {
            for (uint dx = 0u; dx < sideParents; dx++) {
                uint pq = packedParentIndexXZ(pxSelf + dx, pzSelf + dz);
                if (pq == UNMAPPED_PARENT_IDX) continue;
                float rainQ = max(0.0, parentWork[pq].supplyAndDepth.x) * tickFrac;
                if (depthCur <= 0.0 && rainQ <= 0.0) continue;
                ParentWork pw = parentWork[pq];
                sumRain += rainQ;
                float regQ = max(0.0, terrainSoil(pq) + bedMeanAt(pq));
                float capQ = infiltrationCapacityMeters(
                    regQ, pw.soilWaterAndInfil.x, pw.soilWaterAndInfil.y,
                    dtSec, params.k_sat_vert_mps, params.psi_f_m, params.theta_e);
                precise float availQ = depthCur + rainQ;
                precise float takeQ = min(availQ, capQ);
                if (takeQ < availQ) allDrained = false;
                sumTake += takeQ;
                if (takeQ > 0.0) addSoilKahan(pq, takeQ);
            }
        }
        precise float meanRain = sumRain * invArea;
        precise float meanTake = sumTake * invArea;
        precise float priorH = depthCur;
        precise float change = (meanRain - meanTake) - err;
        precise float valueNow = priorH + change;
        precise float rounding = (valueNow - priorH) - change;
        depthFinal = allDrained ? 0.0 : max(0.0, valueNow);
        carryFinal = depthFinal > 0.0 ? rounding : 0.0;
    }

    if (depthFinal != depthPrev || carryFinal != carryPrev) {
        cells[cellId].geom.y = depthFinal;
        cells[cellId].geom.z = carryFinal;
    }

    if (cellIsDryCollar(flags) && depthFinal > 0.0) {
        atomicOr(ctrl.dryCollarWetted, 1u);
        cells[cellId].meta.z = flags & ~CELL_META_DRYCOLLAR;
    }

    // Wave-speed dyadic refinement trigger
    if (depthFinal > 0.0) {
        float subcellWidthM = 0.25 * params.dx_m;
        if (2.0 * params.gravity_mps2 * depthFinal * dtSec * dtSec >= subcellWidthM * subcellWidthM) {
            atomicMax(ctrl.newPeak, floatBitsToUint(depthFinal));
        }
    }

    // Stress-compacted bedload enrollment (W0 cells with excess shear or active outlet sediment export)
    if (lvl == 0u) {
        bool enrollBed = (cells[cellId].geom.w > 0.0)
            || (isOutlet && outletDh > 0.0
                && (referenceCover(packedParent, reliefOffsetForPackedParent(packedParent), subcellIdx)
                    + bedChangeAt(packedParent, subcellIdx) > 0.0));
        if (enrollBed) {
            uint epoch = ctrl.bedEpoch;
            if (atomicExchange(bedStamps[packedParent].x, epoch) != epoch) {
                uint dSlot = atomicAdd(ctrl.bedDonorCount, 1u);
                uint baseId = dirBase(dir[packedParent]);
                if (dSlot < params.bed_donor_capacity) {
                    bedDonorList[dSlot] = logicalParent;
                    cells[baseId].meta.w = dSlot;
                    uint groups = (dSlot >> 3u) + 1u;
                    uint wgY = max(1u, ctrl.bedDonorDisp.y);
                    atomicMax(ctrl.bedDonorDisp.x, (groups + wgY - 1u) / wgY);
                    addGatherParent(logicalParent);
                    if (pxSelf > 0u)                 addGatherParent(logicalParent - 1u);
                    if (pxSelf + 1u < params.width)  addGatherParent(logicalParent + 1u);
                    if (pzSelf > 0u)                 addGatherParent(logicalParent - params.width);
                    if (pzSelf + 1u < params.height) addGatherParent(logicalParent + params.width);
                } else {
                    cells[baseId].meta.w = UNMAPPED_PARENT_IDX;
                    atomicOr(ctrl.overflowFlags, OVERFLOW_BED_DONOR);
                }
            }
        }
    }
}
#endif

// ============================================================================
// PHASE 4: Race-free W0/W1 parent Green-Ampt soil & outlet ledger reduction
// ============================================================================
#if SURFACE_PHASE == 4
void main() {
    uint gid = flatGlobalId1D();
    if (gid >= ctrl.fineParentCount) return;

    uint logicalParent = fineParents[gid];
    uint packedParent = packedParentIndex(logicalParent);
    if (packedParent == UNMAPPED_PARENT_IDX) return;
    uint entry = dir[packedParent];
    if (entry == 0u) return;
    uint lvl = dirLevel(entry);
    uint baseId = dirBase(entry);
    uint subCount = (lvl == 0u) ? 16u : 4u;

    precise float absorbed = 0.0;
    for (uint k = 0u; k < subCount; k++) {
        absorbed += cells[baseId + k].pred.x;
    }
    if (absorbed > 0.0) {
        float meanTake = absorbed * ((lvl == 0u) ? 0.0625 : 0.25);
        addSoilKahan(packedParent, meanTake);
    }

    if (lvl == 0u && (terrainFlags(packedParent) & TERRAIN_FLAG_OUTLET) != 0u) {
        float lossSum = 0.0;
        float momSum = 0.0;
        for (uint k = 0u; k < 16u; k++) {
            lossSum += cells[baseId + k].pred.y;
            momSum += cells[baseId + k].pred.z;
        }
        if (lossSum > 0.0) {
            for (int f = 0; f < outlets.length(); f++) {
                if (outlets[f].logicalCellIdx == logicalParent) {
                    outlets[f].volumeM3 += (lossSum * 0.0625) * params.dx_m * params.dx_m;
                    outlets[f].momentumM4PerSec += momSum;
                    break;
                }
            }
        }
    }
}
#endif
