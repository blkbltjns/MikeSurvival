// Shared water optics: periodic procedural noise, dual-phase flow advection, Snell refraction,
// Beer-Lambert transmission, GGX specular, foam lighting, and surface-ice cover shading.
// Included by dynamic_water.gdshader and hydrology_water.gdshader.

#include "res://Shaders/depth_utils.gdshaderinc"

// Matches DynamicWaterRenderer3D.WorldRippleWrapMeters / FlowPhasePrimeA / FlowPhasePrimeB.
const float WATER_WRAP_PERIOD_M = 200.0;
const float WATER_INDEX = 1.333;
// Integrals over incident projected solid angle at n = 1.333 (dynamic-water-design.md).
const float WATER_MEAN_FRESNEL = 0.066405765;
const float WATER_MEAN_ENTRY_SECANT = 1.19303328;

// Two neighbouring half-second key times receive different phases of the same periodic maps.
uniform vec4 u_water_motion = vec4(0.0);

float water_hash21(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

// Periodic 2D value noise wrapping identically across the 200 m u_world_origin_mod_xz period.
float water_vnoise2(vec2 wp, float freq_per_m, vec2 offset) {
    float period = max(floor(freq_per_m * WATER_WRAP_PERIOD_M + 0.5), 1.0);
    vec2 p = wp * (period / WATER_WRAP_PERIOD_M) + offset;
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    vec2 i00 = mod(i, period);
    vec2 i10 = mod(i + vec2(1.0, 0.0), period);
    vec2 i01 = mod(i + vec2(0.0, 1.0), period);
    vec2 i11 = mod(i + vec2(1.0, 1.0), period);
    return mix(
        mix(water_hash21(i00), water_hash21(i10), u.x),
        mix(water_hash21(i01), water_hash21(i11), u.x),
        u.y);
}

vec2 water_phase(ivec2 key) {
    ivec2 period = ivec2(65521, 65519);
    return vec2((key * ivec2(24243, 12449)) % period) / vec2(period);
}

void water_advection(
        sampler2D normal_a_tex,
        sampler2D normal_b_tex,
        sampler2D foam_tex,
        vec2 wp, vec2 dwp_dx, vec2 dwp_dy,
        vec2 velocity, vec2 dvel_dx, vec2 dvel_dy,
        out vec2 normal_a, out vec2 normal_b,
        out vec4 foam, out vec4 foam_fine) {
    const float span_seconds = 0.5;
    float phase = u_water_motion.z;
    ivec2 key = ivec2(u_water_motion.xy);
    vec2 offset0 = water_phase(key);
    vec2 offset1 = water_phase(key + ivec2(1));
    float t0 = span_seconds * phase;
    float t1 = span_seconds * (1.0 - phase);
    vec2 pos0 = wp - velocity * t0;
    vec2 pos1 = wp + velocity * t1;
    vec2 dpos0_dx = dwp_dx - dvel_dx * t0;
    vec2 dpos0_dy = dwp_dy - dvel_dy * t0;
    vec2 dpos1_dx = dwp_dx + dvel_dx * t1;
    vec2 dpos1_dy = dwp_dy + dvel_dy * t1;
    float w1 = smoothstep(0.0, 1.0, phase);
    vec2 weight = normalize(vec2(1.0 - w1, w1));

    vec2 a0 = textureGrad(normal_a_tex, pos0 * 0.25 + offset0, dpos0_dx * 0.25, dpos0_dy * 0.25).xy * 2.0 - 1.0;
    vec2 a1 = textureGrad(normal_a_tex, pos1 * 0.25 + offset1, dpos1_dx * 0.25, dpos1_dy * 0.25).xy * 2.0 - 1.0;
    vec2 b0 = textureGrad(normal_b_tex, pos0 * 0.55 + offset0 + vec2(0.19, 0.41), dpos0_dx * 0.55, dpos0_dy * 0.55).xy * 2.0 - 1.0;
    vec2 b1 = textureGrad(normal_b_tex, pos1 * 0.55 + offset1 + vec2(0.19, 0.41), dpos1_dx * 0.55, dpos1_dy * 0.55).xy * 2.0 - 1.0;

    // Retain the stationary component when parcels travel less than the half-correlation distance of each slope map.
    vec2 travel = length(velocity) * span_seconds / vec2(0.1000545, 0.0209889);
    vec2 anchored = exp2(-travel * travel);
    vec2 transported = sqrt(vec2(1.0) - anchored * anchored);
    vec2 fixed_a = textureGrad(normal_a_tex, wp * 0.25 + vec2(0.5), dwp_dx * 0.25, dwp_dy * 0.25).xy * 2.0 - 1.0;
    vec2 fixed_b = textureGrad(normal_b_tex, wp * 0.55 + vec2(0.5), dwp_dx * 0.55, dwp_dy * 0.55).xy * 2.0 - 1.0;
    normal_a = fixed_a * anchored.x + (a0 * weight.x + a1 * weight.y) * transported.x;
    normal_b = fixed_b * anchored.y + (b0 * weight.x + b1 * weight.y) * transported.y;

    // Integer number of texture periods per 200 m origin wrap.
    mat2 fine = mat2(vec2(0.545, 0.410), vec2(-0.410, 0.545));
    vec4 c0 = textureGrad(foam_tex, pos0 * 0.36 + offset0, dpos0_dx * (0.36 * 1.6), dpos0_dy * (0.36 * 1.6));
    vec4 c1 = textureGrad(foam_tex, pos1 * 0.36 + offset1, dpos1_dx * (0.36 * 1.6), dpos1_dy * (0.36 * 1.6));
    vec4 f0 = textureGrad(foam_tex, fine * pos0 + offset0 + vec2(0.17, 0.53), fine * (dpos0_dx * 1.6), fine * (dpos0_dy * 1.6));
    vec4 f1 = textureGrad(foam_tex, fine * pos1 + offset1 + vec2(0.17, 0.53), fine * (dpos1_dx * 1.6), fine * (dpos1_dy * 1.6));
    // R = lace web, G = micro-bubbles, A = foam cloud breakup (B is unused).
    vec4 mean = vec4(0.32, 0.46, 0.0, 0.50);
    foam = clamp(mean + (c0 - mean) * weight.x + (c1 - mean) * weight.y, vec4(0.0), vec4(1.0));
    foam_fine = clamp(mean + (f0 - mean) * weight.x + (f1 - mean) * weight.y, vec4(0.0), vec4(1.0));
}

// Unpolarized light incident from air. Snell's law gives cos(theta_t).
float water_fresnel(float mu) {
    const float eta = WATER_INDEX;
    float mu_t = sqrt(1.0 - (1.0 - mu * mu) / (eta * eta));
    float rs = (mu - eta * mu_t) / (mu + eta * mu_t);
    float rp = (eta * mu - mu_t) / (eta * mu + mu_t);
    return 0.5 * (rs * rs + rp * rp);
}

// The scene copy contains illuminated opaque material and camera airlight.
// Entry transmits irradiance via the exact refracted solar secant (blended with hemispherical sky entry).
// Only radiance leaving liquid scales by 1/n^2.
vec3 water_transmitted_radiance(
    vec3 scene, vec3 bed_weight, vec3 volume, vec3 fog_color, float air_fog,
    vec3 extinction, float immersed_height, vec3 sun_dir, float sun_vis, out vec3 ice_background) {
    vec3 airlight = fog_color * air_fog;
    vec3 bed = max(scene - airlight, vec3(0.0)) * bed_weight;
    vec3 scattered = (1.0 - air_fog) * volume;
    ice_background = airlight + bed + scattered;
    if (immersed_height <= 0.0) return ice_background;
    float sun_mu = clamp(sun_dir.y, 0.0, 1.0);
    float sun_sin2 = max(1.0 - sun_mu * sun_mu, 0.0);
    float sun_cos_t = sqrt(max(1.0 - sun_sin2 / (WATER_INDEX * WATER_INDEX), 0.0001));
    vec3 sun_entry = (1.0 - water_fresnel(max(sun_mu, 0.02)))
                   * exp(-extinction * (immersed_height / sun_cos_t));
    vec3 sky_entry = (1.0 - WATER_MEAN_FRESNEL)
                   * exp(-extinction * (WATER_MEAN_ENTRY_SECANT * immersed_height));
    vec3 entry = mix(sky_entry, sun_entry, clamp(sun_vis, 0.0, 1.0) * 0.75);
    // Smoothly ramp 1/n^2 radiance scaling across millimeter depths to avoid double-darkening wet beds at shore.
    float inv_n2 = mix(1.0, 1.0 / (WATER_INDEX * WATER_INDEX), smoothstep(0.0, 0.08, immersed_height));
    return airlight + (bed * entry + scattered) * inv_n2;
}

void water_transmission_path(
    sampler2D depth_tex,
    float refraction_blend,
    vec2 uv, vec3 water_view, vec3 normal_view, vec3 geometric_normal_view,
    vec3 base_segment, bool base_is_far, mat4 proj, mat4 inv_proj,
    out vec2 sample_uv, out vec3 segment, out bool sample_is_far) {
    sample_uv = uv;
    segment = base_segment;
    sample_is_far = base_is_far;
    vec3 incident = normalize(water_view);
    if (dot(incident, normal_view) >= 0.0 || refraction_blend <= 0.0) return;
    vec3 ray = refract(incident, normal_view, 1.0 / WATER_INDEX);
    float cosine = -dot(ray, geometric_normal_view);
    float height = -dot(base_segment, geometric_normal_view);
    if (cosine <= 0.0 || height <= 0.0) return;
    float blend_clamped = clamp(refraction_blend, 0.0, 1.0);
    // Project to the local bed plane and refine once; revert cleanly to SCREEN_UV if any step hits above-water geometry.
    vec2 cur_uv = uv;
    vec3 cur_segment = base_segment;
    bool cur_is_far = base_is_far;
    bool valid = true;
    for (int i = 0; i < 2; i++) {
        vec4 clip = proj * vec4(water_view + ray * (height / cosine), 1.0);
        if (clip.w <= 0.0) { valid = false; break; }
        vec2 raw_offset = (clip.xy / clip.w * 0.5 + 0.5 - uv) * blend_clamped;
        float off_len = length(raw_offset);
        vec2 offset = off_len > 0.022 ? (raw_offset * (0.022 / off_len)) : raw_offset;
        vec2 room = mix(uv, vec2(1.0) - uv, step(vec2(0.0), offset));
        vec2 ratio = room / max(2.0 * abs(offset), vec2(1e-8));
        vec2 candidate = uv + offset * smoothstep(0.0, 1.0, min(ratio.x, ratio.y));
        if (any(lessThan(candidate, vec2(0.0))) || any(greaterThan(candidate, vec2(1.0)))) { valid = false; break; }
        bool cand_is_far;
        vec3 delta = reconstruct_scene_view_pos(depth_tex, candidate, inv_proj, cand_is_far) - water_view;
        height = -dot(delta, geometric_normal_view);
        if (delta.z >= -0.002 || height <= 0.002) { valid = false; break; }
        cur_uv = candidate;
        cur_segment = delta;
        cur_is_far = cand_is_far;
    }
    if (valid) {
        sample_uv = cur_uv;
        segment = cur_segment;
        sample_is_far = cur_is_far;
    }
}

// Guard against screen-mip bleeding from above-water snags/rocks/banks within +-2 px of the refracted UV.
bool water_refraction_has_fg_occluder(
    sampler2D depth_tex, vec2 sample_uv, float water_view_d,
    mat4 inv_proj, vec2 viewport_size) {
    vec2 px2 = vec2(2.0) / max(viewport_size, vec2(1.0));
    bool n_far;
    float d_l = sample_scene_view_depth_m(depth_tex, clamp(sample_uv + vec2(-px2.x, 0.0), vec2(0.001), vec2(0.999)), inv_proj, n_far);
    if (!n_far && d_l < water_view_d) return true;
    float d_r = sample_scene_view_depth_m(depth_tex, clamp(sample_uv + vec2( px2.x, 0.0), vec2(0.001), vec2(0.999)), inv_proj, n_far);
    if (!n_far && d_r < water_view_d) return true;
    float d_u = sample_scene_view_depth_m(depth_tex, clamp(sample_uv + vec2(0.0, -px2.y), vec2(0.001), vec2(0.999)), inv_proj, n_far);
    if (!n_far && d_u < water_view_d) return true;
    float d_d = sample_scene_view_depth_m(depth_tex, clamp(sample_uv + vec2(0.0,  px2.y), vec2(0.001), vec2(0.999)), inv_proj, n_far);
    if (!n_far && d_d < water_view_d) return true;
    return false;
}

// Compute vertical water depth above the refracted bed point, projected onto the local sloped water plane.
float water_immersed_height_m(
    vec3 view_dir_w, vec3 bed_segment, bool bed_is_far,
    vec3 geom_world_nrm, mat4 inv_view_mat) {
    if (view_dir_w.y >= 0.0 || bed_segment.z >= 0.0 || bed_is_far) {
        return 0.0;
    }
    vec3 bed_delta_w = (inv_view_mat * vec4(bed_segment, 0.0)).xyz;
    float surf_dy = -(geom_world_nrm.x * bed_delta_w.x + geom_world_nrm.z * bed_delta_w.z)
                  / max(geom_world_nrm.y, 0.2);
    return max(0.0, surf_dy - bed_delta_w.y);
}

// Shared Beer-Lambert snowmelt absorption spectrum, shifting warmer/turbid with suspended silt.
vec3 water_extinction(float silt_t) {
    return mix(vec3(0.40, 0.16, 0.11), vec3(0.75, 0.52, 0.40), silt_t);
}

// Dual-layer projected refracted water caustics via 4-tap wave-slope divergence using textureLod
// (post-discard safe, integer-periodic across WATER_WRAP_PERIOD_M = 200 m).
vec3 eval_water_caustics(
    sampler2D normal_a_tex,
    sampler2D normal_b_tex,
    vec2 wp,
    vec3 bed_segment,
    bool bed_is_far,
    mat4 inv_view_mat,
    float immersed_height,
    float optical_depth,
    float silt_t,
    float fresnel,
    float foam_mask,
    float surface_support,
    float cam_dist,
    float water_px_m,
    vec3 screen_col,
    vec3 fog_color,
    float fog_f,
    vec3 sun_dir,
    float sun_vis,
    vec3 sun_color) {
    if (bed_is_far || immersed_height <= 0.001 || sun_vis <= 0.005 || surface_support <= 0.01 || cam_dist >= 68.0) {
        return vec3(0.0);
    }
    float sun_mu = clamp(sun_dir.y, 0.0, 1.0);
    float sun_elev_gate = smoothstep(0.04, 0.22, sun_mu);
    if (sun_elev_gate <= 0.001) {
        return vec3(0.0);
    }
    float sun_sin2 = max(1.0 - sun_mu * sun_mu, 0.0);
    float sun_cos_t = sqrt(max(1.0 - sun_sin2 / (WATER_INDEX * WATER_INDEX), 0.0001));
    vec3 bed_delta_w = (inv_view_mat * vec4(bed_segment, 0.0)).xyz;
    vec2 bed_wp_xz = wp + bed_delta_w.xz;
    vec2 caust_xz = bed_wp_xz + (sun_dir.xz / (WATER_INDEX * max(sun_cos_t, 0.25))) * immersed_height;

    float wrap_t = u_water_motion.w * (0.15 / TAU);
    vec2 uv_a = caust_xz * 0.25 + vec2(2.0, 1.0) * wrap_t;
    vec2 uv_b = caust_xz * 0.55 + vec2(-2.0, 3.0) * wrap_t + vec2(0.19, 0.41);
    float caust_lod = clamp(log2(max(water_px_m * 3.5, 1.0)), 0.0, 4.0);

    const float eps_a = 0.018;
    float div_a = (textureLod(normal_a_tex, uv_a + vec2( eps_a, 0.0), caust_lod).x
                 - textureLod(normal_a_tex, uv_a - vec2( eps_a, 0.0), caust_lod).x)
                + (textureLod(normal_a_tex, uv_a + vec2(0.0,  eps_a), caust_lod).y
                 - textureLod(normal_a_tex, uv_a - vec2(0.0,  eps_a), caust_lod).y);

    const float eps_b = 0.022;
    float div_b = (textureLod(normal_b_tex, uv_b + vec2( eps_b, 0.0), caust_lod).x
                 - textureLod(normal_b_tex, uv_b - vec2( eps_b, 0.0), caust_lod).x)
                + (textureLod(normal_b_tex, uv_b + vec2(0.0,  eps_b), caust_lod).y
                 - textureLod(normal_b_tex, uv_b - vec2(0.0,  eps_b), caust_lod).y);

    float caust_web = pow(smoothstep(0.04, 0.55, clamp(div_a * 0.62 + div_b * 0.55, 0.0, 1.5)), 1.65);
    vec3 extinction = water_extinction(silt_t);
    vec3 beer = exp(-extinction * (optical_depth + immersed_height / sun_cos_t));
    float depth_env = smoothstep(0.0, 0.06, immersed_height) * exp(-immersed_height * 1.15);
    float dist_env = 1.0 - smoothstep(28.0, 68.0, cam_dist);
    vec3 bed_refl = max(screen_col - fog_color * fog_f, vec3(0.02));
    vec3 bed_scale = mix(vec3(0.16), min(bed_refl, vec3(0.55)), 0.72);
    return sun_color * beer * bed_scale * (caust_web * 0.85 * depth_env * dist_env * sun_vis * sun_elev_gate
        * (1.0 - fresnel) * (1.0 - foam_mask) * (1.0 - fog_f) * surface_support);
}

// Shared Beer-Lambert liquid transmission, reflection compositing (single fog pass on sky, no double-fog on SSR),
// Toksvig-filtered GGX sun specular, and aerated froth shading.
void eval_water_optical_shading(
    vec3 screen_col,
    float frag_depth,
    float base_thickness,
    float optical_depth,
    float immersed_height,
    bool bed_is_far,
    float silt_t,
    float aeration_mask,
    float foam_mask,
    float froude,
    float surface_support,
    float ripple_aa_var,
    float fresnel,
    vec3 world_nrm,
    vec3 view_dir_w,
    vec3 sun_dir,
    float sun_vis,
    vec3 sun_color,
    vec3 sky_horizon,
    vec3 sky_zenith,
    vec3 fog_color,
    float fog_f,
    vec3 ssr_col,
    float ssr_hit,
    out vec3 out_ice_background,
    out vec3 out_col,
    out vec3 out_direct_radiance) {
    vec3 extinction = water_extinction(silt_t);
    vec3 transmittance = exp(-optical_depth * extinction);
    float day_scatter = clamp(0.18 + 0.82 * max(sun_dir.y, 0.0) * 1.35, 0.14, 1.0);
    vec3 water_scatter = vec3(0.013, 0.036, 0.042) * day_scatter;
    float aer_depth_w = smoothstep(0.015, 0.08, optical_depth);
    float aer_vis = mix(0.42, 1.0, clamp(sun_vis, 0.0, 1.0));
    vec3 aerated_subsurface = vec3(0.08, 0.095, 0.105) * day_scatter * aer_depth_w * aer_vis;
    float eff_aeration = aeration_mask * aer_depth_w;
    water_scatter = mix(water_scatter, aerated_subsurface, eff_aeration * 0.82);
    float bubble_mix = eff_aeration * 0.58;
    vec3 volume = mix(water_scatter * (1.0 - transmittance), aerated_subsurface, bubble_mix);
    vec3 refracted_col = water_transmitted_radiance(
        screen_col, transmittance * (1.0 - bubble_mix), volume, fog_color, fog_f,
        extinction, immersed_height, sun_dir, sun_vis, out_ice_background);

    vec3 refl_w = reflect(view_dir_w, world_nrm);
    vec3 sky_refl = mix(sky_horizon, sky_zenith, pow(max(refl_w.y, 0.0), 0.55));
    sky_refl *= mix(0.85, 1.0, smoothstep(-0.08, 0.10, refl_w.y));
    sky_refl = mix(mix(sky_horizon, sky_zenith, 2.0 / 2.55), sky_refl, surface_support);
    // Apply aerial fog to sky reflection BEFORE mixing already-fogged screen-space reflections.
    vec3 fogged_sky_refl = mix(sky_refl, fog_color, fog_f);
    vec3 refl_col = mix(fogged_sky_refl, ssr_col, clamp(ssr_hit, 0.0, 1.0));
    float meniscus_depth = bed_is_far ? frag_depth : min(frag_depth, immersed_height);
    float shore_refl_damp = smoothstep(0.004, 0.045, meniscus_depth);
    vec3 water_col = mix(refracted_col, refl_col, fresnel * shore_refl_damp);

    // Analytical GGX sun specular sparkle with Toksvig sub-pixel ripple variance filtering.
    float ndv = clamp(dot(world_nrm, -view_dir_w), 0.0, 1.0);
    float ndl = max(dot(world_nrm, sun_dir), 0.0);
    vec3 half_raw = sun_dir - view_dir_w;
    float half_len2 = dot(half_raw, half_raw);
    vec3 half_w = half_len2 > 1e-6 ? (half_raw * inversesqrt(half_len2)) : world_nrm;
    float ndh = max(dot(world_nrm, half_w), 0.0);
    float base_rough = mix(1.0, mix(0.042, 0.16, clamp(froude / 1.35, 0.0, 1.0)), surface_support);
    float rough = sqrt(clamp(base_rough * base_rough + ripple_aa_var * surface_support, 0.001764, 0.90));
    float a = rough * rough;
    float a2 = a * a;
    float ggx_denom = ndh * ndh * (a2 - 1.0) + 1.0;
    float ggx_d = a2 / max(PI * ggx_denom * ggx_denom, 1e-5);
    float vdh = max(dot(-view_dir_w, half_w), 0.0);
    float spec_f = water_fresnel(vdh);
    float k_g = (rough + 1.0) * (rough + 1.0) * 0.125;
    float g_v = ndv / max(ndv * (1.0 - k_g) + k_g, 1e-4);
    float g_l = ndl / max(ndl * (1.0 - k_g) + k_g, 1e-4);
    float ggx_spec = (ggx_d * spec_f * g_v * g_l) / max(4.0 * ndv * ndl, 1e-4);
    vec3 reflected_sun = sun_color * min(ggx_spec * ndl, 5.0) * sun_vis * (1.0 - foam_mask * 0.85) * (1.0 - fog_f);

    // Natural creek froth streaks shaded with sun + sky + fog.
    vec3 aerated_tint = vec3(0.56, 0.66, 0.70);
    vec3 whitewater_col = vec3(0.90, 0.93, 0.95);
    vec3 foam_col = mix(aerated_tint, whitewater_col, smoothstep(0.16, 0.52, foam_mask));
    vec3 foam_lit = mix(foam_col * sky_horizon * 0.54, fog_color, fog_f);
    vec3 foam_sun = foam_col * sun_color * (0.32 + 0.68 * ndl) * sun_vis * (1.0 - fog_f);

    out_direct_radiance = mix(reflected_sun, foam_sun, foam_mask);
    out_col = mix(water_col, foam_lit, foam_mask);
}

// Shared river/lake surface-ice shading (thin transparent window ice -> thick frosted shelf ice) with single fog pass.
void apply_water_ice_cover(
    vec2 wp,
    float ice_glaze,
    float ice_frost,
    float ice_solid_t,
    float frag_depth,
    float frag_edge,
    float cam_dist,
    vec3 geom_world_nrm,
    vec3 view_dir_w,
    vec3 sun_dir,
    float sun_vis,
    vec3 sun_color,
    vec3 sky_horizon,
    vec3 sky_zenith,
    vec3 fog_color,
    float fog_f,
    vec3 ice_background,
    inout vec3 final_col,
    inout vec3 direct_radiance) {
    if (ice_glaze <= 0.002) {
        return;
    }

    float crack_warp = water_vnoise2(wp, 1.4, vec2(0.0)) * 0.8;
    float crack_n1 = 1.0 - abs(water_vnoise2(wp, 3.1, vec2(crack_warp)) * 2.0 - 1.0);
    float crack_n2 = 1.0 - abs(water_vnoise2(wp, 7.4, vec2(3.7, 1.9)) * 2.0 - 1.0);
    float ice_cracks = clamp(smoothstep(0.86, 0.98, crack_n1) * 0.65 + smoothstep(0.88, 0.99, crack_n2) * 0.45, 0.0, 1.0);

    float bubble_n = water_vnoise2(wp, 4.6, vec2(0.0)) * 0.55 + water_vnoise2(wp, 11.2, vec2(0.0)) * 0.45;
    float cryst_grain_raw = water_vnoise2(wp, 22.0, vec2(4.1, 9.3)) * 0.55 + water_vnoise2(wp, 54.0, vec2(11.7, 2.5)) * 0.45;
    float cryst_grain = mix(0.5, cryst_grain_raw, 1.0 - smoothstep(10.0, 38.0, cam_dist));
    float crust_drift = water_vnoise2(wp, 3.4, vec2(1.9, 6.2)) * 0.60 + bubble_n * 0.40;
    float bank_frost = (1.0 - smoothstep(0.05, 0.32, frag_depth)) * smoothstep(0.32, 0.78, bubble_n) * 0.12;

    vec3 ice_nrm_jit = vec3(
        (water_vnoise2(wp, 6.5, vec2(1.3, 4.7)) - 0.5) * 0.14 + (cryst_grain - 0.5) * 0.10 + ice_cracks * 0.12,
        0.0,
        (water_vnoise2(wp, 6.5, vec2(8.1, 2.9)) - 0.5) * 0.14 - (cryst_grain - 0.5) * 0.10 - ice_cracks * 0.12);
    vec3 ice_nrm = normalize(geom_world_nrm + ice_nrm_jit);
    float ndv_ice = clamp(dot(ice_nrm, -view_dir_w), 0.0, 1.0);
    float ndl_ice = max(dot(ice_nrm, sun_dir), 0.0);
    float fresnel_ice = 0.025 + 0.975 * pow(1.0 - ndv_ice, 5.0);

    // Keep sky reflection unfogged here so aerial fog is applied exactly once on ice_shaded.
    vec3 refl_ice_w = reflect(view_dir_w, ice_nrm);
    vec3 sky_ice_refl = mix(sky_horizon, sky_zenith, pow(max(refl_ice_w.y, 0.0), 0.55));

    float rough_ice = mix(0.08, mix(0.22, 0.38, cryst_grain * 0.6 + bubble_n * 0.4), ice_frost);
    float a_ice = rough_ice * rough_ice;
    float a2_ice = a_ice * a_ice;
    vec3 half_ice_raw = sun_dir - view_dir_w;
    float half_ice_len2 = dot(half_ice_raw, half_ice_raw);
    vec3 half_ice = half_ice_len2 > 1e-6 ? (half_ice_raw * inversesqrt(half_ice_len2)) : ice_nrm;
    float ndh_ice = max(dot(ice_nrm, half_ice), 0.0);
    float ggx_d_i = a2_ice / max(PI * pow(ndh_ice * ndh_ice * (a2_ice - 1.0) + 1.0, 2.0), 1e-5);
    float vdh_i = max(dot(-view_dir_w, half_ice), 0.0);
    float spec_f_i = 0.025 + 0.975 * pow(1.0 - vdh_i, 5.0);
    float k_gi = (rough_ice + 1.0) * (rough_ice + 1.0) * 0.125;
    float g_vi = ndv_ice / max(ndv_ice * (1.0 - k_gi) + k_gi, 1e-4);
    float g_li = ndl_ice / max(ndl_ice * (1.0 - k_gi) + k_gi, 1e-4);
    float spec_ice = (ggx_d_i * spec_f_i * g_vi * g_li) / max(4.0 * ndv_ice * ndl_ice, 1e-4);

    float pool_edge = smoothstep(0.04, 0.35, frag_edge) * smoothstep(0.02, 0.18, frag_depth);
    float edge_dark_pool = (1.0 - smoothstep(0.18, 0.62, frag_edge)) * (1.0 - ice_frost * 0.55);
    vec3 dark_pool_col = mix(ice_background, vec3(0.05, 0.09, 0.13), 0.45);
    vec3 window_ice_col = mix(vec3(0.09, 0.15, 0.21), vec3(0.36, 0.46, 0.55), ice_cracks * 0.55);
    vec3 frost_ice_col = mix(vec3(0.46, 0.54, 0.62), vec3(0.68, 0.74, 0.80), clamp(crust_drift * 0.55 + bank_frost + ice_cracks * 0.20, 0.0, 1.0))
                       * (0.86 + 0.28 * cryst_grain);
    vec3 ice_albedo = mix(window_ice_col, frost_ice_col, ice_frost);
    ice_albedo = mix(ice_albedo, dark_pool_col, edge_dark_pool * 0.48);
    ice_albedo = mix(ice_background * 0.88, ice_albedo, mix(0.55, 0.95, ice_solid_t));

    float ice_sun_atten = sun_vis * 0.65 * mix(0.75, 1.0, pool_edge);
    float ice_refl_w = fresnel_ice * mix(0.68, 0.28, ice_frost);
    vec3 ice_light = (sky_horizon * 0.38 + sky_zenith * 0.16) * (0.88 + 0.24 * cryst_grain);
    vec3 ice_shaded = mix(ice_albedo * ice_light, sky_ice_refl, ice_refl_w);
    vec3 ice_sun = ice_albedo * sun_color * (0.24 + 0.76 * ndl_ice) * ice_sun_atten
        * (0.88 + 0.24 * cryst_grain) * (1.0 - ice_refl_w)
        + sun_color * min(spec_ice * ndl_ice, 4.5) * ice_sun_atten * mix(1.0, 0.45, ice_frost);
    ice_shaded = mix(ice_shaded, fog_color, fog_f);

    float glaze_blend = ice_glaze * mix(0.18, 0.42, ice_glaze);
    float frost_cap = mix(0.58, 0.92, ice_solid_t);
    float ice_blend = mix(glaze_blend, frost_cap, ice_frost * mix(0.84, 1.0, crust_drift));
    direct_radiance = mix(direct_radiance, ice_sun * (1.0 - fog_f), ice_blend);
    final_col = mix(final_col, ice_shaded, ice_blend);
}
