"""Shared glTF, mesh-topology, collar-UV2, and orthographic-projection helpers for tools/."""

import copy
from dataclasses import dataclass
import io
import json
import math
from pathlib import Path
import struct

import numpy as np
from PIL import Image
from scipy.sparse import coo_matrix, csgraph

REPO_ROOT = Path(__file__).resolve().parent.parent
ASSETS = REPO_ROOT / "godot" / "assets"
MODELS = ASSETS / "models"

# Collar UV2 packing shared with godot/Shaders/deadwood_seam_common.gdshaderinc
# and godot/Shaders/tree_bark_seam.gdshader
# (ring = floor((UV2.x + 1.0) / 4.0); weight = 1 - smoothstep(1, 7, ring)).
COLLAR_U_MIN = -1.0
COLLAR_U_MAX = 3.0
COLLAR_U_STRIDE = 4.0
COLLAR_MAX_SECTION = 6
COLLAR_ZERO_WEIGHT_SECTION = 6  # Encodes ring = 7 -> zero parent blend weight.
TWIG_COLLAR_SECTION_STRIDE = 2  # Four twig loft rings map k = 0..3 to sections 0, 2, 4, 6.
PATCH_RANK_HASH_MULT = 2654435761  # Shared with WildernessAssets.LodAndDecimation.cs.


def norm(vec):
    return np.linalg.norm(vec, axis=-1)


def unit(vec):
    return vec / np.maximum(1e-10, norm(vec))[..., None]


def require_staging_output_dir(parser, output_path):
    """Resolve an output path and reject targets inside godot/assets."""
    dest = Path(output_path).resolve()
    if dest.is_relative_to(ASSETS.resolve()):
        parser.error("Choose a staging location outside godot/assets")
    return dest


def pack_collar_uv2(parent_uv, section_index):
    """Pack parent UV coordinates and integer collar section 0..6 into TEXCOORD_1."""
    if not (isinstance(section_index, (int, np.integer)) and 0 <= section_index <= COLLAR_MAX_SECTION):
        raise ValueError(f"Collar section index must be in 0..{COLLAR_MAX_SECTION}, got {section_index}")
    packed = np.array(parent_uv, dtype=float, copy=True)
    if np.any((packed[..., 0] < COLLAR_U_MIN) | (packed[..., 0] >= COLLAR_U_MAX)):
        raise ValueError(f"Parent collar U must stay in [{COLLAR_U_MIN}, {COLLAR_U_MAX}) before packing")
    packed[..., 0] += COLLAR_U_STRIDE * (1 + int(section_index))
    return packed


def unpack_collar_uv2(uv2):
    """Decode TEXCOORD_1 into (parent_uv, ring_index) matching deadwood_seam_common.gdshaderinc and tree_bark_seam.gdshader."""
    arr = np.array(uv2, dtype=float, copy=True)
    ring = np.floor((arr[..., 0] + 1.0) / COLLAR_U_STRIDE)
    arr[..., 0] -= COLLAR_U_STRIDE * ring
    return arr, ring


class MeshBuilder:
    """Mutable vertex/UV/triangle accumulator with optional per-vertex UV2 storage."""

    def __init__(self, positions_m=None, uvs=None, faces=None, uv2=None):
        self.positions_m = [] if positions_m is None else list(positions_m)
        self.uvs = [] if uvs is None else list(uvs)
        self.faces = [] if faces is None else list(faces)
        self.uv2 = {} if uv2 is None else uv2

    def add_vertex(self, pos_m, uv, uv2=None):
        idx = len(self.positions_m)
        self.positions_m.append(pos_m)
        self.uvs.append(uv)
        if uv2 is not None:
            self.uv2[idx] = uv2
        return idx

    def bridge(self, ring_a, ring_b):
        bridge_rings(ring_a, ring_b, self.faces)


def refine_ring(ring_m):
    """Four-point cubic subdivision of a closed ring, retaining every original vertex."""
    mid = 0.5625 * (ring_m + np.roll(ring_m, -1, 0)) - 0.0625 * (np.roll(ring_m, 1, 0) + np.roll(ring_m, -2, 0))
    return np.stack([ring_m, mid], axis=1).reshape(len(ring_m) * 2, -1)


def cubic_shoulder(root_m, support_m, terminal_m, distal_m, steps):
    """Cubic Bezier loft tangent to the parent rim (root_m) and first branch ring (terminal_m)."""
    span_m = norm(terminal_m - root_m)[:, None]
    rise_m = norm(root_m - root_m.mean(0))[:, None]
    # Limit each tangent by available span and local opening radius [D].
    ctrl_start = root_m + np.minimum(span_m / 3.0, rise_m / 2.0) * unit(root_m - support_m)
    ctrl_end = terminal_m - (span_m * 0.5) * unit(distal_m - terminal_m)
    t = np.linspace(0.0, 1.0, steps + 1)[:, None, None]
    return (1.0 - t) ** 3 * root_m + 3.0 * t * (1.0 - t) ** 2 * ctrl_start + 3.0 * t * t * (1.0 - t) * ctrl_end + t**3 * terminal_m


def bridge_rings(ring_a, ring_b, faces):
    """Stitch two open-seam rings of potentially unequal resolution in angular order."""
    i = j = 0
    m, n = len(ring_a) - 1, len(ring_b) - 1
    while i < m or j < n:
        if (i + 1) * n <= (j + 1) * m and i < m:
            faces.append([ring_a[i], ring_a[i + 1], ring_b[j]])
            i += 1
        else:
            faces.append([ring_a[i], ring_b[j + 1], ring_b[j]])
            j += 1


def connected_components(positions_m, triangles, weld_decimals=None, return_vertices=False):
    """Find edge-connected mesh components as face-index or vertex-index arrays."""
    if weld_decimals is not None:
        _, inverse = np.unique(np.round(positions_m, weld_decimals), axis=0, return_inverse=True)
        inverse = inverse.ravel()
        vertex_count = int(inverse.max()) + 1 if len(inverse) else 0
        ids = inverse[triangles]
    else:
        inverse, vertex_count, ids = None, len(positions_m), triangles
    graph = coo_matrix((np.ones(ids.size), (ids.ravel(), ids[:, [1, 2, 0]].ravel())), shape=(vertex_count, vertex_count))
    count, labels = csgraph.connected_components(graph, directed=False)
    if return_vertices:
        vert_labels = labels if inverse is None else labels[inverse]
        return sorted((np.where(vert_labels == c)[0] for c in range(count)), key=len, reverse=True)
    groups = labels[ids[:, 0]]
    return sorted((np.flatnonzero(groups == c) for c in np.unique(groups)), key=lambda fids: triangles[fids].min())


def extract_uv_rings(vertex_ids, uv, sides):
    """Group vertices by descending UV.y into rings with one repeated seam vertex."""
    rows = []
    for v_coord in np.unique(uv[vertex_ids, 1])[::-1]:
        row = vertex_ids[uv[vertex_ids, 1] == v_coord]
        if len(row) == sides + 1:
            rows.append(row[np.argsort(uv[row, 0])])
    return np.array(rows)


def hash_patch_ranks(count):
    """Deterministic 0..255 patch rank matching WildernessAssets.LodAndDecimation.cs."""
    return ((np.arange(1, count + 1, dtype=np.int64) * PATCH_RANK_HASH_MULT) & 0xFFFFFFFF) >> 24


def prune_foliage_patches(positions_m, triangles, keep_threshold, expand_scale, second_pass_threshold=None):
    """Drop connected foliage patches by deterministic rank and expand surviving patches."""
    if np.unique(triangles).size != len(positions_m):
        raise ValueError("Unreferenced vertices would change connected foliage patch order")
    links = coo_matrix((np.ones(triangles.size), (triangles.ravel(), triangles[:, [1, 2, 0]].ravel())), shape=(len(positions_m),) * 2)
    count, patch = csgraph.connected_components(links, directed=False)
    keep = hash_patch_ranks(count) < keep_threshold
    if second_pass_threshold is not None:
        active = np.where(keep)[0]
        keep[active[hash_patch_ranks(len(active)) >= second_pass_threshold]] = False
    counts = np.bincount(patch)
    center = np.stack([np.bincount(patch, weights=positions_m[:, axis]) / counts for axis in range(3)], axis=1)[patch].astype(np.float32)
    return center + (positions_m - center) * expand_scale, triangles[keep[patch[triangles[:, 0]]]]


def compute_triangle_angles(positions_m, triangles):
    """Return unit face normals and per-corner interior angles (radians) in float64."""
    corners = positions_m[triangles].astype(np.float64)
    face_normals = unit(np.cross(corners[:, 1] - corners[:, 0], corners[:, 2] - corners[:, 0]))
    corner_angles_rad = np.empty((len(triangles), 3), dtype=np.float64)
    for j in range(3):
        edge_a = unit(corners[:, (j + 1) % 3] - corners[:, j])
        edge_b = unit(corners[:, (j + 2) % 3] - corners[:, j])
        corner_angles_rad[:, j] = np.arccos(np.clip(np.sum(edge_a * edge_b, axis=1), -1.0, 1.0))
    return face_normals, corner_angles_rad


def weld_angle_normals(positions_m, triangles, weld_keys=None):
    """Compute angle-weighted vertex normals welded across matching weld_keys."""
    keys = np.round(positions_m, 6) if weld_keys is None else weld_keys
    _, weld = np.unique(keys, axis=0, return_inverse=True)
    weld = weld.ravel()
    face_normals, corner_angles_rad = compute_triangle_angles(positions_m, triangles)
    accum = np.zeros((int(weld.max()) + 1, 3), dtype=np.float64)
    for j in range(3):
        np.add.at(accum, weld[triangles[:, j]], face_normals * corner_angles_rad[:, j : j + 1])
    return unit(accum)[weld], face_normals, corner_angles_rad


class TreeModel:
    """Read tightly packed glTF 2.0 primitives and embedded images from a GLB file."""

    _COMPONENT_DTYPES = {5126: "<f4", 5123: "<u2", 5125: "<u4"}
    _TYPE_COMPONENTS = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}

    def __init__(self, path):
        raw = Path(path).read_bytes()
        if len(raw) < 28:
            raise ValueError(f"Truncated GLB file: {path}")
        header, version, size, json_len, json_tag = struct.unpack_from("<4sIIII", raw, 0)
        if header != b"glTF" or version != 2 or size != len(raw) or json_tag != 0x4E4F534A:
            raise ValueError(f"Unsupported GLB header in {path}")
        bin_offset = 20 + json_len
        if bin_offset + 8 > len(raw):
            raise ValueError(f"Truncated GLB BIN chunk header in {path}")
        bin_len, bin_tag = struct.unpack_from("<II", raw, bin_offset)
        bin_start = bin_offset + 8
        if bin_tag != 0x004E4942 or bin_start + bin_len > len(raw):
            raise ValueError(f"Unsupported or truncated GLB BIN chunk in {path}")
        self.j = json.loads(raw[20:bin_offset])
        self.payload = memoryview(raw)[bin_start : bin_start + bin_len]

    def buf(self, view):
        start = view.get("byteOffset", 0)
        return self.payload[start : start + view["byteLength"]]

    def load(self, accessor_index):
        a = self.j["accessors"][accessor_index]
        v = self.j["bufferViews"][a["bufferView"]]
        if "byteStride" in v:
            raise ValueError("Expected tightly packed separate arrays per attribute")
        dt, comps = self._COMPONENT_DTYPES[a["componentType"]], self._TYPE_COMPONENTS[a["type"]]
        return np.frombuffer(self.buf(v), offset=a.get("byteOffset", 0), dtype=dt, count=a["count"] * comps).reshape(a["count"], comps)

    def img(self, image_index):
        raw_bytes = self.buf(self.j["bufferViews"][self.j["images"][image_index]["bufferView"]])
        return np.array(Image.open(io.BytesIO(raw_bytes)).convert("RGBA"))

    def base_color_image(self, material_index):
        """Resolve a material's baseColorTexture, or synthesize a 1x1 sRGB RGBA texel (linear alpha)."""
        props = self.j["materials"][material_index]["pbrMetallicRoughness"]
        if "baseColorTexture" in props:
            return self.img(self.j["textures"][props["baseColorTexture"]["index"]]["source"])
        linear = np.asarray(props.get("baseColorFactor", [1.0, 1.0, 1.0, 1.0]), dtype=np.float64)
        encoded = np.r_[np.clip(linear[:3], 0.0, 1.0) ** (1.0 / 2.2), np.clip(linear[3], 0.0, 1.0)]
        return np.rint(255.0 * encoded).astype(np.uint8).reshape(1, 1, 4)


def update_glb_accessors(gltf_doc, blocks, accessor_arrays):
    """Overwrite accessor bufferView payloads, clearing stale offsets and updating min/max."""
    for idx, val in enumerate(accessor_arrays):
        a = gltf_doc["accessors"][idx]
        expected = 5125 if val.dtype == np.uint32 else 5123 if val.dtype == np.uint16 else 5126
        if a["componentType"] != expected:
            raise ValueError(f"Unexpected accessor {idx} componentType {a['componentType']}")
        a.pop("byteOffset", None)
        a["count"] = val.size if a["type"] == "SCALAR" else len(val)
        reshaped = val.reshape(a["count"], -1)
        for key, fn in (("min", np.min), ("max", np.max)):
            if key in a:
                a[key] = fn(reshaped, axis=0).tolist()
        blocks[a["bufferView"]] = np.ascontiguousarray(val).tobytes()


def write_glb(gltf_doc, blocks, path):
    """Pack a glTF 2.0 JSON object and bufferView byte blocks into a .glb file."""
    doc = copy.deepcopy(gltf_doc)
    body = bytearray()
    for block, view in zip(blocks, doc["bufferViews"]):
        view["byteOffset"] = len(body)
        view["byteLength"] = len(block)
        body += block
        body += b"\x00" * (-len(body) % 4)
    doc["buffers"] = [{"byteLength": len(body)}]
    json_bytes = json.dumps(doc, separators=(",", ":")).encode("utf-8")
    json_bytes += b" " * (-len(json_bytes) % 4)
    header = struct.pack("<4sIIII", b"glTF", 2, 28 + len(json_bytes) + len(body), len(json_bytes), 0x4E4F534A)
    data = header + json_bytes + struct.pack("<II", len(body), 0x004E4942) + body
    Path(path).write_bytes(data)
    return len(data)


@dataclass(frozen=True)
class ProjectPrimitive:
    """One renderable primitive with explicit texture, alpha cutoff, and foliage flag."""

    positions_m: np.ndarray
    uv: np.ndarray
    normals: np.ndarray
    triangles: np.ndarray
    texture: np.ndarray
    alpha_cutoff: float
    is_foliage: bool
    parent_chart: np.ndarray | None = None


def project(primitives, angle_deg, ss=3, w_px=128, h_px=256, width_m=10.0, height_m=20.0, top_y_m=19.3, frame=None):
    """Rasterize a depth-tested orthographic tile without background or baked lighting."""
    width_px, height_px = ss * w_px, ss * h_px
    if frame is None:
        tilt_rad = math.radians(angle_deg)
        side = np.array([math.cos(tilt_rad), 0.0, -math.sin(tilt_rad)])
        eye = np.array([math.sin(tilt_rad), 0.0, math.cos(tilt_rad)])
        view_frame = np.stack((side, [0.0, -1.0, 0.0], eye), axis=1).astype(np.float32)
    else:
        view_frame = np.asarray(frame, dtype=np.float32)
    front = np.full(height_px * width_px, -100.0, np.float32)
    rgb = np.zeros((height_px * width_px, 3), np.float32)
    detail = np.zeros((height_px * width_px, 3), np.float32)
    px_per_x_m, px_per_y_m = width_px / width_m, height_px / height_m

    for prim in primitives:
        points = prim.positions_m @ view_frame
        points[:, 0] = width_px * 0.5 + points[:, 0] * px_per_x_m
        points[:, 1] = (top_y_m + points[:, 1]) * px_per_y_m
        if points[:, :2].min() < 0 or points[:, 0].max() >= width_px or points[:, 1].max() >= height_px:
            raise ValueError("Projection would crop the silhouette")
        normals = prim.normals @ view_frame
        tex, (tex_h, tex_w) = prim.texture, prim.texture.shape[:2]
        ids, uv, foliage_flag = prim.triangles, prim.uv, float(prim.is_foliage)

        for chunk in range(0, len(ids), 700):
            f = ids[chunk : chunk + 700]
            tri = points[f]
            lo, hi = np.floor(tri[:, :, :2].min(1)).astype(np.int32), np.ceil(tri[:, :, :2].max(1)).astype(np.int32)
            size = hi - lo
            area = size[:, 0] * size[:, 1]
            tid = np.repeat(np.arange(len(f), dtype=np.int32), area)
            offs = np.arange(len(tid), dtype=np.int32) - np.repeat(area.cumsum(dtype=np.int32) - area, area)
            x, y = lo[tid, 0] + offs % size[tid, 0], lo[tid, 1] + offs // size[tid, 0]
            a, b, c = tri[:, 0], tri[:, 1], tri[:, 2]
            e, d = b - a, c - a
            u, v = x.astype(np.float32) + 0.5 - a[tid, 0], y.astype(np.float32) + 0.5 - a[tid, 1]
            det = e[:, 0] * d[:, 1] - e[:, 1] * d[:, 0]
            inv = 1.0 / np.where(np.abs(det) > 1e-8, det, np.nan)
            wb = (u * d[tid, 1] - v * d[tid, 0]) * inv[tid]
            wc = (v * e[tid, 0] - u * e[tid, 1]) * inv[tid]
            valid = (wb >= 0) & (wc >= 0) & (wb + wc <= 1)
            if not valid.any():
                continue
            t, pix, wb, wc = tid[valid], y[valid] * width_px + x[valid], wb[valid], wc[valid]
            z = a[t, 2] + wb * e[t, 2] + wc * d[t, 2]
            bc = np.stack([1.0 - wb - wc, wb, wc], axis=1)
            tc = np.einsum("ij,ijk->ik", bc, uv[f[t]])
            sample = tex[np.floor(tc[:, 1] * tex_h).astype(np.int32) % tex_h, np.floor(tc[:, 0] * tex_w).astype(np.int32) % tex_w]
            mask = (sample[:, 3].astype(np.float32) / 255.0) >= prim.alpha_cutoff if prim.alpha_cutoff > 0.0 else np.ones(len(sample), dtype=bool)
            np.maximum.at(front, pix[mask], z[mask])
            hit = mask & (z >= front[pix])
            dest = pix[hit]
            albedo = (sample[hit, :3] / 255.0) ** 2.2
            if prim.parent_chart is not None:
                parent = np.einsum("ij,ijk->ik", bc[hit], prim.parent_chart[f[t[hit]]])
                active = parent[:, 2] > 0
                if active.any():
                    s_u, r_v, amount = parent[active].T
                    texel = tex[np.floor(r_v * tex_h).astype(np.int32) % tex_h, np.floor(s_u * tex_w).astype(np.int32) % tex_w]
                    albedo[active] += amount[:, None] * ((texel[:, :3] / 255.0) ** 2.2 - albedo[active])
            rgb[dest] = albedo
            n = np.einsum("ij,ijk->ik", bc[hit], normals[f[t[hit]]])
            n *= np.where(n[:, 2:] < 0, -1.0, 1.0)
            detail[dest, 0], detail[dest, 1], detail[dest, 2] = n[:, 0], -n[:, 1], foliage_flag

    def downsample(arr):
        return arr.reshape(h_px, ss, w_px, ss, -1).mean((1, 3))

    alpha = downsample(front > -100.0).astype(np.float32)
    color = (downsample(rgb) / np.maximum(alpha, 0.01)) ** (1.0 / 2.2)
    material = downsample(detail) / np.maximum(alpha, 0.01)
    material[:, :, :2] = 0.5 + 0.5 * material[:, :, :2]
    return np.concatenate([color, alpha], axis=2), np.concatenate([material, alpha], axis=2)
