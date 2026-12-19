// TerrainUpload stores either four uint words per packed parent (with an ecology palette)
// or five raw words. Hydraulic edit and pressure paths read height, soil, flags, and grain
// directly without unpacking the ecology table.
//
// `grainBase` stores the minimum IEEE-754 float32 bit-pattern of D50Meters across the basin.
// Because non-negative IEEE-754 float32 values are strictly order-preserving as uint32 bit patterns,
// storing `uint_bits(d50) - grainBase` in the low 24 bits of word 3 is exact and lossless whenever
// the basin's D50 bit-pattern span fits in 24 bits.
const uint TERRAIN_FLAG_IN_BASIN = 0x01000000u;
const uint TERRAIN_FLAG_OUTLET   = 0x02000000u;
const uint TERRAIN_FLAGS_MASK    = 0xff000000u;

layout(set = 0, binding = 0, std430) readonly buffer StaticBuf {
    uint terrainStride;
    uint grainBase;
    uint ecologyOffset;
    uint ecologyCount;
    uint terrainWords[];
};

struct StaticCell {
    float elevAslMeters;
    float regolithDepthMeters;
    uint  packedNormShade;
    uint  packedBioFlags;
    float d50Meters;
};

uint terrainRockCode(uint flagsWord) { return flagsWord >> 26u; }

float terrainHeight(uint i) { return uintBitsToFloat(terrainWords[terrainStride * i]); }
float terrainSoil(uint i)   { return uintBitsToFloat(terrainWords[terrainStride * i + 1u]); }
uint  terrainFlags(uint i)  { return terrainWords[terrainStride * i + 3u] & TERRAIN_FLAGS_MASK; }

float terrainGrain(uint i) {
    uint base = terrainStride * i;
    if (terrainStride == 5u) return uintBitsToFloat(terrainWords[base + 4u]);
    return uintBitsToFloat(grainBase + (terrainWords[base + 3u] & 0x00ffffffu));
}

StaticCell terrainCell(uint i) {
    uint base = terrainStride * i;
    uint normals = terrainWords[base + 2u];
    uint bio = terrainWords[base + 3u];
    if (terrainStride == 4u) {
        uint pair = terrainWords[ecologyOffset + (normals >> 16u)];
        normals = (normals & 0xffffu) | ((pair >> 24u) << 16u);
        bio = (bio & TERRAIN_FLAGS_MASK) | (pair & 0x00ffffffu);
    }
    return StaticCell(terrainHeight(i), terrainSoil(i), normals, bio, terrainGrain(i));
}
