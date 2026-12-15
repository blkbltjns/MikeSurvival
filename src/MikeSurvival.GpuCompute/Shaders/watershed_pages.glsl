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
