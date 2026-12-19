shader_type spatial;
render_mode cull_back;

// Rockies terrain surface shader (multi-layer splat, triplanar granite relief, snowpack displacement, watershed moisture).
// 22-channel vertex attribute contract (packed by TerrainStreamer3D):
//   COLOR   -> w0 = (grass, dirt/soil, bedrock, alpine_snowpack)
//   CUSTOM0 -> w1 = (gravel/scree, packed_trail, alluvial_silt, wet_creek_mud)
//   UV      -> absolute world XZ / 8.0 (origin-rebase invariant triplanar coordinate)
//   UV2     -> (cavity_ao [0..1], canopy_shade [0..1])
//   CUSTOM1 -> (dist_water_m [0..6], canopy_deficit [0..1], berm_gain [0..1], emergent_drift_mult [>=0.15])
//   CUSTOM2 -> (water_dist_grad.xy, snow_mult_grad.xy)
//   CUSTOM3 -> (trunk_melt_prox [0..1], grass_cover [0..1], 0, 0)

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_atlas.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/snow_surface_common.gdshaderinc"

// Ground texture array layer indices (matches WildernessAssets.GroundSurfaceNames).
const float LAYER_GRASS  = 0.0;
const float LAYER_DIRT   = 1.0;
const float LAYER_ROCK   = 2.0;
const float LAYER_GRAVEL = 4.0;
const float LAYER_TRAIL  = 5.0;
const float LAYER_SILT   = 6.0;
const float LAYER_MUD    = 7.0;
const float LAYER_MOSS   = 8.0;
const float LAYER_LICHEN = 9.0;
const float LAYER_DUFF   = 10.0;

uniform sampler2DArray albedo_arr : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2DArray normal_arr : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_dyn_surface_tex : filter_linear, repeat_disable;
uniform vec2 u_dyn_surface_origin_xz = vec2(0.0, 0.0);
uniform float u_dyn_surface_span_m = 128.0;
// Unified 2 m GPU watershed clipmap: R=snowDepthM (< -0.25 sentinel), G=soilSat [0..1], B=surfaceWaterDepthM, A=wetFlowSpeed.
uniform sampler2D u_surf_hydro_tex : filter_linear, repeat_disable;
uniform vec4 u_surf_hydro_origin_span = vec4(0.0, 0.0, 0.001953125, 0.0);
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_snow_cover = 0.0;
uniform float u_snow_melt = 0.5;
uniform float u_snow_freshness = 0.75;
uniform float u_snow_density = 310.0;
global uniform vec2 u_wind_dir_xz;
// Intentionally kept for Main.VisualReplay.cs texture hashing seam.
uniform sampler2D u_snow_track_tex : filter_linear, repeat_disable;
uniform vec2 u_snow_track_origin_xz = vec2(0.0, 0.0);
uniform float u_snow_track_span_m = 20.0;
uniform float u_snow_track_enabled = 0.0;
uniform sampler2D u_snow_track_far_tex : filter_linear, repeat_disable;
uniform vec2 u_snow_track_far_origin_xz = vec2(0.0, 0.0);
uniform float u_snow_track_far_span_m = 128.0;
uniform sampler2D u_clod_shadow_tex : filter_linear, repeat_disable;
uniform float u_clod_shadow_enabled = 0.0;
uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.53);
uniform float u_sun_direct_frac = 0.85;
uniform float u_grass_curing_frac = 0.25;
uniform vec2 u_grass_fade_m = vec2(27.0, 54.0);
uniform vec4 u_grass_ring = vec4(0.0, 0.0, 1.0, 2.0);
uniform float u_impostor_fade_out_m = 1320.0;
global uniform float u_rain_wetness;

varying vec4 v_w0;
varying vec4 v_w1;
varying vec3 v_world_norm;
varying vec3 v_scene_pos_m;
varying vec3 v_tri_pos;
varying vec2 v_site_ecology;
varying vec4 v_snow_info;
varying vec2 v_bank_slope;
varying vec3 v_tree_well;
varying float v_grass_cover;
varying float v_pom_shadow;
varying float v_snow_glint;
varying float v_mat_specular;

float terrain_luma(vec3 rgb) {
    return dot(rgb, vec3(0.2126, 0.7152, 0.0722));
}

float vnoise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = hash31_snow(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31_snow(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31_snow(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31_snow(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31_snow(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31_snow(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31_snow(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31_snow(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);
    return mix(nxy0, nxy1, u.z);
}

float fbm4(vec3 p) {
    float v = 0.0;
    float a = 0.50;
    for (int i = 0; i < 4; i++) {
        v += a * vnoise3(p);
        p = p * 2.13 + vec3(17.3, 31.7, 11.1);
        a *= 0.50;
    }
    return v;
}

void eval_lichen_scan(vec3 p, float world_ny, float keep, vec3 lichen_alb, out vec3 out_col, out float out_mask) {
    float patchiness = fbm4(p * 0.82 + vec3(4.2, 1.8, 7.3));
    float exposure = smoothstep(0.12, 0.52, world_ny);
    float y = terrain_luma(lichen_alb);
    float pale = smoothstep(0.048, 0.16, y);
    float crust = smoothstep(0.27, 0.56, patchiness + 0.20 * pale);
    out_mask = keep * exposure * crust;
    out_col = lichen_alb * (1.0 + 0.65 * (1.0 - pale));
}

vec3 hash23(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yxz + 33.33);
    return fract((p3.xxy + p3.yzz) * p3.zyx);
}

mat2 ground_macro_rotation() {
    return mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8));
}

void sample_stochastic_layer(
    vec2 uv, vec2 duv_dx, vec2 duv_dy, float layer, float var_fade,
    out vec3 out_alb, out vec3 out_nrm, out float out_h) {
    vec2 uv_w = uv + vec2(sin(uv.y * 0.35), cos(uv.x * 0.31)) * 0.25;

    mat2 skew = mat2(vec2(1.0, 0.0), vec2(-0.57735027, 1.15470054));
    vec2 p = skew * uv_w;
    vec2 ip = floor(p);
    vec2 fp = fract(p);

    vec2 i1, i2, i3;
    vec3 bw;
    if (fp.x + fp.y <= 1.0) {
        i1 = ip;
        i2 = ip + vec2(1.0, 0.0);
        i3 = ip + vec2(0.0, 1.0);
        bw = vec3(1.0 - fp.x - fp.y, fp.x, fp.y);
    } else {
        i1 = ip + vec2(1.0, 1.0);
        i2 = ip + vec2(1.0, 0.0);
        i3 = ip + vec2(0.0, 1.0);
        bw = vec3(fp.x + fp.y - 1.0, 1.0 - fp.y, 1.0 - fp.x);
    }

    bw = pow(max(bw, vec3(0.0)), vec3(3.0));
    bw /= max(bw.x + bw.y + bw.z, 0.0001);

    vec2 n_bias = (abs(layer - LAYER_DUFF) < 0.25 || abs(layer - LAYER_GRAVEL) < 0.25)
        ? (textureLod(normal_arr, vec3(0.5, 0.5, layer), 99.0).rg - vec2(0.5)) * 2.0
        : vec2(0.0);

    vec3 h1 = hash23(i1);
    float ang1 = h1.z * TAU;
    float c1 = cos(ang1);
    float s1 = sin(ang1);
    mat2 R1 = mat2(vec2(c1, s1), vec2(-s1, c1));
    vec2 uv1 = R1 * uv_w + h1.xy;
    float jit1 = mix(0.93, 1.07, fract((h1.x * 19.31 + h1.y * 37.13) * 7.13));
    vec3 a1 = textureGrad(albedo_arr, vec3(uv1, layer), R1 * duv_dx, R1 * duv_dy).rgb;
    vec4 nh1 = textureGrad(normal_arr, vec3(uv1, layer), R1 * duv_dx, R1 * duv_dy);
    vec3 n1 = nh1.rgb * 2.0 - 1.0;
    n1.xy = transpose(R1) * vec2(n1.x - n_bias.x, -(n1.y - n_bias.y));

    vec3 h2 = hash23(i2);
    float ang2 = h2.z * TAU;
    float c2 = cos(ang2);
    float s2 = sin(ang2);
    mat2 R2 = mat2(vec2(c2, s2), vec2(-s2, c2));
    vec2 uv2 = R2 * uv_w + h2.xy;
    float jit2 = mix(0.93, 1.07, fract((h2.x * 19.31 + h2.y * 37.13) * 7.13));
    vec3 a2 = textureGrad(albedo_arr, vec3(uv2, layer), R2 * duv_dx, R2 * duv_dy).rgb;
    vec4 nh2 = textureGrad(normal_arr, vec3(uv2, layer), R2 * duv_dx, R2 * duv_dy);
    vec3 n2 = nh2.rgb * 2.0 - 1.0;
    n2.xy = transpose(R2) * vec2(n2.x - n_bias.x, -(n2.y - n_bias.y));

    vec3 h3 = hash23(i3);
    float ang3 = h3.z * TAU;
    float c3 = cos(ang3);
    float s3 = sin(ang3);
    mat2 R3 = mat2(vec2(c3, s3), vec2(-s3, c3));
    vec2 uv3 = R3 * uv_w + h3.xy;
    float jit3 = mix(0.93, 1.07, fract((h3.x * 19.31 + h3.y * 37.13) * 7.13));
    vec3 a3 = textureGrad(albedo_arr, vec3(uv3, layer), R3 * duv_dx, R3 * duv_dy).rgb;
    vec4 nh3 = textureGrad(normal_arr, vec3(uv3, layer), R3 * duv_dx, R3 * duv_dy);
    vec3 n3 = nh3.rgb * 2.0 - 1.0;
    n3.xy = transpose(R3) * vec2(n3.x - n_bias.x, -(n3.y - n_bias.y));

    // Height-weighted zero-mean variance-preserving hex blending (faded cleanly over 18..52 m).
    vec3 bw_h = bw * pow(vec3(nh1.a, nh2.a, nh3.a) + vec3(0.12), vec3(1.4));
    bw_h /= max(bw_h.x + bw_h.y + bw_h.z, 1e-4);
    float raw_gain = inversesqrt(max(dot(bw_h, bw_h), 1e-4));
    float gain = mix(1.0, min(raw_gain, 1.22), var_fade);

    vec3 alb_l = a1 * bw_h.x + a2 * bw_h.y + a3 * bw_h.z;
    if (var_fade > 0.002) {
        vec3 layer_mean = textureLod(albedo_arr, vec3(0.5, 0.5, layer), 99.0).rgb;
        alb_l = max(layer_mean + (alb_l - layer_mean) * gain, vec3(0.0));
    }
    out_alb = alb_l * (jit1 * bw_h.x + jit2 * bw_h.y + jit3 * bw_h.z);

    vec3 n_avg = n1 * bw_h.x + n2 * bw_h.y + n3 * bw_h.z;
    vec2 n_xy = n_avg.xy * gain;
    float n_xy_len = length(n_xy);
    if (n_xy_len > 0.96) {
        n_xy *= (0.96 / n_xy_len);
    }
    vec3 n_mix = normalize(vec3(n_xy, max(n_avg.z, 0.12)));
    out_nrm = n_mix * 0.5 + 0.5;
    float h_avg = nh1.a * bw_h.x + nh2.a * bw_h.y + nh3.a * bw_h.z;
    out_h = clamp(0.5 + (h_avg - 0.5) * gain, 0.0, 1.0);
}

void eval_terrain_hex_pom(
    vec2 uv, vec2 duv_dx, vec2 duv_dy, float layer,
    vec3 v_ts, vec3 l_ts, float pom_w, float depth_scale, float sun_direct_frac,
    out vec2 out_duv_unrot, out float out_pom_shadow) {
    out_duv_unrot = vec2(0.0);
    out_pom_shadow = 1.0;
    if (pom_w <= 0.002 || depth_scale <= 0.0001) {
        return;
    }
    vec2 uv_w = uv + vec2(sin(uv.y * 0.35), cos(uv.x * 0.31)) * 0.25;
    mat2 skew = mat2(vec2(1.0, 0.0), vec2(-0.57735027, 1.15470054));
    vec2 p = skew * uv_w;
    vec2 ip = floor(p);
    vec2 fp = fract(p);
    vec2 i1, i2, i3;
    vec3 bw;
    if (fp.x + fp.y <= 1.0) {
        i1 = ip;
        i2 = ip + vec2(1.0, 0.0);
        i3 = ip + vec2(0.0, 1.0);
        bw = vec3(1.0 - fp.x - fp.y, fp.x, fp.y);
    } else {
        i1 = ip + vec2(1.0, 1.0);
        i2 = ip + vec2(1.0, 0.0);
        i3 = ip + vec2(0.0, 1.0);
        bw = vec3(fp.x + fp.y - 1.0, 1.0 - fp.y, 1.0 - fp.x);
    }
    vec2 i_win = (bw.x >= bw.y && bw.x >= bw.z) ? i1 : (bw.y >= bw.z ? i2 : i3);
    vec3 hw = hash23(i_win);
    float ang = hw.z * TAU;
    float ca = cos(ang);
    float sa = sin(ang);
    mat2 Rw = mat2(vec2(ca, sa), vec2(-sa, ca));
    vec2 uv_win = Rw * uv_w + hw.xy;
    vec2 dx_rot = Rw * duv_dx;
    vec2 dy_rot = Rw * duv_dy;
    vec2 v_rot = Rw * v_ts.xy;
    vec2 l_rot = Rw * l_ts.xy;

    int num_steps = int(mix(12.0, 6.0, clamp(v_ts.z, 0.0, 1.0)));
    float eff_depth = depth_scale * pom_w;
    vec2 delta_uv = ((v_rot / max(v_ts.z, 0.35)) * eff_depth) / float(num_steps);
    float layer_step = 1.0 / float(num_steps);

    vec2 cur_uv = uv_win;
    vec2 prev_uv = uv_win;
    float cur_layer = 0.0;
    float prev_layer = 0.0;
    float cur_h = textureGrad(normal_arr, vec3(cur_uv, layer), dx_rot, dy_rot).a;
    float prev_h = cur_h;
    for (int s = 0; s < 12; s++) {
        if (s >= num_steps || cur_layer >= (1.0 - cur_h)) {
            break;
        }
        prev_uv = cur_uv;
        prev_layer = cur_layer;
        prev_h = cur_h;
        cur_uv -= delta_uv;
        cur_layer += layer_step;
        cur_h = textureGrad(normal_arr, vec3(cur_uv, layer), dx_rot, dy_rot).a;
    }
    float after_d = (1.0 - cur_h) - cur_layer;
    float before_d = (1.0 - prev_h) - prev_layer;
    float sec_w = clamp(-after_d / max(before_d - after_d, 1e-4), 0.0, 1.0);
    vec2 hit_uv = mix(cur_uv, prev_uv, sec_w);
    float hit_h = mix(cur_h, prev_h, sec_w);
    out_duv_unrot = transpose(Rw) * (hit_uv - uv_win);

    // 5-step Tatarchuk soft horizon self-shadowing along the winning hex cell's rotated solar ray.
    float l_gate = smoothstep(0.05, 0.24, l_ts.z);
    if (l_gate > 0.002 && sun_direct_frac > 0.01) {
        float max_rise = max(1.0 - hit_h, 0.02);
        vec2 l_ray = (l_rot / max(l_ts.z, 0.28)) * (eff_depth * 1.40);
        float max_occ = 0.0;
        for (int sh_i = 1; sh_i <= 5; sh_i++) {
            float frac = float(sh_i) * 0.2;
            vec2 sh_uv = hit_uv + l_ray * (frac * max_rise);
            float sh_h = textureGrad(normal_arr, vec3(sh_uv, layer), dx_rot, dy_rot).a;
            float ray_h = hit_h + frac * max_rise;
            float occ = (sh_h - ray_h) * (1.0 - frac * 0.45);
            max_occ = max(max_occ, occ);
        }
        out_pom_shadow = 1.0 - clamp(max_occ * 2.5, 0.0, 0.68) * pom_w * l_gate * sun_direct_frac;
    }
}

void sample_ground_projection(
    vec2 uv, vec2 duv_dx, vec2 duv_dy,
    vec2 uv_macro, vec2 duv_m_dx, vec2 duv_m_dy, mat2 macro_rot,
    float macro_w, float stoch_w, float var_fade, float layer,
    out vec3 out_alb, out vec3 out_nrm, out float out_h) {
    if (stoch_w >= 0.998) {
        sample_stochastic_layer(uv, duv_dx, duv_dy, layer, var_fade, out_alb, out_nrm, out_h);
        return;
    }
    vec3 a_far = mix(textureGrad(albedo_arr, vec3(uv, layer), duv_dx, duv_dy).rgb,
                     textureGrad(albedo_arr, vec3(uv_macro, layer), duv_m_dx, duv_m_dy).rgb, macro_w);
    vec4 nh_base = textureGrad(normal_arr, vec3(uv, layer), duv_dx, duv_dy);
    vec4 nh_macro = textureGrad(normal_arr, vec3(uv_macro, layer), duv_m_dx, duv_m_dy);
    vec3 n_base = nh_base.rgb;
    vec3 n_macro = nh_macro.rgb;
    n_base.y = 1.0 - n_base.y;
    n_macro.xy = transpose(macro_rot) * vec2(n_macro.x - 0.5, 0.5 - n_macro.y) + 0.5;
    vec3 n_far = mix(n_base, n_macro, macro_w);
    float h_far = mix(nh_base.a, nh_macro.a, macro_w);
    if (stoch_w <= 0.002) {
        out_alb = a_far;
        out_nrm = n_far;
        out_h = h_far;
        return;
    }
    vec3 a_stoch, n_stoch;
    float h_stoch;
    sample_stochastic_layer(uv, duv_dx, duv_dy, layer, var_fade, a_stoch, n_stoch, h_stoch);
    out_alb = mix(a_far, a_stoch, stoch_w);
    out_nrm = normalize(mix(n_far, n_stoch, stoch_w) * 2.0 - 1.0) * 0.5 + 0.5;
    out_h = mix(h_far, h_stoch, stoch_w);
}

void sample_ground_layer(
    vec2 uv, vec2 duv_dx, vec2 duv_dy,
    vec2 uv_macro, vec2 duv_m_dx, vec2 duv_m_dy,
    float macro_w, float stoch_w, float var_fade, float layer,
    out vec3 out_alb, out vec3 out_nrm, out float out_h) {
    sample_ground_projection(uv, duv_dx, duv_dy, uv_macro, duv_m_dx, duv_m_dy,
        ground_macro_rotation(), macro_w, stoch_w, var_fade, layer, out_alb, out_nrm, out_h);
}

void sample_ground_layer_triplanar(
    vec3 tri_w, vec3 world_t, vec3 world_b,
    vec2 uv_x, vec2 dx_x, vec2 dy_x,
    vec2 uv_y, vec2 dx_y, vec2 dy_y,
    vec2 uv_z, vec2 dx_z, vec2 dy_z,
    float macro_w, float stoch_w, float var_fade, float layer,
    out vec3 out_alb, out vec3 out_nrm, out float out_h) {
    vec3 tw = max(tri_w - vec3(0.04), vec3(0.0)); // [D]
    tw /= max(tw.x + tw.y + tw.z, 0.0001);
    mat2 macro_rot = ground_macro_rotation();
    vec3 a = vec3(0.0);
    vec3 n = vec3(0.0);
    float h = 0.0;
    if (tw.x > 0.0001) {
        vec3 ax, nx;
        float hx;
        sample_ground_projection(
            uv_x, dx_x, dy_x,
            (macro_rot * uv_x) * 0.21, (macro_rot * dx_x) * 0.21, (macro_rot * dy_x) * 0.21,
            macro_rot, macro_w, stoch_w, var_fade, layer, ax, nx, hx);
        a += ax * tw.x;
        h += hx * tw.x;
        nx = nx * 2.0 - 1.0;
        n += vec3(dot(nx.xy, world_t.zy), dot(nx.xy, world_b.zy), nx.z) * tw.x;
    }
    if (tw.y > 0.0001) {
        vec3 ay, ny;
        float hy;
        sample_ground_projection(
            uv_y, dx_y, dy_y,
            (macro_rot * uv_y) * 0.21, (macro_rot * dx_y) * 0.21, (macro_rot * dy_y) * 0.21,
            macro_rot, macro_w, stoch_w, var_fade, layer, ay, ny, hy);
        a += ay * tw.y;
        h += hy * tw.y;
        ny = ny * 2.0 - 1.0;
        n += vec3(dot(ny.xy, world_t.xz), dot(ny.xy, world_b.xz), ny.z) * tw.y;
    }
    if (tw.z > 0.0001) {
        vec3 az, nz;
        float hz;
        sample_ground_projection(
            uv_z, dx_z, dy_z,
            (macro_rot * uv_z) * 0.21, (macro_rot * dx_z) * 0.21, (macro_rot * dy_z) * 0.21,
            macro_rot, macro_w, stoch_w, var_fade, layer, az, nz, hz);
        a += az * tw.z;
        h += hz * tw.z;
        nz = nz * 2.0 - 1.0;
        n += vec3(dot(nz.xy, world_t.xy), dot(nz.xy, world_b.xy), nz.z) * tw.z;
    }
    out_alb = a;
    out_nrm = normalize(n) * 0.5 + 0.5;
    out_h = h;
}

// Cellular conifer crown dome height field for far valley forests (1..20 km).
float crown_cellular(vec2 p, float cell_m) {
    vec2 q = p / cell_m;
    vec2 iq = floor(q);
    vec2 fq = fract(q);
    float best_h = 0.0;
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            vec2 cell = iq + vec2(float(x), float(y));
            vec3 h = hash23(cell);
            vec2 center = vec2(float(x), float(y)) + vec2(0.15) + 0.70 * h.xy;
            float dist = length(fq - center);
            float crown_r = mix(0.42, 0.72, h.z);
            float dome = max(0.0, 1.0 - (dist / crown_r) * (dist / crown_r));
            best_h = max(best_h, dome * mix(0.65, 1.0, fract(h.x * 13.7 + h.y * 29.3)));
        }
    }
    return best_h;
}

float eval_far_crown_height(vec2 xz, float keep_8m, float keep_32m) {
    float h32 = keep_32m > 0.002 ? mix(0.45, crown_cellular(xz + vec2(17.3, 41.9), 32.0), keep_32m) : 0.45;
    float h8  = keep_8m  > 0.002 ? mix(0.45, crown_cellular(xz, 8.0), keep_8m) : 0.45;
    return h32 * 0.42 + h8 * 0.58;
}

float eval_granite_macro_h(vec3 p, out float out_rib, out float out_ledge, out float out_crack) {
    vec3 w = vec3(
        vnoise3(p * 0.0085 + vec3(2.1, 4.7, 1.3)),
        vnoise3(p * 0.0085 + vec3(19.3, 8.1, 14.5)),
        vnoise3(p * 0.0085 + vec3(41.7, 3.2, 27.9))
    ) - vec3(0.5);
    vec3 dp1 = vec3(p.x * 0.018 + p.y * 0.011, p.y * 0.010 - p.x * 0.007 + p.z * 0.008, p.z * 0.018 - p.y * 0.010) + w * 1.45;
    vec3 dp2 = vec3(p.x * 0.031 - p.z * 0.024, p.y * 0.022 + p.z * 0.012, p.z * 0.031 + p.x * 0.024) + w * 1.15 + vec3(5.2, 2.7, 8.9);
    vec3 dp3 = vec3(p.x * 0.049 + p.z * 0.037, p.y * 0.034 - p.x * 0.019, p.z * 0.049 - p.x * 0.037) + w * 0.85 + vec3(11.4, 6.1, 3.3);
    float r1 = 1.0 - abs(vnoise3(dp1) * 2.0 - 1.0);
    float r2 = 1.0 - abs(vnoise3(dp2) * 2.0 - 1.0);
    float r3 = 1.0 - abs(vnoise3(dp3) * 2.0 - 1.0);
    float ridge_sum = r1 * 0.52 + r2 * 0.32 + r3 * 0.16;
    out_rib = smoothstep(0.30, 0.78, ridge_sum);

    float shelf_n = vnoise3(vec3(p.x * 0.014 + w.x * 0.9, p.y * 0.045 + w.y * 1.2, p.z * 0.014 + w.z * 0.9));
    float shelf_b = vnoise3(vec3(p.x * 0.029 - w.z * 0.7, p.y * 0.085 - w.x * 0.8, p.z * 0.029 + w.y * 0.7));
    out_ledge = smoothstep(0.28, 0.74, shelf_n * 0.65 + shelf_b * 0.35);

    float cleft_zone = smoothstep(0.32, 0.72, vnoise3(p * 0.015 + vec3(7.4, 2.1, 9.8)));
    float vf1 = abs(vnoise3(vec3(p.x * 0.026 + w.z * 1.1, p.y * 0.015, p.z * 0.026 - w.x * 1.1)) - 0.5) * 2.0;
    float vf2 = abs(vnoise3(vec3(p.x * 0.043 - w.x * 0.9, p.y * 0.024, p.z * 0.043 + w.y * 0.9) + vec3(3.1, 8.7, 5.4)) - 0.5) * 2.0;
    out_crack = cleft_zone * (1.0 - smoothstep(0.0, 0.24, vf1 * 0.6 + vf2 * 0.4));
    return ridge_sum * 0.68 + out_ledge * 0.24 - out_crack * 0.28;
}

float eval_granite_meso_h(vec3 p, out float out_rib, out float out_ledge, out float out_crack) {
    vec3 w = vec3(
        vnoise3(p * 0.045 + vec3(3.4, 7.1, 2.8)),
        vnoise3(p * 0.045 + vec3(11.4, 5.2, 18.6)),
        vnoise3(p * 0.045 + vec3(27.1, 9.3, 6.4))
    ) - vec3(0.5);
    vec3 jp1 = vec3(p.x * 0.088 + p.y * 0.052, p.y * 0.046 - p.x * 0.041, p.z * 0.088 - p.y * 0.049) + w * 1.35;
    vec3 jp2 = vec3(p.x * 0.145 - p.z * 0.112, p.y * 0.095 + p.z * 0.058, p.z * 0.145 + p.x * 0.112) + w * 1.05 + vec3(9.3, 4.1, 6.7);
    float a1 = 1.0 - abs(vnoise3(jp1) * 2.0 - 1.0);
    float a2 = 1.0 - abs(vnoise3(jp2) * 2.0 - 1.0);
    float blk = a1 * 0.62 + a2 * 0.38;
    out_rib = smoothstep(0.32, 0.78, blk);

    float sh1 = vnoise3(vec3(p.x * 0.075 + w.y * 0.9, p.y * 0.22 + w.x * 1.1, p.z * 0.075 - w.z * 0.9));
    float sh2 = vnoise3(vec3(p.x * 0.14 - w.z * 0.7, p.y * 0.38 + w.y * 0.8, p.z * 0.14 + w.x * 0.7));
    out_ledge = smoothstep(0.30, 0.74, sh1 * 0.65 + sh2 * 0.35);

    float crack_zone = smoothstep(0.34, 0.74, vnoise3(p * 0.065 + vec3(12.2, 4.5, 1.9)));
    float f1 = abs(vnoise3(vec3(p.x * 0.12 + w.z * 1.0, p.y * 0.036, p.z * 0.12 - w.x * 1.0)) - 0.5) * 2.0;
    float f2 = abs(vnoise3(vec3(p.x * 0.21 - w.x * 0.8, p.y * 0.055, p.z * 0.21 + w.y * 0.8) + vec3(4.2, 1.8, 9.1)) - 0.5) * 2.0;
    out_crack = crack_zone * (1.0 - smoothstep(0.0, 0.22, f1 * 0.58 + f2 * 0.42));
    return blk * 0.64 + out_ledge * 0.24 - out_crack * 0.30;
}

float eval_granite_fine_h(vec3 p, out float out_rib, out float out_crack) {
    float w = (vnoise3(p * 0.22 + vec3(1.7, 5.3, 2.9)) - 0.5) * 0.95;
    float r1 = 1.0 - abs(vnoise3(vec3(p.x * 0.48 + p.y * 0.29, p.y * 0.25 - p.x * 0.20, p.z * 0.48 - p.y * 0.27) + vec3(w)) * 2.0 - 1.0);
    float r2 = 1.0 - abs(vnoise3(vec3(p.x * 0.86 - p.z * 0.58, p.y * 0.54, p.z * 0.86 + p.x * 0.58) + vec3(w * 0.8 + 7.1)) * 2.0 - 1.0);
    out_rib = smoothstep(0.32, 0.78, r1 * 0.60 + r2 * 0.40);
    float c1 = abs(vnoise3(vec3(p.x * 0.62 + w, p.y * 0.18, p.z * 0.62 - w) + vec3(3.4, 8.2, 1.9)) - 0.5) * 2.0;
    float c2 = abs(vnoise3(vec3(p.x * 1.05 - w * 0.7, p.y * 0.32, p.z * 1.05 + w * 0.7) + vec3(8.1, 2.4, 5.3)) - 0.5) * 2.0;
    out_crack = 1.0 - smoothstep(0.0, 0.22, c1 * 0.6 + c2 * 0.4);
    return out_rib * 0.65 - out_crack * 0.36;
}

void eval_alpine_granite_relief(
    vec3 wp,
    vec3 wn,
    float cam_dist,
    float pixel_m,
    out vec3 out_rock_wn,
    out float out_ledge,
    out float out_crack,
    out float out_ridge_rib) {
    float w_fine  = 1.0 - smoothstep(20.0, 120.0, cam_dist);
    float w_meso  = 1.0 - smoothstep(90.0, 1500.0, cam_dist);
    float w_macro = 1.0 - smoothstep(350.0, 22000.0, cam_dist);

    vec3 grad_total = vec3(0.0);
    float rib_macro = 0.5;
    float ledge_macro = 0.45;
    float crack_macro = 0.0;
    if (w_macro > 0.002) {
        const float eps_m = 3.6;
        float h0 = eval_granite_macro_h(wp, rib_macro, ledge_macro, crack_macro);
        float d1, d2, d3;
        float hx = eval_granite_macro_h(wp + vec3(eps_m, 0.0, 0.0), d1, d2, d3);
        float hy = eval_granite_macro_h(wp + vec3(0.0, eps_m, 0.0), d1, d2, d3);
        float hz = eval_granite_macro_h(wp + vec3(0.0, 0.0, eps_m), d1, d2, d3);
        float macro_px_atten = 1.0 - smoothstep(14.0, 56.0, pixel_m); // [D]
        grad_total += (vec3(hx - h0, hy - h0, hz - h0) / eps_m) * (mix(9.0, 18.0, macro_px_atten) * w_macro); // [D]
    }

    float rib_meso = 0.5;
    float ledge_meso = 0.45;
    float crack_meso = 0.0;
    if (w_meso > 0.002) {
        const float eps_s = 0.72;
        float h0 = eval_granite_meso_h(wp, rib_meso, ledge_meso, crack_meso);
        float d1, d2, d3;
        float hx = eval_granite_meso_h(wp + vec3(eps_s, 0.0, 0.0), d1, d2, d3);
        float hy = eval_granite_meso_h(wp + vec3(0.0, eps_s, 0.0), d1, d2, d3);
        float hz = eval_granite_meso_h(wp + vec3(0.0, 0.0, eps_s), d1, d2, d3);
        grad_total += (vec3(hx - h0, hy - h0, hz - h0) / eps_s) * (3.6 * w_meso);
    }

    float rib_fine = 0.5;
    float crack_fine = 0.0;
    if (w_fine > 0.002) {
        const float eps_f = 0.15;
        float h0 = eval_granite_fine_h(wp, rib_fine, crack_fine);
        float d1, d2;
        float hx = eval_granite_fine_h(wp + vec3(eps_f, 0.0, 0.0), d1, d2);
        float hy = eval_granite_fine_h(wp + vec3(0.0, eps_f, 0.0), d1, d2);
        float hz = eval_granite_fine_h(wp + vec3(0.0, 0.0, eps_f), d1, d2);
        grad_total += (vec3(hx - h0, hy - h0, hz - h0) / eps_f) * (0.65 * w_fine);
    }

    vec3 grad_tangent = grad_total - wn * dot(grad_total, wn);
    float gt_len = length(grad_tangent);
    if (gt_len > 0.95) {
        grad_tangent *= (0.95 / gt_len);
    }
    out_rock_wn = normalize(wn - grad_tangent * 0.68);

    float w_lm = w_meso * 0.68 + w_macro * 0.32;
    out_ledge = w_lm > 0.001
        ? clamp((ledge_meso * w_meso * 0.68 + ledge_macro * w_macro * 0.32) / w_lm, 0.0, 1.0)
        : 0.45;
    float w_all = w_fine * 0.32 + w_meso * 0.44 + w_macro * 0.24;
    out_crack = w_all > 0.001
        ? clamp((crack_fine * w_fine * 0.32 + crack_meso * w_meso * 0.44 + crack_macro * w_macro * 0.24) / w_all, 0.0, 1.0)
        : 0.0;
    out_ridge_rib = w_all > 0.001
        ? clamp((rib_fine * w_fine * 0.32 + rib_meso * w_meso * 0.44 + rib_macro * w_macro * 0.24) / w_all, 0.0, 1.0)
        : 0.5;
}

vec3 reorient_triplanar_world_nrm(vec3 wn, vec3 tw, vec3 t_x, vec3 t_y, vec3 t_z) {
    vec3 nx_w = vec3(wn.x * max(t_x.z, 0.05), wn.y + t_x.y, wn.z + t_x.x);
    vec3 ny_w = vec3(wn.x + t_y.x, wn.y * max(t_y.z, 0.05), wn.z + t_y.y);
    vec3 nz_w = vec3(wn.x + t_z.x, wn.y + t_z.y, wn.z * max(t_z.z, 0.05));
    vec3 blended = nx_w * tw.x + ny_w * tw.y + nz_w * tw.z;
    return length(blended) > 0.0001 ? normalize(blended) : wn;
}

vec3 eval_colorado_granite_albedo(
    vec3 wp, vec3 rock_alb_base,
    float ledge, float crack, float ridge_rib,
    float cam_dist, float steep_cliff) {
    float feldspar_t = smoothstep(0.24, 0.76, fbm4(wp * 0.22 + vec3(4.1, 1.3, 7.9)) * 0.65 + fbm4(wp * 0.015 + vec3(8.2, 1.4, 11.7)) * 0.35);
    // Keep weathered alpine granite in realistic linear reflectance (~0.08-0.18 linear, crevices ~0.04-0.06).
    float rock_l = terrain_luma(rock_alb_base);
    float rock_mean = max(terrain_luma(textureLod(albedo_arr, vec3(0.5, 0.5, LAYER_ROCK), 99.0).rgb), 0.01);
    float ratio = rock_l / rock_mean;
    float scan_contrast = clamp(pow(max(ratio, 0.001), 1.18), 0.38, 1.48);
    vec3 silver_granite = vec3(0.115, 0.120, 0.128); // [D]
    vec3 buff_granite = vec3(0.185, 0.148, 0.120); // [D]
    vec3 a = mix(silver_granite, buff_granite, feldspar_t) * scan_contrast;

    float facet_contrast = mix(0.64, 1.26, clamp(ridge_rib * 0.62 + ledge * 0.38, 0.0, 1.0));
    a *= facet_contrast;

    float streak_n = fbm4(vec3(wp.x * 0.055 + 2.1, wp.y * 0.016, wp.z * 0.055 - 3.7));
    float streak_fine = vnoise3(vec3(wp.x * 0.18, wp.y * 0.036, wp.z * 0.18));
    float water_streak = smoothstep(0.52, 0.80, streak_n * 0.68 + streak_fine * 0.32) * smoothstep(0.15, 0.65, steep_cliff);
    a = mix(a, a * vec3(0.60, 0.52, 0.44), water_streak * 0.62);

    float micro_frac = 1.0 - smoothstep(0.50, 1.05, ratio);
    float crevice_w = clamp(crack * mix(0.62, 0.92, micro_frac) * (0.68 + 0.28 * steep_cliff), 0.0, 0.88);
    a *= 1.0 - crevice_w * 0.67;

    float close_granite = 1.0 - smoothstep(10.0, 32.0, cam_dist);
    if (close_granite > 0.002) {
        float mica_n = vnoise3(wp * 34.0) * 0.55 + vnoise3(wp * 78.0) * 0.45;
        a *= mix(1.0, 0.76 + 0.46 * mica_n, close_granite * 0.62);
    }
    return a;
}

void sample_rock_triplanar(
    vec3 tri_w, vec3 world_norm,
    vec2 uv_x, vec2 uv_y, vec2 uv_z,
    vec2 dx_x, vec2 dy_x,
    vec2 dx_y, vec2 dy_y,
    vec2 dx_z, vec2 dy_z,
    float var_fade,
    float cam_dist,
    out vec3 out_alb, out vec3 out_world_nrm, out float out_h) {
    vec3 tw = max(tri_w - vec3(0.04), vec3(0.0)); // [D]
    tw /= max(tw.x + tw.y + tw.z, 0.0001);

    mat2 macro_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
    float micro_w = 1.0 - smoothstep(6.0, 18.0, cam_dist);
    const float micro_s = 3.2;
    vec3 alb_acc = vec3(0.0);
    float h_acc = 0.0;
    vec3 t_x = vec3(0.0, 0.0, 1.0);
    vec3 t_y = vec3(0.0, 0.0, 1.0);
    vec3 t_z = vec3(0.0, 0.0, 1.0);

    if (tw.x > 0.0001) {
        vec3 a_t, n_t;
        float h_t;
        sample_stochastic_layer(uv_x, dx_x, dy_x, LAYER_ROCK, var_fade, a_t, n_t, h_t);
        vec2 muv = (macro_rot * uv_x) * 0.13 + vec2(0.37, 0.71);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, LAYER_ROCK), (macro_rot * dx_x) * 0.13, (macro_rot * dy_x) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.x;
        h_acc += h_t * tw.x;
        t_x = n_t * 2.0 - 1.0;
        if (micro_w > 0.002) {
            vec3 mn = textureGrad(normal_arr, vec3(uv_x * micro_s + vec2(0.19, 0.61), LAYER_ROCK), dx_x * micro_s, dy_x * micro_s).rgb * 2.0 - 1.0;
            mn.y = -mn.y;
            t_x = normalize(vec3(t_x.xy + mn.xy * (0.48 * micro_w), max(t_x.z, 0.12)));
        }
    }
    if (tw.y > 0.0001) {
        vec3 a_t, n_t;
        float h_t;
        sample_stochastic_layer(uv_y, dx_y, dy_y, LAYER_ROCK, var_fade, a_t, n_t, h_t);
        vec2 muv = (macro_rot * uv_y) * 0.13 + vec2(0.53, 0.19);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, LAYER_ROCK), (macro_rot * dx_y) * 0.13, (macro_rot * dy_y) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.y;
        h_acc += h_t * tw.y;
        t_y = n_t * 2.0 - 1.0;
        if (micro_w > 0.002) {
            vec3 mn = textureGrad(normal_arr, vec3(uv_y * micro_s + vec2(0.47, 0.23), LAYER_ROCK), dx_y * micro_s, dy_y * micro_s).rgb * 2.0 - 1.0;
            mn.y = -mn.y;
            t_y = normalize(vec3(t_y.xy + mn.xy * (0.48 * micro_w), max(t_y.z, 0.12)));
        }
    }
    if (tw.z > 0.0001) {
        vec3 a_t, n_t;
        float h_t;
        sample_stochastic_layer(uv_z, dx_z, dy_z, LAYER_ROCK, var_fade, a_t, n_t, h_t);
        vec2 muv = (macro_rot * uv_z) * 0.13 + vec2(0.17, 0.83);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, LAYER_ROCK), (macro_rot * dx_z) * 0.13, (macro_rot * dy_z) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.z;
        h_acc += h_t * tw.z;
        t_z = n_t * 2.0 - 1.0;
        if (micro_w > 0.002) {
            vec3 mn = textureGrad(normal_arr, vec3(uv_z * micro_s + vec2(0.73, 0.37), LAYER_ROCK), dx_z * micro_s, dy_z * micro_s).rgb * 2.0 - 1.0;
            mn.y = -mn.y;
            t_z = normalize(vec3(t_z.xy + mn.xy * (0.48 * micro_w), max(t_z.z, 0.12)));
        }
    }

    out_alb = alb_acc;
    out_world_nrm = reorient_triplanar_world_nrm(world_norm, tw, t_x, t_y, t_z);
    out_h = h_acc;
}

// Validity-weighted 4-tap bilinear sample of u_surf_hydro_tex (sentinel R < -0.25 marks uncovered sub-basins).
// Clipmap-centered radial feathering [0.82..0.98] guarantees identical behavior across main and shadow passes.
vec4 sample_surf_hydro_clipmap(vec2 scene_xz, out float out_weight) {
    out_weight = 0.0;
    if (u_surf_hydro_origin_span.w <= 0.5) {
        return vec4(0.0);
    }
    vec2 sh_uv = (scene_xz - u_surf_hydro_origin_span.xy) * u_surf_hydro_origin_span.z;
    if (sh_uv.x <= 0.004 || sh_uv.x >= 0.996 || sh_uv.y <= 0.004 || sh_uv.y >= 0.996) {
        return vec4(0.0);
    }
    float sh_edge = smoothstep(0.004, 0.045, min(min(sh_uv.x, 1.0 - sh_uv.x), min(sh_uv.y, 1.0 - sh_uv.y)));
    float sh_rad = 1.0 - smoothstep(0.82, 0.98, length(sh_uv - vec2(0.5)) * 2.0);
    float base_w = sh_edge * sh_rad;
    if (base_w <= 0.001) {
        return vec4(0.0);
    }

    vec2 tex_size = vec2(textureSize(u_surf_hydro_tex, 0));
    vec2 tc = sh_uv * tex_size - vec2(0.5);
    ivec2 p0 = ivec2(floor(tc));
    vec2 f = clamp(tc - vec2(p0), vec2(0.0), vec2(1.0));
    ivec2 max_p = ivec2(tex_size) - ivec2(1);
    ivec2 p00 = clamp(p0, ivec2(0), max_p);
    ivec2 p10 = clamp(p0 + ivec2(1, 0), ivec2(0), max_p);
    ivec2 p01 = clamp(p0 + ivec2(0, 1), ivec2(0), max_p);
    ivec2 p11 = clamp(p0 + ivec2(1, 1), ivec2(0), max_p);

    vec4 s00 = texelFetch(u_surf_hydro_tex, p00, 0);
    vec4 s10 = texelFetch(u_surf_hydro_tex, p10, 0);
    vec4 s01 = texelFetch(u_surf_hydro_tex, p01, 0);
    vec4 s11 = texelFetch(u_surf_hydro_tex, p11, 0);

    float w00 = (1.0 - f.x) * (1.0 - f.y) * step(-0.25, s00.r);
    float w10 = f.x * (1.0 - f.y) * step(-0.25, s10.r);
    float w01 = (1.0 - f.x) * f.y * step(-0.25, s01.r);
    float w11 = f.x * f.y * step(-0.25, s11.r);

    float valid_cov = w00 + w10 + w01 + w11;
    if (valid_cov <= 0.0001) {
        return vec4(0.0);
    }
    out_weight = base_w * valid_cov;
    return (s00 * w00 + s10 * w10 + s01 * w01 + s11 * w11) / valid_cov;
}

void vertex() {
    v_w0 = COLOR;
    v_w1 = CUSTOM0;
    vec3 bare_norm = normalize(NORMAL);
    vec3 bare_world_norm = normalize((MODEL_MATRIX * vec4(bare_norm, 0.0)).xyz);
    v_world_norm = bare_world_norm;
    float bare_y = VERTEX.y;
    vec3 snow_wp = vec3(UV.x * 8.0, bare_y, UV.y * 8.0);
    v_tri_pos = snow_wp;
    v_site_ecology = UV2;

    float canopy_shade = clamp(UV2.y, 0.0, 1.0);
    float dist_water_m = clamp(CUSTOM1.x, 0.0, 6.0);
    vec2 water_dist_grad = CUSTOM2.xy;
    float canopy_deficit = clamp(CUSTOM1.y, 0.0, 1.0);
    float berm_gain = clamp(CUSTOM1.z, 0.0, 1.0);
    float trunk_melt_prox = clamp(CUSTOM3.x, 0.0, 1.0);
    float emergent_drift_mult = max(0.15, CUSTOM1.w);
    vec2 snow_mult_grad = CUSTOM2.zw;
    v_tree_well = vec3(canopy_deficit, berm_gain, trunk_melt_prox);
    v_grass_cover = CUSTOM3.y;

    // Sample GPU watershed clipmap FIRST (clipmap-centered UV fade, 100% observer- and shadow-pass-independent).
    vec3 bare_scene_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float hydro_w = 0.0;
    vec4 hydro_sample = sample_surf_hydro_clipmap(bare_scene_pos.xz, hydro_w);

    float pixel_swe_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float elev_asl = u_asl_datum_m + bare_y;
        float lut_warp_w = (u_surf_hydro_origin_span.w > 0.5)
            ? (1.0 - hydro_w)
            : smoothstep(2950.0, 3300.0, elev_asl);
        if (lut_warp_w > 0.001) {
            float v_sw = (vnoise3(snow_wp * 0.0085) - 0.5) * 95.0 + (vnoise3(snow_wp * 0.022) - 0.5) * 42.0;
            vec3 gully_p = vec3(snow_wp.x * 0.016 + snow_wp.z * 0.012, snow_wp.y * 0.005, snow_wp.z * 0.016 - snow_wp.x * 0.012);
            float snow_gully_n = 1.0 - abs(vnoise3(gully_p) * 2.0 - 1.0);
            float v_north = clamp(-bare_world_norm.z, 0.0, 1.0);
            float v_south = clamp(bare_world_norm.z, 0.0, 1.0) * (1.0 - canopy_shade * 0.75);
            elev_asl += (v_sw * 0.85 + (snow_gully_n - 0.45) * 80.0 * (0.55 + 0.45 * v_north - 0.25 * v_south)) * lut_warp_w;
        }
        pixel_swe_m = sample_snow_lut_swe(
            u_snow_lut_tex, elev_asl, u_snow_lut_min_elev_m, u_snow_lut_max_elev_m,
            bare_world_norm, canopy_shade);
    } else {
        pixel_swe_m = smoothstep(0.06, 0.85, u_snow_cover) * 0.24;
    }

    float cliff_ok = smoothstep(0.52, 0.78, bare_world_norm.y);
    float tree_well_factor = max(0.08, 1.0 - canopy_deficit + berm_gain);
    float total_snow_mult = emergent_drift_mult * tree_well_factor;
    float local_swe_m = max(0.0, pixel_swe_m * total_snow_mult);
    float base_depth_m = local_swe_m * (1000.0 / max(u_snow_density, 1.0));
    if (hydro_w > 0.001) {
        float gpu_snow_m = max(hydro_sample.r, 0.0) * total_snow_mult;
        base_depth_m = mix(base_depth_m, gpu_snow_m, hydro_w);
    }
    float d_full = base_depth_m * cliff_ok;

    // Snowpack taper at angle of repose into open stream banks.
    const float TAN_SNOW_REPOSE = 0.62486935;
    float d_repose = dist_water_m * TAN_SNOW_REPOSE;
    float snow_depth_m = d_full;
    float d_repose_slope = 0.0;
    float h_rep = 1.0;
    float k_creep = min(d_full, max(0.06, d_full * 0.35));
    if (dist_water_m < 5.95 && d_full > 0.001 && d_repose < d_full + k_creep) {
        h_rep = clamp(0.5 + 0.5 * (d_repose - d_full) / k_creep, 0.0, 1.0);
        snow_depth_m = max(0.0, mix(d_repose, d_full, h_rep) - k_creep * h_rep * (1.0 - h_rep));
        d_repose_slope = (1.0 - h_rep) * TAN_SNOW_REPOSE;
    }

    float basal_melt_gate = smoothstep(0.12, 0.55, clamp(u_snow_melt, 0.0, 1.0));
    float basal_well = trunk_melt_prox * mix(0.12, 0.34, basal_melt_gate) * smoothstep(0.04, 0.28, snow_depth_m);
    snow_depth_m = max(0.0, snow_depth_m - basal_well);

    VERTEX.y += snow_depth_m;
    if (snow_depth_m > 0.004 || d_repose_slope > 0.01) {
        float bare_y_safe = max(bare_norm.y, 0.08);
        float bare_gx = -bare_norm.x / bare_y_safe;
        float bare_gz = -bare_norm.z / bare_y_safe;
        // Scale snow drift gradient from the active GPU-blended base depth (not coarse LUT alone).
        float base_scale_m = (base_depth_m / max(total_snow_mult, 0.08)) * cliff_ok;
        float snow_gx = h_rep * (base_scale_m * snow_mult_grad.x) + d_repose_slope * water_dist_grad.x;
        float snow_gz = h_rep * (base_scale_m * snow_mult_grad.y) + d_repose_slope * water_dist_grad.y;
        vec3 displaced_norm = normalize(vec3(-(bare_gx + snow_gx), 1.0, -(bare_gz + snow_gz)));
        NORMAL = normalize(mix(bare_norm, displaced_norm, smoothstep(0.004, 0.12, snow_depth_m)));
    }

    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_snow_info = vec4(pixel_swe_m, snow_depth_m, dist_water_m, emergent_drift_mult);
    v_bank_slope = d_repose_slope * water_dist_grad;
}

// Kubelka-Munk snow layer over a reflecting substrate.
vec3 bank_snow_fraction(vec3 bulk, vec3 soil, float tau) {
    vec3 a = clamp(bulk, vec3(0.0001), vec3(1.0));
    vec3 z = tau * (1.0 - a * a) / a;
    vec3 ratio = mix((1.0 - exp(-z)) / max(z, vec3(0.0001)),
                     1.0 - z * 0.5, 1.0 - step(vec3(0.0001), z));
    vec3 c = (tau / a) * ratio;
    vec3 g = clamp(soil, vec3(0.0), vec3(1.0));
    return c * (1.0 - a * g) / (1.0 + c * a * (a - g));
}

void warp_splat_weights(vec3 tri_pos, float cam_dist, inout vec4 w0, inout vec4 w1) {
    float w_max_raw = max(max(max(w0.x, w0.y), max(w0.z, w0.w)), max(max(w1.x, w1.y), max(w1.z, w1.w)));
    if (w_max_raw >= 0.999 || cam_dist >= 600.0) {
        return;
    }
    vec3 dom_p = tri_pos + vec3(
        (fbm4(tri_pos * 0.24 + vec3(3.1, 0.7, 9.4)) - 0.5) * 2.85
            + (fbm4(tri_pos * 0.72 + vec3(5.3, 1.1, 2.7)) - 0.5) * 0.95
            + (vnoise3(tri_pos * 0.95 + vec3(1.2, 0.3, 4.8)) - 0.5) * 0.75,
        0.0,
        (fbm4(tri_pos * 0.24 + vec3(7.9, 1.3, 2.6)) - 0.5) * 2.85
            + (fbm4(tri_pos * 0.72 + vec3(1.8, 0.5, 6.2)) - 0.5) * 0.95
            + (vnoise3(tri_pos * 0.95 + vec3(6.4, 0.8, 1.9)) - 0.5) * 0.75);
    float t_macro = fbm4(dom_p * 0.28 + vec3(2.1, 0.4, 5.7));
    float t_mid   = fbm4(dom_p * 1.15 + vec3(8.3, 1.2, 3.1));
    float t_fine  = cam_dist < 70.0
        ? (vnoise3(dom_p * 5.5) * 0.6 + vnoise3(dom_p * 14.0) * 0.4)
        : 0.5;
    float t_grain = cam_dist < 36.0 ? vnoise3(dom_p * 24.0 + vec3(1.9, 0.3, 4.1)) : 0.5;
    float t_crag  = fbm4(dom_p * 0.65 + vec3(4.7, 2.3, 9.1));

    vec4 h0 = vec4(
        t_macro * 0.38 + t_mid * 0.34 + t_fine * 0.18 + t_grain * 0.10,
        (1.0 - t_macro) * 0.32 + t_mid * 0.32 + (1.0 - t_fine) * 0.24 + (1.0 - t_grain) * 0.12,
        t_crag * 0.48 + t_fine * 0.30 + t_grain * 0.10 + 0.12,
        t_macro * 0.52 + t_mid * 0.30 + t_fine * 0.08 + 0.10
    );
    vec4 h1 = vec4(
        (1.0 - t_crag) * 0.32 + t_fine * 0.38 + t_mid * 0.18 + t_grain * 0.12,
        t_macro * 0.36 + (1.0 - t_mid) * 0.34 + t_fine * 0.20 + (1.0 - t_grain) * 0.10,
        t_macro * 0.36 + (1.0 - t_mid) * 0.32 + t_fine * 0.22 + t_grain * 0.10,
        (1.0 - t_macro) * 0.42 + (1.0 - t_mid) * 0.34 + (1.0 - t_fine) * 0.16 + (1.0 - t_grain) * 0.08
    );

    float splat_fade = 1.0 - smoothstep(180.0, 600.0, cam_dist);
    float trans_str = mix(0.88, 0.46, smoothstep(45.0, 240.0, cam_dist)) * (0.45 + 0.55 * splat_fade);
    vec4 act0 = smoothstep(vec4(0.002), vec4(0.14), w0);
    vec4 act1 = smoothstep(vec4(0.002), vec4(0.14), w1);
    vec4 eff0 = w0 + act0 * (h0 * trans_str);
    vec4 eff1 = w1 + act1 * (h1 * trans_str);
    float eff_max = max(max(max(eff0.x, eff0.y), max(eff0.z, eff0.w)), max(max(eff1.x, eff1.y), max(eff1.z, eff1.w)));
    float win = mix(0.28, 0.40, smoothstep(18.0, 140.0, cam_dist));
    vec4 bw0 = pow(max(eff0 - vec4(eff_max - win), vec4(0.0)), vec4(1.35)) * act0;
    vec4 bw1 = pow(max(eff1 - vec4(eff_max - win), vec4(0.0)), vec4(1.35)) * act1;
    float bsum = bw0.x + bw0.y + bw0.z + bw0.w + bw1.x + bw1.y + bw1.z + bw1.w;
    if (bsum > 0.0001) {
        w0 = mix(w0, bw0 / bsum, splat_fade);
        w1 = mix(w1, bw1 / bsum, splat_fade);
    }
}

void eval_mid_far_alpine_rock(
    vec3 wp, vec3 dwp_dx, vec3 dwp_dy, vec3 tri_w, vec3 world_norm, vec3 rock_wn,
    float rock_ledge, float rock_crack, float rock_ridge_rib,
    float cam_dist, float pixel_m, float steep_cliff_amt,
    float frag_elev_asl, float snow_warp, float northness, float sun_exposure,
    float emergent_drift_bias, float pixel_swe_m, float alpine_snow_w,
    float mid_far_alpine, float gravel_frac,
    inout vec3 alb, inout float rgh, inout vec3 rock_world_nrm, inout float rock_nrm_bypass,
    out float out_mid_far_snow_w) {
    out_mid_far_snow_w = 0.0;
    if (mid_far_alpine <= 0.002) {
        return;
    }

    vec3 tw_m = max(tri_w - vec3(0.10), vec3(0.0));
    tw_m /= max(tw_m.x + tw_m.y + tw_m.z, 0.0001);
    mat2 rot1 = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
    mat2 rot2 = mat2(vec2(0.52, -0.854), vec2(0.854, 0.52));

    const float s1 = 0.16;
    const float s2 = 0.045;
    const float s3 = 0.013;
    vec2 ux1 = wp.zy * s1; vec2 uy1 = wp.xz * s1; vec2 uz1 = wp.xy * s1;
    vec2 ux2 = (rot1 * wp.zy) * s2 + vec2(0.37, 0.71);
    vec2 uy2 = (rot1 * wp.xz) * s2 + vec2(0.53, 0.19);
    vec2 uz2 = (rot1 * wp.xy) * s2 + vec2(0.17, 0.83);
    vec2 ux3 = (rot2 * wp.zy) * s3 + vec2(0.21, 0.64);
    vec2 uy3 = (rot2 * wp.xz) * s3 + vec2(0.77, 0.31);
    vec2 uz3 = (rot2 * wp.xy) * s3 + vec2(0.41, 0.89);

    vec2 dux1_dx = dwp_dx.zy * s1; vec2 dux1_dy = dwp_dy.zy * s1;
    vec2 duy1_dx = dwp_dx.xz * s1; vec2 duy1_dy = dwp_dy.xz * s1;
    vec2 duz1_dx = dwp_dx.xy * s1; vec2 duz1_dy = dwp_dy.xy * s1;
    vec2 dux2_dx = (rot1 * dwp_dx.zy) * s2; vec2 dux2_dy = (rot1 * dwp_dy.zy) * s2;
    vec2 duy2_dx = (rot1 * dwp_dx.xz) * s2; vec2 duy2_dy = (rot1 * dwp_dy.xz) * s2;
    vec2 duz2_dx = (rot1 * dwp_dx.xy) * s2; vec2 duz2_dy = (rot1 * dwp_dy.xy) * s2;
    vec2 dux3_dx = (rot2 * dwp_dx.zy) * s3; vec2 dux3_dy = (rot2 * dwp_dy.zy) * s3;
    vec2 duy3_dx = (rot2 * dwp_dx.xz) * s3; vec2 duy3_dy = (rot2 * dwp_dy.xz) * s3;
    vec2 duz3_dx = (rot2 * dwp_dx.xy) * s3; vec2 duz3_dy = (rot2 * dwp_dy.xy) * s3;

    vec3 alb1 = vec3(0.0); vec3 alb2 = vec3(0.0); vec3 alb3 = vec3(0.0);
    vec3 n1_x = vec3(0.0, 0.0, 1.0); vec3 n2_x = vec3(0.0, 0.0, 1.0); vec3 n3_x = vec3(0.0, 0.0, 1.0);
    vec3 n1_y = vec3(0.0, 0.0, 1.0); vec3 n2_y = vec3(0.0, 0.0, 1.0); vec3 n3_y = vec3(0.0, 0.0, 1.0);
    vec3 n1_z = vec3(0.0, 0.0, 1.0); vec3 n2_z = vec3(0.0, 0.0, 1.0); vec3 n3_z = vec3(0.0, 0.0, 1.0);
    if (tw_m.x > 0.001) {
        alb1 += textureGrad(albedo_arr, vec3(ux1, LAYER_ROCK), dux1_dx, dux1_dy).rgb * tw_m.x;
        n1_x = textureGrad(normal_arr, vec3(ux1, LAYER_ROCK), dux1_dx, dux1_dy).rgb * 2.0 - 1.0;
        n1_x.y = -n1_x.y;
        vec3 a2_x;
        float h_tmp;
        sample_stochastic_layer(ux2, dux2_dx, dux2_dy, LAYER_ROCK, 0.72, a2_x, n2_x, h_tmp);
        alb2 += a2_x * tw_m.x;
        n2_x = n2_x * 2.0 - 1.0;
        n2_x.xy = transpose(rot1) * n2_x.xy;
        vec3 a3_x;
        sample_stochastic_layer(ux3, dux3_dx, dux3_dy, LAYER_ROCK, 0.72, a3_x, n3_x, h_tmp);
        alb3 += a3_x * tw_m.x;
        n3_x = n3_x * 2.0 - 1.0;
        n3_x.xy = transpose(rot2) * n3_x.xy;
    }
    if (tw_m.y > 0.001) {
        alb1 += textureGrad(albedo_arr, vec3(uy1, LAYER_ROCK), duy1_dx, duy1_dy).rgb * tw_m.y;
        n1_y = textureGrad(normal_arr, vec3(uy1, LAYER_ROCK), duy1_dx, duy1_dy).rgb * 2.0 - 1.0;
        n1_y.y = -n1_y.y;
        vec3 a2_y;
        float h_tmp;
        sample_stochastic_layer(uy2, duy2_dx, duy2_dy, LAYER_ROCK, 0.72, a2_y, n2_y, h_tmp);
        alb2 += a2_y * tw_m.y;
        n2_y = n2_y * 2.0 - 1.0;
        n2_y.xy = transpose(rot1) * n2_y.xy;
        vec3 a3_y;
        sample_stochastic_layer(uy3, duy3_dx, duy3_dy, LAYER_ROCK, 0.72, a3_y, n3_y, h_tmp);
        alb3 += a3_y * tw_m.y;
        n3_y = n3_y * 2.0 - 1.0;
        n3_y.xy = transpose(rot2) * n3_y.xy;
    }
    if (tw_m.z > 0.001) {
        alb1 += textureGrad(albedo_arr, vec3(uz1, LAYER_ROCK), duz1_dx, duz1_dy).rgb * tw_m.z;
        n1_z = textureGrad(normal_arr, vec3(uz1, LAYER_ROCK), duz1_dx, duz1_dy).rgb * 2.0 - 1.0;
        n1_z.y = -n1_z.y;
        vec3 a2_z;
        float h_tmp;
        sample_stochastic_layer(uz2, duz2_dx, duz2_dy, LAYER_ROCK, 0.72, a2_z, n2_z, h_tmp);
        alb2 += a2_z * tw_m.z;
        n2_z = n2_z * 2.0 - 1.0;
        n2_z.xy = transpose(rot1) * n2_z.xy;
        vec3 a3_z;
        sample_stochastic_layer(uz3, duz3_dx, duz3_dy, LAYER_ROCK, 0.72, a3_z, n3_z, h_tmp);
        alb3 += a3_z * tw_m.z;
        n3_z = n3_z * 2.0 - 1.0;
        n3_z.xy = transpose(rot2) * n3_z.xy;
    }

    float d_mid = smoothstep(95.0, 260.0, cam_dist);
    float d_far = smoothstep(220.0, 720.0, cam_dist);
    vec3 photo_rock = mix(mix(alb1, alb2, mix(0.32, 0.72, d_mid)), alb3, d_far * 0.68);

    float n_m2 = mix(0.32, 0.70, d_mid);
    float n_f3 = d_far * 0.62;
    float n_boost = 1.15 + 0.40 * steep_cliff_amt;
    vec3 tx = mix(mix(n1_x, n2_x, n_m2), n3_x, n_f3); tx.xy *= n_boost;
    vec3 ty = mix(mix(n1_y, n2_y, n_m2), n3_y, n_f3); ty.xy *= n_boost;
    vec3 tz = mix(mix(n1_z, n2_z, n_m2), n3_z, n_f3); tz.xy *= n_boost;
    vec3 alpine_world_nrm = reorient_triplanar_world_nrm(rock_wn, tw_m, tx, ty, tz);

    vec3 p_m = wp * 0.009;
    vec3 w_m = vec3(fbm4(p_m + vec3(3.1, 7.2, 1.8)), fbm4(p_m + vec3(9.4, 2.5, 6.3)), fbm4(p_m + vec3(5.2, 8.9, 4.1))) - vec3(0.5);
    // Moderately dipping Colorado granite conjugate joints + gently dipping exfoliation sheets (~1.0-2.0x aspect).
    vec3 joint_n1 = normalize(vec3(0.68, 0.62, 0.39));
    vec3 joint_n2 = normalize(vec3(-0.46, 0.54, 0.70));
    vec3 sheet_n = normalize(vec3(0.28, 0.88, 0.38));
    float slab_crack = 0.0;
    float crack_keep = 1.0 - smoothstep(1.2, 5.5, pixel_m);
    if (crack_keep > 0.0) {
        vec3 p_d = wp * 0.055;
        vec3 detail_warp = vec3(fbm4(p_d + vec3(1.7, 4.9, 8.2)), fbm4(p_d + vec3(6.1, 2.3, 9.7)), fbm4(p_d + vec3(4.4, 8.1, 3.5))) - vec3(0.5);
        float j_u1 = dot(wp, joint_n1) * 0.11 + w_m.x * 0.95 + detail_warp.x * 0.30;
        float j_u2 = dot(wp, joint_n2) * 0.14 + w_m.y * 0.85 + detail_warp.y * 0.26;
        float j_us = dot(wp, sheet_n) * 0.12 + w_m.z * 0.75 + detail_warp.z * 0.24;
        float c1 = abs(vnoise3(vec3(j_u1, wp.y * 0.062, dot(wp, joint_n2) * 0.068)) - 0.5) * 2.0;
        float c2 = abs(vnoise3(vec3(j_u2, wp.y * 0.078, dot(wp, joint_n1) * 0.082) + vec3(4.3, 1.9, 7.1)) - 0.5) * 2.0;
        float c3 = abs(vnoise3(vec3(j_us, wp.x * 0.064, wp.z * 0.064) + vec3(8.7, 5.2, 2.4)) - 0.5) * 2.0;
        float cw_pad = clamp(pixel_m * 0.06, 0.0, 0.28);
        float k1 = (1.0 - smoothstep(0.0, 0.18 + cw_pad, c1)) * (0.18 / (0.18 + cw_pad));
        float k2 = (1.0 - smoothstep(0.0, 0.16 + cw_pad, c2)) * (0.16 / (0.16 + cw_pad));
        float k3 = (1.0 - smoothstep(0.0, 0.15 + cw_pad, c3)) * (0.15 / (0.15 + cw_pad));
        slab_crack = crack_keep * clamp(k1 * 0.50 + k2 * 0.42 + k3 * 0.34, 0.0, 1.0);
    }

    float rock_l = terrain_luma(photo_rock);
    float combined_crack = clamp(max(rock_crack, slab_crack * 0.85), 0.0, 1.0);
    vec3 mountain_rock = eval_colorado_granite_albedo(
        wp, photo_rock, rock_ledge, combined_crack, rock_ridge_rib, cam_dist, steep_cliff_amt);

    // Pixel-footprint-filtered granite conjugate fractures & exfoliation facets with bounded tangent tilt (<= 0.58).
    float joint_keep = 1.0 - smoothstep(2.5, 16.0, pixel_m);
    float strata_keep = 1.0 - smoothstep(10.0, 56.0, pixel_m);
    if (strata_keep > 0.002) {
        float dj1 = dot(wp, joint_n1) * 0.042 + w_m.x * 0.72;
        float dj2 = dot(wp, joint_n2) * 0.056 + w_m.y * 0.60;
        float djs = dot(wp, sheet_n) * 0.048 + w_m.z * 0.58;
        const float eps_j = 0.09;
        float s1_0 = 1.0 - abs(vnoise3(vec3(dj1, wp.y * 0.026, dot(wp, joint_n2) * 0.030)) * 2.0 - 1.0);
        float s1_p = 1.0 - abs(vnoise3(vec3(dj1 + eps_j, wp.y * 0.026, dot(wp, joint_n2) * 0.030)) * 2.0 - 1.0);
        float s2_0 = 1.0 - abs(vnoise3(vec3(dj2, wp.y * 0.034, dot(wp, joint_n1) * 0.036) + vec3(5.1, 2.7, 8.4)) * 2.0 - 1.0);
        float s2_p = 1.0 - abs(vnoise3(vec3(dj2 + eps_j, wp.y * 0.034, dot(wp, joint_n1) * 0.036) + vec3(5.1, 2.7, 8.4)) * 2.0 - 1.0);
        float ss_0 = 1.0 - abs(vnoise3(vec3(djs, wp.x * 0.028, wp.z * 0.028) + vec3(9.3, 4.1, 1.6)) * 2.0 - 1.0);
        float ss_p = 1.0 - abs(vnoise3(vec3(djs + eps_j, wp.x * 0.028, wp.z * 0.028) + vec3(9.3, 4.1, 1.6)) * 2.0 - 1.0);

        vec3 j_grad = joint_n1 * ((s1_p - s1_0) * (0.042 / eps_j)) * 0.52
                    + joint_n2 * ((s2_p - s2_0) * (0.056 / eps_j)) * 0.44
                    + sheet_n * ((ss_p - ss_0) * (0.048 / eps_j)) * 0.36;
        vec3 j_tan = (j_grad - alpine_world_nrm * dot(j_grad, alpine_world_nrm)) * (3.2 * mix(strata_keep * 0.5, 1.0, joint_keep));
        float j_len = length(j_tan);
        if (j_len > 0.58) {
            j_tan *= (0.58 / j_len);
        }
        alpine_world_nrm = normalize(alpine_world_nrm - j_tan);
        float joint_step = smoothstep(0.42, 0.88, max(s1_0, max(s2_0 * 0.92, ss_0 * 0.85)));
        mountain_rock *= mix(0.84, 1.12, joint_step * strata_keep);
    }

    // Alpine summit snow shelves & bowls driven by macro slope, granite ledges & aspect (no vertical groove leakage).
    vec3 chute_coord = vec3(wp.x * 0.018 + wp.z * 0.014, wp.y * 0.012, wp.z * 0.018 - wp.x * 0.014);
    float chute_n = 1.0 - abs(fbm4(chute_coord + w_m * 0.65) * 2.0 - 1.0);
    float rock_ny_catch = mix(world_norm.y, rock_wn.y, 0.35) + (rock_ledge - 0.45) * 0.09;
    float gully_ribbon = smoothstep(0.66, 0.88, chute_n) * smoothstep(0.56, 0.80, rock_ny_catch);
    float high_summit_cap = smoothstep(0.64, 0.78, rock_ny_catch) * smoothstep(3780.0, 4120.0, frag_elev_asl + snow_warp * 0.75 + northness * 75.0 - sun_exposure * 65.0 + emergent_drift_bias * 85.0);
    float high_chute_elev = smoothstep(3550.0, 3880.0, frag_elev_asl + snow_warp * 0.60 + northness * 70.0 - sun_exposure * 65.0 + emergent_drift_bias * 85.0);
    float snow_gully = clamp(max(gully_ribbon * high_chute_elev * smoothstep(0.08, 0.45, alpine_snow_w + 0.25 * high_chute_elev), high_summit_cap * alpine_snow_w), 0.0, 1.0);
    if (u_snow_lut_enabled > 0.5) {
        snow_gully *= smoothstep(0.004, 0.075, pixel_swe_m);
    }
    float snow_gully_mask = smoothstep(0.36, 0.52, snow_gully);
    vec3 snow_gully_col = mix(vec3(0.78, 0.82, 0.88), vec3(0.90, 0.92, 0.96), smoothstep(0.25, 0.72, rock_l));
    vec3 far_alpine_col = mix(mountain_rock, snow_gully_col, snow_gully_mask);

    float blend_amt = mid_far_alpine * mix(0.74, 0.96, smoothstep(75.0, 220.0, cam_dist));
    alb = mix(alb, far_alpine_col, blend_amt);
    rgh = mix(rgh, mix(0.91, 0.84, snow_gully_mask), blend_amt * 0.88);
    rock_world_nrm = normalize(mix(rock_world_nrm, alpine_world_nrm, blend_amt * 0.92));
    rock_nrm_bypass = clamp(mix(rock_nrm_bypass, (1.0 - snow_gully_mask) * (1.0 - gravel_frac * 0.70), blend_amt), 0.0, 1.0);
    out_mid_far_snow_w = blend_amt * snow_gully_mask;
}

void eval_terrain_snow_cover(
    vec3 snow_wp, vec3 world_norm, float rock_w, float alpine_w,
    float rock_ledge, float rock_ridge_rib, float snow_w, float mid_far_snow_w,
    float pixel_swe_m, float snow_fine, float slope_snow_ok, float creek_snow_keep,
    float near_creek, float optical_snow, float frag_elev_asl,
    float cold_shelter, float sun_exposure, float emergent_drift, float emergent_drift_bias,
    vec3 tree_well, float dyn_snow_mod, float dyn_wet_melt,
    float hydro_weight, float hydro_snow_depth_m, float cam_dist,
    out float out_combined_snow, out float out_bare_melt_rim) {
    float canopy_deficit = clamp(tree_well.x, 0.0, 1.0);
    float berm_gain = clamp(tree_well.y, 0.0, 1.0);
    float trunk_melt_prox = clamp(tree_well.z, 0.0, 1.0);
    float frag_tree_well = max(0.08, 1.0 - canopy_deficit + berm_gain);
    float spring_melt_gate = smoothstep(0.12, 0.55, clamp(u_snow_melt, 0.0, 1.0));
    float rock_outcrop_expose = clamp(rock_w + (1.0 - smoothstep(0.68, 0.80, world_norm.y)), 0.0, 1.0);
    float rib_cut = ((rock_ridge_rib - 0.56) * 0.14 - (rock_ledge - 0.50) * 0.08) * rock_outcrop_expose;

    float env_snow = 0.0;
    out_combined_snow = snow_w;
    out_bare_melt_rim = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float rock_shed_smooth = smoothstep(0.55, 0.95, rock_w) * 0.055;
        float rock_shed_alpine = clamp(rock_w * 0.045 + max(rib_cut, 0.0) * 0.35, 0.0, 0.14);
        float rock_shed = mix(rock_shed_smooth, rock_shed_alpine, alpine_w) * (1.0 - smoothstep(0.10, 0.32, pixel_swe_m));
        float trunk_melt_clear = trunk_melt_prox * spring_melt_gate * mix(0.035, 0.115, clamp(u_snow_melt, 0.0, 1.0));
        float swe_to_depth = 1000.0 / max(u_snow_density, 1.0);
        float local_swe_m = max(0.0, pixel_swe_m * emergent_drift * frag_tree_well + dyn_snow_mod * 0.06 - dyn_wet_melt * 0.04 - rock_shed - trunk_melt_clear);
        float env_gate = smoothstep(0.0015, 0.012, pixel_swe_m + dyn_snow_mod * 0.02);
        float local_depth_m = local_swe_m * swe_to_depth;
        if (hydro_weight > 0.001) {
            float gpu_depth_m = max(0.0, hydro_snow_depth_m * emergent_drift * frag_tree_well - (rock_shed + trunk_melt_clear) * swe_to_depth);
            local_depth_m = mix(local_depth_m, gpu_depth_m, hydro_weight);
            env_gate = mix(env_gate, smoothstep(0.004, 0.025, gpu_depth_m), hydro_weight);
        }
        float far_toe_t = smoothstep(80.0, 460.0, cam_dist);
        float dist_toe_scale = mix(0.014, mix(0.095, 0.042, alpine_w), far_toe_t);
        float toe_macro_round = far_toe_t > 0.001 ? ((vnoise3(snow_wp * 0.065) - 0.5) * 0.075 * far_toe_t) : 0.0;
        float toe_macro = mix(toe_macro_round, -rib_cut, alpine_w);
        float local_toe_perturb = ((snow_fine - 0.5) * dist_toe_scale + toe_macro) * smoothstep(0.004, 0.045, local_depth_m);
        float dist_t = smoothstep(140.0, 520.0, cam_dist);
        float opt_hi = mix(mix(0.045, 0.145, dist_t), mix(0.032, 0.075, dist_t), alpine_w);
        float opt_from_swe = smoothstep(mix(0.008, 0.010, alpine_w), opt_hi, local_depth_m + local_toe_perturb);
        env_snow = max(opt_from_swe * env_gate * slope_snow_ok * creek_snow_keep, optical_snow * near_creek);
        out_combined_snow = clamp(max(max(env_snow, snow_w * creek_snow_keep), mid_far_snow_w), 0.0, 1.0);
        float rim_lo = 0.004 * swe_to_depth;
        float rim_mid = 0.014 * swe_to_depth;
        float rim_hi = 0.036 * swe_to_depth;
        out_bare_melt_rim = smoothstep(rim_lo, rim_mid, local_depth_m) * (1.0 - smoothstep(rim_mid, rim_hi, local_depth_m))
                          * env_gate * slope_snow_ok * creek_snow_keep * mix(0.30, 1.0, u_snow_melt) * (1.0 - out_combined_snow);
    } else {
        float env_gate = smoothstep(0.0, 0.08, u_snow_cover);
        float rock_shed_smooth = smoothstep(0.55, 0.95, rock_w) * 0.28;
        float rock_shed_alpine = clamp(rock_w * 0.16 + rib_cut * 0.95, -0.14, 0.36);
        float rock_shed = mix(rock_shed_smooth, rock_shed_alpine, alpine_w) * (1.0 - u_snow_cover);
        float snow_raw = u_snow_cover
                       + cold_shelter * mix(0.28, 0.14, u_snow_cover)
                       - sun_exposure * mix(0.24, 0.10, u_snow_cover)
                       + smoothstep(2720.0, 3450.0, frag_elev_asl) * 0.16
                       + dyn_snow_mod
                       - dyn_wet_melt
                       - rock_shed
                       + emergent_drift_bias * 0.45
                       + (frag_tree_well - 1.0) * 0.35
                       - trunk_melt_prox * spring_melt_gate * mix(0.10, 0.30, clamp(u_snow_melt, 0.0, 1.0));
        env_snow = max(smoothstep(mix(0.41, 0.45, alpine_w), mix(0.57, 0.51, alpine_w), snow_raw) * env_gate * slope_snow_ok * creek_snow_keep, optical_snow * near_creek);
        out_combined_snow = clamp(max(max(env_snow, snow_w * creek_snow_keep), mid_far_snow_w), 0.0, 1.0);
        out_bare_melt_rim = smoothstep(0.29, 0.41, snow_raw) * (1.0 - smoothstep(0.41, 0.50, snow_raw))
                          * env_gate * slope_snow_ok * creek_snow_keep * mix(0.30, 1.0, u_snow_melt) * (1.0 - out_combined_snow);
    }
}

void apply_far_snow_tracks(
    vec2 scene_xz, float snow_depth_m, float combined_snow,
    mat4 view_mat, mat4 inv_view_mat,
    inout vec3 view_nrm, inout vec3 alb, inout float track_ao, inout float track_nrm_damp) {
    if (u_snow_track_enabled <= 0.5 || snow_depth_m <= 0.015) {
        return;
    }
    float max_indent = max(snow_depth_m, 0.015) * 0.94;
    float far_inv_span = 1.0 / max(u_snow_track_far_span_m, 1.0);
    vec2 far_uv = (scene_xz - u_snow_track_far_origin_xz) * far_inv_span;
    if (far_uv.x <= 0.005 || far_uv.x >= 0.995 || far_uv.y <= 0.005 || far_uv.y >= 0.995) {
        return;
    }
    float far_edge = smoothstep(0.005, 0.08, min(min(far_uv.x, 1.0 - far_uv.x), min(far_uv.y, 1.0 - far_uv.y)));
    float far_w = far_edge * combined_snow;
    vec4 far_tr = textureLod(u_snow_track_far_tex, far_uv, 0.0);
    float far_d = min(far_tr.r, max_indent);
    float far_rim = far_tr.g;
    if (far_w <= 0.002 || (far_d <= 0.002 && far_rim <= 0.002)) {
        return;
    }

    vec2 far_tex_size = max(vec2(textureSize(u_snow_track_far_tex, 0)), vec2(1.0));
    vec2 far_texel = vec2(1.0) / far_tex_size;
    vec2 f_l = textureLod(u_snow_track_far_tex, clamp(far_uv + vec2(-far_texel.x, 0.0), vec2(0.001), vec2(0.999)), 0.0).rg;
    vec2 f_r = textureLod(u_snow_track_far_tex, clamp(far_uv + vec2( far_texel.x, 0.0), vec2(0.001), vec2(0.999)), 0.0).rg;
    vec2 f_u = textureLod(u_snow_track_far_tex, clamp(far_uv + vec2(0.0, -far_texel.y), vec2(0.001), vec2(0.999)), 0.0).rg;
    vec2 f_d = textureLod(u_snow_track_far_tex, clamp(far_uv + vec2(0.0,  far_texel.y), vec2(0.001), vec2(0.999)), 0.0).rg;
    float fh_l = f_l.g - min(f_l.r, max_indent);
    float fh_r = f_r.g - min(f_r.r, max_indent);
    float fh_u = f_u.g - min(f_u.r, max_indent);
    float fh_d = f_d.g - min(f_d.r, max_indent);
    float far_step_x = max(u_snow_track_far_span_m * far_texel.x, 0.05);
    float far_step_z = max(u_snow_track_far_span_m * far_texel.y, 0.05);
    float f_dhdx = clamp((fh_r - fh_l) / (2.0 * far_step_x), -1.8, 1.8);
    float f_dhdz = clamp((fh_d - fh_u) / (2.0 * far_step_z), -1.8, 1.8);

    vec3 f_base_world_nrm = normalize((inv_view_mat * vec4(view_nrm, 0.0)).xyz);
    vec3 f_raw_pert = vec3(-f_dhdx * 1.25, 0.0, -f_dhdz * 1.25);
    vec3 f_tan_pert = f_raw_pert - f_base_world_nrm * dot(f_raw_pert, f_base_world_nrm);
    vec3 f_world_nrm = normalize(f_base_world_nrm + f_tan_pert);
    vec3 f_view_nrm = normalize((view_mat * vec4(f_world_nrm, 0.0)).xyz);

    float far_pit_mask = smoothstep(0.003, 0.038, far_d);
    float far_rim_mask = smoothstep(0.002, 0.020, far_rim) * (1.0 - far_pit_mask);
    float far_nrm_w = clamp(max(far_pit_mask, far_rim_mask * 0.78) * far_w, 0.0, 1.0);
    view_nrm = normalize(mix(view_nrm, f_view_nrm, far_nrm_w));
    track_nrm_damp = min(track_nrm_damp, mix(1.0, 0.32, far_pit_mask * far_w));
    alb *= mix(vec3(1.0), vec3(0.95, 0.97, 0.995), far_pit_mask * far_w * 0.50);
    track_ao = min(track_ao, mix(1.0, 0.91, far_pit_mask * far_w));
}

void fragment() {
    v_pom_shadow = 1.0;
    v_snow_glint = 0.0;
    v_mat_specular = 0.5;
    vec3 base_vert_view_nrm = NORMAL;
    vec3 dwp_dx = dFdx(v_tri_pos);
    vec3 dwp_dy = dFdy(v_tri_pos);
    float pixel_m = max(length(dwp_dx), length(dwp_dy));
    float snow_ripple_px_m = mix(min(length(dwp_dx.xz), length(dwp_dy.xz)), max(length(dwp_dx.xz), length(dwp_dy.xz)), 0.30);
    vec4 w0 = max(v_w0, vec4(0.0));
    vec4 w1 = max(v_w1, vec4(0.0));
    float total = w0.x + w0.y + w0.z + w0.w + w1.x + w1.y + w1.z + w1.w;
    float inv = total > 0.0001 ? 1.0 / total : 1.0;
    w0 *= inv;
    w1 *= inv;

    float cam_dist = length(v_scene_pos_m - CAMERA_POSITION_WORLD);
    warp_splat_weights(v_tri_pos, cam_dist, w0, w1);

    float macro_w = 0.24 * smoothstep(6.0, 22.0, cam_dist);
    float stoch_w = 1.0 - smoothstep(35.0, 50.0, cam_dist);
    float var_fade = 1.0 - smoothstep(18.0, 52.0, cam_dist);
    vec3 safe_sun = length(u_sun_dir) > 0.001 ? normalize(u_sun_dir) : vec3(0.45, 0.72, 0.53);

    vec2 uv_base = UV * 4.2;
    vec2 uv_duff = UV * 4.0;
    vec2 uv_micro = UV * 13.5;
    vec2 uv_macro = ground_macro_rotation() * UV * 0.88;
    vec2 duv_b_dx = dFdx(uv_base);
    vec2 duv_b_dy = dFdy(uv_base);
    vec2 duv_d_dx = dFdx(uv_duff);
    vec2 duv_d_dy = dFdy(uv_duff);
    vec2 duv_mi_dx = dFdx(uv_micro);
    vec2 duv_mi_dy = dFdy(uv_micro);
    vec2 duv_m_dx = dFdx(uv_macro);
    vec2 duv_m_dy = dFdy(uv_macro);
    const mat2 CLOSE_DET_ROT_A = mat2(vec2(0.6224, 0.7827), vec2(-0.7827, 0.6224));
    const mat2 CLOSE_DET_ROT_B = mat2(vec2(0.9135, -0.4067), vec2(0.4067, 0.9135));

    vec2 tri_uv_x = v_tri_pos.zy * 0.525;
    vec2 tri_uv_y = v_tri_pos.xz * 0.525;
    vec2 tri_uv_z = v_tri_pos.xy * 0.525;
    vec2 dtx_dx = dFdx(tri_uv_x);
    vec2 dtx_dy = dFdy(tri_uv_x);
    vec2 dty_dx = dFdx(tri_uv_y);
    vec2 dty_dy = dFdy(tri_uv_y);
    vec2 dtz_dx = dFdx(tri_uv_z);
    vec2 dtz_dy = dFdy(tri_uv_z);
    vec2 lichen_uv_x = v_tri_pos.zy * 1.4;
    vec2 lichen_uv_y = v_tri_pos.xz * 1.4;
    vec2 lichen_uv_z = v_tri_pos.xy * 1.4;
    vec2 dlx_dx = dFdx(lichen_uv_x);
    vec2 dlx_dy = dFdy(lichen_uv_x);
    vec2 dly_dx = dFdx(lichen_uv_y);
    vec2 dly_dy = dFdy(lichen_uv_y);
    vec2 dlz_dx = dFdx(lichen_uv_z);
    vec2 dlz_dy = dFdy(lichen_uv_z);
    vec3 tri_w = pow(abs(v_world_norm), vec3(4.0));
    tri_w /= max(tri_w.x + tri_w.y + tri_w.z, 0.0001);
    float tri_blend = 1.0 - smoothstep(0.76, 0.90, abs(v_world_norm.y));
    vec3 ground_t = normalize((INV_VIEW_MATRIX * vec4(TANGENT, 0.0)).xyz);
    vec3 ground_b = normalize((INV_VIEW_MATRIX * vec4(BINORMAL, 0.0)).xyz);

    // Sample unified 2 m GPU watershed clipmap (clipmap-centered fade matching vertex()).
    float hydro_weight = 0.0;
    vec4 hydro_sample = sample_surf_hydro_clipmap(v_scene_pos_m.xz, hydro_weight);
    float sh_snow_depth_m = hydro_weight > 0.001 ? max(hydro_sample.r, 0.0) : 0.0;
    float sh_soil_sat = hydro_weight > 0.001 ? clamp(hydro_sample.g, 0.0, 1.0) : 0.0;
    float sh_surf_depth_m = hydro_weight > 0.001 ? max(hydro_sample.b, 0.0) : 0.0;
    float sh_flow_speed = hydro_weight > 0.001 ? clamp(hydro_sample.a, 0.0, 1.0) : 0.0;

    vec3 snow_wp = v_tri_pos;
    float northness = clamp(-v_world_norm.z, 0.0, 1.0);
    float southness = clamp(v_world_norm.z, 0.0, 1.0);
    float canopy_shade = clamp(v_site_ecology.y, 0.0, 1.0);
    float hollow_ao = clamp(1.0 - v_site_ecology.x, 0.0, 1.0);
    float cold_shelter = clamp(northness * 0.75 + canopy_shade * 0.42 + hollow_ao * 0.28, 0.0, 1.25);
    float sun_exposure = southness * (1.0 - canopy_shade * 0.75);

    vec3 wn_snow = normalize(v_world_norm);
    float emergent_drift = max(0.15, v_snow_info.w);
    float emergent_drift_bias = clamp(emergent_drift - 1.0, -0.65, 0.85);
    float frag_elev_asl = u_asl_datum_m + v_tri_pos.y;
    float lut_warp_w = (u_surf_hydro_origin_span.w > 0.5)
        ? (1.0 - hydro_weight)
        : smoothstep(2950.0, 3300.0, frag_elev_asl);
    float snow_warp = 0.0;
    float lut_gully_offset = 0.0;
    if (w0.w > 0.001 || (cam_dist > 38.0 && frag_elev_asl > 2500.0) || (u_snow_lut_enabled > 0.5 && lut_warp_w > 0.001)) {
        snow_warp = (fbm4(v_tri_pos * 0.0085) - 0.5) * 95.0 + (fbm4(v_tri_pos * 0.022) - 0.5) * 42.0;
        if (u_snow_lut_enabled > 0.5 && lut_warp_w > 0.001) {
            vec3 gully_p = vec3(v_tri_pos.x * 0.016 + v_tri_pos.z * 0.012, v_tri_pos.y * 0.005, v_tri_pos.z * 0.016 - v_tri_pos.x * 0.012);
            float gully_ch = 1.0 - abs(fbm4(gully_p) * 2.0 - 1.0);
            lut_gully_offset = (gully_ch - 0.45) * 85.0 * (0.55 + 0.45 * northness - 0.25 * sun_exposure);
        }
    }
    float pixel_swe_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float lut_elev_asl = frag_elev_asl + (snow_warp * 0.85 + lut_gully_offset) * lut_warp_w;
        pixel_swe_m = sample_snow_lut_swe(
            u_snow_lut_tex, lut_elev_asl, u_snow_lut_min_elev_m, u_snow_lut_max_elev_m,
            wn_snow, canopy_shade);
    }

    float snow_fine = (w0.w > 0.001 || pixel_swe_m > 0.002 || u_snow_cover > 0.005)
        ? (vnoise3(snow_wp * 0.92 + vec3(3.1, 0.7, 5.4)) * 0.60
           + vnoise3(snow_wp * 2.10 + vec3(8.4, 2.1, 1.9)) * 0.40)
        : 0.5;

    float steep_bare_slope = 1.0 - smoothstep(0.643, 0.766, v_world_norm.y);
    float steep_open_ground = 1.0 - smoothstep(0.25, 0.65, canopy_shade);
    float steep_hill_w = (w0.y + w0.x) * steep_bare_slope * steep_open_ground;
    float alpine_w = clamp(w0.z + w0.w + w1.x + steep_hill_w, 0.0, 1.0);
    float alpine_gravel = smoothstep(3150.0, 3380.0, frag_elev_asl);
    float rock_relief_w = clamp(w0.z + w0.w + w1.x * (0.45 + 0.55 * alpine_gravel) + steep_hill_w, 0.0, 1.0);

    vec3 base_wn = normalize(v_world_norm);
    vec3 rock_wn = base_wn;
    float rock_ledge = 0.45;
    float rock_crack = 0.0;
    float rock_ridge_rib = 0.5;
    if (rock_relief_w > 0.002 || v_world_norm.y < 0.85) {
        eval_alpine_granite_relief(v_tri_pos, base_wn, cam_dist, pixel_m, rock_wn, rock_ledge, rock_crack, rock_ridge_rib);
    }

    float snow_rock_mask = clamp(rock_relief_w * max(w0.z + w1.x * 0.65, 1.0 - smoothstep(0.64, 0.78, v_world_norm.y)), 0.0, 1.0);
    float rock_snow_break = snow_rock_mask > 0.002
        ? (fbm4(v_tri_pos * 0.08 + vec3(3.1, 1.7, 5.9)) - 0.5) * 0.22 * snow_rock_mask
        : 0.0; // [D]
    float eff_ny = mix(v_world_norm.y, rock_wn.y, snow_rock_mask * 0.62)
                 + (rock_ledge - 0.45) * 0.09 * snow_rock_mask
                 - rock_crack * 0.04 * snow_rock_mask
                 + rock_snow_break;
    float cliff_shed = mix(smoothstep(0.56, 0.74, v_world_norm.y), smoothstep(0.58, 0.71, eff_ny), snow_rock_mask);
    float north_crevice_hold = northness * smoothstep(0.42, 0.62, eff_ny) * 0.42;
    float slope_snow_ok = clamp(max(cliff_shed, north_crevice_hold), 0.0, 1.0);

    float snow_w = 0.0;
    if (w0.w > 0.001) {
        float steep_snow_ok = mix(smoothstep(0.70, 0.84, v_world_norm.y), smoothstep(0.60, 0.72, eff_ny), snow_rock_mask);
        float high_elev_snow = smoothstep(3750.0, 4050.0, frag_elev_asl + snow_warp * 1.4 + northness * 90.0 - sun_exposure * 85.0 + emergent_drift_bias * 95.0);
        float bowl_snow = mix(smoothstep(0.76, 0.88, v_world_norm.y), smoothstep(0.66, 0.78, eff_ny), snow_rock_mask)
                        * smoothstep(3650.0, 3950.0, frag_elev_asl + snow_warp * 1.05 + northness * 75.0 + emergent_drift_bias * 80.0);
        snow_w = w0.w * max(high_elev_snow * max(steep_snow_ok, north_crevice_hold * 0.65), bowl_snow);
        if (u_snow_lut_enabled > 0.5) {
            snow_w *= smoothstep(0.004, 0.075, pixel_swe_m);
        }
    }
    float exposed_rock_from_snow = max(w0.w - snow_w, 0.0);
    float bare_w_sum = max(1.0 - snow_w, 0.0);

    // Precompute forest-floor duff and moss masks (gated strictly by crown > 0.08 so open alpine slopes stay clean).
    float wood_w = w0.x + w0.y;
    float duff_mask = 0.0;
    float moss_mask = 0.0;
    float trunk_prox = clamp(v_tree_well.z, 0.0, 1.0);
    float crown = max(canopy_shade, trunk_prox);
    if (wood_w > 0.002 && crown > 0.08) {
        vec2 w_dir = length(u_wind_dir_xz) > 0.001 ? normalize(u_wind_dir_xz) : vec2(0.832, 0.555);
        vec2 w_perp = vec2(-w_dir.y, w_dir.x);
        float wind_warp = (fbm4(v_tri_pos * 0.31 + vec3(1.7, 3.4, 6.2)) - 0.5) * 1.6;
        vec3 wind_p = vec3(dot(v_tri_pos.xz, w_dir) * 0.42 + wind_warp, v_tri_pos.y * 0.5, dot(v_tri_pos.xz, w_perp) * 1.15 - wind_warp * 0.55);
        float patch_scale = fbm4(v_tri_pos * 0.61 + vec3(4.7, 1.2, 8.3));
        float wind_streak = fbm4(wind_p + vec3(9.1, 0.4, 3.7));
        float small_patch = vnoise3(v_tri_pos * 6.4) * 0.62 + vnoise3(v_tri_pos * 17.5 + vec3(2.1, 0.5, 5.3)) * 0.38;
        float duff_patch = patch_scale * 0.42 + wind_streak * 0.30 + small_patch * 0.28;
        float inner_crown = max(trunk_prox, v_tree_well.x);
        float litter_cover = w0.y + w0.x * mix(0.46, 0.88, inner_crown);
        float crown_weight = smoothstep(0.08, 0.58, crown + (wind_streak - 0.5) * 0.28);
        duff_mask = crown_weight * litter_cover * smoothstep(0.26, 0.60, duff_patch);
        float subalpine_band = 1.0 - smoothstep(3360.0, 3450.0, frag_elev_asl);
        float flat_soil_w = smoothstep(0.84, 0.92, v_world_norm.y);
        float forest_dirt_duff = w0.y * subalpine_band * flat_soil_w * smoothstep(0.08, 0.32, crown) * smoothstep(0.22, 0.54, duff_patch);
        duff_mask = min(max(duff_mask, forest_dirt_duff * 0.78), 0.78); // [D]

        float moss_patch = mix(1.0 - patch_scale, small_patch, 0.40);
        float needle_suppress = 1.0 - smoothstep(0.32, 0.74, duff_mask);
        float damp_zone = smoothstep(0.12, 0.55, canopy_shade) * (1.0 - smoothstep(0.35, 0.78, trunk_prox));
        const float moss_cover_max = 0.35;
        moss_mask = clamp(wood_w * smoothstep(0.52, 0.80, moss_patch) * damp_zone * needle_suppress, 0.0, moss_cover_max);
    }

    // Close-range Steep POM + 5-step Tatarchuk horizon self-shadowing (0..14 m, fading 8..14 m, hex-frame aligned).
    float pom_shadow = 1.0;
    if (cam_dist < 14.0 && tri_blend < 0.85) {
        vec3 v_ts = vec3(dot(VIEW, TANGENT), dot(VIEW, BINORMAL), dot(VIEW, base_vert_view_nrm));
        float rock_dom = w0.z + exposed_rock_from_snow;
        float pom_w = (1.0 - smoothstep(8.0, 14.0, cam_dist))
                    * smoothstep(0.24, 0.58, v_ts.z)
                    * (1.0 - tri_blend)
                    * (1.0 - smoothstep(0.60, 0.95, rock_dom));
        if (pom_w > 0.002) {
            float dom_w = w0.x * (1.0 - duff_mask);
            float second_w = 0.0;
            float dom_layer = LAYER_GRASS;
            float dom_depth = 0.018;
            bool dom_uses_duff_uv = true;

            float cand_dirt = w0.y * (1.0 - duff_mask);
            if (cand_dirt > dom_w) { second_w = dom_w; dom_w = cand_dirt; dom_layer = LAYER_DIRT; dom_depth = 0.028; dom_uses_duff_uv = false; } else { second_w = max(second_w, cand_dirt); }
            if (duff_mask > dom_w) { second_w = dom_w; dom_w = duff_mask; dom_layer = LAYER_DUFF; dom_depth = 0.030; dom_uses_duff_uv = true; } else { second_w = max(second_w, duff_mask); }
            if (moss_mask > dom_w) { second_w = dom_w; dom_w = moss_mask; dom_layer = LAYER_MOSS; dom_depth = 0.022; dom_uses_duff_uv = false; } else { second_w = max(second_w, moss_mask); }
            if (w1.x > dom_w) { second_w = dom_w; dom_w = w1.x; dom_layer = LAYER_GRAVEL; dom_depth = 0.020; dom_uses_duff_uv = false; } else { second_w = max(second_w, w1.x); }
            if (w1.y > dom_w) { second_w = dom_w; dom_w = w1.y; dom_layer = LAYER_TRAIL; dom_depth = 0.034; dom_uses_duff_uv = false; } else { second_w = max(second_w, w1.y); }
            if (w1.z > dom_w) { second_w = dom_w; dom_w = w1.z; dom_layer = LAYER_SILT; dom_depth = 0.020; dom_uses_duff_uv = false; } else { second_w = max(second_w, w1.z); }
            if (w1.w > dom_w) { second_w = dom_w; dom_w = w1.w; dom_layer = LAYER_MUD; dom_depth = 0.024; dom_uses_duff_uv = false; } else { second_w = max(second_w, w1.w); }

            float pom_dominance = smoothstep(0.02, 0.28, dom_w - second_w);
            float eff_pom_w = pom_w * pom_dominance;
            if (dom_w > 0.05 && eff_pom_w > 0.002) {
                vec3 sun_view = normalize((VIEW_MATRIX * vec4(safe_sun, 0.0)).xyz);
                vec3 l_ts = vec3(dot(sun_view, TANGENT), dot(sun_view, BINORMAL), dot(sun_view, base_vert_view_nrm));
                vec2 dom_uv = dom_uses_duff_uv ? uv_duff : uv_base;
                vec2 dom_dx = dom_uses_duff_uv ? duv_d_dx : duv_b_dx;
                vec2 dom_dy = dom_uses_duff_uv ? duv_d_dy : duv_b_dy;
                vec2 duv_pom;
                eval_terrain_hex_pom(dom_uv, dom_dx, dom_dy, dom_layer, v_ts, l_ts, eff_pom_w, dom_depth, u_sun_direct_frac, duv_pom, pom_shadow);
                vec2 duv_base_shift = dom_uses_duff_uv ? (duv_pom * (4.2 / 4.0)) : duv_pom;
                vec2 duv_duff_shift = dom_uses_duff_uv ? duv_pom : (duv_pom * (4.0 / 4.2));
                vec2 duv_micro_shift = duv_base_shift * (13.5 / 4.2);
                uv_base += duv_base_shift;
                uv_duff += duv_duff_shift;
                uv_micro += duv_micro_shift;
            }
        }
    }

    bool need_rock = (w0.z > 0.001) || (exposed_rock_from_snow > 0.001) || (bare_w_sum <= 0.001)
                  || (w1.x > 0.001 && (alpine_gravel > 0.002 || v_world_norm.y < 0.85));
    vec3 rock_alb_base = vec3(0.0);
    vec3 rock_world_nrm_base = rock_wn;
    float rock_h_base = 0.5;
    if (need_rock) {
        sample_rock_triplanar(
            tri_w,
            normalize(mix(base_wn, rock_wn, smoothstep(9.0, 65.0, cam_dist))),
            tri_uv_x, tri_uv_y, tri_uv_z,
            dtx_dx, dtx_dy, dty_dx, dty_dy, dtz_dx, dtz_dy,
            var_fade,
            cam_dist,
            rock_alb_base, rock_world_nrm_base, rock_h_base);
    }

    vec3 rock_world_nrm = rock_world_nrm_base;
    float steep_cliff_amt = 1.0 - smoothstep(0.54, 0.84, v_world_norm.y);

    // Sample active bare-ground layers with real scanned heights for Frostbite heightlerp splatting.
    vec3 alb_grass = vec3(0.0); vec3 nrm_grass = vec3(0.5, 0.5, 1.0); float h_grass = 0.5;
    vec3 alb_dirt = vec3(0.0);  vec3 nrm_dirt = vec3(0.5, 0.5, 1.0);  float h_dirt = 0.5;
    vec3 alb_rock = vec3(0.0);  float rgh_rock = 0.89;
    vec3 alb_exrock = vec3(0.0);
    vec3 alb_gravel = vec3(0.0); vec3 nrm_gravel = vec3(0.5, 0.5, 1.0); float h_gravel = 0.5; float gravel_rock_mix = 0.0;
    vec3 alb_trail = vec3(0.0);  vec3 nrm_trail = vec3(0.5, 0.5, 1.0);  float h_trail = 0.5;
    vec3 alb_silt = vec3(0.0);   vec3 nrm_silt = vec3(0.5, 0.5, 1.0);   float h_silt = 0.5; float rgh_silt = 0.88;
    vec3 alb_mud = vec3(0.0);    vec3 nrm_mud = vec3(0.5, 0.5, 1.0);    float h_mud = 0.5;  float rgh_mud = 0.65;

    if (w0.x > 0.001) {
        vec3 a, n; float hg;
        sample_ground_layer(uv_duff, duv_d_dx, duv_d_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_GRASS, a, n, hg);
        vec3 ma, mn; float hm;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_MOSS, ma, mn, hm);
        float meadow_var = fbm4(v_tri_pos * 0.085 + vec3(3.7, 1.1, 6.2));
        vec3 lush_meadow = mix(vec3(0.30, 0.44, 0.21), vec3(0.40, 0.50, 0.24), smoothstep(0.28, 0.72, meadow_var));
        vec3 cured_meadow = mix(vec3(0.34, 0.34, 0.24), vec3(0.54, 0.49, 0.36), smoothstep(0.28, 0.72, meadow_var));
        float site_south = clamp(v_world_norm.z, -1.0, 1.0);
        float creek_damp = v_snow_info.z < 5.5 ? (1.0 - smoothstep(1.5, 5.5, v_snow_info.z)) : 0.0;
        float terrain_cure = clamp(u_grass_curing_frac + site_south * 0.18 - creek_damp * 0.32, 0.0, 1.0);
        vec3 meadow_tint = mix(lush_meadow, cured_meadow, smoothstep(0.06, 0.92, terrain_cure));
        float turf = smoothstep(0.698, 1.065, a.g / max(a.r, 0.001));
        float moss_weight = 0.18 * turf;
        float dry_gain = terrain_luma(meadow_tint);
        a = mix(a, ma, moss_weight) * mix(vec3(dry_gain), meadow_tint, turf);
        float far_meadow_t = smoothstep(45.0, 220.0, cam_dist) * (1.0 - smoothstep(40.0, 180.0, pixel_m)); // [D]
        if (far_meadow_t > 0.002) {
            float m_macro = fbm4(v_tri_pos * 0.015 + vec3(4.1, 0.8, 9.3));
            float m_mid = fbm4(v_tri_pos * 0.052 + vec3(9.4, 1.3, 3.1));
            float m_krum = fbm4(v_tri_pos * 0.068 + vec3(1.7, 2.3, 5.9));
            float alpine_tundra_t = smoothstep(3050.0, 3450.0, frag_elev_asl);
            vec3 valley_sage = mix(vec3(0.056, 0.074, 0.036), vec3(0.092, 0.082, 0.052), smoothstep(0.25, 0.75, m_mid));
            vec3 alpine_olive = mix(vec3(0.042, 0.066, 0.028), vec3(0.076, 0.086, 0.042), smoothstep(0.25, 0.75, m_mid));
            valley_sage = mix(valley_sage, alpine_olive, alpine_tundra_t * 0.75);
            float sage_patch = smoothstep(0.44, 0.80, m_macro * 0.58 + m_mid * 0.42) * 0.45;
            vec3 krum_col = mix(vec3(0.025, 0.042, 0.020), vec3(0.088, 0.104, 0.046), smoothstep(0.28, 0.72, m_krum));
            float krum_mask = smoothstep(0.56, 0.82, m_macro * 0.65 + m_krum * 0.35) * smoothstep(2900.0, 3450.0, frag_elev_asl) * 0.55;
            a = mix(a, valley_sage, sage_patch * far_meadow_t);
            a = mix(a, a * vec3(0.84, 0.96, 0.74) + vec3(0.004, 0.008, 0.002), alpine_tundra_t * 0.48 * far_meadow_t);
            a *= mix(0.78, 1.20, smoothstep(0.22, 0.80, m_macro * 0.62 + m_mid * 0.38));
            a = mix(a, krum_col, krum_mask * far_meadow_t);
        }
        // Observer-independent mossy duff floor under canopy shade (shared seamlessly across near cells and far rings).
        if (canopy_shade > 0.04) {
            float understory_n = fbm4(v_tri_pos * 0.11 + vec3(5.3, 0.7, 2.9));
            vec3 shaded_duff_moss = mix(vec3(0.048, 0.056, 0.032), vec3(0.072, 0.058, 0.040), smoothstep(0.28, 0.72, understory_n));
            a = mix(a, shaded_duff_moss, smoothstep(0.04, 0.62, canopy_shade) * 0.48); // [D]
        }
        alb_grass = a;
        nrm_grass = normalize(mix(n, mn, moss_weight) * 2.0 - 1.0) * 0.5 + 0.5;
        h_grass = mix(hg, hm, moss_weight);
    }
    if (w0.y > 0.001) {
        vec3 a = vec3(0.0);
        vec3 n = vec3(0.5, 0.5, 1.0);
        float hd = 0.5;
        if (tri_blend < 0.999) {
            sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_DIRT, a, n, hd);
        }
        if (tri_blend > 0.001) {
            vec3 at, nt; float ht;
            sample_ground_layer_triplanar(
                tri_w, ground_t, ground_b,
                tri_uv_x, dtx_dx, dtx_dy, tri_uv_y, dty_dx, dty_dy, tri_uv_z, dtz_dx, dtz_dy,
                macro_w, stoch_w, var_fade, LAYER_DIRT, at, nt, ht);
            a = tri_blend >= 0.999 ? at : mix(a, at, tri_blend);
            n = tri_blend >= 0.999 ? nt : normalize(mix(n, nt, tri_blend) * 2.0 - 1.0) * 0.5 + 0.5;
            hd = tri_blend >= 0.999 ? ht : mix(hd, ht, tri_blend);
        }
        float dirt_luma = terrain_luma(a);
        alb_dirt = mix(vec3(dirt_luma), a, 0.67);
        float alpine_tundra_t = smoothstep(3050.0, 3450.0, frag_elev_asl);
        if (alpine_tundra_t > 0.002) {
            float fell_n = fbm4(v_tri_pos * 0.042 + vec3(3.3, 1.1, 7.8));
            vec3 fellfield_col = alb_dirt * vec3(0.74, 0.88, 0.66) + vec3(0.008, 0.014, 0.004);
            alb_dirt = mix(alb_dirt, fellfield_col, alpine_tundra_t * mix(0.50, 0.72, fell_n));
        }
        nrm_dirt = n;
        h_dirt = hd;
    }
    if (w0.z > 0.001) {
        vec3 a = eval_colorado_granite_albedo(
            v_tri_pos, rock_alb_base, rock_ledge, rock_crack, rock_ridge_rib, cam_dist, steep_cliff_amt);
        rgh_rock = 0.89;
        float lichen_elev_keep = 1.0 - smoothstep(3300.0, 3550.0, frag_elev_asl);
        float lichen_keep = (1.0 - smoothstep(0.016, 0.040, pixel_m)) * (1.0 - smoothstep(45.0, 95.0, cam_dist)) * smoothstep(0.25, 0.65, w0.z) * lichen_elev_keep;
        if (lichen_keep > 0.002 && v_world_norm.y > 0.12) {
            vec3 la_x, la_y, la_z, ln_x, ln_y, ln_z;
            float lh_tmp;
            sample_stochastic_layer(lichen_uv_x, dlx_dx, dlx_dy, LAYER_LICHEN, var_fade, la_x, ln_x, lh_tmp);
            sample_stochastic_layer(lichen_uv_y, dly_dx, dly_dy, LAYER_LICHEN, var_fade, la_y, ln_y, lh_tmp);
            sample_stochastic_layer(lichen_uv_z, dlz_dx, dlz_dy, LAYER_LICHEN, var_fade, la_z, ln_z, lh_tmp);
            vec3 lichen_alb = la_x * tri_w.x + la_y * tri_w.y + la_z * tri_w.z;
            vec3 lichen_world = reorient_triplanar_world_nrm(rock_world_nrm, tri_w,
                ln_x * 2.0 - 1.0, ln_y * 2.0 - 1.0, ln_z * 2.0 - 1.0);
            vec3 lichen_col;
            float lichen_any;
            float rock_crevice_ok = smoothstep(0.045, 0.115, terrain_luma(a));
            eval_lichen_scan(v_tri_pos, v_world_norm.y, lichen_keep * rock_crevice_ok, lichen_alb, lichen_col, lichen_any);
            a = mix(a, lichen_col, lichen_any);
            rock_world_nrm = normalize(mix(rock_world_nrm, lichen_world, lichen_any));
            rgh_rock = mix(rgh_rock, 0.94, lichen_any);
        }
        alb_rock = a;
    }
    if (exposed_rock_from_snow > 0.001) {
        alb_exrock = eval_colorado_granite_albedo(
            v_tri_pos, rock_alb_base, rock_ledge, rock_crack, rock_ridge_rib, cam_dist, steep_cliff_amt);
    }
    if (w1.x > 0.001) {
        vec3 a = vec3(0.0);
        vec3 n = vec3(0.5, 0.5, 1.0);
        float hv = 0.5;
        float gravel_tri_blend = 1.0 - smoothstep(0.72, 0.92, abs(v_world_norm.y)); // [D]
        if (gravel_tri_blend < 0.999) {
            sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_GRAVEL, a, n, hv);
        }
        if (gravel_tri_blend > 0.001) {
            vec3 at, nt; float ht;
            sample_ground_layer_triplanar(
                tri_w, ground_t, ground_b,
                tri_uv_x, dtx_dx, dtx_dy, tri_uv_y, dty_dx, dty_dy, tri_uv_z, dtz_dx, dtz_dy,
                macro_w, stoch_w, var_fade, LAYER_GRAVEL, at, nt, ht);
            a = gravel_tri_blend >= 0.999 ? at : mix(a, at, gravel_tri_blend);
            n = gravel_tri_blend >= 0.999 ? nt : normalize(mix(n, nt, gravel_tri_blend) * 2.0 - 1.0) * 0.5 + 0.5;
            hv = gravel_tri_blend >= 0.999 ? ht : mix(hv, ht, gravel_tri_blend);
        }
        float close_scree = 1.0 - smoothstep(6.0, 26.0, cam_dist);
        if (close_scree > 0.002) {
            vec3 micro_a = vec3(0.0);
            vec3 micro_n = vec3(0.0, 0.0, 1.0);
            float micro_h = 0.5;
            vec2 g_nbias = (textureLod(normal_arr, vec3(0.5, 0.5, LAYER_GRAVEL), 99.0).rg - vec2(0.5)) * 2.0;
            if (gravel_tri_blend < 0.999) {
                micro_a = textureGrad(albedo_arr, vec3(uv_micro, LAYER_GRAVEL), duv_mi_dx, duv_mi_dy).rgb;
                vec4 micro_nh = textureGrad(normal_arr, vec3(uv_micro, LAYER_GRAVEL), duv_mi_dx, duv_mi_dy);
                micro_n = micro_nh.rgb * 2.0 - 1.0;
                micro_n.xy = vec2(micro_n.x - g_nbias.x, -(micro_n.y - g_nbias.y));
                micro_h = micro_nh.a;
            }
            if (gravel_tri_blend > 0.001) {
                const float micro_tri_s = 13.5 / 4.2;
                vec3 tw_m = max(tri_w - vec3(0.04), vec3(0.0));
                tw_m /= max(tw_m.x + tw_m.y + tw_m.z, 0.0001);
                vec3 ma_t = vec3(0.0);
                vec3 mn_t = vec3(0.0);
                float mh_t = 0.0;
                if (tw_m.x > 0.0001) {
                    ma_t += textureGrad(albedo_arr, vec3(tri_uv_x * micro_tri_s, LAYER_GRAVEL), dtx_dx * micro_tri_s, dtx_dy * micro_tri_s).rgb * tw_m.x;
                    vec4 mnh = textureGrad(normal_arr, vec3(tri_uv_x * micro_tri_s, LAYER_GRAVEL), dtx_dx * micro_tri_s, dtx_dy * micro_tri_s);
                    vec3 mn = mnh.rgb * 2.0 - 1.0;
                    mn.xy = vec2(mn.x - g_nbias.x, -(mn.y - g_nbias.y));
                    mn_t += vec3(dot(mn.xy, ground_t.zy), dot(mn.xy, ground_b.zy), mn.z) * tw_m.x;
                    mh_t += mnh.a * tw_m.x;
                }
                if (tw_m.y > 0.0001) {
                    ma_t += textureGrad(albedo_arr, vec3(tri_uv_y * micro_tri_s, LAYER_GRAVEL), dty_dx * micro_tri_s, dty_dy * micro_tri_s).rgb * tw_m.y;
                    vec4 mnh = textureGrad(normal_arr, vec3(tri_uv_y * micro_tri_s, LAYER_GRAVEL), dty_dx * micro_tri_s, dty_dy * micro_tri_s);
                    vec3 mn = mnh.rgb * 2.0 - 1.0;
                    mn.xy = vec2(mn.x - g_nbias.x, -(mn.y - g_nbias.y));
                    mn_t += vec3(dot(mn.xy, ground_t.xz), dot(mn.xy, ground_b.xz), mn.z) * tw_m.y;
                    mh_t += mnh.a * tw_m.y;
                }
                if (tw_m.z > 0.0001) {
                    ma_t += textureGrad(albedo_arr, vec3(tri_uv_z * micro_tri_s, LAYER_GRAVEL), dtz_dx * micro_tri_s, dtz_dy * micro_tri_s).rgb * tw_m.z;
                    vec4 mnh = textureGrad(normal_arr, vec3(tri_uv_z * micro_tri_s, LAYER_GRAVEL), dtz_dx * micro_tri_s, dtz_dy * micro_tri_s);
                    vec3 mn = mnh.rgb * 2.0 - 1.0;
                    mn.xy = vec2(mn.x - g_nbias.x, -(mn.y - g_nbias.y));
                    mn_t += vec3(dot(mn.xy, ground_t.xy), dot(mn.xy, ground_b.xy), mn.z) * tw_m.z;
                    mh_t += mnh.a * tw_m.z;
                }
                micro_a = gravel_tri_blend >= 0.999 ? ma_t : mix(micro_a, ma_t, gravel_tri_blend);
                micro_n = gravel_tri_blend >= 0.999 ? normalize(mn_t) : normalize(mix(micro_n, normalize(mn_t), gravel_tri_blend));
                micro_h = gravel_tri_blend >= 0.999 ? mh_t : mix(micro_h, mh_t, gravel_tri_blend);
            }
            float micro_l = terrain_luma(micro_a);
            float pebble_crevice = smoothstep(0.025, 0.14, micro_l) * 0.55 + micro_h * 0.45;
            a *= mix(1.0, 0.68 + 0.64 * pebble_crevice, close_scree * 0.68);
            vec3 n_cur = n * 2.0 - 1.0;
            n = normalize(vec3(n_cur.xy + micro_n.xy * (close_scree * 0.72), max(n_cur.z, 0.12))) * 0.5 + 0.5;
            hv = mix(hv, clamp(hv * 0.70 + micro_h * 0.30, 0.0, 1.0), close_scree * 0.55);
        }
        float gravel_luma = terrain_luma(a);
        float gravel_macro = fbm4(v_tri_pos * 0.14 + vec3(2.3, 0.7, 5.1));
        float gravel_small = fbm4(v_tri_pos * 0.58 + vec3(7.1, 1.9, 3.4));
        float gravel_feldspar = smoothstep(0.26, 0.74, fbm4(v_tri_pos * 0.24 + vec3(4.1, 1.3, 7.9)));
        vec3 gravel_tint = mix(vec3(0.64, 0.62, 0.58), vec3(0.78, 0.69, 0.58), gravel_feldspar);
        a = mix(vec3(gravel_luma), a, 0.42) * gravel_tint * mix(0.78, 1.16, gravel_macro * 0.60 + gravel_small * 0.40);
        float cliff_steep = 1.0 - smoothstep(0.46, 0.72, v_world_norm.y);
        gravel_rock_mix = clamp(mix(alpine_gravel * 0.24, 0.78, cliff_steep), 0.0, 0.78);
        if (gravel_rock_mix > 0.002) {
            vec3 unified_rock = eval_colorado_granite_albedo(
                v_tri_pos, rock_alb_base, rock_ledge, rock_crack, rock_ridge_rib, cam_dist, steep_cliff_amt);
            a = mix(a, unified_rock, gravel_rock_mix);
        }
        alb_gravel = a;
        nrm_gravel = n;
        h_gravel = mix(hv, rock_h_base, gravel_rock_mix);
    }
    if (w1.y > 0.001) {
        vec3 a, n; float ht;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_TRAIL, a, n, ht);
        float road_l = terrain_luma(a);
        a = mix(vec3(road_l) * vec3(0.46, 0.39, 0.31), a * vec3(0.38, 0.32, 0.25), 0.38);
        vec3 g_a, g_n; float g_h;
        sample_ground_layer(uv_micro * 0.55, duv_mi_dx * 0.55, duv_mi_dy * 0.55, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_GRAVEL, g_a, g_n, g_h);
        float g_gl = terrain_luma(g_a);
        g_a = mix(vec3(0.25, 0.21, 0.175), vec3(g_gl) * vec3(0.54, 0.46, 0.38), 0.46);
        float grit_n = fbm4(v_tri_pos * 2.6 + vec3(9.1, 2.4, 5.7));
        float pebble_mask = smoothstep(0.36, 0.58, grit_n) * 0.56;
        float edge_duff = (1.0 - smoothstep(0.45, 0.92, w1.y)) * smoothstep(0.38, 0.60, fbm4(v_tri_pos * 1.4)) * smoothstep(0.08, 0.35, crown);
        if (edge_duff > 0.002) {
            vec3 d_a, d_n; float d_h;
            sample_ground_layer(uv_duff, duv_d_dx, duv_d_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_DUFF, d_a, d_n, d_h);
            float edl = terrain_luma(d_a);
            d_a = mix(vec3(edl), d_a, 0.40) * vec3(0.44, 0.39, 0.33);
            a = mix(a, d_a, edge_duff * 0.68);
            n = mix(n, d_n, edge_duff * 0.62);
            ht = mix(ht, d_h, edge_duff * 0.62);
        }
        a = mix(a, g_a, pebble_mask);
        vec3 n_road = n * 2.0 - 1.0;
        vec3 n_grit = g_n * 2.0 - 1.0;
        n = normalize(vec3(n_road.xy + n_grit.xy * (0.48 + pebble_mask * 0.42), max(n_road.z, 0.15))) * 0.5 + 0.5;
        float rut_grain = vnoise3(v_tri_pos * 12.0) * 0.5 + vnoise3(v_tri_pos * 32.0) * 0.5;
        alb_trail = a * (0.82 + 0.34 * rut_grain);
        nrm_trail = n;
        h_trail = mix(ht, g_h, pebble_mask);
    }
    if (w1.z > 0.001) {
        vec3 a, n; float hs;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_SILT, a, n, hs);
        float sl = terrain_luma(a);
        float bank_damp = smoothstep(0.05, 0.55, w1.w + 0.35 * fbm4(v_tri_pos * 0.45));
        vec3 dry_silt = mix(vec3(sl), a, 0.34) * vec3(0.32, 0.295, 0.255);
        vec3 damp_silt = dry_silt * vec3(0.52, 0.50, 0.46);
        alb_silt = mix(dry_silt, damp_silt, bank_damp * 0.72);
        nrm_silt = n;
        h_silt = hs;
        rgh_silt = mix(0.88, 0.62, bank_damp * 0.65);
        if (v_snow_info.z < 3.5) {
            // Hjulstrom/Shields active-bank armoring: winnowed fine silt retains granite-grus and pebble lag near channels.
            float rip_s = 1.0 - smoothstep(1.8, 3.5, v_snow_info.z);
            vec3 g_a, g_n; float g_h;
            sample_ground_layer(uv_base * 1.35, duv_b_dx * 1.35, duv_b_dy * 1.35, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_GRAVEL, g_a, g_n, g_h);
            float grus_var = fbm4(v_tri_pos * 0.72 + vec3(4.3, 0.8, 2.1));
            float fine_grit = vnoise3(v_tri_pos * 14.0) * 0.55 + vnoise3(v_tri_pos * 38.0) * 0.45;
            vec3 grus_tint = mix(vec3(1.0), mix(vec3(0.82, 0.80, 0.78), vec3(1.18, 1.06, 0.92), grus_var), rip_s);
            float grit_mod = mix(1.0, mix(0.88, 1.12, fine_grit), rip_s);
            float peb_patch = smoothstep(0.24, 0.72, fbm4(v_tri_pos * 0.95 + vec3(2.7, 0.5, 8.1)));
            float peb_h = smoothstep(-0.14, 0.16, (g_h + peb_patch * 0.46) - (hs + 0.34)) * rip_s; // [D]
            vec3 g_bank = g_a * mix(vec3(0.86, 0.82, 0.76), vec3(0.62, 0.58, 0.54), bank_damp * 0.65) * grus_tint;
            alb_silt = mix(alb_silt * grus_tint, g_bank, peb_h * 0.78) * grit_mod;
            vec3 ns = n * 2.0 - 1.0;
            vec3 ng = g_n * 2.0 - 1.0;
            nrm_silt = normalize(mix(ns, vec3(ng.xy * 1.20, max(ng.z, 0.15)), peb_h * 0.82)) * 0.5 + 0.5;
            h_silt = mix(hs, max(hs, g_h), peb_h * 0.82);
            rgh_silt = mix(rgh_silt, mix(0.84, 0.68, bank_damp * 0.55), peb_h * 0.72);
        }
    }
    if (w1.w > 0.001) {
        vec3 a, n; float hm;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_MUD, a, n, hm);
        vec3 c_a, c_n; float c_h;
        sample_ground_layer(uv_base * 1.15, duv_b_dx * 1.15, duv_b_dy * 1.15, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_GRAVEL, c_a, c_n, c_h);
        float cobble_m = smoothstep(0.28, 0.72, fbm4(v_tri_pos * 0.85 + vec3(3.1, 0.4, 7.7)));
        float damp_var = fbm4(v_tri_pos * 0.36 + vec3(1.9, 0.2, 5.4));
        float silt_grain = vnoise3(v_tri_pos * 18.0) * 0.55 + vnoise3(v_tri_pos * 48.0) * 0.45;
        vec3 wet_mud = a * vec3(0.56, 0.51, 0.44);
        vec3 wet_cob = c_a * vec3(0.58, 0.55, 0.50);
        float cob_w = cobble_m * 0.62;
        vec3 mud_tint = vec3(1.0);
        vec3 mud_n_cob = c_n;
        float h_target = c_h;
        rgh_mud = mix(0.56, 0.78, damp_var * 0.65 + cobble_m * 0.35);
        if (v_snow_info.z < 3.5) {
            // Hjulstrom/Shields armored cobble bank: height-weighted proud gravel clasts over humic/granite-grus pockets.
            float rip_m = 1.0 - smoothstep(1.8, 3.5, v_snow_info.z);
            float cobble_h = smoothstep(-0.14, 0.16, (c_h + cobble_m * 0.48 + 0.26) - (hm + 0.38)); // [D]
            cob_w = mix(cob_w, max(cob_w, cobble_h * 0.88), rip_m);
            float grus_var = fbm4(v_tri_pos * 1.65 + vec3(6.2, 1.3, 2.9));
            mud_tint = mix(vec3(1.0), mix(vec3(0.84, 0.82, 0.80), vec3(1.16, 1.05, 0.92), grus_var), rip_m);
            vec3 ng = c_n * 2.0 - 1.0;
            mud_n_cob = normalize(mix(ng, vec3(ng.xy * 1.25, max(ng.z, 0.15)), rip_m)) * 0.5 + 0.5;
            h_target = mix(c_h, max(hm, c_h), rip_m);
            rgh_mud = mix(rgh_mud, mix(0.60, 0.84, cobble_h), rip_m * 0.55);
        }
        alb_mud = mix(wet_mud, wet_cob, cob_w) * mud_tint * mix(0.80, 1.14, damp_var) * mix(0.84, 1.14, silt_grain);
        nrm_mud = normalize(mix(n, mud_n_cob, cob_w) * 2.0 - 1.0) * 0.5 + 0.5;
        h_mud = mix(hm, h_target, cob_w);
    }

    // Frostbite heightlerp across active bare-ground layers using real scanned heights.
    float hl_fade = 1.0 - smoothstep(120.0, 240.0, cam_dist);
    float hl_depth = mix(0.14, 0.34, smoothstep(12.0, 85.0, cam_dist));
    float bw_grass = w0.x;
    float bw_dirt = w0.y;
    float bw_rock = w0.z;
    float bw_exrock = exposed_rock_from_snow;
    float bw_gravel = w1.x;
    float bw_trail = w1.y;
    float bw_silt = w1.z;
    float bw_mud = w1.w;
    if (hl_fade > 0.002 && bare_w_sum > 0.001) {
        float inv_b = 1.0 / bare_w_sum;
        float nw_g = bw_grass * inv_b;
        float nw_d = bw_dirt * inv_b;
        float nw_r = bw_rock * inv_b;
        float nw_e = bw_exrock * inv_b;
        float nw_v = bw_gravel * inv_b;
        float nw_t = bw_trail * inv_b;
        float nw_s = bw_silt * inv_b;
        float nw_m = bw_mud * inv_b;
        float sg = nw_g > 0.001 ? (nw_g + h_grass * smoothstep(0.001, 0.12, nw_g) * 0.65) : -1.0;
        float sd = nw_d > 0.001 ? (nw_d + h_dirt * smoothstep(0.001, 0.12, nw_d) * 0.65) : -1.0;
        float sr = nw_r > 0.001 ? (nw_r + rock_h_base * smoothstep(0.001, 0.12, nw_r) * 0.65) : -1.0;
        float se = nw_e > 0.001 ? (nw_e + rock_h_base * smoothstep(0.001, 0.12, nw_e) * 0.65) : -1.0;
        float sv = nw_v > 0.001 ? (nw_v + h_gravel * smoothstep(0.001, 0.12, nw_v) * 0.65) : -1.0;
        float st = nw_t > 0.001 ? (nw_t + h_trail * smoothstep(0.001, 0.12, nw_t) * 0.65) : -1.0;
        float ss = nw_s > 0.001 ? (nw_s + h_silt * smoothstep(0.001, 0.12, nw_s) * 0.65) : -1.0;
        float sm = nw_m > 0.001 ? (nw_m + h_mud * smoothstep(0.001, 0.12, nw_m) * 0.65) : -1.0;
        float s_max = max(max(max(sg, sd), max(sr, se)), max(max(sv, st), max(ss, sm)));
        float s_cut = s_max - hl_depth;
        float hg = max(sg - s_cut, 0.0) * smoothstep(0.001, 0.04, nw_g);
        float hd = max(sd - s_cut, 0.0) * smoothstep(0.001, 0.04, nw_d);
        float hr = max(sr - s_cut, 0.0) * smoothstep(0.001, 0.04, nw_r);
        float he = max(se - s_cut, 0.0) * smoothstep(0.001, 0.04, nw_e);
        float hv = max(sv - s_cut, 0.0) * smoothstep(0.001, 0.04, nw_v);
        float ht = max(st - s_cut, 0.0) * smoothstep(0.001, 0.04, nw_t);
        float hs = max(ss - s_cut, 0.0) * smoothstep(0.001, 0.04, nw_s);
        float hm = max(sm - s_cut, 0.0) * smoothstep(0.001, 0.04, nw_m);
        float h_sum = hg + hd + hr + he + hv + ht + hs + hm;
        if (h_sum > 1e-4) {
            float inv_h = bare_w_sum / h_sum;
            bw_grass = mix(bw_grass, hg * inv_h, hl_fade);
            bw_dirt = mix(bw_dirt, hd * inv_h, hl_fade);
            bw_rock = mix(bw_rock, hr * inv_h, hl_fade);
            bw_exrock = mix(bw_exrock, he * inv_h, hl_fade);
            bw_gravel = mix(bw_gravel, hv * inv_h, hl_fade);
            bw_trail = mix(bw_trail, ht * inv_h, hl_fade);
            bw_silt = mix(bw_silt, hs * inv_h, hl_fade);
            bw_mud = mix(bw_mud, hm * inv_h, hl_fade);
        }
    }

    vec3 alb = alb_grass * bw_grass + alb_dirt * bw_dirt + alb_rock * bw_rock + alb_exrock * bw_exrock
             + alb_gravel * bw_gravel + alb_trail * bw_trail + alb_silt * bw_silt + alb_mud * bw_mud;
    float gravel_bypass_frac = min(gravel_rock_mix, 0.30);
    float gravel_tan_w = bw_gravel * (1.0 - gravel_bypass_frac);
    vec3 nrm_tan_sum = nrm_grass * bw_grass + nrm_dirt * bw_dirt + nrm_gravel * gravel_tan_w
                     + nrm_trail * bw_trail + nrm_silt * bw_silt + nrm_mud * bw_mud;
    float nrm_tan_w = bw_grass + bw_dirt + gravel_tan_w + bw_trail + bw_silt + bw_mud;
    float rgh = 0.92 * bw_grass + 0.94 * bw_dirt + rgh_rock * bw_rock + 0.90 * bw_exrock
              + 0.92 * bw_gravel + 0.93 * bw_trail + rgh_silt * bw_silt + rgh_mud * bw_mud;
    float rock_nrm_bypass = bw_rock + bw_exrock + bw_gravel * gravel_bypass_frac;
    float base_h = h_grass * bw_grass + h_dirt * bw_dirt + rock_h_base * (bw_rock + bw_exrock)
                 + h_gravel * bw_gravel + h_trail * bw_trail + h_silt * bw_silt + h_mud * bw_mud;

    // Re-normalize bare-ground substrate over (1 - snow_w) so pure alpine creeks never leak snow texture.
    if (bare_w_sum > 0.001) {
        float inv_bare = 1.0 / bare_w_sum;
        alb *= inv_bare;
        rgh *= inv_bare;
        rock_nrm_bypass *= inv_bare;
        base_h *= inv_bare;
    } else {
        alb = eval_colorado_granite_albedo(
            v_tri_pos, rock_alb_base, rock_ledge, rock_crack, rock_ridge_rib, cam_dist, steep_cliff_amt);
        rgh = 0.90;
        rock_nrm_bypass = 1.0;
        base_h = rock_h_base;
    }
    vec3 nrm = nrm_tan_w > 0.0001 ? (nrm_tan_sum / nrm_tan_w) : vec3(0.5, 0.5, 1.0);

    if (moss_mask > 0.002) {
        vec3 moss_alb, moss_nrm; float moss_h;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_MOSS, moss_alb, moss_nrm, moss_h);
        moss_alb *= vec3(0.20, 0.27, 0.18);
        float m_cut = max((1.0 - moss_mask) + base_h * 0.55, moss_mask + moss_h * 0.55) - hl_depth;
        float m_wb = max((1.0 - moss_mask) + base_h * 0.55 - m_cut, 0.0) * (1.0 - moss_mask);
        float m_wm = max(moss_mask + moss_h * 0.55 - m_cut, 0.0) * moss_mask;
        float moss_blend = (m_wb + m_wm) > 1e-4 ? mix(moss_mask, m_wm / (m_wb + m_wm), hl_fade) : moss_mask;
        alb = mix(alb, moss_alb, moss_blend);
        nrm = mix(nrm, moss_nrm, moss_blend);
        rgh = mix(rgh, 0.94, moss_blend);
        base_h = mix(base_h, moss_h, moss_blend);
    }

    if (duff_mask > 0.002) {
        vec3 duff_alb = vec3(0.0);
        vec3 duff_nrm = vec3(0.5, 0.5, 1.0);
        float duff_h = 0.5;
        if (tri_blend < 0.999) {
            sample_ground_layer(uv_duff, duv_d_dx, duv_d_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_DUFF, duff_alb, duff_nrm, duff_h);
        }
        if (tri_blend > 0.001) {
            const float duff_tri_s = 4.0 / 4.2;
            vec3 dat, dnt; float dht;
            sample_ground_layer_triplanar(
                tri_w, ground_t, ground_b,
                tri_uv_x * duff_tri_s, dtx_dx * duff_tri_s, dtx_dy * duff_tri_s,
                tri_uv_y * duff_tri_s, dty_dx * duff_tri_s, dty_dy * duff_tri_s,
                tri_uv_z * duff_tri_s, dtz_dx * duff_tri_s, dtz_dy * duff_tri_s,
                macro_w, stoch_w, var_fade, LAYER_DUFF, dat, dnt, dht);
            duff_alb = tri_blend >= 0.999 ? dat : mix(duff_alb, dat, tri_blend);
            duff_nrm = tri_blend >= 0.999 ? dnt : normalize(mix(duff_nrm, dnt, tri_blend) * 2.0 - 1.0) * 0.5 + 0.5;
            duff_h = tri_blend >= 0.999 ? dht : mix(duff_h, dht, tri_blend);
        }
        float duff_luma = terrain_luma(duff_alb);
        vec3 duff_desat = mix(vec3(duff_luma), duff_alb, 0.62);
        float fibers = smoothstep(0.11, 0.41, duff_luma); // [D]
        float duff_meso = fbm4(vec3(ground_macro_rotation() * v_tri_pos.xz * 0.24, v_tri_pos.y * 0.18) + vec3(3.7, 1.4, 6.2));
        vec3 layered_duff = duff_desat * mix(vec3(0.32, 0.30, 0.27), vec3(0.50, 0.45, 0.38), fibers) * mix(0.84, 1.16, duff_meso); // [D]
        float drift_n = vnoise3(v_tri_pos * 3.8 + vec3(2.9, 0.6, 7.1)) * 0.48
                      + vnoise3(v_tri_pos * 11.5 + vec3(5.3, 1.2, 1.9)) * 0.32
                      + vnoise3(v_tri_pos * 27.0) * 0.20;
        float crevice_bias = (0.55 - base_h) * 0.54 + (drift_n - 0.5) * 0.46;
        float outer_edge = smoothstep(0.02, 0.55, duff_mask) * (1.0 - smoothstep(0.55, 0.94, duff_mask));
        float d_raw = clamp(duff_mask + outer_edge * crevice_bias + fibers * duff_mask * (1.0 - duff_mask) * 0.75, 0.0, 1.0);
        float duff_hl_depth = hl_depth * 0.58;
        float d_cut = max((1.0 - d_raw) + base_h * 0.72, d_raw + duff_h * 0.48) - duff_hl_depth;
        float d_wb = max((1.0 - d_raw) + base_h * 0.72 - d_cut, 0.0) * (1.0 - d_raw);
        float d_wd = max(d_raw + duff_h * 0.48 - d_cut, 0.0) * d_raw;
        float duff_blend = min((d_wb + d_wd) > 1e-4 ? mix(d_raw, d_wd / (d_wb + d_wd), hl_fade) : d_raw, 0.78); // [D]
        duff_mask = duff_blend;
        alb = mix(alb, layered_duff, duff_blend);
        nrm = mix(nrm, duff_nrm, duff_blend);
        rgh = mix(rgh, 0.96, duff_blend);
    }

    float mesh_fade = smoothstep(u_grass_fade_m.x, u_grass_fade_m.y, cam_dist);
    float density = (w0.x + 0.4 * w0.y) * (1.0 - duff_mask);
    if (mesh_fade > 0.0 && v_grass_cover > 0.0 && density > 0.0 && wn_snow.y > 0.0) {
        vec3 eye = normalize(CAMERA_POSITION_WORLD - v_scene_pos_m);
        float mu = max(abs(dot(wn_snow, eye)), 0.00001);
        float gap = pow(max(1.0 - v_grass_cover, 1e-5), mesh_fade * density * wn_snow.y / mu);
        float horizon = smoothstep(u_grass_ring.z, u_grass_ring.w, length(v_scene_pos_m.xz - u_grass_ring.xy));
        float sward_macro = fbm4(v_tri_pos * 0.012 + vec3(6.3, 0.9, 11.4));
        float sward_mid = fbm4(v_tri_pos * 0.048 + vec3(2.1, 1.7, 8.9));
        float alpine_tundra_w = smoothstep(3050.0, 3450.0, frag_elev_asl);
        float cured = smoothstep(0.06, 0.92, u_grass_curing_frac + v_world_norm.z * 0.18 - canopy_shade * 0.14 - alpine_tundra_w * 0.28 + (sward_macro - 0.5) * 0.28);
        vec3 fescue_olive = mix(vec3(0.064, 0.088, 0.030), vec3(0.105, 0.092, 0.052), cured);
        vec3 tundra_olive = mix(vec3(0.048, 0.074, 0.028), vec3(0.084, 0.092, 0.044), smoothstep(0.25, 0.75, sward_mid));
        vec3 sage_soil = mix(vec3(0.072, 0.078, 0.052), vec3(0.088, 0.074, 0.054), smoothstep(0.28, 0.72, sward_mid));
        sage_soil = mix(sage_soil, tundra_olive, alpine_tundra_w * 0.72);
        float sage_mix = smoothstep(0.42, 0.80, sward_macro * 0.62 + sward_mid * 0.38) * 0.42;
        vec3 sward = mix(mix(fescue_olive, tundra_olive, alpine_tundra_w * 0.55), sage_soil, sage_mix) * mix(0.84, 1.16, sward_mid);
        alb = mix(alb, sward, (1.0 - gap) * wood_w * (1.0 - horizon));
    }

    float close_floor = (1.0 - smoothstep(6.0, 24.0, cam_dist)) * clamp(w0.y + duff_mask + moss_mask + w1.y + w1.z, 0.0, 1.0);
    float micro_ao = 1.0;
    if (close_floor > 0.002) {
        float close_soil = close_floor;
        float dirt_share = clamp((w0.y + w1.y) * (1.0 - duff_mask) * 0.55 + duff_mask * 0.35, 0.0, 1.0);
        vec3 det_alb = mix(
            textureGrad(albedo_arr, vec3(uv_micro, LAYER_DUFF), duv_mi_dx, duv_mi_dy).rgb,
            textureGrad(albedo_arr, vec3(uv_micro, LAYER_DIRT), duv_mi_dx, duv_mi_dy).rgb,
            dirt_share);
        vec2 duff_n_bias = (textureLod(normal_arr, vec3(0.5, 0.5, LAYER_DUFF), 99.0).rg - vec2(0.5)) * 2.0;
        vec3 det_nrm = mix(
            textureGrad(normal_arr, vec3(uv_micro, LAYER_DUFF), duv_mi_dx, duv_mi_dy).rgb,
            textureGrad(normal_arr, vec3(uv_micro, LAYER_DIRT), duv_mi_dx, duv_mi_dy).rgb,
            dirt_share) * 2.0 - 1.0;
        det_nrm.xy -= duff_n_bias * (1.0 - dirt_share);
        vec2 det_nrm_xy = vec2(det_nrm.x, -det_nrm.y);

        // Non-periodic organic pebble/grain roughness and cavity variation (zero directional waves).
        vec2 org_p = CLOSE_DET_ROT_A * v_tri_pos.xz;
        float org_warp = vnoise3(vec3(org_p * 2.7, v_tri_pos.y * 1.9)) * 0.85;
        float org_grain = vnoise3(vec3(org_p * 7.3 + vec2(org_warp), 1.3)) * 0.58
                        + vnoise3(vec3((CLOSE_DET_ROT_B * v_tri_pos.xz) * 17.5 - vec2(org_warp * 0.6), 4.7)) * 0.42;
        float tex_luma = terrain_luma(det_alb);
        float tex_grain = smoothstep(0.015, 0.11, tex_luma);
        float grain_mix = clamp(tex_grain * 0.68 + org_grain * 0.32, 0.0, 1.0);

        vec3 n_base = nrm * 2.0 - 1.0;
        n_base = normalize(vec3(
            n_base.xy + det_nrm_xy * (close_soil * 0.52),
            max(n_base.z, 0.08)));
        nrm = n_base * 0.5 + 0.5;
        alb *= mix(1.0, 0.84 + 0.30 * grain_mix, close_floor * 0.32);
        micro_ao = mix(1.0, 0.82 + 0.24 * grain_mix, close_floor * 0.32);
        rgh = clamp(mix(rgh, mix(0.96, 0.78, grain_mix), close_floor * 0.32), 0.04, 1.0);
    }

    float mid_far_alpine = smoothstep(38.0, 115.0, cam_dist) * alpine_w * alpine_w;
    float gravel_frac = bare_w_sum > 0.001 ? clamp(bw_gravel / bare_w_sum, 0.0, 1.0) : 0.0;
    float mid_far_snow_w = 0.0;
    eval_mid_far_alpine_rock(
        v_tri_pos, dwp_dx, dwp_dy, tri_w, v_world_norm, rock_wn,
        rock_ledge, rock_crack, rock_ridge_rib,
        cam_dist, pixel_m, steep_cliff_amt,
        frag_elev_asl, snow_warp, northness, sun_exposure,
        emergent_drift_bias, pixel_swe_m, w0.w,
        mid_far_alpine, gravel_frac,
        alb, rgh, rock_world_nrm, rock_nrm_bypass, mid_far_snow_w);

    rock_nrm_bypass = clamp(rock_nrm_bypass, 0.0, 1.0);
    if (rock_nrm_bypass > 0.002) {
        vec3 rock_view_nrm = normalize((VIEW_MATRIX * vec4(rock_world_nrm, 0.0)).xyz);
        NORMAL = normalize(mix(NORMAL, rock_view_nrm, rock_nrm_bypass));
    }

    float dyn_snow_mod = 0.0;
    float dyn_wet_melt = 0.0;
    float wet_seep = 0.0;
    vec2 dyn_s_uv = (v_scene_pos_m.xz - u_dyn_surface_origin_xz) / max(u_dyn_surface_span_m, 1.0);
    if (dyn_s_uv.x > 0.004 && dyn_s_uv.x < 0.996 && dyn_s_uv.y > 0.004 && dyn_s_uv.y < 0.996) {
        vec4 surf_st = textureLod(u_dyn_surface_tex, dyn_s_uv, 0.0);
        float edge_fade = smoothstep(0.004, 0.04, min(min(dyn_s_uv.x, 1.0 - dyn_s_uv.x), min(dyn_s_uv.y, 1.0 - dyn_s_uv.y)));
        surf_st *= edge_fade;

        wet_seep = smoothstep(0.58, 0.96, surf_st.g);

        float dep_w = smoothstep(0.06, 0.72, surf_st.b);
        if (dep_w > 0.002) {
            vec3 dep_a, dep_n; float dep_h;
            sample_ground_layer(uv_base * 1.10, duv_b_dx * 1.10, duv_b_dy * 1.10, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, var_fade, LAYER_SILT, dep_a, dep_n, dep_h);
            float dl = terrain_luma(dep_a);
            vec3 tan_gravel = mix(vec3(dl), dep_a, 0.38) * vec3(0.56, 0.49, 0.39);
            alb = mix(alb, tan_gravel, dep_w * 0.82);
            nrm = mix(nrm, dep_n, dep_w * 0.70);
            rgh = mix(rgh, 0.86, dep_w * 0.60);
        }

        float lut_gate = u_snow_lut_enabled > 0.5 ? smoothstep(0.005, 0.08, pixel_swe_m) : smoothstep(0.05, 0.30, u_snow_cover);
        dyn_snow_mod = surf_st.r * 0.16 * lut_gate;
        dyn_wet_melt = wet_seep * 0.08 * u_snow_melt;
    }

    float vertical_tau = 124.0 * (u_snow_density / 1000.0) * v_snow_info.y;
    float optical_snow = vertical_tau / (1.0 + vertical_tau);
    float near_creek = 0.0;
    float creek_snow_keep = 1.0;
    if (v_snow_info.z < 5.5) {
        near_creek = 1.0 - smoothstep(2.8, 5.2, v_snow_info.z);
        creek_snow_keep = mix(1.0, optical_snow, near_creek);
    }

    float combined_snow = 0.0;
    float bare_melt_rim = 0.0;
    eval_terrain_snow_cover(
        snow_wp, v_world_norm, w0.z, alpine_w,
        rock_ledge, rock_ridge_rib, snow_w, mid_far_snow_w,
        pixel_swe_m, snow_fine, slope_snow_ok, creek_snow_keep,
        near_creek, optical_snow, frag_elev_asl,
        cold_shelter, sun_exposure, emergent_drift, emergent_drift_bias,
        v_tree_well, dyn_snow_mod, dyn_wet_melt,
        hydro_weight, sh_snow_depth_m, cam_dist,
        combined_snow, bare_melt_rim);

    float rock_gravel_w = clamp(w0.z + exposed_rock_from_snow + w1.x, 0.0, 1.0);
    float finite_bank = near_creek * (1.0 - snow_w) * (1.0 - mid_far_snow_w);
    if (bare_melt_rim > 0.002) {
        float rim_noise = vnoise3(snow_wp * 2.8) * 0.55 + 0.45;
        float rim_w = bare_melt_rim * rim_noise;
        alb *= mix(1.0, mix(0.48, 0.62, rock_gravel_w), rim_w * 0.85);
        float rim_rgh = mix(0.38, 0.68, rock_gravel_w);
        rgh = mix(rgh, min(rgh, rim_rgh), rim_w * mix(0.72, 0.55, rock_gravel_w));
    }

    // Authoritative 2 m soil saturation + dynamic seep + capillary meniscus unified under a single soak.
    float surf_water_t = smoothstep(0.001, 0.018, sh_surf_depth_m);
    float soil_mud_w = 0.0;
    if (hydro_weight > 0.002 && (combined_snow < 0.92 || finite_bank > 0.0)) {
        float bare_ground_w = 1.0 - combined_snow;
        float reg_wet_w = mix(mix(1.0, 0.15, clamp(w0.z + exposed_rock_from_snow + w1.x * 0.85, 0.0, 1.0)), 1.0, surf_water_t);
        soil_mud_w = smoothstep(0.54, 0.94, sh_soil_sat) * hydro_weight * mix(bare_ground_w, 1.0, finite_bank) * reg_wet_w;
    }

    float soil_porosity_w = clamp(w0.y + w1.w + w1.z + w1.y + duff_mask + moss_mask + w0.x * 0.65, 0.0, 1.0);
    float soil_frac = clamp(soil_porosity_w / max(soil_porosity_w + rock_gravel_w, 0.001), 0.0, 1.0);
    float cap_gloss_reach_m = mix(0.14, 0.28, soil_frac);
    float cap_damp_reach_m = mix(0.32, 0.65, soil_frac);
    float cap_gloss_w = 0.0;
    float cap_damp_w = 0.0;
    if (v_snow_info.z < 1.25 && combined_snow < 0.998) {
        float cap_fbm = fbm4(v_tri_pos * 1.45 + vec3(3.1, 0.7, 5.9)) * 0.62
                      + vnoise3(v_tri_pos * 6.8 + vec3(8.3, 1.4, 2.7)) * 0.38;
        float cap_noise = (cap_fbm - 0.5) * 0.36;
        float dist_gloss = max(v_snow_info.z + cap_noise * cap_gloss_reach_m * 1.4, 0.0);
        float dist_damp = max(v_snow_info.z + cap_noise * cap_damp_reach_m * 1.2, 0.0);
        cap_gloss_w = (1.0 - smoothstep(0.01, cap_gloss_reach_m, dist_gloss)) * (1.0 - combined_snow);
        cap_damp_w = (1.0 - smoothstep(0.02, cap_damp_reach_m, dist_damp)) * (1.0 - combined_snow);
    }

    float damp_seep_w = wet_seep * mix(1.0 - combined_snow, 1.0, finite_bank);
    float damp_soil_w = clamp(max(damp_seep_w, soil_mud_w), 0.0, 1.0);
    float total_wet = clamp(max(damp_soil_w, max(cap_damp_w, cap_gloss_w)), 0.0, 1.0);
    if (total_wet > 0.002) {
        alb *= mix(1.0, 0.46, total_wet);
    }
    if (damp_soil_w > 0.002) {
        float damp_target_rgh = mix(mix(0.56, 0.76, rock_gravel_w), 0.36, surf_water_t);
        rgh = mix(rgh, min(rgh, damp_target_rgh), damp_soil_w * 0.78);
    }

    float sh_puddle_spec = 0.0;
    if (hydro_weight > 0.002 && combined_snow < 0.92) {
        float puddle_w = smoothstep(0.008, 0.045, sh_surf_depth_m) * hydro_weight * (1.0 - combined_snow)
                       * smoothstep(0.92, 0.985, v_world_norm.y) * smoothstep(0.0, 1.0, v_snow_info.z) * (1.0 - finite_bank);
        if (puddle_w > 0.002) {
            float ripple_t = TIME * (0.85 + 2.4 * sh_flow_speed);
            float rip1 = vnoise3(vec3(snow_wp.x * 4.5 + ripple_t * 0.35, 0.0, snow_wp.z * 4.5 - ripple_t * 0.28));
            float rip2 = vnoise3(vec3(snow_wp.x * 9.2 - ripple_t * 0.52, 1.7, snow_wp.z * 9.2 + ripple_t * 0.41));
            float rip_mod = 0.5 + 0.5 * (rip1 * 0.55 + rip2 * 0.45);
            vec3 wet_bed_tint = mix(alb * vec3(0.84, 0.90, 0.96), vec3(0.055, 0.088, 0.115), smoothstep(0.02, 0.22, sh_surf_depth_m) * 0.55);
            alb = mix(alb, wet_bed_tint, puddle_w * 0.78);
            nrm = mix(nrm, normalize(vec3((rip1 - 0.5) * 0.08, (rip2 - 0.5) * 0.08, 1.0)) * 0.5 + 0.5, puddle_w * 0.85);
            rgh = mix(rgh, mix(0.06, 0.18, rip_mod * sh_flow_speed), puddle_w * 0.90);
            sh_puddle_spec = puddle_w * 0.38;
        }
    }

    float ground_spec = clamp(mix(0.10, 0.20, w1.w) + bare_melt_rim * mix(0.12, 0.03, rock_gravel_w) + sh_puddle_spec, 0.0, 0.78);
    if (u_rain_wetness > 0.002 && combined_snow < 0.998) {
        float bare_wet_mask = (1.0 - combined_snow) * (1.0 - canopy_shade * 0.45) * smoothstep(-0.15, 0.45, v_world_norm.y) * (1.0 - total_wet);
        float grass_leaf_w = w0.x * max(1.0 - duff_mask - moss_mask, 0.0);
        float wood_duff_w = w0.y + w1.y + duff_mask + moss_mask;
        float soil_damp_w = w1.z + w1.w;
        float stone_w = w0.z + exposed_rock_from_snow + w1.x;
        float class_sum = max(grass_leaf_w + wood_duff_w + soil_damp_w + stone_w, 0.001);
        float porous_ground = clamp((grass_leaf_w * 0.36 + wood_duff_w * 0.80 + soil_damp_w * 0.74 + stone_w * 0.62) / class_sum, 0.34, 0.82);
        float wet_rgh_floor = clamp((grass_leaf_w * 0.48 + wood_duff_w * 0.48 + soil_damp_w * 0.34 + stone_w * 0.14) / class_sum, 0.14, 0.54);
        float wet_spec_target = clamp((grass_leaf_w * 0.24 + wood_duff_w * 0.18 + soil_damp_w * 0.28 + stone_w * 0.50) / class_sum, 0.16, 0.50);
        apply_rain_wetness(alb, rgh, ground_spec, u_rain_wetness, porous_ground, bare_wet_mask, wet_rgh_floor, wet_spec_target);
    }

    if (cap_gloss_w > 0.002) {
        float cap_rgh_n = vnoise3(v_tri_pos * 11.0);
        float silt_mud_rgh = mix(0.22, 0.34, cap_rgh_n);
        float gravel_rock_rgh = mix(0.38, 0.56, cap_rgh_n);
        float cap_rgh = mix(silt_mud_rgh, gravel_rock_rgh, rock_gravel_w);
        float cap_spec = mix(0.34, 0.24, rock_gravel_w);
        rgh = mix(rgh, min(rgh, cap_rgh), cap_gloss_w);
        ground_spec = mix(ground_spec, cap_spec, cap_gloss_w);
    }

    float snow_spec = 0.06;
    float track_ao = 1.0;
    float track_nrm_damp = 1.0;
    float snow_glint_out = 0.0;
    vec3 snow_backlight = vec3(0.0);
    if (combined_snow > 0.002) {
        float snow_fresh = clamp(u_snow_freshness, 0.0, 1.0);
        vec3 snow_tri_p = vec3(snow_wp.x, v_scene_pos_m.y, snow_wp.z);
        vec3 wn_surf = normalize((INV_VIEW_MATRIX * vec4(base_vert_view_nrm, 0.0)).xyz);
        vec3 bank_normal = normalize(v_world_norm - v_world_norm.y * vec3(v_bank_slope.x, 0.0, v_bank_slope.y));
        wn_surf = normalize(mix(wn_surf, bank_normal, near_creek * (1.0 - smoothstep(0.004, 0.12, v_snow_info.y))));

        vec3 pert_wn;
        vec3 det_c;
        eval_snow_3d_grain(
            snow_tri_p, wn_surf, u_wind_dir_xz, cam_dist, snow_ripple_px_m,
            0.10, 0.46, 0.0, 1.0, // [D]
            pert_wn, det_c);
        vec3 fresh_snow_alb = vec3(0.84, 0.87, 0.91)
                            * (0.980 + 0.040 * det_c.z)
                            * (0.985 + 0.030 * det_c.y)
                            * (0.988 + 0.024 * det_c.x);

        float wind_pack = clamp(smoothstep(3050.0, 3550.0, frag_elev_asl) * 0.65 + (1.0 - smoothstep(0.65, 0.92, wn_surf.y)) * 0.35, 0.0, 1.0) * (1.0 - canopy_shade * 0.85);
        float alpine_snow_tone = wind_pack * smoothstep(14.0, 48.0, cam_dist);
        if (alpine_snow_tone > 0.002) {
            float sun_align = dot(pert_wn, safe_sun);
            float hollow_cool = (1.0 - smoothstep(0.05, 0.55, sun_align)) * (0.45 + 0.55 * hollow_ao);
            float crest_warm = smoothstep(0.35, 0.85, sun_align);
            fresh_snow_alb = mix(fresh_snow_alb, fresh_snow_alb * vec3(0.88, 0.93, 1.01), hollow_cool * alpine_snow_tone * 0.65);
            fresh_snow_alb = mix(fresh_snow_alb, fresh_snow_alb * vec3(1.02, 1.00, 0.97), crest_warm * alpine_snow_tone * 0.55);
        }

        vec3 snow_alb = fresh_snow_alb;
        snow_atlas_triplanar_grad(albedo_arr, normal_arr, snow_tri_p, dwp_dx, dwp_dy, tri_w, snow_fresh, snow_alb, pert_wn);

        vec3 snow_view_dir = normalize(CAMERA_POSITION_WORLD - v_scene_pos_m);
        float snow_glint = eval_snow_sparkle(snow_tri_p, pert_wn, snow_view_dir, safe_sun, snow_fresh, u_sun_direct_frac, cam_dist, pixel_m);
        vec3 fresh_snow_view_nrm = normalize((VIEW_MATRIX * vec4(pert_wn, 0.0)).xyz);

        float base_cover = combined_snow;
        vec3 layer_fraction = vec3(base_cover);
        if (finite_bank > 0.0) {
            float tau = vertical_tau * max(wn_surf.y, 0.0);
            layer_fraction = bank_snow_fraction(snow_alb, alb, tau);
            float response = terrain_luma(layer_fraction);
            combined_snow = mix(combined_snow, response, finite_bank);
        }
        float open_snow_rgh = mix(0.90, 0.84, clamp(det_c.x, 0.0, 1.0));
        float wind_crust_rgh = mix(0.84, 0.80, clamp(det_c.x, 0.0, 1.0));
        float snow_surf_rgh = mix(open_snow_rgh, wind_crust_rgh, wind_pack);

        NORMAL = normalize(mix(NORMAL, fresh_snow_view_nrm, combined_snow));
        alb = mix(alb, snow_alb, mix(vec3(base_cover), layer_fraction, finite_bank));
        rgh = mix(rgh, snow_surf_rgh, combined_snow);

        snow_spec = mix(0.05, 0.08, wind_pack * (0.40 + 0.60 * clamp(det_c.x, 0.0, 1.0)));
        snow_backlight = vec3(0.32, 0.42, 0.54) * combined_snow * mix(0.78, 1.0, snow_fresh);
        float slush_w = 0.0;

        if (v_snow_info.z < 0.76) {
            float slush_n = vnoise3(snow_wp * 3.8) * 0.48 + vnoise3(snow_wp * 9.5) * 0.32 + vnoise3(snow_wp * 24.0) * 0.20;
            float slush_dist = 1.0 - smoothstep(0.08, 0.65, max(v_snow_info.z + (slush_n - 0.5) * 0.18, 0.0)); // [D]
            float slush_thin = max(1.0 - smoothstep(0.02, 0.18, v_snow_info.y), 1.0 - smoothstep(0.18, 0.86, combined_snow));
            slush_w = clamp(slush_dist * slush_thin * smoothstep(0.02, 0.25, combined_snow) * mix(0.68, 1.0, slush_n), 0.0, 1.0);
            vec3 slush_alb = alb * mix(vec3(0.42, 0.46, 0.52), vec3(0.34, 0.38, 0.44), slush_n);
            alb = mix(alb, slush_alb, slush_w);
            rgh = mix(rgh, mix(0.14, 0.26, slush_n) + 0.06 * (1.0 - slush_dist), slush_w);
            snow_spec = mix(snow_spec, 0.25, slush_w);
            snow_backlight *= (1.0 - slush_w * 0.60);
        }
        snow_glint_out = snow_glint * combined_snow * (1.0 - slush_w);

        apply_far_snow_tracks(
            v_scene_pos_m.xz, v_snow_info.y, combined_snow,
            VIEW_MATRIX, INV_VIEW_MATRIX,
            NORMAL, alb, track_ao, track_nrm_damp);
    }

    float ground_ao = clamp(v_site_ecology.x, 0.0, 1.0) * (1.0 - canopy_shade * 0.28)
                    * mix(micro_ao, 1.0, combined_snow);
    vec3 snow_tint = mix(vec3(1.0), vec3(0.58, 0.65, 0.76), canopy_shade * 0.72);
    alb *= mix(vec3(1.0), snow_tint, combined_snow);
    v_pom_shadow = mix(pom_shadow, 1.0, combined_snow);

    float far_forest = smoothstep(u_impostor_fade_out_m, u_impostor_fade_out_m + 140.0, cam_dist)
                     * wood_w * min(canopy_shade / 0.68, 1.0);
    if (far_forest > 0.002) {
        float stand = fbm4(v_tri_pos * 0.014 + vec3(2.3, 0.4, 6.7));
        float stand_broad = fbm4(v_tri_pos * 0.0055 + vec3(7.1, 1.2, 3.9));
        float keep_8m = 1.0 - smoothstep(1.6, 5.2, pixel_m);
        float keep_32m = 1.0 - smoothstep(6.5, 22.0, pixel_m);
        float crown_h = eval_far_crown_height(v_tri_pos.xz, keep_8m, keep_32m);
        float foliage = clamp(mix(stand, crown_h, 0.62 * max(keep_8m, keep_32m)) * mix(0.82, 1.18, stand_broad), 0.0, 1.0); // [D]
        float crown_ao = mix(0.30, 1.0, smoothstep(0.06, 0.72, crown_h));
        ground_ao = mix(ground_ao, min(ground_ao, crown_ao), far_forest);

        // 1-tap directional crown self-shadowing along u_sun_dir.xz.
        vec2 sun_xz = length(safe_sun.xz) > 0.001 ? normalize(safe_sun.xz) : vec2(0.707, 0.707);
        float sh_step_m = clamp(mix(4.5, 14.0, smoothstep(1.5, 8.0, pixel_m)) / max(safe_sun.y, 0.25), 3.0, 22.0);
        float crown_h_sun = eval_far_crown_height(v_tri_pos.xz + sun_xz * sh_step_m, keep_8m, keep_32m);
        float crown_sh = 1.0 - clamp(max(crown_h_sun - crown_h, 0.0) * 1.45, 0.0, 0.65) * u_sun_direct_frac;
        v_pom_shadow = mix(v_pom_shadow, min(v_pom_shadow, crown_sh), far_forest);

        // Aspect species zoning: cooler deep spruce-fir on north slopes, warmer pine + aspen pockets on south slopes.
        float aspect_warm = clamp(southness * 0.70 + (1.0 - northness) * 0.30, 0.0, 1.0);
        float aspen_pockets = smoothstep(0.54, 0.82, fbm4(v_tri_pos * 0.022 + vec3(9.1, 1.7, 3.4)) + aspect_warm * 0.14)
                            * (1.0 - smoothstep(2950.0, 3250.0, frag_elev_asl));
        vec3 spruce_col = mix(vec3(0.009, 0.020, 0.015), vec3(0.044, 0.078, 0.036), foliage);
        vec3 pine_col = mix(vec3(0.016, 0.026, 0.014), vec3(0.064, 0.096, 0.034), foliage);
        vec3 conifer_col = mix(spruce_col, pine_col, aspect_warm);
        vec3 aspen_col = mix(vec3(0.042, 0.068, 0.024), vec3(0.11, 0.095, 0.038), u_grass_curing_frac);
        vec3 canopy_col = mix(conifer_col, aspen_col, aspen_pockets * 0.58) * mix(0.45, 1.0, smoothstep(0.05, 0.68, crown_h));
        float dust = combined_snow * (1.0 - 0.55 * u_snow_melt) * mix(0.05, 0.26, foliage);
        canopy_col = mix(canopy_col, vec3(0.76, 0.80, 0.86), dust);
        alb = mix(alb, canopy_col, far_forest);
        rgh = mix(rgh, 0.96, far_forest);
        float canopy_relief_keep = max(keep_8m, keep_32m) * far_forest;
        if (canopy_relief_keep > 0.002) {
            float eps_c = mix(2.0, 6.5, smoothstep(1.6, 8.0, pixel_m));
            float cx = eval_far_crown_height(v_tri_pos.xz + vec2(eps_c, 0.0), keep_8m, keep_32m);
            float cz = eval_far_crown_height(v_tri_pos.xz + vec2(0.0, eps_c), keep_8m, keep_32m);
            vec3 crown_pert_w = vec3(-(cx - crown_h) / eps_c, 0.0, -(cz - crown_h) / eps_c) * (5.5 * canopy_relief_keep);
            vec3 crown_pert_v = (VIEW_MATRIX * vec4(crown_pert_w, 0.0)).xyz;
            NORMAL = normalize(NORMAL + crown_pert_v);
        }
    }

    v_snow_glint = snow_glint_out * (1.0 - far_forest);
    ALBEDO = alb;
    AO = track_ao * mix(ground_ao, mix(1.0, ground_ao, far_forest), combined_snow);
    AO_LIGHT_AFFECT = mix(combined_snow * 0.12, 0.28, far_forest);
    float close_gravel = (1.0 - smoothstep(6.0, 24.0, cam_dist)) * clamp(gravel_tan_w, 0.0, 1.0);
    float base_nrm_depth = max(mix(1.0, 1.28, close_floor), mix(1.0, 1.45, close_gravel));
    NORMAL_MAP = nrm;
    NORMAL_MAP_DEPTH = base_nrm_depth * (1.0 - combined_snow) * track_nrm_damp * (1.0 - rock_nrm_bypass);
    ROUGHNESS = rgh;
    SPECULAR = mix(mix(ground_spec, snow_spec, combined_snow), 0.06, far_forest);
    v_mat_specular = SPECULAR;
    BACKLIGHT = snow_backlight * (1.0 - far_forest * 0.85);
}

void light() {
    float atten = ATTENUATION;
    if (LIGHT_IS_DIRECTIONAL) {
        atten *= v_pom_shadow;
        atten *= eval_clod_shadow_atten(
            u_clod_shadow_tex, u_clod_shadow_enabled,
            v_scene_pos_m.xz, u_snow_track_origin_xz, u_snow_track_span_m);
        float eff_atten = atten * sample_rockies_cloud_shadow(v_scene_pos_m);
        SPECULAR_LIGHT += LIGHT_COLOR * eff_atten * max(dot(NORMAL, LIGHT), 0.0) * v_snow_glint;
    }
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, atten, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, 0.0, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
