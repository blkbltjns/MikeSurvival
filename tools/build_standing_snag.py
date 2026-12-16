"""Derive the standing snag from the intact shaft, preserving the wood material UV convention.

Run python tools/build_standing_snag.py out from the repository root with the
same packages as build_conifers.py. Inspect the staged model before replacing
godot/assets/models/pine_tree_1/pine_tree_1_snag_standing.glb.
"""
import argparse
import json
import struct
from pathlib import Path

import numpy as np
from scipy.sparse import coo_matrix, csgraph
from scipy.spatial import Delaunay

from build_conifers import ASSETS, MODELS, TreeModel, unit


def rings(ids, uv, sides):
    """Cross sections have one repeated vertex at the chart boundary."""
    rows = []
    for height in np.unique(uv[ids, 1])[::-1]:
        row = ids[uv[ids, 1] == height]
        if len(row) == sides + 1:
            rows.append(row[np.argsort(uv[row, 0])])
    return np.array(rows)


def components(pos, tri):
    # Join the source's UV cuts for connectivity only. The bole is largest,
    # followed by eight-sided limbs and then five-sided secondary twigs.
    _, inverse = np.unique(pos.round(5), axis=0, return_inverse=True)
    ids = inverse.ravel()[tri]
    edges = (ids.ravel(), np.roll(ids, 1, axis=1).ravel())
    count, labels = csgraph.connected_components(coo_matrix((np.ones(ids.size), edges)), directed=False)
    return sorted([np.where(labels[inverse.ravel()] == i)[0] for i in range(count)], key=len, reverse=True)


def refine(row):
    """Cubic midpoints of a closed section."""
    mid = .5625 * (row + np.roll(row, -1, 0)) - .0625 * (np.roll(row, 1, 0) + np.roll(row, -2, 0))
    return np.stack([row, mid], axis=1).reshape(len(row) * 2, -1)


def build(src):
    p, normals, uv = map(src.load, range(3))
    tri = src.load(3).reshape(-1, 3).astype(int)
    bole, *branches = components(p, tri)
    trunk = rings(bole, uv, 36)[:, :-1]
    limbs = [ids for ids in branches if len(rings(ids, uv, 8))]
    if trunk.shape != (47, 36) or len(limbs) != 22 or len(branches) != 56:
        raise ValueError('Expected the pine_tree_1 shaft with 22 limbs and 34 twigs')
    # Replace only the shaft side wall. Its terminal break and small twigs stay intact.
    keep = tri.max(1) > trunk.max()
    points, tex, faces = list(p), list(uv), []
    heights = p[trunk[:, 0], 1]
    centres = p[trunk].mean(axis=1)
    grain_length = 9.25  # metres per V in this mesh and the wood shader

    def vertex(x, t):
        points.append(x)
        tex.append(t)
        return len(points) - 1

    def bridge(a, b):
        # Stitch rows of unequal resolution in increasing angular order.
        i = j = 0
        n, m = len(a) - 1, len(b) - 1
        while i < n or j < m:
            if (i + 1) * m <= (j + 1) * n and i < n:
                faces.append([a[i], a[i + 1], b[j]])
                i += 1
            else:
                faces.append([a[i], b[j + 1], b[j]])
                j += 1

    def centre(h):
        return np.array([np.interp(h, heights, t) for t in centres.T]).T

    def unwrap(q):
        v = q - centre(q[1])
        return np.array([np.mod(np.arctan2(-v[2], v[0]) / np.pi, 2), q[1]])

    def surface(u, h):
        """Bilinear sample of the original shaft, U in half-turns and h in metres."""
        row = np.interp(h, heights, np.arange(len(heights)))
        i = np.floor(row).astype(int).clip(0, len(heights) - 2)
        col = np.mod(u * 18, 36)
        j = np.floor(col).astype(int)
        a = col - j

        def sample(k):
            return (1 - a)[..., None] * p[trunk[k, j]] + a[..., None] * p[trunk[k, (j + 1) % 36]]

        return (1 - row + i)[..., None] * sample(i) + (row - i)[..., None] * sample(i + 1)

    def clearance(x):
        c = centre(x[1])
        return np.linalg.norm(x - c) - np.linalg.norm(surface(*unwrap(x)) - c)

    def fracture(ids, rows, path, radius):
        # Reproducible art detail [D] in units of the local tip radius.
        rng = np.random.default_rng(ids[0])
        keep[np.isin(tri, np.setdiff1d(ids, rows)).any(1)] = False
        last = p[rows[-1, :-1]]
        direction = path[-1] - path[-2]
        axis = direction / np.linalg.norm(direction)
        c = last.mean(0)
        offsets = refine(last) - c
        angles = 2 * np.pi * np.arange(16) / 16
        lean = .62 * np.sin(angles + rng.uniform(0, 2 * np.pi))
        lengths = .95 + lean + rng.uniform(-.15, .70, 16)
        lengths[1::4] += rng.uniform(.65, 1.5, 4)
        lengths[1::2] *= 1.04
        rim = c + offsets * rng.uniform(.82, 1, (16, 1)) + np.outer(radius * lengths, axis)
        v0 = uv[rows[-1, 0], 1]

        def side(i, x):
            return vertex(x, [.25 * i / 16, v0 - ((x - c) @ axis) / grain_length])

        row = c + offsets + np.outer(radius * lengths * .19, axis)
        start = [side(i, x) for i, x in enumerate(row)]
        bridge(rows[-1], start + [side(16, row[0])])
        end = [side(i, x) for i, x in enumerate(rim)]
        bridge(start + [side(16, row[0])], end + [side(16, rim[0])])

        # A separate transverse chart carries the scan into the recessed break.
        ex = offsets[0] / np.linalg.norm(offsets[0])
        ey = np.cross(axis, ex)
        ey /= np.linalg.norm(ey)

        def across(x):
            return vertex(x, [.14 + np.dot(x - c, ex) / .75, v0 - np.dot(x - c, ey) / grain_length])

        inner = c + offsets * rng.uniform(.38, .62, (16, 1))
        inner += np.outer(radius * (.64 + .36 * lean + rng.uniform(-.25, .26, 16)), axis)
        core = c + axis * radius * .33
        for i in range(16):
            j = (i + 1) % 16
            a, b, d, e = map(across, [rim[i], rim[j], inner[j], inner[i]])
            faces.extend([[a, b, d], [a, d, e], [e, d, across(core)]])

    def delta(coords, origin):
        offset = coords - origin
        offset[:, 0] = (offset[:, 0] + 1) % 2 - 1
        return offset

    wall = np.stack([uv[trunk, 0], p[trunk, 1]], axis=-1).reshape(-1, 2)
    holes = np.zeros(len(wall), bool)
    sockets = []
    for ids in sorted(limbs, key=min):
        rows = rings(ids, uv, 8)
        sections = p[rows[:, :-1]]
        path = sections.mean(axis=1)
        radii = np.linalg.norm(sections - path[:, None, :], axis=2).mean(axis=1)
        left, right = map(clearance, path[:2])
        knot = unwrap(path[0] + (path[1] - path[0]) * (-left) / (right - left))
        u, h = knot
        radius = np.linalg.norm(surface(u, h) - centre(h))
        # Align the elliptical collar to the first section outside the bole.
        s, c = np.sin(u * np.pi), np.cos(u * np.pi)
        frame = np.column_stack([[-s, 0, -c], [0, 1, 0], [c, 0, -s]])
        projected = (sections[1] - path[1]) @ frame
        phase = np.arctan2(projected[:, 1], projected[:, 0]) - np.arange(8) * np.pi / 4
        phi = np.angle(np.exp(1j * phase).mean()) + np.arange(16) * np.pi / 8
        scale = np.array([radii[1] * 1.36 / (np.pi * radius), radii[1] * 1.66])
        ellipse = np.stack([np.cos(phi), np.sin(phi)], axis=-1)
        holes |= np.linalg.norm(delta(wall, knot) / scale, axis=1) < 1.28
        sockets.append((knot, scale, knot + scale * ellipse, knot + scale * 1.32 * ellipse,
                        ids, rows, path, radii[-1]))

    def grain(coords):
        chart = coords.copy()
        for knot, scale, *_ in sockets:
            offset = delta(coords, knot)
            d2 = np.sum((offset / scale) ** 2, axis=1)
            deflection = .40 * np.exp(-.18 * np.maximum(d2 - 1, 0)) / np.maximum(1, d2)
            chart[:, 0] -= offset[:, 0] * deflection
        chart[:, 1] = 1 - chart[:, 1] / grain_length
        return chart

    sheet = wall[~holes]
    indices = trunk.ravel()[~holes].tolist()
    for _, _, opening, support, ids, rows, path, radius in sockets:
        for ring in [opening, support]:
            indices.extend(vertex(x, t) for x, t in zip(surface(*ring.T), grain(ring)))
            sheet = np.vstack([sheet, ring])
        keep[np.isin(tri, rows[:2]).any(1)] = False
        fracture(ids, rows, path, radius)

    # Periodic triangulation of the unwrapped bole. Clip holes along their
    # 16-sided rims and keep one copy of each triangle crossing the UV cut.
    sheet[:, 0] %= 2
    for i, t in zip(indices, grain(sheet)):
        tex[i] = t
    tiled = np.vstack([sheet - [2, 0], sheet, sheet + [2, 0]])
    triangles = Delaunay(tiled * [.43, 1]).simplices
    mid = tiled[triangles].mean(1)
    inside = (mid[:, 0] >= 0) & (mid[:, 0] < 2)
    for knot, scale, *_ in sockets:
        inside &= np.sum((delta(mid, knot) / scale) ** 2, axis=1) > .970
    remap = {}

    def index(i):
        if i not in remap:
            tile, pos = divmod(i, len(indices))
            j = indices[pos]
            remap[i] = j if tile == 1 else vertex(points[j], tex[j] + np.array([2 * (tile - 1), 0]))
        return remap[i]

    for face in triangles[inside]:
        faces.append([index(i) for i in face])
    for knot, _, opening, _, _, rows, _, _ in sockets:
        root = surface(*opening.T)
        knuckle = refine(p[rows[1, :-1]])
        ring = surface(*(knot + (opening - knot) * .73).T)
        lip = .5 * ring + .35 * knuckle + .15 * root
        start = grain(opening)
        stop = start * .44 + grain(knot + (opening - knot) * .79) * .56
        stop[:, 1] -= np.sign(stop[:, 1] - 1 + knot[1] / grain_length) * .0015
        a = [vertex(x, t) for x, t in zip(root, start)]
        b = [vertex(x, t) for x, t in zip(lip, stop)]
        bridge(a + a[:1], b + b[:1])

        def sleeve(row, v):
            return [vertex(row[i % 16], [.25 * i / 16, v]) for i in range(17)]

        v = uv[rows[1, 0], 1]
        seam = sleeve(lip, v + .004)
        outer = sleeve(knuckle, v)
        bridge(seam, outer)
        bridge(outer, rows[2])

    # Angle-weight normals across the duplicated chart borders.
    used, inverse = np.unique(np.vstack([tri[keep], faces]), return_inverse=True)
    tri = inverse.reshape(-1, 3)
    xyz = np.array(points, dtype='f')[used]
    chart = np.array(tex, dtype='f')[used]
    packed = np.zeros_like(xyz)
    source = used < len(p)
    packed[source] = normals[used[source]]
    vertices, weld = np.unique(xyz.round(6), axis=0, return_inverse=True)
    weld = weld.ravel()
    accum = np.zeros_like(vertices)
    corners = xyz[tri]
    face = unit(np.cross(corners[:, 1] - corners[:, 0], corners[:, 2] - corners[:, 0]))
    for i in range(3):
        a = unit(corners[:, (i + 1) % 3] - corners[:, i])
        b = unit(corners[:, (i + 2) % 3] - corners[:, i])
        weight = np.arccos(np.clip(np.sum(a * b, axis=1), -1, 1))
        np.add.at(accum, weld[tri[:, i]], face * weight[:, None])
    update = (used <= trunk.max()) | ~source
    packed[update] = unit(accum)[weld[update]]
    if not (np.array_equal(p.min(0), xyz.min(0)) and np.array_equal(p.max(0), xyz.max(0))):
        raise ValueError('Unexpected change to snag bounds')
    if tri.max() >= 65535 or not np.allclose(np.linalg.norm(packed, axis=1), 1, atol=.001):
        raise ValueError('Invalid vertex data')
    return xyz, packed, chart, tri.astype('<u2').reshape(-1, 1)


def write(src, arrays, path):
    # Geometry only. Godot binds the shaft material before baking.
    j = src.j
    for key in ['images', 'samplers', 'textures', 'extensionsUsed']:
        j.pop(key, None)
    j['asset'] = dict(generator='MikeSurvival', version='2.0', copyright='Adapted from Pine Tree by evolveduk, CC BY 4.0')
    j['materials'] = [dict(name='SnagBark', doubleSided=True, pbrMetallicRoughness=dict(metallicFactor=0.0))]
    j['accessors'] = j['accessors'][:4]
    j['bufferViews'] = j['bufferViews'][:4]
    body = bytearray()
    for data, a, view in zip(arrays, j['accessors'], j['bufferViews']):
        a['count'] = len(data)
        view.update(byteOffset=len(body), byteLength=data.nbytes)
        body += data.tobytes()
        body += bytes(-len(body) % 4)
    j['buffers'] = [dict(byteLength=len(body))]
    doc = json.dumps(j, separators=(',', ':')).encode()
    doc += b' ' * (-len(doc) % 4)
    header = struct.pack('<4sIIII', b'glTF', 2, len(doc) + len(body) + 28, len(doc), 0x4E4F534A)
    path.write_bytes(header + doc + struct.pack('<II', len(body), 0x004E4942) + body)
    print('Saved', path, len(arrays[0]), 'vertices,', len(arrays[3]) // 3, 'triangles')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path, help='A separate directory for staged models')
    dest = parser.parse_args().output.resolve()
    if dest.is_relative_to(ASSETS.resolve()):
        parser.error('Choose a staging location outside godot/assets')
    out = dest / 'pine_tree_1'
    out.mkdir(parents=True, exist_ok=True)
    source = TreeModel(MODELS / 'pine_tree_1/pine_tree_1_snag.glb')
    write(source, build(source), out / 'pine_tree_1_snag_standing.glb')
