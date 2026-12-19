shader_type spatial;
render_mode cull_disabled, depth_draw_opaque;

// Quaking aspen foliage shader with clonal autumn gold and per-sprig leaf shedding.
// Vertex COLOR packing (packed by build_aspens.py):
//   R = sprig autumn-shed threshold [0..1]
//   G = normalized crown height [0..1]
//   B = per-sprig hue/amber variation [0..1]

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"
#include "res://Shaders/aspen_season.gdshaderinc"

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
uniform float u_specular = 0.12;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_alpha_scissor = 0.42;
uniform float u_has_backlight = 1.0;
uniform vec3 u_backlight = vec3(0.16, 0.20, 0.08);

uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);
uniform float u_aspen_leaf_frac = 1.0;
uniform float u_aspen_autumn_frac = 0.0;
uniform float u_aspen_spring_frac = 0.0;
global uniform float u_rain_wetness;
global uniform vec2 u_wind_dir_xz;

varying float v_clonal_gold;
varying float v_sprig_var;
varying float v_crown_y;
varying float v_shed;
varying vec3 v_scene_pos_m;
varying vec3 v_crown_nrm;
varying float v_mat_specular;

void vertex() {
    vec3 tree_local = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    vec2 tree_xz = tree_local.xz + u_world_origin_xz;
    vec2 season = aspen_season(tree_xz, u_aspen_leaf_frac, u_aspen_autumn_frac);
    float eff_leaf = season.x;

    vec3 crown_local = vec3(VERTEX.x, (COLOR.g - 0.5) * 4.4, VERTEX.z);
    v_crown_nrm = length(crown_local) > 0.001
        ? normalize(MODEL_NORMAL_MATRIX * normalize(crown_local))
        : normalize(MODEL_NORMAL_MATRIX * NORMAL);

    float crown_bias = (COLOR.g - 0.5) * 0.10;
    float sprig_thresh = clamp(COLOR.r - crown_bias * (1.0 - u_aspen_spring_frac), 0.01, 0.99);
    if (u_aspen_leaf_frac <= 0.02 || eff_leaf <= sprig_thresh) {
        VERTEX = vec3(0.0);
        v_shed = 1.0;
    } else {
        v_shed = 0.0;
        float leaf_flutter = 0.45 + 0.55 * fract(COLOR.b * 3.7 + VERTEX.x * 0.7);
        VERTEX += eval_foliage_wind_sway(tree_xz, VERTEX, u_wind_dir_xz, TIME, leaf_flutter, 0.020, 2.6);
    }

    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_clonal_gold = season.y;
    v_sprig_var = COLOR.b;
    v_crown_y = COLOR.g;
}

void fragment() {
    v_mat_specular = 0.5;
    if (!FRONT_FACING) {
        NORMAL = -NORMAL;
    }
    vec3 crown_view_n = normalize((VIEW_MATRIX * vec4(normalize(v_crown_nrm), 0.0)).xyz);
    if (dot(crown_view_n, NORMAL) < 0.0) {
        crown_view_n = -crown_view_n;
    }
    NORMAL = normalize(mix(NORMAL, crown_view_n, 0.30));
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec2 uv_dx = dFdx(uv);
    vec2 uv_dy = dFdy(uv);
    if (v_shed > 0.5) {
        discard;
    }

    vec4 alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy);
    float alpha = alb.a * u_albedo_color.a;
    if (alpha < u_alpha_scissor) {
        discard;
    }

    float local_gold;
    vec3 leaf_alb = aspen_leaf_albedo(
        alb.rgb, u_albedo_color.rgb, u_aspen_spring_frac,
        v_clonal_gold, v_sprig_var, v_crown_y, local_gold);

    float rgh;
    vec3 nrm_map;
    float ao_val;
    eval_foliage_pbr_maps(
        uv, uv_dx, uv_dy, u_roughness, u_has_roughness, u_roughness_tex, u_roughness_mask,
        u_has_normal, u_normal_tex, u_has_ao, u_ao_tex, u_ao_mask,
        rgh, nrm_map, ao_val);
    float spec_val = u_specular;
    apply_rain_wetness(leaf_alb, rgh, spec_val, u_rain_wetness, 0.28, 1.0, 0.42, 0.30);
    ALBEDO = leaf_alb;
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
        vec3 bl = mix(u_backlight, vec3(0.22, 0.25, 0.09), clamp(u_aspen_spring_frac, 0.0, 1.0) * 0.70);
        bl = mix(bl, vec3(0.38, 0.26, 0.05), local_gold * 0.88);
        BACKLIGHT = bl;
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
