using System;
using static MikeSurvival.GpuCompute.GpuStageBCompute;
using Xunit;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBChannelRegimeTests
{
    private static readonly Meter Dx = StageBPhysicsConstants.CellSizeMeters;

    [Fact]
    public void SymmetricFork_DividesSupplyAcrossBothValleysAtAllFlowRates()
    {
        const int w = 17, h = 24, center = 8, count = w*h;
        using var tile = new StageBShaderTile(w,h);
        var bed = new Meter[count];
        for (int i=0; i<count; ++i)
        {
            int x = Math.Abs(i%w-center), row = i/w;
            // Two separate, symmetric depressions rejoin at the downstream end.
            double relief = row == h-1 ? x*0.5 : Math.Abs(x-1)*0.5;
            bed[i] = Meter.Create(300 - row*0.04 + relief);
        }
        // One source above two symmetric branches. Each branch contributes
        // its own local runoff before the two rejoin at the open mouth.
        var mask = new bool[count];
        mask[4*w+center]=true;
        for (int z=5; z<h-1; ++z)
            mask[z*w+center-1] = mask[z*w+center+1] = true;
        mask[(h-1)*w+center]=true;
        foreach (float q in new[]{0.0001f,0.0149f,0.0151f,0.25f})
        {
            var flow=RouteGrid(tile,bed,mask,(h-1)*w+center,q);
            Assert.Equal(1.5f*q,flow[5*w+center-1]);
            Assert.Equal(1.5f*q,flow[5*w+center+1]);
            Assert.Equal(8.5f*q,flow[12*w+center-1]);
            Assert.Equal(8.5f*q,flow[12*w+center+1]);
            Assert.Equal(mask.Count(v=>v)*q,flow[(h-1)*w+center]);
        }
    }

    [Fact]
    public void OffsetTributary_ReachesMouthWithLocalRunoff_AndPreservesGeologicalSupplyThroughPaging()
    {
        var datum = VoronoiRockiesTerrain.DefaultValleyDatumAslMeters;
        const int w = 108, h = 135, channelX = 36;
        const int cellCount = 54 * 81;
        var mask = new bool[w * h];
        var surface = new Meter[w * h];
        var regolith = new Meter[w * h];
        var bed = new Meter[w * h];
        var grain = new Meter[w * h];
        var erodibility = new Fraction[w * h];
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = z * w + x;
                mask[i] = x >= 27 && x < 81 && z >= 27 && z < 108;
                // A 2% valley with 6% banks. Its tributary would drain past the mouth's L3 cell.
                surface[i] = Meter.Create(2550.0 - 0.04 * z + 0.12 * Math.Abs(x - channelX)) - datum;
                regolith[i] = Meter.Create(1.0);
                bed[i] = surface[i] - regolith[i];
                grain[i] = Meter.Create(0.02);
                erodibility[i] = Fraction.One;
            }
        }

        var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromRaw(9),
            WorldGrid.CoordMinMeters(WorldGridLevel.L3, 0), WorldGrid.CoordMinMeters(WorldGridLevel.L3, 0),
            w, h, Dx, AreaM2.SquareMeters(cellCount * 4), AreaM2.SquareMeters(cellCount * 4), cellCount,
            // The shared face is at the west end of the southern mouth tile.
            54, 107, Meter.Create(2500), Meter.Create(2560), Meter.Create(2550),
            interiorL3Cells: new (long, long)[] { (1, 1), (2, 1), (1, 2), (2, 2), (1, 3), (2, 3) });
        using var tile = new StageBShaderTile(w,h);
        var runoff = DischargeM3PerSec.FromRunoff(StageBPhysicsConstants.FormativeRunoffRateMps,
            StageBPhysicsConstants.CellAreaM2).CubicMetersPerSec().ToDisplayDouble();
        var discharge = RouteGrid(tile,surface,mask,107*w+54,runoff);
        var q = discharge.Select(d=>DischargeM3PerSec.M3PerSec(d)).ToArray();
        var solved = new StageBSubBasinOutput(basin,datum,surface,regolith,bed,grain,erodibility,
            new Fraction[w*h],q,mask,q[107*w+54],new Meter[w*h]);
        DischargeM3PerSec local = DischargeM3PerSec.FromRunoff(StageBPhysicsConstants.FormativeRunoffRateMps, basin.DrainageAreaM2);
        double expected = local.CubicMetersPerSec().ToDisplayDouble();
        Assert.InRange(Math.Abs(solved.PourPointBankfullOutflow.CubicMetersPerSec().ToDisplayDouble()-expected),
            0,2*(MathF.BitIncrement((float)expected)-(float)expected));

        var pages = StageBL3Container.UnpackFromSubBasinOutput(solved);
        var reconstructed = StageBL3Container.ReconstructSubBasinOutput(basin, datum, solved.PourPointBankfullOutflow, pages);
        int bank = 48 * w + channelX + 1;
        Assert.Equal(solved.BankfullDischargeM3PerSec[bank],reconstructed.BankfullDischargeM3PerSec[bank]);
        Assert.Equal(solved.SurfaceElevLocalMeters[bank],reconstructed.SurfaceElevLocalMeters[bank]);
        Assert.Equal(solved.RegolithDepthMeters[bank],reconstructed.RegolithDepthMeters[bank]);
    }

    private static float[] RouteGrid(StageBShaderTile tile,Meter[] bed,bool[] mask,int mouth,double rain)
    {
        int n=mask.Length;
        for(int i=0;i<n;++i)
        {
            tile.U[i]=mask[i] ? FlagInBasin : 0;
            tile.F[F_ZSURF*n+i]=(float)bed[i].Meters().ToDisplayDouble();
        }
        tile.U[mouth]|=FlagPourThroat|FlagOutlet;
        tile.Parameters.BaseQ=(float)rain;
        var passes=new List<(uint,uint,uint)>();
        foreach(uint start in new uint[] {5,7})
        {
            passes.Add((start,0,0));
            for(uint i=0;i<64;i++) passes.Add((start+1,i&1,i==63 ? 1u : 0u));
        }
        tile.Run(passes.ToArray());
        Assert.Equal(0u,tile.Stats[0]);
        return tile.F.AsSpan(F_Q*n,n).ToArray();
    }
}
