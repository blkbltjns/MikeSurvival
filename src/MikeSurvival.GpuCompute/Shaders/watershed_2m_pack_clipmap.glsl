#version 450

// Direct GPU 256x256 (512x512 m @ 2.0 m/texel) RGBA16F Surface Hydrology Clipmap Packer.
// Blends prev and curr canonical 2 m dynamic state by `interp_alpha` [0..1] for live play:
//   R: interpolated 2 m visual snow depth (m, using synchronized 310 kg/m^3 visual snow density)
//   G: interpolated 2 m soil saturation ([0..1] mud/wetness)
//   B: interpolated 2 m surface water depth (m — puddles, ponds, creeks, trenches)
//   A: interpolated 2 m normalized wet flow speed ([0..1] when depth > WET_SPEED_DEPTH_MIN_M, else 0.0)
//      Kept strictly clean for wet flow speed (no dry regolith mask overload) so bilinear filtering
//      along calm puddle shorelines never bleeds dry regolith alpha into water ripple speed
//      (paired with godot/Shaders/terrain.gdshader).
// Outputs IEEE-754 packed half-float RGBA16F (uvec2 = 8 bytes/texel -> 512 KiB total).

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

// @watershed_amr_common
// @watershed_terrain

struct DynCell {
    vec4 s0; // x=snowWaterEquiv_m, y=soilWater_m, z=surfaceDepth_m, w=cumInfil_m
    vec4 s1; // x=qx_E_m2ps, y=qz_S_m2ps, z=canopyStore_m, w=lossAccum_m
};

// Monotonic storage bindings 0..9 (binding 0 = StaticBuf from @watershed_terrain):
layout(set = 0, binding = 1, std430) readonly buffer DynPrevBuf {
    DynCell dyn_prev[];
};

layout(set = 0, binding = 2, std430) readonly buffer DynCurrBuf {
    DynCell dyn_curr[];
};

layout(set = 0, binding = 3, std430) writeonly buffer ClipmapHalfBuf {
    uvec2 clipmap_rgba16f[]; // 256 * 256 * 8 bytes = 524,288 bytes
};

layout(set = 0, binding = 4, std430) readonly buffer ClipParamsBuf {
    uint  grid_width;
    uint  grid_height;
    int   origin_cell_x;            // world-locked texel-snapped clipmap origin in basin parent coords
    int   origin_cell_z;
    uint  clip_size;                // 256
    float interp_alpha;             // [0..1] blend from prev -> curr canonical minute
    float inv_snow_density;         // 1000.0 / 310.0 (synchronized visual snow displacement constant)
    float theta_e;
    int   west, north, east, south; // publication bounds, upper edges excluded
    uint  use_live_routing_cells;
};

// Binding 5 reads BufBedDelta Section 0 [0 .. storageCount - 1]: mean bed elevation delta (m).
layout(set = 0, binding = 5, std430) readonly buffer Bed {
    float bed_mean_delta_m[];
};

#define PAGE_WIDTH grid_width
#define PAGE_BINDING 6
// @watershed_pages

layout(set = 0, binding = 7, std430) readonly buffer CellsBuf      { Cell cells[]; };
layout(set = 0, binding = 8, std430) readonly buffer DirBuf        { uint dir[]; };
layout(set = 0, binding = 9, std430) readonly buffer ParentWorkBuf { ParentWork parentWork[]; };

#define AMR_PREFIX amr_
#define AMR_WIDTH grid_width
#define AMR_HEIGHT grid_height
#define AMR_DIR_BUF dir
#define AMR_CELLS_BUF cells
#define AMR_INCLUDE_PARENT_SUMMARY
// @watershed_amr_access

// Coupled with godot/Shaders/terrain.gdshader surface-hydrology thresholds.
const float WET_SPEED_DEPTH_MIN_M   = 0.004;
const float WET_SPEED_DENOM_MIN_M   = 0.015;
const float WET_SPEED_NORM_MAX_MPS  = 4.0;

void main() {
    uint clipX = gl_GlobalInvocationID.x;
    uint clipZ = gl_GlobalInvocationID.y;

    if (clip_size == 0u || clipX >= clip_size || clipZ >= clip_size) {
        return;
    }

    int parentX = origin_cell_x + int(clipX);
    int parentZ = origin_cell_z + int(clipZ);
    uint outIdx = clipZ * clip_size + clipX;

    // Multi-subbasin compositing: clipmap_rgba16f is pre-filled with sentinel (-1.0, 0.0, 0.0, 0.0) before
    // dispatching overlapping resident basins. Out-of-bounds or out-of-basin threads return without
    // overwriting other basins' texels so uncovered neighbors retain R = -1.0 and fall back to u_snow_lut_tex.
    if (parentX < west || parentZ < north || parentX >= east || parentZ >= south) {
        return;
    }

    uint idx = packedParentIndexXZ(uint(parentX), uint(parentZ));
    if (idx == UNMAPPED_PARENT_IDX || (terrainFlags(idx) & TERRAIN_FLAG_IN_BASIN) == 0u) {
        return;
    }

    float regolithMeters = max(0.0, terrainSoil(idx) + bed_mean_delta_m[idx]);

    DynCell prevCell = dyn_prev[idx];
    DynCell currCell = dyn_curr[idx];
    if (use_live_routing_cells != 0u) {
        uint entry = dir[idx];
        if (entry != 0u) {
            currCell.s0.y = parentWork[idx].soilWaterAndInfil.x;
            float liveDepthMeters;
            vec2 liveFluxM2ps;
            amr_summarizeParent(entry, parentX, parentZ, liveDepthMeters, liveFluxM2ps);
            currCell.s0.z = liveDepthMeters;
            currCell.s1.xy = liveFluxM2ps;
        }
    }

    float blendAlpha = clamp(interp_alpha, 0.0, 1.0);

    // Gentle 3x3 separable Gaussian [1, 2, 1] smoothing ONLY on visual snow depth (R channel)
    // so displaced terrain vertices drape smoothly along diagonal snowlines without altering physics SSBOs.
    float snowSum = 0.0;
    float snowWeightSum = 0.0;
    int widthI = int(grid_width);
    int heightI = int(grid_height);
    for (int dz = -1; dz <= 1; dz++) {
        int nz = parentZ + dz;
        if (nz < 0 || nz >= heightI) continue;
        float wz = (dz == 0) ? 2.0 : 1.0;
        for (int dx = -1; dx <= 1; dx++) {
            int nx = parentX + dx;
            if (nx < 0 || nx >= widthI) continue;
            uint nIdx = packedParentIndexXZ(uint(nx), uint(nz));
            if (nIdx == UNMAPPED_PARENT_IDX || (terrainFlags(nIdx) & TERRAIN_FLAG_IN_BASIN) == 0u) continue;
            float w = wz * ((dx == 0) ? 2.0 : 1.0);
            float neighborSweMeters = mix(dyn_prev[nIdx].s0.x, dyn_curr[nIdx].s0.x, blendAlpha);
            snowSum += max(neighborSweMeters * inv_snow_density, 0.0) * w;
            snowWeightSum += w;
        }
    }
    float snowDepthMeters = (snowWeightSum > 0.0) ? (snowSum / snowWeightSum) : 0.0;

    float soilWaterMeters = mix(prevCell.s0.y, currCell.s0.y, blendAlpha);
    float surfaceDepthMeters = mix(prevCell.s0.z, currCell.s0.z, blendAlpha);
    float qxM2ps = mix(prevCell.s1.x, currCell.s1.x, blendAlpha);
    float qzM2ps = mix(prevCell.s1.y, currCell.s1.y, blendAlpha);

    float soilCapMeters = regolithMeters * theta_e;
    float soilSatFrac = soilCapMeters > 1e-5 ? clamp(soilWaterMeters / soilCapMeters, 0.0, 1.0) : 0.0;
    float waterDepthMeters = max(surfaceDepthMeters, 0.0);

    float speedNorm = 0.0;
    if (waterDepthMeters > WET_SPEED_DEPTH_MIN_M) {
        float speedMps = length(vec2(qxM2ps, qzM2ps)) / max(waterDepthMeters, WET_SPEED_DENOM_MIN_M);
        speedNorm = clamp(speedMps / WET_SPEED_NORM_MAX_MPS, 0.0, 1.0);
    }

    clipmap_rgba16f[outIdx] = uvec2(
        packHalf2x16(vec2(snowDepthMeters, soilSatFrac)),
        packHalf2x16(vec2(waterDepthMeters, speedNorm)));
}
