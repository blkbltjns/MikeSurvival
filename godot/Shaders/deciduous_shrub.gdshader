shader_type spatial;
render_mode cull_disabled, depth_draw_opaque;

// Seasonal deciduous understory & riparian shrub shader with leaf shedding, autumn ochre/russet, and snow burial.

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.88;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.10;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_alpha_scissor = 0.42;
uniform float u_has_backlight = 0.0;
uniform vec3 u_backlight = vec3(0.0);
uniform float u_fade_start = 58.0;
uniform float u_fade_end = 92.0;

uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);
uniform float u_shrub_leaf_frac = 1.0;
uniform float u_shrub_autumn_frac = 0.0;
uniform float u_shrub_spring_frac = 0.0;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_snow_density = 310.0;
global uniform float u_rain_wetness;
global uniform vec2 u_wind_dir_xz;

varying float v_cam_dist;
varying vec3 v_local_pos;
// Hoisted per-instance phenology: (shrub_n, patch_n, eff_leaf, aut_t).
varying vec4 v_shrub_season;
varying vec3 v_scene_pos_m;
varying float v_snow_dust;
varying float v_mat_specular;

void vertex() {
    vec3 inst_scene = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_cam_dist = length(inst_scene - MAIN_CAM_INV_VIEW_MATRIX[3].xyz);
    v_local_pos = VERTEX;

    // Hoist per-instance shrub/patch phenology hashes from fragment() into vertex().
    vec2 inst_world_xz = inst_scene.xz + u_world_origin_xz;
    float shrub_n = foliage_hash21(floor(inst_world_xz * 2.0));
    float patch_n = foliage_vnoise2(inst_world_xz * 0.045);
    float shrub_phase = (patch_n - 0.5) * 0.24 + (shrub_n - 0.5) * 0.12;
    float leaf_edge = smoothstep(0.0, 0.12, u_shrub_leaf_frac) * (1.0 - smoothstep(0.88, 1.0, u_shrub_leaf_frac));
    float eff_leaf = clamp(u_shrub_leaf_frac + shrub_phase * leaf_edge, 0.0, 1.0);
    float aut_edge = smoothstep(0.0, 0.18, u_shrub_autumn_frac) * (1.0 - smoothstep(0.82, 1.0, u_shrub_autumn_frac));
    float aut_t = clamp(u_shrub_autumn_frac + shrub_phase * aut_edge, 0.0, 1.0);
    v_shrub_season = vec4(shrub_n, patch_n, eff_leaf, aut_t);

    float snow_depth_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float swe_m = sample_snow_lut_flat_shade_swe(
            u_snow_lut_tex, u_asl_datum_m + inst_scene.y,
            u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.35);
        snow_depth_m = swe_m * (1000.0 / max(u_snow_density, 1.0));
    } else {
        snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
    }
    v_snow_dust = smoothstep(0.04, 0.24, snow_depth_m) * mix(1.0, 0.40, clamp(u_prop_snow_melt, 0.0, 1.0));
    float bury = smoothstep(0.28, 0.65, snow_depth_m);
    if (v_cam_dist > u_fade_end + 0.5 || bury >= 0.99) {
        VERTEX = vec3(0.0);
    } else {
        if (bury > 0.001) {
            VERTEX.y *= (1.0 - bury * 0.55);
        }
        float anchor_w = smoothstep(0.05, 0.55, VERTEX.y);
        VERTEX += eval_foliage_wind_sway(inst_world_xz, VERTEX, u_wind_dir_xz, TIME, anchor_w, 0.024, 1.7);
    }
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    v_mat_specular = 0.5;
    if (!FRONT_FACING) {
        NORMAL = -NORMAL;
    }
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec2 uv_dx = dFdx(uv);
    vec2 uv_dy = dFdy(uv);
    if (v_cam_dist > u_fade_start) {
        float fade_vis = 1.0 - smoothstep(u_fade_start, u_fade_end, v_cam_dist);
        if (fade_vis <= foliage_ign(FRAGCOORD.xy)) {
            discard;
        }
    }

    vec4 alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy);
    float alpha = alb.a * u_albedo_color.a;
    if (u_alpha_scissor >= 0.0 && alpha < u_alpha_scissor) {
        discard;
    }

    float shrub_n = v_shrub_season.x;
    float patch_n = v_shrub_season.y;
    float eff_leaf = v_shrub_season.z;
    float aut_t = v_shrub_season.w;

    float leaf_sig = alb.g - max(alb.r * 0.98, alb.b * 1.05);
    float leaf_mask = smoothstep(-0.003, 0.015, leaf_sig);
    if (leaf_mask > 0.35) {
        if (u_shrub_leaf_frac <= 0.02) {
            discard;
        }
        float cl_n = foliage_vnoise3(v_local_pos * 8.5 + vec3(shrub_n * 19.0, 3.1, patch_n * 13.0));
        if (cl_n > eff_leaf) {
            discard;
        }
    }

    vec3 base_col = alb.rgb * u_albedo_color.rgb;
    float lum = linear_luma(alb.rgb);
    vec3 spring_col = alb.rgb * vec3(0.76, 0.90, 0.44);
    vec3 ochre = vec3(lum * 1.62, lum * 0.92, lum * 0.14);
    vec3 russet = vec3(lum * 1.44, lum * 0.56, lum * 0.12);
    float russet_mix = clamp(shrub_n * 0.78 + 0.22 * foliage_vnoise3(v_local_pos * 2.6), 0.0, 1.0);
    vec3 aut_col = mix(ochre, russet, russet_mix);

    vec3 leaf_col = mix(base_col, spring_col, clamp(u_shrub_spring_frac, 0.0, 1.0) * 0.65);
    leaf_col = mix(leaf_col, aut_col, smoothstep(0.08, 0.88, aut_t));
    vec3 shrub_col = mix(base_col, leaf_col, leaf_mask);
    float twig_snow = clamp(v_snow_dust * smoothstep(0.08, 0.45, v_local_pos.y) * 0.55, 0.0, 0.55);
    vec3 final_shrub_alb = mix(shrub_col, vec3(0.76, 0.80, 0.86), twig_snow);

    float rgh;
    vec3 nrm_map;
    float ao_val;
    eval_foliage_pbr_maps(
        uv, uv_dx, uv_dy, u_roughness, u_has_roughness, u_roughness_tex, u_roughness_mask,
        u_has_normal, u_normal_tex, u_has_ao, u_ao_tex, u_ao_mask,
        rgh, nrm_map, ao_val);
    float spec_val = u_specular;
    float porosity = mix(0.68, 0.30, leaf_mask);
    float wet_rgh_floor = mix(0.36, 0.44, leaf_mask);
    float wet_spec_target = mix(0.40, 0.30, leaf_mask);
    apply_rain_wetness(final_shrub_alb, rgh, spec_val, u_rain_wetness, porosity, 1.0 - twig_snow, wet_rgh_floor, wet_spec_target);
    ALBEDO = final_shrub_alb;
    ROUGHNESS = rgh;
    METALLIC = u_metallic;
    SPECULAR = spec_val;
    v_mat_specular = spec_val;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = nrm_map;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    if (u_has_ao > 0.5) {
        AO = ao_val;
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    if (u_has_backlight > 0.5) {
        BACKLIGHT = mix(u_backlight, vec3(0.56, 0.30, 0.06), aut_t * leaf_mask * 0.80);
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
