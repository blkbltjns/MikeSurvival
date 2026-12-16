shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded, fog_disabled;
#include "res://Shaders/rockies_lighting.gdshaderinc"

uniform vec3 u_box_size = vec3(36.0, 5.5, 36.0);
uniform vec3 u_box_center = vec3(0.0);
uniform vec3 u_cam_world = vec3(0.0);
uniform vec2 u_origin_xz = vec2(0.0);
uniform float u_time = 0.0;
// CPU-wrapped: u_time repeats after 2*pi*100 s, u_noise_scroll after 640 units (noise lattice is 64 cells wide),
// u_wind_offset_xz after 32 * box size (per-instance wind multiplier is k/32).
uniform float u_noise_scroll = 0.0;

uniform vec2 u_wind_offset_xz = vec2(0.0);
uniform vec2 u_wind_vel_xz = vec2(0.0);

uniform float u_blowing_intensity = 0.0;
uniform float u_spindrift_height_m = 1.2;
uniform float u_turb_rms_mps = 0.8;

uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.52);
uniform vec3 u_sun_color = vec3(1.0);
uniform vec3 u_sky_horizon = vec3(0.55, 0.65, 0.78);
uniform vec3 u_sky_zenith = vec3(0.24, 0.42, 0.68);
uniform float u_fog_density = 0.001;
uniform float u_hg_g = 0.72;

uniform sampler2D u_surface_height_tex : filter_linear, repeat_disable;
uniform sampler2D u_wind_field_tex : filter_linear, repeat_disable;
uniform vec2 u_surface_origin_xz = vec2(0.0);
uniform float u_surface_span_m = 64.0;

uniform sampler2D depth_tex : hint_depth_texture, repeat_disable, filter_nearest;

varying vec2 v_uv;
varying vec3 v_world_pos;
varying float v_view_z;
varying float v_alpha;
varying float v_phase;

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

float hash21(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float vnoise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    vec2 i00 = mod(i, 64.0);
    vec2 i10 = mod(i + vec2(1.0, 0.0), 64.0);
    vec2 i01 = mod(i + vec2(0.0, 1.0), 64.0);
    vec2 i11 = mod(i + vec2(1.0, 1.0), 64.0);
    return mix(
        mix(hash21(i00), hash21(i10), u.x),
        mix(hash21(i01), hash21(i11), u.x),
        u.y);
}

void vertex() {
    v_uv = UV;

    vec3 seed = MODEL_MATRIX[3].xyz;
    float size_q = INSTANCE_CUSTOM.x;
    float phase_rad = INSTANCE_CUSTOM.y;
    float height_q = INSTANCE_CUSTOM.z;
    float alpha_q = INSTANCE_CUSTOM.w;
    v_phase = phase_rad;

    v_alpha = 0.0;
    v_world_pos = u_cam_world;
    v_view_z = 0.0;
    POSITION = vec4(2.0, 2.0, 2.0, 1.0);

    if (u_blowing_intensity > 0.008) {
        // Pomeroy & Male (1992) boundary-layer profile: concentration & plume height scale near surface.
        float h_norm = pow(height_q, 1.75);
        float wind_height_mult = floor(mix(20.0, 38.0, h_norm) + 0.5) / 32.0;
        vec2 adv_xz = seed.xz * u_box_size.xz + u_wind_offset_xz * wind_height_mult - u_origin_xz;
        vec2 box_min_xz = u_box_center.xz - 0.5 * u_box_size.xz;
        vec2 rel_xz = mod(adv_xz - box_min_xz, u_box_size.xz) - 0.5 * u_box_size.xz;
        vec2 world_xz = u_box_center.xz + rel_xz;

        vec2 norm_margin_xz = 0.5 - abs(rel_xz) / u_box_size.xz;
        float edge_margin = min(norm_margin_xz.x, norm_margin_xz.y);
        float box_fade = smoothstep(0.0, 0.16, edge_margin);

        vec2 surf_uv = (world_xz - u_surface_origin_xz) / max(u_surface_span_m, 1.0);
        if (surf_uv.x >= 0.02 && surf_uv.x <= 0.98 && surf_uv.y >= 0.02 && surf_uv.y <= 0.98) {
            vec4 surface_rgba = textureLod(u_surface_height_tex, surf_uv, 0.0);
            float surface_y = surface_rgba.r;
            float snow_depth_m = surface_rgba.g;
            float solid_mask = surface_rgba.a;
            vec4 wind_field = textureLod(u_wind_field_tex, surf_uv, 0.0);
            // Spindrift only exists over snow: no plumes over bare rock, open water, or snowless ground.
            // Tight -500 m threshold prevents linear-filter seam bleed from sentinel -10000 m texels.
            if (surface_y > -500.0 && snow_depth_m > 0.02) {
                // Sample terrain snowpack gradient (128x128 grid -> 0.5 m/texel) so spindrift climbs drifts and crests.
                float texel = 1.0 / 128.0;
                float hL = textureLod(u_surface_height_tex, surf_uv - vec2(texel, 0.0), 0.0).r;
                float hR = textureLod(u_surface_height_tex, surf_uv + vec2(texel, 0.0), 0.0).r;
                float hD = textureLod(u_surface_height_tex, surf_uv - vec2(0.0, texel), 0.0).r;
                float hU = textureLod(u_surface_height_tex, surf_uv + vec2(0.0, texel), 0.0).r;
                float meter_step = max(2.0 * (u_surface_span_m * texel), 0.5);
                vec2 grad_xz = vec2(
                    (hR > -500.0 && hL > -500.0) ? (hR - hL) / meter_step : 0.0,
                    (hU > -500.0 && hD > -500.0) ? (hU - hD) / meter_step : 0.0
                );

                float max_h = clamp(u_spindrift_height_m, 0.20, u_box_size.y);
                float plume_h = mix(0.04, max_h, h_norm);
                float eddy_boost = 1.0 + wind_field.b * 1.6;
                float eddy_bob = sin(u_time * 3.1 + phase_rad + (world_xz.x + u_origin_xz.x) * 0.22)
                    * (0.06 + 0.08 * min(u_turb_rms_mps * 0.25, 1.0)) * u_blowing_intensity * eddy_boost;
                // Deflect spindrift smoothly around trunks and boulders using the local streamline perturbation.
                vec2 deflected_xz = world_xz + clamp((wind_field.rg - u_wind_vel_xz) * 0.14, vec2(-0.75), vec2(0.75));
                vec3 world_center = vec3(deflected_xz.x, surface_y + max(plume_h + eddy_bob, 0.04), deflected_xz.y);

                // Reject/fade puffs inside solid trunks & boulders below premultiplied obstacle top height.
                float solid_top_y = surface_y + surface_rgba.b / max(solid_mask, 0.01);
                float solid_clear = 1.0;
                if (solid_mask > 0.16 && world_center.y < solid_top_y) {
                    solid_clear = solid_mask > 0.35 ? 0.0 : (1.0 - smoothstep(0.16, 0.35, solid_mask));
                }

                float cam_dist = length(world_center - u_cam_world);
                float near_fade = smoothstep(0.60, 1.90, cam_dist);

                // Orient puff along spatially disrupted local wind projected onto local slope so spindrift parts around obstacles.
                vec2 local_w = wind_field.rg;
                float local_spd = length(local_w);
                vec2 fallback_w = u_wind_vel_xz;
                float fallback_spd = length(fallback_w);
                vec2 wind_dir_xz = local_spd > 0.15
                    ? (local_w / local_spd)
                    : (fallback_spd > 0.05 ? (fallback_w / fallback_spd) : vec2(1.0, 0.0));
                float slope_along = clamp(dot(grad_xz, wind_dir_xz), -0.65, 0.65);
                vec3 wind_3d = normalize(vec3(wind_dir_xz.x, slope_along, wind_dir_xz.y));

                // The long axis follows the actual slope tangent in 3D. Each parcel foreshortens
                // and clips against the ground as the wind turns toward the eye.
                vec3 eye_ray = (world_center - u_cam_world) / max(cam_dist, 0.001);
                vec3 raw_y = cross(eye_ray, wind_3d);
                vec3 axis_y = length(raw_y) > 0.001 ? normalize(raw_y) : INV_VIEW_MATRIX[1].xyz;
                float m_per_px = cam_dist * 2.0 / (max(abs(PROJECTION_MATRIX[1][1]), 0.2) * max(VIEWPORT_SIZE.y, 1.0));
                // [D] Spread a fixed area of suspended grains across the turbulent wake.
                float spread = 1.65 + 1.8 * eddy_boost * u_turb_rms_mps / max(local_spd + u_turb_rms_mps, 0.01);
                float plume_len = mix(3.2, 6.8, size_q) * (0.85 + 0.45 * u_blowing_intensity) / spread;
                float phys_thick = mix(0.18, 0.46, size_q) * (0.65 + 0.55 * h_norm) * spread;
                float plume_thick = max(phys_thick, 2.2 * m_per_px);
                float coverage = pow(clamp(phys_thick / plume_thick, 0.0, 1.0), 0.65);
                float height_density = mix(1.0, 0.24, h_norm);
                float cover_gate = smoothstep(0.02, 0.06, snow_depth_m);

                float alpha_out = alpha_q * box_fade * near_fade * height_density * coverage * cover_gate * solid_clear
                    * smoothstep(0.0, 0.18, u_blowing_intensity) * 0.36;
                v_alpha = alpha_out;

                if (alpha_out > 0.002) {
                    vec2 centered = UV - vec2(0.5);
                    vec3 world_pos = world_center + wind_3d * (centered.x * plume_len) + axis_y * (centered.y * plume_thick);
                    vec4 view_pos = VIEW_MATRIX * vec4(world_pos, 1.0);

                    v_world_pos = world_pos;
                    v_view_z = -view_pos.z;
                    POSITION = PROJECTION_MATRIX * view_pos;
                }
            }
        }
    }
}

void fragment() {
    if (v_alpha <= 0.002) {
        discard;
    }

    vec2 p = (v_uv - vec2(0.5)) * 2.0;
    float curl = vnoise2(vec2(v_uv.x * 3.8 - u_noise_scroll + v_phase, v_phase * 2.4)) - 0.5;
    p.y += 0.68 * curl * (1.0 - p.y * p.y);
    float r2 = p.x * p.x * 1.15 + p.y * p.y * 1.45;
    if (r2 > 1.0) {
        discard;
    }

    // Wind-sheared streaky snow-smoke noise (no hovering oval blob silhouettes).
    vec2 noise_uv = vec2(v_uv.x * 4.8 - u_noise_scroll + v_phase, p.y * 2.3 + v_phase * 1.3);
    float wisp_a = vnoise2(noise_uv);
    float wisp_b = vnoise2(noise_uv * vec2(2.3, 3.1) + vec2(3.7, 1.9));
    float grain = vnoise2(noise_uv * vec2(4.5, 4.5) + vec2(11.3, 7.1));
    float wisp = smoothstep(0.32, 0.85, wisp_a * 0.58 + wisp_b * 0.42);
    float env = exp(-p.x * p.x * 1.35 - p.y * p.y * 2.8) * (1.0 - smoothstep(0.18, 1.0, r2));
    float shape_alpha = clamp(env * (0.14 + 0.72 * wisp + 0.18 * grain), 0.0, 1.0);

    if (shape_alpha <= 0.004) {
        discard;
    }

    // Kokhanovsky (2004) Henyey-Greenstein Mie forward scattering.
    vec3 view_dir = normalize(v_world_pos - CAMERA_POSITION_WORLD);
    float cos_theta = dot(view_dir, normalize(u_sun_dir));
    float g = clamp(u_hg_g, 0.0, 0.95);
    float denom = max(1.0 + g * g - 2.0 * g * cos_theta, 0.05);
    float hg = (1.0 - g * g) / (12.5663706 * pow(denom, 1.5));

    float cloud_sh = sample_rockies_cloud_shadow(v_world_pos);
    vec3 sky_amb = u_sky_horizon * 0.66 + u_sky_zenith * 0.28;
    vec3 sun_scatter = u_sun_color * (0.30 + 0.70 * min(hg * 1.45, 2.4)) * cloud_sh;
    vec3 lit_col = (sky_amb + sun_scatter) * vec3(0.95, 0.97, 1.0) * 1.15;

    // Attenuate alpha by fog transmittance without blending ALBEDO so spindrift vanishes cleanly under high FogAerialPerspective.
    float cam_dist = length(v_world_pos - CAMERA_POSITION_WORLD);
    float fog_t = exp(-cam_dist * u_fog_density);
    ALBEDO = lit_col;

    float scene_dist = sample_scene_dist(SCREEN_UV, INV_PROJECTION_MATRIX);
    float depth_fade = smoothstep(0.0, 0.85, scene_dist - v_view_z);

    ALPHA = clamp(v_alpha * shape_alpha * depth_fade * fog_t, 0.0, 0.34);
}
