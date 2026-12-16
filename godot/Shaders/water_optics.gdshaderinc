// Two neighbouring half-second key times receive different phases of
// the same periodic maps. Both sample positions move with the flow.
// The incoming phase changes only while its weight and derivative vanish.
uniform vec4 u_water_motion = vec4(0.0);
vec2 water_phase(ivec2 key) {
    ivec2 period = ivec2(65521, 65519);
    return vec2((key * ivec2(24243, 12449)) % period) / vec2(period);
}

void water_advection(vec2 wp, vec2 velocity, out vec2 normal_a, out vec2 normal_b,
        out vec4 foam, out vec4 foam_fine) {
    const float span_seconds = 0.5;
    float phase = u_water_motion.z;
    ivec2 key = ivec2(u_water_motion.xy);
    vec2 offset0 = water_phase(key);
    vec2 offset1 = water_phase(key + ivec2(1));
    vec2 pos0 = wp - velocity * (span_seconds * phase);
    vec2 pos1 = wp + velocity * (span_seconds * (1.0 - phase));
    float w1 = smoothstep(0.0, 1.0, phase);
    vec2 weight = normalize(vec2(1.0 - w1, w1));

    vec2 a0 = texture(u_water_normal_a, pos0 * 0.25 + offset0).xy * 2.0 - 1.0;
    vec2 a1 = texture(u_water_normal_a, pos1 * 0.25 + offset1).xy * 2.0 - 1.0;
    vec2 b0 = texture(u_water_normal_b, pos0 * 0.55 + offset0 + vec2(0.19, 0.41)).xy * 2.0 - 1.0;
    vec2 b1 = texture(u_water_normal_b, pos1 * 0.55 + offset1 + vec2(0.19, 0.41)).xy * 2.0 - 1.0;

    // Retain the stationary component when parcels travel less than
    // the measured half-correlation distance of each slope map.
    vec2 travel = length(velocity) * span_seconds / vec2(0.1000545, 0.0209889);
    vec2 anchored = exp2(-travel * travel);
    vec2 transported = sqrt(vec2(1.0) - anchored * anchored);
    vec2 fixed_a = texture(u_water_normal_a, wp * 0.25 + vec2(0.5)).xy * 2.0 - 1.0;
    vec2 fixed_b = texture(u_water_normal_b, wp * 0.55 + vec2(0.5)).xy * 2.0 - 1.0;
    normal_a = fixed_a * anchored.x + (a0 * weight.x + a1 * weight.y) * transported.x;
    normal_b = fixed_b * anchored.y + (b0 * weight.x + b1 * weight.y) * transported.y;

    // An integer number of texture periods per 200 m origin wrap.
    mat2 fine = mat2(vec2(0.545, 0.410), vec2(-0.410, 0.545));
    vec4 c0 = texture(u_foam_caustics, pos0 * 0.36 + offset0);
    vec4 c1 = texture(u_foam_caustics, pos1 * 0.36 + offset1);
    vec4 f0 = texture(u_foam_caustics, fine * pos0 + offset0 + vec2(0.17, 0.53));
    vec4 f1 = texture(u_foam_caustics, fine * pos1 + offset1 + vec2(0.17, 0.53));
    vec4 mean = vec4(0.32, 0.46, 0.18, 0.50);
    foam = clamp(mean + (c0 - mean) * weight.x + (c1 - mean) * weight.y, vec4(0.0), vec4(1.0));
    foam_fine = clamp(mean + (f0 - mean) * weight.x + (f1 - mean) * weight.y, vec4(0.0), vec4(1.0));
}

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

const float WATER_INDEX = 1.333;
// Integrals over incident projected solid angle at this index. See
// dynamic-water-design.md, Radiance through liquid.
const float WATER_MEAN_FRESNEL = 0.066405765;
const float WATER_MEAN_ENTRY_SECANT = 1.19303328;

// Unpolarized light incident from air. Snell's law gives cos(theta_t).
float water_fresnel(float mu) {
    const float eta = WATER_INDEX;
    float mu_t = sqrt(1.0 - (1.0 - mu * mu) / (eta * eta));
    float rs = (mu - eta * mu_t) / (mu + eta * mu_t);
    float rp = (eta * mu - mu_t) / (eta * mu + mu_t);
    return 0.5 * (rs * rs + rp * rp);
}

// The scene copy contains illuminated opaque material and camera airlight.
// Entry transmits irradiance. Only radiance leaving liquid needs 1/n².
// The caller partitions reflection and transmission with Fview once.
vec3 water_transmitted_radiance(
    vec3 scene, vec3 bed_weight, vec3 volume, float air_fog,
    vec3 extinction, float immersed_height, out vec3 ice_background) {
    vec3 airlight = u_fog_color * air_fog;
    vec3 bed = (scene - airlight) * bed_weight;
    vec3 scattered = (1.0 - air_fog) * volume;
    ice_background = airlight + bed + scattered;
    if (immersed_height <= 0.0) return ice_background;
    vec3 entry = (1.0 - WATER_MEAN_FRESNEL)
               * exp(-extinction * (WATER_MEAN_ENTRY_SECANT * immersed_height));
    return airlight + (bed * entry + scattered) / (WATER_INDEX * WATER_INDEX);
}

void water_transmission_path(
    vec2 uv, vec3 water_view, vec3 normal_view, vec3 geometric_normal_view,
    vec3 base_segment, mat4 proj, mat4 inv_proj, out vec2 sample_uv, out vec3 segment) {
    sample_uv = uv;
    segment = base_segment;
    vec3 incident = normalize(water_view);
    if (dot(incident, normal_view) >= 0.0 || u_refract_strength <= 0.0) return;
    vec3 ray = refract(incident, normal_view, 1.0 / WATER_INDEX);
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
