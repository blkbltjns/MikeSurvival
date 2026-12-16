#version 450

// Dedicated slim nonlinear hillslope creep pass over compacted InBasinTiles.
// Maps 128 threads directly to the 128 parity pairs of each 16x16 tile with zero
// shared memory and zero integer divisions by grid width. F_ZSURF is refreshed
// on the subsequent pass 5 before Priority-Flood reads it.
layout(local_size_x = 128, local_size_y = 1, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) buffer FBuf { float F[]; };
layout(set = 0, binding = 1, std430) readonly buffer UBuf { uint U[]; };
layout(set = 0, binding = 3, std430) readonly buffer StepParamsBuf
{
    uint W;
    uint H;
    uint total;
    uint tilesX;
    uint tilesY;
    float dx;
    float invDx;
    float cellArea;
    float dtYears;
    float invHStarWeath;
    float wallRetreatMeters;
    float rockSoilDensityRatio;
    float minBedRel;
    float invHillScSq;
    float hillMaxAngle;
    float invRefRunoffScale;
    float invAlluvHStar;
    float manningN;
    float rhoG;
    float invSubmergedRhoG;
    float critShields;
    float soilK;
    float depRatioG;
    float baseAslMeters;
    float strikeCos;
    float strikeSin;
    uint outletAxis;
    float outletControl;
    float outletDistance;
    float baseQ;
    float rockK;
    float bareProduction;
    float depletionBase;
    float depletionFault;
    float substrate;
    float hillDiff;
    uint inBasinTileCount;
} sp;
layout(set = 0, binding = 4, std430) readonly buffer TileMetaBuf { uint TileMeta[]; };
layout(set = 0, binding = 10, std430) readonly buffer TileListsBuf { uint TileLists[]; };

layout(push_constant, std430) uniform PC
{
    uint passId;
    uint ping;
    uint checkChange;
    uint pad0;
} pc;

#define F_ZBED 0u
#define F_HREG 1u
#define F_D50  7u
#define FLAG_IN_BASIN 1u

float mixGrain(float retained, float oldSize, float added, float incomingSize)
{
    if (added <= 0.0) return oldSize;
    if (retained <= 0.0) return incomingSize;
    return oldSize * exp((added / (retained + added)) * log(incomingSize / oldSize));
}

float relaxedDrop(float drop, float duration)
{
    float critical = sp.dx * inversesqrt(sp.invHillScSq);
    float d = min(drop, critical);
    float r = d / critical;
    float halfSquare = 0.5 * r * r;
    float u = duration + halfSquare;
    for (int k = 0; k < 16; ++k)
    {
        float endTerm = halfSquare * exp(-2.0 * u);
        float correction = ((u - duration) - (halfSquare - endTerm)) / (1.0 - 2.0 * endTerm);
        float next = u - correction;
        if (next >= u) break;
        u = next;
    }
    return d * exp(-u);
}

void main()
{
    uint wgIdx = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (wgIdx >= sp.inBasinTileCount) return;

    uint T = sp.tilesX * sp.tilesY;
    uint tile = TileLists[2u * T + wgIdx];
    uint tx = tile % sp.tilesX;
    uint ty = tile / sp.tilesX;

    uint lid = gl_LocalInvocationIndex;
    bool alongX = pc.ping < 2u;
    uint parity = pc.ping & 1u;
    uint lx, lz;
    if (alongX)
    {
        lz = lid >> 3u;
        lx = ((lid & 7u) << 1u) | parity;
    }
    else
    {
        lx = lid & 15u;
        lz = ((lid >> 4u) << 1u) | parity;
    }

    uint x = (tx << 4u) + lx;
    uint z = (ty << 4u) + lz;
    if (alongX)
    {
        if (x + 1u >= sp.W || z >= sp.H) return;
    }
    else
    {
        if (x >= sp.W || z + 1u >= sp.H) return;
    }

    uint baseA = TileMeta[tile] & 0xffffff00u;
    uint pa = baseA + (lz << 4u) + lx;
    uint pb;
    if (alongX)
        pb = lx < 15u ? (pa + 1u) : ((TileMeta[tile + 1u] & 0xffffff00u) + (lz << 4u));
    else
        pb = lz < 15u ? (pa + 16u) : ((TileMeta[tile + sp.tilesX] & 0xffffff00u) + lx);

    if (((U[pa] & U[pb]) & FLAG_IN_BASIN) == 0u) return;

    uint t = sp.total;
    float ha = F[F_HREG * t + pa];
    float hb = F[F_HREG * t + pb];
    if (max(ha, hb) <= 0.0) return;

    float drop = (F[F_ZBED * t + pa] - F[F_ZBED * t + pb]) + (ha - hb);
    float supply = drop > 0.0 ? ha : hb;
    if (drop == 0.0 || supply <= 0.0) return;

    float duration = 2.0 * sp.hillDiff;
    if (pc.checkChange == 0u) duration *= 0.5;
    if (duration <= 0.0) return;

    float volume = 0.5 * (abs(drop) - relaxedDrop(abs(drop), duration));
    float transfer = sign(drop) * min(supply, volume);
    if (transfer == 0.0) return;

    uint donor = transfer > 0.0 ? pa : pb;
    uint receiver = transfer > 0.0 ? pb : pa;
    float size = F[F_D50 * t + donor];
    float other = F[F_D50 * t + receiver];
    if (size != other)
        F[F_D50 * t + receiver] = mixGrain(transfer > 0.0 ? hb : ha, other, abs(transfer), size);
    ha -= transfer;
    hb += transfer;
    if ((transfer > 0.0 ? ha : hb) == 0.0)
        F[F_D50 * t + donor] = sp.substrate;

    F[F_HREG * t + pa] = ha;
    F[F_HREG * t + pb] = hb;
}
