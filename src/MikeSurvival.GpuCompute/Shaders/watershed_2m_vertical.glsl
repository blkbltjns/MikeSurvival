#version 450

// Unified 2 m Full-Watershed Vertical + Subsurface Darcy Seepage Pass (Canonical 1-Minute Tick).
// Uses UnifiedWatershedPhysicsParams / UnifiedWatershedForcing from src/MikeSurvival.Model/UnifiedWatershedSolver.cs.
// - Reads dyn_in, writes updated full-grid state to dyn_out.
// - Strictly conservative symmetric Darcy seepage above field capacity (s_fc),
//   exfiltrating excess pore water onto the surface as a real headwater spring.
// - Optional pre-Day-1 climate-year summary accumulation directly in VRAM (zero per-tick readback).
// - Marks active 16x16 wet tiles directly in tile_active[] for zero-scan sparse SWE dispatch.

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

struct StaticCell {
    float elev;
    float regolith;
    uint packedNormShadeDrift; // b0: nx[-1,1], b1: nz[-1,1], b2: canopyShade[0,1], b3: windDrift[0.2,2.5]
    uint packedBioFlags;       // b0: treeLAI[0,8], b1: rootDepth[0,2.5], b2: snowPass[0,1], b3: flags (bit0=inBasin, bit1=outlet)
};

struct DynCell {
    vec4 s0; // x=swe_m, y=soilWater_m, z=surfaceDepth_m, w=cumInfil_m
    vec4 s1; // x=qx_E_m2ps, y=qz_S_m2ps, z=canopyStore_m, w=lossAccum_m
};

struct ClimateAccumCell {
    float sumGrowSat;
    float minSummerSat;
    float sumSnowFree;
    float sumStanding;
};

layout(set = 0, binding = 0, std430) readonly buffer StaticBuf {
    StaticCell statics[];
};

layout(set = 0, binding = 1, std430) readonly buffer DynInBuf {
    DynCell dyn_in[];
};

layout(set = 0, binding = 2, std430) writeonly buffer DynOutBuf {
    DynCell dyn_out[];
};

layout(set = 0, binding = 3, std430) readonly buffer VertParamsBuf {
    uint width;
    uint height;
    float dx;               // 2.0 m
    float dt_sec;           // 60.0 s canonical (or 3600.0 s / 86400.0 s pre-Day-1 spin-up)
    float precip_rate_mps;  // total precip m/s
    float temp_ref_c;       // air temp at ref_elev_m (C)
    float ref_elev_m;       // reference elevation (m ASL)
    float solar_wm2;        // incoming shortwave W/m^2
    vec4 sun_dir_wind;      // xyz = sun dir, w = wind_mps
    vec4 hydro_consts_0;    // x = vpd_kpa, y = k_sat_vert_mps, z = k_sat_lat_mps, w = psi_f_m
    vec4 hydro_consts_1;    // x = theta_e (0.412), y = s_fc (0.502427), z = s_wp (0.230583), w = lapse_c_per_m (0.0065)
    vec4 melt_consts;       // x = hock_t_mps_per_c, y = hock_rad_mps_per_c_wm2, z = pt_alpha (1.26), w = climate_mode_flags (bit0=accum, bit1=growing, bit2=summer)
    vec4 hood_consts;       // x = hood_subl_base_mps_per_kpa, y = can_store_per_lai_m (0.0002), z = hood_subl_wind_coeff (0.45), w = hood_subl_max_rate_mps
    vec4 met_extra;         // x = rel_humidity_frac [0, 1], y = unused, z = unused, w = unused
};

layout(set = 0, binding = 4, std430) buffer TileFlagsBuf {
    uint tile_active[];
};

layout(set = 0, binding = 5, std430) buffer ClimateAccumBuf {
    ClimateAccumCell climate_accum[];
};

layout(set = 0, binding = 6, std430) readonly buffer InBasinTilesBuf {
    uint in_basin_tiles[]; // packed (ty << 16) | tx for tiles containing >= 1 in-basin cell
};

float unpack_snorm8(uint u) {
    int s = int(u & 0xFFu);
    if (s >= 128) s -= 256;
    return clamp(float(s) / 127.0, -1.0, 1.0);
}

float unpack_unorm8(uint u) {
    return float(u & 0xFFu) / 255.0;
}

shared uint s_wg_has_wet;
// 18x18 shared tile cache (3.88 KB/workgroup) for Darcy subsurface seepage: eliminates 5x global VRAM reads!
shared float s_elev[324];
shared float s_reg[324]; // < 0.0 marks out-of-basin or out-of-bounds
shared float s_sw[324];

// Symmetric conservative Darcy subsurface flux (m equivalent depth change in one cell, positive L->R).
// Strictly active above field capacity s_fc, capped to 0.22 of upwind mobile excess so 4 faces never over-drain.
float darcy_face_flux_lds(int lL, int lR, float dt, float dx_m, float k_lat, float theta_e, float s_fc) {
    float regL = s_reg[lL];
    float regR = s_reg[lR];
    if (regL < 0.0 || regR < 0.0) {
        return 0.0;
    }
    if (regL <= 0.001 && regR <= 0.001) {
        return 0.0;
    }
    float capL = regL * theta_e;
    float capR = regR * theta_e;
    float swL = s_sw[lL];
    float swR = s_sw[lR];

    // Fast skip when both cells are at or below field capacity (zero mobile excess in either direction!)
    float mobL = max(swL - s_fc * capL, 0.0);
    float mobR = max(swR - s_fc * capR, 0.0);
    if (mobL <= 1e-7 && mobR <= 1e-7) {
        return 0.0;
    }

    float wtL = regL > 1e-4 ? (swL / theta_e) : 0.0;
    float wtR = regR > 1e-4 ? (swR / theta_e) : 0.0;
    // Difference elevations first before adding wtL-wtR to avoid FP32 catastrophic cancellation at 3,000-4,400 m ASL!
    float grad = ((s_elev[lL] - s_elev[lR]) - (regL - regR) + (wtL - wtR)) / dx_m;

    if (grad > 0.0) {
        if (mobL <= 1e-7 || regR <= 0.001) return 0.0;
        float satL = capL > 1e-5 ? clamp(swL / capL, 0.0, 1.2) : 0.0;
        float s_eff = clamp((satL - s_fc) / max(1.0 - s_fc, 0.05), 0.0, 1.0);
        float k_unsat = k_lat * (0.05 + 0.95 * s_eff * s_eff * s_eff);
        float trans = k_unsat * min(wtL, regL);
        float dvol_m = (trans * grad * dt) / dx_m;
        return min(dvol_m, mobL * 0.22);
    } else if (grad < 0.0) {
        if (mobR <= 1e-7 || regL <= 0.001) return 0.0;
        float satR = capR > 1e-5 ? clamp(swR / capR, 0.0, 1.2) : 0.0;
        float s_eff = clamp((satR - s_fc) / max(1.0 - s_fc, 0.05), 0.0, 1.0);
        float k_unsat = k_lat * (0.05 + 0.95 * s_eff * s_eff * s_eff);
        float trans = k_unsat * min(wtR, regR);
        float dvol_m = (trans * (-grad) * dt) / dx_m;
        return -min(dvol_m, mobR * 0.22);
    }
    return 0.0;
}

void main() {
    uint lid = gl_LocalInvocationIndex;
    if (lid == 0u) {
        s_wg_has_wet = 0u;
    }

    uint packed_tile = in_basin_tiles[gl_WorkGroupID.x];
    uint tx = packed_tile & 0xFFFFu;
    uint ty = packed_tile >> 16u;

    int w = int(width);
    int h = int(height);
    uint lx = gl_LocalInvocationID.x;
    uint ly = gl_LocalInvocationID.y;
    uint gx = tx * 16u + lx;
    uint gy = ty * 16u + ly;
    bool inBounds = (gx < width && gy < height);
    int idx = inBounds ? (int(gy) * w + int(gx)) : 0;
    int lIdx = int(ly + 1u) * 18 + int(lx + 1u);

    // Coalesced single load of the 16x16 interior into local registers sc/dc + 18x18 shared LDS (zero duplicate reads!)
    StaticCell sc;
    DynCell dc;
    uint flags = 0u;
    if (inBounds) {
        sc = statics[idx];
        flags = (sc.packedBioFlags >> 24u) & 0xFFu;
        if ((flags & 1u) != 0u) {
            dc = dyn_in[idx];
            s_elev[lIdx] = sc.elev;
            s_reg[lIdx] = sc.regolith;
            s_sw[lIdx] = dc.s0.y;
        } else {
            s_elev[lIdx] = 0.0;
            s_reg[lIdx] = -1.0;
            s_sw[lIdx] = 0.0;
        }
    } else {
        s_elev[lIdx] = 0.0;
        s_reg[lIdx] = -1.0;
        s_sw[lIdx] = 0.0;
    }

    // Only 68 threads load the 1-cell Darcy border halo around the 16x16 tile (zero %18 or /18!)
    if (lid < 68u) {
        int sx, sy;
        if (lid < 18u) {
            sx = int(lid); sy = 0;
        } else if (lid < 36u) {
            sx = int(lid - 18u); sy = 17;
        } else if (lid < 52u) {
            sx = 0; sy = int(lid - 35u);
        } else {
            sx = 17; sy = int(lid - 51u);
        }
        int sIdx = sy * 18 + sx;
        int gx_s = int(tx * 16u) - 1 + sx;
        int gy_s = int(ty * 16u) - 1 + sy;
        if (gx_s >= 0 && gy_s >= 0 && gx_s < w && gy_s < h) {
            int gidx = gy_s * w + gx_s;
            StaticCell sc_s = statics[gidx];
            if ((sc_s.packedBioFlags & 0x01000000u) != 0u) {
                s_elev[sIdx] = sc_s.elev;
                s_reg[sIdx] = sc_s.regolith;
                s_sw[sIdx] = dyn_in[gidx].s0.y;
            } else {
                s_elev[sIdx] = 0.0;
                s_reg[sIdx] = -1.0;
                s_sw[sIdx] = 0.0;
            }
        } else {
            s_elev[sIdx] = 0.0;
            s_reg[sIdx] = -1.0;
            s_sw[sIdx] = 0.0;
        }
    }
    barrier();

    if (inBounds) {
        int x = int(gx);
        int y = int(gy);
        if ((flags & 1u) != 0u) {

    float theta_e = hydro_consts_1.x;
    float s_fc = hydro_consts_1.y;
    float s_wp = hydro_consts_1.z;
    float lapse_c_per_m = hydro_consts_1.w;

    float vpd = hydro_consts_0.x;
    float k_vert = hydro_consts_0.y;
    float k_lat = hydro_consts_0.z;
    float psi_f = hydro_consts_0.w;

            float hock_t = melt_consts.x;
            float hock_rad = melt_consts.y;
            float pt_alpha = melt_consts.z;
            uint climate_flags = uint(melt_consts.w + 0.5);
            float hood_base_mps_per_kpa = hood_consts.x;
            float can_per_lai = hood_consts.y;
            float hood_wind_coeff = hood_consts.z;
            float hood_max_rate_mps = hood_consts.w;
            float rh = clamp(met_extra.x, 0.0, 1.0);

    float nx = unpack_snorm8(sc.packedNormShadeDrift);
    float nz = unpack_snorm8(sc.packedNormShadeDrift >> 8u);
    float ny = sqrt(max(1.0 - nx * nx - nz * nz, 0.01));
    float canopy_shade = unpack_unorm8(sc.packedNormShadeDrift >> 16u);
    float wind_drift = 0.2 + 2.3 * unpack_unorm8(sc.packedNormShadeDrift >> 24u);

    float tree_lai = 8.0 * unpack_unorm8(sc.packedBioFlags);
    float root_depth = 2.5 * unpack_unorm8(sc.packedBioFlags >> 8u);
    float snow_pass = unpack_unorm8(sc.packedBioFlags >> 16u);

    float swe = dc.s0.x;
    float soil_w = dc.s0.y;
    float surf_h = dc.s0.z;
    float cum_inf = dc.s0.w;
    float can_store = dc.s1.z;
    float loss_acc = dc.s1.w;

    float dt = dt_sec;
    float t_air = temp_ref_c - (sc.elev - ref_elev_m) * lapse_c_per_m;

    // 1. Precipitation partitioning (Jennings et al. 2018 RH-shifted T50) + canopy interception (strictly mass-conserving)
    float p_tot = precip_rate_mps * dt;
    float t50 = clamp(2.2 + (0.65 - rh) * 2.5, 0.6, 3.4);
    float snow_frac = 1.0 - smoothstep(t50 - 1.2, t50 + 1.2, t_air);
    float p_snow = p_tot * snow_frac;
    float p_rain = p_tot - p_snow;

            float can_cap = can_per_lai * tree_lai;
    float through_rain = p_rain * mix(1.0, snow_pass, 0.5);
    float can_add = (p_rain - through_rain) + p_snow * (1.0 - snow_pass);
    float through_snow = p_snow * snow_pass;
    can_store += can_add;
    if (can_store > can_cap) {
        float drip = can_store - can_cap;
        can_store = can_cap;
        if (snow_frac > 0.5) through_snow += drip;
        else through_rain += drip;
    }

    // 2. Hock (1999/2003) radiation-enhanced snowmelt + Hood et al. (1999) turbulent sublimation
    vec3 sun_d = sun_dir_wind.xyz;
    float wind_mps = sun_dir_wind.w;
    float cos_inc = max(dot(vec3(nx, ny, nz), sun_d), 0.0);
    float local_rad = solar_wm2 * cos_inc * (1.0 - 0.72 * canopy_shade);

    swe += through_snow * wind_drift;
    float melt_m = 0.0;
    if (swe > 1e-7) {
        float t_pos = max(t_air, 0.0);
        float melt_rate_mps = (hock_t + hock_rad * local_rad) * t_pos;
        melt_m = min(swe, melt_rate_mps * dt);
        swe -= melt_m;

                if (p_rain <= 1e-9 && swe > 1e-7) {
                    float es_water_kpa = 0.6108 * exp(17.27 * t_air / (t_air + 237.3));
                    float es_ice_kpa = (t_air <= 0.0)
                        ? (0.6108 * exp(21.875 * t_air / (t_air + 265.5)))
                        : es_water_kpa;
                    float vpd_ice = max(0.0, es_ice_kpa - rh * es_water_kpa);
                    float u2 = wind_mps * (1.0 - 0.55 * canopy_shade);
                    float subl_rate_mps = clamp(hood_base_mps_per_kpa * (1.0 + hood_wind_coeff * u2) * vpd_ice, 0.0, hood_max_rate_mps);
                    float subl_m = min(swe, subl_rate_mps * dt);
                    swe -= subl_m;
                    loss_acc += subl_m;
                }
    }

    // Canopy evaporation
    if (can_store > 1e-7) {
        float can_evap = min(can_store, 3.5e-8 * (0.25 + 0.002 * local_rad) * vpd * dt);
        can_store -= can_evap;
        loss_acc += can_evap;
    }

    // 3. Add rain throughfall + snowmelt to surface water
    surf_h += through_rain + melt_m;

    // 4. Bounded Green-Ampt infiltration (bare bedrock regolith == 0 -> instant 100% sheet runoff!)
    float soil_cap = sc.regolith * theta_e;
    if (soil_cap > 1e-5 && surf_h > 1e-7 && soil_w < soil_cap) {
        float deficit_theta = max(theta_e * (1.0 - soil_w / soil_cap), 0.02);
        float f_cap_mps = k_vert * (1.0 + (psi_f * deficit_theta) / max(cum_inf, 0.005));
        float max_inf = min(surf_h, min(soil_cap - soil_w, f_cap_mps * dt));
        surf_h -= max_inf;
        soil_w += max_inf;
        cum_inf += max_inf;
    } else if (surf_h <= 1e-7 && cum_inf > 0.0) {
        cum_inf = max(0.0, cum_inf - 2.0e-6 * dt);
    }

    // 5. Priestley-Taylor ET + plant root water uptake
    if (soil_cap > 1e-5 && swe < 0.005 && t_air > 0.5) {
        float sat = clamp(soil_w / soil_cap, 0.0, 1.0);
        float avail = max(soil_w - s_wp * soil_cap, 0.0);
        float stress = clamp((sat - s_wp) / max(s_fc - s_wp, 0.05), 0.0, 1.0);
        float root_eff = clamp(root_depth / max(sc.regolith, 0.05), 0.15, 1.0);
        float veg_frac = 1.0 - exp(-0.55 * tree_lai);
                float pet_mps = pt_alpha * (1.2e-10 * local_rad + 4.0e-9 * vpd) * clamp(t_air / 15.0, 0.0, 1.5);
        float et_m = min(avail, pet_mps * stress * (0.20 + 0.80 * veg_frac * root_eff) * dt);
        soil_w -= et_m;
        loss_acc += et_m;
    }

    // 6. Conservative symmetric Darcy subsurface seepage across E/W/N/S faces (strictly above s_fc, from 18x18 LDS!)
    float fE = (x + 1 < w) ? darcy_face_flux_lds(lIdx, lIdx + 1, dt, dx, k_lat, theta_e, s_fc) : 0.0;
    float fW = (x - 1 >= 0) ? darcy_face_flux_lds(lIdx - 1, lIdx, dt, dx, k_lat, theta_e, s_fc) : 0.0;
    float fS = (y + 1 < h) ? darcy_face_flux_lds(lIdx, lIdx + 18, dt, dx, k_lat, theta_e, s_fc) : 0.0;
    float fN = (y - 1 >= 0) ? darcy_face_flux_lds(lIdx - 18, lIdx, dt, dx, k_lat, theta_e, s_fc) : 0.0;
    soil_w = max(soil_w + (fW - fE) + (fN - fS), 0.0);

    // Exfiltration: downslope Darcy seepage saturating beyond pore capacity -> real headwater spring!
    if (soil_w > soil_cap) {
        float exfil = soil_w - soil_cap;
        soil_w = soil_cap;
        surf_h += exfil;
    }

    // Optional pre-Day-1 climate-year summary accumulation (zero CPU per-tick readback!)
    if ((climate_flags & 1u) != 0u) {
        float sat_now = soil_cap > 1e-5 ? clamp(soil_w / soil_cap, 0.0, 1.0) : 0.0;
        ClimateAccumCell ca = climate_accum[idx];
        if ((climate_flags & 2u) != 0u) {
            ca.sumGrowSat += sat_now;
        }
        if ((climate_flags & 4u) != 0u) {
            ca.minSummerSat = min(ca.minSummerSat, sat_now);
        }
        if (swe < 0.005) {
            ca.sumSnowFree += 1.0;
        }
        if (surf_h > 0.015) {
            ca.sumStanding += 1.0;
        }
        climate_accum[idx] = ca;
    }

    float out_qx = dc.s1.x;
    float out_qz = dc.s1.y;
    // Stage-1 seasonal vertical spin-up mode (bit 3 = 8u): drain excess overland runoff after
    // Green-Ampt infiltration + Darcy subsurface seepage + climate stats so multi-month daily
    // snowpack/soil spin-up never piles undrained surface water before Stage-2 canonical SWE!
    if ((climate_flags & 8u) != 0u) {
        if (surf_h > 0.0) {
            loss_acc += surf_h;
            surf_h = 0.0;
        }
        out_qx = 0.0;
        out_qz = 0.0;
    }

    DynCell outc;
    outc.s0 = vec4(swe, soil_w, surf_h, cum_inf);
    outc.s1 = vec4(out_qx, out_qz, can_store, loss_acc);
    dyn_out[idx] = outc;

            if (surf_h > 1e-4 || abs(out_qx) > 1e-5 || abs(out_qz) > 1e-5) {
                atomicOr(s_wg_has_wet, 1u);
            }
        }
    }
    barrier();

    if (gl_LocalInvocationIndex == 0u) {
        uint tiles_x = (width + 15u) >> 4u;
        uint tiles_y = (height + 15u) >> 4u;
        if (tx < tiles_x && ty < tiles_y) {
            // Bit 2 (4u) = in-basin tile; bit 0 (1u) = wet tile. Out-of-basin tiles stay 0u permanently!
            tile_active[ty * tiles_x + tx] = 4u | s_wg_has_wet;
        }
    }
}
