#version 450

// Direct GPU 256x256 (512x512 m @ 2.0 m/texel) RGBA16F Clipmap Packer.
// Blends prev and curr canonical 2 m dynamic state by u_interp_alpha [0..1] for butter-smooth 60 FPS live play:
//   R: interpolated 2 m true snow depth (m)
//   G: interpolated 2 m true soil saturation ([0..1] mud/wetness)
//   B: interpolated 2 m true surface water depth (m — puddles, ponds, creeks, trenches)
//   A: interpolated 2 m flow speed (normalized [0..1] when wet) / regolith presence mask when dry
// Outputs IEEE-754 packed half-float RGBA16F (uvec2 = 8 bytes/texel -> 512 KB total) directly ready for Image.CreateFromData!

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

struct StaticCell {
    float elev;
    float regolith;
    uint packedNormShadeDrift;
    uint packedBioFlags;
};

struct DynCell {
    vec4 s0; // x=swe_m, y=soilWater_m, z=surfaceDepth_m, w=cumInfil_m
    vec4 s1; // x=qx_E_m2ps, y=qz_S_m2ps, z=canopyStore_m, w=lossAccum_m
};

layout(set = 0, binding = 0, std430) readonly buffer StaticBuf {
    StaticCell statics[];
};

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
    uint grid_width;
    uint grid_height;
    int origin_cell_x;       // world-locked texel-snapped clipmap origin in basin cell coords
    int origin_cell_y;
    uint clip_size;          // 256 (or 0 to pack local_win only)
    float interp_alpha;      // [0..1] blend from prev -> curr canonical minute
    float inv_snow_density;  // 1000.0 / snow_density_kg_m3 (Sturm 2010)
    float theta_e;           // 0.412
    int local_origin_x;      // player-centered 25x25 local readback window origin in basin cells
    int local_origin_y;
    uint local_size;         // 25 (<= 25 -> 625 DynCells = 20 KB; 0 to skip)
    uint local_pad;
};

layout(set = 0, binding = 5, std430) writeonly buffer LocalWinBuf {
    DynCell local_win[];     // up to 25 * 25 = 625 DynCells (20,000 bytes)
};

void main() {
    uint cx = gl_GlobalInvocationID.x;
    uint cy = gl_GlobalInvocationID.y;

    // 1. Optional 25x25 (20 KB) local player window pack directly from dyn_curr (zero full-grid readback!).
    //    Multi-subbasin compositing: buffer is cleared to zero once before dispatching all overlapping resident basins;
    //    each basin writes ONLY its own InBasin cells so ridgeline boundaries composite seamlessly.
    if (local_size > 0u && cx < local_size && cy < local_size) {
        int lx = local_origin_x + int(cx);
        int ly = local_origin_y + int(cy);
        if (lx >= 0 && ly >= 0 && lx < int(grid_width) && ly < int(grid_height)) {
            int lsrc = ly * int(grid_width) + lx;
            uint lflags = (statics[lsrc].packedBioFlags >> 24u) & 0xFFu;
            if ((lflags & 1u) != 0u) {
                uint lidx = cy * local_size + cx;
                local_win[lidx] = dyn_curr[lsrc];
            }
        }
    }

    if (clip_size == 0u || cx >= clip_size || cy >= clip_size) {
        return;
    }

    int gx = origin_cell_x + int(cx);
    int gy = origin_cell_y + int(cy);
    uint out_idx = cy * clip_size + cx;

    // Multi-subbasin compositing: clipmap_rgba16f is pre-filled with sentinel (-1.0, 0.0, 0.0, 0.0) before
    // dispatching all overlapping resident sub-basins. Out-of-bounds or out-of-basin threads return without
    // overwriting other basins' texels so uncovered neighbors retain R = -1.0 and fall back cleanly to u_snow_lut_tex.
    if (gx < 0 || gy < 0 || gx >= int(grid_width) || gy >= int(grid_height)) {
        return;
    }

    int idx = gy * int(grid_width) + gx;
    StaticCell sc = statics[idx];
    uint flags = (sc.packedBioFlags >> 24u) & 0xFFu;
    if ((flags & 1u) == 0u) {
        return;
    }

    DynCell p = dyn_prev[idx];
    DynCell c = dyn_curr[idx];
    float a = clamp(interp_alpha, 0.0, 1.0);

    // Gentle 3x3 separable Gaussian [1, 2, 1] smoothing ONLY on the visual R (snow_depth_m) channel
    // so displaced 1 m terrain vertices drape organically along diagonal snowlines without blocky 2 m sawtooth steps
    // (physics SSBOs dyn_prev/dyn_curr and 25x25 local_win remain 100% untouched!).
    float snow_sum = 0.0;
    float snow_w_sum = 0.0;
    int gw_i = int(grid_width);
    int gh_i = int(grid_height);
    for (int dy = -1; dy <= 1; dy++) {
        int ny = gy + dy;
        if (ny < 0 || ny >= gh_i) continue;
        float wy = (dy == 0) ? 2.0 : 1.0;
        int row = ny * gw_i;
        for (int dx = -1; dx <= 1; dx++) {
            int nx = gx + dx;
            if (nx < 0 || nx >= gw_i) continue;
            int nidx = row + nx;
            if (((statics[nidx].packedBioFlags >> 24u) & 1u) == 0u) continue;
            float w = wy * ((dx == 0) ? 2.0 : 1.0);
            float nswe = mix(dyn_prev[nidx].s0.x, dyn_curr[nidx].s0.x, a);
            snow_sum += max(nswe * inv_snow_density, 0.0) * w;
            snow_w_sum += w;
        }
    }
    float snow_depth_m = (snow_w_sum > 0.0) ? (snow_sum / snow_w_sum) : 0.0;

    float soil_w = mix(p.s0.y, c.s0.y, a);
    float surf_h = mix(p.s0.z, c.s0.z, a);
    float qx = mix(p.s1.x, c.s1.x, a);
    float qz = mix(p.s1.y, c.s1.y, a);

    float soil_cap = sc.regolith * theta_e;
    float soil_sat = soil_cap > 1e-5 ? clamp(soil_w / soil_cap, 0.0, 1.0) : 0.0;
    float water_depth_m = max(surf_h, 0.0);

    float reg_mask = smoothstep(0.0, 0.08, sc.regolith);
    float speed_norm = 0.0;
    if (water_depth_m > 0.004) {
        float speed_mps = length(vec2(qx, qz)) / max(water_depth_m, 0.015);
        speed_norm = clamp(speed_mps / 4.0, 0.0, 1.0);
    }
    float alpha_ch = (water_depth_m > 0.004) ? speed_norm : reg_mask;

    clipmap_rgba16f[out_idx] = uvec2(
        packHalf2x16(vec2(snow_depth_m, soil_sat)),
        packHalf2x16(vec2(water_depth_m, alpha_ch)));
}
