// Leaf-level shared helpers for foliage, impostors, grass, wildflowers, and ground-seam shaders.
// Declares zero uniforms, shader_type, or render_mode to keep include graphs cycle- and diamond-free.

const float IMPOSTOR_TILE_V_TOP = 0.9375;
const float IMPOSTOR_TILE_V_SPAN = 0.875;

// Rec.709 linear RGB luminance for linear-light : source_color samples.
float linear_luma(vec3 rgb) {
    return dot(rgb, vec3(0.2126, 0.7152, 0.0722));
}

// Interleaved gradient noise (Jimenez 2014) in (0, 1) for artifact-free distance fade dithering.
float foliage_ign(vec2 frag_xy) {
    return fract(52.9829189 * fract(dot(floor(frag_xy), vec2(0.06711056, 0.00583715))));
}

// Base-anchored wind sway driven by global u_wind_dir_xz and TIME.
vec3 eval_foliage_wind_sway(
    vec2 inst_xz,
    vec3 local_pos,
    vec2 wind_dir_xz,
    float time_s,
    float anchor_weight,
    float amp_m,
    float freq_hz) {
    if (anchor_weight <= 0.001 || amp_m <= 0.0) {
        return vec3(0.0);
    }
    vec2 wdir = dot(wind_dir_xz, wind_dir_xz) > 1e-6 ? normalize(wind_dir_xz) : vec2(1.0, 0.0);
    vec2 perp = vec2(-wdir.y, wdir.x);
    float gust_phase = dot(inst_xz, wdir) * 0.24 + time_s * freq_hz;
    float flutter_phase = dot(local_pos.xz + inst_xz, vec2(2.3, 1.9)) + time_s * (freq_hz * 2.15);
    float gust = sin(gust_phase) * 0.65 + sin(gust_phase * 1.73 + 1.1) * 0.35;
    float flutter = sin(flutter_phase) * 0.30;
    vec2 disp = (wdir * (0.40 + 0.60 * gust) + perp * flutter) * (amp_m * anchor_weight);
    return vec3(disp.x, -dot(disp, disp) * 0.15, disp.y);
}

float foliage_hash21(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float foliage_vnoise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(foliage_hash21(i), foliage_hash21(i + vec2(1.0, 0.0)), u.x),
        mix(foliage_hash21(i + vec2(0.0, 1.0)), foliage_hash21(i + vec2(1.0, 1.0)), u.x),
        u.y);
}

float foliage_hash31(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}

float foliage_vnoise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = foliage_hash31(i + vec3(0.0, 0.0, 0.0));
    float n100 = foliage_hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = foliage_hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = foliage_hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = foliage_hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = foliage_hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = foliage_hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = foliage_hash31(i + vec3(1.0, 1.0, 1.0));
    return mix(
        mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y),
        mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y),
        u.z);
}

float foliage_fbm4(vec3 p) {
    float v = 0.0;
    float a = 0.50;
    for (int i = 0; i < 4; i++) {
        v += a * foliage_vnoise3(p);
        p = p * 2.13 + vec3(17.3, 31.7, 11.1);
        a *= 0.50;
    }
    return v;
}

// Angular distance wobble breaking circular symmetry on far-ring tree impostor transitions.
float eval_impostor_fade_wobble(vec3 rel_cam) {
    float ang = atan(rel_cam.z, rel_cam.x + 0.00001);
    return 28.0 * sin(ang * 5.0 + 1.1) + 18.0 * cos(ang * 9.0 - 0.7);
}

bool impostor_ring_should_discard(
    float cam_dist,
    float fade_in_m,
    float fade_out_m,
    float fade_wobble,
    vec2 fragcoord_xy) {
    float fade_in = smoothstep(fade_in_m + fade_wobble, fade_in_m + 72.0 + fade_wobble, cam_dist);
    float fade_out = 1.0 - smoothstep(fade_out_m, fade_out_m + 140.0, cam_dist);
    float dither = fract(sin(dot(floor(fragcoord_xy), vec2(12.9898, 78.233))) * 43758.5453);
    return (fade_in * fade_out <= dither);
}

// Shared roughness, normal, and AO map evaluation with explicit gradients (safe after conditional discard).
void eval_foliage_pbr_maps(
    vec2 uv,
    vec2 uv_dx,
    vec2 uv_dy,
    float base_roughness,
    float has_roughness,
    sampler2D roughness_tex,
    vec4 roughness_mask,
    float has_normal,
    sampler2D normal_tex,
    float has_ao,
    sampler2D ao_tex,
    vec4 ao_mask,
    out float out_roughness,
    out vec3 out_normal_map,
    out float out_ao) {
    float rgh = base_roughness;
    if (has_roughness > 0.5) {
        rgh *= dot(textureGrad(roughness_tex, uv, uv_dx, uv_dy), roughness_mask);
    }
    out_roughness = clamp(rgh, 0.04, 1.0);
    out_normal_map = has_normal > 0.5 ? textureGrad(normal_tex, uv, uv_dx, uv_dy).rgb : vec3(0.5, 0.5, 1.0);
    out_ao = has_ao > 0.5 ? dot(textureGrad(ao_tex, uv, uv_dx, uv_dy), ao_mask) : 1.0;
}
