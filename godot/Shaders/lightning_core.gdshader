shader_type spatial;
render_mode unshaded, fog_disabled, cull_disabled;

uniform float u_intensity = 1.0;
uniform float u_alpha = 1.0;

void fragment() {
    // Blinding HDR 30,000 K white-blue lightning plasma core; drive opacity linearly via ALPHA alone.
    ALBEDO = vec3(11.0, 12.4, 16.5) * max(0.45, u_intensity);
    ALPHA = clamp(u_alpha, 0.0, 1.0);
}
