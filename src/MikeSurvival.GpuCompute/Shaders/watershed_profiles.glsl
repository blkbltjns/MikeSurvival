// ChannelHypsometry.HydraulicRelief, indexed by packed parent address.
// A zero offset denotes a reconstructed slope with uniform reference cover.
uint reliefPi(uint id) {
    if (profile[0] == 0u || id == WALL_IDX) return 0u;
    uint group = 1u + 2u * (id >> 5u);
    uint mask = profile[group], bit = 1u << (id & 31u);
    if ((mask & bit) == 0u) return 0u;
    uint rank = profile[group + 1u] + uint(bitCount(mask & (bit - 1u)));
    return profile[0] + 32u * rank;
}

float referenceCover(uint id, uint base, uint k) {
    return base == 0u ? terrainSoil(id) : uintBitsToFloat(profile[base + 16u + k]);
}
