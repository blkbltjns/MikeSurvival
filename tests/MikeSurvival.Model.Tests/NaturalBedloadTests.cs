using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class NaturalBedloadTests(ITestOutputHelper output)
{
    [Fact]
    public void UneditedAlluvialReach_TransfersOnlyAvailableMaterialAndPreservesSolidsAcrossTiles()
    {
        const int width = 64;
        using var terrain = TestTerrainCache.CreateWithCachedStageB();
        var (cx, cz) = LiveFlood.HeadwaterCenter(terrain.LocalFluvialErosion.StageBCoverage);
        Meter X(double x) => WorldGrid.CoordCenterMeters(WorldGridLevel.L3, cx) + Meter.Create(x - width);
        Meter Z(double z) => WorldGrid.CoordCenterMeters(WorldGridLevel.L3, cz) + Meter.Create(z - width);
        var area = AreaM2.SquareMeters(4*width*width);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(1,1),
            X(-1), Z(-1), width, width, WorldGrid.L0Meters, area, area,
            width*width, 60,60, Meter.Create(2846), Meter.Create(2850), Meter.Create(2850));
        const double alluvium = 0.25;
        static UnifiedCell2mStatic Cell(double y,double h) => new(Meter.Create(y),Meter.Create(h),
            Fraction.Zero,Fraction.One,Fraction.Zero,Fraction.Zero,Fraction.One,
            LeafAreaIndex.Of(Fraction.Zero),Meter.Zero,true, Meter.Create(0.0021));
        var cells = new UnifiedCell2mStatic[width*width];
        Array.Fill(cells,Cell(2850,0));
        var water = new UnifiedCell2mDynamic[cells.Length];
        // Separate, closed 104 m reaches share the same sediment and water
        // stock. A 1% gradient only in the first reach supplies energy.
        foreach (int row in new[] { 12, 42 })
        for (int x=6; x<58; ++x)
        {
            int i = row*width+x;
            cells[i] = Cell(row==12 ? 2848 - 0.02*(x-6) : 2847,alluvium);
            water[i] = new UnifiedCell2mDynamic(Meter.Zero,Meter.Zero,Meter.Create(0.30),
                Meter.Zero,Fraction.Zero,Fraction.Zero,Meter.Zero,Meter.Zero);
        }
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor,cells),water);
        var weather = new RockiesWeatherModel();
        gpu.PublishResidentHydrology();
        terrain.AttachUnified2mHydrology(gpu);
        Meter gaugeZMeters = Z(24.125);
        var samples = Enumerable.Range(6, 52).Select(i =>
        {
            Meter xMeters = X(2 * i + 0.125);
            return (xMeters, bedMeters: terrain.ElevationAt(xMeters, gaugeZMeters));
        }).ToArray();
        terrain.DynamicWater.UpdateFocus(X(64),Z(24));
        void CheckPublishedBed()
        {
            bool moved = false;
            foreach (var (xMeters, initialBedMeters) in samples)
            {
                Assert.True(gpu.TrySampleBedDeltaMeters(xMeters, gaugeZMeters, out Meter changeMeters));
                moved |= changeMeters != Meter.Zero;
                Assert.Equal(initialBedMeters + changeMeters, terrain.ElevationAt(xMeters, gaugeZMeters));
            }
            Assert.True(moved);
        }
        gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(0));
        gpu.PublishResidentHydrology();
        double deposited = 0, eroded = 0;
        for (int x=6; x<58; ++x)
        {
            Assert.True(gpu.TrySampleMeanBedDeltaMeters(X(2*x), Z(24),out var dz));
            Assert.True(gpu.TrySampleMeanBedDeltaMeters(X(2*x), Z(84),out var still));
            Assert.Equal(Meter.Zero,still);
            double change = dz.Meters().ToDisplayDouble();
            Assert.True(change >= -alluvium);
            eroded += Math.Max(0,-change)*4*0.65;
            deposited += Math.Max(0,change)*4*0.65;
        }
        output.WriteLine($"Eroded {eroded} m³, deposited {deposited} m³.");
        Assert.True(eroded > 0.001);
        Assert.InRange(Math.Abs(eroded-deposited)/eroded,0,1e-5);

        // Once the flood has dispersed, repeat observations still have
        // to reflect the published bed even where motion has ceased.
        CheckPublishedBed();
        gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(60));
        gpu.PublishResidentHydrology();
        CheckPublishedBed();

        // A circular excavation centered on a parent face divides its volume
        // between two wet parent cells. No hydrodynamic step occurs during the
        // edit, so the change in each parent stage is precisely its bed change.
        Meter Stage(int x)
        {
            Assert.True(gpu.TrySampleSurfaceStageAt(X(x), Z(84), out var stage));
            return stage;
        }
        Meter left = Stage(48), right = Stage(50);
        terrain.DynamicWater.AddBoulder(X(48), Z(84));
        terrain.DynamicWater.AddLog(X(50), Z(83), X(50), Z(85));
        gpu.PublishResidentHydrology();
        Assert.True(Stage(48) > left);
        Assert.True(Stage(50) > right);
        Assert.True(terrain.DynamicWater.RemoveNearestPlayerObstacle(X(48), Z(84)));
        Assert.True(terrain.DynamicWater.RemoveNearestPlayerObstacle(X(50), Z(84)));
        gpu.PublishResidentHydrology();
        Assert.Equal(left, Stage(48));
        Assert.Equal(right, Stage(50));
        var points = (from i in Enumerable.Range(0,8)
                      from j in Enumerable.Range(0,8)
                      let x = X(48.125 + 0.25 * i)
                      let z = Z(83.125 + 0.25 * j)
                      select (x,z,bed: terrain.ElevationAt(x,z))).ToArray();
        terrain.DynamicWater.ModifyBed(X(49), Z(84), Meter.Create(1), Meter.Create(-0.2));
        gpu.PublishResidentHydrology();
        double leftDrop = (left - Stage(48)).Meters().ToDisplayDouble();
        double rightDrop = (right - Stage(50)).Meters().ToDisplayDouble();
        double fineVolumeM3 = points.Sum(p => 0.25 * 0.25 *
            (p.bed - terrain.ElevationAt(p.x, p.z)).Meters().ToDisplayDouble());
        Assert.True(leftDrop > 0 && rightDrop > 0);
        Assert.Equal(leftDrop, rightDrop, 5);
        // Each 2847 m ASL float32 elevation rounds by at most half an ULP.
        Assert.InRange(Math.Abs(4 * (leftDrop + rightDrop) - fineVolumeM3), 0, 0.001);
    }
}
