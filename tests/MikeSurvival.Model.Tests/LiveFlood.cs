using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>A uniform initial layer at rest drains across a real eroded
/// catchment for one minute on the watershed GPU. Each experiment owns its
/// own bed and water state. The caller owns the terrain.</summary>
internal sealed class LiveFlood : IDisposable
{
    private readonly TerrainField _terrain;
    private readonly GpuWatershedCompute _gpu;
    private readonly UnifiedSubBasinDescriptor _domain;
    private const int Side = 7 * StageBL3Container.SideL0;

    public static (long X, long Z) HeadwaterCenter(StageBCoverageManager stage)
    {
        stage.GetL8SubBasins(Meter.Zero, Meter.Zero, out var basins, out _);
        // Start with a small headwater with no missing upstream inflows.
        // Choose an interior patch near its outlet, keeping a margin for
        // the fine solver, its ghosts and nearby geological footprints.
        foreach (var basin in basins.OrderBy(b => b.TotalGridCellCount))
        {
            var pages = basin.InteriorL3Cells.ToHashSet();
            bool Interior((long X, long Z) center)
            {
                for (int z = -3; z <= 3; z++)
                for (int x = -3; x <= 3; x++)
                    if (!pages.Contains((center.X+x,center.Z+z)) ||
                        !StageBCoverageManager.OwnsPublicPage(basin,center.X+x,center.Z+z)) return false;
                return true;
            }
            long x = basin.OriginL3Ix + basin.PourPointCellX / StageBL3Container.SideL0;
            long z = basin.OriginL3Iz + basin.PourPointCellZ / StageBL3Container.SideL0;
            foreach (var center in pages.Where(Interior)
                         .OrderBy(p => (p.Ix-x)*(p.Ix-x) + (p.Iz-z)*(p.Iz-z))
                         .ThenBy(p => p.Ix).ThenBy(p => p.Iz))
                return center;
        }
        throw new InvalidOperationException("No headwater contains a 7 × 7 page interior.");
    }

    public LiveFlood(TerrainField terrain)
    {
        _terrain = terrain;
        var stage = terrain.LocalFluvialErosion.StageBCoverage;
        var (cx, cz) = HeadwaterCenter(stage);
        var basinId = stage.GetOrSolveL3Container(cx, cz).SourceBasinId;
        long x0 = cx * StageBL3Container.SideL0 - Side/2;
        long z0 = cz * StageBL3Container.SideL0 - Side/2;
        var cells = new UnifiedCell2mStatic[Side*Side];
        var water = new UnifiedCell2mDynamic[cells.Length];
        int outlet = 0, high = 0;
        for (int z = 0; z < Side; z++)
        for (int x = 0; x < Side; x++)
        {
            Assert.True(stage.TrySampleCarved2mCell(x + x0, z + z0, out var bed, out var soil));
            int i = z*Side+x;
            int side = StageBL3Container.SideL0;
            var page = stage.GetOrSolveL3Container(cx-3+x/side, cz-3+z/side);
            cells[i] = new UnifiedCell2mStatic(bed + terrain.ValleyDatumAslMeters, soil,
                Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero, Fraction.One,
                LeafAreaIndex.Zero, Meter.Zero, true, page.GrainD50Meters[(z%side)*side+x%side]);
            if (bed < cells[outlet].ElevAslMeters - terrain.ValleyDatumAslMeters) outlet = i;
            if (bed > cells[high].ElevAslMeters - terrain.ValleyDatumAslMeters) high = i;
            water[i] = new UnifiedCell2mDynamic(Meter.Zero, Meter.Zero, Meter.Create(0.08),
                Meter.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);
        }
        var area = AreaM2.SquareMeters(4*cells.Length);
        _domain = new UnifiedSubBasinDescriptor(basinId,
            Meter.Create(2*x0-1), Meter.Create(2*z0-1), Side, Side, WorldGrid.L0Meters,
            area, area, cells.Length, outlet%Side, outlet/Side, cells[outlet].ElevAslMeters,
            cells[high].ElevAslMeters, cells[outlet].ElevAslMeters);
        _gpu = new GpuWatershedCompute();
        try
        {
            _gpu.LoadSubBasin(new UnifiedBasinStaticGrid(_domain, cells), water);
            _gpu.AdvanceCanonicalMinutes(1, new RockiesWeatherModel(), WorldTimeSeconds.Seconds(0));
            _gpu.PublishResidentHydrology();
            terrain.AttachUnified2mHydrology(_gpu);
        }
        catch
        {
            _gpu.Dispose();
            throw;
        }
    }

    public IEnumerable<(Meter X, Meter Z, WaterSample Flow)> Stations
    {
        get
        {
            const int margin = 40;
            for (int z = margin; z < Side-margin; z++)
            for (int x = margin; x < Side-margin; x++)
            {
                Meter wx = _domain.CellCenterWorldXMeters(x), wz = _domain.CellCenterWorldZMeters(z);
                if (!_terrain.TrySampleUnified2mSurfaceWater(wx, wz, out var depth, out var speed, out _, out _)
                    || depth <= Meter.Zero || speed <= SpeedMps.Mps(Fraction.Of(0.1))) continue;
                var flow = _terrain.WaterAt(wx, wz);
                if (flow.IsSubmerged && flow.CurrentSpeedMps > SpeedMps.Zero) yield return (wx, wz, flow);
            }
        }
    }

    public GpuWatershedCompute Gpu => _gpu;
    private int _minute = 1;

    public void Advance(int minutes, RockiesWeatherModel? weather = null)
    {
        _gpu.AdvanceCanonicalMinutes(minutes, weather ?? new RockiesWeatherModel(), WorldTimeSeconds.Seconds(_minute * 60));
        _minute += minutes;
        _gpu.PublishResidentHydrology();
    }

    public void Dispose()
    {
        if (ReferenceEquals(_terrain.Unified2mHydrology, _gpu))
            _terrain.AttachUnified2mHydrology(null);
        _gpu.Dispose();
    }
}
