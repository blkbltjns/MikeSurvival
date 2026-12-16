using System;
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

        public LogProfile(WildernessAssets.MeshAsset asset, bool upright)
        {
            Asset = asset;
            Upright = upright;
            Length = upright ? asset.NativeHeightM : asset.NativeSizeM.X;
            Centre = upright ? 0f : asset.NativeSizeM.Y * 0.5f;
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
                    float t = upright ? p.Y / Length : p.X / Length + 0.5f;
                    float h = (upright ? p.Z : p.Y) - Centre;
                    int i = Math.Clamp((int)(t * Bins), 0, Bins - 1);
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
            Radius = upright ? asset.NativeTrunkBaseRadiusM : diameters[count / 2] * 0.5f;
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
        }

        public float LowerEdge(float fraction)
        {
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
            Span<float> ground = stackalloc float[n+1];
            var shore = ShoreLookup.From(cell);
            for (int i = 0; i <= n; i++)
            {
                float d = length * i / n;
                if (shore != null && shore.TryHeight((float)(wx+rx*d-minX), (float)(wz+rz*d-minZ), out ground[i]))
                    continue;
                ground[i] = SampleHeroWorldHeight(cell.GridHeights, cell.LodStepM, terrain,
                    minX, minZ, wx+rx*d, wz+rz*d, cell.Custom1);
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
                for (int i = 0; i <= Bins; i++)
                {
                    float t = i/(float)Bins, h = LowerEdge(t)*vertScale;
                    float x = Math.Clamp((t*cos - h*sin/length)*n, 0f, n);
                    int j = Math.Min((int)x,n-1);
                    float support = Mathf.Lerp(ground[j],ground[j+1],x-j) - (length*t*sin + h*cos);
                    if (i <= Bins/2) left = Math.Max(left,support);
                    if (i >= Bins/2) right = Math.Max(right,support);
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
