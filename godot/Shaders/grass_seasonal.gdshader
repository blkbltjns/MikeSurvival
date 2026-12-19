shader_type spatial;
render_mode cull_disabled, depth_draw_opaque;

// Seasonal alpine/montane grass ribbon shader with blade arching, distance area-preserving fade, curing, and snow burial.
// Vertex COLOR packing (set by TerrainStreamer3D; COLOR.a < 0.5 indicates valid instance color data):
//   R = site dryness / south-aspect bias [0..1] (default 0.5)
//   G = per-tuft hue & arch variation [0..1] (default 0.5)
//   B = canopy shade [0..1] (default 0.0)
//   A = presence sentinel (< 0.5 = packed instance color present)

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
uniform float u_roughness = 0.90;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.05;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_has_backlight = 1.0;
uniform vec3 u_backlight = vec3(0.24, 0.28, 0.14);
uniform float u_fade_start = 38.0;
uniform float u_fade_end = 56.0;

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

varying vec3 v_inst_data;
varying vec3 v_scene_pos_m;
varying float v_mat_specular;

void vertex() {
    vec3 inst_scene = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    float has_inst = COLOR.a < 0.5 ? 1.0 : 0.0;
    float inst_dry = has_inst > 0.5 ? COLOR.r : 0.5;
    float inst_hue = has_inst > 0.5 ? COLOR.g : 0.5;
    float inst_shade = has_inst > 0.5 ? COLOR.b : 0.0;
    v_inst_data = vec3(inst_dry, inst_hue, inst_shade);

    float tip = 1.0 - UV.y;
    float blade = fract(UV.x * 17.31 + inst_hue);
    vec2 arch = vec2(blade - 0.5, fract(blade * 5.73) - 0.5);
    VERTEX.xz += arch * (0.35 * tip) * max(VERTEX.y, 0.0);

    float cam_dist = length(inst_scene - MAIN_CAM_INV_VIEW_MATRIX[3].xyz);
    if (cam_dist > u_fade_start) {
        float retained = 1.0 - smoothstep(u_fade_start, u_fade_end, cam_dist);
        float blade_h = fract(UV.x * 37.0 + inst_hue * 17.3);
        float shrink_span = 0.28;
        float shrink_lo = blade_h * (1.0 - shrink_span);
        VERTEX *= smoothstep(shrink_lo, shrink_lo + shrink_span, retained);
    }

    float snow_depth_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float local_swe = sample_snow_lut_understory_swe(
            u_snow_lut_tex, u_asl_datum_m + inst_scene.y,
            u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, inst_dry, inst_shade);
        snow_depth_m = local_swe * (1000.0 / max(u_snow_density, 1.0));
    } else {
        snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
    }

    float bury = smoothstep(0.032, 0.13, snow_depth_m);
    if (bury >= 0.99) {
        VERTEX = vec3(0.0);
    } else {
        if (bury > 0.001) {
            VERTEX.y *= (1.0 - bury * 0.72);
            VERTEX.xz *= mix(1.0, 1.15, bury);
        }
        float anchor_w = tip * smoothstep(0.02, 0.25, VERTEX.y);
        VERTEX += eval_foliage_wind_sway(inst_scene.xz, VERTEX, u_wind_dir_xz, TIME, anchor_w, 0.028, 2.1);
    }
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    v_mat_specular = 0.5;
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec2 uv_dx = dFdx(uv);
    vec2 uv_dy = dFdy(uv);
    vec4 alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy);
    vec3 base_alb = alb.rgb * u_albedo_color.rgb;
    float gl = linear_luma(base_alb);

    float exposed = smoothstep(0.0, 0.92, 1.0 - UV.y);
    float blade = fract(UV.x * 17.31 + v_inst_data.g);
    float inst_bias = (v_inst_data.r - 0.5) * 0.72 + (blade - 0.5) * 0.30
                    - (1.0 - exposed) * 0.12 - v_inst_data.b * 0.14;
    float clump_straw = mix(0.35, 0.55, smoothstep(0.20, 0.85, v_inst_data.r * 0.65 + v_inst_data.g * 0.35))
                      * (1.0 - v_inst_data.b * 0.40);
    float eff_cure = clamp(max(u_grass_curing_frac + inst_bias, clump_straw * exposed), 0.0, 1.0);

    vec3 lush_col = base_alb * vec3(0.92, 1.00, 0.84);
    vec3 straw_col = mix(
        vec3(gl * 1.25, gl * 1.04, gl * 0.60),
        vec3(gl * 0.89, gl * 0.72, gl * 0.32),
        v_inst_data.g);
    vec3 stem = mix(lush_col, straw_col, smoothstep(0.06, 0.92, eff_cure));
    vec3 grass_alb = stem * mix(0.90, 1.12, blade);

    vec3 blade_n = cross(dFdx(VERTEX), dFdy(VERTEX));
    float blade_n2 = dot(blade_n, blade_n);
    if (blade_n2 > 0.0 && !isinf(blade_n2)) {
        NORMAL = blade_n * inversesqrt(blade_n2) * (dot(blade_n, VIEW) < 0.0 ? -1.0 : 1.0);
    } else if (!FRONT_FACING) {
        NORMAL = -NORMAL;
    }

    float rgh;
    vec3 nrm_map;
    float ao_val;
    eval_foliage_pbr_maps(
        uv, uv_dx, uv_dy, u_roughness, u_has_roughness, u_roughness_tex, u_roughness_mask,
        u_has_normal, u_normal_tex, u_has_ao, u_ao_tex, u_ao_mask,
        rgh, nrm_map, ao_val);
    float spec_val = u_specular;
    float rain_exposure = (1.0 - v_inst_data.b * 0.45) * (0.65 + 0.35 * exposed);
    apply_rain_wetness(grass_alb, rgh, spec_val, u_rain_wetness, 0.34, rain_exposure, 0.46, 0.28);
    ALBEDO = grass_alb;
    ROUGHNESS = rgh;
    METALLIC = u_metallic;
    SPECULAR = spec_val;
    v_mat_specular = spec_val;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = nrm_map;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    float plant_ao = mix(0.83, 1.0, exposed) * (1.0 - 0.16 * v_inst_data.b);
    if (u_has_ao > 0.5) {
        plant_ao *= ao_val;
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    AO = plant_ao;
    if (u_has_backlight > 0.5) {
        BACKLIGHT = u_backlight * mix(0.78, 1.0, exposed);
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
