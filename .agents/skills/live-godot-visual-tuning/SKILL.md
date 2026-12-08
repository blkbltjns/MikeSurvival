---
name: live-godot-visual-tuning
description: >-
  Run an interactive, live-visible Godot 4.7 visual tuning session over the
  localhost dev bridge (`--live-bridge`) where a strong (`inherit`) subagent
  hot-reloads shaders, swaps assets/textures, adjusts placement parameters,
  stages props, and iterates directly with the user watching on screen before
  backporting winning changes to C#. Use when the user wants to visually tune
  biomes, shaders, lighting, foliage, rocks, water, or 3D assets live in Godot.
---

# Live Godot Visual Tuning

Iterate on 3D biomes, shaders, materials, assets, and placement live in a single
visible Godot window over `http://127.0.0.1:19876/` while the user watches and
steers the tuning subagent directly.

## 1. Have the User Launch the Visible Godot Window

Do **not** launch Godot from the agent shell when the user wants to watch:
processes spawned from Windows `run_command` inherit a hidden window flag
(`MainWindowHandle = 0`), playing audio invisibly. Give the user this one-line
command to open a visible desktop window on the starting biome (adjust
`--start-x`, `--start-z`, `--yaw`, `--hour` as needed):

```powershell
& "E:\dev\tools\godot-4.7.2\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe" --path "e:\dev\MikeSurvival\godot" --resolution 1600x900 -- --live-bridge 19876 --no-llm --start-x 7.2 --start-z 0.7 --yaw -110 --hour 8
```

Wait until the user confirms the window is loaded and visible before spawning
the subagent.

## 2. Hand Off to One `inherit` Subagent (Direct User Collaboration)

Spawn **one** `self` subagent with `Model: "inherit"` (never `flash` for visual
judgment) so the user can chat with it directly in its own thread while watching
Godot:

- **Never** launch, kill, or `/quit` the user's Godot window.
- **No mid-run parent chatter:** Do not send progress updates back to the parent
  via `send_message` during iteration — the user chats directly with the
  subagent, and keeping the parent quiet avoids duplicate tokens.
- **Parent role:** Stand by quietly while the user collaborates with the
  subagent; only step in if the user messages the parent directly or asks to
  rebuild/test after closing Godot.

## 3. Live Iteration Loop (Subagent Procedure)

Work **one biome or visual problem at a time**:

1. **Calibrate against real photos first:** Read the relevant reference photos
   in `references/colorado/` and notes in `references/colorado/analysis_*.md`
   via `read_file`.
2. **Verify connection & capture baseline:** Call `GET /status` and
   `POST /screenshot` (`frames: 8–15`), then inspect the render directly with
   `read_file` side-by-side against the reference photos. Never tune blind.
3. **Iterate live in small visible steps:**
   - Use `/shader/code` and `/shader/set` for instant next-frame GLSL and
     uniform edits (`terrain`, `water`, `ground_seam_back`, `ground_seam_double`).
   - Use `/asset/material` for live `StandardMaterial3D` / `ShaderMaterial`
     overrides across an asset slot.
   - Use `/asset/swap` (including freshly sculpted Blender `.glb` exports) and
     `/terrain/texture` for runtime mesh and terrain-layer swaps.
   - Use `/tuning/set` (`rebuild_radius: 1` or `2`) to adjust placement
     parameters live with fast local chunk rebuilds (~1–5 s instead of a full
     restart).
   - Use `/prop/spawn`, `/prop/move`, `/prop/list`, and `/prop/clear` to stage
     test props directly in front of the camera and read back exact
     terrain-relative offsets (`y_offset_m`, `scale`, `rotation_deg`).
4. **Pause for user feedback & lighting/movement checks:** After each meaningful
   pass, summarize what changed in 2–4 concise bullets and ask the user how it
   looks on screen. Check both low raking light (`hour: 8`) and direct midday
   sun (`hour: 12`–`13`), and invite the user to walk around new 3D assets to
   catch winding, scale, or grounding artifacts.

Full endpoint payloads, biome coordinates, asset slots, and `PlacementTuning`
keys live in [bridge-api.md](./references/bridge-api.md).

## 4. Backport, Cleanup & Verification

Once the user locks in the live result:

1. **Save final assets** (if any `.glb` or texture was generated/swapped in temp)
   into `godot/assets/` and remove any temporary Blender work folders
   (`E:\dev\tools\blender_work\`).
2. **Backport all verified live changes** into `godot/WildernessAssets.cs`
   (GLSL shaders, material defaults, texture bindings) and
   `godot/TerrainStreamer3D.cs` (`PlacementTuning` defaults and placement rules).
   Keep `godot/*.cs` free of nullable `?` reference annotations and verify C# and
   GLSL brace balance.
3. **Clean up temp files:** Remove all temporary screenshots created in `%TEMP%`
   and clear any staged test props (`/prop/clear`).
4. **Build & test after Godot closes:** Windows locks
   `godot/.godot/mono/temp/bin/Debug/MikeSurvival.Godot.dll` while the live
   window is open. Do not run `dotnet build` until the user closes Godot (or
   asks to close it), then verify:
   - `dotnet build MikeSurvival.slnx --no-restore` (`0 Warning(s), 0 Error(s)`)
   - `dotnet test tests/MikeSurvival.Model.Tests --no-build` (all passing)
