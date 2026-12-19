#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

// After the debug build, run Godot --headless --path godot res://DevAndReplay/DeadfallCheck.tscn.
public partial class DeadfallCheck : Node3D
{
    public override void _Ready()
    {
#if DEBUG
        try
        {
            Check();
            GetTree().Quit(0);
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
#else
        GetTree().Quit(0);
#endif
    }

#if DEBUG
    // Sample the four paths independently. Only the player and wind events mutate the stand.
    private static EcoFallenLog[] SampleFalls()
    {
        const ulong seed = 0x4D696B6553757276UL;
        EcoSiteCondition site = EcoReferenceSitePresets.NorthSubalpine;
        EcohydrologySubCellState cell = EcohydrologySpinupEngine.SpinUpCell(seed, 0, 0, (_, _) => site, new EcoSpinupWorkspace());
        EcoTree[] trees = cell.Trees ?? throw new InvalidOperationException("Spin-up cell has no trees.");
        EcoTree tree = trees.Where(t => !t.IsDead).MaxBy(t => t.DbhMeters.Meters().ToDisplayDouble());
        if (tree.StableId == 0)
            throw new InvalidOperationException("Spin-up cell has no live trees.");

        EcoFallenLog snag = EcohydrologyField.CreateSnagFallLog(
            tree.StableId, tree.Guild, tree.XMeters, tree.ZMeters,
            tree.DbhMeters, tree.HeightMeters * EcohydrologyField.ComputeSnagBrokenTopHeightFrac(tree.StableId),
            tree.WoodyBiomassKg, tree.YawRadians);
        EcoFallenLog strike = EcohydrologyField.CreateLightningFallLog(
            tree.StableId, tree.Guild, tree.XMeters, tree.ZMeters,
            tree.DbhMeters, tree.HeightMeters, tree.WoodyBiomassKg, true, tree.YawRadians);
        int count = cell.FallenLogs?.Length ?? 0;
        var stamp = new PlayerFellingStamp(cell.LastUpdatedWorldTimeSeconds, tree.StableId, tree.YawRadians);
        if (!EcohydrologyField.ApplyPlayerFelling(cell, stamp) || cell.FallenLogs is null || cell.FallenLogs.Length != count + 1)
            throw new InvalidOperationException("One felled tree must leave one trunk.");
        EcoFallenLog harvest = cell.FallenLogs.Single(l => l.SourceTreeStableId == tree.StableId);
        var storm = new EcoMetTick(
            274, TempC.C(4), TempC.C(-1), IrradianceWPerM2.WPerM2(100),
            Fraction.Of(.65), PressureKpa.Kpa(.3), PressureKpa.Kpa(70), SpeedMps.Mps(Fraction.Of(38)),
            Meter.Zero, Meter.Zero, WorldSeconds.Seconds(86400));
        EcoWaterEnergyAudit audit = default;
        EcohydrologyField.StepDailySlowEcology(cell, seed, 0, site, storm, ref audit);
        EcoFallenLog[] logs = cell.FallenLogs ?? throw new InvalidOperationException("Spin-up cell has no fallen logs.");
        EcoFallenLog wind = logs.First(l => l.Source == EcoFallenLogSource.Windthrow);
        if (logs.Select(l => l.SourceTreeStableId).Distinct().Count() != logs.Length)
            throw new InvalidOperationException("A tree was counted twice.");

        return new[] { snag, harvest, strike, wind };
    }

    private static void Check()
    {
        using WildernessAssets.DisposableMeshAssetHandle handle = WildernessAssets.LoadFallenSnagForVerification();
        WildernessAssets.MeshAsset asset = handle.Asset;
        var profile = new TerrainStreamer3D.LogProfile(asset);
        using var terrain = new TerrainField();
        var grid = new TerrainStreamer3D.PreparedCell { LodStepM = 1, GridHeights = new float[55 * 55] };
        const double cellOriginXMeters = 54.0;
        const double cellOriginZMeters = -108.0;
        const double buttLocalXMeters = 10.0;
        const double buttLocalZMeters = 26.0;
        static float Plane(float x, float z) => (x - 10) * .08f + (z - 26) * .12f;
        for (int i = 0; i < grid.GridHeights.Length; i++)
            grid.GridHeights[i] = Plane(i % 55, i / 55);

        // Trimmed branches can leave unreferenced vertices. Inspect only emitted triangles.
        (Mesh mesh, Transform3D local) = asset.Parts.Single();
        AssertSingleConnectedComponentFromBasalRing(mesh, local);

        var vertices = new HashSet<Vector3>();
        for (int s = 0; s < mesh.GetSurfaceCount(); s++)
        {
            using global::Godot.Collections.Array data = mesh.SurfaceGetArrays(s);
            Vector3[] points = data[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            foreach (int i in data[(int)Mesh.ArrayType.Index].AsInt32Array())
                vertices.Add(local * points[i]);
        }

        foreach (EcoFallenLog initial in SampleFalls())
        {
            EcoFallenLog log = initial;
            float length = (float)log.LengthMeters.Meters().ToDisplayDouble();
            float radius = (float)log.RadiusMeters.Meters().ToDisplayDouble();
            // Match LogProfile.Shape's basal fallback when a broken snag is shorter than 1.37 m DBH height.
            float station = length < 1.37f ? 1e-4f : asset.NativeHeightM * 1.37f / length;
            float width = DiameterAt(mesh, local, station);
            Vector3 prior = default;
            int previous = -1;
            int weeks = 0;
            do
            {
                if (++weeks > 300 * 52)
                    throw new InvalidOperationException($"{log.Source} remained past a full 300-year spin-up.");
                int d = log.DecayByte;
                if (d == previous) continue;
                var shape = profile.Shape(length, radius, log.DecayByte);
                Transform3D xf = profile.Fit(
                    grid,
                    terrain,
                    cellOriginXMeters,
                    cellOriginZMeters,
                    cellOriginXMeters + buttLocalXMeters,
                    cellOriginZMeters + buttLocalZMeters,
                    1,
                    0,
                    length,
                    shape);
                if (MathF.Abs(xf.Origin.X - (float)buttLocalXMeters) > 1e-4f
                    || MathF.Abs(xf.Origin.Z - (float)buttLocalZMeters) > 1e-4f)
                    throw new InvalidOperationException(
                        $"{log.Source} decay {d} local butt origin {xf.Origin} expected ({buttLocalXMeters}, _, {buttLocalZMeters}).");
                float diameter = width * xf.Basis.X.Length();
                float height = width * xf.Basis.Z.Length();
                float span = asset.NativeHeightM * xf.Basis.Y.Length();
                float gap = float.PositiveInfinity;
                foreach (Vector3 v in vertices)
                {
                    Vector3 p = xf * v;
                    gap = MathF.Min(gap, p.Y - Plane(p.X, p.Z));
                }
                gap += shape.SinkM;
                // Area-equivalent DBH on the faceted mesh should agree within 1% [D].
                // Allow 2 mm [D] between the settled support and the known inclined plane.
                if (previous < 0 && (MathF.Abs(diameter / (2 * radius) - 1) > .01f || MathF.Abs(span - length) > .001f))
                    throw new InvalidOperationException($"{log.Source} fresh dimensions disagree with model.");
                if (MathF.Abs(gap) > .002f)
                    throw new InvalidOperationException($"{log.Source} decay {d} contact error {gap} m.");

                // No expansion or sudden loss of more than 1% in a single byte [D].
                var size = new Vector3(diameter, height, span);
                if (!size.IsFinite() || !float.IsFinite(gap))
                    throw new InvalidOperationException($"{log.Source} decay {d} gave nonfinite geometry.");
                if (previous >= 0)
                {
                    for (int axis = 0; axis < 3; axis++)
                    {
                        if (d != previous + 1 || size[axis] > prior[axis] + .00001f || size[axis] < prior[axis] * .99f)
                            throw new InvalidOperationException($"{log.Source} {previous} to {d}: {prior} to {size}.");
                    }
                }
                if (d is 104 or 105 || previous < 0 || d == 204)
                    GD.Print($"{log.Source} {d} width, height and length (m) {size}, support error (m) {gap:F6}");
                prior = size;
                previous = d;
            }
            while (EcohydrologyField.TryAdvanceLogDecay(ref log, WorldYears.Years(1.0 / 52), out _));

            // Continuous decay reaches removal at 80% mass loss (~204 / 255), so the final retained byte is 203 or 204.
            if (previous is not (203 or 204))
                throw new InvalidOperationException($"Unexpected last retained decay byte {previous}.");
        }
    }

    // Verify trimmed deadfall snag mesh forms a single connected component reachable from its basal ring.
    private static void AssertSingleConnectedComponentFromBasalRing(Mesh mesh, Transform3D local)
    {
        static Vector3I QuantizeMm(Vector3 p)
            => new Vector3I(Mathf.RoundToInt(p.X * 1000f), Mathf.RoundToInt(p.Y * 1000f), Mathf.RoundToInt(p.Z * 1000f));

        var adjacency = new Dictionary<Vector3I, HashSet<Vector3I>>();
        var nodeMinY = new Dictionary<Vector3I, float>();
        float globalMinY = float.PositiveInfinity;

        void AddEdge(Vector3I a, Vector3I b)
        {
            if (a == b) return;
            if (!adjacency.TryGetValue(a, out HashSet<Vector3I>? setA))
                adjacency[a] = setA = new HashSet<Vector3I>();
            setA.Add(b);
            if (!adjacency.TryGetValue(b, out HashSet<Vector3I>? setB))
                adjacency[b] = setB = new HashSet<Vector3I>();
            setB.Add(a);
        }

        for (int s = 0; s < mesh.GetSurfaceCount(); s++)
        {
            // Skip recessed procedural heartwood end-caps, which sit inset from the trunk shell rim.
            if (mesh.SurfaceGetMaterial(s)?.ResourceName == "FallenSnagEndCapHeartwood")
                continue;

            using global::Godot.Collections.Array data = mesh.SurfaceGetArrays(s);
            Vector3[] points = data[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int[] indices = data[(int)Mesh.ArrayType.Index].AsInt32Array();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 p0 = local * points[indices[i]];
                Vector3 p1 = local * points[indices[i + 1]];
                Vector3 p2 = local * points[indices[i + 2]];
                Vector3I k0 = QuantizeMm(p0);
                Vector3I k1 = QuantizeMm(p1);
                Vector3I k2 = QuantizeMm(p2);

                void RecordNode(Vector3I key, float y)
                {
                    if (!adjacency.ContainsKey(key))
                        adjacency[key] = new HashSet<Vector3I>();
                    if (!nodeMinY.TryGetValue(key, out float prev) || y < prev)
                        nodeMinY[key] = y;
                    if (y < globalMinY)
                        globalMinY = y;
                }

                RecordNode(k0, p0.Y);
                RecordNode(k1, p1.Y);
                RecordNode(k2, p2.Y);
                AddEdge(k0, k1);
                AddEdge(k1, k2);
                AddEdge(k2, k0);
            }
        }

        if (adjacency.Count == 0)
            throw new InvalidOperationException("Fallen snag mesh emitted zero triangles.");

        var visited = new HashSet<Vector3I>();
        var queue = new Queue<Vector3I>();
        float basalThresholdY = globalMinY + 0.15f;
        foreach ((Vector3I key, float y) in nodeMinY)
        {
            if (y <= basalThresholdY && visited.Add(key))
                queue.Enqueue(key);
        }

        while (queue.Count > 0)
        {
            Vector3I cur = queue.Dequeue();
            foreach (Vector3I next in adjacency[cur])
            {
                if (visited.Add(next))
                    queue.Enqueue(next);
            }
        }

        if (visited.Count != adjacency.Count)
        {
            throw new InvalidOperationException(
                $"Trimmed fallen snag mesh has disconnected geometry: {visited.Count}/{adjacency.Count} vertices reachable from basal ring.");
        }
    }

    // Integrate the oriented cross section at the original DBH station, independently of the taper table.
    private static float DiameterAt(Mesh mesh, Transform3D local, float station)
    {
        using global::Godot.Collections.Array data = mesh.SurfaceGetArrays(0);
        Vector3[] points = data[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        int[] indices = data[(int)Mesh.ArrayType.Index].AsInt32Array();
        float twiceArea = 0;
        for (int i = 0; i < indices.Length; i += 3)
        {
            Vector3 start = default;
            Vector3 end = default;
            for (int j = 0; j < 3; j++)
            {
                Vector3 a = local * points[indices[i + j]];
                Vector3 b = local * points[indices[i + (j + 1) % 3]];
                if ((a.Y < station) == (b.Y < station)) continue;
                Vector3 p = a.Lerp(b, (station - a.Y) / (b.Y - a.Y));
                if (a.Y < station) start = p;
                else end = p;
            }
            twiceArea += start.X * end.Z - start.Z * end.X;
        }
        return MathF.Sqrt(2 * MathF.Abs(twiceArea) / MathF.PI);
    }
#endif
}
