shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded;

// Dynamic waterfall / hydraulic-jump mist and aerated spray particles (driven by TurbulenceParticles3D).
// INSTANCE_CUSTOM: xyz = world velocity (m/s), w = 1.0 + seed01 for mist puff, 0.0 for motion-stretched spray wisp.

#include "res://Shaders/rockies_lighting.gdshaderinc"

uniform vec3 u_sun_color = vec3(1.0, 0.96, 0.90);
uniform vec3 u_sky_color = vec3(0.55, 0.70, 0.84);
uniform float u_sun_energy = 1.0;

varying vec2 v_uv;
varying vec4 v_color;
varying float v_is_mist;
varying float v_mist_seed;
varying float v_speed;
varying vec3 v_scene_pos_m;

float spray_hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.53);
    return fract(p.x * p.y);
}

float spray_vnoise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(spray_hash21(i), spray_hash21(i + vec2(1.0, 0.0)), u.x),
        mix(spray_hash21(i + vec2(0.0, 1.0)), spray_hash21(i + vec2(1.0, 1.0)), u.x),
        u.y);
}

float spray_fbm2(vec2 p) {
    float v = 0.0;
    float a = 0.55;
    mat2 rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
    for (int i = 0; i < 3; i++) {
        v += a * spray_vnoise2(p);
        p = rot * p * 2.08 + vec2(5.7, 3.1);
        a *= 0.50;
    }
    return v;
}

void vertex() {
    v_uv = UV;
    v_color = COLOR;
    vec3 vel = INSTANCE_CUSTOM.xyz;
    v_is_mist = INSTANCE_CUSTOM.w;
    v_mist_seed = max(INSTANCE_CUSTOM.w - 1.0, 0.0);
    v_speed = length(vel);

    vec3 center_scene = MODEL_MATRIX[3].xyz;
    float base_scale = length(MODEL_MATRIX[0].xyz);

    vec3 cam_right = normalize(INV_VIEW_MATRIX[0].xyz);
    vec3 cam_up = normalize(INV_VIEW_MATRIX[1].xyz);
    vec3 cam_fwd = normalize(-INV_VIEW_MATRIX[2].xyz);

    vec3 right_axis = cam_right;
    vec3 up_axis = cam_up;
    float width_scale = base_scale;
    float height_scale = base_scale;

    if (v_is_mist < 0.5) {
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
    vec3 scene_pos = center_scene + right_axis * (centered.x * width_scale) + up_axis * (centered.y * height_scale);
    v_scene_pos_m = scene_pos;
    POSITION = PROJECTION_MATRIX * (VIEW_MATRIX * vec4(scene_pos, 1.0));
}

void fragment() {
    vec2 p = (v_uv - vec2(0.5)) * 2.0;
    float r2 = dot(p, p);
    if (r2 > 1.0) {
        discard;
    }

    float cloud_sh = sample_rockies_cloud_shadow(v_scene_pos_m);
    vec3 atmo_light = clamp(u_sky_color * 0.60 + u_sun_color * (0.40 * clamp(u_sun_energy, 0.0, 1.4)) * cloud_sh, vec3(0.0), vec3(1.15));

    if (v_is_mist > 0.5) {
        float ang = v_mist_seed * TAU;
        float ca = cos(ang);
        float sa = sin(ang);
        vec2 p_rot = vec2(p.x * ca - p.y * sa, p.x * sa + p.y * ca);
        vec2 uv_off = vec2(fract(v_mist_seed * 17.31), fract(v_mist_seed * 31.73)) * 11.0;
        float wisp_n = spray_fbm2(p_rot * 2.3 + uv_off);
        float wisp_mask = smoothstep(0.24, 0.78, wisp_n);
        float edge_fade = 1.0 - smoothstep(0.12, 1.0, r2);
        float falloff = exp(-r2 * 3.4) * edge_fade * mix(0.32, 1.15, wisp_mask);
        vec3 mist_col = mix(vec3(0.72, 0.82, 0.90), vec3(0.88, 0.93, 0.96), clamp(falloff * 0.55 + wisp_mask * 0.25, 0.0, 1.0));
        ALBEDO = mist_col * v_color.rgb * atmo_light;
        ALPHA = clamp(v_color.a * falloff, 0.0, 0.24);
    } else {
        float motion_vis = smoothstep(0.12, 0.65, v_speed);
        float edge_fade = 1.0 - smoothstep(0.16, 1.0, r2);
        float falloff = exp(-r2 * 4.2) * edge_fade;
        vec3 spray_col = mix(vec3(0.70, 0.82, 0.90), vec3(0.88, 0.93, 0.96), falloff * 0.45);
        ALBEDO = spray_col * v_color.rgb * atmo_light;
        ALPHA = clamp(v_color.a * falloff * motion_vis, 0.0, 0.34);
    }
}
