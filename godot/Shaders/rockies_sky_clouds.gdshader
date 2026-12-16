shader_type sky;

// 100% Deterministic Procedural 3D Volumetric Rockies Clouds & High-Altitude Atmospheric Sky.
// Driven 1:1 by RockiesWeatherModel (Espy LCL, 6 advected 3-stage convective Cumulonimbus cells,
// sweeping baroclinic cold-front plane, standing Chinook arch / lenticular mountain waves,
// pressure-scaled Colorado Rayleigh/Mie sky, subtle 9,200 m ice cirrus, sidereal night starfield,
// and in-cloud CG/IC flashes).

uniform float u_cloud_pixel_angle = 0.0017;
uniform sampler2D u_star_catalog_tex : filter_nearest, repeat_enable;

// Atmospheric optics & palette synchronized with Main.UpdateAtmosphere & RockiesWeatherModel.
uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.52);
uniform vec3 u_sun_color = vec3(1.0, 0.96, 0.88);
uniform float u_sun_energy = 1.4;
uniform float u_pressure_ratio = 0.70; // StationPressureKpa / 101.325 (deep cobalt Rockies sky at ~3,000 m ASL)
uniform vec3 u_sky_top_tint = vec3(0.05, 0.19, 0.58);
uniform vec3 u_sky_horizon_tint = vec3(0.42, 0.62, 0.85);
uniform vec3 u_ground_horizon_col = vec3(0.42, 0.48, 0.54);
uniform vec3 u_ground_bottom_col = vec3(0.18, 0.20, 0.24);
uniform vec3 u_fog_color = vec3(0.50, 0.62, 0.76);
uniform float u_clear_air_sigma = 0.000024; // clear-air extinction (1/m) from PrecipitationPhysics.ComputeClearAirExtinction (Rayleigh + aerosol)
uniform float u_sky_energy_mult = 1.0;
// Environment probe. The shadow UV lies on the map's reference plane.
global uniform sampler2D u_cloud_shadow_tex;
global uniform vec4 u_cloud_shadow_origin_span;
uniform vec2 u_ground_shadow_uv;
uniform vec4 u_sky_fill = vec4(0.0, 0.0, 0.0, 1.0); // linear diffuse color and analytical sky weight
uniform vec4 u_ground_sky_factor = vec4(0.0); // reflected sky fraction and daylight blend
uniform vec3 u_ground_beam = vec3(0.0); // projected reflected sunlight before local cloud extinction
uniform float u_flash_boost = 0.0;
uniform float u_star_visibility = 0.0;
uniform float u_lst_rad = 0.0;
uniform vec3 u_moon_dir = vec3(0.0, -1.0, 0.0);
uniform float u_moon_illum = 0.0;
uniform float u_moon_flux = 0.0;
uniform float u_star_limiting_mag = 6.2;
uniform float u_local_adaptation_lux = 0.0;

// Up to 4 live CG/IC lightning flash points illuminating storm clouds from within.
uniform int u_lightning_count = 0;
uniform vec4 u_lightning_flashes[4]; // xyz = world pos (X, ASL Y, Z), w = flash intensity [0..1]

const float EARTH_RADIUS_M = 6371000.0;
const float CLEAR_AIR_SCALE_HEIGHT_M = 2100.0; // [D] equivalent aerosol scale height (matches PrecipitationPhysics (P/Pref)^4)
const float MOLECULAR_SCALE_HEIGHT_M = 8430.0;
const float PI_F = 3.14159265359;
const float TWO_PI_F = 6.28318530718;
#include "res://Shaders/rockies_cloud_density.gdshaderinc"
#include "res://Shaders/rockies_celestial.gdshaderinc"

// Decompose the model's 550 nm extinction at the camera, retaining the measured
// green-channel value. Use the standard-temperature air density estimate [D].
float molecular_sigma() {
    return min(u_clear_air_sigma, 1.154e-5 * u_pressure_ratio);
}

float column_fraction(float rise) {
    return abs(rise) < 0.001 ? 1.0 - 0.5 * rise : (1.0 - exp(-rise)) / rise;
}

vec3 clear_path_transmission(float distance_m, float elev) {
    float ascent = distance_m * elev;
    float rayleigh = molecular_sigma();
    float air = rayleigh * column_fraction(ascent / MOLECULAR_SCALE_HEIGHT_M);
    float aerosol = (u_clear_air_sigma - rayleigh) * column_fraction(ascent / CLEAR_AIR_SCALE_HEIGHT_M);
    // (550 / lambda)^4 for representative wavelengths 680, 550 and 440 nm [D].
    return exp(-distance_m * (vec3(0.428, 1.0, 2.441) * air + aerosol));
}

// Unit-mean normalized dual-lobe Henyey-Greenstein phase function (isotropic = 1.0, crisp silver-lining peak = 3.5..5.0).
float dual_hg_phase(float cos_theta, float g_fwd, float g_back, float blend_w) {
    float g1_2 = g_fwd * g_fwd;
    float p1 = (1.0 - g1_2) / pow(max(1.0 + g1_2 - 2.0 * g_fwd * cos_theta, 0.03), 1.5);
    float g2_2 = g_back * g_back;
    float p2 = (1.0 - g2_2) / pow(max(1.0 + g2_2 - 2.0 * g_back * cos_theta, 0.03), 1.5);
    return clamp(mix(p2, p1, blend_w), 0.25, 4.8);
}

// Intersects ray starting at altitude r_cam = EARTH_RADIUS_M + cam_asl along dir with sphere of radius EARTH_RADIUS_M + alt_asl.
float intersect_altitude_shell(float cam_asl, float dir_y, float target_asl) {
    float r0 = EARTH_RADIUS_M + cam_asl;
    float rt = EARTH_RADIUS_M + target_asl;
    float b = r0 * dir_y;
    float c = (cam_asl - target_asl) * (r0 + rt);
    float disc = b * b - c;
    if (disc < 0.0) {
        return -1.0;
    }
    float sd = sqrt(disc);
    float t_near = b < 0.0 && sd > 0.0 ? c / (-b + sd) : -b - sd;
    float t_far = b > 0.0 && sd > 0.0 ? -c / (b + sd) : -b + sd;
    return (t_near > 0.0) ? t_near : ((t_far > 0.0) ? t_far : -1.0);
}

float aerosol_phase(float cosine, float g) {
    float denom = (1.0 - g) * (1.0 - g) + 2.0 * g * (1.0 - min(cosine, 1.0));
    return (1.0 - g * g) / (4.0 * PI_F * denom * sqrt(denom));
}

// Pressure-scaled high-altitude Colorado Rayleigh + Mie analytical sky + solar disc + crisp sidereal starfield.
vec3 eval_alpine_sky(vec3 dir, bool include_sun_and_stars) {
    vec3 sun_d = normalize(u_sun_dir);
    float mu = dot(dir, sun_d);
    float elev = dir.y;
    float sun_elev = sun_d.y;

    float day_t = smoothstep(-0.08, 0.16, sun_elev);
    float twilight_t = smoothstep(-0.14, 0.02, sun_elev) * (1.0 - smoothstep(0.02, 0.24, sun_elev));

    // Pressure scaling: AgX-calibrated crisp high-altitude Colorado Rockies cerulean/cobalt zenith & bright Rayleigh+Mie horizon.
    float p_scale = clamp(u_pressure_ratio, 0.55, 1.05);
    float clear_day = day_t * (1.0 - u_overcast_stratus * 0.85) * (1.0 - u_storm_dark_t * 0.92);
    vec3 rockies_cobalt = vec3(0.012, 0.095, 0.48);
    vec3 rockies_horiz = vec3(0.28, 0.52, 0.86);
    // Dark slate-charcoal storm sky (~0.050-0.075 linear after u_sky_energy_mult) matching storm fog & cloud bellies.
    vec3 storm_zenith = vec3(0.088, 0.102, 0.128);
    vec3 storm_horiz = vec3(0.115, 0.132, 0.160);
    vec3 overcast_zenith = vec3(0.24, 0.28, 0.34);
    vec3 overcast_horiz = vec3(0.44, 0.48, 0.54);

    vec3 deep_zenith = mix(u_sky_top_tint, rockies_cobalt, clear_day);
    deep_zenith = mix(deep_zenith, overcast_zenith, u_overcast_stratus * 0.78 * (1.0 - u_storm_dark_t) * day_t);
    deep_zenith = mix(deep_zenith, storm_zenith, u_storm_dark_t * 0.96 * day_t);

    vec3 horizon_col = mix(u_sky_horizon_tint, rockies_horiz, clear_day * 0.94);
    horizon_col = mix(horizon_col, overcast_horiz, u_overcast_stratus * 0.75 * (1.0 - u_storm_dark_t) * day_t);
    horizon_col = mix(horizon_col, storm_horiz, u_storm_dark_t * 0.96 * day_t);

    float zen_pow = mix(mix(0.40, 0.50, 1.0 - p_scale), 0.36, clear_day);
    float up = clamp(elev, 0.0, 1.0);
    // Clear column relative to the zenith. Use the model extinction and the same
    // effective scale height as the slant-path airlight in the cloud integrator.
    float aerosol_od = (u_clear_air_sigma - molecular_sigma()) * CLEAR_AIR_SCALE_HEIGHT_M;
    float zenith_od = aerosol_od + molecular_sigma() * MOLECULAR_SCALE_HEIGHT_M;
    float slant_t = exp(-zenith_od * (1.0 - up) / max(up, 0.0001));
    float zen_t = mix(pow(up, zen_pow), slant_t, 0.68 * clear_day);
    float rayleigh_phase = 0.75 * (1.0 + mu * mu);
    deep_zenith *= mix(1.0, rayleigh_phase, 0.6 * clear_day);
    float horiz_glow = exp(-max(elev, 0.0) * 14.0) * clear_day;

    // Rich golden-amber alpine sunset/sunrise Rayleigh-extinction glow near solar azimuth at low sun elevation.
    float anti_horiz = pow(1.0 - clamp(elev, 0.0, 1.0), 2.9);
    float sun_az_glow = pow(max(mu, 0.0), 2.8);
    vec3 sunset_band = vec3(1.85, 0.66, 0.16) * twilight_t * anti_horiz * (0.45 + 0.85 * sun_az_glow) * (1.0 - u_storm_dark_t * 0.85);

    // Subtle Mie aerosol aureole around sun disc (attenuated under overcast & thunderstorms).
    float clear_mie = (1.0 - u_overcast_stratus * 0.85) * (1.0 - u_storm_dark_t * 0.90) * day_t;
    // Normalized Henyey-Greenstein aerosol lobe, extrapolating the finite
    // horizontal path through an exponential atmosphere on a spherical Earth.
    // [D] Two lobes matching 6SV continental aerosol at 550 nm. Preserve
    // g = 0.6577 and the phase function at 0 and 1.71 degrees.
    float hg = mix(aerosol_phase(mu, 0.63614), aerosol_phase(mu, 0.97835), 0.063);
    float slant_sine = sqrt(up * up + 2.0 * CLEAR_AIR_SCALE_HEIGHT_M / (PI_F * EARTH_RADIUS_M));
    float mie_halo = hg * (1.0 - exp(-aerosol_od / slant_sine)) * clear_mie;
    vec3 sky_col = mix(horizon_col, deep_zenith, zen_t) + vec3(0.16, 0.20, 0.26) * horiz_glow + sunset_band + u_sun_color * mie_halo;

    // Smooth lower hemisphere transition matching ground haze without any horizon seam.
    if (elev < 0.0) {
        float down_t = pow(clamp(-elev, 0.0, 1.0), 0.35);
        vec3 ground_col = mix(u_ground_horizon_col, u_ground_bottom_col, down_t);
        sky_col = mix(sky_col, ground_col, smoothstep(0.0, 0.05, -elev));
    }

    sky_col *= u_sky_energy_mult;

    if (include_sun_and_stars && elev > -0.03) {
        // Crisp physical solar disc (0.53 deg angular diameter, softened/hidden under dense overcast or storms).
        float disc_vis = smoothstep(-0.02, 0.06, sun_elev) * (1.0 - u_overcast_stratus * 0.92) * (1.0 - u_storm_dark_t * 0.96);
        if (disc_vis > 0.01) {
            // Unit-sphere chord is well conditioned for angles well below a degree.
            float sun_radius = 2.0 * sin(radians(0.53) * 0.25);
            float edge_width = 0.5 * u_cloud_pixel_angle;
            float sun_core = 1.0 - smoothstep(sun_radius - edge_width, sun_radius + edge_width, length(dir - sun_d));
            sky_col += u_sun_color * (sun_core * 35.0) * disc_vis * max(u_sun_energy, 0.45);
        }

        // The geometric mean of the two angular pixel scales follows the
        // actual camera projection, including foreshortening toward the corners.
        float pixel_angle = sqrt(length(cross(dFdx(dir), dFdy(dir))));
        sky_col += celestial_light(dir, sun_d, day_t, p_scale, pixel_angle);
    }

    return max(sky_col, vec3(0.0));
}

// 5-tap detail-aware geometric shadow march toward the sun; first 2 short taps resolve individual cauliflower lobe folds.
float sample_sun_optical_depth(vec3 world_p, vec3 sun_d) {
    float od = 0.0;
    vec3 p = world_p;
    for (int s = 0; s < 5; s++) {
        float ds = (s == 0) ? 32.0 : ((s == 1) ? 88.0 : ((s == 2) ? 200.0 : ((s == 3) ? 430.0 : 880.0)));
        p += sun_d * (ds * 0.5);
        float d;
        float hf;
        float sd;
        float bf;
        sample_cloud_density(p, ds * 0.5, s >= 2, false, d, hf, sd, bf);
        p += sun_d * (ds * 0.5);
        od += d * ds;
    }
    return od;
}

// Fast single-intersection high-altitude (~10,200 m ASL) delicate, non-radial powdery ice-crystal cirrus wisps.
vec4 eval_high_cirrus(vec3 dir, vec3 sun_d, float cos_theta, float day_vis, vec3 golden_sun_tint, float golden_t) {
    if (dir.y <= 0.01) {
        return vec4(0.0);
    }
    float t_cirrus = intersect_altitude_shell(u_cam_world_pos.y, dir.y, 10200.0);
    if (t_cirrus <= 0.0) {
        return vec4(0.0);
    }
    vec3 c_pos = u_cam_world_pos + dir * t_cirrus;
    vec2 c_cross = mat2(vec2(0.939693, 0.342020), vec2(-0.342020, 0.939693)) * c_pos.xz;
    vec2 q = c_cross / vec2(11500.0, 7800.0) - u_group_phase.xy;

    // Gentle multi-scale curl + soft ~1.8:1 fibrous ice wisps (eliminates radial wind-tunnel streaks).
    float n_u = cloud_lattice_noise(vec3(q * 2.0 + vec2(4.2, 8.7), 11.0)) - 0.5;
    float n_v = cloud_lattice_noise(vec3(q * 2.0 + vec2(15.1, 3.4), 29.0)) - 0.5;
    vec2 p1 = q + vec2(n_u * 0.48, n_v * 0.56);

    float m_u = cloud_lattice_noise(vec3(p1 * 4.0 + vec2(7.3, 1.9), 37.0)) - 0.5;
    float m_v = cloud_lattice_noise(vec3(p1 * 4.0 + vec2(2.6, 12.4), 43.0)) - 0.5;
    vec2 p2 = p1 + vec2(m_u * 0.20, m_v * 0.24);

    float macro_patch = cloud_lattice_noise(vec3(q * 2.0 + vec2(n_v * 0.30, -n_u * 0.30), 17.5));

    vec2 fil_p = vec2(p2.x * 4.0, p2.y * 7.0);
    float f1 = cloud_lattice_noise(vec3(fil_p, 53.0));
    float f2 = cloud_lattice_noise(vec3(fil_p * 2.0 + vec2(f1 * 0.45, -f1 * 0.35), 61.0));
    float f3 = cloud_lattice_noise(vec3(fil_p * 4.0 + vec2(f2 * 0.30, f1 * 0.25), 71.0));
    float f4 = cloud_lattice_noise(vec3(fil_p * 8.0 + vec2(f3 * 0.20, -f2 * 0.20), 83.0));
    vec2 curl = vec2(f3 - 0.5, f4 - 0.5);
    float f5 = cloud_lattice_noise(vec3(fil_p * vec2(8.0, 16.0) + curl * 1.5, 91.0));
    float f6 = cloud_lattice_noise(vec3(fil_p * vec2(12.0, 32.0) + curl * 2.0, 94.0));
    float fiber_filter = 1.0 - smoothstep(14.0, 48.0, t_cirrus * u_cloud_pixel_angle);
    float fibrous = f1 * 0.38 + f2 * 0.32 + f3 * 0.20 + f4 * 0.10;
    float wisp = smoothstep(0.58, 0.88, fibrous) * smoothstep(0.50, 0.82, macro_patch);
    wisp *= mix(1.0, 0.32 + 0.85 * f5 + 0.52 * f6, fiber_filter);

    float cirrus_regime = mix(0.55, 1.0, smoothstep(0.10, 0.45, u_base_coverage))
        * (1.0 - u_overcast_stratus * 0.85)
        * (1.0 - u_storm_dark_t * 0.90);
    if (u_front_plane.w > 0.001) {
        cirrus_regime = max(cirrus_regime, u_front_plane.w * (1.0 - u_storm_dark_t * 0.80));
    }
    float dist_fade = smoothstep(0.01, 0.12, dir.y) * exp(-max(t_cirrus - 60000.0, 0.0) / 70000.0);
    float alpha = clamp(wisp * 0.12 * cirrus_regime, 0.0, 0.09) * dist_fade;
    if (alpha <= 0.002) {
        return vec4(0.0);
    }

    float mie = 1.0 + 1.15 * pow(max(cos_theta, 0.0), 6.0);
    vec3 sun_lit = u_sun_color * golden_sun_tint * max(u_sun_energy, 0.35) * day_vis * 1.15 * mie;
    vec3 sky_amb = mix(vec3(0.28, 0.36, 0.50), vec3(0.55, 0.66, 0.82), day_vis) * u_sky_energy_mult * 0.55;
    float moon_vis = smoothstep(0.0, 0.12, normalize(u_moon_dir).y) * (1.0 - day_vis);
    vec3 moon_lit = vec3(0.45, 0.55, 0.75) * u_moon_flux * moon_vis * 0.25;
    vec3 cirrus_col = sun_lit + sky_amb + moon_lit + vec3(0.95, 0.48, 0.18) * golden_t * 0.45;

    vec3 horiz_sky = eval_alpine_sky(dir, false);
    cirrus_col = mix(horiz_sky, cirrus_col, clear_path_transmission(t_cirrus, dir.y));
    return vec4(cirrus_col, alpha);
}

// Adaptive empty-space raymarch over an altitude shell segment [t0, t1] with zero inter-band discontinuities.
void march_cloud_segment(
    vec3 dir,
    float t0,
    float t1,
    float fine_steps,
    float quad_warp,
    vec3 sun_d,
    float cos_theta,
    float day_vis,
    float golden_t,
    vec3 base_sun_rad,
    vec3 amb_top,
    vec3 amb_bot,
    float phase_0,
    float phase_1,
    float phase_2,
    inout vec3 accum_light,
    inout float trans,
    inout float weighted_dist,
    inout vec3 airlight_weight)
{
    float span = t1 - t0;
    if (span <= 30.0 || trans < 0.012) {
        return;
    }
    float du = 1.0 / fine_steps;
    // Offset each pair by the near boundary's position on a log-distance
    // grid. The 3 km reference [D] sets phase only. Neither pixel position
    // nor frame index enters the ray integral.
    float log_depth = log(t1 / t0);
    float start_u = -fract(0.5 * fine_steps * log(t0 / 3000.0) / log_depth) * (2.0 * du);
    float u = start_u;
    bool in_cloud = false;
    int zero_streak = 0;

    // A probe can step back one interval once per three empty fine steps.
    // The densest grid uses 112 steps plus two partially clipped intervals.
    for (int iter = 0; iter < 232; iter++) {
        if (u >= 1.0 || trans < 0.012) {
            break;
        }
        float u0 = max(0.0, u);
        float u1 = min(1.0, u + (in_cloud ? du : 2.0 * du));
        if (u1 <= u0) {
            u = u1;
            continue;
        }
        float f0 = mix(u0, u0 * u0, quad_warp);
        float f1 = mix(u1, u1 * u1, quad_warp);
        float ds = (f1 - f0) * span;
        float t = t0 + f0 * span + 0.5 * ds;
        vec3 pos = u_cam_world_pos + dir * t;
        float footprint_m = max(t * u_cloud_pixel_angle, ds * (in_cloud ? 0.40 : 0.20));

        if (!in_cloud) {
            float support, probe_height, probe_storm, probe_fold;
            sample_cloud_density(pos, footprint_m, true, true, support, probe_height, probe_storm, probe_fold);
            if (support > 0.0) {
                in_cloud = true;
                zero_streak = 0;
                u = max(start_u, u - du);
            } else {
                u = u1;
            }
            continue;
        }

        // Three equal subintervals use the same filter footprint. Integrate
        // extinction over their full length and shade once at its centroid.
        float offset_m = ds / 3.0;
        float near_d, mid_d, far_d;
        float near_h, near_storm, near_fold;
        float mid_h, mid_storm, mid_fold;
        float far_h, far_storm, far_fold;
        sample_cloud_density(pos - offset_m * dir, footprint_m, false, false,
            near_d, near_h, near_storm, near_fold);
        sample_cloud_density(pos + offset_m * dir, footprint_m, false, false,
            far_d, far_h, far_storm, far_fold);
        sample_cloud_density(pos, footprint_m, false, false,
            mid_d, mid_h, mid_storm, mid_fold);
        float total = near_d + far_d + mid_d;
        if (total > 0.0) {
            zero_streak = 0;
            float dens = total / 3.0;
            t += offset_m * (far_d - near_d) / total;
            pos = u_cam_world_pos + dir * t;
            vec3 weights = vec3(near_d, mid_d, far_d) / total;
            float hf = dot(weights, vec3(near_h, mid_h, far_h));
            float sdark = dot(weights, vec3(near_storm, mid_storm, far_storm));
            float bfold = dot(weights, vec3(near_fold, mid_fold, far_fold));
            float step_od = dens * ds;
            float step_t = exp(-step_od);

            float sun_od = (day_vis > 0.01) ? sample_sun_optical_depth(pos, sun_d) : 10.0;
            // 3-octave Oz/Schneider multi-scattering + forward-weighted Beer-Powder edge brilliance.
            float powder_raw = 0.42 + 0.58 * (1.0 - exp(-sun_od * 1.9 - step_od * 2.4));
            float powder = mix(1.0, powder_raw, 0.35 + 0.65 * smoothstep(-0.30, 0.75, cos_theta));
            float atten_0 = exp(-sun_od * 1.45);
            float atten_1 = exp(-sun_od * 0.34) * 0.36;
            float atten_2 = exp(-sun_od * 0.10) * 0.14;

            float tower_sun_t = smoothstep(0.35, 0.75, hf);
            float fold_ao = mix(0.60, 1.15, bfold);
            vec3 local_sun_rad = base_sun_rad * mix(1.25, 2.05, u_overcast_stratus) * fold_ao;
            float local_sdark = sdark * (1.0 - tower_sun_t * 0.35);
            vec3 oct1_tint = mix(vec3(0.90, 0.94, 1.02), vec3(1.04, 1.01, 0.97), smoothstep(0.0, 0.8, cos_theta));
            vec3 oct2_tint = vec3(0.65, 0.78, 1.02);
            vec3 direct_scatter = local_sun_rad
                * (atten_0 * phase_0 * powder + oct1_tint * (atten_1 * phase_1) + oct2_tint * (atten_2 * phase_2))
                * (1.0 - local_sdark * 0.85);

            // Vertical-height + local-AO ambient sky light for cool slate-blue undersides and crisp sunlit tops.
            float height_light = smoothstep(0.02, 0.76, hf);
            float amb_ao = (0.28 + 0.72 * pow(height_light, 1.25)) * (0.72 + 0.28 * bfold);
            float storm_fold = pow(smoothstep(0.12, 0.86, bfold), 1.35);
            float fold_relief = mix(height_light, clamp(height_light * 0.24 + storm_fold * 0.82, 0.0, 1.0), u_storm_dark_t);
            vec3 local_amb_top = mix(amb_top, vec3(0.26, 0.30, 0.36) * u_sky_energy_mult, u_storm_dark_t * tower_sun_t * 0.45);
            float amb_od_floor = mix(0.38, 0.28, u_storm_dark_t);
            vec3 amb = mix(amb_bot, local_amb_top, fold_relief)
                * amb_ao
                * mix(1.0, 0.68, local_sdark * (1.0 - bfold * 0.55))
                * (amb_od_floor + (1.0 - amb_od_floor) * exp(-sun_od * 0.45));
            // Low solar elevations warm exposed facets. Occluded portions
            // retain their skylight instead of receiving a uniform sunset tint.
            amb += base_sun_rad * (0.14 * golden_t * atten_1);

            vec3 flash_col = vec3(0.0);
            int lc = min(u_lightning_count, 4);
            for (int li = 0; li < lc; li++) {
                vec4 lf = u_lightning_flashes[li];
                float ld = length(pos - lf.xyz);
                float falloff = exp(-ld / 520.0) / (1.0 + (ld * ld) / 360000.0);
                float crevice_mod = 0.35 + 0.65 * bfold * (0.55 + 0.45 * exp(-sun_od * 0.40));
                flash_col += vec3(0.68, 0.90, 1.65) * lf.w * falloff * crevice_mod * 2.40;
            }
            if (u_flash_boost > 0.01) {
                flash_col += vec3(0.14, 0.22, 0.38) * u_flash_boost * 0.03 * (0.35 + 0.65 * bfold);
            }

            vec3 sample_rad = direct_scatter + amb + flash_col;
            vec3 air_t = clear_path_transmission(t, dir.y);
            float w = trans * (1.0 - step_t);
            accum_light += sample_rad * (air_t * w);
            weighted_dist += t * w;
            airlight_weight += (1.0 - air_t) * w;
            trans *= step_t;
        } else {
            zero_streak++;
            if (zero_streak >= 3) {
                in_cloud = false;
            }
        }
        u = u1;
    }
}

vec3 environment_sky(vec3 dir) {
    float day_vis = smoothstep(-0.07, 0.10, normalize(u_sun_dir).y);
    vec3 storm_ibl_floor = vec3(0.045, 0.052, 0.065) * day_vis;
    vec3 fog_lin = pow(max(u_fog_color, vec3(0.0)), vec3(2.2));
    vec3 cloud_tint = mix(u_sky_horizon_tint * u_sky_energy_mult, max(fog_lin, storm_ibl_floor), u_storm_dark_t);
    float cover_w = clamp(u_base_coverage * 0.45 + u_overcast_stratus * 0.35 + u_storm_dark_t * 0.45, 0.0, 0.90);
    vec3 cubemap_col = mix(eval_alpine_sky(dir, false), cloud_tint, cover_w * smoothstep(-0.05, 0.25, dir.y));
    return max(cubemap_col, storm_ibl_floor * u_storm_dark_t * smoothstep(-0.20, 0.15, dir.y));
}

vec3 sky_ring_mean(float elevation_sine, vec2 sun_azimuth) {
    // Four azimuths 45 degrees off the solar meridian form two identical pairs.
    vec2 d = sun_azimuth * sqrt(0.5 * (1.0 - elevation_sine * elevation_sine));
    vec2 p = vec2(-d.y, d.x);
    return 0.5 * (environment_sky(vec3(p.x + d.x, elevation_sine, p.y + d.y))
                + environment_sky(vec3(p.x - d.x, elevation_sine, p.y - d.y)));
}

vec3 ground_radiance() {
    // Gauss quadrature of the horizontal sky irradiance divided by PI:
    // integral_0^1 (2 u) mean_azimuth(L(u)) du, u = sin(elevation).
    vec2 azimuth = length(u_sun_dir.xz) > 0.0 ? normalize(u_sun_dir.xz) : vec2(1.0, 0.0);
    vec3 sky_mean = mix(sky_ring_mean(0.355051026, azimuth),
                        sky_ring_mean(0.844948974, azimuth), 0.636082763);
    vec3 diffuse = mix(u_sky_fill.rgb, sky_mean, u_sky_fill.a);
    float cloud_t = textureLod(u_cloud_shadow_tex, u_ground_shadow_uv, 0.0).r;
    cloud_t = mix(1.0, clamp(cloud_t, 0.08, 1.0), u_cloud_shadow_origin_span.w);
    return u_ground_sky_factor.rgb * diffuse + u_ground_beam * cloud_t;
}

void sky() {
    vec3 dir = normalize(EYEDIR);

    // Fast cubemap radiance pass for ambient/reflection IBL (zero expensive raymarch!).
    if (AT_CUBEMAP_PASS) {
        float daylight = u_ground_sky_factor.a;
        vec3 radiance = environment_sky(dir);
        if (daylight > 0.0) {
            // Move the isotropic fill into the sky pass without changing
            // the upper diffuse integral at intermediate solar elevations.
            float sky_mix = u_sky_fill.a;
            vec3 probe = dir.y < 0.0 ? ground_radiance() : mix(u_sky_fill.rgb, radiance, sky_mix);
            radiance = mix(sky_mix * radiance, probe, daylight) / mix(sky_mix, 1.0, daylight);
        }
        COLOR = radiance;
        ALPHA = 1.0;
    } else {
        // Native full-resolution sky + high-altitude cirrus + seam-free multi-band volumetric clouds.
        vec3 base_sky = eval_alpine_sky(dir, true);
        vec3 sun_d = normalize(u_sun_dir);
        float cos_theta = dot(dir, sun_d);
        float day_vis = smoothstep(-0.07, 0.10, sun_d.y);
        float golden_t = smoothstep(-0.04, 0.03, sun_d.y) * (1.0 - smoothstep(0.06, 0.18, sun_d.y)) * (1.0 - u_storm_dark_t * 0.85);
        vec3 golden_sun_tint = mix(vec3(1.0), vec3(1.42, 0.72, 0.32), golden_t);

        if (dir.y > 0.01) {
            vec4 cirrus = eval_high_cirrus(dir, sun_d, cos_theta, day_vis, golden_sun_tint, golden_t);
            base_sky = mix(base_sky, cirrus.rgb, cirrus.a);
        }

        vec3 cloud_rgb = vec3(0.0);
        float cloud_a = 0.0;

        if (dir.y > -0.035) {
            float cam_asl = u_cam_world_pos.y;
            float max_dist = mix(115000.0, 42000.0, smoothstep(0.02, 0.24, dir.y));

            // Global background cloud band is strictly invariant per pixel (prevents convective cylinder seams!).
            float bg_bottom = u_lcl_asl_m;
            float bg_top = u_cloud_top_asl_m;
            if (u_front_plane.w > 0.001) {
                bg_bottom = min(bg_bottom - 150.0, 4400.0);
                bg_top = max(bg_top, 10800.0);
            }
            if (u_chinook_params.x > 0.01) {
                bg_bottom = min(bg_bottom, 4900.0);
                bg_top = max(bg_top, 6900.0);
            }
            bg_top += 20.0;

            float conv_virga_bot = bg_bottom;
            float conv_tower_top = bg_top;
            float t_conv_min = max_dist;
            float t_conv_max = 0.0;
            float horizontal_speed_sq = dot(dir.xz, dir.xz);
            for (int i = 0; i < min(u_conv_count, 6); i++) {
                vec2 offset = u_conv_pos_rad[i].xy - u_cam_world_pos.xz;
                float radius = max(900.0, u_conv_pos_rad[i].z) * 2.45 * 1.55 + length(u_conv_anvil[i].xy);
                if (horizontal_speed_sq > 1e-8) {
                    float b_c = dot(offset, dir.xz);
                    float c_c = dot(offset, offset) - radius * radius;
                    float disc_c = b_c * b_c - horizontal_speed_sq * c_c;
                    if (disc_c > 0.0) {
                        float sd_c = sqrt(disc_c);
                        float t_in = max(0.0, (b_c - sd_c) / horizontal_speed_sq);
                        float t_out = min(max_dist, (b_c + sd_c) / horizontal_speed_sq);
                        if (t_out > t_in) {
                            t_conv_min = min(t_conv_min, t_in);
                            t_conv_max = max(t_conv_max, t_out);
                            conv_tower_top = max(conv_tower_top, u_conv_meta[i].z + 270.0);
                            conv_virga_bot = min(conv_virga_bot, u_conv_meta[i].w - 1700.0);
                        }
                    }
                } else if (dot(offset, offset) <= radius * radius) {
                    t_conv_min = 0.0;
                    t_conv_max = max_dist;
                    conv_tower_top = max(conv_tower_top, u_conv_meta[i].z + 270.0);
                    conv_virga_bot = min(conv_virga_bot, u_conv_meta[i].w - 1700.0);
                }
            }

            // 3-octave Oz / Schneider multi-scattering phase lobes (punchy forward silver-lining).
            float phase_0 = dual_hg_phase(cos_theta, 0.82, -0.28, 0.72);
            float phase_1 = dual_hg_phase(cos_theta, 0.42, -0.15, 0.62);
            float phase_2 = mix(1.0, dual_hg_phase(cos_theta, 0.18, -0.06, 0.55), 0.5);

            vec3 base_sun_rad = u_sun_color * golden_sun_tint * max(u_sun_energy, 0.35) * day_vis;

            vec3 fair_amb_top = vec3(0.68, 0.82, 1.02);
            vec3 fair_amb_bot = vec3(0.11, 0.18, 0.32);
            vec3 overcast_amb_top = vec3(0.30, 0.35, 0.43);
            vec3 overcast_amb_bot = vec3(0.10, 0.12, 0.17);
            vec3 storm_amb_top = vec3(0.24, 0.275, 0.33);
            vec3 storm_amb_bot = vec3(0.135, 0.152, 0.180);
            vec3 amb_top = mix(fair_amb_top, overcast_amb_top, u_overcast_stratus * 0.65);
            amb_top = mix(amb_top, storm_amb_top, u_storm_dark_t) * u_sky_energy_mult;
            vec3 amb_bot = mix(fair_amb_bot, overcast_amb_bot, u_overcast_stratus * 0.65);
            amb_bot = mix(amb_bot, storm_amb_bot, u_storm_dark_t) * u_sky_energy_mult;

            vec3 accum_light = vec3(0.0);
            float trans = 1.0;
            float weighted_dist = 0.0;
            vec3 airlight_weight = vec3(0.0);

            float bg_bot_clamped = max(cam_asl + 80.0, bg_bottom);
            float bg_top_clamped = max(cam_asl + 80.0, bg_top);

            // Band 1: Sub-cloud convective virga/rain shaft strictly below bg_bottom, clamped to cell chord [t_conv_min, t_conv_max].
            if (conv_virga_bot < bg_bottom && bg_bot_clamped > cam_asl + 90.0 && t_conv_max > t_conv_min) {
                float v_bot = max(cam_asl + 80.0, conv_virga_bot);
                if (bg_bot_clamped > v_bot + 20.0) {
                    float tv0 = (cam_asl < v_bot) ? intersect_altitude_shell(cam_asl, dir.y, v_bot) : 80.0;
                    float tv1 = intersect_altitude_shell(cam_asl, dir.y, bg_bot_clamped);
                    if (tv0 >= 0.0 && tv1 > tv0) {
                        march_cloud_segment(
                            dir, max(min(tv0, max_dist), t_conv_min), min(min(tv1, max_dist), t_conv_max), 24.0, 0.15,
                            sun_d, cos_theta, day_vis, golden_t, base_sun_rad, amb_top, amb_bot,
                            phase_0, phase_1, phase_2, accum_light, trans, weighted_dist, airlight_weight);
                    }
                }
            }

            // Band 2: Uniform global cumulus/stratus/front/lenticular shell (zero cylinder seam).
            if (bg_top_clamped > bg_bot_clamped + 20.0 && trans >= 0.012) {
                float tb0 = (cam_asl < bg_bot_clamped) ? intersect_altitude_shell(cam_asl, dir.y, bg_bot_clamped) : 80.0;
                float tb1 = intersect_altitude_shell(cam_asl, dir.y, bg_top_clamped);
                if (tb0 >= 0.0 && tb1 > tb0) {
                    float bg_steps = mix(112.0, 88.0, smoothstep(0.18, 0.48, dir.y));
                    march_cloud_segment(
                        dir, min(tb0, max_dist), min(tb1, max_dist), bg_steps, 0.36,
                        sun_d, cos_theta, day_vis, golden_t, base_sun_rad, amb_top, amb_bot,
                        phase_0, phase_1, phase_2, accum_light, trans, weighted_dist, airlight_weight);
                }
            }

            // Band 3: Upper convective cumulonimbus towers & sheared anvils strictly above bg_top, clamped to cell chord [t_conv_min, t_conv_max].
            if (conv_tower_top > bg_top && trans >= 0.012 && t_conv_max > t_conv_min) {
                float tt0 = (cam_asl < bg_top_clamped) ? intersect_altitude_shell(cam_asl, dir.y, bg_top_clamped) : 80.0;
                float tt1 = intersect_altitude_shell(cam_asl, dir.y, max(cam_asl + 80.0, conv_tower_top));
                if (tt0 >= 0.0 && tt1 > tt0) {
                    march_cloud_segment(
                        dir, max(min(tt0, max_dist), t_conv_min), min(min(tt1, max_dist), t_conv_max), 88.0, 0.10,
                        sun_d, cos_theta, day_vis, golden_t, base_sun_rad, amb_top, amb_bot,
                            phase_0, phase_1, phase_2, accum_light, trans, weighted_dist, airlight_weight);
                }
            }

            float opacity = clamp(1.0 - trans, 0.0, 1.0);
            if (opacity > 0.0) {
                float mean_dist = weighted_dist / opacity;
                float dist_fade = 1.0 - smoothstep(42000.0, 92000.0, mean_dist);
                float horiz_fade = smoothstep(-0.015, 0.045, dir.y) * dist_fade;
                vec3 horiz_sky = eval_alpine_sky(dir, false);
                vec3 premul_col = accum_light + horiz_sky * airlight_weight;
                cloud_rgb = premul_col * horiz_fade;
                cloud_a = clamp(opacity * horiz_fade, 0.0, 1.0);
            }
        }

        COLOR = base_sky * (1.0 - cloud_a) + cloud_rgb;
        ALPHA = 1.0;
    }
}
