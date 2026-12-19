#version 450

// Standalone Vulkan active-tile compaction shader.
// Scans read-only 16x16 parent tile flags (including an 8-neighbor 1-tile halo so expanding
// wet fronts are discovered on the next tick) and compacts active in-basin tile coordinates
// into `tile_list[]` using workgroup shared-memory compaction (1 global atomic per workgroup).
// `tile_list[0]` stores the active tile count and is read back on the host.

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

const uint TILE_FLAG_WET      = 1u; // bit 0: tile contains active water/supply
const uint TILE_FLAG_IN_BASIN = 4u; // bit 2: tile contains >= 1 in-basin parent

layout(set = 0, binding = 0, std430) readonly buffer TileFlagsBuf {
    uint tile_active[];
};

layout(set = 0, binding = 1, std430) buffer TileListBuf {
    uint tile_list[]; // tile_list[0] = active tile count; tile_list[1..] = packed (tileZ << 16) | tileX
};

layout(set = 0, binding = 2, std430) readonly buffer TileParamsBuf {
    uint tiles_x;
    uint tiles_z;
    uint pad0;
    uint pad1;
};

shared uint s_wgTileCount;
shared uint s_wgBaseSlot;

void main() {
    if (gl_LocalInvocationIndex == 0u) {
        s_wgTileCount = 0u;
    }
    barrier();

    uint tileX = gl_GlobalInvocationID.x;
    uint tileZ = gl_GlobalInvocationID.y;
    bool isActive = false;

    if (tileX < tiles_x && tileZ < tiles_z) {
        int ix = int(tileX);
        int iz = int(tileZ);
        int tw = int(tiles_x);
        int th = int(tiles_z);
        int tileIdx = iz * tw + ix;
        uint flags = tile_active[tileIdx];

        if ((flags & TILE_FLAG_IN_BASIN) != 0u) {
            isActive = (flags & TILE_FLAG_WET) != 0u;
            if (!isActive && ix > 0) isActive = (tile_active[tileIdx - 1] & TILE_FLAG_WET) != 0u;
            if (!isActive && ix + 1 < tw) isActive = (tile_active[tileIdx + 1] & TILE_FLAG_WET) != 0u;
            if (!isActive && iz > 0) isActive = (tile_active[tileIdx - tw] & TILE_FLAG_WET) != 0u;
            if (!isActive && iz + 1 < th) isActive = (tile_active[tileIdx + tw] & TILE_FLAG_WET) != 0u;

            // A front at a corner reaches a diagonal tile within two substeps.
            if (!isActive && iz > 0 && ix > 0) isActive = (tile_active[tileIdx - tw - 1] & TILE_FLAG_WET) != 0u;
            if (!isActive && iz > 0 && ix + 1 < tw) isActive = (tile_active[tileIdx - tw + 1] & TILE_FLAG_WET) != 0u;
            if (!isActive && iz + 1 < th && ix > 0) isActive = (tile_active[tileIdx + tw - 1] & TILE_FLAG_WET) != 0u;
            if (!isActive && iz + 1 < th && ix + 1 < tw) isActive = (tile_active[tileIdx + tw + 1] & TILE_FLAG_WET) != 0u;
        }
    }

    uint localSlot = isActive ? atomicAdd(s_wgTileCount, 1u) : 0u;
    barrier();

    if (gl_LocalInvocationIndex == 0u && s_wgTileCount > 0u) {
        s_wgBaseSlot = atomicAdd(tile_list[0], s_wgTileCount);
    }
    barrier();

    if (isActive) {
        uint globalSlot = s_wgBaseSlot + localSlot;
        tile_list[globalSlot + 1u] = (tileZ << 16u) | tileX;
    }
}
