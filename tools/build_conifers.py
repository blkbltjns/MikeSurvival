"""Build the Colorado conifer crowns and their matching orthographic atlases.

Input pipeline:
- Template GLBs under godot/assets/models/colorado_conifer/conifer_{0,1,2}.glb
  supply materials, embedded textures, needle sprays (for conifer_2), and glTF
  accessor layout; ph_fir_sapling/fir_sapling.glb supplies the fourth atlas row.
- tools/colorado_conifer_sources.npz supplies the unperforated source boles (and
  authored upper branches for conifer_2) joined by build_conifer_junctions.py.

Run from the repository root with Python 3, NumPy, SciPy and Pillow.
Pass a staging directory outside godot/assets, e.g. python tools/build_conifers.py out.
"""

import argparse
import copy
import math
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt, label

from _mesh_common import (
    ASSETS, COLLAR_MAX_SECTION, MODELS, ProjectPrimitive, TreeModel,
    norm, project, prune_foliage_patches, require_staging_output_dir,
    unit, unpack_collar_uv2, update_glb_accessors, write_glb,
)
from build_conifer_junctions import joined_stem, source_stem

UP = np.array((0.0, 1.0, 0.0))
TAU_RAD = 2.0 * math.pi
CONIFER_ALPHA_CUTOFF = 107.0 / 255.0
CONIFER_NORM_HEIGHT_M = 19.425
ORTHO_FIELD_HEIGHT_M = 22.2
ORTHO_TOP_Y_M = ORTHO_FIELD_HEIGHT_M * 0.5
MIN_COMPLETE_SPRAY_AREA_PX = 8000
EXPECTED_SPRAY_CHART_COUNT = 4


def radial(angle_rad):
    return np.array([math.cos(angle_rad), 0.0, math.sin(angle_rad)])


def quantile(i, j):
    return (i + 1) * math.sqrt([2, 3, 5, 7, 11, 13, 17, 19, 23][j]) % 1.0


def charts(template):
    """Fit octagons around the four complete interior sprays in the fir twig scan."""
    alpha = template.base_color_image(1)[:, :, 3]
    img_h_px, img_w_px = alpha.shape
    img_size_px = np.array([img_w_px, img_h_px], dtype=float)
    component, num_components = label(alpha >= 107, structure=np.ones((3, 3)))

    candidates = []
    for part_id in range(1, num_components + 1):
        ys, xs = np.nonzero(component == part_id)
        if ys.size < MIN_COMPLETE_SPRAY_AREA_PX:
            continue
        if ys.min() == 0 or ys.max() == img_h_px - 1 or xs.min() == 0 or xs.max() == img_w_px - 1:
            continue
        candidates.append((ys.size, ys, xs))
    candidates.sort(key=lambda item: -item[0])
    if len(candidates) != EXPECTED_SPRAY_CHART_COUNT:
        raise ValueError(f"Expected {EXPECTED_SPRAY_CHART_COUNT} complete interior sprays, found {len(candidates)}")

    directions_rad = np.linspace(0.0, TAU_RAD, 8, endpoint=False)
    normal = np.column_stack([np.cos(directions_rad), np.sin(directions_rad)])
    sprigs = []
    for _, y_px, x_px in candidates:
        pixels_px = np.stack([x_px + 0.5, y_px + 0.5], axis=1)
        anchor_px = np.array([np.median(x_px[y_px > y_px.max() - 4]) + 0.5, float(y_px.max()) - 0.5])
        dist_px = np.max(pixels_px @ normal.T, axis=0) + 1.45
        polygon_px = np.array([np.linalg.solve(normal[[i - 1, i]], dist_px[[i - 1, i]]) for i in range(8)])
        height_px = y_px.max() - y_px.min() + 1
        sprigs.append(((polygon_px - anchor_px) / height_px, polygon_px / img_size_px))
    return sprigs


class Part:
    def __init__(self):
        self.v, self.n, self.uv, self.tri = [], [], [], []

    def add(self, positions_m, normals, uv, triangles):
        self.tri.extend(triangles + len(self.v))
        self.v.extend(positions_m)
        self.n.extend(normals)
        self.uv.extend(uv)

    def arrays(self):
        return [np.array(self.v, "f"), np.array(self.n, "f"), np.array(self.uv, "f"), np.array(self.tri, np.uint32)]


def point(points_m, t):
    scaled = t * (len(points_m) - 1)
    idx = min(int(scaled), len(points_m) - 2)
    return points_m[idx] + (points_m[idx + 1] - points_m[idx]) * (scaled - idx)


class Crown:
    """Generate branch paths, tapered wood, and attached needle sprays in source meters."""

    def __init__(self, template):
        self.wood, self.leaf = Part(), Part()
        self.sprigs = charts(template)

    def tube(self, points_m, diameter_m, sides=4):
        points_m = np.asarray(points_m)
        tangent = unit(np.gradient(points_m, axis=0))
        arc_m = np.linalg.norm(np.diff(points_m, axis=0), axis=1).cumsum()
        raw_side = np.cross(tangent, UP)
        if np.min(norm(raw_side)) < 0.01:
            raw_side = np.cross(tangent, [1.0, 0.0, 0.0])
        side = unit(raw_side)
        other = np.cross(tangent, side)
        phase_rad = np.linspace(0.0, TAU_RAD, sides + 1)
        normal = side[:, None, :] * np.cos(phase_rad)[None, :, None] + other[:, None, :] * np.sin(phase_rad)[None, :, None]
        radius_m = diameter_m * 0.5 * (1.0 - 0.88 * np.concatenate(([0.0], arc_m)) / arc_m[-1])
        pos_m = points_m[:, None, :] + normal * radius_m[:, None, None]
        # Wood UVs wrap a two-meter scan around the bough.
        uv = np.stack(np.meshgrid(np.linspace(0.0, np.pi * diameter_m * 0.5, sides + 1), np.r_[0.0, arc_m] * 0.5), -1)
        faces = []
        for i in range(len(points_m) - 1):
            for j in range(sides):
                a = i * (sides + 1) + j
                b = a + sides + 1
                faces += [(a, a + 1, b), (b, a + 1, b + 1)]
        self.wood.add(pos_m.reshape(-1, 3), unit(normal + 0.44 * diameter_m / arc_m[-1] * tangent[:, None, :]).reshape(-1, 3), uv.reshape(-1, 2), np.array(faces))

    def spray(self, origin_m, direction, plane, length_m, choice):
        local_xy, uv = self.sprigs[choice]
        forward = unit(direction)
        raw_side = np.cross(forward, plane)
        if norm(raw_side) < 0.1:
            raw_side = np.cross(forward, [0.5, 0.3, -0.6])
        side = unit(raw_side)
        normal_base = np.cross(side, -forward)
        points_m = origin_m + length_m * (local_xy[:, 0, None] * side - local_xy[:, 1, None] * forward)
        normals = unit(normal_base + local_xy[:, 0, None] * 0.52 * side - local_xy[:, 1, None] * 0.14 * forward)
        self.leaf.add(points_m, normals, uv, np.array([(0, i, i + 1) for i in range(1, len(local_xy) - 1)]))

    def rake(self, points_m, az_rad, branch_idx, upper_frac, secondary=False):
        span_m = np.sum(norm(np.diff(points_m, axis=0)))
        spray_count = max(2, round(span_m * (3.5 if secondary else 5.9) * (0.69 + 0.9 * upper_frac)))
        for n in range(spray_count):
            q = (n + 0.5) / spray_count
            s = (0.12 + 0.82 * (0.5 + (2.0 * q - 1.0) * 0.25 * (1.0 + (2.0 * q - 1.0) ** 2))) * (1.0 - 0.36 * upper_frac**2)
            seed_idx, side_sign = branch_idx * 41 + n, (-1) ** (n + branch_idx)
            origin_m = point(points_m, s)
            v = unit(point(points_m, min(s + 0.025, 1.0)) - point(points_m, max(s - 0.025, 0.0)))
            lateral = radial(az_rad + side_sign * math.pi / 2.0)
            v = unit(v + (0.55 if secondary else 1.0) * (1.15 - s * 0.67) * lateral + UP * (0.12 + 0.34 * s * s))
            if n == spray_count - 1:
                v = unit(v * 0.55 + 0.45 * unit(points_m[-1] - points_m[-2]) + UP * 0.1)
            plane = unit(lateral - 0.35 * UP) if n % 3 == 1 else unit(UP + lateral * (0.4 + 1.4 * quantile(seed_idx, 0)))
            choice = int(quantile(seed_idx, 4) * 4)
            length_m = (0.68 + 0.28 * quantile(seed_idx, 2)) * (0.77 if secondary else 1.0) * (0.89 + 0.19 * upper_frac)
            if upper_frac > 0.91:
                length_m *= 0.8
            self.spray(origin_m, v, plane, length_m, choice)

    def build(self, kind):
        fir = kind == "fir"
        height_m, top_m = CONIFER_NORM_HEIGHT_M, 18.968
        # Gary 1976 RM-165 27 annual whorls, mean 4.1 live branches / whorl; Central Rockies FVS [D].
        target_ratio = 0.57085 + 0.36135 * 0.3048 / height_m if fir else 0.576
        whorl_counts = (
            [4, 5, 5, 4, 5, 4, 5, 4, 6, 4, 5, 4, 5, 4, 4, 5, 5, 4, 5, 4, 5, 6, 4, 5, 5, 4, 5, 4, 5, 5] if fir
            else [4, 3, 6, 1, 3, 2, 6, 4, 8, 3, 5, 4, 6, 3, 2, 5, 3, 7, 4, 6, 3, 4, 4, 4, 3, 4, 4]
        )
        base_y_m, j = top_m - target_ratio * height_m, 0
        for row, num in enumerate(whorl_counts):
            t = row / len(whorl_counts)
            y_m = base_y_m + (top_m - 0.85 - base_y_m) * t
            phi_rad = TAU_RAD * quantile(row, 7)
            for branch in range(num):
                angle_rad = phi_rad + TAU_RAD * (branch + 0.23 * (quantile(j, 1) - 0.5)) / num
                fwd, right = radial(angle_rad), radial(angle_rad + math.pi / 2.0)
                if fir:
                    envelope_m, slope_rad, arch = 2.83 * (1.0 - 0.94 * t) ** 0.72, math.radians(-28 + 28 * t + 42 * t**5), 0.16
                else:
                    envelope_m = np.interp(t, [0, 0.19, 0.49, 0.7, 0.87, 1], [2.13, 2.59, 2.47, 1.94, 1.18, 0.12])
                    slope_rad, arch = math.radians(-14 + 42 * t + 26 * t**4), 0.21
                slope_rad += math.radians(np.interp(quantile(j, 3), [0, 0.25, 0.5, 0.75, 1], [-19, -8, 0, 8, 18]))
                reach_m = envelope_m * (0.54 + 0.46 * quantile(j, 2))
                if not fir and num > 3 and branch == num - 1:
                    reach_m *= 0.38
                dy_m = y_m + (0.23 if fir else 0.19) * (quantile(j, 4) - 0.5)
                tx = np.linspace(0.0, 1.0, 5)
                points_m = dy_m * UP + tx[:, None] * reach_m * (fwd + math.tan(slope_rad) * UP)
                points_m += reach_m * (tx * (tx - 1.0))[:, None] * (2.0 * arch * UP + 0.34 * (quantile(j, 5) - 0.5) * right)
                length_axis_m = np.sum(norm(np.diff(points_m, axis=0)))
                # Gary (1976) linear diameter-vs-length fit converted to meters (intercept 11.3 cm = 0.113 m).
                diameter_m = (length_axis_m + 0.113) / 68.76 if not fir else length_axis_m / 78.0
                self.tube(points_m, diameter_m, 4)
                self.rake(points_m, angle_rad, j, t)
                lateral_count = int(length_axis_m / 0.52)
                for n in range(lateral_count):
                    s = 0.24 + (n + 0.55) / lateral_count * 0.59
                    at_m, side_sign = point(points_m, s), (-1) ** (j + n)
                    lateral_len_m = min(0.93, length_axis_m * (1.0 - s) * 0.84)
                    v = unit(side_sign * 0.82 * right + 0.58 * fwd + UP * (math.tan(slope_rad) * 0.58 - 0.12))
                    lateral_path_m = np.array([at_m, at_m + lateral_len_m * v])
                    self.tube(lateral_path_m, max(0.004, diameter_m * (1.0 - s) * 0.53), 3)
                    self.rake(lateral_path_m, math.atan2(v[2], v[0]), 1000 + j * 10 + n, t, True)
                j += 1

        # Existing trunk tapers at 17.8 m; extend the leader within the crown.
        leader_pts_m = np.array([[0.0, 17.26, 0.0], [0.0, 18.09, 0.0], [0.0, 18.52, 0.0], [0.0, 18.86, 0.0]])
        first_leader_vertex = len(self.wood.v)
        self.tube(leader_pts_m, 0.135, 6)
        for n in range(24):
            az_rad, s = n * 2.39996, (n + 1) / 25.0
            self.spray(point(leader_pts_m, s), unit(UP + radial(az_rad) * (1.0 - s) * 1.25), radial(az_rad + 1.7), 0.69 - 0.4 * s, n % 4)

        timber, needles = self.wood.arrays(), self.leaf.arrays()
        xyz_m = needles[0]
        ymin_m, ymax_m, rmax_m = float(xyz_m[:, 1].min()), float(xyz_m[:, 1].max()), float(np.max(norm(xyz_m[:, [0, 2]])))
        scale = np.array([3.561 / rmax_m, (top_m - base_y_m) / (ymax_m - ymin_m), 3.561 / rmax_m])
        for part in (timber, needles):
            part[0][:, 1] -= ymin_m
            part[0] *= scale
            part[0][:, 1] += base_y_m
            part[1][:] = unit(part[1] / scale)
        if timber[0][first_leader_vertex, 1] >= 17.8 or not np.isclose(xyz_m[:, 1].max(), top_m):
            raise ValueError("Leader disconnected or crown out of bounds")
        return timber, needles


def serialize(src, stem, timber, needles, parent_uv, path):
    """Keep the original textures and materials, writing the two bark charts once."""
    gltf_doc = copy.deepcopy(src.j)
    blocks = [bytes(src.buf(v)) for v in gltf_doc["bufferViews"]]
    attrs = gltf_doc["meshes"][0]["primitives"][0]["attributes"]
    if "TEXCOORD_1" not in attrs:
        attrs["TEXCOORD_1"] = len(gltf_doc["accessors"])
        gltf_doc["accessors"].append(dict(bufferView=len(blocks), componentType=5126, type="VEC2"))
        gltf_doc["bufferViews"].append(dict(buffer=0, target=34962))
        blocks.append(b"")
    if attrs["TEXCOORD_1"] != 13:
        raise ValueError("Unexpected stem texture layout")
    update_glb_accessors(gltf_doc, blocks, stem + timber + needles + [parent_uv])
    print("Saved", path.name, write_glb(gltf_doc, blocks, path))


def shadow_coverage(primitives, angle_deg, field_width_m):
    """One light-space coverage channel per 30 deg of elevation, centered on the stem."""
    az_rad = math.radians(angle_deg)
    side = np.array([math.cos(az_rad), 0.0, -math.sin(az_rad)])
    coverage = np.empty((128, 64, 4), np.float32)
    for channel in range(4):
        el_rad = math.radians(channel * 30)
        light = np.array([math.sin(az_rad) * math.cos(el_rad), math.sin(el_rad), math.cos(az_rad) * math.cos(el_rad)])
        frame = np.stack((side, -np.cross(light, side), light), axis=1)
        tile, _ = project(primitives, 0.0, w_px=64, h_px=128, width_m=field_width_m, height_m=ORTHO_FIELD_HEIGHT_M, top_y_m=ORTHO_TOP_Y_M, frame=frame)
        coverage[:, :, channel] = tile[:, :, 3]
    return coverage


def bake_variant(model, pine_tex, young):
    prims = [p for m in model.j["meshes"] for p in m["primitives"]]
    load = model.load
    lo_m = min(load(p["attributes"]["POSITION"])[:, 1].min() for p in prims)
    hi_m = max(load(p["attributes"]["POSITION"])[:, 1].max() for p in prims)
    step = CONIFER_NORM_HEIGHT_M / (hi_m - lo_m)

    centered_mesh = []
    for k, prim in enumerate(prims):
        pts_m = load(prim["attributes"]["POSITION"]).copy()
        uv, normal, ids = load(prim["attributes"]["TEXCOORD_0"]), load(prim["attributes"]["NORMAL"]), load(prim["indices"]).reshape(-1, 3)
        is_foliage = prim["material"] == (0 if young else 1)
        texture = pine_tex if (not is_foliage and not young and k == 0) else model.base_color_image(prim["material"])
        parent_chart = None
        if not is_foliage and "TEXCOORD_1" in prim["attributes"]:
            scale = np.array([2.0, 0.735] if not young else [1.0, 1.0], dtype="f")
            uv = uv * scale
            parent_uv, ring = unpack_collar_uv2(load(prim["attributes"]["TEXCOORD_1"]))
            t = (ring - 1.0) / COLLAR_MAX_SECTION
            weight = np.where(ring > 0.0, 1.0 - t * t * (3.0 - 2.0 * t), 0.0)
            parent_chart = np.column_stack([parent_uv * scale, weight]).astype(np.float32)

        pts_m[:, 1] -= lo_m
        pts_m *= step
        pts_m[:, 1] -= CONIFER_NORM_HEIGHT_M * 0.5
        if is_foliage:
            pts_m, ids = prune_foliage_patches(pts_m, ids, keep_threshold=round(0.85 * 256), expand_scale=1.05, second_pass_threshold=72 if young else 256)
        centered_mesh.append(ProjectPrimitive(pts_m, uv, normal, ids, texture, CONIFER_ALPHA_CUTOFF, is_foliage, parent_chart))

    field_width_m = 20.0 if young else 10.0
    for angle_deg in range(0, 360, 45):
        color, geo = project(centered_mesh, angle_deg, width_m=field_width_m, height_m=ORTHO_FIELD_HEIGHT_M, top_y_m=ORTHO_TOP_Y_M)
        yield color, geo, shadow_coverage(centered_mesh, angle_deg, field_width_m)


def build_atlas(files, out):
    pine_tex = np.array(Image.open(ASSETS / "textures/bark/pine_bark_diff_1k.jpg").convert("RGBA"))
    albedo = np.zeros((1024, 1024, 4), dtype=np.uint8)
    normals = np.zeros((1024, 1024, 3), dtype=np.uint8)
    shadows = np.zeros((512, 512, 4), dtype=np.uint8)
    for i, path in enumerate(files):
        for j, (color, geo, mask) in enumerate(bake_variant(TreeModel(path), pine_tex, i == 3)):
            shadows[i * 128 : (i + 1) * 128, j * 64 : (j + 1) * 64] = np.rint(mask * 255).astype(np.uint8)
            # Dilate visible RGB and geometry across the full tile without increasing alpha coverage.
            _, near = distance_transform_edt(color[:, :, 3] == 0, return_indices=True)
            for tile, atlas in ((color, albedo), (geo, normals)):
                tile[:, :, :3] = tile[near[0], near[1], :3]
                atlas[i * 256 : (i + 1) * 256, j * 128 : (j + 1) * 128] = np.clip(np.rint(tile[:, :, : atlas.shape[2]] * 255), 0, 255).astype(np.uint8)
    Image.fromarray(albedo).save(out / "conifer_projection.png")
    Image.fromarray(normals).save(out / "conifer_geometry.png")
    Image.fromarray(shadows).save(out / "conifer_shadow.png")


def build_models(out):
    models = []
    for i, kind in enumerate(("pine", "fir", "shared")):
        path = out / f"conifer_{i}.glb"
        model, source = TreeModel(MODELS / "colorado_conifer" / path.name), source_stem(i)
        wood, needles = (source[5:], [model.load(j) for j in range(9, 13)]) if kind == "shared" else Crown(model).build(kind)
        stem, twigs, parent_uv = joined_stem(i, source, wood)
        serialize(model, stem, twigs, needles, parent_uv, path)
        models.append(path)
    return models


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="A separate directory for staged models and atlases")
    dest = require_staging_output_dir(parser, parser.parse_args().output)
    out, atlas = dest / "colorado_conifer", dest / "impostors"
    out.mkdir(parents=True, exist_ok=True)
    atlas.mkdir(parents=True, exist_ok=True)
    files = build_models(out)
    files.append(MODELS / "ph_fir_sapling/fir_sapling.glb")
    build_atlas(files, atlas)
    print(f"Wrote three joined crowns and three atlases to {dest}")


if __name__ == "__main__":
    main()
