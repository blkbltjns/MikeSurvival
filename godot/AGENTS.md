# AGENTS.md — godot

- Keep all simulation physics in `src/MikeSurvival.Model` and keep the Godot shell thin; keep pure math, security, and spatial-distribution helpers (`Core/GodotMath.cs`, `DevAndReplay/LiveDevBridgeSecurity.cs`, `Terrain/FarRingSpatialDistribution.cs`) 100% free of `using Godot;` so they compile-link directly into `MikeSurvival.Model.Tests`.
- Never keep static mutable Godot asset registries; dispose all RIDs, textures, meshes, materials, and `RenderingDevice` objects deterministically in `_ExitTree()`/`IDisposable`, detaching and disposing `MultiMesh` before its underlying `Mesh`, and resetting global shader uniforms on exit.
- Guard async and shutdown lifecycles: mark shutdown flags `volatile`, check `IsInstanceValid` on scene handles, observe faulted background tasks, and keep large shell orchestrators decomposed into focused partial files or collaborators.
- Gate gameplay input, survival stepping, and redundant GPU uploads cleanly on pause, live sleep state, watershed readiness, and long async world jumps while keeping main-thread diagnostics and bridge polling responsive.
- Enforce Godot 4 right-handed clockwise outward winding on all procedurally generated terrain, water, snow, rock, and deadwood meshes.
- Keep scene-attached debug and verification scripts compilable in Release builds by guarding debug behavior inside methods rather than conditionally removing the script class.
