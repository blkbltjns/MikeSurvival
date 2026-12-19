// Shared aspen phenology (clonal autumn/spring leaf colors), weathered pale bark, and lightning char helpers.
// Requires foliage_common.gdshaderinc to be included earlier in the shader.

const vec3 ASPEN_BARK_MAX_LINEAR = vec3(0.40, 0.38, 0.35);
const vec3 ASPEN_CHAR_MUL = vec3(0.14, 0.12, 0.11);
const vec3 ASPEN_CHAR_ADD = vec3(0.014, 0.013, 0.012);
const float ASPEN_CHAR_MIN_MASK = 0.45;
const float ASPEN_CHAR_MAX_MASK = 0.92;

vec2 aspen_season(vec2 tree_xz, float leaf_frac, float autumn_frac) {
    float clone_n = foliage_vnoise2(tree_xz * 0.036);
    float tree_n = foliage_hash21(floor(tree_xz * 2.0));

    float tree_phase = (clone_n - 0.5) * 0.30 + (tree_n - 0.5) * 0.10;
    float edge_fade = smoothstep(0.0, 0.12, leaf_frac) * (1.0 - smoothstep(0.88, 1.0, leaf_frac));
    float eff_leaf = clamp(leaf_frac + tree_phase * edge_fade, 0.0, 1.0);
    float gold_offset = (clone_n - 0.5) * 0.34 + (tree_n - 0.5) * 0.10;
    float gold_edge = smoothstep(0.0, 0.18, autumn_frac) * (1.0 - smoothstep(0.82, 1.0, autumn_frac));
    float clonal_gold = clamp(autumn_frac + gold_offset * gold_edge, 0.0, 1.0);
    return vec2(eff_leaf, clonal_gold);
}

vec3 aspen_leaf_albedo(
    vec3 alb,
    vec3 albedo_tint,
    float spring_frac,
    float clonal_gold,
    float sprig,
    float crown_y,
    out float local_gold) {
    vec3 summer_col = alb * albedo_tint;
    float lum = linear_luma(alb);
    vec3 tex_detail = alb / max(lum, 0.06);

    vec3 spring_col = alb * vec3(1.08, 1.15, 0.42);
    vec3 col = mix(summer_col, spring_col, clamp(spring_frac, 0.0, 1.0) * 0.72);

    local_gold = clamp(clonal_gold + (sprig - 0.5) * 0.16 + (crown_y - 0.5) * 0.10, 0.0, 1.0);
    if (local_gold > 0.005) {
        vec3 chartreuse = alb * vec3(1.22, 1.16, 0.30);
        vec3 rockies_gold = vec3(lum * 2.02, lum * 1.40, lum * 0.09) * mix(vec3(1.0), tex_detail, 0.22);
        vec3 warm_amber = vec3(lum * 2.24, lum * 1.08, lum * 0.06) * mix(vec3(1.0), tex_detail, 0.20);
        float amber_mix = smoothstep(0.55, 0.96, sprig * 0.65 + crown_y * 0.35) * 0.70;
        vec3 peak_gold = mix(rockies_gold, warm_amber, amber_mix);
        vec3 aut_col = mix(chartreuse, peak_gold, smoothstep(0.18, 0.72, local_gold));
        col = mix(col, aut_col, smoothstep(0.04, 0.90, local_gold));
    }
    return col * mix(0.78, 0.96, clamp(crown_y, 0.0, 1.0));
}

// Weathered pale cream-grey Colorado aspen bark with dark lenticel bands and knot scars (3D trunks).
vec3 eval_aspen_weathered_bark(vec3 base_alb, vec3 surface_p) {
    float tint_var = foliage_fbm4(surface_p * 0.32 + vec3(2.1, 0.4, 5.7));
    vec3 aspen_hue = mix(vec3(0.48, 0.46, 0.42), vec3(0.40, 0.38, 0.35), smoothstep(0.26, 0.74, tint_var));
    vec3 bark_muted = min(base_alb * aspen_hue, ASPEN_BARK_MAX_LINEAR);
    float lenticel_n = foliage_fbm4(vec3(surface_p.x * 2.4, surface_p.y * 15.0, surface_p.z * 2.4) + vec3(1.7, 0.3, 4.1));
    float knot_n = foliage_fbm4(vec3(surface_p.x * 1.4, surface_p.y * 3.8, surface_p.z * 1.4) + vec3(8.3, 2.9, 1.2));
    float dark_scars = clamp(smoothstep(0.54, 0.66, lenticel_n) * 0.55 + smoothstep(0.59, 0.70, knot_n) * 0.78, 0.0, 0.85);
    return mix(bark_muted, vec3(0.065, 0.058, 0.050), dark_scars);
}

// Subpixel average weathered aspen bark for impostors matching eval_aspen_weathered_bark.
vec3 eval_aspen_impostor_bark(vec3 raw_bark, vec3 bark_tint) {
    vec3 weathered = min(raw_bark * vec3(0.44, 0.42, 0.385), ASPEN_BARK_MAX_LINEAR);
    return mix(raw_bark, weathered, 0.94) * bark_tint;
}

// Shared lightning-strike bark char tint (used by 3D trunks, deadwood, and aspen impostors).
vec3 apply_lightning_char_tint(vec3 alb, float char_weight) {
    vec3 charred = alb * ASPEN_CHAR_MUL + ASPEN_CHAR_ADD;
    return mix(alb, charred, char_weight);
}
