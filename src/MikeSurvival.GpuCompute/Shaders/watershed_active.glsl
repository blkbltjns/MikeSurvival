// One 64-byte std430 record per committed wet slot. Keep the solver,
// sediment handoff and both in-flight viewing paths on the same stride.
struct ActiveSurface {
    vec2 soil;
    uint depth[8];
    vec2 soilState;
    vec2 hydroState;
    vec2 slope;
};
