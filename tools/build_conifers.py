"""Build the Colorado conifer crowns and their matching orthographic atlases.

Run from the repository root with Python 3, NumPy, SciPy and Pillow.
Pass an output directory for review, e.g. python tools/build_conifers.py out.
Compare the staged models and textures before copying them into godot/assets/models.
See design/shell-design.md for the regional references and rendering conventions.
"""
import argparse
import copy
import io
import json
import math
import struct
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt, label
from scipy.sparse import coo_matrix, csgraph

ASSETS = Path('godot/assets')
MODELS = ASSETS / 'models'


class TreeModel:
    """Read the tightly packed primitives and embedded textures of the source GLBs."""

    def __init__(self, path):
        raw = path.read_bytes()
        header, version, size, n, tag = struct.unpack_from('<4sIIII', raw)
        if header != b'glTF' or version != 2 or size != len(raw) or (tag != 0x4E4F534A):
            raise ValueError(f'Unsupported GLB header in {path}')
        self.j = json.loads(raw[20:20 + n])
        self.payload = memoryview(raw)[n + 28:]

    def buf(self, v):
        start = v.get('byteOffset', 0)
        return self.payload[start:start + v['byteLength']]

    def load(self, k):
        a = self.j['accessors'][k]
        v = self.j['bufferViews'][a['bufferView']]
        if 'byteStride' in v:
            raise ValueError('Expected separate arrays for each attribute')
        dt = {5126: '<f4', 5123: '<u2', 5125: '<u4'}[a['componentType']]
        return np.frombuffer(self.buf(v), offset=a.get('byteOffset', 0), dtype=dt).reshape(a['count'], -1)

    def img(self, i):
        image = self.j['images'][i]
        return np.array(Image.open(io.BytesIO(self.buf(self.j['bufferViews'][image['bufferView']]))).convert('RGBA'))
up = np.array((0.0, 1.0, 0.0))
tau = 2 * math.pi


def norm(x):
    return np.linalg.norm(x, axis=-1)


def unit(x):
    return x / np.maximum(1e-10, norm(x))[..., None]


def radial(a):
    return np.array([math.cos(a), 0.0, math.sin(a)])


def quantile(i, j):
    # Sample the branch distributions deterministically for this mesh.
    return (i + 1) * math.sqrt([2, 3, 5, 7, 11, 13, 17, 19, 23][j]) % 1


def charts(template):
    """Fit octagons around the four complete sprays in the original fir twig scan."""
    alpha = template.img(3)[:, :, 3]
    component, n = label(alpha >= 107, structure=np.ones((3, 3)))
    charts = []
    for part in [20, 21, 2, 3]:
        y, x = np.nonzero(component == part)
        pixels = np.stack([x + 0.5, y + 0.5], axis=1)
        anchor = np.array([np.median(x[y > y.max() - 4]) + 0.5, float(y.max()) - 0.5])
        directions = np.linspace(0, tau, 8, endpoint=False)
        normal = np.column_stack([np.cos(directions), np.sin(directions)])
        dist = np.max(pixels @ normal.T, axis=0) + 1.45
        polygon = np.array([np.linalg.solve(normal[[i - 1, i]], dist[[i - 1, i]]) for i in range(8)])
        height = y.max() - y.min() + 1
        charts.append(((polygon - anchor) / height, polygon / 1024.0, height))
    return charts


class Part:

    def __init__(self):
        self.v = []
        self.n = []
        self.uv = []
        self.tri = []

    def add(self, p, n, uv, ix):
        self.tri.extend(ix + len(self.v))
        self.v.extend(p)
        self.n.extend(n)
        self.uv.extend(uv)

    def arrays(self):
        return [np.array(self.v, 'f'), np.array(self.n, 'f'), np.array(self.uv, 'f'), np.array(self.tri, np.uint32)]


def point(points, t):
    a = t * (len(points) - 1)
    i = min(int(a), len(points) - 2)
    return points[i] + (points[i + 1] - points[i]) * (a - i)


class Crown:
    """Generate branch paths, tapered wood and attached needle sprays in source metres."""

    def __init__(self, template):
        self.wood = Part()
        self.leaf = Part()
        self.sprigs = charts(template)

    def tube(self, points, diameter, k=4):
        points = np.asarray(points)
        tangent = unit(np.gradient(points, axis=0))
        s = np.linalg.norm(np.diff(points, axis=0), axis=1).cumsum()
        side = unit(np.cross(tangent, up))
        if np.min(norm(side)) < 0.01:
            side = unit(np.cross(tangent, [1.0, 0.0, 0.0]))
        other = np.cross(tangent, side)
        phase = np.linspace(0.0, tau, k + 1)
        normal = side[:, None, :] * np.cos(phase)[None, :, None] + other[:, None, :] * np.sin(phase)[None, :, None]
        radius = diameter * 0.5 * (1.0 - 0.88 * np.concatenate(([0], s)) / s[-1])
        pos = points[:, None, :] + normal * radius[:, None, None]
        # Wood UVs wrap a two-metre scan around the bough.
        uv = np.stack(np.meshgrid(np.linspace(0.0, np.pi * diameter * 0.5, k + 1), np.r_[0.0, s] * 0.5), -1)
        ix = []
        for i in range(len(points) - 1):
            for j in range(k):
                a = i * (k + 1) + j
                b = a + k + 1
                ix += [(a, a + 1, b), (b, a + 1, b + 1)]
        self.wood.add(pos.reshape(-1, 3), unit(normal + 0.44 * diameter / s[-1] * tangent[:, None, :]).reshape(-1, 3), uv.reshape(-1, 2), np.array(ix))

    def spray(self, origin, direction, plane, length, choice):
        u, uv, _ = self.sprigs[choice]
        f = unit(direction)
        side = unit(np.cross(f, plane))
        if norm(side) < 0.1:
            side = unit(np.cross(f, [0.5, 0.3, -0.6]))
        n = np.cross(side, -f)
        # Needle fan with broad normals, continuous u/v parallel to twig axis
        points = origin + length * (u[:, 0, None] * side - u[:, 1, None] * f)
        normals = unit(n + u[:, 0, None] * 0.52 * side - u[:, 1, None] * 0.14 * f)
        ix = np.array([(0, i, i + 1) for i in range(1, len(u) - 1)])
        self.leaf.add(points, normals, uv, ix)

    def rake(self, points, az, j, upper, secondary=False):
        # Attach each spray at an actual position on the parent polyline.
        size = np.sum(norm(np.diff(points, axis=0)))
        spray_count = max(2, round(size * (3.5 if secondary else 5.9) * (0.69 + 0.9 * upper)))
        for n in range(spray_count):
            q = (n + 0.5) / spray_count
            s = (0.12 + 0.82 * (0.5 + (2 * q - 1) * 0.25 * (1 + (2 * q - 1) ** 2))) * (1.0 - 0.36 * upper ** 2)
            a = j * 41 + n
            side = (-1) ** (n + j)
            origin = point(points, s)
            v = unit(point(points, min(s + 0.025, 1)) - point(points, max(s - 0.025, 0)))
            lateral = radial(az + side * math.pi / 2)
            v = unit(v + (0.55 if secondary else 1.0) * (1.15 - s * 0.67) * lateral + up * (0.12 + 0.34 * s * s))
            if n == spray_count - 1:
                v = unit(v * 0.55 + 0.45 * unit(points[-1] - points[-2]) + up * 0.1)
            plane = unit(up + lateral * (0.4 + 1.4 * quantile(a, 0)))
            if n % 3 == 1:
                plane = unit(lateral - 0.35 * up)
            choice = int(quantile(a, 4) * 4)
            length = (0.68 + 0.28 * quantile(a, 2)) * (0.77 if secondary else 1.0) * (0.89 + 0.19 * upper)
            if upper > 0.91:
                length *= 0.8
            self.spray(origin, v, plane, length, choice)

    def build(self, kind):
        fir = kind == 'fir'
        height = 19.425
        top = 18.968
        # Gary 1976 RM-165 27 annual whorls, mean 4.1 live branches / whorl.
        # Central Rockies FVS model SF, AF row 4.3.1.1 at the asset height.
        # Per-whorl counts and curves below are representative art choices [D].
        target = 0.57085 + 0.36135 * 0.3048 / height if fir else 0.576
        count = [4, 3, 6, 1, 3, 2, 6, 4, 8, 3, 5, 4, 6, 3, 2, 5, 3, 7, 4, 6, 3, 4, 4, 4, 3, 4, 4]
        if fir:
            count = [4, 5, 5, 4, 5, 4, 5, 4, 6, 4, 5, 4, 5, 4, 4, 5, 5, 4, 5, 4, 5, 6, 4, 5, 5, 4, 5, 4, 5, 5]
        base = top - target * height
        j = 0
        for row, num in enumerate(count):
            t = row / len(count)
            # Crown span is in normalized tree coordinates. A new whorl begins
            # immediately below the leader, with shorter tips and steeper rise.
            y = base + (top - 0.85 - base) * t
            phi = tau * quantile(row, 7)
            for branch in range(num):
                angle = phi + tau * (branch + 0.23 * (quantile(j, 1) - 0.5)) / num
                f = radial(angle)
                b = radial(angle + math.pi / 2.0)
                if fir:
                    envelope = 2.83 * (1.0 - 0.94 * t) ** 0.72
                    slope = math.radians(-28 + 28 * t + 42 * t ** 5)
                    arch = 0.16
                else:
                    envelope = np.interp(t, [0, 0.19, 0.49, 0.7, 0.87, 1], [2.13, 2.59, 2.47, 1.94, 1.18, 0.12])
                    slope = math.radians(-14 + 42 * t + 26 * t ** 4)
                    arch = 0.21
                slope += math.radians(np.interp(quantile(j, 3), [0, 0.25, 0.5, 0.75, 1], [-19, -8, 0, 8, 18]))
                r = envelope * (0.54 + 0.46 * quantile(j, 2))
                if not fir and num > 3 and (branch == num - 1):
                    r *= 0.38
                dy = y + (0.23 if fir else 0.19) * (quantile(j, 4) - 0.5)
                tx = np.linspace(0.0, 1.0, 5)
                points = dy * up + tx[:, None] * r * (f + math.tan(slope) * up)
                points += r * (tx * (tx - 1))[:, None] * (2.0 * arch * up + 0.34 * (quantile(j, 5) - 0.5) * b)
                length_axis = np.sum(norm(np.diff(points, axis=0)))
                # Gary forest sample gives nominal diameter in cm by branch-axis length in cm.
                diameter = (length_axis + 0.113) / 68.76 if not fir else length_axis / 78
                self.tube(points, diameter, 4)
                self.rake(points, angle, j, t)
                m = int(length_axis / 0.52)
                for n in range(m):
                    s = 0.24 + (n + 0.55) / m * 0.59
                    at = point(points, s)
                    side = (-1) ** (j + n)
                    length = min(0.93, length_axis * (1.0 - s) * 0.84)
                    v = unit(side * 0.82 * b + 0.58 * f + up * (math.tan(slope) * 0.58 - 0.12))
                    lateral_path = np.array([at, at + length * v])
                    a = math.atan2(v[2], v[0])
                    self.tube(lateral_path, max(0.004, diameter * (1.0 - s) * 0.53), 3)
                    self.rake(lateral_path, a, 1000 + j * 10 + n, t, True)
                j += 1
        # Existing trunk tapers at 17.8. Extend the leader within the actual crown.
        topseg = np.array([[0, 17.26, 0], [0, 18.09, 0], [0, 18.52, 0], [0, 18.86, 0]])
        first_leader_vertex = len(self.wood.v)
        self.tube(topseg, 0.135, 6)
        for n in range(24):
            a = n * 2.39996
            s = (n + 1) / 25.0
            self.spray(point(topseg, s), unit(up + radial(a) * (1 - s) * 1.25), radial(a + 1.7), 0.69 - 0.4 * s, n % 4)
        timber = self.wood.arrays()
        needles = self.leaf.arrays()
        # Normalize crown only. Preserve original tree collar, bole and stem/flaring radii.
        xyz = needles[0]
        ymin = float(xyz[:, 1].min())
        ymax = float(xyz[:, 1].max())
        rmax = float(np.max(norm(xyz[:, [0, 2]])))
        sy = (top - base) / (ymax - ymin)
        sx = 3.561 / rmax
        scale = np.array([sx, sy, sx])
        for part in [timber, needles]:
            part[0][:, 1] -= ymin
            part[0] *= scale
            part[0][:, 1] += base
            part[1][:] = unit(part[1] / scale)
        if timber[0][first_leader_vertex, 1] >= 17.8 or not np.isclose(xyz[:, 1].max(), top):
            raise ValueError('Leader disconnected or crown out of bounds')
        return (timber, needles)


def serialize(src, timber, needles, path):
    """Keep the template bole, textures and materials. Replace only the two branch primitives."""
    j = copy.deepcopy(src.j)
    blocks = [src.buf(v) for v in j['bufferViews']]
    for k, val in enumerate(timber + needles, start=5):
        a = j['accessors'][k]
        if a['componentType'] != (5125 if val.dtype == np.uint32 else 5126):
            raise ValueError('Unexpected source accessor layout')
        a['count'] = val.size if a['type'] == 'SCALAR' else len(val)
        c = val.reshape(a['count'], -1)
        for key, func in [('min', np.min), ('max', np.max)]:
            if key in a:
                a[key] = func(c, axis=0).tolist()
        blocks[a['bufferView']] = np.ascontiguousarray(val).tobytes()
    body = bytearray()
    for b, info in zip(blocks, j['bufferViews']):
        info['byteOffset'] = len(body)
        info['byteLength'] = len(b)
        body += b
        body += b'\x00' * (-len(body) % 4)
    j['buffers'][0]['byteLength'] = len(body)
    doc = json.dumps(j, separators=(',', ':')).encode()
    doc += b' ' * (-len(doc) % 4)
    header = struct.pack('<4sIIII', b'glTF', 2, len(doc) + len(body) + 28, len(doc), 0x4E4F534A)
    data = header + doc + struct.pack('<II', len(body), 0x004E4942) + body
    path.write_bytes(data)
    print('Saved', path.name, len(data))


def reduce_needles(pos, uv, n, t, mat, young):
    """Match connected-patch ranks, using the fine crown and the sapling projection tier."""
    adj = coo_matrix((np.ones(t.size), (t.ravel(), t[:, [1, 2, 0]].ravel())), shape=(len(pos), len(pos)))
    c, component = csgraph.connected_components(adj, directed=False)
    def rank(arr):
        return ((arr + 1) * 2654435761 & 0xffffffff) >> 24

    keep = rank(np.arange(c)) < round(0.85 * 256)
    active = np.where(keep)[0]
    keep[active[rank(np.arange(len(active))) >= (72 if young else 256)]] = False
    t = t[keep[component[t[:, 0]]]]
    center = np.stack([np.bincount(component, weights=pos[:, i]) / np.bincount(component) for i in range(3)], axis=1)[component].astype('f')
    return (center + (pos - center) * 1.05, uv, n, t, mat)


def project(mesh, foliage, pine, trunk, angle, ss=3, w=128, h=256):
    """Rasterize a depth-tested orthographic tile without a background or baked lighting."""
    width, height = (ss * w, ss * h)
    tilt = math.radians(angle)
    side = np.array([math.cos(tilt), 0, -math.sin(tilt)])
    eye = np.array([math.sin(tilt), 0, math.cos(tilt)])
    frame = np.stack((side, [0.0, -1.0, 0.0], eye), axis=1).astype(np.float32)
    front = np.full(height * width, -100, np.float32)
    rgb = np.zeros((height * width, 3), np.float32)
    detail = np.zeros((height * width, 3), np.float32)
    for primitive_id, (pts, uv, normal, ids, mat) in enumerate(mesh):
        points = pts @ frame
        points[:, 0] = width * 0.5 + points[:, 0] * (height / 20.0)
        points[:, 1] = (19.3 + points[:, 1]) * (height / 20.0)
        if points[:, :2].min() < 0 or points[:, 0].max() >= width or points[:, 1].max() >= height:
            raise ValueError('Projection would crop the silhouette')
        normals = normal @ frame
        texture = foliage if mat else pine if primitive_id == 0 else trunk
        for chunk in range(0, len(ids), 700):
            f = ids[chunk:chunk + 700]
            tri = points[f]
            lo = np.floor(tri[:, :, :2].min(1)).astype(np.int32)
            hi = np.ceil(tri[:, :, :2].max(1)).astype(np.int32)
            size = hi - lo
            area = size[:, 0] * size[:, 1]
            tid = np.repeat(np.arange(len(f), dtype=np.int32), area)
            offs = np.arange(len(tid), dtype=np.int32) - np.repeat(area.cumsum(dtype=np.int32) - area, area)
            x = lo[tid, 0] + offs % size[tid, 0]
            y = lo[tid, 1] + offs // size[tid, 0]
            a, b, c = (tri[:, 0], tri[:, 1], tri[:, 2])
            e = b - a
            d = c - a
            u = x.astype(np.float32) + 0.5 - a[tid, 0]
            v = y.astype(np.float32) + 0.5 - a[tid, 1]
            det = e[:, 0] * d[:, 1] - e[:, 1] * d[:, 0]
            inv = 1 / np.where(abs(det) > 1e-08, det, np.nan)
            weight_b = (u * d[tid, 1] - v * d[tid, 0]) * inv[tid]
            weight_c = (v * e[tid, 0] - u * e[tid, 1]) * inv[tid]
            valid = (weight_b >= 0) & (weight_c >= 0) & (weight_b + weight_c <= 1)
            if not valid.any():
                continue
            t = tid[valid]
            pix = y[valid] * width + x[valid]
            weight_b = weight_b[valid]
            weight_c = weight_c[valid]
            z = a[t, 2] + weight_b * e[t, 2] + weight_c * d[t, 2]
            bc = np.stack([1 - weight_b - weight_c, weight_b, weight_c], axis=1)
            tc = np.einsum('ij,ijk->ik', bc, uv[f[t]])
            sample = texture[(tc[:, 1] * texture.shape[0]).astype(np.int32) % texture.shape[0], (tc[:, 0] * texture.shape[1]).astype(np.int32) % texture.shape[1]]
            mask = sample[:, 3] >= 107
            np.maximum.at(front, pix[mask], z[mask])
            hit = mask & (z >= front[pix])
            dest = pix[hit]
            rgb[dest] = (sample[hit, :3] / 255.0) ** 2.2
            n = np.einsum('ij,ijk->ik', bc[hit], normals[f[t[hit]]])
            n *= np.where(n[:, 2:] < 0, -1, 1)
            detail[dest, 0] = n[:, 0]
            detail[dest, 1] = -n[:, 1]
            detail[dest, 2] = mat
    valid = front > -100

    def avg(v):
        return v.reshape(h, ss, w, ss, -1).mean((1, 3))
    alpha = avg(valid).astype(np.float32)
    color = (avg(rgb) / np.maximum(alpha, 0.01)) ** (1 / 2.2)
    material = avg(detail) / np.maximum(alpha, 0.01)
    material[:, :, :2] = 0.5 + 0.5 * material[:, :, :2]
    payload = np.concatenate([color, alpha], axis=2)
    geo = np.concatenate([material, alpha], axis=2)
    return (payload, geo)


def shadow_coverage(mesh, foliage, pine, trunk, angle, young):
    """One light-space coverage channel per 30° of elevation, centred on the stem."""
    az = math.radians(angle)
    side = np.array([math.cos(az), 0.0, -math.sin(az)])
    coverage = np.empty((128, 64, 4), np.float32)
    for channel in range(4):
        el = math.radians(channel * 30)
        light = np.array([math.sin(az) * math.cos(el), math.sin(el), math.cos(az) * math.cos(el)])
        # Fit the 22.2 m field and the sapling's wider 20 m field into
        # project()'s 10 x 20 m raster, centred at Y = 9.3.
        frame = np.stack((side * (0.5 if young else 1.0), np.cross(light, side) * 20 / 22.2, light), axis=1)
        view = []
        for pts, uv, normal, ids, mat in mesh:
            q = (pts @ frame).astype('f')
            q[:, 1] += 9.3
            view.append((q, uv, normal, ids, mat))
        tile, _ = project(view, foliage, pine, trunk, 0, w=64, h=128)
        coverage[:, :, channel] = tile[:, :, 3]
    return coverage


def bake_variant(model, pine, young):
    prims = [p for m in model.j['meshes'] for p in m['primitives']]
    load = model.load
    img = model.img
    trunk = img(3 if young else 1)
    foliage = img(1 if young else 3)
    mesh = []
    casters = []
    # Common space from the actual ground collar to the highest needle tip.
    lo = min((load(p['attributes']['POSITION'])[:, 1].min() for p in prims))
    hi = max((load(p['attributes']['POSITION'])[:, 1].max() for p in prims))
    step = 19.425 / (hi - lo)
    for k, p in enumerate(prims):
        pts = load(p['attributes']['POSITION']).copy()
        uv = load(p['attributes']['TEXCOORD_0'])
        normal = load(p['attributes']['NORMAL'])
        ids = load(p['indices']).reshape(-1, 3)
        mat = int(p['material'] == (0 if young else 1))
        if not young and k == 0:
            # Same disconnected basal-tube test as PrepareConiferStem in WildernessAssets.
            adj = coo_matrix((np.ones(ids.size), (ids.ravel(), ids[:, [1, 2, 0]].ravel())), shape=(len(pts), len(pts)))
            count, component = csgraph.connected_components(adj, directed=False)
            active = np.bincount(component, weights=(pts[:, 1] <= -0.3) | (pts[:, 1] >= 0.2)) > 0
            ids = ids[active[component[ids[:, 0]]]]
            uv = uv.copy()
            uv *= np.array([2.0, 0.735], dtype='f')
        pts[:, 1] -= lo
        pts *= step
        centred = pts.copy()
        centred[:, 1] -= 19.425 / 2
        caster = (centred, uv, normal, ids, mat)
        casters.append(reduce_needles(*caster, young=young) if mat else caster)
        pts[:, 1] = pts[:, 1] * (17.5 / 19.425) + 0.55
        if young:
            pts[:, [0, 2]] *= 0.5
        comp = (pts, uv, normal, ids, mat)
        if mat:
            comp = reduce_needles(*comp, young=young)
        mesh.append(comp)
    for angle in range(0, 360, 45):
        color, geo = project(mesh, foliage, pine, trunk, angle)
        yield color, geo, shadow_coverage(casters, foliage, pine, trunk, angle, young)


def build_atlas(files, out):
    pine = np.array(Image.open(ASSETS / 'textures/bark/pine_bark_diff_1k.jpg').convert('RGBA'))
    albedo = np.zeros((1024, 1024, 4), dtype=np.uint8)
    normals = np.zeros((1024, 1024, 3), dtype=np.uint8)
    shadows = np.zeros((512, 512, 4), dtype=np.uint8)
    for i, path in enumerate(files):
        for j, (color, geo, mask) in enumerate(bake_variant(TreeModel(path), pine, i == 3)):
            shadows[i * 128:(i + 1) * 128, j * 64:(j + 1) * 64] = np.rint(mask * 255).astype(np.uint8)
            # Dilate visible material up to five pixels without increasing coverage.
            dist, near = distance_transform_edt(color[:, :, 3] == 0, return_indices=True)
            border = np.where((dist > 0) & (dist < 6))
            for tile, atlas in ((color, albedo), (geo, normals)):
                tile[border[0], border[1], :3] = tile[near[0][border], near[1][border], :3]
                atlas[i * 256:(i + 1) * 256, j * 128:(j + 1) * 128] = np.clip(np.rint(tile[:, :, :atlas.shape[2]] * 255), 0, 255).astype(np.uint8)
    Image.fromarray(albedo).save(out / 'conifer_projection.png')
    Image.fromarray(normals).save(out / 'conifer_geometry.png')
    Image.fromarray(shadows).save(out / 'conifer_shadow.png')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path, help='A separate directory for staged models and atlases')
    dest = parser.parse_args().output.resolve()
    if dest.is_relative_to(ASSETS.resolve()):
        parser.error('Choose a staging location outside godot/assets')
    out = dest / 'colorado_conifer'
    atlas = dest / 'impostors'
    out.mkdir(parents=True, exist_ok=True)
    atlas.mkdir(parents=True, exist_ok=True)
    # Only the preserved stem, material and texture data are required from the template.
    template = TreeModel(MODELS / 'colorado_conifer/conifer_1.glb')
    files = []
    for i, kind in enumerate(('pine', 'fir')):
        path = out / f'conifer_{i}.glb'
        serialize(template, *Crown(template).build(kind), path)
        files.append(path)
    files.extend([MODELS / 'colorado_conifer/conifer_2.glb', MODELS / 'ph_fir_sapling/fir_sapling.glb'])
    build_atlas(files, atlas)
    print(f'Wrote two crowns and three atlases to {dest}')


if __name__ == '__main__':
    main()
