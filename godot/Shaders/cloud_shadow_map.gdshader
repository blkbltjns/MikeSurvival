shader_type canvas_item;
render_mode unshaded;

// 256x256 sun-projected 2D CloudTransmittanceMap evaluated from the exact same deterministic
// RockiesWeatherModel cloud density field as rockies_sky_clouds.gdshader.

uniform sampler3D u_cloud_shape_tex : filter_linear, repeat_enable;

// World-space XZ origin of texel (0,0) and full window span in meters (snapped to texel grid on CPU).
uniform vec2 u_shadow_world_origin_xz = vec2(-2048.0, -2048.0);
uniform float u_shadow_span_m = 4096.0;
uniform float u_ref_ground_asl_m = 2900.0;

uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.52);
uniform vec2 u_wind_advect_xz = vec2(0.0, 0.0);
uniform float u_lcl_asl_m = 3700.0;
uniform float u_cloud_top_asl_m = 6800.0;
uniform float u_base_coverage = 0.35;
uniform float u_overcast_stratus = 0.0;
uniform float u_shadow_strength = 0.85;

// Up to 6 active deterministic 3-stage convective cells (1:1 with RockiesWeatherModel.FillActiveConvectiveCells).
uniform int u_conv_count = 0;
uniform vec4 u_conv_pos_rad[6];   // xy = centerXZ (world m), z = coreRadiusM, w = peakPrecipMmH
uniform vec4 u_conv_meta[6];      // x = ageFrac, y = stage (0/1/2), z = topAslM, w = baseAslM
uniform vec4 u_conv_anvil[6];     // xy = anvilShiftXZ (m), zw = unused

// Active synoptic cold-front plane (1:1 with RockiesWeatherModel.TryGetActiveColdFrontGeometry).
uniform vec4 u_front_plane = vec4(0.0, 1.0, 999999.0, 0.0); // xy = normalXZ, z = signedDistAtCamM, w = activityFrac
uniform vec4 u_front_timing = vec4(30000.0, 14000.0, 10.0, 0.0); // x = preLenM, y = postLenM, z = squallPeakMmH
uniform vec2 u_cam_world_xz = vec2(0.0, 0.0);

// Standing Chinook arch / lenticular wave parameters (exact parity with rockies_sky_clouds.gdshader).
uniform vec4 u_chinook_params = vec4(0.0, 0.98, 0.17, 0.0); // x = weight, yz = windDirXZ, w = phase

float remap_clamped(float val, float lo, float hi) {
    return clamp((val - lo) / max(hi - lo, 0.0001), 0.0, 1.0);
}

// Evaluates local horizontal cloud coverage, carving strength, advection scale, and optical thickness at (wxz, h_asl).
void eval_regime_field(
    vec2 wxz,
    float h_asl,
    out float cov,
    out float density_mult,
    out float carve_strength,
    out float use_advect,
    out float is_lenticular)
{
    float layer_h = max(u_cloud_top_asl_m - u_lcl_asl_m, 1500.0);
    float hf = clamp((h_asl - u_lcl_asl_m) / layer_h, 0.0, 1.0);

    // 1. Fair-weather cumulus + upslope/winter stratus baseline (1:1 parity with rockies_sky_clouds.gdshader).
    float cum_profile = smoothstep(0.0, 0.12, hf) * (1.0 - smoothstep(0.55, 1.0, hf));
    float stratus_profile = smoothstep(0.0, 0.10, hf) * (1.0 - smoothstep(0.58, 1.0, hf));
    cov = clamp(u_base_coverage, 0.0, 1.0) * mix(cum_profile, stratus_profile, u_overcast_stratus);
    density_mult = mix(1.35, 1.55, u_overcast_stratus);
    carve_strength = mix(0.46, 0.24, u_overcast_stratus);
    use_advect = 1.0;
    is_lenticular = 0.0;

    // 2. Active cold-front deck (Cirrus -> Altostratus -> Nimbostratus squall wall).
    float front_act = u_front_plane.w;
    if (front_act > 0.001) {
        float signed_d = u_front_plane.z + dot(wxz - u_cam_world_xz, u_front_plane.xy);
        float pre_len = max(u_front_timing.x, 4000.0);
        float post_len = max(u_front_timing.y, 2000.0);
        float squall_w = exp(-pow(signed_d / (0.28 * post_len + 1800.0), 2.0));
        float altostratus_w = smoothstep(pre_len * 0.70, pre_len * 0.05, signed_d)
            * smoothstep(-post_len * 0.85, -post_len * 0.10, signed_d);
        float front_cov = clamp(squall_w * 0.96 + altostratus_w * 0.70, 0.0, 1.0) * front_act;
        if (front_cov > cov) {
            cov = front_cov * smoothstep(0.0, 0.14, hf);
            carve_strength = 0.28;
        }
        density_mult = max(density_mult, 1.0 + squall_w * front_act * 1.25);
    }

    // 3. Standing Chinook arch / Altocumulus lenticularis wave bands (exact frequency/altitude/advection parity!).
    float chinook_w = u_chinook_params.x;
    if (chinook_w > 0.01) {
        vec2 wdir = u_chinook_params.yz;
        vec2 wperp = vec2(-wdir.y, wdir.x);
        float along = dot(wxz, wdir);
        float across = dot(wxz, wperp);
        float wave = 0.5 + 0.5 * sin(along * 0.00068 + sin(across * 0.00018) * 0.75 + u_chinook_params.w);
        float lens_alt = smoothstep(4900.0, 5450.0, h_asl) * (1.0 - smoothstep(6150.0, 6900.0, h_asl));
        float lens_cov = smoothstep(0.28, 0.82, wave) * lens_alt * chinook_w * 0.88;
        if (lens_cov > cov) {
            cov = lens_cov;
            carve_strength = 0.14;
            use_advect = 0.15;
            is_lenticular = 1.0;
        }
    }

    // 4. Localized 3-stage convective Cumulonimbus thunderheads + sheared upper anvil.
    int count = min(u_conv_count, 6);
    for (int i = 0; i < count; i++) {
        vec4 pr = u_conv_pos_rad[i];
        vec4 meta = u_conv_meta[i];
        vec2 anvil = u_conv_anvil[i].xy;
        float core_r = max(pr.z, 900.0);
        float cell_base = meta.w;
        float cell_top = max(meta.z, cell_base + 3000.0);
        float chf = clamp((h_asl - cell_base) / max(cell_top - cell_base, 1200.0), 0.0, 1.0);
        if (chf <= 0.0 || chf >= 1.0) {
            continue;
        }
        float stage = meta.y;
        float anvil_t = smoothstep(0.56, 0.94, chf);
        vec2 shifted_c = pr.xy + anvil * anvil_t;
        float dist = length(wxz - shifted_c);
        float anvil_expand = mix(1.0, 2.45, anvil_t * clamp(stage * 0.65, 0.0, 1.0));
        float eff_r = core_r * anvil_expand;
        float radial = 1.0 - smoothstep(eff_r * 0.28, eff_r * 1.48, dist);
        float vert_env = smoothstep(0.0, 0.09, chf) * (1.0 - smoothstep(0.76, 1.0, chf));
        float cell_cov = radial * vert_env * (stage > 1.5 ? 0.78 : 0.98);
        if (cell_cov > cov) {
            cov = cell_cov;
            carve_strength = 0.34;
        }
        density_mult = max(density_mult, 1.0 + radial * (stage > 1.5 ? 0.85 : 1.85));
    }
}

void fragment() {
    if (u_sun_dir.y <= 0.03) {
        COLOR = vec4(1.0, 1.0, 1.0, 1.0);
    } else {
        vec2 ground_xz = u_shadow_world_origin_xz + UV * u_shadow_span_m;
        float inv_sy = 1.0 / max(u_sun_dir.y, 0.14);
        vec2 sun_horiz_per_m = u_sun_dir.xz * inv_sy;

        // Sample low cumulus slab, mid deck, and (when Chinook wave is active) standing 5.8 km lenticular slab.
        float h0 = u_lcl_asl_m + 380.0;
        float h1 = mix(u_lcl_asl_m, u_cloud_top_asl_m, 0.46);
        float h2 = 5750.0;
        int slice_count = u_chinook_params.x > 0.05 ? 3 : 2;

        float optical_depth = 0.0;
        for (int s = 0; s < 3; s++) {
            if (s >= slice_count) {
                break;
            }
            float hs = (s == 0) ? h0 : ((s == 1) ? h1 : h2);
            float above_w = smoothstep(0.0, 180.0, hs - u_ref_ground_asl_m);
            if (above_w <= 0.001) {
                continue;
            }
            float dh = max(hs - u_ref_ground_asl_m, 1.0);
            vec2 sample_xz = ground_xz + sun_horiz_per_m * dh;

            float cov;
            float dmult;
            float carve_str;
            float use_adv;
            float is_lent;
            eval_regime_field(sample_xz, hs, cov, dmult, carve_str, use_adv, is_lent);
            if (cov > 0.02) {
                vec2 adv_xz = sample_xz - u_wind_advect_xz * use_adv;
                float fair_cum_t = (u_conv_count == 0 ? 1.0 : 0.0) * (1.0 - smoothstep(0.10, 0.45, u_overcast_stratus));
                float base_freq_xz = mix(mix(0.00022, 0.000175, u_overcast_stratus), 0.000145, fair_cum_t);
                float base_freq_y = mix(mix(0.00030, 0.00024, u_overcast_stratus), 0.00023, fair_cum_t);
                vec3 uvw = is_lent > 0.5
                    ? vec3(adv_xz.x * 0.000095, (hs - 4900.0) * 0.00042, adv_xz.y * 0.000095)
                    : vec3(adv_xz.x * base_freq_xz, (hs - u_lcl_asl_m) * base_freq_y, adv_xz.y * base_freq_xz);
                vec4 n = texture(u_cloud_shape_tex, uvw);
                float low_fbm = n.g * 0.625 + n.b * 0.25 + n.a * 0.125;
                float ramp = remap_clamped(n.r, 1.0 - cov, 1.0);
                float d = remap_clamped(ramp, (1.0 - low_fbm) * carve_str * 0.5, 1.0);
                // Clean gap threshold in fair cumulus: open blue gaps stay 1.0 full sunlight while puffs cast crisp 0.22 shadows!
                float d_clean = mix(d, smoothstep(0.08, 0.38, d), fair_cum_t);
                optical_depth += d_clean * dmult * (s == 0 ? 1.75 : 1.35) * above_w;
            }
        }

        float sun_elev_fade = smoothstep(0.03, 0.16, u_sun_dir.y);
        float trans = exp(-optical_depth * 2.65 * u_shadow_strength);
        float min_t = mix(0.22, 0.14, u_overcast_stratus);
        float final_t = mix(1.0, clamp(trans, min_t, 1.0), sun_elev_fade);
        COLOR = vec4(final_t, final_t, final_t, 1.0);
    }
}
