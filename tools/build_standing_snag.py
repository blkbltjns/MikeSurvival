"""Derive the shared standing and fallen snag from the intact trunk, preserving the wood UV convention.

Run python tools/build_standing_snag.py out from the repository root with the
same packages as build_conifers.py. Inspect the staged model before replacing
godot/assets/models/pine_tree_1/pine_tree_1_snag_standing.glb.
"""

import argparse
import copy
from pathlib import Path

import numpy as np
from scipy.spatial import Delaunay

from _mesh_common import (
    MODELS, MeshBuilder, TreeModel, connected_components, cubic_shoulder,
    extract_uv_rings, pack_collar_uv2, refine_ring, require_staging_output_dir,
    unit, update_glb_accessors, weld_angle_normals, write_glb,
)
from join_twigs import SNAG_METERS_PER_U, SNAG_METERS_PER_V, join_twigs

BOLE_SIDES = 36
LIMB_SIDES = 8
SHOULDER_STEPS = 6


def branch_chart(rows_m, start_uv):
    """Unroll measured branch sections, maintaining continuity below the junction."""
    scale = np.array([SNAG_METERS_PER_U, SNAG_METERS_PER_V])
    attachment = start_uv * scale
    u = np.c_[np.zeros(len(rows_m)), np.linalg.norm(np.diff(rows_m, axis=1), axis=2).cumsum(1)]
    u -= u[:, 8:9]
    v = -np.r_[0.0, np.linalg.norm(np.diff(rows_m, axis=0), axis=2).mean(1).cumsum()]
    chart = np.stack([u, np.broadcast_to(v[:, None], u.shape)], axis=2) + attachment[8]
    correction = np.array([np.interp(np.arange(17), np.arange(6, 11), q) for q in (attachment[6:11] - chart[0, 6:11]).T]).T
    chart += correction * np.exp(v[:, None, None] / (u[0, 10] - u[0, 6]))
    return chart / scale - [0.0, 1.0]


def _delta_half_turns(coords, origin):
    offset = coords - origin
    offset[:, 0] = (offset[:, 0] + 1.0) % 2.0 - 1.0
    return offset


class BoleSurface:
    """Periodic bilinear surface sampler for the 36-sided source snag bole."""

    def __init__(self, positions_m, trunk_rings):
        self.positions_m, self.trunk_rings = positions_m, trunk_rings
        self.heights_m = positions_m[trunk_rings[:, 0], 1]
        self.centers_m = positions_m[trunk_rings].mean(axis=1)

    def center_m(self, height_m):
        return np.array([np.interp(height_m, self.heights_m, col) for col in self.centers_m.T]).T

    def unwrap(self, point_m):
        rel = point_m - self.center_m(point_m[1])
        return np.array([np.mod(np.arctan2(-rel[2], rel[0]) / np.pi, 2.0), point_m[1]])

    def sample_m(self, u_half_turns, height_m):
        row = np.interp(height_m, self.heights_m, np.arange(len(self.heights_m)))
        i = np.floor(row).astype(int).clip(0, len(self.heights_m) - 2)
        col = np.mod(u_half_turns * (BOLE_SIDES / 2.0), BOLE_SIDES)
        j = np.floor(col).astype(int)
        frac = (col - j)[..., None]
        s0 = (1.0 - frac) * self.positions_m[self.trunk_rings[i, j]] + frac * self.positions_m[self.trunk_rings[i, (j + 1) % BOLE_SIDES]]
        s1 = (1.0 - frac) * self.positions_m[self.trunk_rings[i + 1, j]] + frac * self.positions_m[self.trunk_rings[i + 1, (j + 1) % BOLE_SIDES]]
        return (1.0 - row + i)[..., None] * s0 + (row - i)[..., None] * s1

    def clearance_m(self, point_m):
        center = self.center_m(point_m[1])
        return np.linalg.norm(point_m - center) - np.linalg.norm(self.sample_m(*self.unwrap(point_m)) - center)


def _collect_limb_sockets(positions_m, uv, bole_surface, limbs, wall):
    """Locate elliptical collar openings on the unwrapped bole for each primary limb."""
    holes, sockets = np.zeros(len(wall), bool), []
    for ids in sorted(limbs, key=min):
        rows = extract_uv_rings(ids, uv, LIMB_SIDES)
        sections_m = positions_m[rows[:, :-1]]
        path_m = sections_m.mean(axis=1)
        radii_m = np.linalg.norm(sections_m - path_m[:, None, :], axis=2).mean(axis=1)
        left_m, right_m = map(bole_surface.clearance_m, path_m[:2])
        knot = bole_surface.unwrap(path_m[0] + (path_m[1] - path_m[0]) * (-left_m) / (right_m - left_m))
        u_half_turns, height_m = knot
        bole_radius_m = np.linalg.norm(bole_surface.sample_m(u_half_turns, height_m) - bole_surface.center_m(height_m))
        sin_a, cos_a = np.sin(u_half_turns * np.pi), np.cos(u_half_turns * np.pi)
        frame = np.column_stack([[-sin_a, 0.0, -cos_a], [0.0, 1.0, 0.0], [cos_a, 0.0, -sin_a]])
        projected = (sections_m[1] - path_m[1]) @ frame
        phase_rad = np.arctan2(projected[:, 1], projected[:, 0]) - np.arange(LIMB_SIDES) * np.pi / 4.0
        phi_rad = np.angle(np.exp(1j * phase_rad).mean()) + np.arange(LIMB_SIDES * 2) * np.pi / 8.0
        scale = np.array([np.arcsin(radii_m[1] / bole_radius_m) / np.pi, radii_m[1] / abs(unit(path_m[2] - path_m[1]) @ frame[:, 2])])
        ellipse = np.stack([np.cos(phi_rad), np.sin(phi_rad)], axis=-1)
        holes |= np.linalg.norm(_delta_half_turns(wall, knot) / scale, axis=1) < 1.28
        sockets.append((knot, scale, knot + scale * ellipse, knot + scale * 1.32 * ellipse, ids, rows, path_m, radii_m[-1]))
    return sockets, holes


def _deflect_bole_grain(coords, sockets):
    chart = coords.copy()
    for knot, scale, *_ in sockets:
        offset = _delta_half_turns(coords, knot)
        d2 = np.sum((offset / scale) ** 2, axis=1)
        chart[:, 0] -= offset[:, 0] * (0.40 * np.exp(-0.18 * np.maximum(d2 - 1.0, 0.0)) / np.maximum(1.0, d2))
    chart[:, 1] = 1.0 - chart[:, 1] / SNAG_METERS_PER_V
    return chart


def _triangulate_snag_bole(builder, bole_surface, trunk_rings, wall, holes, sockets, tri, keep):
    """Perforate the unwrapped bole along all 22 limb rims and Delaunay-triangulate."""
    sheet, indices, zero_uv = wall[~holes], trunk_rings.ravel()[~holes].tolist(), np.zeros(2)
    for _, _, opening, support, _, rows, _, _ in sockets:
        for ring in (opening, support):
            indices.extend(builder.add_vertex(x, zero_uv) for x in bole_surface.sample_m(*ring.T))
            sheet = np.vstack([sheet, ring])
        keep[np.isin(tri, rows).all(1)] = False

    sheet[:, 0] %= 2.0
    for vert_id, uv_coord in zip(indices, _deflect_bole_grain(sheet, sockets)):
        builder.uvs[vert_id] = uv_coord

    tiled = np.vstack([sheet - [2.0, 0.0], sheet, sheet + [2.0, 0.0]])
    simplices = Delaunay(tiled * [0.43, 1.0]).simplices
    mid = tiled[simplices].mean(1)
    inside = (mid[:, 0] >= 0.0) & (mid[:, 0] < 2.0)
    for knot, scale, *_ in sockets:
        inside &= np.sum((_delta_half_turns(mid, knot) / scale) ** 2, axis=1) > 0.970

    remap = {}

    def tile_vertex(tile_idx):
        if tile_idx not in remap:
            tile, pos = divmod(tile_idx, len(indices))
            vert_id = indices[pos]
            remap[tile_idx] = vert_id if tile == 1 else builder.add_vertex(builder.positions_m[vert_id], builder.uvs[vert_id] + np.array([2.0 * (tile - 1), 0.0]))
        return remap[tile_idx]

    for face in simplices[inside]:
        builder.faces.append([tile_vertex(i) for i in face])


def _fracture_limb(builder, positions_m, uv, tri, keep, fractured, ids, rows, path_m, tip_radius_m, ring_ids, order, chart):
    """Shape a recessed splintered break at the distal end of one limb without duplicate vertices."""
    rng = np.random.default_rng(ids[0])
    keep[np.isin(tri, np.setdiff1d(ids, rows)).any(1)] = False
    last_m, axis = positions_m[rows[-1, :-1]], unit(path_m[-1] - path_m[-2])
    center_m = last_m.mean(0)
    offsets_m = refine_ring(last_m) - center_m
    lean = 0.62 * np.sin(2.0 * np.pi * np.arange(16) / 16.0 + rng.uniform(0.0, 2.0 * np.pi))
    lengths = 0.95 + lean + rng.uniform(-0.15, 0.70, 16)
    lengths[1::4] += rng.uniform(0.65, 1.5, 4)
    lengths[1::2] *= 1.04
    rim_m = center_m + offsets_m * rng.uniform(0.82, 1.0, (16, 1)) + np.outer(tip_radius_m * lengths, axis)
    v0 = uv[rows[-1, 0], 1]

    def side_ring(xyz_m, step):
        return [builder.add_vertex(xyz_m[i], uv_c - [0.0, step * tip_radius_m * lengths[i] / SNAG_METERS_PER_V]) for i, uv_c in zip(order, chart[-1])]

    start_ids = side_ring(center_m + offsets_m + np.outer(tip_radius_m * lengths * 0.19, axis), 0.19)
    builder.bridge(ring_ids[-1], start_ids)
    builder.bridge(start_ids, side_ring(rim_m, 1.0))

    ex = unit(offsets_m[0])
    ey = unit(np.cross(axis, ex))
    ex = np.cross(ey, axis)

    def add_fracture_vertex(xyz_m):
        vert_id = builder.add_vertex(xyz_m, [0.14 + np.dot(xyz_m - center_m, ex) / 0.75, v0 - np.dot(xyz_m - center_m, ey) / SNAG_METERS_PER_V])
        fractured.add(vert_id)
        return vert_id

    inner_m = center_m + offsets_m * rng.uniform(0.38, 0.62, (16, 1)) + np.outer(tip_radius_m * (0.64 + 0.36 * lean + rng.uniform(-0.25, 0.26, 16)), axis)
    rim_ids = [add_fracture_vertex(x) for x in rim_m]
    inner_ids = [add_fracture_vertex(x) for x in inner_m]
    core_id = add_fracture_vertex(center_m + axis * tip_radius_m * 0.33)
    for i in range(16):
        j = (i + 1) % 16
        a, b, d, e = rim_ids[i], rim_ids[j], inner_ids[j], inner_ids[i]
        builder.faces.extend([[a, b, d], [a, d, e], [e, d, core_id]])


def _build_limb_shoulder(builder, positions_m, bole_surface, sockets, socket_info):
    """Build cubic collar loft and distal rings for one primary limb."""
    knot, _, opening, support, _, rows, _, _ = socket_info
    j = 2
    root_m = bole_surface.sample_m(*opening.T)
    patch_m = cubic_shoulder(root_m, bole_surface.sample_m(*support.T), refine_ring(positions_m[rows[j, :-1]]), refine_ring(positions_m[rows[j + 1, :-1]]), SHOULDER_STEPS)
    order = (np.arange(17) + 2 * int(np.argmax(root_m[::2, 1]))) % 16
    skin_m = np.concatenate([patch_m, [refine_ring(q) for q in positions_m[rows[j + 1 :, :-1]]]])[:, order]

    opening_grain = _deflect_bole_grain(opening, sockets)
    chart = branch_chart(skin_m, opening_grain[order])
    radius0_m = np.linalg.norm(root_m - root_m.mean(0), axis=1).mean()
    distance_m = np.r_[0.0, np.linalg.norm(np.diff(patch_m, axis=0), axis=2).mean(1).cumsum()]
    socket_uv = _deflect_bole_grain(knot[None, :], sockets)[0]

    ring_ids, prev = [], None
    for k, (row_m, tx) in enumerate(zip(skin_m, chart)):
        stride = 1 if k < len(patch_m) - 1 else 2
        if k < len(patch_m):
            parent_uv = socket_uv + (opening_grain[order[::stride]] - socket_uv) * (radius0_m / (radius0_m + distance_m[k]))
            section_ids = [builder.add_vertex(x, t, aux) for x, t, aux in zip(row_m[::stride], tx[::stride], pack_collar_uv2(parent_uv, k))]
        else:
            section_ids = [builder.add_vertex(x, t) for x, t in zip(row_m[::stride], tx[::stride])]
        ring_ids.append(section_ids)
        if prev is not None:
            if k >= len(patch_m):
                for t in range(LIMB_SIDES):
                    builder.faces.extend([[prev[t], prev[t + 1], section_ids[t + 1]], [prev[t], section_ids[t + 1], section_ids[t]]])
            else:
                builder.bridge(prev, section_ids)
        prev = section_ids
    return ring_ids, order, chart


def build(src):
    positions_m, normals, uv = map(src.load, range(3))
    tri = src.load(3).reshape(-1, 3).astype(int)
    bole, *branches = connected_components(positions_m, tri, weld_decimals=5, return_vertices=True)
    trunk_rings = extract_uv_rings(bole, uv, BOLE_SIDES)[:, :-1]
    limbs = [ids for ids in branches if len(extract_uv_rings(ids, uv, LIMB_SIDES))]
    if trunk_rings.shape != (47, BOLE_SIDES) or len(limbs) != 22 or len(branches) != 56:
        raise ValueError("Expected the pine_tree_1 bole with 22 limbs and 34 twigs")

    keep = tri.max(1) > trunk_rings.max()
    builder = MeshBuilder(positions_m, uv)
    bole_surface = BoleSurface(positions_m, trunk_rings)
    wall = np.stack([uv[trunk_rings, 0], positions_m[trunk_rings, 1]], axis=-1).reshape(-1, 2)

    sockets, holes = _collect_limb_sockets(positions_m, uv, bole_surface, limbs, wall)
    _triangulate_snag_bole(builder, bole_surface, trunk_rings, wall, holes, sockets, tri, keep)

    primary, fractured = {}, set()
    for socket_info in sockets:
        _, _, _, _, ids, rows, path_m, tip_radius_m = socket_info
        ring_ids, order, chart = _build_limb_shoulder(builder, positions_m, bole_surface, sockets, socket_info)
        primary[ids.min()] = ring_ids
        _fracture_limb(builder, positions_m, uv, tri, keep, fractured, ids, rows, path_m, tip_radius_m, ring_ids, order, chart)

    join_twigs(positions_m, uv, tri, keep, builder, primary, branches)

    # Angle-weight normals across chart seams while keeping fracture edges sharp.
    used, inverse = np.unique(np.vstack([tri[keep], builder.faces]), return_inverse=True)
    out_tri = inverse.reshape(-1, 3)
    xyz_m, out_uv = np.array(builder.positions_m, dtype="f")[used], np.array(builder.uvs, dtype="f")[used]
    packed_normals = np.zeros_like(xyz_m)
    from_source = used < len(positions_m)
    packed_normals[from_source] = normals[used[from_source]]

    welded_normals, _, _ = weld_angle_normals(xyz_m, out_tri, weld_keys=np.c_[xyz_m.round(6), np.isin(used, list(fractured))])
    update = (used <= trunk_rings.max()) | ~from_source
    packed_normals[update] = welded_normals[update]

    if not (np.array_equal(positions_m.min(0), xyz_m.min(0)) and np.array_equal(positions_m.max(0), xyz_m.max(0))):
        raise ValueError("Unexpected change to snag bounds")
    if out_tri.max() >= 65535 or not np.allclose(np.linalg.norm(packed_normals, axis=1), 1.0, atol=0.001):
        raise ValueError("Invalid vertex data")

    auxiliary = np.zeros_like(out_uv)
    for i, vert_id in enumerate(used):
        if vert_id in builder.uv2:
            auxiliary[i] = builder.uv2[vert_id]
    return xyz_m, packed_normals, out_uv, out_tri.astype("<u2").reshape(-1, 1), auxiliary


def write(src, arrays, path):
    """Write geometry-only standing snag GLB (Godot binds the wood material before baking)."""
    gltf_doc = copy.deepcopy(src.j)
    for key in ("images", "samplers", "textures", "extensionsUsed"):
        gltf_doc.pop(key, None)
    gltf_doc["asset"] = dict(generator="MikeSurvival", version="2.0", copyright="Adapted from Pine Tree by evolveduk, CC BY 4.0")
    gltf_doc["materials"] = [dict(name="SnagBark", doubleSided=True, pbrMetallicRoughness=dict(metallicFactor=0.0))]
    gltf_doc["accessors"], gltf_doc["bufferViews"] = gltf_doc["accessors"][:4], gltf_doc["bufferViews"][:4]
    gltf_doc["meshes"][0]["primitives"][0]["attributes"]["TEXCOORD_1"] = 4
    gltf_doc["accessors"].append(dict(bufferView=4, componentType=5126, type="VEC2"))
    gltf_doc["bufferViews"].append(dict(buffer=0, target=34962))
    blocks = [b""] * len(gltf_doc["bufferViews"])
    update_glb_accessors(gltf_doc, blocks, arrays)
    write_glb(gltf_doc, blocks, path)
    print("Saved", path, len(arrays[0]), "vertices,", len(arrays[3]) // 3, "triangles")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="A separate directory for staged models")
    out = require_staging_output_dir(parser, parser.parse_args().output) / "pine_tree_1"
    out.mkdir(parents=True, exist_ok=True)
    source = TreeModel(MODELS / "pine_tree_1/pine_tree_1_snag.glb")
    write(source, build(source), out / "pine_tree_1_snag_standing.glb")
