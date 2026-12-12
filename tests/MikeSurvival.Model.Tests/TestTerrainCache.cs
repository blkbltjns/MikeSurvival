using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Test-only helper that backs test <see cref="TerrainField"/> instances with the real standalone
/// Vulkan GPU Stage B solver (<see cref="GpuStageBCompute"/>), caching solved sub-basins by
/// <c>(Seed, BasinId)</c> across the test assembly so each distinct sub-basin is solved once on GPU.
/// </summary>
internal static class TestTerrainCache
{
    private static readonly ConcurrentDictionary<int, Lazy<TerrainField>> SharedRealTemplates = new();
    private static readonly ConcurrentDictionary<int, Lazy<TerrainField>> SharedFastTemplates = new();
    private static readonly ConcurrentDictionary<(int Seed, UnifiedSubBasinId BasinId), Lazy<StageBSubBasinOutput>> SolvedBasinCache = new();

    private static readonly Lazy<GpuStageBCompute> SharedGpuStageB = new(() =>
    {
        var compute = new GpuStageBCompute();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { compute.Dispose(); }
            catch { /* Best-effort teardown on process exit. */ }
        };
        return compute;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Returns the assembly-wide shared <see cref="GpuStageBCompute"/> instance.</summary>
    public static GpuStageBCompute GetSharedGpuStageB() => SharedGpuStageB.Value;

    /// <summary>Creates an uncached real Vulkan GPU Stage B compute backend for observer-independence tests.</summary>
    public static IStageBSubBasinCompute CreateUncachedGpuStageBCompute()
        => new UncachedGpuStageBCompute(SharedGpuStageB.Value);

    /// <summary>Returns a shared read-only <see cref="TerrainField"/> for <paramref name="seed"/>.</summary>
    public static TerrainField GetReadOnly(int seed = 20260412)
        => SharedRealTemplates.GetOrAdd(
            seed,
            s => new Lazy<TerrainField>(() =>
            {
                var field = new TerrainField(s);
                field.AttachStageBCompute(new CachingGpuStageBCompute(s));
                return field;
            }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    /// <summary>
    /// Creates a fresh mutable <see cref="TerrainField"/> sharing immutable Stage A &amp; Stage B static terrain
    /// with the per-seed template (real <see cref="StageBSubBasinSolver.FinalizeFromSolvedFields"/> hydraulics,
    /// isolated mutable DynamicWater/Weather/Eco).
    /// </summary>
    public static TerrainField CreateWithCachedStageB(int seed = 20260412)
        => new TerrainField(GetReadOnly(seed));

    /// <summary>
    /// Creates a fresh mutable <see cref="TerrainField"/> sharing immutable Stage A terrain with a minimal
    /// pass-through Stage B compute (zero channel carving/finalization). Intended for tests of unrelated subsystems
    /// (snow tracks, precipitation, walking physics, macro terrain surfaces).
    /// </summary>
    public static TerrainField CreateFastStageA(int seed = 20260412)
    {
        TerrainField template = SharedFastTemplates.GetOrAdd(
            seed,
            s => new Lazy<TerrainField>(() =>
            {
                var field = new TerrainField(s);
                field.AttachStageBCompute(FastStageAOnlyCompute.Instance);
                return field;
            }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        return new TerrainField(template);
    }

    /// <summary>
    /// Collects stream segment midpoints inside the origin sub-basin sorted closest to the basin interior
    /// centroid first so tests pick interior creeks without triggering neighboring sub-basins.
    /// </summary>
    public static IReadOnlyList<(Meter XMeters, Meter ZMeters)> SampleOriginBasinStreamCenterlines(TerrainField field)
    {
        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;
        StageBSubBasinOutput basin = stageB.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);
        double sumX = 0.0, sumZ = 0.0;
        int cellCount = basin.Basin.InteriorL3Cells.Length;
        for (int i = 0; i < cellCount; i++)
        {
            (long lx, long lz) = basin.Basin.InteriorL3Cells[i];
            sumX += WorldGrid.CoordCenterMeters(WorldGridLevel.L3, lx).Meters().ToDisplayDouble();
            sumZ += WorldGrid.CoordCenterMeters(WorldGridLevel.L3, lz).Meters().ToDisplayDouble();
        }
        double centerX = cellCount > 0 ? sumX / cellCount : 0.0;
        double centerZ = cellCount > 0 ? sumZ / cellCount : 0.0;

        var scored = new List<(double DistSq, Meter XMeters, Meter ZMeters)>(256);
        foreach ((long l3x, long l3z) in basin.Basin.InteriorL3Cells)
        {
            if (!stageB.TryGetL3Container(l3x, l3z, out StageBL3Container? cont) || cont is null)
                continue;
            StreamReachSegment[] segs = cont.StreamSegments;
            for (int i = 0; i < segs.Length; i++)
            {
                StreamReachSegment seg = segs[i];
                Meter mx = (seg.StartXMeters + seg.EndXMeters) * Fraction.Of(0.5);
                Meter mz = (seg.StartZMeters + seg.EndZMeters) * Fraction.Of(0.5);
                double dx = mx.Meters().ToDisplayDouble() - centerX;
                double dz = mz.Meters().ToDisplayDouble() - centerZ;
                scored.Add((dx * dx + dz * dz, mx, mz));
            }
        }
        scored.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
        var result = new List<(Meter, Meter)>(scored.Count);
        for (int i = 0; i < scored.Count; i++)
            result.Add((scored[i].XMeters, scored[i].ZMeters));
        return result;
    }

    /// <summary>
    /// Collects all <see cref="StreamReachSegment"/> entries from the solved origin sub-basin.
    /// </summary>
    public static void CollectOriginBasinStreamSegments(TerrainField field, List<StreamReachSegment> destination)
    {
        StageBCoverageManager stageB = field.LocalFluvialErosion.StageBCoverage;
        StageBSubBasinOutput basin = stageB.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);
        foreach ((long l3x, long l3z) in basin.Basin.InteriorL3Cells)
        {
            if (!stageB.TryGetL3Container(l3x, l3z, out StageBL3Container? cont) || cont is null)
                continue;
            StreamReachSegment[] segs = cont.StreamSegments;
            for (int i = 0; i < segs.Length; i++)
                destination.Add(segs[i]);
        }
    }

    private sealed class CachingGpuStageBCompute : IStageBSubBasinCompute
    {
        private readonly int _seed;

        public CachingGpuStageBCompute(int seed) => _seed = seed;

        public string BackendName => $"Test-Cached{SharedGpuStageB.Value.BackendName}";

        public StageBSubBasinOutput SolveSubBasin(StageBSubBasinInput input)
            => SolvedBasinCache.GetOrAdd(
                (_seed, input.Basin.Id),
                _ => new Lazy<StageBSubBasinOutput>(
                    () => SharedGpuStageB.Value.SolveSubBasin(input),
                    LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private sealed class UncachedGpuStageBCompute : IStageBSubBasinCompute
    {
        private readonly GpuStageBCompute _gpu;

        public UncachedGpuStageBCompute(GpuStageBCompute gpu) => _gpu = gpu;

        public string BackendName => $"Test-Uncached{_gpu.BackendName}";

        public StageBSubBasinOutput SolveSubBasin(StageBSubBasinInput input)
            => _gpu.SolveSubBasin(input);
    }

    private sealed class FastStageAOnlyCompute : IStageBSubBasinCompute
    {
        public static readonly FastStageAOnlyCompute Instance = new();

        public string BackendName => "Test-FastStageA";

        public StageBSubBasinOutput SolveSubBasin(StageBSubBasinInput input)
        {
            UnifiedSubBasinDescriptor d = input.Basin;
            int w = d.GridWidth;
            int h = d.GridHeight;
            int n = w * h;
            var elev = new Meter[n];
            var reg = new Meter[n];
            var bed = new Meter[n];
            var d50 = new Meter[n];
            var erod = new Fraction[n];
            var fracW = new Fraction[n];
            var qBank = new DischargeM3PerSec[n];
            var mask = new bool[n];
            var qBase = new DischargeM3PerSec[n];
            var wy = new Meter[n];
            var wd = new Meter[n];
            var hw = new Meter[n];
            var fx = new Fraction[n];
            var fz = new Fraction[n];
            var wet = new Fraction[n];
            var carve = new Meter[n];
            var distW = new Meter[n];
            var spd = new SpeedMps[n];
            var slp = new ChannelSlope[n];
            var fr = new FroudeNumber[n];
            var pond = new bool[n];

            Meter originX = d.OriginXMeters;
            Meter originZ = d.OriginZMeters;
            Meter cellM = StageBPhysicsConstants.CellSizeMeters;
            Meter regDef = Meter.Create(0.8);
            Meter d50Def = Meter.Create(0.05);
            Meter farWater = Meter.Create(100.0);
            Fraction fOne = Fraction.One;

            // Sample Stage A Voronoi at L2 (18 m) spacing and bilinearly interpolate across 2 m L0 cells
            // for sub-millisecond Stage-A-only initialization.
            const int step = 9; // L2 (18 m) / L0 (2 m)
            int cw = (w + step - 1) / step + 1;
            int ch = (h + step - 1) / step + 1;
            var coarseElev = new double[cw * ch];
            for (int cz = 0; cz < ch; cz++)
            {
                Meter wz = originZ + cellM * Fraction.Of(cz * step);
                for (int cx = 0; cx < cw; cx++)
                {
                    Meter wx = originX + cellM * Fraction.Of(cx * step);
                    coarseElev[cz * cw + cx] = input.Voronoi.SampleLocalElevationMeters(wx, wz).Meters().ToDisplayDouble();
                }
            }

            double invStep = 1.0 / step;
            for (int z = 0; z < h; z++)
            {
                int cz = z / step;
                double tz = (z - cz * step) * invStep;
                int row0 = cz * cw;
                int row1 = Math.Min(ch - 1, cz + 1) * cw;
                int dstRow = z * w;
                for (int x = 0; x < w; x++)
                {
                    int cx = x / step;
                    double tx = (x - cx * step) * invStep;
                    int cx1 = Math.Min(cw - 1, cx + 1);
                    double e00 = coarseElev[row0 + cx];
                    double e10 = coarseElev[row0 + cx1];
                    double e01 = coarseElev[row1 + cx];
                    double e11 = coarseElev[row1 + cx1];
                    double eVal = (e00 * (1.0 - tx) + e10 * tx) * (1.0 - tz) + (e01 * (1.0 - tx) + e11 * tx) * tz;

                    int idx = dstRow + x;
                    Meter mVal = Meter.Create(Math.Max(1.0, eVal));
                    elev[idx] = mVal;
                    reg[idx] = regDef;
                    bed[idx] = Meter.Max(Meter.Zero, mVal - regDef);
                    d50[idx] = d50Def;
                    erod[idx] = fOne;
                    wy[idx] = mVal;
                    distW[idx] = farWater;
                }
            }

            const int cellsPerL3 = 27;
            foreach ((long l3x, long l3z) in d.InteriorL3Cells)
            {
                int gx0 = (int)((l3x - d.OriginL3Ix) * cellsPerL3);
                int gz0 = (int)((l3z - d.OriginL3Iz) * cellsPerL3);
                for (int lz = 0; lz < cellsPerL3; lz++)
                {
                    int row = (gz0 + lz) * w + gx0;
                    for (int lx = 0; lx < cellsPerL3; lx++)
                        mask[row + lx] = true;
                }
            }

            return new StageBSubBasinOutput(
                d, input.ValleyDatumAslMeters,
                elev, reg, bed, d50, erod, fracW, qBank, mask,
                d.TotalBankfullRunoffM3PerSec,
                qBase, wy, wd, hw, fx, fz, wet, carve, distW, spd, slp, fr, pond,
                new bool[n],
                new Dictionary<(long L3x, long L3z), StreamReachSegment[]>(),
                new HashSet<(long L3x, long L3z)>());
        }
    }
}
