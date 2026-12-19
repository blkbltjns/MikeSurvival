namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public class DynamicWaterFieldTests
{
    [Fact]
    public void FlowingCreek_AdjacentWaterMeshesShareSurfaceAndWakeStencils()
    {
        using TerrainField field = TestTerrainCache.CreateWithCachedStageB(20260412);
        using var fieldFlood = new LiveFlood(field);
        var (cx, cz, _) = fieldFlood.Stations.First(s => s.Flow.WaterDepthMeters > Meter.Create(0.08));
        DynamicWaterField water = field.DynamicWater;
        water.UpdateFocus(cx, cz, Meter.Create(24), Meter.Create(40));

        var blocks = new List<DynamicWaterBlockSnapshot>();
        water.CopyActiveBlockSnapshots(blocks);
        const int blockCells = DynamicWaterField.BlockCells;
        const int pointSide = blockCells + 3;
        const int visualSide = DynamicWaterField.VisualCellsSide;
        const int visualInterior = blockCells / 2;

        var blockData = new Dictionary<(int, int), (DynamicWaterSample[] Points, Meter[] Ice, WaterVisualCell[] Controls)>();
        foreach (DynamicWaterBlockSnapshot block in blocks)
        {
            if (!block.HasWater) continue;
            Assert.True(water.TryGetBlockVisualData(
                block.Bx, block.Bz,
                out ReadOnlyMemory<WaterVisualCell> controls,
                out ReadOnlyMemory<DynamicWaterSample> points,
                out ReadOnlyMemory<Meter> iceMeters));
            Assert.Equal(pointSide * pointSide, points.Length);
            Assert.Equal(pointSide * pointSide, iceMeters.Length);
            Assert.Equal(visualSide * visualSide, controls.Length);
            blockData.Add((block.Bx, block.Bz), (points.ToArray(), iceMeters.ToArray(), controls.ToArray()));
        }

        int flowingSeams = 0;
        int controlSeamsChecked = 0;
        foreach (var ((bx, bz), a) in blockData)
        {
            foreach (var (dx, dz) in new[] { (1, 0), (0, 1) })
            {
                if (!blockData.TryGetValue((bx + dx, bz + dz), out var b)) continue;
                int across = dx + dz * pointSide;
                int along = dz + dx * pointSide;
                for (int i = 1; i <= blockCells; i++)
                {
                    int center = (blockCells + 1) * across + i * along;
                    DynamicWaterSample sample = a.Points[center];
                    if (sample.WaterDepthMeters <= Meter.Create(0.004)
                        || Math.Abs(sample.VelXMps.Mps().ToDisplayDouble())
                           + Math.Abs(sample.VelZMps.Mps().ToDisplayDouble()) < 0.05)
                    {
                        continue;
                    }

                    flowingSeams++;
                    for (int k = -1; k <= 1; k++)
                    {
                        int idxA = center + k * across;
                        int idxB = center + (k - blockCells) * across;
                        Assert.Equal(a.Points[idxA], b.Points[idxB]);
                        Assert.Equal(a.Ice[idxA], b.Ice[idxB]);
                    }
                }

                // Visual control cells (0.5 m spacing) overlap across a 2-cell halo band at each shared block border.
                int visAcross = dx + dz * visualSide;
                int visAlong = dz + dx * visualSide;
                for (int i = 1; i <= visualInterior; i++)
                {
                    for (int k = 0; k <= 1; k++)
                    {
                        int idxA = (visualInterior + k) * visAcross + i * visAlong;
                        int idxB = k * visAcross + i * visAlong;
                        Assert.Equal(a.Controls[idxA], b.Controls[idxB]);
                    }
                    controlSeamsChecked++;
                }
            }
        }

        Assert.True(flowingSeams > 0, "Expected the creek to flow across at least one block boundary.");
        Assert.True(controlSeamsChecked > 0, "Expected adjacent water visual-cell seams to be checked.");
    }

    [Fact]
    public void GeomorphicFlood_ObstacleAndExcavationPersistAcrossChangingView()
    {
        using TerrainField field = TestTerrainCache.CreateWithCachedStageB();
        using var flood = new LiveFlood(field);
        var (x, z, flow) = flood.Stations.First(s =>
            s.Flow.WaterDepthMeters > Meter.Create(0.08)
            && s.Flow.CurrentSpeedMps > SpeedMps.Mps(Fraction.Of(0.35)));
        DynamicWaterField view = field.DynamicWater;

        Meter initial = field.ElevationAt(x, z);
        view.ModifyBed(x, z, Meter.Create(3), Meter.Create(-0.4));
        Meter cut = field.ElevationAt(x, z);
        Assert.True(cut < initial - Meter.Create(0.1));

        Meter dx = Meter.Create(3) * flow.FlowDirZ;
        Meter dz = Meter.Create(3) * flow.FlowDirX;
        view.AddPlayerLog(x - dx, z + dz, x + dx, z - dz, Meter.Create(0.25), Fraction.Zero);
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

    [Fact]
    public void SampleNearbyStreamKineticPowerW_And_SampleWettedCrossSection_ClampNegativeEddies()
    {
        using TerrainField field = TestTerrainCache.CreateWithCachedStageB(20260412);
        Meter cx = Meter.Create(16.0);
        Meter cz = Meter.Create(16.0);
        Assert.Null(field.Unified2mHydrology);
        Assert.False(field.WaterAt(cx, cz).IsSubmerged);

        var source = new ChannelProfile2mStub(
            cx, cz, halfWidthMeters: 2.25, coreHalfWidthMeters: 0.75,
            (x, z) => field.ElevationAt(x, z) + field.ValleyDatumAslMeters)
        {
            IsWet = false,
        };
        field.AttachUnified2mHydrology(source);

        Assert.Equal(PowerW.Zero, field.SampleNearbyStreamKineticPowerW(cx, cz, Meter.Create(28.0)));
        Assert.False(field.DynamicWater.SampleWettedCrossSection(cx, cz, out _));

        // 1. Positive flow channel: kinetic power decays with distance and cross-section captures width, area, depth, and flux.
        source.IsWet = true;
        source.ReverseSideEddies = false;
        source.BumpPublicationRevision();

        PowerW nearPower = field.SampleNearbyStreamKineticPowerW(cx, cz, Meter.Create(28.0));
        PowerW offsetPower = field.SampleNearbyStreamKineticPowerW(cx + Meter.Create(20.0), cz, Meter.Create(28.0));
        PowerW farPower = field.SampleNearbyStreamKineticPowerW(cx + Meter.Create(500.0), cz, Meter.Create(28.0));
        Assert.True(nearPower > PowerW.Zero);
        Assert.True(nearPower > offsetPower);
        Assert.Equal(PowerW.Zero, farPower);

        Assert.True(field.DynamicWater.SampleWettedCrossSection(cx, cz, out WettedCrossSectionSample forward, source));
        Assert.True(forward.WidthMeters > Meter.Zero);
        Assert.True(forward.AreaM2 > AreaM2.Zero);
        Assert.True(forward.MeanDepthMeters > Meter.Zero);
        Assert.True(forward.PeakDepthMeters >= forward.MeanDepthMeters);
        Assert.True(forward.MeanSpeedMps > SpeedMps.Zero);
        Assert.True(forward.FluxM3PerSec > DischargeM3PerSec.Zero);

        // 2. Strong negative side eddies outweighing center flow must clamp net flux and mean speed to non-negative zero.
        source.ReverseSideEddies = true;
        source.BumpPublicationRevision();

        Assert.True(field.DynamicWater.SampleWettedCrossSection(cx, cz, out WettedCrossSectionSample eddy, source));
        Assert.True(eddy.WidthMeters > Meter.Zero);
        Assert.True(eddy.AreaM2 > AreaM2.Zero);
        Assert.True(eddy.PeakDepthMeters > eddy.MeanDepthMeters);
        Assert.Equal(DischargeM3PerSec.Zero, eddy.FluxM3PerSec);
        Assert.Equal(SpeedMps.Zero, eddy.MeanSpeedMps);
    }

    [Fact]
    public void PrepareFocus_WithCustomLiveWaterView_WorksWhenUnified2mHydrologyIsNull()
    {
        using TerrainField field = TestTerrainCache.CreateWithCachedStageB(20260412);
        Assert.Null(field.Unified2mHydrology);

        Meter cx = Meter.Create(8.0), cz = Meter.Create(8.0);
        ILiveWaterView customView = new ChannelProfile2mStub(
            cx, cz, halfWidthMeters: 4.0, coreHalfWidthMeters: 1.5,
            (x, z) => field.ElevationAt(x, z) + field.ValleyDatumAslMeters)
        {
            IsWet = true,
        };

        Action install = field.DynamicWater.PrepareFocus(cx, cz, customView);
        install();

        var blocks = new List<DynamicWaterBlockSnapshot>();
        field.DynamicWater.CopyActiveBlockSnapshots(blocks);
        Assert.True(field.DynamicWater.HasActiveBlocks);
        Assert.Contains(blocks, b => b.HasWater && b.WetCellCount > 0);
    }

    [Fact]
    public void TerrainField_Unified2mHydrologyBridge_Routes2mQueriesAndTerrainDeltas()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);

        // Two points 18 m apart inside the SAME centered L3 (54 m) cell (0, 0) [-27, +27).
        Meter dryX = Meter.Create(-9.0);
        Meter dryZ = Meter.Zero;
        Meter wetX = Meter.Create(9.0);
        Meter wetZ = Meter.Zero;
        Assert.Equal(WorldGrid.WorldToCoord(WorldGridLevel.L3, dryX), WorldGrid.WorldToCoord(WorldGridLevel.L3, wetX));
        Meter outsideX = Meter.Create(5000.0);
        Meter outsideZ = Meter.Create(5000.0);

        // 1. Detached fallback behavior
        Assert.Null(terrain.Unified2mHydrology);
        Assert.False(terrain.TrySampleUnified2mSurfaceWater(dryX, dryZ, out _, out _, out _, out _));
        Assert.False(terrain.TrySampleUnified2mClimateSummary(dryX, dryZ, out _));
        double fallbackDrySat = terrain.SampleSoilSaturationFrac(dryX, dryZ).ToDisplayDouble();
        double fallbackAuthSat = terrain.SampleAuthoritative2mSoilSaturationFrac(dryX, dryZ).ToDisplayDouble();
        Assert.InRange(fallbackDrySat, 0.0, 1.0);
        Assert.Equal(fallbackDrySat, fallbackAuthSat, 9);

        // 2. Attach authoritative 2 m source BEFORE lazy Ecohydrology initialization
        int revBeforeAttach = terrain.WaterStageRevision;
        var source = new StubUnified2mHydrologySource(dryX, dryZ, wetX, wetZ);
        terrain.AttachUnified2mHydrology(source);
        Assert.Same(source, terrain.Unified2mHydrology);
        Assert.True(terrain.WaterStageRevision > revBeforeAttach);

        // Verify lazy Ecohydrology getter automatically binds both 2 m providers
        Assert.NotNull(terrain.Ecohydrology.Local2mSoilSaturationProvider);
        Assert.NotNull(terrain.Ecohydrology.ClimateSummary2mProvider);
        Assert.Equal(0.14, terrain.Ecohydrology.Local2mSoilSaturationProvider!(dryX, dryZ).ToDisplayDouble(), 9);
        Assert.Equal(0.91, terrain.Ecohydrology.Local2mSoilSaturationProvider!(wetX, wetZ).ToDisplayDouble(), 9);
        Assert.Equal(0.82, terrain.Ecohydrology.ClimateSummary2mProvider!(wetX, wetZ).MeanGrowingSeasonSoilSatFrac.ToDisplayDouble(), 9);

        // Verify distinct 2 m soil saturation inside same L3 (54 m) container
        Assert.Equal(0.14, terrain.SampleSoilSaturationFrac(dryX, dryZ).ToDisplayDouble(), 9);
        Assert.Equal(0.91, terrain.SampleSoilSaturationFrac(wetX, wetZ).ToDisplayDouble(), 9);
        Assert.Equal(0.14, terrain.SampleAuthoritative2mSoilSaturationFrac(dryX, dryZ).ToDisplayDouble(), 9);
        Assert.Equal(0.91, terrain.SampleAuthoritative2mSoilSaturationFrac(wetX, wetZ).ToDisplayDouble(), 9);

        // Verify distinct 2 m snow water equivalent
        Assert.True(terrain.TrySampleWatershedSnowSweMeters(dryX, dryZ, out Meter drySwe));
        Assert.True(terrain.TrySampleWatershedSnowSweMeters(wetX, wetZ, out Meter wetSwe));
        Assert.Equal(0.0, drySwe.Meters().ToDisplayDouble(), 9);
        Assert.Equal(0.38, wetSwe.Meters().ToDisplayDouble(), 9);

        // Verify 2 m surface water depth, velocity & direction
        Assert.True(terrain.TrySampleUnified2mSurfaceWater(
            wetX, wetZ,
            out Meter wetDepth, out SpeedMps wetSpeed, out Fraction dirX, out Fraction dirZ));
        Assert.Equal(0.24, wetDepth.Meters().ToDisplayDouble(), 9);
        Assert.Equal(0.65, wetSpeed.Mps().ToDisplayDouble(), 9);
        Assert.Equal(0.6, dirX.ToDisplayDouble(), 9);
        Assert.Equal(0.8, dirZ.ToDisplayDouble(), 9);

        // Verify 2 m climate summary
        Assert.True(terrain.TrySampleUnified2mClimateSummary(wetX, wetZ, out UnifiedCell2mClimateSummary wetClim));
        Assert.Equal(0.82, wetClim.MeanGrowingSeasonSoilSatFrac.ToDisplayDouble(), 9);
        Assert.Equal(0.12, wetClim.StandingWaterFrac.ToDisplayDouble(), 9);

        // Verify out-of-bounds cell cleanly falls back when source returns false
        Assert.False(terrain.TrySampleUnified2mSurfaceWater(outsideX, outsideZ, out _, out _, out _, out _));
        Assert.InRange(terrain.SampleSoilSaturationFrac(outsideX, outsideZ).ToDisplayDouble(), 0.0, 1.0);

        // Verify 2 m terrain delta forwarding via ApplyWaterInputs + WaterStageRevision bump
        int revBeforeDelta = terrain.WaterStageRevision;
        terrain.ApplyWaterInputs(new[] { WaterColumnInput.EarthDelta(wetX, wetZ, Meter.Create(-0.45)) });
        Assert.Equal(1, source.DeltaCount);
        Assert.Equal(wetX, source.LastDeltaX);
        Assert.Equal(wetZ, source.LastDeltaZ);
        Assert.Equal(-0.45, source.LastDeltaElev.Meters().ToDisplayDouble(), 9);
        Assert.True(terrain.WaterStageRevision > revBeforeDelta);

        // 3. Detach restores full fallback cleanly and clears both Ecohydrology 2 m providers
        terrain.AttachUnified2mHydrology(null);
        Assert.Null(terrain.Unified2mHydrology);
        Assert.Null(terrain.Ecohydrology.Local2mSoilSaturationProvider);
        Assert.Null(terrain.Ecohydrology.ClimateSummary2mProvider);
        Assert.False(terrain.TrySampleUnified2mSurfaceWater(wetX, wetZ, out _, out _, out _, out _));
        Assert.Equal(fallbackDrySat, terrain.SampleSoilSaturationFrac(dryX, dryZ).ToDisplayDouble(), 9);

        // 4. Re-attaching after Ecohydrology is already initialized immediately rebinds both providers
        terrain.AttachUnified2mHydrology(source);
        Assert.NotNull(terrain.Ecohydrology.Local2mSoilSaturationProvider);
        Assert.NotNull(terrain.Ecohydrology.ClimateSummary2mProvider);
        Assert.Equal(0.91, terrain.Ecohydrology.Local2mSoilSaturationProvider!(wetX, wetZ).ToDisplayDouble(), 9);
        terrain.AttachUnified2mHydrology(null);
        Assert.Null(terrain.Ecohydrology.Local2mSoilSaturationProvider);
        Assert.Null(terrain.Ecohydrology.ClimateSummary2mProvider);
    }

    [Fact]
    public void Unified2mHydrologySource_NewlyFormedWetCell_SurfacesThroughWaterAtAndDisplayGrid()
    {
        using TerrainField terrain = TestTerrainCache.CreateWithCachedStageB(20260412);
        Meter patchX = Meter.Create(112.0);
        Meter patchZ = Meter.Create(112.0);
        Assert.Null(terrain.Unified2mHydrology);
        Assert.False(terrain.WaterAt(patchX, patchZ).IsSubmerged);

        // 1. Attach live 2 m hydrology source initially reporting dry -> WaterAt is dry, block stays unallocated.
        var source = new MutablePatchUnified2mSource(patchX, patchZ, halfExtentMeters: 4.5)
        {
            IsWet = false,
            BedAslProvider = (x, z) => terrain.ElevationAt(x, z) + terrain.ValleyDatumAslMeters,
        };
        terrain.AttachUnified2mHydrology(source);
        Assert.False(terrain.WaterAt(patchX, patchZ).IsSubmerged);
        terrain.DynamicWater.UpdateFocus(patchX, patchZ, Meter.Create(10.0), WorldGrid.L3Meters);
        Assert.False(terrain.DynamicWater.TrySampleDynamic(patchX, patchZ, out _));

        // 2. New 2 m runoff/ponding forms at (patchX, patchZ) and bumps PublicationRevision -> WaterAt immediately
        //    surfaces the wet 2 m cell and DynamicWaterField invalidates its cache and displays the covering 16 m block.
        source.IsWet = true;
        source.BumpPublicationRevision();

        WaterSample liveWaterAtPatch = terrain.WaterAt(patchX, patchZ);
        Assert.True(liveWaterAtPatch.IsSubmerged, "Newly formed 2 m wet cell must surface through TerrainField.WaterAt.");
        Assert.InRange(liveWaterAtPatch.WaterDepthMeters.Meters().ToDisplayDouble(), 0.20, 0.30);
        Assert.True(liveWaterAtPatch.CurrentSpeedMps > SpeedMps.Mps(Fraction.Of(0.40)));

        terrain.DynamicWater.UpdateFocus(patchX, patchZ, Meter.Create(10.0), WorldGrid.L3Meters);
        Assert.True(terrain.DynamicWater.HasActiveBlocks,
            "DynamicWaterField must display a block covering a newly formed 2 m wet cell.");
        Assert.True(terrain.DynamicWater.TrySampleDynamic(patchX, patchZ, out DynamicWaterSample projectedSample));
        Assert.True(projectedSample.WaterDepthMeters > Meter.Create(0.10),
            $"Expected display sample to show depth > 0.10 m from 2 m source, got {projectedSample.WaterDepthMeters}.");

        terrain.DynamicWater.UpdateFocus(patchX, patchZ);
        WaterSample refreshedWater = terrain.WaterAt(patchX, patchZ);
        Assert.True(refreshedWater.IsSubmerged && refreshedWater.WaterDepthMeters > Meter.Create(0.05));
    }

    [Fact]
    public void WaterVisualCell_InclinedBedZAndSwappedAxes_PreserveDepthRiseSymmetry()
    {
        // 1. Uniform depth on an inclined Z bed: stage rises by the bed slope while DepthRiseZMeters must remain zero.
        const double bedSlope = 0.24; // 0.12 m rise per 0.5 m control
        const double uniformDepth = 0.18;
        Meter datum = Meter.Create(2400.0);
        const int side = 3;

        var uniformZ = new WaterVisualCell[side * side];
        WaterVisualCell.ProjectRegion(
            (westMeters, northMeters, spanSide, output) =>
            {
                double w = westMeters.Meters().ToDisplayDouble();
                double n = northMeters.Meters().ToDisplayDouble();
                for (int z = 0; z < spanSide; z++)
                for (int x = 0; x < spanSide; x++)
                {
                    double cz = n + (z + 0.5) * 0.5;
                    output[z * spanSide + x] = new WaterControlSample(
                        datum + Meter.Create(cz * bedSlope),
                        Meter.Create(uniformDepth),
                        SpeedMps.Zero,
                        SpeedMps.Zero);
                }
            },
            Meter.Zero, Meter.Zero, datum, side, uniformZ);

        WaterVisualCell centerUniformZ = uniformZ[side + 1];
        Assert.Equal(0.0, centerUniformZ.StageRiseXMeters.Meters().ToDisplayDouble(), 9);
        Assert.Equal(bedSlope * 0.5, centerUniformZ.StageRiseZMeters.Meters().ToDisplayDouble(), 9);
        Assert.Equal(0.0, centerUniformZ.DepthRiseXMeters.Meters().ToDisplayDouble(), 9);
        Assert.Equal(0.0, centerUniformZ.DepthRiseZMeters.Meters().ToDisplayDouble(), 9);
        Assert.Equal(uniformDepth, centerUniformZ.CenterSignedDepthMeters.Meters().ToDisplayDouble(), 9);

        // 2. Non-uniform sloped 2D bed & depth: swapping X and Z axes must swap X/Z rises symmetrically.
        static WaterControlSample Sample2D(double u, double v)
        {
            double bed = 2400.0 + u * 0.30 + v * 0.18;
            double depth = Math.Max(0.0, 0.04 + u * 0.12 + v * 0.07);
            return new WaterControlSample(Meter.Create(bed), Meter.Create(depth), SpeedMps.Zero, SpeedMps.Zero);
        }

        var cellsXZ = new WaterVisualCell[side * side];
        WaterVisualCell.ProjectRegion(
            (westMeters, northMeters, spanSide, output) =>
            {
                double w = westMeters.Meters().ToDisplayDouble();
                double n = northMeters.Meters().ToDisplayDouble();
                for (int z = 0; z < spanSide; z++)
                for (int x = 0; x < spanSide; x++)
                {
                    double cx = w + (x + 0.5) * 0.5;
                    double cz = n + (z + 0.5) * 0.5;
                    output[z * spanSide + x] = Sample2D(cx, cz);
                }
            },
            Meter.Zero, Meter.Zero, datum, side, cellsXZ);

        var cellsZX = new WaterVisualCell[side * side];
        WaterVisualCell.ProjectRegion(
            (westMeters, northMeters, spanSide, output) =>
            {
                double w = westMeters.Meters().ToDisplayDouble();
                double n = northMeters.Meters().ToDisplayDouble();
                for (int z = 0; z < spanSide; z++)
                for (int x = 0; x < spanSide; x++)
                {
                    double cx = w + (x + 0.5) * 0.5;
                    double cz = n + (z + 0.5) * 0.5;
                    output[z * spanSide + x] = Sample2D(cz, cx);
                }
            },
            Meter.Zero, Meter.Zero, datum, side, cellsZX);

        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            WaterVisualCell a = cellsXZ[z * side + x];
            WaterVisualCell b = cellsZX[x * side + z];
            Assert.Equal(a.StageRiseXMeters, b.StageRiseZMeters);
            Assert.Equal(a.StageRiseZMeters, b.StageRiseXMeters);
            Assert.Equal(a.DepthRiseXMeters, b.DepthRiseZMeters);
            Assert.Equal(a.DepthRiseZMeters, b.DepthRiseXMeters);
            Assert.Equal(a.CenterSignedDepthMeters, b.CenterSignedDepthMeters);
        }
    }

    private sealed class ChannelProfile2mStub : Unified2mHydrologyStubBase
    {
        private readonly double _cx, _cz, _halfWidthMeters, _coreHalfWidthMeters;
        private readonly Func<Meter, Meter, Meter> _bedAsl;

        public bool IsWet { get; set; } = true;
        public bool ReverseSideEddies { get; set; }

        public ChannelProfile2mStub(
            Meter centerX,
            Meter centerZ,
            double halfWidthMeters,
            double coreHalfWidthMeters,
            Func<Meter, Meter, Meter> bedAsl)
        {
            _cx = centerX.Meters().ToDisplayDouble();
            _cz = centerZ.Meters().ToDisplayDouble();
            _halfWidthMeters = halfWidthMeters;
            _coreHalfWidthMeters = coreHalfWidthMeters;
            _bedAsl = bedAsl;
        }

        public override bool TrySampleAt(
            Meter xMeters, Meter zMeters,
            out Meter snowSweMeters, out Fraction soilSaturationFrac,
            out Meter surfaceDepthMeters, out SpeedMps flowSpeedMps,
            out Fraction flowDirXFrac, out Fraction flowDirZFrac)
        {
            double dx = Math.Abs(xMeters.Meters().ToDisplayDouble() - _cx);
            double dz = Math.Abs(zMeters.Meters().ToDisplayDouble() - _cz);
            if (IsWet && dx <= _halfWidthMeters && dz <= 8.0)
            {
                bool inCore = dx <= _coreHalfWidthMeters;
                snowSweMeters = Meter.Zero;
                soilSaturationFrac = Fraction.One;
                surfaceDepthMeters = Meter.Create(inCore ? 0.25 : (ReverseSideEddies ? 0.60 : 0.30));
                flowSpeedMps = SpeedMps.Mps(Fraction.Of(inCore ? 0.50 : (ReverseSideEddies ? 1.50 : 0.80)));
                flowDirXFrac = Fraction.Zero;
                flowDirZFrac = Fraction.Of(inCore || !ReverseSideEddies ? 1.0 : -1.0);
                return true;
            }
            snowSweMeters = Meter.Zero;
            soilSaturationFrac = Fraction.Zero;
            surfaceDepthMeters = Meter.Zero;
            flowSpeedMps = SpeedMps.Zero;
            flowDirXFrac = Fraction.Zero;
            flowDirZFrac = Fraction.Zero;
            return false;
        }

        protected override bool TryGetWaterSurfaceAslMeters(
            Meter xMeters, Meter zMeters, Meter surfaceDepthMeters, out Meter waterSurfaceAslMeters)
        {
            if (surfaceDepthMeters <= Meter.Zero)
            {
                waterSurfaceAslMeters = Meter.Zero;
                return false;
            }
            waterSurfaceAslMeters = _bedAsl(xMeters, zMeters) + surfaceDepthMeters;
            return true;
        }
    }

    private sealed class StubUnified2mHydrologySource : Unified2mHydrologyStubBase
    {
        private readonly Meter _dryX, _dryZ, _wetX, _wetZ;

        public int DeltaCount { get; private set; }
        public Meter LastDeltaX { get; private set; }
        public Meter LastDeltaZ { get; private set; }
        public Meter LastDeltaElev { get; private set; }

        public StubUnified2mHydrologySource(Meter dryX, Meter dryZ, Meter wetX, Meter wetZ)
        {
            _dryX = dryX; _dryZ = dryZ; _wetX = wetX; _wetZ = wetZ;
        }

        public override bool TryApplyInputs(ReadOnlySpan<WaterColumnInput> inputs)
        {
            foreach (WaterColumnInput input in inputs)
            {
                if (input.Kind == WaterInputKind.Earth)
                {
                    DeltaCount++;
                    LastDeltaX = input.XMeters;
                    LastDeltaZ = input.ZMeters;
                    LastDeltaElev = input.DeltaMeters;
                }
            }
            BumpPublicationRevision();
            return true;
        }

        public override bool TrySampleAt(
            Meter xMeters, Meter zMeters,
            out Meter snowSweMeters, out Fraction soilSaturationFrac,
            out Meter surfaceDepthMeters, out SpeedMps flowSpeedMps,
            out Fraction flowDirXFrac, out Fraction flowDirZFrac)
        {
            if (xMeters == _dryX && zMeters == _dryZ)
            {
                snowSweMeters = Meter.Zero;
                soilSaturationFrac = Fraction.Of(0.14);
                surfaceDepthMeters = Meter.Zero;
                flowSpeedMps = SpeedMps.Zero;
                flowDirXFrac = Fraction.Zero;
                flowDirZFrac = Fraction.Zero;
                return true;
            }
            if (xMeters == _wetX && zMeters == _wetZ)
            {
                snowSweMeters = Meter.Create(0.38);
                soilSaturationFrac = Fraction.Of(0.91);
                surfaceDepthMeters = Meter.Create(0.24);
                flowSpeedMps = SpeedMps.Mps(Fraction.Of(0.65));
                flowDirXFrac = Fraction.Of(0.6);
                flowDirZFrac = Fraction.Of(0.8);
                return true;
            }
            snowSweMeters = Meter.Zero;
            soilSaturationFrac = Fraction.Zero;
            surfaceDepthMeters = Meter.Zero;
            flowSpeedMps = SpeedMps.Zero;
            flowDirXFrac = Fraction.Zero;
            flowDirZFrac = Fraction.Zero;
            return false;
        }

        public override bool TrySampleClimateSummary(Meter xMeters, Meter zMeters, out UnifiedCell2mClimateSummary summary)
        {
            if (xMeters == _wetX && zMeters == _wetZ)
            {
                summary = new UnifiedCell2mClimateSummary(
                    Fraction.Of(0.82), Fraction.Of(0.58), Fraction.Of(0.45), Fraction.Of(0.12));
                return true;
            }
            summary = default;
            return false;
        }
    }

    private sealed class MutablePatchUnified2mSource : Unified2mHydrologyStubBase
    {
        private readonly double _cx, _cz, _halfExtentMeters;

        public bool IsWet { get; set; }
        public Meter DepthMeters { get; set; } = Meter.Create(0.26);
        public SpeedMps FlowSpeedMps { get; set; } = SpeedMps.Mps(Fraction.Of(0.55));

        /// <summary>Bed elevation ASL at a point; the patch reports a flat water stage = bed(center) + depth.</summary>
        public Func<Meter, Meter, Meter>? BedAslProvider { get; set; }

        public MutablePatchUnified2mSource(Meter centerX, Meter centerZ, double halfExtentMeters)
        {
            _cx = centerX.Meters().ToDisplayDouble();
            _cz = centerZ.Meters().ToDisplayDouble();
            _halfExtentMeters = halfExtentMeters;
        }

        protected override bool TryGetWaterSurfaceAslMeters(
            Meter xMeters, Meter zMeters, Meter surfaceDepthMeters, out Meter waterSurfaceAslMeters)
        {
            if (!IsWet || BedAslProvider is null || surfaceDepthMeters <= Meter.Zero)
            {
                waterSurfaceAslMeters = Meter.Zero;
                return false;
            }
            waterSurfaceAslMeters = BedAslProvider(Meter.Create(_cx), Meter.Create(_cz)) + DepthMeters;
            return true;
        }

        public override bool TrySampleAt(
            Meter xMeters, Meter zMeters,
            out Meter snowSweMeters, out Fraction soilSaturationFrac,
            out Meter surfaceDepthMeters, out SpeedMps flowSpeedMps,
            out Fraction flowDirXFrac, out Fraction flowDirZFrac)
        {
            double dx = Math.Abs(xMeters.Meters().ToDisplayDouble() - _cx);
            double dz = Math.Abs(zMeters.Meters().ToDisplayDouble() - _cz);
            if (dx <= _halfExtentMeters && dz <= _halfExtentMeters)
            {
                snowSweMeters = Meter.Zero;
                soilSaturationFrac = IsWet ? Fraction.Of(0.95) : Fraction.Of(0.20);
                surfaceDepthMeters = IsWet ? DepthMeters : Meter.Zero;
                flowSpeedMps = IsWet ? FlowSpeedMps : SpeedMps.Zero;
                flowDirXFrac = IsWet ? Fraction.Of(0.6) : Fraction.Zero;
                flowDirZFrac = IsWet ? Fraction.Of(0.8) : Fraction.Zero;
                return true;
            }
            snowSweMeters = Meter.Zero;
            soilSaturationFrac = Fraction.Zero;
            surfaceDepthMeters = Meter.Zero;
            flowSpeedMps = SpeedMps.Zero;
            flowDirXFrac = Fraction.Zero;
            flowDirZFrac = Fraction.Zero;
            return false;
        }
    }
}
