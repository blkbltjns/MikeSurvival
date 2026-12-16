using System;
using MikeSurvival.Model;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    // Under known pressure, check the two required banks before materializing
    // a large CPU survey. A stale sample alone can never reject work.
    private void PreflightSurvey(StageBSubBasinInput input)
    {
        if (_budget == null || input.BackgroundPending == null) return;
        long minimum = 4L * (2 * PlanesPerBank + UintFields) * input.Basin.InBasinCellCount;
        if (_budget.Memory.AvailableBytes >= minimum) return;
        RunOnGpuThread(() =>
        {
            if (input.BackgroundPending()) _vk!.PreflightMemory(minimum);
        });
    }

    // Estimate the larger of the simultaneous survey and erosion work sets.
    // Native alignment and column growth are charged at each actual allocation.
    internal static long InitialWorkspaceBytes(PackedGrid grid, int configWords, int surveyWords, int structureWords)
    {
        long plane = 4L * grid.Count;
        long directory = 4L * grid.Directory.Length;
        long common = (PlanesPerBank + UintFields) * plane + directory + 24L + 20L * Math.Min(grid.Count, 1 << 20);
        long survey = 4L * (configWords + (long)surveyWords + structureWords);
        long stats = 4L * BoundaryWords(grid.ResolvedInput.Basin.OutletFaces.Count);
        long routing = PlanesPerBank * plane + 4L * directory + 4L * grid.InBasinTiles.Length
            + stats + Marshal.SizeOf<GpuStepParams>() + Math.Min(16L << 20, plane);
        return common + Math.Max(survey, routing);
    }
}
