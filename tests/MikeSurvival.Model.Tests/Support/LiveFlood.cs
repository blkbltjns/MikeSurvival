using System;
using System.Collections.Generic;
using System.Linq;
using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>A uniform initial layer at rest drains across a real eroded
/// catchment for one minute on the watershed GPU. Each experiment owns its
/// own bed and water state. The caller owns the terrain.</summary>
internal sealed class LiveFlood : IDisposable
{
    private const int PatchPagesPerAxis = 7;
    private const int HalfPatchPages = PatchPagesPerAxis / 2;
    private const int Side = PatchPagesPerAxis * StageBL3Container.SideL0;
    private const int InteriorMarginCells = 40;
    private static readonly Meter InitialWaterDepthMeters = Meter.Create(0.08);
    private static readonly SpeedMps MinActiveFlowSpeedMps = SpeedMps.Mps(Fraction.Of(0.1));

    private readonly TerrainField _terrain;
    private readonly IUnified2mHydrologySource? _previousHydrology;
    private readonly GpuWatershedCompute _gpu;
    private readonly UnifiedSubBasinDescriptor _domain;
    private int _elapsedMinutes = 1;

    public static (long X, long Z) HeadwaterCenter(StageBCoverageManager stage)
    {
        stage.GetL7SubBasins(Meter.Zero, Meter.Zero, out var basins, out _);
        // Start with a small headwater with no missing upstream inflows.
        // Choose an interior patch near its outlet, keeping a margin for
        // the fine solver, its ghosts and nearby geological footprints.
        foreach (var basin in basins.OrderBy(b => b.TotalGridCellCount))
        {
            var pages = basin.InteriorL3Cells.ToHashSet();
            bool Interior((long X, long Z) center)
            {
                for (int z = -HalfPatchPages; z <= HalfPatchPages; z++)
                for (int x = -HalfPatchPages; x <= HalfPatchPages; x++)
                    if (!pages.Contains((center.X + x, center.Z + z)) ||
                        !StageBCoverageManager.OwnsPublicPage(basin, center.X + x, center.Z + z))
                        return false;
                return true;
            }

            long pourL3X = basin.PourPointL3Ix;
            long pourL3Z = basin.PourPointL3Iz;
            foreach (var center in pages.Where(Interior)
                         .OrderBy(p => (p.Ix - pourL3X) * (p.Ix - pourL3X) + (p.Iz - pourL3Z) * (p.Iz - pourL3Z))
                         .ThenBy(p => p.Ix).ThenBy(p => p.Iz))
                return center;
        }
        throw new InvalidOperationException("No headwater contains a 7x7 page interior.");
    }

    public LiveFlood(TerrainField terrain)
    {
        _terrain = terrain;
        var stage = terrain.StageBCoverage;
        var (cx, cz) = HeadwaterCenter(stage);
        int sideL0 = StageBL3Container.SideL0;
        var centerPage = stage.GetOrSolveL3Container(cx, cz);
        var basinId = centerPage.SourceBasinId;

        long x0 = WorldGrid.FirstDescendantCoord(cx - HalfPatchPages, 3);
        long z0 = WorldGrid.FirstDescendantCoord(cz - HalfPatchPages, 3);
        var cells = new UnifiedCell2mStatic[Side * Side];
        var water = new UnifiedCell2mDynamic[cells.Length];
        int outlet = -1;
        int high = -1;

        for (int pz = 0; pz < PatchPagesPerAxis; pz++)
        for (int px = 0; px < PatchPagesPerAxis; px++)
        {
            var page = stage.GetOrSolveL3Container(cx - HalfPatchPages + px, cz - HalfPatchPages + pz);
            int baseX = px * sideL0;
            int baseZ = pz * sideL0;
            for (int lz = 0; lz < sideL0; lz++)
            for (int lx = 0; lx < sideL0; lx++)
            {
                int localIdx = lz * sideL0 + lx;
                int gridIdx = (baseZ + lz) * Side + (baseX + lx);
                Meter bedLocalMeters = page.SurfaceElevLocalMeters[localIdx];
                Meter elevAslMeters = bedLocalMeters + terrain.ValleyDatumAslMeters;
                cells[gridIdx] = new UnifiedCell2mStatic(
                    elevAslMeters: elevAslMeters,
                    regolithDepthMeters: page.RegolithDepthMeters[localIdx],
                    normalXFrac: Fraction.Zero,
                    normalYFrac: Fraction.One,
                    normalZFrac: Fraction.Zero,
                    canopyShadeFrac: Fraction.Zero,
                    canopySnowPassFrac: Fraction.One,
                    treeLai: LeafAreaIndex.Zero,
                    rootDepthMeters: Meter.Zero,
                    inBasin: true,
                    d50Meters: page.GrainD50Meters[localIdx]);

                if (outlet < 0 || elevAslMeters < cells[outlet].ElevAslMeters) outlet = gridIdx;
                if (high < 0 || elevAslMeters > cells[high].ElevAslMeters) high = gridIdx;

                water[gridIdx] = new UnifiedCell2mDynamic(
                    snowWaterEquivalentMeters: Meter.Zero,
                    soilWaterMeters: Meter.Zero,
                    surfaceDepthMeters: InitialWaterDepthMeters,
                    cumInfilMeters: Meter.Zero,
                    qxM2PerSec: UnitDischargeM2PerSec.Zero,
                    qzM2PerSec: UnitDischargeM2PerSec.Zero,
                    canopyStoreMeters: Meter.Zero,
                    lossAccumMeters: Meter.Zero);
            }
        }

        var gridBounds = new UnifiedSubBasinGridBounds(
            WorldGrid.CoordMinMeters(WorldGridLevel.L0, x0),
            WorldGrid.CoordMinMeters(WorldGridLevel.L0, z0),
            Side,
            Side,
            WorldGrid.L0Meters);
        var area = AreaM2.SquareMeters(WorldGrid.L0AreaM2.SquareMeters() * Fraction.Of(cells.Length));
        _domain = new UnifiedSubBasinDescriptor(
            basinId,
            gridBounds,
            area,
            cells.Length,
            outlet % Side,
            outlet / Side,
            cells[outlet].ElevAslMeters,
            cells[high].ElevAslMeters,
            cells[outlet].ElevAslMeters,
            Array.Empty<UnifiedOutletFace>());

        _previousHydrology = terrain.Unified2mHydrology;
        _gpu = new GpuWatershedCompute();
        try
        {
            _gpu.LoadSubBasin(new UnifiedBasinStaticGrid(_domain, cells), water);
            _gpu.AdvanceCanonicalMinutes(1, new RockiesWeatherModel(), WorldTimeSeconds.Zero);
            _gpu.PublishResidentHydrology();
            terrain.AttachUnified2mHydrology(_gpu);
        }
        catch
        {
            terrain.AttachUnified2mHydrology(_previousHydrology);
            _gpu.Dispose();
            throw;
        }
    }

    public IEnumerable<(Meter X, Meter Z, WaterSample Flow)> Stations
    {
        get
        {
            for (int z = InteriorMarginCells; z < Side - InteriorMarginCells; z++)
            for (int x = InteriorMarginCells; x < Side - InteriorMarginCells; x++)
            {
                Meter wx = _domain.CellCenterWorldXMeters(x);
                Meter wz = _domain.CellCenterWorldZMeters(z);
                if (!_terrain.TrySampleUnified2mSurfaceWater(wx, wz, out var depth, out var speed, out _, out _)
                    || depth <= Meter.Zero || speed <= MinActiveFlowSpeedMps)
                    continue;
                var flow = _terrain.WaterAt(wx, wz);
                if (flow.IsSubmerged && flow.CurrentSpeedMps > SpeedMps.Zero)
                    yield return (wx, wz, flow);
            }
        }
    }

    public GpuWatershedCompute Gpu => _gpu;

    public void Advance(int minutes, RockiesWeatherModel? weather = null)
    {
        if (minutes <= 0)
            throw new ArgumentOutOfRangeException(nameof(minutes), minutes, "Minutes to advance must be positive.");
        _gpu.AdvanceCanonicalMinutes(minutes, weather ?? new RockiesWeatherModel(), WorldTimeSeconds.Seconds(_elapsedMinutes * 60));
        _elapsedMinutes += minutes;
        _gpu.PublishResidentHydrology();
    }

    public void Dispose()
    {
        if (ReferenceEquals(_terrain.Unified2mHydrology, _gpu))
            _terrain.AttachUnified2mHydrology(_previousHydrology);
        _gpu.Dispose();
    }
}
