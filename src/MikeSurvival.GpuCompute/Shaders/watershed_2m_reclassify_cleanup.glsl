#version 450
// Six-level (W0..W5) adaptive grid bank & window-end cleanup passes.
// Shares DescriptorSetReclassify (19 bindings); zero push constants.
// Phases (selected via #define CLEANUP_STAGE):
//   0 : CleanupOldBank           — post-TransferState: zero old dirCur[] bank and reset retired ParentClass to dry
//   1 : CleanupRetiredWindowEnd  — post-SyncToDyn: reset ParentClass to dry for every parent retired at window end

layout(local_size_x = 128, local_size_y = 1, local_size_z = 1) in;

// @watershed_amr_common

layout(set = 0, binding = 1, std430) readonly buffer SurfaceFlowParamsBuf { SurfaceFlowParams params; };
layout(set = 0, binding = 8, std430) buffer DirCurBuf                     { uint dirCur[]; };
layout(set = 0, binding = 12, std430) buffer ParentClassBuf               { ParentClass parentClass[]; };
layout(set = 0, binding = 15, std430) readonly buffer ReclassParentsBuf   { uint reclassParents[]; };
layout(set = 0, binding = 17, std430) readonly buffer ReclassControlBuf   { ReclassControl rctrl; };

void main() {
    uint idx = flatGlobalId1D();
    if (idx >= rctrl.parentCount) return;
    uint packedParent = reclassParents[idx];
    if (packedParent >= params.cell_count) return;

    uint dryState = packClassState(ADAPTIVE_DRY_LEVEL, 0u, 0u);
#if CLEANUP_STAGE == 0
    dirCur[packedParent] = 0u;
    if (classLevel(parentClass[packedParent].stateA) == ADAPTIVE_DRY_LEVEL) {
        parentClass[packedParent] = ParentClass(dryState, dryState, 0.0, 0.0);
    }
#else
    if (dirCur[packedParent] == 0u) {
        if (parentClass[packedParent].stateA != dryState || parentClass[packedParent].stateB != dryState) {
            parentClass[packedParent] = ParentClass(dryState, dryState, 0.0, 0.0);
        }
    }
#endif
}
