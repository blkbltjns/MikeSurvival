# AGENTS.md — tools

- Preserve `tools/visual_qa_workflow.py` as a self-contained Antigravity `run_workflow` script using top-level `await` and host-injected workflow primitives (`WORKSPACES`, `args`, `log`, `phase`, `agent`, `parallel`) — never convert it to standalone `asyncio.run` CLI Python or import local modules inside it.
- Isolate per-shot cache directories in capture workflows, enforce subprocess timeouts and non-zero exit checks, and validate CLI flags against the target binary.
- Centralize shared glTF, geometry, UV, and normal-welding helpers in `tools/_mesh_common.py` anchored to `REPO_ROOT` so generator scripts run cleanly from any working directory.
- Require explicit staging output directories in asset generators — reject writing directly into `godot/assets/`.
- Guard degenerate geometry, near-zero cross products, singular matrices, duplicate seam vertices, and zero denominators cleanly; validate script inputs with explicit `ValueError` (never `assert`) and keep CLI output in plain English.
- Keep workspaces clean of `__pycache__` and temporary build/capture artifacts.
