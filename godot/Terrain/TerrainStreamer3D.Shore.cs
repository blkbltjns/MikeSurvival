using System;
using System.Buffers;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private const int ShorePadM = 7; // Same halo as the snow-repose distance transform.
    private const int ShoreSide = CellSpanM + 2 * ShorePadM;
    private const int ShoreEdtSide = 4 * ShoreSide + 1;
    internal const int ShoreWetMaskBytes = ShoreSide * ShoreSide;
    internal const int ShoreOpenPostBitBytes = (ShoreEdtSide * ShoreEdtSide + 7) / 8;

    /// <summary>
    /// Coordinates of one shoreline open-water contour segment relative to a water control center,
    /// in quarter-meter steps so shared cuts are bit-identical across adjacent cells.
    /// </summary>
    internal readonly record struct ShoreCut(int Center, float AX, float AZ, float BX, float BZ)
    {
        private const int Tile = 4;
        private const int TileCount = (ShoreEdtSide + Tile - 1) / Tile;
        private const int SnowReposeRadiusQuarters = 6 * 4 + 1;

        public static void AddTriangle(List<ShoreCut> dst, int center, ReadOnlySpan<float> levels,
            int a, int b, int c)
        {
            bool aboveA = levels[a] > 0f, aboveB = levels[b] > 0f, aboveC = levels[c] > 0f;
            if (aboveA == aboveB && aboveA == aboveC) return;
            // Move the lone vertex to A. Its incident edges each contain
            // one endpoint of the exact contour on this terrain triangle.
            if (aboveA == aboveB) (a, c) = (c, a);
            else if (aboveA == aboveC) (a, b) = (b, a);
            float tb = levels[a] / (levels[a] - levels[b]);
            float tc = levels[a] / (levels[a] - levels[c]);
            int x = a % 3, z = a / 3;
            dst.Add(new ShoreCut(center,
                x - 1 + tb * (b % 3 - x), z - 1 + tb * (b / 3 - z),
                x - 1 + tc * (c % 3 - x), z - 1 + tc * (c / 3 - z)));
        }

        public static void Apply(ReadOnlySpan<ShoreCut> cuts, double[] distances)
        {
            if (cuts.IsEmpty) return;
            // A tile cannot improve if its maximum distance-field value is already
            // below the distance to the entire control square.
            int[] maxima = ArrayPool<int>.Shared.Rent(TileCount * TileCount);
            try
            {
                Array.Clear(maxima, 0, TileCount * TileCount);
                for (int z = 0; z < ShoreEdtSide; z++)
                {
                    for (int x = 0; x < ShoreEdtSide; x++)
                    {
                        ref int upper = ref maxima[(z / Tile) * TileCount + x / Tile];
                        upper = Math.Max(upper, (int)distances[z * ShoreEdtSide + x]);
                    }
                }
                foreach (ShoreCut cut in cuts) cut.RefineDistances(distances, maxima);
            }
            finally { ArrayPool<int>.Shared.Return(maxima); }
        }

        private void RefineDistances(double[] distances, int[] maxima)
        {
            const int side = ShoreEdtSide;
            int cx = Center % side, cz = Center / side;
            int left = Math.Max(0, cx - SnowReposeRadiusQuarters) / Tile;
            int right = Math.Min(side - 1, cx + SnowReposeRadiusQuarters) / Tile;
            int top = Math.Max(0, cz - SnowReposeRadiusQuarters) / Tile;
            int bottom = Math.Min(side - 1, cz + SnowReposeRadiusQuarters) / Tile;
            float dx = BX - AX, dz = BZ - AZ;
            float lengthSq = dx * dx + dz * dz;
            float invLengthSq = lengthSq > 0f ? 1f / lengthSq : 0f;

            for (int j = top; j <= bottom; j++)
            {
                for (int i = left; i <= right; i++)
                {
                    int x0 = i * Tile - cx, z0 = j * Tile - cz;
                    int mx = Math.Max(0, Math.Max(x0 - 1, -x0 - Tile));
                    int mz = Math.Max(0, Math.Max(z0 - 1, -z0 - Tile));
                    if (mx * mx + mz * mz >= maxima[j * TileCount + i]) continue;
                    int x1 = Math.Min(x0 + Tile, side - cx);
                    int z1 = Math.Min(z0 + Tile, side - cz);
                    for (int z = z0; z < z1; z++)
                    {
                        int row = Center + z * side;
                        float v = z - AZ;
                        for (int x = x0; x < x1; x++)
                        {
                            float u = x - AX;
                            float t = Math.Clamp((u * dx + v * dz) * invLengthSq, 0f, 1f);
                            float ex = u - t * dx, ez = v - t * dz;
                            ref double old = ref distances[row + x];
                            old = Math.Min(old, ex * ex + ez * ez);
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Typed, aligned shoreline geometry support data for a 54 m terrain cell and its 7 m halo:
    /// per-meter wet flags, quarter-meter open-water post bits, and exact shoreline contour cuts.
    /// </summary>
    internal sealed class ShoreSupportData
    {
        public static readonly ShoreSupportData Empty = new(Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<ShoreCut>());

        public byte[] CellWetMask { get; }
        public byte[] OpenPostBits { get; }
        public ShoreCut[] Cuts { get; }
        public bool IsEmpty => CellWetMask.Length == 0;

        public ShoreSupportData(byte[] cellWetMask, byte[] openPostBits, ShoreCut[] cuts)
        {
            CellWetMask = cellWetMask;
            OpenPostBits = openPostBits;
            Cuts = cuts;
        }

        public bool HasSameFootprint(ShoreSupportData? other)
        {
            if (other == null || IsEmpty || other.IsEmpty)
                return IsEmpty == (other == null || other.IsEmpty);

            // Refined(-1..54) reads one adjacent meter in each direction;
            // the outer halo only affects the snow-repose distance taper.
            for (int z = -2; z < CellSpanM + 2; z++)
            {
                int first = (z + ShorePadM) * ShoreSide + ShorePadM - 2;
                if (!CellWetMask.AsSpan(first, CellSpanM + 4).SequenceEqual(other.CellWetMask.AsSpan(first, CellSpanM + 4)))
                    return false;
            }
            return true;
        }

        public bool ContentEquals(ShoreSupportData? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null) return IsEmpty;
            if (IsEmpty != other.IsEmpty) return false;
            if (IsEmpty) return true;
            return CellWetMask.AsSpan().SequenceEqual(other.CellWetMask)
                && OpenPostBits.AsSpan().SequenceEqual(other.OpenPostBits)
                && Cuts.AsSpan().SequenceEqual(other.Cuts);
        }
    }

    private static bool UsesShoreProjection(TerrainField field, int lod, int gridStep, bool ready)
        => ready && lod <= 2 && gridStep == 1 && field.Unified2mHydrology != null;

    // One ground sample per quarter-meter post for both the snow contact test and the
    // mesh, including the halo needed to measure cross-cell shoreline distances.
    private sealed class RegisteredGround
    {
        private const int ControlSide = ShoreSide * 2;
        private readonly TerrainField _field;
        private readonly double _x0, _z0;
        private readonly float[] _offsets = new float[ControlSide * ControlSide];
        private readonly float[] _posts = new float[ShoreEdtSide * ShoreEdtSide];

        public RegisteredGround(TerrainField field, Meter west, Meter north, ReadOnlySpan<WaterVisualCell> cells)
        {
            _field = field;
            _x0 = west.Meters().ToDisplayDouble();
            _z0 = north.Meters().ToDisplayDouble();
            Array.Fill(_posts, float.NaN);
            bool hasBedEdits = field.DynamicWater.HasBedEdits;

            // Fine departures are defined relative to the containing
            // parent mean. Register them at the actual control centers.
            for (int z = 0; z < ControlSide; z++)
            {
                for (int x = 0; x < ControlSide; x++)
                {
                    int k = z * ControlSide + x;
                    ref readonly WaterVisualCell c = ref cells[k];
                    if (!c.RegisterPointBed) continue;
                    int px = 2 * x + 1, pz = 2 * z + 1;
                    Meter point = Sample(px, pz);
                    Meter unedited = hasBedEdits
                        ? point - field.DynamicWater.SampleBedDeltaMeters(
                            Meter.Create(_x0 + px * 0.25), Meter.Create(_z0 + pz * 0.25))
                        : point;
                    float shift = (float)c.BedRegistrationOffsetMeters(unedited).Meters().ToDisplayDouble();
                    _offsets[k] = shift;
                    _posts[pz * ShoreEdtSide + px] = (float)(point.Meters().ToDisplayDouble() + shift);
                }
            }
        }

        private Meter Sample(int x, int z)
            => _field.ElevationAt(Meter.Create(_x0 + x * 0.25), Meter.Create(_z0 + z * 0.25));

        public float Height(int x, int z)
        {
            int px = Math.Clamp(x, 0, ShoreEdtSide - 1);
            int pz = Math.Clamp(z, 0, ShoreEdtSide - 1);
            ref float h = ref _posts[pz * ShoreEdtSide + px];
            if (!float.IsNaN(h)) return h;

            // Odd posts are control centers. Even posts lie on a shared edge or corner;
            // clamp indices to [0, ControlSide - 1] so perimeter halo queries stay in bounds.
            int cx0 = Math.Clamp((px - 1) >> 1, 0, ControlSide - 1);
            int cz0 = Math.Clamp((pz - 1) >> 1, 0, ControlSide - 1);
            int cx1 = Math.Min(ControlSide - 1, cx0 + (1 - (px & 1)));
            int cz1 = Math.Min(ControlSide - 1, cz0 + (1 - (pz & 1)));
            float shift = 0.25f * (
                _offsets[cz0 * ControlSide + cx0]
                + _offsets[cz0 * ControlSide + cx1]
                + _offsets[cz1 * ControlSide + cx0]
                + _offsets[cz1 * ControlSide + cx1]);
            return h = (float)(Sample(px, pz).Meters().ToDisplayDouble() + shift);
        }
    }

    private static float Plane(Meter center, Meter dx, Meter dz, int x, int z)
        => (float)center.Meters().ToDisplayDouble() + 0.5f *
           (x * (float)dx.Meters().ToDisplayDouble() + z * (float)dz.Meters().ToDisplayDouble());

    // Same registration as dynamic_water.gdshader. A connected interval
    // gets a single translation so registration cannot add a hydraulic step.
    private static float ExposureAboveGround(
        ReadOnlySpan<WaterVisualCell> cells,
        int index,
        int x,
        int z,
        float groundMeters)
    {
        ref readonly WaterVisualCell c = ref cells[index];
        float waterSurfaceMeters = Plane(c.CenterStageMeters, c.StageRiseXMeters, c.StageRiseZMeters, x, z);
        float depthMeters = Plane(c.CenterSignedDepthMeters, c.DepthRiseXMeters, c.DepthRiseZMeters, x, z);
        float highestBedRelMeters = -depthMeters;
        if (depthMeters > 0f && (x != 0 || z != 0))
        {
            const int side = 2 * ShoreSide;
            Span<Vector2> intervals = stackalloc Vector2[3];
            int count = 0;
            for (int j = 0; j <= Math.Abs(z); j++)
            {
                for (int i = 0; i <= Math.Abs(x); i++)
                {
                    if (i == 0 && j == 0) continue;
                    ref readonly WaterVisualCell other = ref cells[index + x * i + z * j * side];
                    int u = i == 0 ? x : -x;
                    int v = j == 0 ? z : -z;
                    float otherDepth = Plane(other.CenterSignedDepthMeters, other.DepthRiseXMeters, other.DepthRiseZMeters, u, v);
                    if (otherDepth <= 0f) continue;
                    float trace = Plane(other.CenterStageMeters, other.StageRiseXMeters, other.StageRiseZMeters, u, v) - waterSurfaceMeters;
                    intervals[count++] = new Vector2(trace - otherDepth, trace);
                }
            }
            float low = -depthMeters, high = 0f;
            for (int pass = 0; pass < count; pass++)
            {
                for (int i = 0; i < count; i++)
                {
                    Vector2 interval = intervals[i];
                    if (interval.X >= high || interval.Y <= low) continue;
                    low = Math.Min(low, interval.X);
                    high = Math.Max(high, interval.Y);
                    highestBedRelMeters = Math.Max(highestBedRelMeters, interval.X);
                }
            }
        }
        return Math.Min(waterSurfaceMeters - groundMeters, -highestBedRelMeters);
    }

    private static ShoreSupportData ReadShoreSupport(TerrainField field, CellCoord coord, int lod, int gridStep, bool ready)
        => ReadShoreSupport(field, coord, lod, gridStep, ready, out _);

    private static ShoreSupportData ReadShoreSupport(
        TerrainField field,
        CellCoord coord,
        int lod,
        int gridStep,
        bool ready,
        out RegisteredGround? ground)
    {
        ground = null;
        if (!UsesShoreProjection(field, lod, gridStep, ready)
            || field.Unified2mHydrology?.CaptureWaterControls() is not { } controls)
            return ShoreSupportData.Empty;

        const int side = 2 * ShoreSide;
        (Meter west, Meter north) = coord.OriginMeters();
        Meter pad = Meter.Create(ShorePadM);
        WaterVisualCell[] buffer = ArrayPool<WaterVisualCell>.Shared.Rent(side * side);
        try
        {
            Span<WaterVisualCell> cells = buffer.AsSpan(0, side * side);
            WaterVisualCell.ProjectRegion(controls, west - pad, north - pad,
                field.ValleyDatumAslMeters, side, cells);

            byte[]? wetMask = null;
            byte[]? openPostBits = null;
            var cuts = new List<ShoreCut>();
            float threshold = (float)SnowpackPhysics.OpenWaterSnowMeltDepthMeters.Meters().ToDisplayDouble();
            Span<float> levels = stackalloc float[9];

            for (int z = 0; z < side; z++)
            {
                for (int x = 0; x < side; x++)
                {
                    int k = z * side + x;
                    ref readonly WaterVisualCell control = ref cells[k];
                    if (control.MeanDepthMeters.Meters() <= Fraction.Zero) continue;
                    if (wetMask == null)
                    {
                        wetMask = new byte[ShoreWetMaskBytes];
                        openPostBits = new byte[ShoreOpenPostBitBytes];
                        ground = new RegisteredGround(field, west - pad, north - pad, cells);
                    }
                    wetMask[(z >> 1) * ShoreSide + (x >> 1)] = 1;

                    // Only geometry selection needs the outer control ring. It
                    // lies at least 6.5 m away, beyond the 6 m snow distance limit.
                    if (x == 0 || z == 0 || x == side - 1 || z == side - 1) continue;
                    double h = control.CenterSignedDepthMeters.Meters().ToDisplayDouble();
                    double dx = 0.5 * control.DepthRiseXMeters.Meters().ToDisplayDouble();
                    double dz = 0.5 * control.DepthRiseZMeters.Meters().ToDisplayDouble();
                    if (h + Math.Abs(dx) + Math.Abs(dz) <= threshold) continue;

                    int center = (2 * z + 1) * ShoreEdtSide + 2 * x + 1;
                    int count = 0;
                    for (int j = -1; j <= 1; j++)
                    {
                        for (int i = -1; i <= 1; i++)
                        {
                            float bed = ground!.Height(2 * x + i + 1, 2 * z + j + 1);
                            float level = ExposureAboveGround(cells, k, i, j, bed) - threshold;
                            levels[4 + j * 3 + i] = level;
                            if (level <= 0f) continue;
                            count++;
                            int q = center + j * ShoreEdtSide + i;
                            openPostBits![q >> 3] |= (byte)(1 << (q & 7));
                        }
                    }

                    if (count == 0 || count == 9) continue;
                    for (int j = 0; j < 2; j++)
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            int a = j * 3 + i;
                            ShoreCut.AddTriangle(cuts, center, levels, a, a + 1, a + 3);
                            ShoreCut.AddTriangle(cuts, center, levels, a + 1, a + 4, a + 3);
                        }
                    }
                }
            }

            return wetMask == null
                ? ShoreSupportData.Empty
                : new ShoreSupportData(wetMask, openPostBits!, cuts.Count == 0 ? Array.Empty<ShoreCut>() : cuts.ToArray());
        }
        finally
        {
            ArrayPool<WaterVisualCell>.Shared.Return(buffer);
        }
    }

    // Cell-local construction only. The original meter grid and skirts retain their
    // indices, so feature placement can still address the original meter grid.
    private sealed class ShoreMesh
    {
        private const int Side = 4 * CellSpanM + 1;
        private const int EdtSide = ShoreEdtSide;
        private readonly ShoreSupportData _support;
        private readonly RegisteredGround _ground;
        private readonly int _blockedEdges;
        private readonly int _blockedCorners;
        // 1-based vertex IDs: 0 = unallocated, (id - 1) = actual vertex index in PreparedCell.Verts.
        private readonly int[] _ids = new int[Side * Side];
        private readonly List<int> _skirtSources = new();
        private int _extra;
        private double[] _distSq = null!;

        public ShoreMesh(ShoreSupportData support, CellBoundaryMask boundaryMask, RegisteredGround ground)
        {
            _support = support;
            _ground = ground;
            _blockedEdges = (boundaryMask.CoarserNeighborEdges | boundaryMask.UnrefinedNeighborEdges) & 0xF;
            _blockedCorners = boundaryMask.CoarserOrUnrefinedCorners & 0xF;
        }

        private bool Wet(int x, int z) => _support.CellWetMask[(z + ShorePadM) * ShoreSide + x + ShorePadM] != 0;

        private bool Refined(int x, int z)
        {
            if ((x < 0 && (_blockedEdges & EdgeWestBit) != 0)
                || (x >= CellSpanM && (_blockedEdges & EdgeEastBit) != 0)
                || (z < 0 && (_blockedEdges & EdgeNorthBit) != 0)
                || (z >= CellSpanM && (_blockedEdges & EdgeSouthBit) != 0))
            {
                return false;
            }
            if ((x < 0 || x >= CellSpanM) && (z < 0 || z >= CellSpanM))
            {
                int corner = (x < 0 ? 0 : 1) + (z < 0 ? 0 : 2);
                if ((_blockedCorners & (1 << corner)) != 0) return false;
            }
            // One dry transition square on each side keeps a coarse chord out
            // of the control itself. This is a mesh selection, not an inundation.
            for (int j = z - 1; j <= z + 1; j++)
            {
                for (int i = x - 1; i <= x + 1; i++)
                {
                    if (Wet(i, j)) return true;
                }
            }
            return false;
        }

        public double[] OpenWaterSeeds()
        {
            _distSq = new double[EdtSide * EdtSide];
            byte[] openBits = _support.OpenPostBits;
            for (int q = 0; q < _distSq.Length; q++)
                _distSq[q] = (openBits[q >> 3] & (1 << (q & 7))) != 0 ? 0.0 : 1e9;
            return _distSq;
        }

        public void RefineDistances()
        {
            ShoreCut.Apply(_support.Cuts, _distSq);
        }

        private float Height(int x, int z)
            => _ground.Height(x + 4 * ShorePadM, z + 4 * ShorePadM);

        public bool Emit(int x, int z, int firstExtra, List<int> triangles)
        {
            if (!Refined(x, z)) return false;
            bool west = Refined(x - 1, z), east = Refined(x + 1, z);
            bool north = Refined(x, z - 1), south = Refined(x, z + 1);
            Span<int> grid = stackalloc int[25];
            for (int j = 0; j <= 4; j++)
            {
                for (int i = 0; i <= 4; i++)
                {
                    // Collapse only the hanging nodes at an unsplit meter edge.
                    // Endpoints therefore remain shared even after snow displacement.
                    int u = ((j == 0 && !north) || (j == 4 && !south)) ? (i < 2 ? 0 : 4) : i;
                    int v = ((i == 0 && !west) || (i == 4 && !east)) ? (j < 2 ? 0 : 4) : j;
                    int qx = x * 4 + u, qz = z * 4 + v;
                    ref int id = ref _ids[qz * Side + qx];
                    if (id == 0)
                    {
                        id = ((qx | qz) & 3) == 0
                            ? (qz / 4) * CellGridSide + qx / 4 + 1
                            : firstExtra + ++_extra;
                    }
                    grid[j * 5 + i] = id - 1;
                }
            }
            static void Add(List<int> dst, int a, int b, int c)
            {
                if (a == b || b == c || c == a) return;
                dst.Add(a); dst.Add(b); dst.Add(c);
            }
            for (int j = 0; j < 4; j++)
            {
                for (int i = 0; i < 4; i++)
                {
                    int a = j * 5 + i;
                    Add(triangles, grid[a], grid[a + 1], grid[a + 5]);
                    Add(triangles, grid[a + 1], grid[a + 6], grid[a + 5]);
                }
            }
            return true;
        }

        // Emit after the entire top surface has assigned its quarter-post IDs.
        // A chord between the meter endpoints can span a channel as a wall.
        public void EmitSkirt(List<int> indices, int topA, int topB, int botA, int botB)
        {
            int a = 4 * (topA / CellGridSide * Side + topA % CellGridSide);
            int b = 4 * (topB / CellGridSide * Side + topB % CellGridSide);
            int step = (b - a) / 4;
            for (int k = 1; k < 4; k++)
            {
                int next = _ids[a + k * step] - 1;
                if (next < 0) continue;
                int bottom = CellGridSide * (CellGridSide + 4) + _extra + _skirtSources.Count;
                _skirtSources.Add(next);
                AddSkirtQuad(indices, topA, next, botA, bottom);
                topA = next;
                botA = bottom;
            }
            AddSkirtQuad(indices, topA, topB, botA, botB);
        }

        public void Complete(PreparedCell p)
        {
            if (_extra == 0) return;
            int first = p.Verts.Length;
            int baseGridVertCount = CellGridSide * CellGridSide;
            int count = first + _extra + _skirtSources.Count;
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
                bool updatedBaseBoundary = false;
                if (id < first)
                {
                    // An unsplit edge must retain the coarser side's input attributes.
                    int i = x / 4, j = z / 4;
                    if (!Refined(i, j) || !Refined(i - 1, j) || !Refined(i, j - 1) || !Refined(i - 1, j - 1))
                        continue;
                    p.Verts[id].Y = Height(x, z);
                    updatedBaseBoundary = id < baseGridVertCount && (i == 0 || i == CellSpanM || j == 0 || j == CellSpanM);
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
                Vector3 tangent = new Vector3(1f, gx, 0f).Normalized();
                p.Tangents[a] = tangent.X;
                p.Tangents[a + 1] = tangent.Y;
                p.Tangents[a + 2] = tangent.Z;
                p.Tangents[a + 3] = -1f;

                int d = (z + 4 * ShorePadM) * EdtSide + x + 4 * ShorePadM;
                p.Custom1[a] = Distance(d);
                Vector2 grad = new Vector2(
                    Distance(d + 1) - Distance(d - 1),
                    Distance(d + EdtSide) - Distance(d - EdtSide)) * 2f;
                if (grad.LengthSquared() > 1f) grad = grad.Normalized();
                p.Custom2[a] = grad.X;
                p.Custom2[a + 1] = grad.Y;

                // Propagate updated perimeter base-vertex height/normal/snow attributes down
                // to the pre-copied base skirt vertices so shoreline skirts never tear.
                if (updatedBaseBoundary)
                {
                    int gxIdx = x / 4, gzIdx = z / 4;
                    if (gzIdx == 0)
                        CopySkirtVertex(id, baseGridVertCount + gxIdx, p.Verts, p.Normals, p.Tangents, p.Colors, p.Custom0, p.Custom1, p.Custom2, p.Custom3, p.Uvs, p.Uvs2);
                    if (gzIdx == CellSpanM)
                        CopySkirtVertex(id, baseGridVertCount + CellGridSide + gxIdx, p.Verts, p.Normals, p.Tangents, p.Colors, p.Custom0, p.Custom1, p.Custom2, p.Custom3, p.Uvs, p.Uvs2);
                    if (gxIdx == 0)
                        CopySkirtVertex(id, baseGridVertCount + CellGridSide * 2 + gzIdx, p.Verts, p.Normals, p.Tangents, p.Colors, p.Custom0, p.Custom1, p.Custom2, p.Custom3, p.Uvs, p.Uvs2);
                    if (gxIdx == CellSpanM)
                        CopySkirtVertex(id, baseGridVertCount + CellGridSide * 3 + gzIdx, p.Verts, p.Normals, p.Tangents, p.Colors, p.Custom0, p.Custom1, p.Custom2, p.Custom3, p.Uvs, p.Uvs2);
                }
            }

            for (int n = 0; n < _skirtSources.Count; n++)
            {
                CopySkirtVertex(_skirtSources[n], first + _extra + n, p.Verts, p.Normals, p.Tangents,
                    p.Colors, p.Custom0, p.Custom1, p.Custom2, p.Custom3, p.Uvs, p.Uvs2);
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
                {
                    values[4 * id + k] = values[4 * a + k] * wa + values[4 * b + k] * wb
                        + values[4 * c + k] * wc + values[4 * d + k] * wd;
                }
            }
            Blend(p.Custom0); Blend(p.Custom1); Blend(p.Custom2); Blend(p.Custom3);
        }
    }

    // Keep the actual triangle ranges for camera and deformed-snow sampling.
    // Reconstructible from mesh data, including on startup cache hits.
    internal sealed class ShoreLookup
    {
        private const float BarycentricEdgeTolerance = -1e-4f;
        private readonly int[] _start = new int[CellSpanM * CellSpanM + 1];
        private readonly Vector3[] _verts;
        private readonly int[] _indices;

        public static ShoreLookup? From(PreparedCell p)
            => !p.ShoreSupport.IsEmpty && p.Verts.Length > CellGridSide * (CellGridSide + 4)
                ? p.Shore ??= new ShoreLookup(p)
                : null;

        private ShoreLookup(PreparedCell p)
        {
            _verts = p.Verts;
            _indices = p.Indices;
            int end = p.TopTriangleIndexCount > 0 && p.TopTriangleIndexCount <= _indices.Length
                ? p.TopTriangleIndexCount
                : _indices.Length;

            for (int k = 0; k < end; k += 3)
            {
                if (p.TopTriangleIndexCount <= 0)
                {
                    int second = _indices[k + 1];
                    if (second >= CellGridSide * CellGridSide && second < CellGridSide * (CellGridSide + 4))
                        break;
                }
                Vector3 sum = _verts[_indices[k]] + _verts[_indices[k + 1]] + _verts[_indices[k + 2]];
                int sqX = Math.Clamp((int)(sum.X / 3f), 0, CellSpanM - 1);
                int sqZ = Math.Clamp((int)(sum.Z / 3f), 0, CellSpanM - 1);
                _start[sqZ * CellSpanM + sqX + 1] += 3;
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
                Vector3 p = _verts[_indices[k]];
                Vector3 e = _verts[_indices[k + 1]] - p;
                Vector3 f = _verts[_indices[k + 2]] - p;
                float det = e.X * f.Z - e.Z * f.X;
                if (MathF.Abs(det) <= 1e-12f) continue;

                float invDet = 1f / det;
                float u = ((x - p.X) * f.Z - (z - p.Z) * f.X) * invDet;
                float v = ((z - p.Z) * e.X - (x - p.X) * e.Z) * invDet;
                float w = 1f - u - v;
                if (u < BarycentricEdgeTolerance || v < BarycentricEdgeTolerance || w < BarycentricEdgeTolerance)
                    continue;

                float cu = MathF.Max(0f, u);
                float cv = MathF.Max(0f, v);
                float cw = MathF.Max(0f, w);
                float sumW = cu + cv + cw;
                float norm = sumW > 0f ? 1f / sumW : 1f;
                a = _indices[k];
                b = _indices[k + 1];
                c = _indices[k + 2];
                d = a;
                wb = cu * norm;
                wc = cv * norm;
                wa = cw * norm;
                wd = 0f;
                y = p.Y + e.Y * wb + f.Y * wc;
                return true;
            }
            return false;
        }

        internal Vector3 Point(int index) => _verts[index];

        /// <summary>
        /// Returns true when the 1 m grid square at cell-local integer coordinates (<paramref name="x"/>, <paramref name="z"/>)
        /// was subdivided into a 4x4 quarter-meter shoreline grid (32 triangles = 96 indices).
        /// </summary>
        internal bool QuarterGrid(int x, int z)
        {
            if ((uint)x >= (uint)CellSpanM || (uint)z >= (uint)CellSpanM)
                return false;
            int square = z * CellSpanM + x;
            return _start[square + 1] - _start[square] == 4 * 4 * 6;
        }

        public bool TryHeight(float x, float z, out float y)
        {
            int a = 0, b = 0, c = 0, d = 0;
            float wa = 0f, wb = 0f, wc = 0f, wd = 0f;
            return Sample(x, z, out y, ref a, ref b, ref c, ref d, ref wa, ref wb, ref wc, ref wd);
        }
    }
}
