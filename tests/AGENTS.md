# AGENTS.md — tests

- Never test private copy-pasted clones of production logic: invoke real production types directly or compile-link `using Godot;`-free shell helpers (`GodotMath`, `LiveDevBridgeSecurity`, `FarRingSpatialDistribution`) into `MikeSurvival.Model.Tests`.
- Never weaken assertions, add fake pass-through mocks, or silence warnings to make a test pass.
- Tag every test class touching Vulkan GPU resources with `[Collection("VulkanGpu")]` (never tag pure-CPU classes).
- Reuse cached Stage B terrain setups and dynamic basin/contour discovery instead of hardcoding fragile seed-specific coordinates, counts, or multi-kilometer brute-force searches.
- Consolidate shared test fixtures and stubs in `Support/` without hidden spatial offsets or vacuous fakes, and keep GPU test channel/layout constants aligned 1:1 with GLSL.
- Give every test a truthful plain-English name describing the physical invariant it actually verifies (place paper citations in comments — never author surnames, issue numbers, or misleading scenario names).
- Maintain authoritative contract gates: `ContractGateTests` (strict `Model` units across members, IL locals, and compiler-generated types, `[Unit]` ownership, `SaveCodec.Box` sole `.ToSerializedNumber()` site) and `GodotShellContractTests` (two-way bridge routes, path sandboxing, shader include graph, and headless linked-C# tests).
