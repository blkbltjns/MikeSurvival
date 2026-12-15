// Vertical and outlet accounting own this persistent array of signed
// rounding errors, two parents per word.
layout(set=0,binding=LOSS_BINDING,std430) buffer Loss { uint lossWords[]; };
float lossUnit(float total) {
    // A half ULP spans 32767 counts. Keep the scale normal even at zero.
    uint exponent=(floatBitsToUint(total)>>23u)&255u;
    return uintBitsToFloat((max(exponent,40u)-23u)<<23u)*(1.0/65534.0);
}
float accumulateLoss(uint i,float total,float amount) {
    if(amount==0.0) return total;
    uint at=i>>1u;
    int shift=int(i&1u)*16;
    uint old=atomicAdd(lossWords[at],0u);
    float carry=float(bitfieldExtract(int(old),shift,16))*lossUnit(total);
    precise float increment=amount+carry;
    precise float sum=total+increment;
    precise float applied=sum-total;
    precise float error=(total-(sum-applied))+(increment-applied);
    int code=int(roundEven(error/lossUnit(sum)));
    // Each parent owns one half. Preserve its neighbor's concurrent update.
    while(true) {
        uint next=bitfieldInsert(old,uint(code),shift,16);
        uint seen=atomicCompSwap(lossWords[at],old,next);
        if(seen==old) break;
        old=seen;
    }
    return sum;
}
