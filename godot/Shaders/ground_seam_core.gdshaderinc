// Shared ground-collar seam blending, triplanar detail normal projection, and prop snow dusting utilities.
// Callers must include rockies_lighting.gdshaderinc, snow_lut_common.gdshaderinc, and
// foliage_common.gdshaderinc before including this file.

// Reconstruct world-space slope gradient from three triplanar normal-map projections (V grows downward).
vec3 mineral_gradient(vec2 nx, vec2 ny, vec2 nz, vec3 weights) {
    return vec3(0.0, -nx.y, nx.x) * weights.x
         + vec3(ny.x, 0.0, -ny.y) * weights.y
         + vec3(nz.x, -nz.y, 0.0) * weights.z;
}

// Rotate a parent-stem normal sample into a child branch's tangent frame.
vec2 rotate_parent_slope(vec2 slope, vec3 px, vec3 py, vec2 tx, vec2 ty, vec3 t, vec3 b) {
    float orientation = sign(tx.x * ty.y - ty.x * tx.y);
    if (orientation == 0.0) return slope;
    vec3 tu = px * ty.y - py * tx.y;
    vec3 tv = py * tx.x - px * ty.x;
    vec3 local_slope = orientation * (normalize(tu) * slope.x + normalize(tv) * slope.y);
    return vec2(dot(local_slope, t), dot(local_slope, b));
}

// Evaluate natural Rockies forest-floor soil and moss collar colors at world position surface_p.
void eval_ground_collar_palette(
    sampler2D ground_dirt_tex,
    sampler2D ground_moss_tex,
    vec3 surface_p,
    vec3 world_norm,
    out vec3 out_ground_col,
    out vec3 out_moss_col,
    out float out_ground_moss_n) {
    vec2 ground_uv = surface_p.xz * 0.525;
    mat2 macro_rot = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8));
    vec2 macro_uv = (macro_rot * surface_p.xz) * 0.11;
    vec3 raw_dirt = mix(texture(ground_dirt_tex, ground_uv).rgb, texture(ground_dirt_tex, macro_uv).rgb, 0.24);
    float drl = linear_luma(raw_dirt);
    vec3 dirt_col = mix(vec3(drl), raw_dirt, 0.67) * vec3(0.86, 0.82, 0.76);
    vec3 raw_moss = mix(texture(ground_moss_tex, ground_uv).rgb, texture(ground_moss_tex, macro_uv).rgb, 0.24);
    out_moss_col = raw_moss * vec3(0.20, 0.27, 0.18);
    out_ground_moss_n = foliage_fbm4(surface_p * 1.15 + vec3(2.4, 0.7, 5.1));
    float ground_moss_mix = smoothstep(0.36, 0.68, out_ground_moss_n + smoothstep(0.1, 0.7, world_norm.y) * 0.22);
    out_ground_col = mix(dirt_col, out_moss_col, ground_moss_mix);
}

// Sample triplanar detail albedo and project world-space detail normals (with exact layer-2 UV un-rotation)
// into mesh tangent space via VIEW_MATRIX and (TANGENT, BINORMAL).
void apply_triplanar_bark_detail(
    sampler2D detail_albedo_tex,
    sampler2D detail_normal_tex,
    vec3 surface_p, vec3 d_sp_dx, vec3 d_sp_dy,
    vec3 tri_w, float detail_w, float alb_strength, float nrm_strength,
    mat4 view_mat, vec3 view_t, vec3 view_b,
    inout vec3 alb, inout vec3 nrm) {
    if (detail_w <= 0.002) {
        return;
    }
    mat2 d_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
    mat2 d_rot_inv = transpose(d_rot);
    vec2 uv_x = surface_p.zy * 1.65;
    vec2 uv_y = surface_p.xz * 1.65;
    vec2 uv_z = surface_p.xy * 1.65;
    vec2 dx_x = d_sp_dx.zy * 1.65; vec2 dy_x = d_sp_dy.zy * 1.65;
    vec2 dx_y = d_sp_dx.xz * 1.65; vec2 dy_y = d_sp_dy.xz * 1.65;
    vec2 dx_z = d_sp_dx.xy * 1.65; vec2 dy_z = d_sp_dy.xy * 1.65;

    vec2 uv2_x = (d_rot * surface_p.zy) * 0.58 + vec2(0.37, 0.71);
    vec2 uv2_y = (d_rot * surface_p.xz) * 0.58 + vec2(0.53, 0.19);
    vec2 uv2_z = (d_rot * surface_p.xy) * 0.58 + vec2(0.17, 0.83);
    vec2 dx2_x = (d_rot * d_sp_dx.zy) * 0.58; vec2 dy2_x = (d_rot * d_sp_dy.zy) * 0.58;
    vec2 dx2_y = (d_rot * d_sp_dx.xz) * 0.58; vec2 dy2_y = (d_rot * d_sp_dy.xz) * 0.58;
    vec2 dx2_z = (d_rot * d_sp_dx.xy) * 0.58; vec2 dy2_z = (d_rot * d_sp_dy.xy) * 0.58;

    vec3 det_alb1 = textureGrad(detail_albedo_tex, uv_x, dx_x, dy_x).rgb * tri_w.x
                  + textureGrad(detail_albedo_tex, uv_y, dx_y, dy_y).rgb * tri_w.y
                  + textureGrad(detail_albedo_tex, uv_z, dx_z, dy_z).rgb * tri_w.z;
    vec3 det_alb2 = textureGrad(detail_albedo_tex, uv2_x, dx2_x, dy2_x).rgb * tri_w.x
                  + textureGrad(detail_albedo_tex, uv2_y, dx2_y, dy2_y).rgb * tri_w.y
                  + textureGrad(detail_albedo_tex, uv2_z, dx2_z, dy2_z).rgb * tri_w.z;
    float det_l = linear_luma(mix(det_alb1, det_alb2, 0.48));
    alb *= mix(1.0, 0.72 + 0.56 * det_l, detail_w * alb_strength);

    vec2 n1_x = textureGrad(detail_normal_tex, uv_x, dx_x, dy_x).xy * 2.0 - 1.0;
    vec2 n1_y = textureGrad(detail_normal_tex, uv_y, dx_y, dy_y).xy * 2.0 - 1.0;
    vec2 n1_z = textureGrad(detail_normal_tex, uv_z, dx_z, dy_z).xy * 2.0 - 1.0;

    // Un-rotate layer-2 tangent X/Y into world projection axes (normal green points -V).
    vec2 r2_x = textureGrad(detail_normal_tex, uv2_x, dx2_x, dy2_x).xy * 2.0 - 1.0;
    vec2 r2_y = textureGrad(detail_normal_tex, uv2_y, dx2_y, dy2_y).xy * 2.0 - 1.0;
    vec2 r2_z = textureGrad(detail_normal_tex, uv2_z, dx2_z, dy2_z).xy * 2.0 - 1.0;
    vec2 n2_x = d_rot_inv * vec2(r2_x.x, -r2_x.y); n2_x.y = -n2_x.y;
    vec2 n2_y = d_rot_inv * vec2(r2_y.x, -r2_y.y); n2_y.y = -n2_y.y;
    vec2 n2_z = d_rot_inv * vec2(r2_z.x, -r2_z.y); n2_z.y = -n2_z.y;

    vec3 world_grad = mineral_gradient(
        n1_x * 0.55 + n2_x * 0.45,
        n1_y * 0.55 + n2_y * 0.45,
        n1_z * 0.55 + n2_z * 0.45,
        tri_w) * (detail_w * nrm_strength);
    vec3 grad_view = (view_mat * vec4(world_grad, 0.0)).xyz;
    vec2 slopes = vec2(dot(grad_view, view_t), dot(grad_view, view_b));
    vec2 uv_normal = nrm.xy * 2.0 - 1.0;
    float normal_z = sqrt(max(0.0, 1.0 - dot(uv_normal, uv_normal)));
    nrm = normalize(vec3(uv_normal + slopes * normal_z, max(normal_z, 0.05))) * 0.5 + 0.5;
}

// Compute prop snow-cover amount from the 6x8 snow LUT (or fallback prop snow uniform).
float sample_prop_snow_amt(
    sampler2D snow_lut_tex,
    float snow_lut_enabled,
    float elev_asl,
    float min_elev_m,
    float max_elev_m,
    vec3 world_norm,
    float prop_snow_cover) {
    if (snow_lut_enabled > 0.5) {
        float swe_m = sample_snow_lut_swe(
            snow_lut_tex, elev_asl, min_elev_m, max_elev_m, normalize(world_norm), 0.0);
        return smoothstep(0.012, 0.14, swe_m);
    }
    return prop_snow_cover;
}

// Normalize scanned snow texture residual around its dynamic coarsest-mip mean onto terrain-matched
// Wiscombe-Warren snow reflectance (terrain.gdshader fresh vec3(0.84, 0.87, 0.91) -> aged melt).
vec3 eval_prop_snow_albedo(sampler2D snow_tex, vec3 raw_snow_alb, float snow_melt) {
    float snow_mean = max(linear_luma(textureLod(snow_tex, vec2(0.5), 99.0).rgb), 0.05);
    vec3 snow_norm = clamp(raw_snow_alb / snow_mean, vec3(0.75), vec3(1.22));
    vec3 snow_base = mix(vec3(0.84, 0.87, 0.91), vec3(0.74, 0.78, 0.85), clamp(snow_melt, 0.0, 1.0));
    return snow_base * mix(vec3(1.0), snow_norm, 0.35);
}

// Shared snow-cap and snow-collar overlay for boulders (is_rock), deadwood logs, and exposed roots (is_root).
// Returns the effective snow-cap coverage in [0, 1] so callers can attenuate bark POM self-shadowing under snow.
float apply_prop_snow_cap(
    sampler2D snow_tex,
    vec3 surface_p, vec3 d_sp_dx, vec3 d_sp_dy,
    vec3 world_norm, vec3 tri_w,
    float h_above, float elev_asl,
    float prop_snow_amt, float prop_snow_melt,
    float wet_rock, float contact_ao, float deadwood_snow_lift,
    float snow_burial,
    bool is_rock, bool is_root,
    inout vec3 alb, inout vec3 nrm, inout float rgh,
    inout float spec, out vec3 backlight) {
    backlight = vec3(0.0);
    if (prop_snow_amt <= 0.01 && snow_burial <= 0.002) {
        return 0.0;
    }
    float p_north = clamp(-world_norm.z, 0.0, 1.0);
    float p_south = clamp(world_norm.z, 0.0, 1.0);
    float cap_n = foliage_fbm4(surface_p * 1.45 + vec3(3.1, 0.7, 5.9)) * 0.65
                + foliage_vnoise3(surface_p * 5.2) * 0.35;
    float aspect_bias = p_north * 0.20 - p_south * 0.24 * mix(0.35, 1.0, prop_snow_melt);
    float cover_gate = smoothstep(0.04, 0.36, prop_snow_amt);
    float wet_suppress = 1.0 - clamp(wet_rock, 0.0, 1.0) * (1.0 - smoothstep(0.22, 0.60, h_above));
    float edge_breakup = smoothstep(0.28, 0.62, cap_n + prop_snow_amt * 0.55);

    float grain = foliage_vnoise3(surface_p * 16.0) * 0.55 + foliage_vnoise3(surface_p * 38.0) * 0.45;
    float snow_cap = 0.0;
    if (is_rock) {
        float h_rock_warp = max(h_above + (cap_n - 0.5) * 0.22, 0.0);
        float up_mask = smoothstep(0.44, 0.70, world_norm.y + aspect_bias + (cap_n - 0.5) * 0.26);
        snow_cap = clamp(up_mask * cover_gate * wet_suppress * edge_breakup, 0.0, 1.0);
        float snow_drift_str = mix(0.68, 0.96, smoothstep(0.42, 0.88, prop_snow_amt));
        float snow_collar = smoothstep(0.14, 0.44, prop_snow_amt)
                          * (1.0 - smoothstep(0.14, 0.58, h_rock_warp))
                          * smoothstep(-0.22, 0.32, world_norm.y)
                          * wet_suppress * edge_breakup * snow_drift_str;
        snow_cap = max(snow_cap, snow_collar);
        if (snow_burial > 0.002) {
            float burial_mask = clamp(snow_burial * mix(0.88, 1.08, cap_n), 0.0, 1.0);
            snow_cap = max(snow_cap, burial_mask);
        }
    } else {
        float log_patch = cap_n * 0.60 + foliage_fbm4(surface_p * 3.8 + vec3(1.7, 4.3, 2.9)) * 0.40;
        // Kobayashi (1987) / Pomeroy & Goodison (1997): rough furrowed bark retains snow across wider arch angles
        // and resists south-aspect stripping during sub-freezing winter conditions.
        float log_aspect_bias = p_north * 0.16 - p_south * 0.22 * smoothstep(0.35, 0.85, prop_snow_melt);
        float up_mask = smoothstep(0.14, 0.56, world_norm.y + log_aspect_bias + (log_patch - 0.5) * 0.26);
        float log_breakup = smoothstep(0.16, 0.52, log_patch + prop_snow_amt * 0.56);
        snow_cap = clamp(up_mask * cover_gate * wet_suppress * log_breakup, 0.0, 1.0) * mix(0.88, 0.98, deadwood_snow_lift);
        float h_collar = max(h_above + (cap_n - 0.5) * 0.10, 0.0);
        float log_collar = smoothstep(0.12, 0.42, prop_snow_amt)
                         * (1.0 - smoothstep(0.08, 0.52, h_collar))
                         * smoothstep(-0.35, 0.30, world_norm.y)
                         * wet_suppress * edge_breakup * mix(0.76, 0.96, deadwood_snow_lift);
        snow_cap = max(snow_cap, log_collar);
        if (is_root) {
            snow_cap *= 0.28;
        } else {
            float nrm_slope = clamp(length(nrm.xy - vec2(0.5)) * 2.0, 0.0, 1.0);
            float slope_keep = 1.0 - 0.16 * nrm_slope;
            float powdery_feather = smoothstep(0.22, 0.78, cap_n * 0.55 + grain * 0.45);
            snow_cap = clamp(snow_cap * slope_keep * mix(0.82, 1.05, powdery_feather), 0.0, 1.0);
        }
    }

    if (snow_cap > 0.002) {
        vec3 snow_tex_alb = textureGrad(snow_tex, surface_p.zy * 0.16, d_sp_dx.zy * 0.16, d_sp_dy.zy * 0.16).rgb * tri_w.x
                          + textureGrad(snow_tex, surface_p.xz * 0.16, d_sp_dx.xz * 0.16, d_sp_dy.xz * 0.16).rgb * tri_w.y
                          + textureGrad(snow_tex, surface_p.xy * 0.16, d_sp_dx.xy * 0.16, d_sp_dy.xy * 0.16).rgb * tri_w.z;
        vec3 cap_col = is_rock
            ? snow_tex_alb * mix(vec3(0.92, 0.96, 1.03), vec3(1.03, 1.05, 1.09), grain * 0.65 + cap_n * 0.35)
            : eval_prop_snow_albedo(snow_tex, snow_tex_alb, prop_snow_melt)
                * mix(vec3(0.94, 0.96, 1.00), vec3(1.02, 1.03, 1.05), grain * 0.60 + cap_n * 0.40);
        float forest_band = 1.0 - smoothstep(3220.0, 3480.0, elev_asl);
        float canopy_shade_w = forest_band * mix(0.46, 0.28, clamp(prop_snow_melt, 0.0, 1.0)) * mix(0.65, 1.0, clamp(world_norm.y, 0.0, 1.0));
        float shade_scale = (!is_rock && !is_root) ? 0.0 : 1.0;
        cap_col *= mix(vec3(1.0), vec3(0.58, 0.65, 0.76), canopy_shade_w * shade_scale);
        float ao_blend = is_root ? 0.55 : mix(0.18, 0.0, clamp(snow_burial, 0.0, 1.0));
        cap_col *= mix(1.0, contact_ao, ao_blend);
        alb = mix(alb, cap_col, snow_cap);
        float snow_nrm_mix = is_root ? min(snow_cap * 0.18, 0.20) : max(snow_cap * 0.72, clamp(snow_burial, 0.0, 1.0) * 0.92);
        nrm = mix(nrm, vec3(0.5, 0.5, 1.0), snow_nrm_mix);
        float snow_rgh = is_root ? mix(0.86, 0.94, grain) : 0.84;
        rgh = mix(rgh, snow_rgh, snow_cap);
        spec = mix(spec, 0.06, snow_cap);
        backlight = vec3(0.32, 0.42, 0.54) * mix(0.78, 1.0, 1.0 - clamp(prop_snow_melt, 0.0, 1.0)) * snow_cap;
    }
    return snow_cap;
}
