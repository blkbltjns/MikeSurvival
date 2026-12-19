# Repeatable visual captures

The [shell](shell-design.md) supports a private, local rendering experiment
on a fully loaded world. The operator starts one disposable window with
`--live-bridge <port> --visual-replay --profile-cache-dir <private directory>`.
Both `--visual-replay` and an explicit disposable rooted `--profile-cache-dir`
are required; without both flags, all `/visual/*` `POST` endpoints fail closed
with HTTP `403`. Hydrology capture profiles such as the
[creek profile](../.agents/skills/godot-visual-iteration-loop/creek.json) run
with the live 2 m watershed enabled. The camera may move within the resident
view while the player stays at the survey point. No teleport, weather override,
clock jump, footstep, placement change, or water edit belongs to replay. A fresh
ordinary launch verifies the integrated change.

## Snapshot and lifetime

The authoritative snapshot lives in the running renderer. It retains the
actual terrain, water, and snow resources including track state, atmosphere,
lighting, camera, UI visibility, and original shader and mesh references.
The bridge stops world and streaming updates during the experiment and
keeps drawing frames and serving the local capture API. Entry requires
settled support. Pending publications, incomplete uploads, active input,
or a missing required resource invalidate a comparison. Camera switches
use absolute projected world X/Z and the renderer's local vertical datum,
in meters. Yaw, pitch, and vertical field of view use degrees. The camera
and all submitted resources return to their original state on exit.

Entry stops the simulation clock and drains resident terrain and water
uploads for up to 75 seconds [D]. It checks the entire camera footprint at
native near LOD, the horizon, and the activity of actual background workers.
Three consecutive settled frames [D] permit entry. Background dispatch
resumes on release. A held instance with no active capture and no replay
commands for one second [D] lowers its frame limit to at most 5 FPS [D].
The next authenticated request and every release restore the caller's
original frame limit. This only limits idle draw submissions.

The bridge accepts these requests only on the opted-in developer instance:

- `POST /visual/session` begins a lease with `action=begin` and an idle
  timeout in seconds. The response supplies a token, state, and mesh
  inventory. The idle limit is 15–600 seconds [D], default 180 seconds [D].
  Expiry and explicit `action=end` release the snapshot and restore originals;
  `action=end` rejects with HTTP `409` while a capture is in flight.
  `action=reset` rebinds the original shaders and meshes inside the lease.
  Each subsequent replay request carries the lease token.
- `POST /visual/state` reports the frozen scene and current view.
  `POST /visual/pose` sets `x,y,z,yaw,pitch,fov` and returns the actual
  camera. Horizontal and vertical offsets are bounded to `±32 m` around the
  loaded player [D], yaw to `±360°`, pitch to `±89°`, and vertical FOV to
  `15–120°`. The camera has no effect on physical or streaming coverage.
- `POST /visual/mesh` exports a retained terrain surface by id with
  `action=get`. `action=apply` stages a proposed surface against the
  original SHA-256. The request includes the candidate hash, byte offset,
  base64 data, and final flag. Each decoded transfer block is at most 2 MiB [D].
  The bridge verifies and binds the complete candidate only after the
  last transfer block. `action=restore` releases the trial and rebinds originals.
  These local visual resources never feed back into terrain or water physics.
  A surface payload is at most 16 MiB [D]. Eleven little-endian sections contain
  ten per-vertex arrays (positions, normals, tangents, colors, both UVs, and
  four custom channels) followed by per-triangle index triplets. A signed
  32-bit integer byte count (`>= 1`) prefixes each section. Components per row
  are `3, 3, 4, 4, 2, 2, 4, 4, 4, 4` for the ten vertex sections (32-bit
  floats) and `3` per triangle for the final 32-bit signed indices. Validation
  requires `3–120,000` vertices, at most `720,000` indices, finite floats with
  magnitude `<= 10,000,000`, and vertex positions inside the original surface
  AABB grown by `1 m` [D].
- The `/shader/code` and `/screenshot` routes provide material trials and
  frame-settled captures. During an active replay lease, `POST /shader/code`
  requires pre-expanded inline shader source and rejects file `path` loads and
  `#include` directives. The client checks shader source readback and the hash
  of each submitted mesh. Unexpected responses, new stderr output, or missing
  images fail the run.

## Capture protocol

A JSON profile specifies a fixed survey station, required rendering
conditions, and ordered camera poses. Several profiles at one station
share a single retained scene. Distant stations use separate sessions.
The [visual iteration skill](../.agents/skills/godot-visual-iteration-loop/SKILL.md)
captures each view once at baseline. It then binds one variant at a time
and repeats all views before restoring that variant. A variant can change
one or more shader sources and terrain surfaces. A second capture of the
unmodified views measures temporal or renderer noise. The client requests
the same number of settling frames for every capture. It does not count
presented frames. Each JPEG must match the GPU viewport dimensions
reported by the bridge and the recording's required dimensions.

The client checks camera transform, lens, world clocks, water phase and
revision, tree settings, and visibility before and after each capture.
The terrain, water, snow, footprint, and light hashes identify the baseline
sampled on lease entry. The bridge returns those saved hashes throughout
the lease. Reset checks original mesh references and source text. On explicit
release the bridge measures the original scene inputs again before the world
advances and compares the digests. Trial hashes identify the submitted edits.
Render history and engine-driven animation can vary even at fixed world time.
Matching state and matching JPEG bytes are reported independently.

The recording persists the ordered views, selected launch settings, original
mesh arrays, source and resource hashes, capture metadata, and images.
Only an active lease can reuse retained render resources. A later launch
must establish the same recorded inputs before any cross-run claim.
Expired or mismatched leases fail closed. Normal moving-time captures
remain available separately and disclose drift. Each new review image
goes to a separate blind reviewer with a neutral filename, independent
of the ongoing experiment. Sensitive session data stays private.
