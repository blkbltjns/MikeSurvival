#version 450

// Stage A supplies the surveyed surface. The historical material solve
// initializes rock and mobile stock underneath it at each owned cell.
layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

#define STAGEB_PREPARE_SHADER
// @stageb_common

layout(set = 0, binding = 0, std430) buffer FBuf { float F[]; };
layout(set = 0, binding = 1, std430) readonly buffer UBuf { uint U[]; };
layout(set = 0, binding = 2, std430) readonly buffer PrepCfgBuf { uint C[]; };
layout(set = 0, binding = 3, std430) readonly buffer SecBuf { float SG[]; };
layout(set = 0, binding = 4, std430) readonly buffer SegBuf { float SEG[]; };
layout(set = 0, binding = 5, std430) readonly buffer TileMetaBuf { uint TileMeta[]; };

// PrepCfg layout (all 4-byte scalars, std430 packed; mirrored in StageBLayout.cs)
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
#define CFG_DX                12u
#define CFG_INV_RESAMPLE      14u
#define CFG_PATCH_GI0X        15u
#define CFG_PATCH_GF0X        16u
#define CFG_PATCH_GI0Z        17u
#define CFG_PATCH_GF0Z        18u
#define CFG_REF_OFF           20u
#define CFG_REF_HI            21u
#define CFG_MIN_ELEV_REL      22u
#define CFG_INITIAL_DEPTH     23u
#define CFG_INITIAL_GRAIN     24u
#define CFG_BASE_JOINT_PHASE  25u
// Arrays:
// 64..93:   noiseBase[5 * 6] = (Lx.lo, Lx.hi, fx0, Lz.lo, Lz.hi, fz0)
// 96..111:  gradDirX[16]
// 112..127: gradDirZ[16]
// 128..133: strikeCos, strikeSin, panelU0, panelV0, panelPitch, jointRange
// 136..:    jointTransectGaps[2 * (2 * jointRange + 1)]
#define CFG_NOISE_BASE        64u
#define CFG_GDX_BASE          96u
#define CFG_GDZ_BASE          112u
#define CFG_STRIKE_COS        128u
#define CFG_STRIKE_SIN        129u
#define CFG_PANEL_U0          130u
#define CFG_PANEL_V0          131u
#define CFG_PANEL_PITCH       132u
#define CFG_JOINT_RANGE       133u
#define CFG_JOINT_TABLE_START 136u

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

// Workgroup bitsets enumerate all intersecting segments in survey order.
shared uint candidates[8];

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
    if (td < 0.25)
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
    if (td > 0.0) delta *= 1.0 - smoothstep(0.0, 0.25, td);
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

// One workgroup visits the complete segment table in 256-entry batches.
// Stable bit order makes fault overlap independent of GPU scheduling.
// Symmetrical 16-float segment layout for both ribs and faults:
//   [0..7] = ax, az, abx, abz, invAbLenSq, nx, nz, invHalfWidth
//   [8..11] = peakValue, curveAmp, curvePhase, reserved(0)
//   [12..15] = minX, maxX, minZ, maxZ
float surveyMaterial(uint offset, uint count, vec2 point, vec2 lower, vec2 upper, bool fault)
{
    uint lane = gl_LocalInvocationIndex;
    float result = 0.0;
    for (uint base = 0u; base < count; base += 256u)
    {
        if (lane < 8u) candidates[lane] = 0u;
        barrier();
        if (base + lane < count)
        {
            uint o = offset + 16u * (base + lane);
            if (upper.x >= SEG[o + 12u] && lower.x <= SEG[o + 13u] &&
                upper.y >= SEG[o + 14u] && lower.y <= SEG[o + 15u])
                atomicOr(candidates[lane >> 5u], 1u << (lane & 31u));
        }
        barrier();
        for (uint word = 0u; word < 8u; ++word)
        {
            uint pending = candidates[word];
            while (pending != 0u)
            {
                uint i = base + 32u * word + uint(findLSB(pending));
                pending &= pending - 1u;
                uint o = offset + 16u * i;
                if (point.x < SEG[o + 12u] || point.x > SEG[o + 13u] ||
                    point.y < SEG[o + 14u] || point.y > SEG[o + 15u]) continue;
                float distance = segDist(point.x, point.y, o, SEG[o + 9u], SEG[o + 10u]);
                float normalized = distance * SEG[o + 7u];
                float amount = SEG[o + 8u] * exp(-normalized * normalized);
                result = fault ? result + (1.0 - result) * amount : max(result, amount);
            }
        }
        barrier();
    }
    return result;
}

void main()
{
    uint tile = gl_WorkGroupID.y * CU(CFG_TILES_X) + gl_WorkGroupID.x;
    if ((TileMeta[tile] & TILE_HAS_HALO) == 0u) return;
    float dx = CF(CFG_DX);
    vec2 point = vec2(gl_GlobalInvocationID.xy) * dx;
    vec2 lower = vec2(gl_WorkGroupID.xy) * (16.0 * dx);
    vec2 upper = lower + vec2(15.0 * dx);
    float strengthening = surveyMaterial(CU(CFG_RIB_OFF), CU(CFG_RIB_CNT), point, lower, upper, false);
    float faultWeakness = surveyMaterial(CU(CFG_FLT_OFF), CU(CFG_FLT_CNT), point, lower, upper, true);

    uvec2 cell = gl_GlobalInvocationID.xy;
    if (cell.x >= CU(CFG_W) || cell.y >= CU(CFG_H)) return;
    uint t = CU(CFG_TOTAL);
    uint c = tileBase(TileMeta[tile]) + gl_LocalInvocationIndex;
    if ((U[U_FLAGS * t + c] & FLAG_ACTIVE_HALO) == 0u) return;

    int pw = CI(CFG_PATCH_W), ph = CI(CFG_PATCH_H);
    float survey = postMacroRel(point.x + dx, point.y + dx, CF(CFG_REF_HI), CF(CFG_REF_OFF),
                                CF(CFG_MIN_ELEV_REL), pw, ph, uint(pw * ph));
    float h = CF(CFG_INITIAL_DEPTH);
    // Preserve the FP32 elevation represented by these two stores even
    // when a compiler can algebraically cancel subtraction and addition.
    precise float bed = survey - h;
    precise float ground = bed + h;
    // Structural survey parameters in MPa. Fault damage alone lowers intact tensile strength;
    // world-coordinate background jointing combines with fault damage for joint spacing and F_ROCK_WEAKNESS.
    float host = 9.1;
    float strength = (host + strengthening) * (1.0 - 0.78 * faultWeakness);
    float resistanceRatio = host / strength;
    float wear = resistanceRatio * resistanceRatio;

    float baseJointing = 0.04 + 0.05 * (0.5 + 0.5 * sin(CF(CFG_BASE_JOINT_PHASE) + 0.025 * point.x + 0.021 * point.y));
    float rockWeakness = clamp(baseJointing + faultWeakness * (1.0 - baseJointing), 0.0, 1.0);

    mat2 axes = mat2(CF(CFG_STRIKE_COS), -CF(CFG_STRIKE_SIN), CF(CFG_STRIKE_SIN), CF(CFG_STRIKE_COS));
    vec2 uv = vec2(CF(CFG_PANEL_U0), CF(CFG_PANEL_V0)) + axes * point / CF(CFG_PANEL_PITCH);
    uvec2 panel = uvec2(ivec2(floor(uv)) + ivec2(CI(CFG_JOINT_RANGE)));
    vec2 gaps = vec2(CF(CFG_JOINT_TABLE_START + panel.x * 2u), CF(CFG_JOINT_TABLE_START + 1u + panel.y * 2u))
              / (1.0 + 4.0 * rockWeakness);

    F[F_ZBED * t + c] = bed;
    F[F_HREG * t + c] = h;
    F[F_ZSURF * t + c] = ground;
    // Log spacing keeps arbitrarily narrow sampled joints positive in half precision.
    F[F_JOINTS * t + c] = uintBitsToFloat(packHalf2x16(log2(gaps)));
    F[F_RETREAT_PROGRESS * t + c] = 0.0;
    F[F_D50 * t + c] = CF(CFG_INITIAL_GRAIN);
    F[F_ERODF * t + c] = wear;
    F[F_ROCK_WEAKNESS * t + c] = rockWeakness;
}
