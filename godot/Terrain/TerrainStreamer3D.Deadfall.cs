using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    // Extract from the transformed source meshes on the main thread. Cell
    // workers only need the immutable numeric profiles.
    private LogProfile _snagProfile = null!;

    internal sealed class LogProfile
    {
        private const int SectionBins = 64;
        // Breast-height calibration station and decay-collapse bounds matching
        // design/deadfall-rendering-design.md and deadwood_seam.gdshader.
        private const float BreastHeightStationMeters = 1.37f;
        private const float DecayCollapseStartFrac = 0.32f;
        private const float DecayCollapseEndFrac = 0.78f;
        private const float MaxDecayLengthShrinkFrac = 0.25f;
        private const float MaxDecayVerticalFlattenFrac = 0.36f;
        private const float MaxDecayHorizontalShrinkFrac = 0.08f;
        private const float MaxDecaySinkRadiusMult = 0.58f;

        public readonly WildernessAssets.MeshAsset Asset;
        private readonly float _nativeLengthMeters;
        private readonly float _balancePointFraction;
        private readonly record struct SupportPoint(float LongitudinalFraction, float LocalHeightMeters, float NormalizedLateral);
        private readonly record struct SectionEdge(float StartFraction, float EndFraction, float StartZ, float EndZ);
        private readonly SupportPoint[] _supports;
        private readonly SectionEdge[][] _sections;
        private readonly float _halfWidthMeters;

        private static int BinIndex(float fraction) => Math.Clamp((int)(fraction * SectionBins), 0, SectionBins - 1);

        public LogProfile(WildernessAssets.MeshAsset asset)
        {
            Asset = asset;
            _nativeLengthMeters = asset.NativeHeightM;
            _balancePointFraction = ComputeTrunkBalancePoint(_nativeLengthMeters);
            (_supports, _sections, _halfWidthMeters) = MeasureSnag();
        }

        // Integrate r^2 and y * r^2 along the piecewise linear taper. A common
        // elliptical flattening multiplies both integrals by the same factor.
        private static float ComputeTrunkBalancePoint(float lengthMeters)
        {
            double volume = 0.0, moment = 0.0;
            for (int i = 0; i < SnagBoleRadiiM.Length; i++)
            {
                double stationY = i * SnagRingPitchM;
                if (stationY >= lengthMeters) break;
                double segmentLength = i + 1 == SnagBoleRadiiM.Length
                    ? lengthMeters - stationY
                    : Math.Min(SnagRingPitchM, lengthMeters - stationY);
                double radiusA = SnagBoleRadiiM[i];
                double radiusB = SnagRadiusAt((float)(stationY + segmentLength));
                double segmentVolume = segmentLength * (radiusA * radiusA + radiusA * radiusB + radiusB * radiusB) / 3.0;
                volume += segmentVolume;
                moment += stationY * segmentVolume
                    + segmentLength * segmentLength * (radiusA * radiusA + 2.0 * radiusA * radiusB + 3.0 * radiusB * radiusB) / 12.0;
            }
            return (float)(moment / (volume * lengthMeters));
        }

        public readonly record struct LogShape(float LengthM, float VerticalScale, float HorizontalScale, float SinkM);

        public LogShape Shape(float lengthMeters, float radiusMeters, byte decayByte)
        {
            // Calibrate the trunk at the original breast-height station once so
            // tip collapse never widens the trunk diameter.
            float stationMeters = lengthMeters >= BreastHeightStationMeters
                ? _nativeLengthMeters * BreastHeightStationMeters / lengthMeters
                : 0f;
            float radialScale = radiusMeters / SnagRadiusAt(stationMeters);
            float collapseFrac = GodotMath.SmoothStep01(DecayCollapseStartFrac, DecayCollapseEndFrac, decayByte / 255f);
            return new LogShape(
                lengthMeters * (1f - MaxDecayLengthShrinkFrac * collapseFrac),
                radialScale * (1f - MaxDecayVerticalFlattenFrac * collapseFrac),
                radialScale * (1f - MaxDecayHorizontalShrinkFrac * collapseFrac),
                radiusMeters * MaxDecaySinkRadiusMult * collapseFrac);
        }

        private (SupportPoint[], SectionEdge[][], float) MeasureSnag()
        {
            // Traverse emitted triangle indices so only active surface geometry
            // contributes to ground contact supports and water-cut sections.
            var vertices = new HashSet<Vector3>();
            var cuts = new HashSet<SectionEdge>[SectionBins];
            for (int i = 0; i < SectionBins; i++) cuts[i] = new HashSet<SectionEdge>();

            foreach ((Mesh mesh, Transform3D transform) in Asset.Parts)
            {
                for (int surfaceIndex = 0; surfaceIndex < mesh.GetSurfaceCount(); surfaceIndex++)
                {
                    string? matName = mesh.SurfaceGetMaterial(surfaceIndex)?.ResourceName;
                    if (matName == "FallenSnagEndCapHeartwood" || matName == WildernessAssets.FallenSnagBranchCutsMetaKey)
                        continue;

                    var arrays = mesh.SurfaceGetArrays(surfaceIndex);
                    Vector3[] points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    // A cut-end cap surface composed solely of copied rim positions adds no
                    // new supports; its triangulation diagonals must not enter water cuts.
                    if (surfaceIndex > 0 && Array.TrueForAll(points, p => vertices.Contains(transform * p)))
                        continue;

                    Variant indexArray = arrays[(int)Mesh.ArrayType.Index];
                    int[] indices = indexArray.VariantType == Variant.Type.PackedInt32Array
                        ? indexArray.AsInt32Array() : Array.Empty<int>();
                    bool indexed = indices.Length > 0;
                    int count = indexed ? indices.Length : points.Length;
                    Vector3 TransformVertex(int k) => transform * points[indexed ? indices[k] : k];

                    for (int i = 0; i < count; i += 3)
                    {
                        for (int j = 0; j < 3; j++)
                        {
                            Vector3 startPt = TransformVertex(i + j);
                            Vector3 endPt = TransformVertex(i + (j + 1) % 3);
                            vertices.Add(startPt);
                            if (startPt.Y > endPt.Y) (startPt, endPt) = (endPt, startPt);
                            var edge = new SectionEdge(
                                startPt.Y / _nativeLengthMeters,
                                endPt.Y / _nativeLengthMeters,
                                startPt.Z,
                                endPt.Z);
                            for (int k = BinIndex(edge.StartFraction); k <= BinIndex(edge.EndFraction); k++)
                                cuts[k].Add(edge);
                        }
                    }
                }
            }

            var sections = new SectionEdge[SectionBins][];
            for (int i = 0; i < SectionBins; i++)
            {
                sections[i] = new SectionEdge[cuts[i].Count];
                cuts[i].CopyTo(sections[i]);
            }

            // Support of a section against a ground plane is the minimum projected vertex.
            // Keep both gentle and steep probe slopes [D] to resolve cross-slopes and stub ends.
            var retained = new HashSet<Vector3>();
            var bestProjection = new float[SectionBins];
            var extremeVertex = new Vector3[SectionBins];
            foreach (float probeSlope in new[] { 0.25f, 1f })
            {
                for (int dirX = -1; dirX <= 1; dirX++)
                {
                    for (int dirY = -1; dirY <= 1; dirY++)
                    {
                        Array.Fill(bestProjection, float.PositiveInfinity);
                        foreach (Vector3 pt in vertices)
                        {
                            int bin = BinIndex(pt.Y / _nativeLengthMeters);
                            float projected = pt.Z + probeSlope * (pt.X * dirX + pt.Y * dirY);
                            if (projected >= bestProjection[bin]) continue;
                            bestProjection[bin] = projected;
                            extremeVertex[bin] = pt;
                        }
                        for (int bin = 0; bin < SectionBins; bin++)
                        {
                            if (float.IsFinite(bestProjection[bin]))
                                retained.Add(extremeVertex[bin]);
                        }
                    }
                }
            }

            float halfWidth = 0f;
            foreach (Vector3 pt in retained)
                halfWidth = MathF.Max(halfWidth, MathF.Abs(pt.X));
            if (!(halfWidth > 0f))
                throw new InvalidOperationException("Fallen snag mesh has no support width.");

            var supports = new SupportPoint[retained.Count];
            int next = 0;
            foreach (Vector3 pt in retained)
                supports[next++] = new SupportPoint(pt.Y / _nativeLengthMeters, pt.Z, pt.X / halfWidth);
            return (supports, sections, halfWidth);
        }

        public float LowerEdge(float fraction)
        {
            float lowest = float.PositiveInfinity;
            foreach (SectionEdge edge in _sections[BinIndex(fraction)])
            {
                if (fraction < edge.StartFraction || fraction > edge.EndFraction) continue;
                if (edge.StartFraction == edge.EndFraction)
                {
                    lowest = MathF.Min(lowest, MathF.Min(edge.StartZ, edge.EndZ));
                    continue;
                }
                float t = (fraction - edge.StartFraction) / (edge.EndFraction - edge.StartFraction);
                lowest = MathF.Min(lowest, Mathf.Lerp(edge.StartZ, edge.EndZ, t));
            }
            if (!float.IsFinite(lowest))
                throw new InvalidOperationException("Missing cross section of fallen snag.");
            return lowest;
        }

        /// <summary>
        /// Samples ground elevation along the fallen log footprint and solves its resting pitch and elevation.
        /// <paramref name="initialLengthMeters"/> sets the station sampling resolution from the pre-decay
        /// log length, while <paramref name="shape"/> provides the decayed physical resting dimensions.
        /// </summary>
        public Transform3D Fit(
            PreparedCell cell,
            TerrainField terrain,
            double cellOriginXMeters,
            double cellOriginZMeters,
            double buttWorldXMeters,
            double buttWorldZMeters,
            float dirX,
            float dirZ,
            float initialLengthMeters,
            LogShape shape)
        {
            float sampleStepMeters = (float)DynamicWaterField.CellSizeMeters.Meters().ToDisplayDouble();
            int stationCount = Math.Max(2, (int)MathF.Ceiling(initialLengthMeters / sampleStepMeters));
            // A pitched butt can project behind the origin. Add one station beyond each end
            // and sample five lateral tracks from center to the widest remaining branch tips.
            int stride = stationCount + 3;
            Span<float> groundHeights = stackalloc float[5 * stride];
            ShoreLookup? shore = ShoreLookup.From(cell);
            for (int row = -2; row <= 2; row++)
            {
                float lateralOffsetMeters = 0.5f * row * _halfWidthMeters * shape.HorizontalScale;
                for (int i = -1; i <= stationCount + 1; i++)
                {
                    float distMeters = shape.LengthM * i / stationCount;
                    groundHeights[(row + 2) * stride + i + 1] = SampleShoreAwareGroundHeightMeters(
                        cell.GridHeights,
                        cell.LodStepM,
                        terrain,
                        cellOriginXMeters,
                        cellOriginZMeters,
                        buttWorldXMeters + dirX * distMeters - dirZ * lateralOffsetMeters,
                        buttWorldZMeters + dirZ * distMeters + dirX * lateralOffsetMeters,
                        shore);
                }
            }

            var buttLocalXZ = new Vector3((float)(buttWorldXMeters - cellOriginXMeters), 0f, (float)(buttWorldZMeters - cellOriginZMeters));
            return SolveRestingPose(shape, stationCount, groundHeights, buttLocalXZ, dirX, dirZ);
        }

        private Transform3D SolveRestingPose(
            LogShape shape,
            int stationCount,
            ReadOnlySpan<float> groundHeights,
            Vector3 buttLocalXZ,
            float dirX,
            float dirZ)
        {
            int stride = stationCount + 3;
            float lengthMeters = shape.LengthM;
            float verticalScale = shape.VerticalScale;
            // Lower the trunk until it contacts ground. A lone support toward the tip
            // pitches it tip-up, and one toward the butt pitches it tip-down.
            float minPitchRad = -MathF.PI * 0.5f;
            float maxPitchRad = MathF.PI * 0.5f;
            float sinPitch = 0f, cosPitch = 1f;
            float buttElevationMeters = 0f;

            for (int iter = 0; iter < 18; iter++)
            {
                float pitchRad = (minPitchRad + maxPitchRad) * 0.5f;
                sinPitch = MathF.Sin(pitchRad);
                cosPitch = MathF.Cos(pitchRad);
                float buttSideSupport = float.NegativeInfinity;
                float tipSideSupport = float.NegativeInfinity;

                foreach (SupportPoint point in _supports)
                {
                    float t = point.LongitudinalFraction;
                    float localH = point.LocalHeightMeters * verticalScale;
                    float projectedFrac = t * cosPitch - localH * sinPitch / lengthMeters;
                    float stationCoord = Math.Clamp(1f + projectedFrac * stationCount, 0f, stationCount + 2);
                    int stationIdx = Math.Min((int)stationCoord, stationCount + 1);
                    float lateralTrack = (point.NormalizedLateral + 1f) * 2f;
                    int trackIdx = Math.Min((int)lateralTrack, 3);
                    int baseIdx = trackIdx * stride + stationIdx;

                    float nearRow = Mathf.Lerp(groundHeights[baseIdx], groundHeights[baseIdx + 1], stationCoord - stationIdx);
                    float farRow = Mathf.Lerp(groundHeights[baseIdx + stride], groundHeights[baseIdx + stride + 1], stationCoord - stationIdx);
                    float bedHeight = Mathf.Lerp(nearRow, farRow, lateralTrack - trackIdx);
                    float requiredButtY = bedHeight - (lengthMeters * t * sinPitch + localH * cosPitch);

                    // Tipping moment depends on horizontal distance from the center-of-mass vertical line.
                    float leverArm = projectedFrac - _balancePointFraction * cosPitch;
                    if (leverArm <= 0f) buttSideSupport = MathF.Max(buttSideSupport, requiredButtY);
                    if (leverArm >= 0f) tipSideSupport = MathF.Max(tipSideSupport, requiredButtY);
                }

                buttElevationMeters = MathF.Max(buttSideSupport, tipSideSupport);
                if (buttSideSupport == tipSideSupport) break;
                if (buttSideSupport > tipSideSupport) maxPitchRad = pitchRad;
                else minPitchRad = pitchRad;
            }

            buttLocalXZ.Y = buttElevationMeters - shape.SinkM;
            var axisDir = new Vector3(dirX * cosPitch, sinPitch, dirZ * cosPitch);
            var axisSide = new Vector3(-dirZ, 0f, dirX);
            var axisUp = axisSide.Cross(axisDir);
            var basis = new Basis(axisSide * shape.HorizontalScale, axisDir * (lengthMeters / _nativeLengthMeters), axisUp * verticalScale);
            return new Transform3D(basis, buttLocalXZ);
        }
    }
}
