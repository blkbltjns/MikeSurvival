# Visible desktop launch

Use the requested visible window if already open. Check
`GET http://127.0.0.1:19876/status` or the user's chosen port.
Confirm the actual viewport and active scene with the bridge owner.
For a new session check [resources and build](../godot-visual-iteration-loop/launch.md#check-resources-and-build)
before launch. Use a visible desktop session and a free port.
A hidden agent shell may play audio with no visible window. If a visible
launch is unavailable, give the user this desktop PowerShell command with
the desired starting view substituted and wait until they can see it.

```powershell
& "E:\dev\tools\godot-4.7.2\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe" --path "E:\dev\MikeSurvival\godot" --windowed --resolution 1600x900 -- --live-bridge 19876 --no-llm --start-x 7.2 --start-z 0.7 --yaw -110 --hour 8
```

Use the [bridge reference](./bridge-api.md) for live changes. Inspect
surface update counts and actual draws. Keep original values and asset
paths for rollback. Limit local rebuilds with `rebuild_radius`. Staged
props are inspection aids only. Identify them individually and remove
them by ID. Preserve the user's other props and camera settings.

Communicate through one thread so the user sees a single update per
meaningful change. Compare the same pose before and after. If the user
moves or changes lighting, treat their live feedback as a fresh
observation. The visible session may hold the project's DLL open.
