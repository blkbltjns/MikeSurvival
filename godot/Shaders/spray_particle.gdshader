shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded;
#include "res://Shaders/rockies_lighting.gdshaderinc"

uniform vec3 u_sun_color = vec3(1.0, 0.96, 0.90);
uniform vec3 u_sky_color = vec3(0.55, 0.70, 0.84);
uniform float u_sun_energy = 1.0;

varying vec2 v_uv;
varying vec4 v_color;
varying float v_is_mist;
varying float v_speed;
varying vec3 v_world_pos;

void vertex() {
    v_uv = UV;
    v_color = COLOR;
    vec3 vel = INSTANCE_CUSTOM.xyz;
    v_is_mist = INSTANCE_CUSTOM.w;
    v_speed = length(vel);

    vec3 center_world = MODEL_MATRIX[3].xyz;
    float base_scale = length(MODEL_MATRIX[0].xyz);

    // Camera basis vectors in floating-origin space.
    vec3 cam_right = normalize(INV_VIEW_MATRIX[0].xyz);
    vec3 cam_up = normalize(INV_VIEW_MATRIX[1].xyz);
    vec3 cam_fwd = normalize(-INV_VIEW_MATRIX[2].xyz);

    vec3 right_axis = cam_right;
    vec3 up_axis = cam_up;
    float width_scale = base_scale;
    float height_scale = base_scale;

    if (v_is_mist < 0.5) {
        // Fine aerated spray wisps stretched along motion; never render slow static beads.
        width_scale = base_scale * 0.68;
        vec3 vel_proj = vel - cam_fwd * dot(vel, cam_fwd);
        float proj_len = length(vel_proj);
        if (proj_len > 0.08) {
            up_axis = vel_proj / proj_len;
            right_axis = normalize(cross(up_axis, cam_fwd));
            float stretch = clamp(1.35 + proj_len * 0.65, 1.35, 3.6);
            height_scale = base_scale * stretch;
        } else {
            height_scale = base_scale * 1.35;
        }
    }

    vec2 centered = UV - vec2(0.5);
    vec3 world_pos = center_world + right_axis * (centered.x * width_scale) + up_axis * (centered.y * height_scale);
    v_world_pos = world_pos;
    POSITION = PROJECTION_MATRIX * (VIEW_MATRIX * vec4(world_pos, 1.0));
}

void fragment() {
    vec2 p = (v_uv - vec2(0.5)) * 2.0;
    float cloud_sh = sample_rockies_cloud_shadow(v_world_pos);
    vec3 atmo_light = clamp(u_sky_color * 0.60 + u_sun_color * (0.40 * clamp(u_sun_energy, 0.0, 1.4)) * cloud_sh, vec3(0.0), vec3(1.15));
    float r2 = dot(p, p);
    if (r2 > 1.0) {
        discard;
    }

    if (v_is_mist > 0.5) {
        // Soft feathery Gaussian boil mist puff — no hard disc edges.
        float edge_fade = smoothstep(1.0, 0.12, r2);
        float falloff = exp(-r2 * 3.4) * edge_fade;
        vec3 mist_col = mix(vec3(0.72, 0.82, 0.90), vec3(0.86, 0.92, 0.95), falloff * 0.50);
        ALBEDO = mist_col * v_color.rgb * atmo_light;
        ALPHA = clamp(v_color.a * falloff, 0.0, 0.24);
    } else {
        // Delicate translucent spray wisp (zero specular marble glint, fades cleanly when slow).
        float motion_vis = smoothstep(0.12, 0.65, v_speed);
        float edge_fade = smoothstep(1.0, 0.16, r2);
        float falloff = exp(-r2 * 4.2) * edge_fade;
        vec3 spray_col = mix(vec3(0.70, 0.82, 0.90), vec3(0.88, 0.93, 0.96), falloff * 0.45);
        ALBEDO = spray_col * v_color.rgb * atmo_light;
        ALPHA = clamp(v_color.a * falloff * motion_vis, 0.0, 0.34);
    }
}
