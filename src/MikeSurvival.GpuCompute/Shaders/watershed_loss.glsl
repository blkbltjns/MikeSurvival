// Vertical and outlet accounting own this persistent array of signed
// rounding errors, packed as two signed 16-bit halves per 32-bit word.
layout(set = 0, binding = LOSS_BINDING, std430) buffer Loss { uint lossWords[]; };

float lossUnit(float total) {
    // A half float32 rounding step spans 32767 counts. Clamping the biased exponent to >= 40
    // (40 - 23 = 17 => 2^-110, divided by 65534 ~= 2^-126) keeps the quantum strictly a normal
    // IEEE-754 float32 even when total == 0.0 (avoiding subnormal flush-to-zero).
    uint exponent = (floatBitsToUint(total) >> 23u) & 255u;
    return uintBitsToFloat((max(exponent, 40u) - 23u) << 23u) * (1.0 / 65534.0);
}

float accumulateLoss(uint packedIdx, float total, float amount) {
    if (amount == 0.0) return total;
    uint wordIndex = packedIdx >> 1u;
    int bitShift = int(packedIdx & 1u) * 16;
    uint oldWord = atomicAdd(lossWords[wordIndex], 0u);
    float carry = float(bitfieldExtract(int(oldWord), bitShift, 16)) * lossUnit(total);
    precise float increment = amount + carry;
    precise float sum = total + increment;
    precise float applied = sum - total;
    precise float error = (total - (sum - applied)) + (increment - applied);
    int code = int(roundEven(error / lossUnit(sum)));
    // Each parent owns one 16-bit half. Preserve its neighbor's concurrent update via CAS.
    while (true) {
        uint nextWord = bitfieldInsert(oldWord, uint(code), bitShift, 16);
        uint seenWord = atomicCompSwap(lossWords[wordIndex], oldWord, nextWord);
        if (seenWord == oldWord) break;
        oldWord = seenWord;
    }
    return sum;
}
