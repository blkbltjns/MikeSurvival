// Shared aspen/deciduous billboard impostor body included by deciduous_impostor_near.gdshader and deciduous_impostor_far.gdshader.
// Vertex COLOR packing:
//   RGB = bark color tint (R < 0.8 flags lightning-charred stem)
//   A   = variant selector (< 0.5 variant 0, >= 0.5 variant 1)

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"
#include "res://Shaders/aspen_season.gdshaderinc"

uniform sampler2D u_albedo : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_crown_geometry : filter_linear_mipmap, repeat_disable;
uniform vec4 u_albedo_color : source_color = vec4(1.0);
#ifdef IS_FAR_RING
uniform float u_impostor_fade_in_m = 276.0;
uniform float u_impostor_fade_out_m = 1320.0;
#endif
uniform vec2 u_world_origin_xz = vec2(0.0);
uniform float u_aspen_leaf_frac = 1.0;
uniform float u_aspen_autumn_frac = 0.0;
uniform float u_aspen_spring_frac = 0.0;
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
varying vec3 v_scene_pos_m;
varying vec3 v_side;
varying vec3 v_up;
varying float v_width_height;
varying vec2 v_season;
varying vec3 v_bark_color;
varying float v_mat_specular;

float eval_aspen_impostor_snow_amt(float scene_y) {
    if (u_snow_lut_enabled > 0.5) {
        float swe_m = sample_snow_lut_flat_shade_swe(
            u_snow_lut_tex, u_asl_datum_m + scene_y,
            u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.50);
        return smoothstep(0.015, 0.12, swe_m);
    }
    return smoothstep(0.08, 0.72, u_prop_snow_cover);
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
    // build_aspens.py uses a 10 x 20 field with a 17.5-unit tree.
    float across = (UV.x - 0.5) * (10.0 / 17.5);
    VERTEX = vec3(local_dir.y * across, (IMPOSTOR_TILE_V_TOP - UV.y) / IMPOSTOR_TILE_V_SPAN, -local_dir.x * across);
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
#ifdef IS_FAR_RING
    vec3 rel = inst_scene - MAIN_CAM_INV_VIEW_MATRIX[3].xyz;
    v_cam_dist = length(rel);
    v_fade_wobble = eval_impostor_fade_wobble(rel);
#endif
    float az = fract(atan(local_dir.x, local_dir.y) / TAU) * 8.0;
    v_crown = vec4(floor(az), mod(floor(az) + 1.0, 8.0), fract(az), step(0.5, COLOR.a));
    v_side = (VIEW_MATRIX * vec4(side, 0.0)).xyz;
    v_up = (VIEW_MATRIX * vec4(axis, 0.0)).xyz;
    v_width_height = length(MODEL_MATRIX[0].xyz) / max(length(MODEL_MATRIX[1].xyz), 1e-4);
    v_bark_color = COLOR.rgb;
    v_season = aspen_season(inst_scene.xz + u_world_origin_xz, u_aspen_leaf_frac, u_aspen_autumn_frac);
    if (u_aspen_leaf_frac <= 0.02) {
        v_season.x = 0.0;
    }
}

void sample_aspen(vec2 uv, float mip, float leaf_frac, out vec4 leaf, out vec4 wood, out vec2 n) {
    vec2 stem_uv = uv + vec2(0.0, 0.5);
    leaf = textureLod(u_albedo, uv, mip);
    wood = textureLod(u_albedo, stem_uv, mip);
    vec2 nl = textureLod(u_crown_geometry, uv, mip).rg;
    vec3 nw = textureLod(u_crown_geometry, stem_uv, mip).rgb;
    leaf.a *= leaf_frac;
    wood.a = mix(wood.a, nw.b, leaf_frac);
    n = (nl * 2.0 - 1.0) * leaf.a + (nw.rg * 2.0 - 1.0) * wood.a;
    leaf.rgb *= leaf.a;
    wood.rgb *= wood.a;
}

void fragment() {
    v_mat_specular = 0.5;
    vec2 grid = vec2(0.125, 0.25);
    vec2 tile = vec2(textureSize(u_albedo, 0)) * grid;
    vec2 dx = dFdx(UV * tile);
    vec2 dy = dFdy(UV * tile);
    float rho2 = max(dot(dx, dx), dot(dy, dy));
    float mip = clamp(0.5 * log2(max(1.0, rho2)) - 0.65, 0.0, 7.0);
#ifdef IS_FAR_RING
    if (impostor_ring_should_discard(v_cam_dist, u_impostor_fade_in_m, u_impostor_fade_out_m, v_fade_wobble, FRAGCOORD.xy)) {
        discard;
    }
#endif
    vec2 guard = 0.5 * exp2(ceil(mip)) / max(tile, vec2(1.0));
    vec2 local_uv = clamp(UV, guard, vec2(1.0) - guard);
    vec4 l0, l1, b0, b1;
    vec2 n0, n1;
    sample_aspen((local_uv + v_crown.xw) * grid, mip, v_season.x, l0, b0, n0);
    sample_aspen((local_uv + v_crown.yw) * grid, mip, v_season.x, l1, b1, n1);
    vec4 leaf = mix(l0, l1, v_crown.z);
    vec4 wood = mix(b0, b1, v_crown.z);
    float coverage = leaf.a + wood.a;
    if (coverage <= 0.0) {
        discard;
    }
    float foliage = leaf.a / coverage;
    vec2 n = mix(n0, n1, v_crown.z) / coverage;
    NORMAL = normalize(v_side * n.x + v_up * (n.y * v_width_height) +
        cross(v_side, v_up) * sqrt(max(0.001, 1.0 - dot(n, n))));

    float crown_start = mix(0.357, 0.336, v_crown.w);
    float crown_y = clamp(((IMPOSTOR_TILE_V_TOP - UV.y) / IMPOSTOR_TILE_V_SPAN - crown_start) / (1.0 - crown_start), 0.0, 1.0);
    float sprig_var = clamp(foliage_vnoise3(vec3(v_scene_pos_m.xz + u_world_origin_xz, v_scene_pos_m.y) * 1.45) * 1.25 - 0.125, 0.0, 1.0);
    float gold;
    vec3 leaves = aspen_leaf_albedo(
        leaf.rgb / max(leaf.a, 1e-5), u_albedo_color.rgb, u_aspen_spring_frac,
        v_season.y, sprig_var, crown_y, gold);
    vec3 bark = eval_aspen_impostor_bark(wood.rgb / max(wood.a, 1e-5), v_bark_color);
    if (v_bark_color.r < 0.8) {
        bark = apply_lightning_char_tint(bark, 0.5 * (ASPEN_CHAR_MIN_MASK + ASPEN_CHAR_MAX_MASK));
    }
    float upward = dot(NORMAL, VIEW_MATRIX[1].xyz);
    float dust = eval_aspen_impostor_snow_amt(v_scene_pos_m.y) * smoothstep(0.06, 0.82, upward)
               * 0.35 * mix(1.0, 0.45, clamp(u_prop_snow_melt, 0.0, 1.0));
    ALBEDO = mix(mix(bark, vec3(0.76, 0.80, 0.86), dust), leaves, foliage);
    ALPHA = coverage;
    ALPHA_HASH_SCALE = 1.0;
    ROUGHNESS = mix(mix(0.92, 0.84, dust), 0.68, foliage);
    float spec_val = mix(mix(0.05, 0.06, dust), 0.10, foliage);
    SPECULAR = spec_val;
    v_mat_specular = spec_val;
    vec3 bl = mix(vec3(0.26, 0.32, 0.12), vec3(0.34, 0.38, 0.14), u_aspen_spring_frac * 0.70);
    BACKLIGHT = mix(bl, vec3(0.52, 0.36, 0.08), gold * 0.88) * foliage;
    METALLIC = 0.0;
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
