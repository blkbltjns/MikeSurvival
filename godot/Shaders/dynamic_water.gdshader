shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded, fog_disabled;

#include "res://Shaders/rockies_lighting.gdshaderinc"

uniform sampler2D depth_tex : hint_depth_texture, repeat_disable, filter_nearest;
uniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_water_normal_a : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_water_normal_b : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_foam_caustics : filter_linear_mipmap_anisotropic, repeat_enable;
// A and C hold one independent affine stage/depth trace per control.
// B retains the 0.25 m Froude, turbulence and surface-ice grid.
uniform sampler2D u_block_tex_a : filter_nearest, repeat_disable;
uniform sampler2D u_block_tex_c : filter_nearest, repeat_disable;
uniform sampler2D u_block_tex_b : filter_linear, repeat_disable;

uniform vec2 u_world_origin_mod_xz = vec2(0.0, 0.0);
uniform float u_normal_scale = 0.22;
uniform float u_refract_strength = 0.036;
uniform float u_caustic_strength = 0.88;
uniform float u_ssr_strength = 1.0;
uniform vec3 u_sun_dir = vec3(0.452, 0.723, 0.522);
uniform vec3 u_sun_color = vec3(1.15, 1.08, 0.96);
uniform vec3 u_sky_zenith = vec3(0.16, 0.36, 0.68);
uniform vec3 u_sky_horizon = vec3(0.55, 0.70, 0.84);
uniform vec3 u_fog_color = vec3(0.52, 0.66, 0.82);
uniform float u_fog_density = 0.00028;

varying vec3 v_world_pos;
varying vec2 v_tex_uv;
varying float v_wake_slope;
varying vec2 v_support;
varying vec3 v_world_nrm;

float hash21_w(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float vnoise2_w(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(hash21_w(i), hash21_w(i + vec2(1.0, 0.0)), u.x),
        mix(hash21_w(i + vec2(0.0, 1.0)), hash21_w(i + vec2(1.0, 1.0)), u.x),
        u.y);
}

#include "res://Shaders/water_optics.gdshaderinc"


float plane_value(vec3 plane, vec2 offset) {
    return plane.x + dot(plane.yz, offset);
}

// Signed depths from the current control only. An adjacent film cannot seed
// a puddle in this cell by filtering depth across a step in the bank.
varying vec2 v_depths;
varying vec2 v_flow;

vec3 face_flow(ivec2 ij, vec2 offset) {
    vec4 stage = texelFetch(u_block_tex_a, ij, 0);
    vec4 depth = texelFetch(u_block_tex_c, ij, 0);
    return vec3(stage.w, depth.w, plane_value(depth.xyz, offset));
}

void vertex() {
    ivec2 ij = ivec2(round(abs(UV2)));
    vec4 stage = texelFetch(u_block_tex_a, ij, 0);
    vec4 depth = texelFetch(u_block_tex_c, ij, 0);
    vec2 vel = vec2(stage.w, depth.w);
    vec2 offset = UV - 0.5;
    bool strip = UV2.x < 0.0 || UV2.y < 0.0;
    if (strip) {
        vec2 axis = UV2.x < 0.0 ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
        vec2 tangent = axis.yx;
        ivec2 neighbor = ij + ivec2(axis);
        vec4 other = texelFetch(u_block_tex_a, neighbor, 0);
        vec4 other_depth = texelFetch(u_block_tex_c, neighbor, 0);
        vec2 start = (axis - tangent) * 0.5;
        float change = dot(stage.yz - other.yz, tangent);
        float delta = (stage.x - other.x) + dot(stage.yz, start) - dot(other.yz, start - axis);
        bool crosses = delta * (delta + change) < 0.0;
        bool split = crosses && UV.x == 0.5;
        float along = split ? -delta / change : UV.x;
        offset = start + along * tangent;
        float a = plane_value(stage.xyz, offset);
        float b = split ? a : plane_value(other.xyz, offset - axis);
        v_depths = vec2(plane_value(depth.xyz, offset), plane_value(other_depth.xyz, offset - axis));
        VERTEX.y = mix(min(a, b), max(a, b), UV.y);
        VERTEX.xz = (vec2(ij) - 0.5 + offset) * 0.5;
        v_flow = 0.5 * (vel + vec2(other.w, other_depth.w));
        // The strip faces the observer on either bank. Use a single axis
        // throughout a face, including a possible zero-area head crossing.
        vec3 to_eye = CAMERA_POSITION_WORLD - (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
        NORMAL = vec3(axis.x, 0.0, axis.y) * (dot(to_eye.xz, axis) < 0.0 ? -1.0 : 1.0);
        v_wake_slope = 0.0;
        v_support = vec2(0.0);
    } else {
        VERTEX.y = plane_value(stage.xyz, offset);
        NORMAL = normalize(vec3(-2.0 * stage.y, 1.0, -2.0 * stage.z));
        float d = plane_value(depth.xyz, offset);
        v_depths = vec2(d);
        v_support = vec2(1.0);
        // Evaluate the four neighboring traces at this same corner. Only wet
        // contributions reach normal-map advection or the one-sided strain.
        vec2 dir = sign(offset);
        ivec2 sx = ivec2(int(dir.x), 0);
        ivec2 sz = ivec2(0, int(dir.y));
        vec3 x = face_flow(ij + sx, offset - vec2(sx));
        vec3 z = face_flow(ij + sz, offset - vec2(sz));
        vec3 xz = face_flow(ij + sx + sz, -offset);
        vec4 weights = max(vec4(d, x.z, z.z, xz.z), vec4(0.0));
        float total = dot(weights, vec4(1.0));
        v_flow = total > 0.0 ? (vel * weights.x + x.xy * weights.y + z.xy * weights.z + xz.xy * weights.w) / total : vel;
        vec2 dvdx = x.z > 0.0 ? (x.xy - vel) * (2.0 * dir.x) : vec2(0.0);
        vec2 dvdz = z.z > 0.0 ? (z.xy - vel) * (2.0 * dir.y) : vec2(0.0);
        float shear = dvdx.y + dvdz.x;
        float strain = sqrt(2.0 * (dvdx.x * dvdx.x + dvdz.y * dvdz.y) + shear * shear);
        v_wake_slope = d > 0.0 ? 0.4 * min(d, 0.25) * strain / sqrt(9.80665 * d) : 0.0;
    }
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_tex_uv = (VERTEX.xz * 4.0 + 1.5) / 67.0;
    v_world_nrm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
    // Top facets carry the same depth in both components. A vertical join
    // survives only on the interval covered by both adjacent wet traces.
    float frag_depth = min(v_depths.x, v_depths.y);
    if (frag_depth <= 0.0) {
        discard;
    }
    // World-continuous coordinates modulo 200 m so ripples and edge grain never pop on origin rebases.
    vec2 wp = v_world_pos.xz + u_world_origin_mod_xz;
    vec2 ice_warp_m = vec2(
        vnoise2_w(wp * 1.6 + vec2(3.1, 7.4)) - 0.5,
        vnoise2_w(wp * 1.6 + vec2(9.2, 2.7)) - 0.5) * 0.24
      + vec2(
        vnoise2_w(wp * 4.2 + vec2(5.7, 1.3)) - 0.5,
        vnoise2_w(wp * 4.2 + vec2(2.4, 8.6)) - 0.5) * 0.10;
    // Maximum warp is 0.17 m per axis, within the 0.25 m halo.
    vec2 ice_uv = v_tex_uv + ice_warp_m / 16.75;

    vec4 fragB = texture(u_block_tex_b, v_tex_uv);
    vec4 fragB_ice = texture(u_block_tex_b, ice_uv);
    vec2 vel = v_flow;
    float frag_froude = max(fragB.r, 0.0);
    float frag_turb = clamp(fragB.g, 0.0, 1.0);
    float frag_edge = smoothstep(0.004, 0.045, frag_depth);
    float frag_ice = max(fragB_ice.a, 0.0);

    float shore_alpha = smoothstep(0.0, 0.004, frag_depth);
    float depth_fade = frag_edge;

    // Break up thin ice rims organically with crystalline fracture/scallop noise (+-0.008 m).
    float ice_scallop = (vnoise2_w(wp * 2.2) * 0.55 + vnoise2_w(wp * 5.8) * 0.30 + vnoise2_w(wp * 13.5) * 0.15 - 0.5) * 0.016;
    float ice_eff = max(frag_ice + (frag_ice > 0.002 ? ice_scallop : 0.0), 0.0);
    float ice_glaze = smoothstep(0.006, 0.035, ice_eff);
    float ice_frost = smoothstep(0.085, 0.220, ice_eff);

    float depth_m = frag_depth;
    float speed_mps = length(vel);
    float froude = frag_froude;
    float turb = frag_turb;

    vec3 geom_world_nrm = normalize(v_world_nrm);
    float cam_d = length(v_world_pos - CAMERA_POSITION_WORLD);
    float dist_fade = mix(1.0, 0.42, smoothstep(32.0, 160.0, cam_d));

    // Dual-phase velocity-advected normal & foam sampling.
    float cyc = 0.44;
    float p0 = fract(TIME * cyc);
    float p1 = fract(TIME * cyc + 0.5);
    float b = abs(2.0 * p0 - 1.0);
    float w0 = 1.0 - b;
    float w1 = b;
    float wnorm = inversesqrt(max(w0 * w0 + w1 * w1, 1e-4));

    vec2 adv_vel = vel * 0.85;
    float calm_drift = 1.0 - smoothstep(0.0, 0.08, speed_mps);
    vec2 drift_a = vec2(TIME * 0.028, TIME * 0.017) * calm_drift;
    vec2 drift_b = vec2(-TIME * 0.036, TIME * 0.026) * calm_drift;

    vec2 uv_a0 = wp * 0.25 - adv_vel * (p0 / cyc * 0.25) + drift_a;
    vec2 uv_a1 = wp * 0.25 - adv_vel * (p1 / cyc * 0.25) + drift_a + vec2(0.37, 0.19);
    vec2 uv_b0 = wp * 0.55 - adv_vel * (p0 / cyc * 0.55 * 1.15) + drift_b + vec2(0.19, 0.41);
    vec2 uv_b1 = wp * 0.55 - adv_vel * (p1 / cyc * 0.55 * 1.15) + drift_b + vec2(0.61, 0.23);

    vec2 na0 = texture(u_water_normal_a, uv_a0).xy * 2.0 - 1.0;
    vec2 na1 = texture(u_water_normal_a, uv_a1).xy * 2.0 - 1.0;
    vec2 nb0 = texture(u_water_normal_b, uv_b0).xy * 2.0 - 1.0;
    vec2 nb1 = texture(u_water_normal_b, uv_b1).xy * 2.0 - 1.0;
    vec2 na = (na0 * w0 + na1 * w1) * wnorm;
    vec2 nb = (nb0 * w0 + nb1 * w1) * wnorm;

    float rapid_gain = 1.0 + clamp(froude * 0.55 + turb * 0.45, 0.0, 1.35);
    vec2 wave_nrm_xy = (na * 0.62 + nb * 0.46) * rapid_gain;
    float nrm_strength = u_normal_scale * mix(0.65, 1.35, clamp(froude / 1.35 + turb * 0.3, 0.0, 1.0)) * dist_fade;
    nrm_strength = length(vec2(nrm_strength, v_wake_slope * dist_fade));
    vec3 nrm_perturb = vec3(wave_nrm_xy.x, 0.0, wave_nrm_xy.y) * nrm_strength;
    vec3 world_nrm = normalize(geom_world_nrm + nrm_perturb);
    world_nrm.y = max(world_nrm.y, 0.28);
    world_nrm = normalize(world_nrm);
    vec3 view_nrm = normalize((VIEW_MATRIX * vec4(world_nrm, 0.0)).xyz);

    vec3 base_segment = water_scene_position(SCREEN_UV, INV_PROJECTION_MATRIX) - VERTEX;
    float base_thickness = base_segment.z < 0.0 ? length(base_segment) : 0.0;

    // Dual-phase flow-map foam advection in unrotated world space (zero global-origin UV rotation -> zero concentric bullseye rings!).
    vec2 f_uv0 = wp * 0.36 - adv_vel * (p0 / cyc * 0.36);
    vec2 f_uv1 = wp * 0.36 - adv_vel * (p1 / cyc * 0.36) + vec2(0.43, 0.29);
    vec4 fc0 = texture(u_foam_caustics, f_uv0);
    vec4 fc1 = texture(u_foam_caustics, f_uv1);
    vec2 wp_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80)) * (wp * 0.68);
    vec2 vel_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80)) * (adv_vel * 0.68 * 1.15);
    vec4 fc_fine0 = texture(u_foam_caustics, wp_rot - vel_rot * (p0 / cyc) + vec2(0.17, 0.53));
    vec4 fc_fine1 = texture(u_foam_caustics, wp_rot - vel_rot * (p1 / cyc) + vec2(0.60, 0.82));
    vec4 fc_mean = vec4(0.32, 0.46, 0.18, 0.50);
    vec4 fc = clamp(fc_mean + ((fc0 - fc_mean) * w0 + (fc1 - fc_mean) * w1) * wnorm, vec4(0.0), vec4(1.0));
    vec4 fc_fine = clamp(fc_mean + ((fc_fine0 - fc_mean) * w0 + (fc_fine1 - fc_mean) * w1) * wnorm, vec4(0.0), vec4(1.0));
    float lace_web = clamp(fc.r * 0.62 + fc_fine.r * 0.38, 0.0, 1.0);
    float micro_bubbles = clamp(fc.g * 0.52 + fc_fine.g * 0.48, 0.0, 1.0);
    float cloud_breakup = fc.a;
    float froth_pat = lace_web * 0.52 + micro_bubbles * 0.20 + cloud_breakup * 0.38;

    float riffle_foam = smoothstep(0.68, 1.20, froude) * smoothstep(0.42, 0.90, froth_pat) * 0.34;
    float rapid_foam = smoothstep(0.92, 1.50, froude) * smoothstep(0.36, 0.84, froth_pat + 0.06 * lace_web) * 0.72;
    float turb_foam = smoothstep(0.38, 0.92, turb) * smoothstep(0.36, 0.86, froth_pat) * 0.56;
    float foam_raw = max(max(riffle_foam, rapid_foam), turb_foam);
    float foam_depth_gate = smoothstep(0.065, 0.16, frag_depth) * smoothstep(0.36, 0.82, frag_edge);
    float foam_mask = clamp(foam_raw * foam_depth_gate, 0.0, 0.66) * (1.0 - smoothstep(0.015, 0.055, ice_eff));
    float aeration_mask = clamp(
        (smoothstep(0.22, 0.78, turb) * 0.72 + smoothstep(0.58, 1.25, froude) * (0.45 + 0.55 * cloud_breakup) * 0.55) * foam_depth_gate,
        0.0, 0.80);

    vec2 refracted_uv;
    vec3 bed_segment;
    water_transmission_path(SCREEN_UV, VERTEX, view_nrm,
        (VIEW_MATRIX * vec4(geom_world_nrm, 0.0)).xyz,
        base_segment, PROJECTION_MATRIX, INV_PROJECTION_MATRIX, refracted_uv, bed_segment);
    float optical_depth = length(bed_segment);
    float silt_t = clamp(speed_mps * 0.16 + clamp(froude - 0.45, 0.0, 1.0) * 0.16, 0.0, 0.45);
    vec3 screen_col = textureLod(screen_tex, refracted_uv, clamp(optical_depth * 0.28 + silt_t * 1.1, 0.0, 2.0)).rgb;

    vec3 view_dir_w = normalize(v_world_pos - CAMERA_POSITION_WORLD);
    vec3 sun_dir = normalize(u_sun_dir);
    float cloud_sh = sample_rockies_cloud_shadow(v_world_pos);
    float sun_vis = smoothstep(-0.02, 0.08, sun_dir.y) * cloud_sh;

    // Projected underwater sunlight caustics anchored to riverbed cobbles.
    vec3 caustic_add = vec3(0.0);
    if (optical_depth > 0.02 && optical_depth < 2.2 && foam_mask < 0.85 && sun_vis > 0.01) {
        vec3 bed_off = (INV_VIEW_MATRIX * vec4(bed_segment, 0.0)).xyz;
        float c_env = smoothstep(0.03, 0.16, optical_depth) * (1.0 - smoothstep(0.75, 2.05, optical_depth));
        vec2 bed_xz = wp + bed_off.xz;
        vec2 c_uv1 = bed_xz * 0.40 - adv_vel * (p0 / cyc * 0.40) + vec2(TIME * 0.024, -TIME * 0.018);
        vec2 c_uv2 = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80)) * (bed_xz * 0.55) - adv_vel * (p1 / cyc * 0.55) + vec2(-TIME * 0.022, TIME * 0.031);
        float c1 = texture(u_foam_caustics, c_uv1).b;
        float c2 = texture(u_foam_caustics, c_uv2).b;
        float c_web = clamp((c1 + c2) * 0.58 + min(c1, c2) * 1.35, 0.0, 1.35);
        vec3 caustic_tint = vec3(0.96, 1.06, 0.98) * clamp(u_sun_color, vec3(0.0), vec3(1.25)) * sun_vis;
        caustic_add = v_support.x * screen_col * caustic_tint * c_web * c_env * (1.0 - foam_mask) * u_caustic_strength;
    }

    // Beer-Lambert optical absorption, alpine teal scatter & subsurface aeration.
    float fog_f = clamp(1.0 - exp(-cam_d * u_fog_density), 0.0, 1.0);
    vec3 extinction = mix(vec3(0.62, 0.24, 0.18), vec3(0.75, 0.42, 0.34), silt_t);
    vec3 transmittance = exp(-optical_depth * extinction);
    float day_scatter = clamp(0.18 + 0.82 * max(sun_dir.y, 0.0) * 1.35, 0.14, 1.0);
    vec3 water_scatter = mix(vec3(0.014, 0.048, 0.058), vec3(0.026, 0.062, 0.066), silt_t) * day_scatter;
    vec3 aerated_subsurface = vec3(0.14, 0.34, 0.38) * day_scatter;
    water_scatter = mix(water_scatter, aerated_subsurface, aeration_mask * 0.75);
    vec3 fogged_scatter = mix(water_scatter, u_fog_color, fog_f);
    vec3 refracted_col = (screen_col + caustic_add * (1.0 - fog_f)) * transmittance + fogged_scatter * (1.0 - transmittance);
    refracted_col = mix(refracted_col, mix(aerated_subsurface, u_fog_color, fog_f), aeration_mask * 0.42);

    float ndv = clamp(dot(world_nrm, -view_dir_w), 0.0, 1.0);
    float shore_refl_fade = mix(depth_fade, 1.0, v_support.y) * smoothstep(0.003, 0.038, base_thickness);
    // Where a free-surface normal cannot be reconstructed, use the
    // cosine-weighted hemispherical mean instead of a flat mirror.
    float fresnel = mix(0.066406, water_fresnel(ndv), v_support.x) * shore_refl_fade;

    // Lightweight SSR reflection march for calm pools and stream eddies (smooth 115..165 m fade).
    vec3 ssr_col = vec3(0.0);
    float ssr_hit = 0.0;
    float ssr_dist_fade = 1.0 - smoothstep(115.0, 165.0, cam_d);
    float ssr_weight = v_support.x * u_ssr_strength * ssr_dist_fade;
    if (ssr_weight > 0.0 && fresnel > 0.0) {
        vec3 v_dir = normalize(VERTEX);
        vec3 v_refl = reflect(v_dir, view_nrm);
        // A nearby log can intersect even a ray that points back toward
        // the camera. Stop at the near plane instead of rejecting that ray.
        float refl_lod = clamp(froude * 0.85 + turb, 0.0, 1.5);
        float march_t = 0.05;
        float prev_t = 0.0;
        for (int step_i = 0; step_i < 22; step_i++) {
            vec3 p_view = VERTEX + v_refl * march_t;
            if (p_view.z > -0.15) break;
            vec4 p_clip = PROJECTION_MATRIX * vec4(p_view, 1.0);
            if (p_clip.w <= 0.05) break;
            vec2 p_uv = (p_clip.xy / p_clip.w) * 0.5 + 0.5;
            if (p_uv.x < 0.005 || p_uv.x > 0.995 || p_uv.y < 0.005 || p_uv.y > 0.995) break;
            float s_dist = sample_scene_dist(p_uv, INV_PROJECTION_MATRIX);
            float r_dist = -p_view.z;
            float dz = r_dist - s_dist;
            float step_span = march_t - prev_t;
            if (dz > 0.0) {
                float lo = prev_t;
                float hi = march_t;
                vec2 hit_uv = p_uv;
                for (int ref_i = 0; ref_i < 5; ref_i++) {
                    float mid = 0.5 * (lo + hi);
                    vec3 mv = VERTEX + v_refl * mid;
                    vec4 mc = PROJECTION_MATRIX * vec4(mv, 1.0);
                    vec2 muv = clamp((mc.xy / max(mc.w, 1e-5)) * 0.5 + 0.5, vec2(0.002), vec2(0.998));
                    float mdz = (-mv.z) - sample_scene_dist(muv, INV_PROJECTION_MATRIX);
                    if (mdz > 0.0) { hi = mid; hit_uv = muv; } else { lo = mid; }
                }
                // Reject disocclusions across a foreground silhouette.
                float gap = -(VERTEX.z + v_refl.z * hi) - sample_scene_dist(hit_uv, INV_PROJECTION_MATRIX);
                if (gap > 0.10 + step_span * 0.10) break;
                float edge_fade = smoothstep(0.005, 0.08, hit_uv.x) * (1.0 - smoothstep(0.92, 0.995, hit_uv.x))
                                * smoothstep(0.005, 0.08, hit_uv.y) * (1.0 - smoothstep(0.92, 0.995, hit_uv.y));
                ssr_col = textureLod(screen_tex, hit_uv, refl_lod).rgb;
                ssr_hit = edge_fade * ssr_weight;
                break;
            }
            prev_t = march_t;
            march_t += 0.07 + march_t * 0.39;
        }
        // A ray to infinity has homogeneous w=0. Accept only genuine
        // background pixels, never a nearer bank in the same direction.
        if (ssr_hit == 0.0 && v_refl.z < -0.001) {
            vec4 far_clip = PROJECTION_MATRIX * vec4(v_refl, 0.0);
            vec2 sky_uv = far_clip.xy / far_clip.w * 0.5 + 0.5;
            if (all(greaterThan(sky_uv, vec2(0.0))) && all(lessThan(sky_uv, vec2(1.0)))
                    && textureLod(depth_tex, sky_uv, 0.0).r == 0.0) {
                ssr_col = textureLod(screen_tex, sky_uv, refl_lod).rgb;
                ssr_hit = ssr_weight;
            }
        }
    }

    vec3 refl_w = reflect(view_dir_w, world_nrm);
    vec3 sky_refl = mix(u_sky_horizon, u_sky_zenith, pow(max(refl_w.y, 0.0), 0.55));
    sky_refl *= mix(0.68, 1.0, smoothstep(-0.22, 0.06, refl_w.y));
    sky_refl = mix(mix(u_sky_horizon, u_sky_zenith, 2.0 / 2.55), sky_refl, v_support.x);
    vec3 refl_col = mix(mix(sky_refl, ssr_col, clamp(ssr_hit, 0.0, 1.0)), u_fog_color, fog_f);
    vec3 water_col = mix(refracted_col, refl_col, fresnel);

    // Analytical GGX sun specular sparkle.
    float ndl = max(dot(world_nrm, sun_dir), 0.0);
    vec3 half_raw = sun_dir - view_dir_w;
    float half_len2 = dot(half_raw, half_raw);
    vec3 half_w = half_len2 > 1e-6 ? (half_raw * inversesqrt(half_len2)) : world_nrm;
    float ndh = max(dot(world_nrm, half_w), 0.0);
    float rough = mix(1.0, mix(0.055, 0.16, clamp(froude / 1.35, 0.0, 1.0)), v_support.x);
    float a = rough * rough;
    float a2 = a * a;
    float ggx_denom = ndh * ndh * (a2 - 1.0) + 1.0;
    float ggx_d = a2 / max(3.14159265 * ggx_denom * ggx_denom, 1e-5);
    float vdh = max(dot(-view_dir_w, half_w), 0.0);
    float spec_f = water_fresnel(vdh);
    float k_g = (rough + 1.0) * (rough + 1.0) * 0.125;
    float g_v = ndv / max(ndv * (1.0 - k_g) + k_g, 1e-4);
    float g_l = ndl / max(ndl * (1.0 - k_g) + k_g, 1e-4);
    float ggx_spec = (ggx_d * spec_f * g_v * g_l) / max(4.0 * ndv * ndl, 1e-4);
    water_col += u_sun_color * min(ggx_spec * ndl, 5.0) * sun_vis * shore_refl_fade * (1.0 - foam_mask * 0.85) * (1.0 - fog_f);

    // Subdued natural creek froth streaks shaded with sun + sky + fog (zero stark white marble dots).
    vec3 aerated_tint = vec3(0.44, 0.62, 0.66);
    vec3 whitewater_col = vec3(0.84, 0.88, 0.90);
    vec3 foam_col = mix(aerated_tint, whitewater_col, smoothstep(0.18, 0.56, foam_mask));
    vec3 foam_lit = mix(foam_col * (u_sky_horizon * 0.48 + u_sun_color * (0.28 + 0.72 * ndl) * sun_vis), u_fog_color, fog_f);

    vec3 final_col = mix(water_col, foam_lit, foam_mask);
    float thick_alpha = smoothstep(0.002, 0.038, base_thickness);
    float final_alpha = clamp(shore_alpha * thick_alpha, 0.0, 1.0);

    // River & lake ice cover: thin semi-transparent window ice -> thick frosted shelf/bridging ice.
    if (ice_glaze > 0.002) {
        float crack_warp = vnoise2_w(wp * 1.4) * 0.8;
        float crack_n1 = 1.0 - abs(vnoise2_w(wp * 3.1 + vec2(crack_warp)) * 2.0 - 1.0);
        float crack_n2 = 1.0 - abs(vnoise2_w(wp * 7.4 + vec2(3.7, 1.9)) * 2.0 - 1.0);
        float ice_cracks = clamp(smoothstep(0.86, 0.98, crack_n1) * 0.65 + smoothstep(0.88, 0.99, crack_n2) * 0.45, 0.0, 1.0);

        float bubble_n = vnoise2_w(wp * 4.6) * 0.55 + vnoise2_w(wp * 11.2) * 0.45;
        float cryst_grain = vnoise2_w(wp * 22.0 + vec2(4.1, 9.3)) * 0.55 + vnoise2_w(wp * 54.0 + vec2(11.7, 2.5)) * 0.45;
        float crust_drift = vnoise2_w(wp * 3.4 + vec2(1.9, 6.2)) * 0.60 + bubble_n * 0.40;
        float bank_frost = (1.0 - smoothstep(0.05, 0.32, frag_depth)) * smoothstep(0.32, 0.78, bubble_n);

        vec3 ice_nrm_jit = vec3(
            (vnoise2_w(wp * 6.5 + vec2(1.3, 4.7)) - 0.5) * 0.14 + (cryst_grain - 0.5) * 0.10 + ice_cracks * 0.12,
            0.0,
            (vnoise2_w(wp * 6.5 + vec2(8.1, 2.9)) - 0.5) * 0.14 - (cryst_grain - 0.5) * 0.10 - ice_cracks * 0.12);
        vec3 ice_nrm = normalize(geom_world_nrm + ice_nrm_jit);
        float ndv_ice = clamp(dot(ice_nrm, -view_dir_w), 0.0, 1.0);
        float ndl_ice = max(dot(ice_nrm, sun_dir), 0.0);
        float fresnel_ice = 0.025 + 0.975 * pow(1.0 - ndv_ice, 5.0);

        vec3 refl_ice_w = reflect(view_dir_w, ice_nrm);
        vec3 sky_ice_refl = mix(u_sky_horizon, u_sky_zenith, pow(max(refl_ice_w.y, 0.0), 0.55));
        sky_ice_refl = mix(sky_ice_refl, u_fog_color, fog_f);

        float rough_ice = mix(0.08, mix(0.22, 0.38, cryst_grain * 0.6 + bubble_n * 0.4), ice_frost);
        float a_ice = rough_ice * rough_ice;
        float a2_ice = a_ice * a_ice;
        vec3 half_ice_raw = sun_dir - view_dir_w;
        float half_ice_len2 = dot(half_ice_raw, half_ice_raw);
        vec3 half_ice = half_ice_len2 > 1e-6 ? (half_ice_raw * inversesqrt(half_ice_len2)) : ice_nrm;
        float ndh_ice = max(dot(ice_nrm, half_ice), 0.0);
        float ggx_d_i = a2_ice / max(3.14159265 * pow(ndh_ice * ndh_ice * (a2_ice - 1.0) + 1.0, 2.0), 1e-5);
        float vdh_i = max(dot(-view_dir_w, half_ice), 0.0);
        float spec_f_i = 0.025 + 0.975 * pow(1.0 - vdh_i, 5.0);
        float k_gi = (rough_ice + 1.0) * (rough_ice + 1.0) * 0.125;
        float g_vi = ndv_ice / max(ndv_ice * (1.0 - k_gi) + k_gi, 1e-4);
        float g_li = ndl_ice / max(ndl_ice * (1.0 - k_gi) + k_gi, 1e-4);
        float spec_ice = (ggx_d_i * spec_f_i * g_vi * g_li) / max(4.0 * ndv_ice * ndl_ice, 1e-4);

        float pool_edge = smoothstep(0.04, 0.35, frag_edge) * smoothstep(0.02, 0.18, frag_depth);
        float edge_dark_pool = (1.0 - smoothstep(0.18, 0.62, frag_edge)) * (1.0 - ice_frost * 0.55);
        vec3 dark_pool_col = mix(refracted_col, vec3(0.05, 0.09, 0.13), 0.45);
        vec3 window_ice_col = mix(vec3(0.09, 0.15, 0.21), vec3(0.36, 0.46, 0.55), ice_cracks * 0.55);
        vec3 frost_ice_col = mix(vec3(0.62, 0.72, 0.82), vec3(0.92, 0.95, 0.99), clamp(crust_drift * 0.55 + bank_frost * 0.40 + ice_cracks * 0.20, 0.0, 1.0))
                           * (0.86 + 0.28 * cryst_grain);
        vec3 ice_albedo = mix(window_ice_col, frost_ice_col, ice_frost);
        ice_albedo = mix(ice_albedo, dark_pool_col, edge_dark_pool * 0.48);

        float ice_sun_atten = sun_vis * 0.65 * mix(0.75, 1.0, pool_edge);
        vec3 ice_light = (u_sky_horizon * 0.38 + u_sky_zenith * 0.16 + u_sun_color * (0.24 + 0.76 * ndl_ice) * ice_sun_atten) * (0.88 + 0.24 * cryst_grain);
        vec3 ice_shaded = mix(ice_albedo * ice_light, sky_ice_refl, fresnel_ice * mix(0.68, 0.28, ice_frost));
        ice_shaded += u_sun_color * min(spec_ice * ndl_ice, 4.5) * ice_sun_atten * mix(1.0, 0.45, ice_frost) * (1.0 - fog_f);
        ice_shaded = mix(ice_shaded, u_fog_color, fog_f);

        float glaze_blend = ice_glaze * mix(0.18, 0.42, ice_glaze);
        float ice_blend = mix(glaze_blend, 0.94, ice_frost * mix(0.84, 1.0, crust_drift));
        final_col = mix(final_col, ice_shaded, ice_blend);
        final_alpha = max(final_alpha, clamp(ice_blend * shore_alpha * thick_alpha, 0.0, 1.0));
    }

    ALBEDO = final_col;
    ALPHA = final_alpha;
}
