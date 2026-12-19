"""Project both Colorado quaking aspens into an eight-view seasonal atlas.

Run from the repository root with the same dependencies as build_conifers.py.
Pass a staging directory outside godot/assets. Two 1K atlases are written under
its impostors folder.
"""

import argparse
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt

from _mesh_common import MODELS, ProjectPrimitive, TreeModel, project, prune_foliage_patches, require_staging_output_dir


def source(model):
    """Reproduce BakeRebasedAsset's vertical bounds, retaining the authored XZ origin."""
    primitives, materials = model.j["meshes"][0]["primitives"], model.j["materials"]
    names = [materials[p["material"]]["name"] for p in primitives]
    if names != ["AspenBark", "AspenDeadwood", "AspenLeaves"] or model.j["nodes"] != [{"name": "AspenTree", "mesh": 0}]:
        raise ValueError("Expected one untransformed aspen with bark, twig and leaf surfaces")

    vertices = [model.load(p["attributes"]["POSITION"]) for p in primitives]
    low_m, high_m = min(v[:, 1].min() for v in vertices), max(v[:, 1].max() for v in vertices)
    scale = 17.5 / (high_m - low_m)

    mesh = []
    for i, (prim, pts_m) in enumerate(zip(primitives, vertices)):
        attrs = prim["attributes"]
        ids = model.load(prim["indices"]).reshape(-1, 3)
        is_foliage = i == 2
        if is_foliage:
            pts_m, ids = prune_foliage_patches(pts_m, ids, keep_threshold=round(0.52 * 256), expand_scale=1.24)
        # The shared raster covers 10 by 20 m, top at 19.3 m (17.5 m tree spans rows 16..240).
        pts_m = pts_m * scale
        pts_m[:, 1] += 0.55 - low_m * scale
        mat = materials[prim["material"]]
        cutoff = float(mat["alphaCutoff"]) if mat.get("alphaMode") == "MASK" else 0.0
        mesh.append(ProjectPrimitive(
            pts_m, model.load(attrs["TEXCOORD_0"]), model.load(attrs["NORMAL"]),
            ids, model.base_color_image(prim["material"]), cutoff, is_foliage,
        ))
    return mesh


def project_layers(mesh, angle_deg):
    """Visible leaf coverage, bare branch coverage, and branch coverage under full leaf."""
    _, summer = project(mesh, angle_deg)
    bark, wood_normals = project(mesh[:2], angle_deg)
    leaves, leaf_normals = project(mesh[2:], angle_deg)
    # Store leaf-on and bare wood masks independently so mipmapped sums commute with seasonal blends.
    leaves[:, :, 3] = summer[:, :, 2] * summer[:, :, 3]
    wood_normals[:, :, 2] = summer[:, :, 3] - leaves[:, :, 3]
    if np.any(wood_normals[:, :, 2] > bark[:, :, 3] + 1e-6):
        raise ValueError("Leaf cover increased the visible area of wood")
    return (leaves, leaf_normals), (bark, wood_normals)


def build(dest):
    dest.mkdir(parents=True, exist_ok=True)
    albedo = np.zeros((1024, 1024, 4), dtype=np.uint8)
    geometry = np.zeros((1024, 1024, 3), dtype=np.uint8)
    for variant in range(2):
        mesh = source(TreeModel(MODELS / f"colorado_aspen/aspen_{variant}.glb"))
        for j in range(8):
            for layer, (color, normals) in enumerate(project_layers(mesh, j * 45)):
                row = variant + 2 * layer
                tile = np.s_[row * 256 : (row + 1) * 256, j * 128 : (j + 1) * 128]
                # Dilate color and normal across transparent texels without adding alpha area.
                _, near = distance_transform_edt(color[:, :, 3] == 0, return_indices=True)
                color[:, :, :3] = color[near[0], near[1], :3]
                normals[:, :, :2] = normals[near[0], near[1], :2]
                for atlas, data in ((albedo, color), (geometry, normals)):
                    atlas[tile] = np.rint(data[:, :, : atlas.shape[2]].clip(0, 1) * 255).astype(np.uint8)
    Image.fromarray(albedo).save(dest / "aspen_projection.png")
    Image.fromarray(geometry).save(dest / "aspen_geometry.png")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="A separate directory for staged atlases")
    build(require_staging_output_dir(parser, parser.parse_args().output) / "impostors")
