shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, ambient_light_disabled, specular_disabled, fog_disabled;

// Dynamic 0.5 m hydraulic block water mesh (16 m blocks, 1-cell halo -> 34x34 stage/depth, 67x67 bed/ice).
// Vertex attribute contract (packed by DynamicWaterRenderer3D):
//   Top patch (UV2.x >= 0 && UV2.y >= 0):
//     UV2 = control cell index (ij) in [1..32]; UV = cell-local [0..1] (offset = UV - 0.5).
//   Vertical join strip (UV2.x < 0 || UV2.y < 0):
//     abs(UV2) = base cell ij; negative axis flags step direction (+X or +Z);
//     UV.x = lane/t along the shared edge, UV.y = 0 (lower stage) .. 1 (upper stage).

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/water_optics.gdshaderinc"

uniform sampler2D u_depth_tex : hint_depth_texture, repeat_disable, filter_nearest;
uniform sampler2D u_screen_tex : hint_screen_texture, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_water_normal_a : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_water_normal_b : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_water_foam_tex : filter_linear_mipmap_anisotropic, repeat_enable;
// StageVelX and DepthVelZ hold one affine stage/depth plane + velocity component per 0.5 m control.
// BedAndIce holds split registered ground elevation (RG), continuous Prandtl turbulence slope (B),
// and surface ice thickness in meters (A) on the 0.25 m post grid.
uniform sampler2D u_block_stage_velx_tex : filter_nearest, repeat_disable;
uniform sampler2D u_block_depth_velz_tex : filter_nearest, repeat_disable;
uniform sampler2D u_block_bed_ice_tex : filter_linear, repeat_disable;

uniform vec2 u_world_origin_mod_xz = vec2(0.0, 0.0);
uniform float u_normal_scale = 0.22;
uniform float u_refraction_blend = 1.0;
uniform float u_screen_reflection_strength = 1.0;
uniform vec3 u_sun_dir = vec3(0.452, 0.723, 0.522);
uniform vec3 u_sun_color = vec3(1.15, 1.08, 0.96);
uniform vec3 u_sky_zenith = vec3(0.16, 0.36, 0.68);
uniform vec3 u_sky_horizon = vec3(0.55, 0.70, 0.84);
uniform vec3 u_fog_color = vec3(0.52, 0.66, 0.82);
uniform float u_fog_density = 0.00028;

varying vec3 v_scene_pos_m;
varying vec2 v_tex_uv;
varying vec2 v_block_p;
varying float v_fresnel_mix;
varying float v_is_strip;
varying vec3 v_world_nrm;
// Signed depths from the current control only; adjacent films cannot seed dry cells.
varying vec2 v_depths;
varying vec2 v_bed_clearance;
varying float v_exposed_side;
// Fragment-to-light handoff carrying direct sun specular/foam/ice radiance for directional shadow modulation.
varying vec3 v_direct_radiance;

float plane_value(vec3 plane, vec2 offset) {
    return plane.x + dot(plane.yz, offset);
}

ivec2 point_index(ivec2 ij, vec2 offset) {
    return ij * 2 + ivec2(round(offset * 2.0));
}

// All intervals sharing liquid at a post move together. Work relative to
// this control's stage so a wet film thinner than one altitude ULP stays wet.
float registered_surface(ivec2 ij, float stage, float depth, ivec2 post, vec2 self_slope, out vec2 out_comp_slope) {
    vec2 parts = texelFetch(u_block_bed_ice_tex, post, 0).rg;
    float surface_to_ground = stage - (parts.x + parts.y);
    ivec2 opposite = post - ij;
    float highest = -depth;
    float stitched_top_rel = 0.0;
    out_comp_slope = self_slope;
    if (depth > 0.0 && any(notEqual(ij, opposite))) {
        ivec2 neighbor[3];
        neighbor[0] = opposite;
        neighbor[1] = ivec2(opposite.x, ij.y);
        neighbor[2] = ivec2(ij.x, opposite.y);
        int count = all(notEqual(ij, opposite)) ? 3 : 1;
        vec3 tops = vec3(0.0);
        vec3 floors = vec3(0.0);
        vec2 nb_slopes[3];
        for (int i = 0; i < count; i++) {
            ivec2 k = neighbor[i];
            vec2 delta = vec2(post) * 0.5 - vec2(k);
            vec3 nb_stage = texelFetch(u_block_stage_velx_tex, k, 0).xyz;
            nb_slopes[i] = nb_stage.yz;
            tops[i] = plane_value(nb_stage, delta) - stage;
            floors[i] = tops[i] - plane_value(texelFetch(u_block_depth_velz_tex, k, 0).xyz, delta);
        }
        float low = -depth;
        float high = 0.0;
        for (int pass_i = 0; pass_i < count; pass_i++) {
            for (int i = 0; i < count; i++) {
                if (floors[i] < tops[i] && floors[i] < high && tops[i] > low) {
                    low = min(low, floors[i]);
                    high = max(high, tops[i]);
                    highest = max(highest, floors[i]);
                }
            }
        }
        float sum_top_rel = 0.0;
        vec2 sum_slope = self_slope;
        float comp_count = 1.0;
        for (int i = 0; i < count; i++) {
            if (floors[i] < tops[i] && floors[i] < high && tops[i] > low) {
                sum_top_rel += tops[i];
                sum_slope += nb_slopes[i];
                comp_count += 1.0;
            }
        }
        stitched_top_rel = max(sum_top_rel / comp_count, highest);
        out_comp_slope = sum_slope / comp_count;
    }
    return stage + (stitched_top_rel - max(0.0, surface_to_ground + highest));
}

void vertex() {
    ivec2 ij = ivec2(round(abs(UV2)));
    vec4 stage = texelFetch(u_block_stage_velx_tex, ij, 0);
    vec4 depth = texelFetch(u_block_depth_velz_tex, ij, 0);
    vec2 offset = UV - 0.5;
    bool strip = UV2.x < 0.0 || UV2.y < 0.0;
    if (strip) {
        vec2 axis = UV2.x < 0.0 ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
        vec2 tangent = axis.yx;
        ivec2 neighbor = ij + ivec2(axis);
        vec4 other = texelFetch(u_block_stage_velx_tex, neighbor, 0);
        vec4 other_depth = texelFetch(u_block_depth_velz_tex, neighbor, 0);
        float lane = UV.x < 0.5 ? 0.0 : 0.5;
        vec2 left = (axis - tangent) * 0.5 + lane * tangent;
        vec2 right = left + tangent * 0.5;
        vec2 d0 = vec2(plane_value(depth.xyz, left), plane_value(other_depth.xyz, left - axis));
        vec2 d1 = vec2(plane_value(depth.xyz, right), plane_value(other_depth.xyz, right - axis));
        ivec2 h0 = point_index(ij, left), h1 = point_index(ij, right);
        vec2 strip_slope_unused;
        float a0 = registered_surface(ij, plane_value(stage.xyz, left), d0.x, h0, stage.yz, strip_slope_unused);
        float b0 = registered_surface(neighbor, plane_value(other.xyz, left - axis), d0.y, h0, other.yz, strip_slope_unused);
        float a1 = registered_surface(ij, plane_value(stage.xyz, right), d1.x, h1, stage.yz, strip_slope_unused);
        float b1 = registered_surface(neighbor, plane_value(other.xyz, right - axis), d1.y, h1, other.yz, strip_slope_unused);
        float delta0 = a0 - b0, delta1 = a1 - b1;
        float t = (UV.x - lane) * 2.0;
        bool split = t == 0.5 && delta0 * delta1 < 0.0;
        if (split) t = delta0 / (delta0 - delta1);
        offset = mix(left, right, t);
        float a = mix(a0, a1, t);
        float b = split ? a : mix(b0, b1, t);
        v_depths = mix(d0, d1, t);
        VERTEX.y = mix(min(a, b), max(a, b), UV.y);
        v_bed_clearance = v_depths + (vec2(VERTEX.y) - vec2(a, b));
        VERTEX.xz = (vec2(ij) - 0.5 + offset) * 0.5;
        vec3 to_eye = CAMERA_POSITION_WORLD - (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
        float step_m = abs(a - b);
        v_exposed_side = (step_m > 0.0015) ? ((a - b) * dot(to_eye.xz, axis)) : 0.0;
        float side_sign = (a >= b) ? 1.0 : -1.0;
        NORMAL = (step_m > 0.0015) ? normalize(vec3(axis.x * side_sign, 0.55, axis.y * side_sign)) : vec3(0.0, 1.0, 0.0);
        v_block_p = vec2(ij) + offset;
        v_fresnel_mix = 1.0 - smoothstep(0.0015, 0.06, step_m);
        v_is_strip = 1.0;
    } else {
        v_exposed_side = 1.0;
        float d = plane_value(depth.xyz, offset);
        float top = plane_value(stage.xyz, offset);
        vec2 comp_slope;
        VERTEX.y = registered_surface(ij, top, d, point_index(ij, offset), stage.yz, comp_slope);
        NORMAL = normalize(vec3(-2.0 * comp_slope.x, 1.0, -2.0 * comp_slope.y));
        v_bed_clearance = vec2(d);
        v_depths = vec2(d);
        v_block_p = vec2(ij) + offset;
        v_fresnel_mix = 1.0;
        v_is_strip = 0.0;
    }
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    vec2 bed_ice_size = vec2(textureSize(u_block_bed_ice_tex, 0));
    v_tex_uv = (VERTEX.xz * 4.0 + 1.5) / bed_ice_size;
    v_world_nrm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
    // Evaluate 4-tap continuous control interpolation and screen-space derivatives before conditional discard.
    ivec2 max_cell = textureSize(u_block_stage_velx_tex, 0) - ivec2(1);
    vec2 p_clamped = clamp(v_block_p, vec2(0.5), vec2(max_cell) - vec2(0.5));
    ivec2 q00 = clamp(ivec2(floor(p_clamped)), ivec2(0), max_cell - ivec2(1));
    vec2 f = clamp(p_clamped - vec2(q00), vec2(0.0), vec2(1.0));
    vec4 bil = vec4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y);

    ivec2 k00 = q00;
    ivec2 k10 = q00 + ivec2(1, 0);
    ivec2 k01 = q00 + ivec2(0, 1);
    ivec2 k11 = q00 + ivec2(1, 1);
    vec4 s00 = texelFetch(u_block_stage_velx_tex, k00, 0); vec4 d00 = texelFetch(u_block_depth_velz_tex, k00, 0);
    vec4 s10 = texelFetch(u_block_stage_velx_tex, k10, 0); vec4 d10 = texelFetch(u_block_depth_velz_tex, k10, 0);
    vec4 s01 = texelFetch(u_block_stage_velx_tex, k01, 0); vec4 d01 = texelFetch(u_block_depth_velz_tex, k01, 0);
    vec4 s11 = texelFetch(u_block_stage_velx_tex, k11, 0); vec4 d11 = texelFetch(u_block_depth_velz_tex, k11, 0);

    vec2 off00 = p_clamped - vec2(k00);
    vec2 off10 = p_clamped - vec2(k10);
    vec2 off01 = p_clamped - vec2(k01);
    vec2 off11 = p_clamped - vec2(k11);
    vec4 h_pos = max(vec4(
        plane_value(d00.xyz, off00),
        plane_value(d10.xyz, off10),
        plane_value(d01.xyz, off01),
        plane_value(d11.xyz, off11)), vec4(0.0));
    vec4 tops = vec4(
        plane_value(s00.xyz, off00),
        plane_value(s10.xyz, off10),
        plane_value(s01.xyz, off01),
        plane_value(s11.xyz, off11));

    float interp_depth = dot(bil, h_pos);
    vec4 wet_ind = vec4(greaterThan(h_pos, vec4(0.0)));
    float wet_cov = dot(bil, wet_ind);

    vec4 ref_score = bil * wet_ind + h_pos * 1e-4;
    float ref_top = tops.x;
    float ref_h = h_pos.x;
    vec2 ref_vel = vec2(s00.w, d00.w);
    vec2 ref_slope = s00.yz;
    float best_s = ref_score.x;
    if (ref_score.y > best_s) { best_s = ref_score.y; ref_top = tops.y; ref_h = h_pos.y; ref_vel = vec2(s10.w, d10.w); ref_slope = s10.yz; }
    if (ref_score.z > best_s) { best_s = ref_score.z; ref_top = tops.z; ref_h = h_pos.z; ref_vel = vec2(s01.w, d01.w); ref_slope = s01.yz; }
    if (ref_score.w > best_s) { best_s = ref_score.w; ref_top = tops.w; ref_h = h_pos.w; ref_vel = vec2(s11.w, d11.w); ref_slope = s11.yz; }

    vec4 ov = min(vec4(ref_top), tops) - max(vec4(ref_top - ref_h), tops - h_pos);
    vec4 w_k = bil * h_pos * vec4(greaterThan(ov, vec4(0.0)));
    float sum_w = dot(w_k, vec4(1.0));
    float inv_w = sum_w > 1e-6 ? (1.0 / sum_w) : 0.0;
    vec2 vel = sum_w > 1e-6
        ? (vec2(s00.w, d00.w) * w_k.x + vec2(s10.w, d10.w) * w_k.y + vec2(s01.w, d01.w) * w_k.z + vec2(s11.w, d11.w) * w_k.w) * inv_w
        : ref_vel;
    float flow_depth = sum_w > 1e-6 ? dot(w_k, h_pos) * inv_w : max(interp_depth, 0.0);
    vec2 slope_interp = sum_w > 1e-6
        ? (s00.yz * w_k.x + s10.yz * w_k.y + s01.yz * w_k.z + s11.yz * w_k.w) * inv_w
        : ref_slope;

    bool base_is_far;
    vec3 base_segment = reconstruct_scene_view_pos(u_depth_tex, SCREEN_UV, INV_PROJECTION_MATRIX, base_is_far) - VERTEX;
    float base_thickness = base_segment.z < 0.0 ? length(base_segment) : 0.0;
    vec2 wp = v_scene_pos_m.xz + u_world_origin_mod_xz;
    vec2 dwp_dx = dFdx(wp);
    vec2 dwp_dy = dFdy(wp);
    vec2 dvel_dx = dFdx(vel);
    vec2 dvel_dy = dFdy(vel);
    vec2 dtex_dx = dFdx(v_tex_uv);
    vec2 dtex_dy = dFdy(v_tex_uv);
    vec2 ice_warp_m = vec2(
        water_vnoise2(wp, 1.6, vec2(3.1, 7.4)) - 0.5,
        water_vnoise2(wp, 1.6, vec2(9.2, 2.7)) - 0.5) * 0.24
      + vec2(
        water_vnoise2(wp, 4.2, vec2(5.7, 1.3)) - 0.5,
        water_vnoise2(wp, 4.2, vec2(2.4, 8.6)) - 0.5) * 0.10;
    // Maximum warp is 0.17 m per axis, within the 0.25 m halo.
    vec2 bed_ice_span_m = vec2(textureSize(u_block_bed_ice_tex, 0)) * 0.25;
    vec2 ice_uv = v_tex_uv + ice_warp_m / bed_ice_span_m;
    vec2 dice_dx = dFdx(ice_uv);
    vec2 dice_dy = dFdy(ice_uv);

    if (min(v_depths.x, v_depths.y) <= 0.0 || min(v_bed_clearance.x, v_bed_clearance.y) <= 0.0 || v_exposed_side <= 0.0) {
        discard;
    }

    vec4 bed_ice_sample = textureGrad(u_block_bed_ice_tex, ice_uv, dice_dx, dice_dy);
    float wake_slope = max(textureGrad(u_block_bed_ice_tex, v_tex_uv, dtex_dx, dtex_dy).b, 0.0);
    // Physically feathered capillary waterline with derivative-free bank micro-noise (+-0.003 m).
    float bank_noise = (water_vnoise2(wp, 3.4, vec2(1.7, 5.3)) * 0.62
                      + water_vnoise2(wp, 8.6, vec2(7.1, 2.9)) * 0.38 - 0.5) * 0.006;
    // Smooth wet/dry cell-edge taper (0.50 at shared edge -> 0.0 outside) with gentle organic wobble [D].
    float wet_edge_w = smoothstep(0.50, 0.90, wet_cov + bank_noise * 13.0);
    float frag_depth = interp_depth;
    float meniscus_frag_depth = frag_depth * wet_edge_w;
    float depth_aer_gate = smoothstep(0.015, 0.065, flow_depth);
    float froude = length(vel) / sqrt(9.80665 * max(flow_depth, 1e-5));
    float froude_aer = froude * depth_aer_gate;
    float turb = clamp(wake_slope, 0.0, 1.0);
    float frag_edge = smoothstep(0.004, 0.045, meniscus_frag_depth);
    float frag_ice = max(bed_ice_sample.a, 0.0);
    float shore_alpha = smoothstep(0.0005, 0.020, frag_depth + bank_noise) * wet_edge_w;

    // Organic crystalline scallop on thin ice rims (+-0.008 m).
    float ice_scallop = (water_vnoise2(wp, 2.2, vec2(0.0)) * 0.55
        + water_vnoise2(wp, 5.8, vec2(0.0)) * 0.30
        + water_vnoise2(wp, 13.5, vec2(0.0)) * 0.15 - 0.5) * 0.016;
    float ice_eff = max(frag_ice + (frag_ice > 0.002 ? ice_scallop : 0.0), 0.0);
    float ice_glaze = smoothstep(0.006, 0.035, ice_eff);
    float ice_frost = smoothstep(0.085, 0.220, ice_eff);
    float ice_solid_t = smoothstep(0.24, 0.34, ice_eff);

    float speed_mps = length(vel);
    vec3 strip_nrm = dot(v_world_nrm, v_world_nrm) > 1e-6 ? normalize(v_world_nrm) : vec3(0.0, 1.0, 0.0);
    vec3 top_nrm = normalize((MODEL_MATRIX * vec4(vec3(-2.0 * slope_interp.x, 1.0, -2.0 * slope_interp.y), 0.0)).xyz);
    vec3 geom_world_nrm = v_is_strip > 0.5 ? strip_nrm : top_nrm;
    float cam_d = length(v_scene_pos_m - CAMERA_POSITION_WORLD);
    float dist_fade = mix(1.0, 0.25, smoothstep(32.0, 160.0, cam_d));
    float water_px_m = max(length(dwp_dx), length(dwp_dy));

    vec2 na, nb;
    vec4 fc, fc_fine;
    water_advection(u_water_normal_a, u_water_normal_b, u_water_foam_tex,
        wp, dwp_dx, dwp_dy, vel, dvel_dx, dvel_dy, na, nb, fc, fc_fine);
    na *= (1.0 - smoothstep(0.08, 0.35, water_px_m));
    nb *= (1.0 - smoothstep(0.025, 0.14, water_px_m));

    float rapid_gain = 1.0 + clamp(froude * 0.55 + turb * 0.45, 0.0, 1.35);
    vec2 wave_nrm_xy = (na * 0.62 + nb * 0.46) * rapid_gain;
    float nrm_strength = u_normal_scale * mix(0.65, 1.35, clamp(froude / 1.35 + turb * 0.3, 0.0, 1.0)) * dist_fade;
    nrm_strength = length(vec2(nrm_strength, wake_slope * dist_fade));
    float eff_nrm_amp = nrm_strength * rapid_gain;
    float ripple_aa_var = smoothstep(0.008, 0.25, water_px_m) * (eff_nrm_amp * eff_nrm_amp * 2.4);
    vec3 world_nrm = normalize(geom_world_nrm + vec3(wave_nrm_xy.x, 0.0, wave_nrm_xy.y) * nrm_strength);
    world_nrm.y = max(world_nrm.y, 0.72);
    world_nrm = normalize(world_nrm);
    vec3 view_nrm = normalize((VIEW_MATRIX * vec4(world_nrm, 0.0)).xyz);
    vec3 base_view_nrm = normalize((VIEW_MATRIX * vec4(geom_world_nrm, 0.0)).xyz);

    vec2 refracted_uv;
    vec3 bed_segment;
    bool bed_is_far;
    float shore_refract_blend = u_refraction_blend * smoothstep(0.008, 0.07, base_thickness);
    water_transmission_path(u_depth_tex, shore_refract_blend, SCREEN_UV, VERTEX, view_nrm,
        base_view_nrm,
        base_segment, base_is_far, PROJECTION_MATRIX, INV_PROJECTION_MATRIX,
        refracted_uv, bed_segment, bed_is_far);
    float optical_depth = length(bed_segment);
    float silt_t = clamp(speed_mps * 0.16 + clamp(froude_aer - 0.45, 0.0, 1.0) * 0.16, 0.0, 0.45);
    float shallow_blur_gate = smoothstep(0.06, 0.35, optical_depth);
    float screen_mip = clamp(optical_depth * 0.28 + silt_t * 1.1 * shallow_blur_gate, 0.0, 2.0);
    if (water_refraction_has_fg_occluder(u_depth_tex, refracted_uv, -VERTEX.z, INV_PROJECTION_MATRIX, VIEWPORT_SIZE)) {
        refracted_uv = SCREEN_UV;
        bed_segment = base_segment;
        bed_is_far = base_is_far;
        optical_depth = length(bed_segment);
        screen_mip = 0.0;
    }
    vec3 screen_col = textureLod(u_screen_tex, refracted_uv, screen_mip).rgb;

    vec3 view_dir_w = normalize(v_scene_pos_m - CAMERA_POSITION_WORLD);
    vec3 sun_dir = normalize(u_sun_dir);
    float cloud_sh = sample_rockies_cloud_shadow(v_scene_pos_m);
    float sun_vis = smoothstep(-0.02, 0.08, sun_dir.y) * cloud_sh;
    float fog_f = clamp(1.0 - exp(-cam_d * u_fog_density), 0.0, 1.0);
    float immersed_height = water_immersed_height_m(view_dir_w, bed_segment, bed_is_far, geom_world_nrm, INV_VIEW_MATRIX);

    float lace_web = clamp(fc.r * 0.62 + fc_fine.r * 0.38, 0.0, 1.0);
    float micro_bubbles = clamp(fc.g * 0.52 + fc_fine.g * 0.48, 0.0, 1.0);
    float cloud_breakup = fc.a;
    float froth_pat = lace_web * 0.52 + micro_bubbles * 0.20 + cloud_breakup * 0.38;

    float turb_depth_gate = smoothstep(0.02, 0.09, immersed_height);
    float lace_streak = smoothstep(0.32, 0.82, froth_pat * 0.78 + lace_web * 0.34);
    float riffle_foam = smoothstep(0.45, 0.95, froude_aer) * smoothstep(0.36, 0.86, froth_pat + 0.08 * lace_web) * 0.46;
    float rapid_foam = smoothstep(0.75, 1.35, froude_aer) * lace_streak * 0.88;
    float turb_foam = smoothstep(0.18, 0.65, turb) * lace_streak * turb_depth_gate * 0.78;
    float foam_raw = max(max(riffle_foam, rapid_foam), turb_foam);
    float foam_depth_gate = smoothstep(0.025, 0.075, meniscus_frag_depth) * smoothstep(0.28, 0.78, frag_edge);
    float foam_mask = clamp(foam_raw * foam_depth_gate, 0.0, 0.85) * (1.0 - smoothstep(0.015, 0.055, ice_eff));
    float aeration_mask = clamp(
        (smoothstep(0.16, 0.62, turb) * turb_depth_gate * 0.78 + smoothstep(0.42, 1.05, froude_aer) * (0.45 + 0.55 * cloud_breakup) * 0.65) * foam_depth_gate,
        0.0, 0.85);

    float fresnel_mix = clamp(v_fresnel_mix, 0.0, 1.0);
    float ndv = clamp(dot(world_nrm, -view_dir_w), 0.0, 1.0);
    float fresnel = mix(WATER_MEAN_FRESNEL, water_fresnel(ndv), fresnel_mix);

    // Lightweight SSR reflection march for calm pools and stream eddies (115..165 m fade).
    vec3 ssr_col = vec3(0.0);
    float ssr_hit = 0.0;
    float ssr_dist_fade = 1.0 - smoothstep(115.0, 165.0, cam_d);
    float ssr_weight = fresnel_mix * u_screen_reflection_strength * ssr_dist_fade;
    if (ssr_weight > 0.0 && fresnel > 0.0) {
        vec3 v_dir = normalize(VERTEX);
        vec3 ssr_nrm = normalize(mix(view_nrm, base_view_nrm, smoothstep(0.02, 0.14, water_px_m) * 0.65));
        vec3 v_refl = reflect(v_dir, ssr_nrm);
        float refl_lod = clamp(froude * 0.85 + turb, 0.0, 1.5);
        float march_t = 0.05;
        float prev_t = 0.0;
        for (int step_i = 0; step_i < 22; step_i++) {
            vec3 p_view = VERTEX + v_refl * march_t;
            if (p_view.z > -0.15) break;
            vec4 p_clip = PROJECTION_MATRIX * vec4(p_view, 1.0);
            if (p_clip.w <= 0.05) break;
            vec2 p_uv = (p_clip.xy / p_clip.w) * 0.5 + 0.5;
            if (p_uv.x < 0.005 || p_uv.x > 0.995 || p_uv.y < 0.005 || p_uv.y > 0.995) break;
            bool step_far;
            float s_dist = sample_scene_view_depth_m(u_depth_tex, p_uv, INV_PROJECTION_MATRIX, step_far);
            float r_dist = -p_view.z;
            float dz = r_dist - s_dist;
            float step_span = march_t - prev_t;
            if (dz > 0.0) {
                float lo = prev_t;
                float hi = march_t;
                vec2 hit_uv = p_uv;
                for (int ref_i = 0; ref_i < 5; ref_i++) {
                    float mid = 0.5 * (lo + hi);
                    vec3 mv = VERTEX + v_refl * mid;
                    vec4 mc = PROJECTION_MATRIX * vec4(mv, 1.0);
                    vec2 muv = clamp((mc.xy / max(mc.w, 1e-5)) * 0.5 + 0.5, vec2(0.002), vec2(0.998));
                    bool mid_far;
                    float mdz = (-mv.z) - sample_scene_view_depth_m(u_depth_tex, muv, INV_PROJECTION_MATRIX, mid_far);
                    if (mdz > 0.0) { hi = mid; hit_uv = muv; } else { lo = mid; }
                }
                bool gap_far;
                float gap = -(VERTEX.z + v_refl.z * hi) - sample_scene_view_depth_m(u_depth_tex, hit_uv, INV_PROJECTION_MATRIX, gap_far);
                if (gap > 0.10 + step_span * 0.10) break;
                float edge_fade = smoothstep(0.005, 0.08, hit_uv.x) * (1.0 - smoothstep(0.92, 0.995, hit_uv.x))
                                * smoothstep(0.005, 0.08, hit_uv.y) * (1.0 - smoothstep(0.92, 0.995, hit_uv.y));
                ssr_col = textureLod(u_screen_tex, hit_uv, refl_lod).rgb;
                ssr_hit = edge_fade * ssr_weight;
                break;
            }
            prev_t = march_t;
            march_t += 0.07 + march_t * 0.39;
        }
        if (ssr_hit == 0.0 && v_refl.z < -0.001) {
            vec4 far_clip = PROJECTION_MATRIX * vec4(v_refl, 0.0);
            vec2 sky_uv = far_clip.xy / far_clip.w * 0.5 + 0.5;
            if (all(greaterThan(sky_uv, vec2(0.0))) && all(lessThan(sky_uv, vec2(1.0)))) {
                bool sky_is_far;
                sample_scene_view_depth_m(u_depth_tex, sky_uv, INV_PROJECTION_MATRIX, sky_is_far);
                if (sky_is_far) {
                    float sky_ray_w = smoothstep(0.0, 0.06, -v_refl.z);
                    ssr_col = textureLod(u_screen_tex, sky_uv, refl_lod).rgb;
                    ssr_hit = ssr_weight * sky_ray_w;
                }
            }
        }
    }

    vec3 ice_background;
    vec3 final_col;
    vec3 direct_radiance;
    eval_water_optical_shading(
        screen_col, meniscus_frag_depth, base_thickness, optical_depth, immersed_height, bed_is_far, silt_t, aeration_mask, foam_mask,
        froude, fresnel_mix, ripple_aa_var, fresnel, world_nrm, view_dir_w, sun_dir, sun_vis,
        u_sun_color, u_sky_horizon, u_sky_zenith, u_fog_color, fog_f,
        ssr_col, ssr_hit, ice_background, final_col, direct_radiance);

    direct_radiance += eval_water_caustics(
        u_water_normal_a, u_water_normal_b, wp, bed_segment, bed_is_far, INV_VIEW_MATRIX,
        immersed_height, optical_depth, silt_t, fresnel, foam_mask, fresnel_mix,
        cam_d, water_px_m, screen_col, u_fog_color, fog_f, sun_dir, sun_vis, u_sun_color);

    apply_water_ice_cover(
        wp, ice_glaze, ice_frost, ice_solid_t, meniscus_frag_depth, frag_edge, cam_d,
        geom_world_nrm, view_dir_w, sun_dir, sun_vis,
        u_sun_color, u_sky_horizon, u_sky_zenith, u_fog_color, fog_f,
        ice_background, final_col, direct_radiance);

    v_direct_radiance = direct_radiance;
    float thick_alpha = smoothstep(0.000, 0.012, base_thickness + bank_noise);
    float water_alpha = clamp(shore_alpha * thick_alpha, 0.0, 1.0);
    EMISSION = final_col;
    ALBEDO = vec3(1.0);
    SPECULAR = 0.0;
    ALPHA = water_alpha;
}

void light() {
    if (LIGHT_IS_DIRECTIONAL) {
        DIFFUSE_LIGHT += v_direct_radiance * ATTENUATION;
    }
}
