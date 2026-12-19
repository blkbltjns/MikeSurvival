using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedBoundaryAndRoutingTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(0, -1)]
    public void Outfall_OnlyDrainsTheWetFace(int sx, int sz)
    {
        using var gpu = new GpuWatershedCompute();
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        BedDeparture[] departure = Enumerable.Range(0, 16)
            .Select(k => new BedDeparture(
                Meter.Create(sx * (k % 4 - 1.5) + sz * (k / 4 - 1.5) > 0 ? 0.25 : -0.25),
                Meter.Zero))
            .ToArray();
        var bed = new RefinedBed(new Dictionary<int, RefinedBedPatch> { [0] = new(4, departure) });

        foreach (int direction in new[] { 1, -1 })
        {
            UnifiedSubBasinDescriptor basin = WatershedExperiment.CreateBoxDescriptor(
                id: UnifiedSubBasinId.FromPourPoint(0, 1),
                originXMeters: Meter.Zero,
                originZMeters: Meter.Zero,
                gridWidth: 1,
                gridHeight: 1,
                minElevAslMeters: Meter.Create(2800),
                maxElevAslMeters: Meter.Create(2800),
                pourPointElevAslMeters: Meter.Create(2800),
                outletFaces: [new UnifiedOutletFace(0, direction * sx, direction * sz, null, Meter.Zero)]);
            gpu.LoadSubBasin(
                new UnifiedBasinStaticGrid(basin, [WatershedExperiment.Rock(2800)], bed),
                [WatershedExperiment.Store(surfaceDepthMeters: 0.1)]);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);

            UnifiedCell2mDynamic end = Assert.Single(gpu.ReadBackFullDynamicState());
            double remaining = end.SurfaceDepthMeters.Meters().ToDisplayDouble();
            Assert.Equal(0.1, remaining + end.LossAccumMeters.Meters().ToDisplayDouble(), 6);
            if (direction == 1)
                Assert.Equal(0.1, remaining, 6);
            else
                Assert.InRange(remaining, 0, 0.01);
        }
    }

    [Fact]
    public void LevelBed_OnlyAHeadDifferenceDrivesExchangeAcrossTileBoundary()
    {
        const int width = 32;
        const int count = width * 16;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 0),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: 16,
            minElevAslMeters: Meter.Create(2800),
            maxElevAslMeters: Meter.Create(2802),
            pourPointElevAslMeters: Meter.Create(2802),
            pourPointCellX: width - 1,
            pourPointCellZ: 8);
        UnifiedCell2mStatic[] cells = Enumerable.Repeat(WatershedExperiment.Rock(2802), count).ToArray();
        for (int i = 4; i < 28; ++i)
            cells[8 * width + i] = WatershedExperiment.Rock(2800);
        var grid = new UnifiedBasinStaticGrid(descriptor, cells);
        using var gpu = new GpuWatershedCompute();
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();

        foreach (bool gradient in new[] { false, true })
        {
            var initial = new UnifiedCell2mDynamic[count];
            for (int i = 4; i < 28; ++i)
            {
                initial[8 * width + i] = WatershedExperiment.Store(
                    surfaceDepthMeters: gradient ? (i < 16 ? 0.09375 : 0.03125) : 0.0625);
            }

            gpu.LoadSubBasin(grid, initial);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
            double Volume(int x) => end.Skip(8 * width + x)
                .Take(12)
                .Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble()) * 4;
            Assert.InRange(Math.Abs(Volume(4) + Volume(16) - 6), 0, 1e-5);
            if (gradient)
            {
                Assert.True(Volume(16) > 1.5);
            }
            else
            {
                Assert.Equal(3, Volume(16), 6);
                Assert.All(end, cell => Assert.Equal(UnitDischargeM2PerSec.Zero, cell.QxM2PerSec));
            }
        }
    }

    [Fact]
    public void WinterStorm_DepositsSameSnowAtGaugeInTwoDifferentBasinBoxes()
    {
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon(RockiesWeatherOverride.WinterSnowstorm);
        using var gpu = new GpuWatershedCompute();

        double Gauge(int n, int offset)
        {
            UnifiedSubBasinDescriptor basin = WatershedExperiment.CreateBoxDescriptor(
                id: UnifiedSubBasinId.FromPourPoint(n, 0),
                originXMeters: Meter.Create(-offset * 2),
                originZMeters: Meter.Zero,
                gridWidth: n,
                gridHeight: n,
                minElevAslMeters: Meter.Create(3000),
                maxElevAslMeters: Meter.Create(3600),
                pourPointElevAslMeters: Meter.Create(3000),
                pourPointCellX: n - 1,
                pourPointCellZ: 8);
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(
                basin,
                Enumerable.Repeat(WatershedExperiment.Rock(3600), n * n).ToArray()));
            gpu.AdvanceCanonicalMinutes(5, weather, WorldTimeSeconds.Zero);
            return gpu.ReadBackFullDynamicState()[n * 8 + offset]
                .SnowWaterEquivalentMeters.Meters().ToDisplayDouble();
        }

        double snow = Gauge(16, 0);
        Assert.True(snow > 0);
        Assert.Equal(snow, Gauge(32, 8), 9);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RoutedPulse_TraversesNoncontiguousPagesWithTheSameHeadAndMomentum(bool south, bool sediment)
    {
        const int size = 64;
        const int n = 3 * StageBL3Container.CellCount;
        // Reversed storage order and a missing corner. The page boundary is
        // neither a tile boundary nor a change in physical bed or material.
        int Along(int a) => south ? size * a + 12 : size * 12 + a;
        int outlet = Along(53);
        int px = outlet % size / StageBL3Container.SideL0;
        int pz = outlet / size / StageBL3Container.SideL0;
        UnifiedSubBasinDescriptor desc = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(px, pz),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: size,
            gridHeight: size,
            minElevAslMeters: Meter.Create(2800),
            maxElevAslMeters: Meter.Create(2802),
            pourPointElevAslMeters: Meter.Create(2802),
            pourPointCellX: outlet % size,
            pourPointCellZ: outlet / size,
            inBasinCellCount: n,
            l3Extent: new UnifiedSubBasinL3Extent(
                MinL3Ix: 0,
                MaxL3Ix: 1,
                MinL3Iz: 0,
                MaxL3Iz: 1,
                OriginL3Ix: 0,
                OriginL3Iz: 0,
                PourPointL3Ix: px,
                PourPointL3Iz: pz,
                InteriorL3Cells: [(0, 1), (1, 0), (0, 0)]));

        var cells = new UnifiedCell2mStatic[size * size];
        var initial = new UnifiedCell2mDynamic[size * size];
        for (int x = 0; x < 54; x++)
        {
            for (int z = 0; z < 54; z++)
            {
                if (x < StageBL3Container.SideL0 || z < StageBL3Container.SideL0)
                    cells[z * size + x] = WatershedExperiment.Rock(2802);
            }
        }
        for (int a = 12; a < 42; a++)
        {
            cells[Along(a)] = sediment
                ? WatershedExperiment.Bed(2800 + (41 - a) * 0.02, regolithDepthMeters: 0.15, d50Meters: 0.0021)
                : WatershedExperiment.Rock(2800);
            if (a < 27)
                initial[Along(a)] = WatershedExperiment.Store(surfaceDepthMeters: 0.125);
        }

        var dense = new UnifiedBasinStaticGrid(desc, cells);
        var packed = new UnifiedBasinStaticGrid(desc, RefinedBed.Empty, (g, i) => cells[g.Logical(i)]);
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();

        Meter[] SedimentProfile()
        {
            gpu.PublishResidentHydrology();
            var change = new Meter[30 * 16];
            for (int a = 12; a < 42; a++)
            {
                Assert.True(gpu.TryReadBedChanges(
                    desc.CellCenterWorldXMeters(Along(a) % size),
                    desc.CellCenterWorldZMeters(Along(a) / size),
                    change.AsSpan((a - 12) * 16, 16)));
            }
            return change;
        }

        gpu.LoadSubBasin(dense, initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        if (sediment)
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        UnifiedCell2mDynamic[] reference = gpu.ReadBackFullDynamicState();
        Meter[] bed = SedimentProfile();

        gpu.LoadSubBasin(packed, Enumerable.Range(0, n).Select(i => initial[packed.Logical(i)]).ToArray());
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        if (sediment)
        {
            using var cache = new TempCacheFile();
            Assert.True(gpu.SaveToDiskCache(cache.Path, 42, 274, 8, weather.Override, 60));
            gpu.DiscardRoutingStates();
            Assert.True(gpu.TryLoadFromDiskCache(
                cache.Path,
                42,
                274,
                8,
                weather.Override,
                Meter.Create(25),
                Meter.Create(25),
                out UnifiedSubBasinDescriptor? loaded,
                out double seconds));
            Assert.Equal(60, seconds);
            Assert.Equal(desc.Id, loaded!.Id);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(seconds));
        }

        UnifiedCell2mDynamic[] result = gpu.ReadBackFullDynamicState();
        double volume = WatershedExperiment.AccountedWaterM3(result);
        Assert.InRange(Math.Abs(volume - 7.5), 0, 2e-5);
        if (sediment)
        {
            Meter[] change = SedimentProfile();
            Assert.Equal(bed, change);
            Assert.Contains(change.Take(15 * 16), dz => dz < Meter.Zero);
            Assert.Contains(change.Skip(15 * 16), dz => dz > Meter.Zero);
            Assert.InRange(Math.Abs(change.Sum(dz => dz.Meters().ToDisplayDouble()) * 0.25), 0, 1e-5);
        }
        else
        {
            Assert.True(result[packed.Pack(Along(30))].SurfaceDepthMeters > Meter.Zero);
        }

        for (int i = 0; i < n; i++)
        {
            UnifiedCell2mDynamic expected = reference[packed.Logical(i)];
            Assert.Equal(expected.SurfaceDepthMeters, result[i].SurfaceDepthMeters);
            Assert.Equal(expected.SoilWaterMeters, result[i].SoilWaterMeters);
            Assert.Equal(expected.QxM2PerSec, result[i].QxM2PerSec);
            Assert.Equal(expected.QzM2PerSec, result[i].QzM2PerSec);
        }
    }

    [Theory]
    [InlineData(0.2, 0.0)]
    [InlineData(0.2, 0.0005)]
    [InlineData(0.02, 0.0)]
    public void SoilLens_FeedsAnUnmarkedDownslopeRillAcrossTileBoundary(double lensMeters, double toeMeters)
    {
        // A planar 1:4 rock slope. Neither rill alignment, discharge nor any
        // open water is supplied. The only available water is in a soil lens.
        const int width = 32;
        const int height = 16;
        const int count = width * height;
        const int lens = 8 * width + 15;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 0),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2840),
            maxElevAslMeters: Meter.Create(2856),
            pourPointElevAslMeters: Meter.Create(2840),
            pourPointCellX: width - 1,
            pourPointCellZ: 8);
        UnifiedCell2mStatic[] cells = Enumerable.Range(0, count)
            .Select(i => WatershedExperiment.Rock(2856 - (i % width) * 0.5))
            .ToArray();
        cells[lens] = WatershedExperiment.Bed(
            cells[lens].ElevAslMeters.Meters().ToDisplayDouble(),
            regolithDepthMeters: lensMeters,
            d50Meters: 0.0021);
        cells[lens + 1] = WatershedExperiment.Bed(
            cells[lens + 1].ElevAslMeters.Meters().ToDisplayDouble(),
            regolithDepthMeters: toeMeters,
            d50Meters: 0.0021);
        var grid = new UnifiedBasinStaticGrid(descriptor, cells);
        // Morning clear-warm conditions keep evaporative demand modest so the thin soil-lens
        // seepage signal is cleanly isolated from midday ET depletion.
        var weather = new RockiesWeatherModel(
            startDayOfYear: RockiesWeatherModel.DefaultStartDayOfYear,
            startHourOfDay: RockiesWeatherModel.DefaultStartHourOfDay)
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };
        using var gpu = new GpuWatershedCompute();
        double manningN = UnifiedWatershedConstants.ManningN.N().ToDisplayDouble();

        foreach (bool saturated in new[] { false, true })
        {
            var initial = new UnifiedCell2mDynamic[count];
            Fraction moisture = saturated
                ? UnifiedWatershedConstants.ThetaEFrac
                : UnifiedWatershedConstants.ThetaWpFrac;
            Meter stored = Meter.Create(lensMeters) * moisture;
            initial[lens] = WatershedExperiment.Store(soilWaterMeters: stored.Meters().ToDisplayDouble());
            gpu.LoadSubBasin(grid, initial);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            UnifiedCell2mDynamic[] early = gpu.ReadBackFullDynamicState();

            // The whole first-minute supply from a 2 cm lens is less
            // than a micrometre of equivalent depth on its receiver.
            double unitFlux = lensMeters * lensMeters / (2 * 3600 * 2);
            if (toeMeters == 0 && saturated)
            {
                // Leading-order free seepage, integrated over the 2 m face.
                // Storage falls by less than 0.3% over this first minute.
                double supply = unitFlux * 2 * 60;
                double released = 4 * early.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble());
                Assert.InRange(released, 0.99 * supply, 1.01 * supply);
            }

            int elapsedMinutes = 1;
            int breakthroughMinutes = 0;
            if (toeMeters > 0 && saturated)
            {
                // The fresh toe has empty pores. Over the first few minutes
                // the 0.2 m lens head falls by less than 1%. For the initial
                // head integrate Darcy flow through the contact and exposed
                // aperture. At 1 m/h, dx=2 m this is depth per minute.
                double head = 0.5 + toeMeters;
                double exposed = lensMeters - toeMeters;
                double input = (head * toeMeters + 0.5 * exposed * exposed) / (4 * 60);
                double capacity = toeMeters * UnifiedWatershedConstants.ThetaEFrac.ToDisplayDouble();
                Assert.InRange(early[lens + 1].SoilWaterMeters.Meters().ToDisplayDouble() / input, 0.99, 1.01);
                Assert.All(early, cell => Assert.Equal(0d, cell.SurfaceDepthMeters.Meters().ToDisplayDouble()));
                int breakthrough = (int)Math.Ceiling(capacity / input);
                gpu.AdvanceCanonicalMinutes(breakthrough - 1, weather, WorldTimeSeconds.Seconds(60));
                UnifiedCell2mDynamic[] filled = gpu.ReadBackFullDynamicState();
                double released = filled.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble());
                // Account for the decrease in lens discharge as its head
                // falls. Compare total transferred depth, including storage.
                Assert.InRange(filled[lens + 1].SoilWaterMeters.Meters().ToDisplayDouble() / capacity, 0.9999, 1.0001);
                Assert.InRange((released + capacity) / (breakthrough * input), 0.99, 1.01);
                Assert.True(filled[lens + 2].SurfaceDepthMeters.Meters() > Fraction.Zero);
                elapsedMinutes = breakthrough;
                breakthroughMinutes = breakthrough;
            }
            else
            {
                Assert.Equal(saturated, early[lens + 2].SurfaceDepthMeters.Meters() > Fraction.Zero);
            }

            if (elapsedMinutes < 8)
            {
                gpu.AdvanceCanonicalMinutes(8 - elapsedMinutes, weather, WorldTimeSeconds.Seconds(60 * elapsedMinutes));
                elapsedMinutes = 8;
            }
            UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
            // Every loss, including vapor and terminal export, is in the ledger.
            double accounted = WatershedExperiment.AccountedWaterM3(end);
            Assert.InRange(Math.Abs(accounted - stored.Meters().ToDisplayDouble() * 4), 0, 2e-6);

            double open = end.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble()) * 4;
            if (saturated)
            {
                Assert.InRange(open, 1e-5, 0.1);
                Assert.True(end[lens].SoilWaterMeters < stored);
                // Internal Manning travel time on the 1:4 slope, not
                // experimental evidence for continuous micron-scale flow.
                // Allow one extra 2 m parent cell length for upwind front equilibration across lens+3.
                double normalDepth = Math.Pow(manningN * unitFlux / Math.Sqrt(0.25), 3.0 / 5.0);
                int arrivalMinutes = breakthroughMinutes + (int)Math.Ceiling(8 * normalDepth / unitFlux / 60);
                if (arrivalMinutes > elapsedMinutes)
                {
                    gpu.AdvanceCanonicalMinutes(
                        arrivalMinutes - elapsedMinutes,
                        weather,
                        WorldTimeSeconds.Seconds(60 * elapsedMinutes));
                    end = gpu.ReadBackFullDynamicState();
                    Assert.InRange(
                        Math.Abs(WatershedExperiment.AccountedWaterM3(end) - 4 * stored.Meters().ToDisplayDouble()),
                        0,
                        2e-6);
                }
                Assert.InRange(end[lens + 3].QxM2PerSec.M2PerSec().ToDisplayDouble() / unitFlux, 0.67, 1.33);
                Assert.InRange(end[lens + 3].SurfaceDepthMeters.Meters().ToDisplayDouble() / normalDepth, 0.67, 1.33);
                Assert.True(end[lens + 3].QxM2PerSec > UnitDischargeM2PerSec.Zero);
                Assert.True(end[lens + 3].SurfaceDepthMeters > Meter.Zero);
            }
            else
            {
                Assert.Equal(0, open);
            }
        }
    }

    [Fact]
    public void DrySpillway_DrainsIdenticallyAcrossShiftedGroupsAndOddHydraulicBatches()
    {
        // The last of 241 hydraulic steps in each exchange must publish the
        // correct water bank. Padding moves the group seams by one parent
        // while all 16 channel cells retain their physical coordinates.
        UnifiedCell2mDynamic[] Drain(int padding, bool sparse)
        {
            int width = 19 + padding;
            int height = 7 + padding;
            int row = 3 + padding;
            int count = width * height;
            int start = row * width + 3 + padding;
            Meter origin = Meter.Create(-2 * padding);
            UnifiedSubBasinDescriptor basin = WatershedExperiment.CreateBoxDescriptor(
                id: UnifiedSubBasinId.FromPourPoint(0, 0),
                originXMeters: origin,
                originZMeters: origin,
                gridWidth: width,
                gridHeight: height,
                minElevAslMeters: Meter.Create(2800),
                maxElevAslMeters: Meter.Create(2804),
                pourPointElevAslMeters: Meter.Create(2800),
                pourPointCellX: width - 1,
                pourPointCellZ: row,
                outletFaces: [new UnifiedOutletFace(row * width + width - 1, 1, 0, null, Meter.Zero)]);
            UnifiedCell2mStatic[] cells = Enumerable.Repeat(WatershedExperiment.Rock(2804), count).ToArray();
            var initial = new UnifiedCell2mDynamic[count];
            for (int x = 0; x < 16; x++)
            {
                cells[start + x] = WatershedExperiment.Rock(2800 + (15 - x) / 16.0);
                if (x < 10)
                    initial[start + x] = WatershedExperiment.Store(surfaceDepthMeters: 0.25);
            }

            using var gpu = new GpuWatershedCompute { ExerciseSparseStorage = sparse };
            gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin, cells), initial);
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero, 964);
            UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
            Assert.True(end[start + 15].LossAccumMeters > Meter.Zero);
            Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(end) - 10), 0, 1e-4);
            return end[start..(start + 16)];
        }

        Assert.Equal(Drain(0, false), Drain(1, true));
    }

    [Fact]
    public void FloodRelease_PreservesOutletVolumeAcrossHighFlowAndPartialBatches()
    {
        // A 128 m spillway drains a 2 m deep impoundment. The first minute alone
        // exports more than 4,294 cubic metres, followed by a long recession.
        const int width = 64;
        const int height = 16;
        const int minutes = 31;
        UnifiedOutletFace[] spillwayFaces = Enumerable.Range((height - 1) * width, width)
            .Select(cell => new UnifiedOutletFace(cell, 0, 1, Meter.Create(2846), WorldGrid.L0Meters))
            .ToArray();
        UnifiedSubBasinDescriptor basin = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 1),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2847),
            maxElevAslMeters: Meter.Create(2847),
            pourPointElevAslMeters: Meter.Create(2847),
            pourPointCellX: width / 2,
            pourPointCellZ: height - 1,
            outletFaces: spillwayFaces);
        var grid = new UnifiedBasinStaticGrid(
            basin,
            Enumerable.Repeat(WatershedExperiment.Rock(2847), width * height).ToArray());
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(
            grid,
            Enumerable.Repeat(WatershedExperiment.Store(surfaceDepthMeters: 2), width * height).ToArray());
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();

        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        double first = gpu.ReadBackFullDynamicState()
            .Sum(c => c.LossAccumMeters.Meters().ToDisplayDouble()) * 4;
        // Exceeding 2^32 microliters (uint.MaxValue * 1e-6 m^3 = 4,294.97 m^3) proves the GPU outlet
        // volume accumulator does not overflow 32-bit fixed-point counters during extreme spillway discharges.
        Assert.True(first > uint.MaxValue * 1e-6, $"First minute exported {first} cubic metres.");

        gpu.AdvanceCanonicalMinutes(minutes, weather, WorldTimeSeconds.Seconds(60));
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        double exported = end.Sum(c => c.LossAccumMeters.Meters().ToDisplayDouble()) * 4;
        double stored = end.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble()) * 4;
        Assert.True(exported > first);
        Assert.InRange(Math.Abs(exported + stored - width * height * 8), 0, 0.5);
    }
}
