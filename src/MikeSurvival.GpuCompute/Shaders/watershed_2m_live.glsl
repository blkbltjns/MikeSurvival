#version 450
// Packs an 80x80 live display window (one 74-word record per 2 m parent) in native solver word order.
layout(local_size_x = 8, local_size_y = 8) in;

// @watershed_amr_common

// 74-word per-parent LiveWindow record layout (exact mirror of C# LiveWindowLayout):
//   [0..7]   : DynCell (8 floats: swe, soilWater, surfDepth, cumInfil, qxE, qzS, canopyStore, lossAccum)
//   [8]      : mean bed elevation delta (m)
//   [9]      : surface ice thickness (m)
//   [10..25] : 16 subcell mobile bed elevation deltas (m)
//   [26..41] : 16 subcell water depths (m)
//   [42..57] : 16 subcell east unit discharges qx (m^2/s)
//   [58..73] : 16 subcell south unit discharges qz (m^2/s)
const uint LIVE_RECORD_WORDS       = 74u;
const uint LIVE_OFFSET_BED_MEAN    = 8u;
const uint LIVE_OFFSET_ICE         = 9u;
const uint LIVE_OFFSET_BED_PATCH   = 10u;
const uint LIVE_OFFSET_SUB_DEPTH   = 26u;
const uint LIVE_OFFSET_SUB_QX      = 42u;
const uint LIVE_OFFSET_SUB_QZ      = 58u;
const uint LIVE_SUBCELL_WORDS      = 48u;

layout(push_constant) uniform Window {
    int  width;
    int  height;
    int  x0;
    int  z0;
    uint useLiveRoutingCells;
};

layout(binding = 0, std430) readonly buffer Dynamic       { uint state[]; };
layout(binding = 1, std430) readonly buffer Bed           { uint bed[]; };
layout(binding = 2, std430) buffer Display                { uint result[]; };

#define PAGE_WIDTH width
#define PAGE_BINDING 3
// @watershed_pages

layout(binding = 4, std430) readonly buffer CellsBuf      { Cell cells[]; };
layout(binding = 5, std430) readonly buffer DirBuf        { uint dir[]; };
layout(binding = 6, std430) readonly buffer ParentWorkBuf { ParentWork parentWork[]; };
layout(binding = 7, std430) readonly buffer ControlBuf    { AdaptiveControl ctrl; };

#define AMR_PREFIX amr_
#define AMR_WIDTH width
#define AMR_HEIGHT height
#define AMR_DIR_BUF dir
#define AMR_CELLS_BUF cells
// @watershed_amr_access

void main() {
    if (gl_GlobalInvocationID.xy == uvec2(0u)) {
        result[LIVE_RECORD_WORDS * gl_NumWorkGroups.x * gl_NumWorkGroups.y * 64u] = ctrl.activeParents;
    }

    ivec2 cellCoord = ivec2(x0, z0) + ivec2(gl_GlobalInvocationID.xy);
    // The host also checks window and ownership before accessing a record.
    if (cellCoord.x < 0 || cellCoord.y < 0 || cellCoord.x >= width || cellCoord.y >= height) return;

    uint n = storageCount;
    uint packedIdx = packedParentIndexXZ(uint(cellCoord.x), uint(cellCoord.y));
    if (packedIdx == UNMAPPED_PARENT_IDX) return;

    uint dst = LIVE_RECORD_WORDS * (gl_GlobalInvocationID.y * gl_NumWorkGroups.x * 8u + gl_GlobalInvocationID.x);
    for (uint j = 0u; j < 8u; j++) result[dst + j] = state[8u * packedIdx + j];
    result[dst + LIVE_OFFSET_BED_MEAN] = bed[packedIdx];
    result[dst + LIVE_OFFSET_ICE]      = bed[n + packedIdx];

    uint bedPatchSlot = bed[2u * n + packedIdx];
    for (uint j = 0u; j < 16u; j++) {
        result[dst + LIVE_OFFSET_BED_PATCH + j] = (bedPatchSlot == 0u)
            ? 0u
            : bed[3u * n + 1u + 16u * (bedPatchSlot - 1u) + j];
    }

    uint entry = dir[packedIdx];
    if (entry == 0u) {
        for (uint j = 0u; j < LIVE_SUBCELL_WORDS; j++) result[dst + LIVE_OFFSET_SUB_DEPTH + j] = 0u;
        return;
    }

    uint lvl = dirLevel(entry);
    uint base = dirBase(entry);
    float meanDepthMeters = 0.0;
    vec2 parentFluxM2ps = vec2(0.0);

    if (lvl == 0u) {
        precise float vol = 0.0, carry = 0.0;
        for (uint k = 0u; k < 16u; k++) {
            Cell c = cells[base + k];
            float hk = c.geom.y;
            precise float inc = hk - carry;
            precise float upd = vol + inc;
            carry = (upd - vol) - inc;
            vol = upd;
            result[dst + LIVE_OFFSET_SUB_DEPTH + k] = floatBitsToUint(hk);
            result[dst + LIVE_OFFSET_SUB_QX + k]    = c.flux.x;
            result[dst + LIVE_OFFSET_SUB_QZ + k]    = c.flux.y;
            if ((k & 3u) == 3u) parentFluxM2ps.x += uintBitsToFloat(c.flux.x);
            if (k >= 12u)       parentFluxM2ps.y += uintBitsToFloat(c.flux.y);
        }
        meanDepthMeters = vol * 0.0625;
        parentFluxM2ps *= 0.25;
    } else if (lvl == 1u) {
        float hq[4];
        for (uint q = 0u; q < 4u; q++) hq[q] = cells[base + q].geom.y;
        meanDepthMeters = 0.25 * ((hq[0] + hq[1]) + (hq[2] + hq[3]));
        int fx0 = cellCoord.x * 4;
        int fz0 = cellCoord.y * 4;
        float qx[4];
        float qz[4];
        for (uint q = 0u; q < 4u; q++) {
            int fx = fx0 + int(q & 1u) * 2;
            int fz = fz0 + int(q & 2u);
            qx[q] = amr_cellEastFlux(base + q, fx, fz, 1u, 2);
            qz[q] = amr_cellSouthFlux(base + q, fx, fz, 1u, 2);
        }
        parentFluxM2ps.x = 0.5 * (qx[1] + qx[3]);
        parentFluxM2ps.y = 0.5 * (qz[2] + qz[3]);
        for (uint k = 0u; k < 16u; k++) {
            uint q = ((k >> 2u) & 2u) | ((k & 3u) >> 1u);
            result[dst + LIVE_OFFSET_SUB_DEPTH + k] = floatBitsToUint(hq[q]);
            result[dst + LIVE_OFFSET_SUB_QX + k]    = floatBitsToUint(qx[q]);
            result[dst + LIVE_OFFSET_SUB_QZ + k]    = floatBitsToUint(qz[q]);
        }
    } else if (lvl == 2u) {
        meanDepthMeters = cells[base].geom.y;
        uint hBits = floatBitsToUint(meanDepthMeters);
        int fx0 = cellCoord.x * 4;
        int fz0 = cellCoord.y * 4;
        parentFluxM2ps.x = amr_cellEastFlux(base, fx0, fz0, 2u, 4);
        parentFluxM2ps.y = amr_cellSouthFlux(base, fx0, fz0, 2u, 4);
        uint fxBits = floatBitsToUint(parentFluxM2ps.x);
        uint fzBits = floatBitsToUint(parentFluxM2ps.y);
        for (uint k = 0u; k < 16u; k++) {
            result[dst + LIVE_OFFSET_SUB_DEPTH + k] = hBits;
            result[dst + LIVE_OFFSET_SUB_QX + k]    = fxBits;
            result[dst + LIVE_OFFSET_SUB_QZ + k]    = fzBits;
        }
    } else {
        Cell c = cells[base];
        meanDepthMeters = c.geom.y;
        uint hBits = floatBitsToUint(meanDepthMeters);
        int superOriginFx = int(unpackFx(c.meta.x));
        int superOriginFz = int(unpackFz(c.meta.x));
        int superSpanCells = int(1u << lvl);
        parentFluxM2ps.x = 0.5 * (amr_cellWestFlux(base, superOriginFx, superOriginFz, lvl, superSpanCells)
                                + amr_cellEastFlux(base, superOriginFx, superOriginFz, lvl, superSpanCells));
        parentFluxM2ps.y = 0.5 * (amr_cellNorthFlux(base, superOriginFx, superOriginFz, lvl, superSpanCells)
                                + amr_cellSouthFlux(base, superOriginFx, superOriginFz, lvl, superSpanCells));
        uint fxBits = floatBitsToUint(parentFluxM2ps.x);
        uint fzBits = floatBitsToUint(parentFluxM2ps.y);
        for (uint k = 0u; k < 16u; k++) {
            result[dst + LIVE_OFFSET_SUB_DEPTH + k] = hBits;
            result[dst + LIVE_OFFSET_SUB_QX + k]    = fxBits;
            result[dst + LIVE_OFFSET_SUB_QZ + k]    = fzBits;
        }
    }

    if (useLiveRoutingCells != 0u) {
        ParentWork pw = parentWork[packedIdx];
        result[dst + 1u] = floatBitsToUint(pw.soilWaterAndInfil.x);
        result[dst + 2u] = floatBitsToUint(meanDepthMeters);
        result[dst + 3u] = floatBitsToUint(pw.soilWaterAndInfil.y);
        result[dst + 4u] = floatBitsToUint(meanDepthMeters > 0.0 ? parentFluxM2ps.x : 0.0);
        result[dst + 5u] = floatBitsToUint(meanDepthMeters > 0.0 ? parentFluxM2ps.y : 0.0);
    }
}
