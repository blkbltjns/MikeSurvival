"""Record or replay camera profiles on an exclusively owned --visual-replay bridge."""
import argparse
import base64
import hashlib
import json
import math
import re
import struct
import time
from pathlib import Path

from warm_pair import Bridge, cleanup, expand, handle_cancellation


POSE = ("x", "y", "z", "yaw", "pitch", "fov")
HASHES = ("inputs", "terrain", "water", "snow", "light", "footprint")
CELL = re.compile(r"-?\d+_-?\d+")
CHUNK = 2 * 1024 * 1024
MAX_MESH = 16 * 1024 * 1024


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def read(path):
    def unique(items):
        obj = dict(items)
        require(len(items) == len(obj), f"Duplicate key in {path.name}")
        return obj

    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)


def save(path, obj):
    path.write_text(json.dumps(obj, indent=2, allow_nan=False) + "\n", encoding="utf-8")


def sha(data):
    return hashlib.sha256(data).hexdigest()


def check_jpeg(data, status, recorded):
    require(data.startswith(b"\xff\xd8") and data.endswith(b"\xff\xd9"), "Invalid JPEG")
    # Read the start-of-frame segment of a Godot JPEG, skipping metadata by length.
    offset = 2
    while offset + 4 <= len(data):
        marker, length = struct.unpack_from(">HH", data, offset)
        require(marker >> 8 == 0xff and 2 <= length <= len(data)-offset-4, "Invalid JPEG segment")
        if marker in (0xffc0, 0xffc1, 0xffc2):
            require(length >= 11, "Short JPEG frame header")
            height, width = struct.unpack_from(">HH", data, offset+5)
            gpu = status["viewport_width_px"], status["viewport_height_px"]
            expected = recorded["width"], recorded["height"]
            require((width, height) == gpu == expected, f"JPEG {(width, height)}, GPU {gpu}, expected {expected}")
            return width, height
        if marker == 0xffda:
            break
        offset += 2 + length
    raise RuntimeError("Missing JPEG frame header")


def numeric(value):
    return type(value) in (int, float) and math.isfinite(value)


def profiles(paths):
    combined = None
    for path in paths:
        p = read(path)
        require(set(p) == {"schema", "anchor", "expect", "poses"} and p["schema"] == 1, "Invalid profile schema")
        anchor, expect = p["anchor"], p["expect"]
        require(set(anchor) == {"x", "z"} and all(map(numeric, anchor.values())), "Invalid station")
        require({"width", "height"} <= set(expect) <=
                {"width", "height", "wet", "taa", "scale_3d", "assets_baked", "doy", "weather_regime"},
                "Invalid capture conditions")
        for k, v in expect.items():
            if k in ("wet", "taa", "assets_baked"):
                require(type(v) is bool, f"Expected boolean {k}")
            elif k == "weather_regime":
                require(isinstance(v, str) and v, "Invalid weather regime")
            else:
                require(numeric(v) and v > 0, f"Invalid {k}")
        require(isinstance(p["poses"], list) and p["poses"], "Supply a nonempty pose list")
        for pose in p["poses"]:
            require(set(pose) == set(POSE) and all(map(numeric, pose.values())), "Supply six finite pose values")
            require(abs(pose["yaw"]) <= 360 and abs(pose["pitch"]) <= 89 and 15 <= pose["fov"] <= 120,
                    "Out-of-range orientation or field of view")
            require(math.hypot(anchor["x"]-pose["x"], anchor["z"]-pose["z"]) <= 32, "View outside station")
        if combined is None:
            combined = p
        else:
            require(anchor == combined["anchor"] and expect == combined["expect"],
                    "Combined profiles require the same station and capture conditions")
            combined["poses"].extend(p["poses"])
    return combined


def variants(groups, project):
    for group in groups:
        values = {}
        for spec in group:
            name, _, file = spec.partition("=")
            require(file and name not in values, "Expected unique target=file or mesh:X_Z=file")
            path = Path(file).resolve()
            if name.startswith("mesh:"):
                require(CELL.fullmatch(name[5:]) and 0 < path.stat().st_size <= MAX_MESH, "Invalid mesh id or size")
                values[name] = path.read_bytes()
            else:
                require(re.fullmatch("[a-z0-9_]+", name) and name not in ("water", "hydrology_stream", "stream", "lake"),
                        "Use a canonical shader target")
                code = expand(path.read_text(encoding="utf-8-sig"), path.parent, project, {path})
                require(code.strip() and len(json.dumps(code)) < 4*1024*1024-256, "Empty or oversized shader")
                values[name] = code.encode()
        yield values


def mesh_hashes(meshes):
    result = {}
    for item in meshes:
        key, digest = item["id"], item["sha256"]
        require(CELL.fullmatch(key) and key not in result and re.fullmatch("[0-9a-f]{64}", digest),
                "Malformed mesh inventory")
        result[key] = digest
    return result


def conditions(status, env):
    require(not any(env[k] for k in ("drag_looking", "any_dragging", "season_jump_busy", "panel_visible")),
            "Close the pause menu and wait for input and season changes to finish")
    water = status["dyn_water"]
    require(not water["dirty_bed_cells"] and not water["rebuilt_blocks"], "Wait for bed and water updates")
    return {"width": status["viewport_width_px"], "height": status["viewport_height_px"],
            "doy": int(env["doy"]), "wet": bool(water["wet_blocks"]),
            "real_trees": env["real_trees"]["value"], "weather_override": env["weather_override"],
            **{k: status[k] for k in ("assets_baked", "taa", "scale_3d", "weather_regime", "window_mode",
                                      "loaded_cells", "staged_props", "water_present", "water_depth_m",
                                      "water_discharge_m3s", "water_section", "ice_thickness_m",
                                      "sun_elev_deg", "moon_elev_deg", "cloud_cover", "fog_density_per_m")}}


def fixed(state):
    require(state["held"] and state["paused"] and not state["avatar_visible"] and not state["hud_visible"],
            "Expected a frozen world with HUD and actor hidden")
    for key in HASHES:
        require(re.fullmatch("[0-9a-f]{64}", state[key + "_sha256"]), f"Missing {key} fingerprint")
    for key in ("width", "height", "elapsed_s", "pending_s", "hour", "doy", "water_revision"):
        require(numeric(state[key]), f"Missing {key}")
    require(state["engine_time_scale"] == 0 and numeric(state["real_trees_m"]), "Expected frozen engine and tree settings")
    require(len(state["water_motion"]) == 4 and all(map(numeric, state["water_motion"])), "Missing water phase")
    return {k: v for k, v in state.items() if k != "camera"}


def check_view(camera, pose):
    require(len(camera["basis"]) == 9 and all(map(numeric, camera["basis"])), "Missing camera basis")
    for key in POSE:
        diff = camera[key] - pose[key]
        if key == "yaw":
            diff = math.remainder(diff, 360)
        # Requested coordinates pass through Godot's single precision transform.
        require(abs(diff) <= 0.001, f"Camera {key} was not applied")


class Replay:
    def __init__(self, args):
        self.args = args
        self.bridge = Bridge(args.port, args.timeout, args.stderr)
        self.root = args.resume or args.out
        self.lease = self.root / ".lease.json"
        self.token = None
        self.snapshot = None
        self.captures = []
        self.sources = {}

    def post(self, route, **data):
        return self.bridge.call(route, dict(data, token=self.token))

    def shader(self, key):
        return self.bridge.call("shader/code?target=" + key)["code"].encode()

    def check(self, state):
        expected = fixed(self.snapshot["state"])
        actual = fixed(state)
        changes = sorted(k for k in expected.keys() | actual.keys() if expected.get(k) != actual.get(k))
        require(not changes, f"Scene changed while frozen: {changes}")
        self.bridge.check_log()

    def start(self, profile):
        if self.args.resume:
            lease = read(self.lease)
            require(lease["port"] == self.args.port, "Wrong port for this recording")
            self.snapshot = read(self.root / "snapshot.json")
            self.token = lease["token"]
            if self.args.release:
                return
            self.reset()
        else:
            result = self.bridge.call("visual/session", {"action": "begin", "ttl_s": self.args.ttl})
            self.token = result["token"]
            self.snapshot = {k: result[k] for k in ("original", "state", "meshes")}
            self.snapshot.update(schema=1, profile=profile, frames=self.args.frames)
            save(self.lease, {"port": self.args.port, "token": self.token})
        snap = self.snapshot
        status = self.bridge.call("status")
        env = self.bridge.call("env/sliders")["env"]
        observed = conditions(status, env)
        require(env["paused"], "Replay did not pause the world")
        require(snap["state"]["anchor"] == snap["profile"]["anchor"], "Wrong player station")
        require(observed == snap.setdefault("observed", observed), "Capture conditions changed")
        for k, v in snap["profile"]["expect"].items():
            require(observed[k] == v, f"Expected {k}={v}, got {observed[k]}")
        self.check(self.post("visual/state")["state"])
        self.targets = set(status["shader_targets"])
        self.meshes = mesh_hashes(snap["meshes"])
        require(self.meshes, "Missing resident terrain")
        if not self.args.resume:
            save(self.root / "snapshot.json", snap)
            (self.root / "meshes").mkdir()
            for key, expected in self.meshes.items():
                item = self.post("visual/mesh", action="get", id=key)
                data = base64.b64decode(item["data"], validate=True)
                require(item["id"] == key and item["sha256"] == expected == sha(data), "Original mesh hash mismatch")
                (self.root / "meshes" / (key + ".bin")).write_bytes(data)
            self.views = []
        else:
            self.views = read(self.root / "baseline.json")
            require(len(self.views) == len(snap["profile"]["poses"]), "Incomplete recorded views")

    def apply(self, group):
        edits = {}
        for name, data in group.items():
            digest = sha(data)
            if name.startswith("mesh:"):
                key = name[5:]
                original = self.meshes[key]
                source = self.root / "meshes" / (key + ".bin")
                require(sha(source.read_bytes()) == original, "Edited baseline mesh. Use a separate candidate file")
                require(digest != original, "Unchanged mesh. Use --verify for a control")
                for offset in range(0, len(data), CHUNK):
                    chunk = data[offset:offset+CHUNK]
                    end = offset + len(chunk)
                    final = end == len(data)
                    result = self.post("visual/mesh", action="apply", id=key, source_sha256=original,
                                       sha256=digest, offset=offset, final=final, data=base64.b64encode(chunk).decode())
                    require(result["id"] == key and result["received"] == end and result["applied"] == final,
                            "Mesh upload was not acknowledged")
                require(result["sha256"] == digest, "Mesh swap hash mismatch")
            else:
                if name not in self.sources:
                    self.sources[name] = self.shader(name)
                    (self.args.out / (name + ".original.gdshader")).write_bytes(self.sources[name])
                expanded_original = expand(
                    self.sources[name].decode(), self.args.project / "Shaders", self.args.project, set()
                ).encode()
                require(expanded_original != data, "Unchanged shader. Use --verify for a control")
                self.post("shader/code", target=name, code=data.decode())
                require(self.shader(name).replace(b"\r\n", b"\n") == data, f"Shader readback failed for {name}")
            edits[name] = digest
        return edits

    def capture(self, variant, edits):
        for i, pose in enumerate(self.snapshot["profile"]["poses"], 1):
            name = f"{variant:03d}-{i:02d}"
            path = self.args.out / (name + ".jpg")
            before = self.post("visual/pose", **pose)["state"]
            self.check(before)
            camera = before["camera"]
            check_view(camera, pose)
            baseline = self.views[i-1] if variant else None
            if baseline:
                require(camera == baseline["camera"], f"View {i} differs from baseline")
            start = time.monotonic()
            receipt = self.post("screenshot", path=path.as_posix(), frames=self.snapshot["frames"])
            after = self.post("visual/state")["state"]
            elapsed = time.monotonic()-start
            self.check(after)
            require(after["camera"] == camera, f"View {i} moved")
            image = path.read_bytes()
            width, height = check_jpeg(image, self.bridge.call("status"), self.snapshot["observed"])
            entry = dict(path=path.name, sha256=sha(image), variant=variant, pose=i, width=width, height=height)
            if baseline:
                entry["same_jpeg"] = entry["sha256"] == baseline["sha256"]
            else:
                self.views.append(dict(entry, camera=camera))
            save(path.with_suffix(".json"), dict(entry, before=before, after=after,
                 frames=self.snapshot["frames"], bridge_ms=receipt["elapsed_ms"], elapsed_s=elapsed, edits=edits))
            self.captures.append(entry)
            print(f"{name}  {elapsed:.3f}s", flush=True)
        if variant == 0:
            save(self.root / "baseline.json", self.views)

    def reset(self):
        result = self.post("visual/session", action="reset")
        require(result["restored"] and mesh_hashes(result["meshes"]) == mesh_hashes(self.snapshot["meshes"]),
                "Original mesh restoration failed")
        self.check(result["state"])
        for key, data in self.sources.items():
            require(self.shader(key) == data, f"Could not restore {key}")

    def end(self):
        with cleanup():
            result = self.post("visual/session", action="end")
            require(result["restored"] and not result["state"]["held"], "Could not release snapshot")
            self.lease.unlink(missing_ok=True)
            if self.snapshot:
                for key in ("camera", "anchor", "paused", "hud_visible", "avatar_visible", "engine_time_scale"):
                    require(result["state"][key] == self.snapshot["original"][key], f"Could not restore {key}")
                require(mesh_hashes(result["meshes"]) == mesh_hashes(self.snapshot["meshes"]), "Mesh restore failed")
            for key, data in self.sources.items():
                require(self.shader(key) == data, f"Could not restore {key}")
            self.bridge.check_log()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, required=True)
    parser.add_argument("--stderr", type=Path, required=True, help="Dedicated launch error log")
    parser.add_argument("--out", type=Path, help="New private results directory")
    parser.add_argument("--project", type=Path, default=Path(__file__).resolve().parents[3] / "godot")
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--scenario", type=Path, action="append", help="Station JSON, repeat for nearby views")
    source.add_argument("--resume", type=Path, help="Private directory of the active recording")
    parser.add_argument("--release", action="store_true", help="Only release the retained snapshot")
    parser.add_argument("--retain", action="store_true", help="Keep the session frozen between rounds")
    parser.add_argument("--verify", action="store_true", help="Repeat original views and compare camera and JPEG hashes")
    parser.add_argument("--variant", nargs="+", action="append", default=[], metavar="TARGET=FILE")
    parser.add_argument("--frames", type=int, help="Requested settling frames per shot, recorded once (default 12)")
    parser.add_argument("--ttl", type=int, default=180, help="Session idle expiry in seconds")
    parser.add_argument("--timeout", type=float, default=90, help="Per-request timeout in seconds")
    args = parser.parse_args()
    if not 1024 < args.port <= 65535 or not math.isfinite(args.timeout) or args.timeout <= 0:
        parser.error("Invalid port or timeout")
    if not 15 <= args.ttl <= 600:
        parser.error("Supply --ttl 15 through 600")
    if args.resume and args.frames is not None:
        parser.error("Frame count is part of the recording")
    if args.frames is None:
        args.frames = 12
    if not 1 <= args.frames <= 240:
        parser.error("Supply --frames 1 through 240")
    if args.release:
        if not args.resume or args.variant or args.verify or args.retain or args.out:
            parser.error("Release requires --resume without new captures")
    elif not args.out:
        parser.error("Supply --out for a new batch")
    if args.resume and not (args.variant or args.verify or args.release):
        parser.error("Choose --variant, --verify or --release for this recording")
    profile = profiles(args.scenario) if args.scenario else None
    groups = list(variants(args.variant, args.project))
    if args.out:
        args.out = args.out.resolve()
        args.out.mkdir(parents=True)
    start = time.monotonic()
    replay = Replay(args)
    retain = False
    try:
        replay.start(profile)
        if not args.release:
            for group in groups:
                for key in group:
                    require(key[5:] in replay.meshes if key.startswith("mesh:") else key in replay.targets,
                            f"Missing resource {key}")
            if not args.resume:
                replay.capture(0, {})
            else:
                save(args.out / "snapshot.json", replay.snapshot)
            if args.verify:
                replay.capture(1, {})
            for ordinal, group in enumerate(groups, 2 if args.verify else 1):
                edits = replay.apply(group)
                replay.capture(ordinal, edits)
                replay.reset()
            replay.bridge.check_log()
            retain = args.retain
    finally:
        if replay.token and not retain:
            replay.end()
    if not args.release:
        save(args.out / "result.json", dict(schema=1, retained=retain, captures=replay.captures,
             elapsed_s=time.monotonic()-start))
        print(f"{len(replay.captures)} captures in {time.monotonic()-start:.3f}s. Retained={retain}")
    else:
        print("Original scene restored")


if __name__ == "__main__":
    handle_cancellation()
    main()
