shader_type canvas_item;
render_mode unshaded;

uniform vec2 u_shadow_world_origin_xz = vec2(-2048.0);
uniform float u_shadow_span_m = 4096.0;
uniform float u_ref_ground_asl_m = 2900.0;
uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.52);

const float SHADOW_EARTH_RADIUS_M = 6371000.0;

#include "res://Shaders/rockies_cloud_density.gdshaderinc"

// Exact spherical-Earth ray distance from ground_asl along sun_dir_y to target_asl.
float shadow_shell_dist(float ground_asl, float sun_dir_y, float target_asl) {
    if (target_asl <= ground_asl) {
        return 0.0;
    }
    float r0 = SHADOW_EARTH_RADIUS_M + ground_asl;
    float rt = SHADOW_EARTH_RADIUS_M + target_asl;
    float b = r0 * sun_dir_y;
    float c = (ground_asl - target_asl) * (r0 + rt); // negative when target_asl > ground_asl
    return -c / max(b + sqrt(max(b * b - c, 0.0)), 1e-4);
}

// Integrate extinction per metre along the curved-Earth sun ray from terrain to cloud top.
float layer_optical_depth(vec2 ground_xz, vec3 sun_dir, float base_m, float top_m, float footprint_m) {
    float lower_m = max(base_m, u_ref_ground_asl_m);
    if (top_m <= lower_m) {
        return 0.0;
    }
    float dz = (top_m - lower_m) * 0.25;
    float od = 0.0;
    for (int s = 0; s < 4; s++) {
        float h_lo = lower_m + float(s) * dz;
        float h_hi = h_lo + dz;
        float h_mid = 0.5 * (h_lo + h_hi);
        float t_lo = shadow_shell_dist(u_ref_ground_asl_m, sun_dir.y, h_lo);
        float t_hi = shadow_shell_dist(u_ref_ground_asl_m, sun_dir.y, h_hi);
        float t_mid = 0.5 * (t_lo + t_hi);
        float ds = max(t_hi - t_lo, 0.0);
        vec2 xz = ground_xz + sun_dir.xz * t_mid;
        // Compensate for the curvature term added inside sample_cloud_density so h_asl == h_mid exactly.
        vec2 rel_xz = xz - u_cam_world_pos.xz;
        float curve_rise = dot(rel_xz, rel_xz) / (2.0 * (SHADOW_EARTH_RADIUS_M + h_mid));
        float world_y = h_mid - curve_rise;
        float d, hf, dark, fold;
        sample_cloud_density(vec3(xz.x, world_y, xz.y), footprint_m, true, false, d, hf, dark, fold);
        od += d * ds;
    }
    return od;
}

void fragment() {
    float transmission = 1.0;
    vec3 sun_dir = normalize(u_sun_dir);
    if (sun_dir.y > 0.03) {
        vec2 ground_xz = u_shadow_world_origin_xz + UV * u_shadow_span_m;
        float footprint_m = u_shadow_span_m * SCREEN_PIXEL_SIZE.x;
        float base_m = u_cloud_base_asl_m;
        float top_m = u_cloud_top_asl_m;
        if (u_front_plane.w > 0.001) {
            base_m = min(base_m - 150.0, 4400.0);
            top_m = max(top_m, 10800.0);
        }
        if (u_chinook_params.x > 0.01) {
            base_m = min(base_m, 4900.0);
            top_m = max(top_m, 6900.0);
        }
        for (int i = 0; i < min(u_storm_cell_count, 6); i++) {
            base_m = min(base_m, u_storm_cell_meta[i].w - 1700.0);
            top_m = max(top_m, u_storm_cell_meta[i].z);
        }
        float od = layer_optical_depth(ground_xz, sun_dir, u_cloud_base_asl_m, u_cloud_top_asl_m, footprint_m);
        od += layer_optical_depth(ground_xz, sun_dir, base_m, u_cloud_base_asl_m, footprint_m);
        od += layer_optical_depth(ground_xz, sun_dir, u_cloud_top_asl_m, top_m, footprint_m);
        float shadow_od = od * mix(0.13, 0.19, u_storm_dark_t); // [D]
        transmission = 0.62 * exp(-shadow_od) + 0.38 * exp(-shadow_od * 0.22); // [D]
    }
    COLOR = vec4(vec3(transmission), 1.0);
}
