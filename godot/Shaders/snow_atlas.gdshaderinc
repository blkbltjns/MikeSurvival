// Photographed snow-scan residual albedo and surface-normal overlay shared by terrain, snow_deform, and snow_clods.
// Coarsest-mip layer means are read directly from layer 3 (zero stale calibration bias across scan swaps).
const float SNOW_ATLAS_LAYER = 3.0;

void snow_atlas_grad(
    sampler2DArray albedo_tex,
    sampler2DArray normal_tex,
    vec2 world_xz,
    vec2 dx_xz,
    vec2 dy_xz,
    float freshness,
    inout vec3 color,
    inout vec3 wn) {
    float aged = 1.0 - smoothstep(0.05, 0.50, freshness);
    // Explicit derivative scaling softens anti-correlated micro-grit on fresh powder without unsafe texture() bias [D].
    float fresh_mip_scale = mix(2.5, 1.0, aged);
    float mean_luma = dot(textureLod(albedo_tex, vec3(0.5, 0.5, SNOW_ATLAS_LAYER), 99.0).rgb, vec3(0.2126, 0.7152, 0.0722));
    vec2 mean_nrm_rg = textureLod(normal_tex, vec3(0.5, 0.5, SNOW_ATLAS_LAYER), 99.0).rg;

    mat2 rot = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8));
    vec2 uv = world_xz * 0.525;
    vec2 uv_dx = dx_xz * (0.525 * fresh_mip_scale);
    vec2 uv_dy = dy_xz * (0.525 * fresh_mip_scale);
    vec2 uv2 = rot * world_xz * 0.19;
    vec2 uv2_dx = (rot * dx_xz) * (0.19 * fresh_mip_scale);
    vec2 uv2_dy = (rot * dy_xz) * (0.19 * fresh_mip_scale);
    vec3 scan = mix(textureGrad(albedo_tex, vec3(uv, SNOW_ATLAS_LAYER), uv_dx, uv_dy).rgb,
                    textureGrad(albedo_tex, vec3(uv2, SNOW_ATLAS_LAYER), uv2_dx, uv2_dy).rgb, 0.35);
    vec3 bulk = mix(color, vec3(0.68, 0.72, 0.78), 0.45 * aged);
    float residual = dot(scan, vec3(0.2126, 0.7152, 0.0722)) - mean_luma;
    color = clamp(bulk + vec3(residual * 0.65), vec3(0.0), vec3(1.0));

    // Remove the coarsest-mip mean inclination of the scan and register both projections in world space.
    // OpenGL tangent Y points up the image, opposite projected +Z.
    vec2 xy = (textureGrad(normal_tex, vec3(uv, SNOW_ATLAS_LAYER), uv_dx, uv_dy).rg - mean_nrm_rg) * vec2(1.0, -1.0);
    vec2 xy2 = (textureGrad(normal_tex, vec3(uv2, SNOW_ATLAS_LAYER), uv2_dx, uv2_dy).rg - mean_nrm_rg) * vec2(1.0, -1.0);
    vec2 slope = mix(xy, transpose(rot) * xy2, 0.35) * 2.0;
    vec3 delta = vec3(slope.x, 0.0, slope.y);
    wn = normalize(wn + (delta - wn * dot(delta, wn)) * mix(0.18, 0.42, aged)); // [D]
}

void snow_atlas_triplanar_grad(
    sampler2DArray albedo_tex,
    sampler2DArray normal_tex,
    vec3 world_pos,
    vec3 dx_w,
    vec3 dy_w,
    vec3 tri_w,
    float freshness,
    inout vec3 color,
    inout vec3 wn) {
    if (tri_w.y >= 0.995) {
        snow_atlas_grad(albedo_tex, normal_tex, world_pos.xz, dx_w.xz, dy_w.xz, freshness, color, wn);
        return;
    }
    float aged = 1.0 - smoothstep(0.05, 0.50, freshness);
    float fresh_mip_scale = mix(2.5, 1.0, aged);
    float mean_luma = dot(textureLod(albedo_tex, vec3(0.5, 0.5, SNOW_ATLAS_LAYER), 99.0).rgb, vec3(0.2126, 0.7152, 0.0722));
    vec2 mean_nrm_rg = textureLod(normal_tex, vec3(0.5, 0.5, SNOW_ATLAS_LAYER), 99.0).rg;

    vec3 tw = max(tri_w - vec3(0.08), vec3(0.0));
    tw /= max(tw.x + tw.y + tw.z, 0.0001);
    mat2 rot = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8));

    vec3 scan_acc = vec3(0.0);
    vec3 delta_acc = vec3(0.0);
    if (tw.x > 0.0001) {
        vec2 uv = world_pos.zy * 0.525;
        vec2 uv2 = (rot * world_pos.zy) * 0.19;
        vec2 d1x = dx_w.zy * (0.525 * fresh_mip_scale); vec2 d1y = dy_w.zy * (0.525 * fresh_mip_scale);
        vec2 d2x = (rot * dx_w.zy) * (0.19 * fresh_mip_scale); vec2 d2y = (rot * dy_w.zy) * (0.19 * fresh_mip_scale);
        scan_acc += mix(textureGrad(albedo_tex, vec3(uv, SNOW_ATLAS_LAYER), d1x, d1y).rgb,
                        textureGrad(albedo_tex, vec3(uv2, SNOW_ATLAS_LAYER), d2x, d2y).rgb, 0.35) * tw.x;
        vec2 xy = (textureGrad(normal_tex, vec3(uv, SNOW_ATLAS_LAYER), d1x, d1y).rg - mean_nrm_rg) * vec2(1.0, -1.0);
        vec2 xy2 = (textureGrad(normal_tex, vec3(uv2, SNOW_ATLAS_LAYER), d2x, d2y).rg - mean_nrm_rg) * vec2(1.0, -1.0);
        vec2 sl = mix(xy, transpose(rot) * xy2, 0.35) * 2.0;
        delta_acc += vec3(0.0, sl.y, sl.x) * tw.x;
    }
    if (tw.y > 0.0001) {
        vec2 uv = world_pos.xz * 0.525;
        vec2 uv2 = (rot * world_pos.xz) * 0.19;
        vec2 d1x = dx_w.xz * (0.525 * fresh_mip_scale); vec2 d1y = dy_w.xz * (0.525 * fresh_mip_scale);
        vec2 d2x = (rot * dx_w.xz) * (0.19 * fresh_mip_scale); vec2 d2y = (rot * dy_w.xz) * (0.19 * fresh_mip_scale);
        scan_acc += mix(textureGrad(albedo_tex, vec3(uv, SNOW_ATLAS_LAYER), d1x, d1y).rgb,
                        textureGrad(albedo_tex, vec3(uv2, SNOW_ATLAS_LAYER), d2x, d2y).rgb, 0.35) * tw.y;
        vec2 xy = (textureGrad(normal_tex, vec3(uv, SNOW_ATLAS_LAYER), d1x, d1y).rg - mean_nrm_rg) * vec2(1.0, -1.0);
        vec2 xy2 = (textureGrad(normal_tex, vec3(uv2, SNOW_ATLAS_LAYER), d2x, d2y).rg - mean_nrm_rg) * vec2(1.0, -1.0);
        vec2 sl = mix(xy, transpose(rot) * xy2, 0.35) * 2.0;
        delta_acc += vec3(sl.x, 0.0, sl.y) * tw.y;
    }
    if (tw.z > 0.0001) {
        vec2 uv = world_pos.xy * 0.525;
        vec2 uv2 = (rot * world_pos.xy) * 0.19;
        vec2 d1x = dx_w.xy * (0.525 * fresh_mip_scale); vec2 d1y = dy_w.xy * (0.525 * fresh_mip_scale);
        vec2 d2x = (rot * dx_w.xy) * (0.19 * fresh_mip_scale); vec2 d2y = (rot * dy_w.xy) * (0.19 * fresh_mip_scale);
        scan_acc += mix(textureGrad(albedo_tex, vec3(uv, SNOW_ATLAS_LAYER), d1x, d1y).rgb,
                        textureGrad(albedo_tex, vec3(uv2, SNOW_ATLAS_LAYER), d2x, d2y).rgb, 0.35) * tw.z;
        vec2 xy = (textureGrad(normal_tex, vec3(uv, SNOW_ATLAS_LAYER), d1x, d1y).rg - mean_nrm_rg) * vec2(1.0, -1.0);
        vec2 xy2 = (textureGrad(normal_tex, vec3(uv2, SNOW_ATLAS_LAYER), d2x, d2y).rg - mean_nrm_rg) * vec2(1.0, -1.0);
        vec2 sl = mix(xy, transpose(rot) * xy2, 0.35) * 2.0;
        delta_acc += vec3(sl.x, sl.y, 0.0) * tw.z;
    }

    vec3 bulk = mix(color, vec3(0.68, 0.72, 0.78), 0.45 * aged);
    float residual = dot(scan_acc, vec3(0.2126, 0.7152, 0.0722)) - mean_luma;
    color = clamp(bulk + vec3(residual * 0.65), vec3(0.0), vec3(1.0));
    wn = normalize(wn + (delta_acc - wn * dot(delta_acc, wn)) * mix(0.18, 0.42, aged)); // [D]
}

void snow_atlas(
    sampler2DArray albedo_tex,
    sampler2DArray normal_tex,
    vec2 world_xz,
    float freshness,
    inout vec3 color,
    inout vec3 wn) {
    snow_atlas_grad(albedo_tex, normal_tex, world_xz, dFdx(world_xz), dFdy(world_xz), freshness, color, wn);
}
