shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, ambient_light_disabled, specular_disabled, fog_disabled;

// Outer hydrology river/lake water mesh (feathers cleanly around the inner DynamicWaterRenderer3D mask).
// Vertex attributes: CUSTOM0 = (depth_m, speed_mps, froude, shore_edge_alpha), UV2 = surface flow velocity XZ (m/s).

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/water_optics.gdshaderinc"

uniform sampler2D u_depth_tex : hint_depth_texture, repeat_disable, filter_nearest;
uniform sampler2D u_screen_tex : hint_screen_texture, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_water_normal_a : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_water_normal_b : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_water_foam_tex : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_dyn_mask_tex : filter_linear, repeat_disable;
// Physical 2D surface-ice thickness clipmap (meters, Rf format) sampled from TerrainField.SampleSurfaceIceMeters.
uniform sampler2D u_surface_ice_tex : filter_linear, repeat_disable;
uniform vec2 u_surface_ice_origin_xz = vec2(0.0, 0.0);
uniform float u_surface_ice_span_m = 512.0;
uniform float u_surface_ice_enabled = 0.0;

uniform vec2 u_world_origin_mod_xz = vec2(0.0, 0.0);
uniform vec2 u_dyn_mask_origin_xz = vec2(0.0, 0.0);
uniform float u_dyn_mask_span_m = 512.0;
uniform float u_normal_scale = 0.24;
uniform float u_refraction_blend = 1.0;
uniform float u_screen_reflection_strength = 0.64;
uniform vec3 u_sun_dir = vec3(0.452, 0.723, 0.522);
uniform vec3 u_sun_color = vec3(1.15, 1.08, 0.96);
uniform vec3 u_sky_zenith = vec3(0.16, 0.36, 0.68);
uniform vec3 u_sky_horizon = vec3(0.55, 0.70, 0.84);
uniform vec3 u_fog_color = vec3(0.52, 0.66, 0.82);
uniform float u_fog_density = 0.00028;
uniform float u_water_snow_cover = 0.0;
uniform float u_water_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;

varying vec3 v_scene_pos_m;
varying vec4 v_water_data;
varying vec2 v_vel_xz;
varying vec3 v_world_nrm;
// Fragment-to-light handoff carrying direct sun specular/foam/ice radiance for directional shadow modulation.
varying vec3 v_direct_radiance;

void vertex() {
    vec3 scene_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float depth_m = max(CUSTOM0.r, 0.0);
    float speed_mps = max(CUSTOM0.g, 0.0);
    float edge_a = clamp(CUSTOM0.a, 0.0, 1.0);

    // Gentle wind-swell heave strictly on calm open lakes using exact 200 m periodic wave numbers
    // so phase never jumps across floating-origin rebases or 200 m modulo wraps.
    float calm_w = 1.0 - smoothstep(0.06, 0.32, speed_mps);
    float open_w = smoothstep(0.18, 0.85, depth_m) * edge_a * calm_w;
    vec2 heave_xz = scene_pos.xz + u_world_origin_mod_xz;
    const float k_base = TAU / WATER_WRAP_PERIOD_M;
    float heave = (sin(heave_xz.x * (26.0 * k_base) + heave_xz.y * (18.0 * k_base) + u_water_motion.w * 1.65)
                 + cos(heave_xz.x * (-20.0 * k_base) + heave_xz.y * (34.0 * k_base) - u_water_motion.w * 1.95))
                 * 0.012 * open_w;
    VERTEX.y += heave;

    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_water_data = CUSTOM0;
    v_vel_xz = UV2;
    v_world_nrm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
    // Evaluate screen-space derivatives at top level before any branch or conditional discard.
    vec2 wp = v_scene_pos_m.xz + u_world_origin_mod_xz;
    vec2 dwp_dx = dFdx(wp);
    vec2 dwp_dy = dFdy(wp);
    vec2 vel = v_vel_xz;
    vec2 dvel_dx = dFdx(vel);
    vec2 dvel_dy = dFdy(vel);
    vec2 dyn_uv = (v_scene_pos_m.xz - u_dyn_mask_origin_xz) / max(u_dyn_mask_span_m, 1.0);
    bool base_is_far;
    vec3 base_segment = reconstruct_scene_view_pos(u_depth_tex, SCREEN_UV, INV_PROJECTION_MATRIX, base_is_far) - VERTEX;
    float base_thickness = base_segment.z < 0.0 ? length(base_segment) : 0.0;

    // Softly feather DynamicWaterRenderer3D -> HydrologyWater transition (derivative-free textureLod in branch).
    float dyn_keep = 1.0;
    if (dyn_uv.x > 0.0 && dyn_uv.x < 1.0 && dyn_uv.y > 0.0 && dyn_uv.y < 1.0) {
        float dyn_mask = textureLod(u_dyn_mask_tex, dyn_uv, 0.0).r;
        float seam_jitter = water_vnoise2(wp, 0.35, vec2(0.0)) - 0.5;
        dyn_keep = 1.0 - smoothstep(0.35, 0.85, dyn_mask + seam_jitter * 0.12);
        if (dyn_keep < 0.01) {
            discard;
        }
    }

    float frag_depth = max(v_water_data.r, 0.0);
    float speed_mps = max(v_water_data.g, 0.0);
    float froude = max(v_water_data.b, 0.0);
    float frag_edge = clamp(v_water_data.a, 0.0, 1.0);
    if (frag_depth <= 0.0005 || base_thickness <= 0.0002) {
        discard;
    }

    // Physically feathered capillary waterline with derivative-free bank micro-noise (+-0.003 m).
    float bank_noise = (water_vnoise2(wp, 3.4, vec2(1.7, 5.3)) * 0.62
                      + water_vnoise2(wp, 8.6, vec2(7.1, 2.9)) * 0.38 - 0.5) * 0.006;
    float depth_fade = smoothstep(0.0005, 0.008, frag_depth + bank_noise);
    float shore_alpha = depth_fade * smoothstep(0.001, 0.016, frag_edge);
    if (shore_alpha < 0.005) {
        discard;
    }

    vec3 geom_world_nrm = normalize(v_world_nrm);
    float cam_d = length(v_scene_pos_m - CAMERA_POSITION_WORLD);
    float dist_fade = mix(1.0, 0.25, smoothstep(32.0, 160.0, cam_d));
    float water_px_m = max(length(dwp_dx), length(dwp_dy));

    vec2 na, nb;
    vec4 fc, fc_fine;
    water_advection(u_water_normal_a, u_water_normal_b, u_water_foam_tex,
        wp, dwp_dx, dwp_dy, vel, dvel_dx, dvel_dy, na, nb, fc, fc_fine);
    na *= (1.0 - smoothstep(0.08, 0.35, water_px_m));
    nb *= (1.0 - smoothstep(0.025, 0.14, water_px_m));

    float rapid_gain = 1.0 + clamp(froude * 0.55, 0.0, 1.35);
    vec2 wave_nrm_xy = (na * 0.62 + nb * 0.46) * rapid_gain;
    float nrm_strength = u_normal_scale * mix(0.65, 1.35, clamp(froude / 1.35, 0.0, 1.0)) * dist_fade;
    float eff_nrm_amp = nrm_strength * rapid_gain;
    float ripple_aa_var = smoothstep(0.008, 0.25, water_px_m) * (eff_nrm_amp * eff_nrm_amp * 2.4);
    vec3 world_nrm = normalize(geom_world_nrm + vec3(wave_nrm_xy.x, 0.0, wave_nrm_xy.y) * nrm_strength);
    world_nrm.y = max(world_nrm.y, 0.72);
    world_nrm = normalize(world_nrm);
    vec3 view_nrm = normalize((VIEW_MATRIX * vec4(world_nrm, 0.0)).xyz);
    vec3 base_view_nrm = normalize((VIEW_MATRIX * vec4(geom_world_nrm, 0.0)).xyz);

    float lace_web = clamp(fc.r * 0.62 + fc_fine.r * 0.38, 0.0, 1.0);
    float micro_bubbles = clamp(fc.g * 0.52 + fc_fine.g * 0.48, 0.0, 1.0);
    float cloud_breakup = fc.a;
    float froth_pat = lace_web * 0.52 + micro_bubbles * 0.20 + cloud_breakup * 0.38;

    float depth_aer_gate = smoothstep(0.015, 0.065, frag_depth);
    float froude_aer = froude * depth_aer_gate;
    float lace_streak = smoothstep(0.32, 0.82, froth_pat * 0.78 + lace_web * 0.34);
    float riffle_foam = smoothstep(0.45, 0.95, froude_aer) * smoothstep(0.36, 0.86, froth_pat + 0.08 * lace_web) * 0.46;
    float rapid_foam = smoothstep(0.75, 1.35, froude_aer) * lace_streak * 0.88;
    float foam_depth_gate = smoothstep(0.025, 0.075, frag_depth) * smoothstep(0.28, 0.78, frag_edge);
    float foam_mask = clamp(max(riffle_foam, rapid_foam) * foam_depth_gate, 0.0, 0.85);
    float aeration_mask = clamp(
        smoothstep(0.42, 1.05, froude_aer) * (0.45 + 0.55 * cloud_breakup) * 0.65 * foam_depth_gate,
        0.0, 0.85);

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

    float ndv = clamp(dot(world_nrm, -view_dir_w), 0.0, 1.0);
    float fresnel = water_fresnel(ndv);

    // Lightweight SSR reflection march for calm lakes and rivers.
    vec3 ssr_col = vec3(0.0);
    float ssr_hit = 0.0;
    float dist_atten = 1.0 - smoothstep(140.0, 420.0, cam_d);
    float ssr_weight = u_screen_reflection_strength * (1.0 - smoothstep(0.36, 0.95, froude)) * (1.0 - foam_mask);
    if (ssr_weight > 0.04 && fresnel > 0.04 && cam_d < 420.0) {
        vec3 v_dir = normalize(VERTEX);
        vec3 ssr_nrm = normalize(mix(view_nrm, base_view_nrm, smoothstep(0.02, 0.14, water_px_m) * 0.65));
        vec3 v_refl = reflect(v_dir, ssr_nrm);
        float refl_lod = clamp(froude * 1.6, 0.0, 1.5);
        if (v_refl.z < -0.02) {
            float march_t = 0.45;
            float prev_t = 0.0;
            for (int step_i = 0; step_i < 14; step_i++) {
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
                if (dz > 0.03 && dz < min(max(0.65, step_span * 1.25), 5.0)) {
                    float lo = prev_t;
                    float hi = march_t;
                    vec2 hit_uv = p_uv;
                    for (int ref_i = 0; ref_i < 2; ref_i++) {
                        float mid = 0.5 * (lo + hi);
                        vec3 mv = VERTEX + v_refl * mid;
                        vec4 mc = PROJECTION_MATRIX * vec4(mv, 1.0);
                        vec2 muv = clamp((mc.xy / max(mc.w, 1e-5)) * 0.5 + 0.5, vec2(0.002), vec2(0.998));
                        bool mid_far;
                        float mdz = (-mv.z) - sample_scene_view_depth_m(u_depth_tex, muv, INV_PROJECTION_MATRIX, mid_far);
                        if (mdz > 0.0) { hi = mid; hit_uv = muv; } else { lo = mid; }
                    }
                    float edge_fade = smoothstep(0.005, 0.08, hit_uv.x) * (1.0 - smoothstep(0.92, 0.995, hit_uv.x))
                                    * smoothstep(0.005, 0.08, hit_uv.y) * (1.0 - smoothstep(0.92, 0.995, hit_uv.y));
                    ssr_col = textureLod(u_screen_tex, hit_uv, refl_lod).rgb;
                    ssr_hit = edge_fade * dist_atten * ssr_weight;
                    break;
                }
                prev_t = march_t;
                march_t += 0.55 + march_t * 0.38;
            }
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
                    ssr_hit = dist_atten * ssr_weight * sky_ray_w;
                }
            }
        }
    }

    vec3 ice_background;
    vec3 final_col;
    vec3 direct_radiance;
    eval_water_optical_shading(
        screen_col, frag_depth, base_thickness, optical_depth, immersed_height, bed_is_far, silt_t, aeration_mask, foam_mask,
        froude, 1.0, ripple_aa_var, fresnel, world_nrm, view_dir_w, sun_dir, sun_vis,
        u_sun_color, u_sky_horizon, u_sky_zenith, u_fog_color, fog_f,
        ssr_col, ssr_hit, ice_background, final_col, direct_radiance);

    direct_radiance += eval_water_caustics(
        u_water_normal_a, u_water_normal_b, wp, bed_segment, bed_is_far, INV_VIEW_MATRIX,
        immersed_height, optical_depth, silt_t, fresnel, foam_mask, 1.0,
        cam_d, water_px_m, screen_col, u_fog_color, fog_f, sun_dir, sun_vis, u_sun_color);

    // Physical water-surface ice cover inside the 512 m surface-ice clipmap (matching dynamic_water.gdshader
    // thickness thresholds), smoothly falling back to winter snow-LUT frost outside the clipmap span.
    float ice_scallop_unit = water_vnoise2(wp, 2.2, vec2(0.0)) * 0.55
        + water_vnoise2(wp, 5.8, vec2(0.0)) * 0.30
        + water_vnoise2(wp, 13.5, vec2(0.0)) * 0.15 - 0.5;

    float clip_w = 0.0;
    float phys_glaze = 0.0;
    float phys_frost = 0.0;
    float phys_solid = 0.0;
    if (u_surface_ice_enabled > 0.5) {
        vec2 ice_uv = (v_scene_pos_m.xz - u_surface_ice_origin_xz) / max(u_surface_ice_span_m, 1.0);
        if (ice_uv.x > 0.0 && ice_uv.x < 1.0 && ice_uv.y > 0.0 && ice_uv.y < 1.0) {
            float edge = min(min(ice_uv.x, 1.0 - ice_uv.x), min(ice_uv.y, 1.0 - ice_uv.y));
            clip_w = smoothstep(0.0, 0.04, edge);
            float phys_ice_m = max(textureLod(u_surface_ice_tex, clamp(ice_uv, vec2(0.002), vec2(0.998)), 0.0).r, 0.0);
            float phys_eff = max(phys_ice_m + (phys_ice_m > 0.002 ? ice_scallop_unit * 0.016 : 0.0), 0.0);
            phys_glaze = smoothstep(0.006, 0.035, phys_eff);
            phys_frost = smoothstep(0.085, 0.220, phys_eff);
            phys_solid = smoothstep(0.24, 0.34, phys_eff);
        }
    }

    float fallback_glaze = 0.0;
    float fallback_frost = 0.0;
    if (clip_w < 0.999) {
        float hydro_snow_amt = 0.0;
        if (u_snow_lut_enabled > 0.5) {
            float elev_asl = u_asl_datum_m + v_scene_pos_m.y;
            float swe_avg = sample_snow_lut_flat_shade_swe(
                u_snow_lut_tex, elev_asl, u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.50);
            hydro_snow_amt = smoothstep(0.025, 0.16, swe_avg);
        } else {
            hydro_snow_amt = smoothstep(0.18, 0.72, u_water_snow_cover);
        }
        float freeze_env = hydro_snow_amt * (1.0 - clamp(u_water_snow_melt, 0.0, 1.0) * 0.45)
            * (1.0 - smoothstep(0.25, 1.45, speed_mps)) * mix(0.55, 1.0, 1.0 - smoothstep(0.05, 0.40, frag_depth));
        if (freeze_env > 0.02) {
            float fb_eff = clamp(freeze_env + ice_scallop_unit * 0.24 * freeze_env, 0.0, 1.0);
            fallback_glaze = smoothstep(0.14, 0.42, fb_eff);
            fallback_frost = smoothstep(0.42, 0.82, fb_eff);
        }
    }

    float ice_glaze = mix(fallback_glaze, phys_glaze, clip_w);
    float ice_frost = mix(fallback_frost, phys_frost, clip_w);
    float ice_solid_t = mix(0.0, phys_solid, clip_w);
    apply_water_ice_cover(
        wp, ice_glaze, ice_frost, ice_solid_t, frag_depth, frag_edge, cam_d,
        geom_world_nrm, view_dir_w, sun_dir, sun_vis,
        u_sun_color, u_sky_horizon, u_sky_zenith, u_fog_color, fog_f,
        ice_background, final_col, direct_radiance);

    v_direct_radiance = direct_radiance;
    float thick_alpha = smoothstep(0.000, 0.010, base_thickness + bank_noise);
    float water_alpha = clamp(shore_alpha * thick_alpha * dyn_keep, 0.0, 1.0);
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
