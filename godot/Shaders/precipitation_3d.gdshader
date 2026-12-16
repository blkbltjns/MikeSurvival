shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded, fog_disabled;
#include "res://Shaders/rockies_lighting.gdshaderinc"

uniform vec3 u_box_size = vec3(18.0, 11.0, 18.0);
uniform vec3 u_box_center = vec3(0.0);
uniform vec2 u_aloft_range = vec2(0.0, 0.0);
uniform vec2 u_near_fade_range = vec2(0.65, 1.55);
uniform vec2 u_min_width_px = vec2(3.4, 2.7);
uniform float u_min_coverage_alpha = 0.62;
uniform float u_max_stretch = 6.0;
uniform vec3 u_cam_world = vec3(0.0);
uniform vec2 u_origin_xz = vec2(0.0);
uniform float u_time = 0.0;
// CPU-wrapped: local & synoptic wind offsets repeat after 128 * box size (slip k/32 * aloft m/4 = integer/128),
// fall offsets repeat after 32 * box size, u_time repeats after 2*pi*100 s, flutter phases are mod 2*pi.
uniform float u_flutter_phase_rad = 0.0;
uniform float u_flutter_phase2_rad = 0.0;

uniform vec2 u_wind_offset_xz = vec2(0.0);
uniform vec2 u_synoptic_wind_offset_xz = vec2(0.0);
uniform vec2 u_wind_vel_xz = vec2(0.0);
uniform vec2 u_synoptic_wind_vel_xz = vec2(0.0);

uniform float u_snow_fall_offset_y = 0.0;
uniform float u_rain_fall_offset_y = 0.0;
uniform float u_snow_fall_speed = 1.0;
uniform float u_rain_fall_speed = 7.0;
uniform float u_snow_frac = 1.0;

uniform float u_flake_diameter_m = 0.004;
uniform float u_flutter_speed_mps = 0.25;
uniform float u_flutter_freq_hz = 1.0;
uniform float u_turb_rms_mps = 0.4;

uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.52);
uniform vec3 u_sun_color = vec3(1.0);
uniform vec3 u_sky_horizon = vec3(0.55, 0.65, 0.78);
uniform vec3 u_sky_zenith = vec3(0.24, 0.42, 0.68);
uniform float u_fog_density = 0.001;
uniform float u_hg_g = 0.70;
uniform float u_density_alpha = 1.0;

uniform sampler2D u_surface_height_tex : filter_linear, repeat_disable;
uniform sampler2D u_wind_field_tex : filter_linear, repeat_disable;
uniform vec2 u_surface_origin_xz = vec2(0.0);
uniform float u_surface_span_m = 64.0;

uniform sampler2D depth_tex : hint_depth_texture, repeat_disable, filter_nearest;

varying vec2 v_uv;
varying vec3 v_world_pos;
varying float v_view_z;
varying float v_alpha;
varying float v_is_snow;
varying float v_phase;
varying float v_size_q;
varying float v_streak_t;
varying float v_flake_seed;
varying float v_cam_dist;

float sample_scene_dist(vec2 suv, mat4 inv_proj) {
    float raw_d = texture(depth_tex, suv).r;
    #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
    float ndc_z = raw_d * 2.0 - 1.0;
    #else
    float ndc_z = raw_d;
    #endif
    vec4 scene_ndc = vec4(suv * 2.0 - 1.0, ndc_z, 1.0);
    vec4 scene_view = inv_proj * scene_ndc;
    float w_safe = abs(scene_view.w) > 1e-6 ? scene_view.w : 1e-6;
    return -(scene_view.z / w_safe);
}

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

    // Vector potential A = (sin(y)cos(z), sin(z)cos(x), sin(x)cos(y)) -> curl(A) is strictly div-free.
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

    // Wide natural Gunn-Marshall size spectrum populating fine specks, 4-12 px mid-ground, and large aggregates.
    float size_mult = mix(0.65, 2.35, pow(max(size_q, 1e-4), 1.15));
    float fall_mult = floor(mix(24.0, 41.0, size_q) + 0.5) / 32.0;

    // Continuous world-space advection + Kajikawa (1982) spiral crystal flutter.
    // Wind slip quantized to k/32 ([D]: snow 27/32..37/32, rain 21/32); aloft wind blend quantized to m/4
    // from vertical seed.y (0 in lower half / 100% local wind in Near tier) for exact zero-pop 128 * box wraps.
    float wind_slip = is_snow ? (floor(mix(27.0, 37.999, 1.0 - size_q)) / 32.0) : (21.0 / 32.0);
    float aloft_t = smoothstep(0.45, 1.0, seed.y);
    float aloft_w = floor(mix(u_aloft_range.x, u_aloft_range.y, aloft_t) * 4.0 + 0.5) / 4.0;
    vec2 blended_wind_off = u_wind_offset_xz * (1.0 - aloft_w) + u_synoptic_wind_offset_xz * aloft_w;
    vec2 adv_xz = seed.xz * u_box_size.xz + blended_wind_off * wind_slip - u_origin_xz;
    float fall_off = is_snow ? u_snow_fall_offset_y : u_rain_fall_offset_y;
    float adv_y = seed.y * u_box_size.y - fall_off * fall_mult;

    float omega = 6.2831853 * max(u_flutter_freq_hz, 0.25);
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

    // Wrap in world space around forward-shifted u_box_center (zero swimming on camera turn).
    vec3 adv = vec3(adv_xz.x, adv_y, adv_xz.y) + flutter_disp;
    vec3 box_min = u_box_center - 0.5 * u_box_size;
    vec3 rel = mod(adv - box_min, u_box_size) - 0.5 * u_box_size;
    vec3 world_center = u_box_center + rel;

    // Coherent divergence-free 3D curl-turbulence eddies in world coordinates.
    vec3 true_world = world_center + vec3(u_origin_xz.x, 0.0, u_origin_xz.y);
    vec3 curl_dir = curl_turbulence(true_world, u_time);
    float turb_scale = is_snow ? 1.0 : 0.22;
    vec3 turb_vel_w = curl_dir * u_turb_rms_mps * turb_scale;
    world_center += curl_dir * clamp(u_turb_rms_mps * 0.35, 0.0, 0.90) * turb_scale;

    // Fade smoothly at box outer boundaries and near the camera lens.
    vec3 norm_margin = 0.5 - abs(rel) / u_box_size;
    float edge_margin = min(norm_margin.x, min(norm_margin.y, norm_margin.z));
    float box_fade = smoothstep(0.0, 0.14, edge_margin);
    float cam_dist = length(world_center - u_cam_world);
    v_cam_dist = cam_dist;
    float synoptic_spd = length(u_synoptic_wind_vel_xz);
    vec2 snow_near_range = u_near_fade_range.x < 1.0
        ? mix(vec2(0.35, 0.90), vec2(0.25, 0.70), smoothstep(6.0, 16.0, synoptic_spd))
        : u_near_fade_range;
    vec2 active_near_range = is_snow ? snow_near_range : u_near_fade_range;
    float near_fade = smoothstep(active_near_range.x, active_near_range.y, cam_dist);

    // Reject particles beneath the snowpack / terrain surface or inside solid tree trunks & boulders.
    // Also read the 128x128 spatial obstacle wind-disruption field (streamline deflection + lee wakes + eddies).
    float surface_mask = 1.0;
    float h_ground = 12.0;
    float aloft_h = 0.65;
    vec4 wind_field = vec4(u_wind_vel_xz, 0.0, 0.0);
    vec2 surf_uv = (world_center.xz - u_surface_origin_xz) / max(u_surface_span_m, 1.0);
    if (surf_uv.x >= 0.01 && surf_uv.x <= 0.99 && surf_uv.y >= 0.01 && surf_uv.y <= 0.99) {
        vec4 surf_rgba = textureLod(u_surface_height_tex, surf_uv, 0.0);
        float surface_y = surf_rgba.r;
        float solid_mask = surf_rgba.a;
        wind_field = textureLod(u_wind_field_tex, surf_uv, 0.0);
        if (surface_y > -500.0) {
            if (world_center.y < surface_y + 0.04) {
                surface_mask = 0.0;
            }
            // Un-premultiply B = solidH * mask so linear filtering preserves full trunk/boulder height right to the bark edge.
            float solid_top_y = surface_y + surf_rgba.b / max(solid_mask, 0.01);
            if (solid_mask > 0.35 && world_center.y < solid_top_y) {
                surface_mask = 0.0;
            }
            h_ground = max(0.0, world_center.y - surface_y);
            aloft_h = smoothstep(0.0, 8.0, h_ground);
        }
    }

    // Overhead Beer-Lambert branch/needle & rock-overhang interception (u_wind_field_tex.a) below canopy height.
    // Deterministic seed.xz hash yields flicker-free density reduction under live conifers while clearings & treetops stay full.
    float canopy_intercept = wind_field.a;
    float wind_penetration = 1.0 - 0.35 * clamp(length(wind_field.rg) / 14.0, 0.0, 1.0);
    float canopy_snow_pen = mix(0.24, 0.05, smoothstep(6.0, 16.0, synoptic_spd));
    float eff_intercept = canopy_intercept * wind_penetration * (1.0 - smoothstep(6.0, 12.0, h_ground)) * (is_snow ? canopy_snow_pen : 1.0);
    float intercept_rand = fract(sin(dot(seed.xz, vec2(127.1, 311.7))) * 43758.5453);
    if (intercept_rand < eff_intercept) {
        surface_mask = 0.0;
    }

    // Coherent streamline deflection around trunks/boulders and lee-eddy swirling below canopy top.
    float canopy_t = 1.0 - smoothstep(8.0, 16.0, h_ground);
    float wake_turb = wind_field.b * canopy_t;
    world_center.xz += clamp((wind_field.rg - u_wind_vel_xz) * 0.14, vec2(-0.85), vec2(0.85)) * canopy_t;
    world_center += curl_dir * clamp(u_turb_rms_mps * 0.35, 0.0, 0.90) * turb_scale * (wake_turb * 1.4);

    // 3D velocity-aligned motion stretching following Cionco (1978) vertical canopy wind profile:
    // below canopy, local/wake wind dominates, with strong storm gusts penetrating forest gaps in blizzards.
    float base_fall = is_snow ? u_snow_fall_speed : u_rain_fall_speed;
    float gust_penetration = is_snow ? smoothstep(6.0, 18.0, synoptic_spd) * (0.48 + 0.30 * wake_turb) : 0.0;
    float h_above_canopy = max(smoothstep(2.0, 12.0, h_ground), gust_penetration);
    vec2 local_spatial_wind_xz = mix(u_wind_vel_xz, wind_field.rg, 1.0 - smoothstep(6.0, 12.0, h_ground));
    vec2 eff_wind_vel_xz = mix(local_spatial_wind_xz, u_synoptic_wind_vel_xz, h_above_canopy);
    float eddy_boost = 1.0 + wake_turb * 2.2;
    float storm_turb_boost = is_snow ? (1.0 + 1.8 * smoothstep(6.0, 18.0, synoptic_spd)) : 1.0;
    vec3 vel_w = vec3(eff_wind_vel_xz.x * wind_slip, -base_fall * fall_mult, eff_wind_vel_xz.y * wind_slip)
        + flutter_vel_w + turb_vel_w * mix(0.85, 1.25, aloft_h) * eddy_boost * storm_turb_boost;
    vec3 vel_v = (VIEW_MATRIX * vec4(vel_w, 0.0)).xyz;
    vec2 vel_2d = vel_v.xy;
    float speed_2d = length(vel_2d);
    vec2 dir_2d = speed_2d > 0.025 ? (vel_2d / speed_2d) : vec2(0.0, 1.0);
    // Coherent eddy + per-flake gust-angle spread (+-18 deg) in blizzards so wind swirls organically rather than parallel-hatching.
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

    // Calm/normal snowfall (<= 2.3 m/s 2D drift) keeps stretch = 1.0 (tumbling irregular flakes);
    // cold alpine blizzard wind shatters flakes into small powdery grains & crisp narrow rapid micro-streaks.
    float streak_len_var = mix(0.60, 1.45, flake_hash(v_flake_seed * 11.3));
    float stretch = is_snow
        ? clamp(1.0 + max(speed_2d - 2.3, 0.0) * 0.55 * streak_len_var, 1.0, 6.2)
        : clamp(3.2 + speed_2d * 0.55, 3.2, 14.0);
    float energy_conserve = is_snow ? max(0.80, pow(stretch, -0.15)) : max(0.34, 1.0 / sqrt(stretch));

    // Meters covered by one screen pixel at this distance (uses the real projection and viewport height).
    float m_per_px = cam_dist * 2.0 / (max(abs(PROJECTION_MATRIX[1][1]), 0.2) * max(VIEWPORT_SIZE.y, 1.0));

    // Calm aggregate size + subtle CoC vs genuinely SMALL, crisp fine powdery grains/micro-streaks in blizzards.
    float streak_t = is_snow ? clamp((stretch - 1.0) / 1.8, 0.0, 1.0) : 1.0;
    v_streak_t = streak_t;
    float coc_t = 1.0 - smoothstep(0.45, 1.15, cam_dist);
    float coc_expand = is_snow ? mix(mix(1.0, 1.35, coc_t), 1.0, streak_t) : 1.0;
    float phys_width_m = is_snow
        ? clamp(max(u_flake_diameter_m * size_mult * 2.15, 0.0112 * size_mult) + cam_dist * 0.00042, 0.0072, 0.048)
            * coc_expand * mix(1.0, 0.24, streak_t)
        : clamp(0.0044 * size_mult + cam_dist * 0.00022, 0.0040, 0.015);

    // 4.6 px calm aggregate floor vs razor-crisp 2.3 px fine powdery blizzard micro-streak floor (never mushy ovals).
    float min_width_px = is_snow ? max(mix(u_min_width_px.x, u_min_width_px.y, streak_t), mix(4.6, 2.3, streak_t)) : 1.6;
    float width_m = max(phys_width_m, min_width_px * m_per_px);
    float max_near_h = is_snow ? mix(0.11, 0.28, streak_t) : 0.42;
    float height_m = min(width_m * stretch, max_near_h + cam_dist * mix(0.065, 0.032, streak_t));

    // Proportional sub-pixel coverage conservation for snow and clean rain floors.
    float coverage = clamp(phys_width_m / width_m, 0.0, 1.0);
    float calm_cov_floor = mix(0.82, 0.45, smoothstep(20.0, 48.0, cam_dist));
    float snow_cov_floor = max(u_min_coverage_alpha, mix(calm_cov_floor, 0.82, streak_t));
    float coverage_alpha = is_snow
        ? max(snow_cov_floor, pow(max(coverage, 1e-4), 0.34))
        : max(0.16, min(1.0, pow(max(coverage, 1e-4), 0.35) * 1.20));

    float band_alpha = is_snow ? mix(0.85, 1.0, depth_band_alpha) : depth_band_alpha;
    float density_alpha = is_snow ? clamp(u_density_alpha * 1.35, 0.0, 1.0) : u_density_alpha;
    float alpha_out = band_alpha * density_alpha * box_fade * near_fade * surface_mask * energy_conserve * coverage_alpha;
    v_alpha = alpha_out;

    if (alpha_out <= 0.002) {
        v_world_pos = world_center;
        v_view_z = 0.0;
        POSITION = vec4(2.0, 2.0, 2.0, 1.0);
    } else {
        vec2 centered = UV - vec2(0.5);
        vec3 world_pos = world_center + axis_x * (centered.x * width_m) + axis_y * (centered.y * height_m);
        vec4 view_pos = VIEW_MATRIX * vec4(world_pos, 1.0);

        v_world_pos = world_pos;
        v_view_z = -view_pos.z;
        POSITION = PROJECTION_MATRIX * view_pos;
    }
}

void fragment() {
    if (v_alpha <= 0.002) {
        discard;
    }

    vec2 p = (v_uv - vec2(0.5)) * 2.0;
    float quad_px = 1.0 / max(length(fwidth(v_uv)), 0.001);
    float shape_alpha = 0.0;
    float sparkle = 1.0;
    float internal_density = 1.0;

    if (v_is_snow > 0.5) {
        if (abs(p.x) > 1.0 || abs(p.y) > 1.0) {
            discard;
        }
        // Calm/tumbling irregular feathery aggregate of 4 asymmetric dendritic sub-crystals + soft near-camera bokeh.
        float calm_alpha = 0.0;
        float calm_density = 0.0;
        if (v_streak_t < 0.99) {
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

                vec2 anchor = vec2(cos(v_flake_seed * 6.2831853), sin(v_flake_seed * 6.2831853)) * 0.11;
                for (int i = 0; i < 4; i++) {
                    float fi = float(i);
                    float s0 = flake_hash(v_flake_seed * 73.1 + fi * 17.3);
                    float s1 = flake_hash(v_flake_seed * 139.7 + fi * 31.9);
                    float s2 = flake_hash(v_flake_seed * 211.3 + fi * 53.7);
                    float s3 = flake_hash(v_flake_seed * 307.9 + fi * 71.1);
                    float sub_ang = s0 * 6.2831853;
                    float off_r = (i == 0) ? mix(0.02, 0.14, s1) : mix(0.08, 0.34, s1);
                    vec2 c_pos = anchor + vec2(cos(sub_ang), sin(sub_ang)) * off_r;
                    float sub_rad = mix(0.30, 0.50, s2);
                    vec2 d = pr_asym - c_pos;
                    float tilt = s3 * 6.2831853;
                    float ct = cos(tilt);
                    float st = sin(tilt);
                    vec2 dr_rot = vec2(d.x * ct - d.y * st, d.x * st + d.y * ct);
                    dr_rot.y *= mix(0.60, 1.50, s0);
                    float rot_len = length(dr_rot);
                    float dr = rot_len / sub_rad;
                    if (dr < 1.35) {
                        float dth = atan(dr_rot.y, dr_rot.x);
                        float arms = 0.5 + 0.5 * cos(dth * 7.0 + s0 * 6.2831853);
                        float fine_arms = 0.5 + 0.5 * cos(dth * 13.0 + s2 * 6.2831853);
                        float branch_reach = 0.58 + 0.42 * (arms * sqrt(max(arms, 0.0))) * (0.70 + 0.30 * fine_arms);
                        float nd = dr / branch_reach;
                        float lobe = exp(-nd * nd * 1.95) * smoothstep(1.14, 0.20, nd);
                        float w = mix(0.80, 0.98, s3);
                        cluster = 1.0 - (1.0 - cluster) * (1.0 - lobe * w);
                    }
                    float b_nd = rot_len / (sub_rad * 1.18);
                    float b_lobe = exp(-b_nd * b_nd * 1.65) * smoothstep(1.22, 0.16, b_nd);
                    bokeh_cluster = 1.0 - (1.0 - bokeh_cluster) * (1.0 - b_lobe * 0.85);
                }

                float detail_t = smoothstep(5.5, 13.0, quad_px);
                // Isotropic 2D value-noise porosity (zero combed stripe artifacts).
                float pore_n1 = flake_vnoise(pr_asym * 4.5 + vec2(v_flake_seed * 17.3, v_flake_seed * 29.1));
                float pore_n2 = flake_vnoise(pr_asym * 8.5 - vec2(v_flake_seed * 11.7, v_flake_seed * 23.9));
                float pore_mix = pore_n1 * 0.65 + pore_n2 * 0.35;
                float pore_floor = mix(mix(0.80, 0.42, detail_t), 0.86, smoothstep(0.62, 0.14, r));
                porosity = mix(pore_floor, 1.0, smoothstep(0.22, 0.72, pore_mix));

                float outer_env = smoothstep(0.96, 0.28, r);
                crystal_alpha = clamp(cluster * 1.32 * ang_breakup * porosity * outer_env, 0.0, 0.96);
                bokeh_alpha = clamp(bokeh_cluster * mix(1.0, ang_breakup_raw, 0.45) * smoothstep(0.96, 0.22, r) * 0.70, 0.0, 0.70);
            }
            float bokeh_t = 0.55 * (1.0 - smoothstep(0.45, 1.15, v_cam_dist));
            calm_alpha = mix(crystal_alpha, bokeh_alpha, bokeh_t);
            calm_density = mix(clamp(cluster * porosity, 0.0, 1.0), clamp(bokeh_cluster, 0.0, 1.0), bokeh_t);
        }
        // 2 staggered crisp fine powdery micro-streaks stacked along the slender 2.3 px quad (zero mushy ovals).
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
        shape_alpha = mix(calm_alpha, streak_alpha, v_streak_t);
        internal_density = mix(calm_density, streak_density, v_streak_t);
        sparkle = 0.90 + 0.24 * pow(max(0.0, sin(v_phase * 7.1 + u_time * 3.4)), 6.0);
    } else {
        // Sleek tapered specular raindrop streak.
        float rx = abs(p.x);
        float ry = p.y;
        if (rx > 1.0 || abs(ry) > 1.0) {
            discard;
        }
        float taper = mix(0.62, 1.0, clamp(0.5 - ry * 0.42, 0.0, 1.0));
        // width_m already represents the screen-filtered drop diameter. Integrate its tapered
        // silhouette across the pixel so subpixel streaks survive against dark foliage.
        float half_pixel = max(0.5 * fwidth(p.x), 0.001);
        float overlap = min(p.x + half_pixel, taper) - max(p.x - half_pixel, -taper);
        float cross_prof = clamp(overlap / (2.0 * half_pixel), 0.0, 1.0);
        float end_fade = 1.0 - smoothstep(0.14, 1.0, abs(ry));
        shape_alpha = cross_prof * end_fade;
    }

    if (shape_alpha <= 0.004) {
        discard;
    }

    // Kokhanovsky (2004) / Wiscombe & Warren (1980) Henyey-Greenstein Mie forward scattering.
    vec3 view_dir = normalize(v_world_pos - CAMERA_POSITION_WORLD);
    float cos_theta = dot(view_dir, normalize(u_sun_dir));
    float g = clamp(u_hg_g, 0.0, 0.95);
    float denom = max(1.0 + g * g - 2.0 * g * cos_theta, 0.05);
    float hg = (1.0 - g * g) / (12.5663706 * pow(denom, 1.5));

    float cloud_sh = sample_rockies_cloud_shadow(v_world_pos);
    vec3 sky_amb = u_sky_horizon * 0.62 + u_sky_zenith * 0.28;
    vec3 sun_scatter = u_sun_color * (0.28 + 0.72 * min(hg * 1.45, 2.4)) * cloud_sh;
    float calm_shade = mix(1.02, 1.38, clamp(internal_density, 0.0, 1.0)) * 1.95;
    float streak_shade = mix(0.88, 1.28, clamp(internal_density, 0.0, 1.0)) * 1.75;
    float snow_shade = mix(calm_shade, streak_shade, v_streak_t);
    vec3 lit_col = v_is_snow > 0.5
        ? (sky_amb + sun_scatter) * vec3(0.96, 0.98, 1.0) * sparkle * snow_shade
        : (sky_amb * 0.85 + sun_scatter * 0.85) * vec3(0.84, 0.90, 1.0);

    // Attenuate alpha by fog transmittance without blending ALBEDO so particles vanish cleanly under high FogAerialPerspective.
    float cam_dist = length(v_world_pos - CAMERA_POSITION_WORLD);
    float fog_t = exp(-cam_dist * u_fog_density);
    ALBEDO = lit_col;

    float scene_dist = sample_scene_dist(SCREEN_UV, INV_PROJECTION_MATRIX);
    float depth_fade = smoothstep(0.0, 0.24, scene_dist - v_view_z);

    ALPHA = clamp(v_alpha * shape_alpha * depth_fade * fog_t, 0.0, 0.90);
}
