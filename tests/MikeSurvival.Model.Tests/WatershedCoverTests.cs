using MikeSurvival.GpuCompute;
using static MikeSurvival.Model.Tests.WatershedExperiment;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedCoverTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const int Width = 16, Count = Width * Width;
    private const double SolidAreaM2 = 0.5 * 0.5 * 0.65;
    private static readonly double Theta = UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
    private static Meter M(double metres) => Meter.Create(metres);

    // Equal surface elevations across the flow hide a bare strip next to
    // two scarce veneers and a deep strip. Every other survey resolves
    // alternating thin and thick quarters within each hydraulic square.
    private static UnifiedBasinStaticGrid Flume(double[] stock, UnifiedCell2mDynamic[] initial)
    {
        var area = AreaM2.SquareMeters(4 * Count);
        var descriptor = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(1,8),
            Meter.Zero,Meter.Zero,Width,Width,WorldGrid.L0Meters,area,area,Count,0,0,
            M(2600),M(2608),M(2608),outletStepX:-1);
        var cells = Enumerable.Repeat(Bed(2608,d50:0.018),Count).ToArray();
        var survey = new Dictionary<int,RefinedBedPatch>();
        double[] lanes = [0, 0.0001, 0.0015, 0.032];
        for (int z = 13; z >= 2; z--)
        {
            int i = z*Width+8, n = z%2 == 0 ? 8 : 4;
            var native = new double[n*n];
            if (z is >= 7 and <= 10)
            {
                for (int k = 0; k < 16; k++) stock[16*i+k] = lanes[k%4];
                for (int k = 0; k < n*n; k++)
                    native[k] = lanes[k%n*4/n] * (n == 4 ? 1 : k/n%2 == 0 ? 0.5 : 1.5);
            }
            double mean = native.Average();
            var columns = native.Select(h => new BedDeparture(M(mean-h),M(h-mean))).ToArray();
            survey.Add(i,new RefinedBedPatch(n,columns));
            cells[i] = Bed(2600+(13-z)*0.05,mean,d50:0.018);
            initial[i] = Store(z <= 6 ? 0.62 : 0.015,mean*Theta);
        }
        return new UnifiedBasinStaticGrid(descriptor,cells,new RefinedBed(survey));
    }

    [Fact]
    public void TwoFloods_RespectSurveyedRockAndRemobilizeDepositsAcrossCacheAndEarthEdits()
    {
        const int seed = 20260412;
        var weather = SummerNoon();
        var initial = new UnifiedCell2mDynamic[Count];
        var stock = new double[Count*16];
        var grid = Flume(stock,initial);
        using var gpu = new GpuWatershedCompute();
        var file = Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());

        (double[] Changes, UnifiedCell2mDynamic[] State) Route(int minute, double[] reference)
        {
            if (minute == 1)
                for (int z = 2; z <= 6; z++)
                    Assert.True(gpu.ApplyWaterDepth2m(M(17),M(z*2+1),M(0.32),null,Fraction.One));
            double start = AccountedWaterM3(gpu.ReadBackFullDynamicState());
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Seconds(minute*60));
            gpu.PublishResidentHydrology();
            var state = gpu.ReadBackFullDynamicState();
            var changes = new double[Count*16];
            var patch = new Meter[16];
            double min = double.PositiveInfinity, poreExcess = 0;
            for (int i = 0; i < Count; i++)
            {
                Assert.True(gpu.TryReadBedChanges(M(i%Width*2+1),M(i/Width*2+1),patch));
                double sum = 0;
                for (int k = 0; k < 16; k++)
                {
                    int j = 16*i+k;
                    changes[j] = patch[k].Meters().ToDisplayDouble();
                    double remaining = reference[j]+changes[j];
                    min = Math.Min(min,remaining);
                    sum += remaining;
                }
                poreExcess = Math.Max(poreExcess,state[i].SoilWaterMeters.Meters().ToDisplayDouble()-Theta*sum/16);
            }
            double waterError = AccountedWaterM3(state)-start;
            double eroded = SolidAreaM2 * changes.Sum(x => Math.Max(0,-x));
            double residual = SolidAreaM2 * changes.Sum();
            output.WriteLine($"Minute {minute+1}, min cover {min:G7} m, pore excess {poreExcess:G7} m, " +
                $"water error {waterError:G7} m³, eroded {eroded:G7} m³, solid residual {residual:G7} m³");
            Assert.True(min >= -1e-8);
            Assert.True(eroded > 1e-4);
            Assert.InRange(Math.Abs(residual),0,1e-4*eroded);
            Assert.InRange(Math.Abs(waterError),0,1e-5*start);
            Assert.InRange(poreExcess,0,1e-7);
            return (changes,state);
        }

        void Restore()
        {
            Assert.True(gpu.TryLoadFromDiskCache(file,seed,170,12,weather.Override,M(17),M(17),out _,out double time));
            Assert.Equal(60,time);
        }

        try
        {
            gpu.LoadSubBasin(grid,initial);
            var first = Route(0,stock);
            Assert.True(gpu.SaveToDiskCache(file,seed,170,12,weather.Override,60));
            var second = Route(1,stock);
            double recut = SolidAreaM2 * first.Changes.Zip(second.Changes,(a,b) => Math.Max(0,Math.Min(a,a-b))).Sum();
            output.WriteLine($"Remobilized {recut:G7} m³ of solids");
            Assert.True(recut > 1e-6);
            Restore();
            var replay = Route(1,stock);
            Assert.Equal(second.Changes,replay.Changes);
            Assert.Equal(second.State,replay.State);

            (double[] Changes, UnifiedCell2mDynamic[] State) Edit(bool paged)
            {
                Restore();
                if (paged)
                {
                    var id = UnifiedSubBasinId.FromPourPoint(20,0);
                    var area = AreaM2.SquareMeters(4*Count);
                    var far = new UnifiedSubBasinDescriptor(id,M(100),M(100),Width,Width,
                        WorldGrid.L0Meters,area,area,Count,0,0,M(2600),M(2608),M(2608));
                    gpu.LoadSubBasin(new UnifiedBasinStaticGrid(far,grid.Cells),clearOthers:false);
                    gpu.TrimResidentBasins([id,grid.Descriptor.Id],101,101,0);
                    Assert.False(gpu.HasResidentSubBasin(grid.Descriptor.Id));
                }
                var edited = stock.ToArray();
                for (int z = 7; z <= 8; z++)
                {
                    Assert.True(gpu.UploadTerrainDelta2m(M(17),M(2*z+1),M(-0.00075)));
                    Assert.True(gpu.UploadTerrainDelta2m(M(17),M(2*z+1),M(0.00025)));
                    for (int k = 0; k < 16; k++)
                    {
                        int j = 16*(z*Width+8)+k;
                        double left = Math.Max(0,stock[j]+first.Changes[j]-0.00075);
                        edited[j] = left + 0.00025 - first.Changes[j];
                    }
                }
                Assert.True(gpu.ApplyObstacleHeight2m(M(17),M(21),M(0.01)));
                if (paged) Assert.True(gpu.TrySetPrimaryResidentSubBasin(grid.Descriptor.Id));
                return Route(1,edited);
            }

            var resident = Edit(false);
            var fromPage = Edit(true);
            Assert.Equal(resident.Changes,fromPage.Changes);
            Assert.Equal(resident.State,fromPage.State);

            // An incompatible header cannot evict the active simulation.
            foreach (int version in new[] { 40, 41, 42, 43, 44 })
            {
                using (var writer = new BinaryWriter(File.OpenWrite(file)))
                {
                    writer.BaseStream.Position = sizeof(uint);
                    writer.Write(version);
                }
                Assert.False(gpu.TryLoadFromDiskCache(file,seed,170,12,weather.Override,M(17),M(17),out _,out _));
                Assert.Equal(fromPage.State,gpu.ReadBackFullDynamicState());
            }
        }
        finally { File.Delete(file); }
    }
}
