shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back;

// High-resolution 18 m snow deformation patch surrounding the survivor.
// Vertex attributes (packed by SnowDeformMesh3D.BuildPatchGridMesh):
//   UV  = warped patch-normalized coordinates in [0..1] (denser near survivor center)
//   UV2 = pre-warp uniform grid coordinates s in [-1..1] for exact finite-difference spacing

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_atlas.gdshaderinc"
#include "res://Shaders/snow_surface_common.gdshaderinc"

uniform sampler2D u_track_quarters : filter_nearest, repeat_disable;
uniform sampler2D u_base_surf_tex : filter_linear, repeat_disable;
uniform sampler2DArray albedo_arr : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2DArray normal_arr : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_snow_track_tex : filter_linear, repeat_disable;
uniform sampler2D u_clod_shadow_tex : filter_linear, repeat_disable;
uniform float u_clod_shadow_enabled = 0.0;
uniform vec2 u_snow_track_origin_xz = vec2(0.0, 0.0);
uniform float u_snow_track_span_m = 20.0;
uniform float u_snow_track_enabled = 1.0;
uniform float u_patch_span_m = 18.0;
uniform vec2 u_patch_world_center_xz = vec2(0.0, 0.0);
uniform float u_snow_freshness = 0.85;
uniform float u_asl_datum_m = 2400.0;
global uniform vec2 u_wind_dir_xz;
uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.53);
uniform float u_sun_direct_frac = 0.88;

varying vec3 v_scene_pos_m;
varying vec3 v_tri_pos;
varying vec3 v_world_nrm;
varying vec4 v_track_data;
varying vec4 v_snow_meta;
varying float v_snow_glint;
varying float v_mat_specular;

vec4 sample_track_bspline(vec2 uv) {
    vec2 tex_size = vec2(textureSize(u_snow_track_tex, 0));
    vec2 inv_size = vec2(1.0) / max(tex_size, vec2(1.0));
    vec2 tc = uv * tex_size - 0.5;
    vec2 i0 = floor(tc);
    vec2 f = tc - i0;
    vec2 f2 = f * f;
    vec2 f3 = f2 * f;
    vec2 omf = 1.0 - f;
    vec2 w0 = (omf * omf * omf) * (1.0 / 6.0);
    vec2 w1 = (3.0 * f3 - 6.0 * f2 + 4.0) * (1.0 / 6.0);
    vec2 w2 = (-3.0 * f3 + 3.0 * f2 + 3.0 * f + 1.0) * (1.0 / 6.0);
    vec2 w3 = f3 * (1.0 / 6.0);
    vec2 s0 = w0 + w1;
    vec2 s1 = w2 + w3;
    vec2 f0 = w1 / s0;
    vec2 f1 = w3 / s1;
    vec2 t0 = clamp((i0 - 0.5 + f0) * inv_size, vec2(0.001), vec2(0.999));
    vec2 t1 = clamp((i0 + 1.5 + f1) * inv_size, vec2(0.001), vec2(0.999));
    return (textureLod(u_snow_track_tex, vec2(t0.x, t0.y), 0.0) * s0.x
          + textureLod(u_snow_track_tex, vec2(t1.x, t0.y), 0.0) * s1.x) * s0.y
         + (textureLod(u_snow_track_tex, vec2(t0.x, t1.y), 0.0) * s0.x
          + textureLod(u_snow_track_tex, vec2(t1.x, t1.y), 0.0) * s1.x) * s1.y;
}

// Match the SW-NE triangle split of the supporting bank. Bilinear
// filtering mixes samples across the diagonal and lifts the wet edge.
vec4 sample_base_surface(vec2 uv) {
    ivec2 cells = textureSize(u_base_surf_tex, 0) - ivec2(1);
    vec2 post = uv * vec2(cells);
    ivec2 p = min(ivec2(floor(post)), cells - ivec2(1));
    vec2 f = post - vec2(p);
    vec4 east = texelFetch(u_base_surf_tex, p + ivec2(1, 0), 0);
    vec4 south = texelFetch(u_base_surf_tex, p + ivec2(0, 1), 0);
    if (f.x + f.y <= 1.0)
        return east * f.x + south * f.y + texelFetch(u_base_surf_tex, p, 0) * (1.0 - f.x - f.y);
    return east * (1.0 - f.y) + south * (1.0 - f.x)
        + texelFetch(u_base_surf_tex, p + ivec2(1), 0) * (f.x + f.y - 1.0);
}

float eval_deformed_surface_fast(
    vec2 uv_p,
    vec2 patch_local_origin_xz,
    out vec4 out_track,
    out vec4 out_meta) {
    vec2 uvc = clamp(uv_p, vec2(0.0), vec2(1.0));
    vec4 base_s = sample_base_surface(uvc);
    float surf_y = base_s.r;
    float snow_d = max(base_s.g, 0.0);
    float canopy_shade = clamp(base_s.b, 0.0, 1.0);
    float slope_mask = clamp(base_s.a, 0.0, 1.0);

    float edge_dist = min(min(uvc.x, 1.0 - uvc.x), min(uvc.y, 1.0 - uvc.y));
    float patch_fade = smoothstep(0.0, 0.22, edge_dist);
    float snow_ok = smoothstep(0.015, 0.06, snow_d) * slope_mask;

    vec4 tr = vec4(0.0);
    if (u_snow_track_enabled > 0.5 && snow_ok > 0.001) {
        vec2 local_xz = patch_local_origin_xz + uvc * u_patch_span_m;
        vec2 tr_uv = (local_xz - u_snow_track_origin_xz) / max(u_snow_track_span_m, 1.0);
        if (tr_uv.x > 0.002 && tr_uv.x < 0.998 && tr_uv.y > 0.002 && tr_uv.y < 0.998) {
            float tr_edge = smoothstep(0.002, 0.03, min(min(tr_uv.x, 1.0 - tr_uv.x), min(tr_uv.y, 1.0 - tr_uv.y)));
            tr = textureLod(u_snow_track_tex, tr_uv, 0.0) * tr_edge;
        }
    }

    float depth_m = min(tr.r, snow_d * 0.94) * snow_ok;
    float rim_m = tr.g * snow_ok;
    float final_y;
    if (snow_d < 0.015 || slope_mask < 0.5) {
        final_y = surf_y;
    } else {
        // Include all quarters sharing this edge before moving the vertex.
        vec2 resolution = vec2(textureSize(u_track_quarters, 0));
        vec2 p = uvc * resolution;
        vec2 hi = floor(p + 0.00005);
        vec2 lo = floor(p - 0.00005);
        if (hi.x != lo.x || hi.y != lo.y) {
            if (textureLod(u_track_quarters, (hi + 0.5) / resolution, 0.0).r < 0.5 ||
                textureLod(u_track_quarters, (lo + 0.5) / resolution, 0.0).r < 0.5 ||
                textureLod(u_track_quarters, (vec2(hi.x, lo.y) + 0.5) / resolution, 0.0).r < 0.5 ||
                textureLod(u_track_quarters, (vec2(lo.x, hi.y) + 0.5) / resolution, 0.0).r < 0.5)
                patch_fade = 0.0;
        }
        final_y = surf_y + (rim_m - depth_m) * patch_fade;
    }

    out_track = vec4(depth_m * patch_fade, rim_m * patch_fade, tr.b, tr.a);
    out_meta = vec4(snow_d, canopy_shade, slope_mask, patch_fade);
    return final_y;
}

float eval_base_surface_y(vec2 uv_p) {
    return sample_base_surface(clamp(uv_p, vec2(0.0), vec2(1.0))).r;
}

void vertex() {
    vec2 patch_center_local_xz = MODEL_MATRIX[3].xz;
    vec2 patch_local_origin_xz = patch_center_local_xz - vec2(u_patch_span_m * 0.5);

    vec4 track_c;
    vec4 meta_c;
    float h_c = eval_deformed_surface_fast(UV, patch_local_origin_xz, track_c, meta_c);

    // Exact derivative of mesh warp f(s) = s * (0.31 + 0.69 * s^2) evaluated at true pre-warp coordinate s = UV2.
    vec2 pre_s = UV2;
    float duv_x = (1.10 / 192.0) * (0.31 + 2.07 * pre_s.x * pre_s.x);
    float duv_z = (1.10 / 192.0) * (0.31 + 2.07 * pre_s.y * pre_s.y);
    vec2 uv_l = clamp(UV + vec2(-duv_x, 0.0), vec2(0.0), vec2(1.0));
    vec2 uv_r = clamp(UV + vec2( duv_x, 0.0), vec2(0.0), vec2(1.0));
    vec2 uv_u = clamp(UV + vec2(0.0, -duv_z), vec2(0.0), vec2(1.0));
    vec2 uv_d = clamp(UV + vec2(0.0,  duv_z), vec2(0.0), vec2(1.0));
    float h_l, h_r, h_u, h_d;
    // Evaluate deformed neighbor heights for all interior vertices so perimeter rims/pits roll off smoothly.
    if (meta_c.w > 0.0001 && u_snow_track_enabled > 0.5) {
        vec4 dummy_t;
        vec4 dummy_m;
        h_l = eval_deformed_surface_fast(uv_l, patch_local_origin_xz, dummy_t, dummy_m);
        h_r = eval_deformed_surface_fast(uv_r, patch_local_origin_xz, dummy_t, dummy_m);
        h_u = eval_deformed_surface_fast(uv_u, patch_local_origin_xz, dummy_t, dummy_m);
        h_d = eval_deformed_surface_fast(uv_d, patch_local_origin_xz, dummy_t, dummy_m);
    } else {
        h_l = eval_base_surface_y(uv_l);
        h_r = eval_base_surface_y(uv_r);
        h_u = eval_base_surface_y(uv_u);
        h_d = eval_base_surface_y(uv_d);
    }

    float span_x = max((uv_r.x - uv_l.x) * u_patch_span_m, 0.005);
    float span_z = max((uv_d.y - uv_u.y) * u_patch_span_m, 0.005);
    float dhdx = (h_r - h_l) / span_x;
    float dhdz = (h_d - h_u) / span_z;
    vec3 world_nrm = normalize(vec3(-dhdx, 1.0, -dhdz));

    vec3 local_vert = vec3(VERTEX.x, h_c, VERTEX.z);
    VERTEX = local_vert;
    NORMAL = world_nrm;

    v_scene_pos_m = (MODEL_MATRIX * vec4(local_vert, 1.0)).xyz;
    v_tri_pos = vec3(u_patch_world_center_xz.x + local_vert.x, h_c, u_patch_world_center_xz.y + local_vert.z);
    v_world_nrm = world_nrm;
    v_track_data = track_c;
    v_snow_meta = meta_c;
}

void fragment() {
    v_snow_glint = 0.0;
    v_mat_specular = 0.5;
    vec2 dwp_dx = dFdx(v_tri_pos.xz);
    vec2 dwp_dy = dFdy(v_tri_pos.xz);
    float pixel_m = max(length(dFdx(v_tri_pos)), length(dFdy(v_tri_pos)));
    float snow_ripple_px_m = mix(min(length(dwp_dx), length(dwp_dy)), max(length(dwp_dx), length(dwp_dy)), 0.30);
    float snow_d = v_snow_meta.x;
    float canopy_shade = v_snow_meta.y;
    float patch_fade = v_snow_meta.w;

    float cam_dist = length(v_scene_pos_m - CAMERA_POSITION_WORLD);
    float snow_fresh = clamp(u_snow_freshness, 0.0, 1.0);
    vec3 wn = normalize(v_world_nrm);

    float frag_d = v_track_data.x;
    float frag_rim = v_track_data.y;
    float frag_sharp = v_track_data.z;
    float frag_posthole = v_track_data.w;
    float raw_d = 0.0;
    float raw_rim = 0.0;
    float bspline_sharp = frag_sharp;
    vec2 tr_uv = (v_scene_pos_m.xz - u_snow_track_origin_xz) / max(u_snow_track_span_m, 1.0);
    bool tr_valid = u_snow_track_enabled > 0.5 && tr_uv.x > 0.002 && tr_uv.x < 0.998 && tr_uv.y > 0.002 && tr_uv.y < 0.998;
    if (tr_valid) {
        vec4 tr_f = sample_track_bspline(tr_uv);
        raw_d = min(tr_f.r, snow_d * 0.94);
        raw_rim = tr_f.g;
        frag_d = mix(frag_d, raw_d * patch_fade, 0.65);
        frag_rim = mix(frag_rim, raw_rim * patch_fade, 0.65);
        bspline_sharp = clamp(tr_f.b, 0.0, 1.0);
        frag_sharp = max(frag_sharp, tr_f.b);
        frag_posthole = max(frag_posthole, tr_f.a);
    }

    float in_pit = smoothstep(0.006, 0.032, frag_d);
    float on_rim = smoothstep(0.004, 0.025, frag_rim) * (1.0 - in_pit * 0.85);
    float in_disturbed = max(in_pit, on_rim);
    float wall_t = smoothstep(0.06, 0.50, 1.0 - wn.y) * max(in_pit, on_rim * 0.5);
    float steep_wall = (1.0 - smoothstep(0.34, 0.78, abs(wn.y))) * max(in_pit, on_rim * 0.65);

    float wall_sharp = clamp(bspline_sharp, 0.0, 1.0);
    float cohesive_t = smoothstep(0.15, 0.55, wall_sharp);
    float fluffy_zone = (1.0 - cohesive_t) * in_disturbed;
    float apron_scuff = smoothstep(0.003, 0.015, max(frag_rim, frag_d)) * cohesive_t * (1.0 - in_pit * 0.45);
    float cohesive_wall_w = clamp(max(steep_wall, wall_t * 0.85) * cohesive_t, 0.0, 1.0);
    float cohesive_rim_w = clamp(on_rim * cohesive_t, 0.0, 1.0);

    float disturbed_w = clamp(max(steep_wall, max(wall_t * 0.85, max(on_rim * 0.85, apron_scuff * 0.60))), 0.0, 1.0);
    float fluffy_amp = mix(0.145, 0.185, wall_t);
    float amp_disturbed = mix(fluffy_amp, mix(0.22, 0.38, disturbed_w), cohesive_t);
    float target_amp = mix(0.10, amp_disturbed, in_disturbed); // [D]

    vec3 pert_wn;
    vec3 det_c;
    float cohesive_grain_w = max(cohesive_wall_w, cohesive_rim_w * 0.88);
    float fine_grain_w = mix(mix(0.46, 0.54, cohesive_grain_w), 0.62, fluffy_zone);
    float wall_micro_w = clamp(0.26 * cohesive_wall_w + 0.22 * cohesive_rim_w + 0.24 * fluffy_zone, 0.0, 0.34);
    float open_snow_w = clamp(1.0 - in_disturbed * 0.85, 0.0, 1.0);
    eval_snow_3d_grain(
        v_tri_pos, wn, u_wind_dir_xz, cam_dist, snow_ripple_px_m,
        target_amp, fine_grain_w, wall_micro_w, open_snow_w,
        pert_wn, det_c);

    float alb_grain_w = mix(1.0, 0.78, fluffy_zone);
    vec3 snow_alb = vec3(0.84, 0.87, 0.91)
                  * (1.0 + (0.040 * det_c.z - 0.020) * alb_grain_w)
                  * (1.0 + (0.030 * det_c.y - 0.015) * alb_grain_w)
                  * (0.988 + 0.024 * det_c.x);
    snow_atlas_grad(albedo_arr, normal_arr, v_tri_pos.xz, dwp_dx, dwp_dy, snow_fresh, snow_alb, pert_wn);
    snow_alb *= 1.0 - 0.042 * steep_wall * cohesive_t * (1.0 - det_c.y) + 0.032 * steep_wall * cohesive_t * det_c.z;
    snow_alb *= 1.0 - 0.032 * cohesive_rim_w * (1.0 - det_c.y) + 0.028 * cohesive_rim_w * det_c.z;
    snow_alb *= 1.0 + 0.028 * apron_scuff * (det_c.z - 0.5);

    vec3 view_dir = normalize(CAMERA_POSITION_WORLD - v_scene_pos_m);
    vec3 sun_dir = normalize(u_sun_dir);
    float snow_glint = eval_snow_sparkle(v_tri_pos, pert_wn, view_dir, sun_dir, snow_fresh, u_sun_direct_frac, cam_dist, pixel_m);

    float r_eff = mix(mix(0.16, 0.26, frag_posthole), 0.36, fluffy_zone);
    float sky_vf = 1.0 - frag_d / sqrt(frag_d * frag_d + r_eff * r_eff);
    float deep_t = smoothstep(0.04, 0.52, frag_d) * (1.0 - sky_vf) * in_pit;
    vec3 cavity_tint = mix(vec3(0.64, 0.75, 0.90), vec3(0.74, 0.85, 0.97), fluffy_zone);
    snow_alb *= mix(vec3(1.0), cavity_tint, deep_t * mix(0.62, 0.58, fluffy_zone));

    float shaft_t = smoothstep(0.34, 0.52, frag_d)
                  * smoothstep(0.32, 0.72, frag_posthole)
                  * cohesive_t
                  * (1.0 - fluffy_zone)
                  * (1.0 - smoothstep(0.12, 0.30, sky_vf))
                  * smoothstep(0.22, 0.78, wn.y)
                  * smoothstep(0.65, 0.98, patch_fade)
                  * in_pit;
    snow_alb *= mix(vec3(1.0), vec3(0.26, 0.30, 0.34), shaft_t);

    float shallow_pack = 1.0 - smoothstep(0.12, 0.18, snow_d);
    float safe_snow_d = max(snow_d, 1e-4);
    float punch_through = smoothstep(safe_snow_d * 0.86, safe_snow_d * 0.94, frag_d) * shallow_pack * (1.0 - wall_t * 0.85);
    if (punch_through > 0.005) {
        snow_alb = mix(snow_alb, vec3(0.11, 0.085, 0.06), punch_through * 0.65);
    }

    snow_alb *= mix(vec3(1.0), vec3(0.58, 0.65, 0.76), canopy_shade * 0.72);

    float mid_ao = mix(0.82, 0.89, fluffy_zone);
    float ao_final = mix(mix(1.0, mid_ao, deep_t), 0.40, shaft_t);

    if (patch_fade < 0.99 && tr_valid && (raw_d > 0.002 || raw_rim > 0.002)) {
        float handoff_w = 1.0 - patch_fade;
        float h_pit = smoothstep(0.003, 0.038, raw_d);
        float h_rim = smoothstep(0.002, 0.020, raw_rim) * (1.0 - h_pit);
        vec2 track_tex_size = max(vec2(textureSize(u_snow_track_tex, 0)), vec2(1.0));
        vec2 h_texel = vec2(4.0) / track_tex_size;
        vec2 hl = textureLod(u_snow_track_tex, clamp(tr_uv + vec2(-h_texel.x, 0.0), vec2(0.002), vec2(0.998)), 0.0).rg;
        vec2 hr = textureLod(u_snow_track_tex, clamp(tr_uv + vec2( h_texel.x, 0.0), vec2(0.002), vec2(0.998)), 0.0).rg;
        vec2 hu = textureLod(u_snow_track_tex, clamp(tr_uv + vec2(0.0, -h_texel.y), vec2(0.002), vec2(0.998)), 0.0).rg;
        vec2 hd = textureLod(u_snow_track_tex, clamp(tr_uv + vec2(0.0,  h_texel.y), vec2(0.002), vec2(0.998)), 0.0).rg;
        float hh_l = hl.g - min(hl.r, snow_d * 0.94);
        float hh_r = hr.g - min(hr.r, snow_d * 0.94);
        float hh_u = hu.g - min(hu.r, snow_d * 0.94);
        float hh_d = hd.g - min(hd.r, snow_d * 0.94);
        float h_step_x = max(u_snow_track_span_m * h_texel.x, 0.05);
        float h_step_z = max(u_snow_track_span_m * h_texel.y, 0.05);
        float h_dhdx = clamp((hh_r - hh_l) / (2.0 * h_step_x), -1.8, 1.8);
        float h_dhdz = clamp((hh_d - hh_u) / (2.0 * h_step_z), -1.8, 1.8);
        vec3 h_raw_pert = vec3(-h_dhdx * 1.25, 0.0, -h_dhdz * 1.25);
        vec3 h_tan_pert = h_raw_pert - pert_wn * dot(h_raw_pert, pert_wn);
        vec3 h_world_nrm = normalize(pert_wn + h_tan_pert);
        float h_nrm_w = clamp(max(h_pit, h_rim * 0.78) * handoff_w, 0.0, 1.0);
        pert_wn = normalize(mix(pert_wn, h_world_nrm, h_nrm_w));

        snow_alb *= mix(vec3(1.0), vec3(0.95, 0.97, 0.995), h_pit * handoff_w * 0.50);
        ao_final = min(ao_final, mix(1.0, 0.91, h_pit * handoff_w));
    }

    float frag_elev_asl = u_asl_datum_m + v_tri_pos.y;
    float wind_pack = clamp(smoothstep(3050.0, 3550.0, frag_elev_asl) * 0.65 + (1.0 - smoothstep(0.65, 0.92, wn.y)) * 0.35, 0.0, 1.0) * (1.0 - canopy_shade * 0.85);
    float open_snow_rgh = mix(0.90, 0.84, clamp(det_c.x, 0.0, 1.0));
    float wind_crust_rgh = mix(0.84, 0.80, clamp(det_c.x, 0.0, 1.0));
    float undisturbed_rgh = mix(open_snow_rgh, wind_crust_rgh, wind_pack);
    float snow_rgh = clamp(mix(undisturbed_rgh, 0.90, wall_t) + 0.05 * apron_scuff - 0.04 * frag_sharp * (1.0 - wall_t) * in_pit, 0.80, 0.95);
    snow_rgh = mix(snow_rgh, clamp(0.84 + 0.06 * det_c.z, 0.82, 0.90), max(cohesive_wall_w * 0.90, cohesive_rim_w * 0.65));
    snow_rgh = mix(snow_rgh, 0.90, fluffy_zone * 0.92);
    float wall_glint = snow_glint * (1.0 - cohesive_wall_w * 0.75) * (1.0 - shaft_t * 0.90) * (1.0 - fluffy_zone * 0.55);
    v_snow_glint = wall_glint;

    NORMAL = normalize((VIEW_MATRIX * vec4(pert_wn, 0.0)).xyz);
    ALBEDO = snow_alb;
    ROUGHNESS = snow_rgh;
    float wind_crust_spec = mix(0.05, 0.08, wind_pack * (0.40 + 0.60 * clamp(det_c.x, 0.0, 1.0)));
    SPECULAR = mix(wind_crust_spec, 0.06, fluffy_zone);
    v_mat_specular = SPECULAR;
    AO = ao_final;
    AO_LIGHT_AFFECT = 0.12;
    vec3 open_backlight = vec3(0.32, 0.42, 0.54) * mix(0.78, 1.0, snow_fresh);
    BACKLIGHT = mix(open_backlight, vec3(0.42, 0.52, 0.64), fluffy_zone) * (1.0 - shaft_t * 0.88);
}

void light() {
    float atten = ATTENUATION;
    if (LIGHT_IS_DIRECTIONAL) {
        atten *= eval_clod_shadow_atten(
            u_clod_shadow_tex, u_clod_shadow_enabled,
            v_scene_pos_m.xz, u_snow_track_origin_xz, u_snow_track_span_m);
        float eff_atten = atten * sample_rockies_cloud_shadow(v_scene_pos_m);
        SPECULAR_LIGHT += LIGHT_COLOR * eff_atten * max(dot(NORMAL, LIGHT), 0.0) * v_snow_glint;
    }
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, atten, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, 0.0, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
