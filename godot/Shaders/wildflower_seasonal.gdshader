shader_type spatial;
render_mode cull_disabled, depth_draw_opaque;

// Seasonal alpine wildflower shader with bloom-cycle scaling, curing, and snow burial.
// Vertex COLOR packing (set by TerrainStreamer3D; COLOR.a < 0.5 indicates valid instance color data):
//   R = site dryness / south-aspect bias [0..1] (default 0.5)
//   B = canopy shade [0..1] (default 0.0)
//   A = presence sentinel (< 0.5 = packed instance color present)
// UV.x partition: <= 0.22 stem/foliage, >= 0.28 flower petals (smoothstepped over [0.22..0.28]).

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
uniform float u_roughness = 0.86;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.06;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_has_backlight = 1.0;
uniform vec3 u_backlight = vec3(0.24, 0.28, 0.14);
uniform float u_fade_start = 38.0;
uniform float u_fade_end = 56.0;

uniform float u_wildflower_bloom_frac = 1.0;
uniform float u_grass_curing_frac = 0.25;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_prop_snow_cover = 0.0;
uniform float u_snow_density = 310.0;
global uniform float u_rain_wetness;
global uniform vec2 u_wind_dir_xz;

varying vec3 v_scene_pos_m;
varying float v_mat_specular;

void vertex() {
    vec3 inst_scene = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    float has_inst = COLOR.a < 0.5 ? 1.0 : 0.0;
    float inst_dry = has_inst > 0.5 ? COLOR.r : 0.5;
    float inst_shade = has_inst > 0.5 ? COLOR.b : 0.0;

    float snow_depth_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float local_swe = sample_snow_lut_understory_swe(
            u_snow_lut_tex, u_asl_datum_m + inst_scene.y,
            u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, inst_dry, inst_shade);
        snow_depth_m = local_swe * (1000.0 / max(u_snow_density, 1.0));
    } else {
        snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
    }

    float cam_dist = length(inst_scene - MAIN_CAM_INV_VIEW_MATRIX[3].xyz);
    float fade_scale = cam_dist > u_fade_start ? (1.0 - smoothstep(u_fade_start, u_fade_end, cam_dist)) : 1.0;
    if (snow_depth_m > 0.035 || u_wildflower_bloom_frac <= 0.02 || fade_scale <= 0.005) {
        VERTEX = vec3(0.0);
    } else {
        float bloom_scale = mix(0.28, 1.0, clamp(u_wildflower_bloom_frac, 0.0, 1.0));
        float radial_scale = mix(0.45, 1.0, u_wildflower_bloom_frac) * fade_scale;
        VERTEX *= vec3(radial_scale, bloom_scale * fade_scale, radial_scale);
        float anchor_w = smoothstep(0.03, 0.25, VERTEX.y);
        VERTEX += eval_foliage_wind_sway(inst_scene.xz, VERTEX, u_wind_dir_xz, TIME, anchor_w, 0.022, 2.0);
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
    vec4 alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy);
    vec3 base_col = alb.rgb * u_albedo_color.rgb;
    float lum = linear_luma(base_col);
    float is_petal = smoothstep(0.22, 0.28, UV.x);
    vec3 dry_stem = vec3(lum * 1.28, lum * 0.96, lum * 0.46);
    vec3 dry_petal = vec3(lum * 0.92, lum * 0.72, lum * 0.40);
    float fade_t = 1.0 - smoothstep(0.15, 0.75, u_wildflower_bloom_frac);
    vec3 wf_alb = mix(base_col, mix(dry_stem, dry_petal, is_petal), max(fade_t, u_grass_curing_frac * 0.75));

    float rgh;
    vec3 nrm_map;
    float ao_val;
    eval_foliage_pbr_maps(
        uv, uv_dx, uv_dy, u_roughness, u_has_roughness, u_roughness_tex, u_roughness_mask,
        u_has_normal, u_normal_tex, u_has_ao, u_ao_tex, u_ao_mask,
        rgh, nrm_map, ao_val);
    float spec_val = u_specular;
    apply_rain_wetness(wf_alb, rgh, spec_val, u_rain_wetness, 0.32, 1.0, 0.45, 0.28);
    ALBEDO = wf_alb;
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
        BACKLIGHT = u_backlight * mix(0.25, 1.0, clamp(u_wildflower_bloom_frac, 0.0, 1.0));
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
