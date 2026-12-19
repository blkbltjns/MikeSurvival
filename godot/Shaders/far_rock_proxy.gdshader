shader_type spatial;
render_mode cull_back, depth_draw_opaque;

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"

uniform vec3 u_base_albedo = vec3(0.150, 0.144, 0.138);
uniform vec3 u_shade_tint = vec3(0.074, 0.072, 0.070);
uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);
uniform float u_prop_snow_cover = 0.0;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;

varying vec3 v_world_nrm;
varying vec3 v_scene_pos_m;
varying float v_mat_specular;

float fr_hash31(vec3 p) {
    p = fract(p * vec3(443.8975, 397.2973, 491.1871));
    p += dot(p, p.yxz + 19.19);
    return fract((p.x + p.y) * p.z);
}

float fr_vnoise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = fr_hash31(i);
    float n100 = fr_hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = fr_hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = fr_hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = fr_hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = fr_hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = fr_hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = fr_hash31(i + vec3(1.0, 1.0, 1.0));
    return mix(
        mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y),
        mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y),
        u.z);
}

// Analytical 3D moderately dipping Colorado granite conjugate fractures + exfoliation sheets.
float fr_granite_joint_h(vec3 p) {
    vec3 jn1 = normalize(vec3(0.68, 0.62, 0.39));
    vec3 jn2 = normalize(vec3(-0.46, 0.54, 0.70));
    vec3 shn = normalize(vec3(0.28, 0.88, 0.38));
    float w = (fr_vnoise3(p * 0.018 + vec3(3.1, 7.2, 1.8)) - 0.5) * 0.72;
    float p1 = dot(p, jn1) * 0.085 + w;
    float p2 = dot(p, jn2) * 0.115 + w * 0.75;
    float ps = dot(p, shn) * 0.095 - w * 0.60;
    float r1 = 1.0 - abs(fr_vnoise3(vec3(p1, p.y * 0.052, dot(p, jn2) * 0.056)) * 2.0 - 1.0);
    float r2 = 1.0 - abs(fr_vnoise3(vec3(p2, p.y * 0.068, dot(p, jn1) * 0.072) + vec3(4.3, 1.9, 7.1)) * 2.0 - 1.0);
    float rs = 1.0 - abs(fr_vnoise3(vec3(ps, p.x * 0.055, p.z * 0.055) + vec3(8.7, 5.2, 2.4)) * 2.0 - 1.0);
    float ledge = fr_vnoise3(vec3(p.x * 0.048 + w * 0.5, p.y * 0.095, p.z * 0.048 - w * 0.5));
    return r1 * 0.42 + r2 * 0.28 + rs * 0.18 + ledge * 0.12;
}

void vertex() {
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_world_nrm = normalize(MODEL_NORMAL_MATRIX * NORMAL);
}

void fragment() {
    v_mat_specular = 0.5;
    vec3 facet_normal = normalize(v_world_nrm);

    // True world-space coordinates invariant across 54 m floating-origin rebases.
    vec3 true_world = vec3(v_scene_pos_m.x + u_world_origin_xz.x, v_scene_pos_m.y, v_scene_pos_m.z + u_world_origin_xz.y);
    float cam_dist = length(v_scene_pos_m - CAMERA_POSITION_WORLD);
    float relief_fade = 1.0 - smoothstep(1800.0, 9500.0, cam_dist);
    vec3 rock_wn = facet_normal;
    if (relief_fade > 0.002) {
        const float eps = 1.4;
        float h0 = fr_granite_joint_h(true_world);
        float hx = fr_granite_joint_h(true_world + vec3(eps, 0.0, 0.0));
        float hy = fr_granite_joint_h(true_world + vec3(0.0, eps, 0.0));
        float hz = fr_granite_joint_h(true_world + vec3(0.0, 0.0, eps));
        vec3 grad = vec3(hx - h0, hy - h0, hz - h0) / eps;
        vec3 grad_tan = grad - facet_normal * dot(grad, facet_normal);
        float gt_len = length(grad_tan);
        if (gt_len > 0.85) {
            grad_tan *= (0.85 / gt_len);
        }
        rock_wn = normalize(facet_normal - grad_tan * (0.58 * relief_fade));
    }

    float up_f = clamp(mix(facet_normal.y, rock_wn.y, 0.45), 0.0, 1.0);
    float n_macro = fr_vnoise3(true_world * 0.14 + vec3(2.3, 1.1, 4.7));
    float n_mid = fr_vnoise3(true_world * 0.46 + vec3(7.1, 3.4, 2.9));
    float n_fine = fr_vnoise3(true_world * 1.85 + vec3(5.2, 8.1, 1.7));
    float grain_fbm = n_macro * 0.45 + n_mid * 0.35 + n_fine * 0.20;
    float crack_ridge = 1.0 - abs(n_mid * 2.0 - 1.0);
    float crack_dark = smoothstep(0.76, 0.96, crack_ridge);

    vec3 cool_tint = u_base_albedo * vec3(0.92, 0.95, 1.02);
    vec3 warm_tint = u_base_albedo * vec3(1.08, 1.03, 0.97);
    vec3 granite_base = mix(cool_tint, warm_tint, smoothstep(0.28, 0.72, n_macro));
    vec3 rock_col = mix(u_shade_tint, granite_base, 0.32 + 0.68 * up_f);
    rock_col *= mix(0.74, 1.22, grain_fbm) * mix(1.0, 0.46, crack_dark * 0.78);

    // Iron-oxide meltwater staining on steep walls and subtle alpine lichen below 3500 m.
    float steep_w = 1.0 - smoothstep(0.28, 0.72, rock_wn.y);
    float oxide_streak = smoothstep(0.54, 0.84, fr_vnoise3(vec3(true_world.x * 0.068, true_world.y * 0.032, true_world.z * 0.068)));
    rock_col = mix(rock_col, rock_col * vec3(1.14, 0.88, 0.70), steep_w * oxide_streak * 0.48);

    float elev_asl = u_asl_datum_m + v_scene_pos_m.y + (n_macro - 0.5) * 65.0;
    float lichen_elev_ok = 1.0 - smoothstep(3250.0, 3550.0, elev_asl);
    float lichen_mask = smoothstep(0.32, 0.72, rock_wn.y) * smoothstep(0.52, 0.80, n_mid * 0.6 + n_macro * 0.4) * lichen_elev_ok;
    rock_col = mix(rock_col, vec3(0.11, 0.13, 0.075), lichen_mask * 0.32);

    float snow_amt = u_prop_snow_cover;
    if (u_snow_lut_enabled > 0.5) {
        float swe_m = sample_snow_lut_aspect_swe(
            u_snow_lut_tex, elev_asl, u_snow_lut_min_elev_m, u_snow_lut_max_elev_m,
            up_f, rock_wn.z);
        snow_amt = smoothstep(0.015, 0.14, swe_m);
    }

    float northness = clamp(-rock_wn.z, 0.0, 1.0);
    float southness = clamp(rock_wn.z, 0.0, 1.0);
    float aspect_snow_bias = northness * 0.10 - southness * 0.12;
    float snow_cap = snow_amt * smoothstep(0.40, 0.76, up_f + aspect_snow_bias);
    vec3 snow_col = mix(vec3(0.74, 0.78, 0.84), vec3(0.86, 0.89, 0.94), 0.35 + 0.65 * (1.0 - northness * 0.4));
    ALBEDO = mix(rock_col, snow_col, snow_cap);
    NORMAL = mat3(VIEW_MATRIX) * normalize(mix(rock_wn, facet_normal, snow_cap * 0.70));
    float rock_rgh = clamp(mix(0.84, 0.96, 1.0 - grain_fbm * 0.65 + crack_dark * 0.35), 0.84, 0.97);
    ROUGHNESS = mix(rock_rgh, 0.84, snow_cap);
    SPECULAR = 0.06;
    v_mat_specular = 0.06;
    METALLIC = 0.0;
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
