using System;
using System.Collections.Concurrent;
using System.Threading;
using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Test helper that backs <see cref="TerrainField"/> clones with a shared standalone Vulkan GPU
/// Stage B solver and per-seed static Stage A, geology, and Stage B terrain pages while isolating
/// each clone's mutable weather, hydrology, and ecology state.
/// </summary>
internal static class TestTerrainCache
{
    private static readonly ConcurrentDictionary<int, Lazy<TerrainField>> SharedRealTemplates = new();

    private static readonly Lazy<GpuStageBCompute> SharedGpuStageB = new(
        () => new GpuStageBCompute(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    static TestTerrainCache()
    {
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    private static void OnProcessExit(object? sender, EventArgs e)
    {
        foreach (Lazy<TerrainField> lazy in SharedRealTemplates.Values)
        {
            if (!lazy.IsValueCreated)
                continue;
            try { lazy.Value.Dispose(); }
            catch { /* Best-effort teardown on process exit. */ }
        }
        SharedRealTemplates.Clear();

        if (SharedGpuStageB.IsValueCreated)
        {
            try { SharedGpuStageB.Value.Dispose(); }
            catch { /* Best-effort teardown on process exit. */ }
        }
    }

    /// <summary>Returns the assembly-wide shared <see cref="GpuStageBCompute"/> instance.</summary>
    public static GpuStageBCompute GetSharedGpuStageB() => SharedGpuStageB.Value;

    private static TerrainField GetOrCreateTemplate(int seed)
        => SharedRealTemplates.GetOrAdd(
            seed,
            s => new Lazy<TerrainField>(() =>
            {
                var field = new TerrainField(s);
                field.AttachStageBCompute(GetSharedGpuStageB());
                return field;
            }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    /// <summary>
    /// Creates a fresh mutable <see cref="TerrainField"/> sharing immutable Stage A, geology, and
    /// Stage B static terrain pages with the per-seed template while isolating mutable dynamic
    /// water, weather, and ecology state. Callers must dispose the returned clone.
    /// </summary>
    public static TerrainField CreateWithCachedStageB(int seed = 20260412)
        => new TerrainField(GetOrCreateTemplate(seed));

    /// <summary>
    /// Pure Stage A estimate of how many unsolved L3 cells a Stage B query at (<paramref name="xMeters"/>,
    /// <paramref name="zMeters"/>) would require solving (0 when the owning sub-basin is already cached).
    /// </summary>
    public static int EstimateStageBSolveCostL3Cells(TerrainField field, Meter xMeters, Meter zMeters)
    {
        long l3x = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, xMeters);
        long l3z = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, zMeters);
        UnifiedWatershedPartitionResult survey = field.StageBCoverage.GetCanonicalSurvey(l3x, l3z);
        if (!survey.TryGetSubBasinAtL3(l3x, l3z, out UnifiedSubBasinDescriptor? basin) || basin is null)
            return int.MaxValue / 4;
        return field.StageBCoverage.IsSubBasinSolved(basin.Id) ? 0 : basin.InteriorL3Cells.Length;
    }
}
