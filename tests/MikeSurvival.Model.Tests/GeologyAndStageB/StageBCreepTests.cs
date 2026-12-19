using MikeSurvival.GpuCompute;
using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBCreepTests
{
    [Fact]
    public void NonlinearCreep_ConservesSoilAndDissipatesRelief_InBothDirections()
    {
        using var tile = new StageBShaderTile();
        const int cellCount = StageBShaderTile.Count;
        const float cellSizeMeters = 2f, diffusivityM2PerYear = 0.005f, years = 100f;

        void SetCell(int cellIndex, float bedrockElevMeters, float regolithDepthMeters)
        {
            tile.U[cellIndex] = FlagInBasin | FlagActiveHalo;
            tile.F[F_ZBED * cellCount + cellIndex] = bedrockElevMeters;
            tile.F[F_HREG * cellCount + cellIndex] = regolithDepthMeters;
            tile.F[F_ZSURF * cellCount + cellIndex] = bedrockElevMeters + regolithDepthMeters;
            tile.Parameters.CreepTimeRatio = diffusivityM2PerYear * years / (cellSizeMeters * cellSizeMeters);
            tile.F[F_D50 * cellCount + cellIndex] = bedrockElevMeters > 0f ? 0.024f : 0.014f;
        }

        // Identical slopes in four orientations and one bare-rock scarp with thin cover.
        var pairs = new[] { (0, 1), (5, 4), (8, 24), (28, 12) };
        foreach (var (highCell, lowCell) in pairs)
        {
            SetCell(highCell, 1.25f, 1f);
            SetCell(lowCell, 0f, 1f);
        }
        SetCell(64, 3f, 0.0625f);
        SetCell(65, 0f, 0.25f);

        tile.Run(((uint)StageBPass.CreepLegacy, 0u, 1u), ((uint)StageBPass.CreepLegacy, 2u, 1u));

        double SoilMeters(int cellIndex) => tile.F[F_HREG * cellCount + cellIndex];
        double criticalDropMeters = cellSizeMeters * 1.25;
        foreach (var (highCell, lowCell) in pairs)
        {
            Assert.Equal(2.0, SoilMeters(highCell) + SoilMeters(lowCell), 6);
            Assert.Equal(SoilMeters(0), SoilMeters(highCell), 6);
            double dropMeters = tile.F[F_ZSURF * cellCount + highCell] - tile.F[F_ZSURF * cellCount + lowCell];
            Assert.InRange(dropMeters, 0.0, 1.25);
            // Recover elapsed time from the continuum flux integral.
            double elapsedYears = cellSizeMeters * cellSizeMeters / (2.0 * diffusivityM2PerYear)
                * (Math.Log(1.25 / dropMeters) - (1.25 * 1.25 - dropMeters * dropMeters) / (2.0 * criticalDropMeters * criticalDropMeters));
            Assert.InRange(elapsedYears, years - 0.001, years + 0.001);
            double grainMoment = SoilMeters(highCell) * Math.Log(tile.F[F_D50 * cellCount + highCell])
                + SoilMeters(lowCell) * Math.Log(tile.F[F_D50 * cellCount + lowCell]);
            Assert.InRange(Math.Abs(grainMoment - Math.Log(0.024 * 0.014)), 0.0, 2e-6);
        }
        Assert.Equal(0.0, SoilMeters(64));
        Assert.Equal(0.3125, SoilMeters(65));
        Assert.Equal(3f, tile.F[F_ZBED * cellCount + 64]);
    }

    [Fact]
    public void Creep_TransfersTheSameSoilAndGrainAcrossReversedStoragePages()
    {
        const int width = 35, height = 19, cellCount = width * height;
        using var tile = new StageBShaderTile(width, height);
        tile.Parameters.CreepTimeRatio = 0.125f;

        // A reference face, two tile boundaries, and the partial corner tile.
        var faces = new[] { (3, 4), (15, 16), (31, 32), (15 * width + 33, 16 * width + 33) };
        foreach (var (highCell, lowCell) in faces)
        {
            tile.U[highCell] = tile.U[lowCell] = FlagInBasin | FlagActiveHalo;
            tile.F[F_ZBED * cellCount + highCell] = 1.25f;
            tile.F[F_ZSURF * cellCount + highCell] = 2.25f;
            tile.F[F_ZSURF * cellCount + lowCell] = 1f;
            tile.F[F_HREG * cellCount + highCell] = tile.F[F_HREG * cellCount + lowCell] = 1f;
            tile.F[F_D50 * cellCount + highCell] = 0.024f;
            tile.F[F_D50 * cellCount + lowCell] = 0.014f;
        }

        tile.Run(((uint)StageBPass.CreepLegacy, 1u, 1u), ((uint)StageBPass.CreepLegacy, 3u, 1u));

        Assert.True(tile.F[F_HREG * cellCount + 3] < 1f && tile.F[F_D50 * cellCount + 4] > 0.014f);
        foreach (var (highCell, lowCell) in faces)
        {
            Assert.Equal(2f, tile.F[F_HREG * cellCount + highCell] + tile.F[F_HREG * cellCount + lowCell], 6);
            Assert.Equal(tile.F[F_HREG * cellCount + 3], tile.F[F_HREG * cellCount + highCell]);
            Assert.Equal(tile.F[F_D50 * cellCount + 4], tile.F[F_D50 * cellCount + lowCell]);
        }
    }
}

[Collection("VulkanGpu")]
public sealed class StageBGravitySlumpTests
{
    [Fact]
    public void BankFailure_ConservesGrainAndVolumeAcrossCoarseAndRefinedEdges()
    {
        using var tile = new StageBShaderTile();
        const int cellCount = StageBShaderTile.Count;
        // A 4x4 patch above an unrefined neighbor, initially one meter of soil on each.
        tile.U[0] = FlagInBasin | FlagActiveHalo | (1u << StageBLayout.ColumnChunkShift);
        tile.U[1] = FlagInBasin | FlagActiveHalo;
        tile.F[F_ZBED * cellCount] = 2f;
        tile.F[F_ZSURF * cellCount] = 3f;
        tile.F[F_ZSURF * cellCount + 1] = 1f;
        tile.F[F_HREG * cellCount] = tile.F[F_HREG * cellCount + 1] = 1f;
        tile.F[F_D50 * cellCount] = 0.024f;
        tile.F[F_D50 * cellCount + 1] = 0.014f;
        for (int k = 0; k < 16; ++k) tile.Columns[4 * k + 1] = 1f;

        Settle(tile);

        float upperSoilMeters = tile.F[F_HREG * cellCount];
        float lowerSoilMeters = tile.F[F_HREG * cellCount + 1];
        Assert.True(upperSoilMeters < 1f && lowerSoilMeters > 1f);
        Assert.Equal(2f, upperSoilMeters + lowerSoilMeters, 5);
        double grainMoment = upperSoilMeters * Math.Log(tile.F[F_D50 * cellCount])
            + lowerSoilMeters * Math.Log(tile.F[F_D50 * cellCount + 1]);
        Assert.InRange(Math.Abs(grainMoment - Math.Log(0.024 * 0.014)), 0.0, 3e-6);
        Assert.Equal(upperSoilMeters, Enumerable.Range(0, 16).Average(k => tile.Columns[k * 4 + 1]), 5);
    }

    private static void Settle(StageBShaderTile tile)
    {
        var passes = new List<(uint, uint, uint)> { ((uint)StageBPass.GravityInit, 0u, 0u) };
        for (uint epoch = 1u; epoch <= 64u; ++epoch)
        {
            passes.Add(((uint)StageBPass.PrepareGravity, 0u, epoch));
            for (uint phase = 0u; phase < 4u; phase++)
                passes.Add(((uint)StageBPass.GravityRelax, (epoch - 1u + phase) & 3u, epoch));
            passes.Add(((uint)StageBPass.GravityRelax, 4u, epoch));
        }
        tile.Run(passes.ToArray());
        Assert.Equal(0u, tile.Stats[StageBStatIndex.ChangeCount]);
    }

    [Fact]
    public void Gravity_StopsEntireTalusFanAtFrictionAndLeavesBareLedgeIntact()
    {
        using var tile = new StageBShaderTile();
        const int cellCount = StageBShaderTile.Count;
        double maxReposeRiseMeters = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble()
            * StageBPhysicsConstants.HillsideReposeSlopeTanFrac.ToDisplayDouble();
        for (int i = 0; i < 16; i++)
        {
            tile.U[i] = FlagInBasin | FlagActiveHalo;
            float bedrockElevMeters = i == 0 ? 80f : 0f;
            float regolithDepthMeters = i == 1 ? 50f : 0f;
            tile.F[F_ZBED * cellCount + i] = bedrockElevMeters;
            tile.F[F_ZSURF * cellCount + i] = bedrockElevMeters + regolithDepthMeters;
            tile.F[F_HREG * cellCount + i] = regolithDepthMeters;
            tile.F[F_D50 * cellCount + i] = 0.024f;
        }

        Settle(tile);

        double totalSoilMeters = 0.0;
        for (int i = 1; i < 16; i++)
        {
            totalSoilMeters += tile.F[F_HREG * cellCount + i];
            if (i > 1)
                Assert.True(Math.Abs(tile.F[F_ZSURF * cellCount + i] - tile.F[F_ZSURF * cellCount + i - 1]) <= maxReposeRiseMeters + 0.0001);
        }
        Assert.Equal(50.0, totalSoilMeters, 4);
        Assert.Equal(80f, tile.F[F_ZSURF * cellCount]);
        Assert.True(tile.F[F_HREG * cellCount + 7] > 0f);
    }
}
