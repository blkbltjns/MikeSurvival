using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class FineBedTests
{
    private const int Seed = 20260412;
    private const double SolidArea = 0.5 * 0.5 * (1 - 0.35);

    private static double[] ReadBed(GpuWatershedCompute gpu, UnifiedBasinStaticGrid grid)
    {
        var basin = grid.Descriptor;
        var values = new double[grid.Count * 16];
        var changes = new Meter[16];
        for (int i = 0; i < grid.Count; i++)
        {
            Meter x = basin.CellCenterWorldXMeters(grid.Logical(i) % grid.GridWidth);
            Meter z = basin.CellCenterWorldZMeters(grid.Logical(i) / grid.GridWidth);
            Assert.True(gpu.TryReadBedChanges(x, z, changes));
            double total = 0;
            for (int k = 0; k < 16; k++)
            {
                double change = changes[k].Meters().ToDisplayDouble();
                Assert.True(double.IsFinite(change));
                values[16 * i + k] = change;
                total += change;
                if (change == 0) continue;
                Meter cx = x + Meter.Create(0.5 * (k % 4) - 0.75);
                Meter cz = z + Meter.Create(0.5 * (k / 4) - 0.75);
                Assert.True(gpu.TrySampleBedDeltaMeters(cx, cz, out var point));
                Assert.Equal(change, point.Meters().ToDisplayDouble(), 8);
            }
            Assert.True(gpu.TrySampleMeanBedDeltaMeters(x, z, out var mean));
            Assert.InRange(Math.Abs(total / 16 - mean.Meters().ToDisplayDouble()), 0, 1e-6);
        }
        return values;
    }

    private void CheckClosedSedimentBudget(double[] changes)
    {
        double eroded = SolidArea * changes.Sum(v => Math.Max(0, -v));
        double deposited = SolidArea * changes.Sum(v => Math.Max(0, v));
        Assert.True(eroded > 0 && deposited > 0);
        Assert.InRange(Math.Abs(eroded - deposited), 0, eroded * 1e-5);
    }

    [Fact]
    public void AdvancingFlood_OnAPlanarBedMatchesSurveyedColumnsAcrossBothTileFaces()
    {
        // A 1:64 reach drops 1/32 m per parent. Its exact half-metre column
        // heights give an independent reference for the limited terrain slopes.
        const int row = 12, side = WatershedExperiment.Side;
        var reach = new WatershedExperiment((x, z) => z == row && x is >= 4 and <= 27
            ? WatershedExperiment.Bed(2800 - (x - 4) / 32.0, 0.15, d50: 0.002)
            : WatershedExperiment.Bed(2802));
        for (int x = 4; x < 13; x++)
            reach.Initial[row * side + x] = WatershedExperiment.Store(0.25);
        var patches = new Dictionary<int, RefinedBedPatch>();
        for (int x = 5; x <= 26; x++)
        {
            var columns = new BedDeparture[16];
            for (int k = 0; k < 16; k++)
                columns[k] = new BedDeparture(Meter.Create((1.5 - k % 4) / 128.0), Meter.Zero);
            patches.Add(row * side + x, new RefinedBedPatch(4, columns));
        }
        var surveyed = new UnifiedBasinStaticGrid(reach.Grid.Descriptor, reach.Grid.Cells, new RefinedBed(patches));
        using var gpu = new GpuWatershedCompute();
        (UnifiedCell2mDynamic[] Water, double[] Bed) Flood(UnifiedBasinStaticGrid grid)
        {
            gpu.LoadSubBasin(grid, reach.Initial);
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            var water = gpu.ReadBackFullDynamicState();
            reach.AssertWaterBalance(water);
            Assert.True(water[row * side + 26].SurfaceDepthMeters > Meter.Zero);
            return (water, ReadBed(gpu, grid));
        }
        var reference = Flood(surveyed);
        var actual = Flood(reach.Grid);
        CheckClosedSedimentBudget(actual.Bed);
        Assert.Equal(reference.Water, actual.Water);
        Assert.Equal(reference.Bed, actual.Bed);
    }

    [Fact]
    public void NarrowGroove_LeavesDryBanksIntactAndRetainsItsBedAfterDrainageAndReload()
    {
        const int row = 16, lowRow = 1, side = WatershedExperiment.Side;
        const double soil = 1;
        var e = new WatershedExperiment((x, z) => z == row && x is >= 3 and <= 28
            ? WatershedExperiment.Bed(2800 - 0.02 * (x - 3), soil, d50: 0.001)
            : WatershedExperiment.Bed(2802));
        var patches = new Dictionary<int, RefinedBedPatch>();
        for (int x = 3; x <= 28; x++)
        {
            int i = row * side + x;
            // A 50 cm groove runs along the second row. The mean bed is unchanged.
            // Both native resolutions meet on the tile boundary at x = 16.
            int n = x < 16 ? 4 : 8;
            var columns = new BedDeparture[n * n];
            for (int k = 0; k < columns.Length; k++)
                columns[k] = new BedDeparture(Meter.Create(k / n / (n / 4) == lowRow ? -0.6 : 0.2), Meter.Zero);
            patches.Add(i, new RefinedBedPatch(n, columns));
            e.Initial[i] = WatershedExperiment.Store(0.03);
        }
        var grid = new UnifiedBasinStaticGrid(e.Grid.Descriptor, e.Grid.Cells, new RefinedBed(patches));
        var weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(grid, e.Initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        var wet = gpu.ReadBackFullDynamicState();
        e.AssertWaterBalance(wet);
        var before = ReadBed(gpu, grid);
        CheckClosedSedimentBudget(before);
        double downstream = 0;
        for (int i = 0; i < before.Length; i++)
        {
            int parent = i / 16;
            if (!patches.ContainsKey(parent) || i % 16 / 4 != lowRow)
                Assert.Equal(0d, before[i]);
            else
            {
                Assert.True(before[i] >= -soil - 1e-6);
                if (parent % side >= 16) downstream += before[i] * SolidArea;
            }
        }
        Assert.True(downstream > 0, $"Net cross-tile transfer {downstream:R} m³.");

        // Withdraw only the standing water. Let routing retire the wet slots,
        // then inspect the permanent terrain independently of those slots.
        Meter X(int i) => grid.Descriptor.CellCenterWorldXMeters(i % side);
        Meter Z(int i) => grid.Descriptor.CellCenterWorldZMeters(i / side);
        foreach (int i in patches.Keys)
            Assert.True(gpu.ApplyWaterDepth2m(X(i), Z(i), -wet[i].SurfaceDepthMeters, null, Fraction.One));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        gpu.PublishResidentHydrology();
        var h = new Meter[16];
        foreach (int i in patches.Keys)
            Assert.False(gpu.TryReadWetDepths(X(i), Z(i), h));
        Assert.Equal(before, ReadBed(gpu, grid));

        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            Assert.True(gpu.SaveToDiskCache(path, Seed, 170, 12, weather.Override, cachedWorldTimeSec: 120));
            using var restored = new GpuWatershedCompute { ExerciseMappedPublication=true, ExerciseSparseStorage=true };
            int index = row * side + 16;
            Assert.True(restored.TryLoadFromDiskCache(path, Seed, 170, 12, weather.Override, X(index), Z(index),
                out _, out double elapsed));
            Assert.Equal(120d, elapsed);
            restored.PublishResidentHydrology();
            Assert.Equal(before, ReadBed(restored, grid));
            foreach (int i in patches.Keys)
                Assert.False(restored.TryReadWetDepths(X(i), Z(i), h));

            // Fill just to the geological groove floor. Only the volume
            // opened by actual scour should receive water.
            int deepest = Array.IndexOf(before, before.Min()) / 16;
            double target = (float)grid.Cells[deepest].ElevAslMeters.Meters().ToDisplayDouble() + (double)(-0.6f);
            Assert.True(restored.ApplyWaterDepth2m(X(deepest), Z(deepest), Meter.Zero, Meter.Create(target), Fraction.One));
            double added = restored.ReadBackFullDynamicState()[deepest].SurfaceDepthMeters.Meters().ToDisplayDouble();
            double expected = Enumerable.Range(4,4).Sum(k => Math.Max(0,-before[16*deepest+k])) / 16;
            Assert.True(expected > 0);
            Assert.InRange(Math.Abs(added-expected),0,1e-8);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
    }

    [Fact]
    public void IsolatedPools_TheSameWaterLeavesTheSurfaceAndEntersThePores()
    {
        const int side = WatershedExperiment.Side;
        // Four rock-walled pools have no lateral pathways. The starting soil
        // water depths are exactly representable. All have 5 mm pore space.
        double[] stores = [0.125, 0.25, 0.5, 1];
        var basin = new WatershedExperiment((x, z) => z == 12 && x % 8 == 4
            ? WatershedExperiment.Bed(2800, (stores[x / 8] + 0.005) / UnifiedWatershedConstants.ThetaE.ToDisplayDouble())
            : WatershedExperiment.Bed(2802));
        int Index(int j) => 12 * side + j * 8 + 4;
        for (int j = 0; j < stores.Length; j++)
            basin.Initial[Index(j)] = WatershedExperiment.Store(depth: 0.015625, soil: stores[j]);
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(3, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
        var worstResidual = 0d;
        for (int j = 0; j < stores.Length; j++)
        {
            var c = end[Index(j)];
            double infiltrated = c.CumInfilMeters.Meters().ToDisplayDouble();
            double leftSurface = (basin.Initial[Index(j)].SurfaceDepthMeters - c.SurfaceDepthMeters).Meters().ToDisplayDouble();
            double reachedPores = (c.SoilWaterMeters + c.LossAccumMeters).Meters().ToDisplayDouble() - stores[j];
            Assert.True(infiltrated > 0 && leftSurface > 0 && reachedPores > 0);
            worstResidual = Math.Max(worstResidual, Math.Max(Math.Abs(infiltrated - leftSurface),
                Math.Abs(infiltrated - reachedPores)));
        }
        basin.AssertWaterBalance(end);
        // Check each ledger separately so opposite rounding errors cannot cancel.
        Assert.InRange(worstResidual, 0, 1e-6);
    }
}
