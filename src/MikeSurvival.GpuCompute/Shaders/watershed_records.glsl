// Keep word indices continuous, including when a 4x4 record straddles
// the device's maximum storage-buffer descriptor range.
layout(binding=WET_NEXT,std430) buffer BankOne { uint slot1[]; };
layout(binding=WET_NEXT+1,std430) buffer BankTwo { uint slot2[]; };
layout(binding=WET_NEXT+2,std430) buffer BankThree { uint slot3[]; };
uint wetWord(uint p) {
    uint n=wetBankWords;
    if(p<n) return wet[p];
    p-=n;
    if(p<n) return slot1[p];
    p-=n;
    if(p<n) return slot2[p];
    return slot3[p-n];
}
#ifndef WET_VIEW
void storeWord(uint p,uint v) {
    uint n=wetBankWords;
    if(p<n) { wet[p]=v; return; }
    p-=n;
    if(p<n) { slot1[p]=v; return; }
    p-=n;
    if(p<n) slot2[p]=v;
    else slot3[p-n]=v;
}
float readFace(uint p) {
    uint n=wetBankWords;
    if(p<n) return uintBitsToFloat(atomicOr(wet[p],0u));
    p-=n;
    if(p<n) return uintBitsToFloat(atomicOr(slot1[p],0u));
    p-=n;
    if(p<n) return uintBitsToFloat(atomicOr(slot2[p],0u));
    return uintBitsToFloat(atomicOr(slot3[p-n],0u));
}
void writeFace(uint p,float q) {
    uint n=wetBankWords, v=floatBitsToUint(q);
    if(p<n) { atomicExchange(wet[p],v); return; }
    p-=n;
    if(p<n) { atomicExchange(slot1[p],v); return; }
    p-=n;
    if(p<n) atomicExchange(slot2[p],v);
    else atomicExchange(slot3[p-n],v);
}
#endif
