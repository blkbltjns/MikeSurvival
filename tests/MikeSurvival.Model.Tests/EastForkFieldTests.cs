using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class EastForkFieldTests(ITestOutputHelper output)
{
    // USGS OFR 80-1189, table 12, section 0000, Wyoming, 1979.
    // https://pubs.usgs.gov/of/1980/1189/report.pdf#page=40
    private readonly record struct Survey(string Date, double DepthMeters,
        double VelocityMps, double BedloadKgPerMeterSecond);

    private static readonly Survey[] Observations =
    [
        new("5-20", 0.85, 0.87, 0.08354),
        new("5-21", 0.94, 0.92, 0.11472),
        new("5-23", 1.31, 1.09, 0.11143),
        new("5-24", 1.38, 1.13, 0.07901),
        new("5-25", 1.34, 1.11, 0.07713),
        new("5-26", 1.35, 1.11, 0.05174),
        new("5-27", 1.60, 1.22, 0.07704),
        new("5-28", 1.51, 1.18, 0.04120),
        new("5-30", 1.14, 1.02, 0.02154),
        new("5-31", 0.72, 0.80, 0.00593),
        new("6-1", 0.56, 0.71, 0.00040),
        new("6-2", 0.44, 0.62, 0.00180),
        new("6-3", 0.53, 0.69, 0.00312),
        new("6-4", 0.72, 0.80, 0.00316),
        new("6-5", 0.95, 0.93, 0.00993),
        new("6-6", 1.04, 0.97, 0.01366),
        new("6-7", 0.95, 0.93, 0.02855),
        new("6-8", 0.63, 0.75, 0.01449),
        new("6-9", 0.43, 0.62, 0.00376),
        new("6-10", 0.42, 0.61, 0.00269),
        new("6-11", 0.57, 0.71, 0.00924),
        new("6-12", 0.71, 0.80, 0.08019),
        new("6-13", 0.91, 0.91, 0.02152),
        new("6-14", 1.07, 0.99, 0.04177),
        new("6-15", 1.00, 0.95, 0.03966),
        new("6-16", 0.71, 0.80, 0.01928),
        new("6-17", 0.62, 0.74, 0.01335),
        new("6-18", 0.57, 0.71, 0.01160),
        new("6-19", 0.43, 0.62, 0.00633),
        new("6-20", 0.35, 0.55, 0.00448),
        new("6-21", 0.31, 0.52, 0.00331),
        new("6-22", 0.33, 0.54, 0.00041),
    ];

    // Check transport direction, solids conservation and domain independence.
    // The measurements are independent evidence, never a tuning target.
    [Theory]
    [InlineData(0.00128)] // Table 9, weighted median of reach sediment
    [InlineData(0.00084)] // Table 9, section 0043
    public void EastFork1979_TransportAcrossInteriorSectionIsIndependentOfEnds(double grainMeters)
    {
        using var gpu = new GpuWatershedCompute();
        var shorter = Route(512);
        var longer = Route(1024);
        // Measured bedload is greater at peak flow than at minimum flow.
        int peak = Array.FindIndex(Observations, s => s.Date == "5-27");
        int low = Array.FindIndex(Observations, s => s.Date == "6-21");
        Assert.True(longer[peak].Load > longer[low].Load && longer[low].Load >= 0);
        output.WriteLine("date,grain_mm,depth_m,observed_mps,model_mps,observed_kg_per_m_s,model_kg_per_m_s");
        for (int j = 0; j < Observations.Length; j++)
        {
            var row = Observations[j];
            var (speed, load) = longer[j];
            output.WriteLine(FormattableString.Invariant(
                $"{row.Date},{grainMeters*1000:G6},{row.DepthMeters},{row.VelocityMps},{speed:G9},{row.BedloadKgPerMeterSecond},{load:G9}"));
            Assert.True(speed > 0 && double.IsFinite(speed));
            Assert.InRange(Math.Abs(shorter[j].Speed - speed), 0, 0.001);
            Assert.InRange(Math.Abs(shorter[j].Load - load), 0, 0.00001);
        }

        output.WriteLine(FormattableString.Invariant($"Mean velocity {longer.Average(v=>v.Speed):F4} vs {Observations.Average(v=>v.VelocityMps):F4} m/s. Mean bedload {longer.Average(v=>v.Load):F6} vs {Observations.Average(v=>v.BedloadKgPerMeterSecond):F6} kg/(m s)."));
        (double Speed, double Load)[] Route(int width)
        {
            const double slope = 0.0007, density = 2650, solids = 0.65;
            int height = Observations.Length*2;
            int count = width*height;
            var area = AreaM2.SquareMeters(2*count);
            var basin = new UnifiedSubBasinDescriptor(
                UnifiedSubBasinId.FromPourPoint(1,1),
                Meter.Create(-width), Meter.Zero, width, height, WorldGrid.L0Meters,
                area, area, count/2, width-1, 0, Meter.Create(2153), Meter.Create(2156),
                Meter.Create(2153), outflowCells: []);
            var cells = new UnifiedCell2mStatic[count];
            var initial = new UnifiedCell2mDynamic[count];
            for (int j=0;j<Observations.Length;j++)
            for (int x=0;x<width;x++)
            {
                var row=Observations[j];
                int i=2*j*width+x;
                cells[i]=new UnifiedCell2mStatic(Meter.Create(2154.5-slope*(2*x+1-width)),
                    Meter.Create(1), Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero,
                    Fraction.One, LeafAreaIndex.Zero, Meter.Zero, true, Meter.Create(grainMeters));
                initial[i]=new UnifiedCell2mDynamic(Meter.Zero,
                    Meter.Create(1)*UnifiedWatershedConstants.ThetaE, Meter.Create(row.DepthMeters),
                    Meter.Zero, Fraction.Of(row.DepthMeters*row.VelocityMps), Fraction.Zero, Meter.Zero, Meter.Zero);
            }
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin,cells),initial,clearOthers:true);
            var weather = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(151),
                startHourOfDay: HourOfDay.Hours(12)) { Override = RockiesWeatherOverride.ClearWarm };
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            var result=gpu.ReadBackFullDynamicState();
            var rates=new (double Speed,double Load)[Observations.Length];
            for(int j=0;j<rates.Length;j++)
            {
                int center=2*j*width+width/2-1;
                double velocity=result[center].QxM2PerSec.ToDisplayDouble() /
                    result[center].SurfaceDepthMeters.Meters().ToDisplayDouble();
                double up=0,down=0;
                for(int x=0;x<width;x++)
                {
                    Assert.True(gpu.TrySampleMeanBedDeltaMeters(basin.CellCenterWorldXMeters(x),
                        basin.CellCenterWorldZMeters(2*j),out var change));
                    double kg=change.Meters().ToDisplayDouble()*4*solids*density;
                    if(x<width/2) up+=kg; else down+=kg;
                }
                Assert.InRange(Math.Abs(up+down),0,0.0001);
                rates[j]=(velocity,down/(2*60));
            }
            return rates;
        }
    }
}
