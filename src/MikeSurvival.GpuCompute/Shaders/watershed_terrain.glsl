// TerrainUpload uses four words per parent with a shade/vegetation table,
// or five raw words. Edit and pressure paths never need the table.
layout(set=0,binding=0,std430) readonly buffer StaticBuf {
    uint terrainStride;
    uint grainBase;
    uint ecologyOffset;
    uint ecologyCount;
    uint terrainWords[];
};
struct StaticCell {
    float elev;
    float regolith;
    uint packedNormShade;
    uint packedBioFlags;
    float d50_m;
};
float terrainHeight(uint i) { return uintBitsToFloat(terrainWords[terrainStride*i]); }
float terrainSoil(uint i) { return uintBitsToFloat(terrainWords[terrainStride*i+1u]); }
uint terrainFlags(uint i) { return terrainWords[terrainStride*i+3u]&0xff000000u; }
float terrainGrain(uint i) {
    uint a=terrainStride*i;
    if (terrainStride==5u) return uintBitsToFloat(terrainWords[a+4u]);
    return uintBitsToFloat(grainBase+(terrainWords[a+3u]&0xffffffu));
}
StaticCell terrainCell(uint i) {
    uint a=terrainStride*i;
    uint normals=terrainWords[a+2u], bio=terrainWords[a+3u];
    if (terrainStride==4u) {
        uint pair=terrainWords[ecologyOffset+(normals>>16u)];
        normals=(normals&0xffffu)|((pair>>24u)<<16u);
        bio=(bio&0xff000000u)|(pair&0xffffffu);
    }
    return StaticCell(terrainHeight(i),terrainSoil(i),normals,bio,terrainGrain(i));
}
