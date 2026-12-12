#version 450

// Sparse 16x16 Active-Tile 2D Surface Water SWE Kernel (DispatchIndirect {activeTileCount, 1, 1}).
// Uses UnifiedWatershedPhysicsParams / UnifiedUpstreamEntryInflow from src/MikeSurvival.Model/UnifiedWatershedSolver.cs:
//  - Bates et al. (2010) inertial Manning-damped gravity-wave flux + Audusse hydrostatic reconstruction
//  - Exact lake-at-rest C-property & dry-pond/hollow rim filling
//  - Re-infiltration into dry downslope regolith (bounded Green-Ampt)
//  - Upstream tributary Q_in(t) entry injection & pour-point mouth outflow recording!

layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;

struct StaticCell {
    float elev;
    float regolith;
    uint packedNormShadeDrift;
    uint packedBioFlags;
};

struct DynCell {
    vec4 s0; // x=swe_m, y=soilWater_m, z=surfaceDepth_m, w=cumInfil_m
    vec4 s1; // x=qx_E_m2ps, y=qz_S_m2ps, z=canopyStore_m, w=lossAccum_m
};

struct EntryInflow {
    uint cell_idx;
    float add_depth_m;
    uint pad0;
    uint pad1;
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

layout(set = 0, binding = 3, std430) readonly buffer TileListBuf {
    uint tile_list[];
};

layout(set = 0, binding = 4, std430) buffer TileFlagsBuf {
    uint tile_active[];
};

layout(set = 0, binding = 5, std430) readonly buffer SweParamsBuf {
    uint width;
    uint height;
    float dx;               // 2.0 m
    float dt_sec;           // 0.25 s canonical
    float manning_n;        // bed Manning roughness
    float k_sat_vert_mps;   // Green-Ampt re-infiltration K_sat
    float psi_f_m;          // Green-Ampt suction head
    float gravity;          // 9.80665 m/s^2
    float theta_e;          // 0.412
    uint entry_count;       // number of active upstream tributary entry injections (<= 32)
    uint pour_cell_idx;     // canonical pour-point cell index for mouth outflow recording
    uint substeps_per_pass; // 2 = fused 20x20 temporal tile (cuts dispatches & VRAM traffic in half!), 1 = single substep
};

layout(set = 0, binding = 6, std430) readonly buffer EntryInflowBuf {
    EntryInflow entries[];
};

// Fixed-point scaled mouth outflow accumulator (1 unit = 1e-6 m^3) for exact lock-free atomic summation!
layout(set = 0, binding = 7, std430) buffer MouthOutflowBuf {
    uint mouth_outflow_micro_m3;
    uint pad_m0;
    uint pad_m1;
    uint pad_m2;
};

shared uint s_tile_wet;
shared uint s_any_in_wet;
shared float s_pour_loss; // single pour-point cell outlet loss accumulator (4 B instead of 1.6 KB array!)
// Compact 22x22 shared tile cache (16.5 KB/workgroup -> higher SM occupancy on Ada/Ampere!):
// s_reg_fl encodes: < 0.0 => out-of-basin/OOB; >= 100.0 => outlet (reg = val - 100.0); [0..100) => normal in-basin regolith.
shared float s_elev[484];
shared float s_reg_fl[484];
shared float s_h[484];
shared float s_qx[484];
shared float s_qz[484];
shared float s_sw[400]; // only needed for 20x20 inner ring
shared float s_ci[400];

// Post-substep-1 intermediate state for the 20x20 inner ring (400 cells); substep 2 writes back to s_h/s_qx/s_qz!
shared float s_h2[400];
shared float s_qx2[400];
shared float s_qz2[400];

float compute_face_flux_vals(float rfL, float rfR, float zL, float zR, float hL, float hR, float q_old) {
    if (rfL < 0.0 || rfR < 0.0) {
        return 0.0;
    }
    if (hL <= 1e-6 && hR <= 1e-6) {
        return 0.0;
    }

    // Difference zL - zR first to eliminate FP32 catastrophic cancellation at 2,400-4,400 m ASL!
    float dz = zL - zR;
    float h_flow = (dz >= 0.0)
        ? max(max(hL, hR - dz), 0.0)
        : max(max(hR, hL + dz), 0.0);
    if (h_flow <= 1e-6) {
        return 0.0;
    }

    float slope = (dz + (hL - hR)) / dx;
    float hf = max(h_flow, 0.002);
    float h_pow = hf * hf * exp2(0.33333334 * log2(hf));
    float fric_denom = 1.0 + gravity * dt_sec * manning_n * manning_n * abs(q_old) / h_pow;
    float q_new = (q_old + gravity * h_flow * dt_sec * slope) / fric_denom;

    float max_vel = 0.70 * sqrt(gravity * h_flow);
    float q_vel_cap = h_flow * min(max_vel, 6.0);
    q_new = clamp(q_new, -q_vel_cap, q_vel_cap);

    float max_out_L = 0.22 * (dx / dt_sec) * hL;
    float max_out_R = 0.22 * (dx / dt_sec) * hR;
    if (dz + hL <= 1e-6 && q_new > 0.0) q_new = 0.0;
    if (-dz + hR <= 1e-6 && q_new < 0.0) q_new = 0.0;
    return clamp(q_new, -max_out_R, max_out_L);
}

void main() {
    uint lid = gl_LocalInvocationIndex;
    if (lid == 0u) {
        s_tile_wet = 0u;
        s_any_in_wet = 0u;
        s_pour_loss = 0.0;
    }

    uint packed_tile = tile_list[gl_WorkGroupID.x];
    uint tx = packed_tile & 0xFFFFu;
    uint ty = packed_tile >> 16u;
    int w = int(width);
    int h = int(height);
    uint tiles_x = (width + 15u) >> 4u;
    int baseX = int(tx * 16u) - 3;
    int baseY = int(ty * 16u) - 3;

    uint lx = gl_LocalInvocationID.x;
    uint ly = gl_LocalInvocationID.y;
    uint gx = tx * 16u + lx;
    uint gy = ty * 16u + ly;
    bool inBounds = (gx < width && gy < height);
    int idxCore = inBounds ? (int(gy) * w + int(gx)) : 0;
    int sIdxCore = int(ly + 3u) * 22 + int(lx + 3u);
    int kCore = int(ly + 2u) * 20 + int(lx + 2u);

    // 0a. Coalesced single load of the 16x16 core into local registers dcCore + shared memory (zero duplicate dyn_in read!)
    DynCell dcCore;
    dcCore.s0 = vec4(0.0);
    dcCore.s1 = vec4(0.0);
    if (inBounds) {
        StaticCell sc_c = statics[idxCore];
        dcCore = dyn_in[idxCore];
        uint fl = (sc_c.packedBioFlags >> 24u) & 0xFFu;
        s_elev[sIdxCore] = sc_c.elev;
        if ((fl & 1u) != 0u) {
            s_reg_fl[sIdxCore] = sc_c.regolith + (((fl & 2u) != 0u) ? 100.0 : 0.0);
            float hh = dcCore.s0.z;
            float qx_c = dcCore.s1.x;
            float qz_c = dcCore.s1.y;
            s_h[sIdxCore] = hh;
            s_qx[sIdxCore] = qx_c;
            s_qz[sIdxCore] = qz_c;
            s_sw[kCore] = dcCore.s0.y;
            s_ci[kCore] = dcCore.s0.w;
            if (hh > 1e-6 || abs(qx_c) > 1e-6 || abs(qz_c) > 1e-6) {
                atomicOr(s_any_in_wet, 1u);
            }
        } else {
            s_reg_fl[sIdxCore] = -1.0;
            s_h[sIdxCore] = 0.0;
            s_qx[sIdxCore] = 0.0;
            s_qz[sIdxCore] = 0.0;
            s_sw[kCore] = 0.0;
            s_ci[kCore] = 0.0;
        }
    } else {
        s_elev[sIdxCore] = 0.0;
        s_reg_fl[sIdxCore] = -1.0;
        s_h[sIdxCore] = 0.0;
        s_qx[sIdxCore] = 0.0;
        s_qz[sIdxCore] = 0.0;
        s_sw[kCore] = 0.0;
        s_ci[kCore] = 0.0;
    }

    // 0b. 228 threads load the 3-cell border halo around the 16x16 core (22x22 - 16x16 = 228 cells -> 1 load/thread!)
    if (lid < 228u) {
        int sx, sy;
        if (lid < 66u) {
            sy = int(lid / 22u);
            sx = int(lid % 22u);
        } else if (lid < 132u) {
            uint k = lid - 66u;
            sy = 19 + int(k / 22u);
            sx = int(k % 22u);
        } else if (lid < 180u) {
            uint k = lid - 132u;
            sy = 3 + int(k / 3u);
            sx = int(k % 3u);
        } else {
            uint k = lid - 180u;
            sy = 3 + int(k / 3u);
            sx = 19 + int(k % 3u);
        }
        int sIdx = sy * 22 + sx;
        bool inInner20 = (sx >= 1 && sx <= 20 && sy >= 1 && sy <= 20);
        int kInner = inInner20 ? ((sy - 1) * 20 + (sx - 1)) : 0;
        int gx_s = baseX + sx;
        int gy_s = baseY + sy;
        if (gx_s >= 0 && gy_s >= 0 && gx_s < w && gy_s < h) {
            int gidx = gy_s * w + gx_s;
            StaticCell sc_s = statics[gidx];
            uint fl = (sc_s.packedBioFlags >> 24u) & 0xFFu;
            s_elev[sIdx] = sc_s.elev;
            uint ntx = uint(gx_s) >> 4u;
            uint nty = uint(gy_s) >> 4u;
            if ((fl & 1u) != 0u) {
                s_reg_fl[sIdx] = sc_s.regolith + (((fl & 2u) != 0u) ? 100.0 : 0.0);
                if ((tile_active[nty * tiles_x + ntx] & 3u) != 0u) {
                    DynCell dc_s = dyn_in[gidx];
                    float hh = dc_s.s0.z;
                    float qx_s = dc_s.s1.x;
                    float qz_s = dc_s.s1.y;
                    s_h[sIdx] = hh;
                    s_qx[sIdx] = qx_s;
                    s_qz[sIdx] = qz_s;
                    if (inInner20) {
                        s_sw[kInner] = dc_s.s0.y;
                        s_ci[kInner] = dc_s.s0.w;
                    }
                    if (hh > 1e-6 || abs(qx_s) > 1e-6 || abs(qz_s) > 1e-6) {
                        atomicOr(s_any_in_wet, 1u);
                    }
                } else {
                    s_h[sIdx] = 0.0;
                    s_qx[sIdx] = 0.0;
                    s_qz[sIdx] = 0.0;
                    if (inInner20) {
                        s_sw[kInner] = 0.0;
                        s_ci[kInner] = 0.0;
                    }
                }
            } else {
                s_reg_fl[sIdx] = -1.0;
                s_h[sIdx] = 0.0;
                s_qx[sIdx] = 0.0;
                s_qz[sIdx] = 0.0;
                if (inInner20) {
                    s_sw[kInner] = 0.0;
                    s_ci[kInner] = 0.0;
                }
            }
        } else {
            s_elev[sIdx] = 0.0;
            s_reg_fl[sIdx] = -1.0;
            s_h[sIdx] = 0.0;
            s_qx[sIdx] = 0.0;
            s_qz[sIdx] = 0.0;
            if (inInner20) {
                s_sw[kInner] = 0.0;
                s_ci[kInner] = 0.0;
            }
        }
    }
    barrier();

    bool activeWork = (s_any_in_wet != 0u || entry_count > 0u);
    uint ec = min(entry_count, 32u);
    uint subSteps = substeps_per_pass & 0xFFu;
    bool writeDryHalo = (substeps_per_pass & 256u) != 0u;

    // 1. Substep 1 across 20x20 inner ring (400 cells) -> s_h2, s_qx2, s_qz2 (and updates s_sw, s_ci)
    if (activeWork) {
        for (uint k = lid; k < 400u; k += 256u) {
            int ix20 = int(k % 20u);
            int iy20 = int(k / 20u);
            int sIdx = (iy20 + 1) * 22 + (ix20 + 1);
            float rf = s_reg_fl[sIdx];
            if (rf < 0.0) {
                s_h2[k] = 0.0;
                s_qx2[k] = 0.0;
                s_qz2[k] = 0.0;
            } else {
                float hC = s_h[sIdx];
                float hE = s_h[sIdx + 1];
                float hW = s_h[sIdx - 1];
                float hS = s_h[sIdx + 22];
                float hN = s_h[sIdx - 22];
                if (hC <= 1e-6 && hE <= 1e-6 && hW <= 1e-6 && hS <= 1e-6 && hN <= 1e-6 && ec == 0u) {
                    s_h2[k] = 0.0;
                    s_qx2[k] = 0.0;
                    s_qz2[k] = 0.0;
                    continue;
                }
                float zC = s_elev[sIdx];
                float qE = compute_face_flux_vals(rf, s_reg_fl[sIdx + 1], zC, s_elev[sIdx + 1], hC, hE, s_qx[sIdx]);
                float qW = compute_face_flux_vals(s_reg_fl[sIdx - 1], rf, s_elev[sIdx - 1], zC, hW, hC, s_qx[sIdx - 1]);
                float qS = compute_face_flux_vals(rf, s_reg_fl[sIdx + 22], zC, s_elev[sIdx + 22], hC, hS, s_qz[sIdx]);
                float qN = compute_face_flux_vals(s_reg_fl[sIdx - 22], rf, s_elev[sIdx - 22], zC, hN, hC, s_qz[sIdx - 22]);

                float surf_h = max(hC + ((qW - qE) + (qN - qS)) * (dt_sec / dx), 0.0);

                if (ec > 0u) {
                    int gx20 = baseX + ix20 + 1;
                    int gy20 = baseY + iy20 + 1;
                    uint uidx20 = uint(gy20 * w + gx20);
                    for (uint e = 0u; e < ec; e++) {
                        if (entries[e].cell_idx == uidx20) {
                            surf_h += entries[e].add_depth_m;
                        }
                    }
                }

                bool isOutlet = (rf >= 100.0);
                float reg = isOutlet ? (rf - 100.0) : rf;
                float soil_w = s_sw[k];
                float cum_inf = s_ci[k];
                float soil_cap = reg * theta_e;
                if (soil_cap > 1e-5 && surf_h > 1e-6 && soil_w < soil_cap && k_sat_vert_mps > 0.0) {
                    float deficit_theta = max(theta_e * (1.0 - soil_w / soil_cap), 0.02);
                    float f_cap_mps = k_sat_vert_mps * (1.0 + (psi_f_m * deficit_theta) / max(cum_inf, 0.005));
                    float inf_m = min(surf_h, min(soil_cap - soil_w, f_cap_mps * dt_sec));
                    surf_h -= inf_m;
                    soil_w += inf_m;
                    cum_inf += inf_m;
                }

                if (isOutlet && surf_h > 1e-6) {
                    float q_out = surf_h * sqrt(gravity * surf_h) * 0.65;
                    float drain_m = min(surf_h, q_out * (dt_sec / dx));
                    surf_h -= drain_m;
                    if (ix20 >= 2 && ix20 <= 17 && iy20 >= 2 && iy20 <= 17) {
                        s_pour_loss += drain_m;
                        uint micro_m3 = uint(max(drain_m * dx * dx * 1000000.0, 0.0));
                        if (micro_m3 > 0u) {
                            atomicAdd(mouth_outflow_micro_m3, micro_m3);
                        }
                    }
                }

                s_h2[k] = surf_h;
                s_qx2[k] = qE;
                s_qz2[k] = qS;
                s_sw[k] = soil_w;
                s_ci[k] = cum_inf;
            }
        }
    }
    barrier();

    // 2. Substep 2 across 18x18 inner ring (324 cells) -> writes back to s_h, s_qx, s_qz (reused cleanly!)
    if (activeWork && subSteps >= 2u) {
        for (uint m = lid; m < 324u; m += 256u) {
            int ix18 = int(m % 18u);
            int iy18 = int(m / 18u);
            int k = (iy18 + 1) * 20 + (ix18 + 1);
            int sIdx = (iy18 + 2) * 22 + (ix18 + 2);
            float rf = s_reg_fl[sIdx];
            if (rf < 0.0) {
                s_h[sIdx] = 0.0;
                s_qx[sIdx] = 0.0;
                s_qz[sIdx] = 0.0;
            } else {
                float hC = s_h2[k];
                float hE = s_h2[k + 1];
                float hW = s_h2[k - 1];
                float hS = s_h2[k + 20];
                float hN = s_h2[k - 20];
                if (hC <= 1e-6 && hE <= 1e-6 && hW <= 1e-6 && hS <= 1e-6 && hN <= 1e-6 && ec == 0u) {
                    s_h[sIdx] = 0.0;
                    s_qx[sIdx] = 0.0;
                    s_qz[sIdx] = 0.0;
                    continue;
                }
                float zC = s_elev[sIdx];
                float qE = compute_face_flux_vals(rf, s_reg_fl[sIdx + 1], zC, s_elev[sIdx + 1], hC, hE, s_qx2[k]);
                float qW = compute_face_flux_vals(s_reg_fl[sIdx - 1], rf, s_elev[sIdx - 1], zC, hW, hC, s_qx2[k - 1]);
                float qS = compute_face_flux_vals(rf, s_reg_fl[sIdx + 22], zC, s_elev[sIdx + 22], hC, hS, s_qz2[k]);
                float qN = compute_face_flux_vals(s_reg_fl[sIdx - 22], rf, s_elev[sIdx - 22], zC, hN, hC, s_qz2[k - 20]);

                float surf_h = max(hC + ((qW - qE) + (qN - qS)) * (dt_sec / dx), 0.0);

                if (ec > 0u) {
                    int gx18 = baseX + ix18 + 2;
                    int gy18 = baseY + iy18 + 2;
                    uint uidx18 = uint(gy18 * w + gx18);
                    for (uint e = 0u; e < ec; e++) {
                        if (entries[e].cell_idx == uidx18) {
                            surf_h += entries[e].add_depth_m;
                        }
                    }
                }

                bool isOutlet = (rf >= 100.0);
                float reg = isOutlet ? (rf - 100.0) : rf;
                float soil_w = s_sw[k];
                float cum_inf = s_ci[k];
                float soil_cap = reg * theta_e;
                if (soil_cap > 1e-5 && surf_h > 1e-6 && soil_w < soil_cap && k_sat_vert_mps > 0.0) {
                    float deficit_theta = max(theta_e * (1.0 - soil_w / soil_cap), 0.02);
                    float f_cap_mps = k_sat_vert_mps * (1.0 + (psi_f_m * deficit_theta) / max(cum_inf, 0.005));
                    float inf_m = min(surf_h, min(soil_cap - soil_w, f_cap_mps * dt_sec));
                    surf_h -= inf_m;
                    soil_w += inf_m;
                    cum_inf += inf_m;
                }

                if (isOutlet && surf_h > 1e-6) {
                    float q_out = surf_h * sqrt(gravity * surf_h) * 0.65;
                    float drain_m = min(surf_h, q_out * (dt_sec / dx));
                    surf_h -= drain_m;
                    if (ix18 >= 1 && ix18 <= 16 && iy18 >= 1 && iy18 <= 16) {
                        s_pour_loss += drain_m;
                        uint micro_m3 = uint(max(drain_m * dx * dx * 1000000.0, 0.0));
                        if (micro_m3 > 0u) {
                            atomicAdd(mouth_outflow_micro_m3, micro_m3);
                        }
                    }
                }

                s_h[sIdx] = surf_h;
                s_qx[sIdx] = qE;
                s_qz[sIdx] = qS;
                s_sw[k] = soil_w;
                s_ci[k] = cum_inf;
            }
        }
    }
    barrier();

    // 3. Substep 3 (if subSteps >= 3) + single coalesced global write for core 16x16 tile
    if (inBounds) {
        float rf = s_reg_fl[sIdxCore];
        if (!activeWork || rf < 0.0) {
            if (writeDryHalo) {
                dyn_out[idxCore] = dcCore;
            }
        } else {
            bool isOutlet = (rf >= 100.0);
            float reg = isOutlet ? (rf - 100.0) : rf;
            float soil_w = s_sw[kCore];
            float cum_inf = s_ci[kCore];
            float loss_acc = dcCore.s1.w + (isOutlet ? s_pour_loss : 0.0);
            float surf_h, qE, qS;

            if (subSteps >= 3u) {
                float hC = s_h[sIdxCore];
                float hE = s_h[sIdxCore + 1];
                float hW = s_h[sIdxCore - 1];
                float hS = s_h[sIdxCore + 22];
                float hN = s_h[sIdxCore - 22];
                if (hC <= 1e-6 && hE <= 1e-6 && hW <= 1e-6 && hS <= 1e-6 && hN <= 1e-6 && ec == 0u) {
                    surf_h = 0.0;
                    qE = 0.0;
                    qS = 0.0;
                } else {
                float zC = s_elev[sIdxCore];
                qE = compute_face_flux_vals(rf, s_reg_fl[sIdxCore + 1], zC, s_elev[sIdxCore + 1], hC, hE, s_qx[sIdxCore]);
                float qW = compute_face_flux_vals(s_reg_fl[sIdxCore - 1], rf, s_elev[sIdxCore - 1], zC, hW, hC, s_qx[sIdxCore - 1]);
                qS = compute_face_flux_vals(rf, s_reg_fl[sIdxCore + 22], zC, s_elev[sIdxCore + 22], hC, hS, s_qz[sIdxCore]);
                float qN = compute_face_flux_vals(s_reg_fl[sIdxCore - 22], rf, s_elev[sIdxCore - 22], zC, hN, hC, s_qz[sIdxCore - 22]);

                surf_h = max(hC + ((qW - qE) + (qN - qS)) * (dt_sec / dx), 0.0);

                if (ec > 0u) {
                    uint uidx = uint(idxCore);
                    for (uint e = 0u; e < ec; e++) {
                        if (entries[e].cell_idx == uidx) {
                            surf_h += entries[e].add_depth_m;
                        }
                    }
                }

                float soil_cap = reg * theta_e;
                if (soil_cap > 1e-5 && surf_h > 1e-6 && soil_w < soil_cap && k_sat_vert_mps > 0.0) {
                    float deficit_theta = max(theta_e * (1.0 - soil_w / soil_cap), 0.02);
                    float f_cap_mps = k_sat_vert_mps * (1.0 + (psi_f_m * deficit_theta) / max(cum_inf, 0.005));
                    float inf_m = min(surf_h, min(soil_cap - soil_w, f_cap_mps * dt_sec));
                    surf_h -= inf_m;
                    soil_w += inf_m;
                    cum_inf += inf_m;
                }

                if (isOutlet && surf_h > 1e-6) {
                    float q_out = surf_h * sqrt(gravity * surf_h) * 0.65;
                    float drain_m = min(surf_h, q_out * (dt_sec / dx));
                    surf_h -= drain_m;
                    loss_acc += drain_m;
                    uint micro_m3 = uint(max(drain_m * dx * dx * 1000000.0, 0.0));
                    if (micro_m3 > 0u) {
                        atomicAdd(mouth_outflow_micro_m3, micro_m3);
                    }
                }
                }
            } else if (subSteps == 2u) {
                surf_h = s_h[sIdxCore];
                qE = s_qx[sIdxCore];
                qS = s_qz[sIdxCore];
            } else {
                surf_h = s_h2[kCore];
                qE = s_qx2[kCore];
                qS = s_qz2[kCore];
            }

            DynCell outc;
            outc.s0 = vec4(dcCore.s0.x, soil_w, surf_h, cum_inf);
            outc.s1 = vec4(qE, qS, dcCore.s1.z, loss_acc);
            dyn_out[idxCore] = outc;

            if (surf_h > 1e-4 || abs(qE) > 1e-5 || abs(qS) > 1e-5) {
                atomicOr(s_tile_wet, 1u);
            }
        }
    }
    barrier();

    if (lid == 0u && s_tile_wet != 0u) {
        atomicOr(tile_active[ty * tiles_x + tx], 1u);
    }
}
