"""Compare shader sources at the current camera of one exclusive live bridge."""
import argparse
import hashlib
import json
import math
import re
import signal
import statistics
import time
from contextlib import contextmanager
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import HTTPRedirectHandler, ProxyHandler, Request, build_opener


class LocalOnly(HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


class Bridge:
    def __init__(self, port, timeout, stderr):
        self.base = f"http://127.0.0.1:{port}/"
        self.timeout = timeout
        self.stderr = stderr
        self.log_start = stderr.stat().st_size
        self.http = build_opener(ProxyHandler({}), LocalOnly())

    def call(self, route, body=None):
        data = None if body is None else json.dumps(body, allow_nan=False).encode()
        if data and len(data) > 4 * 1024 * 1024:
            raise ValueError(f"Oversized request for {route}")
        req = Request(self.base + route, data, {"Content-Type": "application/json"})
        try:
            with self.http.open(req, timeout=self.timeout) as response:
                result = json.load(response)
        except HTTPError as error:
            with error:
                detail = error.read(1024).decode(errors="replace")
            raise RuntimeError(f"{route} failed ({error.code}): {detail}") from error
        if result["ok"] is not True:
            raise RuntimeError(result.get("error", f"{route} failed"))
        return result

    def check_log(self):
        if self.stderr.stat().st_size != self.log_start:
            raise RuntimeError(f"Godot stderr changed. Inspect {self.stderr} from byte {self.log_start}.")


def handle_cancellation():
    def cancel(signum, frame):
        raise KeyboardInterrupt

    signal.signal(signal.SIGTERM, cancel)
    if hasattr(signal, "SIGBREAK"):
        signal.signal(signal.SIGBREAK, cancel)


@contextmanager
def cleanup():
    """Finish rollback before propagating an interrupt, even during readback."""
    interrupted = False
    handlers = {}

    def defer(signum, frame):
        nonlocal interrupted
        interrupted = True

    try:
        for sig in (signal.SIGINT, signal.SIGTERM, getattr(signal, "SIGBREAK", None)):
            if sig is not None:
                handlers[sig] = signal.signal(sig, defer)
        yield
    finally:
        for sig, handler in handlers.items():
            signal.signal(sig, handler)
    if interrupted:
        raise KeyboardInterrupt


def restore(changed, original, put, out):
    interrupted = False
    failures = []
    with cleanup():
        for key in reversed(changed):
            for attempt in range(2):
                try:
                    put(key, original[key])
                    break
                except (KeyboardInterrupt, OSError) as error:
                    interrupted |= isinstance(error, KeyboardInterrupt)
                    if attempt:
                        failures.append((key, repr(error)))
                except Exception as error:
                    failures.append((key, repr(error)))
                    break
    if failures:
        raise RuntimeError(f"Restore failed {failures}. Saved sources in {out}")
    if interrupted:
        raise KeyboardInterrupt


def digest(text):
    return hashlib.sha256(text.encode()).hexdigest()


def expand(code, base, project, seen):
    """Freeze includes before any swaps. Mirror LiveDevBridge's include-once rule."""
    lines = []
    for line in code.replace("\r\n", "\n").split("\n"):
        match = re.match(r'^\s*#include\s*"([^"]+)"', line)
        if not match:
            lines.append(line)
            continue
        name = match[1]
        path = (project / name[6:] if name.startswith("res://") else base / name).resolve()
        if path not in seen:
            seen.add(path)
            lines.append(expand(path.read_text(encoding="utf-8-sig"), path.parent, project, seen))
    return "\n".join(lines)


def state(status, env):
    # Compare what the bridge exposes. Engine TIME and sub-tick animation are not exposed.
    fixed = """x z camera_y_m yaw_deg pitch_deg window_mode window_width_px window_height_px
               viewport_width_px viewport_height_px scale_3d taa avatar_visible hud_visible
               assets_baked loaded_cells staged_props weather_regime water_present
               water_display_revision water_depth_m water_discharge_m3s ice_thickness_m water_section""".split()
    motion = """hour sun_elev_deg moon_elev_deg moon_yaw_deg moon_illum moon_flux cloud_cover
                fog_density_per_m precipitation_mm_h snow_fraction conv_cells water_live_step
                water_live_updates spindrift_extinction_per_m chinook_weight""".split()
    pose = {k: status[k] for k in fixed}
    pose.update({k: v for k, v in status["dyn_water"].items()
                 if k.endswith("_revision") or k in ("active_blocks", "wet_blocks")})
    pose.update(paused=env["paused"], day=int(env["doy"]), weather_override=env["weather_override"],
                panel_visible=env["panel_visible"], real_trees=env["real_trees"]["value"])
    return pose, {**{k: status[k] for k in motion}, "doy": env["doy"], "weather_hour": env["hour"]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", required=True, type=int)
    parser.add_argument("--out", type=Path, required=True, help="New directory, never overwritten")
    parser.add_argument("--stderr", type=Path, required=True, help="This bridge's redirected error log")
    parser.add_argument("--project", type=Path, default=Path(__file__).resolve().parents[3] / "godot")
    parser.add_argument("--variant", action="append", nargs="+", required=True, metavar="TARGET=FILE")
    parser.add_argument("--frames", type=int, default=12, help="Presented frames per capture (bridge default 12)")
    parser.add_argument("--samples", type=int, default=0, help="Additional status samples for timing")
    parser.add_argument("--paused", action="store_true", help="Require a paused, unchanged clock and light")
    parser.add_argument("--timeout", type=float, default=90, help="Per bridge request, in seconds")
    args = parser.parse_args()
    if not 1 <= args.port <= 65535 or not math.isfinite(args.timeout) or args.timeout <= 0:
        parser.error("Use a valid bridge port and a finite positive timeout.")
    if not 1 <= args.frames <= 240 or args.samples < 0:
        parser.error("Use the bridge frame range 1–240 and a nonnegative sample count.")
    out = args.out.resolve()
    out.mkdir(parents=True)
    start = time.monotonic()
    bridge = Bridge(args.port, args.timeout, args.stderr)
    call, check_log = bridge.call, bridge.check_log

    def source(key):
        return call("shader/code?target=" + key)["code"]

    def validate(key, code):
        # JSON defaults to ASCII. Check the bridge's 4 MiB request cap before any swap.
        if not code.strip() or len(json.dumps({"target": key, "code": code})) > 4 * 1024 * 1024:
            parser.error(f"Empty or oversized shader request for {key}")

    variants = []
    original = {}
    aliases = {"hydrology_water": "water", "hydrology_stream": "water", "stream": "water",
               "lake": "water", "clouds": "sky",
               "precip": "precipitation_3d", "precipitation": "precipitation_3d", "spindrift": "spindrift_3d"}
    retired_seam_targets = {"ground_seam", "ground_seam_back", "ground_seam_double"}
    for settings in args.variant:
        variant = {}
        for spec in settings:
            key, _, value = spec.partition("=")
            key = aliases.get(key, key)
            if key in retired_seam_targets:
                parser.error(
                    f"Target '{key}' was split into rock_seam, tree_bark_seam, deadwood_seam, "
                    "and deadwood_seam_double; specify the domain target explicitly."
                )
            if not re.fullmatch("[a-z0-9_]+", key) or not value or key in variant:
                parser.error(f"Expected one TARGET=FILE per target in this variant, got {spec}")
            path = Path(value).resolve()
            variant[key] = expand(path.read_text(encoding="utf-8-sig"), path.parent, args.project, {path})
            validate(key, variant[key])
            if key not in original:
                raw = source(key)
                (out / f"{key}.original.gdshader").write_bytes(raw.encode())
                original[key] = expand(raw, args.project / "Shaders", args.project, set())
                validate(key, original[key])
                (out / f"{key}.restore.gdshader").write_bytes(original[key].encode())
        variants.append(variant)

    def put(key, code):
        call("shader/code", {"target": key, "code": code})
        if source(key).replace("\r\n", "\n") != code:
            raise RuntimeError(f"Readback failed for {key}")

    def snapshot():
        env = call("env/sliders")["env"]
        status = call("status")
        if env["season_jump_busy"] or env["drag_looking"] or env["any_dragging"] or (args.paused and not env["paused"]):
            raise RuntimeError("Season jump, active drag or required pause missing")
        if not status["viewport_width_px"] or not status["viewport_height_px"]:
            raise RuntimeError("Bridge could not verify the render target dimensions")
        return status, env

    def capture(tag, shaders, before):
        path = out / f"{tag}.jpg"
        tick = time.monotonic()
        receipt = call("screenshot", {"path": path.as_posix(), "frames": args.frames})
        after = snapshot()
        elapsed = time.monotonic() - tick
        timing = []
        for _ in range(args.samples):
            s = call("status")
            timing.append([time.monotonic() - start, s["frames_drawn"], s["perf"]["frame_ms"]])
        summary = {"receipt": receipt, "before": before, "after": after, "elapsed_s": elapsed,
                   "frames": args.frames, "sources": {k: digest(v) for k, v in shaders.items()},
                   "timing_s_frame_ms": timing}
        if len(timing) > 1:
            summary["fps"] = (timing[-1][1] - timing[0][1]) / (timing[-1][0] - timing[0][0])
            summary["median_frame_ms"] = statistics.median(t[2] for t in timing)
        path.with_suffix(".json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
        frames = after[0]["frames_drawn"] - before[0]["frames_drawn"]
        if frames < args.frames or not path.stat().st_size:
            raise RuntimeError(f"Missing image or insufficient frame advance for {tag}")
        check_log()
        return state(*after)

    # The bridge owner holds camera, materials, meshes and launch settings constant.
    # Source hashes are fixed across the batch, with readback after every restoration.
    cached = None
    for index, variant in enumerate(variants, 1):
        before = snapshot()
        pose, light = state(*before)
        if not pose["paused"] or cached != (pose, light):
            baseline = f"{index:03d}a"
            end = capture(baseline, original, before)
            cached = end if end == (pose, light) else None
            if end[0] != pose or (pose["paused"] and cached is None):
                raise RuntimeError("Scene changed during baseline. Recheck the view before swapping.")
        else:
            end = cached
        tag = f"{index:03d}b"
        changed = []
        try:
            for key, code in variant.items():
                if code != original[key]:
                    changed.append(key)
                    put(key, code)
            ready = snapshot()
            trial = capture(tag, {**original, **variant}, ready)
        finally:
            restore(changed, original, put, out)
            check_log()
        checks = [end, state(*ready), trial]
        differences = sorted(k for k in pose if any(p[k] != pose[k] for p, _ in checks))
        moving = sorted(k for k in light if any(m[k] != light[k] for _, m in checks))
        result = {"a": baseline, "b": tag, "changed_scene": differences, "changed_conditions": moving,
                  "clock_delta_s": (trial[1]["hour"] - light["hour"]) * 3600,
                  "sun_delta_deg": trial[1]["sun_elev_deg"] - light["sun_elev_deg"]}
        (out / f"{tag}.pair.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
        print(json.dumps(result), flush=True)
        if differences or (pose["paused"] and moving):
            raise RuntimeError("Scene changed during comparison. Discard pair and recheck the view.")
    print(f"Expanded shader restorations verified. Elapsed {time.monotonic() - start:.3f} s. {out}")


if __name__ == "__main__":
    handle_cancellation()
    main()
