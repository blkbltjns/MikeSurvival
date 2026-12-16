using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBReceiverTests
{
    [Fact]
    public void RecordedCreek_AdverseSillsStopIncision_AndLayerLossMatchesSediment()
    {
        // v38, seed 20260412, day 121 minute 450, weather 0, basin 34FFFFFFD7.
        // capture_creek.py emits the parent fields and row-major 0.5 m topography.
        (int x, int z, float elevation, float cover, float d50, float[] offset)[] survey =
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
        const int n = StageBShaderTile.Count, source = 7*TileSize+7;
        const float datum = 2845;
        // Controlled NE routing with both lateral exits open, stationary toes
        // and uniform cover and work per donor column. The archive retains no
        // palaeodischarge, fine layer partition or incision-time flow graph.
        for (int j=0; j<survey.Length; ++j)
        {
            var cell = survey[j];
            int c = source+(cell.x-survey[0].x)/2+TileSize*((cell.z-survey[0].z)/2);
            tile.U[c] = FlagInBasin | ((uint)(j+1)<<6);
            tile.U[n+c] = j==0 ? 7u | ((128u | 64u | 1u)<<8) : 255u;
            tile.F[F_ZSURF*n+c] = cell.elevation-datum;
            tile.F[F_ZBED*n+c] = cell.elevation-datum-cell.cover;
            tile.F[F_HREG*n+c] = cell.cover;
            tile.F[F_D50*n+c] = cell.d50;
            tile.F[F_ERODF*n+c] = 1;
            tile.F[F_Q*n+c] = 10_000/tile.Parameters.InvRefRunoffScale;
            tile.F[F_MOBILITY*n+c] = j==0 ? 1 : 0;
            for (int k=0; k<16; ++k)
            {
                int at = 4*(16*j+k);
                tile.Columns[at] = cell.offset[k];
                tile.Columns[at+1] = cell.cover;
                tile.Columns[at+2] = j==0 ? 1 : 0;
            }
        }
        tile.Run((11,0,0),(12,0,0),(12,1,1),(13,0,0));
        Assert.Equal(0u,tile.Stats[0]);
        double Initial(int j, int k) => (double)survey[j].elevation-datum+survey[j].offset[k];
        double volume = 0;
        for (int k=0; k<16; ++k)
        {
            double rock = (double)tile.F[F_ZBED*n+source]+tile.Columns[4*k];
            double cover = tile.Columns[4*k+1];
            double rockLoss = Initial(0,k)-survey[0].cover-rock;
            volume += (survey[0].cover-cover+rockLoss*tile.Parameters.RockSoilDensityRatio)
                *tile.Parameters.CellArea/16;
            double final = rock+cover;
            if (k<3) // All three NE rays crossing north encounter higher sills.
            {
                Assert.True(Initial(1,13+k)>Initial(0,k));
                Assert.InRange(Math.Abs(final-Initial(0,k)),0,1e-6);
            }
            if (k%4==3) // NE corner, then three lower eastern toes.
            {
                double toe = k==3 ? Initial(3,12) : Initial(2,k-7);
                Assert.InRange(final,toe-1e-6,Initial(0,k)-1e-6);
            }
        }
        Assert.InRange(Math.Abs(volume-tile.F[F_SEDE*n+source]),0,2e-6);
    }

    [Fact]
    public void DiagonalIncision_UsesTheFirstDownstreamColumnAcrossEachPageFace()
    {
        const int width = 2*TileSize, count = width*width;
        const float sourceRock = 0.32f, targetRock = 0.30f, area = 1_000_000;
        using var tile = new StageBShaderTile(width,width);
        foreach (int side in new[] { 4, 8 })
        foreach (int other in new[] { 4, 8 })
        foreach (var (direction,dx,dz) in new[] { (1,1,1), (3,-1,1), (5,-1,-1), (7,1,-1) })
        {
            Array.Clear(tile.F);
            Array.Clear(tile.U);
            Array.Clear(tile.Stats);
            Array.Clear(tile.Columns);
            // The donor faces two tilted bedrock sills and one lower corner
            // across the four reversed pages meeting at the tile junction.
            int x = dx>0 ? TileSize-1 : TileSize, z = dz>0 ? TileSize-1 : TileSize;
            int src = z*width+x;
            void Rock(int cell, int size, int first, float elevation)
            {
                uint patch = size==1 ? 0u : ((uint)(first/16+1)<<6) | (size==8 ? 32u : 0u);
                tile.U[cell] = FlagInBasin | patch;
                tile.F[F_ZBED*count+cell] = tile.F[F_ZSURF*count+cell] = elevation;
            }
            Rock(src,side,0,sourceRock);
            Rock(src+dx,other,side*side,targetRock);
            Rock(src+dz*width,other,side*side+other*other,targetRock);
            Rock(src+dx+dz*width,1,0,0.20f);
            uint edges = (1u<<direction) | (dx>0 ? 1u : 16u) | (dz>0 ? 4u : 64u);
            tile.U[count+src] = (uint)direction | (edges<<8);
            tile.F[F_ERODF*count+src] = tile.F[F_MOBILITY*count+src] = 1;
            tile.F[F_Q*count+src] = area/tile.Parameters.InvRefRunoffScale;
            for (int i=0; i<side*side; ++i) tile.Columns[4*i+2] = 1;
            float Tilt(int k) => 0.20f*((k+0.5f)/other-0.5f);
            for (int i=0; i<other*other; ++i)
            {
                tile.Columns[4*(side*side+i)] = Tilt(i/other);
                tile.Columns[4*(side*side+other*other+i)] = Tilt(i%other);
            }
            tile.Run((11,0,0),(12,0,0),(12,1,1),(13,0,0));
            Assert.Equal(0u,tile.Stats[0]);
            // Intersect the ray with the face in continuous coordinates.
            // At a subdivision boundary sample immediately downstream.
            double spacing = Math.Sqrt(2)*(1.0/side+1.0/other);
            double work = tile.Parameters.RockK*tile.Parameters.DtYears*Math.Sqrt(area)/spacing;
            void CheckToe(int index, int along, int sign)
            {
                double crossing = (along+0.5+0.5*sign)/side;
                double beyond = sign>0 ? Math.BitIncrement(crossing) : Math.BitDecrement(crossing);
                double toe = targetRock + Tilt((int)(beyond*other));
                double cut = Math.Max(0,sourceRock-toe)*work/(1+work);
                double finalRock = (double)tile.F[F_ZBED*count+src]+tile.Columns[4*index];
                Assert.InRange(Math.Abs(sourceRock-cut-finalRock),0,1e-6);
            }
            int edgeX = dx>0 ? side-1 : 0, edgeZ = dz>0 ? side-1 : 0;
            for (int k=0; k<side; ++k)
            {
                if (k!=edgeZ) CheckToe(k*side+edgeX,k,dz);
                if (k!=edgeX) CheckToe(edgeZ*side+k,k,dx);
            }
        }
    }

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
