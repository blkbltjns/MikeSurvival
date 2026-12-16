#version 450

// Each invocation owns a parent pair, or a disjoint pair of native columns.
// Priority-Flood refreshes F_ZSURF after creep.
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
layout(set = 0, binding = 7, std430) buffer ColBuf { vec4 columns[]; };
layout(set = 0, binding = 9, std430) buffer WorkBuf { uint work[]; };
layout(set = 0, binding = 10, std430) readonly buffer TileListsBuf { uint TileLists[]; };

layout(push_constant, std430) uniform PC
{
    uint chunkCount;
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

float relaxedDrop(float drop, float duration, float spacing)
{
    float critical = spacing * inversesqrt(sp.invHillScSq);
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

uint sideCount(uint flags)
{
    return (flags >> 6u) == 0u ? 1u : ((flags & 32u) != 0u ? 8u : 4u);
}

uint firstColumn(uint flags) { return ((flags >> 6u) - 1u) * 16u; }

// Use four temporary planes after the weathering survey and before routing.
// Every 16-column chunk has one owner, including all four chunks of an 8x8.
void mapChunks(uint p)
{
    uint flags = U[p], n = sideCount(flags);
    if ((flags & FLAG_IN_BASIN) == 0u || n == 1u) return;
    uint offset = 5u * sp.total + (flags >> 6u) - 1u;
    for (uint k = 0u; k < n*n/16u; ++k) work[offset+k] = 4u*p+k;
}

// Signed volume divided by parent area, in metres. A coarse strip and its
// fine neighbor have area fractions 1/(n*m) and 1/(m*m) respectively.
float stripTransfer(float drop, float ha, float hb, float n, float m)
{
    if (drop == 0.0 || (drop > 0.0 ? ha : hb) <= 0.0) return 0.0;
    float duration = sp.hillDiff * n * m * (pc.checkChange == 0u ? 1.0 : 2.0);
    float spacing = sp.dx * (0.5 * (1.0/n + 1.0/m));
    float end = relaxedDrop(abs(drop), duration, spacing);
    float q = (abs(drop) - end) / (m * (n + m));
    return drop > 0.0 ? min(q, ha/(n*m)) : -min(q, hb/(m*m));
}

void internalFace(uint groupIndex)
{
    uint id = groupIndex * 128u + gl_LocalInvocationIndex;
    uint chunk = id >> 4u;
    if (chunk >= pc.chunkCount) return;
    uint owner = work[5u*sp.total + chunk];
    uint flags = U[owner >> 2u], n = sideCount(flags);
    uint k = (owner & 3u)*16u + (id & 15u);
    uint i = pc.ping < 6u ? k%n : k/n;
    if (i+1u == n || ((i+1u)&1u) != (pc.ping&1u)) return;
    uint a = firstColumn(flags) + k;
    uint b = a + (pc.ping < 6u ? 1u : n);
    vec2 left = columns[a].xy, right = columns[b].xy;
    float drop = (left.x - right.x) + (left.y - right.y);
    float dh = stripTransfer(drop, left.y, right.y, float(n), float(n)) * float(n*n);
    columns[a].y = left.y - dh;
    columns[b].y = right.y + dh;
}

// Reconstruct normal drops at aligned transverse positions. When a requested
// vector would violate the group potential bound, mix it with the feasible
// downhill-center vector. The bound and proof are in design/stage-b-creep.md.
void mixedTransfers(uint offset, uint stride, uint ratio, vec2 left, float bedDrop,
                    float n, float m, out float transfer[8])
{
    float mid = 0.5 * float(ratio - 1u);
    float ss = 0.0, sx = 0.0;
    for (uint k = 0u; k < ratio; ++k)
    {
        vec2 right = columns[offset+k*stride].xy;
        float drop = bedDrop + (left.x - right.x) + (left.y - right.y);
        float f = float(k) - mid;
        sx += drop * f;
        ss += f * f;
    }
    float slope = sx / ss;
    float response = m * (n + m), debt = 0.0, margin = 0.0;
    float feasible[8];
    for (uint k = 0u; k < ratio; ++k)
    {
        vec2 right = columns[offset+k*stride].xy;
        float drop = bedDrop + (left.x - right.x) + (left.y - right.y);
        float normal = drop - (float(k) - mid) * slope;
        float q = stripTransfer(normal, left.y, right.y, n, m);
        float b = q * drop > 0.0 ? sign(q) * min(abs(q), abs(drop)/response) : 0.0;
        transfer[k] = q;
        feasible[k] = b;
        debt += q * (response*q - drop);
        margin += b * (drop - response*b);
    }
    if (debt <= 0.0) return;
    margin = max(0.0, margin);
    float weight = margin / (margin + debt);
    for (uint k = 0u; k < ratio; ++k)
        transfer[k] = feasible[k] + weight * (transfer[k] - feasible[k]);
}

// The first parent is coarser or equal. Each invocation owns all strips on its
// face. Imported material is unavailable for re-export within this exchange.
void boundaryFace(uint a, uint b, bool alongX, bool positive)
{
    uint na = sideCount(U[a]), nb = sideCount(U[b]);
    float n = float(na), m = float(nb);
    uint ratio = nb/na, da = alongX ? na : 1u, db = alongX ? nb : 1u;
    uint a0 = na == 1u ? 0u : firstColumn(U[a]) + (positive ? (na-1u)*(alongX ? 1u : na) : 0u);
    uint b0 = firstColumn(U[b]) + (positive ? 0u : (nb-1u)*(alongX ? 1u : nb));
    uint soil = F_HREG * sp.total, grain = F_D50 * sp.total;
    float bedDrop = F[a] - F[b];
    float ha = F[soil+a], hb = F[soil+b], ga = F[grain+a], gb = F[grain+b];
    float incomingA = 0.0, incomingB = 0.0;
    for (uint i = 0u; i < na; ++i)
    {
        uint u = a0+i*da, offset = b0+ratio*i*db;
        vec2 left = na > 1u ? columns[u].xy : vec2(0.0, ha);
        float transfer[8];
        if (ratio > 1u) mixedTransfers(offset, db, ratio, left, bedDrop, n, m, transfer);
        float remaining = 0.0;
        for (uint k = 0u; k < ratio; ++k)
        {
            uint v = offset+k*db;
            vec2 right = columns[v].xy;
            float drop = bedDrop + (left.x - right.x) + (left.y - right.y);
            float q = ratio == 1u ? stripTransfer(drop, left.y, right.y, n, m) : transfer[k];
            // Enforce the represented parent inventory even at float exhaustion.
            q = clamp(q, -hb, ha);
            if (q > 0.0) { ha -= q; incomingB += q; }
            else { hb += q; incomingA -= q; }
            remaining += left.y - q*n*m;
            columns[v].y = right.y + q*m*m;
        }
        if (na > 1u) columns[u].y = remaining / float(ratio);
    }
    F[soil+a] = ha + incomingA;
    F[soil+b] = hb + incomingB;
    F[grain+a] = ha + incomingA == 0.0 ? sp.substrate : mixGrain(ha,ga,incomingA,gb);
    F[grain+b] = hb + incomingB == 0.0 ? sp.substrate : mixGrain(hb,gb,incomingB,ga);
}

void main()
{
    uint wgIdx = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (pc.ping >= 4u && pc.ping < 8u) { internalFace(wgIdx); return; }
    if (wgIdx >= sp.inBasinTileCount) return;

    uint T = sp.tilesX * sp.tilesY;
    uint tile = TileLists[2u * T + wgIdx];
    uint tx = tile % sp.tilesX;
    uint ty = tile / sp.tilesX;

    uint lid = gl_LocalInvocationIndex;
    if (pc.ping == 8u)
    {
        uint p = (TileMeta[tile] & 0xffffff00u) + lid;
        mapChunks(p);
        mapChunks(p+128u);
        return;
    }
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

    if (((U[pa] | U[pb]) >> 6u) != 0u)
    {
        if (sideCount(U[pa]) <= sideCount(U[pb])) boundaryFace(pa,pb,alongX,true);
        else boundaryFace(pb,pa,alongX,false);
        return;
    }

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

    float volume = 0.5 * (abs(drop) - relaxedDrop(abs(drop), duration, sp.dx));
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
