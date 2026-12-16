using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private const int ShorePadM = 7; // Same as the snow-repose distance transform.
    private const int ShoreSide = CellSpanM + 2 * ShorePadM;

    private const int ShoreEdtSide = 4 * ShoreSide + 1;
    private const int ShoreMaskOffset = ShoreSide * ShoreSide;
    private const int ShoreBytes = ShoreMaskOffset + (ShoreEdtSide * ShoreEdtSide + 7) / 8;

    // Coordinates relative to a control centre, in quarter-metre steps.
    // Keeping endpoints local makes the same cut identical in adjacent tiles.
    private readonly record struct ShoreCut(int Center, float AX, float AZ, float BX, float BZ)
    {
        public static ShoreCut Clip(int x, int z, double level, double dx, double dz)
        {
            // Clip dx*u + dz*v = level to [-1,1]^2. Solve for the axis
            // with the greater rise so slopes remain bounded by one.
            bool solveX = Math.Abs(dx) >= Math.Abs(dz);
            double rise = solveX ? dx : dz;
            double slope = -(solveX ? dz : dx) / rise;
            double intercept = level / rise;
            double lo = -1, hi = 1;
            if (slope != 0)
            {
                double a = (-1 - intercept) / slope, b = (1 - intercept) / slope;
                lo = Math.Max(lo, Math.Min(a, b));
                hi = Math.Min(hi, Math.Max(a, b));
            }
            int center = (2 * z + 1) * ShoreEdtSide + 2 * x + 1;
            float a0 = (float)(intercept + slope * lo), b0 = (float)(intercept + slope * hi);
            return solveX ? new ShoreCut(center, a0, (float)lo, b0, (float)hi)
                : new ShoreCut(center, (float)lo, a0, (float)hi, b0);
        }

        public void RefineDistances(double[] distances)
        {
            const int side = ShoreEdtSide;
            const int range = 6 * 4 + 1; // 6 m from either edge of the square.
            int cx = Center % side, cz = Center / side;
            int left = Math.Max(-cx, -range), right = Math.Min(side - 1 - cx, range);
            int top = Math.Max(-cz, -range), bottom = Math.Min(side - 1 - cz, range);
            float dx = BX - AX, dz = BZ - AZ;
            float lengthSq = dx * dx + dz * dz;
            float invLengthSq = lengthSq > 0 ? 1f / lengthSq : 0;
            for (int z = top; z <= bottom; z++)
            {
                int row = Center + z * side;
                int minZ = Math.Max(0, Math.Abs(z) - 1);
                float v = z - AZ;
                for (int x = left; x <= right; x++)
                {
                    // The distance to this square bounds that to its cut.
                    int minX = Math.Max(0, Math.Abs(x) - 1);
                    ref double old = ref distances[row + x];
                    if (old <= minZ * minZ + minX * minX) continue;
                    float u = x - AX;
                    float t = Math.Clamp((u * dx + v * dz) * invLengthSq, 0f, 1f);
                    float ex = u - t * dx, ez = v - t * dz;
                    old = Math.Min(old, ex * ex + ez * ez);
                }
            }
        }
    }

    private static bool UsesShoreProjection(TerrainField field, int lod, int gridStep, bool ready)
        => ready && lod <= 2 && gridStep == 1 && field.Unified2mHydrology is IWaterControlSource;

    // One byte per metre selects geometry. A bitset marks open posts, followed
    // by the sparse array of 5 mm contours through partially open squares.
    private static byte[] ReadShoreSupport(TerrainField field, CellCoord coord, int lod, int gridStep, bool ready)
    {
        if (!UsesShoreProjection(field, lod, gridStep, ready) || field.Unified2mHydrology is not IWaterControlSource source)
            return Array.Empty<byte>();

        const int side = 2 * ShoreSide;
        var (west, north) = coord.OriginMeters();
        var pad = Meter.Create(ShorePadM);
        var buffer = ArrayPool<WaterVisualCell>.Shared.Rent(side * side);
        try
        {
            WaterVisualCell.ProjectRegion(source.CaptureWaterControls(), west - pad, north - pad,
                field.ValleyDatumAslMeters, side, buffer.AsSpan(0, side * side));
            byte[] support = Array.Empty<byte>();
            var cuts = new List<ShoreCut>();
            double threshold = SnowpackPhysics.OpenWaterSnowMeltDepthMeters.Meters().ToDisplayDouble();
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                ref readonly var control = ref buffer[z * side + x];
                if (control.MeanDepthMeters.Meters() <= Fraction.Zero) continue;
                if (support.Length == 0) support = new byte[ShoreBytes];
                support[(z >> 1) * ShoreSide + (x >> 1)] = 1;

                // Use the same one-sided signed depth as the visible surface.
                // A flat cell stage minus a separate point bed can turn a thin
                // film into a deep stripe on a slope. Do not cross a dry face.
                double h = control.CenterSignedDepthMeters.Meters().ToDisplayDouble();
                double dx = 0.5 * control.DepthRiseXMeters.Meters().ToDisplayDouble();
                double dz = 0.5 * control.DepthRiseZMeters.Meters().ToDisplayDouble();
                double radius = Math.Abs(dx) + Math.Abs(dz);
                if (h + radius <= threshold) continue;
                if (h - radius <= threshold)
                    cuts.Add(ShoreCut.Clip(x, z, threshold - h, dx, dz));
                for (int j = -1; j <= 1; j++)
                for (int i = -1; i <= 1; i++)
                {
                    if (h + i * dx + j * dz <= threshold) continue;
                    int q = (2 * z + 1 + j) * ShoreEdtSide + 2 * x + 1 + i;
                    support[ShoreMaskOffset + (q >> 3)] |= (byte)(1 << (q & 7));
                }
            }
            if (cuts.Count != 0)
            {
                var bytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(cuts));
                Array.Resize(ref support, ShoreBytes + bytes.Length);
                bytes.CopyTo(support.AsSpan(ShoreBytes));
            }
            return support;
        }
        finally
        {
            ArrayPool<WaterVisualCell>.Shared.Return(buffer);
        }
    }

    // Cell-local construction only. The original grid and skirts retain their
    // indices, so feature placement can still address the original metre grid.
    private sealed class ShoreMesh
    {
        private const int Side = 4 * CellSpanM + 1;
        private const int EdtSide = ShoreEdtSide;
        private readonly TerrainField _field;
        private readonly double _minX, _minZ;
        private readonly byte[] _support;
        private readonly int _outer;
        private readonly int[] _ids = new int[Side * Side];
        private readonly float[] _bed = new float[(Side + 2) * (Side + 2)];
        private int _extra;
        private double[] _distSq = null!;

        public ShoreMesh(TerrainField field, double minX, double minZ, byte[] support, byte edgeMask)
        {
            _field = field;
            _minX = minX;
            _minZ = minZ;
            _support = support;
            _outer = (edgeMask | (edgeMask >> 4)) & 15;
            Array.Fill(_bed, float.NaN);
        }

        private bool Wet(int x, int z) => _support[(z + ShorePadM) * ShoreSide + x + ShorePadM] != 0;

        public bool TouchesWetSquare(int x, int z)
            => Wet(x, z) || Wet(x - 1, z) || Wet(x, z - 1) || Wet(x - 1, z - 1);

        private bool Refined(int x, int z)
        {
            if ((x < 0 && (_outer & 1) != 0) || (x >= CellSpanM && (_outer & 2) != 0)
                || (z < 0 && (_outer & 4) != 0) || (z >= CellSpanM && (_outer & 8) != 0))
                return false;
            // One dry transition square on each side keeps a coarse chord out
            // of the control itself. This is a mesh selection, not an inundation.
            for (int j = z - 1; j <= z + 1; j++)
            for (int i = x - 1; i <= x + 1; i++)
                if (Wet(i, j)) return true;
            return false;
        }

        public double[] OpenWaterSeeds()
        {
            _distSq = new double[EdtSide * EdtSide];
            for (int q = 0; q < _distSq.Length; q++)
                _distSq[q] = (_support[ShoreMaskOffset + (q >> 3)] & (1 << (q & 7))) != 0 ? 0 : 1e9;
            return _distSq;
        }

        public void RefineDistances()
        {
            foreach (var cut in MemoryMarshal.Cast<byte, ShoreCut>(_support.AsSpan(ShoreBytes)))
                cut.RefineDistances(_distSq);
        }

        private float Height(int x, int z)
        {
            ref float h = ref _bed[(z + 1) * (Side + 2) + x + 1];
            if (float.IsNaN(h))
                h = (float)_field.ElevationAt(Meter.Create(_minX + x * 0.25), Meter.Create(_minZ + z * 0.25))
                    .Meters().ToDisplayDouble();
            return h;
        }

        public bool Emit(int x, int z, int firstExtra, List<int> triangles)
        {
            if (!Refined(x, z)) return false;
            bool west = Refined(x - 1, z), east = Refined(x + 1, z);
            bool north = Refined(x, z - 1), south = Refined(x, z + 1);
            Span<int> grid = stackalloc int[25];
            for (int j = 0; j <= 4; j++)
            for (int i = 0; i <= 4; i++)
            {
                // Collapse only the hanging nodes at an unsplit metre edge.
                // Endpoints therefore remain shared even after snow displacement.
                int u = ((j == 0 && !north) || (j == 4 && !south)) ? (i < 2 ? 0 : 4) : i;
                int v = ((i == 0 && !west) || (i == 4 && !east)) ? (j < 2 ? 0 : 4) : j;
                int qx = x * 4 + u, qz = z * 4 + v;
                ref int id = ref _ids[qz * Side + qx];
                if (id == 0)
                    id = ((qx | qz) & 3) == 0
                        ? (qz / 4) * CellGridSide + qx / 4 + 1
                        : firstExtra + ++_extra;
                grid[j * 5 + i] = id - 1;
            }
            static void Add(List<int> dst, int a, int b, int c)
            {
                if (a == b || b == c || c == a) return;
                dst.Add(a); dst.Add(b); dst.Add(c);
            }
            for (int j = 0; j < 4; j++)
            for (int i = 0; i < 4; i++)
            {
                int a = j * 5 + i;
                Add(triangles, grid[a], grid[a + 1], grid[a + 5]);
                Add(triangles, grid[a + 1], grid[a + 6], grid[a + 5]);
            }
            return true;
        }

        public void Complete(PreparedCell p)
        {
            if (_extra == 0) return;
            int first = p.Verts.Length;
            int count = first + _extra;
            Array.Resize(ref p.Verts, count);
            Array.Resize(ref p.Normals, count);
            Array.Resize(ref p.Tangents, count * 4);
            Array.Resize(ref p.Colors, count);
            Array.Resize(ref p.Custom0, count * 4);
            Array.Resize(ref p.Custom1, count * 4);
            Array.Resize(ref p.Custom2, count * 4);
            Array.Resize(ref p.Custom3, count * 4);
            Array.Resize(ref p.Uvs, count);
            Array.Resize(ref p.Uvs2, count);
            for (int n = 0; n < _ids.Length; n++)
            {
                int id = _ids[n] - 1;
                if (id < 0) continue;
                int x = n % Side, z = n / Side;
                if (id < first)
                {
                    // An unsplit edge must retain the coarser side's input attributes.
                    int i = x / 4, j = z / 4;
                    if (!Refined(i, j) || !Refined(i - 1, j) || !Refined(i, j - 1) || !Refined(i - 1, j - 1))
                        continue;
                }
                else
                {
                    p.Verts[id] = new Vector3(x * 0.25f, Height(x, z), z * 0.25f);
                    InterpolateFields(p, id, x, z);
                }
                float gx = (Height(x + 1, z) - Height(x - 1, z)) * 2f;
                float gz = (Height(x, z + 1) - Height(x, z - 1)) * 2f;
                p.Normals[id] = SlopeToNormal(gx, gz);
                int a = id * 4;
                var tangent = new Vector3(1f, gx, 0f).Normalized();
                p.Tangents[a] = tangent.X;
                p.Tangents[a + 1] = tangent.Y;
                p.Tangents[a + 2] = tangent.Z;
                p.Tangents[a + 3] = -1f;

                int d = (z + 4 * ShorePadM) * EdtSide + x + 4 * ShorePadM;
                p.Custom1[a] = Distance(d);
                Vector2 grad = new Vector2(Distance(d + 1) - Distance(d - 1),
                    Distance(d + EdtSide) - Distance(d - EdtSide)) * 2f;
                if (grad.LengthSquared() > 1f) grad = grad.Normalized();
                p.Custom2[a] = grad.X;
                p.Custom2[a + 1] = grad.Y;
            }
        }

        private float Distance(int index) => MathF.Min(6f, 0.25f * MathF.Sqrt((float)_distSq[index]));

        private static void InterpolateFields(PreparedCell p, int id, int x, int z)
        {
            int i = Math.Min(CellSpanM - 1, x / 4), j = Math.Min(CellSpanM - 1, z / 4);
            int a = j * CellGridSide + i, b = a + 1, c = a + CellGridSide, d = c + 1;
            float u = x * 0.25f - i, v = z * 0.25f - j;
            float wa = (1f - u) * (1f - v), wb = u * (1f - v), wc = (1f - u) * v, wd = u * v;
            p.Colors[id] = p.Colors[a] * wa + p.Colors[b] * wb + p.Colors[c] * wc + p.Colors[d] * wd;
            p.Uvs[id] = p.Uvs[a] * wa + p.Uvs[b] * wb + p.Uvs[c] * wc + p.Uvs[d] * wd;
            p.Uvs2[id] = p.Uvs2[a] * wa + p.Uvs2[b] * wb + p.Uvs2[c] * wc + p.Uvs2[d] * wd;
            void Blend(float[] values)
            {
                for (int k = 0; k < 4; k++)
                    values[4 * id + k] = values[4 * a + k] * wa + values[4 * b + k] * wb
                        + values[4 * c + k] * wc + values[4 * d + k] * wd;
            }
            Blend(p.Custom0); Blend(p.Custom1); Blend(p.Custom2); Blend(p.Custom3);
        }
    }

    // Keep the actual triangle ranges for camera and deformed-snow sampling.
    // Reconstructible from mesh data, including on startup cache hits.
    internal sealed class ShoreLookup
    {
        private readonly int[] _start = new int[CellSpanM * CellSpanM + 1];
        private readonly Vector3[] _verts;
        private readonly int[] _indices;

        public static ShoreLookup From(PreparedCell p)
            => p.ShoreSupport.Length != 0 && p.Verts.Length > CellGridSide * (CellGridSide + 4)
                ? p.Shore ??= new ShoreLookup(p) : null!;

        private ShoreLookup(PreparedCell p)
        {
            _verts = p.Verts;
            _indices = p.Indices;
            // Terrain triangles are in metre order. Skirts always follow them.
            int end = _indices.Length - CellSpanM * 4 * 6;
            for (int k = 0; k < end; k += 3)
            {
                var sum = _verts[_indices[k]] + _verts[_indices[k + 1]] + _verts[_indices[k + 2]];
                int square = (int)(sum.Z / 3f) * CellSpanM + (int)(sum.X / 3f);
                _start[square + 1] += 3;
            }
            for (int i = 1; i < _start.Length; i++) _start[i] += _start[i - 1];
        }

        public bool Sample(float x, float z, out float y, ref int a, ref int b, ref int c, ref int d,
            ref float wa, ref float wb, ref float wc, ref float wd)
        {
            y = 0f;
            if (x < 0f || z < 0f || x > CellSpanM || z > CellSpanM) return false;
            int square = Math.Clamp((int)z, 0, CellSpanM - 1) * CellSpanM + Math.Clamp((int)x, 0, CellSpanM - 1);
            int start = _start[square], end = _start[square + 1];
            if (end - start <= 6) return false;
            for (int k = start; k < end; k += 3)
            {
                var p = _verts[_indices[k]];
                var e = _verts[_indices[k + 1]] - p;
                var f = _verts[_indices[k + 2]] - p;
                float u = (x - p.X) * f.Z - (z - p.Z) * f.X;
                float v = (z - p.Z) * e.X - (x - p.X) * e.Z;
                float det = e.X * f.Z - e.Z * f.X;
                if (u < 0f || v < 0f || u + v > det) continue;
                a = _indices[k]; b = _indices[k + 1]; c = _indices[k + 2]; d = a;
                wb = u / det; wc = v / det; wa = 1f - wb - wc; wd = 0f;
                y = p.Y + e.Y * wb + f.Y * wc;
                return true;
            }
            return false;
        }

        public bool TryHeight(float x, float z, out float y)
        {
            int a = 0, b = 0, c = 0, d = 0;
            float wa = 0, wb = 0, wc = 0, wd = 0;
            return Sample(x, z, out y, ref a, ref b, ref c, ref d, ref wa, ref wb, ref wc, ref wd);
        }
    }
}
