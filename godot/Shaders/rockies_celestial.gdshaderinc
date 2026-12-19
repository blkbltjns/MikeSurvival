// Equatorial directions use (cos DEC cos RA, sin DEC, cos DEC sin RA).
// The atmospheric background is in front of the celestial sources. The sky
// compositor subsequently applies high cirrus and the participating medium.
uniform sampler2D u_star_catalog_tex : filter_nearest, repeat_enable;
uniform sampler2D u_lunar_surface_tex : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_milky_way_tex : source_color, filter_linear_mipmap, repeat_enable;
uniform float u_lst_rad = 0.0;
uniform vec3 u_moon_dir = vec3(0.0, -1.0, 0.0);
uniform float u_moon_illum = 0.0;
uniform float u_moon_flux = 0.0;
uniform float u_star_limiting_mag = 6.2;
uniform float u_local_adaptation_lux = 0.0;

const float MOON_SIN_RADIUS = 1737.4 / 384400.0; // Mean lunar radius / geocentric range in km.
const float LAT_40_SIN = 0.64278761;
const float LAT_40_COS = 0.76604444;

vec3 equatorial_ray(vec3 dir, float cos_lst, float sin_lst) {
    float cos_dec_cos_ha = LAT_40_COS * dir.y + LAT_40_SIN * dir.z;
    float cos_dec_sin_ha = -dir.x;
    float sin_dec = LAT_40_SIN * dir.y - LAT_40_COS * dir.z;
    return normalize(vec3(
        cos_lst * cos_dec_cos_ha + sin_lst * cos_dec_sin_ha,
        sin_dec,
        sin_lst * cos_dec_cos_ha - cos_lst * cos_dec_sin_ha));
}

// Disk integral of 2 mu_0 / (mu_0 + mu) relative to opposition,
// with k = cos^2(phase / 2). Series at new Moon avoids cancellation.
float lommel_seeliger_phase(float k) {
    if (k < 0.001) {
        return k * (2.0 / 3.0 + k * (2.0 / 15.0));
    }
    if (k >= 1.0) {
        return 1.0;
    }
    float v = sqrt(k);
    return 1.0 - (1.0 - k) * log((1.0 + v) / sqrt(1.0 - k)) / v;
}

// Returns the Moon's reflected light and disc coverage at the sensor.
// Subpixel quadrature is confined to a few pixels around the lunar disc.
vec4 lunar_disc(vec3 dir, vec3 moon_d, vec3 sun_d, float cos_lst, float sin_lst, float pixel_angle) {
    const float sin_eps = 0.39777716;
    const float cos_eps = 0.91748206;
    vec3 pole = vec3(-sin_eps * cos_lst,
        LAT_40_SIN * cos_eps - LAT_40_COS * sin_eps * sin_lst,
        -LAT_40_COS * cos_eps - LAT_40_SIN * sin_eps * sin_lst);
    vec3 east = normalize(cross(moon_d, pole));
    vec3 north = cross(east, moon_d);
    vec2 center = vec2(dot(dir, east), dot(dir, north)) / MOON_SIN_RADIUS;
    float sample_width = pixel_angle / MOON_SIN_RADIUS;
    // Constrain the projected Sun to the phase angle published by LunarState.
    float k = clamp(u_moon_illum, 0.0, 1.0);
    vec2 sun_xy = vec2(dot(sun_d, east), dot(sun_d, north));
    sun_xy *= 2.0 * sqrt(k * (1.0 - k)) / max(length(sun_xy), 1.0e-7);
    vec3 local_sun = vec3(sun_xy, 2.0 * k - 1.0);
    float lod = log2(float(textureSize(u_lunar_surface_tex, 0).x) * sample_width / (4.0 * TAU));
    vec4 disc = vec4(0.0);
    for (int j = 0; j < 4; j++) {
        for (int i = 0; i < 4; i++) {
            vec2 p = center + ((vec2(float(i), float(j)) + 0.5) * 0.25 - 0.5) * sample_width;
            float r2 = dot(p, p);
            if (r2 < 1.0) {
                disc.a += 1.0;
                float mu = sqrt(1.0 - r2);
                float incidence = dot(vec3(p, mu), local_sun);
                if (incidence > 0.0) {
                    vec2 uv = vec2(0.5 + atan(p.x, mu) / TAU, 0.5 - asin(p.y) / PI);
                    vec3 color = textureLod(u_lunar_surface_tex, uv, lod).rgb;
                    disc.rgb += color * (2.0 * incidence / (incidence + mu));
                }
            }
        }
    }
    if (k > 0.0) {
        disc.rgb *= u_moon_flux / lommel_seeliger_phase(k);
    }
    return disc / 16.0;
}

vec3 stellar_light(vec3 ray, float limit, float pixel_angle) {
    float ra = atan(ray.z, ray.x) / TAU;
    float row = 0.5 - asin(clamp(ray.y, -1.0, 1.0)) / PI;
    int width = textureSize(u_star_catalog_tex, 0).x;
    ivec2 grid = ivec2(width, width / 2);
    ivec2 cell = min(ivec2(vec2(fract(ra), row) * vec2(grid)), grid - ivec2(1));
    vec2 header = texelFetch(u_star_catalog_tex, cell, 0).rg;
    int first = int(header.x);
    int count = int(header.y);
    // [D] Sample the normalized lens response at the local angular pixel width.
    const float sigma_px = 0.60;
    float sigma = sigma_px * pixel_angle;
    vec3 stars = vec3(0.0);
    for (int i = 0; i < count; i++) {
        int index = first + 2 * i;
        ivec2 address = ivec2(index % width, index / width);
        vec4 source = texelFetch(u_star_catalog_tex, address, 0);
        vec3 offset = ray - source.xyz;
        float r2 = dot(offset, offset) / (sigma * sigma);
        if (r2 < 36.0 && source.w < limit + 0.35) {
            float visibility = 1.0 - smoothstep(limit - 0.65, limit + 0.35, source.w);
            float flux = pow(10.0, -0.4 * source.w);
            vec3 tint = texelFetch(u_star_catalog_tex, address + ivec2(1, 0), 0).rgb;
            stars += tint * flux * visibility * exp(-0.5 * r2);
        }
    }
    vec3 light = stars * (16.0 / (TAU * sigma_px * sigma_px)); // [D] V = 0 exposure.
    if (limit > 4.7) {
        // NASA SVS Deep Star Maps: RA increases to the left from 0 h at center.
        vec3 galaxy = textureLod(u_milky_way_tex, vec2(0.5 - ra, row), 0.0).rgb;
        light += galaxy * (0.042 * smoothstep(4.7, 6.2, limit)); // [D] Faint integrated starlight.
    }
    return light;
}

vec3 celestial_light(vec3 dir, vec3 sun_d, float day_t, float pressure, float pixel_angle) {
    vec3 moon_d = normalize(u_moon_dir);
    float separation = length(dir - moon_d);
    float cos_lst = cos(u_lst_rad);
    float sin_lst = sin(u_lst_rad);
    float moon_visible = smoothstep(0.0, 0.04, moon_d.y);
    float coverage = 0.0;
    vec3 light = vec3(0.0);
    if (moon_visible > 0.0) {
        float column = pressure / (moon_d.y + 0.025 * exp(-11.0 * moon_d.y));
        vec3 transmission = exp(-vec3(0.055, 0.095, 0.175) * column);
        float distance_from_limb = max(0.0, separation - MOON_SIN_RADIUS);
        // [D] Two angular falloffs for local lens scatter and the wider atmospheric aureole.
        float aureole = 0.47 * exp(-distance_from_limb * 116.0) + 0.067 * exp(-distance_from_limb * 16.0);
        light += transmission * u_moon_flux * moon_visible * (1.0 - day_t) * aureole;
        if (separation < MOON_SIN_RADIUS + pixel_angle) {
            vec4 disc = lunar_disc(dir, moon_d, sun_d, cos_lst, sin_lst, pixel_angle);
            light += disc.rgb * transmission * moon_visible * mix(32.0, 1.8, day_t); // [D] Camera response.
            coverage = disc.a;
        }
    }

    if (dir.y > 0.0 && u_star_limiting_mag > -1.8 && coverage < 1.0) {
        float airmass = 1.0 / (dir.y + 0.025 * exp(-11.0 * dir.y));
        float extinction = 0.20 * pressure * (airmass - 1.0);
        float glare = u_moon_flux * moon_visible * 2.40 * exp(-separation * 4.2);
        float adaptation = 1.45 * log2(1.0 + max(u_local_adaptation_lux, 0.0) * 1.5);
        float limit = u_star_limiting_mag - extinction - glare - adaptation;
        if (limit > -1.8) {
            float transmission = pow(10.0, -0.4 * extinction);
            light += stellar_light(equatorial_ray(dir, cos_lst, sin_lst), limit, pixel_angle)
                * transmission * (1.0 - coverage);
        }
    }
    return light;
}
