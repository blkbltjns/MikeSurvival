shader_type spatial;
render_mode unshaded, fog_disabled, blend_add, depth_draw_never, cull_disabled;

uniform float u_intensity = 1.0;
uniform float u_alpha = 1.0;

void vertex() {
    // Spherical camera-facing billboard centered on the impact point, preserving Node3D scale.
    vec3 node_scale = vec3(
        length(MODEL_MATRIX[0].xyz),
        length(MODEL_MATRIX[1].xyz),
        length(MODEL_MATRIX[2].xyz));
    MODELVIEW_MATRIX = VIEW_MATRIX * mat4(
        vec4(MAIN_CAM_INV_VIEW_MATRIX[0].xyz * node_scale.x, 0.0),
        vec4(MAIN_CAM_INV_VIEW_MATRIX[1].xyz * node_scale.y, 0.0),
        vec4(MAIN_CAM_INV_VIEW_MATRIX[2].xyz * node_scale.z, 0.0),
        MODEL_MATRIX[3]
    );
}

void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float r2 = dot(p, p);
    float r = sqrt(r2);
    float edge_fade = 1.0 - smoothstep(0.50, 1.0, r);
    float g_core = exp(-r2 * 18.0);
    float g_halo = exp(-r2 * 6.5) * 0.34;
    float glow = (g_core + g_halo) * edge_fade;
    vec3 col = mix(vec3(0.45, 0.72, 1.65), vec3(6.8, 7.2, 8.4), g_core);
    ALBEDO = col * u_intensity;
    ALPHA = clamp(glow * u_alpha, 0.0, 1.0);
}
