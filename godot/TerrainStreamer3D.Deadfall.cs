using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    // Extract from the transformed source meshes on the main thread. Cell
    // workers only need the immutable numeric profiles.
    private LogProfile _snagProfile = null!, _trunkProfile = null!, _rootedProfile = null!;

    private sealed class LogProfile
    {
        private const int Bins = 64;
        public readonly WildernessAssets.MeshAsset Asset;
        public readonly bool Upright;
        public readonly float Length, Radius, Centre;
        private readonly float[] _bottom = new float[Bins];
        private readonly record struct Support(float Fraction, float Height, float Lateral);
        private readonly record struct Edge(float Start, float End, float StartZ, float EndZ);
        private readonly Support[] _supports;
        private readonly Edge[][] _sections;
        private readonly float _halfWidth;

        private static int Bin(float fraction) => Math.Clamp((int)(fraction * Bins), 0, Bins - 1);

        public LogProfile(WildernessAssets.MeshAsset asset, bool upright)
        {
            Asset = asset;
            Upright = upright;
            Length = upright ? asset.NativeHeightM : asset.NativeSizeM.X;
            Centre = upright ? 0f : asset.NativeSizeM.Y * 0.5f;
            if (upright)
            {
                Radius = asset.NativeTrunkBaseRadiusM;
                if (!(Radius > 0f)) throw new InvalidOperationException("Fallen snag mesh has no measurable radius.");
                (_supports, _sections, _halfWidth) = MeasureSnag();
                return;
            }

            var top = new float[Bins];
            Array.Fill(_bottom, float.PositiveInfinity);
            Array.Fill(top, float.NegativeInfinity);
            foreach (var (mesh, transform) in asset.Parts)
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var arrays = mesh.SurfaceGetArrays(s);
                foreach (var vertex in arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                {
                    var p = transform * vertex;
                    float t = p.X / Length + 0.5f;
                    float h = p.Y - Centre;
                    int i = Bin(t);
                    _bottom[i] = Math.Min(_bottom[i], h);
                    top[i] = Math.Max(top[i], h);
                }
            }
            var diameters = new float[Bins];
            int count = 0;
            for (int i = 0; i < Bins; i++)
            {
                if (!float.IsFinite(_bottom[i])) continue;
                diameters[count++] = top[i] - _bottom[i];
            }
            Array.Sort(diameters, 0, count);
            Radius = diameters[count / 2] * 0.5f;
            if (!(Radius > 0f)) throw new InvalidOperationException("Fallen trunk mesh has no measurable diameter.");
            // A scan can have empty bins between consecutive vertex rings.
            for (int i = 0; i < Bins; i++)
            {
                if (float.IsFinite(_bottom[i])) continue;
                int next = i+1;
                while (next < Bins && !float.IsFinite(_bottom[next])) next++;
                _bottom[i] = next == Bins ? _bottom[i-1] : i == 0 ? _bottom[next]
                    : Mathf.Lerp(_bottom[i-1], _bottom[next], 1f/(next-i+1));
            }
            _supports = new Support[Bins + 1];
            for (int i = 0; i <= Bins; i++)
            {
                float t = i / (float)Bins;
                _supports[i] = new Support(t, LowerEdge(t), 0f);
            }
        }

        private (Support[], Edge[][], float) MeasureSnag()
        {
            // Trimming the branches removes triangles but leaves their vertices in the buffer.
            // Only emitted triangles participate in ground support or liquid intersection.
            var vertices = new HashSet<Vector3>();
            var cuts = new HashSet<Edge>[Bins];
            for (int i = 0; i < Bins; i++) cuts[i] = new HashSet<Edge>();
            foreach (var (mesh, transform) in Asset.Parts)
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var arrays = mesh.SurfaceGetArrays(s);
                var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var indexArray = arrays[(int)Mesh.ArrayType.Index];
                var indices = indexArray.VariantType == Variant.Type.PackedInt32Array
                    ? indexArray.AsInt32Array() : Array.Empty<int>();
                bool indexed = indices.Length > 0;
                int count = indexed ? indices.Length : points.Length;
                Vector3 Point(int k) => transform * points[indexed ? indices[k] : k];
                for (int i = 0; i < count; i += 3)
                for (int j = 0; j < 3; j++)
                {
                    Vector3 a = Point(i + j), b = Point(i + (j + 1) % 3);
                    vertices.Add(a);
                    if (a.Y > b.Y) (a, b) = (b, a);
                    var edge = new Edge(a.Y / Length, b.Y / Length, a.Z, b.Z);
                    for (int k = Bin(edge.Start); k <= Bin(edge.End); k++) cuts[k].Add(edge);
                }
            }
            var sections = new Edge[Bins][];
            for (int i = 0; i < Bins; i++)
            {
                sections[i] = new Edge[cuts[i].Count];
                cuts[i].CopyTo(sections[i]);
            }

            // Support of a section against a plane is the minimum projected vertex.
            // Keep both gentle and steep directions [D] to resolve cross-slopes and stub ends.
            var retained = new HashSet<Vector3>();
            var best = new float[Bins];
            var extreme = new Vector3[Bins];
            foreach (float grade in new[] { 0.25f, 1f })
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                Array.Fill(best, float.PositiveInfinity);
                foreach (Vector3 p in vertices)
                {
                    int k = Bin(p.Y / Length);
                    float projected = p.Z + grade * (p.X * dx + p.Y * dy);
                    if (projected >= best[k]) continue;
                    best[k] = projected;
                    extreme[k] = p;
                }
                for (int k = 0; k < Bins; k++)
                    if (float.IsFinite(best[k])) retained.Add(extreme[k]);
            }
            float width = 0;
            foreach (Vector3 p in retained) width = MathF.Max(width, MathF.Abs(p.X));
            if (!(width > 0f)) throw new InvalidOperationException("Fallen snag mesh has no support width.");
            var supports = new Support[retained.Count];
            int next = 0;
            foreach (Vector3 p in retained)
                supports[next++] = new Support(p.Y / Length, p.Z, p.X / width);
            return (supports, sections, width);
        }

        public float LowerEdge(float fraction)
        {
            if (Upright)
            {
                float h = float.PositiveInfinity;
                foreach (var edge in _sections[Bin(fraction)])
                {
                    if (fraction < edge.Start || fraction > edge.End) continue;
                    if (edge.Start == edge.End)
                    {
                        h = MathF.Min(h, MathF.Min(edge.StartZ, edge.EndZ));
                        continue;
                    }
                    float u = (fraction - edge.Start) / (edge.End - edge.Start);
                    h = MathF.Min(h, Mathf.Lerp(edge.StartZ, edge.EndZ, u));
                }
                if (!float.IsFinite(h)) throw new InvalidOperationException("Missing transverse section of fallen snag.");
                return h;
            }
            float t = Math.Clamp(fraction * Bins - 0.5f, 0f, Bins - 1f);
            int i = (int)t;
            return Mathf.Lerp(_bottom[i], _bottom[Math.Min(i + 1, Bins - 1)], t - i);
        }

        public Transform3D Fit(PreparedCell cell, TerrainField terrain, double minX, double minZ,
            double wx, double wz, float rx, float rz, float length, float radius,
            out Vector3 dir, out float buttY,
            float verticalFlatten = 1.0f, float horizontalScale = 1.0f, float extraSinkM = 0.0f)
        {
            float scale = radius / Radius;
            float vertScale = scale * verticalFlatten;
            float horizScale = scale * horizontalScale;
            float cellSize = (float)DynamicWaterField.CellSizeMeters.Meters().ToDisplayDouble();
            int n = Math.Max(2, (int)MathF.Ceiling(length / cellSize));
            // Sample once across the longest possible horizontal projection.
            int stride = n + 1, centre = Upright ? stride : 0;
            Span<float> ground = stackalloc float[2 * centre + stride];
            var shore = ShoreLookup.From(cell);
            int flanks = Upright ? 1 : 0;
            for (int row = -flanks; row <= flanks; row++)
            {
                float offset = row * _halfWidth * horizScale;
                for (int i = 0; i <= n; i++)
                {
                    float d = length * i / n;
                    ground[centre + row * stride + i] = SampleHeroWorldHeight(cell.GridHeights, cell.LodStepM, terrain,
                        minX, minZ, wx + rx*d - rz*offset, wz + rz*d + rx*offset, cell.Custom1, shore);
                }
            }

            // Lower the beam until it contacts ground. A lone support toward
            // the tip rotates it tip-up, and one toward the butt does the reverse.
            float lo = -MathF.PI/2, hi = MathF.PI/2;
            float sin = 0, cos = 1;
            buttY = 0;
            for (int iter = 0; iter < 18; iter++)
            {
                float pitch = (lo+hi)*0.5f;
                sin = MathF.Sin(pitch);
                cos = MathF.Cos(pitch);
                float left = float.NegativeInfinity, right = float.NegativeInfinity;
                foreach (var point in _supports)
                {
                    float t = point.Fraction, h = point.Height * vertScale;
                    float projected = t*cos - h*sin/length;
                    float x = Math.Clamp(projected*n, 0f, n);
                    int j = Math.Min((int)x, n-1);
                    float bed = Mathf.Lerp(ground[centre+j], ground[centre+j+1], x-j);
                    if (point.Lateral != 0f)
                    {
                        int k = point.Lateral < 0f ? j : 2*stride+j;
                        float flank = Mathf.Lerp(ground[k], ground[k+1], x-j);
                        bed = Mathf.Lerp(bed, flank, MathF.Abs(point.Lateral));
                    }
                    float support = bed - (length*t*sin + h*cos);
                    // The tipping moment depends on horizontal distance from the weight line.
                    float arm = Upright ? projected - 0.5f*cos : t - 0.5f;
                    if (arm <= 0f) left = Math.Max(left, support);
                    if (arm >= 0f) right = Math.Max(right, support);
                }
                buttY = Math.Max(left,right);
                if (left == right) break;
                if (left > right) hi = pitch;
                else lo = pitch;
            }
            buttY -= extraSinkM;

            dir = new Vector3(rx*cos,sin,rz*cos);
            var side = new Vector3(-rz,0,rx);
            var up = side.Cross(dir);
            var axial = dir * (length / Length);
            var basis = Upright ? new Basis(side*horizScale, axial, up*vertScale)
                : new Basis(axial, up*vertScale, side*horizScale);
            var butt = new Vector3((float)(wx-minX), buttY, (float)(wz-minZ));
            var origin = Upright ? butt : butt + dir*(length*0.5f) - up*(Centre*vertScale);
            return new Transform3D(basis, origin);
        }
    }
}
