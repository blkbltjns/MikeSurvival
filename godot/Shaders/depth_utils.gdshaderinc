// Shared view-space scene depth reconstruction for Vulkan Forward+ (reverse-Z) and Compatibility (OpenGL NDC).

vec3 reconstruct_scene_view_pos(sampler2D depth_tex, vec2 screen_uv, mat4 inv_proj, out bool is_far_plane) {
    float raw_depth = textureLod(depth_tex, screen_uv, 0.0).r;
    #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
    float ndc_z = raw_depth * 2.0 - 1.0;
    vec4 far_v = inv_proj * vec4(0.0, 0.0, 1.0, 1.0);
    bool raw_sky = raw_depth >= 0.9999995;
    #else
    float ndc_z = raw_depth;
    vec4 far_v = inv_proj * vec4(0.0, 0.0, 0.0, 1.0);
    bool raw_sky = raw_depth <= 0.0;
    #endif
    vec4 view_pos = inv_proj * vec4(screen_uv * 2.0 - 1.0, ndc_z, 1.0);
    float w_safe = abs(view_pos.w) > 1e-7 ? view_pos.w : (view_pos.w < 0.0 ? -1e-7 : 1e-7);
    vec3 pos = view_pos.xyz / w_safe;
    if (abs(far_v.w) > 1e-7) {
        float far_dist = -far_v.z / far_v.w;
        is_far_plane = raw_sky || (-pos.z >= far_dist * 0.995);
    } else {
        is_far_plane = raw_sky;
    }
    return pos;
}

float sample_scene_view_depth_m(sampler2D depth_tex, vec2 screen_uv, mat4 inv_proj, out bool is_far_plane) {
    return -reconstruct_scene_view_pos(depth_tex, screen_uv, inv_proj, is_far_plane).z;
}
