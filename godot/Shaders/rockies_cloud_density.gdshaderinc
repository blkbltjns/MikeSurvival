// Density in inverse metres. Both the sky and the ground shadow map use
// the same model heights, optical coefficients, advection and noise domains.
uniform sampler3D u_cloud_lattice : filter_linear, repeat_enable;
uniform sampler3D u_cloud_shape_tex : filter_linear_mipmap, repeat_enable;
uniform sampler3D u_cloud_detail_tex : filter_linear_mipmap, repeat_enable;
uniform vec3 u_cam_world_pos = vec3(0.0, 2900.0, 0.0);
// XY/ZW store the two independently wrapped octaves in each domain.
uniform vec4 u_group_phase = vec4(0.0);
uniform vec4 u_warp_phase = vec4(0.0);
uniform vec4 u_shape_phase = vec4(0.0);
uniform float u_storm_dark_t = 0.0;
uniform float u_lcl_asl_m = 3700.0;
uniform float u_cloud_top_asl_m = 6800.0;
uniform float u_base_coverage = 0.35;
uniform float u_overcast_stratus = 0.0;
uniform int u_conv_count = 0;
uniform vec4 u_conv_pos_rad[6]; // xy = world center XZ (m), z = coreRadiusM, w = peakPrecipMmH
uniform vec4 u_conv_meta[6];    // x = ageFrac, y = stage (0 Cumulus / 1 Mature / 2 DissipatingAnvil), z = topAslM, w = baseAslM
uniform vec4 u_conv_anvil[6];   // xy = anvilShiftXZ (m), zw = unused
uniform vec4 u_front_plane = vec4(0.0, 1.0, 999999.0, 0.0); // xy = normalXZ, z = signedDistAtCamM, w = activityFrac
uniform vec4 u_front_timing = vec4(30000.0, 14000.0, 10.0, 0.0); // x = preLenM, y = postLenM, z = squallPeakMmH
uniform vec4 u_chinook_params = vec4(0.0, 0.98, 0.17, 0.0); // x = weight, yz = windDirXZ, w = phase
uniform float u_detail_phase;

float remap_clamped(float val, float lo, float hi) {
    return clamp((val - lo) / max(hi - lo, 0.0001), 0.0, 1.0);
}

float cloud_lattice_noise(vec3 p) {
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    return textureLod(u_cloud_lattice, (floor(p) + u + vec3(0.5)) / 64.0, 0.0).r;
}

// Evaluates volumetric cloud density, local precipitation/virga darkening, billow contrast, and height fraction.
void sample_cloud_density(
    vec3 world_p,
    float footprint_m,
    bool cheap_shadow,
    bool probe_only,
    out float density,
    out float height_frac,
    out float storm_darkness,
    out float billow_fold)
{
    vec2 rel_xz = world_p.xz - u_cam_world_pos.xz;
    float local_radius = world_p.y + 6371000.0;
    float horizontal_sq = dot(rel_xz, rel_xz);
    float h_asl = world_p.y + horizontal_sq / (sqrt(local_radius * local_radius + horizontal_sq) + local_radius);
    float base_h = u_lcl_asl_m;
    float top_h = u_cloud_top_asl_m;
    float layer_span = top_h - base_h;
    float hf = clamp((h_asl - base_h) / layer_span, 0.0, 1.0);
    height_frac = hf;
    storm_darkness = 0.0;
    billow_fold = 0.5;

    // Group boundary-layer thermals into coherent macro-scale cumulus banks separated by wide clear blue-sky gaps [D].
    float cov = 0.0;
    float liquid_fraction = 1.0;
    if (hf > 0.0 && hf < 1.0) {
        vec2 crosswind = mat2(vec2(0.939693, 0.342020), vec2(-0.342020, 0.939693)) * world_p.xz;
        float broad = cloud_lattice_noise(vec3(crosswind / vec2(11500.0, 7800.0) - u_group_phase.xy, 2.5));
        vec2 local_frame = crosswind / vec2(3700.0, 2700.0) - u_group_phase.zw;
        float local = cloud_lattice_noise(vec3(local_frame, 11.0));
        // Third harmonic remains continuous when the periodic wind phase wraps.
        float lift = cloud_lattice_noise(vec3(3.0 * local_frame, 17.25));
        float macro_t = smoothstep(0.38, 0.72, broad);
        // Condensation starts at the shared LCL. Advected thermal strength controls
        // how much of the available depth is optically dense at each location [D].
        float thermal = smoothstep(0.23, 0.79, mix(mix(broad, local, 0.72), lift, 0.33));
        float tower_h = hf / mix(0.48, 1.0, thermal);
        float onset = mix(0.27, 0.05, smoothstep(0.16, 0.87, mix(lift, thermal, 0.34)));
        liquid_fraction = mix(smoothstep(0.0, 2.0 * onset, hf), 1.0, u_overcast_stratus);
        float cum_env = smoothstep(0.0, onset, hf)
                      * (1.0 - smoothstep(0.46, 1.0, tower_h));
        float stratus_env = smoothstep(0.0, 0.10, hf) * (1.0 - smoothstep(0.58, 1.0, hf));
        float layer_profile = mix(cum_env, stratus_env, u_overcast_stratus);
        float bank_cover = mix(u_base_coverage * 0.08, min(0.90, u_base_coverage * 1.95), macro_t);
        float local_mod = (2.0 * smoothstep(0.25, 0.75, local) - 1.0) * 0.55;
        float cum_cov = clamp(bank_cover + min(bank_cover, 1.0 - bank_cover) * local_mod, 0.0, 0.94);
        cov = mix(cum_cov, u_base_coverage, u_overcast_stratus) * layer_profile;
    }
    float dens_scale = mix(0.030, 0.016, u_overcast_stratus) * liquid_fraction;
    float carve_strength = mix(0.50, 0.24, u_overcast_stratus);

    // 2. Active cold-front deck: high wispy Cirrus -> mid Altostratus -> dense Nimbostratus squall wall.
    float front_act = u_front_plane.w;
    if (front_act > 0.001) {
        float signed_d = u_front_plane.z + dot(world_p.xz - u_cam_world_pos.xz, u_front_plane.xy);
        float pre_len = max(u_front_timing.x, 4000.0);
        float post_len = max(u_front_timing.y, 2000.0);

        float cirrus_zone = (1.0 - smoothstep(pre_len * 0.45, pre_len * 1.15, signed_d))
            * smoothstep(pre_len * 0.05, pre_len * 0.35, signed_d);
        float cirrus_alt = smoothstep(7200.0, 8400.0, h_asl) * (1.0 - smoothstep(9600.0, 10800.0, h_asl));
        float cirrus_cov = cirrus_zone * cirrus_alt * 0.68 * front_act;

        float alto_zone = (1.0 - smoothstep(pre_len * 0.05, pre_len * 0.70, signed_d))
            * smoothstep(-post_len * 0.85, -post_len * 0.10, signed_d);
        float alto_alt = smoothstep(4400.0, 5400.0, h_asl) * (1.0 - smoothstep(7000.0, 8400.0, h_asl));
        float alto_cov = alto_zone * alto_alt * 0.84 * front_act;

        float squall_w = exp(-pow(abs(signed_d) / (0.28 * post_len + 1800.0), 2.0)) * front_act;
        float squall_alt = smoothstep(base_h - 150.0, base_h + 280.0, h_asl) * (1.0 - smoothstep(6400.0, 8400.0, h_asl));
        float squall_cov = squall_w * squall_alt * 0.96;

        float front_cov = max(max(cirrus_cov, alto_cov), squall_cov);
        if (front_cov > cov) {
            cov = front_cov;
            dens_scale = mix(0.011, 0.028, clamp(squall_w + alto_zone * 0.40, 0.0, 1.0));
            carve_strength = 0.24;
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
            dens_scale = 0.018;
            carve_strength = 0.14; // Sleek smooth lenticular contours (not puffy cauliflower)
            is_lenticular = 1.0;
        }
    }

    // 4. Localized 3-stage convective Cumulonimbus thunderheads + down-shear anvils + dark rain/virga curtains.
    float virga_density = 0.0;
    float updraft = 0.0;
    float entrainment = 1.0;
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
        float dome_profile = smoothstep(0.0, 0.14, chf) * (1.0 - smoothstep(0.76, 1.0, chf));
        float core_keep = (stage > 1.5) ? mix(0.45, 1.0, anvil_t) : 1.0;
        // Keep peak coverage <= 0.88 so 3D Worley billows sculpt bold churning thunderhead towers & mammatus bases!
        float cell_cov = radial * dome_profile * core_keep * 0.88;
        // A coherent updraft occupies the core of a simulated cell, with
        // entrainment and erosion concentrated around its outer boundary [D].
        updraft = max(updraft, smoothstep(0.36, 0.83, cell_cov));
        if (cell_cov > cov) {
            entrainment = mix(1.0, smoothstep(0.13, 0.55, cell_cov), smoothstep(0.0, 0.15, cell_cov - cov));
            cov = cell_cov;
            height_frac = chf;
            dens_scale = max(dens_scale, mix(0.040, 0.016, anvil_t));
            carve_strength = mix(0.32, 0.18, anvil_t);
        }
        // Concentrated darkness at the rain base (chf < 0.35), clearing sharply into sunlit cauliflower towers above!
        storm_darkness = max(storm_darkness, radial * clamp(peak_p / 22.0, 0.55, 1.0) * (1.0 - smoothstep(0.18, 0.56, chf)));
    }

    // Where the coverage taper is zero, only the independently added
    // updraft, overcast or virga terms could contribute.
    if (cov <= 0.0 || (cov <= 0.11 && u_overcast_stratus <= 0.0 && updraft <= 0.0)) {
        density = virga_density;
        return;
    }

    // World-locked rebase-safe isotropic 3D Perlin-Worley base shape with positive Schneider Worley carving.
    vec2 rotated = mat2(vec2(0.8660254, 0.50), vec2(-0.50, 0.8660254)) * world_p.xz;
    vec3 warp_p = vec3(rotated.x * 0.000053, (h_asl - base_h) * 0.00011, rotated.y * 0.000053);
    vec3 warp_q = warp_p * 6.13;
    if (is_lenticular < 0.5) {
        warp_p.xz -= u_warp_phase.xy;
        warp_q.xz -= u_warp_phase.zw;
    }
    float warp_x = (cloud_lattice_noise(warp_p + vec3(1.7, 3.1, 7.3)) - 0.5) * 0.34
                 + (cloud_lattice_noise(warp_q + vec3(9.4, 2.5, 4.1)) - 0.5) * 0.075;
    float warp_z = (cloud_lattice_noise(warp_p + vec3(8.3, 5.7, 2.9)) - 0.5) * 0.34
                 + (cloud_lattice_noise(warp_q + vec3(3.2, 6.8, 11.4)) - 0.5) * 0.075;
    vec3 domain_warp = vec3(warp_x, (warp_x + warp_z) * 0.08, warp_z);

    // A common shape domain keeps the sky and sun-projected cloud shadows aligned.
    // Isotropic ~1:1 horizontal/vertical shape frequency keeps cumulus billowing in 3D instead of flat pancakes.
    float fair_cum_t = (1.0 - smoothstep(0.05, 0.35, u_storm_dark_t)) * (1.0 - smoothstep(0.10, 0.45, u_overcast_stratus));
    // [D] Separate displacements avoid stretching every lobe along one common
    // axis. The steering phase is periodic in XZ, so its harmonics are integers.
    if (fair_cum_t > 0.0 && is_lenticular < 0.5) {
        vec3 thermal_p = warp_q * vec3(5.0, 2.4, 5.0);
        vec3 eddy = vec3(cloud_lattice_noise(thermal_p + vec3(4.3, 5.4, 9.1)),
                         cloud_lattice_noise(thermal_p + vec3(8.1, 7.3, 2.5)),
                         cloud_lattice_noise(thermal_p + vec3(1.5, 9.3, 6.7)));
        domain_warp += fair_cum_t * (eddy - 0.5) * 0.084;
    }
    vec2 shape_xz = rotated * 0.00024 - u_shape_phase.xy;
    float base_freq_y = mix(mix(0.00032, 0.00028, u_overcast_stratus), 0.00026, fair_cum_t);
    vec3 base_uvw = is_lenticular > 0.5
        ? vec3(world_p.x * 0.000095, (h_asl - 4900.0) * 0.00042, world_p.z * 0.000095) + domain_warp * 0.28
        : vec3(shape_xz.x, (h_asl - base_h) * base_freq_y, shape_xz.y) + domain_warp;
    float shape_freq = is_lenticular > 0.5 ? 0.00042 : base_freq_y;
    float shape_lod = log2(max(1.0, footprint_m * shape_freq * 128.0));
    if (is_lenticular < 0.5 && footprint_m < 160.0) {
        float fine_weight = 1.0 - smoothstep(40.0, 160.0, footprint_m);
        vec3 fine_eddy = textureLod(u_cloud_shape_tex, base_uvw * 6.0 + vec3(0.3, 0.6, 0.9),
            log2(max(1.0, footprint_m * shape_freq * 768.0))).gba;
        base_uvw += (fine_eddy - 0.5) * (0.035 * fine_weight);
    }
    vec4 n = textureLod(u_cloud_shape_tex, base_uvw, min(shape_lod, 2.5));
    float low_fbm = n.g * 0.625 + n.b * 0.25 + n.a * 0.125;
    // Threshold the empirical percentile before eroding the billow edges.
    // Reuse the filtered shape octaves for small-scale edge variation even at
    // distances where ray spacing no longer resolves the detail volume.
    float edge_fold = fair_cum_t * (n.a - n.b) * (1.0 - is_lenticular);
    // Anchor the secondary lobes to the primary cloud. An outer, dilute shell
    // softens the extinction gradient while keeping detached peaks transparent.
    float parent = remap_clamped(n.r, 1.0 - 1.25 * cov, 1.0);
    if (probe_only) {
        // Test support before erosion. This result never enters the optical integral.
        density = max(max(virga_density, updraft), parent);
        return;
    }
    if (fair_cum_t > 0.0 && parent > 0.0 && is_lenticular < 0.5) {
        float octave = textureLod(u_cloud_shape_tex, base_uvw * 3.0 + vec3(0.31, 0.19, 0.53), shape_lod + 1.585).r;
        edge_fold += fair_cum_t * (octave - 0.5) * 1.3;
    }
    float ramp = remap_clamped(n.r + 0.46 * cov * edge_fold * smoothstep(0.0, 0.36, parent), 1.0 - cov, 1.0);
    float shaped = remap_clamped(ramp, (1.0 - low_fbm) * carve_strength * 0.58, 1.0);

    if (shaped <= 0.001 && updraft <= 0.0) {
        density = virga_density;
        return;
    }

    // High-frequency multi-octave Worley billow erosion (crisp cauliflower lobes even close overhead, smooth on lenticulars).
    float eroded = shaped;
    billow_fold = clamp(low_fbm * 1.15 - 0.10, 0.0, 1.0);
    float detail_lod = log2(max(1.0, footprint_m * 0.00165 * 64.0));
    float detail_fade = 1.0 - smoothstep(2.6, 5.2, detail_lod);
    if (!cheap_shadow && is_lenticular < 0.5 && detail_fade > 0.01) {
        vec2 detail_xz = rotated * 0.00145 - u_shape_phase.zw;
        vec3 det_uvw = vec3(detail_xz.x, (h_asl - base_h) * 0.00165 + u_detail_phase, detail_xz.y) + domain_warp * 0.65;
        vec3 dn = textureLod(u_cloud_detail_tex, det_uvw, clamp(detail_lod, 0.0, 4.0)).rgb;
        float high_fbm = dn.r * 0.50 + dn.g * 0.32 + dn.b * 0.18;

        // Second higher-frequency curl-warped Worley detail octave (integer 3x frequency for seamless phase wrapping).
        float fine_lod = log2(max(1.0, footprint_m * 0.00495 * 64.0));
        float fine_fade = 1.0 - smoothstep(2.0, 4.6, fine_lod);
        float combined_detail = high_fbm;
        if (fine_fade > 0.01) {
            vec3 curl_off = (dn - 0.5) * 0.30;
            vec3 det_uvw2 = det_uvw * 3.0 + vec3(1.37, 2.91, 4.13) + curl_off;
            vec3 dn2 = textureLod(u_cloud_detail_tex, det_uvw2, clamp(fine_lod, 0.0, 4.0)).rgb;
            float fine_fbm = dn2.r * 0.20 + dn2.g * 0.42 + dn2.b * 0.38;
            combined_detail = mix(high_fbm, high_fbm * 0.48 + fine_fbm * 0.52, fine_fade);

            // Third close-range 6x Worley micro-tuft octave for razor-crisp overhead cauliflower edges.
            float micro_lod = log2(max(1.0, footprint_m * 0.0099 * 64.0));
            float micro_fade = 1.0 - smoothstep(1.4, 3.6, micro_lod);
            if (micro_fade > 0.01) {
                vec3 det_uvw3 = det_uvw * 6.0 + vec3(5.11, 1.73, 8.29) + (dn2 - 0.5) * 0.24;
                vec3 dn3 = textureLod(u_cloud_detail_tex, det_uvw3, clamp(micro_lod, 0.0, 3.0)).rgb;
                float micro_fbm = dn3.g * 0.45 + dn3.b * 0.55;
                combined_detail = mix(combined_detail, combined_detail * 0.58 + micro_fbm * 0.42, micro_fade);
            }
        }

        // Erode with Worley cauliflower domes (1.0 - combined_detail); keep overhead undersides sculpted (0.55) and upper turrets deep (1.15).
        // A signed, filtered perturbation of both liquid content and outline.
        // The zero-density side is bounded by the shape mask above.
        float detail_mod = 1.0 - combined_detail;
        float turbulent = textureLod(u_cloud_shape_tex, det_uvw + (dn - 0.5) * 0.14,
                                     detail_lod + 1.0).r;
        shaped = clamp(shaped + (turbulent - 0.5) * 0.57 * detail_fade, 0.0, 1.0);
        float base_taper = mix(0.94, 1.15, smoothstep(0.04, 0.24, height_frac));
        float edge_weight = mix(1.0, 0.36, clamp(shaped, 0.0, 1.0));
        float erosion_amt = mix(0.60, 0.20, u_overcast_stratus) * detail_fade * edge_weight * base_taper;
        eroded = remap_clamped(shaped, detail_mod * erosion_amt, 1.0);
        eroded = pow(eroded, mix(1.16, 1.0, u_overcast_stratus));
        billow_fold = clamp(low_fbm * 0.35 + combined_detail * 0.45 + turbulent * 0.35 - 0.05, 0.0, 1.0);
    }

    // Suppress detached confetti dots and isolated outer crumbs cleanly.
    float speck_fade = mix(smoothstep(0.05, 0.18, ramp) * smoothstep(0.11, 0.26, cov), 1.0, u_overcast_stratus);
    eroded *= speck_fade;
    eroded *= mix(1.0, sqrt(parent), fair_cum_t * (1.0 - is_lenticular));
    eroded = mix(eroded, 1.0, 0.16 * updraft * (0.24 + 0.76 * n.r)) * entrainment;

    density = max(eroded * dens_scale, virga_density);
}
