# AGENTS.md — godot/DevAndReplay

- Enforce strict separation between read-only (`GET`) and mutating (`POST`) routes in `LiveDevBridge` (verified two-way by `GodotShellContractTests`), gating visual-replay endpoints when disabled and rejecting session close while captures are in flight.
- Validate request endpoints, JSON payloads, and inputs before mutating state or refreshing leases, parsing request JSON once per call with clear plain-English HTTP error messages.
- Keep `LiveDevBridgeSecurity.cs` 100% free of `using Godot;` and resolve ancestor symlinks/junctions recursively on every path check, rejecting UNC paths, NTFS alternate data streams (`:`), drive-relative paths, `.git`, and secret files.
- Keep wire-pinned JSON keys and endpoint semantics strictly synchronized with `.agents/skills/live-godot-visual-tuning/bridge-api.md`, `visual_replay.py`, and `warm_pair.py`.
- Keep replay, snow-bench, and verification modes self-contained: dispose temporary meshes/handles cleanly, avoid leaking debug overrides across runs, and keep scene-attached check scripts compilable in Release builds.
