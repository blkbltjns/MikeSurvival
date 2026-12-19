// A single sparse stream for the physical watershed. Shader invocations may
// append in any order. The host sorts source indices before instantiating rock.
layout(set = 0, binding = 8, std430) buffer ClastJournal { uint clasts[]; };

#define CLAST_COUNT             0u
#define CLAST_CAPACITY          1u
#define CLAST_RANGE_START       2u
#define CLAST_RANGE_END         3u
#define CLAST_RECORD_PRODUCTION 4u
#define CLAST_MIN_SHEAR_HEAD    5u
#define CLAST_HEADER_WORDS      6u
#define CLAST_RECORD_WORDS      5u

void recordProduction(uint c, float converted, float broken)
{
    // The next sediment solve overwrites this temporary after capture.
    // Chemical production is already in the mantle; it supplies no joint blocks.
    X[XI(F_SEDE, c)] = broken;
}

void clastPass(uint c)
{
    uint packedCell = Pack(c);
    if (packedCell < clasts[CLAST_RANGE_START] || packedCell >= clasts[CLAST_RANGE_END]) return;
    uint mode = clasts[CLAST_RECORD_PRODUCTION];
    if (mode == 2u)
    {
        // Pass B: joint-controlled fluvial bedrock plucking (Whipple et al. 2000).
        // Reads F_LOSS_ROCK (preserved across CommitIncision) and persistent F_ROCK_WEAKNESS.
        // Millimeter abrasive wear (< 0.04 m) stays in continuum sediment.
        float loss = X[XI(F_LOSS_ROCK, c)];
        if (loss < 0.04) return;
        float weakness = F[FI(F_ROCK_WEAKNESS, c)];
        float plucked = loss * smoothstep(0.04, 0.32, weakness) * 0.65;
        if (plucked <= 0.0) return;
        uint index = atomicAdd(clasts[CLAST_COUNT], 1u);
        if (index >= clasts[CLAST_CAPACITY]) return; // exact replay on smaller ranges by the host
        uint i = CLAST_HEADER_WORDS + CLAST_RECORD_WORDS * index;
        clasts[i] = c;
        clasts[i + 1u] = floatBitsToUint(plucked);
        clasts[i + 2u] = floatBitsToUint(weakness);
        clasts[i + 3u] = 0u;
        clasts[i + 4u] = 0xffffffffu;
        return;
    }
    float broken = mode != 0u ? X[XI(F_SEDE, c)] : 0.0;
    float hs = X[XI(F_STAGE, c)] * X[XI(F_GRADE, c)];
    if (hs < uintBitsToFloat(clasts[CLAST_MIN_SHEAR_HEAD]) || F[FI(F_Q, c)] <= 0.0) hs = 0.0;
    if (broken <= 0.0 && hs <= 0.0) return;
    uint index = atomicAdd(clasts[CLAST_COUNT], 1u);
    if (index >= clasts[CLAST_CAPACITY]) return; // exact replay on smaller ranges by the host
    uint i = CLAST_HEADER_WORDS + CLAST_RECORD_WORDS * index;
    int d = steepest(c);
    clasts[i] = c;
    clasts[i + 1u] = floatBitsToUint(broken);
    clasts[i + 2u] = floatBitsToUint(F[FI(F_ROCK_WEAKNESS, c)]);
    clasts[i + 3u] = floatBitsToUint(hs);
    // Only the selected exterior edge exports a competent block.
    bool leaves = (U[packedCell] & FLAG_OUTLET_CELL) != 0u && d == controlAxis(controlFor(c));
    clasts[i + 4u] = d < 8 && !leaves ? adjacent(c, d) : 0xffffffffu;
}
