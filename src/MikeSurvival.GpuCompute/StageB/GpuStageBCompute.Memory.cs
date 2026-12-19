using System;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    // Under known memory pressure, check the two required banks before materializing
    // a large CPU survey. A stale sample alone never rejects work.
    private bool CheckSurveyMemoryAdmission(StageBSubBasinInput input)
    {
        if (input.BackgroundMode is null)
            return true;
        if (input.BackgroundMode() == StageBBackgroundMode.Cancel)
            return false;
        if (_budget is null)
            return true;

        long minimumBytes = 4L * (2 * StageBLayout.PlanesPerBank + StageBLayout.UintFields) * input.Basin.InBasinCellCount;
        if (_budget.Memory.AvailableBytes >= minimumBytes)
            return true;

        bool cancelled = false;
        RunOnGpuThread(() =>
        {
            StageBBackgroundMode current = input.BackgroundMode();
            if (current == StageBBackgroundMode.Cancel)
            {
                cancelled = true;
                return;
            }
            if (current == StageBBackgroundMode.ContinueBackground)
                _vk!.CheckBackgroundMemoryAdmission(minimumBytes);
        });
        return !cancelled;
    }

    // Estimate the larger of the simultaneous survey and erosion GPU working sets.
    // Alignment and dynamic column growth are charged at each actual allocation.
    internal static long InitialWorkspaceBytes(PackedGrid grid, int configWords, int surveyWords, int structureWords)
    {
        long planeBytes = 4L * grid.Count;
        long directoryBytes = 4L * grid.Directory.Length;
        long commonBytes = (StageBLayout.PlanesPerBank + StageBLayout.UintFields) * planeBytes
            + directoryBytes + 24L + 20L * Math.Min(grid.Count, 1 << 20);
        long surveyBytes = 4L * (configWords + (long)surveyWords + structureWords);
        long statsBytes = 4L * StageBLayout.BoundaryWords(grid.ResolvedInput.Basin.OutletFaces.Count);
        long routingBytes = StageBLayout.PlanesPerBank * planeBytes
            + 4L * directoryBytes
            + 4L * grid.InBasinTiles.Length
            + statsBytes
            + Marshal.SizeOf<GpuStepParams>()
            + Math.Min(16L << 20, planeBytes);
        return commonBytes + Math.Max(surveyBytes, routingBytes);
    }
}
