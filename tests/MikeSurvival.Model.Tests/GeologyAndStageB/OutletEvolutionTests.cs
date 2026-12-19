using MikeSurvival.GpuCompute;
using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class OutletEvolutionTests
{
    private const int CellCount = StageBShaderTile.Count;
    private const int FirstCell = 8 * TileSize + 2;
    private const int OutletCell = FirstCell + 11;
    private const float CoverMeters = 0.10f;

    private static void AddSweep(List<(uint, uint, uint)> passes, StageBPass initPass, StageBPass sweepPass, int sweepCount)
    {
        passes.Add(((uint)initPass, 0u, 0u));
        for (uint k = 0u; k < (uint)sweepCount; k++)
            passes.Add(((uint)sweepPass, k & 1u, k == (uint)(sweepCount - 1) ? 1u : 0u));
    }

    private static void RunReach(StageBShaderTile tile, float controlMeters)
    {
        tile.Parameters.OutletControl = controlMeters;
        tile.Parameters.OutletDistance = tile.Parameters.Dx;
        tile.Parameters.BaseQ = 0.001f;
        // Each square stands at the same cross-sectional level. The only
        // outlet is the downstream end of the twelve-cell gravel reach.
        for (int i = FirstCell; i <= OutletCell; ++i)
        {
            tile.U[i] = FlagInBasin;
            float bedrockElevMeters = 1.2f + 0.2f * (OutletCell - i);
            tile.F[F_ZBED * CellCount + i] = bedrockElevMeters;
            tile.F[F_HREG * CellCount + i] = CoverMeters;
            tile.F[F_ZSURF * CellCount + i] = bedrockElevMeters + CoverMeters;
            tile.F[F_D50 * CellCount + i] = i < FirstCell + 6 ? 0.002f : 0.012f;
            tile.F[F_ERODF * CellCount + i] = 1f;
        }
        tile.U[OutletCell] |= FlagOutletCell;

        var preIncision = new List<(uint, uint, uint)>();
        AddSweep(preIncision, StageBPass.FillInit, StageBPass.FillSweep, 2);
        AddSweep(preIncision, StageBPass.FlowInit, StageBPass.FlowSweep, 2);
        preIncision.Add(((uint)StageBPass.NormalDepth, 0u, 0u));
        preIncision.Add(((uint)StageBPass.CrossSection, 0u, 0u));
        tile.Run(preIncision.ToArray());

        if (controlMeters >= 4f)
        {
            for (int i = FirstCell; i <= OutletCell; ++i)
            {
                Assert.Equal(0f, tile.F[F_GRADE * CellCount + i]);
                Assert.Equal(0f, tile.F[F_STAGE * CellCount + i]);
            }
        }

        var incisionAndTransport = new List<(uint, uint, uint)>
        {
            ((uint)StageBPass.AllocatePatch, 0u, 0u),
            ((uint)StageBPass.DistributePower, 0u, 0u),
        };
        AddSweep(incisionAndTransport, StageBPass.IncisionInit, StageBPass.IncisionSweep, 2);
        incisionAndTransport.Add(((uint)StageBPass.CommitIncision, 0u, 0u));
        AddSweep(incisionAndTransport, StageBPass.SedimentInit, StageBPass.SedimentSweep, 2);
        incisionAndTransport.Add(((uint)StageBPass.SettleSediment, 0u, 0u));
        tile.Run(incisionAndTransport.ToArray());

        Assert.Equal(0u, tile.Stats[StageBStatIndex.ChangeCount]);
        Assert.Equal((OutletCell - FirstCell + 1) * tile.Parameters.BaseQ, tile.F[F_Q * CellCount + OutletCell]);
    }

    [Fact]
    public void Backwater_ConveysRunoffWithoutFictitiousIncision_AndFallingOutletCuts()
    {
        using var flooded = new StageBShaderTile();
        RunReach(flooded, 4f);
        for (int i = FirstCell; i <= OutletCell; ++i)
        {
            Assert.Equal(CoverMeters, flooded.F[F_HREG * CellCount + i]);
            Assert.Equal(0f, flooded.F[F_SEDE * CellCount + i]);
        }
        Assert.Equal(0u, flooded.Stats[StageBStatIndex.ExportSeriesStart]);

        using var draining = new StageBShaderTile();
        RunReach(draining, 1f);
        Assert.True(BitConverter.UInt32BitsToSingle(draining.Stats[StageBStatIndex.SingleOutletIncision]) > 0.01f);
        Assert.True(draining.F[F_ZSURF * CellCount + OutletCell] >= 1f);
        Assert.True(BitConverter.UInt32BitsToSingle(draining.Stats[StageBStatIndex.MaxFluvialUndershoot]) <= 0.001f);
    }

    [Fact]
    public void MobileGravel_TracksRockAndSedimentThroughSuccessiveReaches()
    {
        using var tile = new StageBShaderTile();
        RunReach(tile, 1f);
        ref readonly GpuStepParams parameters = ref tile.Parameters;
        double exportedVolumeM3 = BitConverter.UInt32BitsToSingle(tile.Stats[StageBStatIndex.ExportSeriesStart]);
        double exportDiameterMeters = BitConverter.UInt32BitsToSingle(tile.Stats[StageBStatIndex.ExportSeriesStart + StageBPhysicsConstants.ErosionSteps]);
        double missingVolumeM3 = 0.0, grainMoment = 0.0, sourceVolumeM3 = 0.0;
        for (int i = FirstCell; i <= OutletCell; ++i)
        {
            double initialBedMeters = 1.2f + 0.2f * (OutletCell - i);
            double rockEquivalentMeters = (initialBedMeters - tile.F[F_ZBED * CellCount + i]) * parameters.RockSoilDensityRatio;
            double regolithMeters = tile.F[F_HREG * CellCount + i];
            double grainMeters = tile.F[F_D50 * CellCount + i];
            double initialGrainMeters = i < FirstCell + 6 ? 0.002f : 0.012f;
            Assert.True(regolithMeters >= 0.0 && rockEquivalentMeters >= 0.0);
            Assert.InRange(grainMeters, 0.002f - 1e-8, parameters.Substrate + 1e-8);
            missingVolumeM3 += parameters.CellArea * (rockEquivalentMeters + CoverMeters - regolithMeters);
            grainMoment += parameters.CellArea * (rockEquivalentMeters * Math.Log(parameters.Substrate)
                + CoverMeters * Math.Log(initialGrainMeters) - regolithMeters * Math.Log(grainMeters));
            sourceVolumeM3 += tile.F[F_SEDE * CellCount + i];
        }
        Assert.True(sourceVolumeM3 > exportedVolumeM3 && exportedVolumeM3 > 0.0);
        Assert.InRange(exportDiameterMeters, 0.002001, parameters.Substrate);
        Assert.InRange(Math.Abs(exportedVolumeM3 - missingVolumeM3), 0.0, 1e-6);
        Assert.InRange(Math.Abs(exportedVolumeM3 * Math.Log(exportDiameterMeters) - grainMoment), 0.0, 1e-5);
    }

    [Fact]
    public void ContinuousReach_HasIdenticalEvolutionWhenPagesAreReversed()
    {
        const int width = 3 * TileSize, height = TileSize;
        const int cellCount = width * height, startCell = 8 * width + 1, outletCell = startCell + width - 3;
        using var tile = new StageBShaderTile(width, height);

        (float[] Fields, uint[] Stats) Solve(bool reversePages)
        {
            Array.Clear(tile.F);
            Array.Clear(tile.U);
            Array.Clear(tile.Stats);
            Array.Clear(tile.Columns);
            tile.ReversePages = reversePages;
            tile.Parameters.BaseQ = 0.001f;
            tile.Parameters.OutletControl = 0f;
            tile.Parameters.OutletAxis = 0u;
            for (int i = startCell; i <= outletCell; ++i)
            {
                float bedrockElevMeters = 0.2f * (outletCell - i);
                tile.U[i] = FlagInBasin;
                tile.F[F_ZBED * cellCount + i] = bedrockElevMeters;
                tile.F[F_ZSURF * cellCount + i] = bedrockElevMeters + CoverMeters;
                tile.F[F_HREG * cellCount + i] = CoverMeters;
                tile.F[F_ERODF * cellCount + i] = 1f;
                tile.F[F_D50 * cellCount + i] = 0.002f;
            }
            tile.U[outletCell] |= FlagOutletCell;
            var passes = new List<(uint, uint, uint)>();
            AddSweep(passes, StageBPass.FillInit, StageBPass.FillSweep, 8);
            AddSweep(passes, StageBPass.FlowInit, StageBPass.FlowSweep, 8);
            passes.AddRange([
                ((uint)StageBPass.NormalDepth, 0u, 0u),
                ((uint)StageBPass.CrossSection, 0u, 0u),
                ((uint)StageBPass.AllocatePatch, 0u, 0u),
                ((uint)StageBPass.DistributePower, 0u, 0u),
            ]);
            AddSweep(passes, StageBPass.IncisionInit, StageBPass.IncisionSweep, 8);
            passes.Add(((uint)StageBPass.CommitIncision, 0u, 0u));
            AddSweep(passes, StageBPass.SedimentInit, StageBPass.SedimentSweep, 8);
            passes.Add(((uint)StageBPass.SettleSediment, 0u, 0u));
            tile.Run(passes.ToArray());
            Assert.Equal(0u, tile.Stats[StageBStatIndex.ChangeCount]);
            Assert.Equal((outletCell - startCell + 1) * tile.Parameters.BaseQ, tile.F[F_Q * cellCount + outletCell]);
            Assert.True(BitConverter.UInt32BitsToSingle(tile.Stats[StageBStatIndex.ExportSeriesStart]) > 0f);
            return (tile.F.ToArray(), tile.Stats.ToArray());
        }

        var direct = Solve(reversePages: false);
        var reversed = Solve(reversePages: true);
        Assert.Equal(direct.Fields, reversed.Fields);
        Assert.Equal(direct.Stats, reversed.Stats);
    }
}
