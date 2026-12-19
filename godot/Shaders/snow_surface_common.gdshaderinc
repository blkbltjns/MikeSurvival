// Shared procedural snow surface micro-grain, wind ripples, crystal sparkle, and clod shadow helpers.
// Used identically by terrain.gdshader, snow_deform.gdshader, and snow_clods.gdshader for seamless 18 m handoff.

float hash31_snow(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}

float qnoise3_snow(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float n000 = hash31_snow(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31_snow(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31_snow(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31_snow(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31_snow(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31_snow(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31_snow(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31_snow(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);
    return mix(nxy0, nxy1, u.z);
}

// Analytical exact gradient + value of 3D quintic noise.
vec4 qnoise3_grad(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec3 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
    float a  = hash31_snow(i + vec3(0.0, 0.0, 0.0));
    float b  = hash31_snow(i + vec3(1.0, 0.0, 0.0));
    float c  = hash31_snow(i + vec3(0.0, 1.0, 0.0));
    float d  = hash31_snow(i + vec3(1.0, 1.0, 0.0));
    float e  = hash31_snow(i + vec3(0.0, 0.0, 1.0));
    float f0 = hash31_snow(i + vec3(1.0, 0.0, 1.0));
    float g  = hash31_snow(i + vec3(0.0, 1.0, 1.0));
    float h  = hash31_snow(i + vec3(1.0, 1.0, 1.0));
    float k0 = a;
    float k1 = b - a;
    float k2 = c - a;
    float k3 = e - a;
    float k4 = a - b - c + d;
    float k5 = a - c - e + g;
    float k6 = a - b - e + f0;
    float k7 = -a + b + c - d + e - f0 - g + h;
    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.z
              + k4 * u.x * u.y + k5 * u.y * u.z + k6 * u.z * u.x
              + k7 * u.x * u.y * u.z;
    vec3 grad = du * vec3(
        k1 + k4 * u.y + k6 * u.z + k7 * u.y * u.z,
        k2 + k5 * u.z + k4 * u.x + k7 * u.z * u.x,
        k3 + k6 * u.x + k5 * u.y + k7 * u.x * u.y);
    return vec4(grad, val);
}

// Analytical exact gradient + value of 2D quintic noise (terrain-projected XZ for zero slope contour slicing).
vec3 qnoise2_grad(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec2 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
    float a = hash31_snow(vec3(i.x, 0.0, i.y));
    float b = hash31_snow(vec3(i.x + 1.0, 0.0, i.y));
    float c = hash31_snow(vec3(i.x, 0.0, i.y + 1.0));
    float d = hash31_snow(vec3(i.x + 1.0, 0.0, i.y + 1.0));
    float k0 = a;
    float k1 = b - a;
    float k2 = c - a;
    float k3 = a - b - c + d;
    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.x * u.y;
    vec2 grad = du * vec2(k1 + k3 * u.y, k2 + k3 * u.x);
    return vec3(grad, val);
}

// Smooth C-infinity radial envelope (no hard plateau clamp).
vec2 soft_cap2(vec2 g, float cap) {
    return g * (cap * inversesqrt(cap * cap + dot(g, g)));
}

// Multi-scale terrain-projected 2D wind-carved snow sastrugi and drift swells aligned to the live wind vector.
// Scaled to Filhol & Sturm (2015) gentle snow bedform aspect ratios (H/L ~ 0.01-0.03, RMS slopes 0.03-0.08).
vec3 eval_snow_wind_ripples(
    vec3 wp,
    vec3 wn,
    vec2 wind_dir_xz,
    float cam_dist,
    float pixel_m,
    float open_snow_w,
    inout float drift_val) {
    if (open_snow_w <= 0.005) {
        return vec3(0.0);
    }

    vec2 wdir = length(wind_dir_xz) > 0.001 ? normalize(wind_dir_xz) : vec2(0.93969262, 0.34202014);
    vec2 wperp = vec2(-wdir.y, wdir.x);
    // Project onto terrain XZ and elongate 3.5:1 along wind direction [D] (eliminates horizontal y-contour slicing).
    vec2 wp_w = vec2(dot(wp.xz, wdir) * (1.0 / 3.5), dot(wp.xz, wperp));
    mat2 rotA = mat2(vec2(0.9659, 0.2588), vec2(-0.2588, 0.9659));
    mat2 rotB = mat2(vec2(0.9397, -0.3420), vec2(0.3420, 0.9397));
    vec2 scale_w = vec2(1.0 / 3.5, 1.0);

    vec2 g_wind_local = vec2(0.0);

    // Close-range wind-sculpted ~1.8 m asymmetric sastrugi ripples (0..72 m, Nyquist-gated by pixel_m).
    float ripple_nyquist = 1.0 - smoothstep(0.32, 0.68, pixel_m * 0.55);
    if (cam_dist < 72.0 && ripple_nyquist > 0.005) {
        float ripple_fade = open_snow_w * (1.0 - smoothstep(32.0, 72.0, cam_dist)) * ripple_nyquist;
        vec2 sw = vec2(
            qnoise2_grad(wp_w * 0.32 + vec2(1.9, 5.2)).z,
            qnoise2_grad(wp_w * 0.32 + vec2(11.3, 2.7)).z
        ) - vec2(0.5);
        vec2 sp1 = rotA * (wp_w * 0.55) + sw * 0.55 + vec2(2.3, 6.1);
        vec2 sp2 = rotB * (wp_w * 1.15) - sw * 0.42 + vec2(13.7, 8.9);
        vec3 s1 = qnoise2_grad(sp1);
        vec3 s2 = qnoise2_grad(sp2);
        // Smooth asymmetric crest-sharpening profile phi(t) = t + 0.45 * t^2 along primary wind bedforms [D].
        float t1 = s1.z - 0.5;
        float asym1 = 1.0 + 0.90 * t1;
        vec2 g1 = (transpose(rotA) * (s1.xy * (0.55 * asym1))) * scale_w;
        vec2 g2 = (transpose(rotB) * (s2.xy * 1.15)) * scale_w;
        vec2 g_rip = (g1 * 0.80 + g2 * 0.20) * (0.045 * 2.2 * ripple_fade); // [D] RMS ~0.03-0.05
        g_wind_local += soft_cap2(g_rip, 0.08);
    }

    // Mid-range wind-drift swells (~6 m scale).
    float meso_fade = open_snow_w * smoothstep(6.0, 26.0, cam_dist) * (1.0 - smoothstep(0.34, 0.72, pixel_m * 0.19));
    if (meso_fade > 0.005) {
        vec2 mw = vec2(
            qnoise2_grad(wp_w * 0.08 + vec2(5.3, 8.7)).z,
            qnoise2_grad(wp_w * 0.08 + vec2(17.2, 3.3)).z
        ) - vec2(0.5);
        vec2 mp1 = rotA * (wp_w * 0.14) + mw * 0.50 + vec2(4.1, 7.3);
        vec2 mp2 = rotB * (wp_w * 0.24) - mw * 0.38 + vec2(9.7, 3.4);
        vec3 m1 = qnoise2_grad(mp1);
        vec3 m2 = qnoise2_grad(mp2);
        vec2 gm1 = (transpose(rotA) * (m1.xy * 0.14)) * scale_w;
        vec2 gm2 = (transpose(rotB) * (m2.xy * 0.24)) * scale_w;
        vec2 g_meso = (gm1 * 0.68 + gm2 * 0.32) * (0.030 * 9.0 * meso_fade); // [D]
        g_wind_local += soft_cap2(g_meso, 0.055);
    }

    // Macro snow-drift swells (~40 m scale).
    float macro_fade = open_snow_w * smoothstep(35.0, 95.0, cam_dist) * (1.0 - smoothstep(0.25, 0.5, pixel_m * 0.046));
    if (macro_fade > 0.005) {
        vec2 kp1 = rotA * (wp_w * 0.025) + vec2(11.3, 5.9);
        vec2 kp2 = rotB * (wp_w * 0.046) + vec2(2.9, 14.1);
        vec3 k1 = qnoise2_grad(kp1);
        vec3 k2 = qnoise2_grad(kp2);
        vec2 gk1 = (transpose(rotA) * (k1.xy * 0.025)) * scale_w;
        vec2 gk2 = (transpose(rotB) * (k2.xy * 0.046)) * scale_w;
        vec2 g_mac = (gk1 * 0.64 + gk2 * 0.36) * (0.035 * 44.0 * macro_fade); // [D]
        g_wind_local += soft_cap2(g_mac, 0.07);
        drift_val = mix(drift_val, clamp(k1.z * 0.65 + k2.z * 0.35, 0.0, 1.0), smoothstep(24.0, 90.0, cam_dist));
    }

    vec2 g_xz = wdir * g_wind_local.x + wperp * g_wind_local.y;
    vec3 g_raw = vec3(g_xz.x, 0.0, g_xz.y);
    return g_raw - wn * dot(g_raw, wn);
}

void eval_snow_3d_grain(
    vec3 wp,
    vec3 wn,
    vec2 wind_dir_xz,
    float cam_dist,
    float pixel_m,
    float target_amp,
    float fine_w,
    float wall_micro_w,
    float open_snow_w,
    out vec3 out_pert_wn,
    out vec3 out_vals) {
    mat3 rot2 = mat3(
        vec3( 0.7986355,  0.0000000, -0.6018150),
        vec3( 0.2917657,  0.8746197,  0.3871862),
        vec3( 0.5263593, -0.4848096,  0.6985023)
    );
    float drift_val = qnoise2_grad(wp.xz * 0.35 + vec2(3.7, 9.1)).z;
    float dimple_nyq = 1.0 - smoothstep(0.022, 0.068, pixel_m);
    float grain_nyq = 1.0 - smoothstep(0.009, 0.028, pixel_m);
    float dimple_fade = (1.0 - smoothstep(24.0, 68.0, cam_dist)) * dimple_nyq;
    float grain_fade = (1.0 - smoothstep(10.0, 40.0, cam_dist)) * grain_nyq;

    vec3 g_raw = vec3(0.0);
    float n1_val = 0.5;
    if (dimple_fade > 0.005) {
        mat3 rot1 = mat3(
            vec3( 0.6424583,  0.4490261, -0.6209858),
            vec3( 0.0349520,  0.7923339,  0.6090858),
            vec3( 0.7655235, -0.4130169,  0.4933471)
        );
        vec4 n1 = qnoise3_grad(rot1 * (wp * 22.0) + vec3(3.1, 1.7, 7.4));
        vec3 g1_w = transpose(rot1) * n1.xyz;
        g_raw += g1_w * (target_amp * 0.34 * dimple_fade);
        n1_val = mix(0.5, n1.w, dimple_fade);
    }
    float n2_val = 0.5;
    if (grain_fade > 0.005) {
        vec4 n2 = qnoise3_grad(rot2 * (wp * 55.0) + vec3(7.3, 13.1, 4.7));
        vec3 g2_w = transpose(rot2) * n2.xyz;
        g_raw += g2_w * (target_amp * fine_w * grain_fade);
        n2_val = mix(0.5, n2.w, grain_fade);
    }

    // Fine 78 m^-1 matte granular normal breakup on cut track walls, broken rim crests, and dry powder.
    if (wall_micro_w > 0.005 && cam_dist < 15.0) {
        mat3 rot3 = mat3(
            vec3( 0.5877853,  0.8090170,  0.0000000),
            vec3(-0.5200261,  0.3778211,  0.7660444),
            vec3( 0.6197429, -0.4502696,  0.6427876)
        );
        vec4 n3 = qnoise3_grad(rot3 * (wp * 78.0) + vec3(11.9, 5.3, 19.1));
        vec3 g3_w = transpose(rot3) * n3.xyz;
        float micro_fade = 1.0 - smoothstep(4.0, 15.0, cam_dist);
        g_raw += g3_w * (target_amp * wall_micro_w * micro_fade);
    }

    vec3 g_tan = g_raw - wn * dot(g_raw, wn);
    float g_len = length(g_tan);
    if (g_len > target_amp) {
        g_tan *= (target_amp / g_len);
    }

    vec3 g_wind = eval_snow_wind_ripples(wp, wn, wind_dir_xz, cam_dist, pixel_m, open_snow_w, drift_val);
    out_pert_wn = normalize(wn - g_tan - g_wind);
    out_vals = vec3(drift_val, n1_val, n2_val);
}

// Continuous rotated 3D micro-crystal snow glint intensity (zero discrete voxel slabs).
// Applied strictly to directional sunlight inside light() so cast snow shadows never pick up sky-IBL glints.
float eval_snow_sparkle(
    vec3 wp,
    vec3 pert_wn,
    vec3 view_dir,
    vec3 sun_dir,
    float snow_fresh,
    float sun_direct_frac,
    float cam_dist,
    float pixel_m) {
    if (cam_dist >= 24.0 || sun_direct_frac <= 0.005 || snow_fresh <= 0.005) {
        return 0.0;
    }
    vec3 h_raw = sun_dir + view_dir;
    float h_len2 = dot(h_raw, h_raw);
    vec3 half_vec = h_len2 > 1e-6 ? h_raw * inversesqrt(h_len2) : pert_wn;
    float low_sun = 1.0 - smoothstep(0.12, 0.42, clamp(sun_dir.y, 0.0, 1.0));
    float sun_facet = smoothstep(mix(0.68, 0.58, low_sun), 0.96, dot(pert_wn, half_vec));
    if (sun_facet <= 0.002) {
        return 0.0;
    }
    float dist_fade = 1.0 - smoothstep(14.0, 24.0, cam_dist);
    mat3 rot_g1 = mat3(
        vec3( 0.6424583,  0.4490261, -0.6209858),
        vec3( 0.0349520,  0.7923339,  0.6090858),
        vec3( 0.7655235, -0.4130169,  0.4933471)
    );
    mat3 rot_g2 = mat3(
        vec3(-0.5417,  0.2891,  0.7893),
        vec3( 0.4126,  0.9094, -0.0531),
        vec3(-0.7324,  0.2966, -0.6117)
    );
    vec3 p1 = rot_g1 * (wp * 58.0) + half_vec * 2.1 + vec3(3.7, 11.3, 5.9);
    vec3 p2 = rot_g2 * (wp * 124.0) - half_vec * 2.8 + vec3(19.1, 7.4, 13.2);
    float n1 = qnoise3_snow(p1);
    float n2 = qnoise3_snow(p2);
    float nyq1 = 1.0 - smoothstep(0.014, 0.042, pixel_m);
    float nyq2 = 1.0 - smoothstep(0.006, 0.018, pixel_m);
    float g1 = smoothstep(0.89, 0.99, n1) * nyq1; // [D]
    float g2 = smoothstep(0.89, 0.99, n2) * nyq2; // [D]
    float crystal_glint = max(g1 * 0.75, g2) * (0.65 + 0.35 * n1);
    float fwd_grazing = 1.0 + 0.22 * low_sun * smoothstep(0.0, 0.80, dot(-view_dir, sun_dir)); // [D]
    return sun_facet * crystal_glint * snow_fresh * sun_direct_frac * dist_fade * mix(1.8, 2.2, low_sun) * fwd_grazing; // [D]
}

// Analytical directional cast-shadow attenuation from raised snow clods around tracks.
float eval_clod_shadow_atten(
    sampler2D clod_shadow_tex,
    float clod_shadow_enabled,
    vec2 scene_xz,
    vec2 track_origin_xz,
    float track_span_m) {
    if (clod_shadow_enabled <= 0.5) {
        return 1.0;
    }
    vec2 sh_uv = (scene_xz - track_origin_xz) / max(track_span_m, 1.0);
    if (sh_uv.x <= 0.002 || sh_uv.x >= 0.998 || sh_uv.y <= 0.002 || sh_uv.y >= 0.998) {
        return 1.0;
    }
    float sh_edge = smoothstep(0.002, 0.03, min(min(sh_uv.x, 1.0 - sh_uv.x), min(sh_uv.y, 1.0 - sh_uv.y)));
    float clod_sh = textureLod(clod_shadow_tex, sh_uv, 0.0).r * sh_edge;
    return 1.0 - clamp(clod_sh * 1.15, 0.0, 0.96);
}
