using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class OutletEvolutionTests
{
    private const int Count = StageBShaderTile.Count;
    private const int First = 8*TileSize+2;
    private const int Mouth = First+11;
    private const float Cover = 0.10f;

    private static void Reach(StageBShaderTile tile, float control)
    {
        tile.Parameters.OutletControl = control;
        tile.Parameters.OutletDistance = tile.Parameters.Dx;
        tile.Parameters.BaseQ = 0.001f;
        // Each square stands at the same cross-sectional level. The only
        // outlet is the downstream end of the twelve-cell gravel reach.
        for (int i=First; i<=Mouth; ++i)
        {
            tile.U[i]=FlagInBasin;
            float bed=1.2f+0.2f*(Mouth-i);
            tile.F[F_ZBED*Count+i]=bed;
            tile.F[F_HREG*Count+i]=Cover;
            tile.F[F_ZSURF*Count+i]=bed+Cover;
            tile.F[F_D50*Count+i]=i<First+6 ? 0.002f : 0.012f;
            tile.F[F_ERODF*Count+i]=1;
        }
        tile.U[Mouth]|=FlagPourThroat|FlagOutlet;
        tile.Run((5,0,0),(6,0,0),(6,1,1),(7,0,0),(8,0,0),(8,1,1),
            (17,0,0),(14,0,0));
        if(control>=4)
            for(int i=First;i<=Mouth;++i)
            {
                Assert.Equal(0f,tile.F[F_GRADE*Count+i]);
                Assert.Equal(0f,tile.F[F_STAGE*Count+i]);
            }
        tile.Run((15,0,0),(9,0,0),(11,0,0),(12,0,0),(12,1,1),
            (13,0,0),(20,0,0),(10,0,0),(10,1,1),(21,0,0));
        Assert.Equal(0u,tile.Stats[0]);
        Assert.Equal((Mouth-First+1)*tile.Parameters.BaseQ,tile.F[F_Q*Count+Mouth]);
    }

    [Fact]
    public void Backwater_ConveysRunoffWithoutFictitiousIncision_AndFallingOutletCuts()
    {
        using var flooded = new StageBShaderTile();
        Reach(flooded,4);
        for (int i=First;i<=Mouth;++i)
        {
            Assert.Equal(Cover,flooded.F[F_HREG*Count+i]);
            Assert.Equal(0f,flooded.F[F_SEDE*Count+i]);
        }
        Assert.Equal(0u,flooded.Stats[16]);

        using var draining = new StageBShaderTile();
        Reach(draining,1);
        Assert.True(BitConverter.UInt32BitsToSingle(draining.Stats[4])>0.01f);
        Assert.True(draining.F[F_ZSURF*Count+Mouth]>=1);
        Assert.True(BitConverter.UInt32BitsToSingle(draining.Stats[15])<=0.001f);
    }

    [Fact]
    public void MobileGravel_TracksRockAndSedimentThroughSuccessiveReaches()
    {
        using var tile = new StageBShaderTile();
        Reach(tile,1);
        var p=tile.Parameters;
        double exported=BitConverter.UInt32BitsToSingle(tile.Stats[16]);
        double diameter=BitConverter.UInt32BitsToSingle(tile.Stats[16+StageBPhysicsConstants.ErosionSteps]);
        double missing=0, moment=0, source=0;
        for(int i=First;i<=Mouth;++i)
        {
            double bed=1.2f+0.2f*(Mouth-i);
            double rock=(bed-tile.F[F_ZBED*Count+i])*p.RockSoilDensityRatio;
            double h=tile.F[F_HREG*Count+i];
            double grain=tile.F[F_D50*Count+i];
            double initial=i<First+6 ? 0.002f : 0.012f;
            Assert.True(h>=0 && rock>=0);
            Assert.InRange(grain,0.002f-1e-8,p.Substrate+1e-8);
            missing+=p.CellArea*(rock+Cover-h);
            moment+=p.CellArea*(rock*Math.Log(p.Substrate)+Cover*Math.Log(initial)-h*Math.Log(grain));
            source+=tile.F[F_SEDE*Count+i];
        }
        Assert.True(source>exported && exported>0);
        Assert.InRange(diameter,0.002001,p.Substrate);
        Assert.InRange(Math.Abs(exported-missing),0,1e-6);
        Assert.InRange(Math.Abs(exported*Math.Log(diameter)-moment),0,1e-5);
    }

    [Fact]
    public void ContinuousReach_HasIdenticalEvolutionWhenPagesAreReversed()
    {
        const int width=3*TileSize, height=TileSize;
        const int n=width*height, start=8*width+1, outlet=start+width-3;
        using var tile=new StageBShaderTile(width,height);
        (float[] Fields,uint[] Stats) Solve(bool reverse)
        {
            Array.Clear(tile.F);
            Array.Clear(tile.U);
            Array.Clear(tile.Stats);
            Array.Clear(tile.Columns);
            tile.ReversePages=reverse;
            tile.Parameters.BaseQ=0.001f;
            tile.Parameters.OutletControl=0;
            tile.Parameters.OutletAxis=0;
            for(int i=start;i<=outlet;++i)
            {
                float bed=0.2f*(outlet-i);
                tile.U[i]=FlagInBasin;
                tile.F[F_ZBED*n+i]=bed;
                tile.F[F_ZSURF*n+i]=bed+Cover;
                tile.F[F_HREG*n+i]=Cover;
                tile.F[F_ERODF*n+i]=1;
                tile.F[F_D50*n+i]=0.002f;
            }
            tile.U[outlet]|=FlagPourThroat|FlagOutlet;
            var passes=new List<(uint,uint,uint)>();
            void Sweep(uint first,uint iter)
            {
                passes.Add((first,0,0));
                for(uint k=0;k<8;k++) passes.Add((iter,k&1u,k==7 ? 1u : 0u));
            }
            Sweep(5,6);
            Sweep(7,8);
            passes.AddRange([(17,0,0),(14,0,0),(15,0,0),(9,0,0)]);
            Sweep(11,12);
            passes.Add((13,0,0));
            Sweep(20,10);
            passes.Add((21,0,0));
            tile.Run(passes.ToArray());
            Assert.Equal(0u,tile.Stats[0]);
            Assert.Equal((outlet-start+1)*tile.Parameters.BaseQ,tile.F[F_Q*n+outlet]);
            Assert.True(BitConverter.UInt32BitsToSingle(tile.Stats[16])>0);
            return (tile.F.ToArray(),tile.Stats.ToArray());
        }
        var direct=Solve(false);
        var reversed=Solve(true);
        Assert.Equal(direct.Fields,reversed.Fields);
        Assert.Equal(direct.Stats,reversed.Stats);
    }
}
