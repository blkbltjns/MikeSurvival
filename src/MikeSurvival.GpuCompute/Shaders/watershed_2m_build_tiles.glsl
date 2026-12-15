#version 450

// Compacts active 16x16 tiles (plus 1-tile halo so expanding flood fronts never leave active tiles)
// into tile_list[] and writes DispatchIndirect {activeTileCount, 1, 1} into IndirectBuf.
// IMPORTANT (Godot 4.7 RenderingDeviceGraph rule): IndirectBuf is NEVER bound as SHADER_READ inside
// the indirectly-dispatched ComputeList so Vulkan VK_ACCESS_INDIRECT_COMMAND_READ_BIT is strictly preserved!

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

layout(set = 0, binding = 0, std430) buffer TileFlagsBuf {
    uint tile_active[];
};

layout(set = 0, binding = 1, std430) buffer TileListBuf {
    uint tile_list[]; // packed (ty << 16) | tx
};

layout(set = 0, binding = 2, std430) buffer IndirectBuf {
    uint group_count_x;
    uint group_count_y;
    uint group_count_z;
    uint tile_count;
};

layout(set = 0, binding = 3, std430) readonly buffer TileParamsBuf {
    uint tiles_x;
    uint tiles_y;
    uint pad0;
    uint pad1;
};

void main() {
    uint tx = gl_GlobalInvocationID.x;
    uint ty = gl_GlobalInvocationID.y;
    if (tx >= tiles_x || ty >= tiles_y) {
        return;
    }

    int ix = int(tx);
    int iy = int(ty);
    int tw = int(tiles_x);
    int th = int(tiles_y);
    int tidx = iy * tw + ix;
    // Adjacent invocations update the halo bit in this same word.
    // The wet bit stays fixed throughout list construction.
    uint cur = atomicAdd(tile_active[tidx], 0u);
    // Bit 2 (4u) = in-basin tile: never add completely out-of-basin padding tiles to the SWE halo!
    if ((cur & 4u) == 0u) {
        return;
    }

    bool selfWet = (cur & 1u) != 0u;
    bool act = selfWet;
    if (!act && ix > 0) act = (atomicAdd(tile_active[tidx - 1], 0u) & 1u) != 0u;
    if (!act && ix + 1 < tw) act = (atomicAdd(tile_active[tidx + 1], 0u) & 1u) != 0u;
    if (!act && iy > 0) act = (atomicAdd(tile_active[tidx - tw], 0u) & 1u) != 0u;
    if (!act && iy + 1 < th) act = (atomicAdd(tile_active[tidx + tw], 0u) & 1u) != 0u;

    // A front at a corner reaches a diagonal tile within two substeps.
    if (!act && iy > 0 && ix > 0) act = (atomicAdd(tile_active[tidx - tw - 1], 0u) & 1u) != 0u;
    if (!act && iy > 0 && ix + 1 < tw) act = (atomicAdd(tile_active[tidx - tw + 1], 0u) & 1u) != 0u;
    if (!act && iy + 1 < th && ix > 0) act = (atomicAdd(tile_active[tidx + tw - 1], 0u) & 1u) != 0u;
    if (!act && iy + 1 < th && ix + 1 < tw) act = (atomicAdd(tile_active[tidx + tw + 1], 0u) & 1u) != 0u;

    if (act) {
        if (!selfWet) {
            atomicExchange(tile_active[tidx], 6u);
        }
        uint slot = atomicAdd(tile_count, 1u);
        tile_list[slot+1u] = (ty << 16u) | tx;
        atomicMax(tile_list[0],slot+1u);
        atomicMax(group_count_x,min(32768u,slot+1u));
        atomicMax(group_count_y,slot/32768u+1u);
    } else {
        atomicExchange(tile_active[tidx], 4u);
    }
}
