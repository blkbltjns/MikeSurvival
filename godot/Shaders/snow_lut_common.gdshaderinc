// Shared 6x8 seasonal snow-water-equivalent (SWE) lookup table helpers.
// Columns: 0=flat, 1=south, 2=north, 3=east, 4=west, 5=canopy-shaded.
// Rows: 8 elevation bands spanning [min_elev_m, max_elev_m] ASL.

const float SNOW_LUT_COLS = 6.0;
const float SNOW_LUT_ROWS = 8.0;
const float SNOW_LUT_COL_FLAT  = 0.5 / SNOW_LUT_COLS;
const float SNOW_LUT_COL_SOUTH = 1.5 / SNOW_LUT_COLS;
const float SNOW_LUT_COL_NORTH = 2.5 / SNOW_LUT_COLS;
const float SNOW_LUT_COL_EAST  = 3.5 / SNOW_LUT_COLS;
const float SNOW_LUT_COL_WEST  = 4.5 / SNOW_LUT_COLS;
const float SNOW_LUT_COL_SHADE = 5.5 / SNOW_LUT_COLS;
const float SNOW_LUT_SLOPE_SIN_REF = 0.42261826; // sin(25 deg)

float snow_lut_elev_v(float elev_asl_m, float min_elev_m, float max_elev_m) {
    float band_t = clamp((elev_asl_m - min_elev_m) / max(max_elev_m - min_elev_m, 1.0), 0.0, 1.0);
    return (0.5 + band_t * (SNOW_LUT_ROWS - 1.0)) / SNOW_LUT_ROWS;
}

// Full 6-column terrain lookup weighted by slope aspect and canopy shade (textureLod 0.0 is vertex/fragment safe).
float sample_snow_lut_swe(
    sampler2D lut_tex,
    float elev_asl_m,
    float min_elev_m,
    float max_elev_m,
    vec3 world_nrm,
    float canopy_shade) {
    float v_band = snow_lut_elev_v(elev_asl_m, min_elev_m, max_elev_m);
    float swe_flat  = textureLod(lut_tex, vec2(SNOW_LUT_COL_FLAT, v_band), 0.0).r;
    float swe_south = textureLod(lut_tex, vec2(SNOW_LUT_COL_SOUTH, v_band), 0.0).r;
    float swe_north = textureLod(lut_tex, vec2(SNOW_LUT_COL_NORTH, v_band), 0.0).r;
    float swe_east  = textureLod(lut_tex, vec2(SNOW_LUT_COL_EAST, v_band), 0.0).r;
    float swe_west  = textureLod(lut_tex, vec2(SNOW_LUT_COL_WEST, v_band), 0.0).r;
    float swe_shade = textureLod(lut_tex, vec2(SNOW_LUT_COL_SHADE, v_band), 0.0).r;

    float sin_slope = sqrt(max(0.0, 1.0 - world_nrm.y * world_nrm.y));
    float slope_tilt = clamp(sin_slope / SNOW_LUT_SLOPE_SIN_REF, 0.0, 1.0);
    float w_s = max(0.0, world_nrm.z);
    float w_n = max(0.0, -world_nrm.z);
    float w_e = max(0.0, world_nrm.x);
    float w_w = max(0.0, -world_nrm.x);
    float w_sum = w_s + w_n + w_e + w_w;
    float swe_slope = w_sum > 0.0001
        ? (w_s * swe_south + w_n * swe_north + w_e * swe_east + w_w * swe_west) / w_sum
        : swe_flat;
    float swe_open = mix(swe_flat, swe_slope, slope_tilt);
    return mix(swe_open, swe_shade, canopy_shade);
}

// 3-column lookup (flat, north, south) for rock proxies and exposed terrain props.
float sample_snow_lut_aspect_swe(
    sampler2D lut_tex,
    float elev_asl_m,
    float min_elev_m,
    float max_elev_m,
    float up_y,
    float south_z) {
    float v_band = snow_lut_elev_v(elev_asl_m, min_elev_m, max_elev_m);
    float swe_flat = textureLod(lut_tex, vec2(SNOW_LUT_COL_FLAT, v_band), 0.0).r;
    float swe_south = textureLod(lut_tex, vec2(SNOW_LUT_COL_SOUTH, v_band), 0.0).r;
    float swe_north = textureLod(lut_tex, vec2(SNOW_LUT_COL_NORTH, v_band), 0.0).r;
    float south_t = clamp(0.5 + 0.5 * south_z, 0.0, 1.0);
    return mix(swe_flat, mix(swe_north, swe_south, south_t), 1.0 - clamp(up_y, 0.0, 1.0));
}

// 2-column flat + canopy-shade lookup for foliage, seam props, and outer-water fallback.
float sample_snow_lut_flat_shade_swe(
    sampler2D lut_tex,
    float elev_asl_m,
    float min_elev_m,
    float max_elev_m,
    float shade_mix) {
    float v_band = snow_lut_elev_v(elev_asl_m, min_elev_m, max_elev_m);
    float swe_flat = textureLod(lut_tex, vec2(SNOW_LUT_COL_FLAT, v_band), 0.0).r;
    float swe_shade = textureLod(lut_tex, vec2(SNOW_LUT_COL_SHADE, v_band), 0.0).r;
    return mix(swe_flat, swe_shade, shade_mix);
}

// 4-column understory lookup (flat, north, south, shade) driven by per-instance dryness and canopy shade.
float sample_snow_lut_understory_swe(
    sampler2D lut_tex,
    float elev_asl_m,
    float min_elev_m,
    float max_elev_m,
    float inst_dry,
    float inst_shade) {
    float v_band = snow_lut_elev_v(elev_asl_m, min_elev_m, max_elev_m);
    float swe_flat  = textureLod(lut_tex, vec2(SNOW_LUT_COL_FLAT, v_band), 0.0).r;
    float swe_south = textureLod(lut_tex, vec2(SNOW_LUT_COL_SOUTH, v_band), 0.0).r;
    float swe_north = textureLod(lut_tex, vec2(SNOW_LUT_COL_NORTH, v_band), 0.0).r;
    float swe_shade = textureLod(lut_tex, vec2(SNOW_LUT_COL_SHADE, v_band), 0.0).r;
    float swe_open = mix(swe_flat, mix(swe_north, swe_south, clamp(inst_dry, 0.0, 1.0)), 0.60);
    return mix(swe_open, swe_shade, clamp(inst_shade, 0.0, 1.0) * 0.65);
}
