#version 450

// Geological rivers. See design/stage-b-rivers.md for the governing equations.
#define BIG 1.0e30
#define KSWEEP 16

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) buffer FBuf { float F[]; };
layout(set = 0, binding = 1, std430) buffer UBuf { uint U[]; };
layout(set = 0, binding = 2, std430) buffer SBuf { uint S[]; };
// @stageb_common
layout(set = 0, binding = 4, std430) readonly buffer TileMetaBuf { uint TileMeta[]; };
layout(set = 0, binding = 5, std430) buffer TileDirtyABuf { uint TileDirtyA[]; };
layout(set = 0, binding = 6, std430) buffer TileDirtyBBuf { uint TileDirtyB[]; };
layout(set = 0, binding = 7, std430) coherent buffer ColumnBuf { vec4 columns[]; };
layout(set = 0, binding = 9, std430) buffer TransientBank { float X[]; };
layout(set = 0, binding = 10, std430) buffer TileListsBuf { uint TileLists[]; };

layout(push_constant, std430) uniform PC
{
    uint passId;
    uint ping;
    uint checkChange;
    uint pad0;
} pc;

shared float s0[324];
shared float s1[324];
shared float momA[324], momB[324];
shared float lowA[324];
shared float lowB[324];
shared uint sTileBase[9];
shared uint sBitChg;
shared uint sChg;
shared uint sSeed;
shared uint sRelaxCount;
shared uint sRelaxBase;

const float SQRT2 = 1.4142135623730951;
const float INV_SQRT2 = 0.7071067811865475;
const int DX8[8] = int[8](1, 1, 0, -1, -1, -1, 0, 1);
const int DZ8[8] = int[8](0, 1, 1, 1, 0, -1, -1, -1);
const float DIRF[8] = float[8](1.0, INV_SQRT2, 1.0, INV_SQRT2, 1.0, INV_SQRT2, 1.0, INV_SQRT2);

uint commandWordOffset() { return commandWordOffsetForSteps(S[STAT_EROSION_STEPS]); }

// A single exit has one control in the uniforms. For competing exits
// S[STAT_OUTLET_CONTROL_COUNT] sorted records follow the indirect command and work counts.
// Each parent owns its share, discharge, incision, and sediment series.
uint controlFor(uint logical)
{
    if (S[STAT_OUTLET_CONTROL_COUNT] == 0u) return 0u;
    uint base = commandWordOffset() + 5u;
    uint stride = CONTROL_EXPORT_SERIES_OFFSET + 2u * S[STAT_EROSION_STEPS];
    uint lo = 0u, hi = S[STAT_OUTLET_CONTROL_COUNT];
    while (lo < hi)
    {
        uint mid = lo + ((hi - lo) >> 1u);
        if (S[base + mid * stride] < logical) lo = mid + 1u;
        else hi = mid;
    }
    return base + lo * stride;
}
int controlAxis(uint j) { return j == 0u ? int(sp.outletAxis) : int(S[j + CONTROL_AXIS_OFFSET]); }
float controlHead(uint j) { return j == 0u ? sp.outletControl : uintBitsToFloat(S[j + CONTROL_HEAD_OFFSET]); }
float controlDistance(uint j) { return j == 0u ? sp.outletDistance : uintBitsToFloat(S[j + CONTROL_DISTANCE_OFFSET]); }

float dist8(int d) { return (d & 1) == 0 ? sp.dx : sp.dx * SQRT2; }

// All route indices are logical, including neighbors across storage pages.
uint Pack(uint c)
{
    uint z = c / sp.W, x = c - z * sp.W;
    uint tile = (z >> 4u) * sp.tilesX + (x >> 4u);
    return tileBase(TileMeta[tile]) + ((z & 15u) << 4u) + (x & 15u);
}
uint FI(uint field, uint c) { return field * sp.total + Pack(c); }
uint XI(uint field, uint c) { return (field - 11u) * sp.total + Pack(c); }
uint UI(uint field, uint c) { return field * sp.total + Pack(c); }

// A corner path must clear its lower adjoining face. Isolated catchment
// corners still exchange drainage when neither face is in the basin [D].
float sill(uint c, int sx, int sz)
{
    uint a = uint(int(c) + sx), b = uint(int(c) + sz * int(sp.W));
    float za = (U[UI(U_FLAGS, a)] & FLAG_IN_BASIN) != 0u ? F[FI(F_ZSURF, a)] : BIG;
    float zb = (U[UI(U_FLAGS, b)] & FLAG_IN_BASIN) != 0u ? F[FI(F_ZSURF, b)] : BIG;
    float low = min(za, zb);
    return low == BIG ? -BIG : low;
}

uint PackLocal(int x, int z, int bx, int bz)
{
    int rx = x - bx;
    int rz = z - bz;
    int ox = (rx >> 4) + 1;
    int oz = (rz >> 4) + 1;
    return sTileBase[oz * 3 + ox] + (uint(rz & 15) << 4u) + uint(rx & 15);
}

float sillLocal(int gx, int gz, int sx, int sz, int bx, int bz)
{
    uint pa = PackLocal(gx + sx, gz, bx, bz);
    uint pb = PackLocal(gx, gz + sz, bx, bz);
    float za = (U[pa] & FLAG_IN_BASIN) != 0u ? F[F_ZSURF * sp.total + pa] : BIG;
    float zb = (U[pb] & FLAG_IN_BASIN) != 0u ? F[F_ZSURF * sp.total + pb] : BIG;
    float low = min(za, zb);
    return low == BIG ? -BIG : low;
}

// Prepares indirect dispatch count for the next compacted active-tile sweep.
void prepareSweep()
{
    if ((gl_WorkGroupID.x | gl_WorkGroupID.y | gl_WorkGroupID.z | gl_LocalInvocationIndex) != 0u) return;
    uint cmd = commandWordOffset();
    uint count = S[cmd + 3u + pc.ping];
    S[cmd + 3u + (pc.ping ^ 1u)] = 0u;
    S[cmd] = min(65535u, count);
    S[cmd + 1u] = 1u;
    S[cmd + 2u] = 1u;
}

void markNeighborsCompacted(uint tx, uint tz, uint tile, uint writeBase, uint writeCntIdx, bool allNeighbors)
{
    if (!allNeighbors)
    {
        uint prev = (pc.ping == 0u) ? atomicOr(TileDirtyB[tile], 1u) : atomicOr(TileDirtyA[tile], 1u);
        if (prev == 0u)
        {
            uint slot = atomicAdd(S[writeCntIdx], 1u);
            TileLists[writeBase + slot] = tile;
        }
        return;
    }
    int tx0 = max(0, int(tx) - 1);
    int tx1 = min(int(sp.tilesX) - 1, int(tx) + 1);
    int tz0 = max(0, int(tz) - 1);
    int tz1 = min(int(sp.tilesZ) - 1, int(tz) + 1);
    for (int nz = tz0; nz <= tz1; ++nz)
    {
        uint row = uint(nz) * sp.tilesX;
        for (int nx = tx0; nx <= tx1; ++nx)
        {
            uint nt = row + uint(nx);
            if ((TileMeta[nt] & TILE_HAS_INBASIN) == 0u) continue;
            uint prev = (pc.ping == 0u) ? atomicOr(TileDirtyB[nt], 1u) : atomicOr(TileDirtyA[nt], 1u);
            if (prev == 0u)
            {
                uint slot = atomicAdd(S[writeCntIdx], 1u);
                TileLists[writeBase + slot] = nt;
            }
        }
    }
}

void reportDirtyAndChangeCompacted(int lid, uint tx, uint tz, uint tile, uint writeBase, uint writeCntIdx,
    bool wakeNeighbors, bool keepSelf, bool convChg)
{
    if (lid == 0) { sBitChg = 0u; sChg = 0u; sSeed = 0u; }
    barrier();
    if (wakeNeighbors) atomicOr(sBitChg, 1u);
    if (keepSelf) atomicOr(sSeed, 1u);
    if (convChg) atomicAdd(sChg, 1u);
    barrier();
    if (lid == 0)
    {
        if (sBitChg != 0u)
            markNeighborsCompacted(tx, tz, tile, writeBase, writeCntIdx, true);
        else if (sSeed != 0u || sChg != 0u)
            markNeighborsCompacted(tx, tz, tile, writeBase, writeCntIdx, false);
        if (pc.checkChange != 0u && sChg > 0u)
            atomicAdd(S[STAT_CHANGE_COUNT], sChg);
    }
}

int steepest(uint c) { return int(U[UI(U_ROUTE, c)] & 255u); }
uint adjacent(uint c, int d) { return uint(int(c) + DX8[d] + DZ8[d] * int(sp.W)); }
bool interior(int x, int z) { return x >= 0 && z >= 0 && x < int(sp.W) && z < int(sp.H); }
bool exists(int x, int z)
{
    return interior(x, z) && (U[UI(U_FLAGS, uint(x) + sp.W * uint(z))] & FLAG_IN_BASIN) != 0u;
}

// @clasts
// @materials

float opening(int d, float grade, bool isFlat)
{
    return DIRF[d] * (isFlat ? 1.0 : sqrt(grade));
}

// Preserve the carried rounding residual of each flux. Critical when
// Q/R greatly exceeds one cell and the captured fraction is below 1 ulp.
vec2 plusFlux(vec2 a, vec2 b)
{
    precise float sum = a.x + b.x;
    precise float x = sum - a.x;
    precise float error = ((a.x - (sum - x)) + (b.x - x)) + (a.y + b.y);
    precise float high = sum + error;
    precise float low = error - (high - sum);
    return vec2(high, low);
}

// Descending spill edges have priority. On a flat only a strictly
// decreasing rank can receive flow, giving a one-way network even on a level lake.
void buildNetwork(uint c, int x, int z, bool isOutlet)
{
    float level = X[XI(F_FILLED, c)], rank = X[XI(F_RANK, c)];
    uint mask = 0u; int axis = 255;
    vec2 total = vec2(0.0); float grade = 0.0;
    bool isFlat = true;
    uint j = isOutlet ? controlFor(c) : 0u;
    int boundary = j != 0u ? controlAxis(j) : -1;
    // A sole exit has the minimum filled level and rank zero. No
    // internal edge descends from it, even on a backwater flat.
    if (isOutlet && j == 0u)
    {
        grade = max(0.0, level - sp.outletControl) / sp.outletDistance;
    }
    else for (int d = 0; d < 8; ++d)
    {
        bool exterior = d == boundary;
        if (!exterior && !exists(x + DX8[d], z + DZ8[d])) continue;
        uint a = adjacent(c, d);
        if ((d & 1) != 0 && sill(c, DX8[d], DZ8[d]) > level) continue;
        float drop = level - (exterior ? controlHead(j) : X[XI(F_FILLED, a)]);
        if (drop < 0.0 || (drop == 0.0 && (!isFlat || (!exterior && X[XI(F_RANK, a)] >= rank)))) continue;
        if (isFlat && drop > 0.0)
        {
            isFlat = false; mask = 0u; axis = 255; total = vec2(0.0);
        }
        float g = drop / (exterior ? controlDistance(j) : dist8(d));
        if (axis == 255 || g > grade) { axis = d; grade = g; }
        total = plusFlux(total, vec2(opening(d, g, isFlat), 0.0));
        mask |= 1u << d;
    }
    F[FI(F_WSUM, c)] = total.x;
    if (!isOutlet || j != 0u) F[FI(F_WSUM_LO, c)] = total.y;
    if (j != 0u)
    {
        float share = 0.0;
        if ((mask & (1u << boundary)) != 0u)
        {
            float g = (level - controlHead(j)) / controlDistance(j);
            share = bitCount(mask) == 1 ? 1.0 : opening(boundary, g, isFlat) / total.x;
        }
        S[j + CONTROL_SHARE_OFFSET] = floatBitsToUint(share);
    }
    X[XI(F_GRADE, c)] = grade;
    U[UI(U_ROUTE, c)] = uint(axis) | (mask << 8u) | (uint(isFlat) << 16u);
}

vec2 fluxShare(uint a, uint c, int d)
{
    uint code = U[UI(U_ROUTE, a)];
    if ((code & (256u << d)) == 0u) return vec2(0.0);
    if (bitCount((code >> 8u) & 255u) == 1) return vec2(1.0, 0.0);
    float g = (X[XI(F_FILLED, a)] - X[XI(F_FILLED, c)]) / dist8(d);
    float w = opening(d, g, (code & 65536u) != 0u), sum = F[FI(F_WSUM, a)];
    precise float ratio = w / sum;
    precise float residual = (fma(-ratio, sum, w) - ratio * F[FI(F_WSUM_LO, a)]) / sum;
    return vec2(ratio, residual);
}

vec2 fluxShareLocal(uint pa, uint pcIdx, int d)
{
    uint code = U[U_ROUTE * sp.total + pa];
    if ((code & (256u << d)) == 0u) return vec2(0.0);
    if (bitCount((code >> 8u) & 255u) == 1) return vec2(1.0, 0.0);
    float g = (X[(F_FILLED - 11u) * sp.total + pa] - X[(F_FILLED - 11u) * sp.total + pcIdx]) / dist8(d);
    float w = opening(d, g, (code & 65536u) != 0u), sum = F[F_WSUM * sp.total + pa];
    precise float ratio = w / sum;
    precise float residual = (fma(-ratio, sum, w) - ratio * F[F_WSUM_LO * sp.total + pa]) / sum;
    return vec2(ratio, residual);
}

void sweepCompacted(bool fill, bool sediment)
{
    uint cmd = commandWordOffset();
    uint T = sp.tilesX * sp.tilesZ;
    uint readBase = pc.ping == 0u ? 0u : T;
    uint writeBase = pc.ping == 0u ? T : 0u;
    uint readCntIdx = cmd + 3u + pc.ping;
    uint writeCntIdx = cmd + 3u + (pc.ping ^ 1u);
    uint activeCount = S[readCntIdx];
    int lid = int(gl_LocalInvocationIndex);
    uint high = fill ? F_FILLED : F_PING_A;
    uint src = pc.ping == 0u ? high : F_PING_B, dst = pc.ping == 0u ? F_PING_B : high;
    uint srcLo = pc.ping == 0u ? F_RANK : F_RANK_B, dstLo = pc.ping == 0u ? F_RANK_B : F_RANK;
    if (!fill && !sediment) { srcLo = pc.ping == 0u ? F_MASS_A : F_MASS_B; dstLo = pc.ping == 0u ? F_MASS_B : F_MASS_A; }
    uint srcM = pc.ping == 0u ? F_MASS_A : F_MASS_B, dstM = pc.ping == 0u ? F_MASS_B : F_MASS_A;
    uint srcOff = (src - 11u) * sp.total;
    uint dstOff = (dst - 11u) * sp.total;
    uint srcLoOff = (srcLo - 11u) * sp.total;
    uint dstLoOff = (dstLo - 11u) * sp.total;
    uint srcMOff = (srcM - 11u) * sp.total;
    uint dstMOff = (dstM - 11u) * sp.total;
    int lx = int(gl_LocalInvocationID.x);
    int lz = int(gl_LocalInvocationID.y);
    int me = (lz + 1) * 18 + lx + 1;

    for (uint idx = gl_WorkGroupID.x; idx < activeCount; idx += gl_NumWorkGroups.x)
    {
        uint tile = TileLists[readBase + idx];
        uint tx = tile % sp.tilesX;
        uint tz = tile / sp.tilesX;
        int bx = int(tx) * 16, bz = int(tz) * 16;
        int gx = bx + lx, gz = bz + lz;

        if (lid == 0)
        {
            if (pc.ping == 0u) TileDirtyA[tile] = 0u;
            else TileDirtyB[tile] = 0u;
        }
        if (lid < 9)
        {
            int ntx = int(tx) + (lid % 3) - 1;
            int ntz = int(tz) + (lid / 3) - 1;
            uint base = 0u;
            if (ntx >= 0 && ntz >= 0 && ntx < int(sp.tilesX) && ntz < int(sp.tilesZ))
                base = tileBase(TileMeta[uint(ntz) * sp.tilesX + uint(ntx)]);
            sTileBase[lid] = base;
        }
        barrier();

        for (int k = lid; k < 324; k += 256)
        {
            int x = bx + k % 18 - 1, z = bz + k / 18 - 1;
            bool valid = false;
            uint p = 0u;
            if (interior(x, z))
            {
                p = PackLocal(x, z, bx, bz);
                valid = (U[p] & FLAG_IN_BASIN) != 0u;
            }
            s0[k] = s1[k] = valid ? X[srcOff + p] : (fill ? BIG : 0.0);
            lowA[k] = lowB[k] = valid ? X[srcLoOff + p] : 0.0;
            if (sediment) momA[k] = momB[k] = valid ? X[srcMOff + p] : 0.0;
        }

        uint packC = sTileBase[4] + uint(lid);
        bool inB = interior(gx, gz) && (U[packC] & FLAG_IN_BASIN) != 0u;
        float local = 0.0, localMoment = 0.0, capture = 0.0;
        vec2 coefficients[8];
        if (inB)
        {
            local = fill ? F[F_ZSURF * sp.total + packC] : sediment ? X[(F_SEDE - 11u) * sp.total + packC] : sp.baseQ;
            if (sediment)
            {
                localMoment = X[(F_MOMENT - 11u) * sp.total + packC];
                capture = sp.depRatioG * sp.cellArea / (sp.depRatioG * sp.cellArea + sp.invRefRunoffScale * F[F_Q * sp.total + packC]);
                if (int(U[U_ROUTE * sp.total + packC] & 255u) == 255 && (U[packC] & FLAG_OUTLET_CELL) == 0u) capture = 1.0;
            }
            for (int d = 0; d < 8; ++d)
            {
                int nx = gx + DX8[d], nz = gz + DZ8[d];
                bool valid = false;
                uint pn = 0u;
                if (interior(nx, nz))
                {
                    pn = PackLocal(nx, nz, bx, bz);
                    valid = (U[pn] & FLAG_IN_BASIN) != 0u;
                }
                if (fill) coefficients[d].x = valid && (d & 1) != 0 ? max(local, sillLocal(gx, gz, DX8[d], DZ8[d], bx, bz)) : local;
                else coefficients[d] = valid ? fluxShareLocal(pn, packC, (d + 4) & 7) : vec2(0.0);
            }
        }
        barrier();

        vec2 initial = vec2(s0[me], lowA[me]), value = initial;
        float initialM = sediment ? momA[me] : 0.0, moment = initialM;
        for (int sweepIndex = 0; sweepIndex < KSWEEP; ++sweepIndex)
        {
            bool even = (sweepIndex & 1) == 0;
            if (inB)
            {
                if (!fill) { value = vec2(local, 0.0); moment = localMoment; }
                for (int d = 0; d < 8; ++d)
                {
                    float a = coefficients[d].x;
                    if (!fill && a == 0.0) continue;
                    int j = me + DX8[d] + 18 * DZ8[d];
                    vec2 upstream = even ? vec2(s0[j], lowA[j]) : vec2(s1[j], lowB[j]);
                    if (fill)
                    {
                        float level = max(a, upstream.x);
                        float rank = level > upstream.x ? 0.0 : upstream.y + 1.0;
                        if (level < value.x || (level == value.x && rank < value.y)) value = vec2(level, rank);
                    }
                    else
                    {
                        precise float product = upstream.x * a;
                        precise float correction = fma(upstream.x, a, -product) + upstream.y * a + upstream.x * coefficients[d].y;
                        value = plusFlux(value, vec2(product, correction));
                        if (sediment) moment += a * (even ? momA[j] : momB[j]);
                    }
                }
                if (sediment)
                {
                    if (sweepIndex == KSWEEP - 1)
                    {
                        X[(F_IN - 11u) * sp.total + packC] = value.x;
                        X[(F_IN_MOMENT - 11u) * sp.total + packC] = moment;
                    }
                    value = plusFlux(value, -capture * value);
                    moment -= capture * moment;
                }
                if (even) { s1[me] = value.x; lowB[me] = value.y; if (sediment) momB[me] = moment; }
                else { s0[me] = value.x; lowA[me] = value.y; if (sediment) momA[me] = moment; }
            }
            barrier();
        }
        if (inB)
        {
            X[dstOff + packC] = value.x;
            X[dstLoOff + packC] = value.y;
            if (sediment) X[dstMOff + packC] = moment;
            else if (!fill)
            {
                F[F_Q * sp.total + packC] = value.x;
                if ((U[packC] & FLAG_OUTLET_CELL) != 0u)
                {
                    uint j = controlFor(uint(gx) + sp.W * uint(gz));
                    if (j == 0u) S[STAT_SINGLE_OUTLET_DISCHARGE] = floatBitsToUint(value.x);
                    else S[j + CONTROL_DISCHARGE_OFFSET] = floatBitsToUint(value.x * uintBitsToFloat(S[j + CONTROL_SHARE_OFFSET]));
                }
            }
        }
        bool changed = inB && (value != initial || moment != initialM);
        reportDirtyAndChangeCompacted(lid, tx, tz, tile, writeBase, writeCntIdx, changed, changed, changed);
        barrier();
    }
}

// For an open end lacking an observed axis, continue the strongest inflow.
int flowAxis(uint c, int x, int z)
{
    int axis = steepest(c);
    if (axis < 8) return axis;
    if (sp.outletAxis < 8u) return int(sp.outletAxis);
    float best = 0.0;
    for (int d = 0; d < 8; ++d)
    {
        if (!exists(x - DX8[d], z - DZ8[d])) continue;
        uint a = adjacent(c, (d + 4) & 7);
        float flow = F[FI(F_Q, a)] * fluxShare(a, c, d).x;
        if (flow > best) { best = flow; axis = d; }
    }
    return axis < 8 ? axis : 0;
}

void normalDepth(uint c, int x, int z)
{
    int axis = flowAxis(c, x, z);
    float slope = X[XI(F_GRADE, c)];
    float target = slope > 0.0 ? sp.manningN * F[FI(F_Q, c)] / (dist8(axis) * sqrt(slope)) : 0.0;
    X[XI(F_DEPTH, c)] = pow(target, 0.6);
    X[XI(F_AXIS, c)] = float(axis);
}

void section(uint c, int x, int z)
{
    int side = (int(X[XI(F_AXIS, c)]) + 2) & 7;
    float h = X[XI(F_DEPTH, c)];
    X[XI(F_STAGE, c)] = h;
    for (int j = 0; j < 2; ++j)
    {
        int d = (side + 4 * j) & 7;
        float dh = exists(x + DX8[d], z + DZ8[d]) ? X[XI(F_DEPTH, adjacent(c, d))] - h : 0.0;
        X[XI(j == 0 ? F_PING_A : F_PING_B, c)] = dh;
    }
}

float stripDepth(float h, vec2 gradient, float offset)
{
    return max(0.0, h + abs(offset) * (offset > 0.0 ? gradient.x : gradient.y));
}

float mobility(float h, float criticalDepth)
{
    return h > criticalDepth ? 1.0 - criticalDepth / h : 0.0;
}

void allocatePatch(uint c, uint fl)
{
    float h = X[XI(F_DEPTH, c)];
    if (h <= 0.0 || resolution(fl) > 1u) return;
    float grain = F[FI(F_D50, c)];
    float criticalDepth = sp.critShields * grain / (sp.rhoG * sp.invSubmergedRhoG * X[XI(F_GRADE, c)]);
    vec2 gradient = vec2(X[XI(F_PING_A, c)], X[XI(F_PING_B, c)]);
    float sum = 0.0;
    for (int i = 0; i < 8; ++i) sum += pow(stripDepth(h, gradient, (float(i) - 3.5) / 8.0), 5.0 / 3.0);
    float scale = h / pow(sum / 8.0, 0.6);
    vec2 error = vec2(0.0);
    bool moving = false;
    for (int i = 0; i < 8; i += 2)
    {
        float a = scale * stripDepth(h, gradient, (float(i) - 3.5) / 8.0);
        float b = scale * stripDepth(h, gradient, (float(i) - 2.5) / 8.0);
        error = max(error, vec2(max(abs(a - h), abs(b - h)), 0.5 * abs(a - b)));
        moving = moving || max(a, b) > criticalDepth;
    }
    if (!moving || error.x <= grain) return;
    bool fine = error.y > grain;
    uint chunk = atomicAdd(S[STAT_ALLOCATED_COLUMN_CHUNKS], fine ? 4u : 1u);
    U[UI(U_ROUTE, c)] |= ROUTE_FLAG_NEW_PATCH;
    U[UI(U_FLAGS, c)] = fl | encodeColumnPatchFlags(chunk, fine);
}

void distributePower(uint c, uint fl)
{
    uint n = resolution(fl);
    float h = X[XI(F_DEPTH, c)], soil = F[FI(F_HREG, c)];
    float crit = h > 0.0 ? sp.critShields * F[FI(F_D50, c)] / (sp.rhoG * sp.invSubmergedRhoG * X[XI(F_GRADE, c)]) : BIG;
    if (n == 1u) { X[XI(F_MOBILITY, c)] = mobility(h, crit); return; }
    uint start = firstColumn(fl);
    uint route = U[UI(U_ROUTE, c)];
    bool newlyAllocated = (route & ROUTE_FLAG_NEW_PATCH) != 0u;
    if (newlyAllocated)
        U[UI(U_ROUTE, c)] = route & ~ROUTE_FLAG_NEW_PATCH;
    int axis = int(X[XI(F_AXIS, c)]) & 7;
    vec2 gradient = vec2(X[XI(F_PING_A, c)], X[XI(F_PING_B, c)]);
    vec2 crossFlow = vec2(-DZ8[axis], DX8[axis]);
    float sum = 0.0;
    for (uint i = 0u; i < n * n; ++i)
    {
        vec4 a = columns[start + i];
        if (newlyAllocated) a.y = soil;
        vec2 offset = (vec2(i % n, i / n) + 0.5) / float(n) - 0.5;
        float t = dot(crossFlow, offset) * DIRF[axis] * DIRF[axis];
        float depth = max(0.0, stripDepth(h, gradient, t) + soil - (a.x + a.y));
        a.z = pow(depth, 5.0 / 3.0);
        sum += a.z;
        columns[start + i] = a;
    }
    float total = 0.0;
    for (uint i = 0u; i < n * n; ++i)
    {
        float share = sum > 0.0 ? columns[start + i].z * float(n * n) / sum : 0.0;
        float work = share * mobility(h * pow(share, 0.6), crit);
        columns[start + i].z = work;
        total += work;
    }
    X[XI(F_MOBILITY, c)] = total / float(n * n);
}

// Solve the terminal gradient with the exact SPACE exposure integral.
// In dimensionless work x the cover is log(1+(exp(initial)-1)*exp(-x)).
// Shift the logarithm by the smaller of cover and work to avoid overflow.
vec2 entrain(float soil, float rock, float receiver, float alpha, float ratio)
{
    float drop = (rock - receiver) + soil;
    if (drop <= 0.0 || alpha <= 0.0) return vec2(0.0);
    float room = max(0.0, rock - max(receiver, sp.minBedRel));
    if (soil == 0.0) return vec2(0.0, min(room, drop * (alpha * ratio / (1.0 + alpha * ratio))));
    float x = soil * sp.invAlluvHStar;
    float covered = 1.0 - exp(-x);
    float lo = 0.0, hi = drop;
    float d = drop / (1.0 + alpha * max(1.0, ratio));
    vec2 loss = vec2(0.0);
    for (int k = 0; k < 32; ++k)
    {
        float work = alpha * d, y = work * sp.invAlluvHStar;
        float shift = min(x, y), bare = exp(shift - x);
        float sum = bare + covered * exp(shift - y);
        loss.x = clamp((shift - log(sum)) / sp.invAlluvHStar, 0.0, min(soil, work));
        float incision = (work - loss.x) * ratio;
        loss.y = min(room, incision);
        float residual = d + (loss.x + loss.y) - drop;
        if (residual == 0.0) break;
        if (residual < 0.0) lo = d; else hi = d;
        float exposed = bare / sum;
        float derivative = 1.0 + alpha * ((1.0 - exposed) + (incision < room ? ratio * exposed : 0.0));
        float next = d - residual / derivative;
        if (next == d) break;
        if (!(lo < next && next < hi)) next = (lo + hi) * 0.5;
        if (next == d) break;
        d = next;
    }
    loss.x = min(drop, loss.x);
    loss.y = min(drop - loss.x, loss.y);
    return loss;
}

float columnSurfaceLocal(uint packC, uint j)
{
    vec2 a = columns[j].xy;
    return F[F_ZBED * sp.total + packC] + (a.x + a.y);
}

// A straight ray leaving the parent intersects one or more abutting
// columns. A diagonal ray continues through a single contacting corner.
float faceLocal(uint pTarget, float terminal, ivec2 exitDir, ivec2 axis, ivec2 location,
           uint n, out uint other)
{
    uint fl = U[pTarget];
    other = resolution(fl);
    if (other == 1u) return terminal;
    uvec2 point = uvec2(location) * other / n;
    if (exitDir.x != 0) point.x = exitDir.x > 0 ? 0u : other - 1u;
    if (exitDir.y != 0) point.y = exitDir.y > 0 ? 0u : other - 1u;
    uint span = max(1u, other / n);
    if (axis.x * axis.y != 0)
    {
        if (exitDir.x == 0 && axis.x < 0) point.x += span - 1u;
        if (exitDir.y == 0 && axis.y < 0) point.y += span - 1u;
        span = 1u;
    }
    float sum = 0.0;
    for (uint i = 0u; i < span; ++i)
    {
        uint j = point.x + point.y * other + i * (exitDir.x == 0 ? 1u : other);
        vec2 a = columns[firstColumn(fl) + j].xy;
        sum += a.x + a.y;
    }
    return F[F_ZBED * sp.total + pTarget] + sum / float(span);
}

vec2 inciseLocal(uint packC, int gx, int gz, int bx, int bz, float receiver, vec2 side, bool isOutlet, uint port, int face)
{
    uint fl = U[packC], n = resolution(fl), start = firstColumn(fl);
    int d = isOutlet ? (int(X[(F_AXIS - 11u) * sp.total + packC]) & 7) : int(U[U_ROUTE * sp.total + packC] & 255u);
    ivec2 axis = ivec2(DX8[d], DZ8[d]);
    float power = sp.soilK * sp.dtYears * sqrt(F[F_Q * sp.total + packC] * sp.invRefRunoffScale);
    float ratio = sp.rockK * F[F_ERODF * sp.total + packC] / sp.soilK, bed = F[F_ZBED * sp.total + packC];
    vec2 total = vec2(0.0);
    for (uint k = 0u; k < n * n; ++k)
    {
        int x = int(k % n), z = int(k / n);
        ivec2 pos = ivec2(axis.x > 0 ? int(n) - 1 - x : x, axis.y > 0 ? int(n) - 1 - z : z);
        uint i = start + uint(pos.y) * n + uint(pos.x);
        vec3 a = n > 1u ? columns[i].xyz : vec3(0.0, F[F_HREG * sp.total + packC], X[(F_MOBILITY - 11u) * sp.total + packC]);
        if (a.z <= 0.0) continue;
        ivec2 next = pos + axis;
        ivec2 exitDir = ivec2(next.x < 0 || next.x >= int(n) ? axis.x : 0, next.y < 0 || next.y >= int(n) ? axis.y : 0);
        float control, distance = dist8(d) / float(n);
        if (exitDir == ivec2(0))
            control = columnSurfaceLocal(packC, start + uint(next.y) * n + uint(next.x));
        else if (isOutlet)
        {
            control = receiver;
            // Exact center-to-control distance along the cardinal exit inset: 0 for n=1,
            // 0.5*(dx - dx/n) for n>1. Bit-identical on cardinal outlets without adding
            // spurious 0.5*(sqrt(2)-1)*dx on diagonal inflows, with a positive floor for n>1.
            float subcellStep = sp.dx / float(n);
            float ctrlDist = controlDistance(port);
            distance = max(min(ctrlDist, 0.5 * subcellStep), ctrlDist - 0.5 * (sp.dx - subcellStep));
        }
        else if (face >= 0 && (U[U_ROUTE * sp.total + packC] & (256u << face)) != 0u &&
                 exitDir == ivec2(DX8[face], DZ8[face]))
        {
            // A diagonal ray can leave a refined parent through the
            // external cardinal face before it reaches the corner.
            control = controlHead(port);
            float subcellStep = sp.dx / float(n);
            float ctrlDist = controlDistance(port);
            distance = max(min(ctrlDist, 0.5 * subcellStep), ctrlDist - 0.5 * (sp.dx - subcellStep)) * SQRT2;
        }
        else
        {
            float terminal = exitDir == axis ? receiver : exitDir.x != 0 ? side.x : side.y;
            if (terminal == BIG) continue;
            uint pTarget = PackLocal(gx + exitDir.x, gz + exitDir.y, bx, bz);
            uint nr;
            // Keep the diagonal step along the face. faceLocal maps the crossed axes.
            control = faceLocal(pTarget, terminal, exitDir, axis, next - exitDir, n, nr);
            distance = 0.5 * dist8(d) * (1.0 / float(n) + 1.0 / float(nr));
        }
        float rock = bed + a.x;
        vec2 loss = entrain(a.y, rock, control, power * a.z / distance, ratio);
        if (n > 1u) columns[i].xy = a.xy - loss.yx;
        float excess = min(control, rock) - (rock - loss.y);
        if (excess > 0.0) atomicMax(S[STAT_MAX_FLUVIAL_UNDERSHOOT], floatBitsToUint(excess));
        total += loss;
    }
    return total / float(n * n);
}

void solveBedCompacted()
{
    uint cmd = commandWordOffset();
    uint T = sp.tilesX * sp.tilesZ;
    uint readBase = pc.ping == 0u ? 0u : T;
    uint writeBase = pc.ping == 0u ? T : 0u;
    uint readCntIdx = cmd + 3u + pc.ping;
    uint writeCntIdx = cmd + 3u + (pc.ping ^ 1u);
    uint activeCount = S[readCntIdx];
    int lid = int(gl_LocalInvocationIndex);
    uint src = pc.ping == 0u ? F_PING_A : F_PING_B;
    uint dst = pc.ping == 0u ? F_PING_B : F_PING_A;
    uint srcOff = (src - 11u) * sp.total;
    uint dstOff = (dst - 11u) * sp.total;
    int lx = int(gl_LocalInvocationID.x);
    int lz = int(gl_LocalInvocationID.y);
    int me = (lz + 1) * 18 + lx + 1;

    for (uint idx = gl_WorkGroupID.x; idx < activeCount; idx += gl_NumWorkGroups.x)
    {
        uint tile = TileLists[readBase + idx];
        uint tx = tile % sp.tilesX;
        uint tz = tile / sp.tilesX;
        int bx = int(tx) * 16, bz = int(tz) * 16;
        int gx = bx + lx, gz = bz + lz;

        if (lid == 0)
        {
            if (pc.ping == 0u) TileDirtyA[tile] = 0u;
            else TileDirtyB[tile] = 0u;
        }
        if (lid < 9)
        {
            int ntx = int(tx) + (lid % 3) - 1;
            int ntz = int(tz) + (lid / 3) - 1;
            uint base = 0u;
            if (ntx >= 0 && ntz >= 0 && ntx < int(sp.tilesX) && ntz < int(sp.tilesZ))
                base = tileBase(TileMeta[uint(ntz) * sp.tilesX + uint(ntx)]);
            sTileBase[lid] = base;
        }
        barrier();

        for (int j = lid; j < 324; j += 256)
        {
            int x = bx + j % 18 - 1, z = bz + j / 18 - 1;
            bool valid = false;
            uint p = 0u;
            if (interior(x, z))
            {
                p = PackLocal(x, z, bx, bz);
                valid = (U[p] & FLAG_IN_BASIN) != 0u;
            }
            s0[j] = s1[j] = valid ? X[srcOff + p] : BIG;
        }
        barrier();

        uint packC = sTileBase[4] + uint(lid);
        bool inB = interior(gx, gz) && (U[packC] & FLAG_IN_BASIN) != 0u;
        float initial = s0[me], terminal = initial;
        uint fl = inB ? U[packC] : 0u;
        bool openParent = (fl & FLAG_OUTLET_CELL) != 0u;
        uint port = openParent ? controlFor(uint(gx) + sp.W * uint(gz)) : 0u;
        int face = port != 0u ? controlAxis(port) : -1;
        uint route = inB ? U[U_ROUTE * sp.total + packC] : 255u;
        int d = int(route & 255u);
        bool isOutlet = openParent && (port == 0u || d == face);
        uint edges = route >> 8u;
        for (int k = 0; k < KSWEEP; ++k)
        {
            bool even = (k & 1) == 0;
            if (inB && terminal == BIG)
            {
                float receiver;
                vec2 side = vec2(BIG);
                bool ready = true;
                if (isOutlet) receiver = controlHead(port);
                else
                {
                    int dx = DX8[d], dz = DZ8[d];
                    int nb = me + dx + 18 * dz;
                    receiver = even ? s0[nb] : s1[nb];
                    ready = receiver != BIG;
                    if ((d & 1) != 0 && resolution(fl) > 1u)
                    {
                        if ((edges & (dx > 0 ? 1u : 16u)) != 0u)
                        {
                            side.x = face == (dx > 0 ? 0 : 4) ? controlHead(port) : (even ? s0[me + dx] : s1[me + dx]);
                            ready = ready && side.x != BIG;
                        }
                        if ((edges & (dz > 0 ? 4u : 64u)) != 0u)
                        {
                            side.y = face == (dz > 0 ? 2 : 6) ? controlHead(port) : (even ? s0[me + 18 * dz] : s1[me + 18 * dz]);
                            ready = ready && side.y != BIG;
                        }
                    }
                }
                if (ready)
                {
                    vec2 loss = inciseLocal(packC, gx, gz, bx, bz, receiver, side, isOutlet, port, face);
                    X[(F_LOSS_SOIL - 11u) * sp.total + packC] = loss.x;
                    X[(F_LOSS_ROCK - 11u) * sp.total + packC] = loss.y;
                    terminal = (F[F_ZBED * sp.total + packC] - loss.y) + max(0.0, F[F_HREG * sp.total + packC] - loss.x);
                }
            }
            if (even) s1[me] = terminal; else s0[me] = terminal;
            memoryBarrierBuffer();
            barrier();
        }
        if (inB) X[dstOff + packC] = terminal;
        bool pending = inB && terminal == BIG;
        bool resolved = inB && initial != terminal;
        reportDirtyAndChangeCompacted(lid, tx, tz, tile, writeBase, writeCntIdx, resolved, pending, pending);
        barrier();
    }
}

void commit(uint c, uint fl)
{
    float h = F[FI(F_HREG, c)], rock = F[FI(F_ZBED, c)];
    float soil = max(0.0, h - X[XI(F_LOSS_SOIL, c)]);
    float bed = rock - X[XI(F_LOSS_ROCK, c)];
    float mobile = (h - soil) * sp.cellArea, detached = (rock - bed) * sp.rockSoilDensityRatio * sp.cellArea;
    X[XI(F_SEDE, c)] = mobile + detached;
    float moment = 0.0;
    if (mobile > 0.0) moment = mobile * log(F[FI(F_D50, c)]);
    if (detached > 0.0) moment += detached * log(sp.substrate);
    X[XI(F_MOMENT, c)] = moment;
    if (soil == 0.0) F[FI(F_D50, c)] = sp.substrate;
    if ((fl & FLAG_OUTLET_CELL) != 0u)
    {
        uint j = controlFor(c);
        uint i = j == 0u ? STAT_SINGLE_OUTLET_INCISION : j + CONTROL_INCISION_OFFSET;
        S[i] = floatBitsToUint(uintBitsToFloat(S[i]) + ((rock - bed) + (h - soil)));
    }
    F[FI(F_HREG, c)] = soil;
    F[FI(F_ZBED, c)] = bed;
    F[FI(F_ZSURF, c)] = bed + soil;
    uint n = resolution(fl);
    if (n > 1u)
        for (uint i = 0u; i < n * n; ++i) columns[firstColumn(fl) + i].x += rock - bed;
}

void settle(uint c, uint fl)
{
    float volume = X[XI(F_IN, c)];
    float localGrain = F[FI(F_D50, c)];
    float size = volume > 0.0 ? exp(X[XI(F_IN_MOMENT, c)] / volume) : localGrain;
    if ((fl & FLAG_OUTLET_CELL) != 0u)
    {
        uint j = controlFor(c);
        uint series = j == 0u ? STAT_EXPORT_SERIES_START : j + CONTROL_EXPORT_SERIES_OFFSET;
        float exported = X[XI(F_PING_A, c)];
        if (j != 0u) exported *= uintBitsToFloat(S[j + CONTROL_SHARE_OFFSET]);
        S[series + pc.ping] = floatBitsToUint(exported);
        S[series + S[STAT_EROSION_STEPS] + pc.ping] = floatBitsToUint(exported > 0.0 ? size : localGrain);
    }
    float g = sp.depRatioG * sp.cellArea;
    float fraction = g / (g + sp.invRefRunoffScale * F[FI(F_Q, c)]);
    if (steepest(c) == 255 && (fl & FLAG_OUTLET_CELL) == 0u) fraction = 1.0;
    float deposit = volume * fraction / sp.cellArea;
    float soil = F[FI(F_HREG, c)];
    F[FI(F_D50, c)] = mixGrain(soil, localGrain, deposit, size);
    F[FI(F_HREG, c)] = soil + deposit;
    F[FI(F_ZSURF, c)] = F[FI(F_ZBED, c)] + (soil + deposit);
}

void main()
{
    uint p = pc.passId;
    if (p == PASS_PREPARE_GRAVITY) { prepareRelax(); return; }
    if (p == PASS_GRAVITY_RELAX) { relaxActive(); return; }
    if (p == PASS_PREPARE_SWEEP) { prepareSweep(); return; }
    if (p == PASS_FILL_SWEEP || p == PASS_FLOW_SWEEP || p == PASS_SEDIMENT_SWEEP)
    {
        sweepCompacted(p == PASS_FILL_SWEEP, p == PASS_SEDIMENT_SWEEP);
        return;
    }
    if (p == PASS_INCISION_SWEEP) { solveBedCompacted(); return; }

    uint wgIdx = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (wgIdx >= sp.inBasinTileCount) return;
    uint T = sp.tilesX * sp.tilesZ;
    uint tile = TileLists[2u * T + wgIdx];
    uint tx = tile % sp.tilesX;
    uint tz = tile / sp.tilesX;
    int x = int(tx * 16u + gl_LocalInvocationID.x);
    int z = int(tz * 16u + gl_LocalInvocationID.y);
    uint c = uint(x) + uint(z) * sp.W;
    int lid = int(gl_LocalInvocationIndex);
    uint packC = tileBase(TileMeta[tile]) + uint(lid);
    bool inB = interior(x, z) && (U[packC] & FLAG_IN_BASIN) != 0u;

    if (p == PASS_GRAVITY_INIT)
    {
        if (lid == 0) sRelaxCount = 0u;
        barrier();
        uint localSlot = 0u;
        if (inB)
        {
            U[U_ROUTE * sp.total + packC] = 0u;
            localSlot = atomicAdd(sRelaxCount, 1u);
        }
        barrier();
        if (lid == 0 && sRelaxCount > 0u)
            sRelaxBase = atomicAdd(S[STAT_CHANGE_COUNT], sRelaxCount);
        barrier();
        if (inB)
            X[sRelaxBase + localSlot] = uintBitsToFloat(c);
        return;
    }
    if (p == PASS_INCISION_INIT)
    {
        if (lid == 0) sSeed = 0u;
        barrier();
        if (inB)
        {
            bool isOutlet = (U[packC] & FLAG_OUTLET_CELL) != 0u;
            bool mobile = X[(F_MOBILITY - 11u) * sp.total + packC] > 0.0 && (isOutlet || int(U[U_ROUTE * sp.total + packC] & 255u) < 8);
            float val = mobile ? BIG : F[F_ZSURF * sp.total + packC];
            X[(F_PING_A - 11u) * sp.total + packC] = val;
            X[(F_PING_B - 11u) * sp.total + packC] = val;
            X[(F_LOSS_SOIL - 11u) * sp.total + packC] = 0.0;
            X[(F_LOSS_ROCK - 11u) * sp.total + packC] = 0.0;
            if (mobile) atomicOr(sSeed, 1u);
        }
        barrier();
        if (lid == 0 && sSeed != 0u)
        {
            uint cmd = commandWordOffset();
            TileDirtyA[tile] = 1u;
            uint slot = atomicAdd(S[cmd + 3u], 1u);
            TileLists[slot] = tile;
        }
        return;
    }
    if (p == PASS_SEDIMENT_INIT)
    {
        if (lid == 0) sSeed = 0u;
        barrier();
        if (inB)
        {
            X[(F_RANK - 11u) * sp.total + packC] = 0.0;
            X[(F_RANK_B - 11u) * sp.total + packC] = 0.0;
            X[(F_PING_A - 11u) * sp.total + packC] = 0.0;
            X[(F_PING_B - 11u) * sp.total + packC] = 0.0;
            X[(F_MASS_A - 11u) * sp.total + packC] = 0.0;
            X[(F_MASS_B - 11u) * sp.total + packC] = 0.0;
            X[(F_IN - 11u) * sp.total + packC] = 0.0;
            X[(F_IN_MOMENT - 11u) * sp.total + packC] = 0.0;
            if (X[(F_SEDE - 11u) * sp.total + packC] != 0.0 || X[(F_MOMENT - 11u) * sp.total + packC] != 0.0)
                atomicOr(sSeed, 1u);
        }
        barrier();
        if (lid == 0 && sSeed != 0u)
        {
            uint cmd = commandWordOffset();
            TileDirtyA[tile] = 1u;
            uint slot = atomicAdd(S[cmd + 3u], 1u);
            TileLists[slot] = tile;
        }
        return;
    }
    if (p == PASS_FILL_INIT)
    {
        if (inB)
        {
            bool isOutlet = (U[packC] & FLAG_OUTLET_CELL) != 0u;
            float zsurf;
            if (pc.checkChange != 0u)
            {
                zsurf = F[F_ZBED * sp.total + packC] + F[F_HREG * sp.total + packC];
                F[F_ZSURF * sp.total + packC] = zsurf;
            }
            else
            {
                zsurf = F[F_ZSURF * sp.total + packC];
            }
            float level = isOutlet ? max(zsurf, controlHead(controlFor(c))) : BIG;
            X[(F_FILLED - 11u) * sp.total + packC] = level;
            X[(F_PING_B - 11u) * sp.total + packC] = level;
            X[(F_RANK - 11u) * sp.total + packC] = 0.0;
            X[(F_RANK_B - 11u) * sp.total + packC] = 0.0;
            if (isOutlet)
            {
                uint cmd = commandWordOffset();
                int tx0 = max(0, int(tx) - 1);
                int tx1 = min(int(sp.tilesX) - 1, int(tx) + 1);
                int tz0 = max(0, int(tz) - 1);
                int tz1 = min(int(sp.tilesZ) - 1, int(tz) + 1);
                for (int nz = tz0; nz <= tz1; ++nz)
                {
                    uint row = uint(nz) * sp.tilesX;
                    for (int nx = tx0; nx <= tx1; ++nx)
                    {
                        uint nt = row + uint(nx);
                        if ((TileMeta[nt] & TILE_HAS_INBASIN) == 0u) continue;
                        if (atomicOr(TileDirtyA[nt], 1u) == 0u)
                        {
                            uint slot = atomicAdd(S[cmd + 3u], 1u);
                            TileLists[slot] = nt;
                        }
                    }
                }
            }
        }
        return;
    }
    if (p == PASS_FLOW_INIT)
    {
        if (lid == 0)
        {
            uint cmd = commandWordOffset();
            TileDirtyA[tile] = 1u;
            uint slot = atomicAdd(S[cmd + 3u], 1u);
            TileLists[slot] = tile;
        }
        if (inB)
        {
            bool isOutlet = (U[packC] & FLAG_OUTLET_CELL) != 0u;
            buildNetwork(c, x, z, isOutlet);
            X[(F_PING_A - 11u) * sp.total + packC] = 0.0;
            X[(F_PING_B - 11u) * sp.total + packC] = 0.0;
            X[(F_MASS_A - 11u) * sp.total + packC] = 0.0;
            X[(F_MASS_B - 11u) * sp.total + packC] = 0.0;
        }
        return;
    }

    if (!interior(x, z)) return;
    if (p == PASS_PRODUCE_MATERIAL || p == PASS_CREEP_LEGACY || p == PASS_RECONCILE_COLUMNS || p == PASS_SURVEY_FREE_FACE)
    {
        materialPass(p, c, x, z, inB);
        return;
    }
    if (!inB) return;
    uint fl = U[packC];
    if (p == PASS_NORMAL_DEPTH) normalDepth(c, x, z);
    else if (p == PASS_CROSS_SECTION) section(c, x, z);
    else if (p == PASS_ALLOCATE_PATCH) allocatePatch(c, fl);
    else if (p == PASS_DISTRIBUTE_POWER) distributePower(c, fl);
    else if (p == PASS_CLAST_JOURNAL) clastPass(c);
    else if (p == PASS_COMMIT_INCISION) commit(c, fl);
    else if (p == PASS_SETTLE_SEDIMENT) settle(c, fl);
}
