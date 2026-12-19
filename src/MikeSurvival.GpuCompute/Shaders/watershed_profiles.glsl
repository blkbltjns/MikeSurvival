// ChannelHypsometry.HydraulicRelief lookup, indexed by packed parent address.
// Required dependencies in including shader:
//   - `profile[]` readonly SSBO (rank/bitmask header + 32 words/surveyed parent: 16 bed offsets, 16 reference covers)
//   - `terrainSoil(uint)` from `// @watershed_terrain`
//   - `UNMAPPED_PARENT_IDX` from `// @watershed_pages`
// A zero offset denotes a reconstructed slope with uniform reference cover.
uint reliefOffsetForPackedParent(uint packedParentIdx) {
    if (profile[0] == 0u || packedParentIdx == UNMAPPED_PARENT_IDX) return 0u;
    uint group = 1u + 2u * (packedParentIdx >> 5u);
    uint mask = profile[group];
    uint bit = 1u << (packedParentIdx & 31u);
    if ((mask & bit) == 0u) return 0u;
    uint rank = profile[group + 1u] + uint(bitCount(mask & (bit - 1u)));
    return profile[0] + 32u * rank;
}

float referenceCover(uint packedParentIdx, uint reliefOffset, uint subcellIdx) {
    return reliefOffset == 0u
        ? terrainSoil(packedParentIdx)
        : uintBitsToFloat(profile[reliefOffset + 16u + subcellIdx]);
}
