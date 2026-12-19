using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class GpuWatershedPhysicsTests
{
    [Fact]
    public void DeepLakeAtRest_HoldsStageAndMassAcrossUnevenBedAndTileCorners()
    {
        var basin = new WatershedExperiment((x, z) =>
            WatershedExperiment.Bed(x < 4 || z < 4 || x >= 28 || z >= 28
                ? 2501
                : 2496 + (Math.Abs(x - 16) + Math.Abs(z - 16)) * 0.125));
        for (int i = 0; i < basin.Initial.Length; i++)
            basin.Initial[i] = WatershedExperiment.Store(
                Math.Max(0, 2500 - basin.Grid.Cells[i].ElevAslMeters.Meters().ToDisplayDouble()));

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(2, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);
        for (int i = 0; i < end.Length; i++)
        {
            Assert.Equal(basin.Initial[i].SurfaceDepthMeters, end[i].SurfaceDepthMeters);
            Assert.Equal(UnitDischargeM2PerSec.Zero, end[i].QxM2PerSec);
            Assert.Equal(UnitDischargeM2PerSec.Zero, end[i].QzM2PerSec);
        }
    }

    [Fact]
    public void NotchingSill_ConnectsImpoundmentToDryBasinAcrossTileSeam()
    {
        var basin = new WatershedExperiment((x, z) => WatershedExperiment.Bed(
            x < 4 || x >= 28 || x == 16 || z < 4 || z >= 28 ? 2501 : 2499));
        for (int x = 4; x < 16; x++)
        for (int z = 4; z < 28; z++)
            basin.Initial[WatershedExperiment.CellIndex(x, z)] = WatershedExperiment.Store(0.5);

        using var gpu = new GpuWatershedCompute();
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] closed = gpu.ReadBackFullDynamicState();
        Assert.Equal(Meter.Zero, closed[WatershedExperiment.CellIndex(17, 16)].SurfaceDepthMeters);

        Meter notchCoordMeters = WatershedExperiment.CellCenterMeters(16);
        Assert.True(gpu.UploadTerrainDelta2m(notchCoordMeters, notchCoordMeters, Meter.Create(-2)));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        UnifiedCell2mDynamic[] open = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(open);
        Assert.True(open[WatershedExperiment.CellIndex(17, 16)].SurfaceDepthMeters > Meter.Create(0.01));
        Assert.True(open[WatershedExperiment.CellIndex(15, 16)].SurfaceDepthMeters
            < closed[WatershedExperiment.CellIndex(15, 16)].SurfaceDepthMeters);
        Assert.True(open[WatershedExperiment.CellIndex(16, 16)].QxM2PerSec > UnitDischargeM2PerSec.Zero);
    }

    [Fact]
    public void SoilAndRockPools_OnlyPorousBedInfiltratesAndFeedsEvapotranspiration()
    {
        var basin = new WatershedExperiment((x, z) => WatershedExperiment.Bed(
            x is 8 or 24 && z == 16 ? 2500 : 2501,
            regolithDepthMeters: x == 8 && z == 16 ? 1 : 0));
        int soilCell = WatershedExperiment.CellIndex(8, 16);
        int rockCell = WatershedExperiment.CellIndex(24, 16);
        basin.Initial[rockCell] = WatershedExperiment.Store(surfaceDepthMeters: 0.05);
        basin.Initial[soilCell] = WatershedExperiment.Store(surfaceDepthMeters: 0.05, soilWaterMeters: 0.18);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(15, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);
        Assert.True(end[soilCell].SoilWaterMeters > basin.Initial[soilCell].SoilWaterMeters);
        Assert.True(end[soilCell].SurfaceDepthMeters < end[rockCell].SurfaceDepthMeters);
        Assert.True(end[soilCell].LossAccumMeters > Meter.Zero);
        Assert.Equal(Meter.Zero, end[rockCell].SoilWaterMeters);
    }

    [Fact]
    public void ImpoundmentRelease_MovesFineBedDownstreamAndConservesSolidsAcrossTiles()
    {
        using var gpu = new GpuWatershedCompute();
        double MobilizedM3(double grainDiameterMeters)
        {
            // A closed flume crosses both tile boundaries. The flood may
            // move its alluvium, but cannot export soil through its walls.
            var basin = new WatershedExperiment((x, z) => x >= 3 && x < 29 && z >= 14 && z < 18
                ? WatershedExperiment.Bed(2500 - 0.03 * x, regolithDepthMeters: 0.25, d50Meters: grainDiameterMeters)
                : WatershedExperiment.Bed(2503));
            for (int z = 14; z < 18; z++)
            for (int x = 3; x < 16; x++)
                basin.Initial[WatershedExperiment.CellIndex(x, z)] = WatershedExperiment.Store(0.45);

            gpu.LoadSubBasin(basin.Grid, basin.Initial);
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            basin.AssertWaterBalance(gpu.ReadBackFullDynamicState());

            double scourM3 = 0, depositM3 = 0, downstreamM3 = 0;
            for (int i = 0; i < basin.Initial.Length; i++)
            {
                int x = i % WatershedExperiment.Side, z = i / WatershedExperiment.Side;
                Assert.True(gpu.TrySampleMeanBedDeltaMeters(
                    WatershedExperiment.CellCenterMeters(x),
                    WatershedExperiment.CellCenterMeters(z),
                    out Meter changeMeters));
                double dzMeters = changeMeters.Meters().ToDisplayDouble();
                Assert.True(dzMeters >= -basin.Grid.Cells[i].RegolithDepthMeters.Meters().ToDisplayDouble() - 1e-6);
                double solidsM3 = dzMeters * WatershedExperiment.ParentCellSolidAreaM2;
                scourM3 += Math.Max(-solidsM3, 0);
                depositM3 += Math.Max(solidsM3, 0);
                if (x >= 16) downstreamM3 += solidsM3;
            }
            Assert.InRange(Math.Abs(scourM3 - depositM3), 0, 1e-5);
            if (grainDiameterMeters < 0.01) Assert.True(downstreamM3 > 0);
            return scourM3;
        }

        double fineM3 = MobilizedM3(0.004);
        double cobblesM3 = MobilizedM3(0.15);
        Assert.True(fineM3 > 0.001 && fineM3 > cobblesM3, $"Scour was {fineM3} vs {cobblesM3} cubic meters.");
    }

    [Fact]
    public void BlockingAndReopeningGap_HoldsThenReleasesPondOnSameGrid()
    {
        var basin = new WatershedExperiment((x, z) => WatershedExperiment.Bed(
            x < 4 || x >= 28 || (x == 16 && z != 16) || z < 4 || z >= 28 ? 2501 : 2499));
        for (int x = 4; x < 16; x++)
        for (int z = 4; z < 28; z++)
            basin.Initial[WatershedExperiment.CellIndex(x, z)] = WatershedExperiment.Store(0.25);

        using var gpu = new GpuWatershedCompute();
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        Meter gapCenterMeters = WatershedExperiment.CellCenterMeters(16);
        Meter crestHeightMeters = Meter.Create(0.4);
        Assert.True(gpu.ApplyObstacleHeight2m(gapCenterMeters, gapCenterMeters, crestHeightMeters));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] closed = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(closed);
        Assert.Equal(Meter.Zero, closed[WatershedExperiment.CellIndex(17, 16)].SurfaceDepthMeters);

        Assert.True(gpu.ApplyObstacleHeight2m(gapCenterMeters, gapCenterMeters, -crestHeightMeters));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        UnifiedCell2mDynamic[] open = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(open);
        Assert.True(open[WatershedExperiment.CellIndex(17, 16)].SurfaceDepthMeters > Meter.Create(0.005));
        Assert.True(open[WatershedExperiment.CellIndex(15, 16)].SurfaceDepthMeters
            < closed[WatershedExperiment.CellIndex(15, 16)].SurfaceDepthMeters);
    }
}
