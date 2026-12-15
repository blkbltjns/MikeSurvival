using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class LateralGroundwaterTests
{
    private const int Side = WatershedExperiment.Side;
    private static int Cell(int x, int z) => z * Side + x;
    private static double WetSoil(UnifiedCell2mDynamic state) =>
        (state.SoilWaterMeters + state.LossAccumMeters).Meters().ToDisplayDouble();

    [Fact]
    public void ExposedDischarge_CanRefreezeOrInfiltrateOnTheReceivingSide()
    {
        // Three identical donor heads. The low bench has either bare rock,
        // 25 cm of unsaturated soil, or a pre-existing pond below the sill.
        var basin = new WatershedExperiment((x,z) =>
        {
            if (z is 8 or 16 or 24)
            {
                if (x == 15) return WatershedExperiment.Bed(3001, 1);
                if (x == 16) return WatershedExperiment.Bed(2999, z == 16 ? 0.25 : 0);
            }
            return WatershedExperiment.Bed(x == 14 ? 3001 : 3004);
        });
        foreach (int z in new[] { 8, 16, 24 })
            basin.Initial[Cell(15,z)] = WatershedExperiment.Store(soil: 0.207 + 0.205 * 0.8);
        const double pond = 0.05;
        basin.Initial[Cell(16,24)] = WatershedExperiment.Store(depth: pond);
        var cold = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(20),
            startHourOfDay: HourOfDay.Hours(2)) { Override = RockiesWeatherOverride.FreezingNight };
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, cold, WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);
        foreach (int z in new[] { 8, 16, 24 })
        {
            var cell = end[Cell(16,z)];
            double frozen = cell.IceThicknessMeters.Meters().ToDisplayDouble() * 0.917;
            double liquid = cell.SurfaceDepthMeters.Meters().ToDisplayDouble();
            double soil = WetSoil(cell);
            double arrived = WetSoil(basin.Initial[Cell(15,z)]) - WetSoil(end[Cell(15,z)]);
            Assert.InRange(Math.Abs(frozen + liquid + soil - arrived - (z == 24 ? pond : 0)), 0, 2e-7);
            // Continuous contact and exposed aperture together give
            // 8 Y db/dt = −(b² + 3 D² + 2 D) in hours at this 1 m drop.
            double d = z == 16 ? 0.25 : 0;
            double c = Math.Sqrt(3 * d * d + 2 * d);
            double duration = 1 / (60 * 8 * 0.205);
            double final = d == 0 ? 0.8 / (1 + 0.8 * duration)
                : c * Math.Tan(Math.Atan(0.8 / c) - c * duration);
            double exact = 0.205 * (0.8 - final);
            Assert.InRange(Math.Abs(arrived - exact), 0, 0.005 * exact);
            Assert.True(frozen > 0 && frozen < arrived);
            if (z == 16)
            {
                // The exposed upper 55 cm contributes roughly 0.63 mm
                // in a minute, separate from the direct pore contact.
                double recaptured = cell.CumInfilMeters.Meters().ToDisplayDouble();
                Assert.InRange(recaptured, 0.0005, 0.00064);
                Assert.True(soil > recaptured);
                Assert.Equal(0d, liquid);
            }
            else
            {
                Assert.Equal(0d, soil);
                Assert.True(liquid > (z == 24 ? pond : 0));
            }
        }
    }

    [Fact]
    public void SeepageAcrossTileEdge_ObeysAtmosphericPressureAndBackwater()
    {
        // Six isolated pairs. Rock walls confine surface water so that the
        // donor's evaporative loss can be distinguished from seepage.
        var basin = new WatershedExperiment((x, z) =>
        {
            if (z is 5 or 9 or 13 or 17 or 21 or 25)
            {
                if (x == 15) return WatershedExperiment.Bed(3001, z == 21 ? 2 : 1);
                if (x == 16) return z switch
                {
                    9 => WatershedExperiment.Bed(2979),
                    21 => WatershedExperiment.Bed(3001, 1),
                    25 => WatershedExperiment.Bed(3000.9),
                    _ => WatershedExperiment.Bed(2999)
                };
            }
            // The upslope side is level with the donor. A steeper bank
            // would tilt the reconstructed subcells into the pond.
            return WatershedExperiment.Bed(x == 14 ? 3001 : 3004);
        });
        foreach (int z in new[] { 5, 9, 13, 17, 25 })
            basin.Initial[Cell(15, z)] = WatershedExperiment.Store(soil: 0.207 + 0.205 * 0.8);
        basin.Initial[Cell(16, 13)] = WatershedExperiment.Store(depth: 1.4);
        basin.Initial[Cell(16, 17)] = WatershedExperiment.Store(depth: 1.9);
        // Unequal cover thickness with the same water table, 3000.25 m.
        basin.Initial[Cell(15, 21)] = WatershedExperiment.Store(soil: 2 * 0.207 + 0.205 * 1.25);
        basin.Initial[Cell(16, 21)] = WatershedExperiment.Store(soil: 0.207 + 0.205 * 0.25);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);
        double Released(int z) => WetSoil(basin.Initial[Cell(15, z)]) - WetSoil(end[Cell(15, z)]);

        // Exact solution of Y db/dt = −K b²/(2 dx²), in metres and hours.
        double exact = 0.205 * (0.8 - 0.8 / (1 + 0.8 / (60 * 8 * 0.205)));
        Assert.InRange(Math.Abs(Released(5) - exact), 0, 0.005 * exact);
        Assert.InRange(Math.Abs(Released(9) - Released(5)), 0, 1e-7);
        Assert.InRange(Released(13) / exact, 0.73, 0.77);
        foreach (int z in new[] { 17, 21, 25 })
            Assert.InRange(Math.Abs(Released(z)), 0, 1e-7);
        Assert.InRange(end[Cell(16, 5)].SurfaceDepthMeters.Meters().ToDisplayDouble(),
            0.995 * exact, 1.005 * exact);
        Assert.Equal(Meter.Zero, end[Cell(16, 5)].SoilWaterMeters);
    }

    [Theory]
    [InlineData(18, 15)]
    [InlineData(36, 31)] // The full interval violates the pressure stability condition.
    public void DeepAlternatingWaterTable_DecaysWithoutChangingSignAcrossFourTiles(double cover, double middle)
    {
        var basin = new WatershedExperiment((_, _) => WatershedExperiment.Bed(3000, cover));
        for (int z = 0; z < Side; z++)
        for (int x = 0; x < Side; x++)
        {
            double b = middle + ((x + z) % 2 == 0 ? 0.5 : -0.5);
            basin.Initial[Cell(x, z)] = WatershedExperiment.Store(soil: 0.207 * cover + 0.205 * b);
        }
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);
        double centerContrast = WetSoil(end[Cell(15, 15)]) - WetSoil(end[Cell(16, 15)]);
        Assert.InRange(centerContrast, 0, 0.205 * 0.1);
        Assert.InRange(Math.Abs(WetSoil(end[Cell(15, 16)]) - WetSoil(end[Cell(16, 15)])), 0, 2e-6);
        Assert.All(end, cell => Assert.Equal(Meter.Zero, cell.SurfaceDepthMeters));
    }
}
