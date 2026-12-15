using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBReceiverTests
{
    [Fact]
    public void RaisedSill_StopsUpstreamIncision_AndLeavesAnOpenToe()
    {
        using var tile = new StageBShaderTile();
        const int n = StageBShaderTile.Count;
        const int mobility = F_MOBILITY*n;
        const int route = n;
        const int src = 7*TileSize+7;
        foreach (int side in new[] { 4, 8 })
        foreach (int nextSide in new[] { 1, 4, 8 })
        foreach (int direction in new[] { 0, 1, 2 })
        {
            Array.Clear(tile.F);
            Array.Clear(tile.U);
            Array.Clear(tile.Stats);
            Array.Clear(tile.Columns);
            int downstream = src + (direction == 0 ? 1 : direction == 2 ? TileSize : TileSize+1);
            // The receiving reach turns south or east. Its terminal bed is
            // initially level with the donor toe, but recedes this interval.
            int bend = direction == 0 ? 2 : 0;
            int mouth = downstream + (bend == 0 ? 1 : TileSize);
            void Cell(int index, int resolution, int first, int axis, float rock, float soil)
            {
                var patch = resolution==1 ? 0u : ((uint)(first/16+1)<<6) | (resolution==8 ? 32u : 0u);
                tile.U[index] = FlagInBasin | patch;
                tile.U[route+index] = (uint)axis;
                tile.F[F_ZBED*n+index] = rock;
                tile.F[F_HREG*n+index] = soil;
                tile.F[F_ZSURF*n+index] = rock + soil;
                tile.F[F_ERODF*n+index] = 1;
                tile.F[mobility+index] = 1;
                tile.F[F_Q*n+index] = 10_000/tile.Parameters.InvRefRunoffScale;
                if (resolution==1) return;
                for (int a=0; a<resolution*resolution; ++a)
                {
                    tile.Columns[(first+a)*4+1] = soil;
                    tile.Columns[(first+a)*4+2] = 1;
                }
            }
            float gravel = 0.25f - 0.10f/(side-1);
            Cell(src,side,0,direction,0.10f,0.25f);
            Cell(downstream,nextSide,side*side,bend,0.05f,0.05f+gravel);
            Cell(mouth,1,0,255,0,0.04f);
            tile.U[mouth] |= FlagOutlet | FlagPourThroat | FlagBorderRing;
            tile.F[mobility+mouth] = 0;
            // An immobile transverse sill divides two identical gravel beds.
            for (int a=0; a<side*side; ++a)
            {
                bool sill = (direction==2 ? a/side : a%side)==side/2;
                tile.Columns[4*a+1] = sill ? 0.35f : gravel;
                tile.Columns[4*a+2] = sill ? 0 : (float)side/(side-1);
            }
            // Observe the actual column losses before gravity redistributes
            // soil. A translation by an entire parent would skip the sill.
            tile.Run((11,0,0),(12,0,0),(12,1,1));
            Assert.Equal(0u,tile.Stats[0]);
            Assert.Equal(gravel,tile.Columns[1]);
            int toe = 4*(side*side-1);
            Assert.True(tile.Columns[toe+1] < gravel);
            Assert.True(tile.Columns[toe+1] >= 0);
            double toeSurface = 0.10 + tile.Columns[toe] + tile.Columns[toe+1];
            Assert.True(toeSurface >= 0.04-1e-6);
            Assert.True(BitConverter.UInt32BitsToSingle(tile.Stats[15]) <= 0.001f);
        }
    }
}
