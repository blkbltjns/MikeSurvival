using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedDispatchTests
{
    private static readonly (long X, long Z)[] CandidateSectors =
    [
        (0, 1), (0, 0), (1, 0), (-1, 0), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1)
    ];

    private static UnifiedBasinStaticGrid CreateClosedLake(int index, int width, double regolithDepthMeters = 0)
    {
        int cells = width * width;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(index, 1),
            originXMeters: Meter.Create(50 * index),
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: width,
            minElevAslMeters: Meter.Create(2800),
            maxElevAslMeters: Meter.Create(2803),
            pourPointElevAslMeters: Meter.Create(2803));
        UnifiedCell2mStatic[] bed = Enumerable.Repeat(
            WatershedExperiment.Bed(2800, regolithDepthMeters: regolithDepthMeters), cells).ToArray();
        bed[0] = WatershedExperiment.Bed(2803);
        return new UnifiedBasinStaticGrid(descriptor, bed);
    }

    private static (UnifiedSubBasinDescriptor Source, long SectorX, long SectorZ, (long Ix, long Iz) External)
        FindExitBasinWithExternalContributor(StageBCoverageManager stage)
    {
        foreach ((long sx, long sz) in CandidateSectors)
        {
            long baseIx = WorldGrid.FirstDescendantCoord(sx, WorldGrid.LevelsL7ToL3);
            long baseIz = WorldGrid.FirstDescendantCoord(sz, WorldGrid.LevelsL7ToL3);
            UnifiedWatershedPartitionResult survey = stage.GetCanonicalSurvey(baseIx, baseIz);
            foreach (UnifiedSubBasinDescriptor candidate in survey.SubBasins.OrderBy(b => b.InteriorL3Cells.Length))
            {
                if (candidate.InteriorL3Cells.Length is < 2 or > 80)
                    continue;
                if (candidate.OutletFaces.Count != 1
                    || Math.Abs(candidate.OutletStepX) + Math.Abs(candidate.OutletStepZ) != 1
                    || !candidate.OutletSillAslMeters.HasValue)
                    continue;

                (long Ix, long Iz) receiverL3 = (
                    candidate.PourPointL3Ix + candidate.OutletStepX,
                    candidate.PourPointL3Iz + candidate.OutletStepZ);
                if (candidate.InteriorL3Cells.Contains(receiverL3))
                    continue;

                foreach ((long ix, long iz) in candidate.InteriorL3Cells)
                {
                    if (WorldGrid.ParentCoord(ix, WorldGrid.LevelsL7ToL3) != sx
                        || WorldGrid.ParentCoord(iz, WorldGrid.LevelsL7ToL3) != sz)
                    {
                        UnifiedSubBasinDescriptor source = survey.WatershedAt(
                            candidate.PourPointL3Ix, candidate.PourPointL3Iz);
                        return (source, sx, sz, (ix, iz));
                    }
                }
            }
        }

        throw new InvalidOperationException("No compact canonical L7 exit basin with an external contributor was found.");
    }

    private static (UnifiedSubBasinDescriptor First, UnifiedSubBasinDescriptor Second)
        FindAdjacentSinglePageExits(StageBCoverageManager stage)
    {
        foreach ((long sx, long sz) in CandidateSectors)
        {
            long baseIx = WorldGrid.FirstDescendantCoord(sx, WorldGrid.LevelsL7ToL3);
            long baseIz = WorldGrid.FirstDescendantCoord(sz, WorldGrid.LevelsL7ToL3);
            UnifiedWatershedPartitionResult survey = stage.GetCanonicalSurvey(baseIx, baseIz);
            var singlePages = new Dictionary<(long Ix, long Iz), UnifiedSubBasinDescriptor>();
            foreach (UnifiedSubBasinDescriptor basin in survey.SubBasins)
            {
                if (basin.InteriorL3Cells.Length == 1)
                    singlePages[basin.InteriorL3Cells[0]] = basin;
            }

            foreach (KeyValuePair<(long Ix, long Iz), UnifiedSubBasinDescriptor> pair in singlePages)
            {
                (long ix, long iz) = pair.Key;
                if (singlePages.TryGetValue((ix + 1, iz), out UnifiedSubBasinDescriptor? east))
                    return (pair.Value, east);
                if (singlePages.TryGetValue((ix, iz + 1), out UnifiedSubBasinDescriptor? south))
                    return (pair.Value, south);
            }
        }

        throw new InvalidOperationException("No pair of adjacent single-page canonical L7 exit basins was found.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveTick_RoutesOnlyPrimaryAndReplaysDeferredWeatherAndEditsOnEntry(bool page)
    {
        UnifiedBasinStaticGrid primary = CreateClosedLake(index: 0, width: 16, regolithDepthMeters: 1);
        UnifiedBasinStaticGrid other = CreateClosedLake(index: 1, width: 16, regolithDepthMeters: 1);
        UnifiedSubBasinId a = primary.Descriptor.Id;
        UnifiedSubBasinId b = other.Descriptor.Id;
        Meter x = other.Descriptor.CellCenterWorldXMeters(7);
        Meter z = other.Descriptor.CellCenterWorldZMeters(7);
        var storm = new RockiesWeatherModel(
            20260412,
            startDayOfYear: Fraction.Of(200),
            startHourOfDay: HourOfDay.Hours(15))
        {
            Override = RockiesWeatherOverride.SummerMonsoonStorm,
        };
        RockiesWeatherModel calm = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute { ExerciseMappedPublication = page };

        bool AddWater() => gpu.ApplyWaterDepth2m(x, z, Meter.Create(0.24), null, Fraction.One);

        Task TickAsync(long minute, RockiesWeatherModel forcing) => WatershedExperiment.RunCoalescedLiveTickAsync(
            gpu,
            new GpuWatershedCompute.CoalescedLiveRequest { StartMinuteForTick = minute, DeltaMinutes = 1 },
            request => gpu.ExecuteAsyncLiveTickAndPack(
                40,
                15,
                1,
                request.DeltaMinutes,
                forcing,
                WorldTimeSeconds.Seconds(60 * request.StartMinuteForTick),
                true,
                true));

        gpu.LoadSubBasin(other);
        Assert.True(AddWater());
        gpu.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Zero);
        gpu.AdvanceCanonicalMinutes(2, calm, WorldTimeSeconds.Seconds(60));
        UnifiedCell2mDynamic[] continuous = gpu.ReadBackFullDynamicState();
        Assert.True(WatershedExperiment.AccountedWaterM3(continuous) > 0.96);

        gpu.LoadSubBasin(primary);
        gpu.LoadAdditionalSubBasin(other);
        Assert.True(AddWater());
        if (page)
            gpu.TrimResidentBasins([a, b], 10, 10, 0);

        var routed = new List<UnifiedSubBasinId>();
        gpu.RoutingBatchCompleted += (id, _, _) => routed.Add(id);
        await TickAsync(0, storm);
        await TickAsync(1, calm);

        Assert.Equal([a, a], routed);
        Assert.Equal(2, gpu.GetCanonicalMinute(a));
        Assert.Equal(0, gpu.GetCanonicalMinute(b));
        Assert.Equal(!page, gpu.HasResidentSubBasin(b));
        Assert.False(gpu.ApplyWaterDepth2m(x, z, Meter.Create(1), null, Fraction.One));
        Assert.False(gpu.TrySampleSurfaceStageAt(x, z, out _));
        Assert.True(gpu.TryConsumeLatestLiveClipmap(out GpuWatershedCompute.LiveClipmapSnapshot? clip));
        Assert.Equal(1, clip!.CompositedBasinCount);

        gpu.PreparePrimarySwitch(b);
        Assert.False(gpu.HasResidentSubBasin(a));
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(b));
        Assert.Throws<InvalidOperationException>(() =>
            gpu.AdvanceCanonicalMinutes(1, calm, WorldTimeSeconds.Seconds(60), basinId: b));
        gpu.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Zero, basinId: b);
        Assert.False(gpu.ApplyWaterDepth2m(x, z, Meter.Create(1), null, Fraction.One));
        Assert.False(gpu.ApplyObstacleHeight2m(x, z, Meter.Create(0.5)));
        gpu.AdvanceCanonicalMinutes(1, calm, WorldTimeSeconds.Seconds(60), basinId: b);
        await TickAsync(2, calm);

        Assert.Equal(2, gpu.GetCanonicalMinute(a));
        Assert.Equal(3, gpu.GetCanonicalMinute(b));
        Assert.Equal(continuous, gpu.ReadBackFullDynamicState());
        Assert.True(AddWater());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InundatedLake_PreservesEveryHalfMeterDepthAndMovingWaveAcrossSnapshotAndReload(bool sparse)
    {
        // More than 32,768 inundated parents. A transient wave in a closed
        // lake crosses the packed storage blocks in arbitrary allocation order.
        const int width = 256;
        const int height = 144;
        const int cells = width * height;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 1),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2800),
            maxElevAslMeters: Meter.Create(2804),
            pourPointElevAslMeters: Meter.Create(2804));
        UnifiedCell2mStatic[] rock = Enumerable.Repeat(WatershedExperiment.Bed(2800), cells).ToArray();
        rock[0] = WatershedExperiment.Bed(2804);
        UnifiedCell2mDynamic[] initial = Enumerable.Repeat(
            WatershedExperiment.Store(surfaceDepthMeters: 0.25), cells).ToArray();
        initial[0] = UnifiedCell2mDynamic.Dry;
        initial[width * 72 + 190] = WatershedExperiment.Store(surfaceDepthMeters: 0.45);
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute
        {
            ExerciseSparseStorage = sparse,
            ExerciseMappedPublication = sparse,
        };

        Meter[] ReadLake()
        {
            gpu.PublishResidentHydrology();
            var depths = new Meter[16 * cells];
            for (int i = 1; i < cells; i++)
            {
                Assert.True(gpu.TryReadWetDepths(
                    descriptor.CellCenterWorldXMeters(i % width),
                    descriptor.CellCenterWorldZMeters(i / width),
                    depths.AsSpan(16 * i, 16)));
            }
            return depths;
        }

        using var cache = new TempCacheFile();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, rock), initial);
        int before = gpu.CommittedSurfaceCells;
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        if (sparse && gpu.SupportsSparseStorage)
            Assert.True(gpu.CommittedSurfaceCells > before);

        Meter[] depths = ReadLake();
        UnifiedCell2mDynamic[] first = gpu.ReadBackFullDynamicState();
        Assert.NotEqual(first[72 * width + 190].SurfaceDepthMeters, initial[72 * width + 190].SurfaceDepthMeters);
        Assert.InRange(
            Math.Abs(WatershedExperiment.AccountedWaterM3(initial) - WatershedExperiment.AccountedWaterM3(first)),
            0,
            4 * cells * (MathF.BitIncrement(0.45f) - 0.45f));
        Assert.True(gpu.SaveToDiskCache(cache.Path, 20260412, 170, 12, weather.Override, 60));

        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        UnifiedCell2mDynamic[] continuous = gpu.ReadBackFullDynamicState();
        Assert.True(gpu.TryLoadFromDiskCache(
            cache.Path,
            20260412,
            170,
            12,
            weather.Override,
            Meter.Create(382),
            Meter.Create(144),
            out _,
            out double elapsed));
        Assert.True(depths.AsSpan().SequenceEqual(ReadLake()));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(elapsed));
        Assert.Equal(continuous, gpu.ReadBackFullDynamicState());
    }

    [Fact]
    public async Task PagedLake_WithdrawalsPreservePreviousReadersAndSurviveEviction()
    {
        // Declare latches before gpu so the observer always finishes before gpu.Dispose() runs.
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var gpu = new GpuWatershedCompute { ExerciseMappedPublication = true };

        const int width = 32;
        const int cells = width * width;
        UnifiedBasinStaticGrid Lake(int number)
        {
            UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
                id: UnifiedSubBasinId.FromPourPoint(number, 1),
                originXMeters: Meter.Create(100 * number),
                originZMeters: Meter.Zero,
                gridWidth: width,
                gridHeight: width,
                minElevAslMeters: Meter.Create(2800),
                maxElevAslMeters: Meter.Create(2803),
                pourPointElevAslMeters: Meter.Create(2803));
            UnifiedCell2mStatic[] bed = Enumerable.Repeat(WatershedExperiment.Bed(2800), cells).ToArray();
            bed[0] = WatershedExperiment.Bed(2803);
            return new UnifiedBasinStaticGrid(descriptor, bed);
        }

        UnifiedBasinStaticGrid a = Lake(1);
        UnifiedBasinStaticGrid b = Lake(2);
        UnifiedCell2mDynamic[] initial = Enumerable.Repeat(
            WatershedExperiment.Store(surfaceDepthMeters: 0.25), cells).ToArray();
        initial[0] = UnifiedCell2mDynamic.Dry;
        gpu.LoadSubBasin(a, initial);
        gpu.LoadAdditionalSubBasin(b, initial);
        gpu.AdvanceAllResidentCanonicalMinutes(
            1,
            WatershedExperiment.SummerNoon(),
            WorldTimeSeconds.Zero,
            UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute);
        gpu.PublishResidentHydrology();

        Meter x = b.Descriptor.CellCenterWorldXMeters(12);
        Meter z = b.Descriptor.CellCenterWorldZMeters(12);
        var before = new Meter[16];
        Assert.True(gpu.TryReadWetDepths(x, z, before));

        Task observer = Task.Run(() => gpu.VisitBedDeltaSnapshots((id, _, _, _, _, _, _, bed) =>
        {
            if (id != b.Descriptor.Id)
                return;
            byte[] first = bed.Span.ToArray();
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
            Assert.True(bed.Span.SequenceEqual(first));
        }));

        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
            gpu.TrimResidentBasins([a.Descriptor.Id, b.Descriptor.Id], 100, 0, 0);
            Assert.False(gpu.HasResidentSubBasin(b.Descriptor.Id));
            Assert.True(gpu.ApplyWaterDepth2m(x, z, Meter.Create(-0.125), null, Fraction.One));
            var original = new Meter[16];
            Assert.True(gpu.TryReadWetDepths(x, z, original));
            Assert.Equal(before, original);

            gpu.PublishResidentHydrology();
            var after = new Meter[16];
            Assert.True(gpu.TryReadWetDepths(x, z, after));
            Assert.All(after, depth => Assert.Equal(Meter.Create(0.125), depth));

            Assert.True(gpu.TrySetPrimaryResidentSubBasin(b.Descriptor.Id));
            gpu.PublishResidentHydrology();
            var restored = new Meter[16];
            Assert.True(gpu.TryReadWetDepths(x, z, restored));
            Assert.Equal(after, restored);

            gpu.DiscardRoutingStates();
            // Force finalization while the observer still holds a read-only mapped snapshot
            // span so premature release of the retired memory-mapped backing would fail loudly.
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally
        {
            release.Set();
            await observer;
        }
    }

    [Fact]
    public void RainOverDrySoil_IsCountedOnceWhenAnAdvancingPulseReachesIt()
    {
        var weather = new RockiesWeatherModel(
            20260412,
            startDayOfYear: Fraction.Of(200),
            startHourOfDay: HourOfDay.Hours(15))
        {
            Override = RockiesWeatherOverride.SummerMonsoonStorm,
        };
        var basin = new WatershedExperiment((_, _) => WatershedExperiment.Bed(2600, regolithDepthMeters: 1));
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] rainOnly = gpu.ReadBackFullDynamicState();
        double supplied = WatershedExperiment.AccountedWaterM3(rainOnly);
        Assert.True(supplied > 0);
        Assert.All(rainOnly, cell => Assert.Equal(Meter.Zero, cell.SurfaceDepthMeters));

        // The wave enters columns where all unponded rain can infiltrate.
        // A second credit on activation would add to this identical storm.
        for (int z = 4; z < 28; ++z)
        {
            for (int x = 7; x < 14; ++x)
                basin.Initial[32 * z + x] = WatershedExperiment.Store(surfaceDepthMeters: 0.12);
        }

        double expected = WatershedExperiment.AccountedWaterM3(basin.Initial) + supplied;
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        const int receiver = 16 * 32 + 17;
        Assert.True(end[receiver].SoilWaterMeters > rainOnly[receiver].SoilWaterMeters);
        Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(end) - expected), 0, 1e-5 * expected);
    }

    [Fact]
    public void LastL7Exit_UsesExternalControlAndPublishesOnlyItsCoreOnColdAndWarmLoad()
    {
        const int seed = 20260412;
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(seed);
        (UnifiedSubBasinDescriptor source, long sectorX, long sectorZ, (long Ix, long Iz) external) =
            FindExitBasinWithExternalContributor(terrain.StageBCoverage);
        UnifiedSubBasinDescriptor domain = source.ForPublicationIn(sectorX, sectorZ);

        Assert.Equal(UnifiedSubBasinId.FromPourPoint(domain.PourPointL3Ix, domain.PourPointL3Iz), domain.Id);
        Assert.Equal(1, Math.Abs(domain.OutletStepX) + Math.Abs(domain.OutletStepZ));
        Assert.DoesNotContain(
            (domain.PourPointL3Ix + domain.OutletStepX, domain.PourPointL3Iz + domain.OutletStepZ),
            domain.InteriorL3Cells);

        UnifiedBasinStaticGrid grid = UnifiedWatershedPartition.BuildRoutingGrid(terrain, source);
        Assert.Equal(domain.PublicationSector, grid.Descriptor.PublicationSector);
        int throat = Assert.Single(domain.OutflowCells);
        int outlet = grid.Pack(throat);
        Assert.True(outlet >= 0);

        int outsideX = domain.PourPointCellX + domain.OutletStepX;
        int outsideZ = domain.PourPointCellZ + domain.OutletStepZ;
        if ((uint)outsideX < (uint)grid.GridWidth && (uint)outsideZ < (uint)grid.GridHeight)
            Assert.Equal(-1, grid.Pack(outsideZ * grid.GridWidth + outsideX));

        Meter x = domain.CellCenterWorldXMeters(domain.PourPointCellX);
        Meter z = domain.CellCenterWorldZMeters(domain.PourPointCellZ);
        Meter control = terrain.VoronoiTerrain.SampleElevationAslMeters(
            x + WorldGrid.L0Meters * Fraction.Of(domain.OutletStepX),
            z + WorldGrid.L0Meters * Fraction.Of(domain.OutletStepZ));
        Assert.Equal(control, domain.OutletSillAslMeters);

        Meter ex = WorldGrid.CoordMinMeters(WorldGridLevel.L3, external.Ix) + Meter.Create(27);
        Meter ez = WorldGrid.CoordMinMeters(WorldGridLevel.L3, external.Iz) + Meter.Create(27);
        Assert.True(domain.TryWorldToCell(ex, ez, out int col, out int row));
        int feeder = grid.Pack(row * grid.GridWidth + col);
        Assert.True(feeder >= 0);

        // A water column above the measured exterior sill can drain here.
        // A second pulse on the exterior contributor still evolves in the solve.
        var state = new UnifiedCell2mDynamic[grid.Count];
        state[outlet] = WatershedExperiment.Store(surfaceDepthMeters: 0.2 + Math.Max(
            0,
            (control - grid.GetCell(outlet).ElevAslMeters).Meters().ToDisplayDouble()));
        state[feeder] = WatershedExperiment.Store(surfaceDepthMeters: 0.1);
        double inventory = WatershedExperiment.AccountedWaterM3(state);
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();
        using var cache = new TempCacheFile();

        UnifiedCell2mDynamic[] Minute()
        {
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            Assert.True(gpu.TrySampleAt(x, z, out _, out _, out _, out _, out _, out _));
            Assert.False(gpu.TrySampleAt(ex, ez, out _, out _, out _, out _, out _, out _));
            return gpu.ReadBackFullDynamicState();
        }

        gpu.LoadSubBasin(grid, state);
        Assert.True(gpu.SaveToDiskCache(cache.Path, seed, 170, 12, weather.Override, 0, domain.Id));
        UnifiedCell2mDynamic[] cold = Minute();
        Assert.True(cold[outlet].LossAccumMeters > Meter.Create(0.001));
        Assert.True(cold[feeder].SurfaceDepthMeters < state[feeder].SurfaceDepthMeters);
        Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(cold) - inventory), 0, inventory * 1e-5);

        gpu.DiscardRoutingStates();
        Assert.False(gpu.TryLoadFromDiskCache(cache.Path, seed, 170, 12, weather.Override, ex, ez, out _, out _));
        Assert.True(gpu.TryLoadInitialWatershed(cache.Path, seed, 170, 12, weather.Override, domain));
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(domain.Id));
        Assert.Equal(cold, Minute());
    }

    [Fact]
    public void AdjacentRealL7Exits_PagedTerrainAndWaterStillAppearTogether()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        (UnifiedSubBasinDescriptor first, UnifiedSubBasinDescriptor second) =
            FindAdjacentSinglePageExits(terrain.StageBCoverage);
        Assert.Single(first.InteriorL3Cells);
        Assert.Single(second.InteriorL3Cells);

        using var gpu = new GpuWatershedCompute { ExerciseMappedPublication = true };
        var keep = new HashSet<UnifiedSubBasinId>();
        foreach ((UnifiedSubBasinDescriptor domain, bool isFirst) in new[] { (first, true), (second, false) })
        {
            Assert.True(keep.Add(domain.Id));
            UnifiedBasinStaticGrid grid = UnifiedWatershedPartition.BuildRoutingGrid(terrain, domain);
            UnifiedCell2mDynamic[] initial = Enumerable.Range(0, grid.Count)
                .Select(i => WatershedExperiment.Store(
                    surfaceDepthMeters: isFirst ? 0.02 : 0.05,
                    snowWaterEquivalentMeters: 0.001 * (1 + i % 11)))
                .ToArray();
            if (isFirst)
                gpu.LoadSubBasin(grid, initial);
            else
                gpu.LoadAdditionalSubBasin(grid, initial);
        }

        gpu.PublishResidentHydrology();
        (long ix0, long iz0) = first.InteriorL3Cells[0];
        (long ix1, long iz1) = second.InteriorL3Cells[0];
        bool sharedEastWest = ix1 == ix0 + 1 && iz1 == iz0;
        Meter borderX = sharedEastWest
            ? WorldGrid.CoordMinMeters(WorldGridLevel.L3, ix1)
            : WorldGrid.CoordMinMeters(WorldGridLevel.L3, ix1) + Meter.Create(27);
        Meter borderZ = sharedEastWest
            ? WorldGrid.CoordMinMeters(WorldGridLevel.L3, iz1) + Meter.Create(27)
            : WorldGrid.CoordMinMeters(WorldGridLevel.L3, iz1);
        Meter probeX = sharedEastWest ? borderX + Meter.Create(1) : borderX;
        Meter probeZ = sharedEastWest ? borderZ : borderZ + Meter.Create(1);

        double x = borderX.Meters().ToDisplayDouble();
        double z = borderZ.Meters().ToDisplayDouble();
        GpuWatershedCompute.LiveClipmapSnapshot reference = gpu.PackClipmap256Snapshot(x, z, 1);
        Assert.Equal(2, reference.CompositedBasinCount);

        gpu.TrimResidentBasins(keep, x, z, 0);
        Assert.False(gpu.HasResidentSubBasin(second.Id));
        gpu.PublishResidentHydrology();
        Assert.True(gpu.TrySampleAt(probeX, probeZ, out _, out _, out Meter depth, out _, out _, out _));
        Assert.InRange(depth.Meters().ToDisplayDouble(), 0.049999, 0.050001);

        GpuWatershedCompute.LiveClipmapSnapshot paged = gpu.PackClipmap256Snapshot(x, z, 1);
        Assert.Equal(1, paged.ResidentBasinCount);
        Assert.Equal(2, paged.CompositedBasinCount);
        Assert.Equal(reference.Rgba16fBytes, paged.Rgba16fBytes);
    }

    [Fact]
    public void SurveyOverlap_PublishesEachChannelCellOnceInEitherLoadOrder()
    {
        // The same 48 m groove straddles two sector cores. Both surveys see
        // its entire bed. Different inflow pulses identify the source of each
        // published sample and expose accidental averaging or clipping.
        const int width = 64;
        const int height = 32;
        const int cells = 2 * StageBL3Container.CellCount;
        long right = WorldGrid.FirstDescendantCoord(1L, WorldGrid.LevelsL7ToL3);
        long left = right - 1;

        UnifiedSubBasinDescriptor Channel(long outlet) => WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(outlet, 0),
            originXMeters: WorldGrid.CoordMinMeters(WorldGridLevel.L3, left),
            originZMeters: WorldGrid.CoordMinMeters(WorldGridLevel.L3, 0L),
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2800),
            maxElevAslMeters: Meter.Create(2802),
            pourPointElevAslMeters: Meter.Create(2802),
            pourPointCellX: outlet == left ? 0 : 53,
            pourPointCellZ: 10,
            inBasinCellCount: cells,
            l3Extent: new UnifiedSubBasinL3Extent(
                MinL3Ix: left,
                MaxL3Ix: right,
                MinL3Iz: 0,
                MaxL3Iz: 0,
                OriginL3Ix: left,
                OriginL3Iz: 0,
                PourPointL3Ix: outlet,
                PourPointL3Iz: 0,
                InteriorL3Cells: [(right, 0), (left, 0)]));

        UnifiedSubBasinDescriptor descriptor = Channel(left);
        var grids = new UnifiedBasinStaticGrid[2];
        var pulses = new UnifiedCell2mDynamic[2][];
        for (int sector = 0; sector < 2; ++sector)
        {
            UnifiedBasinStaticGrid grid = grids[sector] = new UnifiedBasinStaticGrid(
                Channel(sector == 0 ? left : right).ForPublicationIn(sector, 0),
                RefinedBed.Empty,
                (g, i) =>
                {
                    int k = g.Logical(i);
                    return WatershedExperiment.Bed(k / width == 10 && k % width is >= 15 and < 39 ? 2800 : 2802);
                });
            UnifiedCell2mDynamic[] pulse = pulses[sector] = new UnifiedCell2mDynamic[cells];
            for (int x = 15; x < 27; ++x)
                pulse[grid.Pack(10 * width + x)] = WatershedExperiment.Store(surfaceDepthMeters: sector == 0 ? 0.1 : 0.3);
        }

        double z = descriptor.CellCenterWorldZMeters(10).Meters().ToDisplayDouble();
        using var gpu = new GpuWatershedCompute();
        foreach (int first in new[] { 0, 1 })
        {
            gpu.LoadSubBasin(grids[first], pulses[first]);
            gpu.LoadAdditionalSubBasin(grids[1 - first], pulses[1 - first]);
            gpu.AdvanceAllResidentCanonicalMinutes(
                1,
                WatershedExperiment.SummerNoon(),
                WorldTimeSeconds.Zero,
                UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute);
            gpu.PublishResidentHydrology();

            for (int sector = 0; sector < 2; ++sector)
            {
                Assert.True(gpu.TrySetPrimaryResidentSubBasin(grids[sector].Descriptor.Id));
                UnifiedCell2mDynamic[] state = gpu.ReadBackFullDynamicState();
                Assert.True(state[grids[sector].Pack(10 * width + 30)].SurfaceDepthMeters > Meter.Create(0.001));
                double center = descriptor.CellCenterWorldXMeters(sector == 0 ? 24 : 30).Meters().ToDisplayDouble();
                GpuWatershedCompute.LiveClipmapSnapshot clip = gpu.PackClipmap256Snapshot(center, z, 1f);
                for (int x = 15 + 12 * sector; x < 27 + 12 * sector; ++x)
                {
                    Meter wx = descriptor.CellCenterWorldXMeters(x);
                    Meter expected = state[grids[sector].Pack(10 * width + x)].SurfaceDepthMeters;
                    Assert.True(gpu.TrySampleAt(wx, Meter.Create(z), out _, out _, out Meter water, out _, out _, out _));
                    Assert.Equal(expected, water);
                    int u = (int)((wx.Meters().ToDisplayDouble() - clip.OriginWorldXZ.X) / 2);
                    int v = (int)((z - clip.OriginWorldXZ.Y) / 2);
                    Half drawn = BitConverter.ToHalf(
                        clip.Rgba16fBytes,
                        8 * (v * GpuWatershedCompute.ClipmapSizePx + u) + 4);
                    Assert.Equal((Half)expected.Meters().ToDisplayDouble(), drawn);
                }
            }

            // Exercise eviction on both sides of the core boundary. The second
            // survey still simulates the first survey's contributor cells.
            UnifiedSubBasinId primary = grids[first].Descriptor.Id;
            UnifiedSubBasinId secondary = grids[1 - first].Descriptor.Id;
            Assert.True(gpu.TrySetPrimaryResidentSubBasin(primary));
            double edge = descriptor.CellCenterWorldXMeters(27).Meters().ToDisplayDouble();
            GpuWatershedCompute.LiveClipmapSnapshot both = gpu.PackClipmap256Snapshot(edge, z, 1f);
            gpu.TrimResidentBasins(new HashSet<UnifiedSubBasinId> { primary, secondary }, edge, z, 0);
            Assert.True(gpu.HasRoutingState(secondary));
            Assert.False(gpu.HasResidentSubBasin(secondary));

            GpuWatershedCompute.LiveClipmapSnapshot paged = gpu.PackClipmap256Snapshot(edge, z, 1f);
            Assert.Equal(2, paged.CompositedBasinCount);
            Assert.Equal(both.Rgba16fBytes, paged.Rgba16fBytes);
            Assert.False(gpu.HasResidentSubBasin(secondary));
        }
    }

    [Fact]
    public void ConvergingReleases_FillInitiallyDryTileCornerWithoutDuplicatingWater()
    {
        // Four shallow pools drain into an initially dry crossing at (16,16).
        // The basin floor is impermeable and enclosed by a rock rim.
        var experiment = new WatershedExperiment((x, z) =>
            WatershedExperiment.Bed(x < 2 || z < 2 || x >= 30 || z >= 30 ? 2804 : 2800));
        for (int z = 4; z < 28; z++)
        {
            for (int x = 4; x < 28; x++)
            {
                if (Math.Abs(x - 16) >= 3 && Math.Abs(z - 16) >= 3)
                    experiment.Initial[z * 32 + x] = WatershedExperiment.Store(surfaceDepthMeters: 0.25);
            }
        }

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(experiment.Grid, experiment.Initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        experiment.AssertWaterBalance(end);
        for (int z = 15; z <= 16; z++)
        {
            for (int x = 15; x <= 16; x++)
                Assert.True(end[z * 32 + x].SurfaceDepthMeters > Meter.Create(0.01));
        }
        Assert.Equal(Meter.Zero, end[0].LossAccumMeters);
        Assert.Equal(Meter.Zero, end[0].SurfaceDepthMeters);

        // At the minute boundary the water is still moving and the dry
        // rim's temporary slots have returned to the pool.
        using var cache = new TempCacheFile();
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        Assert.True(gpu.SaveToDiskCache(cache.Path, 20260412, 170, 12, weather.Override, cachedWorldTimeSec: 60));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        UnifiedCell2mDynamic[] continuous = gpu.ReadBackFullDynamicState();
        Assert.True(gpu.TryLoadFromDiskCache(
            cache.Path,
            20260412,
            170,
            12,
            weather.Override,
            Meter.Create(32),
            Meter.Create(32),
            out _,
            out double elapsed));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(elapsed));
        UnifiedCell2mDynamic[] resumed = gpu.ReadBackFullDynamicState();
        experiment.AssertWaterBalance(resumed);
        Assert.Equal(continuous, resumed);
    }

    [Fact]
    public void DryTile_ReceivesWaterFromAdjacentRockAndReleasesItsWetStorage()
    {
        // The wet rock cell is on the left of a tile edge. The permeable
        // depression on the right is initially dry. There is no external supply.
        const int width = 64;
        const int height = 32;
        const int x = 32;
        const int z = 15;
        const int count = width * height;
        const int gauge = z * width + x;
        UnifiedSubBasinDescriptor basin = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(2, 1),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2800),
            maxElevAslMeters: Meter.Create(2802),
            pourPointElevAslMeters: Meter.Create(2802));
        UnifiedCell2mStatic[] cells = Enumerable.Repeat(WatershedExperiment.Bed(2802), count).ToArray();
        cells[gauge - 1] = WatershedExperiment.Bed(2800.05);
        cells[gauge] = WatershedExperiment.Bed(2800, regolithDepthMeters: 1);
        var initial = new UnifiedCell2mDynamic[count];
        initial[gauge - 1] = WatershedExperiment.Store(surfaceDepthMeters: 0.001);
        initial[gauge] = WatershedExperiment.Store(soilWaterMeters: 0.15);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin, cells), initial);
        gpu.AdvanceCanonicalMinutes(4, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] finalState = gpu.ReadBackFullDynamicState();
        double waterChange = WatershedExperiment.AccountedWaterM3(finalState)
            - WatershedExperiment.AccountedWaterM3(initial);
        Assert.InRange(Math.Abs(waterChange), 0, 1e-6);
        Assert.True(finalState[gauge].SoilWaterMeters > initial[gauge].SoilWaterMeters);
        Assert.Equal(Meter.Zero, finalState[gauge].SurfaceDepthMeters);
        gpu.PublishResidentHydrology();
        Assert.False(gpu.TryReadWetDepths(
            basin.CellCenterWorldXMeters(x),
            basin.CellCenterWorldZMeters(z),
            new Meter[16]));
    }

    [Fact]
    public void RoutedPulse_PackedCachePreservesMinuteAndRejectsIncompleteReplacement()
    {
        const int width = 64;
        const int height = 32;
        const int cells = 2 * StageBL3Container.CellCount;
        UnifiedSubBasinId id = UnifiedSubBasinId.FromPourPoint(1, 0);
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: id,
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2800),
            maxElevAslMeters: Meter.Create(2802),
            pourPointElevAslMeters: Meter.Create(2802),
            pourPointCellX: 53,
            pourPointCellZ: 10,
            inBasinCellCount: cells,
            outletFaces: [new UnifiedOutletFace(10 * width + 53, 1, 0, Meter.Create(2801), WorldGrid.L0Meters)],
            l3Extent: new UnifiedSubBasinL3Extent(
                MinL3Ix: 0,
                MaxL3Ix: 1,
                MinL3Iz: 0,
                MaxL3Iz: 0,
                OriginL3Ix: 0,
                OriginL3Iz: 0,
                PourPointL3Ix: 1,
                PourPointL3Iz: 0,
                InteriorL3Cells: [(1, 0), (0, 0)]),
            publicationSector: (0, 0));

        var grid = new UnifiedBasinStaticGrid(descriptor, RefinedBed.Empty, (g, i) =>
        {
            int k = g.Logical(i);
            bool groove = k / width == 10 && k % width is >= 18 and < 42;
            return WatershedExperiment.Bed(groove ? 2800 : 2802);
        });
        var initial = new UnifiedCell2mDynamic[cells];
        for (int x = 18; x < 27; ++x)
            initial[grid.Pack(10 * width + x)] = WatershedExperiment.Store(surfaceDepthMeters: 0.125);

        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        using var cache = new TempCacheFile();
        using var gpu = new GpuWatershedCompute();

        gpu.LoadSubBasin(grid, initial);
        // Exercise the same epoch-zero cache path as a cold start.
        Assert.True(gpu.SaveToDiskCache(cache.Path, 20260412, 170, 12, weather.Override, 0, id));
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] firstMinute = gpu.ReadBackFullDynamicState();
        gpu.DiscardRoutingStates();

        Assert.True(GpuWatershedCompute.TryReadWatershedKey(
            cache.Path, 20260412, 170, 12, weather.Override, out UnifiedSubBasinId startId, out double startTime));
        Assert.Equal(id, startId);
        Assert.Equal(0d, startTime);
        Assert.True(gpu.TryLoadAdditionalFromDiskCache(
            cache.Path, 20260412, 170, 12, weather.Override, out UnifiedSubBasinDescriptor? startup, out double restoredTime));
        Assert.Equal(0d, restoredTime);
        Assert.Equal(descriptor.PublicationSector, startup!.PublicationSector);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(startId));
        gpu.AdvanceAllResidentCanonicalMinutes(
            1,
            weather,
            WorldTimeSeconds.Zero,
            UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute);
        Assert.Equal(firstMinute, gpu.ReadBackFullDynamicState());

        Assert.True(gpu.SaveToDiskCache(cache.Path, 20260412, 170, 12, weather.Override, 60));
        Assert.True(GpuWatershedCompute.TryReadWatershedKey(
            cache.Path, 20260412, 170, 12, weather.Override, out UnifiedSubBasinId loadedId, out double time));
        Assert.Equal(id, loadedId);
        Assert.Equal(60d, time);
        Assert.False(GpuWatershedCompute.TryReadWatershedKey(
            cache.Path, 20260412, 170, 11, weather.Override, out _, out _));

        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        UnifiedCell2mDynamic[] reference = gpu.ReadBackFullDynamicState();
        Assert.False(gpu.TryLoadInitialWatershed(cache.Path, 20260412, 170, 12, weather.Override, descriptor));
        Assert.Equal(reference, gpu.ReadBackFullDynamicState());
        Assert.True(reference[grid.Pack(10 * width + 31)].SurfaceDepthMeters > Meter.Zero);

        Assert.True(gpu.TryLoadFromDiskCache(
            cache.Path,
            20260412,
            170,
            12,
            weather.Override,
            Meter.Create(63),
            Meter.Create(21),
            out UnifiedSubBasinDescriptor? restored,
            out double seconds));
        Assert.Equal(descriptor.InteriorL3Cells, restored!.InteriorL3Cells);
        Assert.Equal(descriptor.OutletStepX, restored.OutletStepX);
        Assert.Equal(descriptor.PublicationSector, restored.PublicationSector);
        Assert.Equal(descriptor.OutletSillAslMeters, restored.OutletSillAslMeters);
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(seconds));
        Assert.Equal(reference, gpu.ReadBackFullDynamicState());

        using (FileStream file = File.OpenWrite(cache.Path))
            file.SetLength(file.Length - 1);
        Assert.False(gpu.TryLoadAdditionalFromDiskCache(
            cache.Path, 20260412, 170, 12, weather.Override, out _, out _));
        Assert.Equal(reference, gpu.ReadBackFullDynamicState());
    }
}
