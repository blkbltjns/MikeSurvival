shader_type spatial;
render_mode cull_disabled, depth_draw_opaque;

// General foliage and opaque stem shader (set u_alpha_scissor < 0.0 for opaque non-alpha-tested surfaces).
// Vertex attributes: COLOR.a = packed stem-radius fit ratio when u_conifer_fit is enabled.

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/conifer_fit.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.88;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.08;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_alpha_scissor = 0.42;
uniform float u_has_backlight = 0.0;
uniform vec3 u_backlight = vec3(0.0);
uniform float u_fade_start = 38.0;
uniform float u_fade_end = 56.0;
uniform bool u_conifer_fit = false;
uniform float u_is_seasonal_herb = 0.0;
uniform float u_is_shrub = 0.0;
uniform float u_crown_height_m = 19.0;
uniform float u_grass_curing_frac = 0.25;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_snow_density = 310.0;
global uniform float u_rain_wetness;
global uniform vec2 u_wind_dir_xz;

varying float v_cam_dist;
varying vec3 v_scene_pos_m;
varying vec3 v_world_norm;
varying vec3 v_crown_nrm;
varying vec3 v_local_m;
varying float v_inst_phase;
varying float v_crown_frac;
varying float v_crown_rim;
varying float v_bough_snow;
varying vec3 v_up_view;
varying float v_mat_specular;

void vertex() {
    if (u_conifer_fit) {
        fit_tree_radius(COLOR.a, CONIFER_COLLAR_RADIUS_M, CONIFER_CROWN_RADIUS_M, VERTEX, NORMAL, TANGENT, BINORMAL);
    }
    vec3 inst_scene = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_cam_dist = length(inst_scene - MAIN_CAM_INV_VIEW_MATRIX[3].xyz);
    v_world_norm = normalize(MODEL_NORMAL_MATRIX * NORMAL);
    vec3 inst_scale = vec3(length(MODEL_MATRIX[0].xyz), length(MODEL_MATRIX[1].xyz), length(MODEL_MATRIX[2].xyz));
    v_local_m = VERTEX * inst_scale;
    v_inst_phase = atan(MODEL_MATRIX[0].z, MODEL_MATRIX[0].x);
    v_crown_frac = clamp(VERTEX.y / max(u_crown_height_m, 0.25), 0.0, 1.0);
    v_crown_rim = u_conifer_fit
        ? smoothstep(0.75, 2.55, length(VERTEX.xz))
        : smoothstep(0.12, 0.42, length(VERTEX.xz));
    vec3 crown_local = vec3(VERTEX.x, max(VERTEX.y * 0.35, 0.12), VERTEX.z);
    v_crown_nrm = length(crown_local) > 0.001
        ? normalize(MODEL_NORMAL_MATRIX * normalize(crown_local))
        : v_world_norm;
    v_up_view = normalize(VIEW_MATRIX[1].xyz);
    bool collapsed = false;
    if (v_cam_dist > u_fade_end + 0.5) {
        VERTEX = vec3(0.0);
        collapsed = true;
    } else if (u_is_seasonal_herb > 0.5) {
        float snow_depth_m = 0.0;
        if (u_snow_lut_enabled > 0.5) {
            float swe_flat = sample_snow_lut_flat_shade_swe(
                u_snow_lut_tex, u_asl_datum_m + inst_scene.y,
                u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.0);
            snow_depth_m = swe_flat * (1000.0 / max(u_snow_density, 1.0));
        } else {
            snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
        }
        float bury = smoothstep(0.035, 0.12, snow_depth_m);
        if (bury >= 0.99) {
            VERTEX = vec3(0.0);
            collapsed = true;
        } else if (bury > 0.001) {
            VERTEX.y *= (1.0 - bury * 0.72);
        }
    }
    if (!collapsed && u_alpha_scissor >= 0.0) {
        float anchor_w = u_conifer_fit
            ? smoothstep(0.90, 2.60, length(VERTEX.xz))
            : smoothstep(0.04, 0.55, VERTEX.y);
        float amp = u_conifer_fit ? 0.014 : 0.020;
        float freq = u_conifer_fit ? 1.6 : 1.8;
        VERTEX += eval_foliage_wind_sway(inst_scene.xz, VERTEX, u_wind_dir_xz, TIME, anchor_w, amp, freq);
    }
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    v_mat_specular = 0.5;
    v_bough_snow = 0.0;
    vec3 raw_wn = normalize(v_world_norm);
    vec3 face_wn = FRONT_FACING ? raw_wn : -raw_wn;
    if (!FRONT_FACING) {
        NORMAL = -NORMAL;
    }
    // Smooth outward crown normal blend breaks up flat backlit needle-card facet flashes.
    if (u_alpha_scissor >= 0.0 && u_is_seasonal_herb < 0.5) {
        vec3 crown_view_n = normalize((VIEW_MATRIX * vec4(normalize(v_crown_nrm), 0.0)).xyz);
        if (dot(crown_view_n, NORMAL) < 0.0) {
            crown_view_n = -crown_view_n;
        }
        float crown_blend = u_is_shrub > 0.5 ? 0.14 : 0.36;
        NORMAL = normalize(mix(NORMAL, crown_view_n, crown_blend));
    }
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec2 uv_dx = dFdx(uv);
    vec2 uv_dy = dFdy(uv);
    if (v_cam_dist > u_fade_start) {
        float fade_vis = 1.0 - smoothstep(u_fade_start, u_fade_end, v_cam_dist);
        if (fade_vis <= foliage_ign(FRAGCOORD.xy)) {
            discard;
        }
    }

    vec4 alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy);
    float alpha = alb.a * u_albedo_color.a;
    if (u_alpha_scissor >= 0.0 && alpha < u_alpha_scissor) {
        discard;
    }

    vec3 final_alb = alb.rgb * u_albedo_color.rgb;
    if (u_is_seasonal_herb > 0.5) {
        float hl = linear_luma(final_alb);
        vec3 dry_herb = vec3(hl * 1.24, hl * 0.86, hl * 0.40);
        final_alb = mix(final_alb, dry_herb, smoothstep(0.22, 0.90, u_grass_curing_frac) * 0.78);
    }
    float rgh;
    vec3 nrm_map;
    float ao_val;
    eval_foliage_pbr_maps(
        uv, uv_dx, uv_dy, u_roughness, u_has_roughness, u_roughness_tex, u_roughness_mask,
        u_has_normal, u_normal_tex, u_has_ao, u_ao_tex, u_ao_mask,
        rgh, nrm_map, ao_val);

    float bough_snow = 0.0;
    // Hedstrom & Pomeroy (1998) / Storck et al. (2002) canopy snow unloading across +0.8..+4.8 C.
    float melt_atten = 1.0 - smoothstep(0.35, 0.85, u_prop_snow_melt);
    if (u_is_seasonal_herb < 0.5 && u_alpha_scissor >= 0.0 && melt_atten > 0.001) {
        float elev_asl = u_asl_datum_m + v_scene_pos_m.y;
        float snow_amt = smoothstep(0.12, 0.65, u_prop_snow_cover);
        if (u_snow_lut_enabled > 0.5) {
            float swe_m = sample_snow_lut_flat_shade_swe(
                u_snow_lut_tex, elev_asl,
                u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.35);
            snow_amt = smoothstep(0.06, 0.28, swe_m);
        }
        vec3 snow_p = v_local_m + vec3(v_inst_phase * 2.1, 0.0, v_inst_phase * 1.3);
        float clump_n = foliage_vnoise3(snow_p * 1.65 + vec3(1.7, 0.9, 4.3)) * 0.62
                      + foliage_vnoise3(snow_p * 4.6 + vec3(5.3, 2.1, 1.1)) * 0.38;
        float bough_horiz = abs(raw_wn.y);
        float top_view = smoothstep(-0.55, -0.05, face_wn.y);
        bool is_sapling = (!u_conifer_fit && u_is_shrub < 0.5);
        float crown_exp = is_sapling
            ? mix(0.72, 1.0, smoothstep(0.05, 0.70, v_crown_frac))
            : mix(0.45, 1.0, smoothstep(0.15, 0.85, v_crown_frac));
        float horiz_w = is_sapling
            ? smoothstep(0.16, 0.50, bough_horiz + (clump_n - 0.5) * 0.26)
            : smoothstep(0.24, 0.58, bough_horiz + (clump_n - 0.5) * 0.26);
        float clump_w = is_sapling
            ? smoothstep(0.20, 0.56, clump_n + snow_amt * 0.44)
            : smoothstep(0.26, 0.62, clump_n + snow_amt * 0.38);
        float snow_cap_max = u_is_shrub > 0.5 ? 0.42 : 0.90;
        bough_snow = clamp(
            snow_amt
            * horiz_w
            * top_view * crown_exp
            * clump_w
            * melt_atten * snow_cap_max,
            0.0, snow_cap_max);
    }
    v_bough_snow = bough_snow;

    float spec_val = u_specular;
    float is_leaf = step(0.0, u_alpha_scissor);
    float porosity = mix(0.70, 0.30, is_leaf);
    float wet_rgh_floor = mix(0.36, 0.44, is_leaf);
    float wet_spec_target = mix(0.40, 0.30, is_leaf);
    apply_rain_wetness(final_alb, rgh, spec_val, u_rain_wetness, porosity, 1.0 - bough_snow, wet_rgh_floor, wet_spec_target);

    if (bough_snow > 0.002) {
        final_alb = mix(final_alb, vec3(0.86, 0.90, 0.95), bough_snow);
        rgh = mix(rgh, 0.84, bough_snow);
        spec_val = mix(spec_val, 0.06, bough_snow);
    }

    ALBEDO = final_alb;
    ROUGHNESS = rgh;
    METALLIC = u_metallic;
    SPECULAR = spec_val;
    v_mat_specular = spec_val;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = nrm_map;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    if (u_has_ao > 0.5) {
        AO = ao_val;
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    if (u_has_backlight > 0.5 || bough_snow > 0.002) {
        vec3 base_bl = u_has_backlight > 0.5 ? u_backlight : vec3(0.0);
        if (u_is_seasonal_herb < 0.5 && u_is_shrub < 0.5 && u_alpha_scissor >= 0.0) {
            float rim_scale = u_conifer_fit
                ? mix(0.45, 1.35, v_crown_rim)
                : mix(0.45, 1.20, v_crown_rim);
            base_bl *= rim_scale;
        }
        vec3 dry_bl = base_bl * (1.0 - smoothstep(0.0, 0.22, bough_snow));
        BACKLIGHT = mix(dry_bl, vec3(0.32, 0.42, 0.54), smoothstep(0.08, 0.35, bough_snow));
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
    if (LIGHT_IS_DIRECTIONAL && u_is_seasonal_herb < 0.5 && u_is_shrub < 0.5 && u_alpha_scissor >= 0.0 && u_has_backlight > 0.5) {
        float dry_gate = 1.0 - smoothstep(0.0, 0.10, v_bough_snow);
        if (dry_gate > 0.002) {
            float ct = dot(VIEW, -LIGHT);
            float fwd_gate = smoothstep(0.20, 0.65, max(ct, 0.0));
            if (fwd_gate > 0.002) {
                // Henyey-Greenstein (1941) / Stenberg (1996) thin-needle forward scattering (g = 0.62) [D].
                const float G = 0.62;
                float hg = (1.0 - G * G) / (4.0 * PI * pow(max(1.0 + G * G - 2.0 * G * ct, 0.04), 1.5));
                float back_wrap = clamp((-dot(NORMAL, LIGHT) + 0.45) / 1.45, 0.0, 1.0);
                float cloud_t = sample_rockies_cloud_shadow(v_scene_pos_m);
                float eff_atten = ATTENUATION * cloud_t;
                float sun_up_gate = smoothstep(0.02, 0.14, dot(LIGHT, normalize(v_up_view)));
                // Beer-Lambert outer-spire optical-porosity floor strictly within the close solar aureole [D].
                float rim_gap = u_conifer_fit
                    ? (cloud_t * 0.10
                        * smoothstep(0.55, 0.95, v_crown_rim)
                        * smoothstep(0.45, 0.80, v_crown_frac)
                        * smoothstep(0.72, 0.96, max(ct, 0.0))
                        * sun_up_gate)
                    : 0.0;
                float eff_rim_atten = max(eff_atten, rim_gap);
                vec3 warm_trans = BACKLIGHT * ALBEDO * vec3(1.16, 0.88, 0.72);
                SPECULAR_LIGHT += LIGHT_COLOR * eff_rim_atten * warm_trans * (hg * back_wrap * fwd_gate * 1.35 * dry_gate);
            }
        }
    }
}
