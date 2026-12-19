using System;
using System.Diagnostics;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Standalone physical-invariant and resource-budget verifier for <see cref="GpuStageBCompute"/>.
/// Separated from the core solver so verification checks and benchmark thresholds stay isolated.
/// </summary>
internal static class StageBInvariantVerifier
{
    private const double MaxAllowedVramMiB = 450.0;
    private const double MaxAllowedSolveMs = 10_000.0;

    internal static GpuStageBCompute.StageBInvariantResult Verify(
        GpuStageBCompute compute,
        TerrainField terrain,
        UnifiedSubBasinDescriptor basin)
    {
        if (compute is null) throw new ArgumentNullException(nameof(compute));
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        if (basin is null) throw new ArgumentNullException(nameof(basin));

        var input = new StageBSubBasinInput(
            basin,
            terrain.VoronoiTerrain,
            terrain.Geology,
            terrain.ValleyDatumAslMeters);

        // Exercise the real async ThreadPool -> StageB-GPU worker thread path (identical to live play).
        var stopwatch = Stopwatch.StartNew();
        StageBSubBasinOutput gpuOut = Task.Run(() => compute.SolveSubBasin(input)).GetAwaiter().GetResult();
        double solveMs = stopwatch.Elapsed.TotalMilliseconds;

        // Read atomic diagnostics snapshot published on solve completion.
        long peakVramBytes = compute.LastAllocatedVramBytes;
        double allocatedVramMiB = peakVramBytes / (1024.0 * 1024.0);

        bool[] mask = gpuOut.InBasinMask;
        int width = basin.GridWidth;
        int height = basin.GridHeight;
        int cellCount = checked(width * height);
        if (mask.Length != cellCount)
        {
            throw new InvalidOperationException(
                $"Stage B mask length ({mask.Length}) does not match basin dimensions ({width}x{height} = {cellCount}).");
        }

        int inBasinCount = 0;
        bool allFiniteAndValid = true;
        double maxBedErrorMeters = 0.0;
        StageBBedDiagnostics diagnostics = gpuOut.BedDiagnostics
            ?? throw new InvalidOperationException("Stage B solve completed without bed diagnostics.");
        double cutBelowReceiverMeters = diagnostics.MaxFluvialUndershootMeters.Meters().ToDisplayDouble();
        double parentMeanDeficitMeters = diagnostics.MaxParentMeanDeficitMeters.Meters().ToDisplayDouble();
        double unexplainedPitMeters = diagnostics.MaxPitBeforeWeatheringMeters.Meters().ToDisplayDouble();
        double maxIncisionMeters = 0.0;

        for (int z = 0; z < height; z++)
        {
            int rowBase = z * width;
            for (int x = 0; x < width; x++)
            {
                int index = rowBase + x;
                if (!mask[index])
                    continue;

                inBasinCount++;
                double surfaceMeters = gpuOut.SurfaceElevLocalMeters[index].Meters().ToDisplayDouble();
                double regolithMeters = gpuOut.RegolithDepthMeters[index].Meters().ToDisplayDouble();
                double carveMeters = gpuOut.BedCarveMeters[index].Meters().ToDisplayDouble();
                if (!double.IsFinite(surfaceMeters) || !double.IsFinite(regolithMeters)
                    || regolithMeters < 0.0 || !double.IsFinite(carveMeters))
                {
                    allFiniteAndValid = false;
                }

                double bedrockMeters = gpuOut.BedrockElevLocalMeters[index].Meters().ToDisplayDouble();
                maxBedErrorMeters = Math.Max(maxBedErrorMeters, Math.Abs(surfaceMeters - (bedrockMeters + regolithMeters)));

                double dischargeM3PerSec = gpuOut.BankfullDischargeM3PerSec[index].CubicMetersPerSec().ToDisplayDouble();
                if (!double.IsFinite(dischargeM3PerSec) || dischargeM3PerSec <= 0.0)
                    allFiniteAndValid = false;
                if (carveMeters > maxIncisionMeters)
                    maxIncisionMeters = carveMeters;
            }
        }

        // Verify every owned L3 page edge round-trips through the L3 publication format.
        var pages = StageBL3Container.UnpackFromSubBasinOutput(gpuOut);
        StageBSubBasinOutput restored = StageBL3Container.ReconstructSubBasinOutput(
            basin,
            input.ValleyDatumAslMeters,
            gpuOut.PourPointBankfullOutflowM3PerSec,
            pages);

        double maxL3SeamErrorMeters = 0.0;
        const int side = StageBL3Container.SideL0;
        int edgeCount = 0;
        for (int z = 0; z < height; z++)
        {
            bool zOnEdge = z % side == 0 || z % side == side - 1;
            int rowBase = z * width;
            for (int x = 0; x < width; x++)
            {
                if (!zOnEdge && x % side != 0 && x % side != side - 1)
                    continue;
                int index = rowBase + x;
                if (!mask[index])
                    continue;
                if (!restored.InBasinMask[index])
                    allFiniteAndValid = false;

                double seamDiffMeters = (gpuOut.SurfaceElevLocalMeters[index] - restored.SurfaceElevLocalMeters[index])
                    .Abs().Meters().ToDisplayDouble();
                if (seamDiffMeters > maxL3SeamErrorMeters)
                    maxL3SeamErrorMeters = seamDiffMeters;
                edgeCount++;
            }
        }
        if (edgeCount == 0)
            allFiniteAndValid = false;

        double pourPointDischargeM3PerSec = gpuOut.PourPointBankfullOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble();
        bool incisionOk = maxIncisionMeters > 0.3;
        bool runoffOk = double.IsFinite(pourPointDischargeM3PerSec) && pourPointDischargeM3PerSec > 0.0;
        bool seamOk = maxL3SeamErrorMeters < 0.0001;
        bool vramOk = allocatedVramMiB < MaxAllowedVramMiB;
        bool timeOk = solveMs < MaxAllowedSolveMs;
        bool physicalPassed = allFiniteAndValid && inBasinCount > 0 && incisionOk && runoffOk && seamOk
            && maxBedErrorMeters < 0.000001 && cutBelowReceiverMeters <= 0.001 && unexplainedPitMeters <= 0.001;
        bool passed = physicalPassed && vramOk && timeOk;

        string summary =
            $"StageB GPU closure and budgets {(passed ? "PASS" : "FAIL")} [{width}x{height}, {inBasinCount:N0} in-basin cells] " +
            $"solve={solveMs:F1}ms({timeOk}) GPUmem={allocatedVramMiB:F1}MiB({vramOk}) finite={allFiniteAndValid} " +
            $"outletDischarge={pourPointDischargeM3PerSec:F3}m^3/s({runoffOk}) maxCarve={maxIncisionMeters:F3}m({incisionOk}) " +
            $"maxL3SeamErr={maxL3SeamErrorMeters:F6}m({seamOk}) bedError={maxBedErrorMeters:F6}m " +
            $"fluvialUndershoot={cutBelowReceiverMeters:F6}m unexplainedPit={unexplainedPitMeters:F6}m " +
            $"parentMeanDeficit={parentMeanDeficitMeters:F6}m refined={gpuOut.Columns.Patches.Count}";

        return new GpuStageBCompute.StageBInvariantResult
        {
            Passed = passed,
            PhysicalInvariantsPassed = physicalPassed,
            GpuSolveMs = solveMs,
            InBasinCellCount = inBasinCount,
            PourPointDischargeM3PerSec = pourPointDischargeM3PerSec,
            MaxBedErrorMeters = maxBedErrorMeters,
            MaxFluvialUndershootMeters = cutBelowReceiverMeters,
            MaxPitBeforeWeatheringMeters = unexplainedPitMeters,
            MaxParentMeanDeficitMeters = parentMeanDeficitMeters,
            MaxIncisionMeters = maxIncisionMeters,
            MaxL3SeamErrorMeters = maxL3SeamErrorMeters,
            AllocatedVramMiB = allocatedVramMiB,
            Summary = summary,
        };
    }
}
