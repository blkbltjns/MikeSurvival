// A logical neighbor is selected before mapping it into storage.
// Address 0xffffffff denotes the outside of the physical drainage.
layout(binding=PAGE_BINDING,std430) readonly buffer Pages {
    uint storageCount;
    uint pageColumns;
    uint wetBankWords;
    uint bedCapacity;
    uint directory[];
};
uint P(uint i) {
    if (pageColumns==0u || i==0xffffffffu) return i;
    uint x=i%uint(PAGE_WIDTH), z=i/uint(PAGE_WIDTH);
    uint base=directory[(z/27u)*pageColumns+(x/27u)];
    return base==0u ? 0xffffffffu : base-1u+(z%27u)*27u+x%27u;
}
uint P_xz(uint x, uint z) {
    if (pageColumns==0u) return z*uint(PAGE_WIDTH)+x;
    uint base=directory[(z/27u)*pageColumns+(x/27u)];
    return base==0u ? 0xffffffffu : base-1u+(z%27u)*27u+(x%27u);
}
void packedParentXZ(uint pi, uint dirLen, out uint px, out uint pz) {
    if (pageColumns==0u) {
        px=pi%uint(PAGE_WIDTH);
        pz=pi/uint(PAGE_WIDTH);
        return;
    }
    uint packed=directory[dirLen+(pi/729u)];
    uint rem=pi%729u;
    px=(packed&0xffffu)*27u+(rem%27u);
    pz=(packed>>16u)*27u+(rem/27u);
}
uint packedParentLogical(uint pi, uint dirLen) {
    if (pageColumns==0u) return pi;
    uint px, pz;
    packedParentXZ(pi, dirLen, px, pz);
    return pz*uint(PAGE_WIDTH)+px;
}
