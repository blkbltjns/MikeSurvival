using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBIncisionTests
{
    [Fact]
    public void GravelReach_SharesWorkBetweenLayers_AndConservesExport()
    {
        using var tile = new StageBShaderTile();
        const int outlet = 8 * TileSize + 8;
        const int count = StageBShaderTile.Count;
        const float soil = 0.10f, bed = 0.10f;
        const float area = 10_000f;
        float kr = (float)StageBPhysicsConstants.BedrockErodibilityKPerYear.PerYear().ToDisplayDouble();
        var p = tile.Parameters;
        // Short, planar, partially mobile gravel reach ending at a surveyed control.
        // The patch address is one-based in the high bits. Bit 5 selects 8×8.
        const uint four = 1u << 6, eight = four | (1u << 5);
        // Both short and long intervals must erode covered rock. An adverse
        // control removes all erosive gradient in the final experiment.
        foreach (var (patch, control, steps) in new[]
                 { (0u,0f,30), (four,0f,30), (eight,0f,300), (0u,0f,300), (0u,0.25f,30) })
        {
            tile.Parameters.DtYears = p.DtYears = (float)StageBPhysicsConstants.TotalYears.Years().ToDisplayDouble()/steps;
            Array.Clear(tile.F);
            Array.Clear(tile.U);
            Array.Clear(tile.Stats);
            Array.Clear(tile.Columns);
            tile.U[outlet] = FlagInBasin | FlagOutlet | FlagPourThroat | FlagBorderRing | patch;
            tile.F[F_ZBED*count+outlet] = bed;
            tile.F[F_HREG*count+outlet] = soil;
            tile.F[F_ZSURF*count+outlet] = bed + soil;
            tile.Parameters.OutletDistance = p.Dx;
            tile.Parameters.OutletControl = control;
            tile.Parameters.BaseQ = area / p.InvRefRunoffScale;
            tile.F[F_ERODF*count+outlet] = 1;
            tile.F[F_D50*count+outlet] = 0.002f;
            tile.Parameters.Substrate = 0.024f;
            for(int i=0;i<(patch==four ? 16 : patch==eight ? 64 : 0);++i)
                tile.Columns[4*i+1]=soil;
            // One workgroup includes the entire reach, so two sweeps suffice.
            tile.Run((5,0,0), (6,0,0), (6,1,0), (7,0,0), (8,0,0), (8,1,0),
                (17,0,0), (14,0,0), (15,0,0), (9,0,0), (11,0,0), (12,0,0), (12,1,0),
                (13,0,0), (20,0,0), (10,0,0), (10,1,0), (21,0,0));

            double rock = bed - tile.F[F_ZBED*count+outlet];
            double netSoil = soil - tile.F[F_HREG*count+outlet];
            double exported = BitConverter.UInt32BitsToSingle(tile.Stats[16]);
            Assert.InRange(Math.Abs(exported - p.CellArea*(netSoil + rock*p.RockSoilDensityRatio)), 0, 1e-6);
            if (control > bed + soil)
            {
                Assert.Equal(0, exported);
                Assert.Equal(0, rock);
                continue;
            }
            // Remove post-incision deposition before checking the independently
            // integrated cover/work identities for both layer inventories.
            double entrained = netSoil + exported*p.DepRatioG/area;
            double remaining = soil - entrained;
            Assert.True(remaining > 0 && entrained > 0 && rock > 0 && rock < bed);
            double slope=(bed+soil-control)/p.Dx;
            double depth=Math.Pow(p.ManningN*area/p.InvRefRunoffScale/(p.Dx*Math.Sqrt(slope)),0.6);
            double mobile=1-p.CritShields*1.65*0.002/(depth*slope);
            int n = patch==0 ? 1 : patch==four ? 4 : 8;
            double integrated = 0;
            // Check each independent longitudinal column against its immediately
            // abutting terminal control. Cover integration is nonlinear in depth.
            for(int row=0;row<n;++row)
            {
                double next=control;
                for(int col=n-1;col>=0;--col)
                {
                    int i=4*(row*n+col);
                    double cut=rock-(n==1 ? 0 : tile.Columns[i]);
                    double h=n==1 ? remaining : tile.Columns[i+1];
                    double z=bed-cut+h;
                    double spacing=col+1<n ? p.Dx/n : 0.5*p.Dx*(1+1.0/n);
                    double work=mobile*p.SoilK*p.DtYears*Math.Sqrt(area)*(z-next)/spacing;
                    double coverWork=Math.Log((Math.Exp(p.InvAlluvHStar*soil)-1)/
                        (Math.Exp(p.InvAlluvHStar*h)-1))/p.InvAlluvHStar;
                    integrated+=soil-h+cut*p.RockSoilDensityRatio;
                    Assert.InRange(Math.Abs(coverWork/work-1),0,0.001);
                    double available=Math.Max(0,bed-next);
                    if (available==0) Assert.Equal(0,cut);
                    else Assert.InRange(Math.Abs((soil-h+cut*p.SoilK/kr)/work-1),0,0.001);
                    next=z;
                }
            }
            Assert.InRange(Math.Abs(integrated/(n*n)-(entrained+rock*p.RockSoilDensityRatio)),0,1e-6);
        }
    }
}
