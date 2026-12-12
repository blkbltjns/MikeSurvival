#version 450

// Production Vulkan GPU Stage B 2 m continuous sub-basin solver kernel.
// Driven directly by StageBPhysicsConstants via StepParamsBuf (GpuStageBCompute on StageB-GPU thread).
// Features 16x16 workgroups, 18x18 double-buffered LDS K=16 sweeps, active-halo/in-basin mask guards,
// and exact ping-pong Active-Tile Dirty-Bit Skipping (zero stale reads, zero wasted bbox-corner traffic).

#define BIG 1.0e30
#define KSWEEP 16

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) buffer FBuf { float F[]; };
layout(set = 0, binding = 1, std430) buffer UBuf { uint U[]; };
layout(set = 0, binding = 2, std430) buffer SBuf { uint S[]; };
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
    float maxWeathCut;
    float minBedRel;
    float invHillScSq;
    float hillMaxAngle;
    float maxHillRatio;
    float maxSlopeRatioSq;
    float hillFluxCap;
    float slumpCap;
    float cutbankMaxAngle;
    float inciseRampTop;
    float pfEps;
    float mfdChannelGate;
    float invRefRunoffScale;
    float heyThorne;
    float coverCap;
    float invAlluvHStar;
    float fineD50;
    float manningN;
    float rhoG;
    float invSubmergedRhoG;
    float critShields;
    float shieldsRampTop;
    float soilK;
    float bedRet;
    float depRatioG;
    float minSlopeGate;
    float minQGate;
    float gravity;
    float d84;
    float d84Cubed;
    float rrCoeff;
    float rrExpLow;
    float rrTransQ;
    float rrTransPow;
    float rrTransExp;
    float minHydSlope;
    uint convRadius;
} sp;
layout(set = 0, binding = 4, std430) readonly buffer TileMetaBuf { uint TileMeta[]; };
layout(set = 0, binding = 5, std430) buffer TileDirtyABuf { uint TileDirtyA[]; };
layout(set = 0, binding = 6, std430) buffer TileDirtyBBuf { uint TileDirtyB[]; };

layout(push_constant, std430) uniform PC
{
    uint passId;
    uint ping;
    uint checkChange;
    uint pad0;
} pc;

// Float fields (24 total, with verified non-overlapping step-temporary aliases)
#define F_ZBED        0u
#define F_HREG        1u
#define F_ZSURF       2u
#define F_INCISE      3u
#define F_GATE        4u
#define F_WEATH       5u
#define F_BULK        6u
#define F_HILLDIFF    7u
#define F_ZPM         8u
#define F_OUTFLOOR    9u
#define F_BASEQ       10u
#define F_KROCK       11u
#define F_D50         12u
#define F_ERODF       13u
#define F_FRACW       14u
#define F_FILLED      15u
#define F_PFILL       15u  // aliased with F_FILLED (Pass 11 reads F_FILLED[c] before writing F_PFILL[c])
#define F_Q           16u
#define F_QSIN        17u
#define F_RECDIST     18u
#define F_SLOPE       19u
#define F_SEDG        19u  // aliased with F_SLOPE (Pass 9 reads F_SLOPE[c] before writing F_SEDG[c])
#define F_PALPHA      19u  // aliased with F_SEDG (Pass 11 writes F_PALPHA[c])
#define F_WCH         20u
#define F_SEDE        20u  // aliased with F_WCH (Pass 9 reads F_WCH[c] before writing F_SEDE[c])
#define F_PDIN        20u  // aliased with F_SEDE (Pass 11 writes F_PDIN[c])
#define F_WHILL       21u
#define F_WSUM_SIGNED 21u  // aliased with F_WHILL (Pass 9 reads F_WHILL[c] before writing F_WSUM_SIGNED[c])
#define F_PAROCK      21u  // aliased with F_WSUM_SIGNED (Pass 11 writes F_PAROCK[c])
#define F_PING_A      22u
#define F_PING_B      23u
#define F_CHW         24u  // channel half-width b = W/2 of a competent bankfull channel cell (0 elsewhere)
#define F_CHC         25u  // parabolic bankfull centre depth H_c of that channel cell

// Uint fields
#define U_FLAGS   0u
#define U_RECDIR  1u
#define U_SEDKIND 2u

// Cell flags in U_FLAGS
#define FLAG_IN_BASIN    1u
#define FLAG_ACTIVE_HALO 2u
#define FLAG_OUTLET      4u
#define FLAG_POUR_THROAT 8u
#define FLAG_BORDER_RING 16u

// Tile metadata flags in TileMeta[]
#define TILE_HAS_HALO    1u
#define TILE_HAS_PF_CELL 2u // InBasin or BorderRing
#define TILE_HAS_INBASIN 4u

shared float s0[324];
shared float s1[324];
shared float s2[324];
shared uint sTileActive;
shared uint sBitChg;
shared uint sChg;
shared uint sMaxD;

const float SQRT2 = 1.4142135623730951;
const float INV_SQRT2 = 0.7071067811865475;
const int DX8[8] = int[8](1, 1, 0, -1, -1, -1, 0, 1);
const int DZ8[8] = int[8](0, 1, 1, 1, 0, -1, -1, -1);
const float DIRF[8] = float[8](1.0, INV_SQRT2, 1.0, INV_SQRT2, 1.0, INV_SQRT2, 1.0, INV_SQRT2);

float dist8(int d) { return (d & 1) == 0 ? sp.dx : sp.dx * SQRT2; }
uint FI(uint field, uint c) { return field * sp.total + c; }
uint UI(uint field, uint c) { return field * sp.total + c; }

// Uniform-control-flow Active-Tile Dirty-Bit gate for K=16 iterative sweeps.
// Clears this tile's write-side dirty bit and wakes up iff this tile is PF-active and
// itself or any of its 8 neighboring tiles was dirty on the previous dispatch.
bool enterDirtyTile(int lid, uint myTile)
{
    if (lid == 0)
    {
        uint isActive = 0u;
        if ((TileMeta[myTile] & TILE_HAS_PF_CELL) != 0u)
        {
            int tx = int(gl_WorkGroupID.x);
            int ty = int(gl_WorkGroupID.y);
            int tx0 = max(0, tx - 1);
            int tx1 = min(int(sp.tilesX) - 1, tx + 1);
            int ty0 = max(0, ty - 1);
            int ty1 = min(int(sp.tilesY) - 1, ty + 1);
            for (int ny = ty0; ny <= ty1 && isActive == 0u; ny++)
            {
                uint row = uint(ny) * sp.tilesX;
                for (int nx = tx0; nx <= tx1; nx++)
                {
                    uint v = (pc.ping == 0u) ? TileDirtyA[row + uint(nx)] : TileDirtyB[row + uint(nx)];
                    if (v != 0u) { isActive = 1u; break; }
                }
            }
        }
        sTileActive = isActive;
        if (pc.ping == 0u) TileDirtyB[myTile] = 0u;
        else TileDirtyA[myTile] = 0u;
    }
    barrier();
    return sTileActive != 0u;
}

void reportDirtyAndChange(int lid, uint myTile, bool bitDiff, bool convChg, float delta)
{
    if (lid == 0) { sBitChg = 0u; sChg = 0u; sMaxD = 0u; }
    barrier();
    if (bitDiff) atomicOr(sBitChg, 1u);
    if (convChg)
    {
        atomicAdd(sChg, 1u);
        atomicMax(sMaxD, floatBitsToUint(delta));
    }
    barrier();
    if (lid == 0)
    {
        if (sBitChg != 0u || sChg != 0u)
        {
            if (pc.ping == 0u) TileDirtyB[myTile] = 1u;
            else TileDirtyA[myTile] = 1u;
        }
        if (pc.checkChange != 0u && sChg > 0u)
        {
            atomicAdd(S[0], sChg);
            atomicMax(S[1], sMaxD);
        }
    }
}

void initTileDirtyForSweep(int lid, uint myTile)
{
    if (lid == 0)
    {
        TileDirtyA[myTile] = ((TileMeta[myTile] & TILE_HAS_PF_CELL) != 0u) ? 1u : 0u;
        TileDirtyB[myTile] = 0u;
    }
}

// Positive flux = net regolith entering `self` from `nb`.
float roeringFluxFromNeighbor(int nb, int self)
{
    float hNb = s2[nb];
    float hSelf = s2[self];
    if (hNb < 0.0 || hSelf < 0.0) return 0.0;
    float dzM = s0[nb] - s0[self];
    if (dzM == 0.0) return 0.0;
    bool nbDonor = dzM > 0.0;
    float donorH = nbDonor ? s1[nb] : s1[self];
    if (donorH <= 0.0) return 0.0;
    float edgeRatioBase = (hNb + hSelf) * 0.5;
    if (edgeRatioBase <= 0.0) return 0.0;
    float slopeF = dzM * sp.invDx;
    float sRatioSq = min(sp.maxSlopeRatioSq, (slopeF * slopeF) * sp.invHillScSq);
    float rDiff = min(sp.maxHillRatio, edgeRatioBase / (1.0 - sRatioSq));
    float flux = rDiff * dzM;
    float maxAngleM = sp.hillMaxAngle;
    if (nbDonor)
    {
        flux = min(flux, donorH * sp.hillFluxCap);
        if (dzM > maxAngleM) flux = max(flux, min(donorH * sp.slumpCap, (dzM - maxAngleM) * sp.slumpCap));
    }
    else
    {
        flux = -min(-flux, donorH * sp.hillFluxCap);
        float negDz = -dzM;
        if (negDz > maxAngleM) flux = min(flux, -min(donorH * sp.slumpCap, (negDz - maxAngleM) * sp.slumpCap));
    }
    return flux;
}

// Incised channel banks are cohesive and rooted: they keep the carved section until the cell-to-cell drop exceeds the
// stable bank angle, then fail by mass wasting (Thorne 1982; Osman & Thorne 1988). No diffusive creep term.
float cutbankFluxFromNeighbor(int nb, int self)
{
    float incNb = s2[nb];
    if (incNb < 0.0) return 0.0; // neighbor outside activeHaloMask
    float incSelf = s2[self];
    float maxIncise = max(incNb, incSelf);
    if (maxIncise <= 0.0) return 0.0;
    float inciseGate = smoothstep(0.0, sp.inciseRampTop, maxIncise);
    float dzM = s0[nb] - s0[self];
    float hNb = s1[nb], hSelf = s1[self];
    float flux = 0.0;
    if (dzM > sp.cutbankMaxAngle && hNb > 0.0)
        flux = min(hNb * sp.slumpCap, (dzM - sp.cutbankMaxAngle) * sp.slumpCap) * inciseGate;
    else if (-dzM > sp.cutbankMaxAngle && hSelf > 0.0)
        flux = -min(hSelf * sp.slumpCap, (-dzM - sp.cutbankMaxAngle) * sp.slumpCap) * inciseGate;
    return flux;
}

// Bit e set iff the 8-neighbor at offset e drains (single D8 receiver) into cell (gx, gz).
uint channelFeedMask(int gx, int gz)
{
    uint m = 0u;
    for (int e = 0; e < 8; e++)
    {
        int nx = gx + DX8[e];
        int nz = gz + DZ8[e];
        if (nx < 0 || nx >= int(sp.W) || nz < 0 || nz >= int(sp.H)) continue;
        if (U[UI(U_RECDIR, uint(nz) * sp.W + uint(nx))] == uint((e + 4) & 7)) m |= (1u << uint(e));
    }
    return m;
}

// Bankfull parabolic section (HydrologyField.SolveOpenChannelHydraulics: Hey & Thorne width, Rickenmann & Recking
// velocity, Chow parabola H = 1.5 D). Returns width W and centre depth H_c.
void bankfullSection(float q, float s, out float W, out float Hc)
{
    float qq = max(q, 1.0e-6);
    float ss = max(s, sp.minHydSlope);
    W = sp.heyThorne * sqrt(qq);
    float unitQ = qq / W;
    float gs = sp.gravity * ss;
    float qStar = unitQ / sqrt(gs * sp.d84Cubed);
    float uStar = sp.rrCoeff * pow(qStar, sp.rrExpLow)
                * pow(1.0 + pow(qStar / sp.rrTransQ, sp.rrTransPow), sp.rrTransExp);
    float v = uStar * sqrt(gs * sp.d84);
    Hc = 1.5 * unitQ / v;
}

// Cell-mean depth of the parabola (half-width b, centre depth Hc) over a cell of side dx whose centre is r from the axis
// (HydrologyField.CellMeanBankfullDepth).
float cellMeanBankfullDepth(float r, float b, float Hc)
{
    float lo = max(r - 0.5 * sp.dx, -b);
    float hi = min(r + 0.5 * sp.dx, b);
    if (hi <= lo) return 0.0;
    float inv3b2 = 1.0 / (3.0 * b * b);
    float primHi = hi - hi * hi * hi * inv3b2;
    float primLo = lo - lo * lo * lo * inv3b2;
    return Hc * (primHi - primLo) * sp.invDx;
}

void main()
{
    int W = int(sp.W);
    int H = int(sp.H);
    uint myTile = gl_WorkGroupID.y * sp.tilesX + gl_WorkGroupID.x;
    int bx = int(gl_WorkGroupID.x) * 16;
    int bz = int(gl_WorkGroupID.y) * 16;
    int lx = int(gl_LocalInvocationID.x);
    int lz = int(gl_LocalInvocationID.y);
    int lid = lz * 16 + lx;
    int gx = bx + lx;
    int gz = bz + lz;
    bool inB = gx < W && gz < H;
    uint c = inB ? uint(gz * W + gx) : 0u;
    int my = (lz + 1) * 18 + (lx + 1);
    uint p = pc.passId;

    // ---- Pass 0: Heimsath differential weathering (every 3 erosion steps) ----
    if (p == 0u)
    {
        if ((TileMeta[myTile] & TILE_HAS_HALO) == 0u) return;
        if (!inB || gx < 1 || gx >= W - 1 || gz < 1 || gz >= H - 1) return;
        uint fl = U[UI(U_FLAGS, c)];
        if ((fl & FLAG_ACTIVE_HALO) == 0u || (fl & FLAG_POUR_THROAT) != 0u) return;
        float wr = F[FI(F_WEATH, c)];
        if (wr <= 0.0 || F[FI(F_GATE, c)] > 0.0 || F[FI(F_INCISE, c)] > 0.0) return;
        float h = F[FI(F_HREG, c)];
        float dBed = min(sp.maxWeathCut, wr * exp(-(h * sp.invHStarWeath)));
        if (dBed <= 0.0) return;
        float prevBed = F[FI(F_ZBED, c)];
        float nextBed = max(sp.minBedRel, prevBed - dBed);
        float actualCut = prevBed - nextBed;
        if (actualCut <= 0.0) return;
        F[FI(F_ZBED, c)] = nextBed;
        h += actualCut * F[FI(F_BULK, c)];
        F[FI(F_HREG, c)] = h;
        F[FI(F_ZSURF, c)] = nextBed + h;
        return;
    }

    // ---- Pass 1: Roering nonlinear creep + 33 deg talus slumping compute -> F_PING_A (net delta) ----
    if (p == 1u)
    {
        if ((TileMeta[myTile] & TILE_HAS_HALO) == 0u) return;
        for (int k = lid; k < 324; k += 256)
        {
            int px = bx - 1 + (k % 18), pz = bz - 1 + (k / 18);
            if (px >= 0 && px < W && pz >= 0 && pz < H)
            {
                uint nc = uint(pz * W + px);
                uint nfl = U[UI(U_FLAGS, nc)];
                bool activeH = (nfl & FLAG_ACTIVE_HALO) != 0u;
                bool blk = !activeH || F[FI(F_GATE, nc)] > 0.0 || F[FI(F_INCISE, nc)] > 0.0;
                s0[k] = activeH ? F[FI(F_ZSURF, nc)] : 0.0;
                s1[k] = activeH ? F[FI(F_HREG, nc)] : 0.0;
                s2[k] = blk ? -1.0 : F[FI(F_HILLDIFF, nc)];
            }
            else
            {
                s0[k] = 0.0; s1[k] = 0.0; s2[k] = -1.0;
            }
        }
        barrier();
        if (!inB || gx < 1 || gx >= W - 1 || gz < 1 || gz >= H - 1) return;
        uint fl = U[UI(U_FLAGS, c)];
        float net = 0.0;
        if ((fl & FLAG_ACTIVE_HALO) != 0u && (fl & FLAG_POUR_THROAT) == 0u && s2[my] >= 0.0)
        {
            net = roeringFluxFromNeighbor(my - 1, my)
                + roeringFluxFromNeighbor(my + 1, my)
                + roeringFluxFromNeighbor(my - 18, my)
                + roeringFluxFromNeighbor(my + 18, my);
        }
        F[FI(F_PING_A, c)] = net;
        return;
    }

    // ---- Pass 2: Roering creep commit ----
    if (p == 2u)
    {
        if ((TileMeta[myTile] & TILE_HAS_HALO) == 0u) return;
        if (!inB || gx < 1 || gx >= W - 1 || gz < 1 || gz >= H - 1) return;
        uint fl = U[UI(U_FLAGS, c)];
        if ((fl & FLAG_ACTIVE_HALO) == 0u || (fl & FLAG_POUR_THROAT) != 0u) return;
        float delta = F[FI(F_PING_A, c)];
        if (delta == 0.0) return;
        float nextH = max(0.0, F[FI(F_HREG, c)] + delta);
        F[FI(F_HREG, c)] = nextH;
        F[FI(F_ZSURF, c)] = F[FI(F_ZBED, c)] + nextH;
        return;
    }

    // ---- Pass 3: Wet cutbank failure relaxation compute -> F_PING_A (net delta) ----
    if (p == 3u)
    {
        if ((TileMeta[myTile] & TILE_HAS_INBASIN) == 0u) return;
        for (int k = lid; k < 324; k += 256)
        {
            int px = bx - 1 + (k % 18), pz = bz - 1 + (k / 18);
            if (px >= 0 && px < W && pz >= 0 && pz < H)
            {
                uint nc = uint(pz * W + px);
                bool activeH = (U[UI(U_FLAGS, nc)] & FLAG_ACTIVE_HALO) != 0u;
                s0[k] = activeH ? F[FI(F_ZSURF, nc)] : 0.0;
                s1[k] = activeH ? F[FI(F_HREG, nc)] : 0.0;
                s2[k] = activeH ? F[FI(F_INCISE, nc)] : -1.0;
            }
            else
            {
                s0[k] = 0.0; s1[k] = 0.0; s2[k] = -1.0;
            }
        }
        barrier();
        if (!inB || gx < 1 || gx >= W - 1 || gz < 1 || gz >= H - 1) return;
        uint fl = U[UI(U_FLAGS, c)];
        float net = 0.0;
        if ((fl & FLAG_IN_BASIN) != 0u && (fl & FLAG_OUTLET) == 0u)
        {
            if (s2[my] > 0.0 || s2[my - 1] > 0.0 || s2[my + 1] > 0.0 || s2[my - 18] > 0.0 || s2[my + 18] > 0.0)
            {
                net = cutbankFluxFromNeighbor(my - 1, my)
                    + cutbankFluxFromNeighbor(my + 1, my)
                    + cutbankFluxFromNeighbor(my - 18, my)
                    + cutbankFluxFromNeighbor(my + 18, my);
            }
        }
        F[FI(F_PING_A, c)] = net;
        return;
    }

    // ---- Pass 4: Wet cutbank failure commit ----
    if (p == 4u)
    {
        if ((TileMeta[myTile] & TILE_HAS_INBASIN) == 0u) return;
        if (!inB || gx < 1 || gx >= W - 1 || gz < 1 || gz >= H - 1) return;
        uint fl = U[UI(U_FLAGS, c)];
        if ((fl & FLAG_IN_BASIN) == 0u || (fl & FLAG_OUTLET) != 0u) return;
        float delta = F[FI(F_PING_A, c)];
        if (delta == 0.0) return;
        float nextH = max(0.0, F[FI(F_HREG, c)] + delta);
        float zBed = F[FI(F_ZBED, c)];
        float maxReg = max(0.0, F[FI(F_ZPM, c)] - zBed);
        float h = min(nextH, maxReg);
        F[FI(F_HREG, c)] = h;
        F[FI(F_ZSURF, c)] = zBed + h;
        return;
    }

    // ---- Pass 5: Depression fill init (mirrors BOTH F_FILLED and F_PING_B for exact dirty-tile skipping) ----
    if (p == 5u)
    {
        initTileDirtyForSweep(lid, myTile);
        if ((TileMeta[myTile] & TILE_HAS_PF_CELL) == 0u) return;
        if (!inB) return;
        uint fl = U[UI(U_FLAGS, c)];
        float v = BIG;
        if ((fl & FLAG_POUR_THROAT) != 0u)
            v = max(F[FI(F_ZSURF, c)], F[FI(F_OUTFLOOR, c)]);
        else if ((fl & FLAG_BORDER_RING) != 0u)
            v = F[FI(F_ZSURF, c)];
        F[FI(F_FILLED, c)] = v;
        F[FI(F_PING_B, c)] = v;
        return;
    }

    // ---- Pass 6: Depression fill K=16 LDS sweep with Active-Tile Dirty-Bit Skipping ----
    if (p == 6u)
    {
        if (!enterDirtyTile(lid, myTile)) return;
        uint srcF = pc.ping == 0u ? F_FILLED : F_PING_B;
        uint dstF = pc.ping == 0u ? F_PING_B : F_FILLED;
        for (int k = lid; k < 324; k += 256)
        {
            int px = bx - 1 + (k % 18), pz = bz - 1 + (k / 18);
            float v = BIG;
            if (px >= 0 && px < W && pz >= 0 && pz < H)
            {
                uint nc = uint(pz * W + px);
                if ((U[UI(U_FLAGS, nc)] & (FLAG_IN_BASIN | FLAG_BORDER_RING)) != 0u)
                    v = F[FI(srcF, nc)];
            }
            s0[k] = v;
            s1[k] = v;
        }
        barrier();
        uint fl = inB ? U[UI(U_FLAGS, c)] : 0u;
        bool movable = inB && ((fl & FLAG_IN_BASIN) != 0u) && ((fl & FLAG_POUR_THROAT) == 0u);
        float zs = movable ? F[FI(F_ZSURF, c)] : 0.0;
        float initV = s0[my];
        for (int t = 0; t < KSWEEP; t++)
        {
            if ((t & 1) == 0)
            {
                float cur = s0[my];
                if (movable)
                {
                    float m = min(min(min(s0[my - 19], s0[my - 18]), min(s0[my - 17], s0[my - 1])),
                                  min(min(s0[my + 1], s0[my + 17]), min(s0[my + 18], s0[my + 19])));
                    if (m < BIG) cur = min(cur, max(zs, m + sp.pfEps));
                }
                s1[my] = cur;
            }
            else
            {
                float cur = s1[my];
                if (movable)
                {
                    float m = min(min(min(s1[my - 19], s1[my - 18]), min(s1[my - 17], s1[my - 1])),
                                  min(min(s1[my + 1], s1[my + 17]), min(s1[my + 18], s1[my + 19])));
                    if (m < BIG) cur = min(cur, max(zs, m + sp.pfEps));
                }
                s0[my] = cur;
            }
            barrier();
        }
        float finV = s0[my];
        if (inB) F[FI(dstF, c)] = finV;
        bool chg = movable && (finV != initV);
        reportDirtyAndChange(lid, myTile, chg, chg, abs(finV - initV));
        return;
    }

    // ---- Pass 7: MFD receiver & weights setup + init BOTH F_PING_A & F_PING_B ----
    if (p == 7u)
    {
        initTileDirtyForSweep(lid, myTile);
        if ((TileMeta[myTile] & TILE_HAS_PF_CELL) == 0u) return;
        for (int k = lid; k < 324; k += 256)
        {
            int px = bx - 1 + (k % 18), pz = bz - 1 + (k / 18);
            float v = BIG;
            if (px >= 0 && px < W && pz >= 0 && pz < H)
            {
                uint nc = uint(pz * W + px);
                if ((U[UI(U_FLAGS, nc)] & (FLAG_IN_BASIN | FLAG_BORDER_RING)) != 0u)
                    v = F[FI(F_FILLED, nc)];
            }
            s0[k] = v;
        }
        barrier();
        if (!inB) return;
        uint fl = U[UI(U_FLAGS, c)];
        float q0 = ((fl & (FLAG_IN_BASIN | FLAG_BORDER_RING)) != 0u) ? F[FI(F_BASEQ, c)] : 0.0;
        F[FI(F_Q, c)] = q0;
        if ((fl & FLAG_IN_BASIN) == 0u || (fl & FLAG_OUTLET) != 0u)
        {
            U[UI(U_RECDIR, c)] = 255u;
            F[FI(F_SLOPE, c)] = 0.0;
            F[FI(F_RECDIST, c)] = sp.dx;
            F[FI(F_WCH, c)] = 0.0;
            F[FI(F_WHILL, c)] = 0.0;
            F[FI(F_PING_A, c)] = 0.0;
            F[FI(F_PING_B, c)] = 0.0;
            return;
        }
        float zc = s0[my];
        float bestS = 0.0, bDist = sp.dx, whill = 0.0;
        uint bDir = 255u;
        for (int d = 0; d < 8; d++)
        {
            int nx = gx + DX8[d], nz = gz + DZ8[d];
            if (nx < 0 || nx >= W || nz < 0 || nz >= H) continue;
            float drop = zc - s0[(lz + 1 + DZ8[d]) * 18 + (lx + 1 + DX8[d])];
            if (drop <= 0.0) continue;
            float s = drop / dist8(d);
            if (s > bestS) { bestS = s; bDir = uint(d); bDist = dist8(d); }
            whill += (s * sqrt(s)) * DIRF[d];
        }
        U[UI(U_RECDIR, c)] = bDir;
        F[FI(F_SLOPE, c)] = bestS;
        F[FI(F_RECDIST, c)] = bDist;
        F[FI(F_WCH, c)] = 0.0;
        F[FI(F_WHILL, c)] = whill;
        // Channel threads (q > gate) carry all of Q to the single steepest receiver; hillslope runoff disperses (MFD).
        float d0 = q0 > sp.mfdChannelGate ? (bDir != 255u ? -q0 : 0.0) : (whill > 0.0 ? (q0 / whill) : 0.0);
        F[FI(F_PING_A, c)] = d0;
        F[FI(F_PING_B, c)] = d0;
        return;
    }

    // ---- Pass 8: MFD Q pull K=16 LDS sweep with Active-Tile Dirty-Bit Skipping ----
    if (p == 8u)
    {
        if (!enterDirtyTile(lid, myTile)) return;
        uint srcF = pc.ping == 0u ? F_PING_A : F_PING_B;
        uint dstF = pc.ping == 0u ? F_PING_B : F_PING_A;
        for (int k = lid; k < 324; k += 256)
        {
            int px = bx - 1 + (k % 18), pz = bz - 1 + (k / 18);
            float dv = 0.0;
            float zv = -BIG;
            if (px >= 0 && px < W && pz >= 0 && pz < H)
            {
                uint nc = uint(pz * W + px);
                if ((U[UI(U_FLAGS, nc)] & (FLAG_IN_BASIN | FLAG_BORDER_RING)) != 0u)
                {
                    dv = F[FI(srcF, nc)];
                    zv = F[FI(F_FILLED, nc)];
                }
            }
            s0[k] = dv;
            s1[k] = dv;
            s2[k] = zv;
        }
        barrier();
        uint fl = inB ? U[UI(U_FLAGS, c)] : 0u;
        bool activeCell = inB && ((fl & (FLAG_IN_BASIN | FLAG_BORDER_RING)) != 0u);
        bool outB = !activeCell || ((fl & FLAG_OUTLET) != 0u);
        float q0 = activeCell ? F[FI(F_BASEQ, c)] : 0.0;
        bool hasRec = (!outB) && U[UI(U_RECDIR, c)] != 255u;
        float whill = (!outB) ? F[FI(F_WHILL, c)] : 0.0;
        uint feed = activeCell ? channelFeedMask(gx, gz) : 0u;
        float initQ = activeCell ? F[FI(F_Q, c)] : 0.0;
        float initSigned = s0[my];
        float zc = s2[my];
        float qCur = q0;
        for (int t = 0; t < KSWEEP; t++)
        {
            float q = q0;
            if ((t & 1) == 0)
            {
                if (activeCell)
                {
                    for (int e = 0; e < 8; e++)
                    {
                        int nb = my + DZ8[e] * 18 + DX8[e];
                        float v = s0[nb];
                        if (v == 0.0) continue;
                        float drop = s2[nb] - zc;
                        if (drop <= 0.0) continue;
                        float w;
                        if (v < 0.0)
                        {
                            if ((feed & (1u << uint(e))) == 0u) continue;
                            w = 1.0;
                        }
                        else
                        {
                            float s = drop / dist8(e);
                            w = (s * sqrt(s)) * DIRF[e];
                        }
                        q += abs(v) * w;
                    }
                }
                qCur = q;
                s1[my] = outB ? 0.0 : (q > sp.mfdChannelGate ? (hasRec ? -q : 0.0) : (whill > 0.0 ? (q / whill) : 0.0));
            }
            else
            {
                if (activeCell)
                {
                    for (int e = 0; e < 8; e++)
                    {
                        int nb = my + DZ8[e] * 18 + DX8[e];
                        float v = s1[nb];
                        if (v == 0.0) continue;
                        float drop = s2[nb] - zc;
                        if (drop <= 0.0) continue;
                        float w;
                        if (v < 0.0)
                        {
                            if ((feed & (1u << uint(e))) == 0u) continue;
                            w = 1.0;
                        }
                        else
                        {
                            float s = drop / dist8(e);
                            w = (s * sqrt(s)) * DIRF[e];
                        }
                        q += abs(v) * w;
                    }
                }
                qCur = q;
                s0[my] = outB ? 0.0 : (q > sp.mfdChannelGate ? (hasRec ? -q : 0.0) : (whill > 0.0 ? (q / whill) : 0.0));
            }
            barrier();
        }
        float finSigned = s0[my];
        if (inB)
        {
            F[FI(dstF, c)] = finSigned;
            if (activeCell) F[FI(F_Q, c)] = qCur;
        }
        float dq = abs(qCur - initQ);
        bool convChg = activeCell && (dq > max(1e-7, 1e-6 * abs(qCur)));
        bool bitDiff = activeCell && (finSigned != initSigned);
        reportDirtyAndChange(lid, myTile, bitDiff, convChg, dq);
        return;
    }

    // ---- Pass 9: SPACE Shields gate & sediment constants + init BOTH F_PING_A & F_PING_B ----
    // Reads F_SLOPE, F_WCH, F_WHILL before aliasing them with F_SEDG, F_SEDE, F_WSUM_SIGNED.
    if (p == 9u)
    {
        initTileDirtyForSweep(lid, myTile);
        if ((TileMeta[myTile] & TILE_HAS_PF_CELL) == 0u) return;
        if (!inB) return;
        uint fl = U[UI(U_FLAGS, c)];
        F[FI(F_QSIN, c)] = 0.0;
        F[FI(F_CHW, c)] = 0.0;
        F[FI(F_CHC, c)] = 0.0;
        if ((fl & FLAG_IN_BASIN) == 0u || (fl & FLAG_OUTLET) != 0u)
        {
            U[UI(U_SEDKIND, c)] = 0u;
            F[FI(F_GATE, c)] = 0.0;
            F[FI(F_SEDG, c)] = 1.0;
            F[FI(F_SEDE, c)] = 0.0;
            F[FI(F_WSUM_SIGNED, c)] = 0.0;
            F[FI(F_PING_A, c)] = 0.0;
            F[FI(F_PING_B, c)] = 0.0;
            return;
        }
        float q = F[FI(F_Q, c)];
        float s = F[FI(F_SLOPE, c)];
        float whill = F[FI(F_WHILL, c)];
        bool ch = q > sp.mfdChannelGate;
        uint rec = U[UI(U_RECDIR, c)];
        float ws = ch ? (rec != 255u ? -1.0 : 0.0) : whill;
        uint kind = 0u;
        float gate = 0.0, onePlusG = 1.0, eFlux = 0.0;
        if (rec != 255u && s > sp.minSlopeGate && q > sp.minQGate)
        {
            float effArea = q * sp.invRefRunoffScale;
            float width = max(sp.dx, sp.heyThorne * sqrt(q));
            float unitQ = q / width;
            float h = F[FI(F_HREG, c)];
            float cover = h > sp.coverCap ? 1.0 : 1.0 - exp(-(h * sp.invAlluvHStar));
            float expose = 1.0 - cover;
            float effD50 = sp.fineD50 * cover + F[FI(F_D50, c)] * expose;
            float hw = pow((sp.manningN * unitQ) / sqrt(s), 0.6);
            float tauStar = (sp.rhoG * hw * s) * sp.invSubmergedRhoG / effD50;
            float depRefArea = max(sp.cellArea, effArea);
            float gFactor = sp.depRatioG * (sp.cellArea / depRefArea);
            onePlusG = 1.0 + gFactor;
            if (tauStar <= sp.critShields)
            {
                kind = 1u;
            }
            else
            {
                kind = 2u;
                gate = smoothstep(sp.critShields, sp.shieldsRampTop, tauStar);
                float sqrtEffArea = sqrt(effArea);
                float eSoil = sp.soilK * cover * gate * sqrtEffArea * s;
                float eRock = F[FI(F_KROCK, c)] * expose * gate * sqrtEffArea * s;
                eFlux = (eSoil + sp.bedRet * eRock) * sp.cellArea;
                // Competent channel (bankfull shear above threshold): publish its parabolic bankfull section so pass 14
                // can inset the bed below the Stage A tread to the conveyance depth.
                if (ch)
                {
                    float secW, secHc;
                    bankfullSection(q, s, secW, secHc);
                    F[FI(F_CHW, c)] = 0.5 * secW;
                    F[FI(F_CHC, c)] = secHc;
                }
            }
        }
        F[FI(F_GATE, c)] = gate;
        F[FI(F_SEDG, c)] = onePlusG;
        F[FI(F_SEDE, c)] = eFlux;
        F[FI(F_WSUM_SIGNED, c)] = ws;
        U[UI(U_SEDKIND, c)] = kind;
        float qOut0 = (kind == 2u) ? (eFlux / onePlusG) : 0.0;
        float d0 = (qOut0 > 0.0 && ws != 0.0) ? (ws < 0.0 ? -(qOut0 / -ws) : (qOut0 / ws)) : 0.0;
        F[FI(F_PING_A, c)] = d0;
        F[FI(F_PING_B, c)] = d0;
        return;
    }

    // ---- Pass 10: Sediment pull K=16 LDS sweep with Active-Tile Dirty-Bit Skipping ----
    if (p == 10u)
    {
        if (!enterDirtyTile(lid, myTile)) return;
        uint srcF = pc.ping == 0u ? F_PING_A : F_PING_B;
        uint dstF = pc.ping == 0u ? F_PING_B : F_PING_A;
        for (int k = lid; k < 324; k += 256)
        {
            int px = bx - 1 + (k % 18), pz = bz - 1 + (k / 18);
            float dv = 0.0;
            float zv = -BIG;
            if (px >= 0 && px < W && pz >= 0 && pz < H)
            {
                uint nc = uint(pz * W + px);
                if ((U[UI(U_FLAGS, nc)] & (FLAG_IN_BASIN | FLAG_BORDER_RING)) != 0u)
                {
                    dv = F[FI(srcF, nc)];
                    zv = F[FI(F_FILLED, nc)];
                }
            }
            s0[k] = dv;
            s1[k] = dv;
            s2[k] = zv;
        }
        barrier();
        uint kind = inB ? U[UI(U_SEDKIND, c)] : 0u;
        bool activeSed = inB && kind != 0u;
        float sedG = activeSed ? F[FI(F_SEDG, c)] : 1.0;
        float sedE = activeSed ? F[FI(F_SEDE, c)] : 0.0;
        float ws = activeSed ? F[FI(F_WSUM_SIGNED, c)] : 0.0;
        uint feed = activeSed ? channelFeedMask(gx, gz) : 0u;
        float initQin = activeSed ? F[FI(F_QSIN, c)] : 0.0;
        float initSigned = s0[my];
        float zc = s2[my];
        float qinCur = 0.0;
        for (int t = 0; t < KSWEEP; t++)
        {
            float qin = 0.0;
            if ((t & 1) == 0)
            {
                if (activeSed)
                {
                    for (int e = 0; e < 8; e++)
                    {
                        int nb = my + DZ8[e] * 18 + DX8[e];
                        float v = s0[nb];
                        if (v == 0.0) continue;
                        float drop = s2[nb] - zc;
                        if (drop <= 0.0) continue;
                        float w;
                        if (v < 0.0)
                        {
                            if ((feed & (1u << uint(e))) == 0u) continue;
                            w = 1.0;
                        }
                        else
                        {
                            float s = drop / dist8(e);
                            w = (s * sqrt(s)) * DIRF[e];
                        }
                        qin += abs(v) * w;
                    }
                }
                qinCur = qin;
                float qOut = 0.0;
                if (kind == 2u) qOut = (qin + sedE) / sedG;
                else if (kind == 1u && qin > 1e-6) qOut = qin / sedG;
                s1[my] = (qOut > 0.0 && ws != 0.0) ? (ws < 0.0 ? -(qOut / -ws) : (qOut / ws)) : 0.0;
            }
            else
            {
                if (activeSed)
                {
                    for (int e = 0; e < 8; e++)
                    {
                        int nb = my + DZ8[e] * 18 + DX8[e];
                        float v = s1[nb];
                        if (v == 0.0) continue;
                        float drop = s2[nb] - zc;
                        if (drop <= 0.0) continue;
                        float w;
                        if (v < 0.0)
                        {
                            if ((feed & (1u << uint(e))) == 0u) continue;
                            w = 1.0;
                        }
                        else
                        {
                            float s = drop / dist8(e);
                            w = (s * sqrt(s)) * DIRF[e];
                        }
                        qin += abs(v) * w;
                    }
                }
                qinCur = qin;
                float qOut = 0.0;
                if (kind == 2u) qOut = (qin + sedE) / sedG;
                else if (kind == 1u && qin > 1e-6) qOut = qin / sedG;
                s0[my] = (qOut > 0.0 && ws != 0.0) ? (ws < 0.0 ? -(qOut / -ws) : (qOut / ws)) : 0.0;
            }
            barrier();
        }
        float finSigned = s0[my];
        if (inB)
        {
            F[FI(dstF, c)] = finSigned;
            if (activeSed) F[FI(F_QSIN, c)] = qinCur;
        }
        float dq = abs(qinCur - initQin);
        bool convChg = activeSed && (dq > max(1e-7, 1e-6 * abs(qinCur)));
        bool bitDiff = activeSed && (finSigned != initSigned);
        reportDirtyAndChange(lid, myTile, bitDiff, convChg, dq);
        return;
    }

    // ---- Pass 11: Implicit setup + init BOTH F_PING_A & F_PING_B = F_ZSURF ----
    // Reads F_FILLED[c] before aliasing with F_PFILL[c].
    if (p == 11u)
    {
        initTileDirtyForSweep(lid, myTile);
        if ((TileMeta[myTile] & TILE_HAS_PF_CELL) == 0u) return;
        if (!inB) return;
        float zOld = F[FI(F_ZSURF, c)];
        F[FI(F_PING_A, c)] = zOld;
        F[FI(F_PING_B, c)] = zOld;
        uint fl = U[UI(U_FLAGS, c)];
        uint rec = U[UI(U_RECDIR, c)];
        float gate = F[FI(F_GATE, c)];
        float qsIn = F[FI(F_QSIN, c)];
        if ((fl & FLAG_IN_BASIN) == 0u || (fl & FLAG_OUTLET) != 0u || rec == 255u || (gate <= 0.0 && qsIn <= 1e-6))
        {
            U[UI(U_SEDKIND, c)] = 0u;
            return;
        }
        float zFill = F[FI(F_FILLED, c)];
        float q = F[FI(F_Q, c)];
        float effArea = q * sp.invRefRunoffScale;
        float depRefArea = max(sp.cellArea, effArea);
        float gFactor = sp.depRatioG * (sp.cellArea / depRefArea);
        float invOnePlusG = 1.0 / (1.0 + gFactor);
        float dIn = (sp.depRatioG / depRefArea) * (qsIn * invOnePlusG) * sp.dtYears;
        float h = F[FI(F_HREG, c)];
        float kr = F[FI(F_KROCK, c)];
        float recDist = F[FI(F_RECDIST, c)];
        float sqrtEffOverDist = sqrt(effArea) / recDist;
        float alpha = 0.0;
        if (gate > 0.0)
        {
            float cover = h > sp.coverCap ? 1.0 : 1.0 - exp(-(h * sp.invAlluvHStar));
            float expose = 1.0 - cover;
            float kEff = (sp.soilK * cover + kr * expose) * gate * invOnePlusG;
            alpha = (kEff * sp.dtYears) * sqrtEffOverDist;
        }
        F[FI(F_PALPHA, c)] = alpha;
        F[FI(F_PDIN, c)] = dIn;
        F[FI(F_PAROCK, c)] = kr * gate * sqrtEffOverDist;
        F[FI(F_PFILL, c)] = min(F[FI(F_ZPM, c)], max(zOld, zFill - sp.pfEps));
        U[UI(U_SEDKIND, c)] = 1u;
        return;
    }

    // ---- Pass 12: Implicit K=16 LDS sweep with Active-Tile Dirty-Bit Skipping ----
    if (p == 12u)
    {
        if (!enterDirtyTile(lid, myTile)) return;
        uint srcF = pc.ping == 0u ? F_PING_A : F_PING_B;
        uint dstF = pc.ping == 0u ? F_PING_B : F_PING_A;
        for (int k = lid; k < 324; k += 256)
        {
            int px = bx - 1 + (k % 18), pz = bz - 1 + (k / 18);
            float v = 0.0;
            if (px >= 0 && px < W && pz >= 0 && pz < H)
            {
                uint nc = uint(pz * W + px);
                if ((U[UI(U_FLAGS, nc)] & (FLAG_IN_BASIN | FLAG_BORDER_RING)) != 0u)
                    v = F[FI(srcF, nc)];
            }
            s0[k] = v;
            s1[k] = v;
        }
        barrier();
        bool act = inB && (U[UI(U_SEDKIND, c)] != 0u);
        int nb = my;
        float alpha = 0.0, dIn = 0.0, aRock = 0.0, zOld = 0.0, pH = 0.0, pBed = 0.0, pFill = 0.0;
        if (act)
        {
            uint d = U[UI(U_RECDIR, c)];
            nb = my + DZ8[d] * 18 + DX8[d];
            alpha = F[FI(F_PALPHA, c)];
            dIn = F[FI(F_PDIN, c)];
            aRock = F[FI(F_PAROCK, c)];
            zOld = F[FI(F_ZSURF, c)];
            pH = F[FI(F_HREG, c)];
            pBed = F[FI(F_ZBED, c)];
            pFill = F[FI(F_PFILL, c)];
        }
        float initZ = s0[my];
        for (int t = 0; t < KSWEEP; t++)
        {
            if ((t & 1) == 0)
            {
                float zNew = s0[my];
                if (act)
                {
                    float zRec = s0[nb];
                    float zTarget = (zOld + dIn + alpha * zRec) / (1.0 + alpha);
                    zNew = zOld;
                    if (zTarget < zOld)
                    {
                        float cut = zOld - zTarget;
                        float soilCut = min(pH, cut);
                        float h = pH - soilCut;
                        float remFrac = cut > 1e-12 ? (cut - soilCut) / cut : 0.0;
                        float bed = pBed;
                        if (remFrac > 0.0)
                        {
                            float ar = aRock * (sp.dtYears * remFrac);
                            float zbt = (bed + ar * zRec) / (1.0 + ar);
                            bed = max(sp.minBedRel, bed - max(0.0, bed - zbt));
                        }
                        zNew = bed + h;
                    }
                    else if (zTarget > zOld)
                    {
                        float zCl = min(zTarget, pFill);
                        float fill = max(0.0, zCl - zOld);
                        if (fill > 0.0) zNew = pBed + (pH + fill);
                    }
                }
                s1[my] = zNew;
            }
            else
            {
                float zNew = s1[my];
                if (act)
                {
                    float zRec = s1[nb];
                    float zTarget = (zOld + dIn + alpha * zRec) / (1.0 + alpha);
                    zNew = zOld;
                    if (zTarget < zOld)
                    {
                        float cut = zOld - zTarget;
                        float soilCut = min(pH, cut);
                        float h = pH - soilCut;
                        float remFrac = cut > 1e-12 ? (cut - soilCut) / cut : 0.0;
                        float bed = pBed;
                        if (remFrac > 0.0)
                        {
                            float ar = aRock * (sp.dtYears * remFrac);
                            float zbt = (bed + ar * zRec) / (1.0 + ar);
                            bed = max(sp.minBedRel, bed - max(0.0, bed - zbt));
                        }
                        zNew = bed + h;
                    }
                    else if (zTarget > zOld)
                    {
                        float zCl = min(zTarget, pFill);
                        float fill = max(0.0, zCl - zOld);
                        if (fill > 0.0) zNew = pBed + (pH + fill);
                    }
                }
                s0[my] = zNew;
            }
            barrier();
        }
        float finZ = s0[my];
        if (inB) F[FI(dstF, c)] = finZ;
        float dz = abs(finZ - initZ);
        bool convChg = act && (dz > 1e-6);
        bool bitDiff = act && (finZ != initZ);
        reportDirtyAndChange(lid, myTile, bitDiff, convChg, dz);
        return;
    }

    // ---- Pass 13: Implicit commit ----
    if (p == 13u)
    {
        if ((TileMeta[myTile] & TILE_HAS_INBASIN) == 0u) return;
        if (!inB || U[UI(U_SEDKIND, c)] == 0u) return;
        uint d = U[UI(U_RECDIR, c)];
        uint recC = uint((gz + DZ8[d]) * W + (gx + DX8[d]));
        float zRec = F[FI(F_PING_A, recC)];
        float zOld = F[FI(F_ZSURF, c)];
        float alpha = F[FI(F_PALPHA, c)];
        float dIn = F[FI(F_PDIN, c)];
        float zTarget = (zOld + dIn + alpha * zRec) / (1.0 + alpha);
        if (zTarget < zOld)
        {
            float pH = F[FI(F_HREG, c)];
            float pBed = F[FI(F_ZBED, c)];
            float cut = zOld - zTarget;
            float soilCut = min(pH, cut);
            float h = pH - soilCut;
            float remFrac = cut > 1e-12 ? (cut - soilCut) / cut : 0.0;
            float bed = pBed;
            if (remFrac > 0.0)
            {
                float ar = F[FI(F_PAROCK, c)] * (sp.dtYears * remFrac);
                float zbt = (bed + ar * zRec) / (1.0 + ar);
                bed = max(sp.minBedRel, bed - max(0.0, bed - zbt));
            }
            float zs = bed + h;
            F[FI(F_HREG, c)] = h;
            F[FI(F_ZBED, c)] = bed;
            F[FI(F_ZSURF, c)] = zs;
            float inc = F[FI(F_INCISE, c)] + cut;
            F[FI(F_INCISE, c)] = inc;
            if (inc > 0.0) S[4] = 1u;
        }
        else if (zTarget > zOld)
        {
            float zCl = min(zTarget, F[FI(F_PFILL, c)]);
            float fill = max(0.0, zCl - zOld);
            if (fill > 0.0)
            {
                float h = F[FI(F_HREG, c)] + fill;
                F[FI(F_HREG, c)] = h;
                F[FI(F_ZSURF, c)] = F[FI(F_ZBED, c)] + h;
            }
        }
        return;
    }

    // ---- Pass 14: Bankfull-conveyance channel inset ----
    // A channel carries its formative discharge in-bank: every cell within half a hydraulic-geometry width of a competent
    // channel axis is lowered (regolith only) to the cell-mean parabolic bankfull depth below its Stage A tread F_ZPM.
    // Idempotent: the target is referenced to the static tread, not to the evolving surface.
    if (p == 14u)
    {
        if ((TileMeta[myTile] & TILE_HAS_INBASIN) == 0u) return;
        if (!inB) return;
        uint fl = U[UI(U_FLAGS, c)];
        if ((fl & FLAG_IN_BASIN) == 0u || (fl & (FLAG_OUTLET | FLAG_POUR_THROAT)) != 0u) return;
        int R = int(sp.convRadius);
        // Bankfull stage plane of the nearest channel axis: its Stage A tread elevation. Every cell within the axis half-width
        // (+ half a cell) is inset to the cell-mean parabolic depth below that horizontal stage plane, so the cross-section
        // conveys Q in-bank even where the valley tread rises away from the axis.
        float bestR = 1.0e30;
        float zTarget = 1.0e30;
        for (int oz = -R; oz <= R; oz++)
        {
            int nz = gz + oz;
            if (nz < 0 || nz >= H) continue;
            for (int ox = -R; ox <= R; ox++)
            {
                int nx = gx + ox;
                if (nx < 0 || nx >= W) continue;
                uint nc = uint(nz * W + nx);
                float hw = F[FI(F_CHW, nc)];
                if (hw <= 0.0) continue;
                float r = sp.dx * sqrt(float(ox * ox + oz * oz));
                if (r >= hw + 0.5 * sp.dx) continue;
                float d = cellMeanBankfullDepth(r, hw, F[FI(F_CHC, nc)]);
                if (d <= 0.0) continue;
                float zt = F[FI(F_ZPM, nc)] - d;
                if (r < bestR - 1.0e-3) { bestR = r; zTarget = zt; }
                else if (r < bestR + 1.0e-3) zTarget = min(zTarget, zt);
            }
        }
        if (bestR >= 1.0e29) return;
        float zs = F[FI(F_ZSURF, c)];
        if (zs <= zTarget) return;
        float h = F[FI(F_HREG, c)];
        float cut = min(zs - zTarget, h);
        if (cut <= 0.0) return;
        F[FI(F_HREG, c)] = h - cut;
        F[FI(F_ZSURF, c)] = zs - cut;
        F[FI(F_INCISE, c)] += cut;
        S[4] = 1u;
        return;
    }
}
