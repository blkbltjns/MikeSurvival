shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded;

uniform vec3 u_sun_color = vec3(1.0, 0.96, 0.90);
uniform vec3 u_sky_color = vec3(0.55, 0.70, 0.84);
uniform float u_sun_energy = 1.0;

varying vec2 v_uv;
varying vec4 v_color;
varying float v_is_mist;
varying float v_speed;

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

    if (v_is_mist < 0.5 && v_speed > 0.25) {
        // Align droplet quad along screen-projected velocity for crisp fine motion streaks.
        vec3 vel_proj = vel - cam_fwd * dot(vel, cam_fwd);
        float proj_len = length(vel_proj);
        if (proj_len > 0.08) {
            up_axis = vel_proj / proj_len;
            right_axis = normalize(cross(up_axis, cam_fwd));
            float stretch = clamp(1.0 + proj_len * 0.52, 1.0, 3.2);
            height_scale = base_scale * stretch;
        }
    }

    vec2 centered = UV - vec2(0.5);
    vec3 world_pos = center_world + right_axis * (centered.x * width_scale) + up_axis * (centered.y * height_scale);
    POSITION = PROJECTION_MATRIX * (VIEW_MATRIX * vec4(world_pos, 1.0));
}

void fragment() {
    vec2 p = (v_uv - vec2(0.5)) * 2.0;
    vec3 atmo_light = clamp(u_sky_color * 0.55 + u_sun_color * (0.45 * clamp(u_sun_energy, 0.0, 1.8)), vec3(0.08), vec3(1.35));

    if (v_is_mist > 0.5) {
        // Soft feathery Gaussian boil mist puff — no hard disc edges.
        float r2 = dot(p, p);
        if (r2 > 1.0) {
            discard;
        }
        float edge_fade = smoothstep(1.0, 0.15, r2);
        float falloff = exp(-r2 * 3.6) * edge_fade;
        vec3 mist_col = mix(vec3(0.76, 0.86, 0.94), vec3(0.93, 0.97, 1.0), falloff * 0.65);
        ALBEDO = mist_col * v_color.rgb * atmo_light;
        ALPHA = v_color.a * falloff;
    } else {
        // Fine water droplet / teardrop streak with soft anti-aliased falloff and sunlit glint.
        float r2 = p.x * p.x * 1.25 + p.y * p.y * 0.95;
        if (r2 > 1.0) {
            discard;
        }
        float edge_fade = smoothstep(1.0, 0.22, r2);
        float core = exp(-r2 * 4.4) * edge_fade;
        float glint = exp(-dot(p - vec2(-0.18, 0.20), p - vec2(-0.18, 0.20)) * 12.0);
        vec3 droplet_col = mix(vec3(0.70, 0.86, 0.95), vec3(0.98, 0.99, 1.0), clamp(core * 0.78 + glint * 0.55, 0.0, 1.0));
        ALBEDO = droplet_col * v_color.rgb * atmo_light;
        ALPHA = v_color.a * clamp(core * 1.15, 0.0, 1.0);
    }
}
