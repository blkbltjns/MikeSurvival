"""Join five-sided twig roots to their primary branch in its measured chart."""

import numpy as np
from scipy.spatial import Delaunay

from _mesh_common import (
    COLLAR_ZERO_WEIGHT_SECTION, TWIG_COLLAR_SECTION_STRIDE,
    extract_uv_rings, pack_collar_uv2, unit, unpack_collar_uv2,
)

# Source snag chart wraps U twice around a mean 0.89556 m circumference and spans 9.25 m per V unit.
SNAG_METERS_PER_U = 0.44778
SNAG_METERS_PER_V = 9.25


def _build_primary_axes(builder, primary):
    """Map primary-branch vertices to their stem ID and periodic (u, arc_length_m) coordinates."""
    origins, axes, charts = {}, {}, {}
    for stem_id, sections in primary.items():
        xyz_m = np.array([np.mean([builder.positions_m[i] for i in row[:-1]], axis=0) for row in sections])
        arc_lengths_m = np.r_[0.0, np.linalg.norm(np.diff(xyz_m, axis=0), axis=1).cumsum()]
        radii_m = []
        for j, row in enumerate(sections):
            radii_m.append(np.linalg.norm(np.array([builder.positions_m[i] for i in row[:-1]]) - xyz_m[j], axis=1).mean())
            for vert_id, u_frac in zip(row, np.linspace(0.0, 1.0, len(row))):
                origins[vert_id], charts[vert_id] = stem_id, np.array([u_frac, arc_lengths_m[j]])
        axes[stem_id] = (xyz_m, arc_lengths_m, radii_m)
    return origins, axes, charts


def _cut_twig_opening(builder, origins, charts, stem_id, impact, scale, start_rad):
    """Intersect an elliptical twig opening against primary faces and retriangulate the outside."""
    theta_rad = start_rad + np.arange(10) * (2.0 * np.pi / 10.0)
    nodes = np.column_stack((np.cos(theta_rad), np.sin(theta_rad)))
    rim, rim_verts, replacements = {}, {}, []

    for face in builder.faces:
        if origins.get(face[0]) != stem_id or not all(j in charts for j in face):
            replacements.append(face)
            continue
        chart = np.array([charts[j] for j in face])
        d = chart - impact
        d[:, 0] -= round(d[:, 0].mean())
        d /= scale
        if np.any(d.min(0) > 1.0) or np.any(d.max(0) < -1.0):
            replacements.append(face)
            continue

        basis = np.linalg.inv(np.c_[d, np.ones(3)])
        candidates = [v for v in nodes if (np.r_[v, 1.0] @ basis).min() >= -1e-9]
        for x, y in zip(d, np.roll(d, -1, axis=0)):
            edge = y - x
            coef_a, coef_b = edge @ edge, edge @ x
            disc = coef_b * coef_b - coef_a * (x @ x - 1.0)
            if disc >= 0.0:
                for frac in ((-coef_b - disc**0.5) / coef_a, (-coef_b + disc**0.5) / coef_a):
                    if 0.0 < frac < 1.0:
                        candidates.append(x + edge * frac)
        if not candidates and (np.sum(d * d, 1) > 1.0).all():
            replacements.append(face)
            continue

        coords = [x for x in d if x @ x > 1.0]
        indices = [vert_id for x, vert_id in zip(d, face) if x @ x > 1.0]
        outer_count = len(indices)
        pos_m = np.array([builder.positions_m[j] for j in face])
        st = np.array([builder.uvs[j] for j in face])
        unpacked_sources = unpack_collar_uv2(np.array([builder.uv2[j] for j in face]))[0] if all(j in builder.uv2 for j in face) else None

        for x in candidates:
            bary, key = np.r_[x, 1.0] @ basis, tuple(x.round(9))
            tx = bary @ st
            uv2 = pack_collar_uv2(bary @ unpacked_sources, COLLAR_ZERO_WEIGHT_SECTION) if unpacked_sources is not None else None
            if key not in rim:
                phase_rad = (np.arctan2(x[1], x[0]) - start_rad) % (2.0 * np.pi)
                rim[key] = (0.0 if phase_rad > 2.0 * np.pi - 1e-8 else phase_rad, bary @ pos_m, tx)
            dedup_key = (key, tuple(np.round(tx, 6)), None if uv2 is None else tuple(np.round(uv2, 6)))
            if dedup_key not in rim_verts:
                vert_id = builder.add_vertex(rim[key][1], tx, uv2)
                charts[vert_id], origins[vert_id], rim_verts[dedup_key] = bary @ chart, stem_id, vert_id
            indices.append(rim_verts[dedup_key])
            coords.append(x)

        if outer_count and len(indices) >= 3:
            for tri_local in Delaunay(np.array(coords)).simplices:
                if min(tri_local) < outer_count:
                    replacements.append([indices[j] for j in tri_local])

    builder.faces[:] = replacements
    return rim


def _loft_twig_collar(builder, positions_m, tri, keep, twig_rings, centers_m, radii_m, direction, origin_m, outer_radius_m, rim):
    """Loft a 4-section cubic collar from the cut primary rim onto the first exposed twig ring."""
    angles_rad, root_m, parent_uv = map(np.array, zip(*sorted(rim.values(), key=lambda row: row[0])))
    if len(root_m) < 10:
        raise ValueError("Incomplete twig rim")
    off = angles_rad / (2.0 * np.pi) * 5.0
    off[np.abs(off - off.round()) < 1.0e-7] = off[np.abs(off - off.round()) < 1.0e-7].round()

    # Keep the first exposed pentagonal section with room for its collar.
    stop = min(1 if ((centers_m[1] - root_m) @ direction).min() > 0.5 * outer_radius_m else 2, len(centers_m) - 2)
    keep[np.isin(tri, twig_rings[:stop]).any(1)] = False

    terminal_m = np.column_stack([np.interp(off, np.arange(6), col) for col in positions_m[twig_rings[stop]].T])
    dist_m = np.linalg.norm(terminal_m - root_m, axis=1, keepdims=True)
    ctrl_start = root_m + unit(origin_m - root_m) * np.minimum(dist_m / 3.0, outer_radius_m * 0.5)
    ctrl_end = terminal_m - unit(centers_m[stop + 1] - origin_m) * (dist_m / 3.0)
    t0 = np.linspace(0.0, 1.0, 5)[:, None, None]
    patch_m = (1.0 - t0) ** 3 * root_m + 3.0 * t0 * (1.0 - t0) ** 2 * ctrl_start + 3.0 * t0**2 * (1.0 - t0) * ctrl_end + t0**3 * terminal_m

    metric = np.array([SNAG_METERS_PER_U, SNAG_METERS_PER_V])
    anchor = parent_uv.mean(0)
    twig_anchor = anchor - [0.0, 1.0]
    prev = None
    arc_m = np.r_[0.0, np.linalg.norm(np.diff(patch_m, axis=0), axis=2).mean(1).cumsum()]
    for k, layer_m in enumerate(patch_m):
        frac = np.r_[angles_rad / (2.0 * np.pi), 1.0] - 0.5
        circumference_m = np.linalg.norm(np.roll(layer_m, -1, axis=0) - layer_m, axis=1).sum()
        texrow = twig_anchor + np.column_stack((circumference_m * frac, np.full(len(frac), -arc_m[k]))) / metric
        if k == len(patch_m) - 1:
            for j in range(6):
                builder.uvs[twig_rings[stop, j]] = texrow[np.abs(np.r_[off, 5.0] - j).argmin()]
            for j in range(len(off)):
                v0, v1 = int(off[j]), int(off[j + 1]) if j + 1 < len(off) else 5
                if v1 != v0:
                    builder.faces.append([prev[j], twig_rings[stop, v1], twig_rings[stop, v0]])
                builder.faces.append([prev[j], prev[j + 1], twig_rings[stop, v1]])
            break
        section_idx = k * TWIG_COLLAR_SECTION_STRIDE
        row = [
            builder.add_vertex(xyz_m, texrow[j], pack_collar_uv2(anchor + (parent_uv[j % len(parent_uv)] - anchor) * (outer_radius_m / (outer_radius_m + arc_m[k])), section_idx))
            for j, xyz_m in enumerate(np.vstack((layer_m, layer_m[0])))
        ]
        if prev is not None:
            for j in range(len(layer_m)):
                builder.faces.extend([[prev[j], prev[j + 1], row[j + 1]], [prev[j], row[j + 1], row[j]]])
        prev = row

    for k in range(stop + 1, len(twig_rings)):
        distal_arc_m = arc_m[-1] + np.linalg.norm(np.diff(centers_m[stop : k + 1], axis=0), axis=1).sum()
        for j, vert_id in enumerate(twig_rings[k]):
            builder.uvs[vert_id] = twig_anchor + np.array([(j / 5.0 - 0.5) * 2.0 * np.pi * radii_m[k], -distal_arc_m]) / metric


def join_twigs(positions_m, uv, tri, keep, builder, primary, branches):
    """Modify the primary skin and join every twig without disturbing the distal break."""
    origins, axes, charts = _build_primary_axes(builder, primary)
    source_faces = np.array([f for f in builder.faces if all(i in charts for i in f)])
    vert_a, vert_b, vert_c = np.array(builder.positions_m)[source_faces].transpose(1, 0, 2)
    edge1, edge2 = vert_b - vert_a, vert_c - vert_a
    valid_stems = np.array([origins[f[0]] for f in source_faces])

    for ids in sorted(branches, key=min):
        twig_rings = extract_uv_rings(ids, uv, 5)
        if not len(twig_rings):
            continue
        centers_m = positions_m[twig_rings[:, :-1]].mean(1)
        radii_m = np.linalg.norm(positions_m[twig_rings[:, :-1]] - centers_m[:, None], axis=2).mean(1)

        direction = unit(centers_m[1] - centers_m[0])
        h_vec = np.cross(direction, edge2)
        det, rel = (edge1 * h_vec).sum(1), centers_m[0] - vert_a
        q_vec = np.cross(rel, edge1)
        with np.errstate(divide="ignore", invalid="ignore"):
            u, v, t = (rel * h_vec).sum(1) / det, (q_vec * direction).sum(1) / det, (q_vec * edge2).sum(1) / det
        hits = np.where((u > -1e-6) & (v > -1e-6) & (u + v < 1.0 + 1e-6) & (det < -1e-8))[0]
        if not hits.size:
            raise ValueError("missing twig", ids[0])

        hit_idx = hits[np.abs(t[hits]).argmin()]
        stem_id = valid_stems[hit_idx]
        centerline_m, arc_lengths_m, primary_radii_m = axes[stem_id]
        impact = np.array([1.0 - u[hit_idx] - v[hit_idx], u[hit_idx], v[hit_idx]]) @ np.array([charts[j] for j in source_faces[hit_idx]])
        segment = int(np.clip(np.searchsorted(arc_lengths_m, impact[1]), 1, len(arc_lengths_m) - 1))
        axis = unit(centerline_m[segment] - centerline_m[segment - 1])
        origin_m = centers_m[0] + t[hit_idx] * direction
        spoke_m = origin_m - np.array([np.interp(impact[1], arc_lengths_m, col) for col in centerline_m.T])
        radial = unit(spoke_m - axis * (spoke_m @ axis))
        transverse = np.cross(axis, radial)
        outer_radius_m = radii_m[0]
        width_turns = outer_radius_m / (2.0 * np.pi * np.interp(impact[1], arc_lengths_m, primary_radii_m))
        # Face the opening into the twig axis; reserve an intact rim at both ends [D].
        height_m = min(outer_radius_m / (radial @ direction), 0.95 * impact[1], 0.95 * (arc_lengths_m[-1] - impact[1]))
        base_m = positions_m[twig_rings[1, :-1]] - centers_m[1]
        angular = unit(np.cross(unit(np.cross(direction, transverse)), direction))
        phase_rad = np.arctan2(base_m @ np.cross(direction, angular), base_m @ angular) - np.arange(5) * (2.0 * np.pi / 5.0)
        start_rad = np.angle(np.exp(1j * phase_rad).mean())

        rim = _cut_twig_opening(builder, origins, charts, stem_id, impact, np.array([width_turns, height_m]), start_rad)
        _loft_twig_collar(builder, positions_m, tri, keep, twig_rings, centers_m, radii_m, direction, origin_m, outer_radius_m, rim)
