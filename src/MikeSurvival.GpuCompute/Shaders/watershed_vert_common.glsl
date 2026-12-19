// Shared vertical/groundwater structs, VertParamsBuf (single std430 layout shared
// by watershed_2m_vertical.glsl, watershed_2m_groundwater.glsl, and watershed_2m_gw_seasonal.glsl),
// GroundTime control block, and Kahan-compensated soil/seepage helpers.
// Included via `// @watershed_vert_common` (NEVER `#include`).

// Climate mode bitflags in VertParamsBuf.climate_mode_flags (uint).
const uint CLIMATE_FLAG_ACCUM   = 1u; // bit 0: accumulate climate-year summary
const uint CLIMATE_FLAG_GROWING = 2u; // bit 1: growing season (DOY 120..275)
const uint CLIMATE_FLAG_SUMMER  = 4u; // bit 2: summer minimum saturation window (DOY 165..250)
const uint CLIMATE_FLAG_DRAINED = 8u; // bit 3: Stage-1 seasonal drained spin-up mode

// Dynamic two-layer 2 m state (32 B, std430 16 B aligned).
// Inter-pass handoff contract:
//   - Normal state (dyn_out after vertical pass, or dyn_in at minute start):
//       s0 = (snowWaterEquiv_m, soilWater_m, surfaceDepth_m, cumInfil_m)
//       s1 = (qx_E_m2ps, qz_S_m2ps, canopyStore_m, lossAccum_m)
//   - Live vertical -> surface routing handoff (when !isDrainedMode()):
//       After groundwater finishes reading dyn_in neighbors, watershed_2m_vertical.glsl writes
//       the signed interval water supply into `dyn_in[idx].s0.w` (the retired buffer):
//         > 0 : unponded/ponded surface supply to distribute evenly across hydraulic substeps
//         < 0 : already-infiltrated unponded supply (magnitude = -supply) that ReclassRebuildStage.AllocateCells
//               `activateSupplyIfPending` unwinds for remaining ticks if floodwater arrives mid-window.
//   - During groundwater passes, dyn_out temporarily stages `(soilWater, sepAccum, wRem, sepRem)` in s0/s1.
struct DynCell {
    vec4 s0;
    vec4 s1;
};

struct ClimateAccumCell {
    float sumGrowSat;
    float minSummerSat;
    float sumSnowFree;
    float sumStanding;
};

// Exact byte-for-byte mirror of C# `GpuVertParams` (144 B header -> 16 B aligned before weather_nodes[]).
layout(set = 0, binding = 3, std430) readonly buffer VertParamsBuf {
    uint  width;               // @0
    uint  height;              // @4
    float dx_m;                // @8   (2.0 m)
    float dt_sec;              // @12  (60 s canonical or seasonal forcing interval)
    float precip_rate_mps;     // @16  total precipitation rate (m/s)
    float temp_ref_c;          // @20  air temperature at ref_elev_asl_m (C)
    float ref_elev_asl_m;      // @24  reference elevation (m ASL)
    float solar_wm2;           // @28  direct normal irradiance (W/m^2) for uniform lab forcing
    vec4  sun_dir_wind;        // @32  xyz = sun direction, w = wind_mps
    vec4  hydro_consts_0;      // @48  x = vpd_kpa (lab), y = k_sat_vert_mps, z = k_sat_lat_mps, w = psi_f_m
    vec4  hydro_consts_1;      // @64  x = theta_e (0.412), y = s_fc (0.502427), z = s_wp (0.230583), w = lapse_c_per_m (0.0065)
    vec4  melt_consts;         // @80  x = hock_t_mps_per_c, y = hock_rad_mps_per_c_wm2, z = pt_alpha (1.26), w = rel_humidity_frac
    vec4  hood_consts;         // @96  x = hood_subl_base_mps_per_kpa, y = can_store_per_lai_m, z = hood_subl_wind_coeff, w = hood_subl_max_rate_mps
    vec4  weather_grid;        // @112 x = weather_grid_pitch_m (1458 m), y = origin_x_offset_m, z = origin_z_offset_m, w = weather_columns (0 = uniform lab forcing)
    float manning_n;           // @128 Jarrett/stream Manning roughness (0.045)
    float gravity_mps2;        // @132 standard gravity (9.80665 m/s^2)
    uint  climate_mode_flags;  // @136 CLIMATE_FLAG_* bitmask
    uint  in_basin_tile_count; // @140 active count in in_basin_tiles[] (16-byte header alignment before weather_nodes[])
    vec4  weather_nodes[];     // @144 2 vec4s per coarse weather lattice node
};

// Exact byte-for-byte mirror of C# `GpuGroundClock` (32 B, indirect dispatch header + groundwater clock).
layout(set = 0, binding = 10, std430) buffer GroundTime {
    uint  gxDispatch, gyDispatch, gzDispatch, peakBits;
    float secondsLeft, substep;
    uint  steps, invalid;
};

bool isDrainedMode() {
    return (climate_mode_flags & CLIMATE_FLAG_DRAINED) != 0u;
}

float mobileThickness(float soilWaterMeters, float soilCapMeters, float soilThickMeters) {
    float thetaE = hydro_consts_1.x;
    float sFc = hydro_consts_1.y;
    return min(soilThickMeters, max(0.0, soilWaterMeters - sFc * soilCapMeters) / (thetaE * (1.0 - sFc)));
}

void addStore(inout float store, inout float remainder, float deltaDepth) {
    precise float increment = deltaDepth + remainder;
    precise float sum = store + increment;
    precise float changed = sum - store;
    precise float error = (store - (sum - changed)) + (increment - changed);
    store = sum;
    remainder = error;
}

vec4 balanceSoilAndSeepage(vec4 waterState, float soilCapMeters, float deltaSoilMeters) {
    addStore(waterState.x, waterState.z, deltaSoilMeters);
    if (waterState.x > soilCapMeters || (waterState.x == soilCapMeters && waterState.z > 0.0)) {
        precise float excess = (waterState.x - soilCapMeters) + waterState.z;
        addStore(waterState.y, waterState.w, excess);
        waterState.x = soilCapMeters;
        waterState.z = 0.0;
    }
    return waterState;
}
