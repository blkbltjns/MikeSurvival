shader_type canvas_item;
render_mode unshaded;

uniform vec2 u_shadow_world_origin_xz = vec2(-2048.0);
uniform float u_shadow_span_m = 4096.0;
uniform float u_ref_ground_asl_m = 2900.0;
uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.52);

#include "res://Shaders/rockies_cloud_density.gdshaderinc"

// Integrate extinction per metre along the path from the terrain to the sun.
// Keep a separate interval for shallow cumulus even under a high anvil.
float layer_optical_depth(vec2 ground_xz, float base_m, float top_m) {
    float lower_m = max(base_m, u_ref_ground_asl_m);
    if (top_m <= lower_m) {
        return 0.0;
    }
    float dz = (top_m - lower_m) * 0.25;
    float od = 0.0;
    for (int s = 0; s < 4; s++) {
        float h = lower_m + (float(s) + 0.5) * dz;
        vec2 xz = ground_xz + u_sun_dir.xz * ((h - u_ref_ground_asl_m) / u_sun_dir.y);
        float d;
        float hf;
        float dark;
        float fold;
        sample_cloud_density(vec3(xz.x, h, xz.y), u_shadow_span_m / 256.0, true, false, d, hf, dark, fold);
        od += d * dz / u_sun_dir.y;
    }
    return od;
}

void fragment() {
    float transmission = 1.0;
    if (u_sun_dir.y > 0.03) {
        vec2 ground_xz = u_shadow_world_origin_xz + UV * u_shadow_span_m;
        float base_m = u_lcl_asl_m;
        float top_m = u_cloud_top_asl_m;
        if (u_front_plane.w > 0.001) {
            base_m = min(base_m - 150.0, 4400.0);
            top_m = max(top_m, 10800.0);
        }
        if (u_chinook_params.x > 0.01) {
            base_m = min(base_m, 4900.0);
            top_m = max(top_m, 6900.0);
        }
        for (int i = 0; i < min(u_conv_count, 6); i++) {
            base_m = min(base_m, u_conv_meta[i].w - 1700.0);
            top_m = max(top_m, u_conv_meta[i].z);
        }
        float od = layer_optical_depth(ground_xz, u_lcl_asl_m, u_cloud_top_asl_m);
        od += layer_optical_depth(ground_xz, base_m, u_lcl_asl_m);
        od += layer_optical_depth(ground_xz, u_cloud_top_asl_m, top_m);
        // Calibrate high-extinction cloud density with forward multi-scattered transmission so fair-weather
        // cumulus cores produce realistic ~0.25-0.55 ground transmittance while storm cores stay suitably dark.
        float shadow_od = od * mix(0.13, 0.25, u_storm_dark_t);
        transmission = 0.72 * exp(-shadow_od) + 0.28 * exp(-shadow_od * 0.22);
    }
    COLOR = vec4(vec3(transmission), 1.0);
}
