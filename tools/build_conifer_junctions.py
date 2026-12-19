"""Join the three Colorado conifer trunks and their primary branches.

All coordinates are in source meters. The structural chart is periodic in U
(one turn), with V measured up the trunk. It is independent of both bark
charts. Called by tools/build_conifers.py during the offline asset build.
"""

from dataclasses import dataclass
from pathlib import Path

import numpy as np
from scipy.sparse import coo_matrix, csgraph
from scipy.spatial import Delaunay

from _mesh_common import (
    COLLAR_MAX_SECTION, MeshBuilder, bridge_rings, compute_triangle_angles,
    connected_components, cubic_shoulder, norm, pack_collar_uv2,
    refine_ring, unit, unpack_collar_uv2,
)

METERS_PER_V = 1.47
# Component counts and provenance IDs for the template trunks in colorado_conifer_sources.npz.
SHARED_CROWN_BRANCH_COUNT = 138
SHARED_CROWN_PRIMARY_WHORL_COUNT = 83
SHARED_CROWN_APICAL_COUNT = 4
SHARED_CROWN_DETACHED_SPUR_IDS = (114, 122, 130, 132, 133)  # Short spurs lacking a supporting parent.
PRIMARY_BRANCH_TRIANGLE_COUNT = 32  # 4-sided x 4-segment primary tube from Crown.tube.
LATERAL_TWIG_TRIANGLE_COUNT = 6  # 3-sided x 1-segment lateral twig from Crown.tube.
EXPECTED_TRUNK_INSERTIONS = (135, 163, 115)
DETACHED_TWIG_CONNECTIONS = ({34: 46}, {}, {7: 18, 14: 25, 38: 75, 39: 75, 45: 130})


def source_stem(index):
    """Original GLB accessors: pine/fir share bole 0..4; shared form adds authored branches 5..8."""
    with np.load(Path(__file__).with_name("colorado_conifer_sources.npz")) as archive:
        key = "shared" if index == 2 else "common"
        return [archive[key + str(i)] for i in range(9 if index == 2 else 5)]


def ends(positions_m, faces):
    _, ids, inv = np.unique(np.round(positions_m, 6), axis=0, return_index=True, return_inverse=True)
    ff = inv.ravel()[faces]
    edge_pairs = np.stack([ff.ravel(), np.roll(ff, -1, axis=1).ravel()], 1)
    edge_set = set(map(tuple, edge_pairs))
    boundary = {i: j for i, j in edge_pairs if (j, i) not in edge_set}
    loops = []
    while boundary:
        start, row = min(boundary), []
        while start in boundary:
            row.append(ids[start])
            start = boundary.pop(start)
        loops.append(np.array(row))
    return loops


class Tube:
    """The bole, leader, or one tapered bough and its centerline."""

    def __init__(self, ring_positions_m, ring_vertex_ids, face_ids, tag):
        self.ring_positions_m = np.asarray(ring_positions_m)
        self.ring_sides = self.ring_positions_m.shape[1]
        if ring_vertex_ids is not None:
            ring_vertex_ids = np.asarray(ring_vertex_ids)
            if len(ring_vertex_ids) != len(self.ring_positions_m):
                raise ValueError("ring_vertex_ids row count must match ring_positions_m")
        self.ring_vertex_ids = ring_vertex_ids
        self.centerline_m = self.ring_positions_m.mean(1)
        self.radii_m = norm(self.ring_positions_m - self.centerline_m[:, None, :]).mean(1)
        self.segment_lengths_m = norm(np.diff(self.centerline_m, axis=0))
        self.arc_lengths_m = np.r_[0.0, self.segment_lengths_m.cumsum()]
        self.face_ids = np.asarray(face_ids, dtype=int)
        self.tag = tag

    @classmethod
    def ordered(cls, face_ids, triangles, positions_m, tag):
        ids = np.unique(triangles[face_ids])
        # Each source section repeats the seam vertex.
        ring_sides = int(np.where(norm(positions_m[ids] - positions_m[ids[0]]) < 1e-5)[0][1])
        rings = ids.reshape(-1, ring_sides + 1)
        return cls(positions_m[rings[:, :-1]], rings, face_ids, tag)

    def project(self, query_points_m):
        offset = query_points_m[:, None, :] - self.centerline_m[:-1]
        seg_vec = np.diff(self.centerline_m, axis=0)
        frac = np.minimum(1.0, np.maximum(0.0, (offset * seg_vec).sum(-1) / self.segment_lengths_m**2))
        delta_m = offset - frac[:, :, None] * seg_vec[None]
        radius_m = self.radii_m[:-1] + frac * np.diff(self.radii_m)
        dist_m = norm(delta_m)
        idx, row = np.argmin(dist_m, axis=1), np.arange(len(offset))
        return np.c_[self.arc_lengths_m[idx] + frac[row, idx] * self.segment_lengths_m[idx], dist_m[row, idx], radius_m[row, idx], dist_m[row, idx] - radius_m[row, idx]]


@dataclass
class TrunkStock:
    positions_m: np.ndarray
    normals: np.ndarray
    uv: np.ndarray
    triangles: np.ndarray
    trunk: Tube
    stubs: list
    primaries: list
    secondary_face_ids: np.ndarray


@dataclass
class PreparedTrunk:
    stock: TrunkStock
    structural_uv: np.ndarray
    basal_face_ids: list
    cuts: list


def extract_three_sided_branch(positions_m, uv, triangles, face_ids, branch_index):
    """Read distinct tapering three-sided sections of the shared crown across UV splits."""
    group = triangles[face_ids]
    ids = np.unique(group)
    loops = ends(positions_m, group)
    loops.sort(key=lambda q: -norm(positions_m[q] - positions_m[q].mean(0)).mean())

    def ordered_ring(ring_ids):
        return ring_ids[np.argsort(uv[ring_ids, 1])]

    rows = [ordered_ring(loops[0])]
    for u_key in np.unique(uv[ids, 0])[1:-1]:
        sub = ids[uv[ids, 0] == u_key]
        if (len(sub) == 3 and not np.isin(sub, np.concatenate(loops)).any()
                and norm(positions_m[sub] - positions_m[sub].mean(0)).mean() <= norm(positions_m[rows[-1]] - positions_m[rows[-1]].mean(0)).mean()
                and len(np.unique(positions_m[sub], axis=0)) == 3
                and not np.array_equal(positions_m[ordered_ring(sub)], positions_m[rows[-1]])):
            rows.append(ordered_ring(sub))
    rows.append(ordered_ring(loops[1]))
    ring_ids = np.array(rows)
    radial = positions_m[ring_ids[0]] - positions_m[ring_ids[0]].mean(0)
    axis = positions_m[ring_ids[1]].mean(0) - positions_m[ring_ids[0]].mean(0)
    if np.cross(radial, np.roll(radial, -1, axis=0)).sum(0) @ axis < 0:
        ring_ids = ring_ids[:, ::-1]
    return Tube(positions_m[ring_ids], ring_ids, face_ids, ("live", branch_index))


def stock(index, source, wood):
    """Recover the authored hierarchy and continue the taper up the leader."""
    positions_m, normals, uv = [source[k].astype(float) for k in (0, 1, 3)]
    triangles = source[4].reshape(-1, 3).astype(int)
    groups = connected_components(positions_m, triangles)
    trunk = Tube.ordered(groups[0], triangles, positions_m, ("stem", 0))
    stubs = [Tube.ordered(j, triangles, positions_m, ("stub", k)) for k, j in enumerate(groups[1:], 1)]
    wood_pos_m, wood_uv = [wood[k].astype(float) for k in (0, 2)]
    wood_faces = wood[3].reshape(-1, 3).astype(int)
    tips = connected_components(wood_pos_m, wood_faces, weld_decimals=6 if index == 2 else None)

    if index == 2:
        branches = [extract_three_sided_branch(wood_pos_m, wood_uv, wood_faces, j, k) for k, j in enumerate(tips)]
        if len(branches) != SHARED_CROWN_BRANCH_COUNT:
            raise ValueError("Unrecognized shared crown")
        primaries = branches[:SHARED_CROWN_PRIMARY_WHORL_COUNT] + branches[-SHARED_CROWN_APICAL_COUNT:]
        # Register the upper bole to the actual branch centers, preserving the unbranched lower bole.
        rings = trunk.ring_vertex_ids
        pts = positions_m[rings].copy()
        controls = np.vstack([trunk.centerline_m[trunk.centerline_m[:, 1] < 6.0], np.stack([br.centerline_m[0] for br in primaries])[:-3]])
        for dim in (0, 2):
            pts[:, :, dim] += (np.interp(trunk.centerline_m[:, 1], controls[:, 1], controls[:, dim]) - trunk.centerline_m[:, dim])[:, None]
        positions_m[rings] = pts
        trunk = Tube(pts[:, :-1], rings, trunk.face_ids, ("stem", 0))
        leader = primaries.pop()
        ext_centers_m = np.vstack([trunk.centerline_m[-1], leader.centerline_m[2:]])
        ext_radii_m = np.r_[trunk.radii_m[-1], leader.radii_m[2:]]

        for spur_id in SHARED_CROWN_DETACHED_SPUR_IDS:
            branch = branches[spur_id]
            origin_m = np.array([np.interp(branch.centerline_m[0, 1], trunk.centerline_m[:, 1], col) for col in trunk.centerline_m.T])
            if trunk.project(branch.centerline_m[:1])[0, -1] >= 0:
                prepended_m = branch.ring_positions_m[0] - branch.centerline_m[0] + origin_m
                branch = Tube(np.vstack([prepended_m[None], branch.ring_positions_m]), None, branch.face_ids, branch.tag)
            primaries.append(branch)
        secondary_ids = [j for j in range(len(tips)) if j not in {b.tag[1] for b in primaries + [leader]}]
    else:
        primaries = [Tube.ordered(j, wood_faces, wood_pos_m, ("live", k)) for k, j in enumerate(tips) if len(j) == PRIMARY_BRANCH_TRIANGLE_COUNT]
        leader = Tube.ordered(tips[-1], wood_faces, wood_pos_m, ("leader", 0))
        ext_centers_m = np.vstack([trunk.centerline_m[-1], leader.centerline_m[1:]])
        ext_radii_m = np.r_[trunk.radii_m[-1], leader.radii_m[1:]]
        secondary_ids = [j for j, ix in enumerate(tips) if len(ix) == LATERAL_TWIG_TRIANGLE_COUNT]

    # Continue the unbroken leader up to the source's last terminal ring.
    sides, rows, new_faces = trunk.ring_sides, [trunk.ring_vertex_ids[-1]], []
    for center_m, radius_m in zip(ext_centers_m[1:], ext_radii_m[1:]):
        ring_m = (positions_m[trunk.ring_vertex_ids[-1]] - trunk.centerline_m[-1]) * radius_m / trunk.radii_m[-1] + center_m
        ring_uv = uv[trunk.ring_vertex_ids[-1]] + [0.0, (center_m[1] - trunk.centerline_m[-1, 1]) / METERS_PER_V]
        ids = np.arange(len(positions_m), len(positions_m) + sides + 1)
        start, end = rows[-1][:-1], ids[:-1]
        idx = np.stack([start, start + 1, end + 1, start, end + 1, end], 1).reshape(-1, 3)
        positions_m, uv, normals = np.vstack([positions_m, ring_m]), np.vstack([uv, ring_uv]), np.vstack([normals, normals[trunk.ring_vertex_ids[-1]]])
        new_faces.extend(range(len(triangles), len(triangles) + len(idx)))
        triangles = np.vstack([triangles, idx])
        rows.append(ids)

    full_rings = np.vstack([trunk.ring_vertex_ids, np.stack(rows[1:])])
    extended_trunk = Tube(positions_m[full_rings[:, :-1]], full_rings, np.r_[trunk.face_ids, new_faces], ("stem", 0))
    return TrunkStock(positions_m, normals, uv, triangles, extended_trunk, stubs, primaries, np.concatenate([tips[i] for i in secondary_ids]))


def prepare(index, source, wood):
    trunk_stock = stock(index, source, wood)
    trunk = trunk_stock.trunk
    structural_uv = trunk_stock.uv.copy()
    structural_uv[trunk.ring_vertex_ids, 1] = trunk.arc_lengths_m[:, None]
    cuts, basal_face_ids = [], []
    for branch in trunk_stock.stubs + trunk_stock.primaries:
        if branch.tag[0] == "stub" and trunk.project(branch.centerline_m[:1])[0, -1] >= 0:
            basal_face_ids.extend(branch.face_ids)
            continue
        cut, err = shoot(trunk, branch, trunk_stock.positions_m, trunk_stock.triangles, structural_uv)
        if err == "terminal":
            inserted_m = np.insert(branch.ring_positions_m, len(branch.ring_positions_m) - 1, (branch.ring_positions_m[-1] + branch.ring_positions_m[-2]) * 0.5, axis=0)
            branch = Tube(inserted_m, None, branch.face_ids, branch.tag)
            cut, err = shoot(trunk, branch, trunk_stock.positions_m, trunk_stock.triangles, structural_uv)
        if err:
            raise ValueError(f"{index} {branch.tag} has no sound insertion ({err})")
        if branch.tag[0] == "live":
            branch.face_ids = np.empty(0, dtype=int)
        cuts.append(cut)
    cuts.sort(key=lambda cut_info: cut_info["knot"][1])
    return PreparedTrunk(trunk_stock, structural_uv, basal_face_ids, cuts)


def axial(pos_m, root_uv, fraction=1):
    """Transport grain along the measured taper, cutting the upper branch seam."""
    ring_count, col_count = pos_m.shape[:2]
    u_coords = np.c_[np.zeros(ring_count), norm(np.diff(pos_m, axis=1)).cumsum(1)]
    u_coords -= u_coords[:, (col_count // 2) : (col_count // 2 + 1)]
    v_coords = -np.r_[0.0, norm(np.diff(pos_m, axis=0)).mean(1).cumsum()]
    chart = np.stack([u_coords + root_uv[col_count // 2, 0], np.broadcast_to(v_coords[:, None] + root_uv[col_count // 2, 1], u_coords.shape)], axis=2)
    if fraction == 0:
        return chart
    # Restrict continuous integration to inner underside; fade correction with distance along limb [D].
    lo, hi = col_count // 2 - fraction, col_count // 2 + fraction + 1
    cols = np.arange(col_count)
    interp_delta = np.stack([np.interp(cols, cols[lo:hi], d) for d in (root_uv[lo:hi] - chart[0, lo:hi]).T], axis=-1)
    return chart + interp_delta[None] * np.exp(v_coords[:, None, None] / (u_coords[0, hi - 1] - u_coords[0, lo]))


def check_stem(positions_m, faces):
    """Closing the periodic chart must leave a single consistently wound trunk."""
    _, ids = np.unique(positions_m, axis=0, return_inverse=True)
    tri = ids.ravel()[faces]
    edges = np.stack([tri.ravel(), np.roll(tri, -1, axis=1).ravel()], axis=1)
    if len(np.unique(edges, axis=0)) != len(edges):
        raise ValueError("Repeated oriented stem edge")
    graph = coo_matrix((np.ones(len(edges)), edges.T), shape=(ids.max() + 1,) * 2)
    if csgraph.connected_components(graph, directed=False, return_labels=False) != 1:
        raise ValueError("Separated limb")


def delta(uv, origin):
    diff = uv - origin
    diff[..., 0] = (diff[..., 0] + 0.5) % 1.0 - 0.5
    return diff


def eval_trunk_surface_m(trunk, chart_pts):
    """Evaluate 3D bole positions (meters) from periodic (u_turn, arc_length_m) coordinates."""
    x = (chart_pts[:, 0] % 1.0) * trunk.ring_sides
    y = np.interp(chart_pts[:, 1], trunk.arc_lengths_m, np.arange(len(trunk.arc_lengths_m)))
    i, j = np.minimum(np.floor(y).astype(int), len(trunk.arc_lengths_m) - 2), np.floor(x).astype(int)
    u, v = (x - j)[:, None], (y - i)[:, None]
    q = np.minimum(u, v)
    return (1.0 - np.maximum(u, v)) * trunk.ring_positions_m[i, j] + q * trunk.ring_positions_m[i + 1, (j + 1) % trunk.ring_sides] + (v - q) * trunk.ring_positions_m[i + 1, j] + (u - q) * trunk.ring_positions_m[i, (j + 1) % trunk.ring_sides]


def cross_at(trunk, triangles, positions_m, uv, branch):
    """Intersect branch centerline segments against the bole surface mesh."""
    tri_pts = positions_m[triangles[trunk.face_ids]]
    vert_a, edge_e, edge_f = tri_pts[:, 0], tri_pts[:, 1] - tri_pts[:, 0], tri_pts[:, 2] - tri_pts[:, 0]
    face_norm = np.cross(edge_e, edge_f)
    for seg_i, (start_m, end_m) in enumerate(zip(branch.centerline_m[:-1], branch.centerline_m[1:])):
        seg_dir = end_m - start_m
        det = face_norm @ seg_dir
        det[det == 0] = np.nan
        rel = start_m - vert_a
        t = -np.sum(rel * face_norm, axis=1) / det
        cross_rd = np.cross(rel, seg_dir)
        u, v = -np.sum(cross_rd * edge_f, axis=1) / det, np.sum(cross_rd * edge_e, axis=1) / det
        hits = np.where((t >= 0) & (t < 1) & (det > 0) & (u >= 0) & (v >= 0) & (u + v <= 1))[0]
        if len(hits) == 0:
            continue
        k = hits[0]
        tri_uv = uv[triangles[trunk.face_ids[k]]]
        loc = np.array([1.0 - u[k] - v[k], u[k], v[k]]) @ tri_uv
        jacobian = np.linalg.solve(tri_uv[1:] - tri_uv[:1], tri_pts[k, 1:] - tri_pts[k, :1])
        return seg_i, t[k], loc, jacobian, unit(face_norm[k]), unit(seg_dir)
    return None


def shoot(trunk, branch, positions_m, triangles, uv):
    cut = cross_at(trunk, triangles, positions_m, uv, branch)
    if cut is None:
        return None, "miss"
    i, t, knot, jacobian, normal, axis = cut
    interp_rad_m = (1.0 - t) * branch.radii_m[i] + t * branch.radii_m[i + 1]
    j = i + 1
    clearance_m = trunk.project(branch.ring_positions_m.reshape(-1, 3))[:, -1].reshape(len(branch.centerline_m), -1).min(1)
    while j < len(branch.centerline_m) - 1 and clearance_m[j] < interp_rad_m:
        j += 1
    if clearance_m[j] <= 0:
        return None, "inside"
    if j == len(branch.centerline_m) - 1 and len(branch.centerline_m) == 4:
        j -= 1
    if j >= len(branch.centerline_m) - 1:
        return None, "terminal"
    exposed_m = (refine_ring(branch.ring_positions_m[j]) if branch.tag[0] == "stub" or branch.ring_sides == 3 else branch.ring_positions_m[j]) - branch.centerline_m[j]
    radial_dirs = unit(exposed_m - (exposed_m @ axis)[:, None] * axis)
    basis_x = unit(np.cross(axis, np.array([1.0, 0.0, 0.0]) if abs(axis[0]) < 0.8 else np.array([0.0, 1.0, 0.0])))
    basis_y = np.cross(axis, basis_x)
    phase_rad = np.arange(len(radial_dirs)) * 2.0 * np.pi / len(radial_dirs)
    phi_rad = np.angle(np.exp(1j * (np.arctan2(radial_dirs @ basis_y, radial_dirs @ basis_x) - phase_rad)).mean()) + phase_rad
    ring_dirs = np.outer(basis_x, np.cos(phi_rad)).T + np.outer(basis_y, np.sin(phi_rad)).T
    opening_rad_m = max(branch.radii_m[i], interp_rad_m)
    pinv_j = np.linalg.pinv(jacobian)
    chart_offsets = (ring_dirs - (ring_dirs @ normal / (normal @ axis))[:, None] * axis) @ pinv_j * opening_rad_m
    chart_basis = np.stack([(basis_x - normal @ basis_x / (normal @ axis) * axis) @ pinv_j, (basis_y - normal @ basis_y / (normal @ axis) * axis) @ pinv_j]) * opening_rad_m
    if np.linalg.det(chart_basis) <= 0:
        return None, "reversed"
    return {"j": j, "b": branch, "knot": knot, "r": opening_rad_m, "outer": chart_offsets + knot, "Q": chart_offsets, "inv": np.linalg.inv(chart_basis)}, None


def range2(cut_info, chart_pts):
    return np.sum((delta(chart_pts, cut_info["knot"]) @ cut_info["inv"]) ** 2, axis=-1)


def _triangulate_perforated_wall(prepared, builder, lower_ring, top_ring, tex_fn):
    """Perforate the upper bole wall around every branch opening and Delaunay-triangulate."""
    trunk, uv, cuts = prepared.stock.trunk, prepared.structural_uv, prepared.cuts
    along = np.r_[0.0, np.cumsum(trunk.segment_lengths_m / ((trunk.radii_m[:-1] + trunk.radii_m[1:]) * np.pi))]
    rim = trunk.ring_vertex_ids[lower_ring : top_ring + 1, :-1].ravel()
    retain = np.ones(len(rim), bool)
    for cut_info in cuts:
        n_sides = len(cut_info["outer"])
        cut_info["back"] = cut_info["knot"] + cut_info["Q"] * (1.0 + 2.0 * np.sin(np.pi / n_sides))
        retain &= range2(cut_info, uv[rim]) > (1.0 + 1.5 * np.sin(np.pi / n_sides)) ** 2
    if not (retain[: trunk.ring_sides].all() and retain[-trunk.ring_sides :].all()):
        raise ValueError("Cut crosses end ring")
    rim = rim[retain]
    wall, ids = uv[rim], rim.tolist()

    for k in range(lower_ring, top_ring):
        sub_count = int(np.ceil((along[k + 1] - along[k]) * trunk.ring_sides / 4.0))
        if sub_count <= 1:
            continue
        rows = np.linspace(trunk.arc_lengths_m[k], trunk.arc_lengths_m[k + 1], sub_count + 1)[1:-1]
        lattice = np.stack(np.meshgrid(np.arange(trunk.ring_sides) / trunk.ring_sides, rows), axis=-1).reshape(-1, 2)
        ok = np.ones(len(lattice), bool)
        for cut_info in cuts:
            ok &= range2(cut_info, lattice) > (1.0 + 2.5 * np.sin(np.pi / len(cut_info["outer"]))) ** 2
        coords = lattice[ok]
        ids.extend(builder.add_vertex(x.tolist(), u.tolist()) for x, u in zip(eval_trunk_surface_m(trunk, coords), tex_fn(coords)))
        wall = np.vstack([wall, coords])

    for cut_info in cuts:
        cut_info["wallstart"] = len(ids)
        branch = cut_info["b"]
        for ring_name in ("outer", "back") if branch.tag[0] == "stub" or branch.ring_sides == 3 else ("outer",):
            coords = cut_info[ring_name]
            if ring_name == "back":
                for other in cuts:
                    if other is not cut_info:
                        coords = coords[range2(other, coords) > (1.0 + np.sin(np.pi / len(other["outer"]))) ** 2]
            xyz_m, coords = eval_trunk_surface_m(trunk, coords), coords.copy()
            coords[:, 0] %= 1.0
            ids.extend(builder.add_vertex(x.tolist(), u.tolist()) for x, u in zip(xyz_m, tex_fn(coords)))
            wall = np.vstack([wall, coords])

    tile = np.vstack([wall - [1.0, 0.0], wall, wall + [1.0, 0.0]])
    simplices = Delaunay(np.stack([tile[:, 0], np.interp(tile[:, 1], trunk.arc_lengths_m, along)], axis=1)).simplices
    mid = tile[simplices].mean(1)
    mask = (mid[:, 0] >= 0.0) & (mid[:, 0] < 1.0)
    owner = np.full(len(ids), -1, dtype=int)
    for cut_idx, cut_info in enumerate(cuts):
        owner[cut_info["wallstart"] : cut_info["wallstart"] + len(cut_info["outer"])] = cut_idx
    corner_cut_owners = owner[simplices % len(ids)]
    mask &= (corner_cut_owners[:, 0] < 0) | np.any(corner_cut_owners != corner_cut_owners[:, :1], axis=1)

    copies = {}

    def placed(tile_idx):
        if tile_idx not in copies:
            tile_wrap, local_idx = divmod(tile_idx, len(ids))
            vert_id = ids[local_idx]
            copies[tile_idx] = vert_id if tile_wrap == 1 else builder.add_vertex(
                np.asarray(builder.positions_m[vert_id]).tolist(), (np.asarray(builder.uvs[vert_id]) + [tile_wrap - 1, 0.0]).tolist()
            )
        return copies[tile_idx]

    return [[placed(i) for i in face] for face in simplices[mask]]


def _build_branch_shoulders(prepared, builder, remove_mask, tex_fn):
    """Loft cubic collars and distal rings for every branch insertion."""
    trunk = prepared.stock.trunk
    for cut_info in prepared.cuts:
        branch, j, coords = cut_info["b"], cut_info["j"], cut_info["outer"]
        mouth_m, back_m = eval_trunk_surface_m(trunk, coords), eval_trunk_surface_m(trunk, cut_info["back"])
        stride = 2 if branch.tag[0] == "stub" or branch.ring_sides == 3 else 1
        eye_m = refine_ring(branch.ring_positions_m[j]) if stride == 2 else branch.ring_positions_m[j]
        next_ring_m = refine_ring(branch.ring_positions_m[j + 1]) if stride == 2 else branch.ring_positions_m[j + 1]
        n_sides = len(eye_m)
        order = (np.arange(n_sides + 1) + stride * (int(np.argmax(mouth_m[:, 1])) // stride)) % n_sides
        loft_m = cubic_shoulder(mouth_m, back_m, eye_m, next_ring_m, 4 if branch.tag[0] == "stub" else 2)[:, order]
        cut_info["centerline"] = np.vstack([loft_m[:, :-1].mean(1), branch.centerline_m[j + 1 :]])
        stretch = np.array([2.0 * np.pi * np.interp(cut_info["knot"][1], trunk.arc_lengths_m, trunk.radii_m), -METERS_PER_V])
        tx = axial(loft_m, tex_fn(coords)[order] * stretch, 1) / stretch
        if np.any(np.linalg.det(np.stack([tx[:-1, 1:] - tx[:-1, :-1], tx[1:, :-1] - tx[:-1, :-1]], axis=2)) <= 0):
            tx = axial(loft_m, tex_fn(coords)[order] * stretch, 0) / stretch
        remove_mask[branch.face_ids] = True
        cut_info["triangles"] = []

        prev = None
        ap, ctr = tex_fn(coords)[order], tex_fn(cut_info["knot"][None])[0]
        arclength_m = np.r_[0.0, norm(np.diff(loft_m[:, :-1], axis=0)).mean(1).cumsum()]
        parent = ctr + (ap[None] - ctr) * (cut_info["r"] / (cut_info["r"] + arclength_m))[:, None, None]
        for i, (ring_m, chart) in enumerate(zip(loft_m, tx)):
            indices = range(0, n_sides + 1, stride if i == len(loft_m) - 1 else 1)
            section_idx = round(COLLAR_MAX_SECTION * i / (len(loft_m) - 1))
            row = [builder.add_vertex(ring_m[v].tolist(), chart[v].tolist(), pack_collar_uv2(parent[i, v], section_idx)) for v in indices]
            if prev is not None:
                bridge_rings(prev, row, cut_info["triangles"])
            prev = row

        origin_u, end_v = tx[-1, n_sides // 2, 0], np.mean(tx[-1, :, 1])
        for ring_idx in range(j + 1, len(branch.centerline_m)):
            ring_m = branch.ring_positions_m[ring_idx, order[::stride] // stride]
            width_m = np.r_[0.0, norm(np.diff(ring_m, axis=0)).cumsum()]
            end_v += branch.segment_lengths_m[ring_idx - 1] / -stretch[1]
            texs = np.stack([(width_m - width_m[len(width_m) // 2]) / stretch[0] + origin_u, np.ones_like(width_m) * end_v], axis=1)
            row = [builder.add_vertex(x.tolist(), u.tolist()) for x, u in zip(ring_m, texs)]
            for col in range(len(row) - 1):
                cut_info["triangles"].extend([[prev[col], row[col + 1], row[col]], [prev[col], prev[col + 1], row[col + 1]]])
            prev = row


def join(index, source, wood):
    """Triangulate the perforated bole and bridge each rim to its original branch."""
    prepared = prepare(index, source, wood)
    trunk_stock, trunk = prepared.stock, prepared.stock.trunk
    lower_ring = 3  # Preserve all four basal rings for runtime fluting.
    top_ring = min(len(trunk.arc_lengths_m) - 1, int(np.searchsorted(trunk.arc_lengths_m, max(c["outer"][:, 1].max() for c in prepared.cuts))) + 1)
    remove_mask = np.zeros(len(trunk_stock.triangles), bool)
    remove_mask[prepared.basal_face_ids] = True
    remove_mask[trunk.face_ids[2 * trunk.ring_sides * lower_ring : 2 * trunk.ring_sides * top_ring]] = True

    builder = MeshBuilder(trunk_stock.positions_m.tolist(), trunk_stock.uv.tolist())

    def tex_fn(chart_pts):
        return np.stack([chart_pts[:, 0], np.interp(chart_pts[:, 1], trunk.arc_lengths_m, trunk_stock.uv[trunk.ring_vertex_ids[:, 0], 1])], -1)

    wall_faces = _triangulate_perforated_wall(prepared, builder, lower_ring, top_ring, tex_fn)
    _build_branch_shoulders(prepared, builder, remove_mask, tex_fn)

    positions_out_m = np.asarray(builder.positions_m, dtype="f4")
    uv_out = np.asarray(builder.uvs, dtype="f4")
    uv2_out = np.zeros_like(uv_out)
    for vert_id, packed_uv in builder.uv2.items():
        uv2_out[vert_id] = packed_uv
    faces_out = np.vstack([trunk_stock.triangles[~remove_mask], wall_faces] + [c["triangles"] for c in prepared.cuts])
    return trunk_stock, positions_out_m, uv_out, uv2_out, faces_out, int((~remove_mask).sum()), prepared.cuts


def attach(index, twigs, cuts):
    """Rotate detached basal twig rings to meet their parent primary centerline."""
    positions_m, normals, uv, faces = twigs
    groups = connected_components(positions_m, faces, weld_decimals=6)
    ring_stride = 3 if index == 2 else 4
    for twig_idx, parent_live_idx in DETACHED_TWIG_CONNECTIONS[index].items():
        parent_line_m = next(c for c in cuts if c["b"].tag == ("live", parent_live_idx))["centerline"]
        branch_verts = np.unique(faces[groups[twig_idx]])
        row, next_row = branch_verts[:ring_stride], branch_verts[ring_stride : ring_stride * 2]
        old_m, tip_m = positions_m[row[:3]].mean(0), positions_m[next_row[:3]].mean(0)
        seg = parent_line_m[1:] - parent_line_m[:-1]
        t = np.clip(np.sum((old_m - parent_line_m[:-1]) * seg, axis=1) / norm(seg) ** 2, 0.0, 1.0)
        closest_pts = parent_line_m[:-1] + t[:, None] * seg
        base_m = closest_pts[norm(closest_pts - old_m).argmin()]
        before = unit(tip_m - old_m)
        if index == 2 and twig_idx in (7, 14):
            base_m = parent_line_m[-1] - unit(seg[-1]) * norm(positions_m[row] - old_m).mean()
        after = unit(tip_m - base_m)
        rot_axis, cosine = np.cross(before, after), float(before @ after)

        def rotate(vec, axis=rot_axis, cos_a=cosine):
            return vec + np.cross(axis, vec) + np.cross(axis, np.cross(axis, vec)) / (1.0 + cos_a)

        positions_m[row] = base_m + rotate(positions_m[row] - old_m)
        normals[row] = rotate(normals[row])
        uv[row] -= (uv[next_row] - uv[row]) * (norm(tip_m - base_m) / norm(tip_m - old_m) - 1.0)


def joined_stem(index, source, wood):
    """Return the perforated bole with parent UVs and the retained secondary tips."""
    trunk_stock, positions_out_m, uv_out, uv2_out, faces_out, wall0, cuts = join(index, source, wood)
    expected = EXPECTED_TRUNK_INSERTIONS[index]
    if len(cuts) != expected:
        raise ValueError(f"Expected {expected} trunk insertions")
    used, rev = np.unique(faces_out, return_inverse=True)
    qr, vr, fr = positions_out_m[used], uv_out[used], rev.reshape(-1, 3)

    face_normals, corner_angles_rad = compute_triangle_angles(qr, fr)
    _, weld = np.unique(qr, axis=0, return_inverse=True)
    weld = weld.ravel()
    agg = np.zeros((int(weld.max()) + 1, 3))

    xyz, uv_tri = qr[fr].astype("f8"), vr[fr].astype("f8")
    d_pos, d_uv = xyz[:, 1:] - xyz[:, :1], uv_tri[:, 1:] - uv_tri[:, :1]
    det_uv = np.linalg.det(d_uv)
    if not np.all(det_uv[wall0:] > 1e-12):
        raise ValueError("Folded branch chart")
    jacobian = np.zeros_like(d_pos)
    mask = np.abs(det_uv) > 1e-12
    jacobian[mask] = np.linalg.solve(d_uv[mask], d_pos[mask])
    along, across = unit(jacobian[:, 0]), unit(jacobian[:, 1])

    tangent, bitangent = np.zeros((len(qr), 3)), np.zeros((len(qr), 3))
    for j in range(3):
        weight = corner_angles_rad[:, j : j + 1]
        np.add.at(agg, weld[fr[:, j]], weight * face_normals)
        np.add.at(tangent, fr[:, j], weight * along)
        np.add.at(bitangent, fr[:, j], weight * across)

    nr = unit(agg)[weld]
    t = unit(tangent - (tangent * nr).sum(1)[:, None] * nr)
    tr = np.c_[t, np.where(np.sum(np.cross(nr, t) * bitangent, axis=1) < 0.0, -1.0, 1.0)]

    # Preserve source shading on the four complete lower rings, including seam duplicates.
    base = trunk_stock.trunk.ring_vertex_ids[:4].ravel()
    for i in np.flatnonzero(qr[:, 1] < 1.05):
        j = base[np.argmin(norm(trunk_stock.positions_m[base] - qr[i]) + norm(trunk_stock.uv[base] - vr[i]))]
        nr[i], tr[i] = trunk_stock.normals[j], source[2][j]

    if not (np.allclose(norm(nr), 1.0, rtol=1e-4) and np.allclose(norm(tr[:, :3]), 1.0, rtol=1e-4) and np.all(np.abs(tr[:, 3]) == 1.0)):
        raise ValueError("Invalid tangent frame")
    if np.min(np.sum(face_normals[wall0:] * nr[fr[wall0:]].mean(1), axis=1)) <= 0:
        raise ValueError("Inverted stem face")

    keep, ind = np.unique(wood[3].reshape(-1, 3)[trunk_stock.secondary_face_ids], return_inverse=True)
    twigs = [*(wood[j][keep] for j in (0, 1, 2)), ind.reshape(-1, 3).astype(wood[3].dtype)]
    attach(index, twigs, cuts)
    stem = [qr, nr.astype("f4"), tr.astype("f4"), vr, fr.astype(source[4].dtype)]
    check_stem(qr, fr)

    parent = uv2_out[used]
    chart, ring = unpack_collar_uv2(parent)
    if not np.isin(ring, np.arange(COLLAR_MAX_SECTION + 2)).all():
        raise ValueError("Invalid collar section")
    shoulder_faces = fr[(ring[fr] > 0).all(1)]
    if np.any(np.linalg.det(chart[shoulder_faces[:, 1:]] - chart[shoulder_faces[:, :1]]) <= 0):
        raise ValueError("Folded parent grain")
    return stem, twigs, parent
