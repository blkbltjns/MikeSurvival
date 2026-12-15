using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>32 × 32 real watershed cells, crossing a tile boundary in each direction.</summary>
internal sealed class WatershedExperiment
{
    public const int Side = 32;
    public readonly UnifiedBasinStaticGrid Grid;
    public readonly UnifiedCell2mDynamic[] Initial = new UnifiedCell2mDynamic[Side * Side];

    public static UnifiedCell2mStatic Bed(double asl, double soil = 0, double normalZ = 0, double d50 = 0.025)
        => new(Meter.Create(asl), Meter.Create(soil), Fraction.Zero, Fraction.Of(Math.Sqrt(1 - normalZ * normalZ)),
            Fraction.Of(normalZ), Fraction.Zero, Fraction.One, LeafAreaIndex.Zero, Meter.Zero, true, Meter.Create(d50));

    public static UnifiedCell2mDynamic Store(double depth = 0, double soil = 0, double snow = 0)
        => new(Meter.Create(snow), Meter.Create(soil), Meter.Create(depth), Meter.Zero,
            Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);

    public WatershedExperiment(Func<int, int, UnifiedCell2mStatic> bed)
    {
        var cells = Enumerable.Range(0, Side * Side).Select(i => bed(i % Side, i / Side)).ToArray();
        var area = AreaM2.SquareMeters(cells.Length * 4);
        var descriptor = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(0, 0), Meter.Zero, Meter.Zero, Side, Side, WorldGrid.L0Meters,
            area, area, cells.Length, 0, 0,
            cells.MinBy(c => c.ElevAslMeters.Meters().ToDisplayDouble()).ElevAslMeters,
            cells.MaxBy(c => c.ElevAslMeters.Meters().ToDisplayDouble()).ElevAslMeters,
            cells[0].ElevAslMeters);
        Grid = new UnifiedBasinStaticGrid(descriptor, cells);
    }

    public static RockiesWeatherModel SummerNoon() => new(20260412,
        startDayOfYear: Fraction.Of(170), startHourOfDay: HourOfDay.Hours(12))
    { Override = RockiesWeatherOverride.ClearWarm };

    // LossAccum includes surface export, sublimation and evapotranspiration.
    public static double AccountedWaterM3(UnifiedCell2mDynamic[] state) =>
        state.Sum(c => (c.SweMeters + c.SoilWaterMeters + c.SurfaceDepthMeters +
            c.IceThicknessMeters * Fraction.Of(0.917) + c.CanopyStoreMeters + c.LossAccumMeters).Meters().ToDisplayDouble()) * 4;

    public void AssertWaterBalance(UnifiedCell2mDynamic[] end)
    {
        double initialM3 = AccountedWaterM3(Initial);
        double error = Math.Abs(AccountedWaterM3(end) - initialM3);
        Assert.InRange(error, 0, 1e-5 * initialM3);
        Assert.All(end, c => Assert.True(double.IsFinite(c.QxM2PerSec.ToDisplayDouble()) &&
            double.IsFinite(c.QzM2PerSec.ToDisplayDouble())));
    }
}

[Collection("VulkanGpu")]
public class DynamicWaterFieldTests
{
    [Fact]
    public void DeepLakeAtRest_HoldsStageAndMassAcrossUnevenBedAndTileCorners()
    {
        var basin = new WatershedExperiment((x, z) =>
            WatershedExperiment.Bed(x < 4 || z < 4 || x >= 28 || z >= 28 ? 2501 :
                2496 + (Math.Abs(x - 16) + Math.Abs(z - 16)) * 0.125));
        for (int i = 0; i < basin.Initial.Length; i++)
            basin.Initial[i] = WatershedExperiment.Store(Math.Max(0, 2500 - basin.Grid.Cells[i].ElevAslMeters.Meters().ToDisplayDouble()));
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(2, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);
        for (int i = 0; i < end.Length; i++)
        {
            Assert.Equal(basin.Initial[i].SurfaceDepthMeters, end[i].SurfaceDepthMeters);
            Assert.Equal(Fraction.Zero, end[i].QxM2PerSec);
            Assert.Equal(Fraction.Zero, end[i].QzM2PerSec);
        }
    }

    [Fact]
    public void NotchingSill_ConnectsImpoundmentToDryBasinAcrossTileSeam()
    {
        var basin = new WatershedExperiment((x, z) => WatershedExperiment.Bed(
            x < 4 || x >= 28 || x == 16 || z < 4 || z >= 28 ? 2501 : 2499));
        for (int x = 4; x < 16; x++)
            for (int z = 4; z < 28; z++)
                basin.Initial[z * 32 + x] = WatershedExperiment.Store(0.5);
        using var gpu = new GpuWatershedCompute();
        var weather = WatershedExperiment.SummerNoon();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        var closed = gpu.ReadBackFullDynamicState();
        Assert.Equal(Meter.Zero, closed[16 * 32 + 17].SurfaceDepthMeters);
        Assert.True(gpu.UploadTerrainDelta2m(Meter.Create(33), Meter.Create(33), Meter.Create(-2)));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        var open = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(open);
        Assert.True(open[16 * 32 + 17].SurfaceDepthMeters > Meter.Create(0.01));
        Assert.True(open[16 * 32 + 15].SurfaceDepthMeters < closed[16 * 32 + 15].SurfaceDepthMeters);
        Assert.True(open[16 * 32 + 16].QxM2PerSec > Fraction.Zero);
    }

    [Fact]
    public void SoilAndRockPools_OnlyPorousBedInfiltratesAndFeedsEvapotranspiration()
    {
        var basin = new WatershedExperiment((x, z) => WatershedExperiment.Bed(
            x is 8 or 24 && z == 16 ? 2500 : 2501, x == 8 && z == 16 ? 1 : 0));
        const int soil = 16 * 32 + 8, rock = 16 * 32 + 24;
        basin.Initial[rock] = WatershedExperiment.Store(0.05);
        basin.Initial[soil] = WatershedExperiment.Store(0.05, 0.18);
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(15, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(end);
        Assert.True(end[soil].SoilWaterMeters > basin.Initial[soil].SoilWaterMeters);
        Assert.True(end[soil].SurfaceDepthMeters < end[rock].SurfaceDepthMeters);
        Assert.True(end[soil].LossAccumMeters > Meter.Zero);
        Assert.Equal(Meter.Zero, end[rock].SoilWaterMeters);
    }

    [Fact]
    public void ImpoundmentRelease_MovesFineBedDownstreamAndConservesSolidsAcrossTiles()
    {
        using var gpu = new GpuWatershedCompute();
        double Mobilized(double diameter)
        {
            // A closed flume crosses both tile boundaries. The flood may
            // move its alluvium, but cannot export soil through its walls.
            var basin = new WatershedExperiment((x, z) => x >= 3 && x < 29 && z >= 14 && z < 18
                ? WatershedExperiment.Bed(2500 - 0.03 * x, 0.25, d50: diameter)
                : WatershedExperiment.Bed(2503));
            for (int z = 14; z < 18; z++)
                for (int x = 3; x < 16; x++) basin.Initial[z * 32 + x] = WatershedExperiment.Store(0.45);
            gpu.LoadSubBasin(basin.Grid, basin.Initial);
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            basin.AssertWaterBalance(gpu.ReadBackFullDynamicState());
            double scour = 0, deposit = 0, downstream = 0;
            for (int i = 0; i < basin.Initial.Length; i++)
            {
                int x = i % 32, z = i / 32;
                Assert.True(gpu.TrySampleMeanBedDeltaMeters(Meter.Create(2 * x + 1), Meter.Create(2 * z + 1), out Meter change));
                double dz = change.Meters().ToDisplayDouble();
                Assert.True(dz >= -basin.Grid.Cells[i].RegolithDepthMeters.Meters().ToDisplayDouble() - 1e-6);
                double solids = dz * 4 * (1 - 0.35);
                scour += Math.Max(-solids, 0);
                deposit += Math.Max(solids, 0);
                if (x >= 16) downstream += solids;
            }
            Assert.InRange(Math.Abs(scour - deposit), 0, 1e-5);
            if (diameter < 0.01) Assert.True(downstream > 0);
            return scour;
        }
        double fine = Mobilized(0.004), cobbles = Mobilized(0.15);
        Assert.True(fine > 0.001 && fine > cobbles, $"Scour was {fine} vs {cobbles} cubic metres.");
    }

    [Fact]
    public void BlockingAndReopeningGap_HoldsThenReleasesPondOnSameGrid()
    {
        var basin = new WatershedExperiment((x, z) => WatershedExperiment.Bed(
            x < 4 || x >= 28 || (x == 16 && z != 16) || z < 4 || z >= 28 ? 2501 : 2499));
        for (int x = 4; x < 16; x++)
            for (int z = 4; z < 28; z++)
                basin.Initial[z * 32 + x] = WatershedExperiment.Store(0.25);
        using var gpu = new GpuWatershedCompute();
        var weather = WatershedExperiment.SummerNoon();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        var surface = Assert.IsAssignableFrom<ISurfaceWaterColumns>(gpu);
        Meter point = Meter.Create(33), crest = Meter.Create(0.4);
        Assert.True(surface.ApplyObstacleHeight2m(point, point, crest));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        var closed = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(closed);
        Assert.Equal(Meter.Zero, closed[16 * 32 + 17].SurfaceDepthMeters);
        Assert.True(surface.ApplyObstacleHeight2m(point, point, -crest));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        var open = gpu.ReadBackFullDynamicState();
        basin.AssertWaterBalance(open);
        Assert.True(open[16 * 32 + 17].SurfaceDepthMeters > Meter.Create(0.005));
        Assert.True(open[16 * 32 + 15].SurfaceDepthMeters < closed[16 * 32 + 15].SurfaceDepthMeters);
    }

    [Fact]
    public void FlowingCreek_AdjacentWaterMeshesShareSurfaceAndWakeStencils()
    {
        using var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        using var fieldFlood = new LiveFlood(field);
        var (cx, cz, _) = fieldFlood.Stations.First(s => s.Flow.WaterDepthMeters > Meter.Create(0.08));
        var water = field.DynamicWater;
        water.UpdateFocus(cx, cz, Meter.Create(24), Meter.Create(40));

        var blocks = new List<DynamicWaterBlockSnapshot>();
        water.CopyActiveBlockSnapshots(blocks);
        const int n = DynamicWaterField.BlockCells;
        const int side = n + 3;
        var grids = new Dictionary<(int, int), (Meter Y, Meter H, SpeedMps U, SpeedMps V, FroudeNumber Fr, Fraction Wake, Meter Ice)[]>();
        foreach (var block in blocks)
        {
            if (!block.HasWater) continue;
            const int size = side * side;
            var y = new Meter[size];
            var h = new Meter[size];
            var u = new SpeedMps[size];
            var v = new SpeedMps[size];
            var fr = new FroudeNumber[size];
            var wake = new Fraction[size];
            var ice = new Meter[size];
            Assert.True(water.FillBlockVisualGrid65(block.Bx, block.Bz,
                y, h, u, v, fr, wake, ice, includeHalo: true));
            grids.Add((block.Bx, block.Bz), Enumerable.Range(0, size)
                .Select(i => (y[i], h[i], u[i], v[i], fr[i], wake[i], ice[i])).ToArray());
        }

        int flowingSeams = 0;
        foreach (var ((bx, bz), a) in grids)
            foreach (var (dx, dz) in new[] { (1, 0), (0, 1) })
            {
                if (!grids.TryGetValue((bx + dx, bz + dz), out var b)) continue;
                int across = dx + dz * side;
                int along = dz + dx * side;
                for (int i = 1; i <= n; i++)
                {
                    int center = (n + 1) * across + i * along;
                    if (a[center].H <= Meter.Create(0.004) || Math.Abs(a[center].U.Mps().ToDisplayDouble())
                        + Math.Abs(a[center].V.Mps().ToDisplayDouble()) < 0.05)
                        continue;

                    flowingSeams++;
                    for (int k = -1; k <= 1; k++)
                        Assert.Equal(a[center + k * across], b[center + (k - n) * across]);
                }
            }
        Assert.True(flowingSeams > 0, "Expected the creek to flow across at least one block boundary.");
    }

    [Fact]
    public void DryTerrainWithoutWatershed_HasNoSurfaceWaterBeforeOrAfterFocus()
    {
        using var field = TestTerrainCache.CreateWithCachedStageB();
        var stage = field.LocalFluvialErosion.StageBCoverage;
        var (cx, cz) = LiveFlood.HeadwaterCenter(stage);
        var basin = stage.GetOrSolveBasinAtL3(cx, cz);
        // The greatest geological transport capacity cannot supply live water.
        int k = Enumerable.Range(0, basin.InBasinMask.Length)
            .Where(i => basin.InBasinMask[i])
            .MaxBy(i => basin.BankfullDischargeM3PerSec[i].CubicMetersPerSec().ToDisplayDouble());
        var x = basin.Basin.CellCenterWorldXMeters(k % basin.GridWidth);
        var z = basin.Basin.CellCenterWorldZMeters(k / basin.GridWidth);
        Assert.True(basin.BankfullDischargeM3PerSec[k] > DischargeM3PerSec.Zero);
        Assert.Equal(Meter.Zero, field.WaterAt(x, z).WaterDepthMeters);
        field.DynamicWater.UpdateFocus(x, z, Meter.Create(36), Meter.Create(72));
        Assert.Equal(Meter.Zero, field.WaterAt(x, z).WaterDepthMeters);
        Assert.Equal(DischargeM3PerSec.Zero, field.WaterAt(x, z).DischargeM3PerSec);
    }

    [Fact]
    public void GeomorphicFlood_ObstacleAndExcavationPersistAcrossChangingView()
    {
        using var field = TestTerrainCache.CreateWithCachedStageB();
        using var flood = new LiveFlood(field);
        var (x, z, flow) = flood.Stations.First(s => s.Flow.WaterDepthMeters > Meter.Create(0.08)
            && s.Flow.CurrentSpeedMps > SpeedMps.Mps(Fraction.Of(0.35)));
        var view = field.DynamicWater;
        Meter initial = field.ElevationAt(x, z);
        view.ModifyBed(x, z, Meter.Create(3), Meter.Create(-0.4));
        Meter cut = field.ElevationAt(x, z);
        Assert.True(cut < initial - Meter.Create(0.1));
        var dx = Meter.Create(3) * flow.FlowDirZ;
        var dz = Meter.Create(3) * flow.FlowDirX;
        view.AddLog(x - dx, z + dz, x + dx, z - dz, Meter.Create(0.25), Fraction.Zero);
        view.AddBoulder(x + Meter.Create(2), z, Meter.Create(0.95), Meter.Create(0.42));
        view.UpdateFocus(x + Meter.Create(80), z, Meter.Create(20), Meter.Create(40));
        Assert.Single(view.SnapshotPlayerObstacles().Logs);
        Assert.Single(view.SnapshotPlayerObstacles().Boulders);
        view.UpdateFocus(x, z, Meter.Create(20), Meter.Create(40));
        Assert.Equal(cut, field.ElevationAt(x, z));
        var spray = new List<DynamicWaterTurbulenceEmitter>();
        view.CollectTurbulenceEmitters(spray, x, z, Meter.Create(12), minIntensityFrac: Fraction.Zero);
        Assert.Contains(spray, e => e.TurbulenceFrac > Fraction.Zero && e.DepthMeters > Meter.Zero && e.SpeedMps > SpeedMps.Zero);
        Assert.True(view.RemoveNearestPlayerObstacle(x, z));
        Assert.True(view.RemoveNearestPlayerObstacle(x + Meter.Create(2), z));
        Assert.Empty(view.SnapshotPlayerObstacles().Logs);
        Assert.Empty(view.SnapshotPlayerObstacles().Boulders);
    }
}
