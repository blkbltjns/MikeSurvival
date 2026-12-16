// Both water meshes sample the opaque scene before the transparent pass.
// The inverse projection handles reverse Z. Compatibility uses OpenGL NDC.
vec3 water_scene_position(vec2 uv, mat4 inv_proj) {
    float depth = textureLod(depth_tex, uv, 0.0).r;
    #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
    depth = depth * 2.0 - 1.0;
    #endif
    vec4 point = inv_proj * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return point.xyz / point.w;
}

// Reflection marches compare signed camera depth, not distance along a ray.
float sample_scene_dist(vec2 uv, mat4 inv_proj) {
    return -water_scene_position(uv, inv_proj).z;
}

// Unpolarized light incident from air. Snell's law gives cos(theta_t).
float water_fresnel(float mu) {
    const float eta = 1.333;
    float mu_t = sqrt(1.0 - (1.0 - mu * mu) / (eta * eta));
    float rs = (mu - eta * mu_t) / (mu + eta * mu_t);
    float rp = (eta * mu - mu_t) / (eta * mu + mu_t);
    return 0.5 * (rs * rs + rp * rp);
}

void water_transmission_path(
    vec2 uv, vec3 water_view, vec3 normal_view, vec3 geometric_normal_view,
    vec3 base_segment, mat4 proj, mat4 inv_proj, out vec2 sample_uv, out vec3 segment) {
    sample_uv = uv;
    segment = base_segment;
    vec3 incident = normalize(water_view);
    if (dot(incident, normal_view) >= 0.0 || u_refract_strength <= 0.0) return;
    vec3 ray = refract(incident, normal_view, 1.0 / 1.333);
    float cosine = -dot(ray, geometric_normal_view);
    float height = -dot(base_segment, geometric_normal_view);
    if (cosine <= 0.0 || height <= 0.0) return;
    // Project to the local bed plane and refine once using the new depth.
    for (int i = 0; i < 2; i++) {
        vec4 clip = proj * vec4(water_view + ray * (height / cosine), 1.0);
        if (clip.w <= 0.0) return;
        vec2 offset = (clip.xy / clip.w * 0.5 + 0.5 - uv)
            * clamp(u_refract_strength / 0.036, 0.0, 1.0);
        // Fade only toward the exit edge. At two projected displacements
        // of clearance the full Snell projection is already available.
        vec2 room = mix(uv, vec2(1.0) - uv, step(vec2(0.0), offset));
        vec2 ratio = room / max(2.0 * abs(offset), vec2(1e-8));
        vec2 candidate = uv + offset * smoothstep(0.0, 1.0, min(ratio.x, ratio.y));
        if (any(lessThan(candidate, vec2(0.0))) || any(greaterThan(candidate, vec2(1.0)))) return;
        vec3 delta = water_scene_position(candidate, inv_proj) - water_view;
        height = -dot(delta, geometric_normal_view);
        if (delta.z >= 0.0 || height <= 0.0) return;
        sample_uv = candidate;
        segment = delta;
    }
}
