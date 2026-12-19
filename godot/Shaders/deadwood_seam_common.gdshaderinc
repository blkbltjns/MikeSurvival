// Shared deadwood & snag seam shader body included by deadwood_seam.gdshader (cull_back)
// and deadwood_seam_double.gdshader (cull_disabled).
// Vertex attribute contract:
//   Standing snag (u_snag_grain > 0.5 && u_is_deadwood < 0.5):
//     COLOR.a < 0.5 = charred snag; fract(COLOR.a * 2) = packed stem-radius fit ratio (collar 0.32 m, crown 1.718768 m).
//   Fallen stem (u_snag_grain > 0.5 && u_fallen_stem > 0.5):
//     COLOR.r = bark/decay loss [0..1], COLOR.g = moisture, COLOR.b = species/snag selector, COLOR.a > 0.5 = weathered scan ok.
//     u_fallen_stem = 1.0 (fallen bole), 2.0 (sawn/broken branch-cut crop), 3.0 (procedural growth-ring end-cap heartwood).
//   Fallen stick (u_is_stick > 0.5):
//     COLOR.a < 0.75 enables winter snow burial; COLOR.rgb = stick tint.
//   UV2 = parent shoulder chart encoded with ring = floor((UV2.x + 1) / 4).

#include "res://Shaders/conifer_fit.gdshaderinc"
#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"
#include "res://Shaders/ground_seam_core.gdshaderinc"
#include "res://Shaders/aspen_season.gdshaderinc"

const float SNAG_COLLAR_RADIUS_M = 0.32;
const float SNAG_CROWN_RADIUS_M = 1.718768;
// Quasirandom 2D offset basis (R2 plastic constant) for seam-free bark/wood chart staggering.
const mat2 WOOD_QUASIRANDOM_BASIS = mat2(vec2(0.754877666, 0.569840296), vec2(0.618033989, 0.414213562));
const float GOLDEN_RATIO_FRAC = 0.618033989;
// Personal stripped-wood atlas layout: 384 shaft columns, 128 padding columns, 1024 branch columns (1536 total).
const float STRIPPED_ATLAS_WIDTH_PX = 1536.0;
const vec2 STRIPPED_SHAFT_WINDOW_PX = vec2(0.0, 384.0);
const vec2 STRIPPED_LIMB_WINDOW_PX = vec2(512.0, 1024.0);
const vec2 STRIPPED_SHAFT_EXTENT_M = vec2(0.29237, 0.96);
const vec2 STRIPPED_LIMB_EXTENT_M = vec2(0.15575, 0.20);
// Dead-trunk scan crop islands in shaft metres and UV ratios.
const vec2 WOOD_SCAN_EXTENT_M = vec2(0.434, 0.6976);
const vec2 WOOD_SCAN_SIDEWAYS_EXTENT_M = vec2(0.44354, 0.74712);

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_dirt : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_moss : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_snow_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;

uniform sampler2D u_stripped_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
uniform sampler2D u_stripped_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_disable;
uniform sampler2D u_stripped_orm_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_disable;
uniform sampler2D u_log_pine_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_log_pine_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_log_pine_orm_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_log_pine_disp : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float u_has_log_pine_disp = 0.0;
uniform sampler2D u_log_aspen_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_log_aspen_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_log_aspen_orm_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.85;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.5;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;

uniform float u_blend_height = 0.45;
uniform float u_root_plunge = 0.0;
uniform float u_collar_sink_m = 0.0;
uniform vec4 u_height_above_base_plane = vec4(0.0, 1.0, 0.0, 0.0);
uniform vec3 u_mesh_up = vec3(0.0, 1.0, 0.0);
uniform vec2 u_world_origin_xz = vec2(0.0);
uniform float u_is_deadwood = 0.0;
uniform float u_snag_grain = 0.0;
uniform float u_weathered_scan = 0.0;
uniform float u_fallen_stem = 0.0;
uniform float u_is_stick = 0.0;
uniform float u_branch_collar = 0.0;

uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_snow_density = 310.0;
global uniform float u_rain_wetness;

varying float v_height_m;
varying vec3 v_scene_pos_m;
varying vec3 v_world_norm;
varying vec4 v_inst_color;
varying float v_log_perimeter;
varying float v_log_chart;
varying vec4 v_parent_chart;
varying float v_local_radial_m;
varying vec3 v_snag_local_m;
varying vec3 v_inst_seed;
varying float v_pom_shadow;
varying float v_mat_specular;

// Dead-trunk decayed wood island sampler (periodic around log perimeter without mirroring).
void sample_deadwood_wood(
    sampler2D albedo_tex, sampler2D normal_tex, sampler2D roughness_tex,
    float log_perimeter, vec2 p, vec2 dx, vec2 dy,
    out vec3 albedo, out vec2 slope, out float rough) {
    float count = ceil(log_perimeter / (0.5 * WOOD_SCAN_EXTENT_M.x));
    vec2 pitch = vec2(log_perimeter / count, 0.5 * WOOD_SCAN_EXTENT_M.y);
    vec2 band = floor(p / pitch + 0.5);
    vec2 delta = p / pitch - band;
    vec2 weight = smoothstep(vec2(-0.125), vec2(0.125), delta);
    albedo = vec3(0.0); slope = vec2(0.0); rough = 0.0;
    for (int j = 0; j < 4; j++) {
        vec2 side = vec2(float(j % 2), float(j / 2));
        vec2 influence = mix(1.0 - weight, weight, side);
        float w = influence.x * influence.y;
        if (w > 0.0) {
            vec2 id = band + side;
            id.x = mod(id.x, count);
            vec2 phase = fract(WOOD_QUASIRANDOM_BASIS * id);
            vec2 diff = (delta + 0.5 - side) * pitch;
            bool sideways = mod(id.x + id.y, 2.0) > 0.5;
            vec2 span = sideways ? WOOD_SCAN_SIDEWAYS_EXTENT_M : WOOD_SCAN_EXTENT_M;
            vec2 q = 0.5 + diff / span + (phase - 0.5) * (1.0 - 1.25 * pitch / span);
            vec2 ratio = sideways ? vec2(0.285, 0.48) : vec2(0.28, 0.45);
            vec2 coord = sideways ? vec2(0.405, 0.05) + ratio.yx * vec2(1.0 - q.y, q.x)
                                  : vec2(0.055, 0.47) + ratio * q;
            vec2 du = dx * ratio / span, dv = dy * ratio / span;
            if (sideways) {
                du = vec2(-du.y, du.x);
                dv = vec2(-dv.y, dv.x);
            }
            albedo += w * textureGrad(albedo_tex, coord, du, dv).rgb;
            vec2 sl = textureGrad(normal_tex, coord, du, dv).rg - 0.5;
            slope += w * (sideways ? vec2(sl.y, -sl.x) : sl);
            rough += w * textureGrad(roughness_tex, coord, du, dv).g;
        }
    }
}

void sample_deadwood_bark_chart(
    bool pine,
    sampler2D pine_alb, sampler2D pine_nrm, sampler2D pine_orm,
    sampler2D aspen_alb, sampler2D aspen_nrm, sampler2D aspen_orm,
    float log_perimeter, vec2 p, vec2 dx, vec2 dy,
    out vec3 albedo, out vec2 slope, out float rough, out float ao) {
    vec2 pitch = pine ? vec2(2.0) : vec2(0.89556, -1.0 / 0.58);
    vec2 span = vec2(log_perimeter, abs(pitch.y));
    vec2 tile = floor(p / span + 0.5);
    vec2 local = p / span - tile;
    vec2 phase = smoothstep(vec2(-0.125), vec2(0.125), local);
    vec2 du = dx / pitch, dv = dy / pitch;
    albedo = vec3(0.0); slope = vec2(0.0); rough = 0.0; ao = 0.0;
    for (int j = 0; j < 4; j++) {
        vec2 side = vec2(float(j % 2), float(j / 2));
        vec2 influence = mix(1.0 - phase, phase, side);
        float w = influence.x * influence.y;
        if (w > 0.0) {
            vec2 coord = (local + 1.0 - side) * span / pitch;
            coord.x += fract((tile.y + side.y) * GOLDEN_RATIO_FRAC);
            if (pine) {
                vec3 p_alb = textureGrad(pine_alb, coord, du, dv).rgb;
                // Weather fresh reddish-orange pine_bark plates toward muted Rockies dead-snag grey-brown umber [D].
                float p_luma = linear_luma(p_alb);
                p_alb = mix(vec3(p_luma), p_alb, 0.56) * vec3(0.86, 0.85, 0.84);
                albedo += w * p_alb;
                slope += w * (textureGrad(pine_nrm, coord, du, dv).rg - 0.5);
                vec2 orm_rg = textureGrad(pine_orm, coord, du, dv).rg;
                ao += w * orm_rg.r;
                rough += w * orm_rg.g;
            } else {
                albedo += w * textureGrad(aspen_alb, coord, du, dv).rgb;
                slope += w * (textureGrad(aspen_nrm, coord, du, dv).rg - 0.5) * sign(pitch);
                vec2 orm_rg = textureGrad(aspen_orm, coord, du, dv).rg;
                ao += w * orm_rg.r;
                rough += w * orm_rg.g;
            }
        }
    }
}

void sample_deadwood_stripped(
    bool limb,
    sampler2D stripped_alb, sampler2D stripped_nrm, sampler2D stripped_orm,
    float log_perimeter, vec2 p, vec2 dx, vec2 dy,
    out vec3 albedo, out vec2 slope, out float rough, out float ao) {
    vec2 extent = limb ? STRIPPED_LIMB_EXTENT_M : STRIPPED_SHAFT_EXTENT_M;
    vec2 window = limb ? STRIPPED_LIMB_WINDOW_PX : STRIPPED_SHAFT_WINDOW_PX;
    float count = ceil(log_perimeter / (0.5 * extent.x));
    vec2 pitch = vec2(log_perimeter / count, 0.5 * extent.y);
    vec2 band = floor(p / pitch + 0.5);
    vec2 delta = p / pitch - band;
    vec2 weight = smoothstep(vec2(-0.125), vec2(0.125), delta);
    albedo = vec3(0.0); slope = vec2(0.0); rough = 0.0; ao = 0.0;
    for (int j = 0; j < 4; j++) {
        vec2 side = vec2(float(j % 2), float(j / 2));
        vec2 influence = mix(1.0 - weight, weight, side);
        float w = influence.x * influence.y;
        if (w > 0.0) {
            vec2 id = band + side;
            id.x = mod(id.x, count);
            vec2 phase = fract(WOOD_QUASIRANDOM_BASIS * id);
            vec2 diff = (delta + 0.5 - side) * pitch;
            vec2 coord = 0.5 + diff / extent + (phase - 0.5) * (1.0 - 1.25 * pitch / extent);
            coord.x = (window.x + coord.x * window.y) / STRIPPED_ATLAS_WIDTH_PX;
            vec2 rate = vec2(window.y / STRIPPED_ATLAS_WIDTH_PX, 1.0) / extent;
            vec2 du = dx * rate, dv = dy * rate;
            albedo += w * textureGrad(stripped_alb, coord, du, dv).rgb;
            slope += w * (textureGrad(stripped_nrm, coord, du, dv).rg - 0.5);
            vec2 orm_rg = textureGrad(stripped_orm, coord, du, dv).rg;
            ao += w * orm_rg.r;
            rough += w * orm_rg.g;
        }
    }
}

void sample_deadwood_charts(
    bool parent, bool pine, bool snag, float retained,
    float log_chart, float log_perimeter, float weathered_scan, float fallen_stem, vec4 inst_color,
    vec3 surface_p,
    sampler2D wood_alb, sampler2D wood_nrm, sampler2D wood_rgh,
    sampler2D stripped_alb, sampler2D stripped_nrm, sampler2D stripped_orm,
    sampler2D pine_alb, sampler2D pine_nrm, sampler2D pine_orm,
    sampler2D aspen_alb, sampler2D aspen_nrm, sampler2D aspen_orm,
    vec2 p, vec2 dx, vec2 dy,
    out vec3 albedo, out vec2 slope, out float rough, out float ao) {
    vec3 remnant, decayed;
    vec2 early_slope, late_slope;
    float early_rough, late_rough;
    float early_ao, late_ao = 1.0;
    sample_deadwood_bark_chart(
        pine, pine_alb, pine_nrm, pine_orm, aspen_alb, aspen_nrm, aspen_orm,
        log_perimeter, p, dx, dy, remnant, early_slope, early_rough, early_ao);
    if (!pine) {
        vec3 weathered_aspen = eval_aspen_weathered_bark(remnant, vec3(surface_p.x, p.y, surface_p.z));
        remnant = mix(remnant, weathered_aspen, 0.94);
    }
    bool limb = log_chart < (parent ? -0.5 : 0.125);
    bool longitudinal = limb || parent || abs(log_chart - 1.0) < 0.125;
    float exposed = (longitudinal && pine && weathered_scan > 0.5 && fallen_stem > 0.5 && inst_color.a > 0.5)
        ? smoothstep(0.25, 0.65, inst_color.r) : 0.0;
    if (exposed < 1.0) {
        sample_deadwood_wood(wood_alb, wood_nrm, wood_rgh, log_perimeter, p, dx, dy, decayed, late_slope, late_rough);
        if (pine && ((snag && fallen_stem < 0.5) || (fallen_stem > 0.5 && weathered_scan > 0.5))) {
            // Standing conifer snags and personal-scan fallen conifer logs lift raw exposed dead_tree_trunk wood
            // (luma ~0.035) gently to aged grey-brown conifer sapwood (~0.066) while keeping deep grain checks [D].
            float dl_s = linear_luma(decayed);
            float target_s = pow(clamp(dl_s / 0.16, 0.0001, 1.0), 0.58) * 0.16;
            float gain_s = clamp(target_s / max(dl_s, 0.005), 1.0, 2.35);
            vec3 lifted_s = decayed * gain_s;
            float ls = linear_luma(lifted_s);
            vec3 weathered_snag_wood = vec3(ls * 1.04, ls * 0.99, ls * 0.91);
            decayed = mix(lifted_s, weathered_snag_wood, 0.48);
        }
    }
    if (exposed > 0.0) {
        vec3 color;
        vec2 grain;
        float r;
        float stripped_ao;
        sample_deadwood_stripped(
            limb, stripped_alb, stripped_nrm, stripped_orm, log_perimeter, p, dx, dy, color, grain, r, stripped_ao);
        // Harmonize bright stripped sapwood scans (~0.165 luma) to weathered Rockies silver-tan (~0.125) [D].
        color *= 0.76;
        if (exposed < 1.0) {
            color = mix(decayed, color, exposed);
            grain = mix(late_slope, grain, exposed);
            r = mix(late_rough, r, exposed);
            stripped_ao = mix(1.0, stripped_ao, exposed);
        }
        decayed = color;
        late_slope = grain;
        late_rough = r;
        late_ao = stripped_ao;
    }
    if (!snag) {
        float wet = clamp((inst_color.g - 0.16) / 0.45, 0.0, 1.0);
        remnant *= pine ? mix(vec3(1.0), vec3(0.76, 0.70, 0.62) / vec3(0.92, 0.86, 0.78), wet)
                        : vec3(1.0 - inst_color.g * 0.12);
    }
    albedo = mix(decayed, remnant, retained);
    slope = mix(late_slope, early_slope, retained);
    rough = mix(late_rough, early_rough, retained);
    ao = mix(late_ao, early_ao, retained);
}

void vertex() {
    float rebased_y = dot(u_height_above_base_plane.xyz, VERTEX) + u_height_above_base_plane.w;
    vec3 mesh_up_world = (MODEL_MATRIX * vec4(u_mesh_up, 0.0)).xyz;
    float up_scale = length(mesh_up_world);
    v_log_perimeter = 1.0;
    float stem_ratio = 1.0;
    bool standing_snag = u_snag_grain > 0.5 && u_is_deadwood < 0.5;
    // Capture native pre-fit radial distance so thick snags (q >= 1.2) never misclassify lower bole as fracture tips.
    v_local_radial_m = length(VERTEX.xz);
    if (standing_snag) {
        stem_ratio = fit_tree_radius(fract(COLOR.a * 2.0), SNAG_COLLAR_RADIUS_M, SNAG_CROWN_RADIUS_M, VERTEX, NORMAL, TANGENT, BINORMAL);
    }
    // Seamless 3D shaft-aligned local meters (post-fit, avoiding fit_tree_radius double-scaling) + rebase-invariant seed.
    v_snag_local_m = vec3(
        VERTEX.x * length(MODEL_MATRIX[0].xyz),
        VERTEX.y * up_scale,
        VERTEX.z * length(MODEL_MATRIX[2].xyz));
    vec3 inst_world = vec3(MODEL_MATRIX[3].x + u_world_origin_xz.x, MODEL_MATRIX[3].y, MODEL_MATRIX[3].z + u_world_origin_xz.y);
    v_inst_seed = fract(inst_world * vec3(0.0731, 0.1193, 0.0897)) * 23.0;

    v_parent_chart = vec4(0.0);
    v_log_chart = UV.y + VERTEX.y / 9.25;
    if (u_branch_collar > 0.5 || u_snag_grain > 0.5) {
        float ring = floor((UV2.x + 1.0) / 4.0);
        if (ring > 0.5) {
            v_parent_chart.xy = UV2 - vec2(4.0 * ring, 0.0);
            v_parent_chart.z = 1.0 - smoothstep(1.0, 7.0, ring);
            if (u_snag_grain > 0.5) {
                v_parent_chart.z *= v_parent_chart.z;
            }
        }
    }

    if (u_snag_grain > 0.5) {
        float collapse = standing_snag ? 0.0 : smoothstep(0.32, 0.78, COLOR.r);
        float width_scale = length(MODEL_MATRIX[0].xyz) * stem_ratio / (1.0 - 0.08 * collapse);
        float axial_scale = up_scale / (1.0 - 0.25 * collapse);
        v_log_perimeter = 0.89556 * width_scale;
        vec2 chart_scale = vec2(0.5 * v_log_perimeter, 9.25 * axial_scale);
        UV *= chart_scale;
        v_parent_chart.xy *= chart_scale;
    }

    float mesh_up_y_dot = up_scale > 0.0001 ? abs(mesh_up_world.y / up_scale) : 1.0;
    if (u_is_deadwood > 0.5 && u_is_stick < 0.5 && mesh_up_y_dot < 0.5) {
        float approx_rad_m = max(0.08, length((MODEL_MATRIX * vec4(0.0, 0.0, 0.26, 0.0)).xyz));
        v_height_m = (MODEL_MATRIX * vec4(VERTEX.x, 0.0, VERTEX.z, 0.0)).y + approx_rad_m;
    } else {
        v_height_m = (rebased_y - u_root_plunge) * up_scale - u_collar_sink_m;
    }

    // Snow burial for cell-owned fallen sticks BEFORE computing v_scene_pos_m so lighting matches rendered geometry.
    if (u_is_stick > 0.5 && COLOR.a < 0.75) {
        vec3 inst_scene = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
        float snow_depth_m = 0.0;
        if (u_snow_lut_enabled > 0.5) {
            float local_swe = sample_snow_lut_flat_shade_swe(
                u_snow_lut_tex, u_asl_datum_m + inst_scene.y,
                u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.35);
            snow_depth_m = local_swe * (1000.0 / max(u_snow_density, 1.0));
        } else {
            snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
        }
        float stick_bury = smoothstep(0.045, 0.115, snow_depth_m);
        if (stick_bury >= 0.99) {
            VERTEX = vec3(0.0);
        } else if (stick_bury > 0.001) {
            VERTEX.y -= stick_bury * 0.055;
        }
    }

    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_world_norm = normalize(MODEL_NORMAL_MATRIX * NORMAL);
    v_inst_color = COLOR;
    if (standing_snag) {
        v_inst_color.a = COLOR.a < 0.5 ? 0.20 : 1.0;
    }
}

void fragment() {
    v_mat_specular = 0.5;
    float pom_shadow = 1.0;
    float snag_ao = 1.0;
    bool is_fracture_tip = false;
    vec3 surface_p = vec3(v_scene_pos_m.x + u_world_origin_xz.x, v_scene_pos_m.y, v_scene_pos_m.z + u_world_origin_xz.y);
    float cam_dist = length(v_scene_pos_m - CAMERA_POSITION_WORLD);
    vec3 d_sp_dx = dFdx(surface_p);
    vec3 d_sp_dy = dFdy(surface_p);
    bool is_branch_cut = (u_fallen_stem > 1.5 && u_fallen_stem < 2.5);
    bool is_cut_face = (u_fallen_stem > 1.5);
    vec2 uv = is_branch_cut
        ? (vec2(979.0, 809.0) + 23.0 * UV) / 1024.0
        : (UV * u_uv_scale + u_uv_offset);
    vec2 uv_dx = dFdx(uv);
    vec2 uv_dy = dFdy(uv);
    vec2 snag_dx = dFdx(UV);
    vec2 snag_dy = dFdy(UV);
    vec2 collar_uv = v_parent_chart.xy * u_uv_scale + u_uv_offset;
    vec2 collar_dx = dFdx(collar_uv);
    vec2 collar_dy = dFdy(collar_uv);
    vec2 parent_snag_dx = dFdx(v_parent_chart.xy);
    vec2 parent_snag_dy = dFdy(v_parent_chart.xy);
    vec3 dpdx = dFdx(VERTEX);
    vec3 dpdy = dFdy(VERTEX);

    vec3 tri_w = pow(abs(v_world_norm), vec3(4.0));
    tri_w /= max(tri_w.x + tri_w.y + tri_w.z, 0.0001);

    vec3 alb = vec3(0.0);
    float rgh = u_roughness;
    vec3 nrm = vec3(0.5, 0.5, 1.0);
    float nrm_depth = 1.0;
    bool is_aspen_snag = false;

    if (u_snag_grain > 0.5) {
        // Multi-chart decayed/stripped/bark snag sampler with patchy sloughing, pine-bark POM, and fracture tips.
        bool standing = u_fallen_stem < 0.5;
        float loss = standing ? 0.0 : v_inst_color.r;
        bool snag = standing || v_inst_color.b < 0.375;
        bool pine = v_inst_color.b < 0.125 || v_inst_color.b > 0.75;
        is_aspen_snag = !pine;
        bool is_bole_chart = (abs(v_log_chart - 1.0) < 0.125) && (v_local_radial_m < 0.36);
        is_fracture_tip = (v_log_chart >= 0.125) && !is_bole_chart;
        float raw_retained = 0.5 * (1.0 - smoothstep(0.65, 0.8, loss))
                           + 0.25 * (1.0 - smoothstep(0.25, 0.65, loss));
        if (!snag) {
            raw_retained += 0.25 * (1.0 - smoothstep(0.0, 0.25, loss));
        }
        // CDF-equalized shaft-aligned 3D bark-plate sloughing (Brown et al. 1998; Maser & Trappe 1984):
        // standing snags keep ~14 cm x 45 cm plates; fallen logs strip longitudinally along weathered fibers
        // with a zero-mean top-weathers-first insolation bias and wider organic feathering [D].
        vec3 plate_p = standing
            ? vec3(v_snag_local_m.x * 7.0, v_snag_local_m.y * 2.2, v_snag_local_m.z * 7.0)
            : vec3(v_snag_local_m.x * 9.5, v_snag_local_m.y * 1.4, v_snag_local_m.z * 9.5);
        float plate_f = foliage_fbm4(plate_p + v_inst_seed);
        float plate_u = 1.0 / (1.0 + exp(-15.97 * (plate_f - 0.4684)));
        if (!standing) {
            plate_u = clamp(plate_u - 0.14 * v_world_norm.y, 0.0, 1.0);
        }
        float half_w = (standing ? 0.11 : 0.24) * smoothstep(0.0, 0.16, raw_retained) * smoothstep(0.0, 0.16, 1.0 - raw_retained);
        float bark_retain = is_fracture_tip ? 0.0
                          : (raw_retained <= 0.001 ? 0.0
                          : (raw_retained >= 0.999 ? 1.0
                          : smoothstep(1.0 - raw_retained - half_w, 1.0 - raw_retained + half_w, plate_u)));
        float peel_edge = is_fracture_tip ? 0.0 : (4.0 * bark_retain * (1.0 - bark_retain));

        // Single-pass dominant-tile Steep Bark POM + 4-step horizon self-shadowing (0..10 m, C1 seam-faded).
        vec2 uv_shift_m = vec2(0.0);
        if (pine && u_has_log_pine_disp > 0.5 && !is_fracture_tip && bark_retain > 0.01 && cam_dist < 10.0) {
            vec2 span = vec2(v_log_perimeter, 2.0);
            vec2 tile = floor(UV / span + 0.5);
            vec2 local = UV / span - tile;
            vec2 pom_phase = smoothstep(vec2(-0.125), vec2(0.125), local);
            float seam_fade = (1.0 - 4.0 * pom_phase.x * (1.0 - pom_phase.x))
                            * (1.0 - 4.0 * pom_phase.y * (1.0 - pom_phase.y));
            vec3 t_n = normalize(TANGENT);
            vec3 b_n = normalize(BINORMAL);
            vec3 v_ts = vec3(dot(VIEW, t_n), dot(VIEW, b_n), dot(VIEW, NORMAL));
            float collar_free = 1.0 - clamp(v_parent_chart.z, 0.0, 1.0);
            float pom_w = (1.0 - smoothstep(5.0, 10.0, cam_dist))
                        * collar_free * bark_retain * smoothstep(0.22, 0.58, v_ts.z) * seam_fade;
            if (pom_w > 0.002) {
                vec2 dom_side = step(vec2(0.0), local);
                vec2 dom_coord = (local + 1.0 - dom_side) * span * 0.5;
                dom_coord.x += fract((tile.y + dom_side.y) * GOLDEN_RATIO_FRAC);
                vec2 disp_dx = snag_dx * 0.5;
                vec2 disp_dy = snag_dy * 0.5;
                float eff_depth = 0.020 * pom_w;
                vec2 delta_uv = ((v_ts.xy / max(v_ts.z, 0.35)) * eff_depth) / 6.0;
                vec2 cur_uv = dom_coord;
                vec2 prev_uv = dom_coord;
                float cur_layer = 0.0;
                float prev_layer = 0.0;
                float cur_h = textureGrad(u_log_pine_disp, cur_uv, disp_dx, disp_dy).r;
                float prev_h = cur_h;
                for (int step_i = 0; step_i < 6; step_i++) {
                    if (cur_layer >= (1.0 - cur_h)) {
                        break;
                    }
                    prev_uv = cur_uv;
                    prev_layer = cur_layer;
                    prev_h = cur_h;
                    cur_uv -= delta_uv;
                    cur_layer += (1.0 / 6.0);
                    cur_h = textureGrad(u_log_pine_disp, cur_uv, disp_dx, disp_dy).r;
                }
                float after_d = (1.0 - cur_h) - cur_layer;
                float before_d = (1.0 - prev_h) - prev_layer;
                float sec_w = clamp(-after_d / max(before_d - after_d, 0.0001), 0.0, 1.0);
                vec2 hit_uv = mix(cur_uv, prev_uv, sec_w);
                float hit_h = mix(cur_h, prev_h, sec_w);
                uv_shift_m = (hit_uv - dom_coord) * 2.0;

                vec3 sun_dir_w = normalize(vec3(u_cloud_shadow_ray.x, 1.0, u_cloud_shadow_ray.z));
                vec3 sun_view = normalize((VIEW_MATRIX * vec4(sun_dir_w, 0.0)).xyz);
                vec3 l_ts = vec3(dot(sun_view, t_n), dot(sun_view, b_n), dot(sun_view, NORMAL));
                float l_gate = smoothstep(0.05, 0.24, l_ts.z);
                if (l_gate > 0.002) {
                    float max_rise = max(1.0 - hit_h, 0.02);
                    vec2 l_ray = (l_ts.xy / max(l_ts.z, 0.28)) * (eff_depth * 1.45);
                    float max_occ = 0.0;
                    for (int sh_i = 1; sh_i <= 4; sh_i++) {
                        float frac = float(sh_i) * 0.25;
                        vec2 sh_uv = hit_uv + l_ray * (frac * max_rise);
                        float sh_h = textureGrad(u_log_pine_disp, sh_uv, disp_dx, disp_dy).r;
                        float ray_h = hit_h + frac * max_rise;
                        float occ = (sh_h - ray_h) * (1.0 - frac * 0.45);
                        max_occ = max(max_occ, occ);
                    }
                    float raw_pom_shadow = 1.0 - clamp(max_occ * 2.1, 0.0, 0.40) * pom_w * l_gate;
                    pom_shadow = mix(1.0, raw_pom_shadow, bark_retain * collar_free);
                }
            }
        }

        vec2 slope;
        sample_deadwood_charts(
            false, pine, snag, bark_retain, v_log_chart, v_log_perimeter, u_weathered_scan, u_fallen_stem, v_inst_color,
            surface_p,
            u_albedo_tex, u_normal_tex, u_roughness_tex,
            u_stripped_albedo, u_stripped_normal, u_stripped_orm_tex,
            u_log_pine_albedo, u_log_pine_normal, u_log_pine_orm_tex,
            u_log_aspen_albedo, u_log_aspen_normal, u_log_aspen_orm_tex,
            UV + uv_shift_m, snag_dx, snag_dy, alb, slope, rgh, snag_ao);
        if (v_parent_chart.z > 0.0) {
            vec3 parent_color;
            vec2 parent_slope;
            float parent_roughness;
            float parent_ao;
            sample_deadwood_charts(
                true, pine, snag, bark_retain, v_log_chart, v_log_perimeter, u_weathered_scan, u_fallen_stem, v_inst_color,
                surface_p,
                u_albedo_tex, u_normal_tex, u_roughness_tex,
                u_stripped_albedo, u_stripped_normal, u_stripped_orm_tex,
                u_log_pine_albedo, u_log_pine_normal, u_log_pine_orm_tex,
                u_log_aspen_albedo, u_log_aspen_normal, u_log_aspen_orm_tex,
                v_parent_chart.xy, parent_snag_dx, parent_snag_dy, parent_color, parent_slope, parent_roughness, parent_ao);
            parent_slope = rotate_parent_slope(parent_slope, dpdx, dpdy, parent_snag_dx, parent_snag_dy, TANGENT, BINORMAL);
            alb = mix(alb, parent_color, v_parent_chart.z);
            slope = mix(slope, parent_slope, v_parent_chart.z);
            rgh = mix(rgh, parent_roughness, v_parent_chart.z);
            snag_ao = mix(snag_ao, parent_ao, v_parent_chart.z);
        }
        if (is_fracture_tip) {
            // Weathered splintered heartwood on broken branch & twig stub tips [D].
            float grain_n = foliage_fbm4(surface_p * 11.5 + vec3(4.3, 1.9, 7.1));
            float tip_luma = linear_luma(alb);
            float grain_t = clamp(smoothstep(0.015, 0.095, tip_luma) * 0.65 + grain_n * 0.35, 0.0, 1.0);
            if (pine) {
                vec3 warm_tip = mix(vec3(0.085, 0.068, 0.048), vec3(0.245, 0.205, 0.150), grain_t);
                vec3 silver_tip = vec3(linear_luma(warm_tip)) * vec3(1.04, 1.01, 0.96);
                alb = mix(warm_tip, silver_tip, clamp(0.30 + 0.45 * loss, 0.0, 0.78));
            } else {
                vec3 warm_aspen_tip = mix(vec3(0.115, 0.110, 0.098), vec3(0.245, 0.235, 0.212), grain_t);
                vec3 silver_aspen_tip = vec3(linear_luma(warm_aspen_tip)) * vec3(1.03, 1.01, 0.97);
                alb = mix(warm_aspen_tip, silver_aspen_tip, clamp(0.25 + 0.40 * loss, 0.0, 0.70));
            }
            slope *= 1.55;
            snag_ao = mix(0.68, 0.96, grain_t);
        } else {
            alb *= (1.0 - (standing ? 0.10 : 0.06) * peel_edge);
        }
        slope *= 1.38;
        vec2 n_xy = clamp(slope * 2.0, vec2(-0.99), vec2(0.99));
        nrm = vec3(0.5 + 0.5 * n_xy, 0.5 + 0.5 * sqrt(max(0.0, 1.0 - dot(n_xy, n_xy))));
        float snag_detail_w = (1.0 - smoothstep(6.0, 14.0, cam_dist)) * (is_fracture_tip ? 0.0 : 1.0);
        if (snag_detail_w > 0.002) {
            apply_triplanar_bark_detail(
                u_detail_albedo, u_detail_normal, surface_p, d_sp_dx, d_sp_dy,
                tri_w, snag_detail_w, 0.10, 0.35,
                VIEW_MATRIX, TANGENT, BINORMAL, alb, nrm);
        }
    } else if (is_cut_face) {
        if (is_branch_cut) {
            alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy).rgb;
            rgh = textureGrad(u_roughness_tex, uv, uv_dx, uv_dy).g;
            nrm = u_has_normal > 0.5 ? textureGrad(u_normal_tex, uv, uv_dx, uv_dy).rgb : vec3(0.5, 0.5, 1.0);
            float cut_luma = linear_luma(alb);
            float grain_t = smoothstep(0.015, 0.075, cut_luma);
            vec3 warm_split = mix(vec3(0.065, 0.052, 0.038), vec3(0.225, 0.185, 0.132), grain_t);
            vec3 weathered_split = mix(warm_split, vec3(linear_luma(warm_split)) * vec3(1.04, 1.01, 0.96), 0.28);
            alb = mix(alb * 2.2, weathered_split, 0.72);
        } else {
            // Organic weathered wind-snapped conifer end-grain heartwood (u_fallen_stem >= 2.5):
            // calibrated directly in linear space (0.18-0.28) without high-contrast radial ring boost [D].
            alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy).rgb * u_albedo_color.rgb;
            rgh = u_has_roughness > 0.5
                ? dot(textureGrad(u_roughness_tex, uv, uv_dx, uv_dy), u_roughness_mask) * u_roughness
                : u_roughness;
            nrm = u_has_normal > 0.5 ? textureGrad(u_normal_tex, uv, uv_dx, uv_dy).rgb : vec3(0.5, 0.5, 1.0);
            nrm_depth = u_has_normal > 0.5 ? u_normal_scale : 1.0;
            float age_t = smoothstep(0.35, 0.85, v_inst_color.r);
            vec3 silver_cap = vec3(linear_luma(alb)) * vec3(1.04, 1.01, 0.96);
            alb = mix(alb, silver_cap, age_t * 0.38);
        }
    } else {
        alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy).rgb * u_albedo_color.rgb;
        rgh = u_has_roughness > 0.5
            ? dot(textureGrad(u_roughness_tex, uv, uv_dx, uv_dy), u_roughness_mask) * u_roughness
            : u_roughness;
        nrm = u_has_normal > 0.5 ? textureGrad(u_normal_tex, uv, uv_dx, uv_dy).rgb : vec3(0.5, 0.5, 1.0);
        nrm_depth = u_has_normal > 0.5 ? u_normal_scale : 1.0;

        if (u_branch_collar > 0.5 && v_parent_chart.z > 0.0) {
            float parent = v_parent_chart.z;
            vec3 color = textureGrad(u_albedo_tex, collar_uv, collar_dx, collar_dy).rgb;
            alb = mix(alb, color * u_albedo_color.rgb, parent);
            if (u_has_normal > 0.5) {
                vec2 slope = textureGrad(u_normal_tex, collar_uv, collar_dx, collar_dy).rg - 0.5;
                slope = rotate_parent_slope(slope, dpdx, dpdy, collar_dx, collar_dy, TANGENT, BINORMAL);
                nrm.xy = mix(nrm.xy, slope + 0.5, parent);
            }
            if (u_has_roughness > 0.5) {
                vec4 rough = textureGrad(u_roughness_tex, collar_uv, collar_dx, collar_dy);
                rgh = mix(rgh, dot(rough, u_roughness_mask) * u_roughness, parent);
            }
        }

        float detail_w = 1.0 - smoothstep(8.0, 22.0, cam_dist);
        apply_triplanar_bark_detail(
            u_detail_albedo, u_detail_normal, surface_p, d_sp_dx, d_sp_dy,
            tri_w, detail_w, 0.42, 0.65,
            VIEW_MATRIX, TANGENT, BINORMAL, alb, nrm);
    }

    // Shigo branch-bark-ridge collar creasing across branch-trunk junctions.
    float collar_crease = (u_branch_collar > 0.5 || u_snag_grain > 0.5)
        ? (4.0 * v_parent_chart.z * (1.0 - v_parent_chart.z)) : 0.0;
    nrm.xy = clamp(vec2(0.5) + (nrm.xy - vec2(0.5)) * (1.0 + 0.35 * collar_crease), vec2(0.01), vec2(0.99));
    float collar_ao = mix(1.0, 0.74, collar_crease);

    float h_above = max(v_height_m, 0.0);
    vec3 ground_col, moss_col;
    float ground_moss_n;
    eval_ground_collar_palette(u_ground_dirt, u_ground_moss, surface_p, v_world_norm, ground_col, moss_col, ground_moss_n);
    float ao_noise = (foliage_fbm4(surface_p * 4.5 + vec3(1.9, 0.4, 3.7)) - 0.5) * 0.08;
    float h_ao = max(h_above + ao_noise, 0.0);
    float elev_asl = u_asl_datum_m + surface_p.y;
    bool has_deadwood_snow = (u_is_deadwood > 0.5 || u_snag_grain > 0.5);
    float prop_snow_amt = has_deadwood_snow
        ? sample_prop_snow_amt(
            u_snow_lut_tex, u_snow_lut_enabled, elev_asl,
            u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, v_world_norm, u_prop_snow_cover)
        : 0.0;
    float deadwood_snow_lift = has_deadwood_snow ? smoothstep(0.08, 0.45, prop_snow_amt) : 0.0;
    float dw_ao_floor = is_cut_face ? 0.78 : 0.62;
    float contact_ao = u_is_deadwood > 0.5
        ? mix(mix(dw_ao_floor, 1.0, smoothstep(0.0, 0.18, h_ao)), 1.0, deadwood_snow_lift * 0.85)
        : mix(0.56, 1.0, smoothstep(0.0, 0.34, h_ao));

    if (u_is_deadwood > 0.5 && u_fallen_stem < 1.5) {
        float dl = linear_luma(alb);
        if (u_is_stick < 0.5) {
            if (!is_aspen_snag) {
                // Contrast-preserving warm flaky-bark & checked weathered wood curve for dark pine deadwood,
                // skipping calibrated PersonalWood scans (u_weathered_scan > 0.5) and pale aspen deadwood.
                float dark_dw_t = (1.0 - smoothstep(0.11, 0.165, dl)) * (1.0 - step(0.5, u_weathered_scan));
                float sun_up = smoothstep(0.25, 0.85, v_world_norm.y);
                if (dark_dw_t > 0.002) {
                    float target_l = pow(clamp(dl / 0.155, 0.0001, 1.0), 0.84) * 0.155;
                    float gain = clamp(target_l / max(dl, 0.006), 1.0, 2.2);
                    vec3 lifted = alb * gain;
                    float ll = linear_luma(lifted);
                    vec3 warm_wood = vec3(ll * 1.12, ll * 0.96, ll * 0.78);
                    vec3 target_dw = mix(lifted, warm_wood, 0.42);
                    alb = mix(alb, target_dw, dark_dw_t);
                }
                float dl_post = linear_luma(alb);
                float silver_var = foliage_fbm4(surface_p * 1.6 + vec3(4.3, 1.1, 8.7));
                float ridge_mask = smoothstep(0.035, 0.095, dl_post);
                float sun_silver_w = sun_up * (0.12 + 0.06 * silver_var) * ridge_mask;
                vec3 warm_silver = vec3(dl_post * 1.06, dl_post * 1.02, dl_post * 0.96);
                alb = mix(alb, warm_silver, sun_silver_w);
            }
            float dw_crevice = 1.0 - smoothstep(0.025, 0.075, dl);
            alb *= 1.0 - dw_crevice * 0.22;

            float dw_moss_n = foliage_fbm4(surface_p * 2.1 + vec3(7.3, 2.1, 4.9));
            float up_dw = smoothstep(0.22, 0.78, v_world_norm.y) * mix(0.65, 1.0, clamp(-v_world_norm.z, 0.0, 1.0));
            float dw_moss = up_dw * smoothstep(0.54, 0.80, dw_moss_n) * 0.26 * (1.0 - deadwood_snow_lift);
            vec3 dw_moss_col = mix(moss_col * 0.85, moss_col * 1.15, foliage_fbm4(surface_p * 3.7));
            alb = mix(alb, dw_moss_col, dw_moss);
            rgh = mix(rgh, 0.95, dw_moss);
        } else {
            vec3 stick_wood = vec3(dl * 1.04, dl * 0.98, dl * 0.90);
            alb = mix(alb, stick_wood, 0.35);
            rgh = max(rgh, 0.93);
        }
    }

    if (u_is_deadwood < 0.5) {
        float tree_h_warp = max(h_above + (ground_moss_n - 0.5) * 0.10, 0.0);
        float seam = 1.0 - smoothstep(0.0, u_blend_height * 0.92, tree_h_warp);
        float up_root = smoothstep(0.05, 0.65, v_world_norm.y);
        float bark_moss = (1.0 - smoothstep(0.04, u_blend_height * 1.15, h_above))
            * clamp(0.30 + 0.70 * up_root, 0.0, 1.0)
            * smoothstep(0.42, 0.74, ground_moss_n + seam * 0.25) * 0.46;
        vec3 seam_col = mix(ground_col, moss_col, clamp(bark_moss + up_root * 0.35 * seam, 0.0, 1.0));
        alb = mix(alb, seam_col, clamp(max(seam * 0.46, bark_moss), 0.0, 0.56));
        rgh = mix(rgh, 0.94, clamp(max(seam, bark_moss) * 0.72, 0.0, 1.0));
    } else if (u_fallen_stem < 1.5) {
        float dw_edge = max(h_above + (ground_moss_n - 0.5) * 0.09, 0.0);
        float dw_seam = (1.0 - smoothstep(0.0, 0.24, dw_edge))
                      * (1.0 - smoothstep(0.40, 0.78, v_world_norm.y))
                      * (1.0 - deadwood_snow_lift);
        vec3 dw_bed = mix(ground_col, moss_col * 0.70, smoothstep(0.55, 0.85, ground_moss_n) * 0.22);
        alb = mix(alb, dw_bed, dw_seam * 0.70);
        rgh = mix(rgh, 0.96, dw_seam * 0.75);
    }

    alb *= contact_ao;
    if (u_fallen_stem < 0.5 && u_snag_grain < 0.5) {
        alb *= v_inst_color.rgb;
    }
    if (v_inst_color.a < 0.35) {
        float char_mask = 1.0 - smoothstep(0.20, 0.35, v_inst_color.a);
        float char_streak = smoothstep(0.32, 0.68, foliage_fbm4(surface_p * vec3(1.9, 0.48, 1.9) + vec3(3.7, 1.1, 8.3)));
        alb = apply_lightning_char_tint(alb, char_mask * mix(ASPEN_CHAR_MIN_MASK, ASPEN_CHAR_MAX_MASK, char_streak));
        rgh = mix(rgh, 0.97, char_mask * 0.85);
    }

    rgh = max(rgh, 0.85);
    float char_spec_atten = v_inst_color.a < 0.35 ? (0.20 + 0.80 * smoothstep(0.20, 0.35, v_inst_color.a)) : 1.0;
    float spec_val = u_specular * char_spec_atten;
    float snow_free = 1.0 - smoothstep(0.15, 0.65, prop_snow_amt);
    float rain_exposure = smoothstep(-0.20, 0.45, v_world_norm.y) * snow_free;
    float runnel_n = foliage_fbm4(surface_p * 3.8 + vec3(1.9, 5.1, 3.3));
    float bark_ridge_h = clamp(linear_luma(alb) * 6.5 + 0.18 * (runnel_n - 0.5), 0.0, 1.0);
    float rain_film = smoothstep(0.35, 0.85, v_world_norm.y) * smoothstep(0.35, 0.78, bark_ridge_h) * snow_free;
    float wet_rgh_floor = mix(0.46, 0.18, rain_film);
    float wet_spec_target = mix(0.20, 0.48, rain_film);
    apply_rain_wetness(alb, rgh, spec_val, u_rain_wetness, 0.78, rain_exposure, wet_rgh_floor, wet_spec_target);

    vec3 snow_backlight = vec3(0.0);
    float snow_cap = 0.0;
    if (has_deadwood_snow) {
        snow_cap = apply_prop_snow_cap(
            u_snow_tex, surface_p, d_sp_dx, d_sp_dy, v_world_norm, tri_w,
            h_above, elev_asl, prop_snow_amt, u_prop_snow_melt,
            0.0, contact_ao, deadwood_snow_lift, 0.0, false, false,
            alb, nrm, rgh, spec_val, snow_backlight);
        if (u_is_stick > 0.5 && prop_snow_amt > 0.04) {
            float stick_dust = smoothstep(0.04, 0.38, prop_snow_amt)
                * (1.0 - smoothstep(0.02, 0.09, h_above))
                * smoothstep(-0.20, 0.35, v_world_norm.y);
            if (stick_dust > 0.002) {
                vec3 raw_dust_alb = textureGrad(u_snow_tex, surface_p.xz * 0.16, d_sp_dx.xz * 0.16, d_sp_dy.xz * 0.16).rgb;
                vec3 dust_alb = eval_prop_snow_albedo(u_snow_tex, raw_dust_alb, u_prop_snow_melt);
                alb = mix(alb, dust_alb, stick_dust * 0.75);
                rgh = mix(rgh, 0.84, stick_dust * 0.75);
                spec_val = mix(spec_val, 0.06, stick_dust * 0.75);
                snow_backlight = max(snow_backlight, vec3(0.32, 0.42, 0.54) * mix(0.78, 1.0, 1.0 - clamp(u_prop_snow_melt, 0.0, 1.0)) * stick_dust * 0.75);
            }
        }
        pom_shadow = mix(pom_shadow, 1.0, snow_cap);
    }

    v_pom_shadow = pom_shadow;
    ALBEDO = alb;
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    SPECULAR = spec_val;
    v_mat_specular = spec_val;
    BACKLIGHT = snow_backlight;
    METALLIC = u_metallic;
    NORMAL_MAP = nrm;
    NORMAL_MAP_DEPTH = nrm_depth;
    AO = 1.0;
    if (u_snag_grain > 0.5) {
        AO = mix(snag_ao * collar_ao, 1.0, snow_cap * 0.85);
        AO_LIGHT_AFFECT = 0.24;
    } else if (u_has_ao > 0.5) {
        AO = dot(textureGrad(u_ao_tex, uv, uv_dx, uv_dy), u_ao_mask);
        if (u_branch_collar > 0.5 && v_parent_chart.z > 0.0) {
            vec4 occlusion = textureGrad(u_ao_tex, collar_uv, collar_dx, collar_dy);
            AO = mix(AO, dot(occlusion, u_ao_mask), v_parent_chart.z);
        }
        AO *= collar_ao;
        AO_LIGHT_AFFECT = max(u_ao_light_affect, collar_crease > 0.01 ? 0.24 : 0.0);
    } else if (collar_crease > 0.01) {
        AO = collar_ao;
        AO_LIGHT_AFFECT = 0.24;
    }
}

void light() {
    float atten = LIGHT_IS_DIRECTIONAL ? (ATTENUATION * v_pom_shadow) : ATTENUATION;
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, atten, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
