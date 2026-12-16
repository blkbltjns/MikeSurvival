#version 450

// Unified 2 m Full-Watershed Vertical + Subsurface Darcy Seepage Pass (Canonical 1-Minute Tick).
// Uses UnifiedWatershedPhysicsParams / UnifiedWatershedForcing from src/MikeSurvival.Model/UnifiedWatershedSolver.cs.
// - Reads dyn_in, writes updated full-grid state to dyn_out.
// - Strictly conservative symmetric Darcy seepage above field capacity (s_fc),
//   exfiltrating excess pore water onto the surface as a real headwater spring.
// - Optional pre-Day-1 climate-year summary accumulation directly in VRAM (zero per-tick readback).
// - Marks active 16x16 wet tiles directly in tile_active[] for zero-scan sparse SWE dispatch.

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

// @watershed_terrain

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


layout(set = 0, binding = 1, std430) buffer DynInBuf {
    DynCell dyn_in[];
};

layout(set = 0, binding = 2, std430) buffer DynOutBuf {
    DynCell dyn_out[];
};

layout(set = 0, binding = 3, std430) readonly buffer VertParamsBuf {
    uint width;
    uint height;
    float dx;               // 2.0 m
    float dt_sec;           // 60 s canonical or the seasonal forcing interval
    float precip_rate_mps;  // total precip m/s
    float temp_ref_c;       // air temp at ref_elev_m (C)
    float ref_elev_m;       // reference elevation (m ASL)
    float solar_wm2;        // direct normal W/m^2 for uniform laboratory forcing
    vec4 sun_dir_wind;      // xyz = sun dir, w = wind_mps
    vec4 hydro_consts_0;    // x = vpd_kpa, y = k_sat_vert_mps, z = k_sat_lat_mps, w = psi_f_m
    vec4 hydro_consts_1;    // x = theta_e (0.412), y = s_fc (0.502427), z = s_wp (0.230583), w = lapse_c_per_m (0.0065)
    vec4 melt_consts;       // x = hock_t_mps_per_c, y = hock_rad_mps_per_c_wm2, z = pt_alpha (1.26), w = climate_mode_flags (bit0=accum, bit1=growing, bit2=summer)
    vec4 hood_consts;       // x = hood_subl_base_mps_per_kpa, y = can_store_per_lai_m (0.0002), z = hood_subl_wind_coeff (0.45), w = hood_subl_max_rate_mps
    vec4 met_extra; // grid pitch, local X/Z offset, columns. Zero columns selects constant laboratory forcing.
    vec4 weather_nodes[];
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

vec4 interpolate_weather(vec2 xy, int component) {
    vec2 p = (met_extra.yz + (xy + 0.5) * dx) / met_extra.x;
    int pitch=int(met_extra.w)*2;
    int i=int(p.y)*pitch+2*int(p.x)+component;
    vec2 f=fract(p);
    return mix(mix(weather_nodes[i],weather_nodes[i+2],f.x),
               mix(weather_nodes[i+pitch],weather_nodes[i+pitch+2],f.x),f.y);
}

float unpack_snorm8(uint u) {
    int s = int(u & 0xFFu);
    if (s >= 128) s -= 256;
    return clamp(float(s) / 127.0, -1.0, 1.0);
}

float unpack_unorm8(uint u) {
    return float(u & 0xFFu) / 255.0;
}

shared uint s_wg_has_wet;
layout(set=0,binding=7,std430) buffer Bed { float delta[]; };
#define PAGE_WIDTH width
#define LOSS_BINDING 9
#define PAGE_BINDING 8
// @watershed_pages
// @loss_ledger
// @groundwater

void main() {
    if (phase==0u || phase==2u) { advanceClock(); return; }
    if (phase==1u) { groundwaterStep(); return; }
    uint lid = gl_LocalInvocationIndex;
    if (lid == 0u) {
        s_wg_has_wet = 0u;
    }

    uint ti=gl_WorkGroupID.y*gl_NumWorkGroups.x+gl_WorkGroupID.x;
    if(ti>=uint(in_basin_tiles.length())) return;
    uint packed_tile = in_basin_tiles[ti];
    uint tx = packed_tile & 0xFFFFu;
    uint ty = packed_tile >> 16u;

    int w = int(width);
    int h = int(height);
    uint lx = gl_LocalInvocationID.x;
    uint ly = gl_LocalInvocationID.y;
    uint gx = tx * 16u + lx;
    uint gy = ty * 16u + ly;
    bool inBounds = (gx < width && gy < height);
    int idx = inBounds ? int(P(gy*width+gx)) : -1;
    inBounds = idx>=0;

    StaticCell sc;
    DynCell dc;
    uint flags=0u;
    float loss_acc=0.0;
    float separated=0.0;
    if (inBounds) {
        sc=terrainCell(uint(idx));
        sc.elev+=delta[idx];
        sc.regolith=max(0.0,sc.regolith+delta[idx]);
        flags=(sc.packedBioFlags>>24u)&255u;
        dc=dyn_in[idx];
        if ((flags&1u)!=0u) {
            vec4 ground=stateAt(uint(idx));
            dc.s0.y=ground.x;
            if ((uint(melt_consts.w+0.5)&8u)!=0u) {
                // Drained initialization exports separated water once.
                dc.s0.z=0.0;
                loss_acc+=ground.y;
            } else separated=ground.y;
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

    vec4 met = vec4(precip_rate_mps,temp_ref_c,solar_wm2,sun_dir_wind.w);
    vec4 air = vec4(hydro_consts_0.x,met_extra.x,0.0,0.0);
    if(met_extra.w>0.0) {
        met=interpolate_weather(vec2(x,y),0);
        air=interpolate_weather(vec2(x,y),1);
    }
    float vpd = air.x;
    float k_vert = hydro_consts_0.y;
    float psi_f = hydro_consts_0.w;

            float hock_t = melt_consts.x;
            float hock_rad = melt_consts.y;
            float pt_alpha = melt_consts.z;
            uint climate_flags = uint(melt_consts.w + 0.5);
            float hood_base_mps_per_kpa = hood_consts.x;
            float can_per_lai = hood_consts.y;
            float hood_wind_coeff = hood_consts.z;
            float hood_max_rate_mps = hood_consts.w;
            float rh = clamp(air.y, 0.0, 1.0);

    float nx = unpack_snorm8(sc.packedNormShade);
    float nz = unpack_snorm8(sc.packedNormShade >> 8u);
    float ny = sqrt(max(1.0 - nx * nx - nz * nz, 0.01));
    float canopy_shade = unpack_unorm8(sc.packedNormShade >> 16u);


    float tree_lai = 8.0 * unpack_unorm8(sc.packedBioFlags);
    float root_depth = 2.5 * unpack_unorm8(sc.packedBioFlags >> 8u);
    uint passByte = (sc.packedBioFlags >> 16u) & 255u;
    precise float intercepted = float(255u - passByte) / 255.0;

    float swe = dc.s0.x;
    float soil_w = dc.s0.y;
    float surf_h = dc.s0.z;
    float cum_inf = dc.s0.w;
    float can_store = dc.s1.z;

    float dt = drained()?dt_sec:substep;
    float t_air = met.y - (sc.elev - ref_elev_m) * lapse_c_per_m;

    // 1. Precipitation partitioning (Jennings et al. 2018 RH-shifted T50) + canopy interception (strictly mass-conserving)
    precise float p_tot = met.x * dt;
    float t50 = clamp(2.2 + (0.65 - rh) * 2.5, 0.6, 3.4);
    float snow_frac = 1.0 - smoothstep(t50 - 1.2, t50 + 1.2, t_air);
    precise float p_snow = p_tot * snow_frac;
    precise float p_rain = p_tot - p_snow;

    float can_cap = can_per_lai * tree_lai;
    // Compute captured water directly. With full passage, subtracting two
    // rounded precipitation estimates can otherwise create negative storage.
    precise float rain_capture = p_rain * (0.5 * intercepted);
    precise float snow_capture = p_snow * intercepted;
    precise float through_rain = p_rain - rain_capture;
    precise float can_add = rain_capture + snow_capture;
    precise float through_snow = p_snow - snow_capture;
    can_store += can_add;
    if (can_store > can_cap) {
        float drip = can_store - can_cap;
        can_store = can_cap;
        if (snow_frac > 0.5) through_snow += drip;
        else through_rain += drip;
    }

    // 2. Hock (1999/2003) radiation-enhanced snowmelt + Hood et al. (1999) turbulent sublimation
    vec3 sun_d = sun_dir_wind.xyz;
    float wind_mps = met.w;
    float cos_inc = max(dot(vec3(nx, ny, nz), sun_d), 0.0);
    // The grid supplies direct normal and diffuse horizontal irradiance.
    // A slope facing away from the beam still sees part of the sky.
    float local_rad = (met.z * cos_inc + air.z * (0.5 + 0.5 * ny)) * (1.0 - 0.72 * canopy_shade);

    swe += through_snow;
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

    // Seepage and fresh precipitation are interval sources. Preserve the
    // initial pond for the first pressure solve and frictional heating.
    float incoming=(through_rain+melt_m)+separated;
    if (drained()) surf_h+=incoming;

    float soil_cap=sc.regolith*theta_e;
    // During canonical routing the SWE substeps integrate all infiltration.
    // The initialization-only vertical pass has no surface substeps.
    if ((climate_flags & 8u) != 0u && surf_h > 0.0 && soil_w < soil_cap) {
        float kdt = k_vert*dt;
        float capillary = psi_f*theta_e*(1.0-soil_w/soil_cap);
        float sum = cum_inf+kdt;
        float root = sqrt(sum*sum+4.0*kdt*capillary);
        float increment = kdt + 2.0*kdt*capillary/(root+sum);
        float inf = min(surf_h,min(soil_cap-soil_w,increment));
        surf_h -= inf;
        soil_w += inf;
        cum_inf += inf;
    }

    // 5. Priestley-Taylor ET + plant root water uptake
    if (soil_cap > 0.0 && swe < 0.005 && t_air > 0.5) {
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

    // Liquid equivalent of local Stefan growth. The second plane holds ice thickness.
    uint iceIndex = storageCount + idx;
    float ice = delta[iceIndex];
    if (!drained() && (surf_h > 0.0 || incoming>0.0 || ice > 0.0)) {
        float resistance = 0.1 + ice/2.2 + swe*(1000.0/300.0)/0.3;
        float thermal = max(0.0,-t_air)/resistance;
        if (surf_h>0.0) {
            vec2 q = dc.s1.xy;
            float v = length(q)/surf_h;
            thermal -= 1000.0*9.80665*0.045*0.045*v*v*v/pow(surf_h,1.0/3.0);
        }
        if (t_air>=0.0) thermal -= local_rad*(swe>0.0 ? 0.22 : 0.70);
        float rate = thermal/(917.0*334000.0) - (0.010/86400.0)*max(0.0,t_air);
        float availableIce = (surf_h+incoming)/0.917;
        float change = clamp(rate*dt,-ice,availableIce);
        ice += change;
        if(change>=availableIce) {
            surf_h=0.0;
            incoming=0.0;
        } else {
            // Freezing consumes available standing liquid before supply.
            // Melting adds to the rate received by the hydraulic steps.
            float frozen=0.917*change;
            float fromPond=clamp(frozen,0.0,surf_h);
            surf_h-=fromPond;
            incoming=max(0.0,incoming-(frozen-fromPond));
        }
        delta[iceIndex] = ice;
    }

    float supply=drained()?0.0:incoming;
    if (supply>0.0 && dc.s0.z==0.0 && surf_h==0.0 && soil_cap>0.0 && soil_w+supply<=soil_cap) {
        float front=cum_inf+supply;
        float head=psi_f*theta_e*(1.0-(soil_w+supply)/soil_cap);
        if (supply*front<=k_vert*dt*(front+head)) {
            soil_w+=supply;
            cum_inf+=supply;
            supply=-supply; // unponded supply, credited through this interval
        }
    }
    // Groundwater has finished reading neighbors. This invocation owns
    // the old front, already loaded into dc. Only the new front is saved.
    if (!drained()) dyn_in[idx].s0.w=supply;
    // A drained column returns to the field-capacity initial front [D].
    if (supply==0.0 && surf_h == 0.0 && soil_w <= s_fc*soil_cap) cum_inf = 0.0;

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
        // A pre-existing pond is observable even when seasonal drainage
        // transfers it to the loss ledger before atmospheric processing.
        // Throughflow across the interval alone is not a standing depth.
        if (max(dyn_in[idx].s0.z,surf_h) > 0.015) {
            ca.sumStanding += 1.0;
        }
        climate_accum[idx] = ca;
    }

    float out_qx = dc.s1.x;
    float out_qz = dc.s1.y;
    // Stage-1 seasonal vertical spin-up mode (bit 3 = 8u): drain excess overland runoff after
    // Green-Ampt infiltration + Darcy subsurface seepage + climate stats so seasonal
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
    outc.s1 = vec4(out_qx, out_qz, can_store, accumulateLoss(uint(idx),dc.s1.w,loss_acc));
    dyn_out[idx] = outc;

            if (supply>0.0 || dc.s0.z > 0.0 || surf_h > 0.0 || out_qx != 0.0 || out_qz != 0.0) {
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
