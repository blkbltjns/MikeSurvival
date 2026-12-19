#version 450

// Unified 2 m Full-Watershed Vertical Hydrology + Atmospheric Forcing Pass (Canonical 1-Minute Tick).
// Constants and forcing types live in src/MikeSurvival.Model/Hydrology/UnifiedWatershedTypes.cs.
// - Consumes groundwater output from dyn_out (or dyn_in when GroundTime.steps == 0), updates full-grid state into dyn_out.
// - Strictly mass-conserving precipitation partitioning, canopy interception/evaporation, Hock snowmelt,
//   Hood sublimation, Priestley-Taylor ET, Stefan surface-ice balance, and Green-Ampt unponded infiltration.
// - Optional pre-Day-1 climate-year summary accumulation directly in VRAM (zero per-tick CPU readback).
// - Marks active 16x16 wet tiles directly in tile_active[] for sparse adaptive surface routing.

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

// @watershed_terrain
// @watershed_vert_common

layout(set = 0, binding = 1, std430) buffer DynInBuf {
    DynCell dyn_in[];
};

layout(set = 0, binding = 2, std430) buffer DynOutBuf {
    DynCell dyn_out[];
};

layout(set = 0, binding = 4, std430) buffer TileFlagsBuf {
    uint tile_active[];
};

layout(set = 0, binding = 5, std430) buffer ClimateAccumBuf {
    ClimateAccumCell climate_accum[];
};

layout(set = 0, binding = 6, std430) readonly buffer InBasinTilesBuf {
    uint in_basin_tiles[]; // packed (tz << 16) | tx for tiles containing >= 1 in-basin cell
};

layout(set = 0, binding = 7, std430) buffer BedBuf {
    float delta[]; // [0..storageCount-1] bed delta (m); [storageCount..2*storageCount-1] surface ice thickness (m)
};

#define PAGE_WIDTH width
#define PAGE_BINDING 8
// @watershed_pages

#define LOSS_BINDING 9
// @loss_ledger

// Physical constants (SI units).
const float WATER_DENSITY_KG_PER_M3       = 1000.0;
const float ICE_DENSITY_KG_PER_M3         = 917.0;
const float ICE_TO_WATER_DENSITY_RATIO    = 0.917;
const float ICE_LATENT_HEAT_J_PER_KG      = 334000.0;
const float ICE_THERMAL_COND_W_PER_MK     = 2.2;
const float SNOW_THERMAL_COND_W_PER_MK    = 0.3;
const float SNOW_TO_WATER_DEPTH_RATIO     = 1000.0 / 310.0;
const float ICE_AIR_BOUNDARY_RESISTANCE   = 0.1;
const float ICE_AIR_MELT_RATE_MPS_PER_C   = 0.010 / 86400.0;
const float STEFAN_FRICTION_MIN_DEPTH_M   = 0.005;
const float STEFAN_FRICTION_MAX_SPEED_MPS = 15.0;
const uint  TILE_FLAG_IN_BASIN_BIT        = 4u;

shared uint s_wg_has_wet;

vec4 interpolateWeather(vec2 cellXZ, int component) {
    vec2 p = (weather_grid.yz + (cellXZ + 0.5) * dx_m) / weather_grid.x;
    int pitch = int(weather_grid.w) * 2;
    int baseIdx = int(p.y) * pitch + 2 * int(p.x) + component;
    vec2 frac = fract(p);
    return mix(
        mix(weather_nodes[baseIdx], weather_nodes[baseIdx + 2], frac.x),
        mix(weather_nodes[baseIdx + pitch], weather_nodes[baseIdx + pitch + 2], frac.x),
        frac.y);
}

float unpackSnorm8(uint packed) {
    int s = int(packed & 0xFFu);
    if (s >= 128) s -= 256;
    return clamp(float(s) / 127.0, -1.0, 1.0);
}

float unpackUnorm8(uint packed) {
    return float(packed & 0xFFu) / 255.0;
}

vec4 groundwaterStateAt(uint packedIdx, bool drainedMode) {
    if (steps == 0u) return vec4(dyn_in[packedIdx].s0.y, drainedMode ? dyn_in[packedIdx].s0.z : 0.0, 0.0, 0.0);
    if ((steps & 1u) != 0u) return dyn_out[packedIdx].s0;
    return dyn_out[packedIdx].s1;
}

void main() {
    uint lid = gl_LocalInvocationIndex;
    if (lid == 0u) {
        s_wg_has_wet = 0u;
    }

    uint tileOrdinal = gl_WorkGroupID.y * gl_NumWorkGroups.x + gl_WorkGroupID.x;
    if (tileOrdinal >= in_basin_tile_count) return;
    uint packedTile = in_basin_tiles[tileOrdinal];
    uint tx = packedTile & 0xFFFFu;
    uint tz = packedTile >> 16u;

    uint gx = tx * 16u + gl_LocalInvocationID.x;
    uint gz = tz * 16u + gl_LocalInvocationID.y;
    bool inBounds = (gx < width && gz < height);
    uint idx = inBounds ? packedParentIndex(gz * width + gx) : UNMAPPED_PARENT_IDX;
    inBounds = (idx != UNMAPPED_PARENT_IDX);

    bool drainedMode = isDrainedMode();
    StaticCell sc;
    DynCell dc;
    bool inBasin = false;
    float lossAcc = 0.0;
    float separatedSeepage = 0.0;

    if (inBounds) {
        sc = terrainCell(idx);
        float bedDelta = delta[idx];
        sc.elevAslMeters += bedDelta;
        sc.regolithDepthMeters = max(0.0, sc.regolithDepthMeters + bedDelta);
        inBasin = (sc.packedBioFlags & TERRAIN_FLAG_IN_BASIN) != 0u;
        dc = dyn_in[idx];
        if (inBasin) {
            vec4 ground = groundwaterStateAt(idx, drainedMode);
            dc.s0.y = ground.x;
            if (drainedMode) {
                // Drained seasonal spin-up exports separated seepage once.
                dc.s0.z = 0.0;
                lossAcc += ground.y;
            } else {
                separatedSeepage = ground.y;
            }
        }
    }
    barrier();

    if (inBounds && inBasin) {
        float thetaE       = hydro_consts_1.x;
        float sFc          = hydro_consts_1.y;
        float sWp          = hydro_consts_1.z;
        float lapseCPerM   = hydro_consts_1.w;
        float kVertMps     = hydro_consts_0.y;
        float psiFMeters   = hydro_consts_0.w;

        float hockT              = melt_consts.x;
        float hockRad            = melt_consts.y;
        float ptAlpha            = melt_consts.z;
        float hoodBaseMpsPerKpa  = hood_consts.x;
        float canPerLaiMeters    = hood_consts.y;
        float hoodWindCoeff      = hood_consts.z;
        float hoodMaxRateMps     = hood_consts.w;

        bool useWeatherGrid = weather_grid.w > 0.0;
        vec4 met = vec4(precip_rate_mps, temp_ref_c, solar_wm2, sun_dir_wind.w);
        vec4 air = vec4(hydro_consts_0.x, melt_consts.w, 0.0, 0.0);
        if (useWeatherGrid) {
            met = interpolateWeather(vec2(float(gx), float(gz)), 0);
            air = interpolateWeather(vec2(float(gx), float(gz)), 1);
        }
        float rh = clamp(air.y, 0.0, 1.0);

        float nx = unpackSnorm8(sc.packedNormShade);
        float nz = unpackSnorm8(sc.packedNormShade >> 8u);
        float ny = sqrt(max(1.0 - nx * nx - nz * nz, 0.01));
        float canopyShade = unpackUnorm8(sc.packedNormShade >> 16u);

        float treeLai    = 8.0 * unpackUnorm8(sc.packedBioFlags);
        float rootDepth  = 2.5 * unpackUnorm8(sc.packedBioFlags >> 8u);
        uint  passByte   = (sc.packedBioFlags >> 16u) & 0xFFu;
        precise float intercepted = float(255u - passByte) / 255.0;

        float swe       = dc.s0.x;
        float soilW     = dc.s0.y;
        float surfH     = dc.s0.z;
        float cumInf    = dc.s0.w;
        float canStore  = dc.s1.z;

        float dt = drainedMode ? dt_sec : substep;
        float tAirC = met.y - (sc.elevAslMeters - ref_elev_asl_m) * lapseCPerM;

        // Compute saturation vapor pressure at local air temperature once for both VPD and sublimation.
        float esWaterKpa = 0.6108 * exp(17.27 * tAirC / (tAirC + 237.3));
        // In gridded Rockies weather mode, derive local VPD from local lapsed air temperature
        // and relative humidity rather than reusing the 2800 m reference-elevation VPD.
        // In uniform laboratory mode, preserve the supplied hydro_consts_0.x VPD directly.
        float vpdKpa = useWeatherGrid ? max(0.0, esWaterKpa * (1.0 - rh)) : air.x;

        // 1. Precipitation partitioning (Jennings et al. 2018 RH-shifted T50) + canopy interception
        precise float pTot = met.x * dt;
        float t50 = clamp(2.2 + (0.65 - rh) * 2.5, 0.6, 3.4);
        float snowFrac = 1.0 - smoothstep(t50 - 1.2, t50 + 1.2, tAirC);
        precise float pSnow = pTot * snowFrac;
        precise float pRain = pTot - pSnow;

        float canCap = canPerLaiMeters * treeLai;
        // Compute captured water directly so full passage never yields negative storage via cancellation.
        precise float rainCapture = pRain * (0.5 * intercepted);
        precise float snowCapture = pSnow * intercepted;
        precise float throughRain = pRain - rainCapture;
        precise float canAdd = rainCapture + snowCapture;
        precise float throughSnow = pSnow - snowCapture;
        canStore += canAdd;
        if (canStore > canCap) {
            float drip = canStore - canCap;
            canStore = canCap;
            if (snowFrac > 0.5) throughSnow += drip;
            else throughRain += drip;
        }

        // 2. Hock (1999/2003) radiation-enhanced snowmelt + Hood et al. (1999) turbulent sublimation
        float windMps = met.w;
        float cosInc = max(dot(vec3(nx, ny, nz), sun_dir_wind.xyz), 0.0);
        // The weather grid supplies direct normal and diffuse horizontal irradiance;
        // a slope facing away from the direct beam still receives sky-view diffuse light.
        float localRadWm2 = (met.z * cosInc + air.z * (0.5 + 0.5 * ny)) * (1.0 - 0.72 * canopyShade);

        swe += throughSnow;
        float meltM = 0.0;
        if (swe > 1e-7) {
            float tPos = max(tAirC, 0.0);
            float meltRateMps = (hockT + hockRad * localRadWm2) * tPos;
            meltM = min(swe, meltRateMps * dt);
            swe -= meltM;

            // Suppress turbulent sublimation during active rainfall using dt-invariant rainfall RATE (m/s).
            float rainRateMps = met.x * (1.0 - snowFrac);
            if (rainRateMps <= 1e-9 && swe > 1e-7) {
                float esIceKpa = (tAirC <= 0.0)
                    ? (0.6108 * exp(21.875 * tAirC / (tAirC + 265.5)))
                    : esWaterKpa;
                float vpdIceKpa = max(0.0, esIceKpa - rh * esWaterKpa);
                float u2Mps = windMps * (1.0 - 0.55 * canopyShade);
                float sublRateMps = clamp(hoodBaseMpsPerKpa * (1.0 + hoodWindCoeff * u2Mps) * vpdIceKpa, 0.0, hoodMaxRateMps);
                float sublM = min(swe, sublRateMps * dt);
                swe -= sublM;
                lossAcc += sublM;
            }
        }

        // 3. Canopy evaporation
        if (canStore > 1e-7) {
            float canEvap = min(canStore, 3.5e-8 * (0.25 + 0.002 * localRadWm2) * vpdKpa * dt);
            canStore -= canEvap;
            lossAcc += canEvap;
        }

        // Seepage and fresh precipitation are interval sources. Preserve the initial
        // pond for the first surface pressure solve and frictional heating.
        float incoming = (throughRain + meltM) + separatedSeepage;
        if (drainedMode) surfH += incoming;

        float soilCap = sc.regolithDepthMeters * thetaE;
        // During canonical routing the surface substeps integrate all infiltration.
        // The drained seasonal spin-up pass has no surface substeps.
        if (drainedMode && surfH > 0.0 && soilW < soilCap && kVertMps > 0.0 && dt > 0.0) {
            float kdt = kVertMps * dt;
            float capillary = psiFMeters * thetaE * (1.0 - soilW / soilCap);
            float sum = cumInf + kdt;
            float root = sqrt(sum * sum + 4.0 * kdt * capillary);
            float increment = kdt + 2.0 * kdt * capillary / (root + sum);
            float inf = min(surfH, min(soilCap - soilW, increment));
            surfH -= inf;
            soilW += inf;
            cumInf += inf;
        }

        // 4. Priestley-Taylor ET + plant root water uptake
        if (soilCap > 0.0 && swe < 0.005 && tAirC > 0.5) {
            float sat = clamp(soilW / soilCap, 0.0, 1.0);
            float avail = max(soilW - sWp * soilCap, 0.0);
            float stress = clamp((sat - sWp) / max(sFc - sWp, 0.05), 0.0, 1.0);
            float rootEff = clamp(rootDepth / max(sc.regolithDepthMeters, 0.05), 0.15, 1.0);
            float vegFrac = 1.0 - exp(-0.55 * treeLai);
            float petMps = ptAlpha * (1.2e-10 * localRadWm2 + 4.0e-9 * vpdKpa) * clamp(tAirC / 15.0, 0.0, 1.5);
            float etM = min(avail, petMps * stress * (0.20 + 0.80 * vegFrac * rootEff) * dt);
            soilW -= etM;
            lossAcc += etM;
        }

        // 5. Local Stefan surface ice growth/melt (stored in second plane of delta[]).
        uint iceIndex = storageCount + idx;
        float iceMeters = delta[iceIndex];
        if (!drainedMode && (surfH > 0.0 || incoming > 0.0 || iceMeters > 0.0)) {
            float resistance = ICE_AIR_BOUNDARY_RESISTANCE
                             + iceMeters / ICE_THERMAL_COND_W_PER_MK
                             + swe * SNOW_TO_WATER_DEPTH_RATIO / SNOW_THERMAL_COND_W_PER_MK;
            float thermal = max(0.0, -tAirC) / resistance;
            if (surfH > 1e-5) {
                float hFric = max(surfH, STEFAN_FRICTION_MIN_DEPTH_M);
                float flowSpeed = min(length(dc.s1.xy) / hFric, STEFAN_FRICTION_MAX_SPEED_MPS);
                thermal -= WATER_DENSITY_KG_PER_M3 * gravity_mps2 * manning_n * manning_n
                         * flowSpeed * flowSpeed * flowSpeed / pow(hFric, 1.0 / 3.0);
            }
            if (tAirC >= 0.0) thermal -= localRadWm2 * (swe > 0.0 ? 0.22 : 0.70);
            float rate = thermal / (ICE_DENSITY_KG_PER_M3 * ICE_LATENT_HEAT_J_PER_KG)
                       - ICE_AIR_MELT_RATE_MPS_PER_C * max(0.0, tAirC);
            float availableIce = (surfH + incoming) / ICE_TO_WATER_DENSITY_RATIO;
            float change = clamp(rate * dt, -iceMeters, availableIce);
            iceMeters += change;
            if (change >= availableIce) {
                surfH = 0.0;
                incoming = 0.0;
            } else {
                // Freezing consumes standing liquid before interval supply;
                // melting adds to the supply rate received by surface routing.
                float frozen = ICE_TO_WATER_DENSITY_RATIO * change;
                float fromPond = clamp(frozen, 0.0, surfH);
                surfH -= fromPond;
                incoming = max(0.0, incoming - (frozen - fromPond));
            }
            delta[iceIndex] = iceMeters;
        }

        float supply = drainedMode ? 0.0 : incoming;
        if (supply > 0.0 && dc.s0.z == 0.0 && surfH == 0.0 && soilCap > 0.0 && soilW + supply <= soilCap) {
            float front = cumInf + supply;
            float head = psiFMeters * thetaE * (1.0 - (soilW + supply) / soilCap);
            if (supply * front <= kVertMps * dt * (front + head)) {
                soilW += supply;
                cumInf += supply;
                supply = -supply; // unponded supply, credited through this interval
            }
        }
        // Groundwater has finished reading neighbors; this invocation owns dyn_in[idx].s0.w.
        if (!drainedMode) dyn_in[idx].s0.w = supply;
        // A drained column returns to the field-capacity initial wetting front [D].
        if (supply == 0.0 && surfH == 0.0 && soilW <= sFc * soilCap) cumInf = 0.0;

        // 6. Optional pre-Day-1 climate-year summary accumulation (zero per-tick CPU readback).
        // Growing-season saturation and snow-free time are duration-weighted (in seconds) so
        // variable seasonal intervals aggregate accurately; StandingWaterFrac remains an
        // unweighted interval count per design/hydrology-design.md.
        if ((climate_mode_flags & CLIMATE_FLAG_ACCUM) != 0u) {
            float satNow = soilCap > 1e-5 ? clamp(soilW / soilCap, 0.0, 1.0) : 0.0;
            ClimateAccumCell ca = climate_accum[idx];
            if ((climate_mode_flags & CLIMATE_FLAG_GROWING) != 0u) {
                ca.sumGrowSat += satNow * dt;
            }
            if ((climate_mode_flags & CLIMATE_FLAG_SUMMER) != 0u) {
                ca.minSummerSat = min(ca.minSummerSat, satNow);
            }
            if (swe < 0.005) {
                ca.sumSnowFree += dt;
            }
            if (max(dyn_in[idx].s0.z, surfH) > 0.015) {
                ca.sumStanding += 1.0;
            }
            climate_accum[idx] = ca;
        }

        float outQx = dc.s1.x;
        float outQz = dc.s1.y;
        // Drained seasonal spin-up exports excess overland runoff after infiltration,
        // Darcy seepage, and climate stats so snowpack/soil spin-up does not pond overland water.
        if (drainedMode) {
            if (surfH > 0.0) {
                lossAcc += surfH;
                surfH = 0.0;
            }
            outQx = 0.0;
            outQz = 0.0;
        }

        DynCell outCell;
        outCell.s0 = vec4(swe, soilW, surfH, cumInf);
        outCell.s1 = vec4(outQx, outQz, canStore, accumulateLoss(idx, dc.s1.w, lossAcc));
        dyn_out[idx] = outCell;

        if (supply > 0.0 || dc.s0.z > 0.0 || surfH > 0.0 || outQx != 0.0 || outQz != 0.0) {
            atomicOr(s_wg_has_wet, 1u);
        }
    }
    barrier();

    if (gl_LocalInvocationIndex == 0u) {
        uint tilesX = (width + 15u) >> 4u;
        uint tilesZ = (height + 15u) >> 4u;
        if (tx < tilesX && tz < tilesZ) {
            // Bit 2 (4u) = in-basin tile; bit 0 (1u) = wet tile. Out-of-basin tiles stay 0u permanently.
            tile_active[tz * tilesX + tx] = TILE_FLAG_IN_BASIN_BIT | s_wg_has_wet;
        }
    }
}
