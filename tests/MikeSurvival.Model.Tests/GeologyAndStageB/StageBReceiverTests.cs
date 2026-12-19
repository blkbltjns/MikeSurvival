using MikeSurvival.GpuCompute;
using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBReceiverTests
{
    [Fact]
    public void RecordedCreek_AdverseSillsStopIncision_AndLayerLossMatchesSediment()
    {
        // Recorded creek survey fixture emitting parent fields and row-major 0.5 m topography.
        (int x, int z, float elevationMeters, float coverMeters, float d50Meters, float[] offsetMeters)[] survey =
        [
            (-5342, 3372, 2847.8728f, 1.13489127f, 0.0178814176f,
                [-0.447488308f, -0.144777536f, 0.171591908f, 0.411747962f,
                 -0.447765023f, -0.144891962f, 0.171771869f, 0.412378639f,
                 -0.448248088f, -0.145002678f, 0.171949685f, 0.43004486f,
                 -0.448381126f, -0.145105556f, 0.17212972f, 0.430045485f]),
            (-5342, 3370, 2847.86035f, 1.0873543f, 0.0176314283f,
                [-0.447583467f, -0.144151926f, 0.175270423f, 0.410863757f,
                 -0.446396023f, -0.144056141f, 0.175359175f, 0.414045155f,
                 -0.446032345f, -0.143962011f, 0.175453752f, 0.415104061f,
                 -0.44603318f, -0.143868029f, 0.175559551f, 0.420427084f]),
            (-5340, 3372, 2847.85083f, 1.08692324f, 0.0180322826f,
                [0.110726625f, -0.0748551637f, -0.0749326348f, -0.0160072893f,
                 0.111691326f, -0.0160086378f, -0.0749349594f, -0.074934639f,
                 0.131503269f, -0.0160086378f, -0.0160099026f, -0.0749277845f,
                 0.132726878f, -0.0160086378f, -0.0160099007f, -0.0160099026f]),
            (-5340, 3370, 2847.8396f, 1.04108417f, 0.017882105f,
                [0.110424951f, -0.0471774824f, -0.0335358009f, -0.0335358009f,
                 0.110428922f, -0.0335358009f, -0.0471467339f, -0.0455725603f,
                 0.112517267f, -0.0335358009f, -0.03353763f, -0.0470741354f,
                 0.121891707f, -0.0335358009f, -0.0335376374f, -0.0335376374f]),
        ];
        using var tile = new StageBShaderTile();
        const int cellCount = StageBShaderTile.Count, sourceCell = 7 * TileSize + 7;
        const float datumAslMeters = 2845f;
        // Controlled NE routing with both lateral exits open, fixed downstream column heights,
        // and uniform cover and work per donor column.
        for (int j = 0; j < survey.Length; ++j)
        {
            var cell = survey[j];
            int c = sourceCell + (cell.x - survey[0].x) / 2 + TileSize * ((cell.z - survey[0].z) / 2);
            tile.U[c] = FlagInBasin | ((uint)(j + 1) << StageBLayout.ColumnChunkShift);
            tile.U[cellCount + c] = j == 0 ? 7u | ((128u | 64u | 1u) << 8) : 255u;
            tile.F[F_ZSURF * cellCount + c] = cell.elevationMeters - datumAslMeters;
            tile.F[F_ZBED * cellCount + c] = cell.elevationMeters - datumAslMeters - cell.coverMeters;
            tile.F[F_HREG * cellCount + c] = cell.coverMeters;
            tile.F[F_D50 * cellCount + c] = cell.d50Meters;
            tile.F[F_ERODF * cellCount + c] = 1f;
            tile.F[F_Q * cellCount + c] = 10_000f / tile.Parameters.InvRefRunoffScale;
            tile.F[F_MOBILITY * cellCount + c] = j == 0 ? 1f : 0f;
            for (int k = 0; k < 16; ++k)
            {
                int at = 4 * (16 * j + k);
                tile.Columns[at] = cell.offsetMeters[k];
                tile.Columns[at + 1] = cell.coverMeters;
                tile.Columns[at + 2] = j == 0 ? 1f : 0f;
            }
        }
        tile.Run(((uint)StageBPass.IncisionInit, 0u, 0u), ((uint)StageBPass.IncisionSweep, 0u, 0u), ((uint)StageBPass.IncisionSweep, 1u, 1u), ((uint)StageBPass.CommitIncision, 0u, 0u));
        Assert.Equal(0u, tile.Stats[StageBStatIndex.ChangeCount]);

        double InitialElevMeters(int j, int k) => (double)survey[j].elevationMeters - datumAslMeters + survey[j].offsetMeters[k];
        double erodedVolumeM3 = 0.0;
        for (int k = 0; k < 16; ++k)
        {
            double rockElevMeters = (double)tile.F[F_ZBED * cellCount + sourceCell] + tile.Columns[4 * k];
            double coverMeters = tile.Columns[4 * k + 1];
            double rockLossMeters = InitialElevMeters(0, k) - survey[0].coverMeters - rockElevMeters;
            erodedVolumeM3 += (survey[0].coverMeters - coverMeters + rockLossMeters * tile.Parameters.RockSoilDensityRatio)
                * tile.Parameters.CellArea / 16.0;
            double finalElevMeters = rockElevMeters + coverMeters;
            if (k < 3) // All three NE rays crossing north encounter higher sills.
            {
                Assert.True(InitialElevMeters(1, 13 + k) > InitialElevMeters(0, k));
                Assert.InRange(Math.Abs(finalElevMeters - InitialElevMeters(0, k)), 0.0, 1e-6);
            }
            if (k % 4 == 3) // NE corner, then three lower eastern downstream receivers.
            {
                double downstreamElevMeters = k == 3 ? InitialElevMeters(3, 12) : InitialElevMeters(2, k - 7);
                Assert.InRange(finalElevMeters, downstreamElevMeters - 1e-6, InitialElevMeters(0, k) - 1e-6);
            }
        }
        Assert.InRange(Math.Abs(erodedVolumeM3 - tile.F[F_SEDE * cellCount + sourceCell]), 0.0, 2e-6);
    }

    [Fact]
    public void DiagonalIncision_UsesTheFirstDownstreamColumnAcrossEachPageFace()
    {
        const int width = 2 * TileSize, cellCount = width * width;
        const float sourceRockMeters = 0.32f, targetRockMeters = 0.30f, drainageAreaM2 = 1_000_000f;
        using var tile = new StageBShaderTile(width, width);
        foreach (int side in new[] { 4, 8 })
        foreach (int otherSide in new[] { 4, 8 })
        foreach (var (direction, dx, dz) in new[] { (1, 1, 1), (3, -1, 1), (5, -1, -1), (7, 1, -1) })
        {
            Array.Clear(tile.F);
            Array.Clear(tile.U);
            Array.Clear(tile.Stats);
            Array.Clear(tile.Columns);
            // The donor faces two tilted bedrock sills and one lower corner
            // across the four reversed pages meeting at the tile junction.
            int x = dx > 0 ? TileSize - 1 : TileSize;
            int z = dz > 0 ? TileSize - 1 : TileSize;
            int srcCell = z * width + x;
            void SetRock(int cell, int resolution, int firstColumn, float elevationMeters)
            {
                uint patch = resolution == 1
                    ? 0u
                    : ((uint)(firstColumn / 16 + 1) << StageBLayout.ColumnChunkShift) | (resolution == 8 ? StageBLayout.FlagFinePatch8x8 : 0u);
                tile.U[cell] = FlagInBasin | patch;
                tile.F[F_ZBED * cellCount + cell] = tile.F[F_ZSURF * cellCount + cell] = elevationMeters;
            }
            SetRock(srcCell, side, 0, sourceRockMeters);
            SetRock(srcCell + dx, otherSide, side * side, targetRockMeters);
            SetRock(srcCell + dz * width, otherSide, side * side + otherSide * otherSide, targetRockMeters);
            SetRock(srcCell + dx + dz * width, 1, 0, 0.20f);
            uint edges = (1u << direction) | (dx > 0 ? 1u : 16u) | (dz > 0 ? 4u : 64u);
            tile.U[cellCount + srcCell] = (uint)direction | (edges << 8);
            tile.F[F_ERODF * cellCount + srcCell] = tile.F[F_MOBILITY * cellCount + srcCell] = 1f;
            tile.F[F_Q * cellCount + srcCell] = drainageAreaM2 / tile.Parameters.InvRefRunoffScale;
            for (int i = 0; i < side * side; ++i) tile.Columns[4 * i + 2] = 1f;
            float TiltMeters(int k) => 0.20f * ((k + 0.5f) / otherSide - 0.5f);
            for (int i = 0; i < otherSide * otherSide; ++i)
            {
                tile.Columns[4 * (side * side + i)] = TiltMeters(i / otherSide);
                tile.Columns[4 * (side * side + otherSide * otherSide + i)] = TiltMeters(i % otherSide);
            }
            tile.Run(((uint)StageBPass.IncisionInit, 0u, 0u), ((uint)StageBPass.IncisionSweep, 0u, 0u), ((uint)StageBPass.IncisionSweep, 1u, 1u), ((uint)StageBPass.CommitIncision, 0u, 0u));
            Assert.Equal(0u, tile.Stats[StageBStatIndex.ChangeCount]);

            // Intersect the ray with the face in continuous coordinates.
            // At a subdivision boundary sample immediately downstream.
            double spacingMeters = Math.Sqrt(2.0) * (1.0 / side + 1.0 / otherSide);
            double work = tile.Parameters.RockK * tile.Parameters.DtYears * Math.Sqrt(drainageAreaM2) / spacingMeters;
            void CheckDownstreamReceiver(int index, int along, int sign)
            {
                double crossing = (along + 0.5 + 0.5 * sign) / side;
                double beyond = sign > 0 ? Math.BitIncrement(crossing) : Math.BitDecrement(crossing);
                double receiverElevMeters = targetRockMeters + TiltMeters((int)(beyond * otherSide));
                double cutMeters = Math.Max(0.0, sourceRockMeters - receiverElevMeters) * work / (1.0 + work);
                double finalRockMeters = (double)tile.F[F_ZBED * cellCount + srcCell] + tile.Columns[4 * index];
                Assert.InRange(Math.Abs(sourceRockMeters - cutMeters - finalRockMeters), 0.0, 1e-6);
            }
            int edgeX = dx > 0 ? side - 1 : 0;
            int edgeZ = dz > 0 ? side - 1 : 0;
            for (int k = 0; k < side; ++k)
            {
                if (k != edgeZ) CheckDownstreamReceiver(k * side + edgeX, k, dz);
                if (k != edgeX) CheckDownstreamReceiver(edgeZ * side + k, k, dx);
            }
        }
    }

    [Fact]
    public void RaisedSill_StopsUpstreamIncision_AndLeavesAnOpenDownstreamFace()
    {
        using var tile = new StageBShaderTile();
        const int cellCount = StageBShaderTile.Count;
        const int mobilityOffset = F_MOBILITY * cellCount;
        const int routeOffset = cellCount;
        const int srcCell = 7 * TileSize + 7;
        foreach (int side in new[] { 4, 8 })
        foreach (int nextSide in new[] { 1, 4, 8 })
        foreach (int direction in new[] { 0, 1, 2 })
        {
            Array.Clear(tile.F);
            Array.Clear(tile.U);
            Array.Clear(tile.Stats);
            Array.Clear(tile.Columns);
            int downstreamCell = srcCell + (direction == 0 ? 1 : direction == 2 ? TileSize : TileSize + 1);
            // The receiving reach turns south or east. Its terminal bed is
            // initially level with the donor downstream column, but recedes this interval.
            int bendDir = direction == 0 ? 2 : 0;
            int outletCell = downstreamCell + (bendDir == 0 ? 1 : TileSize);
            void SetCell(int index, int resolution, int firstColumn, int axis, float rockMeters, float soilMeters)
            {
                uint patch = resolution == 1
                    ? 0u
                    : ((uint)(firstColumn / 16 + 1) << StageBLayout.ColumnChunkShift) | (resolution == 8 ? StageBLayout.FlagFinePatch8x8 : 0u);
                tile.U[index] = FlagInBasin | patch;
                tile.U[routeOffset + index] = (uint)axis;
                tile.F[F_ZBED * cellCount + index] = rockMeters;
                tile.F[F_HREG * cellCount + index] = soilMeters;
                tile.F[F_ZSURF * cellCount + index] = rockMeters + soilMeters;
                tile.F[F_ERODF * cellCount + index] = 1f;
                tile.F[mobilityOffset + index] = 1f;
                tile.F[F_Q * cellCount + index] = 10_000f / tile.Parameters.InvRefRunoffScale;
                if (resolution == 1) return;
                for (int a = 0; a < resolution * resolution; ++a)
                {
                    tile.Columns[(firstColumn + a) * 4 + 1] = soilMeters;
                    tile.Columns[(firstColumn + a) * 4 + 2] = 1f;
                }
            }
            float gravelMeters = 0.25f - 0.10f / (side - 1);
            SetCell(srcCell, side, 0, direction, 0.10f, 0.25f);
            SetCell(downstreamCell, nextSide, side * side, bendDir, 0.05f, 0.05f + gravelMeters);
            SetCell(outletCell, 1, 0, 255, 0f, 0.04f);
            tile.U[outletCell] |= FlagOutletCell;
            tile.F[mobilityOffset + outletCell] = 0f;
            // An immobile transverse sill divides two identical gravel beds.
            for (int a = 0; a < side * side; ++a)
            {
                bool isSill = (direction == 2 ? a / side : a % side) == side / 2;
                tile.Columns[4 * a + 1] = isSill ? 0.35f : gravelMeters;
                tile.Columns[4 * a + 2] = isSill ? 0f : (float)side / (side - 1);
            }
            // Observe the actual column losses before gravity redistributes
            // soil. A translation by an entire parent would skip the sill.
            tile.Run(((uint)StageBPass.IncisionInit, 0u, 0u), ((uint)StageBPass.IncisionSweep, 0u, 0u), ((uint)StageBPass.IncisionSweep, 1u, 1u));
            Assert.Equal(0u, tile.Stats[StageBStatIndex.ChangeCount]);
            Assert.Equal(gravelMeters, tile.Columns[1]);
            int downstreamCol = 4 * (side * side - 1);
            Assert.True(tile.Columns[downstreamCol + 1] < gravelMeters);
            Assert.True(tile.Columns[downstreamCol + 1] >= 0f);
            double downstreamSurfaceMeters = 0.10 + tile.Columns[downstreamCol] + tile.Columns[downstreamCol + 1];
            Assert.True(downstreamSurfaceMeters >= 0.04 - 1e-6);
            Assert.True(BitConverter.UInt32BitsToSingle(tile.Stats[StageBStatIndex.MaxFluvialUndershoot]) <= 0.001f);
        }
    }
}
