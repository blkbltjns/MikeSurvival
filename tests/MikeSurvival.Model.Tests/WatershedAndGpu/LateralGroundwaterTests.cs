using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class LateralGroundwaterTests
{
    private const int Side = WatershedExperiment.Side;
    private static readonly double FieldCapacityFrac = UnifiedWatershedConstants.ThetaFcFrac.ToDisplayDouble();
    private static readonly double DrainablePorosityFrac =
        (UnifiedWatershedConstants.ThetaEFrac - UnifiedWatershedConstants.ThetaFcFrac).ToDisplayDouble();
    private static readonly double LateralConductivityMetersPerHour =
        UnifiedWatershedConstants.DarcyLateralKMps.Mps().ToDisplayDouble() * 3600.0;
    private static readonly double CellWidthMeters = WorldGrid.L0Meters.Meters().ToDisplayDouble();

    private static double SoilPlusLossMeters(UnifiedCell2mDynamic state) =>
        (state.SoilWaterMeters + state.LossAccumMeters).Meters().ToDisplayDouble();

    private static double SoilWaterForWaterTable(double regolithDepthMeters, double waterTableHeightMeters) =>
        regolithDepthMeters * FieldCapacityFrac + waterTableHeightMeters * DrainablePorosityFrac;

    [Fact]
    public void ExposedDischarge_CanRefreezeOrInfiltrateOnTheReceivingSide()
    {
        // Three isolated donor-receiver pairs straddling the x = 15 | 16 tile boundary.
        // Upslope rock at x = 14 stays level with the donor so reconstructed subcells stay flat.
        // The lower bench (x = 16) holds bare rock, 25 cm of unsaturated soil, or a pond below the sill.
        var basin = new WatershedExperiment((x, z) =>
        {
            if (z is 8 or 16 or 24)
            {
                if (x == 15) return WatershedExperiment.Bed(3001, regolithDepthMeters: 1);
                if (x == 16) return WatershedExperiment.Bed(2999, regolithDepthMeters: z == 16 ? 0.25 : 0);
            }
            return WatershedExperiment.Bed(x == 14 ? 3001 : 3004);
        });
        foreach (int z in new[] { 8, 16, 24 })
            basin.Initial[WatershedExperiment.CellIndex(15, z)] =
                WatershedExperiment.Store(soilWaterMeters: SoilWaterForWaterTable(1.0, 0.8));
        const double pondMeters = 0.05;
        basin.Initial[WatershedExperiment.CellIndex(16, 24)] = WatershedExperiment.Store(surfaceDepthMeters: pondMeters);

        var cold = new RockiesWeatherModel(20260412, startDayOfYear: Fraction.Of(20), startHourOfDay: HourOfDay.Hours(2))
        {
            Override = RockiesWeatherOverride.FreezingNight,
        };
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, cold, WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);

        double twoDxSquared = 2.0 * CellWidthMeters * CellWidthMeters;
        double durationHours = (1.0 / 60.0) * LateralConductivityMetersPerHour / (twoDxSquared * DrainablePorosityFrac);
        foreach (int z in new[] { 8, 16, 24 })
        {
            UnifiedCell2mDynamic cell = end[WatershedExperiment.CellIndex(16, z)];
            double frozenMeters = cell.IceThicknessMeters.Meters().ToDisplayDouble() * 0.917;
            double liquidMeters = cell.SurfaceDepthMeters.Meters().ToDisplayDouble();
            double soilMeters = SoilPlusLossMeters(cell);
            double arrivedMeters = SoilPlusLossMeters(basin.Initial[WatershedExperiment.CellIndex(15, z)])
                - SoilPlusLossMeters(end[WatershedExperiment.CellIndex(15, z)]);
            Assert.InRange(Math.Abs(frozenMeters + liquidMeters + soilMeters - arrivedMeters - (z == 24 ? pondMeters : 0)), 0, 2e-7);

            // Continuous contact and exposed aperture together give 2*dx^2*Y db/dt = -K*(b^2 + 3*D^2 + 2*D) in hours at this 1 m drop.
            double receiverCoverMeters = z == 16 ? 0.25 : 0.0;
            double c = Math.Sqrt(3 * receiverCoverMeters * receiverCoverMeters + 2 * receiverCoverMeters);
            double finalHeadMeters = receiverCoverMeters == 0
                ? 0.8 / (1 + 0.8 * durationHours)
                : c * Math.Tan(Math.Atan(0.8 / c) - c * durationHours);
            double exactMeters = DrainablePorosityFrac * (0.8 - finalHeadMeters);
            Assert.InRange(Math.Abs(arrivedMeters - exactMeters), 0, 0.005 * exactMeters);
            Assert.True(frozenMeters > 0 && frozenMeters < arrivedMeters);

            if (z == 16)
            {
                // The exposed upper 55 cm contributes roughly 0.63 mm in a minute, separate from the direct pore contact.
                double recapturedMeters = cell.CumInfilMeters.Meters().ToDisplayDouble();
                Assert.InRange(recapturedMeters, 0.0005, 0.00064);
                Assert.True(soilMeters > recapturedMeters);
                Assert.Equal(0d, liquidMeters);
            }
            else
            {
                Assert.Equal(0d, soilMeters);
                Assert.True(liquidMeters > (z == 24 ? pondMeters : 0));
            }
        }
    }

    [Fact]
    public void SeepageAcrossTileEdge_ObeysAtmosphericPressureAndBackwater()
    {
        // Six isolated pairs straddling the x = 15 | 16 tile edge. Rock walls confine surface water
        // so that the donor's evaporative loss can be distinguished from lateral seepage.
        var basin = new WatershedExperiment((x, z) =>
        {
            if (z is 5 or 9 or 13 or 17 or 21 or 25)
            {
                if (x == 15) return WatershedExperiment.Bed(3001, regolithDepthMeters: z == 21 ? 2 : 1);
                if (x == 16) return z switch
                {
                    9 => WatershedExperiment.Bed(2979),
                    21 => WatershedExperiment.Bed(3001, regolithDepthMeters: 1),
                    25 => WatershedExperiment.Bed(3000.9),
                    _ => WatershedExperiment.Bed(2999),
                };
            }
            // The upslope side is level with the donor. A steeper bank would tilt the reconstructed subcells into the pond.
            return WatershedExperiment.Bed(x == 14 ? 3001 : 3004);
        });

        foreach (int z in new[] { 5, 9, 13, 17, 25 })
            basin.Initial[WatershedExperiment.CellIndex(15, z)] =
                WatershedExperiment.Store(soilWaterMeters: SoilWaterForWaterTable(1.0, 0.8));
        basin.Initial[WatershedExperiment.CellIndex(16, 13)] = WatershedExperiment.Store(surfaceDepthMeters: 1.4);
        basin.Initial[WatershedExperiment.CellIndex(16, 17)] = WatershedExperiment.Store(surfaceDepthMeters: 1.9);
        // Unequal cover thickness with the same water table elevation, 3000.25 m.
        basin.Initial[WatershedExperiment.CellIndex(15, 21)] =
            WatershedExperiment.Store(soilWaterMeters: SoilWaterForWaterTable(2.0, 1.25));
        basin.Initial[WatershedExperiment.CellIndex(16, 21)] =
            WatershedExperiment.Store(soilWaterMeters: SoilWaterForWaterTable(1.0, 0.25));

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);

        double ReleasedMeters(int z) => SoilPlusLossMeters(basin.Initial[WatershedExperiment.CellIndex(15, z)])
            - SoilPlusLossMeters(end[WatershedExperiment.CellIndex(15, z)]);

        // Exact solution of Y db/dt = -K b^2 / (2 dx^2), in meters and hours.
        double twoDxSquared = 2.0 * CellWidthMeters * CellWidthMeters;
        double exactMeters = DrainablePorosityFrac * (0.8 - 0.8 / (1 + 0.8 * LateralConductivityMetersPerHour / (60.0 * twoDxSquared * DrainablePorosityFrac)));
        Assert.InRange(Math.Abs(ReleasedMeters(5) - exactMeters), 0, 0.005 * exactMeters);
        Assert.InRange(Math.Abs(ReleasedMeters(9) - ReleasedMeters(5)), 0, 1e-7);
        Assert.InRange(ReleasedMeters(13) / exactMeters, 0.73, 0.77);
        foreach (int z in new[] { 17, 21, 25 })
            Assert.InRange(Math.Abs(ReleasedMeters(z)), 0, 1e-7);
        Assert.InRange(end[WatershedExperiment.CellIndex(16, 5)].SurfaceDepthMeters.Meters().ToDisplayDouble(),
            0.995 * exactMeters, 1.005 * exactMeters);
        Assert.Equal(Meter.Zero, end[WatershedExperiment.CellIndex(16, 5)].SoilWaterMeters);
    }

    [Theory]
    [InlineData(18, 15)]
    [InlineData(36, 31)] // The full interval violates the explicit pressure stability condition.
    public void DeepAlternatingWaterTable_DecaysWithoutChangingSignAcrossFourTiles(
        double regolithDepthMeters, double meanWaterTableMeters)
    {
        var basin = new WatershedExperiment((_, _) => WatershedExperiment.Bed(3000, regolithDepthMeters));
        for (int z = 0; z < Side; z++)
        for (int x = 0; x < Side; x++)
        {
            double waterTableHeightMeters = meanWaterTableMeters + ((x + z) % 2 == 0 ? 0.5 : -0.5);
            basin.Initial[WatershedExperiment.CellIndex(x, z)] =
                WatershedExperiment.Store(soilWaterMeters: SoilWaterForWaterTable(regolithDepthMeters, waterTableHeightMeters));
        }

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);

        double centerContrastMeters = SoilPlusLossMeters(end[WatershedExperiment.CellIndex(15, 15)])
            - SoilPlusLossMeters(end[WatershedExperiment.CellIndex(16, 15)]);
        Assert.InRange(centerContrastMeters, 0, DrainablePorosityFrac * 0.1);
        Assert.InRange(
            Math.Abs(SoilPlusLossMeters(end[WatershedExperiment.CellIndex(15, 16)])
                - SoilPlusLossMeters(end[WatershedExperiment.CellIndex(16, 15)])),
            0, 2e-6);
        Assert.All(end, cell => Assert.Equal(Meter.Zero, cell.SurfaceDepthMeters));
    }
}
