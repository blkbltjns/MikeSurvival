using MikeSurvival.GpuCompute;
using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBIncisionTests
{
    [Fact]
    public void GravelReach_SharesWorkBetweenLayers_AndConservesExport()
    {
        using var tile = new StageBShaderTile();
        const int outletCell = 8 * TileSize + 8;
        const int cellCount = StageBShaderTile.Count;
        const float initialSoilMeters = 0.10f, initialBedMeters = 0.10f;
        const float drainageAreaM2 = 10_000f;
        float bedrockKPerYear = (float)StageBPhysicsConstants.BedrockErodibilityKPerYear.PerYear().ToDisplayDouble();
        double submergedSpecificGravity = StageBPhysicsConstants.SedimentSpecificGravityMinusOneFrac.ToDisplayDouble();
        ref GpuStepParams parameters = ref tile.Parameters;

        // Short, planar, partially mobile gravel reach ending at a surveyed control.
        // The patch address is one-based in the high bits; FlagFinePatch8x8 selects 8x8.
        const uint patch4x4 = 1u << StageBLayout.ColumnChunkShift;
        const uint patch8x8 = patch4x4 | StageBLayout.FlagFinePatch8x8;

        // Both short and long intervals must erode covered rock. An adverse
        // control removes all erosive gradient in the final experiment.
        foreach (var (patchFlags, controlMeters, steps) in new[]
                 { (0u, 0f, 30), (patch4x4, 0f, 30), (patch8x8, 0f, 300), (0u, 0f, 300), (0u, 0.25f, 30) })
        {
            parameters.DtYears = (float)StageBPhysicsConstants.TotalYears.Years().ToDisplayDouble() / steps;
            Array.Clear(tile.F);
            Array.Clear(tile.U);
            Array.Clear(tile.Stats);
            Array.Clear(tile.Columns);
            tile.U[outletCell] = FlagInBasin | FlagOutletCell | patchFlags;
            tile.F[F_ZBED * cellCount + outletCell] = initialBedMeters;
            tile.F[F_HREG * cellCount + outletCell] = initialSoilMeters;
            tile.F[F_ZSURF * cellCount + outletCell] = initialBedMeters + initialSoilMeters;
            parameters.OutletDistance = parameters.Dx;
            parameters.OutletControl = controlMeters;
            parameters.BaseQ = drainageAreaM2 / parameters.InvRefRunoffScale;
            tile.F[F_ERODF * cellCount + outletCell] = 1f;
            tile.F[F_D50 * cellCount + outletCell] = 0.002f;
            parameters.Substrate = (float)StageBPhysicsConstants.SubstrateGrainDiameterMeters.Meters().ToDisplayDouble();
            int subcellCount = patchFlags == patch4x4 ? 16 : patchFlags == patch8x8 ? 64 : 0;
            for (int i = 0; i < subcellCount; ++i)
                tile.Columns[4 * i + 1] = initialSoilMeters;

            // One workgroup includes the entire reach, so two sweeps suffice.
            tile.Run(
                ((uint)StageBPass.FillInit, 0u, 0u),
                ((uint)StageBPass.FillSweep, 0u, 0u),
                ((uint)StageBPass.FillSweep, 1u, 0u),
                ((uint)StageBPass.FlowInit, 0u, 0u),
                ((uint)StageBPass.FlowSweep, 0u, 0u),
                ((uint)StageBPass.FlowSweep, 1u, 0u),
                ((uint)StageBPass.NormalDepth, 0u, 0u),
                ((uint)StageBPass.CrossSection, 0u, 0u),
                ((uint)StageBPass.AllocatePatch, 0u, 0u),
                ((uint)StageBPass.DistributePower, 0u, 0u),
                ((uint)StageBPass.IncisionInit, 0u, 0u),
                ((uint)StageBPass.IncisionSweep, 0u, 0u),
                ((uint)StageBPass.IncisionSweep, 1u, 0u),
                ((uint)StageBPass.CommitIncision, 0u, 0u),
                ((uint)StageBPass.SedimentInit, 0u, 0u),
                ((uint)StageBPass.SedimentSweep, 0u, 0u),
                ((uint)StageBPass.SedimentSweep, 1u, 0u),
                ((uint)StageBPass.SettleSediment, 0u, 0u));

            double rockCutMeters = initialBedMeters - tile.F[F_ZBED * cellCount + outletCell];
            double netSoilLossMeters = initialSoilMeters - tile.F[F_HREG * cellCount + outletCell];
            double exportedVolumeM3 = BitConverter.UInt32BitsToSingle(tile.Stats[StageBStatIndex.ExportSeriesStart]);
            Assert.InRange(Math.Abs(exportedVolumeM3 - parameters.CellArea * (netSoilLossMeters + rockCutMeters * parameters.RockSoilDensityRatio)), 0.0, 1e-6);
            if (controlMeters > initialBedMeters + initialSoilMeters)
            {
                Assert.Equal(0.0, exportedVolumeM3);
                Assert.Equal(0.0, rockCutMeters);
                continue;
            }

            // Remove post-incision deposition before checking the independently
            // integrated cover/work identities for both layer inventories.
            double entrainedSoilMeters = netSoilLossMeters + exportedVolumeM3 * parameters.DepRatioG / drainageAreaM2;
            double remainingSoilMeters = initialSoilMeters - entrainedSoilMeters;
            Assert.True(remainingSoilMeters > 0.0 && entrainedSoilMeters > 0.0 && rockCutMeters > 0.0 && rockCutMeters < initialBedMeters);
            double slopeFrac = (initialBedMeters + initialSoilMeters - controlMeters) / parameters.Dx;
            double flowDepthMeters = Math.Pow(parameters.ManningN * drainageAreaM2 / parameters.InvRefRunoffScale / (parameters.Dx * Math.Sqrt(slopeFrac)), 0.6);
            double mobileFrac = 1.0 - parameters.CritShields * submergedSpecificGravity * 0.002 / (flowDepthMeters * slopeFrac);
            int patchSide = patchFlags == 0u ? 1 : patchFlags == patch4x4 ? 4 : 8;
            double integratedMeters = 0.0;

            // Check each independent longitudinal column against its immediately abutting terminal control.
            // Coarse cells (patchSide == 1) carry no column buffer, so their incision is read from the
            // parent bed while refined patches (patchSide > 1) store pre-deposition per-column cover directly.
            for (int row = 0; row < patchSide; ++row)
            {
                double downstreamElevMeters = controlMeters;
                for (int col = patchSide - 1; col >= 0; --col)
                {
                    int colOffset = 4 * (row * patchSide + col);
                    double columnRockCutMeters = rockCutMeters - (patchSide == 1 ? 0.0 : tile.Columns[colOffset]);
                    double columnSoilMeters = patchSide == 1 ? remainingSoilMeters : tile.Columns[colOffset + 1];
                    double columnSurfaceMeters = initialBedMeters - columnRockCutMeters + columnSoilMeters;
                    double spacingMeters = col + 1 < patchSide ? parameters.Dx / patchSide : 0.5 * parameters.Dx * (1.0 + 1.0 / patchSide);
                    double workMeters = mobileFrac * parameters.SoilK * parameters.DtYears * Math.Sqrt(drainageAreaM2)
                        * (columnSurfaceMeters - downstreamElevMeters) / spacingMeters;
                    double coverWorkMeters = Math.Log((Math.Exp(parameters.InvAlluvHStar * initialSoilMeters) - 1.0)
                        / (Math.Exp(parameters.InvAlluvHStar * columnSoilMeters) - 1.0)) / parameters.InvAlluvHStar;
                    integratedMeters += initialSoilMeters - columnSoilMeters + columnRockCutMeters * parameters.RockSoilDensityRatio;
                    Assert.InRange(Math.Abs(coverWorkMeters / workMeters - 1.0), 0.0, 0.001);
                    double availableRockMeters = Math.Max(0.0, initialBedMeters - downstreamElevMeters);
                    if (availableRockMeters == 0.0) Assert.Equal(0.0, columnRockCutMeters);
                    else Assert.InRange(Math.Abs((initialSoilMeters - columnSoilMeters + columnRockCutMeters * parameters.SoilK / bedrockKPerYear) / workMeters - 1.0), 0.0, 0.001);
                    downstreamElevMeters = columnSurfaceMeters;
                }
            }
            Assert.InRange(Math.Abs(integratedMeters / (patchSide * patchSide) - (entrainedSoilMeters + rockCutMeters * parameters.RockSoilDensityRatio)), 0.0, 1e-6);
        }
    }
}
