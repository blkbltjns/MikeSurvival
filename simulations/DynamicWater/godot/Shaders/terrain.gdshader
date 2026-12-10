shader_type spatial;
render_mode blend_mix, depth_draw_opaque, cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2D flow_map : filter_linear, repeat_disable;
uniform sampler2D ground_map : filter_linear, repeat_disable;
uniform sampler2D lithology_map : filter_linear, repeat_disable;
uniform vec2 domain_size = vec2(64.0, 48.0);
uniform float time_sec = 0.0;
uniform float watershed_mode = 0.0;

varying vec3 v_world_pos;
varying vec3 v_world_normal;
varying float v_deposit_m;

float hash21(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float noise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}

void vertex() {
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
    v_deposit_m = UV.x;
}

void fragment() {
    vec2 uv = clamp(v_world_pos.xz / domain_size, vec2(0.001), vec2(0.999));

    if (watershed_mode > 1.5) {
        // Mode 3: Lazy Macro Watershed Discovery (16 km x 12 km tabletop: 4 m = 1 km macro-cell).
        vec4 g0 = texture(ground_map, uv);
        vec4 lith = texture(lithology_map, uv);
        float state_val = g0.r;
        float elev_asl = g0.g;
        float q_m3ps = g0.b;
        float incision_m = max(0.0, -g0.a);
        float rock_mpa = lith.r;
        float frac_weak = clamp(lith.g, 0.0, 1.0);
        float lake_depth_m = lith.b;
        float target_mask = lith.a;

        vec2 mg = abs(fract(v_world_pos.xz * 0.25 - 0.5) - 0.5) / max(fwidth(v_world_pos.xz * 0.25), vec2(0.0001));
        float macro_grid = 1.0 - min(min(mg.x, mg.y), 1.0);

        float contour_val = elev_asl * 0.0125; // ~80 m ASL contour lines
        float c_dist = abs(fract(contour_val - 0.5) - 0.5) / max(fwidth(contour_val), 0.0001);
        float contour_line = 1.0 - min(c_dist, 1.0);

        vec3 albedo_out;
        float rough_out = 0.86;
        float spec_out = 0.28;

        if (state_val < 0.25) {
            // Undiscovered: dark shrouded plateau with subtle 1 km macro grid.
            albedo_out = mix(vec3(0.055, 0.068, 0.092), vec3(0.14, 0.18, 0.25), macro_grid * 0.65);
            rough_out = 0.94;
            spec_out = 0.15;
        } else if (state_val < 0.75) {
            // TopographyOnly (pruned ridge boundary): muted grey-blue relief contour.
            float elev_t = clamp((elev_asl - 2550.0) / 1450.0, 0.0, 1.0);
            vec3 topo_col = mix(vec3(0.15, 0.18, 0.23), vec3(0.36, 0.42, 0.50), elev_t);
            topo_col *= 1.0 - 0.12 * contour_line;
            albedo_out = mix(topo_col, vec3(0.55, 0.66, 0.80), macro_grid * 0.26);
            rough_out = 0.84;
            spec_out = 0.30;
        } else {
            // HydrologyCarved: shaded Rockies alpine relief + lithology + carved gorges + snowcaps.
            float slope = 1.0 - clamp(v_world_normal.y, 0.0, 1.0);
            float n_det = noise2(v_world_pos.xz * 2.4);
            vec3 subalpine = mix(vec3(0.13, 0.20, 0.11), vec3(0.20, 0.24, 0.14), n_det);
            vec3 tundra = mix(vec3(0.30, 0.27, 0.19), vec3(0.38, 0.33, 0.24), n_det);
            vec3 host_rock = mix(vec3(0.26, 0.27, 0.29), vec3(0.36, 0.37, 0.39), n_det);
            vec3 granite_col = mix(vec3(0.49, 0.48, 0.46), vec3(0.65, 0.63, 0.60), n_det);
            vec3 fault_col = mix(vec3(0.13, 0.12, 0.13), vec3(0.08, 0.08, 0.09), n_det);

            float granite_rib = smoothstep(10.5, 13.5, rock_mpa);
            float fault_band = smoothstep(0.35, 0.80, frac_weak);
            vec3 rock_col = mix(host_rock, granite_col, granite_rib);
            rock_col = mix(rock_col, fault_col, fault_band);

            vec3 land_col = mix(subalpine, tundra, smoothstep(2950.0, 3300.0, elev_asl));
            float rock_expose = clamp(smoothstep(3350.0, 3650.0, elev_asl) + smoothstep(0.22, 0.55, slope) * 0.65, 0.0, 1.0);
            land_col = mix(land_col, rock_col, rock_expose);

            float snow_t = smoothstep(3560.0, 3780.0, elev_asl + (n_det - 0.5) * 70.0) * (1.0 - smoothstep(0.45, 0.82, slope) * 0.55);
            vec3 snow_col = mix(vec3(0.84, 0.89, 0.96), vec3(0.96, 0.98, 1.0), n_det);
            land_col = mix(land_col, snow_col, snow_t);

            // Incised gorge & wet river corridor shading.
            float gorge_mask = smoothstep(0.4, 8.0, incision_m);
            land_col = mix(land_col, vec3(0.11, 0.13, 0.15), gorge_mask * 0.65);

            float river_bed = smoothstep(0.08, 0.80, q_m3ps);
            float lake_bed = smoothstep(0.10, 1.50, lake_depth_m);
            land_col = mix(land_col, vec3(0.07, 0.22, 0.30), max(river_bed * 0.55, lake_bed * 0.70));

            land_col *= 1.0 - 0.07 * contour_line;
            albedo_out = mix(land_col, vec3(0.28, 0.35, 0.42), macro_grid * 0.22);
            rough_out = mix(0.80, 0.35, max(river_bed, snow_t * 0.5));
            spec_out = mix(0.32, 0.65, river_bed);
        }

        if (target_mask > 0.5) {
            albedo_out = mix(albedo_out, vec3(1.0, 0.78, 0.22), 0.14 + macro_grid * 0.45);
        }

        ALBEDO = albedo_out;
        ROUGHNESS = rough_out;
        SPECULAR = spec_out;
        return;
    }

    vec2 texel = 1.0 / vec2(256.0, 192.0);

    vec4 f0 = texture(flow_map, uv);
    float depth_here = f0.a;
    float dN = texture(flow_map, uv + vec2(0.0, -texel.y * 1.8)).a;
    float dS = texture(flow_map, uv + vec2(0.0,  texel.y * 1.8)).a;
    float dW = texture(flow_map, uv + vec2(-texel.x * 1.8, 0.0)).a;
    float dE = texture(flow_map, uv + vec2( texel.x * 1.8, 0.0)).a;
    float near_water = max(depth_here, max(max(dN, dS), max(dW, dE)));
    float surface_wetness = smoothstep(0.002, 0.045, near_water);

    float slope = 1.0 - clamp(v_world_normal.y, 0.0, 1.0);
    float n_coarse = noise2(v_world_pos.xz * 0.42);
    float n_cobble = noise2(v_world_pos.xz * 4.4);
    float n_pebble = noise2(v_world_pos.xz * 13.5);

    // Rich mountain earth & mossy scree tones contrasting cleanly with water & whitewater spray.
    vec3 dry_loam = mix(vec3(0.18, 0.15, 0.11), vec3(0.27, 0.22, 0.16), n_coarse * 0.7 + n_pebble * 0.3);
    vec3 dry_turf = mix(vec3(0.17, 0.19, 0.12), dry_loam, smoothstep(0.06, 0.25, slope));
    vec3 cobble = mix(vec3(0.16, 0.16, 0.15), vec3(0.31, 0.29, 0.26), n_cobble * 0.65 + n_pebble * 0.35);
    vec3 scree_rock = mix(vec3(0.22, 0.20, 0.18), vec3(0.33, 0.30, 0.27), n_cobble);

    float cobble_mask = clamp(smoothstep(0.002, 0.03, near_water) * 0.88 + smoothstep(0.16, 0.46, slope) * 0.70, 0.0, 1.0);
    vec3 base_albedo = mix(dry_turf, cobble, cobble_mask);
    base_albedo = mix(base_albedo, scree_rock, smoothstep(0.30, 0.65, slope));

    float total_wetness = surface_wetness;
    float snow_mask = 0.0;
    float armor_val = 0.0;
    float bedrock_mask = 0.0;

    if (watershed_mode > 0.5) {
        vec4 g0 = texture(ground_map, uv);
        float snow_depth = g0.r;
        float soil_thick = g0.g;
        armor_val = clamp(g0.b, 0.0, 1.0);
        float sub_wet = clamp(g0.a, 0.0, 1.0);

        vec4 lith = texture(lithology_map, uv);
        float rock_strength_mpa = lith.r;
        float fracture_frac = clamp(lith.g, 0.0, 1.0);

        // Exposed bedrock: hard pale-speckled granite ribs vs. medium striated gneiss vs. dark fissured fault rock.
        float stria = noise2(vec2(v_world_pos.x * 1.8 + v_world_pos.z * 0.7, v_world_pos.y * 6.5));
        float granite_grain = noise2(v_world_pos.xz * 7.5);
        float quartz_speckle = noise2(v_world_pos.xz * 22.0);
        float biotite_fleck = smoothstep(0.68, 0.85, noise2(v_world_pos.xz * 29.0 + vec2(4.7, -3.1)));

        vec3 host_gneiss = mix(vec3(0.18, 0.19, 0.21), vec3(0.31, 0.32, 0.34), stria * 0.6 + granite_grain * 0.4);
        vec3 pale_granite = mix(vec3(0.42, 0.43, 0.44), vec3(0.64, 0.63, 0.61), quartz_speckle * 0.75 + granite_grain * 0.25);
        pale_granite = mix(pale_granite, vec3(0.17, 0.18, 0.20), biotite_fleck * 0.65);

        float fissure_a = 1.0 - smoothstep(0.02, 0.11, abs(noise2(v_world_pos.xz * 5.2 + vec2(stria * 0.65)) - 0.5));
        float fissure_b = 1.0 - smoothstep(0.02, 0.09, abs(noise2(v_world_pos.xz * 13.5 - vec2(granite_grain * 0.5)) - 0.5));
        float fissure_mask = clamp(fissure_a * 0.7 + fissure_b * 0.5, 0.0, 1.0);
        vec3 dark_fissured = mix(vec3(0.15, 0.145, 0.14), vec3(0.06, 0.065, 0.075), fissure_mask);

        float granite_rib = smoothstep(10.5, 13.8, rock_strength_mpa);
        float fracture_zone = smoothstep(0.32, 0.78, fracture_frac);
        vec3 bedrock_col = mix(host_gneiss, pale_granite, granite_rib);
        bedrock_col = mix(bedrock_col, dark_fissured, fracture_zone);

        bedrock_mask = 1.0 - smoothstep(0.01, 0.07, soil_thick);
        base_albedo = mix(base_albedo, bedrock_col, bedrock_mask);

        // Wet armored cobble bed (armorFrac > 0.25).
        float armor_blend = smoothstep(0.15, 0.65, armor_val) * (1.0 - bedrock_mask * 0.85);
        vec3 armor_col = mix(vec3(0.20, 0.20, 0.19), vec3(0.38, 0.35, 0.31), n_cobble * 0.55 + n_pebble * 0.45);
        base_albedo = mix(base_albedo, armor_col, armor_blend);

        // Light tan deposited sand/gravel bars (deposit > 0.03 m).
        float deposit_mask = smoothstep(0.015, 0.065, v_deposit_m) * (1.0 - bedrock_mask);
        vec3 bar_sand = mix(vec3(0.45, 0.39, 0.30), vec3(0.60, 0.52, 0.40), n_pebble * 0.6 + n_coarse * 0.4);
        base_albedo = mix(base_albedo, bar_sand, deposit_mask * 0.88);

        // Damp dark seepage soil where subsurface moisture approaches saturation (Dunne seeps & wet margins).
        float seepage_wet = smoothstep(0.62, 0.96, sub_wet);
        total_wetness = max(surface_wetness, seepage_wet * 0.82);

        // White crystalline snowpack with smooth wind-drift melt edges (snow_depth in meters).
        float drift_edge = (n_coarse - 0.5) * 0.018;
        snow_mask = smoothstep(0.010, 0.055, snow_depth + drift_edge);
    }

    // Subtle 1 m grid & 0.5 m contour lines for readable topography.
    vec2 g = abs(fract(v_world_pos.xz - 0.5) - 0.5) / max(fwidth(v_world_pos.xz), vec2(0.0001));
    float grid_line = 1.0 - min(min(g.x, g.y), 1.0);
    float contour_dist = abs(fract(v_world_pos.y * 2.0 - 0.5) - 0.5) / max(fwidth(v_world_pos.y * 2.0), 0.0001);
    float contour_line = 1.0 - min(contour_dist, 1.0);
    base_albedo *= 1.0 - 0.06 * grid_line - 0.08 * contour_line;

    // Wet-bank & seepage-zone darkening.
    vec3 wet_albedo = base_albedo * vec3(0.45, 0.44, 0.42);
    vec3 ground_albedo = mix(base_albedo, wet_albedo, total_wetness);

    // Blend snowpack on top (with slight cold-blue shadows and subtle crystalline sparkle).
    float snow_sparkle = noise2(v_world_pos.xz * 26.0);
    float sastrugi = noise2(vec2(v_world_pos.x * 0.8, v_world_pos.z * 2.2));
    vec3 snow_albedo = mix(vec3(0.81, 0.86, 0.93), vec3(0.95, 0.97, 1.0), sastrugi * 0.65 + snow_sparkle * 0.35);
    snow_albedo *= 1.0 - 0.04 * contour_line;
    vec3 final_albedo = mix(ground_albedo, snow_albedo, snow_mask);

    // Subtle underwater caustics shimmering on submerged cobble beds.
    if (depth_here > 0.01) {
        vec2 flow_uv = v_world_pos.xz - f0.xy * time_sec * 0.45;
        float caust = pow(noise2(flow_uv * 4.5) * noise2(flow_uv * 7.3 + vec2(3.1, -2.4)), 1.6);
        final_albedo += vec3(0.11, 0.14, 0.13) * caust * smoothstep(0.01, 0.10, depth_here) * (1.0 - smoothstep(0.25, 0.85, depth_here));
    }

    ALBEDO = final_albedo;
    float ground_rough = mix(0.88 - 0.10 * n_pebble, 0.18, total_wetness);
    ground_rough = mix(ground_rough, 0.68, bedrock_mask * (1.0 - total_wetness));
    ROUGHNESS = mix(ground_rough, 0.56 - 0.14 * snow_sparkle, snow_mask);
    SPECULAR = mix(mix(0.32, 0.72, total_wetness), 0.48, snow_mask);
}
