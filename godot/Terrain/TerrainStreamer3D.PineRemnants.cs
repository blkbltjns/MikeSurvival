using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private PineRemnants _pineRemnants = null!;

    // Built once from the same resident resources on raw and baked startup.
    // Only the immutable sites and mesh references are used by cell workers.
    internal sealed class PineRemnants : IDisposable
    {
        private const float CutSeamUvX = 0.0625f;
        private const float CutSeamUvTolerance = 1e-4f;
        private const int MaxSheddingSearchDays = 1 << 24;
        private const float SprayAtlasSizePx = 1024f;
        private const float SprayChartScalePx = 271f;
        private const float SprayPhysicalSpanMeters = 0.718037f;
        private const float SprayNormalSlopeX = 0.52f;
        private const float SprayNormalSlopeY = -0.14f;

        internal readonly record struct Site(Vector3 Pivot, Vector3 Center, Vector3 End, bool SurvivesFall);
        internal readonly Site[] Sites;
        internal readonly WildernessAssets.MeshAsset Standing = new();
        internal readonly ArrayMesh Spray = new();
        private readonly WildernessAssets _assets;
        private readonly ShaderMaterial _material;
        private readonly float _height;
        private int _day = int.MinValue;
        private bool _disposed;

        public PineRemnants(WildernessAssets assets)
        {
            if (assets.DeadSnag.Parts.Count == 0 || assets.FallenDeadSnag.Parts.Count == 0)
                throw new InvalidOperationException("PineRemnants requires populated DeadSnag and FallenDeadSnag assets.");
            if (assets.ConiferTreeVariants.Length == 0 || assets.ConiferTreeVariants[0].Parts.Count == 0)
                throw new InvalidOperationException("PineRemnants requires at least one populated conifer variant.");

            _assets = assets;

            var (source, local) = assets.DeadSnag.Parts[0];
            var arrays = source.SurfaceGetArrays(0);
            _height = assets.DeadSnag.NativeHeightM;
            Sites = ReadSites(arrays, assets.FallenDeadSnag.Parts[0].Mesh.SurfaceGetArrays(0));

            // Automatic simplification can discard fine terminals. Keep the original
            // triangle indices only for snags carrying these needle sprays.
            var stem = new ArrayMesh();
            stem.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            stem.SurfaceSetMaterial(0, source.SurfaceGetMaterial(0));
            Standing.Parts.Add((stem, local));
            Standing.NativeHeightM = assets.DeadSnag.NativeHeightM;
            Standing.NativeSpanM = assets.DeadSnag.NativeSpanM;
            Standing.NativeMaxHorizRadiusM = assets.DeadSnag.NativeMaxHorizRadiusM;
            Standing.NativeTrunkBaseRadiusM = assets.DeadSnag.NativeTrunkBaseRadiusM;
            Standing.NativeTrunkBaseOffsetXZ = assets.DeadSnag.NativeTrunkBaseOffsetXZ;
            Standing.NativeSizeM = assets.DeadSnag.NativeSizeM;
            Standing.RootPlungeM = assets.DeadSnag.RootPlungeM;
            Standing.RootBarkMaterial = assets.DeadSnag.RootBarkMaterial;
            if (assets.DeadSnag.BarkVariants != null)
            {
                foreach ((TreeSpecies species, WildernessAssets.MeshAsset snag) in assets.DeadSnag.BarkVariants)
                {
                    if (snag.Parts.Count > 0 && snag.Parts[0].Mesh.GetSurfaceCount() > 0)
                        Standing.BindBark(species, 0, snag.Parts[0].Mesh.SurfaceGetMaterial(0));
                }
            }

            Mesh living = assets.ConiferTreeVariants[0].Parts[0].Mesh;
            if (living.GetSurfaceCount() <= 2 || living.SurfaceGetMaterial(2) is not ShaderMaterial foliage)
                throw new InvalidOperationException("ConiferTreeVariants[0] surface 2 must be a ShaderMaterial carrying u_albedo_tex.");

            Shader sprayShader = GD.Load<Shader>("res://Shaders/pine_needle_spray.gdshader")
                ?? throw new InvalidOperationException("Failed to load res://Shaders/pine_needle_spray.gdshader.");
            _material = new ShaderMaterial { Shader = sprayShader };
            _material.SetShaderParameter("u_needle_scan_tex", foliage.GetShaderParameter("u_albedo_tex"));
            _assets.RegisterPineNeedleSprayMaterial(_material);
            BuildSpray();
        }

        public void UpdateClock(TerrainWorld world)
        {
            int day = (int)Math.Floor(WorldTimeSeconds.Seconds(world.Weather.SimTimeSeconds.Seconds()).Days().ToDisplayDouble());
            if (day == _day) return;
            _day = day;
            _material.SetShaderParameter("u_world_day", (float)day);
        }

        private static Site[] ReadSites(global::Godot.Collections.Array wood, global::Godot.Collections.Array fallen)
        {
            Vector3[] standing = wood[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            Vector2[] uv = wood[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            Vector3[] down = fallen[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var retained = new HashSet<Vector3>();
            foreach (int i in fallen[(int)Mesh.ArrayType.Index].AsInt32Array())
                retained.Add(down[i]);

            // Each five-sided tip has its own chart row. Its broken end has
            // a second UV seam. Work in source positions across both seams.
            var rows = new SortedDictionary<float, HashSet<Vector3>>();
            var cuts = new HashSet<Vector3>();
            foreach (int i in wood[(int)Mesh.ArrayType.Index].AsInt32Array())
            {
                float u = uv[i].X;
                if (MathF.Abs(u - CutSeamUvX) < CutSeamUvTolerance)
                    cuts.Add(standing[i]);
                float step = 40f * u;
                if (step < 0f || step > 4.002f || MathF.Abs(step - MathF.Round(step)) > 0.002f)
                    continue;
                if (!rows.TryGetValue(uv[i].Y, out HashSet<Vector3>? row))
                    rows.Add(uv[i].Y, row = new HashSet<Vector3>());
                row.Add(standing[i]);
            }

            var sites = new List<Site>();
            foreach (HashSet<Vector3> row in rows.Values)
            {
                if (row.Count != 10) continue;
                Vector3 center = Vector3.Zero, end = Vector3.Zero;
                int count = 0;
                foreach (Vector3 vertex in row)
                {
                    if (cuts.Contains(vertex)) end += vertex;
                    else { center += vertex; count++; }
                }
                if (count != 5) continue;
                center /= 5f;
                end /= 5f;

                Vector3 radial = new(center.X, 0f, center.Z);
                Vector3 pivot = center;
                if (radial.LengthSquared() > 1e-8f)
                {
                    foreach (Vector3 vertex in row)
                    {
                        if (!cuts.Contains(vertex) && vertex.Dot(radial) > pivot.Dot(radial))
                            pivot = vertex;
                    }
                }
                else
                {
                    foreach (Vector3 vertex in row)
                    {
                        if (!cuts.Contains(vertex))
                        {
                            pivot = vertex;
                            break;
                        }
                    }
                }
                sites.Add(new Site(pivot, center, end, row.IsSubsetOf(retained)));
            }
            return sites.ToArray();
        }

        public bool Add(
            Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
            Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>> colors,
            WorldFeature feature, Transform3D pose, float remainingLength, float packedRatio)
        {
            if (Sites.Length == 0 || feature.EcoGuild != PlantGuild.MontanePine || feature.CrownAtDeath is not { } crown)
                return false;
            float retained = (float)feature.RetainedNeedleFrac.ToDisplayDouble();
            if (retained <= 0f) return false;

            bool standing = feature.IsSnag;
            ulong id = standing ? feature.EcoStableId : feature.SourceTreeStableId;
            float crownBase = (1f - 0.576f) * (float)crown.PreDeathHeightMeters.Meters().ToDisplayDouble();
            int subCell = (pose.Origin.X >= CellSpanF * 0.5f ? 1 : 0) + (pose.Origin.Z >= CellSpanF * 0.5f ? 2 : 0);
            bool any = false;
            ulong phase = EcoDeterministicHash.FastMix(id);
            for (int i = 0; i < Sites.Length; i++)
            {
                Site site = Sites[i];
                if ((!standing && !site.SurvivesFall) || remainingLength * site.Pivot.Y / _height < crownBase)
                    continue;
                // A shifted low-discrepancy sequence assigns a fixed shedding rank
                // to each site, independent of the remaining cohort and fall cuts.
                ulong order = unchecked(phase + (ulong)i * 0x9E3779B97F4A7C15UL);
                double rank = ((order >> 32) + 0.5) / 4294967296.0;
                if (rank >= retained) continue;

                Transform3D spray = Fit(site, pose, standing ? packedRatio : 0f);
                AddCellBucket(buckets, subCell, Spray, null, spray, colors,
                    new Color(SheddingDay(feature, rank), 0f, 0f), true);
                any = true;
            }
            return any;
        }

        // Find the first unattached day directly on the monotone model curve,
        // so the world clock can shed needles between cell publications.
        private static int SheddingDay(WorldFeature feature, double rank)
        {
            int start = (int)Math.Floor(feature.CrownAtDeath!.SampleWorldTimeSeconds.Days().ToDisplayDouble());
            bool Attached(int day) => feature.RetainedNeedleFracAt(WorldTimeSeconds.FromDays(day)).ToDisplayDouble() > rank;
            int width = 1;
            while (width < MaxSheddingSearchDays && Attached(start + width))
                width *= 2;
            int end = start + width;
            while (end - start > 1)
            {
                int middle = start + (end - start) / 2;
                if (Attached(middle)) start = middle;
                else end = middle;
            }
            return end;
        }

        internal static Transform3D Fit(Site site, Transform3D pose, float ratio)
        {
            // Mirror fit_tree_radius from conifer_fit.gdshaderinc before applying the wood pose.
            Vector3 Point(Vector3 p)
            {
                float radius = new Vector2(p.X, p.Z).Length();
                if (ratio > 0f && ratio < 1f && radius < 1.718768f)
                {
                    float q = ratio / (1f - ratio);
                    float dr = (1.718768f - 0.32f * q) / (1.718768f - 0.32f);
                    float scale = radius <= 0.32f ? q : (0.32f * q + dr * (radius - 0.32f)) / radius;
                    p.X *= scale;
                    p.Z *= scale;
                }
                return pose * p;
            }
            Vector3 pivot = Point(site.Pivot);
            Vector3 center = Point(site.Center);
            Vector3 axis = (Point(site.End) - center).Normalized();
            Vector3 side = axis.Cross(pivot - center).Normalized();
            return new Transform3D(new Basis(side, axis, side.Cross(axis)), pivot);
        }

        private void BuildSpray()
        {
            // Source chart 3 in tools/build_conifers.py. Use its actual stem pixel
            // as the fan origin, and triangulate around that vertex.
            Vector2[] pixels =
            {
                new(313f, 317.5f), new(439.95f, 128.89939f), new(439.95f, 195.10061f),
                new(315.10061f, 319.95f), new(309.89939f, 319.95f), new(193.05f, 203.10061f),
                new(193.05f, 139.89939f), new(285.89939f, 47.05f), new(358.10061f, 47.05f)
            };
            var vertices = new Vector3[9];
            var normals = new Vector3[9];
            var uv = new Vector2[9];
            var triangles = new int[24];
            for (int i = 0; i < pixels.Length; i++)
            {
                Vector2 delta = (pixels[i] - pixels[0]) / SprayChartScalePx;
                vertices[i] = new Vector3(delta.X, -delta.Y, 0f) * SprayPhysicalSpanMeters;
                normals[i] = new Vector3(delta.X * SprayNormalSlopeX, delta.Y * SprayNormalSlopeY, 1f).Normalized();
                uv[i] = pixels[i] / SprayAtlasSizePx;
                if (i == 0) continue;
                int triOffset = (i - 1) * 3;
                triangles[triOffset + 0] = 0;
                triangles[triOffset + 1] = i;
                triangles[triOffset + 2] = i % 8 + 1;
            }

            var arrays = new global::Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = vertices;
            arrays[(int)Mesh.ArrayType.Normal] = normals;
            arrays[(int)Mesh.ArrayType.TexUV] = uv;
            arrays[(int)Mesh.ArrayType.Index] = triangles;
            Spray.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            Spray.SurfaceSetMaterial(0, _material);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            var disposed = new HashSet<GodotObject>();
            void DisposeOwned(GodotObject obj)
            {
                if (obj == null || !GodotObject.IsInstanceValid(obj)) return;
                if (disposed.Add(obj)) obj.Dispose();
            }

            if (Standing.BarkVariants != null)
            {
                foreach (WildernessAssets.MeshAsset variant in Standing.BarkVariants.Values)
                {
                    if (variant?.Parts == null) continue;
                    foreach ((Mesh mesh, _) in variant.Parts)
                        DisposeOwned(mesh);
                    variant.Parts.Clear();
                }
                Standing.BarkVariants.Clear();
            }
            if (Standing.Parts != null)
            {
                foreach ((Mesh mesh, _) in Standing.Parts)
                    DisposeOwned(mesh);
                Standing.Parts.Clear();
            }
            DisposeOwned(Spray);
            _assets.ClearPineNeedleSprayMaterialIfMatch(_material);
            DisposeOwned(_material);
        }
    }
}
