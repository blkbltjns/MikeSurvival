#version 450
// One display record per parent. Keep the solver's native word order.
layout(local_size_x=8,local_size_y=8) in;
// @watershed_amr_common
layout(push_constant) uniform Window { int width; int height; int x0; int z0; uint routing; };
layout(binding=0,std430) readonly buffer Dynamic { uint state[]; };
layout(binding=1,std430) readonly buffer Bed { uint bed[]; };
layout(binding=2,std430) buffer Display { uint result[]; };
#define PAGE_WIDTH width
#define PAGE_BINDING 3
// @watershed_pages
layout(binding=4,std430) readonly buffer CellsBuf { Cell cells[]; };
layout(binding=5,std430) readonly buffer DirBuf { uint dir[]; };
layout(binding=6,std430) readonly buffer ParentWorkBuf { ParentWork parentWork[]; };
layout(binding=7,std430) readonly buffer ControlBuf { AmrControl ctrl; };
void main() {
    if (gl_GlobalInvocationID.xy == uvec2(0))
        result[74u * gl_NumWorkGroups.x * gl_NumWorkGroups.y * 64u] = ctrl.activeParents;
    ivec2 cell = ivec2(x0, z0) + ivec2(gl_GlobalInvocationID.xy);
    // The host also checks window and ownership before accessing a record.
    if (cell.x < 0 || cell.y < 0 || cell.x >= width || cell.y >= height) return;
    uint n = storageCount, i = P(uint(cell.y * width + cell.x));
    if (i == 0xffffffffu) return;
    uint dst = 74u * (gl_GlobalInvocationID.y * gl_NumWorkGroups.x * 8u + gl_GlobalInvocationID.x);
    for (uint j = 0u; j < 8u; j++) result[dst + j] = state[8u * i + j];
    result[dst + 8u] = bed[i];
    result[dst + 9u] = bed[n + i];
    uint rock = bed[2u * n + i];
    for (uint j = 0u; j < 16u; j++)
        result[dst + 10u + j] = rock == 0u ? 0u : bed[3u * n + 1u + 16u * (rock - 1u) + j];
    uint entry = dir[i];
    if (entry == 0u) {
        for (uint j = 0u; j < 48u; j++) result[dst + 26u + j] = 0u;
        return;
    }
    uint lvl = dirLevel(entry);
    uint base = dirBase(entry);
    float meanH = 0.0;
    if (lvl == 0u) {
        precise float vol = 0.0, carry = 0.0;
        for (uint k = 0u; k < 16u; k++) {
            Cell c = cells[base + k];
            float hk = c.geom.y;
            precise float inc = hk - carry;
            precise float upd = vol + inc;
            carry = (upd - vol) - inc;
            vol = upd;
            result[dst + 26u + k] = floatBitsToUint(hk);
            result[dst + 42u + k] = c.flux.x;
            result[dst + 58u + k] = c.flux.y;
        }
        meanH = vol * 0.0625;
    } else if (lvl == 1u) {
        float h0 = cells[base].geom.y;
        float h1 = cells[base + 1u].geom.y;
        float h2 = cells[base + 2u].geom.y;
        float h3 = cells[base + 3u].geom.y;
        meanH = 0.25 * ((h0 + h1) + (h2 + h3));
        for (uint k = 0u; k < 16u; k++) {
            uint q = ((k >> 2u) & 2u) | ((k & 3u) >> 1u);
            Cell c = cells[base + q];
            result[dst + 26u + k] = floatBitsToUint(c.geom.y);
            result[dst + 42u + k] = c.flux.x;
            result[dst + 58u + k] = c.flux.y;
        }
    } else {
        Cell c = cells[base];
        meanH = c.geom.y;
        uint hBits = floatBitsToUint(meanH);
        for (uint k = 0u; k < 16u; k++) {
            result[dst + 26u + k] = hBits;
            result[dst + 42u + k] = c.flux.x;
            result[dst + 58u + k] = c.flux.y;
        }
    }
    if (routing != 0u) {
        ParentWork pw = parentWork[i];
        result[dst + 1u] = floatBitsToUint(pw.soil.x);
        result[dst + 2u] = floatBitsToUint(meanH);
        result[dst + 3u] = floatBitsToUint(pw.soil.y);
        vec2 q = vec2(0.0);
        for (uint k = 0u; k < 4u; k++) {
            q.x += uintBitsToFloat(result[dst + 26u + 19u + 4u * k]);
            q.y += uintBitsToFloat(result[dst + 26u + 44u + k]);
        }
        result[dst + 4u] = floatBitsToUint(meanH > 0.0 ? q.x * 0.25 : 0.0);
        result[dst + 5u] = floatBitsToUint(meanH > 0.0 ? q.y * 0.25 : 0.0);
    }
}
