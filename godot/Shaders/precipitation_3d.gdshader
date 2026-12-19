shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded, fog_disabled;

// Multi-tier 3D volumetric snowfall and rainfall particle shader (driven by Precipitation3D).
// Per-instance packing:
//   MODEL_MATRIX[3].xyz = unit-cube [0..1] deterministic parcel seed.
//   INSTANCE_CUSTOM     = (size_q, phase_rad, phase_split_rand, depth_band_alpha).

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/depth_utils.gdshaderinc"

uniform vec3 u_box_size = vec3(18.0, 11.0, 18.0);
uniform vec3 u_box_center = vec3(0.0);
uniform vec2 u_aloft_range = vec2(0.0, 0.0);
uniform vec2 u_near_fade_range = vec2(0.65, 1.55);
uniform vec2 u_min_width_px = vec2(3.4, 2.7);
uniform float u_min_coverage_alpha = 0.62;
uniform float u_max_stretch = 5.5;
uniform vec3 u_cam_scene_pos_m = vec3(0.0);
uniform vec2 u_origin_xz = vec2(0.0);
// CPU-wrapped: local & synoptic wind offsets repeat after 128 * box size (slip k/32 * aloft m/4 = integer/128),
// fall offsets repeat after 32 * box size, u_time repeats after 2*pi*100 s, flutter phases are mod 2*pi.
uniform float u_time = 0.0;
uniform float u_flutter_phase_rad = 0.0;
uniform float u_flutter_phase2_rad = 0.0;

uniform vec2 u_wind_offset_xz = vec2(0.0);
uniform vec2 u_synoptic_wind_offset_xz = vec2(0.0);
uniform vec2 u_wind_vel_xz_mps = vec2(0.0);
uniform vec2 u_synoptic_wind_vel_xz = vec2(0.0);

uniform float u_snow_fall_offset_y = 0.0;
uniform float u_rain_fall_offset_y = 0.0;
uniform float u_snow_fall_speed = 1.0;
uniform float u_rain_fall_speed = 7.0;
uniform float u_snow_frac = 1.0;

uniform float u_flake_diameter_m = 0.004;
uniform float u_flutter_speed_mps = 0.25;
uniform float u_flutter_freq_hz = 1.0;
uniform float u_turbulence_speed_mps = 0.4;

uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.52);
uniform vec3 u_sun_color = vec3(1.0);
uniform vec3 u_sky_horizon = vec3(0.55, 0.65, 0.78);
uniform vec3 u_sky_zenith = vec3(0.24, 0.42, 0.68);
uniform float u_fog_density = 0.001;
uniform float u_forward_scatter_g = 0.70;
uniform float u_density_alpha = 1.0;
uniform float u_storm_intensity = 0.0;

uniform sampler2D u_surface_height_tex : filter_linear, repeat_disable;
uniform sampler2D u_wind_field_tex : filter_linear, repeat_disable;
uniform vec2 u_surface_origin_xz = vec2(0.0);
uniform float u_surface_span_m = 64.0;

uniform sampler2D u_depth_tex : hint_depth_texture, repeat_disable, filter_nearest;

varying vec2 v_uv;
varying vec3 v_scene_pos_m;
varying float v_view_z;
varying float v_alpha;
varying float v_is_snow;
varying float v_phase;
varying float v_size_q;
varying float v_streak_t;
varying float v_flake_seed;
varying float v_cam_dist;

float flake_hash(float n) {
    return fract(sin(n) * 43758.5453123);
}

float flake_hash2(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.23);
    return fract(p.x * p.y);
}

float flake_vnoise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(flake_hash2(i), flake_hash2(i + vec2(1.0, 0.0)), u.x),
        mix(flake_hash2(i + vec2(0.0, 1.0)), flake_hash2(i + vec2(1.0, 1.0)), u.x),
        u.y);
}

// Divergence-free 3D trigonometric curl-turbulence field evaluated in continuous world space.
vec3 curl_turbulence(vec3 world_p, float t) {
    const float k1 = 0.24;
    const float k2 = 0.58;
    vec3 p1 = world_p * k1 + vec3(t * 0.45, -t * 0.22, t * 0.37);
    vec3 p2 = world_p * k2 + vec3(-t * 0.85, t * 0.41, t * 0.63) + vec3(1.7, 3.1, 2.3);

    vec3 c1 = vec3(
        -sin(p1.x) * sin(p1.y) - cos(p1.z) * cos(p1.x),
        -sin(p1.y) * sin(p1.z) - cos(p1.x) * cos(p1.y),
        -sin(p1.z) * sin(p1.x) - cos(p1.y) * cos(p1.z)
    );
    vec3 c2 = vec3(
        -sin(p2.x) * sin(p2.y) - cos(p2.z) * cos(p2.x),
        -sin(p2.y) * sin(p2.z) - cos(p2.x) * cos(p2.y),
        -sin(p2.z) * sin(p2.x) - cos(p2.y) * cos(p2.z)
    );
    return (c1 + 0.5 * c2) * 0.42;
}

void vertex() {
    v_uv = UV;

    vec3 seed = MODEL_MATRIX[3].xyz;
    float size_q = INSTANCE_CUSTOM.x;
    float phase_rad = INSTANCE_CUSTOM.y;
    float phase_split_rand = INSTANCE_CUSTOM.z;
    float depth_band_alpha = INSTANCE_CUSTOM.w;

    bool is_snow = phase_split_rand < u_snow_frac;
    v_is_snow = is_snow ? 1.0 : 0.0;
    v_phase = phase_rad;
    v_size_q = size_q;
    v_flake_seed = fract(sin(dot(seed, vec3(127.1, 311.7, 74.7)) + phase_rad * 19.31) * 43758.5453);

    float size_mult = mix(0.65, 2.35, pow(max(size_q, 1e-4), 1.15));
    float fall_mult = floor(mix(24.0, 41.0, size_q) + 0.5) / 32.0;

    float rain_slip = floor(mix(17.0, 29.999, 1.0 - size_q)) / 32.0;
    float wind_slip = is_snow ? (floor(mix(27.0, 37.999, 1.0 - size_q)) / 32.0) : rain_slip;
    float aloft_t = smoothstep(0.45, 1.0, seed.y);
    float aloft_w = floor(mix(u_aloft_range.x, u_aloft_range.y, aloft_t) * 4.0 + 0.5) / 4.0;
    vec2 blended_wind_off = u_wind_offset_xz * (1.0 - aloft_w) + u_synoptic_wind_offset_xz * aloft_w;
    // Modulo-reduce u_origin_xz by box period for high-precision toroidal wrap while keeping continuous u_origin_xz for turbulence.
    vec2 adv_xz = seed.xz * u_box_size.xz + blended_wind_off * wind_slip - mod(u_origin_xz, u_box_size.xz);
    float fall_off = is_snow ? u_snow_fall_offset_y : u_rain_fall_offset_y;
    float adv_y = seed.y * u_box_size.y - fall_off * fall_mult;

    float omega = TAU * max(u_flutter_freq_hz, 0.25);
    float phi = phase_rad + u_flutter_phase_rad;
    float phi2 = phase_rad * 2.37 + u_flutter_phase2_rad;
    float flutter_amp = is_snow ? clamp((u_flutter_speed_mps / omega) * mix(1.25, 0.70, size_q), 0.0, 0.42) : 0.0;
    vec3 flutter_disp = is_snow ? vec3(
        cos(phi) * flutter_amp,
        sin(phi2) * (flutter_amp * 0.24),
        sin(phi) * flutter_amp
    ) : vec3(0.0);
    vec3 flutter_vel_w = is_snow ? vec3(
        -sin(phi) * u_flutter_speed_mps,
        cos(phi2) * (u_flutter_speed_mps * 0.34),
        cos(phi) * u_flutter_speed_mps
    ) : vec3(0.0);

    vec3 adv = vec3(adv_xz.x, adv_y, adv_xz.y) + flutter_disp;
    vec3 box_min = u_box_center - 0.5 * u_box_size;
    vec3 rel = mod(adv - box_min, u_box_size) - 0.5 * u_box_size;
    vec3 scene_center = u_box_center + rel;

    vec3 true_world = scene_center + vec3(u_origin_xz.x, 0.0, u_origin_xz.y);
    vec3 curl_dir = curl_turbulence(true_world, u_time);
    float turb_scale = is_snow ? 1.0 : 0.22;
    vec3 turb_vel_w = curl_dir * u_turbulence_speed_mps * turb_scale;
    scene_center += curl_dir * clamp(u_turbulence_speed_mps * 0.35, 0.0, 0.90) * turb_scale;

    vec3 norm_margin = 0.5 - abs(rel) / u_box_size;
    float edge_margin = min(norm_margin.x, min(norm_margin.y, norm_margin.z));
    float box_fade = smoothstep(0.0, 0.14, edge_margin);
    float cam_dist = length(scene_center - u_cam_scene_pos_m);
    v_cam_dist = cam_dist;
    float synoptic_spd = length(u_synoptic_wind_vel_xz);
    // Honor C# per-tier near fade range directly (no hardcoded floor override).
    float near_fade = smoothstep(u_near_fade_range.x, max(u_near_fade_range.y, u_near_fade_range.x + 1e-3), cam_dist);

    float surface_mask = 1.0;
    float h_ground = 12.0;
    float aloft_h = 0.65;
    vec4 wind_field = vec4(u_wind_vel_xz_mps, 0.0, 0.0);
    vec2 surf_uv = (scene_center.xz - u_surface_origin_xz) / max(u_surface_span_m, 1.0);
    if (surf_uv.x >= 0.01 && surf_uv.x <= 0.99 && surf_uv.y >= 0.01 && surf_uv.y <= 0.99) {
        vec4 surf_rgba = textureLod(u_surface_height_tex, surf_uv, 0.0);
        float surface_y = surf_rgba.r;
        float solid_mask = surf_rgba.a;
        wind_field = textureLod(u_wind_field_tex, surf_uv, 0.0);
        if (surface_y > -500.0) {
            if (scene_center.y < surface_y + 0.04) {
                surface_mask = 0.0;
            }
            float solid_top_y = surface_y + surf_rgba.b / max(solid_mask, 0.01);
            if (solid_mask > 0.35 && scene_center.y < solid_top_y) {
                surface_mask = 0.0;
            }
            h_ground = max(0.0, scene_center.y - surface_y);
            aloft_h = smoothstep(0.0, 8.0, h_ground);
        }
    }

    float canopy_intercept = wind_field.a;
    float wind_penetration = 1.0 - 0.35 * clamp(length(wind_field.rg) / 14.0, 0.0, 1.0);
    float canopy_snow_pen = mix(0.24, 0.05, smoothstep(6.0, 16.0, synoptic_spd));
    float eff_intercept = canopy_intercept * wind_penetration * (1.0 - smoothstep(6.0, 12.0, h_ground)) * (is_snow ? canopy_snow_pen : 1.0);
    float intercept_rand = fract(sin(dot(seed.xz, vec2(127.1, 311.7))) * 43758.5453);
    if (intercept_rand < eff_intercept) {
        surface_mask = 0.0;
    }

    float canopy_t = 1.0 - smoothstep(8.0, 16.0, h_ground);
    float wake_turb = wind_field.b * canopy_t;
    scene_center.xz += clamp((wind_field.rg - u_wind_vel_xz_mps) * 0.14, vec2(-0.85), vec2(0.85)) * canopy_t;
    scene_center += curl_dir * clamp(u_turbulence_speed_mps * 0.35, 0.0, 0.90) * turb_scale * (wake_turb * 1.4);

    float base_fall = is_snow ? u_snow_fall_speed : u_rain_fall_speed;
    float gust_penetration = is_snow ? smoothstep(6.0, 18.0, synoptic_spd) * (0.48 + 0.30 * wake_turb) : 0.0;
    float h_above_canopy = max(smoothstep(2.0, 12.0, h_ground), gust_penetration);
    vec2 local_spatial_wind_xz = mix(u_wind_vel_xz_mps, wind_field.rg, 1.0 - smoothstep(6.0, 12.0, h_ground));
    vec2 eff_wind_vel_xz = mix(local_spatial_wind_xz, u_synoptic_wind_vel_xz, h_above_canopy);
    float eddy_boost = 1.0 + wake_turb * 2.2;
    float storm_turb_boost = is_snow ? (1.0 + 1.8 * smoothstep(6.0, 18.0, synoptic_spd)) : 1.0;
    vec3 vel_w = vec3(eff_wind_vel_xz.x * wind_slip, -base_fall * fall_mult, eff_wind_vel_xz.y * wind_slip)
        + flutter_vel_w + turb_vel_w * mix(0.85, 1.25, aloft_h) * eddy_boost * storm_turb_boost;
    vec3 vel_v = (VIEW_MATRIX * vec4(vel_w, 0.0)).xyz;
    vec2 vel_2d = vel_v.xy;
    float speed_2d = length(vel_2d);
    // Fallback downward (-Y) when 2D screen velocity approaches zero.
    vec2 dir_2d = speed_2d > 0.025 ? (vel_2d / speed_2d) : vec2(0.0, -1.0);
    if (is_snow && speed_2d > 2.3) {
        float eddy_swirl = (curl_dir.x + curl_dir.y) * 0.20 + (flake_hash(v_flake_seed * 47.3) - 0.5) * 0.42;
        float jit_ang = eddy_swirl * smoothstep(2.3, 5.5, speed_2d);
        float cj = cos(jit_ang);
        float sj = sin(jit_ang);
        dir_2d = vec2(dir_2d.x * cj - dir_2d.y * sj, dir_2d.x * sj + dir_2d.y * cj);
    }

    vec3 cam_right = normalize(INV_VIEW_MATRIX[0].xyz);
    vec3 cam_up = normalize(INV_VIEW_MATRIX[1].xyz);
    vec3 axis_y = normalize(cam_right * dir_2d.x + cam_up * dir_2d.y);
    vec3 axis_x = normalize(cam_right * dir_2d.y - cam_up * dir_2d.x);

    float streak_len_var = mix(0.60, 1.45, flake_hash(v_flake_seed * 11.3));
    float stretch = is_snow
        ? clamp(1.0 + max(speed_2d - 2.3, 0.0) * 0.55 * streak_len_var, 1.0, max(u_max_stretch, 1.0))
        : clamp((6.5 + speed_2d * 0.72) * streak_len_var, 6.5, 18.0);
    float near_rain_t = 1.0 - smoothstep(2.0, 11.0, cam_dist);
    float rain_vis_var = mix(0.82, 1.22, flake_hash(v_flake_seed * 29.7));
    float storm_lift = clamp(u_storm_intensity, 0.0, 1.0);
    float rain_econ_floor = mix(0.40, 0.52, storm_lift);
    float energy_conserve = is_snow
        ? max(0.88, pow(stretch, -0.10))
        : max(rain_econ_floor, 1.0 / sqrt(stretch)) * mix(1.0, 1.28 * rain_vis_var, near_rain_t);

    float m_per_px = cam_dist * 2.0 / (max(abs(PROJECTION_MATRIX[1][1]), 0.2) * max(VIEWPORT_SIZE.y, 1.0));

    // Honor physical flake diameter and C# per-tier width/coverage uniforms directly (no hardcoded floor overrides).
    float streak_t = is_snow ? clamp((stretch - 1.0) / 1.8, 0.0, 1.0) : 1.0;
    v_streak_t = streak_t;
    float coc_t = 1.0 - smoothstep(0.45, 1.15, cam_dist);
    float coc_expand = is_snow ? mix(mix(1.0, 1.35, coc_t), 1.0, streak_t) : 1.0;
    float phys_width_m = is_snow
        ? clamp(max(u_flake_diameter_m, 0.0005) * size_mult * 2.15 + cam_dist * 0.00042, 0.0008, 0.048)
            * coc_expand * mix(1.0, 0.52, streak_t)
        : clamp(0.0022 * size_mult + cam_dist * 0.00018, 0.0014, 0.013);

    float rain_width_raw = mix(0.92, 1.35, size_q) * mix(1.0, 0.82, smoothstep(3.0, 18.0, cam_dist));
    float rain_storm_floor = mix(1.12, 1.80, size_q) * mix(1.0, 0.86, smoothstep(6.0, 22.0, cam_dist));
    float rain_min_width_px = max(mix(rain_width_raw, max(rain_width_raw, rain_storm_floor), storm_lift), 0.88);
    float snow_size_dist = mix(0.55, 1.65, pow(clamp(size_q, 0.0, 1.0), 0.90));
    float min_width_px = is_snow ? max(mix(u_min_width_px.x, u_min_width_px.y, streak_t) * snow_size_dist, 0.5) : rain_min_width_px;
    float width_m = max(phys_width_m, min_width_px * m_per_px);
    float max_near_h = is_snow ? mix(0.11, 0.28, streak_t) * mix(0.70, 1.35, size_q) : mix(0.28, 0.52, size_q);
    float height_m = min(width_m * stretch, max_near_h + cam_dist * mix(0.065, 0.032, streak_t));

    float coverage = clamp(phys_width_m / max(width_m, 1e-6), 0.0, 1.0);
    float coverage_alpha = is_snow
        ? max(clamp(u_min_coverage_alpha * mix(0.68, 1.12, size_q), 0.0, 1.0), pow(max(coverage, 1e-4), 0.34))
        : max(mix(mix(0.21, 0.30, storm_lift), mix(0.26, 0.38, storm_lift), near_rain_t),
              min(1.0, pow(max(coverage, 1e-4), 0.35) * mix(1.05, 1.38 * rain_vis_var, near_rain_t)));

    float band_alpha = is_snow ? mix(0.55, 1.0, depth_band_alpha) : depth_band_alpha;
    float density_alpha = is_snow ? clamp(u_density_alpha * mix(1.35, 1.75, streak_t), 0.0, 1.0) : u_density_alpha;
    float alpha_out = band_alpha * density_alpha * box_fade * near_fade * surface_mask * energy_conserve * coverage_alpha;
    v_alpha = alpha_out;

    if (alpha_out <= 0.002) {
        v_scene_pos_m = scene_center;
        v_view_z = 0.0;
        POSITION = vec4(2.0, 2.0, 2.0, 1.0);
    } else {
        vec2 centered = UV - vec2(0.5);
        vec3 scene_pos = scene_center + axis_x * (centered.x * width_m) + axis_y * (centered.y * height_m);
        vec4 view_pos = VIEW_MATRIX * vec4(scene_pos, 1.0);

        v_scene_pos_m = scene_pos;
        v_view_z = -view_pos.z;
        POSITION = PROJECTION_MATRIX * view_pos;
    }
}

void fragment() {
    vec2 p = (v_uv - vec2(0.5)) * 2.0;
    float quad_px = 1.0 / max(length(fwidth(v_uv)), 0.001);
    float half_pixel = max(0.5 * fwidth(p.x), 0.001);
    if (v_alpha <= 0.002) {
        discard;
    }

    float storm_lift = clamp(u_storm_intensity, 0.0, 1.0);
    float shape_alpha = 0.0;
    float sparkle = 1.0;
    float internal_density = 1.0;

    if (v_is_snow > 0.5) {
        float calm_alpha = 0.0;
        float calm_density = 0.0;
        {
            float rot_rate = floor((0.8 + 0.6 * (1.0 - v_size_q)) * 100.0 + 0.5) / 100.0;
            float rot = v_phase + u_time * rot_rate;
            float cr = cos(rot);
            float sr = sin(rot);
            vec2 p_calm = vec2(p.x, p.y * mix(1.0, 1.35, v_streak_t));
            vec2 pr = vec2(p_calm.x * cr - p_calm.y * sr, p_calm.x * sr + p_calm.y * cr);
            float h_asp = flake_hash(v_flake_seed * 91.7);
            vec2 pr_asym = vec2(pr.x * mix(0.72, 1.32, h_asp), pr.y);
            float r = length(pr_asym);
            float crystal_alpha = 0.0;
            float bokeh_alpha = 0.0;
            float cluster = 0.0;
            float bokeh_cluster = 0.0;
            float porosity = 1.0;
            if (r < 0.98) {
                float theta = atan(pr_asym.y, pr_asym.x);
                float ang_breakup_raw = 0.64
                    + 0.22 * cos(5.0 * theta + v_flake_seed * 19.7)
                    + 0.14 * cos(9.0 * theta - v_flake_seed * 41.3);
                float ang_breakup = mix(1.0, ang_breakup_raw, smoothstep(0.14, 0.68, r));

                vec2 anchor = vec2(cos(v_flake_seed * TAU), sin(v_flake_seed * TAU)) * 0.11;
                for (int i = 0; i < 4; i++) {
                    float fi = float(i);
                    float s0 = flake_hash(v_flake_seed * 73.1 + fi * 17.3);
                    float s1 = flake_hash(v_flake_seed * 139.7 + fi * 31.9);
                    float s2 = flake_hash(v_flake_seed * 211.3 + fi * 53.7);
                    float s3 = flake_hash(v_flake_seed * 307.9 + fi * 71.1);
                    float sub_ang = s0 * TAU;
                    float off_r = (i == 0) ? mix(0.02, 0.14, s1) : mix(0.08, 0.34, s1);
                    vec2 c_pos = anchor + vec2(cos(sub_ang), sin(sub_ang)) * off_r;
                    float sub_rad = mix(0.30, 0.50, s2);
                    vec2 d = pr_asym - c_pos;
                    float tilt = s3 * TAU;
                    float ct = cos(tilt);
                    float st = sin(tilt);
                    vec2 dr_rot = vec2(d.x * ct - d.y * st, d.x * st + d.y * ct);
                    dr_rot.y *= mix(0.60, 1.50, s0);
                    float rot_len = length(dr_rot);
                    float dr = rot_len / sub_rad;
                    if (dr < 1.35) {
                        float dth = atan(dr_rot.y, dr_rot.x);
                        float arms = 0.5 + 0.5 * cos(dth * 7.0 + s0 * TAU);
                        float fine_arms = 0.5 + 0.5 * cos(dth * 13.0 + s2 * TAU);
                        float branch_reach = 0.58 + 0.42 * (arms * sqrt(max(arms, 0.0))) * (0.70 + 0.30 * fine_arms);
                        float nd = dr / branch_reach;
                        float lobe = exp(-nd * nd * 1.95) * (1.0 - smoothstep(0.20, 1.14, nd));
                        float w = mix(0.80, 0.98, s3);
                        cluster = 1.0 - (1.0 - cluster) * (1.0 - lobe * w);
                    }
                    float b_nd = rot_len / (sub_rad * 1.18);
                    float b_lobe = exp(-b_nd * b_nd * 1.65) * (1.0 - smoothstep(0.16, 1.22, b_nd));
                    bokeh_cluster = 1.0 - (1.0 - bokeh_cluster) * (1.0 - b_lobe * 0.85);
                }

                float detail_t = smoothstep(5.5, 13.0, quad_px);
                float pore_n1 = flake_vnoise(pr_asym * 4.5 + vec2(v_flake_seed * 17.3, v_flake_seed * 29.1));
                float pore_n2 = flake_vnoise(pr_asym * 8.5 - vec2(v_flake_seed * 11.7, v_flake_seed * 23.9));
                float pore_mix = pore_n1 * 0.65 + pore_n2 * 0.35;
                float pore_floor = mix(mix(0.80, 0.42, detail_t), 0.86, 1.0 - smoothstep(0.14, 0.62, r));
                porosity = mix(pore_floor, 1.0, smoothstep(0.22, 0.72, pore_mix));

                float outer_env = 1.0 - smoothstep(0.28, 0.96, r);
                crystal_alpha = clamp(cluster * 1.32 * ang_breakup * porosity * outer_env, 0.0, 0.96);
                bokeh_alpha = clamp(bokeh_cluster * mix(1.0, ang_breakup_raw, 0.45) * (1.0 - smoothstep(0.22, 0.96, r)) * 0.70, 0.0, 0.70);
            }
            float bokeh_t = 0.55 * (1.0 - smoothstep(0.45, 1.15, v_cam_dist));
            calm_alpha = mix(crystal_alpha, bokeh_alpha, bokeh_t);
            calm_density = mix(clamp(cluster * porosity, 0.0, 1.0), clamp(bokeh_cluster, 0.0, 1.0), bokeh_t);
        }

        float streak_alpha = 0.0;
        float streak_density = 0.0;
        if (v_streak_t > 0.01) {
            float near_streak_soft = mix(0.84, 1.0, smoothstep(0.55, 2.00, v_cam_dist));
            for (int k = 0; k < 2; k++) {
                float fk = float(k);
                float h0 = flake_hash(v_flake_seed * 41.7 + fk * 19.3);
                float h1 = flake_hash(v_flake_seed * 89.3 + fk * 37.1);
                float h2 = flake_hash(v_flake_seed * 157.9 + fk * 59.7);
                float h3 = flake_hash(v_flake_seed * 229.1 + fk * 79.3);
                float h4 = flake_hash(v_flake_seed * 313.7 + fk * 97.1);
                float ox = (h0 - 0.5) * 0.36;
                float oy = ((k == 0) ? -0.46 : 0.46) + (h1 - 0.5) * 0.24;
                float half_len = mix(0.32, 0.48, h2);
                float dy = (p.y - oy) / half_len;
                if (abs(dy) < 1.0) {
                    float tilt_k = (h3 - 0.5) * 0.14;
                    float dx = (p.x - ox) + (p.y - oy) * tilt_k;
                    float tip_pinch = mix(1.0, 2.6, dy * dy);
                    float cross_k = exp(-dx * dx * 4.6 * tip_pinch);
                    float len_lin = max(0.0, 1.0 - abs(dy));
                    float len_k = len_lin * pow(max(len_lin, 1e-4), 0.35);
                    float bright_k = mix(0.62, 1.0, h4);
                    float fil = cross_k * len_k * bright_k * near_streak_soft;
                    streak_alpha = 1.0 - (1.0 - streak_alpha) * (1.0 - fil);
                    streak_density = max(streak_density, cross_k * bright_k);
                }
            }
        }
        shape_alpha = max(mix(calm_alpha, streak_alpha, v_streak_t), calm_alpha * 0.45);
        internal_density = max(mix(calm_density, streak_density, v_streak_t), calm_density * 0.45);
        sparkle = 0.90 + 0.24 * pow(max(0.0, sin(v_phase * 7.1 + u_time * 3.4)), 6.0);
    } else {
        // Tapered raindrop streak: wider leading droplet head at bottom (+axis_y along downward velocity),
        // soft tapered tips, subtle longitudinal droplet breakup, and anti-aliased cross-section.
        float ry = p.y;
        float head_t = clamp(0.5 + ry * 0.48, 0.0, 1.0);
        float taper = mix(0.38, 0.96, pow(head_t, 0.85));
        float bead_freq = mix(4.5, 9.5, v_flake_seed);
        float bead_phase = v_phase * 3.1 + u_time * 18.0 * (0.7 + 0.6 * v_size_q);
        float breakup = mix(0.76, 1.08, 0.5 + 0.5 * sin(ry * bead_freq - bead_phase));
        float soft_r = abs(p.x) / max(taper, 0.08);
        float cross_soft = exp(-soft_r * soft_r * 2.5) * (1.0 - smoothstep(0.62, 1.05, soft_r));
        float box_aa = clamp((min(p.x + half_pixel, taper) - max(p.x - half_pixel, -taper)) / (2.0 * half_pixel), 0.0, 1.0);
        float cross_prof = mix(box_aa, cross_soft, 0.65);
        float tail_fade = smoothstep(-1.0, mix(-0.10, -0.35, storm_lift), ry);
        float head_fade = 1.0 - smoothstep(0.35, 1.0, ry);
        shape_alpha = clamp(cross_prof * tail_fade * head_fade * breakup, 0.0, 1.0);
    }

    if (shape_alpha <= 0.004) {
        discard;
    }

    vec3 view_dir = normalize(v_scene_pos_m - CAMERA_POSITION_WORLD);
    float cos_theta = dot(view_dir, normalize(u_sun_dir));
    float g = clamp(u_forward_scatter_g, 0.0, 0.95);
    float denom = max(1.0 + g * g - 2.0 * g * cos_theta, 0.05);
    float hg = (1.0 - g * g) / (4.0 * PI * pow(denom, 1.5));

    float cloud_sh = sample_rockies_cloud_shadow(v_scene_pos_m);
    vec3 sky_amb = u_sky_horizon * 0.62 + u_sky_zenith * 0.28;
    vec3 sun_scatter = u_sun_color * (0.28 + 0.72 * min(hg * 1.45, 2.4)) * cloud_sh;
    float flake_bright = mix(0.68, 1.22, flake_hash(v_flake_seed * 61.9));
    float calm_shade = mix(0.86, 1.18, clamp(internal_density, 0.0, 1.0)) * 1.28;
    float streak_shade = mix(0.88, 1.22, clamp(internal_density, 0.0, 1.0)) * 1.25;
    float snow_shade = mix(calm_shade, streak_shade, v_streak_t) * flake_bright;
    float rain_mie = min(hg * 1.85, 3.2) + 0.65 * pow(max(cos_theta, 0.0), 8.0);
    vec3 rain_sun = u_sun_color * (0.14 + 0.86 * rain_mie) * cloud_sh;
    vec3 lit_col = v_is_snow > 0.5
        ? (sky_amb + sun_scatter) * vec3(0.96, 0.98, 1.0) * sparkle * snow_shade
        : (sky_amb * mix(0.78, 1.12, storm_lift) + rain_sun * 0.92) * vec3(0.86, 0.92, 1.0);

    float fog_t = exp(-v_cam_dist * u_fog_density);
    ALBEDO = lit_col;

    bool is_far_plane;
    float scene_dist = sample_scene_view_depth_m(u_depth_tex, SCREEN_UV, INV_PROJECTION_MATRIX, is_far_plane);
    float depth_fade = is_far_plane ? 1.0 : smoothstep(0.0, 0.24, scene_dist - v_view_z);

    ALPHA = clamp(v_alpha * shape_alpha * depth_fade * fog_t, 0.0, 0.82);
}
