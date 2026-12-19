# Reversible live shader comparison

Set the pose once on a settled full-world bridge (`warm_pair.py` does not
support `--snow-bench`, whose `GET /status` omits `viewport_width_px`,
`dyn_water`, `frames_drawn`, and other telemetry fields). Record the launch
and pose. Keep the project and includes unchanged while testing scratch
candidates. Verify which material draws the relevant surface in the
[bridge reference](../live-godot-visual-tuning/bridge-api.md). Keep one
writer. Use [frozen replay](./visual-replay.md) on a private instance for
exact camera or input comparisons.

From the repository root run [warm_pair.py](./warm_pair.py) using the
active port, the redirected stderr log, a new output directory and the
candidate's full path. Substitute the active target for `terrain`.

```powershell
$pair = ".agents/skills/godot-visual-iteration-loop/warm_pair.py"
python -B $pair --port $port --out $round --stderr $errorLog --variant "terrain=$candidate"
if ($LASTEXITCODE) { throw "Inspect metadata, restoration and stderr" }
```

- Pass `--project` for a different active Godot directory. Supply several
  `target=file` arguments only for components of the same change.
  Use one name per resource. Repeat `--variant` for separate trials.
  Source assignment may precede pipeline compilation. `--frames` selects
  the number of rendered frames to settle. Captures await `FramePostDraw`.
- Read `*.pair.json` and JPEG sidecars. Check state before and after,
  including clock, light and motion drift. Changes in reported pose,
  weather regime, vegetation settings, published water or cross section
  invalidate the pair. Ordinary `GET /status` reports player X/Z and
  camera height. Camera X/Z, lens and animation phases need separate
  verification. Local water measurements need a visible patch check.
- For a private paused test, use the game's pause control, verify the
  view stays visible and supply `--paused`. Restore the pause state
  afterward. Only an unchanged paused batch can reuse a baseline.
  Shader `TIME` and some motion may still advance. `--samples N` gathers
  optional timing samples. Compare frame counts over elapsed time for
  comparable warm intervals, separate from loading and compilation.
- The helper saves originals, checks readback and restores expanded code
  even after request failures. The bridge inlines includes. A fresh launch
  restores the include links. Allow cleanup beyond the request timeout.
  If interrupted, discard the comparison and inspect stderr. Compare
  readback with saved sources. Reapply any missing `*.restore.gdshader`
  via `POST /shader/code` and verify before continuing.
- For geometry outside replay support, try a bounded private experiment
  only if you can preserve original mesh references. Cache each candidate,
  verify instance identity after streaming, await a draw, and restore
  originals in a cleanup path. Otherwise compare fresh launches.
