// A logical neighbor is selected before mapping it into storage.
// Address UNMAPPED_PARENT_IDX (0xffffffffu) denotes the outside of the physical drainage.
const uint UNMAPPED_PARENT_IDX = 0xffffffffu;
const uint PAGE_SIDE_PARENTS = 27u;
const uint PAGE_AREA_PARENTS = 729u;

layout(binding = PAGE_BINDING, std430) readonly buffer Pages {
    uint storageCount;
    uint pageColumns;
    uint directoryLength;
    uint bedCapacity;
    uint directory[];
};

uint packedParentIndex(uint logicalIdx) {
    if (pageColumns == 0u || logicalIdx == UNMAPPED_PARENT_IDX) return logicalIdx;
    uint x = logicalIdx % uint(PAGE_WIDTH);
    uint z = logicalIdx / uint(PAGE_WIDTH);
    uint base = directory[(z / PAGE_SIDE_PARENTS) * pageColumns + (x / PAGE_SIDE_PARENTS)];
    return base == 0u
        ? UNMAPPED_PARENT_IDX
        : base - 1u + (z % PAGE_SIDE_PARENTS) * PAGE_SIDE_PARENTS + (x % PAGE_SIDE_PARENTS);
}

uint packedParentIndexXZ(uint px, uint pz) {
    if (pageColumns == 0u) return pz * uint(PAGE_WIDTH) + px;
    uint base = directory[(pz / PAGE_SIDE_PARENTS) * pageColumns + (px / PAGE_SIDE_PARENTS)];
    return base == 0u
        ? UNMAPPED_PARENT_IDX
        : base - 1u + (pz % PAGE_SIDE_PARENTS) * PAGE_SIDE_PARENTS + (px % PAGE_SIDE_PARENTS);
}

void packedParentXZ(uint packedIdx, out uint px, out uint pz) {
    if (pageColumns == 0u) {
        px = packedIdx % uint(PAGE_WIDTH);
        pz = packedIdx / uint(PAGE_WIDTH);
        return;
    }
    uint packedOrigin = directory[directoryLength + (packedIdx / PAGE_AREA_PARENTS)];
    uint rem = packedIdx % PAGE_AREA_PARENTS;
    px = (packedOrigin & 0xffffu) * PAGE_SIDE_PARENTS + (rem % PAGE_SIDE_PARENTS);
    pz = (packedOrigin >> 16u) * PAGE_SIDE_PARENTS + (rem / PAGE_SIDE_PARENTS);
}
