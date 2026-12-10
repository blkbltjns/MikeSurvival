shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, diffuse_burley, specular_schlick_ggx;

uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;
uniform sampler2D depth_texture : hint_depth_texture, filter_nearest;
uniform sampler2D flow_map : filter_linear, repeat_disable;
uniform vec2 domain_size = vec2(64.0, 48.0);
uniform float time_sec = 0.0;
uniform float macro_mode = 0.0;

varying vec3 v_world_pos;
varying vec3 v_geom_normal;
varying float v_depth_m;

float hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.12);
    return fract(p.x * p.y);
}

float noise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

float fbm(vec2 p) {
    float v = 0.0;
    float amp = 0.55;
    for (int i = 0; i < 3; i++) {
        v += amp * noise2(p);
        p *= 2.13;
        amp *= 0.48;
    }
    return v;
}

float advected_ripple(vec2 world_xz, vec2 vel, float t) {
    float period = 1.5;
    float p0 = fract(t / period);
    float p1 = fract(t / period + 0.5);
    float w0 = 1.0 - abs(2.0 * p0 - 1.0);
    float w1 = 1.0 - abs(2.0 * p1 - 1.0);

    vec2 uv0 = world_xz * 2.5 - vel * (p0 * period * 0.85);
    vec2 uv1 = world_xz * 2.5 - vel * (p1 * period * 0.85) + vec2(17.3, 9.7);
    float r0 = fbm(uv0) + 0.35 * noise2(uv0 * 2.9);
    float r1 = fbm(uv1) + 0.35 * noise2(uv1 * 2.9);
    return r0 * w0 + r1 * w1;
}

void vertex() {
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_geom_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
    v_depth_m = UV.x;
}

void fragment() {
    vec2 uv = clamp(v_world_pos.xz / domain_size, vec2(0.001), vec2(0.999));
    vec4 flow = texture(flow_map, uv);
    float depth_sim = max(flow.a, v_depth_m);
    if (depth_sim < 0.002) {
        discard;
    }

    vec2 vel = flow.xy;
    float turb = clamp(flow.b, 0.0, 1.0);
    float speed = length(vel);

    // Combine geometric water-surface slope with advected ripples.
    float eps = 0.055;
    float hC = advected_ripple(v_world_pos.xz, vel, time_sec);
    float hX = advected_ripple(v_world_pos.xz + vec2(eps, 0.0), vel, time_sec);
    float hZ = advected_ripple(v_world_pos.xz + vec2(0.0, eps), vel, time_sec);
    float ripple_amp = mix(0.04, 0.14, clamp(speed * 0.30 + turb * 0.40, 0.0, 1.0));
    vec3 ripple_offset = vec3((hC - hX) / eps * ripple_amp, 0.0, (hC - hZ) / eps * ripple_amp);
    vec3 surf_normal = normalize(v_geom_normal + ripple_offset);
    surf_normal.y = max(surf_normal.y, 0.28);
    surf_normal = normalize(surf_normal);
    NORMAL = normalize((VIEW_MATRIX * vec4(surf_normal, 0.0)).xyz);

    // Reconstruct bed depth behind water from Forward+ depth buffer.
    float raw_depth = texture(depth_texture, SCREEN_UV).x;
    vec3 ndc = vec3(SCREEN_UV * 2.0 - 1.0, raw_depth);
    vec4 world_bed_h = INV_VIEW_MATRIX * (INV_PROJECTION_MATRIX * vec4(ndc, 1.0));
    vec3 world_bed = world_bed_h.xyz / max(world_bed_h.w, 1e-5);
    float optical_thickness = max(0.0, v_world_pos.y - world_bed.y);
    float thickness = mix(depth_sim, optical_thickness, 0.55);

    // Screen-space refraction showing cobble bed & submerged granite boulder clearly.
    vec2 refract_uv = clamp(SCREEN_UV + surf_normal.xz * 0.020 * clamp(thickness * 3.0, 0.15, 1.0), vec2(0.002), vec2(0.998));
    vec3 bg_col = texture(screen_texture, refract_uv).rgb;

    // Beer-Lambert absorption: crystal clear shallow riffles, cold alpine teal in deep pools.
    vec3 absorption = vec3(3.2, 1.05, 0.78);
    vec3 transmittance = exp(-absorption * thickness);
    vec3 deep_tint = vec3(0.04, 0.22, 0.27);
    vec3 refracted = mix(deep_tint, bg_col, transmittance);

    // Schlick Fresnel sky reflection.
    vec3 V = normalize(CAMERA_POSITION_WORLD - v_world_pos);
    float cos_theta = clamp(dot(surf_normal, V), 0.0, 1.0);
    float fresnel = 0.03 + 0.97 * pow(1.0 - cos_theta, 5.0);
    vec3 refl_dir = reflect(-V, surf_normal);
    float sky_up = clamp(max(refl_dir.y, 0.0) * 1.4, 0.0, 1.0);
    vec3 sky_refl = mix(vec3(0.42, 0.57, 0.71), vec3(0.19, 0.38, 0.63), sky_up);

    // Organic lacy whitewater foam ribbons & aerated jump boils (never flat white blocks).
    vec2 streak_uv = vec2(v_world_pos.x * 1.5, v_world_pos.z * 3.4);
    float foam_noise = advected_ripple(streak_uv, vel * 1.15, time_sec * 1.35);
    float bubble_detail = noise2(v_world_pos.xz * 12.0 - vel * time_sec * 1.8);
    float lacy = clamp(foam_noise * 0.75 + bubble_detail * 0.45 - 0.22, 0.0, 1.0);
    float foam_mask = smoothstep(0.48, 0.94, turb * 0.62 + lacy * 0.56) * smoothstep(0.26, 0.74, turb);
    foam_mask = clamp(foam_mask * 0.88, 0.0, 0.86);

    vec3 water_col = mix(refracted, sky_refl, fresnel * 0.58);
    if (macro_mode > 0.5) {
        vec3 macro_river = mix(vec3(0.08, 0.46, 0.74), vec3(0.22, 0.78, 0.96), clamp(turb, 0.0, 1.0));
        water_col = mix(water_col, macro_river, 0.68);
    }
    vec3 foam_col = mix(vec3(0.76, 0.86, 0.92), vec3(0.95, 0.98, 1.0), lacy);
    vec3 final_col = mix(water_col, foam_col, foam_mask);

    float edge_alpha = smoothstep(0.002, 0.016, depth_sim);
    ALBEDO = final_col;
    ROUGHNESS = mix(0.04, 0.42, foam_mask);
    SPECULAR = mix(0.88, 0.35, foam_mask);
    ALPHA = clamp(edge_alpha * max(0.78, max(fresnel * 0.82, foam_mask)), 0.0, 0.98);
}
