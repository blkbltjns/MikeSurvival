shader_type spatial;
render_mode cull_back;

// Domain-focused rock seam shader: boulders, granite outcrops, talus scree, and wet river cobbles.
// Vertex attribute contract:
//   UV    = scanned boulder UV map (scaled by u_uv_scale + u_uv_offset)
//   COLOR = when COLOR.a < 0.75 (0.5 packed by TerrainStreamer3D), COLOR.r = burial_m subtracted from v_height_m

#include "res://Shaders/rockies_lighting.gdshaderinc"
#include "res://Shaders/snow_lut_common.gdshaderinc"
#include "res://Shaders/foliage_common.gdshaderinc"
#include "res://Shaders/ground_seam_core.gdshaderinc"

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_lichen_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_lichen_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_dirt : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_moss : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_snow_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_gravel_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_rock_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.85;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.22;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;

uniform float u_blend_height = 0.45;
uniform float u_root_plunge = 0.0;
uniform float u_collar_sink_m = 0.0;
uniform vec4 u_height_above_base_plane = vec4(0.0, 1.0, 0.0, 0.0);
uniform vec3 u_mesh_up = vec3(0.0, 1.0, 0.0);
uniform float u_rock_bedrock_blend = 0.86;
uniform vec2 u_world_origin_xz = vec2(0.0);
uniform float u_is_scree = 0.0;
uniform float u_wet_rock = 0.0;

uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
// Unified 2 m GPU watershed clipmap: R=snowDepthM (< -0.25 sentinel), G=soilSat [0..1], B=surfaceWaterDepthM, A=wetFlowSpeed.
uniform sampler2D u_surf_hydro_tex : filter_linear, repeat_disable;
uniform vec4 u_surf_hydro_origin_span = vec4(0.0, 0.0, 0.001953125, 0.0);
global uniform float u_rain_wetness;

varying float v_height_m;
varying vec3 v_scene_pos_m;
varying vec3 v_world_norm;
varying float v_mat_specular;

// Validity-weighted 4-tap textureLod sample of u_surf_hydro_tex feathered radially over 220..254 m from clipmap center.
vec4 sample_rock_surf_hydro_clipmap(vec2 scene_xz, out float out_weight) {
    out_weight = 0.0;
    if (u_surf_hydro_origin_span.w <= 0.5) {
        return vec4(0.0);
    }
    vec2 sh_uv = (scene_xz - u_surf_hydro_origin_span.xy) * u_surf_hydro_origin_span.z;
    if (sh_uv.x <= 0.004 || sh_uv.x >= 0.996 || sh_uv.y <= 0.004 || sh_uv.y >= 0.996) {
        return vec4(0.0);
    }
    float span_m = 1.0 / max(u_surf_hydro_origin_span.z, 1e-6);
    float dist_from_center_m = length((sh_uv - vec2(0.5)) * span_m);
    float sh_edge = smoothstep(0.004, 0.045, min(min(sh_uv.x, 1.0 - sh_uv.x), min(sh_uv.y, 1.0 - sh_uv.y)));
    float sh_rad = 1.0 - smoothstep(220.0, 254.0, dist_from_center_m);
    float base_w = sh_edge * sh_rad;
    if (base_w <= 0.001) {
        return vec4(0.0);
    }

    vec2 tex_size = vec2(textureSize(u_surf_hydro_tex, 0));
    vec2 inv_size = 1.0 / max(tex_size, vec2(1.0));
    vec2 tc = sh_uv * tex_size - vec2(0.5);
    vec2 p0 = floor(tc);
    vec2 f = clamp(tc - p0, vec2(0.0), vec2(1.0));
    vec2 max_p = tex_size - vec2(1.0);

    vec4 s00 = textureLod(u_surf_hydro_tex, (clamp(p0, vec2(0.0), max_p) + vec2(0.5)) * inv_size, 0.0);
    vec4 s10 = textureLod(u_surf_hydro_tex, (clamp(p0 + vec2(1.0, 0.0), vec2(0.0), max_p) + vec2(0.5)) * inv_size, 0.0);
    vec4 s01 = textureLod(u_surf_hydro_tex, (clamp(p0 + vec2(0.0, 1.0), vec2(0.0), max_p) + vec2(0.5)) * inv_size, 0.0);
    vec4 s11 = textureLod(u_surf_hydro_tex, (clamp(p0 + vec2(1.0, 1.0), vec2(0.0), max_p) + vec2(0.5)) * inv_size, 0.0);

    float w00 = (1.0 - f.x) * (1.0 - f.y) * step(-0.25, s00.r);
    float w10 = f.x * (1.0 - f.y) * step(-0.25, s10.r);
    float w01 = (1.0 - f.x) * f.y * step(-0.25, s01.r);
    float w11 = f.x * f.y * step(-0.25, s11.r);
    float valid_cov = w00 + w10 + w01 + w11;
    if (valid_cov <= 0.0001) {
        return vec4(0.0);
    }
    out_weight = base_w * valid_cov;
    return (s00 * w00 + s10 * w10 + s01 * w01 + s11 * w11) / valid_cov;
}

void eval_lichen_scan(vec3 p, float world_ny, float keep, vec3 lichen_alb, out vec3 out_col, out float out_mask) {
    float patchiness = foliage_fbm4(p * 0.82 + vec3(4.2, 1.8, 7.3));
    float exposure = smoothstep(0.18, 0.50, world_ny);
    float y = linear_luma(lichen_alb);
    float pale = smoothstep(0.048, 0.16, y);
    float crust = smoothstep(0.32, 0.56, patchiness + 0.18 * pale);
    out_mask = keep * exposure * crust;
    vec3 muted = lichen_alb * 0.42;
    float ml = linear_luma(muted);
    vec3 sage_ochre = vec3(ml * 0.96, ml * 1.03, ml * 0.84);
    vec3 tinted = mix(muted, sage_ochre, 0.35);
    float tl = linear_luma(tinted);
    out_col = tl > 0.105 ? tinted * (0.105 / tl) : tinted;
}

void vertex() {
    float rebased_y = dot(u_height_above_base_plane.xyz, VERTEX) + u_height_above_base_plane.w;
    float up_scale = length((MODEL_MATRIX * vec4(u_mesh_up, 0.0)).xyz);
    float burial_m = (COLOR.a < 0.75) ? COLOR.r : 0.0;
    v_height_m = (rebased_y - u_root_plunge) * up_scale - u_collar_sink_m - burial_m;
    v_scene_pos_m = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_world_norm = normalize(MODEL_NORMAL_MATRIX * NORMAL);
}

void fragment() {
    v_mat_specular = 0.5;
    vec3 surface_p = vec3(v_scene_pos_m.x + u_world_origin_xz.x, v_scene_pos_m.y, v_scene_pos_m.z + u_world_origin_xz.y);
    vec3 d_sp_dx = dFdx(surface_p);
    vec3 d_sp_dy = dFdy(surface_p);
    float pixel_m = max(length(d_sp_dx), length(d_sp_dy));
    vec2 uv = UV * u_uv_scale + u_uv_offset;

    vec3 alb = texture(u_albedo_tex, uv).rgb * u_albedo_color.rgb;
    float rgh = u_has_roughness > 0.5
        ? dot(texture(u_roughness_tex, uv), u_roughness_mask) * u_roughness
        : u_roughness;
    vec3 nrm = u_has_normal > 0.5 ? texture(u_normal_tex, uv).rgb : vec3(0.5, 0.5, 1.0);
    float nrm_depth = u_has_normal > 0.5 ? u_normal_scale : 1.0;

    vec3 tri_w = pow(abs(v_world_norm), vec3(4.0));
    tri_w /= max(tri_w.x + tri_w.y + tri_w.z, 0.0001);

    float cam_dist = length(v_scene_pos_m - CAMERA_POSITION_WORLD);
    float detail_w = 1.0 - smoothstep(10.0, 26.0, cam_dist);
    vec3 rock_gradient = vec3(0.0);
    if (detail_w > 0.002) {
        vec3 p = surface_p * 2.25;
        vec3 dp_dx = d_sp_dx * 2.25;
        vec3 dp_dy = d_sp_dy * 2.25;
        vec2 nx = textureGrad(u_detail_normal, p.zy, dp_dx.zy, dp_dy.zy).xy * 2.0 - 1.0;
        vec2 ny = textureGrad(u_detail_normal, p.xz, dp_dx.xz, dp_dy.xz).xy * 2.0 - 1.0;
        vec2 nz = textureGrad(u_detail_normal, p.xy, dp_dx.xy, dp_dy.xy).xy * 2.0 - 1.0;
        rock_gradient = mineral_gradient(nx, ny, nz, tri_w) * (detail_w * (u_has_normal < 0.5 ? 1.45 : 1.05));
    }

    float h_above = max(v_height_m, 0.0);
    vec3 ground_col, moss_col;
    float ground_moss_n;
    eval_ground_collar_palette(u_ground_dirt, u_ground_moss, surface_p, v_world_norm, ground_col, moss_col, ground_moss_n);
    float ao_noise = (foliage_fbm4(surface_p * 4.5 + vec3(1.9, 0.4, 3.7)) - 0.5) * 0.08;
    float h_ao = max(h_above + ao_noise, 0.0);
    float elev_asl = u_asl_datum_m + surface_p.y;
    float hydro_weight = 0.0;
    vec4 hydro_sample = sample_rock_surf_hydro_clipmap(v_scene_pos_m.xz, hydro_weight);
    float sh_snow_depth_m = hydro_weight > 0.001 ? max(hydro_sample.r, 0.0) : 0.0;
    float sh_soil_sat = hydro_weight > 0.001 ? clamp(hydro_sample.g, 0.0, 1.0) : 0.0;
    float sh_surf_depth_m = hydro_weight > 0.001 ? max(hydro_sample.b, 0.0) : 0.0;
    float sh_flow_speed_mps = hydro_weight > 0.001 ? clamp(hydro_sample.a, 0.0, 1.0) * 4.0 : 0.0;
    float open_water_w = smoothstep(0.0015, 0.015, sh_surf_depth_m);
    float wick_n = (foliage_fbm4(surface_p * 3.4 + vec3(2.3, 0.9, 6.1)) - 0.5) * 0.08;
    float vel_head_m = (sh_flow_speed_mps * sh_flow_speed_mps) / (2.0 * 9.80665);
    float water_splash_top_m = max(sh_surf_depth_m, 0.04 * open_water_w) + 0.14 * open_water_w + min(vel_head_m, 0.35) * open_water_w;
    float creek_meniscus = open_water_w
        * (1.0 - smoothstep(water_splash_top_m - 0.10, water_splash_top_m + 0.06, h_above + wick_n))
        * hydro_weight;

    float lut_snow_amt = sample_prop_snow_amt(
        u_snow_lut_tex, u_snow_lut_enabled, elev_asl,
        u_snow_lut_min_elev_m, u_snow_lut_max_elev_m, v_world_norm, u_prop_snow_cover);
    float hydro_snow_amt = smoothstep(0.015, 0.12, sh_snow_depth_m);
    float prop_snow_amt = mix(lut_snow_amt, hydro_snow_amt, hydro_weight);
    float contact_ao = mix(0.68, 1.0, smoothstep(0.0, u_blend_height * 0.34, h_ao));

    // Unify boulder albedo with world-space Colorado weathered granite matching terrain.gdshader.
    float alpine_f = smoothstep(3080.0, 3260.0, elev_asl);
    vec3 raw_rock = texture(u_rock_tex, surface_p.zy * 0.525).rgb * tri_w.x
                  + texture(u_rock_tex, surface_p.xz * 0.525).rgb * tri_w.y
                  + texture(u_rock_tex, surface_p.xy * 0.525).rgb * tri_w.z;
    float feldspar_t = smoothstep(0.24, 0.76,
        foliage_fbm4(surface_p * 0.22 + vec3(4.1, 1.3, 7.9)) * 0.65
        + foliage_fbm4(surface_p * 0.015 + vec3(8.2, 1.4, 11.7)) * 0.35);
    vec3 silver_granite = vec3(0.115, 0.120, 0.128);
    vec3 buff_granite = vec3(0.185, 0.148, 0.120);
    vec3 granite_col = mix(silver_granite, buff_granite, feldspar_t);
    float yl = linear_luma(raw_rock);
    float rock_mean = max(linear_luma(textureLod(u_rock_tex, vec2(0.5), 99.0).rgb), 0.01);
    float host_contrast = clamp(pow(max(yl / rock_mean, 0.001), 1.05), 0.66, 1.38);
    float scan_l = linear_luma(alb);
    float scan_mod = u_has_normal > 0.5
        ? clamp(pow(max(scan_l / 0.12, 0.001), 0.45), 0.78, 1.28)
        : 1.0;
    vec3 host = granite_col * host_contrast * scan_mod;
    float rock_mix = (u_has_normal < 0.5)
        ? clamp(u_rock_bedrock_blend, 0.0, 1.0)
        : clamp(u_rock_bedrock_blend * 0.88, 0.0, 1.0);
    alb = mix(alb, host, rock_mix);

    // Crustose lichen on exposed rocky surfaces below the high-alpine snowline (suppressed on wet river rocks).
    float bio_elev_fade = (1.0 - smoothstep(3150.0, 3260.0, elev_asl)) * (1.0 - alpine_f);
    float cam_dist_fade = 1.0 - smoothstep(45.0, 90.0, cam_dist);
    float lichen_keep = (1.0 - smoothstep(0.016, 0.040, pixel_m))
                      * (1.0 - smoothstep(3300.0, 3550.0, elev_asl))
                      * cam_dist_fade * (u_is_scree > 0.5 ? 0.60 : 1.0)
                      * (1.0 - smoothstep(0.2, 0.6, u_wet_rock))
                      * (1.0 - creek_meniscus);
    if (lichen_keep > 0.002 && v_world_norm.y > 0.12) {
        vec2 l_uv_x = surface_p.zy * 1.4;
        vec2 l_uv_y = surface_p.xz * 1.4;
        vec2 l_uv_z = surface_p.xy * 1.4;
        vec2 l_dx_x = d_sp_dx.zy * 1.4; vec2 l_dy_x = d_sp_dy.zy * 1.4;
        vec2 l_dx_y = d_sp_dx.xz * 1.4; vec2 l_dy_y = d_sp_dy.xz * 1.4;
        vec2 l_dx_z = d_sp_dx.xy * 1.4; vec2 l_dy_z = d_sp_dy.xy * 1.4;
        mat2 l_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
        vec2 l_uv2_x = (l_rot * surface_p.zy) * 0.62;
        vec2 l_uv2_y = (l_rot * surface_p.xz) * 0.62;
        vec2 l_uv2_z = (l_rot * surface_p.xy) * 0.62;
        vec2 l_dx2_x = (l_rot * d_sp_dx.zy) * 0.62; vec2 l_dy2_x = (l_rot * d_sp_dy.zy) * 0.62;
        vec2 l_dx2_y = (l_rot * d_sp_dx.xz) * 0.62; vec2 l_dy2_y = (l_rot * d_sp_dy.xz) * 0.62;
        vec2 l_dx2_z = (l_rot * d_sp_dx.xy) * 0.62; vec2 l_dy2_z = (l_rot * d_sp_dy.xy) * 0.62;

        vec3 lichen_alb1 = textureGrad(u_lichen_albedo, l_uv_x, l_dx_x, l_dy_x).rgb * tri_w.x
                         + textureGrad(u_lichen_albedo, l_uv_y, l_dx_y, l_dy_y).rgb * tri_w.y
                         + textureGrad(u_lichen_albedo, l_uv_z, l_dx_z, l_dy_z).rgb * tri_w.z;
        vec3 lichen_alb2 = textureGrad(u_lichen_albedo, l_uv2_x, l_dx2_x, l_dy2_x).rgb * tri_w.x
                         + textureGrad(u_lichen_albedo, l_uv2_y, l_dx2_y, l_dy2_y).rgb * tri_w.y
                         + textureGrad(u_lichen_albedo, l_uv2_z, l_dx2_z, l_dy2_z).rgb * tri_w.z;
        vec3 lichen_alb = mix(lichen_alb1, lichen_alb2, 0.42);

        vec2 lx = textureGrad(u_lichen_normal, l_uv_x, l_dx_x, l_dy_x).xy * 2.0 - 1.0;
        vec2 ly = textureGrad(u_lichen_normal, l_uv_y, l_dx_y, l_dy_y).xy * 2.0 - 1.0;
        vec2 lz = textureGrad(u_lichen_normal, l_uv_z, l_dx_z, l_dy_z).xy * 2.0 - 1.0;

        float scale_f = u_is_scree > 0.5 ? 1.55 : 1.0;
        vec3 lichen_col;
        float lichen_any;
        float rock_crevice_ok = smoothstep(0.050, 0.120, linear_luma(alb));
        eval_lichen_scan(surface_p * scale_f, v_world_norm.y, lichen_keep * rock_crevice_ok, lichen_alb, lichen_col, lichen_any);
        alb = mix(alb, lichen_col, lichen_any);
        rock_gradient = mix(rock_gradient, mineral_gradient(lx, ly, lz, tri_w) * 1.15, lichen_any);
        rgh = mix(rgh, 0.94, lichen_any);
    }

    // Forest moss on lower-elevation non-scree boulders.
    if (bio_elev_fade > 0.002 && u_is_scree < 0.5) {
        float moss_noise = foliage_fbm4(surface_p * 2.2 + vec3(3.1, 8.4, 1.7));
        float lower_shade = 1.0 - smoothstep(0.04, 0.42, h_above);
        float moss_cap = bio_elev_fade * smoothstep(0.62, 0.78, v_world_norm.y) * smoothstep(0.54, 0.74, moss_noise) * 0.55;
        float moss_crevice = bio_elev_fade * lower_shade * smoothstep(0.15, 0.65, v_world_norm.y) * smoothstep(0.46, 0.72, moss_noise) * 0.68;
        float moss_mask = clamp(max(moss_cap, moss_crevice), 0.0, 0.72);
        alb = mix(alb, moss_col, moss_mask);
        rgh = mix(rgh, 0.95, moss_mask);
    }

    // Soil/gravel ground-collar seam blend at dry rock foot (gated off wet/submerged creek rocks) [D].
    float collar_dry_gate = (1.0 - max(creek_meniscus, open_water_w)) * (1.0 - smoothstep(0.2, 0.6, u_wet_rock));
    float seam_height = u_blend_height * mix(0.56, 0.24, u_is_scree);
    float collar = (1.0 - smoothstep(0.0, seam_height, h_ao)) * (1.0 - smoothstep(0.15, 0.80, v_world_norm.y)) * collar_dry_gate;
    vec3 grit = texture(u_gravel_tex, surface_p.xz * 0.525).rgb;
    vec3 contact = mix(grit, ground_col, bio_elev_fade * (1.0 - u_is_scree));
    alb = mix(alb, contact, collar * 0.58);
    rgh = mix(rgh, 0.92, collar * 0.65);

    vec3 grad_view = (VIEW_MATRIX * vec4(rock_gradient, 0.0)).xyz;
    vec2 slopes = vec2(dot(grad_view, TANGENT), dot(grad_view, BINORMAL));
    vec2 uv_normal = nrm.xy * 2.0 - 1.0;
    float normal_z = sqrt(max(0.0, 1.0 - dot(uv_normal, uv_normal)));
    nrm = normalize(vec3(uv_normal + slopes * normal_z, max(normal_z, 0.05))) * 0.5 + 0.5;
    // Soften combined rock normal slightly toward vertex normal where soil packs against the dry foot [D].
    nrm = mix(nrm, vec3(0.5, 0.5, 1.0), collar * 0.35);

    float thin_snow_w = 1.0 - smoothstep(0.06, 0.10, sh_snow_depth_m);
    float hydro_wet_gate = max(open_water_w, thin_snow_w);
    // Smoothly bury small snowbank cobbles under spring snowpack when local snow exceeds 65% of rock height.
    float snow_burial = (1.0 - open_water_w)
                      * smoothstep(0.06, 0.12, sh_snow_depth_m)
                      * smoothstep(h_above * 0.65 - 0.03, h_above * 0.65 + 0.05, sh_snow_depth_m)
                      * hydro_weight;

    // Matte capillary dampness above the glossy meniscus and on rocks beside saturated creek banks.
    float splash_wick = open_water_w
                      * (1.0 - smoothstep(water_splash_top_m + 0.14, water_splash_top_m + 0.32, h_above + wick_n))
                      * hydro_weight;
    float sat_bank_wick = smoothstep(0.64, 0.92, sh_soil_sat)
                        * (1.0 - smoothstep(0.18, 0.42, h_above + wick_n))
                        * 0.65 * hydro_weight;
    float bank_wick = clamp(max(splash_wick * 0.82, sat_bank_wick), 0.0, 1.0) * (1.0 - snow_burial) * (1.0 - creek_meniscus);
    float rock_spec = u_specular;
    if (bank_wick > 0.002) {
        alb *= mix(1.0, 0.62, bank_wick);
        rgh = mix(rgh, max(min(rgh, 0.76), 0.65), bank_wick * 0.65);
        rock_spec = mix(rock_spec, max(rock_spec, 0.22), bank_wick);
    }
    float snow_wet_suppress_in = clamp(max(u_wet_rock * mix(1.0, hydro_wet_gate, hydro_weight), creek_meniscus), 0.0, 1.0);

    float rain_exposure = smoothstep(-0.15, 0.50, v_world_norm.y) * (1.0 - smoothstep(0.15, 0.65, prop_snow_amt));
    float wet_var = clamp(0.84 + 0.30 * foliage_fbm4(surface_p * 2.8 + vec3(1.3, 4.1, 2.7)), 0.72, 1.0);
    float rain_or_rock_wet = clamp(max(u_wet_rock * (1.0 - snow_burial), u_rain_wetness * rain_exposure * wet_var) * (1.0 - creek_meniscus), 0.0, 1.0);
    float rain_rgh_floor = mix(0.28, 0.16, smoothstep(0.72, 1.0, wet_var));
    apply_rain_wetness(alb, rgh, rock_spec, rain_or_rock_wet, 0.62, 1.0, rain_rgh_floor, 0.45);
    float film_rgh_floor = mix(0.14, 0.05, smoothstep(0.72, 1.0, wet_var));
    apply_rain_wetness(alb, rgh, rock_spec, creek_meniscus, 0.78, 1.0, film_rgh_floor, 0.25);

    vec3 snow_backlight = vec3(0.0);
    float rock_snow_cap = apply_prop_snow_cap(
        u_snow_tex, surface_p, d_sp_dx, d_sp_dy, v_world_norm, tri_w,
        h_above, elev_asl, prop_snow_amt, u_prop_snow_melt,
        snow_wet_suppress_in, contact_ao, 0.0, snow_burial, true, false,
        alb, nrm, rgh, rock_spec, snow_backlight);

    // Match distant boulders to terrain granite contrast.
    float b_far = smoothstep(140.0, 480.0, cam_dist) * (1.0 - snow_burial);
    vec3 far_rock_match = mix(vec3(0.13, 0.135, 0.145), vec3(0.18, 0.175, 0.170), 0.45);
    alb = mix(alb, mix(alb, far_rock_match, 0.34), b_far);

    ALBEDO = alb;
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    SPECULAR = rock_spec;
    v_mat_specular = rock_spec;
    BACKLIGHT = snow_backlight;
    METALLIC = u_metallic;
    NORMAL_MAP = nrm;
    NORMAL_MAP_DEPTH = nrm_depth;
    AO = u_has_ao > 0.5 ? dot(texture(u_ao_tex, uv), u_ao_mask) * contact_ao : contact_ao;
    AO_LIGHT_AFFECT = max(u_has_ao > 0.5 ? u_ao_light_affect : 0.0, 0.25);
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_scene_pos_m,
        ALBEDO, METALLIC, ROUGHNESS, v_mat_specular, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
