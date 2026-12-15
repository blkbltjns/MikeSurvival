#version 450

// Direct GPU 256x256 (512x512 m @ 2.0 m/texel) RGBA16F Clipmap Packer.
// Blends prev and curr canonical 2 m dynamic state by u_interp_alpha [0..1] for butter-smooth 60 FPS live play:
//   R: interpolated 2 m true snow depth (m)
//   G: interpolated 2 m true soil saturation ([0..1] mud/wetness)
//   B: interpolated 2 m true surface water depth (m — puddles, ponds, creeks, trenches)
//   A: interpolated 2 m flow speed (normalized [0..1] when wet) / regolith presence mask when dry
// Outputs IEEE-754 packed half-float RGBA16F (uvec2 = 8 bytes/texel -> 512 KB total) directly ready for Image.CreateFromData!

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

// @watershed_amr_common
layout(set=0,binding=5,std430) readonly buffer Bed { float delta[]; };
// @watershed_terrain

struct DynCell {
    vec4 s0; // x=swe_m, y=soilWater_m, z=surfaceDepth_m, w=cumInfil_m
    vec4 s1; // x=qx_E_m2ps, y=qz_S_m2ps, z=canopyStore_m, w=lossAccum_m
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
    uint clip_size;          // 256
    float interp_alpha;      // [0..1] blend from prev -> curr canonical minute
    float inv_snow_density;  // 1000.0 / snow_density_kg_m3 (Sturm 2010)
    float theta_e;
    int west, north, east, south; // publication bounds, upper edges excluded
    uint routing;
};

#define PAGE_WIDTH grid_width
#define PAGE_BINDING 6
// @watershed_pages
layout(set = 0, binding = 7, std430) readonly buffer CellsBuf { Cell cells[]; };
layout(set = 0, binding = 8, std430) readonly buffer DirBuf { uint dir[]; };
layout(set = 0, binding = 9, std430) readonly buffer ParentWorkBuf { ParentWork parentWork[]; };
void main() {
    uint cx = gl_GlobalInvocationID.x;
    uint cy = gl_GlobalInvocationID.y;

    if (clip_size == 0u || cx >= clip_size || cy >= clip_size) {
        return;
    }

    int gx = origin_cell_x + int(cx);
    int gy = origin_cell_y + int(cy);
    uint out_idx = cy * clip_size + cx;

    // Multi-subbasin compositing: clipmap_rgba16f is pre-filled with sentinel (-1.0, 0.0, 0.0, 0.0) before
    // dispatching all overlapping resident sub-basins. Out-of-bounds or out-of-basin threads return without
    // overwriting other basins' texels so uncovered neighbors retain R = -1.0 and fall back cleanly to u_snow_lut_tex.
    if (gx < west || gy < north || gx >= east || gy >= south) {
        return;
    }

    int idx = int(P(uint(gy * int(grid_width) + gx)));
    if(idx<0) return;
    StaticCell sc = terrainCell(uint(idx));
    sc.regolith = max(0.0,sc.regolith+delta[idx]);
    uint flags = (sc.packedBioFlags >> 24u) & 0xFFu;
    if ((flags & 1u) == 0u) {
        return;
    }

    DynCell p = dyn_prev[idx];
    DynCell c = dyn_curr[idx];
    if (routing != 0u) {
        uint entry = dir[uint(idx)];
        if (entry != 0u) {
            uint lvl = dirLevel(entry);
            uint base = dirBase(entry);
            c.s0.yw = parentWork[uint(idx)].soil.xy;
            if (lvl == 0u) {
                precise float vol = 0.0, carry = 0.0;
                for (uint k = 0u; k < 16u; k++) {
                    precise float inc = cells[base + k].geom.y - carry;
                    precise float upd = vol + inc;
                    carry = (upd - vol) - inc;
                    vol = upd;
                }
                c.s0.z = vol * 0.0625;
                vec2 flow = vec2(0.0);
                for (uint k = 0u; k < 4u; k++) {
                    flow.x += uintBitsToFloat(cells[base + 4u * k + 3u].flux.x);
                    flow.y += uintBitsToFloat(cells[base + 12u + k].flux.y);
                }
                c.s1.xy = flow * 0.25;
            } else if (lvl == 1u) {
                c.s0.z = 0.25 * ((cells[base].geom.y + cells[base + 1u].geom.y)
                               + (cells[base + 2u].geom.y + cells[base + 3u].geom.y));
                c.s1.x = 0.5 * (uintBitsToFloat(cells[base + 1u].flux.x)
                              + uintBitsToFloat(cells[base + 3u].flux.x));
                c.s1.y = 0.5 * (uintBitsToFloat(cells[base + 2u].flux.y)
                              + uintBitsToFloat(cells[base + 3u].flux.y));
            } else {
                Cell cell = cells[base];
                c.s0.z = cell.geom.y;
                c.s1.x = uintBitsToFloat(cell.flux.x);
                c.s1.y = uintBitsToFloat(cell.flux.y);
            }
        }
    }
    float a = clamp(interp_alpha, 0.0, 1.0);

    // Gentle 3x3 separable Gaussian [1, 2, 1] smoothing ONLY on the visual R (snow_depth_m) channel
    // so displaced 1 m terrain vertices drape organically along diagonal snowlines without blocky 2 m sawtooth steps
    // (physics SSBOs dyn_prev/dyn_curr remain 100% untouched!).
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
            int nidx = int(P(uint(row+nx)));
            if(nidx<0) continue;
            if (((terrainFlags(uint(nidx)) >> 24u) & 1u) == 0u) continue;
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
