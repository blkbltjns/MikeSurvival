# AGENTS.md — src/MikeSurvival.GpuCompute/Shaders

- Route all shared structs and helper math through registered `// @<key>` directives in `Vulkan/EmbeddedShaders.cs` (never GLSL `#include` — `Silk.NET.Shaderc` runs without include callbacks and SPIR-V caching hashes expanded source).
- Share parameter-buffer layouts and common AMR/bed/vertical math via includes instead of duplicating helpers across kernels, keeping `std430` sizes, alignment, and tail padding 1:1 with C#.
- Never derive logical element counts from storage-buffer `.length()` (small buffers are padded to minimum storage-buffer size); always read explicit counts from parameter buffers.
- Gate physical regime cutoffs on timestep-invariant physical rates (not per-step depths), guard thin-film thermal/ice equations against `-Inf`/`NaN`, and preserve AMR T-junction and Kahan-compensated mass conservation across resolution boundaries.
- Keep atomic loops strictly bounded, avoid non-atomic pre-reads before atomic compare-and-swap claims, and keep shared-memory-heavy kernels standalone so lightweight passes avoid occupancy loss.
- Preserve test-contracted multi-pass shader seams (such as `stageb_materials.glsl` pass 1 creep and ping-pong active counters) and use consistent `X`/`Z` horizontal names and explicit unit suffixes in GLSL structs.
