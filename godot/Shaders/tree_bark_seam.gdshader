shader_type spatial;
render_mode cull_back;

// Domain-focused tree bark & root seam shader: standing conifer/aspen trunks and exposed conifer/aspen roots.
// Vertex attribute contract:
//   COLOR.rgb = per-instance bark tint (R < 0.8 flags lightning-charred trunks when u_conifer_fit is active)
//   COLOR.a   = packed stem-radius fit ratio (when u_conifer_fit is true) or lightning-char mask (< 0.35 = charred)
//   UV2       = branch-collar parent chart: ring = floor((UV2.x + 1) / 4); parent UV = UV2 - (4 * ring, 0);
//               negative UV2.y flags dead aspen branch stubs exposing bare wood.

#include "res://Shaders/conifer_fit.gdshaderinc"
#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"
#include "res://Shaders/ground_seam_core.gdshaderinc"
#include "res://Shaders/aspen_season.gdshaderinc"

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_disp_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_dirt : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_moss : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_snow_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_disp = 0.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.85;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.5;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;

uniform float u_blend_height = 0.45;
uniform float u_root_plunge = 0.0;
uniform float u_collar_sink_m = 0.0;
uniform vec4 u_height_above_base_plane = vec4(0.0, 1.0, 0.0, 0.0);
uniform vec3 u_mesh_up = vec3(0.0, 1.0, 0.0);
uniform vec2 u_world_origin_xz = vec2(0.0);
uniform bool u_conifer_fit = false;
uniform float u_conifer_bark = 0.0;
uniform vec2 u_bark_tile_size_m = vec2(2.0);
uniform bool u_bark_whole_stem = false;
uniform float u_aspen_bark = 0.0;
uniform vec4 u_aspen_wood_color : source_color = vec4(0.0);
uniform float u_aspen_wood_roughness = 0.0;
uniform float u_branch_collar = 0.0;
uniform float u_is_root = 0.0;

uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
global uniform float u_rain_wetness;
global uniform vec2 u_wind_dir_xz;

varying float v_height_m;
varying vec3 v_scene_pos_m;
varying vec3 v_world_norm;
varying vec4 v_inst_color;
varying vec4 v_parent_chart;
varying float v_pom_shadow;
varying float v_mat_specular;

// Rocky Mountain conifer bark grading: tempers 2K Poly Haven pine_bark (u_has_ao > 0.5, luma ~0.098) toward
// weathered cinnamon-umber/grey-brown while calibrating pale PersonalWood scans (u_has_ao < 0.5) via dynamic
// coarsest-mip bark_mean reflectance so vertical furrows & synthetic crevice AO match across conifer species [D].
void eval_conifer_bark_grade(inout vec3 alb, vec3 surface_p, float has_ao, float bark_mean, out float out_synth_fissure) {
    float c_luma = linear_luma(alb);
    float dark_furrow;
    if (has_ao > 0.5) {
        float plate_var = foliage_fbm4(vec3(surface_p.x * 2.4, surface_p.y * 0.75, surface_p.z * 2.4) + vec3(5.3, 1.7, 3.1));
        vec3 weathered = mix(vec3(c_luma), alb, mix(0.68, 0.86, smoothstep(0.30, 0.72, plate_var)));
        alb = mix(alb, weathered * vec3(0.95, 0.94, 0.92), 0.70);
        dark_furrow = 1.0 - smoothstep(0.045, 0.115, c_luma);
    } else {
        float rel_luma = c_luma / max(bark_mean, 0.05);
        float cal_scale = clamp(0.112 / max(bark_mean, 0.05), 0.35, 1.0);
        alb *= cal_scale;
        float gl = c_luma * cal_scale;
        vec3 warm_bark = vec3(gl * 1.12, gl * 0.97, gl * 0.84);
        alb = mix(alb, warm_bark, 0.26);
        dark_furrow = 1.0 - smoothstep(0.62, 1.08, rel_luma);
    }
    float fissure_noise = foliage_fbm4(vec3(surface_p.x * 5.2, surface_p.y * 1.25, surface_p.z * 5.2) + vec3(2.3, 0.9, 6.1));
    out_synth_fissure = clamp(dark_furrow * 0.70 + (1.0 - smoothstep(0.28, 0.64, fissure_noise)) * 0.45, 0.0, 0.85);
    if (has_ao < 0.5) {
        alb *= 1.0 - out_synth_fissure * 0.36;
    }
}

void vertex() {
    float rebased_y = dot(u_height_above_base_plane.xyz, VERTEX) + u_height_above_base_plane.w;
    float up_scale = length((MODEL_MATRIX * vec4(u_mesh_up, 0.0)).xyz);
    float stem_ratio = 1.0;
    if (u_conifer_fit) {
        stem_ratio = fit_tree_radius(COLOR.a, CONIFER_COLLAR_RADIUS_M, CONIFER_CROWN_RADIUS_M, VERTEX, NORMAL, TANGENT, BINORMAL);
    }

    v_parent_chart = vec4(0.0);
    if (u_branch_collar > 0.5) {
        float ring = floor((UV2.x + 1.0) / 4.0);
        if (ring > 0.5) {
            v_parent_chart.xy = UV2 - vec2(4.0 * ring, 0.0);
            v_parent_chart.z = 1.0 - smoothstep(1.0, 7.0, ring);
            if (u_aspen_bark > 0.5 && UV2.y < 0.0) {
                v_parent_chart.y = -UV2.y;
                v_parent_chart.w = 1.0 - v_parent_chart.z;
            }
        }
    }

    if (u_conifer_bark > 0.5) {
        vec3 axis_x = MODEL_MATRIX[0].xyz;
        float radial_scale = length(axis_x) * stem_ratio;
        vec2 phase = length(axis_x.xz) > 1e-5 ? normalize(axis_x.xz) : vec2(1.0, 0.0);
        if (u_is_root > 0.5) {
            UV.x -= UV.x > 1.0 ? 2.0 : 0.0;
            UV *= vec2(0.24 * radial_scale, 0.20 * length(MODEL_MATRIX[2].xyz));
        } else {
            float turns = max(1.0, round(PI * radial_scale / max(u_bark_tile_size_m.x, 1e-4)));
            vec2 repeats = vec2(turns, 1.47 * up_scale / max(u_bark_tile_size_m.y, 1e-4));
            if (u_bark_whole_stem) {
                float circumference = 2.0 * PI * 0.488 * radial_scale;
                repeats = vec2(1.0, 1.47 * up_scale / max(1.5 * circumference, 1e-4));
            }
            UV *= repeats;
            v_parent_chart.xy = v_parent_chart.xy * repeats + phase;
        }
        UV += phase;
    }

    v_height_m = (rebased_y - u_root_plunge) * up_scale - u_collar_sink_m;
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_world_norm = normalize(MODEL_NORMAL_MATRIX * NORMAL);
    v_inst_color = COLOR;
    if (u_conifer_fit) {
        v_inst_color.a = COLOR.r < 0.8 ? 0.20 : 1.0;
    }
}

void fragment() {
    v_pom_shadow = 1.0;
    v_mat_specular = 0.5;
    vec3 surface_p = vec3(v_scene_pos_m.x + u_world_origin_xz.x, v_scene_pos_m.y, v_scene_pos_m.z + u_world_origin_xz.y);
    vec3 d_sp_dx = dFdx(surface_p);
    vec3 d_sp_dy = dFdy(surface_p);
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec2 uv_dx = dFdx(uv);
    vec2 uv_dy = dFdy(uv);
    vec2 collar_uv = v_parent_chart.xy * u_uv_scale + u_uv_offset;
    vec2 collar_dx = dFdx(collar_uv);
    vec2 collar_dy = dFdy(collar_uv);
    vec3 dpdx = dFdx(VERTEX);
    vec3 dpdy = dFdy(VERTEX);
    float cam_dist = length(v_scene_pos_m - CAMERA_POSITION_WORLD);

    float exposed = v_parent_chart.w * u_aspen_wood_color.a;
    float is_aspen_bark = u_aspen_bark * (1.0 - exposed);

    // Steep Bark POM + 4-step horizon self-shadowing (0..10 m, fading 6..10 m, masked out on branch collars).
    float pom_shadow = 1.0;
    if (u_has_disp > 0.5 && cam_dist < 10.0 && u_is_root < 0.5 && exposed < 0.99) {
        vec3 v_ts = vec3(dot(VIEW, TANGENT), dot(VIEW, BINORMAL), dot(VIEW, NORMAL));
        float bark_pom_w = (1.0 - smoothstep(6.0, 10.0, cam_dist))
                         * (1.0 - clamp(v_parent_chart.z, 0.0, 1.0))
                         * (1.0 - exposed)
                         * smoothstep(0.22, 0.58, v_ts.z);
        if (bark_pom_w > 0.002) {
            int num_steps = int(mix(10.0, 6.0, clamp(v_ts.z, 0.0, 1.0)));
            float eff_depth = 0.026 * bark_pom_w;
            vec2 delta_uv = ((v_ts.xy / max(v_ts.z, 0.35)) * eff_depth) / float(num_steps);
            float layer_step = 1.0 / float(num_steps);
            vec2 cur_uv = uv;
            vec2 prev_uv = uv;
            float cur_layer = 0.0;
            float prev_layer = 0.0;
            float cur_h = textureGrad(u_disp_tex, cur_uv, uv_dx, uv_dy).r;
            float prev_h = cur_h;
            for (int step_i = 0; step_i < 10; step_i++) {
                if (step_i >= num_steps || cur_layer >= (1.0 - cur_h)) {
                    break;
                }
                prev_uv = cur_uv;
                prev_layer = cur_layer;
                prev_h = cur_h;
                cur_uv -= delta_uv;
                cur_layer += layer_step;
                cur_h = textureGrad(u_disp_tex, cur_uv, uv_dx, uv_dy).r;
            }
            float after_d = (1.0 - cur_h) - cur_layer;
            float before_d = (1.0 - prev_h) - prev_layer;
            float sec_w = clamp(-after_d / max(before_d - after_d, 1e-4), 0.0, 1.0);
            vec2 hit_uv = mix(cur_uv, prev_uv, sec_w);
            float hit_h = mix(cur_h, prev_h, sec_w);
            uv = hit_uv;

            vec3 sun_dir_w = normalize(vec3(u_cloud_shadow_ray.x, 1.0, u_cloud_shadow_ray.z));
            vec3 sun_view = normalize((VIEW_MATRIX * vec4(sun_dir_w, 0.0)).xyz);
            vec3 l_ts = vec3(dot(sun_view, TANGENT), dot(sun_view, BINORMAL), dot(sun_view, NORMAL));
            float l_gate = smoothstep(0.05, 0.24, l_ts.z);
            if (l_gate > 0.002) {
                float max_rise = max(1.0 - hit_h, 0.02);
                vec2 l_ray = (l_ts.xy / max(l_ts.z, 0.28)) * (eff_depth * 1.45);
                float max_occ = 0.0;
                for (int sh_i = 1; sh_i <= 4; sh_i++) {
                    float frac = float(sh_i) * 0.25;
                    vec2 sh_uv = hit_uv + l_ray * (frac * max_rise);
                    float sh_h = textureGrad(u_disp_tex, sh_uv, uv_dx, uv_dy).r;
                    float ray_h = hit_h + frac * max_rise;
                    float occ = (sh_h - ray_h) * (1.0 - frac * 0.45);
                    max_occ = max(max_occ, occ);
                }
                pom_shadow = 1.0 - clamp(max_occ * 2.1, 0.0, 0.42) * bark_pom_w * l_gate;
            }
        }
    }

    vec3 alb = textureGrad(u_albedo_tex, uv, uv_dx, uv_dy).rgb * u_albedo_color.rgb;
    float rgh = u_has_roughness > 0.5
        ? dot(textureGrad(u_roughness_tex, uv, uv_dx, uv_dy), u_roughness_mask) * u_roughness
        : u_roughness;
    vec3 nrm = u_has_normal > 0.5 ? textureGrad(u_normal_tex, uv, uv_dx, uv_dy).rgb : vec3(0.5, 0.5, 1.0);
    float nrm_depth = u_has_normal > 0.5 ? u_normal_scale : 1.0;

    if (u_branch_collar > 0.5 && v_parent_chart.z > 0.0) {
        float parent = v_parent_chart.z;
        vec3 color = textureGrad(u_albedo_tex, collar_uv, collar_dx, collar_dy).rgb;
        alb = mix(alb, color * u_albedo_color.rgb, parent);
        if (u_has_normal > 0.5) {
            vec2 slope = textureGrad(u_normal_tex, collar_uv, collar_dx, collar_dy).rg - 0.5;
            slope = rotate_parent_slope(slope, dpdx, dpdy, collar_dx, collar_dy, TANGENT, BINORMAL);
            nrm.xy = mix(nrm.xy, slope + 0.5, parent);
        }
        if (u_has_roughness > 0.5) {
            vec4 rough = textureGrad(u_roughness_tex, collar_uv, collar_dx, collar_dy);
            rgh = mix(rgh, dot(rough, u_roughness_mask) * u_roughness, parent);
        }
    }
    if (exposed > 0.0) {
        alb = mix(alb, u_aspen_wood_color.rgb, exposed);
        rgh = mix(rgh, u_aspen_wood_roughness, exposed);
        nrm = mix(nrm, vec3(0.5, 0.5, 1.0), exposed);
        nrm_depth = mix(nrm_depth, 1.0, exposed);
    } else if (u_conifer_bark > 0.5 && u_is_root < 0.5) {
        // Maintain crisp scaly bark plate relief on non-POM scans and midground trunks beyond 6..10 m POM fade [D].
        nrm_depth *= u_has_ao < 0.5 ? 1.40 : mix(1.12, 1.38, smoothstep(6.0, 22.0, cam_dist));
    }

    // Shigo branch-bark-ridge collar creasing: sharpen furrow slope and darken recessed collar crease.
    float collar_crease = u_branch_collar > 0.5
        ? (4.0 * v_parent_chart.z * (1.0 - v_parent_chart.z)) : 0.0;
    nrm.xy = clamp(vec2(0.5) + (nrm.xy - vec2(0.5)) * (1.0 + 0.35 * collar_crease), vec2(0.01), vec2(0.99));
    float collar_ao = mix(1.0, 0.74, collar_crease);

    vec3 tri_w = pow(abs(v_world_norm), vec3(4.0));
    tri_w /= max(tri_w.x + tri_w.y + tri_w.z, 0.0001);

    float detail_w = (1.0 - smoothstep(8.0, 22.0, cam_dist)) * (1.0 - is_aspen_bark);
    if (u_conifer_bark < 0.5) {
        apply_triplanar_bark_detail(
            u_detail_albedo, u_detail_normal, surface_p, d_sp_dx, d_sp_dy,
            tri_w, detail_w, 0.42, u_is_root > 0.5 ? 0.80 : 0.65,
            VIEW_MATRIX, TANGENT, BINORMAL, alb, nrm);
    } else if (u_has_ao > 0.5) {
        apply_triplanar_bark_detail(
            u_detail_albedo, u_detail_normal, surface_p, d_sp_dx, d_sp_dy,
            tri_w, detail_w, 0.10, 0.35,
            VIEW_MATRIX, TANGENT, BINORMAL, alb, nrm);
    } else {
        float detail_w_pw = (1.0 - smoothstep(10.0, 24.0, cam_dist)) * (1.0 - is_aspen_bark);
        apply_triplanar_bark_detail(
            u_detail_albedo, u_detail_normal, surface_p, d_sp_dx, d_sp_dy,
            tri_w, detail_w_pw, 0.12, 0.42,
            VIEW_MATRIX, TANGENT, BINORMAL, alb, nrm);
    }

    float h_above = max(v_height_m, 0.0);
    vec3 ground_col, moss_col;
    float ground_moss_n;
    eval_ground_collar_palette(u_ground_dirt, u_ground_moss, surface_p, v_world_norm, ground_col, moss_col, ground_moss_n);
    float ao_noise = (foliage_fbm4(surface_p * 4.5 + vec3(1.9, 0.4, 3.7)) - 0.5) * 0.08;
    float h_ao = max(h_above + ao_noise, 0.0);
    float contact_ao = u_is_root > 0.5
        ? mix(0.74, 1.0, smoothstep(0.0, 0.10, h_ao))
        : mix(0.42, 1.0, smoothstep(0.0, 0.34, h_ao));

    float synth_fissure = 0.0;
    float bark_mean = (u_conifer_bark >= 0.5 && u_has_ao < 0.5)
        ? max(linear_luma(textureLod(u_albedo_tex, vec2(0.5), 99.0).rgb * u_albedo_color.rgb), 0.05)
        : 0.098;
    if (u_is_root > 0.5) {
        // Skip lift when pale aspen or fallback dark-root scan already carries an exposure multiplier in u_albedo_color.
        if (u_albedo_color.r < 1.5) {
            if (u_conifer_bark >= 0.5) {
                eval_conifer_bark_grade(alb, surface_p, u_has_ao, bark_mean, synth_fissure);
            } else {
                float r_luma = linear_luma(alb);
                float r_dark = 1.0 - smoothstep(0.03, 0.11, r_luma);
                if (r_dark > 0.002) {
                    vec3 r_lifted = pow(max(alb, vec3(0.004)), vec3(0.70)) * vec3(0.40, 0.36, 0.32);
                    alb = mix(alb, max(alb, r_lifted), r_dark * 0.65);
                }
            }
        }
        rgh = max(rgh, 0.88);
    } else if (is_aspen_bark > 0.01) {
        vec3 bark_muted = eval_aspen_weathered_bark(alb, surface_p);
        alb = mix(alb, bark_muted, is_aspen_bark * 0.94);
        // Mature Colorado Populus tremuloides develops dark corky furrowed bark around the basal root collar.
        float cork_n = foliage_fbm4(vec3(surface_p.x * 5.2, surface_p.y * 1.8, surface_p.z * 5.2) + vec3(3.3, 1.7, 6.9));
        float basal_cork = is_aspen_bark
            * (1.0 - smoothstep(0.10, 0.72, h_above + (cork_n - 0.5) * 0.20))
            * smoothstep(0.28, 0.72, cork_n);
        alb = mix(alb, vec3(0.048, 0.046, 0.043), basal_cork * 0.68);
        rgh = mix(rgh, max(rgh, 0.91), is_aspen_bark);
        rgh = mix(rgh, 0.96, basal_cork * 0.65);
    } else if (u_conifer_bark < 0.5) {
        float c_luma = linear_luma(alb);
        float too_dark = 1.0 - smoothstep(0.03, 0.11, c_luma);
        if (too_dark > 0.002) {
            vec3 lifted = pow(max(alb, vec3(0.004)), vec3(0.70)) * vec3(0.40, 0.36, 0.32);
            alb = mix(alb, max(alb, lifted), too_dark * 0.65);
        }
        rgh = max(rgh, 0.90);
    } else {
        eval_conifer_bark_grade(alb, surface_p, u_has_ao, bark_mean, synth_fissure);
        rgh = max(rgh, 0.86);
    }

    // Trunk-base & root-collar soil/moss grounding seam (moss capped <= 0.14 in shaded/damp crevices).
    float tree_h_warp = max(h_above + (ground_moss_n - 0.5) * 0.10, 0.0);
    float seam = 1.0 - smoothstep(0.0, u_blend_height * mix(0.92, 0.64, is_aspen_bark), tree_h_warp);
    float up_root = smoothstep(0.05, 0.65, v_world_norm.y);
    float moss_reach = u_blend_height * mix(1.15, 0.52, is_aspen_bark);
    float damp_crevice = clamp(0.35 + 0.65 * clamp(-v_world_norm.z, 0.0, 1.0), 0.0, 1.0)
                       * (1.0 - smoothstep(0.18, 0.72, v_world_norm.y));
    float bark_moss = (1.0 - smoothstep(0.03, moss_reach, h_above))
        * mix(clamp(0.30 + 0.70 * up_root, 0.0, 1.0), damp_crevice, u_is_root)
        * smoothstep(0.48, 0.78, ground_moss_n + seam * 0.20)
        * mix(0.18, 0.10, is_aspen_bark);
    bark_moss = min(bark_moss, 0.14);
    float seam_w = seam * mix(0.42, 0.30, is_aspen_bark) * (u_is_root > 0.5 ? 0.55 : 1.0);
    vec3 seam_col = mix(ground_col, moss_col, clamp(bark_moss * 3.0, 0.0, 0.55));
    alb = mix(alb, seam_col, clamp(max(seam_w, bark_moss), 0.0, u_is_root > 0.5 ? 0.28 : 0.44));
    rgh = mix(rgh, 0.94, clamp(max(seam_w, bark_moss) * 0.72, 0.0, 1.0));

    alb *= contact_ao * v_inst_color.rgb;
    if (v_inst_color.a < 0.35) {
        float char_mask = 1.0 - smoothstep(0.20, 0.35, v_inst_color.a);
        float char_streak = smoothstep(0.32, 0.68, foliage_fbm4(surface_p * vec3(1.9, 0.48, 1.9) + vec3(3.7, 1.1, 8.3)));
        alb = apply_lightning_char_tint(alb, char_mask * mix(ASPEN_CHAR_MIN_MASK, ASPEN_CHAR_MAX_MASK, char_streak));
        rgh = mix(rgh, 0.97, char_mask * 0.85);
    }

    float elev_asl = u_asl_datum_m + surface_p.y;
    float prop_snow_amt = sample_prop_snow_amt(
        u_snow_lut_tex, u_snow_lut_enabled, elev_asl,
        u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, v_world_norm, u_prop_snow_cover);
    float bark_snow_mask = u_is_root > 0.5
        ? smoothstep(0.15, 0.65, prop_snow_amt)
        : smoothstep(0.15, 0.65, prop_snow_amt) * smoothstep(0.36, 0.80, v_world_norm.y);

    float char_spec_atten = v_inst_color.a < 0.35 ? (0.20 + 0.80 * smoothstep(0.20, 0.35, v_inst_color.a)) : 1.0;
    float spec_val = u_specular * char_spec_atten;
    float rain_exposure = (0.45 + 0.55 * smoothstep(-0.20, 0.50, v_world_norm.y)) * (1.0 - bark_snow_mask);
    float bark_h = u_has_disp > 0.5
        ? textureGrad(u_disp_tex, uv, uv_dx, uv_dy).r
        : clamp(linear_luma(alb) * 6.5, 0.0, 1.0);
    float runnel_n = foliage_fbm4(vec3(surface_p.x * 4.5, surface_p.y * 0.65, surface_p.z * 4.5) + vec3(2.1, 0.4, 5.7));
    float plate_ridge = smoothstep(0.36, 0.78, bark_h + 0.22 * (runnel_n - 0.5));
    float rain_film = plate_ridge * (1.0 - bark_snow_mask);
    float upward_ledge = smoothstep(0.32, 0.78, v_world_norm.y);
    float plate_glaze_rgh = mix(0.34, 0.24, smoothstep(0.35, 0.85, runnel_n));
    float wet_rgh_floor = mix(mix(0.68, plate_glaze_rgh, rain_film), mix(0.56, 0.22, rain_film), upward_ledge);
    float wet_spec_target = mix(mix(0.14, 0.42, rain_film), mix(0.18, 0.46, rain_film), upward_ledge) * char_spec_atten;
    apply_rain_wetness(alb, rgh, spec_val, u_rain_wetness, 0.58, rain_exposure, wet_rgh_floor, wet_spec_target);

    vec3 snow_backlight = vec3(0.0);
    if (u_is_root > 0.5) {
        float root_snow_cap = apply_prop_snow_cap(
            u_snow_tex, surface_p, d_sp_dx, d_sp_dy, v_world_norm, tri_w,
            h_above, elev_asl, prop_snow_amt, u_prop_snow_melt,
            0.0, contact_ao, 0.0, 0.0, false, true,
            alb, nrm, rgh, spec_val, snow_backlight);
        pom_shadow = mix(pom_shadow, 1.0, root_snow_cap);
    } else if (prop_snow_amt > 0.01) {
        float frost_n = foliage_fbm4(surface_p * 2.8 + vec3(4.1, 1.3, 7.7));
        float melt_fade = 1.0 - smoothstep(0.35, 0.85, clamp(u_prop_snow_melt, 0.0, 1.0));
        float up_frost = 0.0;
        if (v_world_norm.y > 0.25) {
            up_frost = smoothstep(0.14, 0.68, prop_snow_amt)
                * smoothstep(0.36, 0.82, v_world_norm.y + (frost_n - 0.5) * 0.18)
                * smoothstep(0.32, 0.72, frost_n + prop_snow_amt * 0.30)
                * mix(0.35, 1.0, melt_fade)
                * (u_conifer_bark > 0.5 ? 0.68 : 0.45);
        }
        float wind_frost = 0.0;
        if (u_prop_snow_cover > 0.08 && melt_fade > 0.001) {
            vec2 wind_from = length(u_wind_dir_xz) > 0.001 ? -normalize(u_wind_dir_xz) : vec2(-0.8320503, -0.5547002);
            float windward = smoothstep(-0.10, 0.78, dot(v_world_norm.xz, wind_from));
            float fissure_catch = u_conifer_bark > 0.5 ? mix(0.35, 1.0, synth_fissure) : smoothstep(0.38, 0.76, frost_n);
            float height_fade = smoothstep(0.10, 0.85, h_above);
            wind_frost = smoothstep(0.08, 0.62, u_prop_snow_cover)
                * windward
                * fissure_catch
                * height_fade
                * smoothstep(0.34, 0.74, frost_n + u_prop_snow_cover * 0.22)
                * melt_fade
                * (u_conifer_bark > 0.5 ? 0.42 : 0.24);
        }
        // Basal snow-drift collar aligned to displaced terrain snowline (minus canopy deficit & trunk tree-well) [D].
        float drift_collar = 0.0;
        if (melt_fade > 0.001) {
            float est_snow_h_m = 0.0;
            if (u_snow_lut_enabled > 0.5) {
                float swe_flat = sample_snow_lut_flat_shade_swe(
                    u_snow_lut_tex, elev_asl, u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, 0.35);
                float open_depth_m = swe_flat * (1000.0 / 310.0);
                float canopy_keep = u_conifer_bark > 0.5 ? 0.50 : 0.74;
                float basal_well = mix(0.12, 0.30, smoothstep(0.12, 0.55, clamp(u_prop_snow_melt, 0.0, 1.0)))
                                 * smoothstep(0.04, 0.28, open_depth_m);
                est_snow_h_m = clamp(open_depth_m * canopy_keep - basal_well, 0.0, 0.52);
            } else {
                est_snow_h_m = smoothstep(0.18, 0.80, prop_snow_amt) * 0.28;
            }
            float h_above_snow = max(h_above - est_snow_h_m, 0.0);
            float h_drift = max(h_above_snow + (frost_n - 0.5) * 0.12, 0.0);
            float groove_catch = u_conifer_bark > 0.5 ? mix(0.65, 1.0, synth_fissure) : 1.0;
            drift_collar = smoothstep(0.16, 0.54, prop_snow_amt)
                * (1.0 - smoothstep(0.03, 0.30, h_drift))
                * smoothstep(-0.35, 0.12, v_world_norm.y)
                * smoothstep(0.20, 0.64, frost_n + prop_snow_amt * 0.44)
                * groove_catch
                * melt_fade
                * mix(0.60, 0.88, smoothstep(0.36, 0.80, prop_snow_amt));
        }
        float trunk_frost = max(max(up_frost, wind_frost), drift_collar);
        if (trunk_frost > 0.002) {
            vec3 raw_frost_alb = textureGrad(u_snow_tex, surface_p.zy * 0.16, d_sp_dx.zy * 0.16, d_sp_dy.zy * 0.16).rgb * tri_w.x
                               + textureGrad(u_snow_tex, surface_p.xz * 0.16, d_sp_dx.xz * 0.16, d_sp_dy.xz * 0.16).rgb * tri_w.y
                               + textureGrad(u_snow_tex, surface_p.xy * 0.16, d_sp_dx.xy * 0.16, d_sp_dy.xy * 0.16).rgb * tri_w.z;
            vec3 frost_alb = eval_prop_snow_albedo(u_snow_tex, raw_frost_alb, u_prop_snow_melt);
            alb = mix(alb, frost_alb, trunk_frost);
            rgh = mix(rgh, 0.84, trunk_frost);
            spec_val = mix(spec_val, 0.06, trunk_frost);
            snow_backlight = vec3(0.32, 0.42, 0.54) * mix(0.78, 1.0, melt_fade) * trunk_frost;
            pom_shadow = mix(pom_shadow, 1.0, trunk_frost);
        }
    }

    v_pom_shadow = pom_shadow;
    ALBEDO = alb;
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    SPECULAR = spec_val;
    v_mat_specular = spec_val;
    BACKLIGHT = snow_backlight;
    METALLIC = u_metallic;
    NORMAL_MAP = nrm;
    NORMAL_MAP_DEPTH = nrm_depth;
    AO = 1.0;
    if (u_has_ao > 0.5) {
        AO = dot(textureGrad(u_ao_tex, uv, uv_dx, uv_dy), u_ao_mask);
        if (u_branch_collar > 0.5 && v_parent_chart.z > 0.0) {
            vec4 occlusion = textureGrad(u_ao_tex, collar_uv, collar_dx, collar_dy);
            AO = mix(AO, dot(occlusion, u_ao_mask), v_parent_chart.z);
        }
        AO *= collar_ao;
        AO_LIGHT_AFFECT = max(u_ao_light_affect, (u_conifer_bark > 0.5 || collar_crease > 0.01) ? 0.24 : 0.0);
    } else if (u_conifer_bark > 0.5) {
        AO = mix(1.0, 0.42, synth_fissure) * collar_ao;
        AO_LIGHT_AFFECT = max(u_ao_light_affect, 0.30);
    } else if (collar_crease > 0.01) {
        AO = collar_ao;
        AO_LIGHT_AFFECT = max(u_ao_light_affect, 0.24);
    }
}

void light() {
    float atten = LIGHT_IS_DIRECTIONAL ? (ATTENUATION * v_pom_shadow) : ATTENUATION;
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, atten, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
