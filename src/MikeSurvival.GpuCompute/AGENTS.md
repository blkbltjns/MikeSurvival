# AGENTS.md — src/MikeSurvival.GpuCompute

- Require Vulkan 1.1+ with multi-tier queue priorities, null-terminated UTF-8 extension strings, validated timestamp queries, and explicit indirect-draw and pre-readback transfer barriers.
- Track discrete VRAM commits accurately (distinguishing committed vs virtual sparse allocations with clean spillover and admission checks), zero-fill padded trailing bytes on small storage buffers, and validate transfer bounds against overflow and device limits.
- Guard every GPU mode toggle, buffer lease, command recording, and descriptor swap with exception-safe, non-allocating `try/finally` teardown; skip device disposal on hung-device timeout exits and never dispose managed wrappers from finalizers.
- Keep C#↔GLSL `std430` buffer layouts, alignments, and channel/pass constants single-sourced and bit-identical, without overloading unrelated fields into shared struct slots or raw bit-packed hacks.
- Keep solver work cleanly cancellable without tearing shared diagnostic properties or running heavy disk publication on the GPU thread, and reuse canonical `Model` geology/forcing helpers instead of duplicating math.
- Use consistent domain vocabulary across host and shaders: `SurfaceFlow` (never `SWE`) for shallow-water equations, `W0..W5` (never `L0..L5`) for adaptive water tiers, `Outlet` (never `Mouth`), `MiB` for binary megabytes, and `X`/`Z` (`TilesZ`/`tz`) for horizontal axes.
