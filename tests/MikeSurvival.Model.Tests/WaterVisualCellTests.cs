using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public class WaterVisualCellTests
{
    private static double M(Meter height) => height.Meters().ToDisplayDouble();

    [Fact]
    public void ShelvedRockPool_PreservesStillLevelStorageDryBankAndFilmAcrossDisplaySeam()
    {
        // The 1:2 slope ends at a dry shelf. Each wetted cross-section holds
        // 0.25 m² below the horizontal waterline at 2800 m. A separate rock
        // hollow holds a film smaller than the resolution of Meter equality.
        const int width = WatershedExperiment.Side;
        const double film = 2.5e-7;
        var basin = new WatershedExperiment((x,z) => WatershedExperiment.Bed(
            x == 16 && z is >= 4 and < 28 || x == 19 && z == 16 ? 2800 : 2802));
        var patches = new Dictionary<int,RefinedBedPatch>();
        for (int z=4; z<28; ++z)
        {
            var columns = new BedDeparture[16];
            for (int k=0; k<16; ++k)
                columns[k] = new BedDeparture(Meter.Create(((k&3)-1.5)*0.25),Meter.Zero);
            int i = z*width + 16;
            patches[i] = new RefinedBedPatch(4,columns);
            basin.Initial[i] = WatershedExperiment.Store(0.125);
        }
        basin.Initial[16*width+19] = WatershedExperiment.Store(film);
        var grid = new UnifiedBasinStaticGrid(basin.Grid.Descriptor,basin.Grid.Cells,new RefinedBed(patches));
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(grid,basin.Initial);
        gpu.AdvanceCanonicalMinutes(1,WatershedExperiment.SummerNoon(),WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        var published = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(published);
        int revision = gpu.PublicationRevision;
        var read = gpu.CaptureWaterControls();

        // The north halo is outside the basin, while the western edge starts
        // half a basin east. The first shelf parent begins 8 m south of z=0.
        var halo = new WaterControlSample[20*20];
        read(Meter.Create(32),Meter.Create(-0.5),20,halo);
        for (int i=0; i<20; ++i) Assert.False(halo[i].Available);
        Assert.True(halo[20].Available);
        Assert.Equal(2799.625,M(halo[17*20].BedAslMeters),7);
        Assert.Equal(0.375,M(halo[17*20].MeanDepthMeters),7);

        const int n = DynamicWaterField.VisualCellsSide;
        var north = WaterVisualCell.Project(read,Meter.Create(32),Meter.Create(16),Meter.Create(2400),out _);
        var south = WaterVisualCell.Project(read,Meter.Create(32),Meter.Create(32),Meter.Create(2400),out _);
        for (int k=0; k<2*n; ++k)
            Assert.Equal(north[(n-2)*n+k],south[k]);

        // An independently requested terrain square must agree with both
        // display blocks at every coincident position, including their halos.
        const int side = 73;
        var region = new WaterVisualCell[side*side];
        WaterVisualCell.ProjectRegion(read,Meter.Create(30),Meter.Create(14),Meter.Create(2400),side,region);
        for (int k=0; k<n*n; ++k)
        {
            int i = (k/n+3)*side+k%n+3;
            Assert.Equal(north[k],region[i]);
            Assert.Equal(south[k],region[i+32*side]);
        }

        double volumeM3 = 0;
        for (int z=1; z<=32; ++z)
        for (int x=1; x<=4; ++x)
        {
            var c = south[z*n+x];
            // Both sides have refined geometry, but only the flooded metre
            // contributes offsets at the shared shoreline post.
            Assert.Equal(x <= 2, c.RegisterPointBed);
            if (x>2)
            {
                Assert.Equal(0,M(c.MeanDepthMeters));
                Assert.Equal(0,M(c.CenterSignedDepthMeters));
                Assert.Equal(0,M(c.DepthRiseXMeters));
                Assert.Equal(0,M(c.DepthRiseZMeters));
                continue;
            }
            Assert.Equal(400,M(c.CenterStageMeters),7);
            Assert.Equal(0,M(c.StageRiseXMeters),7);
            Assert.Equal(0,M(c.StageRiseZMeters),7);
            double left = M(c.CenterSignedDepthMeters) - 0.5*M(c.DepthRiseXMeters);
            double right = M(c.CenterSignedDepthMeters) + 0.5*M(c.DepthRiseXMeters);
            Assert.True(left>=0 && right>=0);
            if (x==2) Assert.Equal(0,right,7);
            volumeM3 += 0.25*(left+right)*0.5;
        }
        Assert.Equal(4.0,volumeM3,7);
        Assert.InRange(M(south[n+13].CenterSignedDepthMeters),0.999*film,1.001*film);
        Assert.Equal(revision,gpu.PublicationRevision);
        Assert.Equal(published,gpu.ReadBackFullDynamicState());

        // A player moves a solid into the pool. A reader of the old water may
        // never combine it with the new bed, even after a new publication.
        var x0 = Meter.Create(32);
        read(x0,x0,20,halo);
        Assert.Equal(2799.625,M(halo[0].BedAslMeters),7);
        Assert.True(gpu.ApplyObstacleHeight2m(x0,x0,Meter.Create(0.125)));
        read(x0,x0,20,halo);
        Assert.All(halo, c => Assert.False(c.Available));
        WaterVisualCell.ProjectRegion(read,Meter.Create(30),Meter.Create(14),Meter.Create(2400),side,region);
        Assert.All(region, c => Assert.Equal(default(WaterVisualCell),c));
        gpu.PublishResidentHydrology();
        gpu.CaptureWaterControls()(x0,x0,20,halo);
        Assert.Equal(2799.75,M(halo[0].BedAslMeters),7);
        Assert.Equal(0.375,M(halo[0].MeanDepthMeters),7);
        read(x0,x0,20,halo);
        Assert.All(halo, c => Assert.False(c.Available));

        // The hydraulic obstacle raises all four columns, but has its own
        // visible geometry. The bare rock beneath it stays on the shelf.
        var obstructed = WaterVisualCell.Project(gpu.CaptureWaterControls(),x0,x0,Meter.Create(2400),out _);
        var shelf = Meter.Create(399.625);
        Assert.Equal(400.125,M(obstructed[n+1].CenterStageMeters),7);
        Assert.Equal(0,M(obstructed[n+1].BedRegistrationOffsetMeters(shelf)),7);

        // Add one 0.25 m soil post in the same parent. The hydraulic average
        // is 1/64 of its height. Only the edited post should rise in the mesh.
        using var terrain = new TerrainField();
        terrain.AttachUnified2mHydrology(gpu);
        var center = Meter.Create(32.375);
        terrain.DynamicWater.ModifyBed(center,center,Meter.Create(0.125),Meter.Create(0.125));
        var edited = WaterVisualCell.Project(gpu.CaptureWaterControls(),x0,x0,terrain.ValleyDatumAslMeters,out _);
        Assert.Equal(400.125 + 0.125/64,M(edited[n+1].CenterStageMeters),7);
        foreach (int dx in new[] { 0, 1 })
        {
            Meter local = terrain.DynamicWater.SampleBedDeltaMeters(Meter.Create(32.25+dx*0.5),Meter.Create(32.25));
            // The interpolated coarse height includes the adjacent 2 m high wall.
            Meter point = Meter.Create(399.625+dx*0.25 + (0.375-dx*0.25)*2) + local;
            Meter registered = point + edited[n+1+dx].BedRegistrationOffsetMeters(point-local);
            Assert.Equal(dx == 0 ? 399.750 : 399.875,M(registered),7);
        }
    }

    // Integrate unit-width linear ramps by their submerged triangle, trapezoid
    // or full area plus a missing dry corner. Independent of axis orientation.
    [Theory]
    [InlineData(1,0,-0.25,1,32)]
    [InlineData(-0.5,1,-0.5,1,192)]
    [InlineData(1,-0.5,0,13,96)]
    [InlineData(-1,-0.5,0.5,97,192)]
    public void PartlyWetPlane_RecoversWaterlineFromVolume(double dx,double dz,double center,int num,int den)
    {
        var intercept = WaterVisualCell.InvertStorage(Meter.Create((double)num/den),Meter.Create(dx),Meter.Create(dz));
        Assert.Equal(center,M(intercept),12);
    }
}
