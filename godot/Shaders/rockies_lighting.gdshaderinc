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
    float raw_t = texture(u_cloud_shadow_tex, clamp(uv, vec2(0.002), vec2(0.998))).r;
    return mix(1.0, clamp(raw_t, 0.08, 1.0), edge_fade * strength);
}

// Exact Godot 4 Burley diffuse + BACKLIGHT + Schlick-GGX specular matching TerrainMaterial & SnowDeformMesh3D
// identically, with directional sunlight modulated by cloud shadow transmittance.
void eval_rockies_pbr_light(
    vec3 normal_v,
    vec3 view_v,
    vec3 light_v,
    vec3 light_color,
    float atten,
    bool is_directional,
    vec3 local_pos,
    float roughness_val,
    float specular_amount,
    vec3 backlight_col,
    inout vec3 diffuse_accum,
    inout vec3 specular_accum)
{
    float cloud_t = is_directional ? sample_rockies_cloud_shadow(local_pos) : 1.0;
    float eff_atten = atten * cloud_t;

    float ndl = max(dot(normal_v, light_v), 0.0);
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
    float diff_brdf = (1.0 / PI) * fd_v * fd_l * ndl;

    float back_ndl = max(dot(normal_v, -light_v), 0.0);
    diffuse_accum += light_color * eff_atten * (diff_brdf + backlight_col * (back_ndl / PI));

    if (ndl > 0.0) {
        float ndh = max(dot(normal_v, h), 0.0);
        float a = max(roughness_val * roughness_val, 0.002);
        float a2 = a * a;
        float d_denom = (ndh * a2 - ndh) * ndh + 1.0;
        float D = a2 / max(PI * d_denom * d_denom, 0.00001);
        float lambda_v = ndl * sqrt((-ndv * a2 + ndv) * ndv + a2);
        float lambda_l = ndv * sqrt((-ndl * a2 + ndl) * ndl + a2);
        float V = 0.5 / max(lambda_v + lambda_l, 0.0001);
        float f0 = 0.04 * specular_amount;
        float omh = 1.0 - ldh;
        float F = f0 + (1.0 - f0) * (omh * omh * omh * omh * omh);
        specular_accum += light_color * eff_atten * ndl * (D * V * F);
    }
}
