using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Test-only helper that backs test <see cref="TerrainField"/> instances with the real standalone
/// Vulkan GPU Stage B solver. Clones share the coverage manager's compact pages
/// and donor exports. Full rectangular buffers are transient.
/// </summary>
internal static class TestTerrainCache
{
    private static readonly ConcurrentDictionary<int, Lazy<TerrainField>> SharedRealTemplates = new();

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
                field.AttachStageBCompute(CreateUncachedGpuStageBCompute());
                return field;
            }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    /// <summary>
    /// Creates a fresh mutable <see cref="TerrainField"/> sharing immutable Stage A &amp; Stage B static terrain
    /// with the per-seed template (continuous GPU terrain,
    /// isolated mutable DynamicWater/Weather/Eco).
    /// </summary>
    public static TerrainField CreateWithCachedStageB(int seed = 20260412)
        => new TerrainField(GetReadOnly(seed));

    private sealed class UncachedGpuStageBCompute : IStageBSubBasinCompute
    {
        private readonly GpuStageBCompute _gpu;

        public UncachedGpuStageBCompute(GpuStageBCompute gpu) => _gpu = gpu;

        public string BackendName => $"Test-Uncached{_gpu.BackendName}";

        public StageBSubBasinOutput SolveSubBasin(StageBSubBasinInput input)
            => _gpu.SolveSubBasin(input);
    }

}
