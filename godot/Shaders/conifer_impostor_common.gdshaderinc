// Shared conifer billboard impostor body included by conifer_impostor_near.gdshader and conifer_impostor_far.gdshader.
// Vertex COLOR packing:
//   RGB = inter-tree foliage tint variation about CONIFER_TINT_MEAN
//   A   = floor(A * 4) = atlas species/sapling row [0..3]; fract(A * 4) = packed stem-radius fit ratio

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"
#include "res://Shaders/conifer_fit.gdshaderinc"

const vec3 CONIFER_TINT_MEAN = vec3(0.63, 0.69, 0.59);
const float CONIFER_SAPLING_ROW_MIN = 2.5;

uniform sampler2D u_albedo : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_crown_geometry : filter_linear_mipmap, repeat_disable;
uniform sampler2D u_shadow_mask : filter_linear_mipmap, repeat_disable;

#ifdef IS_FAR_RING
uniform float u_impostor_fade_in_m = 276.0;
uniform float u_impostor_fade_out_m = 1320.0;
#endif
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;

#ifdef IS_FAR_RING
varying float v_cam_dist;
varying float v_fade_wobble;
#endif

varying vec4 v_crown;
varying vec3 v_inst_color;
varying vec3 v_scene_pos_m;
varying vec3 v_crown_side;
varying vec3 v_crown_up;
varying float v_stem_ratio;
varying float v_width_height;
varying float v_light_elevation;
varying float v_snow_dust;
varying float v_mat_specular;

float eval_conifer_impostor_snow_amt(float scene_y) {
    // Hedstrom & Pomeroy (1998) / Storck et al. (2002) canopy snow unloading across +0.8..+4.8 C.
    float melt_atten = 1.0 - smoothstep(0.35, 0.85, u_prop_snow_melt);
    if (melt_atten <= 0.001) {
        return 0.0;
    }
    if (u_snow_lut_enabled > 0.5) {
        float swe_m = sample_snow_lut_flat_shade_swe(
            u_snow_lut_tex, u_asl_datum_m + scene_y,
            u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.50);
        return smoothstep(0.06, 0.28, swe_m) * melt_atten;
    }
    return smoothstep(0.08, 0.72, u_prop_snow_cover) * melt_atten;
}

void vertex() {
    vec3 inst_scene = MODEL_MATRIX[3].xyz;
    vec3 axis = normalize(MODEL_MATRIX[1].xyz);
    vec3 look = IN_SHADOW_PASS ? INV_VIEW_MATRIX[2].xyz : MAIN_CAM_INV_VIEW_MATRIX[3].xyz - inst_scene;
    vec3 side = cross(axis, look);
    side = dot(side, side) > 1e-6 ? normalize(side) : normalize(MODEL_MATRIX[0].xyz);
    vec3 facing = cross(side, axis);
    vec2 local_dir = vec2(dot(facing, normalize(MODEL_MATRIX[0].xyz)),
                          dot(facing, normalize(MODEL_MATRIX[2].xyz)));
    float row = clamp(floor(COLOR.a * 4.0), 0.0, 3.0);
    float packed_ratio = fract(COLOR.a * 4.0);
    v_stem_ratio = max(packed_ratio / max(1.0 - packed_ratio, 1e-4), 1e-4);
    v_width_height = length(MODEL_MATRIX[0].xyz) / max(length(MODEL_MATRIX[1].xyz), 1e-4);

    // Atlas framing in source metres. The short, spreading sapling uses twice the horizontal field.
    float span = (row > CONIFER_SAPLING_ROW_MIN ? 20.0 : 10.0) / 19.425;
    float offset = (UV.x - 0.5) * span;
    VERTEX = vec3(local_dir.y * offset, (IMPOSTOR_TILE_V_TOP - UV.y) / IMPOSTOR_TILE_V_SPAN, -local_dir.x * offset);
    v_light_elevation = 0.0;
    if (IN_SHADOW_PASS) {
        float elevation = atan(dot(axis, look) * v_width_height, length(cross(axis, look)));
        vec3 up = vec3(-local_dir.x * sin(elevation), cos(elevation), -local_dir.y * sin(elevation));
        VERTEX.y = 0.5;
        VERTEX += up * ((0.5 - UV.y) * 22.2 / 19.425);
        v_light_elevation = clamp(elevation * (6.0 / PI), 0.0, 3.0);
    }
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
#ifdef IS_FAR_RING
    vec3 rel = inst_scene - MAIN_CAM_INV_VIEW_MATRIX[3].xyz;
    v_cam_dist = length(rel);
    v_fade_wobble = eval_impostor_fade_wobble(rel);
#endif
    float az = fract(atan(local_dir.x, local_dir.y) / TAU) * 8.0;
    v_crown = vec4(floor(az), mod(floor(az) + 1.0, 8.0), fract(az), row);
    v_crown_side = (VIEW_MATRIX * vec4(side, 0.0)).xyz;
    v_crown_up = (VIEW_MATRIX * vec4(axis, 0.0)).xyz;
    v_inst_color = COLOR.rgb / CONIFER_TINT_MEAN;
}

void fragment() {
    v_mat_specular = 0.5;
    v_snow_dust = 0.0;
    vec2 grid = vec2(0.125, 0.25);
    vec2 tile_px = vec2(textureSize(u_albedo, 0)) * grid;
    vec2 dx_px = dFdx(UV * tile_px);
    vec2 dy_px = dFdy(UV * tile_px);
    float rho2 = max(dot(dx_px, dx_px), dot(dy_px, dy_px));
    float base_mip = 0.5 * log2(max(1.0, rho2));
    float mip = clamp(base_mip - 0.65, 0.0, 7.0);
    float shadow_mip = clamp(base_mip, 0.0, 7.0);
#ifdef IS_FAR_RING
    if (impostor_ring_should_discard(v_cam_dist, u_impostor_fade_in_m, u_impostor_fade_out_m, v_fade_wobble, FRAGCOORD.xy)) {
        discard;
    }
#endif

    // Invert the projected stem fit on mature conifer rows; crown edge stays fixed.
    vec2 uv = UV;
    bool is_sapling = v_crown.w >= CONIFER_SAPLING_ROW_MIN;
    float r = abs(UV.x - 0.5) * 10.0;
    if (!is_sapling && r < CONIFER_CROWN_RADIUS_M) {
        float joint = CONIFER_COLLAR_RADIUS_M * v_stem_ratio;
        float src = r < joint
            ? r / max(v_stem_ratio, 1e-4)
            : CONIFER_COLLAR_RADIUS_M + (r - joint) * (CONIFER_CROWN_RADIUS_M - CONIFER_COLLAR_RADIUS_M)
              / max(CONIFER_CROWN_RADIUS_M - joint, 1e-4);
        uv.x = 0.5 + sign(UV.x - 0.5) * src * 0.1;
    }

    // Half-texel mip-inset clamp prevents neighboring atlas tiles from bleeding across borders at distance.
    vec2 guard = 0.5 * exp2(ceil(mip)) / max(tile_px, vec2(1.0));
    vec2 local_uv = clamp(uv, guard, vec2(1.0) - guard);
    vec2 uv0 = (local_uv + v_crown.xw) * grid;
    vec2 uv1 = (local_uv + v_crown.yw) * grid;
    vec4 a = textureLod(u_albedo, uv0, mip);
    vec4 b = textureLod(u_albedo, uv1, mip);
    float coverage = mix(a.a, b.a, v_crown.z);
    float w = v_crown.z * b.a / max(coverage, 0.0001);
    vec3 geo = mix(textureLod(u_crown_geometry, uv0, mip).rgb,
                   textureLod(u_crown_geometry, uv1, mip).rgb, w);
    vec2 n = geo.rg * 2.0 - 1.0;
    vec3 crown_face = cross(v_crown_side, v_crown_up);
    float stem_normal_ratio = is_sapling ? 1.0 : v_stem_ratio;
    float normal_scale = v_width_height * mix(stem_normal_ratio, 1.0, geo.b);
    NORMAL = normalize(v_crown_side * n.x + v_crown_up * (n.y * normal_scale) +
                       crown_face * sqrt(max(0.001, 1.0 - dot(n, n))));
    // Subtle upper-spire upward normal tilt so distant alpine crowns catch overhead sun and snow naturally [D].
    NORMAL = normalize(NORMAL + v_crown_up * (0.16 * geo.b * smoothstep(0.75, 0.08, UV.y)));
    float upward = dot(NORMAL, VIEW_MATRIX[1].xyz);

    vec3 needle_grade = is_sapling ? vec3(1.32, 1.04, 1.56) : vec3(1.06, 0.90, 0.92);
    vec3 inst_tint = mix(vec3(1.0), v_inst_color, 0.72);
    vec3 base_alb = mix(a.rgb, b.rgb, w) * mix(vec3(1.0), needle_grade, geo.b) * inst_tint;

    float snow_base = eval_conifer_impostor_snow_amt(v_scene_pos_m.y);
    float snow_dust = 0.0;
    if (snow_base > 0.001) {
        vec3 imp_p = vec3(UV.x * 3.8 + dot(v_inst_color, vec3(7.3, 11.1, 5.7)), UV.y * 6.0, v_crown.w * 2.3);
        float clump_n = foliage_vnoise3(imp_p) * 0.65
                      + foliage_vnoise3(imp_p * 2.7 + vec3(4.1, 1.7, 2.9)) * 0.35;
        float crown_top = mix(0.45, 1.0, smoothstep(0.75, 0.10, UV.y));
        float needle_up = smoothstep(-0.14, 0.34, upward + (clump_n - 0.5) * 0.18);
        float needle_snow = clamp(
            snow_base * needle_up * crown_top * smoothstep(0.24, 0.62, clump_n + snow_base * 0.38) * 0.90,
            0.0, 0.90);
        float wood_snow = clamp(snow_base * smoothstep(0.06, 0.68, upward) * 0.45, 0.0, 0.45);
        snow_dust = mix(wood_snow, needle_snow, geo.b);
    }
    v_snow_dust = snow_dust;
    ALBEDO = mix(base_alb, vec3(0.86, 0.90, 0.95), snow_dust);

    float trunk_band = smoothstep(0.62, 0.71, UV.y);
    float sap_thresh = mix(0.50, 0.24, trunk_band);
    float trunk_alpha = smoothstep(0.18, 0.30, coverage);
    ALPHA = is_sapling
        ? smoothstep(sap_thresh - 0.08, sap_thresh + 0.08, coverage)
        : mix(coverage, trunk_alpha, trunk_band);
    if (IN_SHADOW_PASS) {
        vec2 shadow_guard = 0.5 * exp2(ceil(shadow_mip)) / max(tile_px, vec2(1.0));
        vec2 shadow_local_uv = clamp(uv, shadow_guard, vec2(1.0) - shadow_guard);
        vec2 suv0 = (shadow_local_uv + v_crown.xw) * grid;
        vec2 suv1 = (shadow_local_uv + v_crown.yw) * grid;
        vec4 masks = mix(textureLod(u_shadow_mask, suv0, shadow_mip), textureLod(u_shadow_mask, suv1, shadow_mip), v_crown.z);
        int k = min(int(v_light_elevation), 2);
        ALPHA = mix(masks[k], masks[k + 1], v_light_elevation - float(k));
    }
    ALPHA_HASH_SCALE = 1.0;
    float foliage_rgh = mix(0.92, 0.90, geo.b);
    ROUGHNESS = mix(foliage_rgh, 0.84, snow_dust);
    float foliage_spec = mix(0.05, 0.045, geo.b);
    float spec_val = mix(foliage_spec, 0.06, snow_dust);
    SPECULAR = spec_val;
    v_mat_specular = spec_val;
    float rim_gate = clamp(smoothstep(0.18, 0.46, abs(UV.x - 0.5)) + smoothstep(0.35, 0.08, UV.y), 0.0, 1.0);
    vec3 needle_bl = vec3(0.28, 0.36, 0.07) * geo.b * mix(0.20, 1.0, rim_gate);
    vec3 dry_bl = needle_bl * (1.0 - smoothstep(0.0, 0.22, snow_dust));
    BACKLIGHT = mix(dry_bl, vec3(0.32, 0.42, 0.54), smoothstep(0.08, 0.35, snow_dust));
    float crown_ao = mix(0.50, 1.0, smoothstep(0.78, 0.14, UV.y))
                   * mix(0.78, 1.0, smoothstep(0.05, 0.48, abs(UV.x - 0.5)));
    AO = mix(mix(1.0, crown_ao, geo.b), 1.0, snow_dust * 0.75);
    AO_LIGHT_AFFECT = 0.28;
    METALLIC = 0.0;
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
    if (LIGHT_IS_DIRECTIONAL) {
        float dry_gate = 1.0 - smoothstep(0.0, 0.10, v_snow_dust);
        if (dry_gate > 0.002) {
            float ct = dot(VIEW, -LIGHT);
            float fwd_gate = smoothstep(0.20, 0.65, max(ct, 0.0));
            if (fwd_gate > 0.002) {
                // Henyey-Greenstein (1941) / Stenberg (1996) thin-needle forward scattering (g = 0.62) [D].
                const float G = 0.62;
                float hg = (1.0 - G * G) / (4.0 * PI * pow(max(1.0 + G * G - 2.0 * G * ct, 0.04), 1.5));
                float back_wrap = clamp((-dot(NORMAL, LIGHT) + 0.45) / 1.45, 0.0, 1.0);
                float eff_atten = ATTENUATION * sample_rockies_cloud_shadow(v_scene_pos_m);
                vec3 warm_trans = BACKLIGHT * ALBEDO * vec3(1.16, 0.88, 0.72);
                SPECULAR_LIGHT += LIGHT_COLOR * eff_atten * warm_trans * (hg * back_wrap * fwd_gate * 1.0 * dry_gate);
            }
        }
    }
}
