// Shared mobile-bed SSBO helpers and local subcell bed slope/offset reconstruction.
// Included via `// @watershed_bed_common` (NEVER `#include`) AFTER
// `// @watershed_terrain`, `// @watershed_pages`, `// @watershed_profiles`,
// and declarations of `bedWords[]` and `params` (when `BED_INCLUDE_SLOPE_HELPERS` is defined).
//
// Five-section layout of `bedWords[]` (indexed by packed parent count N = storageCount):
//   Section 0 [0 .. N - 1]                         : float bits — mean bed elevation delta (m)
//   Section 1 [N .. 2*N - 1]                       : float bits — surface ice thickness (m)
//   Section 2 [2*N .. 3*N - 1]                     : uint — 1-based persistent 4x4 patch slot (0 = unmodified)
//   Section 3 [3*N]                                : uint — atomic count of allocated patch slots
//   Section 4 [3*N + 1 + 16*(slot - 1) .. +15]     : float bits — 16 subcell bed deltas (m) for slot >= 1

bool validParent(uint logicalIdx) {
    uint pi = packedParentIndex(logicalIdx);
    return pi != UNMAPPED_PARENT_IDX && (terrainFlags(pi) & TERRAIN_FLAG_IN_BASIN) != 0u;
}

uint bedPatchStart(uint slot) {
    return 3u * storageCount + 1u + 16u * (slot - 1u);
}

float bedMeanAt(uint packedParentIdx) {
    return uintBitsToFloat(bedWords[packedParentIdx]);
}

uint bedSlotAt(uint packedParentIdx) {
    return bedWords[2u * storageCount + packedParentIdx];
}

float bedChangeForSlot(uint slot, uint subcellIdx) {
    return slot == 0u ? 0.0 : uintBitsToFloat(bedWords[bedPatchStart(slot) + subcellIdx]);
}

float bedChangeAt(uint packedParentIdx, uint subcellIdx) {
    return bedChangeForSlot(bedSlotAt(packedParentIdx), subcellIdx);
}

#ifdef BED_INCLUDE_SLOPE_HELPERS
// Minmod-limited rise per 0.5 m subcell (dx / 4) along one parent axis.
// Resolves pL, pC, pR once per axis call instead of repeated page-directory lookups.
float parentAxisGrade(uint logicalIdx, uint stride) {
    uint x = logicalIdx % params.width;
    if ((stride == 1u && (x == 0u || x + 1u == params.width))
        || logicalIdx < stride
        || logicalIdx + stride >= params.width * params.height) {
        return 0.0;
    }
    uint pL = packedParentIndex(logicalIdx - stride);
    if (pL == UNMAPPED_PARENT_IDX || (terrainFlags(pL) & TERRAIN_FLAG_IN_BASIN) == 0u) return 0.0;
    uint pR = packedParentIndex(logicalIdx + stride);
    if (pR == UNMAPPED_PARENT_IDX || (terrainFlags(pR) & TERRAIN_FLAG_IN_BASIN) == 0u) return 0.0;
    uint pC = packedParentIndex(logicalIdx);
    float zC = terrainHeight(pC);
    float riseBack = zC - terrainHeight(pL);
    float riseFwd  = terrainHeight(pR) - zC;
    return 0.125 * (sign(riseBack) + sign(riseFwd)) * min(abs(riseBack), abs(riseFwd));
}

vec2 parentGrades(uint logicalIdx, uint reliefOffset) {
    return reliefOffset == 0u
        ? vec2(parentAxisGrade(logicalIdx, 1u), parentAxisGrade(logicalIdx, params.width))
        : vec2(0.0);
}

float subcellLocalBedOffset(uint subcellIdx, uint reliefOffset, vec2 slope) {
    return reliefOffset != 0u
        ? uintBitsToFloat(profile[reliefOffset + subcellIdx])
        : dot(slope, vec2(subcellIdx & 3u, subcellIdx >> 2u) - vec2(1.5));
}

#ifdef BED_INCLUDE_ACTIVE_SET
// Active-set water-surface leveling over 16 subcells conserving 16 * meanDepthMeters.
// Hoists all 16 subcell relative bed elevations into zRel[16] once before the active-set loop.
float solveActiveSetLevel(
    uint packedParentIdx, uint reliefOffset, vec2 slopes, float meanDepthMeters,
    out float floorZ, out float zRel[16])
{
    uint bedSlot = bedSlotAt(packedParentIdx);
    float rawZ[16];
    rawZ[0] = subcellLocalBedOffset(0u, reliefOffset, slopes) + bedChangeForSlot(bedSlot, 0u);
    floorZ = rawZ[0];
    for (uint k = 1u; k < 16u; k++) {
        rawZ[k] = subcellLocalBedOffset(k, reliefOffset, slopes) + bedChangeForSlot(bedSlot, k);
        floorZ = min(floorZ, rawZ[k]);
    }
    for (uint k = 0u; k < 16u; k++) {
        zRel[k] = rawZ[k] - floorZ;
    }
    float level = 16.0 * meanDepthMeters;
    for (int pass = 0; pass < 16; pass++) {
        float sum = 16.0 * meanDepthMeters;
        uint count = 0u;
        for (uint k = 0u; k < 16u; k++) {
            if (zRel[k] < level) {
                sum += zRel[k];
                count++;
            }
        }
        if (count == 0u) break;
        float next = sum / float(count);
        if (next == level) break;
        level = next;
    }
    return level;
}
#undef BED_INCLUDE_ACTIVE_SET
#endif
#undef BED_INCLUDE_SLOPE_HELPERS
#endif
