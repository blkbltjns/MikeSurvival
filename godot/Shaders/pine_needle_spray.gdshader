shader_type spatial;
render_mode cull_disabled, depth_draw_opaque;

// Dead-conifer remnant needle sprays attached to recently fallen/standing snags (TerrainStreamer3D.PineRemnants).
// Vertex COLOR packing:
//   R = absolute world-day threshold at which this needle spray sheds and collapses.

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"

uniform sampler2D u_needle_scan_tex : source_color, filter_linear_mipmap_anisotropic;
uniform float u_world_day;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
global uniform float u_rain_wetness;
global uniform vec2 u_wind_dir_xz;

varying vec3 v_scene_pos_m;
varying vec3 v_world_norm;
varying vec3 v_local_m;
varying float v_inst_phase;
varying float v_mat_specular;

void vertex() {
    vec3 inst_scene = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_world_norm = normalize(MODEL_NORMAL_MATRIX * NORMAL);
    vec3 inst_scale = vec3(length(MODEL_MATRIX[0].xyz), length(MODEL_MATRIX[1].xyz), length(MODEL_MATRIX[2].xyz));
    v_local_m = VERTEX * inst_scale;
    v_inst_phase = atan(MODEL_MATRIX[0].z, MODEL_MATRIX[0].x);
    if (u_world_day >= COLOR.r) {
        VERTEX = vec3(0.0);
    } else {
        float anchor_w = smoothstep(0.03, 0.35, length(VERTEX));
        VERTEX += eval_foliage_wind_sway(inst_scene.xz, VERTEX, u_wind_dir_xz, TIME, anchor_w, 0.012, 1.9);
    }
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    v_mat_specular = 0.5;
    vec3 raw_wn = normalize(v_world_norm);
    vec3 face_wn = FRONT_FACING ? raw_wn : -raw_wn;
    if (!FRONT_FACING) {
        NORMAL = -NORMAL;
    }
    vec4 sample_rgba = texture(u_needle_scan_tex, UV);
    if (sample_rgba.a < 0.35) {
        discard;
    }
    // USGS LP-Needles-3 / LP-Needles-1 reflectance ratio under D65.
    vec3 needle_alb = sample_rgba.rgb * vec3(0.206288, 0.110001, 0.049001)
        / vec3(0.100697, 0.123633, 0.040086);
    float needle_rgh = 0.88;
    float needle_spec = 0.06;

    float spray_snow = 0.0;
    float melt_atten = 1.0 - smoothstep(0.35, 0.85, u_prop_snow_melt);
    if (melt_atten > 0.001) {
        float elev_asl = u_asl_datum_m + v_scene_pos_m.y;
        float snow_amt = smoothstep(0.12, 0.65, u_prop_snow_cover);
        if (u_snow_lut_enabled > 0.5) {
            float swe_m = sample_snow_lut_flat_shade_swe(
                u_snow_lut_tex, elev_asl,
                u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.35);
            snow_amt = smoothstep(0.06, 0.28, swe_m);
        }
        vec3 snow_p = v_local_m + vec3(v_inst_phase * 2.1, 0.0, v_inst_phase * 1.3);
        float clump_n = foliage_vnoise3(snow_p * 1.85 + vec3(2.3, 1.1, 3.7)) * 0.62
                      + foliage_vnoise3(snow_p * 4.8 + vec3(6.1, 1.9, 2.5)) * 0.38;
        float bough_horiz = abs(raw_wn.y);
        float top_view = smoothstep(-0.50, -0.05, face_wn.y);
        spray_snow = clamp(
            snow_amt
            * smoothstep(0.24, 0.58, bough_horiz + (clump_n - 0.5) * 0.24)
            * top_view
            * smoothstep(0.26, 0.62, clump_n + snow_amt * 0.36)
            * melt_atten * 0.85,
            0.0, 0.85);
    }

    apply_rain_wetness(needle_alb, needle_rgh, needle_spec, u_rain_wetness, 0.36, 1.0 - spray_snow, 0.44, 0.30);
    if (spray_snow > 0.002) {
        needle_alb = mix(needle_alb, vec3(0.86, 0.90, 0.95), spray_snow);
        needle_rgh = mix(needle_rgh, 0.84, spray_snow);
        needle_spec = mix(needle_spec, 0.06, spray_snow);
    }
    ALBEDO = needle_alb;
    ROUGHNESS = needle_rgh;
    SPECULAR = needle_spec;
    v_mat_specular = needle_spec;
    BACKLIGHT = mix(vec3(0.18, 0.12, 0.05), vec3(0.32, 0.42, 0.54), spray_snow);
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, 0.0, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
