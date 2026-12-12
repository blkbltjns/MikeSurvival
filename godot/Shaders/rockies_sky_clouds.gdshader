shader_type sky;
render_mode use_half_res_pass;

// 100% Deterministic Procedural 3D Volumetric Rockies Clouds & High-Altitude Atmospheric Sky.
// Driven 1:1 by RockiesWeatherModel (Espy LCL, 6 advected 3-stage convective Cumulonimbus cells,
// sweeping baroclinic cold-front plane, standing Chinook arch / lenticular mountain waves,
// pressure-scaled Colorado Rayleigh/Mie sky, sidereal night starfield, and in-cloud CG/IC flashes).

uniform sampler3D u_cloud_shape_tex : filter_linear_mipmap, repeat_enable;
uniform sampler3D u_cloud_detail_tex : filter_linear_mipmap, repeat_enable;
uniform sampler2D u_blue_noise_tex : filter_linear, repeat_enable;
uniform sampler2D u_star_catalog_tex : filter_nearest, repeat_enable;

// World-locked rebase-safe camera coordinates (true world X, true ASL elevation Y, true world Z).
uniform vec3 u_cam_world_pos = vec3(0.0, 2900.0, 0.0);
// Deterministic simTime-derived synoptic wind advection offset (modulo 32768 m for float32 precision).
uniform vec2 u_wind_advect_xz = vec2(0.0, 0.0);
uniform float u_time = 0.0;
uniform float u_frame_jitter = 0.0;
uniform vec2 u_half_res_size = vec2(800.0, 450.0);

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
uniform float u_storm_dark_t = 0.0;
uniform float u_flash_boost = 0.0;
uniform float u_star_visibility = 0.0;
uniform float u_lst_rad = 0.0;
uniform vec3 u_moon_dir = vec3(0.0, -1.0, 0.0);
uniform float u_moon_illum = 0.0;
uniform float u_moon_flux = 0.0;
uniform float u_star_limiting_mag = 6.2;
uniform float u_local_adaptation_lux = 0.0;

// Cloud layer altitudes (true meters ASL) and synoptic coverage weights.
uniform float u_lcl_asl_m = 3700.0;
uniform float u_cloud_top_asl_m = 6800.0;
uniform float u_base_coverage = 0.35;
uniform float u_overcast_stratus = 0.0;

// Up to 6 deterministic 3-stage advected convective Cumulonimbus cells (1:1 with FillActiveConvectiveCells).
uniform int u_conv_count = 0;
uniform vec4 u_conv_pos_rad[6]; // xy = world center XZ (m), z = coreRadiusM, w = peakPrecipMmH
uniform vec4 u_conv_meta[6];    // x = ageFrac, y = stage (0 Cumulus / 1 Mature / 2 DissipatingAnvil), z = topAslM, w = baseAslM
uniform vec4 u_conv_anvil[6];   // xy = anvilShiftXZ (m), zw = unused

// Active synoptic baroclinic cold-front plane (1:1 with TryGetActiveColdFrontGeometry).
uniform vec4 u_front_plane = vec4(0.0, 1.0, 999999.0, 0.0); // xy = normalXZ, z = signedDistAtCamM, w = activityFrac
uniform vec4 u_front_timing = vec4(30000.0, 14000.0, 10.0, 0.0); // x = preLenM, y = postLenM, z = squallPeakMmH

// Standing Chinook arch & Altocumulus lenticularis mountain-wave parameters.
uniform vec4 u_chinook_params = vec4(0.0, 0.98, 0.17, 0.0); // x = weight, yz = windDirXZ, w = phase

// Up to 4 live CG/IC lightning flash points illuminating storm clouds from within.
uniform int u_lightning_count = 0;
uniform vec4 u_lightning_flashes[4]; // xyz = world pos (X, ASL Y, Z), w = flash intensity [0..1]

const float EARTH_RADIUS_M = 6371000.0;
const float CLEAR_AIR_SCALE_HEIGHT_M = 2100.0; // [D] equivalent aerosol scale height (matches PrecipitationPhysics (P/Pref)^4)
const float PI_F = 3.14159265359;
const float TWO_PI_F = 6.28318530718;
const float HALF_PI_F = 1.57079632679;
// 40 deg N Colorado Rockies latitude constants (matches RockiesWeatherModel.LatitudeDeg = 40.0).
const float LAT_40_SIN = 0.64278761;
const float LAT_40_COS = 0.76604444;
// Perceptual Moon Illusion lunar angular radius = 0.659 deg (~1.32 deg diameter) [D] so maria & phases read crisply on wide-FOV monitors.
const float MOON_ANG_RAD = 0.0115;
// J2000 North Galactic Pole (RA 192.8595 deg, Dec +27.1283 deg) & Galactic Center (RA 266.405 deg, Dec -28.936 deg).
const vec3 NGP_J2000 = vec3(-0.8676661, 0.4559838, -0.1980764);
const vec3 GC_J2000 = vec3(-0.0548756, -0.4838350, -0.8734371);

float remap_clamped(float val, float lo, float hi) {
    return clamp((val - lo) / max(hi - lo, 0.0001), 0.0, 1.0);
}

float hash31(vec3 p) {
    p = fract(p * vec3(443.8975, 397.2973, 491.1871));
    p += dot(p, p.yxz + 19.19);
    return fract((p.x + p.y) * p.z);
}

// Smooth 3D value noise + FBM for fine filamentary Milky Way Great Rift dust lanes.
float vnoise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = hash31(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    return mix(mix(nx00, nx10, u.y), mix(nx01, nx11, u.y), u.z);
}

float fbm3_mw(vec3 p) {
    float v = 0.0;
    float a = 0.5;
    for (int i = 0; i < 4; i++) {
        v += a * vnoise3(p);
        p = p * 2.13 + vec3(13.7, -7.3, 19.1);
        a *= 0.5;
    }
    return v;
}

// Smooth Interleaved Gradient Noise (Jimenez 2014): zero low-frequency dot-grid clumps under TAA.
float ign_dither(vec2 pix) {
    return fract(52.9829189 * fract(dot(pix, vec2(0.06711056, 0.00583715))));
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
    float c = r0 * r0 - rt * rt;
    float disc = b * b - c;
    if (disc < 0.0) {
        return -1.0;
    }
    float sd = sqrt(disc);
    float t_near = -b - sd;
    float t_far = -b + sd;
    return (t_near > 0.0) ? t_near : ((t_far > 0.0) ? t_far : -1.0);
}

// Pressure-scaled high-altitude Colorado Rayleigh + Mie analytical sky + solar disc + crisp sidereal starfield.
vec3 eval_alpine_sky(vec3 dir, bool include_sun_and_stars) {
    vec3 sun_d = normalize(u_sun_dir);
    float mu = dot(dir, sun_d);
    float elev = dir.y;
    float sun_elev = sun_d.y;

    float day_t = smoothstep(-0.08, 0.16, sun_elev);
    float twilight_t = smoothstep(-0.14, 0.02, sun_elev) * (1.0 - smoothstep(0.02, 0.24, sun_elev));

    // Pressure scaling: AgX-calibrated high-chroma Colorado Rockies cobalt zenith & bright pale Rayleigh+Mie horizon.
    float p_scale = clamp(u_pressure_ratio, 0.55, 1.05);
    float clear_day = day_t * (1.0 - u_overcast_stratus * 0.85) * (1.0 - u_storm_dark_t * 0.92);
    vec3 rockies_cobalt = vec3(0.012, 0.072, 0.36);
    vec3 rockies_horiz = vec3(0.46, 0.64, 0.84);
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

    float zen_pow = mix(mix(0.46, 0.62, 1.0 - p_scale), 0.58, clear_day);
    float zen_t = pow(clamp(elev, 0.0, 1.0), zen_pow);
    float horiz_glow = exp(-max(elev, 0.0) * 9.0) * clear_day;

    // Rich golden-amber alpine sunset/sunrise Rayleigh-extinction glow near solar azimuth at low sun elevation.
    float anti_horiz = pow(1.0 - clamp(elev, 0.0, 1.0), 2.9);
    float sun_az_glow = pow(max(mu, 0.0), 2.8);
    vec3 sunset_band = vec3(1.85, 0.66, 0.16) * twilight_t * anti_horiz * (0.45 + 0.85 * sun_az_glow) * (1.0 - u_storm_dark_t * 0.85);

    // Subtle Mie aerosol aureole around sun disc (attenuated under overcast & thunderstorms).
    float clear_mie = (1.0 - u_overcast_stratus * 0.85) * (1.0 - u_storm_dark_t * 0.90) * day_t;
    float mie_halo = pow(max(mu, 0.0), 14.0) * 0.26 * clear_mie;
    vec3 sky_col = mix(horizon_col, deep_zenith, zen_t) + vec3(0.16, 0.20, 0.26) * horiz_glow + sunset_band + u_sun_color * mie_halo;

    // Smooth lower hemisphere transition matching ground haze without any horizon seam.
    if (elev < 0.0) {
        float down_t = pow(clamp(-elev, 0.0, 1.0), 0.35);
        vec3 ground_col = mix(u_ground_horizon_col, u_ground_bottom_col, down_t);
        sky_col = mix(horizon_col, ground_col, smoothstep(0.0, -0.05, elev));
    }

    sky_col *= u_sky_energy_mult;

    if (include_sun_and_stars && elev > -0.03) {
        // Crisp physical solar disc (0.53 deg angular diameter, softened/hidden under dense overcast or storms).
        float disc_vis = smoothstep(-0.02, 0.06, sun_elev) * (1.0 - u_overcast_stratus * 0.92) * (1.0 - u_storm_dark_t * 0.96);
        if (disc_vis > 0.01) {
            float sun_core = smoothstep(0.99975, 0.99993, mu);
            float sun_corona = pow(max(mu, 0.0), 320.0) * 1.15;
            sky_col += u_sun_color * (sun_core * 12.0 + sun_corona * 1.8) * disc_vis * max(u_sun_energy, 0.45);
        }

        // Real 40 deg N phased ~1.32 deg lunar disc [D] (Lommel-Seeliger terminator, clear basalt maria & soft radial corona).
        vec3 moon_d = normalize(u_moon_dir);
        float moon_ang_rad = length(dir - moon_d);
        float moon_vis_mask = smoothstep(-0.02, 0.04, moon_d.y) * smoothstep(-0.02, 0.02, elev) * (1.0 - u_storm_dark_t * 0.94);
        if (moon_vis_mask > 0.005) {
            // Pressure-scaled atmospheric airmass extinction & warm horizon reddening for the Moon.
            float moon_airmass = 1.0 / max(moon_d.y + 0.025 * exp(-11.0 * max(moon_d.y, 0.0)), 0.055);
            vec3 moon_ext = exp(-vec3(0.055, 0.095, 0.175) * max(moon_airmass * p_scale - 1.0, 0.0));

            // Soft radial atmospheric moonlight corona halo around the lunar disc at night/twilight.
            float night_aureole_w = (1.0 - day_t * 0.94) * (1.0 - u_overcast_stratus * 0.60);
            float halo_d = max(moon_ang_rad - MOON_ANG_RAD * 0.85, 0.0);
            float moon_aureole = (exp(-halo_d * 24.0) * 0.24 + exp(-halo_d * 5.2) * 0.042)
                * u_moon_flux * night_aureole_w * moon_vis_mask;
            sky_col += vec3(0.62, 0.74, 0.96) * mix(vec3(1.0), moon_ext, 0.75) * moon_aureole;

            if (moon_ang_rad < MOON_ANG_RAD * 1.15) {
                vec3 ref_up = (abs(moon_d.y) < 0.98) ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
                vec3 m_right = normalize(cross(ref_up, moon_d));
                vec3 m_up = cross(moon_d, m_right);
                vec2 mp = vec2(dot(dir, m_right), dot(dir, m_up)) / MOON_ANG_RAD;
                float r2 = dot(mp, mp);
                float limb_mask = 1.0 - smoothstep(0.93, 1.03, sqrt(r2));
                if (limb_mask > 0.001) {
                    float nz = sqrt(max(1.0 - min(r2, 1.0), 0.0));
                    vec3 sphere_n = normalize(-moon_d * nz + m_right * mp.x + m_up * mp.y);
                    float ndl = dot(sphere_n, sun_d);
                    // Lunar opposition-backscatter (Lommel-Seeliger) keeps sunlit limb crisp & evenly bright.
                    float sunlit = smoothstep(-0.035, 0.075, ndl) * (0.36 + 0.64 * pow(max(ndl, 0.0), 0.40));
                    float earthshine = 0.015 * (1.0 - day_t) * (1.0 - smoothstep(0.0, 0.2, ndl));
                    // Realistic selenographic basalt maria (Imbrium, Serenitatis, Tranquillitatis, Procellarum, Crisium) vs bright cratered highlands.
                    float mare_imbrium = exp(-dot(mp - vec2(-0.24, 0.28), mp - vec2(-0.24, 0.28)) * 7.5);
                    float mare_procell = exp(-dot(mp - vec2(-0.46, -0.04), mp - vec2(-0.46, -0.04)) * 5.8);
                    float mare_seren = exp(-dot(mp - vec2(0.16, 0.24), mp - vec2(0.16, 0.24)) * 11.0);
                    float mare_tranq = exp(-dot(mp - vec2(0.28, -0.02), mp - vec2(0.28, -0.02)) * 9.5);
                    float mare_fecund = exp(-dot(mp - vec2(0.46, -0.22), mp - vec2(0.46, -0.22)) * 13.0);
                    float mare_crisium = exp(-dot(mp - vec2(0.60, 0.20), mp - vec2(0.60, 0.20)) * 28.0);
                    float mare_nubium = exp(-dot(mp - vec2(-0.18, -0.34), mp - vec2(-0.18, -0.34)) * 11.0);
                    float basin_sum = clamp(mare_imbrium + mare_procell * 0.85 + mare_seren * 0.90 + mare_tranq * 0.92 + mare_fecund * 0.72 + mare_crisium * 0.88 + mare_nubium * 0.65, 0.0, 1.0);
                    float fine_detail = fbm3_mw(vec3(mp * 3.8, nz * 2.5));
                    float mare_mask = smoothstep(0.24, 0.78, basin_sum + (fine_detail - 0.5) * 0.34);
                    // High-contrast basalt seas (0.52) vs bright highlands (1.00) kept below AgX highlight clip so maria stay vivid!
                    float mare_albedo = mix(0.98 + (fine_detail - 0.5) * 0.14, 0.50 + fine_detail * 0.12, mare_mask);
                    float moon_gain = mix(2.55, 0.58, day_t) * (1.0 - u_overcast_stratus * 0.80);
                    vec3 lunar_col = vec3(0.95, 0.96, 0.99) * moon_ext * (sunlit * mare_albedo + earthshine) * moon_gain;
                    // Blend cleanly onto clear sky (occludes stars behind the dark unlit limb!).
                    sky_col = mix(sky_col, sky_col * day_t + lunar_col, limb_mask * moon_vis_mask);
                }
            }
        }

        // Real 40 deg N Yale/Hipparcos Bright Star Catalog + 62.87 deg Milky Way + Schaefer (1990) limiting magnitude.
        if (elev > 0.005 && u_star_limiting_mag > -1.0 && moon_ang_rad > MOON_ANG_RAD * 0.96) {
            // Exact inverse of RockiesWeatherModel 40 deg N horizontal transform -> J2000 equatorial unit vector c_dir.
            float cd_ch = LAT_40_COS * dir.y + LAT_40_SIN * dir.z;
            float cd_sh = -dir.x;
            float sd = clamp(LAT_40_SIN * dir.y - LAT_40_COS * dir.z, -1.0, 1.0);
            float cl = cos(u_lst_rad);
            float sl = sin(u_lst_rad);
            vec3 c_dir = normalize(vec3(cl * cd_ch + sl * cd_sh, sd, sl * cd_ch - cl * cd_sh));

            // Per-pixel Schaefer (1990) / Krisciunas & Schaefer (1991) atmospheric airmass, lunar glare & local light adaptation.
            float airmass = 1.0 / max(dir.y + 0.025 * exp(-11.0 * dir.y), 0.06);
            float ext_mag = 0.20 * (airmass - 1.0);
            float moon_glare_mag = u_moon_flux * smoothstep(-0.02, 0.12, moon_d.y) * 2.40 * exp(-moon_ang_rad * 4.2);
            float adapt_loss_mag = 1.45 * log2(1.0 + max(u_local_adaptation_lux, 0.0) * 1.5);
            float m_lim = u_star_limiting_mag - ext_mag - moon_glare_mag - adapt_loss_mag;

            if (m_lim > -1.2) {
                float ra = mod(atan(c_dir.z, c_dir.x), TWO_PI_F);
                float dec = asin(clamp(c_dir.y, -1.0, 1.0));
                float u_star = ra / TWO_PI_F;
                float v_star = clamp((HALF_PI_F - dec) / PI_F, 0.0, 0.9999);

                float fx = u_star * 1024.0 - 0.5;
                float fy = v_star * 512.0 - 0.5;
                int ix0 = int(floor(fx));
                int iy0 = int(floor(fy));

                vec3 star_col = vec3(0.0);
                for (int dy = 0; dy <= 1; dy++) {
                    int ty = clamp(iy0 + dy, 0, 511);
                    float dec_t = HALF_PI_F - (float(ty) + 0.5) * (PI_F / 512.0);
                    float sin_dt = sin(dec_t);
                    float cos_dt = cos(dec_t);
                    for (int dx = 0; dx <= 1; dx++) {
                        int tx = (ix0 + dx + 1024) % 1024;
                        vec4 s = texelFetch(u_star_catalog_tex, ivec2(tx, ty), 0);
                        if (s.a > 0.002) {
                            float mag = 6.5 - s.a * 8.0;
                            float vis_gate = smoothstep(m_lim + 0.35, m_lim - 0.80, mag);
                            if (vis_gate > 0.001) {
                                float ra_t = (float(tx) + 0.5) * (TWO_PI_F / 1024.0);
                                vec3 t_dir = vec3(cos_dt * cos(ra_t), sin_dt, cos_dt * sin(ra_t));
                                float ang_deg = degrees(length(c_dir - t_dir));
                                float bright_t = clamp((2.8 - mag) / 4.2, 0.0, 1.0);
                                float r_deg = mix(0.052, 0.105, bright_t);
                                float psf = exp(-(ang_deg * ang_deg) / (r_deg * r_deg));
                                float flux = pow(10.0, -0.28 * (mag - 0.5)) * 7.20;
                                star_col = max(star_col, s.rgb * flux * psf * vis_gate);
                            }
                        }
                    }
                }

                // Delicate powdery J2000 galactic-plane Milky Way dust glow (faint unresolved star-dust grain + crisp dark Great Rift).
                float mw_vis = smoothstep(4.9, 6.2, m_lim) * smoothstep(0.04, 0.24, elev) * (1.0 - u_overcast_stratus * 0.92);
                vec3 mw_col = vec3(0.0);
                if (mw_vis > 0.005) {
                    float gal_lat = asin(clamp(dot(c_dir, NGP_J2000), -1.0, 1.0));
                    float band = exp(-pow(gal_lat / 0.18, 2.0));
                    float core_boost = 0.50 + 0.50 * clamp(dot(c_dir, GC_J2000) * 0.5 + 0.5, 0.0, 1.0);
                    float dust_coarse = fbm3_mw(c_dir * 7.5);
                    float dust_fine = fbm3_mw(c_dir * 22.0 + vec3(dust_coarse * 1.5));
                    float great_rift = 1.0 - 0.84 * exp(-pow((gal_lat + (dust_coarse - 0.5) * 0.05) / 0.042, 2.0)) * smoothstep(0.28, 0.70, dust_fine);
                    float star_clouds = 0.42 + 0.58 * smoothstep(0.30, 0.78, dust_fine);
                    // High-frequency unresolved star-dust grain so it reads as powdery distant starlight, never a painted cloud.
                    float dust_grain = hash31(floor(c_dir * 360.0)) * 0.65 + hash31(floor(c_dir * 620.0 + 19.3)) * 0.35;
                    float powdery_stars = 0.50 + 0.50 * smoothstep(0.34, 0.92, dust_grain);
                    mw_col = vec3(0.085, 0.090, 0.105) * band * core_boost * great_rift * star_clouds * powdery_stars * 0.105 * mw_vis;
                }

                float horizon_star_fade = smoothstep(0.005, 0.06, elev);
                sky_col += (star_col + mw_col) * horizon_star_fade;
            }
        }
    }

    return max(sky_col, vec3(0.0));
}

// Evaluates volumetric cloud density, local precipitation/virga darkening, billow contrast, and height fraction.
void sample_cloud_density(
    vec3 world_p,
    float detail_lod,
    bool cheap_shadow,
    out float density,
    out float height_frac,
    out float storm_darkness,
    out float billow_fold)
{
    float h_asl = world_p.y;
    float base_h = u_lcl_asl_m;
    float top_h = max(u_cloud_top_asl_m, base_h + 1500.0);
    float layer_span = top_h - base_h;
    float hf = clamp((h_asl - base_h) / layer_span, 0.0, 1.0);
    height_frac = hf;
    storm_darkness = 0.0;
    billow_fold = 0.5;

    // 1. Fair-weather cumulus + upslope/winter stratus baseline. The model cloudCover is the cloudy volume fraction at the
    // peak-fraction height: u_cloud_shape_tex.r is rank-normalized (uniform on [0,1]), so shaped > 0 on exactly that fraction.
    float cum_env = smoothstep(0.0, 0.12, hf) * (1.0 - smoothstep(0.55, 1.0, hf));
    float stratus_env = smoothstep(0.0, 0.10, hf) * (1.0 - smoothstep(0.58, 1.0, hf));
    vec2 bg_adv_xz = world_p.xz - u_wind_advect_xz;
    vec2 bg_rot = mat2(vec2(0.8660254, 0.50), vec2(-0.50, 0.8660254)) * bg_adv_xz;
    vec3 macro_p = vec3(bg_rot.x * 0.000053, (h_asl - base_h) * 0.00011, bg_rot.y * 0.000053);
    float macro_cov = vnoise3(macro_p * 1.43 + vec3(4.1, 1.9, 6.7)) * 0.65
                    + vnoise3(macro_p * 3.11 + vec3(11.3, 4.7, 2.1)) * 0.35;
    float cov = clamp(u_base_coverage * mix(0.62, 1.38, macro_cov), 0.0, 1.0) * mix(cum_env, stratus_env, u_overcast_stratus);
    float dens_scale = mix(0.0085, 0.0075, u_overcast_stratus);
    float carve_strength = mix(0.46, 0.24, u_overcast_stratus);
    float use_advect = 1.0;

    // 2. Active cold-front deck: high wispy Cirrus -> mid Altostratus -> dense Nimbostratus squall wall.
    float front_act = u_front_plane.w;
    if (front_act > 0.001) {
        float signed_d = u_front_plane.z + dot(world_p.xz - u_cam_world_pos.xz, u_front_plane.xy);
        float pre_len = max(u_front_timing.x, 4000.0);
        float post_len = max(u_front_timing.y, 2000.0);

        float cirrus_zone = smoothstep(pre_len * 1.15, pre_len * 0.45, signed_d)
            * smoothstep(pre_len * 0.05, pre_len * 0.35, signed_d);
        float cirrus_alt = smoothstep(7200.0, 8400.0, h_asl) * (1.0 - smoothstep(9600.0, 10800.0, h_asl));
        float cirrus_cov = cirrus_zone * cirrus_alt * 0.68 * front_act;

        float alto_zone = smoothstep(pre_len * 0.70, pre_len * 0.05, signed_d)
            * smoothstep(-post_len * 0.85, -post_len * 0.10, signed_d);
        float alto_alt = smoothstep(4400.0, 5400.0, h_asl) * (1.0 - smoothstep(7000.0, 8400.0, h_asl));
        float alto_cov = alto_zone * alto_alt * 0.84 * front_act;

        float squall_w = exp(-pow(signed_d / (0.28 * post_len + 1800.0), 2.0)) * front_act;
        float squall_alt = smoothstep(base_h - 150.0, base_h + 280.0, h_asl) * (1.0 - smoothstep(6400.0, 8400.0, h_asl));
        float squall_cov = squall_w * squall_alt * 0.96;

        float front_cov = max(max(cirrus_cov, alto_cov), squall_cov);
        if (front_cov > cov) {
            cov = front_cov;
            dens_scale = mix(0.0030, 0.0095, clamp(squall_w + alto_zone * 0.40, 0.0, 1.0));
            carve_strength = 0.28;
        }
        storm_darkness = max(storm_darkness, squall_w * 0.78);
    }

    // 3. Standing Chinook arch & Altocumulus lenticularis mountain-wave bands (smooth sculpted lenses!).
    float chinook_w = u_chinook_params.x;
    float is_lenticular = 0.0;
    if (chinook_w > 0.01) {
        vec2 wdir = u_chinook_params.yz;
        vec2 wperp = vec2(-wdir.y, wdir.x);
        float along = dot(world_p.xz, wdir);
        float across = dot(world_p.xz, wperp);
        // Primary leeward Chinook arch band + secondary standing wave ridges with slight cross-ridge bow.
        float wave = 0.5 + 0.5 * sin(along * 0.00068 + sin(across * 0.00018) * 0.75 + u_chinook_params.w);
        float lens_alt = smoothstep(4900.0, 5450.0, h_asl) * (1.0 - smoothstep(6150.0, 6900.0, h_asl));
        float lens_cov = smoothstep(0.28, 0.82, wave) * lens_alt * chinook_w * 0.88;
        if (lens_cov > cov) {
            cov = lens_cov;
            height_frac = clamp((h_asl - 4900.0) / 2000.0, 0.0, 1.0);
            dens_scale = 0.0085;
            carve_strength = 0.14; // Sleek smooth lenticular contours (not puffy cauliflower)
            use_advect = 0.15;     // Standing mountain wave locked to topography
            is_lenticular = 1.0;
        }
    }

    // 4. Localized 3-stage convective Cumulonimbus thunderheads + down-shear anvils + dark rain/virga curtains.
    float virga_density = 0.0;
    int count = min(u_conv_count, 6);
    for (int i = 0; i < count; i++) {
        vec4 pr = u_conv_pos_rad[i];
        vec4 meta = u_conv_meta[i];
        vec2 anvil = u_conv_anvil[i].xy;
        float core_r = max(pr.z, 900.0);
        float peak_p = pr.w;
        float stage = meta.y;
        float cell_base = meta.w;
        float cell_top = max(meta.z, cell_base + 3000.0);

        // Dark rain/virga curtain shaft beneath mature convective storm cores (between ground and cell_base).
        if (h_asl < cell_base && peak_p > 5.0 && stage >= 0.5) {
            float d_core = length(world_p.xz - pr.xy);
            float shaft_r = core_r * 0.72;
            if (d_core < shaft_r * 1.25) {
                float shaft_mask = 1.0 - smoothstep(shaft_r * 0.22, shaft_r * 1.25, d_core);
                float shaft_h = smoothstep(cell_base - 1700.0, cell_base - 40.0, h_asl);
                float streak = 0.62 + 0.38 * sin(world_p.x * 0.011 + world_p.z * 0.009) * cos(world_p.x * 0.007 - world_p.z * 0.013);
                float rain_str = clamp((peak_p - 5.0) / 32.0, 0.0, 1.0) * (stage > 1.5 ? 0.55 : 1.0);
                virga_density = max(virga_density, shaft_mask * shaft_h * rain_str * streak * 0.0024);
                storm_darkness = max(storm_darkness, shaft_mask * rain_str * 0.94);
            }
            continue;
        }

        if (h_asl < cell_base - 120.0 || h_asl > cell_top + 250.0) {
            continue;
        }

        float chf = clamp((h_asl - cell_base) / max(cell_top - cell_base, 1200.0), 0.0, 1.0);
        float anvil_t = smoothstep(0.56, 0.94, chf);
        vec2 center_xz = pr.xy + anvil * anvil_t;
        float d_cell = length(world_p.xz - center_xz);

        float stage_anvil = clamp(stage * 0.65, 0.0, 1.0);
        float eff_r = core_r * mix(1.0, 2.45, anvil_t * stage_anvil);
        if (d_cell > eff_r * 1.55) {
            continue;
        }

        float radial = 1.0 - smoothstep(eff_r * 0.24, eff_r * 1.42, d_cell);
        float dome_profile = smoothstep(0.0, 0.09, chf) * (1.0 - smoothstep(0.76, 1.0, chf));
        float core_keep = (stage > 1.5) ? mix(0.45, 1.0, anvil_t) : 1.0;
        // Keep peak coverage <= 0.88 so 3D Worley billows sculpt bold churning thunderhead towers & mammatus bases!
        float cell_cov = radial * dome_profile * core_keep * 0.88;
        if (cell_cov > cov) {
            cov = cell_cov;
            height_frac = chf;
            dens_scale = max(dens_scale, mix(0.0095, 0.0078, anvil_t));
            carve_strength = 0.42;
        }
        // Concentrated darkness at the rain base (chf < 0.35), clearing sharply into sunlit cauliflower towers above!
        storm_darkness = max(storm_darkness, radial * clamp(peak_p / 22.0, 0.55, 1.0) * (1.0 - smoothstep(0.18, 0.56, chf)));
    }

    if (cov <= 0.015) {
        density = virga_density;
        return;
    }

    // World-locked rebase-safe isotropic 3D Perlin-Worley base shape with positive Schneider Worley carving.
    vec2 adv_xz = world_p.xz - u_wind_advect_xz * use_advect;
    vec2 rot_adv = mat2(vec2(0.8660254, 0.50), vec2(-0.50, 0.8660254)) * adv_xz;
    vec3 warp_p = vec3(rot_adv.x * 0.000053, (h_asl - base_h) * 0.00011, rot_adv.y * 0.000053);
    float warp_x = (vnoise3(warp_p + vec3(1.7, 3.1, 7.3)) - 0.5) * 0.34
                 + (vnoise3(warp_p * 2.17 + vec3(9.4, 2.5, 4.1)) - 0.5) * 0.14;
    float warp_z = (vnoise3(warp_p + vec3(8.3, 5.7, 2.9)) - 0.5) * 0.34
                 + (vnoise3(warp_p * 2.17 + vec3(3.2, 6.8, 11.4)) - 0.5) * 0.14;
    vec3 domain_warp = vec3(warp_x, (warp_x + warp_z) * 0.08, warp_z);

    // Larger bold billowing Rockies cumulus puffs in fair weather instead of tiny repetitive popcorn.
    float fair_cum_t = (1.0 - smoothstep(0.05, 0.35, u_storm_dark_t)) * (1.0 - smoothstep(0.10, 0.45, u_overcast_stratus));
    float base_freq_xz = mix(mix(0.00022, 0.000175, u_overcast_stratus), 0.000145, fair_cum_t);
    float base_freq_y = mix(mix(0.00030, 0.00024, u_overcast_stratus), 0.00023, fair_cum_t);
    vec3 base_uvw = is_lenticular > 0.5
        ? vec3(adv_xz.x * 0.000095, (h_asl - 4900.0) * 0.00042, adv_xz.y * 0.000095) + domain_warp * 0.28
        : vec3(rot_adv.x * base_freq_xz, (h_asl - base_h) * base_freq_y, rot_adv.y * base_freq_xz) + domain_warp;
    vec4 n = textureLod(u_cloud_shape_tex, base_uvw, clamp(detail_lod, 0.0, 2.5));
    float low_fbm = n.g * 0.625 + n.b * 0.25 + n.a * 0.125;
    // Percentile threshold selects exactly `cov` of the volume; Worley carving then only erodes the density ramp at cloud edges.
    float ramp = remap_clamped(n.r, 1.0 - cov, 1.0);
    float shaped = remap_clamped(ramp, (1.0 - low_fbm) * carve_strength * 0.5, 1.0);

    if (shaped <= 0.001) {
        density = virga_density;
        return;
    }

    // High-frequency Worley billow erosion (crisp cottony cauliflower lobes on cumulus & turbulent storm folds, smooth on lenticulars).
    float eroded = shaped;
    billow_fold = clamp(low_fbm * 1.15 - 0.10, 0.0, 1.0);
    float detail_fade = 1.0 - clamp(detail_lod, 0.0, 1.0);
    if (!cheap_shadow && is_lenticular < 0.5 && detail_fade > 0.01 && shaped < 0.92) {
        vec3 det_uvw = vec3(rot_adv.x * 0.00108, (h_asl - base_h) * 0.00135 + u_time * 0.0012, rot_adv.y * 0.00108) + domain_warp * 0.65;
        vec3 dn = textureLod(u_cloud_detail_tex, det_uvw, clamp(detail_lod, 0.0, 2.0)).rgb;
        float high_fbm = dn.r * 0.625 + dn.g * 0.25 + dn.b * 0.125;
        float detail_mod = mix(high_fbm, 1.0 - high_fbm, clamp(height_frac * 2.4, 0.0, 1.0));
        float erosion_amt = mix(0.40, 0.18, u_overcast_stratus) * detail_fade * smoothstep(0.0, 0.4, shaped);
        eroded = remap_clamped(shaped, detail_mod * erosion_amt, 1.0);
        // Smooth outer cauliflower silhouette without harsh step cliffs that cause 2x2 half-res checkerboard edges.
        eroded = pow(eroded, mix(0.88, 0.98, u_overcast_stratus));
        billow_fold = clamp(low_fbm * 0.60 + high_fbm * 0.55 - 0.08, 0.0, 1.0);
    }

    density = max(eroded * dens_scale, virga_density);
}

// 4-tap directional shadow march toward the sun for dramatic sunlit tops vs sculpted dark cloud bases.
float sample_sun_optical_depth(vec3 world_p, vec3 sun_d, float jitter) {
    float step_len = 140.0;
    float od = 0.0;
    vec3 p = world_p;
    for (int s = 0; s < 4; s++) {
        float ds = step_len * (1.0 + float(s) * 0.95);
        p += sun_d * (ds * (0.90 + 0.10 * jitter));
        float d;
        float hf;
        float sd;
        float bf;
        sample_cloud_density(p, 2.5, true, d, hf, sd, bf);
        od += d * ds;
    }
    return od;
}

void sky() {
    vec3 dir = normalize(EYEDIR);

    // Fast cubemap radiance pass for ambient/reflection IBL (zero expensive raymarch!).
    if (AT_CUBEMAP_PASS) {
        vec3 base_sky = eval_alpine_sky(dir, false);
        float day_vis = smoothstep(-0.07, 0.10, normalize(u_sun_dir).y);
        vec3 storm_ibl_floor = vec3(0.045, 0.052, 0.065) * day_vis;
        vec3 fog_lin = pow(max(u_fog_color, vec3(0.0)), vec3(2.2));
        vec3 cloud_tint = mix(u_sky_horizon_tint * u_sky_energy_mult, max(fog_lin, storm_ibl_floor), u_storm_dark_t);
        float cover_w = clamp(u_base_coverage * 0.45 + u_overcast_stratus * 0.35 + u_storm_dark_t * 0.45, 0.0, 0.90);
        vec3 cubemap_col = mix(base_sky, cloud_tint, cover_w * smoothstep(-0.05, 0.25, dir.y));
        COLOR = max(cubemap_col, storm_ibl_floor * u_storm_dark_t * smoothstep(-0.20, 0.15, dir.y));
        ALPHA = 1.0;
    } else if (AT_HALF_RES_PASS) {
        // Half-resolution volumetric cloud raymarch with smooth IGN dither (zero dot-grid stippling, TAA-refined).
        if (dir.y <= -0.02) {
            COLOR = vec3(0.0);
            ALPHA = 0.0;
        } else {
            float cam_asl = u_cam_world_pos.y;
            float shell_bottom = max(cam_asl + 80.0, u_lcl_asl_m - 1200.0);
            float shell_top = max(u_cloud_top_asl_m + 400.0,
                u_conv_count > 0 ? 12200.0 :
                (u_front_plane.w > 0.05 ? 10800.0 :
                (u_chinook_params.x > 0.05 ? 7200.0 : u_cloud_top_asl_m + 500.0)));

            float t0 = (cam_asl < shell_bottom)
                ? intersect_altitude_shell(cam_asl, dir.y, shell_bottom)
                : 80.0;
            float t1 = intersect_altitude_shell(cam_asl, dir.y, shell_top);

            if (t0 < 0.0 || t1 <= t0) {
                COLOR = vec3(0.0);
                ALPHA = 0.0;
            } else {
                // Bring low-angle horizon max_dist in smoothly (~48-55 km) so distant clouds dissolve seamlessly.
                float max_dist = mix(52000.0, 34000.0, smoothstep(0.02, 0.22, dir.y));
                t0 = min(t0, max_dist);
                t1 = min(t1, max_dist);
                float span = t1 - t0;

                if (span <= 60.0) {
                    COLOR = vec3(0.0);
                    ALPHA = 0.0;
                } else {
                    int steps = (dir.y < 0.22) ? 64 : 56;
                    // Exact integer pixel coordinates for Jimenez IGN (zero diagonal aliasing).
                    vec2 ipix = floor(SCREEN_UV * u_half_res_size);
                    float dither = fract(ign_dither(ipix) + u_frame_jitter);
                    float dither2 = fract(ign_dither(ipix + vec2(17.0, 31.0)) + u_frame_jitter * 0.618034);

                    vec3 sun_d = normalize(u_sun_dir);
                    float cos_theta = dot(dir, sun_d);
                    float day_vis = smoothstep(-0.07, 0.10, sun_d.y);

                    // Unit-mean normalized 2-octave Wrenninge multi-scattering phase lobes.
                    float phase_0 = dual_hg_phase(cos_theta, 0.78, -0.28, 0.70);
                    float phase_1 = dual_hg_phase(cos_theta, 0.36, -0.14, 0.62);

                    // Enrich warm golden-amber sunlight on cumulus & cloud undersides during low-sun golden hour!
                    float golden_t = smoothstep(-0.04, 0.03, sun_d.y) * (1.0 - smoothstep(0.06, 0.18, sun_d.y)) * (1.0 - u_storm_dark_t * 0.85);
                    vec3 golden_sun_tint = mix(vec3(1.0), vec3(1.42, 0.72, 0.32), golden_t);
                    vec3 base_sun_rad = u_sun_color * golden_sun_tint * max(u_sun_energy, 0.35) * day_vis;

                    vec3 fair_amb_top = vec3(0.68, 0.82, 1.02);
                    vec3 fair_amb_bot = vec3(0.12, 0.19, 0.34);
                    vec3 overcast_amb_top = vec3(0.30, 0.35, 0.43);
                    vec3 overcast_amb_bot = vec3(0.08, 0.10, 0.15);
                    // Sculpted moody thunderstorm contrast polarity: dark slate-charcoal storm bellies (~0.045-0.070 linear after u_sky_energy_mult)
                    // beneath smoky slate crevices & upper folds (~0.095-0.130 linear) — dramatic relief, NOT pitch black!
                    vec3 storm_amb_top = vec3(0.24, 0.275, 0.33);
                    vec3 storm_amb_bot = vec3(0.135, 0.152, 0.180);
                    vec3 amb_top = mix(fair_amb_top, overcast_amb_top, u_overcast_stratus * 0.65);
                    amb_top = mix(amb_top, storm_amb_top, u_storm_dark_t) * u_sky_energy_mult;
                    vec3 amb_bot = mix(fair_amb_bot, overcast_amb_bot, u_overcast_stratus * 0.65);
                    amb_bot = mix(amb_bot, storm_amb_bot, u_storm_dark_t) * u_sky_energy_mult;

                    vec3 accum_light = vec3(0.0);
                    float trans = 1.0;
                    float weighted_dist = 0.0;
                    float weight_sum = 0.0;

                    // Mild quadratic step distribution with gentle 0.22*ds centered jitter (eliminates 2x2 checkerboard edge stippling!).
                    float inv_steps = 1.0 / float(steps);
                    for (int i = 0; i < 64; i++) {
                        if (i >= steps || trans < 0.015) {
                            break;
                        }
                        float u0 = float(i) * inv_steps;
                        float u1 = float(i + 1) * inv_steps;
                        float f0 = mix(u0, u0 * u0, 0.32);
                        float f1 = mix(u1, u1 * u1, 0.32);
                        float ds = (f1 - f0) * span;
                        float t = t0 + f0 * span + ds * dither;

                        vec3 pos = u_cam_world_pos + dir * t;
                        float dist_lod = clamp(t / 8000.0, 0.0, 2.5);

                        float dens;
                        float hf;
                        float sdark;
                        float bfold;
                        sample_cloud_density(pos, dist_lod, false, dens, hf, sdark, bfold);

                        if (dens > 0.00002) {
                            float step_od = dens * ds;
                            float step_t = exp(-step_od);

                            float sun_od = (day_vis > 0.01) ? sample_sun_optical_depth(pos, sun_d, dither2) : 10.0;
                            // Beer-Powder edge sculpting for crisp cauliflower creases & bright sunlit edges.
                            float powder = 0.38 + 0.62 * (1.0 - exp(-step_od * 2.2 - sun_od * 1.1));
                            float atten_0 = exp(-sun_od * 0.95);
                            float atten_1 = exp(-sun_od * 0.24) * 0.48;
                            // Beer-Lambert sun transmittance through the cloud above this sample sets brightness in every regime:
                            // sunlit tops and thin edges get the full direct beam, bases under ~1 km of cloud get ~0 direct light.
                            float tower_sun_t = smoothstep(0.35, 0.75, hf);
                            vec3 local_sun_rad = base_sun_rad * 3.50;
                            float local_sdark = sdark * (1.0 - tower_sun_t * 0.35);
                            vec3 direct_scatter = local_sun_rad * (atten_0 * phase_0 * powder + atten_1 * phase_1)
                                * (1.0 - local_sdark * 0.85);

                            // Height- and Worley-billow-graded ambient sky bounce: brooding charcoal bellies under smoky silver-slate crevices!
                            float height_light = smoothstep(0.04, 0.85, hf);
                            float storm_fold = pow(smoothstep(0.12, 0.86, bfold), 1.35);
                            float fold_relief = mix(height_light, clamp(height_light * 0.24 + storm_fold * 0.82, 0.0, 1.0), u_storm_dark_t);
                            vec3 local_amb_top = mix(amb_top, vec3(0.26, 0.30, 0.36) * u_sky_energy_mult, u_storm_dark_t * tower_sun_t * 0.45);
                            float amb_od_floor = mix(0.42, 0.30, u_storm_dark_t);
                            vec3 amb = mix(amb_bot, local_amb_top, fold_relief)
                                * mix(1.0, 0.68, local_sdark * (1.0 - bfold * 0.55))
                                * (amb_od_floor + (1.0 - amb_od_floor) * exp(-sun_od * 0.38));
                            // Fiery amber/gold alpenglow on low-sun cloud undersides during golden hour!
                            amb += vec3(1.10, 0.44, 0.14) * golden_t * (1.0 - height_light * 0.75) * (0.35 + 0.65 * pow(max(cos_theta, 0.0), 2.0)) * 0.48;

                            // Electric blue-white in-cloud lightning bloom right around bolt entry into dark storm base
                            // (sculpted by Worley cloud folds so surrounding thunderheads stay brooding dark charcoal-slate!).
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
                            vec3 integ = sample_rad * (1.0 - step_t);
                            accum_light += trans * integ;

                            float w = trans * (1.0 - step_t);
                            weighted_dist += t * w;
                            weight_sum += w;
                            trans *= step_t;
                        }
                    }

                    float opacity = clamp(1.0 - trans, 0.0, 1.0);
                    if (opacity > 0.002) {
                        float mean_dist = weighted_dist / max(weight_sum, 0.0001);
                        // Smooth exponential haze dissolve so distant clouds fade cleanly instead of forming radial perspective spokes.
                        float dist_fade = exp(-max(mean_dist - 18000.0, 0.0) / 18000.0)
                                        * (1.0 - smoothstep(max_dist * 0.56, max_dist * 0.96, mean_dist));
                        // Aerial perspective toward the horizon sky: Koschmieder airlight along the slant path through an
                        // exponential aerosol atmosphere (equivalent scale height 2.1 km), using the same clear-air sigma as the terrain fog.
                        float slant_sin = max(dir.y, 0.02);
                        float haze_od = u_clear_air_sigma * (CLEAR_AIR_SCALE_HEIGHT_M / slant_sin) * (1.0 - exp(-mean_dist * slant_sin / CLEAR_AIR_SCALE_HEIGHT_M));
                        float haze_t = 1.0 - exp(-haze_od);
                        float horiz_fade = smoothstep(0.0, 0.02, dir.y) * dist_fade;
                        vec3 horiz_sky = eval_alpine_sky(vec3(dir.x, max(dir.y, 0.02), dir.z), false);
                        vec3 premul_col = mix(accum_light, horiz_sky * opacity, clamp(haze_t, 0.0, 1.0));
                        COLOR = premul_col * horiz_fade;
                        ALPHA = opacity * horiz_fade;
                    } else {
                        COLOR = vec3(0.0);
                        ALPHA = 0.0;
                    }
                }
            }
        }
    } else {
        // Full-resolution final pass: razor-sharp sky + solar disc + stars occluded cleanly by volumetric clouds.
        vec3 base_sky = eval_alpine_sky(dir, true);
        vec4 cloud = HALF_RES_COLOR;
        float cloud_a = clamp(cloud.a, 0.0, 1.0);
        COLOR = base_sky * (1.0 - cloud_a) + cloud.rgb;
        ALPHA = 1.0;
    }
}
