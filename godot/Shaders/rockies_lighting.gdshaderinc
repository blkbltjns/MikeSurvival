// Shared Rockies PBR lighting + deterministic volumetric cloud shadow modulation.
// Included by terrain, snow deformation, foliage, bark, rock, and water spatial shaders.

global uniform sampler2D u_cloud_shadow_tex;
// xy = local-space origin XZ of the shadow window, z = 1.0 / spanMeters, w = active shadow strength [0..1].
global uniform vec4 u_cloud_shadow_origin_span;
// xz = horizontal offset per vertical metre along the ray, y = map plane above the valley datum.
global uniform vec3 u_cloud_shadow_ray;

float sample_rockies_cloud_shadow(vec3 local_pos) {
    float strength = u_cloud_shadow_origin_span.w;
    if (strength <= 0.001 || u_cloud_shadow_origin_span.z <= 0.0) {
        return 1.0;
    }
    vec2 on_plane = local_pos.xz + (u_cloud_shadow_ray.y - local_pos.y) * u_cloud_shadow_ray.xz;
    vec2 uv = (on_plane - u_cloud_shadow_origin_span.xy) * u_cloud_shadow_origin_span.z;
    // Soft margin fade near the outer border of the 4 km shadow map so distant peaks never show a hard edge.
    float edge_x = smoothstep(0.0, 0.06, uv.x) * (1.0 - smoothstep(0.94, 1.0, uv.x));
    float edge_y = smoothstep(0.0, 0.06, uv.y) * (1.0 - smoothstep(0.94, 1.0, uv.y));
    float edge_fade = edge_x * edge_y;
    if (edge_fade <= 0.001) {
        return 1.0;
    }
    float raw_t = textureLod(u_cloud_shadow_tex, clamp(uv, vec2(0.002), vec2(0.998)), 0.0).r;
    return mix(1.0, clamp(raw_t, 0.16, 1.0), edge_fade * strength); // [D]
}

// Porous thin-film rain-wetness optics: internal reflection darkening, surface-class roughness floor
// (waxy foliage 0.38..0.52, porous dirt/duff/wood 0.44..0.54, stone/mud 0.14..0.34), and dielectric specular target.
void apply_rain_wetness(
    inout vec3 alb,
    inout float rgh,
    inout float spec,
    float wetness,
    float porosity,
    float exposure_mask,
    float wet_rgh_floor,
    float wet_spec_target) {
    float wet = clamp(wetness * exposure_mask, 0.0, 1.0);
    if (wet <= 0.002) {
        return;
    }
    float p = clamp(porosity, 0.0, 1.0);
    float linear_soak = mix(0.96, 0.34, p);
    vec3 chroma_soak = pow(max(alb, vec3(0.0001)), vec3(1.0 + 0.14 * p)) * mix(0.96, 0.46, p);
    vec3 dark_alb = mix(alb * linear_soak, chroma_soak, 0.35);
    alb = mix(alb, dark_alb, wet);
    float wet_rgh = clamp(wet_rgh_floor, 0.04, 1.0);
    rgh = mix(rgh, min(rgh, wet_rgh), wet * mix(0.65, 0.92, p));
    spec = mix(spec, clamp(wet_spec_target, 0.0, 1.0), wet);
}

// Godot 4 Burley diffuse + BACKLIGHT + Schlick-GGX specular with conductor/dielectric metallic Fresnel
// and directional sunlight modulated by volumetric cloud shadow transmittance.
void eval_rockies_pbr_light(
    vec3 normal_v,
    vec3 view_v,
    vec3 light_v,
    vec3 light_color,
    float atten,
    bool is_directional,
    vec3 local_pos,
    vec3 albedo,
    float metallic,
    float roughness_val,
    float material_specular,
    float specular_amount,
    vec3 backlight_col,
    inout vec3 diffuse_accum,
    inout vec3 specular_accum)
{
    float cloud_t = is_directional ? sample_rockies_cloud_shadow(local_pos) : 1.0;
    float eff_atten = atten * cloud_t;

    float raw_ndl = dot(normal_v, light_v);
    float ndl = max(raw_ndl, 0.0);
    float ndv = max(dot(normal_v, view_v), 0.0);
    vec3 vh = view_v + light_v;
    float vh_len = length(vh);
    vec3 h = vh_len > 0.0001 ? (vh / vh_len) : normal_v;
    float ldh = max(dot(light_v, h), 0.0);

    float fd90_m1 = 2.0 * ldh * ldh * roughness_val - 0.5;
    float omv = 1.0 - ndv;
    float omv5 = omv * omv * omv * omv * omv;
    float oml = 1.0 - ndl;
    float oml5 = oml * oml * oml * oml * oml;
    float fd_v = 1.0 + fd90_m1 * omv5;
    float fd_l = 1.0 + fd90_m1 * oml5;
    float burley_diff = (1.0 / PI) * fd_v * fd_l * ndl;
    // Non-singular optically thick snow diffuse (Wiscombe & Warren 1980 / Warren 2019): near-Lambertian
    // with gentle forward-scatter lift strictly zero at ndl <= 0 (zero terminator spike or tinted band).
    float snow_w = clamp((backlight_col.b - backlight_col.r * 1.15) / 0.12, 0.0, 1.0);
    float v_ml = max(dot(view_v, -light_v), 0.0);
    float snow_diff = (1.0 / PI) * ndl * (1.0 + 0.10 * (v_ml * v_ml * v_ml) * (1.0 - ndl)); // [D]
    float diff_brdf = mix(burley_diff, snow_diff, snow_w);

    float back_ndl = max(-raw_ndl, 0.0);
    diffuse_accum += light_color * eff_atten * (diff_brdf * (1.0 - metallic));

    vec3 back_translucency = backlight_col * albedo;
    float fwd_scatter = v_ml * v_ml * v_ml * back_ndl;
    specular_accum += light_color * eff_atten * back_translucency * ((back_ndl * 0.06 + fwd_scatter * 0.55) * (1.0 - snow_w));

    if (ndl > 0.0) {
        float ndh = max(dot(normal_v, h), 0.0);
        float a = max(roughness_val * roughness_val, 0.002);
        float a2 = a * a;
        float d_denom = (ndh * a2 - ndh) * ndh + 1.0;
        float D = a2 / max(PI * d_denom * d_denom, 0.00001);
        float lambda_v = ndl * sqrt((-ndv * a2 + ndv) * ndv + a2);
        float lambda_l = ndv * sqrt((-ndl * a2 + ndl) * ndl + a2);
        float V = 0.5 / max(lambda_v + lambda_l, 0.0001);
        // Godot 4 light() SPECULAR_AMOUNT is 1.0 on DirectionalLight3D and 2.0*light_specular on Omni/Spot;
        // derive dielectric f0 from material SPECULAR (matching Godot IBL 0.08 * SPECULAR) and apply
        // Lagarde & de Rousiers (2014) / Filament micro-cavity f90 occlusion (f90 == 1.0 for f0 >= 0.02).
        vec3 f0 = mix(vec3(0.08 * clamp(material_specular, 0.0, 1.0)), albedo, metallic);
        float f90 = clamp(50.0 * max(f0.r, max(f0.g, f0.b)), 0.0, 1.0);
        float omh = 1.0 - ldh;
        float omh5 = omh * omh * omh * omh * omh;
        vec3 F = f0 + (vec3(f90) - f0) * omh5;
        specular_accum += light_color * eff_atten * ndl * (D * V) * F * specular_amount;
    }
}
