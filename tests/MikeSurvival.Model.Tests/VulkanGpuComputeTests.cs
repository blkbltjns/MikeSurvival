using System;
using System.Collections.Generic;
using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[CollectionDefinition("VulkanGpu", DisableParallelization = true)]
public sealed class VulkanGpuCollectionDefinition
{
}

[Collection("VulkanGpu")]
public sealed class VulkanGpuComputeTests
{
    private readonly ITestOutputHelper _output;

    public VulkanGpuComputeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void StageB_RealVulkanGpu_MeetsChannelEnvelopeSeamAndPerformanceInvariants()
    {
        using var terrain = new TerrainField(20260412);
        UnifiedWatershedPartitionResult partition = UnifiedWatershedPartition.PartitionAroundSpawn(terrain);
        GpuStageBCompute gpuStageB = TestTerrainCache.GetSharedGpuStageB();

        GpuStageBCompute.StageBInvariantResult res = gpuStageB.VerifyGpuPhysicalInvariants(terrain, partition.TargetSubBasin);
        _output.WriteLine(res.Summary);

        Assert.True(res.Passed, $"Stage B real Vulkan GPU invariants failed:\n{res.Summary}");
        Assert.Contains("channelEnvelope=True", res.Summary, StringComparison.Ordinal);
        Assert.True(res.MaxL3SeamErrorMeters < 1e-4,
            $"Expected L3 seam error < 1e-4 m, got {res.MaxL3SeamErrorMeters:E3} m.");
        Assert.True(res.PourPointQ > 0.0,
            $"Expected positive pour-point discharge, got {res.PourPointQ:F4} m^3/s.");
        Assert.True(res.MaxIncisionMeters > 0.3,
            $"Expected meaningful channel incision > 0.3 m, got {res.MaxIncisionMeters:F3} m.");
    }

    [Fact]
    public void Watershed2m_RealVulkanGpu_ConservesMassAndCompositesRidgelineClipmap()
    {
        using var gpuWatershed = new GpuWatershedCompute();

        // 1. Real Vulkan GPU 2 m vertical + SWE mass conservation
        GpuWatershedCompute.GpuInvariantResult massRes = gpuWatershed.VerifyGpuMassConservation();
        _output.WriteLine(massRes.Summary);
        Assert.True(massRes.Passed, $"GPU watershed mass conservation failed: {massRes.Summary}");
        Assert.True(massRes.RelMassErr < 1e-6,
            $"Expected relative mass conservation error < 1e-6, got {massRes.RelMassErr:E3}.");

        // 2. Multi-subbasin ridgeline clipmap compositing across two adjacent sub-basins
        bool clipOk = gpuWatershed.VerifyMultiSubBasinRidgelineClipmap(
            out int compositedBasins, out int westNonZeroTexels, out int eastNonZeroTexels);
        _output.WriteLine(
            $"Ridgeline clipmap compositing: ok={clipOk} basins={compositedBasins} westWet={westNonZeroTexels} eastWet={eastNonZeroTexels}");
        Assert.True(clipOk,
            $"Expected 2-basin ridgeline clipmap compositing to succeed (basins={compositedBasins}, west={westNonZeroTexels}, east={eastNonZeroTexels}).");
        Assert.Equal(2, compositedBasins);
        Assert.True(westNonZeroTexels > 100 && eastNonZeroTexels > 100);

        // 3. Live 2 m GPU TerrainField.WaterAt + DynamicWaterField wet width stays bounded by eta > bed (no perched bank water)
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        StageBCoverageManager stageB = terrain.LocalFluvialErosion.StageBCoverage;
        StageBSubBasinOutput originBasin = stageB.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);
        UnifiedSubBasinDescriptor desc = originBasin.Basin;
        UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildStatic2mBasinGrid(terrain, desc);

        // Initialize channel cells from solved Stage B baseflow water depth so live 2 m SWE + WaterAt have an active creek.
        int n = desc.GridWidth * desc.GridHeight;
        var initDyn = new UnifiedCell2mDynamic[n];
        int bestIdx = -1;
        double bestDepthM = 0.0;
        for (int i = 0; i < n; i++)
        {
            if (!originBasin.InBasinMask[i])
                continue;
            Meter wd = originBasin.WaterDepthMeters[i];
            double wdM = wd.Meters().ToDisplayDouble();
            double regM = originBasin.RegolithDepthMeters[i].Meters().ToDisplayDouble();
            double capM = regM * UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
            initDyn[i] = new UnifiedCell2mDynamic(
                Meter.Zero,
                Meter.Create(capM * 0.55),
                wd,
                Meter.Zero,
                Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);

            if (originBasin.IsThalweg[i] && !originBasin.IsStandingPond[i] && wdM > bestDepthM)
            {
                int gx = i % desc.GridWidth;
                int gz = i / desc.GridWidth;
                if (gx > 12 && gx < desc.GridWidth - 12 && gz > 12 && gz < desc.GridHeight - 12)
                {
                    bestDepthM = wdM;
                    bestIdx = i;
                }
            }
        }
        Assert.True(bestIdx >= 0 && bestDepthM > 0.05, $"Expected an interior thalweg creek cell with depth > 0.05 m, got {bestDepthM:F3} m.");

        int bestGx = bestIdx % desc.GridWidth;
        int bestGz = bestIdx / desc.GridWidth;
        Meter creekX = desc.CellCenterWorldXMeters(bestGx);
        Meter creekZ = desc.CellCenterWorldZMeters(bestGz);

        gpuWatershed.LoadSubBasin(staticGrid, initDyn, clearOthers: true);
        gpuWatershed.RefreshLocalWindowCache(creekX.Meters().ToDisplayDouble(), creekZ.Meters().ToDisplayDouble(), radiusCells: 12);

        terrain.AttachUnified2mHydrology(gpuWatershed);
        try
        {
            // Activate DynamicWaterField around the creek and step briefly so local blocks seed from the live 2 m GPU stage.
            terrain.DynamicWater.UpdateFocus(creekX, creekZ, Meter.Create(24.0), Meter.Create(48.0));
            for (int s = 0; s < 10; s++)
                terrain.DynamicWater.Step(Second.Create(0.05));

            // Cross-section perpendicular to local flow direction: verify eta > bed holds everywhere water is reported
            // and no perched bank water appears on elevated dry banks above the channel water stage.
            WaterSample centerWater = terrain.WaterAt(creekX, creekZ);
            Assert.True(centerWater.IsSubmerged && centerWater.WaterDepthMeters.Meters().ToDisplayDouble() > 0.01,
                $"Expected live 2 m GPU WaterAt to report submerged creek at ({creekX.Meters().ToDisplayDouble():F1}, {creekZ.Meters().ToDisplayDouble():F1}), got depth={centerWater.WaterDepthMeters.Meters().ToDisplayDouble():F4} m.");

            double dirX = centerWater.FlowDirX.ToDisplayDouble();
            double dirZ = centerWater.FlowDirZ.ToDisplayDouble();
            double len = Math.Sqrt(dirX * dirX + dirZ * dirZ);
            double perpX = len > 1e-6 ? -dirZ / len : 1.0;
            double perpZ = len > 1e-6 ? dirX / len : 0.0;

            int wetSamples = 0;
            int perchedViolations = 0;
            double maxStaticStageDepthMismatch = 0.0;
            double maxDynamicStageDepthMismatch = 0.0;
            double cxM = creekX.Meters().ToDisplayDouble();
            double czM = creekZ.Meters().ToDisplayDouble();

            for (double t = -12.0; t <= 12.0; t += 0.5)
            {
                Meter px = Meter.Create(cxM + perpX * t);
                Meter pz = Meter.Create(czM + perpZ * t);
                Meter bedM = terrain.ElevationAt(px, pz);
                double bedValM = bedM.Meters().ToDisplayDouble();

                // 3a. Direct live 2 m GPU TerrainField.SampleStaticWater (exact eta - bed, zero perched bank water)
                WaterSample wsStatic = terrain.SampleStaticWater(px, pz);
                double staticDepthM = wsStatic.WaterDepthMeters.Meters().ToDisplayDouble();
                if (staticDepthM > 0.005)
                {
                    double staticMismatch = Math.Abs((wsStatic.WaterSurfaceMeters.Meters().ToDisplayDouble() - bedValM) - staticDepthM);
                    if (staticMismatch > maxStaticStageDepthMismatch)
                        maxStaticStageDepthMismatch = staticMismatch;
                }

                // 3b. Live TerrainField.WaterAt coupled with active 0.25 m DynamicWaterField
                WaterSample ws = terrain.WaterAt(px, pz);
                double depthM = ws.WaterDepthMeters.Meters().ToDisplayDouble();

                if (depthM > 0.005)
                {
                    wetSamples++;
                    double surfM = ws.WaterSurfaceMeters.Meters().ToDisplayDouble();
                    double mismatch = Math.Abs((surfM - bedValM) - depthM);
                    if (mismatch > maxDynamicStageDepthMismatch)
                        maxDynamicStageDepthMismatch = mismatch;

                    if (gpuWatershed.TrySampleSurfaceStageAt(px, pz, out Meter etaAsl))
                    {
                        double etaLocal = (etaAsl - terrain.ValleyDatumAslMeters).Meters().ToDisplayDouble();
                        if (etaLocal <= bedValM + 1e-4)
                            perchedViolations++;
                    }
                }
            }

            _output.WriteLine(
                $"Live 2m GPU cross-section at ({cxM:F1}, {czM:F1}): centerDepth={centerWater.WaterDepthMeters.Meters().ToDisplayDouble():F3}m " +
                $"wetSamples={wetSamples} perchedViolations={perchedViolations} " +
                $"maxStaticMismatch={maxStaticStageDepthMismatch:E2}m maxDynMismatch={maxDynamicStageDepthMismatch:E2}m");

            Assert.True(wetSamples >= 1, "Expected at least 1 wet sample across creek cross-section.");
            Assert.Equal(0, perchedViolations);
            Assert.True(maxStaticStageDepthMismatch < 1e-4,
                $"Expected live 2 m GPU SampleStaticWater (WaterSurface - Bed) to match Depth to < 1e-4 m, got {maxStaticStageDepthMismatch:E3} m.");
            Assert.True(maxDynamicStageDepthMismatch < 0.08,
                $"Expected coupled DynamicWaterField WaterSurface - Bed to match Depth within 0.25 m cell quantization (< 8 cm), got {maxDynamicStageDepthMismatch:F4} m.");
        }
        finally
        {
            terrain.AttachUnified2mHydrology(null);
        }
    }
}
