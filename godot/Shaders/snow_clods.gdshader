shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back;

// Displaced 3D snow clods scattered around footprints (driven by SnowClods3D).
// Per-instance packing:
//   INSTANCE_CUSTOM = deterministic world/stamp hash seeds (seedA, seedB, lobeMix, squash) in [0..1]
//   COLOR.rgb       = canopy-shaded snow albedo tint

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_atlas.gdshaderinc"
#include "res://Shaders/snow_surface_common.gdshaderinc"

uniform sampler2DArray albedo_arr : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2DArray normal_arr : filter_linear_mipmap_anisotropic, repeat_enable;
uniform float u_snow_freshness = 0.85;
uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.53);
uniform float u_sun_direct_frac = 0.88;
uniform float u_asl_datum_m = 2400.0;
uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);

varying vec3 v_scene_pos_m;
varying vec3 v_tri_pos;
varying vec3 v_world_nrm;
varying vec3 v_grain_coord;
varying float v_local_y;
varying float v_snow_glint;
varying float v_mat_specular;

vec3 hash13_clod(float p) {
    vec3 p3 = fract(vec3(p) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xxy + p3.yzz) * p3.zyx);
}

void vertex() {
    // Deterministic world-anchored seeds from INSTANCE_CUSTOM (invariant across repacks, recenters, and origin rebases).
    vec4 custom_seed = INSTANCE_CUSTOM;
    vec3 h1 = hash13_clod(custom_seed.x * 137.3 + custom_seed.w * 41.9 + 1.13);
    vec3 h2 = hash13_clod(custom_seed.y * 193.7 + custom_seed.z * 59.1 + 7.41);

    // Lightweight analytical 3-sin per-instance organic lobe swell + irregular aspect scale.
    vec3 squash = mix(vec3(0.74, 0.70, 0.74), vec3(1.26, 1.14, 1.26), h1);
    vec3 ph = h2 * TAU;
    const vec3 k1 = vec3(4.3, 2.7, -3.5);
    const vec3 k2 = vec3(-3.1, 5.2, 4.1);
    const vec3 k3 = vec3(5.6, -4.4, 3.8);
    float t1 = dot(VERTEX, k1) + ph.x;
    float t2 = dot(VERTEX, k2) + ph.y;
    float t3 = dot(VERTEX, k3) + ph.z;
    float disp = 0.085 * sin(t1) + 0.068 * sin(t2) + 0.052 * sin(t3);
    vec3 grad_d = k1 * (0.085 * cos(t1)) + k2 * (0.068 * cos(t2)) + k3 * (0.052 * cos(t3));
    vec3 grad_tan = grad_d - NORMAL * dot(grad_d, NORMAL);
    float gl = length(grad_tan);
    if (gl > 0.55) {
        grad_tan *= (0.55 / gl);
    }

    vec3 p0 = (VERTEX + NORMAL * disp) * squash;
    vec3 def_nrm = normalize(normalize(NORMAL - grad_tan) / squash);

    VERTEX = p0;
    NORMAL = def_nrm;

    // Physical-scale object-local micro-grain coordinates invariant across 54 m floating-origin rebases.
    vec3 clod_scale_m = vec3(
        length(MODEL_MATRIX[0].xyz),
        length(MODEL_MATRIX[1].xyz),
        length(MODEL_MATRIX[2].xyz));
    v_grain_coord = (p0 * clod_scale_m) * 58.0 + custom_seed.xyz * 37.0 + vec3(2.3, 5.7, 9.1);
    v_scene_pos_m = (MODEL_MATRIX * vec4(p0, 1.0)).xyz;
    v_tri_pos = vec3(v_scene_pos_m.x + u_world_origin_xz.x, v_scene_pos_m.y, v_scene_pos_m.z + u_world_origin_xz.y);
    v_world_nrm = normalize(MODEL_NORMAL_MATRIX * def_nrm);
    v_local_y = p0.y;
}

void fragment() {
    v_mat_specular = 0.5;
    vec2 dwp_dx = dFdx(v_tri_pos.xz);
    vec2 dwp_dy = dFdy(v_tri_pos.xz);
    float pixel_m = max(length(dFdx(v_tri_pos)), length(dFdy(v_tri_pos)));
    float cam_dist = length(v_scene_pos_m - CAMERA_POSITION_WORLD);
    float snow_fresh = clamp(u_snow_freshness, 0.0, 1.0);

    vec4 g = qnoise3_grad(v_grain_coord);
    float grain_3d = g.w;
    vec3 wn = normalize(v_world_nrm);
    vec3 g_tan = g.xyz - wn * dot(g.xyz, wn);
    vec3 g_scaled = g_tan * 0.16;
    float g_len = length(g_scaled);
    if (g_len > 0.28) {
        g_scaled *= (0.28 / g_len);
    }
    vec3 pert_wn = normalize(wn - g_scaled);

    // Subtle underside cavity bedding so every clod sits anchored inside the snow surface.
    float bed_t = smoothstep(-0.45, -0.05, v_local_y);
    float bed_ao = mix(0.86, 1.0, bed_t);
    float bed_alb = mix(0.92, 1.0, bed_t);

    vec3 clod_alb = vec3(0.84, 0.87, 0.91) * (0.96 + 0.08 * grain_3d) * bed_alb;
    snow_atlas_grad(albedo_arr, normal_arr, v_tri_pos.xz, dwp_dx, dwp_dy, snow_fresh, clod_alb, pert_wn);
    clod_alb *= COLOR.rgb;

    vec3 view_dir = normalize(CAMERA_POSITION_WORLD - v_scene_pos_m);
    vec3 safe_sun = length(u_sun_dir) > 0.001 ? normalize(u_sun_dir) : vec3(0.45, 0.72, 0.53);
    v_snow_glint = eval_snow_sparkle(v_tri_pos, pert_wn, view_dir, safe_sun, snow_fresh, u_sun_direct_frac, cam_dist, pixel_m);

    float frag_elev_asl = u_asl_datum_m + v_tri_pos.y;
    float wind_pack = clamp(smoothstep(3050.0, 3550.0, frag_elev_asl) * 0.65 + (1.0 - smoothstep(0.65, 0.92, wn.y)) * 0.35, 0.0, 1.0);
    float open_snow_rgh = mix(0.90, 0.84, grain_3d);
    float wind_crust_rgh = mix(0.84, 0.80, grain_3d);
    float clod_rgh = mix(open_snow_rgh, wind_crust_rgh, wind_pack);
    float clod_spec = mix(0.05, 0.08, wind_pack * (0.40 + 0.60 * grain_3d));

    NORMAL = normalize((VIEW_MATRIX * vec4(pert_wn, 0.0)).xyz);
    ALBEDO = clod_alb;
    ROUGHNESS = clod_rgh;
    SPECULAR = clod_spec;
    v_mat_specular = clod_spec;
    AO = bed_ao;
    AO_LIGHT_AFFECT = 0.18;
    BACKLIGHT = vec3(0.32, 0.42, 0.54) * mix(0.78, 1.0, snow_fresh);
}

void light() {
    if (LIGHT_IS_DIRECTIONAL) {
        float eff_atten = ATTENUATION * sample_rockies_cloud_shadow(v_scene_pos_m);
        SPECULAR_LIGHT += LIGHT_COLOR * eff_atten * max(dot(NORMAL, LIGHT), 0.0) * v_snow_glint;
    }
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL,
        v_scene_pos_m, ALBEDO, 0.0, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT,
        DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
