# Replaying a resident scene

Use [visual_replay.py](./visual_replay.py) on one disposable Godot instance.
The [design](../../../design/visual-replay.md) describes the retained resources
and terrain file format. For a physical change, run the [recorded creek
check](./recorded-creek.md) before a full watershed regeneration.

## Record

Follow the skill's build, memory, unique port and hidden window instructions.
For the [creek](./creek.json), use a real watershed in a dedicated cache,
1280×720 and the following game arguments after the Godot separator.

```text
--live-bridge <port> --visual-replay --profile-cache-dir <private-cache> --no-llm --no-play-assets --start-x -5340 --start-z 3384 --yaw 0 --hour 7.5 --doy 121
```

Wait for completed loading, idle terrain uploads and wet blocks. From the
repository root, use the redirected stderr file and new private directories.

```powershell
$skill = ".agents/skills/godot-visual-iteration-loop"
$client = @("-B", "$skill/visual_replay.py", "--port", "$port", "--stderr", "$errorLog")
python @client --scenario "$skill/creek.json" --out "$record" --frames 24 --verify --retain --ttl 600
if ($LASTEXITCODE) { throw "Inspect stderr, session state and readiness" }
```

The four poses are measured world camera positions. Add
`--scenario "$skill/creek-woods.json"` in the same call to include two
outlooks from this station. Custom profiles have the same JSON shape.
Use projected X/Z and camera Y above the local render datum in metres,
then yaw, pitch and vertical FOV in degrees. All views stay within 32 m
of the player horizontally and vertically. The player stays put.
Each distant site needs its own session and resource budget.

`--verify` repeats every baseline pose without edits. Each shot checks
the camera, lens, clocks and water phase before and after capture. The
JPEG dimensions must match the current GPU viewport and the recording.
`--frames` requests settling time in frames. The client does not measure
the number presented. JPEG hash equality is recorded separately. Inspect
temporal noise before attributing differences to a change.

`snapshot.json` stores the baseline scene hashes, view settings and mesh
inventory. The hashes in each state response identify this initial sample.
The live scene resides in this process.
`--retain` keeps it available for the next command. The private
`.lease.json` is a local credential. Never share it with a reviewer.

## Edit and replay

Edit a copy of a recorded `meshes/<id>.bin` or a shader in scratch. Preserve
the originals. Use a canonical registered target and the exact mesh id from
the inventory. The two trials below use one shader alone, then that shader
and a single surface together.

```powershell
python @client --resume "$record" --out "$round" --retain --variant "terrain=$shader" --variant "terrain=$shader" "mesh:${id}=$mesh"
if ($LASTEXITCODE) { throw "Discard the round and check restoration" }
python @client --resume "$record" --release
if ($LASTEXITCODE) { throw "Verify that the private session released" }
```

The runner restores the original resources after each trial. Omit
`--retain` on the last batch to release automatically. Successful
`result.json` files list only their own captures for the
[blind review queue](./review_queue.py). Continue the next controlled
experiment while reviewers inspect independent images.

On failure, check stderr and the release response. The bridge restores on
idle expiry (15–600 seconds, 180 by default). After expiry or restart,
record a fresh baseline. A saved manifest alone cannot reconstruct an
expired in-memory world. Verify the chosen fix in an ordinary launch.
