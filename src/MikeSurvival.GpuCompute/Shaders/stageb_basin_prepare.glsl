#version 450

// Production Vulkan GPU Stage B 2 m sub-basin prepare kernel.
// Computes exact Stage A bicubic Catmull-Rom sampling from ONE contiguous L2 (18 m) frozen patch
// (zero fixed world sectors, zero seam blending) + VoronoiRockiesTerrain.ApplyMicroFacetsFast +
// RockiesGeologyField per-cell lithology (workgroup-culled ribs & faults) + initial Heimsath/Roering/SPACE fields.
// 16x16 workgroups with 18x18 shared tile for post-macro ground and early exit on empty bbox-corner tiles.

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) buffer FBuf { float F[]; };
layout(set = 0, binding = 1, std430) readonly buffer UBuf { uint U[]; };
layout(set = 0, binding = 2, std430) readonly buffer PrepCfgBuf { uint C[]; };
layout(set = 0, binding = 3, std430) readonly buffer SecBuf { float SG[]; };
layout(set = 0, binding = 4, std430) readonly buffer SegBuf { float SEG[]; };
layout(set = 0, binding = 5, std430) readonly buffer TileMetaBuf { uint TileMeta[]; };

// Float field indices (must match stageb_basin_step.glsl and GpuStageBCompute.cs)
#define F_ZBED     0u
#define F_HREG     1u
#define F_ZSURF    2u
#define F_INCISE   3u
#define F_GATE     4u
#define F_WEATH    5u
#define F_BULK     6u
#define F_HILLDIFF 7u
#define F_ZPM      8u
#define F_OUTFLOOR 9u
#define F_BASEQ    10u
#define F_KROCK    11u
#define F_D50      12u
#define F_ERODF    13u
#define F_FRACW    14u

// Uint field indices & flags
#define U_FLAGS 0u
#define FLAG_IN_BASIN    1u
#define FLAG_ACTIVE_HALO 2u

// PrepCfg layout (all 4-byte scalars, std430 packed)
#define CFG_W                 0u
#define CFG_H                 1u
#define CFG_TOTAL             2u
#define CFG_TILES_X           3u
#define CFG_PATCH_W           4u
#define CFG_PATCH_H           5u
#define CFG_RIB_OFF           6u
#define CFG_RIB_CNT           7u
#define CFG_FLT_OFF           8u
#define CFG_FLT_CNT           9u
#define CFG_VORONOI_SEED      10u
#define CFG_HAS_GEO_DATUM     11u
#define CFG_DX                12u
#define CFG_CELL_AREA         13u
#define CFG_INV_RESAMPLE      14u
#define CFG_PATCH_GI0X        15u
#define CFG_PATCH_GF0X        16u
#define CFG_PATCH_GI0Z        17u
#define CFG_PATCH_GF0Z        18u
#define CFG_BASE_M            19u
#define CFG_REF_OFF           20u
#define CFG_REF_HI            21u
#define CFG_MIN_ELEV_REL      22u
#define CFG_MIN_BED_REL       23u
#define CFG_GEO_DATUM         24u
#define CFG_PA1               25u
#define CFG_PB1               26u
#define CFG_PC1               27u
#define CFG_PH1               28u
#define CFG_PH2               29u
// Physics constants from StageBPhysicsConstants (indices 30..60)
#define CFG_RIB_BED_LIFT      30u
#define CFG_RIB_SOIL_DISPLACE 31u
#define CFG_MIN_RIB_REG       32u
#define CFG_FAULT_BED_DIP     33u
#define CFG_LITH_SLOPE_LOW    34u
#define CFG_LITH_SLOPE_HIGH   35u
#define CFG_BASE_WEATH_STEP   36u
#define CFG_MIN_LITH_WEATH    37u
#define CFG_MAX_LITH_WEATH    38u
#define CFG_FRAC_WEATH_BOOST  39u
#define CFG_FROST_LOW_ASL     40u
#define CFG_FROST_PEAK_ASL    41u
#define CFG_FROST_HIGH_ASL    42u
#define CFG_FROST_PEAK_BOOST  43u
#define CFG_FROST_NORTH_BIAS  44u
#define CFG_FROST_HIGH_TAPER  45u
#define CFG_ROCK_SOIL_DENS    46u
#define CFG_GRAN_BASE_CDF     47u
#define CFG_GRAN_FRAC_CDF     48u
#define CFG_BASE_HILL_DIFF    49u
#define CFG_NORTH_DIFF_GAIN   50u
#define CFG_SOLIF_DIFF_GAIN   51u
#define CFG_SOLIF_LOW_ASL     52u
#define CFG_SOLIF_HIGH_ASL    53u
#define CFG_HILL_DT_OVER_AREA 54u
#define CFG_ALPINE_LOW_ASL    55u
#define CFG_ALPINE_HIGH_ASL   56u
#define CFG_BASE_RUNOFF_MPS   57u
#define CFG_ALPINE_RUNOFF_MPS 58u
#define CFG_BANKFULL_SCALE    59u
#define CFG_BEDROCK_EROD_K    60u
// Arrays:
// 64..93:   noiseBase[5 * 6] = (Lx.lo, Lx.hi, fx0, Lz.lo, Lz.hi, fz0)
// 96..111:  gradDirX[16]
// 112..127: gradDirZ[16]
#define CFG_NOISE_BASE        64u
#define CFG_GDX_BASE          96u
#define CFG_GDZ_BASE          112u

const float PI = 3.141592653589793;
const float SQRT2 = 1.4142135623730951;
const float NF0 = 0.0045;
const float NF1 = 0.022;
const float NF2 = 0.0005;
const float NF4 = 0.0055;
const float NR_XX = 0.8 * 0.0005 * 2.05;
const float NR_XZ = -0.6 * 0.0005 * 2.05;
const float NR_ZX = 0.6 * 0.0005 * 2.05;
const float NR_ZZ = 0.8 * 0.0005 * 2.05;
const float MONTANE_SPUR_AMP = 3.4;
const float MONTANE_KNOLL_AMP = 0.35;
const float ALPINE_ARETE_AMP = 10.0;
const float FINE_CRAG_AMP = 2.4;

shared float shPm[18 * 18];
shared uint shRibIdx[128];
shared uint shFltIdx[128];
shared uint shRibCount;
shared uint shFltCount;

uint CU(uint k) { return C[k]; }
float CF(uint k) { return uintBitsToFloat(C[k]); }
int CI(uint k) { return int(C[k]); }

// 64-bit hash emulation matching VoronoiRockiesTerrain.Hash2D
uvec2 mul64(uvec2 a, uvec2 b)
{
    uint hi, lo;
    umulExtended(a.x, b.x, hi, lo);
    hi += a.x * b.y + a.y * b.x;
    return uvec2(lo, hi);
}

uvec2 shr64(uvec2 a, int s)
{
    return uvec2((a.x >> uint(s)) | (a.y << uint(32 - s)), a.y >> uint(s));
}

uvec2 add64i(uvec2 a, int b)
{
    uint bl = uint(b);
    uint bh = b < 0 ? 0xFFFFFFFFu : 0u;
    uint lo = a.x + bl;
    uint c = lo < a.x ? 1u : 0u;
    return uvec2(lo, a.y + bh + c);
}

const uvec2 HC1 = uvec2(0x7F4A7C15u, 0x9E3779B9u);
const uvec2 HC2 = uvec2(0x1CE4E5B9u, 0xBF58476Du);
const uvec2 HC3 = uvec2(0x133111EBu, 0x94D049BBu);

uint hash2d(uvec2 ix, uvec2 iz, int seed)
{
    uvec2 h = mul64(ix, HC1) ^ mul64(iz, HC2) ^ mul64(uvec2(uint(seed), 0u), HC3);
    h ^= shr64(h, 30); h = mul64(h, HC2);
    h ^= shr64(h, 27); h = mul64(h, HC3);
    h ^= shr64(h, 31);
    return h.x & 15u;
}

float gradNoise(uint k, float ox, float oz, float axx, float axz, float azx, float azz, int seed)
{
    uint b = CFG_NOISE_BASE + k * 6u;
    uvec2 Lx = uvec2(CU(b), CU(b + 1u));
    float fx0 = CF(b + 2u);
    uvec2 Lz = uvec2(CU(b + 3u), CU(b + 4u));
    float fz0 = CF(b + 5u);
    float x = fx0 + axx * ox + axz * oz;
    float z = fz0 + azx * ox + azz * oz;
    float flx = floor(x), flz = floor(z);
    uvec2 ix = add64i(Lx, int(flx));
    uvec2 iz = add64i(Lz, int(flz));
    float fx = x - flx, fz = z - flz;
    float ux = fx * fx * fx * (fx * (fx * 6.0 - 15.0) + 10.0);
    float uz = fz * fz * fz * (fz * (fz * 6.0 - 15.0) + 10.0);
    uint h00 = hash2d(ix, iz, seed);
    uint h10 = hash2d(add64i(ix, 1), iz, seed);
    uint h01 = hash2d(ix, add64i(iz, 1), seed);
    uint h11 = hash2d(add64i(ix, 1), add64i(iz, 1), seed);
    float n00 = CF(CFG_GDX_BASE + h00) * fx + CF(CFG_GDZ_BASE + h00) * fz;
    float n10 = CF(CFG_GDX_BASE + h10) * (fx - 1.0) + CF(CFG_GDZ_BASE + h10) * fz;
    float n01 = CF(CFG_GDX_BASE + h01) * fx + CF(CFG_GDZ_BASE + h01) * (fz - 1.0);
    float n11 = CF(CFG_GDX_BASE + h11) * (fx - 1.0) + CF(CFG_GDZ_BASE + h11) * (fz - 1.0);
    float k0 = n00, k1 = n10 - n00, k2 = n01 - n00, k3 = n00 - n10 - n01 + n11;
    float val = k0 + k1 * ux + k2 * uz + k3 * ux * uz;
    return val * SQRT2;
}

float catmull(float p0, float p1, float p2, float p3, float t, float t2, float t3)
{
    return 0.5 * (2.0 * p1 + (-p0 + p2) * t + (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * t2 + (-p0 + 3.0 * p1 - 3.0 * p2 + p3) * t3);
}

float tapRel(uint patchN, int idx, float refHi)
{
    return (SG[uint(idx)] - refHi) + SG[patchN + uint(idx)];
}

void samplePatch(float ox, float oz, float refHi, int pw, int ph, uint patchN, float invResample, out float elevRel, out float q, out float td)
{
    int gi0x = CI(CFG_PATCH_GI0X);
    int gi0z = CI(CFG_PATCH_GI0Z);
    float gfx = CF(CFG_PATCH_GF0X) + ox * invResample;
    float gfz = CF(CFG_PATCH_GF0Z) + oz * invResample;
    int ix = clamp(gi0x + int(floor(gfx)), 1, pw - 3);
    int iz = clamp(gi0z + int(floor(gfz)), 1, ph - 3);
    float tx = clamp(float(gi0x - ix) + gfx, 0.0, 1.0);
    float tz = clamp(float(gi0z - iz) + gfz, 0.0, 1.0);
    float tx2 = tx * tx, tx3 = tx2 * tx, tz2 = tz * tz, tz3 = tz2 * tz;
    float c[4];
    for (int r = 0; r < 4; r++)
    {
        int row = (iz - 1 + r) * pw + (ix - 1);
        c[r] = catmull(
            tapRel(patchN, row, refHi),
            tapRel(patchN, row + 1, refHi),
            tapRel(patchN, row + 2, refHi),
            tapRel(patchN, row + 3, refHi),
            tx, tx2, tx3);
    }
    elevRel = catmull(c[0], c[1], c[2], c[3], tz, tz2, tz3);
    uint qb = 2u * patchN;
    uint tb = 3u * patchN;
    int r0 = iz * pw + ix, r1 = r0 + pw;
    float sx = tx * tx * (3.0 - 2.0 * tx);
    float sz = tz * tz * (3.0 - 2.0 * tz);
    float q0 = mix(SG[qb + uint(r0)], SG[qb + uint(r0 + 1)], sx);
    float q1 = mix(SG[qb + uint(r1)], SG[qb + uint(r1 + 1)], sx);
    q = q0 + (q1 - q0) * sz;
    float t0 = SG[tb + uint(r0)] + (SG[tb + uint(r0 + 1)] - SG[tb + uint(r0)]) * sx;
    float t1 = SG[tb + uint(r1)] + (SG[tb + uint(r1 + 1)] - SG[tb + uint(r1)]) * sx;
    td = t0 + (t1 - t0) * sz;
}

float postMacroRel(float ox, float oz, float refHi, float refOff, float minElevRel, int pw, int ph, uint patchN)
{
    float invRes = CF(CFG_INV_RESAMPLE);
    int vSeed = CI(CFG_VORONOI_SEED);
    float rel, q, td;
    samplePatch(ox, oz, refHi, pw, ph, patchN, invRes, rel, q, td);

    float elevAbs = refHi + rel;
    float delta = 0.0;
    if (td <= 0.10)
    {
        float streamDamp = 1.0 - smoothstep(0.04, 0.20, q);
        if (streamDamp > 1e-3)
        {
            float montaneRamp = 0.45 + 0.55 * smoothstep(2520.0, 2980.0, elevAbs);
            float ns = gradNoise(0u, ox, oz, NF0, 0.0, 0.0, NF0, vSeed + 1117);
            float rsN = max(0.0, 1.0 - sqrt(ns * ns + 0.012));
            float spurVal = rsN * sqrt(rsN) - 0.38;
            float knollVal = gradNoise(1u, ox, oz, NF1, 0.0, 0.0, NF1, vSeed + 1151);
            delta = (MONTANE_SPUR_AMP * (spurVal * montaneRamp) + MONTANE_KNOLL_AMP * (knollVal * montaneRamp)) * streamDamp;
            if (elevAbs > 2920.0)
            {
                float macroGate = 0.28 * smoothstep(2920.0, 3260.0, elevAbs) + 0.72 * smoothstep(3380.0, 3920.0, elevAbs);
                float n0 = gradNoise(2u, ox, oz, NF2, 0.0, 0.0, NF2, vSeed + 929);
                float r0 = max(0.0, 1.0 - sqrt(n0 * n0 + 0.012));
                float n1 = gradNoise(3u, ox, oz, NR_XX, NR_XZ, NR_ZX, NR_ZZ, vSeed + 1060);
                float r1 = max(0.0, 1.0 - sqrt(n1 * n1 + 0.012));
                float macroCrag = (r0 * sqrt(r0) + 0.45 * r1 * sqrt(r1)) * (1.0 / 1.45);
                float fineGate = smoothstep(3060.0, 3520.0, elevAbs);
                float nf = gradNoise(4u, ox, oz, NF4, 0.0, 0.0, NF4, vSeed + 977);
                float rf = max(0.0, 1.0 - sqrt(nf * nf + 0.012));
                float fineCrag = rf * sqrt(rf);
                delta += ALPINE_ARETE_AMP * (macroGate * (macroCrag - 0.38) * streamDamp)
                       + FINE_CRAG_AMP * (fineGate * (fineCrag - 0.38) * streamDamp);
            }
        }
    }
    float pmRel = rel + delta + refOff;
    return max(pmRel, minElevRel);
}

float segDist(float px, float pz, uint o, float curveAmp, float curvePhase)
{
    float ax = SEG[o], az = SEG[o + 1u], abx = SEG[o + 2u], abz = SEG[o + 3u], inv = SEG[o + 4u], nx = SEG[o + 5u], nz = SEG[o + 6u];
    if (inv <= 0.0) { float dx0 = px - ax, dz0 = pz - az; return sqrt(dx0 * dx0 + dz0 * dz0); }
    float apx = px - ax, apz = pz - az;
    float t = clamp((apx * abx + apz * abz) * inv, 0.0, 1.0);
    float piT = PI * t;
    float off = curveAmp * sin(piT + curvePhase) * sin(piT);
    float cx = ax + t * abx + off * nx, cz = az + t * abz + off * nz;
    float dx = px - cx, dz = pz - cz;
    return sqrt(dx * dx + dz * dz);
}

void main()
{
    uint tilesX = CU(CFG_TILES_X);
    uint myTile = gl_WorkGroupID.y * tilesX + gl_WorkGroupID.x;
    // Skip completely empty bounding-box corner tiles (zero active-halo cells) on instruction 1
    if ((TileMeta[myTile] & 1u) == 0u) return;

    int W = int(CU(CFG_W));
    int H = int(CU(CFG_H));
    uint T = CU(CFG_TOTAL);
    int pw = int(CU(CFG_PATCH_W));
    int ph = int(CU(CFG_PATCH_H));
    uint patchN = uint(pw) * uint(ph);
    float DX = CF(CFG_DX);
    float CELL_AREA = CF(CFG_CELL_AREA);

    int bx = int(gl_WorkGroupID.x) * 16;
    int bz = int(gl_WorkGroupID.y) * 16;
    int lx = int(gl_LocalInvocationID.x);
    int lz = int(gl_LocalInvocationID.y);
    int lid = lz * 16 + lx;

    float baseM = CF(CFG_BASE_M);
    float refOff = CF(CFG_REF_OFF);
    float refHi = CF(CFG_REF_HI);
    float minElevRel = CF(CFG_MIN_ELEV_REL);
    float minBedRel = CF(CFG_MIN_BED_REL);

    // 1. Cooperatively fill 18x18 padded post-macro ground tile.
    // Pad index (px, pz) maps to cell (bx - 1 + px, bz - 1 + pz); ox = float(gx + 1) * DX relative to pad origin (cell0 - DX).
    for (int k = lid; k < 324; k += 256)
    {
        int px = k % 18, pz = k / 18;
        int gx = bx - 1 + px, gz = bz - 1 + pz;
        shPm[k] = postMacroRel(float(gx + 1) * DX, float(gz + 1) * DX, refHi, refOff, minElevRel, pw, ph, patchN);
    }

    // 2. Workgroup-level AABB culling of geology ribs and faults against this 32m x 32m tile.
    if (lid == 0) { shRibCount = 0u; shFltCount = 0u; }
    barrier();

    float tMinX = float(bx) * DX, tMaxX = float(bx + 15) * DX;
    float tMinZ = float(bz) * DX, tMaxZ = float(bz + 15) * DX;
    uint ribOff = CU(CFG_RIB_OFF), ribCnt = CU(CFG_RIB_CNT);
    uint fltOff = CU(CFG_FLT_OFF), fltCnt = CU(CFG_FLT_CNT);

    for (uint i = uint(lid); i < ribCnt; i += 256u)
    {
        uint o = ribOff + i * 16u;
        if (tMaxX >= SEG[o + 12u] && tMinX <= SEG[o + 13u] && tMaxZ >= SEG[o + 14u] && tMinZ <= SEG[o + 15u])
        {
            uint slot = atomicAdd(shRibCount, 1u);
            if (slot < 128u) shRibIdx[slot] = o;
        }
    }
    for (uint i = uint(lid); i < fltCnt; i += 256u)
    {
        uint o = fltOff + i * 16u;
        if (tMaxX >= SEG[o + 12u] && tMinX <= SEG[o + 13u] && tMaxZ >= SEG[o + 14u] && tMinZ <= SEG[o + 15u])
        {
            uint slot = atomicAdd(shFltCount, 1u);
            if (slot < 128u) shFltIdx[slot] = o;
        }
    }
    barrier();

    // Sort workgroup-culled rib/fault offsets into canonical ascending order so floating-point
    // accumulation of totalBench / combinedFracture is bit-for-bit deterministic across GPU warp schedules.
    if (lid == 0)
    {
        uint nr = min(shRibCount, 128u);
        for (uint i = 1u; i < nr; i++)
        {
            uint key = shRibIdx[i];
            int j = int(i) - 1;
            while (j >= 0 && shRibIdx[j] > key)
            {
                shRibIdx[j + 1] = shRibIdx[j];
                j--;
            }
            shRibIdx[j + 1] = key;
        }
    }
    else if (lid == 1)
    {
        uint nf = min(shFltCount, 128u);
        for (uint i = 1u; i < nf; i++)
        {
            uint key = shFltIdx[i];
            int j = int(i) - 1;
            while (j >= 0 && shFltIdx[j] > key)
            {
                shFltIdx[j + 1] = shFltIdx[j];
                j--;
            }
            shFltIdx[j + 1] = key;
        }
    }
    barrier();

    int gx = bx + lx, gz = bz + lz;
    if (gx >= W || gz >= H) return;
    uint c = uint(gz * W + gx);
    if ((U[U_FLAGS * T + c] & FLAG_ACTIVE_HALO) == 0u) return;

    int pIdx = (lz + 1) * 18 + (lx + 1);
    float pm = shPm[pIdx];
    float eXm = shPm[pIdx - 1], eXp = shPm[pIdx + 1], eZm = shPm[pIdx - 18], eZp = shPm[pIdx + 18];
    float ddx = (eXp - eXm) / (2.0 * DX);
    float ddz = (eZp - eZm) / (2.0 * DX);
    float slopeMagSq = ddx * ddx + ddz * ddz;
    float slopeMag = sqrt(slopeMagSq);
    float laplacian = ((eXp + eXm - pm * 2.0) + (eZp + eZm - pm * 2.0)) / (DX * DX);
    float northness = ddz / sqrt(slopeMagSq + 0.04);
    float x = float(gx) * DX, z = float(gz) * DX;

    uint nRib = min(shRibCount, 128u), nFlt = min(shFltCount, 128u);
    float maxRibMask = 0.0, peakRibBoost = 0.0, totalBench = 0.0;
    for (uint i = 0u; i < nRib; i++)
    {
        uint o = shRibIdx[i];
        if (x < SEG[o + 12u] || x > SEG[o + 13u] || z < SEG[o + 14u] || z > SEG[o + 15u]) continue;
        float dist = segDist(x, z, o, SEG[o + 10u], SEG[o + 11u]);
        float ratio = dist * SEG[o + 7u];
        float mask = exp(-(ratio * ratio));
        if (mask > maxRibMask) { maxRibMask = mask; peakRibBoost = SEG[o + 8u] * mask; }
        totalBench = totalBench + SEG[o + 9u] * mask;
    }

    float maxFracture = 0.0, combinedFracture = 0.0;
    for (uint i = 0u; i < nFlt; i++)
    {
        uint o = shFltIdx[i];
        if (x < SEG[o + 12u] || x > SEG[o + 13u] || z < SEG[o + 14u] || z > SEG[o + 15u]) continue;
        float dist = segDist(x, z, o, SEG[o + 9u], SEG[o + 10u]);
        float ratio = dist * SEG[o + 7u];
        float intensity = SEG[o + 8u] * exp(-(ratio * ratio));
        if (intensity > maxFracture) maxFracture = intensity;
        combinedFracture = combinedFracture + intensity * (1.0 - combinedFracture);
    }

    float pA1 = CF(CFG_PA1), pB1 = CF(CFG_PB1), pC1 = CF(CFG_PC1), pH1 = CF(CFG_PH1), pH2 = CF(CFG_PH2);
    float fractureIntensity = clamp(max(maxFracture, combinedFracture), 0.0, 1.0);
    float ribBench = totalBench * (1.0 - 0.55 * maxFracture);
    float bedrockDip = 0.24 * fractureIntensity;
    float hostStrength = 9.1 + 0.55 * sin(0.018 * x + pA1) * cos(0.016 * z + pB1);
    float intact = hostStrength + peakRibBoost;
    float tensile = clamp(intact * (1.0 - 0.78 * fractureIntensity), 1.5, 15.0);
    float baseJointing = 0.04 + 0.05 * (0.5 + 0.5 * sin(0.025 * x + 0.021 * z + pC1));
    float fracW = clamp(baseJointing + fractureIntensity * (1.0 - baseJointing), 0.0, 1.0);
    float erodRatio = 7.0 / max(0.5, tensile);
    float erodF = erodRatio * erodRatio * (1.0 + 3.5 * fracW);

    float localElev = pm + baseM;
    bool hasGeoDatum = CU(CFG_HAS_GEO_DATUM) != 0u;
    float effAsl;
    if (hasGeoDatum)
    {
        effAsl = localElev + CF(CFG_GEO_DATUM);
    }
    else
    {
        effAsl = localElev >= 1500.0
            ? localElev
            : 2820.0 + 1000.0 * clamp((localElev - 3.0) / 277.0, 0.0, 1.4);
    }

    float slopeRetention = 1.0 / (1.0 + 0.55 * slopeMag);
    float curvatureAdj = -0.18 * clamp(-laplacian * 2.5, -0.45, 1.0);
    float alpineMask = hasGeoDatum
        ? smoothstep(3250.0, 3650.0, effAsl)
        : smoothstep(110.0, 210.0, localElev);
    float regolith = clamp((0.66 + 0.34 * northness) * slopeRetention + curvatureAdj + (-0.22 * alpineMask) + 0.22 * fracW, 0.18, 1.25);
    float valleyFloorW = 1.0 - (hasGeoDatum
        ? smoothstep(2780.0, 3140.0, effAsl)
        : smoothstep(8.0, 42.0, localElev));
    float sr = slopeMag / 0.28;
    float tillW = valleyFloorW * exp(-(sr * sr));
    float tillHummock = 1.0 + 0.12 * sin(0.09 * x + pH1) * cos(0.11 * z + pH2);
    float soil0 = clamp(regolith + 1.72 * tillW * tillHummock, 0.18, 2.80);

    float alluvialMask = 1.0 - (hasGeoDatum
        ? smoothstep(2780.0, 3060.0, effAsl)
        : smoothstep(8.0, 32.0, localElev));
    float sr2 = slopeMag / 0.22;
    float alluvialFloorW = alluvialMask * exp(-(sr2 * sr2));
    float rockySlopeW = clamp(slopeMag * 1.15 + clamp(peakRibBoost / 5.0, 0.0, 1.0) * 0.45, 0.0, 1.0);
    float coarseMix = clamp(0.55 * rockySlopeW + 0.35 * (1.0 - alluvialFloorW) + 0.20 * tillW * (1.0 - alluvialFloorW), 0.0, 1.0);
    float d50 = 0.005 + 0.019 * coarseMix;

    float nonTill = clamp(1.0 - tillW, 0.0, 1.0);
    float hillsideMask = nonTill * smoothstep(CF(CFG_LITH_SLOPE_LOW), CF(CFG_LITH_SLOPE_HIGH), slopeMag);
    float lithLift = ribBench * CF(CFG_RIB_BED_LIFT) * hillsideMask;
    float faultDip = bedrockDip * CF(CFG_FAULT_BED_DIP) * hillsideMask;
    float ribSoilThin = lithLift * CF(CFG_RIB_SOIL_DISPLACE);
    float minRibReg = CF(CFG_MIN_RIB_REG);
    float hReg = soil0 > minRibReg ? max(minRibReg, soil0 - ribSoilThin) : soil0;
    float zBed = max(minBedRel, pm - soil0 + lithLift - faultDip);
    float zSurf = zBed + hReg;

    float lithFactor = clamp(erodF * (1.0 + CF(CFG_FRAC_WEATH_BOOST) * fracW), CF(CFG_MIN_LITH_WEATH), CF(CFG_MAX_LITH_WEATH));
    float frostRise = smoothstep(CF(CFG_FROST_LOW_ASL), CF(CFG_FROST_PEAK_ASL), effAsl);
    float frostTaper = 1.0 - CF(CFG_FROST_HIGH_TAPER) * smoothstep(CF(CFG_FROST_PEAK_ASL), CF(CFG_FROST_HIGH_ASL), effAsl);
    float northPos = max(0.0, northness);
    float frostFactor = 1.0 + CF(CFG_FROST_PEAK_BOOST) * frostRise * frostTaper * (1.0 + CF(CFG_FROST_NORTH_BIAS) * northPos);
    float weath = CF(CFG_BASE_WEATH_STEP) * lithFactor * frostFactor * hillsideMask;
    float bulk = CF(CFG_ROCK_SOIL_DENS) * (1.0 - (CF(CFG_GRAN_BASE_CDF) + CF(CFG_GRAN_FRAC_CDF) * fracW));

    float northT = (northness + 1.0) * 0.5;
    float solifT = smoothstep(CF(CFG_SOLIF_LOW_ASL), CF(CFG_SOLIF_HIGH_ASL), effAsl);
    float diff = CF(CFG_BASE_HILL_DIFF)
        + CF(CFG_NORTH_DIFF_GAIN) * northT
        + CF(CFG_SOLIF_DIFF_GAIN) * solifT * (0.65 + 0.35 * northT);
    float hillDiff = diff * CF(CFG_HILL_DT_OVER_AREA);

    float alpineT = smoothstep(CF(CFG_ALPINE_LOW_ASL), CF(CFG_ALPINE_HIGH_ASL), effAsl);
    float baseRunoff = CF(CFG_BASE_RUNOFF_MPS);
    float rRate = baseRunoff + (CF(CFG_ALPINE_RUNOFF_MPS) - baseRunoff) * alpineT;
    float localQ = rRate * CELL_AREA * CF(CFG_BANKFULL_SCALE);
    float kRock = CF(CFG_BEDROCK_EROD_K) * erodF * (1.0 + fracW * 0.5);

    F[F_ZBED * T + c] = zBed;
    F[F_HREG * T + c] = hReg;
    F[F_ZSURF * T + c] = zSurf;
    F[F_INCISE * T + c] = 0.0;
    F[F_GATE * T + c] = 0.0;
    F[F_WEATH * T + c] = weath;
    F[F_BULK * T + c] = bulk;
    F[F_HILLDIFF * T + c] = hillDiff;
    F[F_ZPM * T + c] = pm;
    F[F_OUTFLOOR * T + c] = zSurf; // pre-initialized for exterior/pour-throat outlets
    F[F_BASEQ * T + c] = localQ;
    F[F_KROCK * T + c] = kRock;
    F[F_D50 * T + c] = d50;
    F[F_ERODF * T + c] = erodF;
    F[F_FRACW * T + c] = fracW;
}
