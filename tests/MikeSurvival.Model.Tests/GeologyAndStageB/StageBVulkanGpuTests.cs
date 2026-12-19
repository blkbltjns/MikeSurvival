using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBVulkanGpuTests
{
    private readonly ITestOutputHelper _output;

    public StageBVulkanGpuTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void WholeWatershed_35SquareKilometers_ConservesRunoffBedAndSharedEdges()
    {
        using var terrain = new TerrainField(20260412);
        UnifiedWatershedPartitionResult partition = UnifiedWatershedPartition.PartitionAroundSpawn(terrain);
        UnifiedSubBasinDescriptor domain = partition.WatershedAt(0, 0);
        if (domain.InBasinCellCount < 500_000L)
        {
            domain = partition.SubBasins
                .OrderByDescending(b => b.InBasinCellCount)
                .First();
        }
        Assert.True(domain.InBasinCellCount >= 100_000L,
            $"Expected a large multi-square-kilometer watershed, got {domain.InBasinCellCount:N0} cells.");

        GpuStageBCompute gpu = TestTerrainCache.GetSharedGpuStageB();
        GpuStageBCompute.StageBInvariantResult result = gpu.VerifyGpuPhysicalInvariants(terrain, domain);
        _output.WriteLine(result.Summary);

        Assert.True(result.PhysicalInvariantsPassed, result.Summary);
        double expected = DischargeM3PerSec.FromRunoff(
            StageBPhysicsConstants.FormativeRunoffRateMps,
            domain.DrainageAreaM2).CubicMetersPerSec().ToDisplayDouble();
        Assert.InRange(Math.Abs(result.PourPointDischargeM3PerSec - expected), 0, expected * 1e-5);
        Assert.InRange(
            Math.Abs(gpu.LastGeologicOutflowM3PerSec.CubicMetersPerSec().ToDisplayDouble() - expected),
            0,
            expected * 1e-5);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void StageB_SpawnCreekBend_HasOrthogonalDrainagePathBelowPoolStage()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        StageBSubBasinOutput basin = terrain.StageBCoverage.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);

        // Find the strongest natural diagonal creek bend inside the solved spawn watershed:
        // an incised channel cell draining diagonally to a strictly lower downstream channel cell
        // whose two shared orthogonal bridge neighbors are both in-basin.
        int bestUpstream = -1;
        int bestDownstream = -1;
        int bestBridgeA = -1;
        int bestBridgeB = -1;
        double bestDischargeM3PerSec = 0.0;

        int width = basin.GridWidth;
        int height = basin.GridHeight;
        for (int gz = 1; gz < height - 1; gz++)
        {
            for (int gx = 1; gx < width - 1; gx++)
            {
                int upstream = gz * width + gx;
                if (!basin.InBasinMask[upstream])
                    continue;
                double qUp = basin.BankfullDischargeM3PerSec[upstream].CubicMetersPerSec().ToDisplayDouble();
                if (qUp <= bestDischargeM3PerSec || qUp <= 0.05)
                    continue;

                Meter upSurface = basin.SurfaceElevLocalMeters[upstream];
                foreach ((int dx, int dz) in new (int, int)[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                {
                    int downstream = (gz + dz) * width + (gx + dx);
                    int bridgeA = gz * width + (gx + dx);
                    int bridgeB = (gz + dz) * width + gx;
                    if (!basin.InBasinMask[downstream]
                        || !basin.InBasinMask[bridgeA]
                        || !basin.InBasinMask[bridgeB])
                        continue;

                    double qDown = basin.BankfullDischargeM3PerSec[downstream].CubicMetersPerSec().ToDisplayDouble();
                    if (qDown < qUp)
                        continue;
                    if (basin.SurfaceElevLocalMeters[downstream] >= upSurface)
                        continue;

                    bestDischargeM3PerSec = qUp;
                    bestUpstream = upstream;
                    bestDownstream = downstream;
                    bestBridgeA = bridgeA;
                    bestBridgeB = bridgeB;
                }
            }
        }

        Assert.True(bestUpstream >= 0,
            "Expected at least one interior diagonal creek bend in the solved spawn watershed.");

        Meter saddle = Meter.Min(
            basin.SurfaceElevLocalMeters[bestBridgeA],
            basin.SurfaceElevLocalMeters[bestBridgeB]);
        // A 40 cm transient pool above the upstream bed must find an orthogonal face-flux
        // escape path lower than its water surface so diagonal channels cannot pinch shut.
        Meter upstreamStage = basin.SurfaceElevLocalMeters[bestUpstream] + Meter.Create(0.40);
        Assert.True(basin.SurfaceElevLocalMeters[bestDownstream] < upstreamStage);
        Assert.True(saddle < upstreamStage,
            $"The face-flux solver cannot drain a 40 cm pool around this diagonal creek bend. " +
            $"Saddle {saddle}, stage {upstreamStage}, bedrock {basin.BedrockElevLocalMeters[bestBridgeA]}, " +
            $"{basin.BedrockElevLocalMeters[bestBridgeB]}.");
    }
}
