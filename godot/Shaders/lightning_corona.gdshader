shader_type spatial;
render_mode unshaded, fog_disabled, blend_add, depth_draw_never, cull_back;

uniform float u_intensity = 1.0;
uniform float u_alpha = 1.0;

void fragment() {
    // Smooth Fresnel radial falloff: brightest along tube axis, 0.0 at silhouette edge; linear attenuation via ALPHA.
    float ndv = clamp(abs(dot(normalize(NORMAL), normalize(VIEW))), 0.0, 1.0);
    float falloff = pow(ndv, 2.5);
    vec3 col = mix(vec3(0.28, 0.56, 1.45), vec3(1.4, 1.8, 2.8), pow(ndv, 4.0));
    ALBEDO = col * u_intensity * 1.9;
    ALPHA = clamp(falloff * u_alpha * 0.72, 0.0, 1.0);
}
