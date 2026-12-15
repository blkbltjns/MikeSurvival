using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBCreepTests
{
    [Fact]
    public void NonlinearCreep_ConservesSoilAndDissipatesRelief_InBothDirections()
    {
        using var tile = new StageBShaderTile();
        const int n = StageBShaderTile.Count;
        const float dx = 2, diffusivity = .005f, years = 100;
        void Cell(int i, float rock, float soil)
        {
            tile.U[i] = FlagInBasin | FlagActiveHalo;
            tile.F[F_ZBED*n+i] = rock;
            tile.F[F_HREG*n+i] = soil;
            tile.F[F_ZSURF*n+i] = rock + soil;
            tile.Parameters.HillDiff = diffusivity * years / (dx*dx);
            tile.F[F_D50*n+i] = rock>0 ? .024f : .014f;
        }
        // Identical slopes in four orientations and one bare-rock scarp with thin cover.
        var pairs = new[] { (0,1), (5,4), (8,24), (28,12) };
        foreach (var (a,b) in pairs)
        {
            Cell(a, 1.25f, 1);
            Cell(b, 0, 1);
        }
        Cell(64, 3, .0625f);
        Cell(65, 0, .25f);
        tile.Run((1,0,1), (1,2,1));
        double Soil(int i) => tile.F[F_HREG*n+i];
        double critical = dx * 1.25;
        foreach (var (a,b) in pairs)
        {
            Assert.Equal(2, Soil(a)+Soil(b), 6);
            Assert.Equal(Soil(0), Soil(a), 6);
            double drop = tile.F[F_ZSURF*n+a] - tile.F[F_ZSURF*n+b];
            Assert.InRange(drop, 0.0, 1.25);
            // Recover elapsed time from the continuum flux integral.
            double elapsed = dx*dx/(2.0*diffusivity)
                * (Math.Log(1.25/drop) - (1.25*1.25 - drop*drop)/(2*critical*critical));
            Assert.InRange(elapsed, years-.001, years+.001);
            double moment = Soil(a)*Math.Log(tile.F[F_D50*n+a]) + Soil(b)*Math.Log(tile.F[F_D50*n+b]);
            Assert.InRange(Math.Abs(moment-Math.Log(.024*.014)),0,2e-6);
        }
        Assert.Equal(0, Soil(64));
        Assert.Equal(.3125, Soil(65));
        Assert.Equal(3, tile.F[F_ZBED*n+64]);
    }

    [Fact]
    public void Creep_TransfersTheSameSoilAndGrainAcrossReversedStoragePages()
    {
        const int w = 35, h = 19, n = w*h;
        using var tile = new StageBShaderTile(w,h);
        tile.Parameters.HillDiff = .125f;
        // A reference face, two tile boundaries and the partial corner tile.
        var faces = new[] { (3,4), (15,16), (31,32), (15*w+33,16*w+33) };
        foreach (var (a,b) in faces)
        {
            tile.U[a] = tile.U[b] = FlagInBasin | FlagActiveHalo;
            tile.F[F_ZBED*n+a] = 1.25f;
            tile.F[F_ZSURF*n+a] = 2.25f;
            tile.F[F_ZSURF*n+b] = 1;
            tile.F[F_HREG*n+a] = tile.F[F_HREG*n+b] = 1;
            tile.F[F_D50*n+a] = .024f;
            tile.F[F_D50*n+b] = .014f;
        }
        tile.Run((1,1,1),(1,3,1));
        Assert.True(tile.F[F_HREG*n+3] < 1 && tile.F[F_D50*n+4] > .014f);
        foreach (var (a,b) in faces)
        {
            Assert.Equal(2f,tile.F[F_HREG*n+a]+tile.F[F_HREG*n+b],6);
            Assert.Equal(tile.F[F_HREG*n+3],tile.F[F_HREG*n+a]);
            Assert.Equal(tile.F[F_D50*n+4],tile.F[F_D50*n+b]);
        }
    }

    [Fact]
    public void BankFailure_ConservesGrainAndVolumeAcrossCoarseAndRefinedEdges()
    {
        using var tile = new StageBShaderTile();
        const int cells = StageBShaderTile.Count;
        // A 4×4 patch above an unrefined neighbor, initially one metre of soil on each.
        tile.U[0] = FlagInBasin | FlagActiveHalo | (1u << 6);
        tile.U[1] = FlagInBasin | FlagActiveHalo;
        tile.F[F_ZBED*cells] = 2;
        tile.F[F_ZSURF*cells] = 3;
        tile.F[F_ZSURF*cells+1] = 1;
        tile.F[F_HREG*cells] = tile.F[F_HREG*cells+1] = 1;
        tile.F[F_D50*cells] = .024f;
        tile.F[F_D50*cells+1] = .014f;
        for (int k=0; k<16; ++k) tile.Columns[4*k+1] = 1;
        Settle(tile);
        float a = tile.F[F_HREG*cells], b = tile.F[F_HREG*cells+1];
        Assert.True(a < 1 && b > 1);
        Assert.Equal(2f, a+b, 5);
        double moment = a*Math.Log(tile.F[F_D50*cells]) + b*Math.Log(tile.F[F_D50*cells+1]);
        Assert.InRange(Math.Abs(moment - Math.Log(.024*.014)), 0, 3e-6);
        Assert.Equal(a, Enumerable.Range(0,16).Average(k=>tile.Columns[k*4+1]), 5);
    }

    private static void Settle(StageBShaderTile tile)
    {
        var passes = new List<(uint,uint,uint)> { (24,0,0) };
        for (uint epoch=1;epoch<=64;++epoch)
        {
            passes.Add((26,0,epoch));
            for (uint phase=0;phase<4;phase++)
                passes.Add((25,(epoch-1+phase)&3u,epoch));
            passes.Add((25,4,epoch));
        }
        tile.Run(passes.ToArray());
        Assert.Equal(0u,tile.Stats[0]);
    }

    [Fact]
    public void Gravity_StopsEntireTalusFanAtFrictionAndLeavesBareLedgeIntact()
    {
        using var tile = new StageBShaderTile();
        const int n = StageBShaderTile.Count;
        for (int i=0;i<16;i++)
        {
            tile.U[i]=FlagInBasin|FlagActiveHalo;
            float rock=i==0 ? 80 : 0;
            float h=i==1 ? 50 : 0;
            tile.F[F_ZBED*n+i]=rock;
            tile.F[F_ZSURF*n+i]=rock+h;
            tile.F[F_HREG*n+i]=h;
            tile.F[F_D50*n+i]=.024f;
        }
        Settle(tile);
        double total=0;
        for (int i=1;i<16;i++)
        {
            total+=tile.F[F_HREG*n+i];
            if (i>1)
                Assert.True(Math.Abs(tile.F[F_ZSURF*n+i]-tile.F[F_ZSURF*n+i-1])<=2*Math.Tan(33*Math.PI/180)+.0001);
        }
        Assert.Equal(50,total,4);
        Assert.Equal(80,tile.F[F_ZSURF*n]);
        Assert.True(tile.F[F_HREG*n+7]>0);
    }
}
