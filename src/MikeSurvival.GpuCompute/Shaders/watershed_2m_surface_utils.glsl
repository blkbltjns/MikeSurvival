#version 450
// Non-hydraulic utility passes sharing DescriptorSetSurfaceFlow (19 bindings) with watershed_2m_surface_flow.glsl.
// Phases (selected via #define SURFACE_UTIL_PHASE):
//   0 : WaveClockPrep (1-thread GPU clock / dyadic wave refinement + bedload epoch/indirect prep)
//   1 : OutletCredit  (credits Outlet.volumeM3 into dyn_curr[].lossAccum via @loss_ledger on binding 2)
//   2 : SyncToDyn     (syncFlags=0: write BufDyn[curr] & tile_active; syncFlags=1: race-free dry retirement)

#if SURFACE_UTIL_PHASE == 0
layout(local_size_x = 1, local_size_y = 1, local_size_z = 1) in;
#else
layout(local_size_x = 128, local_size_y = 1, local_size_z = 1) in;
#endif

// @watershed_amr_common
// @watershed_terrain

struct DynCell {
    vec4 s0; // x=snowWaterEquiv_m, y=soilWater_m, z=surfaceDepth_m, w=cumInfil_m
    vec4 s1; // x=qx_E_m2ps, y=qz_S_m2ps, z=canopyStore_m, w=lossAccum_m
};

layout(set = 0, binding = 1, std430) buffer DynCurrBuf                    { DynCell dyn_curr[]; };
#if SURFACE_UTIL_PHASE == 1
#define LOSS_BINDING 2
// @loss_ledger
#endif
layout(set = 0, binding = 3, std430) buffer SurfaceFlowParamsBuf          { SurfaceFlowParams params; };
#define PAGE_WIDTH params.width
#define PAGE_BINDING 4
// @watershed_pages
layout(set = 0, binding = 5, std430) readonly buffer OutletsBuf           { Outlet outlets[]; };
layout(set = 0, binding = 7, std430) readonly buffer BedBuf               { uint bedWords[]; };
layout(set = 0, binding = 8, std430) readonly buffer CellsBuf             { Cell cells[]; };
layout(set = 0, binding = 9, std430) buffer DirBuf                        { uint dir[]; };
layout(set = 0, binding = 11, std430) buffer ParentWorkBuf                { ParentWork parentWork[]; };
layout(set = 0, binding = 12, std430) buffer ControlBuf                   { AdaptiveControl ctrl; };
layout(set = 0, binding = 16, std430) buffer TileFlagsBuf                 { uint tile_active[]; };
layout(set = 0, binding = 17, std430) readonly buffer ReclassParentsBuf   { uint reclassParents[]; };
layout(set = 0, binding = 18, std430) readonly buffer ReclassControlBuf   { ReclassControl rctrl; };

layout(push_constant) uniform SurfaceUtilPush {
    uint tickIndex; // host substep counter within current exchange window (Phase 0)
    uint syncFlags; // Phase 2: bit 0 = retire dry pass
};

// ============================================================================
// PHASE 0: 1-thread GPU clock / wave-refinement check + bedload indirect reset
// ============================================================================
#if SURFACE_UTIL_PHASE == 0
void main() {
    ctrl.bedEpoch += 1u;
    ctrl.bedDonorCount = 0u;
    ctrl.bedGatherCount = 0u;
    ctrl.bedRequests = 0u;
    ctrl.bedSlotsUsed = bedWords[3u * storageCount];
    uint donorWgY = max(1u, (((params.cell_count + 7u) / 8u) + 65534u) / 65535u);
    uint gatherWgY = max(1u, (((params.cell_count + 127u) / 128u) + 65534u) / 65535u);
    ctrl.bedDonorDisp = uvec4(0u, donorWgY, 1u, 0u);
    ctrl.bedGatherDisp = uvec4(0u, gatherWgY, 1u, 0u);

    if (ctrl.newPeak != 0u) {
        atomicMax(ctrl.deepestBits, ctrl.newPeak);
        ctrl.newPeak = 0u;
    }

    if (ctrl.deepestBits != 0u) {
        float depth = uintBitsToFloat(ctrl.deepestBits);
        if (isnan(depth) || isinf(depth)) {
            ctrl.ticks = 0xffffffffu;
            return;
        }
        float interval = params.nominal_dt_sec;
        uint denominator = params.nominal_ticks;
        float subcellWidthM = 0.25 * params.dx_m;
        while (2.0 * params.gravity_mps2 * depth * interval * interval >= subcellWidthM * subcellWidthM) {
            if (denominator > 0x3fffffffu) {
                denominator = 0xffffffffu;
                break;
            }
            interval *= 0.5;
            denominator *= 2u;
        }
        if (denominator > ctrl.ticks && ctrl.ticks > 0u) {
            uint factor = denominator / ctrl.ticks;
            ctrl.tickOffset += (tickIndex + ctrl.tickOffset) * (factor - 1u);
            ctrl.ticks = denominator;
            params.dt_sec = interval;
        }
    }
}
#endif

// ============================================================================
// PHASE 1: Outlet volume credit into BufDyn[curr].lossAccum
// ============================================================================
#if SURFACE_UTIL_PHASE == 1
void main() {
    uint f = flatGlobalId1D();
    if (f < uint(outlets.length()) && outlets[f].volumeM3 > 0.0) {
        uint packedParent = packedParentIndex(outlets[f].logicalCellIdx);
        if (packedParent != UNMAPPED_PARENT_IDX) {
            dyn_curr[packedParent].s1.w = accumulateLoss(
                packedParent,
                dyn_curr[packedParent].s1.w,
                outlets[f].volumeM3 / (params.dx_m * params.dx_m));
        }
    }
}
#endif

// ============================================================================
// PHASE 2: SyncToDyn (syncFlags=0: write BufDyn[curr] & tile_active;
//                     syncFlags=1: race-free dry retirement in dir[])
// ============================================================================
#if SURFACE_UTIL_PHASE == 2

#define AMR_PREFIX amr_
#define AMR_WIDTH params.width
#define AMR_HEIGHT params.height
#define AMR_DIR_BUF dir
#define AMR_CELLS_BUF cells
#define AMR_INCLUDE_PARENT_SUMMARY
// @watershed_amr_access

void main() {
    if (gl_WorkGroupID == uvec3(0u) && gl_LocalInvocationID.x == 0u && (syncFlags & 1u) == 0u) {
        ctrl.activeParents = 0u;
    }
    uint idx = flatGlobalId1D();
    if (idx >= rctrl.parentCount) return;
    uint packedParent = reclassParents[idx];
    if (packedParent >= params.cell_count) return;
    if ((terrainFlags(packedParent) & TERRAIN_FLAG_IN_BASIN) == 0u) return;

    uint entry = dir[packedParent];
    if (entry == 0u) return;

    if ((syncFlags & 1u) != 0u) {
        if (parentWork[packedParent].supplyAndDepth.y <= 0.0) {
            dir[packedParent] = 0u;
        } else {
            atomicAdd(ctrl.activeParents, 1u);
        }
        return;
    }

    uint px, pz;
    packedParentXZ(packedParent, px, pz);

    float meanDepthMeters;
    vec2 parentFluxM2ps;
    amr_summarizeParent(entry, int(px), int(pz), meanDepthMeters, parentFluxM2ps);

    ParentWork pw = parentWork[packedParent];
    dyn_curr[packedParent].s0.y = pw.soilWaterAndInfil.x;
    dyn_curr[packedParent].s0.z = meanDepthMeters;
    dyn_curr[packedParent].s0.w = pw.soilWaterAndInfil.y;
    dyn_curr[packedParent].s1.x = meanDepthMeters > 0.0 ? parentFluxM2ps.x : 0.0;
    dyn_curr[packedParent].s1.y = meanDepthMeters > 0.0 ? parentFluxM2ps.y : 0.0;
    parentWork[packedParent].supplyAndDepth.y = meanDepthMeters;

    if (meanDepthMeters > 0.0) {
        uint tilesX = (params.width + 15u) >> 4u;
        atomicOr(tile_active[(pz >> 4u) * tilesX + (px >> 4u)], 1u);
    }
}
#endif
