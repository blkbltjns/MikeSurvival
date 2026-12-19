using MikeSurvival.GpuCompute;
using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBNativeCreepTests
{
    private const int Width = 2 * TileSize, Cells = Width * Width;
    private const int TileCornerIndex = (TileSize - 1) * (Width + 1);
    private const uint Patch4x4Flag = 1u << StageBLayout.ColumnChunkShift;

    private static void SetParent(StageBShaderTile tile, int cellIndex, float bedrockElevMeters, float regolithDepthMeters, float grainD50Meters)
    {
        tile.U[cellIndex] = FlagInBasin;
        tile.F[F_ZBED * Cells + cellIndex] = bedrockElevMeters;
        tile.F[F_HREG * Cells + cellIndex] = regolithDepthMeters;
        tile.F[F_D50 * Cells + cellIndex] = grainD50Meters;
    }

    private static (double VolumeM3, double GrainMoment, double PotentialEnergy) ComputeLedger(StageBShaderTile tile)
    {
        double volumeM3 = 0.0, grainMoment = 0.0, potentialEnergy = 0.0;
        double cellAreaM2 = StageBPhysicsConstants.CellAreaM2.SquareMeters().ToDisplayDouble();
        for (int p = 0; p < Cells; ++p)
        {
            uint flags = tile.U[p];
            if ((flags & FlagInBasin) == 0u) continue;
            int side = StageBLayout.DecodeColumnSide(flags);
            int offset = ((int)(flags >> StageBLayout.ColumnChunkShift) - 1) * 64;
            double regolithMeters = tile.F[F_HREG * Cells + p];
            double grainMeters = tile.F[F_D50 * Cells + p];
            double bedrockMeters = tile.F[F_ZBED * Cells + p];
            double sumMeters = 0.0;
            Assert.True(regolithMeters >= 0.0 && grainMeters > 0.0);
            for (int k = 0; k < side * side; ++k)
            {
                double colSoilMeters = side == 1 ? regolithMeters : tile.Columns[offset + 4 * k + 1];
                double colRockMeters = bedrockMeters + (side == 1 ? 0.0 : tile.Columns[offset + 4 * k]);
                Assert.True(colSoilMeters >= 0.0);
                potentialEnergy += 0.5 * cellAreaM2 * (colRockMeters + colSoilMeters) * (colRockMeters + colSoilMeters) / (side * side);
                sumMeters += colSoilMeters;
            }
            double meanSoilMeters = sumMeters / (side * side);
            Assert.InRange(Math.Abs(meanSoilMeters - regolithMeters), 0.0, 4e-6);
            volumeM3 += cellAreaM2 * meanSoilMeters;
            grainMoment += cellAreaM2 * meanSoilMeters * Math.Log(grainMeters);
        }
        return (volumeM3, grainMoment, potentialEnergy);
    }

    private static void Exchange(StageBShaderTile tile, params (uint, uint, uint)[] passes)
    {
        var initial = ComputeLedger(tile);
        var initialColumns = (float[])tile.Columns.Clone();
        var initialFlags = (uint[])tile.U.Clone();
        var initialFields = (float[])tile.F.Clone();
        tile.Run(passes);
        var final = ComputeLedger(tile);
        Assert.Equal(initialFlags, tile.U);
        Assert.InRange(Math.Abs(final.VolumeM3 - initial.VolumeM3), 0.0, Math.Max(1e-7, 2e-6 * initial.VolumeM3));
        Assert.InRange(Math.Abs(final.GrainMoment - initial.GrainMoment), 0.0, Math.Max(1e-7, 4e-6 * Math.Abs(initial.GrainMoment)));
        Assert.True(final.PotentialEnergy <= initial.PotentialEnergy + 1e-9);
        for (int p = 0; p < Cells; ++p)
        {
            Assert.Equal(initialFields[F_ZBED * Cells + p], tile.F[F_ZBED * Cells + p]);
            Assert.Equal(initialFields[F_SEDE * Cells + p], tile.F[F_SEDE * Cells + p]);
        }
        for (int i = 0; i < initialColumns.Length; ++i)
            if (i % 4 != 1) Assert.Equal(initialColumns[i], tile.Columns[i]);
    }

    [Fact]
    public void ObliqueFace_ExhaustsOnlyTheNormalDonorAcrossReversedPages()
    {
        using var tile = new StageBShaderTile(Width, Width, creep: true);
        foreach (int side in new[] { 4, 8 })
        foreach (bool alongX in new[] { true, false })
        foreach (bool reverse in new[] { true, false })
        foreach (float supplyMeters in new[] { 0f, 0.00001f })
        {
            Array.Clear(tile.U);
            Array.Clear(tile.Columns);
            tile.ReversePages = reverse;
            int neighborIndex = TileCornerIndex + (alongX ? 1 : Width);
            // 3% normal, 40% transverse grade. Half the fine centers lie
            // above the coarse mean. The normal flux still points to neighborIndex.
            SetParent(tile, TileCornerIndex, 0.03f - supplyMeters, supplyMeters, 0.010f);
            SetParent(tile, neighborIndex, -0.031f, 0.001f, 0.030f);
            tile.U[neighborIndex] |= Patch4x4Flag | (side == 8 ? StageBLayout.FlagFinePatch8x8 : 0u);
            for (int k = 0; k < side * side; ++k)
            {
                int normalIdx = alongX ? k % side : k / side;
                int tangentIdx = alongX ? k / side : k % side;
                tile.Columns[4 * k] = -0.03f * ((2 * normalIdx + 1f) / side - 1f) + 0.4f * ((2 * tangentIdx + 1f) / side - 1f);
                tile.Columns[4 * k + 1] = 0.001f;
            }
            uint facePass = alongX ? (uint)StageBCreepPass.FaceXOdd : (uint)StageBCreepPass.FaceZOdd;
            Exchange(tile, ((uint)(side * side / 16), facePass, 1u));
            Assert.InRange(tile.F[F_HREG * Cells + TileCornerIndex], 0f, 1e-10f);
            double mixedGrainMeters = 0.030 * Math.Pow(1.0 / 3.0, supplyMeters / (0.001 + supplyMeters));
            Assert.InRange(Math.Abs(tile.F[F_D50 * Cells + neighborIndex] - mixedGrainMeters), 0.0, 1e-7);
            for (int k = 0; k < side * side; ++k)
            {
                bool isContactStrip = (alongX ? k % side : k / side) == 0;
                double deltaSoilMeters = tile.Columns[4 * k + 1] - 0.001f;
                Assert.InRange(Math.Abs(deltaSoilMeters - (isContactStrip ? supplyMeters * side : 0.0)), 0.0, 1e-9);
            }
        }
    }

    [Fact]
    public void MixedContact_DissipatesPotentialWhenOneStripIsBare()
    {
        using var tile = new StageBShaderTile(Width, Width, creep: true);
        // The aligned drop is -1 cm on every strip. The bare fourth strip prevents
        // uniform flow, activating the group energy bound with default BuildStepParams CreepTimeRatio.
        foreach (bool flip in new[] { false, true })
        {
            SetParent(tile, TileCornerIndex, -0.1f, 0.1f, 0.010f);
            SetParent(tile, TileCornerIndex + 1, -0.005f, 0.015f, 0.030f);
            tile.U[TileCornerIndex + 1] |= Patch4x4Flag;
            for (int k = 0; k < 16; ++k)
            {
                int strip = flip ? 3 - k / 4 : k / 4;
                float coverMeters = strip == 3 ? 0f : 0.02f;
                tile.Columns[4 * k] = 0.1f * strip - 0.14f - coverMeters + 0.005f;
                tile.Columns[4 * k + 1] = coverMeters;
            }
            Exchange(tile, (1u, (uint)StageBCreepPass.FaceXOdd, 1u));
            // Analytic group-bounded net gain at the coarse cell for the three active strips (0.02186 mm).
            Assert.InRange(tile.F[F_HREG * Cells + TileCornerIndex] - 0.1f, 0.00002185f, 0.00002188f);
            for (int strip = 0; strip < 4; ++strip)
            {
                float stripSoilMeters = tile.Columns[16 * (flip ? 3 - strip : strip) + 1];
                if (strip == 3) Assert.Equal(0f, stripSoilMeters);
                else
                {
                    // Analytic strip losses under the group-energy limiter: inner strips 0..1 lose 69.663 um, strip 2 loses 210.522 um.
                    double expectedLossMeters = strip < 2 ? 0.000069663 : 0.000210522;
                    Assert.InRange(Math.Abs(0.02 - stripSoilMeters - expectedLossMeters), 0.0, 1e-8);
                }
            }
        }
    }

    [Fact]
    public void OpposingTransfers_MixBothOriginalDonorGrainsIndependentlyOfStripOrder()
    {
        using var tile = new StageBShaderTile(Width, Width, creep: true);
        foreach (int side in new[] { 4, 8 })
        {
            double? firstGrainA = null, firstGrainB = null;
            foreach (bool flip in new[] { false, true })
            {
                Array.Clear(tile.Columns);
                SetParent(tile, TileCornerIndex, -0.01f, 0.01f, 0.010f);
                SetParent(tile, TileCornerIndex + 1, 0f, 0.002f, 0.030f);
                tile.U[TileCornerIndex + 1] |= Patch4x4Flag | (side == 8 ? StageBLayout.FlagFinePatch8x8 : 0u);
                int highCol = flip ? side * (side - 1) : 0;
                int lowCol = side * (side - 1) - highCol;
                tile.Columns[4 * highCol] = 0.55f - 0.002f * side * side;
                tile.Columns[4 * highCol + 1] = 0.002f * side * side;
                tile.Columns[4 * lowCol] = -0.55f;
                Exchange(tile, ((uint)(side * side / 16), (uint)StageBCreepPass.FaceXOdd, 1u));
                double receivedMeters = 0.0;
                for (int k = 0; k < side * side; k += side)
                    if (k != highCol) receivedMeters += tile.Columns[4 * k + 1] / (side * side);
                double donatedMeters = 0.002f - tile.Columns[4 * highCol + 1] / (side * side);
                Assert.True(receivedMeters > 0.0 && donatedMeters > 0.0);
                double grainA = tile.F[F_D50 * Cells + TileCornerIndex];
                double grainB = tile.F[F_D50 * Cells + TileCornerIndex + 1];
                double expectedGrainA = 0.010 * Math.Pow(3.0, donatedMeters / (0.010 - receivedMeters + donatedMeters));
                double expectedGrainB = 0.030 * Math.Pow(1.0 / 3.0, receivedMeters / (0.002 - donatedMeters + receivedMeters));
                Assert.InRange(Math.Abs(grainA - expectedGrainA), 0.0, 1e-7);
                Assert.InRange(Math.Abs(grainB - expectedGrainB), 0.0, 1e-7);
                firstGrainA ??= grainA;
                firstGrainB ??= grainB;
                Assert.InRange(Math.Abs(grainA - firstGrainA.Value), 0.0, 1e-7);
                Assert.InRange(Math.Abs(grainB - firstGrainB.Value), 0.0, 1e-7);
            }
        }
    }

    [Fact]
    public void InteriorPair_HasThePhysicalRelaxationTimeAtBothResolutions()
    {
        using var tile = new StageBShaderTile(Width, Width, creep: true);
        double diffusivityM2PerYr = StageBPhysicsConstants.BaseHillslopeDiffusivityM2PerYr.M2PerYear().ToDisplayDouble();
        double criticalSlopeSq = StageBPhysicsConstants.HillsideCriticalSlopeScSqFrac.ToDisplayDouble();
        double cellSizeMeters = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double expectedSubstepYears = StageBPhysicsConstants.HillSubstepYears.Years().ToDisplayDouble();

        foreach (int side in new[] { 4, 8 })
        {
            Array.Clear(tile.Columns);
            SetParent(tile, TileCornerIndex, 0f, 0.1f / (side * side), 0.024f);
            tile.U[TileCornerIndex] |= Patch4x4Flag | (side == 8 ? StageBLayout.FlagFinePatch8x8 : 0u);
            tile.Columns[1] = 0.1f;
            uint chunks = (uint)(side * side / 16);
            Exchange(tile, (chunks, (uint)StageBCreepPass.MapChunks, 0u), (chunks, (uint)StageBCreepPass.InteriorMin + 1u, 1u));
            double dropMeters = tile.Columns[1] - tile.Columns[5];
            double columnWidthMeters = cellSizeMeters / side;
            double elapsedYears = columnWidthMeters * columnWidthMeters / (2.0 * diffusivityM2PerYr)
                * (Math.Log(0.1 / dropMeters) - (0.01 - dropMeters * dropMeters) / (2.0 * criticalSlopeSq * columnWidthMeters * columnWidthMeters));
            Assert.InRange(Math.Abs(elapsedYears - expectedSubstepYears), 0.0, 0.0001);
        }
    }

    [Fact]
    public void PackedPatches_ConserveCoverAndGrainAcrossAnEntireCreepInterval()
    {
        using var tile = new StageBShaderTile(Width, Width, creep: true);
        uint chunks = 0u;
        for (int p = Cells - 1; p >= 0; --p)
        {
            int side = p % 3 == 0 ? 4 : 8;
            SetParent(tile, p, 0f, 0f, 0.010f + 0.001f * (p % 9));
            tile.F[F_SEDE * Cells + p] = 0.025f + p;
            tile.U[p] |= ((chunks + 1u) << StageBLayout.ColumnChunkShift) | (side == 8 ? StageBLayout.FlagFinePatch8x8 : 0u);
            double sumMeters = 0.0;
            for (int k = 0; k < side * side; ++k)
            {
                int off = (int)chunks * 64 + 4 * k;
                tile.Columns[off] = 0.01f * MathF.Sin(k + p);
                tile.Columns[off + 1] = 0.05f + 0.03f * MathF.Sin(3 * k + 7 * p);
                sumMeters += tile.Columns[off + 1];
            }
            tile.F[F_HREG * Cells + p] = (float)(sumMeters / (side * side));
            chunks += (uint)(side * side / 16);
        }
        var schedule = new List<(uint, uint, uint)>();
        ScheduleCreep(0, -1, 4, true, (face, full) => schedule.Add((chunks, face, full)));
        double initialEnergy = ComputeLedger(tile).PotentialEnergy;
        Exchange(tile, schedule.ToArray());
        Assert.True(ComputeLedger(tile).PotentialEnergy < initialEnergy);
    }
}
