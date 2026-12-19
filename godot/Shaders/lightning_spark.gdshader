shader_type spatial;
render_mode unshaded, fog_disabled, blend_add, depth_draw_never, cull_disabled;

uniform float u_intensity = 1.0;
uniform float u_alpha = 1.0;

void fragment() {
    // Hot explosive orange-white splinter/arc sparks radiating from the strike point; linear attenuation via ALPHA.
    float tip_fade = 1.0 - clamp(UV.y, 0.0, 1.0);
    vec3 col = mix(vec3(4.5, 1.85, 0.40), vec3(9.5, 8.2, 6.0), tip_fade * tip_fade);
    ALBEDO = col * u_intensity * (0.42 + 0.58 * tip_fade);
    ALPHA = clamp(tip_fade * u_alpha, 0.0, 1.0);
}
