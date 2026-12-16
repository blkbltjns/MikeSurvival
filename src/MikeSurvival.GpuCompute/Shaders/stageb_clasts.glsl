// A single sparse stream for the physical watershed. Shader invocations may
// append in any order. The host sorts source indices before instantiating rock.
layout(set=0, binding=8, std430) buffer ClastJournal { uint clasts[]; };

void recordProduction(uint c, float converted, float broken)
{
    // The next sediment solve overwrites this temporary after capture.
    // Chemical production is already in the mantle. It supplies no joint blocks.
    X[XI(F_SEDE,c)] = broken;
}

void clastPass(uint c)
{
    uint packedCell = Pack(c);
    if (packedCell < clasts[2] || packedCell >= clasts[3]) return;
    float broken = clasts[4] != 0u ? X[XI(F_SEDE,c)] : 0.0;
    float hs = X[XI(F_STAGE,c)] * X[XI(F_GRADE,c)];
    if (hs < uintBitsToFloat(clasts[5]) || F[FI(F_Q,c)] <= 0.0) hs = 0.0;
    if (broken <= 0.0 && hs <= 0.0) return;
    uint index = atomicAdd(clasts[0],1u);
    if (index >= clasts[1]) return; // exact replay on smaller ranges by the host
    uint i = 6u + 5u*index;
    int d = int(steepest(c));
    clasts[i] = c;
    clasts[i+1u] = floatBitsToUint(broken);
    clasts[i+2u] = floatBitsToUint(F[FI(F_FRACW,c)]);
    clasts[i+3u] = floatBitsToUint(hs);
    // Only the selected exterior edge exports a competent block.
    bool leaves = (U[packedCell]&FLAG_POUR_THROAT)!=0u && d==controlAxis(controlFor(c));
    clasts[i+4u] = d<8 && !leaves ? adjacent(c,d) : 0xffffffffu;
}
