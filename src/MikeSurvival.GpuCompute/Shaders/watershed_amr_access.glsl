// Shared adaptive surface-water directory/cell access, directional face-flux
// readers, and W0..W5 parent reduction helpers.
// Included via `// @watershed_amr_access` (NEVER `#include`) AFTER
// `// @watershed_amr_common` and `// @watershed_pages`.
//
// Caller-configured macros (all #undef'd at end of snippet for safe multi-inclusion):
//   AMR_PREFIX               : identifier prefix (e.g. amr_, cur_, next_)
//   AMR_WIDTH                : basin logical width expression (e.g. params.width)
//   AMR_HEIGHT               : basin logical height expression (e.g. params.height)
//   AMR_DIR_BUF              : directory array identifier (e.g. dir, dirCur, dirNext)
//   AMR_CELLS_BUF            : cell array identifier (e.g. cells, cellsCur, cellsNext)
//   AMR_NO_FLUX_HELPERS      : optional; omit directional face-flux readers
//   AMR_USE_NEAR_IN_FLUX     : optional; use cellAtNear for primary face tap
//   AMR_INCLUDE_PARENT_SUMMARY : optional; define summarizeParent(entry, px, pz, out meanH, out q)

#define AMR_CAT2(a, b) a##b
#define AMR_CAT(a, b) AMR_CAT2(a, b)
#define AMR_SYM(name) AMR_CAT(AMR_PREFIX, name)

uint AMR_SYM(cellAt)(int fx, int fz, out uint lvl) {
    int maxFx = int(AMR_WIDTH) * 4;
    int maxFz = int(AMR_HEIGHT) * 4;
    if (fx < 0 || fz < 0 || fx >= maxFx || fz >= maxFz) {
        lvl = 0u;
        return 0u;
    }
    uint pi = packedParentIndexXZ(uint(fx) >> 2u, uint(fz) >> 2u);
    if (pi == UNMAPPED_PARENT_IDX) {
        lvl = 0u;
        return 0u;
    }
    uint entry = AMR_DIR_BUF[pi];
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

// Zero-lookup same-parent fast path for W0 (75% of cardinal faces) and W1 (50% of cardinal faces).
uint AMR_SYM(cellAtNear)(uint selfId, int selfFx, int selfFz, uint selfLvl,
                         int fx, int fz, out uint lvl) {
    if (selfLvl <= 1u && (((uint(fx) ^ uint(selfFx)) | (uint(fz) ^ uint(selfFz))) < 4u)) {
        lvl = selfLvl;
        if (selfLvl == 0u) {
            return uint(int(selfId) + (fx - selfFx) + ((fz - selfFz) << 2));
        }
        uint selfOff = (uint(selfFz) & 2u) | ((uint(selfFx) & 2u) >> 1u);
        uint nbOff   = (uint(fz) & 2u) | ((uint(fx) & 2u) >> 1u);
        return (selfId - selfOff) + nbOff;
    }
    return AMR_SYM(cellAt)(fx, fz, lvl);
}

// Resolves the 1-cell (equal or 2:1 coarser neighbor) or 2-cell (2:1 finer neighbor) face
// ownership along faceDir (0=East, 1=South, 2=West, 3=North).
// Returns true for a 2:1 split face (caller averages 0.5 * (f0 + f1), treating id == 0u as 0.0)
// and false for a single face (id0 == 0u means inactive/boundary -> 0.0).
bool AMR_SYM(resolveFace)(
    uint cid, int cx, int cz, uint cellLvl, int cellSpan, uint faceDir,
    out uint id0, out uint id1, out uint comp)
{
    bool isPositive = (faceDir < 2u);
    bool alongX = ((faceDir & 1u) == 0u);
    uint baseComp = faceDir & 1u;
    uint mixComp = baseComp + 2u;

    int nx0 = alongX ? (isPositive ? (cx + cellSpan) : (cx - 1)) : cx;
    int nz0 = alongX ? cz : (isPositive ? (cz + cellSpan) : (cz - 1));

    uint l0;
#ifdef AMR_USE_NEAR_IN_FLUX
    uint n0 = AMR_SYM(cellAtNear)(cid, cx, cz, cellLvl, nx0, nz0, l0);
#else
    uint n0 = AMR_SYM(cellAt)(nx0, nz0, l0);
#endif

    id0 = 0u;
    id1 = 0u;
    comp = baseComp;

    if (n0 != 0u) {
        if (isPositive) {
            if (l0 >= cellLvl) {
                id0 = cid;
                comp = baseComp;
                return false;
            }
        } else {
            if (l0 == cellLvl) {
                id0 = n0;
                comp = baseComp;
                return false;
            }
            if (l0 == cellLvl + 1u) {
                id0 = cid;
                comp = mixComp;
                return false;
            }
        }
    } else if (cellLvl < 3u) {
        return false;
    }

    int nx1 = alongX ? nx0 : (nx0 + (cellSpan >> 1));
    int nz1 = alongX ? (nz0 + (cellSpan >> 1)) : nz0;
    uint l1;
    uint n1 = AMR_SYM(cellAt)(nx1, nz1, l1);
    if (n0 == 0u && (n1 == 0u || l1 >= cellLvl)) {
        return false;
    }

    comp = isPositive ? mixComp : baseComp;
    id0 = n0;
    id1 = (n1 != 0u && l1 < cellLvl) ? n1 : 0u;
    return true;
}

#ifndef AMR_NO_FLUX_HELPERS
float AMR_SYM(getFlux)(uint id, uint comp) {
    return uintBitsToFloat(AMR_CELLS_BUF[id].flux[comp]);
}

float AMR_SYM(cellFaceFlux)(uint cid, int cx, int cz, uint cellLvl, int cellSpan, uint faceDir) {
    uint id0, id1, comp;
    if (AMR_SYM(resolveFace)(cid, cx, cz, cellLvl, cellSpan, faceDir, id0, id1, comp)) {
        float f0 = (id0 != 0u) ? AMR_SYM(getFlux)(id0, comp) : 0.0;
        float f1 = (id1 != 0u) ? AMR_SYM(getFlux)(id1, comp) : 0.0;
        return 0.5 * (f0 + f1);
    }
    return (id0 != 0u) ? AMR_SYM(getFlux)(id0, comp) : 0.0;
}

float AMR_SYM(cellEastFlux)(uint cid, int cx, int cz, uint cellLvl, int cellSpan) {
    return AMR_SYM(cellFaceFlux)(cid, cx, cz, cellLvl, cellSpan, 0u);
}

float AMR_SYM(cellWestFlux)(uint cid, int cx, int cz, uint cellLvl, int cellSpan) {
    return AMR_SYM(cellFaceFlux)(cid, cx, cz, cellLvl, cellSpan, 2u);
}

float AMR_SYM(cellSouthFlux)(uint cid, int cx, int cz, uint cellLvl, int cellSpan) {
    return AMR_SYM(cellFaceFlux)(cid, cx, cz, cellLvl, cellSpan, 1u);
}

float AMR_SYM(cellNorthFlux)(uint cid, int cx, int cz, uint cellLvl, int cellSpan) {
    return AMR_SYM(cellFaceFlux)(cid, cx, cz, cellLvl, cellSpan, 3u);
}

#ifdef AMR_INCLUDE_PARENT_SUMMARY
// Reduces active W0..W5 cell(s) owned by a 2 m parent into mean depth (m) and parent unit discharge (m^2/s).
void AMR_SYM(summarizeParent)(uint entry, int parentX, int parentZ, out float meanDepthMeters, out vec2 parentFluxM2ps) {
    uint lvl = dirLevel(entry);
    uint base = dirBase(entry);
    meanDepthMeters = 0.0;
    parentFluxM2ps = vec2(0.0);

    if (lvl == 0u) {
        precise float vol = 0.0, carry = 0.0;
        for (uint k = 0u; k < 16u; k++) {
            precise float inc = AMR_CELLS_BUF[base + k].geom.y - carry;
            precise float upd = vol + inc;
            carry = (upd - vol) - inc;
            vol = upd;
        }
        meanDepthMeters = vol * 0.0625;
        if (meanDepthMeters > 0.0) {
            vec2 flow = vec2(0.0);
            for (uint r = 0u; r < 4u; r++) {
                flow.x += AMR_SYM(getFlux)(base + r * 4u + 3u, 0u);
                flow.y += AMR_SYM(getFlux)(base + 12u + r, 1u);
            }
            parentFluxM2ps = flow * 0.25;
        }
    } else if (lvl == 1u) {
        meanDepthMeters = 0.25 * ((AMR_CELLS_BUF[base].geom.y + AMR_CELLS_BUF[base + 1u].geom.y)
                                + (AMR_CELLS_BUF[base + 2u].geom.y + AMR_CELLS_BUF[base + 3u].geom.y));
        if (meanDepthMeters > 0.0) {
            int fx0 = parentX * 4;
            int fz0 = parentZ * 4;
            parentFluxM2ps.x = 0.5 * (AMR_SYM(cellEastFlux)(base + 1u, fx0 + 2, fz0, 1u, 2)
                                    + AMR_SYM(cellEastFlux)(base + 3u, fx0 + 2, fz0 + 2, 1u, 2));
            parentFluxM2ps.y = 0.5 * (AMR_SYM(cellSouthFlux)(base + 2u, fx0, fz0 + 2, 1u, 2)
                                    + AMR_SYM(cellSouthFlux)(base + 3u, fx0 + 2, fz0 + 2, 1u, 2));
        }
    } else if (lvl == 2u) {
        meanDepthMeters = AMR_CELLS_BUF[base].geom.y;
        if (meanDepthMeters > 0.0) {
            int fx0 = parentX * 4;
            int fz0 = parentZ * 4;
            parentFluxM2ps.x = AMR_SYM(cellEastFlux)(base, fx0, fz0, 2u, 4);
            parentFluxM2ps.y = AMR_SYM(cellSouthFlux)(base, fx0, fz0, 2u, 4);
        }
    } else {
        Cell cell = AMR_CELLS_BUF[base];
        meanDepthMeters = cell.geom.y;
        if (meanDepthMeters > 0.0) {
            int superOriginFx = int(unpackFx(cell.meta.x));
            int superOriginFz = int(unpackFz(cell.meta.x));
            int superSpanCells = int(1u << lvl);
            parentFluxM2ps.x = 0.5 * (AMR_SYM(cellWestFlux)(base, superOriginFx, superOriginFz, lvl, superSpanCells)
                                    + AMR_SYM(cellEastFlux)(base, superOriginFx, superOriginFz, lvl, superSpanCells));
            parentFluxM2ps.y = 0.5 * (AMR_SYM(cellNorthFlux)(base, superOriginFx, superOriginFz, lvl, superSpanCells)
                                    + AMR_SYM(cellSouthFlux)(base, superOriginFx, superOriginFz, lvl, superSpanCells));
        }
    }
}
#endif
#endif

#undef AMR_SYM
#undef AMR_CAT
#undef AMR_CAT2
#undef AMR_PREFIX
#undef AMR_WIDTH
#undef AMR_HEIGHT
#undef AMR_DIR_BUF
#undef AMR_CELLS_BUF
#ifdef AMR_NO_FLUX_HELPERS
#undef AMR_NO_FLUX_HELPERS
#endif
#ifdef AMR_USE_NEAR_IN_FLUX
#undef AMR_USE_NEAR_IN_FLUX
#endif
#ifdef AMR_INCLUDE_PARENT_SUMMARY
#undef AMR_INCLUDE_PARENT_SUMMARY
#endif
