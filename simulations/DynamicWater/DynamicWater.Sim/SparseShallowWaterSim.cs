using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace DynamicWater.Sim;

/// <summary>
/// Sparse, active-block 2D shallow-water solver (Audusse et al. 2004 hydrostatic reconstruction +
/// HLL Riemann flux + semi-implicit Manning bed friction) on 16 m × 16 m sparse blocks.
/// Supports:
/// - Exact mass and momentum conservation (fast rivers fill depressions faster and pile higher against obstacles)
/// - Exact well-balanced lake-at-rest over steep uneven beds and partial edge barriers
/// - Edge-blocked thin logs with optional under-log porosity/leakage
/// - Solid boulders and live bed digging/raising
/// - Automatic wet-front block allocation and equilibrium sleep/wake
/// - Per-cell Froude number, hydraulic-jump convergence, and 3D turbulence particle emitters
/// </summary>
public sealed class SparseShallowWaterSim
{
    public const double GravityMps2 = 9.80665;
    private const double DryEpsMeters = 1e-7;
    private const double DesingEpsMeters = 0.006;
    private const double DesingEps4 = DesingEpsMeters * DesingEpsMeters * DesingEpsMeters * DesingEpsMeters;
    private const double WakeDepthThresholdMeters = 0.0015;
    private const double SleepDeltaThresholdMeters = 3.5e-5;
    private const double SleepSettleSeconds = 2.2;
    private const double NoWeirSentinel = -1e9;

    // Watershed hydrology & fluvial morphodynamics constants (grounded in primary literature):
    // Hock (1999, 2003) degree-day + radiation snowmelt parameters
    private const double DdfMmPerDayC = 4.5;
    private const double ASnowMeltMmPerDayCWPerM2 = 0.008;
    // Rawls et al. (1983) sandy loam Green-Ampt infiltration parameters
    private const double SoilKsMps = 1.09e-2 / 3600.0;
    private const double SoilEffectivePorosityFrac = 0.412;
    private const double SoilSuctionHeadMeters = 0.1101;
    // Freeze & Cherry (1979) / Wigmosta et al. (1994) DHSVM lateral Darcy conductivity
    private const double SoilKLatMps = 1.0 / 3600.0;
    // Wong & Parker (2006), Parker (1990), Wu & Wang (2006), Julien (2010) sediment parameters
    private const double BaseD50Meters = 0.008;
    private const double SedimentSpecificGravity = 2.65;
    private const double SedimentPorosityFrac = 0.35;
    private const double CriticalShieldsTauStar = 0.0495;
    private static readonly double TanSoilRepose = Math.Tan(32.0 * Math.PI / 180.0);

    public double CellSizeMeters { get; }
    public int BlockCells { get; }
    public double BlockSpanMeters => BlockCells * CellSizeMeters;
    public double ManningN { get; set; } = 0.042;
    public double SeepageEvapMetersPerSec { get; set; } = 0.0;
    public double MinDomainXMeters { get; }
    public double MaxDomainXMeters { get; }
    public double MinDomainZMeters { get; }
    public double MaxDomainZMeters { get; }
    public bool OpenOutflowMaxX { get; set; } = true;
    public bool EnableSleep { get; set; } = true;

    public double SimTimeSeconds { get; private set; }
    public SimStats LastStats { get; private set; }
    public int BedRevision { get; private set; }
    public int ObstacleRevision { get; private set; }
    public int ExhumedBoulderCount { get; private set; }
    public double TotalInflowVolumeM3 { get; private set; }
    public double TotalOutflowVolumeM3 { get; private set; }
    public double LastOutflowM3PerSec { get; private set; }

    public bool WatershedEnabled { get; private set; }
    public bool CarvingEnabled { get; set; }
    public double Morfac { get; set; } = 1.0;
    public double WeatherTimeScale { get; set; } = 1.0;
    public RockiesSpringWeather? Weather { get; private set; }
    public UncarvedWatershedTerrain? WatershedTerrain { get; private set; }
    public IGeologyField? Geology { get; private set; }
    public IWeatherDriver? WeatherDriver { get; private set; }

    private readonly Func<double, double, double> _baseTerrain;
    private readonly Dictionary<(int Bx, int Bz), WaterBlock> _blocks = new();
    private readonly List<WaterBlock> _awakeList = new();
    private readonly List<(int Bx, int Bz)> _pendingWakes = new();
    private readonly List<LogObstacle> _logs = new();
    private readonly List<BoulderObstacle> _boulders = new();
    private readonly List<BuriedBoulder> _trackedBoulders = new();
    private readonly List<InflowSource> _inflows = new();
    private int _nextObstacleId = 1;
    private double _pendingBedRevisionDeltaMeters;

    public IReadOnlyList<LogObstacle> Logs => _logs;
    public IReadOnlyList<BoulderObstacle> Boulders => _boulders;
    public IReadOnlyList<InflowSource> Inflows => _inflows;

    public SparseShallowWaterSim(
        Func<double, double, double> baseTerrainMeters,
        double cellSizeMeters = 0.25,
        int blockCells = 64,
        double minDomainXMeters = 0.0,
        double maxDomainXMeters = 64.0,
        double minDomainZMeters = 0.0,
        double maxDomainZMeters = 48.0)
    {
        _baseTerrain = baseTerrainMeters ?? throw new ArgumentNullException(nameof(baseTerrainMeters));
        CellSizeMeters = cellSizeMeters;
        BlockCells = blockCells;
        MinDomainXMeters = minDomainXMeters;
        MaxDomainXMeters = maxDomainXMeters;
        MinDomainZMeters = minDomainZMeters;
        MaxDomainZMeters = maxDomainZMeters;
    }

    public void SetInflows(params InflowSource[] sources)
    {
        _inflows.Clear();
        if (sources != null)
            _inflows.AddRange(sources);
        for (int i = 0; i < _inflows.Count; i++)
            EnsureBlocksInBounds(
                _inflows[i].CenterXMeters - _inflows[i].HalfWidthMeters - 2.0,
                _inflows[i].CenterZMeters - _inflows[i].HalfWidthMeters - 2.0,
                _inflows[i].CenterXMeters + _inflows[i].HalfWidthMeters + 2.0,
                _inflows[i].CenterZMeters + _inflows[i].HalfWidthMeters + 2.0,
                wake: true);
    }

    /// <summary>Updates the discharge of the first inflow source (for live interactive flow tuning).</summary>
    public void SetPrimaryInflowDischarge(double dischargeM3PerSec)
    {
        if (_inflows.Count == 0) return;
        InflowSource s = _inflows[0];
        _inflows[0] = new InflowSource(s.CenterXMeters, s.CenterZMeters, s.HalfWidthMeters, Math.Max(0.0, dischargeM3PerSec));
        WakeAllBlocks();
    }

    /// <summary>
    /// Enables distributed spring watershed hydrology (snowmelt, rain/snow phase, Green-Ampt infiltration,
    /// lateral Darcy subsurface seepage + Dunne exfiltration) and optional fluvial carving (Wong-Parker bedload,
    /// Parker armoring, Sklar-Dietrich bedrock abrasion, and 32-degree wet soil bank slumping).
    /// </summary>
    public void EnableWatershedMode(
        UncarvedWatershedTerrain terrain,
        RockiesSpringWeather weather,
        bool enableCarving = true,
        double morfac = 200.0,
        double weatherTimeScale = 600.0,
        double initialSubsurfaceSaturationFrac = 0.0,
        bool initializeSnowpack = true)
    {
        WatershedTerrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        Weather = weather ?? throw new ArgumentNullException(nameof(weather));
        Geology = null;
        WeatherDriver = null;
        _trackedBoulders.Clear();
        ExhumedBoulderCount = 0;

        WatershedEnabled = true;
        CarvingEnabled = enableCarving;
        Morfac = Math.Max(0.0, morfac);
        WeatherTimeScale = Math.Max(0.0, weatherTimeScale);
        EnableSleep = false;

        EnsureBlocksInBounds(MinDomainXMeters, MinDomainZMeters, MaxDomainXMeters, MaxDomainZMeters, wake: true);
        double satInit = Math.Clamp(initialSubsurfaceSaturationFrac, 0.0, 1.0);
        foreach (WaterBlock blk in _blocks.Values)
        {
            InitializeWatershedBlock(blk, terrain, satInit, initializeSnowpack);
            blk.Wake();
        }
        BedRevision++;
    }

    /// <summary>
    /// Enables decoupled geology + full-year weather watershed simulation:
    /// spatially varying bedrock tensile strength, fracture traces, grain D50, effective ASL elevation,
    /// Hock (1999/2003) snowmelt, Sturm (2010) snow depth density, and Shobe et al. (2016) live boulder exhumation.
    /// </summary>
    public void EnableGeologyWatershedMode(
        IGeologyField geology,
        IWeatherDriver weather,
        double initialSubsurfaceSatFrac = 0.65,
        bool seedSpringSnowpack = true)
    {
        Geology = geology ?? throw new ArgumentNullException(nameof(geology));
        WeatherDriver = weather ?? throw new ArgumentNullException(nameof(weather));
        WatershedTerrain = null;
        Weather = null;

        WatershedEnabled = true;
        CarvingEnabled = true;
        EnableSleep = false;

        _logs.Clear();
        _boulders.Clear();
        _trackedBoulders.Clear();
        ExhumedBoulderCount = 0;

        EnsureBlocksInBounds(MinDomainXMeters, MinDomainZMeters, MaxDomainXMeters, MaxDomainZMeters, wake: true);
        double satInit = Math.Clamp(initialSubsurfaceSatFrac, 0.0, 1.0);
        foreach (WaterBlock blk in _blocks.Values)
        {
            Array.Clear(blk.BedDeltaMeters, 0, blk.BedDeltaMeters.Length);
            Array.Clear(blk.BoulderLiftMeters, 0, blk.BoulderLiftMeters.Length);
            Array.Fill(blk.FaceXWeirMeters, NoWeirSentinel);
            Array.Fill(blk.FaceXOpenFrac, 1.0);
            Array.Fill(blk.FaceZWeirMeters, NoWeirSentinel);
            Array.Fill(blk.FaceZOpenFrac, 1.0);
            InitializeGeologyWatershedBlock(blk, geology, weather, satInit, seedSpringSnowpack);
            blk.Wake();
        }

        IReadOnlyList<BuriedBoulder> sourceBoulders = geology.BuriedBoulders;
        for (int i = 0; i < sourceBoulders.Count; i++)
        {
            BuriedBoulder src = sourceBoulders[i];
            double initialBed = SampleBedElevationMeters(src.XMeters, src.ZMeters);
            bool preActive = src.IsExhumed || src.TopElevMeters > initialBed + 0.10;
            var copy = new BuriedBoulder(
                src.Id,
                src.XMeters,
                src.ZMeters,
                src.BaseElevMeters,
                src.RadiusMeters,
                src.HeightMeters,
                isExhumed: preActive);
            _trackedBoulders.Add(copy);

            if (preActive)
            {
                double protrudingHeight = Math.Clamp(copy.TopElevMeters - initialBed, 0.14, copy.HeightMeters);
                AddBoulder(copy.XMeters, copy.ZMeters, copy.RadiusMeters, protrudingHeight);
                ExhumedBoulderCount++;
            }
        }

        BedRevision++;
        ObstacleRevision++;
    }

    /// <summary>Sets snow SWE, soil thickness, subsurface water, or bedrock at all cells in a circular footprint (primarily for verification tests).</summary>
    public void ConfigureWatershedCircle(
        double centerXMeters,
        double centerZMeters,
        double radiusMeters,
        double? snowSweMeters = null,
        double? soilThicknessMeters = null,
        double? subsurfaceWaterMeters = null,
        double? bedrockElevMeters = null)
    {
        if (!WatershedEnabled)
            throw new InvalidOperationException("Watershed mode must be enabled before configuring watershed cells.");

        EnsureBlocksInBounds(
            centerXMeters - radiusMeters - CellSizeMeters,
            centerZMeters - radiusMeters - CellSizeMeters,
            centerXMeters + radiusMeters + CellSizeMeters,
            centerZMeters + radiusMeters + CellSizeMeters,
            wake: true);

        double rSq = radiusMeters * radiusMeters;
        ForEachCellInBounds(
            centerXMeters - radiusMeters, centerZMeters - radiusMeters,
            centerXMeters + radiusMeters, centerZMeters + radiusMeters,
            (blk, lx, lz, wx, wz) =>
            {
                double dx = wx - centerXMeters;
                double dz = wz - centerZMeters;
                if (dx * dx + dz * dz > rSq) return;

                int c = lz * BlockCells + lx;
                if (snowSweMeters.HasValue) blk.SnowSweMeters![c] = Math.Max(0.0, snowSweMeters.Value);
                if (bedrockElevMeters.HasValue) blk.BedrockElevMeters![c] = bedrockElevMeters.Value;
                if (soilThicknessMeters.HasValue)
                {
                    double s = Math.Max(0.0, soilThicknessMeters.Value);
                    blk.SoilThicknessMeters![c] = s;
                    blk.InitialSoilThicknessMeters![c] = s;
                }
                if (subsurfaceWaterMeters.HasValue)
                {
                    double sub = Math.Max(0.0, subsurfaceWaterMeters.Value);
                    blk.SubsurfaceWaterMeters![c] = sub;
                    blk.CumulativeInfiltrationMeters![c] = sub;
                }

                blk.BaseBedMeters[c] = blk.BedrockElevMeters![c] + blk.SoilThicknessMeters![c];
                blk.BedMeters[c] = blk.BaseBedMeters[c] + blk.BedDeltaMeters[c] + blk.BoulderLiftMeters[c];
                blk.Wake();
            });
        BedRevision++;
    }

    /// <summary>Allocates blocks covering a world rectangle (optional; wet fronts also allocate automatically).</summary>
    public void EnsureBlocksInBounds(double minX, double minZ, double maxX, double maxZ, bool wake = false)
    {
        int bx0 = WorldToBlockCoord(Math.Max(minX, MinDomainXMeters));
        int bx1 = WorldToBlockCoord(Math.Min(maxX, MaxDomainXMeters - 1e-6));
        int bz0 = WorldToBlockCoord(Math.Max(minZ, MinDomainZMeters));
        int bz1 = WorldToBlockCoord(Math.Min(maxZ, MaxDomainZMeters - 1e-6));
        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                if (!IsBlockInDomain(bx, bz)) continue;
                WaterBlock blk = GetOrCreateBlock(bx, bz);
                if (wake) blk.Wake();
            }
        }
    }

    public void WakeAllBlocks()
    {
        foreach (WaterBlock blk in _blocks.Values)
            blk.Wake();
    }

    /// <summary>Adds water volume uniformly over a circular footprint (useful for pond/dam tests).</summary>
    public void AddWaterVolume(double centerXMeters, double centerZMeters, double radiusMeters, double depthMeters)
    {
        if (depthMeters <= 0.0 || radiusMeters <= 0.0) return;
        EnsureBlocksInBounds(
            centerXMeters - radiusMeters - CellSizeMeters,
            centerZMeters - radiusMeters - CellSizeMeters,
            centerXMeters + radiusMeters + CellSizeMeters,
            centerZMeters + radiusMeters + CellSizeMeters,
            wake: true);

        double rSq = radiusMeters * radiusMeters;
        ForEachCellInBounds(
            centerXMeters - radiusMeters, centerZMeters - radiusMeters,
            centerXMeters + radiusMeters, centerZMeters + radiusMeters,
            (blk, lx, lz, wx, wz) =>
            {
                double dx = wx - centerXMeters;
                double dz = wz - centerZMeters;
                if (dx * dx + dz * dz <= rSq)
                {
                    int idx = lz * BlockCells + lx;
                    blk.DepthMeters[idx] += depthMeters;
                    blk.Wake();
                }
            });
    }

    /// <summary>Fills all cells inside a world rectangle up to a flat water surface elevation (for lake-at-rest tests).</summary>
    public void FillToSurfaceElevation(double minX, double minZ, double maxX, double maxZ, double surfaceElevMeters)
    {
        EnsureBlocksInBounds(minX, minZ, maxX, maxZ, wake: true);
        ForEachCellInBounds(minX, minZ, maxX, maxZ, (blk, lx, lz, wx, wz) =>
        {
            int idx = lz * BlockCells + lx;
            double d = surfaceElevMeters - blk.BedMeters[idx];
            if (d > 0.0)
            {
                blk.DepthMeters[idx] = d;
                blk.QxM2PerSec[idx] = 0.0;
                blk.QzM2PerSec[idx] = 0.0;
                blk.Wake();
            }
        });
    }

    /// <summary>Smoothly digs (delta &lt; 0) or raises (delta &gt; 0) the terrain bed in a brush radius.</summary>
    public void ModifyBed(double centerXMeters, double centerZMeters, double radiusMeters, double deltaMeters)
    {
        if (radiusMeters <= 0.0 || Math.Abs(deltaMeters) < 1e-6) return;
        EnsureBlocksInBounds(
            centerXMeters - radiusMeters - 2.0,
            centerZMeters - radiusMeters - 2.0,
            centerXMeters + radiusMeters + 2.0,
            centerZMeters + radiusMeters + 2.0,
            wake: true);

        double invR = 1.0 / radiusMeters;
        ForEachCellInBounds(
            centerXMeters - radiusMeters, centerZMeters - radiusMeters,
            centerXMeters + radiusMeters, centerZMeters + radiusMeters,
            (blk, lx, lz, wx, wz) =>
            {
                double dist = Math.Sqrt((wx - centerXMeters) * (wx - centerXMeters) + (wz - centerZMeters) * (wz - centerZMeters));
                if (dist >= radiusMeters) return;
                double u = 1.0 - dist * invR;
                double weight = u * u * (3.0 - 2.0 * u);
                int idx = lz * BlockCells + lx;
                blk.BedDeltaMeters[idx] += deltaMeters * weight;
                blk.BedMeters[idx] = blk.BaseBedMeters[idx] + blk.BedDeltaMeters[idx] + blk.BoulderLiftMeters[idx];
                blk.Wake();
            });

        ReapplyAllObstaclesInBounds(
            centerXMeters - radiusMeters - 2.0, centerZMeters - radiusMeters - 2.0,
            centerXMeters + radiusMeters + 2.0, centerZMeters + radiusMeters + 2.0);
        BedRevision++;
    }

    /// <summary>
    /// Places a log across (x0, z0)-(x1, z1) using cell-edge weir blocking + optional under-log gap leakage.
    /// Water stays wet right up against the upstream bark and backs up until spilling around the ends or over the crest.
    /// </summary>
    public LogObstacle AddLog(
        double startXMeters, double startZMeters,
        double endXMeters, double endZMeters,
        double radiusMeters = 0.24,
        double underGapFrac = 0.0)
    {
        underGapFrac = Math.Clamp(underGapFrac, 0.0, 0.50);
        double minX = Math.Min(startXMeters, endXMeters) - radiusMeters - 2.0;
        double maxX = Math.Max(startXMeters, endXMeters) + radiusMeters + 2.0;
        double minZ = Math.Min(startZMeters, endZMeters) - radiusMeters - 2.0;
        double maxZ = Math.Max(startZMeters, endZMeters) + radiusMeters + 2.0;
        EnsureBlocksInBounds(minX, minZ, maxX, maxZ, wake: true);

        // Compute log axis center elevation seated cleanly on the lowest bed point along its span
        // so logs bridging across recessed creeks rest on the creek floor instead of floating in air.
        double minBed = double.MaxValue;
        const int samples = 9;
        for (int i = 0; i < samples; i++)
        {
            double f = i / (double)(samples - 1);
            double sx = startXMeters + (endXMeters - startXMeters) * f;
            double sz = startZMeters + (endZMeters - startZMeters) * f;
            double b = SampleBedElevationMeters(sx, sz);
            if (b < minBed) minBed = b;
        }
        double gapLift = underGapFrac * radiusMeters * 0.55;
        double centerY = minBed + radiusMeters * 0.72 + gapLift;

        var log = new LogObstacle(
            _nextObstacleId++,
            startXMeters, startZMeters,
            endXMeters, endZMeters,
            radiusMeters, underGapFrac, centerY);
        _logs.Add(log);
        RasterizeLogOntoEdges(log);
        ObstacleRevision++;
        return log;
    }

    /// <summary>
    /// Places a solid rock/boulder (submerged pour-over or emergent rock) by raising the local bed dome.
    /// </summary>
    public BoulderObstacle AddBoulder(
        double centerXMeters, double centerZMeters,
        double radiusMeters = 0.95,
        double heightMeters = 0.55)
    {
        EnsureBlocksInBounds(
            centerXMeters - radiusMeters - 2.0,
            centerZMeters - radiusMeters - 2.0,
            centerXMeters + radiusMeters + 2.0,
            centerZMeters + radiusMeters + 2.0,
            wake: true);

        double baseBed = SampleBedElevationMeters(centerXMeters, centerZMeters);
        var boulder = new BoulderObstacle(
            _nextObstacleId++,
            centerXMeters, centerZMeters,
            radiusMeters, heightMeters, baseBed);
        _boulders.Add(boulder);
        RebuildBoulderLiftsInBounds(
            centerXMeters - radiusMeters - 1.0, centerZMeters - radiusMeters - 1.0,
            centerXMeters + radiusMeters + 1.0, centerZMeters + radiusMeters + 1.0);
        BedRevision++;
        ObstacleRevision++;
        return boulder;
    }

    /// <summary>Removes the nearest log or boulder within maxRadiusMeters of (x, z).</summary>
    public bool RemoveNearestObstacle(double xMeters, double zMeters, double maxRadiusMeters = 2.5)
    {
        double bestDist = maxRadiusMeters;
        int bestLogIdx = -1;
        int bestBoulderIdx = -1;

        for (int i = 0; i < _logs.Count; i++)
        {
            double d = DistPointToSegment(_logs[i].StartXMeters, _logs[i].StartZMeters, _logs[i].EndXMeters, _logs[i].EndZMeters, xMeters, zMeters);
            if (d < bestDist)
            {
                bestDist = d;
                bestLogIdx = i;
                bestBoulderIdx = -1;
            }
        }
        for (int i = 0; i < _boulders.Count; i++)
        {
            double dx = _boulders[i].CenterXMeters - xMeters;
            double dz = _boulders[i].CenterZMeters - zMeters;
            double d = Math.Sqrt(dx * dx + dz * dz);
            if (d < bestDist)
            {
                bestDist = d;
                bestBoulderIdx = i;
                bestLogIdx = -1;
            }
        }

        if (bestLogIdx >= 0)
        {
            LogObstacle removed = _logs[bestLogIdx];
            _logs.RemoveAt(bestLogIdx);
            ReapplyAllObstaclesInBounds(
                Math.Min(removed.StartXMeters, removed.EndXMeters) - removed.RadiusMeters - 2.0,
                Math.Min(removed.StartZMeters, removed.EndZMeters) - removed.RadiusMeters - 2.0,
                Math.Max(removed.StartXMeters, removed.EndXMeters) + removed.RadiusMeters + 2.0,
                Math.Max(removed.StartZMeters, removed.EndZMeters) + removed.RadiusMeters + 2.0);
            ObstacleRevision++;
            return true;
        }
        if (bestBoulderIdx >= 0)
        {
            BoulderObstacle removed = _boulders[bestBoulderIdx];
            _boulders.RemoveAt(bestBoulderIdx);
            RebuildBoulderLiftsInBounds(
                removed.CenterXMeters - removed.RadiusMeters - 1.5,
                removed.CenterZMeters - removed.RadiusMeters - 1.5,
                removed.CenterXMeters + removed.RadiusMeters + 1.5,
                removed.CenterZMeters + removed.RadiusMeters + 1.5);
            BedRevision++;
            ObstacleRevision++;
            return true;
        }
        return false;
    }

    public void ClearAllObstaclesAndBedEdits()
    {
        _logs.Clear();
        _boulders.Clear();
        foreach (WaterBlock blk in _blocks.Values)
        {
            Array.Clear(blk.BedDeltaMeters, 0, blk.BedDeltaMeters.Length);
            Array.Clear(blk.BoulderLiftMeters, 0, blk.BoulderLiftMeters.Length);
            Array.Copy(blk.BaseBedMeters, blk.BedMeters, blk.BedMeters.Length);
            Array.Fill(blk.FaceXWeirMeters, NoWeirSentinel);
            Array.Fill(blk.FaceXOpenFrac, 1.0);
            Array.Fill(blk.FaceZWeirMeters, NoWeirSentinel);
            Array.Fill(blk.FaceZOpenFrac, 1.0);
            blk.Wake();
        }
        BedRevision++;
        ObstacleRevision++;
    }

    /// <summary>Advances the dynamic shallow-water simulation by deltaSeconds using CFL-adaptive substeps.</summary>
    public void Step(double deltaSeconds)
    {
        if (deltaSeconds <= 0.0) return;
        var sw = Stopwatch.StartNew();

        int totalSubsteps = 0;
        if (WatershedEnabled)
        {
            double maxMacroFromWeather = WeatherTimeScale > 1.0
                ? Math.Clamp(360.0 / WeatherTimeScale, 0.01, 0.05)
                : 0.05;
            double macroRemaining = deltaSeconds;
            while (macroRemaining > 1e-6)
            {
                double dtMacro = Math.Min(macroRemaining, maxMacroFromWeather);
                StepWatershedSources(dtMacro);
                totalSubsteps += StepHydraulics(dtMacro);
                if (CarvingEnabled && Morfac > 0.0)
                    StepFluvialCarving(dtMacro);
                macroRemaining -= dtMacro;
            }
        }
        else
        {
            totalSubsteps = StepHydraulics(deltaSeconds);
        }

        sw.Stop();
        UpdateStats(sw.Elapsed.TotalMilliseconds, totalSubsteps);
    }

    private int StepHydraulics(double deltaSeconds)
    {
        double remaining = deltaSeconds;
        int substeps = 0;
        const int maxSubsteps = 32;

        while (remaining > 1e-6 && substeps < maxSubsteps)
        {
            _awakeList.Clear();
            double globalMaxWaveSpeed = 0.25;
            foreach (WaterBlock blk in _blocks.Values)
            {
                if (!blk.IsAwake && EnableSleep) continue;
                _awakeList.Add(blk);
                if (blk.MaxWaveSpeedMps > globalMaxWaveSpeed)
                    globalMaxWaveSpeed = blk.MaxWaveSpeedMps;
            }

            if (_awakeList.Count == 0 && _inflows.Count == 0)
                break;

            // Keep blocks covering inflows awake whenever discharge > 0.
            if (_inflows.Count > 0)
            {
                for (int i = 0; i < _inflows.Count; i++)
                {
                    if (_inflows[i].DischargeM3PerSec <= 0.0) continue;
                    int bx = WorldToBlockCoord(_inflows[i].CenterXMeters);
                    int bz = WorldToBlockCoord(_inflows[i].CenterZMeters);
                    if (_blocks.TryGetValue((bx, bz), out WaterBlock? b) && !b.IsAwake)
                    {
                        b.Wake();
                        _awakeList.Add(b);
                    }
                }
            }

            if (_awakeList.Count == 0)
                break;

            // 2D unsplit positivity-preserving CFL bound: dt <= 0.24 * dx / max(|v| + sqrt(g*h)).
            double cflDt = 0.24 * CellSizeMeters / Math.Max(0.25, globalMaxWaveSpeed);
            double dt = Math.Min(remaining, Math.Clamp(cflDt, 0.002, 0.05));

            ApplyInflows(dt);
            StepAwakeBlocks(dt);

            SimTimeSeconds += dt;
            remaining -= dt;
            substeps++;
        }
        return substeps;
    }

    public DynamicWaterSample SampleAt(double xMeters, double zMeters)
    {
        int bx = WorldToBlockCoord(xMeters);
        int bz = WorldToBlockCoord(zMeters);
        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
            return new DynamicWaterSample(_baseTerrain(xMeters, zMeters), 0.0, 0.0, 0.0, 0.0, 0.0);

        double fx = (xMeters - blk.OriginXMeters) / CellSizeMeters - 0.5;
        double fz = (zMeters - blk.OriginZMeters) / CellSizeMeters - 0.5;
        int lx = Math.Clamp((int)Math.Round(fx), 0, BlockCells - 1);
        int lz = Math.Clamp((int)Math.Round(fz), 0, BlockCells - 1);
        int idx = lz * BlockCells + lx;
        double h = blk.DepthMeters[idx];
        DesingularizeVel(h, blk.QxM2PerSec[idx], blk.QzM2PerSec[idx], out double vx, out double vz);
        return new DynamicWaterSample(
            blk.BedMeters[idx],
            h,
            vx,
            vz,
            blk.Froude[idx],
            blk.Turbulence[idx]);
    }

    public double SampleBedElevationMeters(double xMeters, double zMeters)
    {
        int bx = WorldToBlockCoord(xMeters);
        int bz = WorldToBlockCoord(zMeters);
        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
            return _baseTerrain(xMeters, zMeters);
        int lx = Math.Clamp((int)Math.Floor((xMeters - blk.OriginXMeters) / CellSizeMeters), 0, BlockCells - 1);
        int lz = Math.Clamp((int)Math.Floor((zMeters - blk.OriginZMeters) / CellSizeMeters), 0, BlockCells - 1);
        return blk.BedMeters[lz * BlockCells + lx];
    }

    /// <summary>Computes total water volume (m^3) across all allocated blocks for exact mass-conservation verification.</summary>
    public double ComputeTotalVolumeM3()
    {
        double cellArea = CellSizeMeters * CellSizeMeters;
        double sum = 0.0;
        foreach (WaterBlock blk in _blocks.Values)
        {
            double[] d = blk.DepthMeters;
            for (int i = 0; i < d.Length; i++)
                sum += d[i];
        }
        return sum * cellArea;
    }

    /// <summary>Collects all currently turbulent water cells to drive 3D spray, splash, and boil particles.</summary>
    public void CollectTurbulenceEmitters(List<TurbulenceEmitter> dest, float minIntensityFrac = 0.18f)
    {
        dest.Clear();
        double halfCell = CellSizeMeters * 0.5;
        foreach (WaterBlock blk in _blocks.Values)
        {
            if (blk.TurbulentCellCount == 0) continue;
            int n = BlockCells;
            for (int lz = 0; lz < n; lz++)
            {
                int row = lz * n;
                double wz = blk.OriginZMeters + lz * CellSizeMeters + halfCell;
                for (int lx = 0; lx < n; lx++)
                {
                    int idx = row + lx;
                    float turb = (float)blk.Turbulence[idx];
                    if (turb < minIntensityFrac) continue;
                    double h = blk.DepthMeters[idx];
                    if (h < 0.012) continue;

                    double wx = blk.OriginXMeters + lx * CellSizeMeters + halfCell;
                    double wy = blk.BedMeters[idx] + h;
                    DesingularizeVel(h, blk.QxM2PerSec[idx], blk.QzM2PerSec[idx], out double vx, out double vz);

                    // Upward ejection velocity scales with hydraulic-jump intensity and local flow speed.
                    double spd = Math.Sqrt(vx * vx + vz * vz);
                    double vy = 0.35 + 0.65 * spd * turb + (blk.IsJumpCell[idx] ? 0.45 : 0.0);
                    dest.Add(new TurbulenceEmitter(
                        (float)wx, (float)wy, (float)wz,
                        (float)vx, (float)vy, (float)vz,
                        turb,
                        (float)blk.Froude[idx],
                        blk.IsJumpCell[idx]));
                }
            }
        }
    }

    /// <summary>Copies a dense grid snapshot over [minX..maxX] × [minZ..maxZ] for fast Godot mesh/texture upload.</summary>
    public void CopyFieldRect(
        double minX, double minZ, int cellsX, int cellsZ,
        float[] bedOut, float[] depthOut, float[] velXOut, float[] velZOut, float[] turbOut)
    {
        double halfCell = CellSizeMeters * 0.5;
        for (int iz = 0; iz < cellsZ; iz++)
        {
            double wz = minZ + iz * CellSizeMeters + halfCell;
            int bz = WorldToBlockCoord(wz);
            int row = iz * cellsX;
            for (int ix = 0; ix < cellsX; ix++)
            {
                double wx = minX + ix * CellSizeMeters + halfCell;
                int bx = WorldToBlockCoord(wx);
                int dst = row + ix;
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
                {
                    int lx = Math.Clamp((int)Math.Floor((wx - blk.OriginXMeters) / CellSizeMeters), 0, BlockCells - 1);
                    int lz = Math.Clamp((int)Math.Floor((wz - blk.OriginZMeters) / CellSizeMeters), 0, BlockCells - 1);
                    int src = lz * BlockCells + lx;
                    double h = blk.DepthMeters[src];
                    DesingularizeVel(h, blk.QxM2PerSec[src], blk.QzM2PerSec[src], out double vx, out double vz);
                    bedOut[dst] = (float)blk.BedMeters[src];
                    depthOut[dst] = (float)h;
                    velXOut[dst] = (float)vx;
                    velZOut[dst] = (float)vz;
                    turbOut[dst] = (float)blk.Turbulence[src];
                }
                else
                {
                    bedOut[dst] = (float)_baseTerrain(wx, wz);
                    depthOut[dst] = 0f;
                    velXOut[dst] = 0f;
                    velZOut[dst] = 0f;
                    turbOut[dst] = 0f;
                }
            }
        }
    }

    /// <summary>Returns allocated sparse block bounds and sleep/wake state for debug visualization.</summary>
    public void CollectBlockStates(List<(double MinX, double MinZ, double Span, bool IsAwake, int WetCells)> dest)
    {
        dest.Clear();
        foreach (WaterBlock blk in _blocks.Values)
            dest.Add((blk.OriginXMeters, blk.OriginZMeters, BlockSpanMeters, blk.IsAwake, blk.WetCellCount));
    }

    /// <summary>Samples visual terrain layer state at a world (X, Z) point.</summary>
    public void SampleTerrainVisualCell(
        double wx,
        double wz,
        out float bedY,
        out float snowDepthMeters,
        out float soilThicknessMeters,
        out float armorFrac,
        out float depositMeters,
        out float wetnessFrac)
    {
        int bx = WorldToBlockCoord(wx);
        int bz = WorldToBlockCoord(wz);
        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
        {
            bedY = (float)_baseTerrain(wx, wz);
            snowDepthMeters = 0f;
            soilThicknessMeters = 1f;
            armorFrac = 0f;
            depositMeters = 0f;
            wetnessFrac = 0f;
            return;
        }

        int lx = Math.Clamp((int)Math.Floor((wx - blk.OriginXMeters) / CellSizeMeters), 0, BlockCells - 1);
        int lz = Math.Clamp((int)Math.Floor((wz - blk.OriginZMeters) / CellSizeMeters), 0, BlockCells - 1);
        int c = lz * BlockCells + lx;
        bedY = (float)blk.BedMeters[c];

        if (!blk.HasWatershedData)
        {
            snowDepthMeters = 0f;
            soilThicknessMeters = 1f;
            armorFrac = 0f;
            depositMeters = 0f;
            wetnessFrac = blk.DepthMeters[c] > 0.002 ? 1f : 0f;
            return;
        }

        double soil = blk.SoilThicknessMeters![c];
        double maxSub = Math.Max(0.01, SoilEffectivePorosityFrac * soil);
        double satFrac = Math.Clamp(blk.SubsurfaceWaterMeters![c] / maxSub, 0.0, 1.0);
        double swe = blk.SnowSweMeters![c];
        snowDepthMeters = (float)ConvertSweToVisualSnowDepthMeters(swe, blk.EffectiveAslMeters![c]);
        soilThicknessMeters = (float)soil;
        armorFrac = (float)blk.ArmorFrac![c];
        depositMeters = (float)Math.Max(0.0, soil - blk.InitialSoilThicknessMeters![c]);
        wetnessFrac = (float)Math.Clamp(Math.Max(blk.DepthMeters[c] > 0.002 ? 1.0 : 0.0, satFrac), 0.0, 1.0);
    }

    /// <summary>Copies dense watershed layer grids for fast GPU texture/vertex upload in Godot.</summary>
    public void CopyWatershedVisualRect(
        double minX, double minZ, int cellsX, int cellsZ,
        float[] snowOut, float[] soilOut, float[] armorOut, float[] depositOut, float[] wetnessOut)
    {
        double halfCell = CellSizeMeters * 0.5;
        for (int iz = 0; iz < cellsZ; iz++)
        {
            double wz = minZ + iz * CellSizeMeters + halfCell;
            int bz = WorldToBlockCoord(wz);
            int row = iz * cellsX;
            for (int ix = 0; ix < cellsX; ix++)
            {
                double wx = minX + ix * CellSizeMeters + halfCell;
                int bx = WorldToBlockCoord(wx);
                int dst = row + ix;
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk) && blk.HasWatershedData)
                {
                    int lx = Math.Clamp((int)Math.Floor((wx - blk.OriginXMeters) / CellSizeMeters), 0, BlockCells - 1);
                    int lz = Math.Clamp((int)Math.Floor((wz - blk.OriginZMeters) / CellSizeMeters), 0, BlockCells - 1);
                    int src = lz * BlockCells + lx;
                    double soil = blk.SoilThicknessMeters![src];
                    double maxSub = Math.Max(0.01, SoilEffectivePorosityFrac * soil);
                    double satFrac = Math.Clamp(blk.SubsurfaceWaterMeters![src] / maxSub, 0.0, 1.0);
                    double swe = blk.SnowSweMeters![src];

                    snowOut[dst] = (float)ConvertSweToVisualSnowDepthMeters(swe, blk.EffectiveAslMeters![src]);
                    soilOut[dst] = (float)soil;
                    armorOut[dst] = (float)blk.ArmorFrac![src];
                    depositOut[dst] = (float)Math.Max(0.0, soil - blk.InitialSoilThicknessMeters![src]);
                    wetnessOut[dst] = (float)Math.Clamp(Math.Max(blk.DepthMeters[src] > 0.002 ? 1.0 : 0.0, satFrac), 0.0, 1.0);
                }
                else
                {
                    snowOut[dst] = 0f;
                    soilOut[dst] = 1f;
                    armorOut[dst] = 0f;
                    depositOut[dst] = 0f;
                    wetnessOut[dst] = 0f;
                }
            }
        }
    }

    /// <summary>Copies static per-cell rock tensile strength (MPa) and fracture weakness [0..1] for bedrock shading.</summary>
    public void CopyGeologyVisualRect(
        double minX, double minZ, int cellsX, int cellsZ,
        float[] rockTensileStrengthMpaOut, float[] fractureWeaknessOut)
    {
        double halfCell = CellSizeMeters * 0.5;
        for (int iz = 0; iz < cellsZ; iz++)
        {
            double wz = minZ + iz * CellSizeMeters + halfCell;
            int bz = WorldToBlockCoord(wz);
            int row = iz * cellsX;
            for (int ix = 0; ix < cellsX; ix++)
            {
                double wx = minX + ix * CellSizeMeters + halfCell;
                int bx = WorldToBlockCoord(wx);
                int dst = row + ix;
                if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk) && blk.HasWatershedData)
                {
                    int lx = Math.Clamp((int)Math.Floor((wx - blk.OriginXMeters) / CellSizeMeters), 0, BlockCells - 1);
                    int lz = Math.Clamp((int)Math.Floor((wz - blk.OriginZMeters) / CellSizeMeters), 0, BlockCells - 1);
                    int src = lz * BlockCells + lx;
                    rockTensileStrengthMpaOut[dst] = (float)blk.RockTensileStrengthMpa![src];
                    fractureWeaknessOut[dst] = (float)blk.FractureWeaknessFrac![src];
                }
                else
                {
                    rockTensileStrengthMpaOut[dst] = 7.0f;
                    fractureWeaknessOut[dst] = 0.0f;
                }
            }
        }
    }

    /// <summary>Samples detailed watershed cell layers at (wx, wz) in meters.</summary>
    public void SampleWatershedCellDetails(
        double wx,
        double wz,
        out double bedrockElevMeters,
        out double soilThicknessMeters,
        out double initialSoilThicknessMeters,
        out double snowSweMeters,
        out double subsurfaceWaterMeters,
        out double armorFrac,
        out double sedimentDepthMeters)
    {
        int bx = WorldToBlockCoord(wx);
        int bz = WorldToBlockCoord(wz);
        if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk) || !blk.HasWatershedData)
        {
            bedrockElevMeters = _baseTerrain(wx, wz);
            soilThicknessMeters = 0.0;
            initialSoilThicknessMeters = 0.0;
            snowSweMeters = 0.0;
            subsurfaceWaterMeters = 0.0;
            armorFrac = 0.0;
            sedimentDepthMeters = 0.0;
            return;
        }

        int lx = Math.Clamp((int)Math.Floor((wx - blk.OriginXMeters) / CellSizeMeters), 0, BlockCells - 1);
        int lz = Math.Clamp((int)Math.Floor((wz - blk.OriginZMeters) / CellSizeMeters), 0, BlockCells - 1);
        int c = lz * BlockCells + lx;
        bedrockElevMeters = blk.BedrockElevMeters![c];
        soilThicknessMeters = blk.SoilThicknessMeters![c];
        initialSoilThicknessMeters = blk.InitialSoilThicknessMeters![c];
        snowSweMeters = blk.SnowSweMeters![c];
        subsurfaceWaterMeters = blk.SubsurfaceWaterMeters![c];
        armorFrac = blk.ArmorFrac![c];
        sedimentDepthMeters = blk.SedimentDepthMeters![c];
    }

    /// <summary>Computes total snowpack SWE volume (m^3) across the watershed.</summary>
    public double ComputeTotalSnowSweVolumeM3()
    {
        double cellArea = CellSizeMeters * CellSizeMeters;
        double sum = 0.0;
        foreach (WaterBlock blk in _blocks.Values)
        {
            if (!blk.HasWatershedData) continue;
            double[] arr = blk.SnowSweMeters!;
            for (int i = 0; i < arr.Length; i++)
                sum += arr[i];
        }
        return sum * cellArea;
    }

    /// <summary>Computes total subsurface water volume (m^3) across the watershed.</summary>
    public double ComputeTotalSubsurfaceVolumeM3()
    {
        double cellArea = CellSizeMeters * CellSizeMeters;
        double sum = 0.0;
        foreach (WaterBlock blk in _blocks.Values)
        {
            if (!blk.HasWatershedData) continue;
            double[] arr = blk.SubsurfaceWaterMeters!;
            for (int i = 0; i < arr.Length; i++)
                sum += arr[i];
        }
        return sum * cellArea;
    }

    /// <summary>Computes total soil volume (m^3) across the watershed.</summary>
    public double ComputeTotalSoilVolumeM3()
    {
        double cellArea = CellSizeMeters * CellSizeMeters;
        double sum = 0.0;
        foreach (WaterBlock blk in _blocks.Values)
        {
            if (!blk.HasWatershedData) continue;
            double[] arr = blk.SoilThicknessMeters!;
            for (int i = 0; i < arr.Length; i++)
                sum += arr[i];
        }
        return sum * cellArea;
    }

    private void ApplyInflows(double dt)
    {
        double cellArea = CellSizeMeters * CellSizeMeters;
        for (int sIdx = 0; sIdx < _inflows.Count; sIdx++)
        {
            InflowSource src = _inflows[sIdx];
            if (src.DischargeM3PerSec <= 0.0) continue;

            double minX = src.CenterXMeters - CellSizeMeters * 1.5;
            double maxX = src.CenterXMeters + CellSizeMeters * 1.5;
            double minZ = src.CenterZMeters - src.HalfWidthMeters;
            double maxZ = src.CenterZMeters + src.HalfWidthMeters;

            int count = 0;
            ForEachCellInBounds(minX, minZ, maxX, maxZ, (blk, lx, lz, wx, wz) => count++);
            if (count == 0) continue;

            double dh = (src.DischargeM3PerSec * dt) / (count * cellArea);
            TotalInflowVolumeM3 += src.DischargeM3PerSec * dt;
            // Give injected water gentle downstream momentum matching its depth/slope, or explicit override.
            double injectSpeed = src.InjectSpeedMps > 0.0
                ? src.InjectSpeedMps
                : Math.Clamp(0.75 + 0.55 * Math.Sqrt(src.DischargeM3PerSec), 0.5, 2.2);

            ForEachCellInBounds(minX, minZ, maxX, maxZ, (blk, lx, lz, wx, wz) =>
            {
                int idx = lz * BlockCells + lx;
                blk.DepthMeters[idx] += dh;
                blk.QxM2PerSec[idx] += dh * injectSpeed;
                blk.Wake();
            });
        }
    }

    private void StepAwakeBlocks(double dt)
    {
        int n = BlockCells;
        int pad = n + 2;
        double invDx = 1.0 / CellSizeMeters;
        double dtOverDx = dt * invDx;
        double manningN2G = GravityMps2 * ManningN * ManningN;

        // 0. Ensure any unallocated neighbor block bordering a wet boundary cell is allocated and awake
        // BEFORE computing fluxes so wet-front expansion never drops boundary flux mass.
        _pendingWakes.Clear();
        for (int bIdx = 0; bIdx < _awakeList.Count; bIdx++)
        {
            WaterBlock blk = _awakeList[bIdx];
            double[] d = blk.DepthMeters;
            bool needW = false, needE = false, needN = false, needS = false;
            for (int i = 0; i < n; i++)
            {
                if (!needW && d[i * n] > DryEpsMeters) needW = true;
                if (!needE && d[i * n + (n - 1)] > DryEpsMeters) needE = true;
                if (!needN && d[i] > DryEpsMeters) needN = true;
                if (!needS && d[(n - 1) * n + i] > DryEpsMeters) needS = true;
            }
            if (needW && IsBlockInDomain(blk.Bx - 1, blk.Bz) && !_blocks.ContainsKey((blk.Bx - 1, blk.Bz)))
                _pendingWakes.Add((blk.Bx - 1, blk.Bz));
            if (needE && IsBlockInDomain(blk.Bx + 1, blk.Bz) && !_blocks.ContainsKey((blk.Bx + 1, blk.Bz)))
                _pendingWakes.Add((blk.Bx + 1, blk.Bz));
            if (needN && IsBlockInDomain(blk.Bx, blk.Bz - 1) && !_blocks.ContainsKey((blk.Bx, blk.Bz - 1)))
                _pendingWakes.Add((blk.Bx, blk.Bz - 1));
            if (needS && IsBlockInDomain(blk.Bx, blk.Bz + 1) && !_blocks.ContainsKey((blk.Bx, blk.Bz + 1)))
                _pendingWakes.Add((blk.Bx, blk.Bz + 1));
        }
        for (int i = 0; i < _pendingWakes.Count; i++)
        {
            (int nbx, int nbz) = _pendingWakes[i];
            if (!_blocks.ContainsKey((nbx, nbz)))
            {
                WaterBlock nbr = GetOrCreateBlock(nbx, nbz);
                nbr.Wake();
                _awakeList.Add(nbr);
            }
        }

        // 1. Copy 1-cell halos from neighbors (serial, fast pointer lookups).
        for (int bIdx = 0; bIdx < _awakeList.Count; bIdx++)
        {
            WaterBlock blk = _awakeList[bIdx];
            FillBlockHalo(blk);
        }

        // 2. Compute well-balanced hydrostatic-reconstructed HLL fluxes & semi-implicit friction in parallel.
        Parallel.For(0, _awakeList.Count, bIdx =>
        {
            WaterBlock blk = _awakeList[bIdx];
            double[] pb = blk.PadBed;
            double[] ph = blk.PadDepth;
            double[] pqx = blk.PadQx;
            double[] pqz = blk.PadQz;

            // Compute all vertical X-faces: (ix = 0..n) for each interior row iz = 0..n-1.
            // Face (iz, ix) lies between padded cell (iz+1, ix) [L] and (iz+1, ix+1) [R].
            int fxStride = n + 1;
            for (int iz = 0; iz < n; iz++)
            {
                int pRow = (iz + 1) * pad;
                int fRow = iz * fxStride;
                for (int ix = 0; ix <= n; ix++)
                {
                    int idxL = pRow + ix;
                    int idxR = pRow + ix + 1;
                    int fIdx = fRow + ix;

                    double weir = ix < n ? blk.FaceXWeirMeters[iz * n + ix] : blk.HaloRightWeirX[iz];
                    double openFrac = ix < n ? blk.FaceXOpenFrac[iz * n + ix] : blk.HaloRightOpenX[iz];

                    ComputeFaceFluxX(
                        pb[idxL], ph[idxL], pqx[idxL], pqz[idxL],
                        pb[idxR], ph[idxR], pqx[idxR], pqz[idxR],
                        weir, openFrac,
                        out blk.FxH[fIdx], out blk.FxQx[fIdx], out blk.FxQz[fIdx],
                        out blk.SxLeft[fIdx], out blk.SxRight[fIdx]);
                }
            }

            // Compute all horizontal Z-faces: (iz = 0..n) for each interior col ix = 0..n-1.
            // Face (iz, ix) lies between padded cell (iz, ix+1) [L] and (iz+1, ix+1) [R].
            for (int iz = 0; iz <= n; iz++)
            {
                int pRowL = iz * pad;
                int pRowR = (iz + 1) * pad;
                int fRow = iz * n;
                for (int ix = 0; ix < n; ix++)
                {
                    int idxL = pRowL + ix + 1;
                    int idxR = pRowR + ix + 1;
                    int fIdx = fRow + ix;

                    double weir = iz < n ? blk.FaceZWeirMeters[iz * n + ix] : blk.HaloBottomWeirZ[ix];
                    double openFrac = iz < n ? blk.FaceZOpenFrac[iz * n + ix] : blk.HaloBottomOpenZ[ix];

                    ComputeFaceFluxZ(
                        pb[idxL], ph[idxL], pqx[idxL], pqz[idxL],
                        pb[idxR], ph[idxR], pqx[idxR], pqz[idxR],
                        weir, openFrac,
                        out blk.FzH[fIdx], out blk.FzQx[fIdx], out blk.FzQz[fIdx],
                        out blk.SzLeft[fIdx], out blk.SzRight[fIdx]);
                }
            }

            // Conservative cell update + semi-implicit Manning bed friction + turbulence telemetry.
            double maxWave = 0.25;
            double maxDeltaH = 0.0;
            double wakeRateThreshold = SleepDeltaThresholdMeters * 5.0;
            double invDt = dt > 1e-6 ? 1.0 / dt : 0.0;
            int wetCount = 0;
            int turbCount = 0;
            bool touchWest = false, touchEast = false, touchNorth = false, touchSouth = false;
            double eastOutflowM3PerSec = 0.0;
            bool isEastDomainBlock = OpenOutflowMaxX && !IsBlockInDomain(blk.Bx + 1, blk.Bz);

            for (int iz = 0; iz < n; iz++)
            {
                int cRow = iz * n;
                int fxRow = iz * fxStride;
                int fzTopRow = iz * n;
                int fzBotRow = (iz + 1) * n;

                if (isEastDomainBlock)
                    eastOutflowM3PerSec += blk.FxH[fxRow + n] * CellSizeMeters;

                for (int ix = 0; ix < n; ix++)
                {
                    int c = cRow + ix;
                    double hOld = blk.DepthMeters[c];

                    int fxL = fxRow + ix;
                    int fxR = fxRow + ix + 1;
                    int fzT = fzTopRow + ix;
                    int fzB = fzBotRow + ix;

                    double fluxDivH = (blk.FxH[fxR] - blk.FxH[fxL]) + (blk.FzH[fzB] - blk.FzH[fzT]);
                    if (hOld <= DryEpsMeters && fluxDivH == 0.0)
                    {
                        blk.NextDepth[c] = 0.0;
                        blk.NextQx[c] = 0.0;
                        blk.NextQz[c] = 0.0;
                        blk.Froude[c] = 0.0;
                        blk.Turbulence[c] = 0.0;
                        blk.IsJumpCell[c] = false;
                        continue;
                    }

                    double qxOld = blk.QxM2PerSec[c];
                    double qzOld = blk.QzM2PerSec[c];
                    double hNew = hOld - dtOverDx * fluxDivH;
                    if (SeepageEvapMetersPerSec > 0.0 && hNew > 0.0)
                        hNew -= SeepageEvapMetersPerSec * dt;

                    if (hNew <= DryEpsMeters)
                    {
                        blk.NextDepth[c] = 0.0;
                        blk.NextQx[c] = 0.0;
                        blk.NextQz[c] = 0.0;
                        blk.Froude[c] = 0.0;
                        blk.Turbulence[c] = 0.0;
                        blk.IsJumpCell[c] = false;
                        double dhDry = Math.Abs(hOld);
                        if (dhDry > maxDeltaH) maxDeltaH = dhDry;
                        if (dhDry * invDt > wakeRateThreshold)
                        {
                            if (ix <= 1) touchWest = true;
                            if (ix >= n - 2) touchEast = true;
                            if (iz <= 1) touchNorth = true;
                            if (iz >= n - 2) touchSouth = true;
                        }
                        continue;
                    }

                    double qxStar = qxOld
                        - dtOverDx * ((blk.FxQx[fxR] - blk.FxQx[fxL]) + (blk.FzQx[fzB] - blk.FzQx[fzT]))
                        + dtOverDx * (blk.SxLeft[fxR] + blk.SxRight[fxL]);

                    double qzStar = qzOld
                        - dtOverDx * ((blk.FxQz[fxR] - blk.FxQz[fxL]) + (blk.FzQz[fzB] - blk.FzQz[fzT]))
                        + dtOverDx * (blk.SzLeft[fzB] + blk.SzRight[fzT]);

                    // Semi-implicit Manning friction: unconditionally stable even for 1 mm sheets on steep cliffs.
                    double qMag = Math.Sqrt(qxStar * qxStar + qzStar * qzStar);
                    double hForDrag = Math.Max(hNew, 0.004);
                    double h73 = Math.Pow(hForDrag, 7.0 / 3.0);
                    double dragDenom = 1.0 + dt * manningN2G * qMag / h73;
                    double qxNew = qxStar / dragDenom;
                    double qzNew = qzStar / dragDenom;

                    // Soft physical speed safety bound for extreme vertical waterfalls (12 m/s) to keep CFL finite.
                    double spd = Math.Sqrt(qxNew * qxNew + qzNew * qzNew) / hNew;
                    if (spd > 12.0)
                    {
                        double sc = 12.0 / spd;
                        qxNew *= sc;
                        qzNew *= sc;
                        spd = 12.0;
                    }

                    blk.NextDepth[c] = hNew;
                    blk.NextQx[c] = qxNew;
                    blk.NextQz[c] = qzNew;

                    double cWave = Math.Sqrt(GravityMps2 * hNew);
                    double wave = spd + cWave;
                    if (wave > maxWave) maxWave = wave;

                    double dh = Math.Abs(hNew - hOld);
                    if (dh > maxDeltaH) maxDeltaH = dh;

                    if (hNew > WakeDepthThresholdMeters)
                        wetCount++;

                    if (dh * invDt > wakeRateThreshold)
                    {
                        if (ix <= 1) touchWest = true;
                        if (ix >= n - 2) touchEast = true;
                        if (iz <= 1) touchNorth = true;
                        if (iz >= n - 2) touchSouth = true;
                    }

                    double fr = cWave > 1e-4 ? spd / cWave : 0.0;
                    blk.Froude[c] = fr;
                }
            }
            blk.LastEastOutflowM3PerSec = eastOutflowM3PerSec;

            // Swap buffers.
            (blk.DepthMeters, blk.NextDepth) = (blk.NextDepth, blk.DepthMeters);
            (blk.QxM2PerSec, blk.NextQx) = (blk.NextQx, blk.QxM2PerSec);
            (blk.QzM2PerSec, blk.NextQz) = (blk.NextQz, blk.QzM2PerSec);

            // Second tiny pass: detect hydraulic jumps, submerged rock pour-overs, and steep turbulent rapids.
            for (int iz = 1; iz < n - 1; iz++)
            {
                int row = iz * n;
                for (int ix = 1; ix < n - 1; ix++)
                {
                    int c = row + ix;
                    double h = blk.DepthMeters[c];
                    if (h < 0.012)
                    {
                        blk.Turbulence[c] = 0.0;
                        blk.IsJumpCell[c] = false;
                        continue;
                    }

                    double fr = blk.Froude[c];
                    DesingularizeVel(h, blk.QxM2PerSec[c], blk.QzM2PerSec[c], out double vx, out double vz);
                    double spd = Math.Sqrt(vx * vx + vz * vz);

                    // Velocity convergence (-div v > 0 spikes sharply at hydraulic jumps behind submerged rocks & log impacts).
                    DesingularizeVel(blk.DepthMeters[c + 1], blk.QxM2PerSec[c + 1], blk.QzM2PerSec[c + 1], out double vxR, out _);
                    DesingularizeVel(blk.DepthMeters[c - 1], blk.QxM2PerSec[c - 1], blk.QzM2PerSec[c - 1], out double vxL, out _);
                    DesingularizeVel(blk.DepthMeters[c + n], blk.QxM2PerSec[c + n], blk.QzM2PerSec[c + n], out _, out double vzB);
                    DesingularizeVel(blk.DepthMeters[c - n], blk.QxM2PerSec[c - n], blk.QzM2PerSec[c - n], out _, out double vzT);
                    double conv = -((vxR - vxL) + (vzB - vzT)) * (0.5 * invDx);

                    // Water-surface drop gradient (steep pour-over over rock or log crest).
                    double wR = blk.BedMeters[c + 1] + blk.DepthMeters[c + 1];
                    double wL = blk.BedMeters[c - 1] + blk.DepthMeters[c - 1];
                    double wB = blk.BedMeters[c + n] + blk.DepthMeters[c + n];
                    double wT = blk.BedMeters[c - n] + blk.DepthMeters[c - n];
                    double surfSlope = Math.Sqrt(
                        Math.Pow((wR - wL) * (0.5 * invDx), 2.0) +
                        Math.Pow((wB - wT) * (0.5 * invDx), 2.0));

                    double jumpTerm = SmoothStep(0.65, 3.2, conv) * SmoothStep(0.35, 1.1, spd);
                    double froudeTerm = SmoothStep(0.72, 1.45, fr);
                    double dropTerm = SmoothStep(0.14, 0.45, surfSlope) * SmoothStep(0.45, 1.3, spd);
                    double turb = Math.Clamp(Math.Max(jumpTerm, Math.Max(froudeTerm * 0.85, dropTerm * 0.92)), 0.0, 1.0);

                    blk.Turbulence[c] = turb;
                    blk.IsJumpCell[c] = jumpTerm > 0.35 || (dropTerm > 0.45 && fr > 0.85);
                    if (turb >= 0.18) turbCount++;
                }
            }

            blk.MaxWaveSpeedMps = maxWave;
            blk.WetCellCount = wetCount;
            blk.TurbulentCellCount = turbCount;
            blk.TouchWest = touchWest;
            blk.TouchEast = touchEast;
            blk.TouchNorth = touchNorth;
            blk.TouchSouth = touchSouth;

            // Sleep / wake timer tracking.
            double rate = dt > 1e-6 ? maxDeltaH / dt : 0.0;
            if (rate < SleepDeltaThresholdMeters * 10.0)
                blk.CalmDurationSeconds += dt;
            else
                blk.CalmDurationSeconds = 0.0;
        });

        // 3. Propagate active waves to neighbor blocks, accumulate outflow, & put calm blocks to sleep (serial).
        _pendingWakes.Clear();
        double stepOutflowM3PerSec = 0.0;
        for (int i = 0; i < _awakeList.Count; i++)
        {
            WaterBlock blk = _awakeList[i];
            stepOutflowM3PerSec += blk.LastEastOutflowM3PerSec;
            if (blk.TouchWest) _pendingWakes.Add((blk.Bx - 1, blk.Bz));
            if (blk.TouchEast) _pendingWakes.Add((blk.Bx + 1, blk.Bz));
            if (blk.TouchNorth) _pendingWakes.Add((blk.Bx, blk.Bz - 1));
            if (blk.TouchSouth) _pendingWakes.Add((blk.Bx, blk.Bz + 1));

            if (EnableSleep && blk.CalmDurationSeconds >= SleepSettleSeconds)
                blk.IsAwake = false;
        }
        LastOutflowM3PerSec = stepOutflowM3PerSec;
        TotalOutflowVolumeM3 += stepOutflowM3PerSec * dt;

        for (int i = 0; i < _pendingWakes.Count; i++)
        {
            (int nbx, int nbz) = _pendingWakes[i];
            if (!IsBlockInDomain(nbx, nbz)) continue;
            if (!_blocks.TryGetValue((nbx, nbz), out WaterBlock? nbr))
            {
                nbr = GetOrCreateBlock(nbx, nbz);
                nbr.Wake();
            }
            else if (!nbr.IsAwake)
            {
                // Wake sleeping neighbor if its border might receive new flux.
                nbr.Wake();
            }
        }
    }

    private void FillBlockHalo(WaterBlock blk)
    {
        int n = BlockCells;
        int pad = n + 2;

        // Interior copy.
        for (int iz = 0; iz < n; iz++)
        {
            int srcRow = iz * n;
            int dstRow = (iz + 1) * pad + 1;
            Array.Copy(blk.BedMeters, srcRow, blk.PadBed, dstRow, n);
            Array.Copy(blk.DepthMeters, srcRow, blk.PadDepth, dstRow, n);
            Array.Copy(blk.QxM2PerSec, srcRow, blk.PadQx, dstRow, n);
            Array.Copy(blk.QzM2PerSec, srcRow, blk.PadQz, dstRow, n);
        }

        // West halo (col 0).
        if (_blocks.TryGetValue((blk.Bx - 1, blk.Bz), out WaterBlock? west))
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n + (n - 1);
                int dst = (iz + 1) * pad;
                blk.PadBed[dst] = west.BedMeters[src];
                blk.PadDepth[dst] = west.DepthMeters[src];
                blk.PadQx[dst] = west.QxM2PerSec[src];
                blk.PadQz[dst] = west.QzM2PerSec[src];
            }
        }
        else
        {
            bool atWall = !IsBlockInDomain(blk.Bx - 1, blk.Bz);
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n;
                int dst = (iz + 1) * pad;
                if (atWall)
                {
                    blk.PadBed[dst] = blk.BedMeters[src] + 10.0;
                    blk.PadDepth[dst] = 0.0;
                    blk.PadQx[dst] = 0.0;
                    blk.PadQz[dst] = 0.0;
                }
                else
                {
                    double wx = blk.OriginXMeters - CellSizeMeters * 0.5;
                    double wz = blk.OriginZMeters + (iz + 0.5) * CellSizeMeters;
                    blk.PadBed[dst] = _baseTerrain(wx, wz);
                    blk.PadDepth[dst] = 0.0;
                    blk.PadQx[dst] = 0.0;
                    blk.PadQz[dst] = 0.0;
                }
            }
        }

        // East halo (col n+1) + right boundary edge weir.
        if (_blocks.TryGetValue((blk.Bx + 1, blk.Bz), out WaterBlock? east))
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n;
                int dst = (iz + 1) * pad + (n + 1);
                blk.PadBed[dst] = east.BedMeters[src];
                blk.PadDepth[dst] = east.DepthMeters[src];
                blk.PadQx[dst] = east.QxM2PerSec[src];
                blk.PadQz[dst] = east.QzM2PerSec[src];
                blk.HaloRightWeirX[iz] = east.FaceXWeirMeters[src];
                blk.HaloRightOpenX[iz] = east.FaceXOpenFrac[src];
            }
        }
        else
        {
            bool atEastBoundary = !IsBlockInDomain(blk.Bx + 1, blk.Bz);
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n + (n - 1);
                int dst = (iz + 1) * pad + (n + 1);
                blk.HaloRightWeirX[iz] = NoWeirSentinel;
                blk.HaloRightOpenX[iz] = 1.0;
                if (atEastBoundary && OpenOutflowMaxX)
                {
                    // Transmissive free outflow boundary: water flows cleanly off the downstream edge.
                    blk.PadBed[dst] = blk.BedMeters[src] - 0.02;
                    blk.PadDepth[dst] = blk.DepthMeters[src] * 0.85;
                    blk.PadQx[dst] = Math.Max(0.0, blk.QxM2PerSec[src]);
                    blk.PadQz[dst] = blk.QzM2PerSec[src];
                }
                else if (atEastBoundary)
                {
                    blk.PadBed[dst] = blk.BedMeters[src] + 10.0;
                    blk.PadDepth[dst] = 0.0;
                    blk.PadQx[dst] = 0.0;
                    blk.PadQz[dst] = 0.0;
                }
                else
                {
                    double wx = blk.OriginXMeters + BlockSpanMeters + CellSizeMeters * 0.5;
                    double wz = blk.OriginZMeters + (iz + 0.5) * CellSizeMeters;
                    blk.PadBed[dst] = _baseTerrain(wx, wz);
                    blk.PadDepth[dst] = 0.0;
                    blk.PadQx[dst] = 0.0;
                    blk.PadQz[dst] = 0.0;
                }
            }
        }

        // North halo (row 0).
        if (_blocks.TryGetValue((blk.Bx, blk.Bz - 1), out WaterBlock? north))
        {
            for (int ix = 0; ix < n; ix++)
            {
                int src = (n - 1) * n + ix;
                int dst = ix + 1;
                blk.PadBed[dst] = north.BedMeters[src];
                blk.PadDepth[dst] = north.DepthMeters[src];
                blk.PadQx[dst] = north.QxM2PerSec[src];
                blk.PadQz[dst] = north.QzM2PerSec[src];
            }
        }
        else
        {
            bool atWall = !IsBlockInDomain(blk.Bx, blk.Bz - 1);
            for (int ix = 0; ix < n; ix++)
            {
                int src = ix;
                int dst = ix + 1;
                if (atWall)
                {
                    blk.PadBed[dst] = blk.BedMeters[src] + 10.0;
                    blk.PadDepth[dst] = 0.0;
                    blk.PadQx[dst] = 0.0;
                    blk.PadQz[dst] = 0.0;
                }
                else
                {
                    double wx = blk.OriginXMeters + (ix + 0.5) * CellSizeMeters;
                    double wz = blk.OriginZMeters - CellSizeMeters * 0.5;
                    blk.PadBed[dst] = _baseTerrain(wx, wz);
                    blk.PadDepth[dst] = 0.0;
                    blk.PadQx[dst] = 0.0;
                    blk.PadQz[dst] = 0.0;
                }
            }
        }

        // South halo (row n+1) + bottom boundary edge weir.
        if (_blocks.TryGetValue((blk.Bx, blk.Bz + 1), out WaterBlock? south))
        {
            for (int ix = 0; ix < n; ix++)
            {
                int src = ix;
                int dst = (n + 1) * pad + ix + 1;
                blk.PadBed[dst] = south.BedMeters[src];
                blk.PadDepth[dst] = south.DepthMeters[src];
                blk.PadQx[dst] = south.QxM2PerSec[src];
                blk.PadQz[dst] = south.QzM2PerSec[src];
                blk.HaloBottomWeirZ[ix] = south.FaceZWeirMeters[src];
                blk.HaloBottomOpenZ[ix] = south.FaceZOpenFrac[src];
            }
        }
        else
        {
            bool atWall = !IsBlockInDomain(blk.Bx, blk.Bz + 1);
            for (int ix = 0; ix < n; ix++)
            {
                int src = (n - 1) * n + ix;
                int dst = (n + 1) * pad + ix + 1;
                blk.HaloBottomWeirZ[ix] = NoWeirSentinel;
                blk.HaloBottomOpenZ[ix] = 1.0;
                if (atWall)
                {
                    blk.PadBed[dst] = blk.BedMeters[src] + 10.0;
                    blk.PadDepth[dst] = 0.0;
                    blk.PadQx[dst] = 0.0;
                    blk.PadQz[dst] = 0.0;
                }
                else
                {
                    double wx = blk.OriginXMeters + (ix + 0.5) * CellSizeMeters;
                    double wz = blk.OriginZMeters + BlockSpanMeters + CellSizeMeters * 0.5;
                    blk.PadBed[dst] = _baseTerrain(wx, wz);
                    blk.PadDepth[dst] = 0.0;
                    blk.PadQx[dst] = 0.0;
                    blk.PadQz[dst] = 0.0;
                }
            }
        }
    }

    private static void ComputeFaceFluxX(
        double bL, double hL, double qxL, double qzL,
        double bR, double hR, double qxR, double qzR,
        double weirElev, double openFrac,
        out double fh, out double fqx, out double fqz,
        out double sLeft, out double sRight)
    {
        if (hL <= DryEpsMeters && hR <= DryEpsMeters)
        {
            fh = fqx = fqz = sLeft = sRight = 0.0;
            return;
        }

        DesingularizeVel(hL, qxL, qzL, out double uL, out double vL);
        DesingularizeVel(hR, qxR, qzR, out double uR, out double vR);

        double wL = bL + hL;
        double wR = bR + hR;
        double bBase = bL > bR ? bL : bR;

        if (weirElev <= bBase || openFrac >= 0.999)
        {
            double hLs = Math.Max(0.0, wL - bBase);
            double hRs = Math.Max(0.0, wR - bBase);
            HllFlux1D(hLs, uL, vL, hRs, uR, vR, out fh, out fqx, out fqz);
            sLeft = 0.5 * GravityMps2 * (hLs * hLs - hL * hL);
            sRight = 0.5 * GravityMps2 * (hR * hR - hRs * hRs);
            return;
        }

        // Composite face with edge-blocked log crest + optional leaky under-gap fraction:
        // preserves exact lake-at-rest and exact hydrostatic wall pressure against the log!
        double blockedFrac = 1.0 - openFrac;
        double hLw = Math.Max(0.0, wL - weirElev);
        double hRw = Math.Max(0.0, wR - weirElev);
        HllFlux1D(hLw, uL, vL, hRw, uR, vR, out double fhW, out double fqxW, out double fqzW);

        double fhO = 0.0, fqxO = 0.0, fqzO = 0.0;
        double hLo = 0.0, hRo = 0.0;
        if (openFrac > 1e-4)
        {
            hLo = Math.Max(0.0, wL - bBase);
            hRo = Math.Max(0.0, wR - bBase);
            // Under-log gap experiences extra constriction damping (0.65x velocity transmission).
            HllFlux1D(hLo, uL * 0.65, vL * 0.65, hRo, uR * 0.65, vR * 0.65, out fhO, out fqxO, out fqzO);
        }

        fh = blockedFrac * fhW + openFrac * fhO;
        fqx = blockedFrac * fqxW + openFrac * fqxO;
        fqz = blockedFrac * fqzW + openFrac * fqzO;
        double hL2Eff = blockedFrac * (hLw * hLw) + openFrac * (hLo * hLo);
        double hR2Eff = blockedFrac * (hRw * hRw) + openFrac * (hRo * hRo);
        sLeft = 0.5 * GravityMps2 * (hL2Eff - hL * hL);
        sRight = 0.5 * GravityMps2 * (hR * hR - hR2Eff);
    }

    private static void ComputeFaceFluxZ(
        double bL, double hL, double qxL, double qzL,
        double bR, double hR, double qxR, double qzR,
        double weirElev, double openFrac,
        out double fh, out double fqx, out double fqz,
        out double sLeft, out double sRight)
    {
        if (hL <= DryEpsMeters && hR <= DryEpsMeters)
        {
            fh = fqx = fqz = sLeft = sRight = 0.0;
            return;
        }

        DesingularizeVel(hL, qxL, qzL, out double uL, out double vL);
        DesingularizeVel(hR, qxR, qzR, out double uR, out double vR);

        double wL = bL + hL;
        double wR = bR + hR;
        double bBase = bL > bR ? bL : bR;

        if (weirElev <= bBase || openFrac >= 0.999)
        {
            double hLs = Math.Max(0.0, wL - bBase);
            double hRs = Math.Max(0.0, wR - bBase);
            HllFlux1D(hLs, vL, uL, hRs, vR, uR, out fh, out fqz, out fqx);
            sLeft = 0.5 * GravityMps2 * (hLs * hLs - hL * hL);
            sRight = 0.5 * GravityMps2 * (hR * hR - hRs * hRs);
            return;
        }

        double blockedFrac = 1.0 - openFrac;
        double hLw = Math.Max(0.0, wL - weirElev);
        double hRw = Math.Max(0.0, wR - weirElev);
        HllFlux1D(hLw, vL, uL, hRw, vR, uR, out double fhW, out double fqzW, out double fqxW);

        double fhO = 0.0, fqxO = 0.0, fqzO = 0.0;
        double hLo = 0.0, hRo = 0.0;
        if (openFrac > 1e-4)
        {
            hLo = Math.Max(0.0, wL - bBase);
            hRo = Math.Max(0.0, wR - bBase);
            HllFlux1D(hLo, vL * 0.65, uL * 0.65, hRo, vR * 0.65, uR * 0.65, out fhO, out fqzO, out fqxO);
        }

        fh = blockedFrac * fhW + openFrac * fhO;
        fqx = blockedFrac * fqxW + openFrac * fqxO;
        fqz = blockedFrac * fqzW + openFrac * fqzO;
        double hL2Eff = blockedFrac * (hLw * hLw) + openFrac * (hLo * hLo);
        double hR2Eff = blockedFrac * (hRw * hRw) + openFrac * (hRo * hRo);
        sLeft = 0.5 * GravityMps2 * (hL2Eff - hL * hL);
        sRight = 0.5 * GravityMps2 * (hR * hR - hR2Eff);
    }

    private static void HllFlux1D(
        double hL, double unL, double utL,
        double hR, double unR, double utR,
        out double fh, out double fqn, out double fqt)
    {
        if (hL <= 0.0 && hR <= 0.0)
        {
            fh = fqn = fqt = 0.0;
            return;
        }

        double cL = Math.Sqrt(GravityMps2 * hL);
        double cR = Math.Sqrt(GravityMps2 * hR);
        double sL = hL <= 0.0 ? (unR - 2.0 * cR) : (hR <= 0.0 ? (unL - cL) : Math.Min(unL - cL, unR - cR));
        double sR = hR <= 0.0 ? (unL + 2.0 * cL) : (hL <= 0.0 ? (unR + cR) : Math.Max(unL + cL, unR + cR));

        if (sL >= 0.0)
        {
            fh = hL * unL;
            fqn = hL * unL * unL + 0.5 * GravityMps2 * hL * hL;
            fqt = hL * unL * utL;
            return;
        }
        if (sR <= 0.0)
        {
            fh = hR * unR;
            fqn = hR * unR * unR + 0.5 * GravityMps2 * hR * hR;
            fqt = hR * unR * utR;
            return;
        }

        double fhL = hL * unL;
        double fqnL = hL * unL * unL + 0.5 * GravityMps2 * hL * hL;
        double fqtL = hL * unL * utL;

        double fhR = hR * unR;
        double fqnR = hR * unR * unR + 0.5 * GravityMps2 * hR * hR;
        double fqtR = hR * unR * utR;

        double invDenom = 1.0 / (sR - sL);
        double sProd = sL * sR;
        fh = (sR * fhL - sL * fhR + sProd * (hR - hL)) * invDenom;
        fqn = (sR * fqnL - sL * fqnR + sProd * (hR * unR - hL * unL)) * invDenom;
        fqt = (sR * fqtL - sL * fqtR + sProd * (hR * utR - hL * utL)) * invDenom;
    }

    private static void DesingularizeVel(double h, double qx, double qz, out double vx, out double vz)
    {
        if (h <= DryEpsMeters)
        {
            vx = 0.0;
            vz = 0.0;
            return;
        }
        if (h >= DesingEpsMeters)
        {
            double invH = 1.0 / h;
            vx = qx * invH;
            vz = qz * invH;
            return;
        }
        double h2 = h * h;
        double h4 = h2 * h2;
        double scale = (1.4142135623730951 * h) / Math.Sqrt(h4 + DesingEps4);
        vx = qx * scale;
        vz = qz * scale;
    }

    private void RasterizeLogOntoEdges(LogObstacle log)
    {
        double pad = log.RadiusMeters + CellSizeMeters * 1.5;
        double minX = Math.Min(log.StartXMeters, log.EndXMeters) - pad;
        double maxX = Math.Max(log.StartXMeters, log.EndXMeters) + pad;
        double minZ = Math.Min(log.StartZMeters, log.EndZMeters) - pad;
        double maxZ = Math.Max(log.StartZMeters, log.EndZMeters) + pad;
        double crestTopY = log.CenterYMeters + log.RadiusMeters;
        double hitRadius = Math.Max(log.RadiusMeters, CellSizeMeters * 0.55);

        ForEachCellInBounds(minX, minZ, maxX, maxZ, (blk, lx, lz, wx, wz) =>
        {
            int idx = lz * BlockCells + lx;
            // Left X-face of cell (lx, lz) lies at x = wx - 0.5*dx, z = wz.
            double fxX = wx - 0.5 * CellSizeMeters;
            double dX = DistPointToSegment(log.StartXMeters, log.StartZMeters, log.EndXMeters, log.EndZMeters, fxX, wz);
            if (dX <= hitRadius)
            {
                if (crestTopY > blk.FaceXWeirMeters[idx])
                    blk.FaceXWeirMeters[idx] = crestTopY;
                if (log.UnderGapFrac < blk.FaceXOpenFrac[idx])
                    blk.FaceXOpenFrac[idx] = log.UnderGapFrac;
                blk.Wake();
            }

            // Top Z-face of cell (lx, lz) lies at x = wx, z = wz - 0.5*dx.
            double fzZ = wz - 0.5 * CellSizeMeters;
            double dZ = DistPointToSegment(log.StartXMeters, log.StartZMeters, log.EndXMeters, log.EndZMeters, wx, fzZ);
            if (dZ <= hitRadius)
            {
                if (crestTopY > blk.FaceZWeirMeters[idx])
                    blk.FaceZWeirMeters[idx] = crestTopY;
                if (log.UnderGapFrac < blk.FaceZOpenFrac[idx])
                    blk.FaceZOpenFrac[idx] = log.UnderGapFrac;
                blk.Wake();
            }
        });
    }

    private void ReapplyAllObstaclesInBounds(double minX, double minZ, double maxX, double maxZ)
    {
        ForEachCellInBounds(minX, minZ, maxX, maxZ, (blk, lx, lz, wx, wz) =>
        {
            int idx = lz * BlockCells + lx;
            blk.FaceXWeirMeters[idx] = NoWeirSentinel;
            blk.FaceXOpenFrac[idx] = 1.0;
            blk.FaceZWeirMeters[idx] = NoWeirSentinel;
            blk.FaceZOpenFrac[idx] = 1.0;
            blk.Wake();
        });
        for (int i = 0; i < _logs.Count; i++)
            RasterizeLogOntoEdges(_logs[i]);
    }

    private void RebuildBoulderLiftsInBounds(double minX, double minZ, double maxX, double maxZ)
    {
        ForEachCellInBounds(minX, minZ, maxX, maxZ, (blk, lx, lz, wx, wz) =>
        {
            int idx = lz * BlockCells + lx;
            double lift = 0.0;
            for (int i = 0; i < _boulders.Count; i++)
            {
                BoulderObstacle b = _boulders[i];
                double dx = wx - b.CenterXMeters;
                double dz = wz - b.CenterZMeters;
                double rSq = b.RadiusMeters * b.RadiusMeters;
                double dSq = dx * dx + dz * dz;
                if (dSq < rSq)
                {
                    // Smooth elliptical granite boulder dome.
                    double u = 1.0 - dSq / rSq;
                    double h = b.HeightMeters * Math.Sqrt(u);
                    if (h > lift) lift = h;
                }
            }
            blk.BoulderLiftMeters[idx] = lift;
            blk.BedMeters[idx] = blk.BaseBedMeters[idx] + blk.BedDeltaMeters[idx] + lift;
            blk.Wake();
        });
    }

    private void UpdateStats(double lastStepMs, int substeps)
    {
        int awake = 0, wet = 0, turb = 0;
        double vol = 0.0, maxSpd = 0.0, maxFr = 0.0;
        double cellArea = CellSizeMeters * CellSizeMeters;
        foreach (WaterBlock blk in _blocks.Values)
        {
            if (blk.IsAwake) awake++;
            wet += blk.WetCellCount;
            turb += blk.TurbulentCellCount;
            double[] d = blk.DepthMeters;
            double[] qx = blk.QxM2PerSec;
            double[] qz = blk.QzM2PerSec;
            double[] fr = blk.Froude;
            for (int i = 0; i < d.Length; i++)
            {
                double h = d[i];
                if (h <= DryEpsMeters) continue;
                vol += h;
                if (fr[i] > maxFr) maxFr = fr[i];
                DesingularizeVel(h, qx[i], qz[i], out double vx, out double vz);
                double spd = Math.Sqrt(vx * vx + vz * vz);
                if (spd > maxSpd) maxSpd = spd;
            }
        }
        LastStats = new SimStats(
            _blocks.Count, awake, wet, turb, vol * cellArea, maxSpd, maxFr, lastStepMs, substeps, SimTimeSeconds);
    }

    private WaterBlock GetOrCreateBlock(int bx, int bz)
    {
        if (_blocks.TryGetValue((bx, bz), out WaterBlock? blk))
            return blk;

        double ox = bx * BlockSpanMeters;
        double oz = bz * BlockSpanMeters;
        blk = new WaterBlock(bx, bz, ox, oz, BlockCells, CellSizeMeters, _baseTerrain);
        _blocks[(bx, bz)] = blk;
        if (WatershedEnabled)
            blk.EnsureWatershedArrays();
        // Re-rasterize any existing logs/boulders overlapping this newly allocated block.
        for (int i = 0; i < _logs.Count; i++)
            RasterizeLogOntoEdges(_logs[i]);
        if (_boulders.Count > 0)
            RebuildBoulderLiftsInBounds(ox, oz, ox + BlockSpanMeters, oz + BlockSpanMeters);
        return blk;
    }

    private void InitializeWatershedBlock(
        WaterBlock blk,
        UncarvedWatershedTerrain terrain,
        double initialSaturationFrac,
        bool initializeSnowpack)
    {
        blk.EnsureWatershedArrays();
        int n = BlockCells;
        double half = CellSizeMeters * 0.5;
        for (int lz = 0; lz < n; lz++)
        {
            double wz = blk.OriginZMeters + lz * CellSizeMeters + half;
            int row = lz * n;
            for (int lx = 0; lx < n; lx++)
            {
                double wx = blk.OriginXMeters + lx * CellSizeMeters + half;
                int c = row + lx;
                terrain.SampleInitialBedrockAndSoil(wx, wz, out double bedrock, out double soil);
                blk.BedrockElevMeters![c] = bedrock;
                blk.SoilThicknessMeters![c] = soil;
                blk.InitialSoilThicknessMeters![c] = soil;
                blk.ArmorFrac![c] = 0.0;
                blk.SnowSweMeters![c] = initializeSnowpack ? terrain.SampleInitialSnowSweMeters(wx, wz) : 0.0;
                double sub = SoilEffectivePorosityFrac * soil * initialSaturationFrac;
                blk.SubsurfaceWaterMeters![c] = sub;
                blk.CumulativeInfiltrationMeters![c] = sub;
                blk.SedimentDepthMeters![c] = 0.0;

                blk.BaseGrainD50Meters![c] = BaseD50Meters;
                blk.EffectiveAslMeters![c] = terrain.SampleEffectiveAslMeters(bedrock + soil);
                blk.RockTensileStrengthMpa![c] = 7.0;
                blk.FractureWeaknessFrac![c] = 0.0;
                blk.BedrockErodibilityFactor![c] = 1.0;

                blk.BaseBedMeters[c] = bedrock + soil;
                blk.BedMeters[c] = blk.BaseBedMeters[c] + blk.BedDeltaMeters[c] + blk.BoulderLiftMeters[c];
            }
        }
    }

    private void InitializeGeologyWatershedBlock(
        WaterBlock blk,
        IGeologyField geology,
        IWeatherDriver weather,
        double initialSaturationFrac,
        bool seedSpringSnowpack)
    {
        blk.EnsureWatershedArrays();
        int n = BlockCells;
        double half = CellSizeMeters * 0.5;
        for (int lz = 0; lz < n; lz++)
        {
            double wz = blk.OriginZMeters + lz * CellSizeMeters + half;
            int row = lz * n;
            for (int lx = 0; lx < n; lx++)
            {
                double wx = blk.OriginXMeters + lx * CellSizeMeters + half;
                int c = row + lx;
                GeologySample sample = geology.SampleAt(wx, wz);

                blk.BedrockElevMeters![c] = sample.BedrockElevMeters;
                blk.SoilThicknessMeters![c] = sample.InitialSoilThicknessMeters;
                blk.InitialSoilThicknessMeters![c] = sample.InitialSoilThicknessMeters;
                blk.ArmorFrac![c] = 0.0;
                blk.SnowSweMeters![c] = seedSpringSnowpack
                    ? SampleInitialSeasonalSnowSweMeters(geology, weather, wx, wz, sample)
                    : 0.0;

                double sub = SoilEffectivePorosityFrac * sample.InitialSoilThicknessMeters * initialSaturationFrac;
                blk.SubsurfaceWaterMeters![c] = sub;
                blk.CumulativeInfiltrationMeters![c] = sub;
                blk.SedimentDepthMeters![c] = 0.0;

                blk.BaseGrainD50Meters![c] = sample.BaseGrainD50Meters;
                blk.EffectiveAslMeters![c] = sample.EffectiveAslMeters;
                blk.RockTensileStrengthMpa![c] = sample.RockTensileStrengthMpa;
                blk.FractureWeaknessFrac![c] = sample.FractureWeaknessFrac;
                blk.BedrockErodibilityFactor![c] = sample.BedrockErodibilityFactor;

                blk.BaseBedMeters[c] = sample.SurfaceElevMeters;
                blk.BedMeters[c] = blk.BaseBedMeters[c] + blk.BedDeltaMeters[c] + blk.BoulderLiftMeters[c];
            }
        }
    }

    private static double SampleInitialSeasonalSnowSweMeters(
        IGeologyField geology,
        IWeatherDriver weather,
        double wx,
        double wz,
        in GeologySample center)
    {
        const double step = 1.0;
        double hC = center.SurfaceElevMeters;
        double hL = geology.SampleAt(wx - step, wz).SurfaceElevMeters;
        double hR = geology.SampleAt(wx + step, wz).SurfaceElevMeters;
        double hN = geology.SampleAt(wx, wz - step).SurfaceElevMeters;
        double hS = geology.SampleAt(wx, wz + step).SurfaceElevMeters;

        double elevFrac = Math.Clamp((center.EffectiveAslMeters - 3020.0) / 600.0, 0.0, 1.0);
        double dHdZ = (hS - hN) / (2.0 * step);
        double dHdX = (hR - hL) / (2.0 * step);
        double invNorm = 1.0 / Math.Sqrt(1.0 + dHdX * dHdX + dHdZ * dHdZ);
        double nz = -dHdZ * invNorm;
        double aspectMod = -0.065 * nz;

        double laplacian = (hL + hR + hN + hS - 4.0 * hC) / (step * step);
        double curvMod = Math.Clamp(laplacian * 0.22, -0.07, 0.08);
        double spatialMod = 0.025 * Math.Sin(0.19 * wx - 0.13 * wz) * Math.Cos(0.15 * wx + 0.21 * wz);

        return weather.Season switch
        {
            RockiesSeason.Spring => Math.Clamp(0.35 + 0.22 * elevFrac + aspectMod + curvMod + spatialMod, 0.24, 0.62),
            RockiesSeason.Winter => Math.Clamp(0.13 + 0.10 * elevFrac + 0.45 * aspectMod + 0.45 * curvMod + 0.5 * spatialMod, 0.09, 0.25),
            RockiesSeason.Summer => elevFrac > 0.68 ? Math.Clamp((elevFrac - 0.68) * 0.32 + 0.5 * aspectMod + 0.5 * curvMod, 0.0, 0.14) : 0.0,
            _ => elevFrac > 0.78 ? Math.Clamp((elevFrac - 0.78) * 0.18 + 0.3 * aspectMod, 0.0, 0.05) : 0.0
        };
    }

    private double ConvertSweToVisualSnowDepthMeters(double sweMeters, double elevAslMeters)
    {
        if (sweMeters <= 1e-6)
            return 0.0;

        IWeatherDriver? wd = WeatherDriver;
        if (wd == null)
            return sweMeters;

        double airTempC = wd.SampleAirTempC(elevAslMeters);
        double approxDepth = sweMeters * 3.5;
        double rho = wd.ComputeSnowBulkDensityKgPerM3(approxDepth, wd.DayOfYear, airTempC);
        double depth = sweMeters * (1000.0 / Math.Max(50.0, rho));
        rho = wd.ComputeSnowBulkDensityKgPerM3(depth, wd.DayOfYear, airTempC);
        return sweMeters * (1000.0 / Math.Max(50.0, rho));
    }

    private void StepWatershedSources(double dtMacro)
    {
        IWeatherDriver? annualWeather = WeatherDriver;
        IGeologyField? geology = Geology;
        RockiesSpringWeather? legacyWeather = Weather;
        UncarvedWatershedTerrain? legacyTerrain = WatershedTerrain;

        bool useDecoupled = annualWeather != null && geology != null;
        if (!useDecoupled && (legacyWeather == null || legacyTerrain == null))
            return;

        double dtWeatherTotal = dtMacro * WeatherTimeScale;
        if (dtWeatherTotal <= 0.0)
        {
            if (useDecoupled) annualWeather!.Advance(0.0);
            else legacyWeather!.Advance(0.0);
            return;
        }

        _awakeList.Clear();
        foreach (WaterBlock blk in _blocks.Values)
        {
            blk.EnsureWatershedArrays();
            _awakeList.Add(blk);
        }
        if (_awakeList.Count == 0) return;

        int weatherSubsteps = useDecoupled
            ? Math.Clamp((int)Math.Ceiling(dtWeatherTotal / 120.0), 1, 16)
            : 1;
        double dtWeather = dtWeatherTotal / weatherSubsteps;

        for (int ws = 0; ws < weatherSubsteps; ws++)
        {
            if (useDecoupled) annualWeather!.Advance(dtWeather);
            else legacyWeather!.Advance(dtWeather);

            StepSingleWeatherSubstep(dtWeather, useDecoupled, annualWeather, geology, legacyWeather, legacyTerrain);
        }
    }

    private void StepSingleWeatherSubstep(
        double dtWeather,
        bool useDecoupled,
        IWeatherDriver? annualWeather,
        IGeologyField? geology,
        RockiesSpringWeather? legacyWeather,
        UncarvedWatershedTerrain? legacyTerrain)
    {
        int n = BlockCells;
        int pad = n + 2;
        double cellArea = CellSizeMeters * CellSizeMeters;
        double inv2Dx = 0.5 / CellSizeMeters;
        const double maxSubstepSurfaceAddMeters = 0.012;

        // Fill padded bed elevations for seamless terrain slope normals across block seams.
        for (int i = 0; i < _awakeList.Count; i++)
            FillBedHalo(_awakeList[i]);

        // 1. Precipitation (rain/snow), Hock (1999/2003) solar snowmelt, & Rawls (1983) Green-Ampt infiltration.
        Parallel.For(0, _awakeList.Count, bIdx =>
        {
            WaterBlock blk = _awakeList[bIdx];
            double[] pb = blk.PadBed;
            double[] snow = blk.SnowSweMeters!;
            double[] soil = blk.SoilThicknessMeters!;
            double[] sub = blk.SubsurfaceWaterMeters!;
            double[] fCumArr = blk.CumulativeInfiltrationMeters!;
            double[] effAsl = blk.EffectiveAslMeters!;
            double[] depth = blk.DepthMeters;
            double[] bed = blk.BedMeters;
            double legacyPrecip = useDecoupled ? 0.0 : legacyWeather!.PrecipRateMps * dtWeather;
            double blockRainM3 = 0.0;
            double maxBlockDepth = 0.0;

            for (int lz = 0; lz < n; lz++)
            {
                int cRow = lz * n;
                int pRow = (lz + 1) * pad + 1;
                for (int lx = 0; lx < n; lx++)
                {
                    int c = cRow + lx;
                    double tempC;
                    double iSlope = 0.0;
                    double rain = 0.0;
                    double snowFall = 0.0;

                    if (useDecoupled)
                    {
                        double asl = effAsl[c];
                        int p = pRow + lx;
                        double dhdx = (pb[p + 1] - pb[p - 1]) * inv2Dx;
                        double dhdz = (pb[p + pad] - pb[p - pad]) * inv2Dx;
                        double invLen = 1.0 / Math.Sqrt(dhdx * dhdx + 1.0 + dhdz * dhdz);
                        WeatherCellSample cellW = annualWeather!.SampleCell(asl, -dhdx * invLen, invLen, -dhdz * invLen);
                        tempC = cellW.AirTempC;
                        iSlope = cellW.SolarHorizontalWPerM2;
                        rain = cellW.RainMetersPerSec * dtWeather;
                        snowFall = cellW.SnowSweMetersPerSec * dtWeather;
                    }
                    else
                    {
                        double asl = effAsl[c];
                        tempC = legacyWeather!.SampleAirTempC(asl);
                        if (legacyPrecip > 0.0)
                        {
                            double rainFrac = legacyWeather.SampleRainFrac(tempC);
                            snowFall = legacyPrecip * (1.0 - rainFrac);
                            rain = legacyPrecip * rainFrac;
                        }
                        if (tempC > 0.0 && snow[c] > 1e-8)
                        {
                            int p = pRow + lx;
                            double dhdx = (pb[p + 1] - pb[p - 1]) * inv2Dx;
                            double dhdz = (pb[p + pad] - pb[p - pad]) * inv2Dx;
                            double invLen = 1.0 / Math.Sqrt(dhdx * dhdx + 1.0 + dhdz * dhdz);
                            iSlope = legacyWeather.SampleSlopeSolarWPerM2(-dhdx * invLen, invLen, -dhdz * invLen);
                        }
                    }

                    if (snowFall > 0.0)
                        snow[c] += snowFall;

                    double addedSurface = 0.0;
                    if (rain > 0.0)
                    {
                        double cappedRain = Math.Min(rain, maxSubstepSurfaceAddMeters);
                        addedSurface += cappedRain;
                        blockRainM3 += cappedRain * cellArea;
                    }

                    double swe = snow[c];
                    if (tempC > 0.0 && swe > 1e-8)
                    {
                        double meltRateMps = ((DdfMmPerDayC + ASnowMeltMmPerDayCWPerM2 * iSlope) * tempC) / (1000.0 * 86400.0);
                        double headRoom = Math.Max(0.0, maxSubstepSurfaceAddMeters - addedSurface);
                        double melt = Math.Min(swe, Math.Min(meltRateMps * dtWeather, headRoom));
                        snow[c] = swe - melt;
                        addedSurface += melt;
                    }

                    if (addedSurface > 0.0)
                    {
                        double dNew = depth[c] + addedSurface;
                        depth[c] = dNew;
                        if (dNew > maxBlockDepth)
                            maxBlockDepth = dNew;
                    }

                    double soilT = soil[c];
                    double h = depth[c];
                    if (soilT > 0.01 && h > DryEpsMeters)
                    {
                        double maxSub = SoilEffectivePorosityFrac * soilT;
                        double curSub = sub[c];
                        double availPore = maxSub - curSub;
                        if (availPore > 1e-8)
                        {
                            double thetaDeficit = Math.Clamp(availPore / soilT, 0.01, SoilEffectivePorosityFrac);
                            double fCum = Math.Max(0.01, fCumArr[c]);
                            double infRate = SoilKsMps * (1.0 + SoilSuctionHeadMeters * thetaDeficit / fCum);
                            double inf = Math.Min(h, Math.Min(availPore, infRate * dtWeather));
                            double hRemain = h - inf;
                            depth[c] = hRemain;
                            sub[c] = curSub + inf;
                            fCumArr[c] = fCum + inf;
                            if (hRemain <= DryEpsMeters)
                            {
                                depth[c] = 0.0;
                                blk.QxM2PerSec[c] = 0.0;
                                blk.QzM2PerSec[c] = 0.0;
                            }
                        }
                    }
                }
            }
            blk.LastRainInflowM3 = blockRainM3;
            if (maxBlockDepth > 1e-4)
            {
                double minWave = Math.Sqrt(GravityMps2 * maxBlockDepth) + 1.5;
                if (minWave > blk.MaxWaveSpeedMps)
                    blk.MaxWaveSpeedMps = minWave;
            }
        });

        for (int i = 0; i < _awakeList.Count; i++)
            TotalInflowVolumeM3 += _awakeList[i].LastRainInflowM3;

        // 2. Lateral Darcy subsurface seepage (DHSVM K_lat + macropore near-surface boost) & Dunne exfiltration.
        int darcySubsteps = Math.Clamp((int)Math.Ceiling(dtWeather / 5.0), 1, 16);
        double dtDarcy = dtWeather / darcySubsteps;
        double dtOverDx = dtDarcy / CellSizeMeters;

        for (int s = 0; s < darcySubsteps; s++)
        {
            for (int i = 0; i < _awakeList.Count; i++)
                FillDarcyHalo(_awakeList[i]);

            Parallel.For(0, _awakeList.Count, bIdx =>
            {
                WaterBlock blk = _awakeList[bIdx];
                double[] pBed = blk.PadBedrock!;
                double[] pSoil = blk.PadSoilThickness!;
                double[] pSub = blk.PadSubsurface!;
                double[] fx = blk.DarcyFx!;
                double[] fz = blk.DarcyFz!;

                int fxStride = n + 1;
                for (int iz = 0; iz < n; iz++)
                {
                    int pRow = (iz + 1) * pad;
                    int fRow = iz * fxStride;
                    for (int ix = 0; ix <= n; ix++)
                    {
                        int idxL = pRow + ix;
                        int idxR = idxL + 1;
                        fx[fRow + ix] = ComputeDarcyFaceFlux(
                            pBed[idxL], pSoil[idxL], pSub[idxL],
                            pBed[idxR], pSoil[idxR], pSub[idxR],
                            CellSizeMeters, dtDarcy);
                    }
                }

                for (int iz = 0; iz <= n; iz++)
                {
                    int pRowL = iz * pad;
                    int pRowR = (iz + 1) * pad;
                    int fRow = iz * n;
                    for (int ix = 0; ix < n; ix++)
                    {
                        int idxL = pRowL + ix + 1;
                        int idxR = pRowR + ix + 1;
                        fz[fRow + ix] = ComputeDarcyFaceFlux(
                            pBed[idxL], pSoil[idxL], pSub[idxL],
                            pBed[idxR], pSoil[idxR], pSub[idxR],
                            CellSizeMeters, dtDarcy);
                    }
                }

                double[] subCur = blk.SubsurfaceWaterMeters!;
                double[] subNext = blk.NextSubsurfaceWater!;
                for (int iz = 0; iz < n; iz++)
                {
                    int cRow = iz * n;
                    int fxRow = iz * fxStride;
                    int fzTop = iz * n;
                    int fzBot = (iz + 1) * n;
                    for (int ix = 0; ix < n; ix++)
                    {
                        int c = cRow + ix;
                        double next = subCur[c] - dtOverDx * ((fx[fxRow + ix + 1] - fx[fxRow + ix]) + (fz[fzBot + ix] - fz[fzTop + ix]));
                        subNext[c] = next > 0.0 ? next : 0.0;
                    }
                }

                (blk.SubsurfaceWaterMeters, blk.NextSubsurfaceWater) = (blk.NextSubsurfaceWater, blk.SubsurfaceWaterMeters);
            });
        }

        // 3. Dunne saturation-excess exfiltration to surface water + Green-Ampt wetting front recovery.
        Parallel.For(0, _awakeList.Count, bIdx =>
        {
            WaterBlock blk = _awakeList[bIdx];
            double[] soil = blk.SoilThicknessMeters!;
            double[] sub = blk.SubsurfaceWaterMeters!;
            double[] depth = blk.DepthMeters;
            double[] fCum = blk.CumulativeInfiltrationMeters!;
            int len = n * n;
            for (int c = 0; c < len; c++)
            {
                double maxSub = SoilEffectivePorosityFrac * soil[c];
                double sVal = sub[c];
                if (sVal > maxSub)
                {
                    double excess = sVal - maxSub;
                    sub[c] = maxSub;
                    depth[c] += excess;
                }
                if (fCum[c] > sub[c] + 0.005)
                    fCum[c] = sub[c] + 0.005;
            }
        });
    }

    private void StepFluvialCarving(double dtMacro)
    {
        if (_awakeList.Count == 0)
        {
            foreach (WaterBlock blk in _blocks.Values)
            {
                if (blk.HasWatershedData) _awakeList.Add(blk);
            }
            if (_awakeList.Count == 0) return;
        }

        int n = BlockCells;
        int pad = n + 2;
        double dtMorph = dtMacro * Morfac;

        // 1. Conservative upwind advection of entrained sediment with water velocity.
        double maxSpeed = 0.25;
        for (int i = 0; i < _awakeList.Count; i++)
        {
            if (_awakeList[i].MaxWaveSpeedMps > maxSpeed)
                maxSpeed = _awakeList[i].MaxWaveSpeedMps;
        }
        int advSubsteps = Math.Clamp((int)Math.Ceiling(maxSpeed * dtMacro / (0.20 * CellSizeMeters)), 1, 6);
        double dtAdv = dtMacro / advSubsteps;
        double dtAdvOverDx = dtAdv / CellSizeMeters;

        for (int s = 0; s < advSubsteps; s++)
        {
            for (int i = 0; i < _awakeList.Count; i++)
                FillSedimentAdvectionHalo(_awakeList[i]);

            Parallel.For(0, _awakeList.Count, bIdx =>
            {
                WaterBlock blk = _awakeList[bIdx];
                double[] pSed = blk.PadSediment!;
                double[] pH = blk.PadDepth;
                double[] pQx = blk.PadQx;
                double[] pQz = blk.PadQz;
                double[] fx = blk.SedFx!;
                double[] fz = blk.SedFz!;

                int fxStride = n + 1;
                for (int iz = 0; iz < n; iz++)
                {
                    int pRow = (iz + 1) * pad;
                    int fRow = iz * fxStride;
                    for (int ix = 0; ix <= n; ix++)
                    {
                        int idxL = pRow + ix;
                        int idxR = idxL + 1;
                        fx[fRow + ix] = ComputeSedimentFaceFluxX(
                            pH[idxL], pQx[idxL], pSed[idxL],
                            pH[idxR], pQx[idxR], pSed[idxR],
                            CellSizeMeters, dtAdv);
                    }
                }

                for (int iz = 0; iz <= n; iz++)
                {
                    int pRowL = iz * pad;
                    int pRowR = (iz + 1) * pad;
                    int fRow = iz * n;
                    for (int ix = 0; ix < n; ix++)
                    {
                        int idxL = pRowL + ix + 1;
                        int idxR = pRowR + ix + 1;
                        fz[fRow + ix] = ComputeSedimentFaceFluxZ(
                            pH[idxL], pQz[idxL], pSed[idxL],
                            pH[idxR], pQz[idxR], pSed[idxR],
                            CellSizeMeters, dtAdv);
                    }
                }

                double[] sedCur = blk.SedimentDepthMeters!;
                double[] sedNext = blk.NextSedimentDepth!;
                for (int iz = 0; iz < n; iz++)
                {
                    int cRow = iz * n;
                    int fxRow = iz * fxStride;
                    int fzTop = iz * n;
                    int fzBot = (iz + 1) * n;
                    for (int ix = 0; ix < n; ix++)
                    {
                        int c = cRow + ix;
                        double next = sedCur[c] - dtAdvOverDx * ((fx[fxRow + ix + 1] - fx[fxRow + ix]) + (fz[fzBot + ix] - fz[fzTop + ix]));
                        sedNext[c] = next > 0.0 ? next : 0.0;
                    }
                }

                (blk.SedimentDepthMeters, blk.NextSedimentDepth) = (blk.NextSedimentDepth, blk.SedimentDepthMeters);
            });
        }

        // 2. Shields stress, Wong-Parker (2006) bedload capacity, Parker (1990) armoring,
        // Sklar-Dietrich (2004) bedrock abrasion, & Paola-Voller (2005) Exner erosion/deposition.
        double manningN2G = GravityMps2 * ManningN * ManningN;
        double submergedRhoG = 1000.0 * (SedimentSpecificGravity - 1.0) * GravityMps2;
        double submergedG = (SedimentSpecificGravity - 1.0) * GravityMps2;
        const double maxStepBedChange = 0.015;
        double invOneMinusPorosity = 1.0 / (1.0 - SedimentPorosityFrac);
        double morfacSafe = Math.Max(1.0, Morfac);

        bool hasBoulders = _boulders.Count > 0;
        Parallel.For(0, _awakeList.Count, bIdx =>
        {
            WaterBlock blk = _awakeList[bIdx];
            double[] depth = blk.DepthMeters;
            double[] qx = blk.QxM2PerSec;
            double[] qz = blk.QzM2PerSec;
            double[] turb = blk.Turbulence;
            double[] soil = blk.SoilThicknessMeters!;
            double[] bedrock = blk.BedrockElevMeters!;
            double[] armor = blk.ArmorFrac!;
            double[] sedArr = blk.SedimentDepthMeters!;
            double[] baseD50Arr = blk.BaseGrainD50Meters!;
            double[] erodibilityArr = blk.BedrockErodibilityFactor!;
            double[] fractureArr = blk.FractureWeaknessFrac!;
            double[] boulderLiftArr = blk.BoulderLiftMeters;

            int len = n * n;
            double blockMaxBedDelta = 0.0;
            for (int c = 0; c < len; c++)
            {
                double h = depth[c];
                double sed = sedArr[c];
                double speed = 0.0;
                double sedCap = 0.0;
                double tauStar = 0.0;

                if (h > 0.004)
                {
                    DesingularizeVel(h, qx[c], qz[c], out double vx, out double vz);
                    speed = Math.Sqrt(vx * vx + vz * vz);
                    if (speed > 0.05)
                    {
                        double tau = 1000.0 * manningN2G * speed * speed / Math.Pow(Math.Max(h, 0.01), 1.0 / 3.0);
                        tau *= 1.0 + 0.6 * turb[c];
                        double d50Eff = baseD50Arr[c] * (1.0 + 1.8 * armor[c]);
                        tauStar = tau / (submergedRhoG * d50Eff);
                        if (tauStar > CriticalShieldsTauStar)
                        {
                            double qbStar = 3.97 * Math.Pow(tauStar - CriticalShieldsTauStar, 1.5);
                            double qb = qbStar * Math.Sqrt(submergedG * d50Eff * d50Eff * d50Eff);
                            sedCap = qb / Math.Max(speed, 0.1);
                        }
                    }
                }

                double tauAdapt = 1.5 / Math.Max(speed, 0.25);
                double relaxFrac = 1.0 - Math.Exp(-dtMacro / tauAdapt);

                if (sedCap > sed)
                {
                    double dSedPotential = (sedCap - sed) * relaxFrac;
                    double bulkDemand = dSedPotential * Morfac * invOneMinusPorosity;
                    double soilAvail = soil[c];
                    bool shieldedByBoulder = hasBoulders && boulderLiftArr[c] > 0.04;
                    if (soilAvail > 0.002 && !shieldedByBoulder)
                    {
                        double erodedBulk = Math.Min(soilAvail, Math.Min(maxStepBedChange, bulkDemand));
                        double dSedActual = erodedBulk * (1.0 - SedimentPorosityFrac) / morfacSafe;
                        soil[c] = soilAvail - erodedBulk;
                        sedArr[c] = sed + dSedActual;
                        armor[c] = Math.Min(1.0, armor[c] + erodedBulk * 2.2);
                        if (erodedBulk > blockMaxBedDelta) blockMaxBedDelta = erodedBulk;
                    }
                    else if (!shieldedByBoulder && tauStar > CriticalShieldsTauStar)
                    {
                        double fracWeak = fractureArr[c];
                        if (sed > 1e-5 || fracWeak > 0.15)
                        {
                            // Sklar & Dietrich (2004) tools-and-cover abrasion + Whipple/Molnar fracture plucking.
                            double toolFactor = Math.Min(1.0, sed / 0.002);
                            double pluckFactor = 0.40 * fracWeak * (1.0 + 0.5 * turb[c]);
                            double erodibility = erodibilityArr[c];
                            double abrasion = Math.Min(0.0025, 0.002 * bulkDemand * (toolFactor + pluckFactor) * erodibility);
                            if (abrasion > 0.0)
                            {
                                bedrock[c] -= abrasion;
                                if (abrasion > blockMaxBedDelta) blockMaxBedDelta = abrasion;
                            }
                        }
                    }
                }
                else if (sed > sedCap + 1e-8)
                {
                    double depositSolid = (sed - sedCap) * relaxFrac;
                    double bulkDeposit = Math.Min(maxStepBedChange, depositSolid * Morfac * invOneMinusPorosity);
                    double actualSolid = bulkDeposit * (1.0 - SedimentPorosityFrac) / morfacSafe;
                    sedArr[c] = Math.Max(0.0, sed - actualSolid);
                    soil[c] += bulkDeposit;
                    armor[c] = Math.Max(0.0, armor[c] - bulkDeposit * 3.0);
                    if (bulkDeposit > blockMaxBedDelta) blockMaxBedDelta = bulkDeposit;
                }
            }
            blk.LastMaxBedDeltaMeters = blockMaxBedDelta;
        });

        // 3. Bank slumping (Julien 2010; 32 deg wet soil repose; loose soil only, never bedrock).
        double slumpAlpha = 1.0 - Math.Exp(-0.85 * Math.Min(dtMorph, 20.0));
        double maxAngleDelta = TanSoilRepose * CellSizeMeters;
        const int slumpPasses = 3;

        for (int slumpPass = 0; slumpPass < slumpPasses; slumpPass++)
        {
            for (int i = 0; i < _awakeList.Count; i++)
                FillSlumpHalo(_awakeList[i]);

            Parallel.For(0, _awakeList.Count, bIdx =>
            {
                WaterBlock blk = _awakeList[bIdx];
                double[] pBed = blk.PadBedrock!;
                double[] pSoil = blk.PadSoilThickness!;
                double[] pSub = blk.PadSubsurface!;
                double[] fxSoil = blk.SlumpFx!;
                double[] fzSoil = blk.SlumpFz!;
                double[] fxSub = blk.DarcyFx!;
                double[] fzSub = blk.DarcyFz!;

                int fxStride = n + 1;
                for (int iz = 0; iz < n; iz++)
                {
                    int pRow = (iz + 1) * pad;
                    int fRow = iz * fxStride;
                    for (int ix = 0; ix <= n; ix++)
                    {
                        int idxL = pRow + ix;
                        int idxR = idxL + 1;
                        ComputeSlumpPair(
                            pBed[idxL], pSoil[idxL], pSub[idxL],
                            pBed[idxR], pSoil[idxR], pSub[idxR],
                            maxAngleDelta, slumpAlpha,
                            out fxSoil[fRow + ix], out fxSub[fRow + ix]);
                    }
                }

                for (int iz = 0; iz <= n; iz++)
                {
                    int pRowL = iz * pad;
                    int pRowR = (iz + 1) * pad;
                    int fRow = iz * n;
                    for (int ix = 0; ix < n; ix++)
                    {
                        int idxL = pRowL + ix + 1;
                        int idxR = pRowR + ix + 1;
                        ComputeSlumpPair(
                            pBed[idxL], pSoil[idxL], pSub[idxL],
                            pBed[idxR], pSoil[idxR], pSub[idxR],
                            maxAngleDelta, slumpAlpha,
                            out fzSoil[fRow + ix], out fzSub[fRow + ix]);
                    }
                }

                double[] soilCur = blk.SoilThicknessMeters!;
                double[] soilNext = blk.NextSoilThickness!;
                double[] subCur = blk.SubsurfaceWaterMeters!;
                double[] subNext = blk.NextSubsurfaceWater!;
                double[] bedrock = blk.BedrockElevMeters!;
                double[] baseBed = blk.BaseBedMeters;
                double[] bedDelta = blk.BedDeltaMeters;
                double[] boulder = blk.BoulderLiftMeters;
                double[] bed = blk.BedMeters;
                double maxSlumpDelta = 0.0;

                for (int iz = 0; iz < n; iz++)
                {
                    int cRow = iz * n;
                    int fxRow = iz * fxStride;
                    int fzTop = iz * n;
                    int fzBot = (iz + 1) * n;
                    for (int ix = 0; ix < n; ix++)
                    {
                        int c = cRow + ix;
                        double dSoil = -((fxSoil[fxRow + ix + 1] - fxSoil[fxRow + ix]) + (fzSoil[fzBot + ix] - fzSoil[fzTop + ix]));
                        double dSub = -((fxSub[fxRow + ix + 1] - fxSub[fxRow + ix]) + (fzSub[fzBot + ix] - fzSub[fzTop + ix]));
                        double sNext = Math.Max(0.0, soilCur[c] + dSoil);
                        soilNext[c] = sNext;
                        subNext[c] = Math.Max(0.0, subCur[c] + dSub);

                        double newBase = bedrock[c] + sNext;
                        baseBed[c] = newBase;
                        bed[c] = newBase + bedDelta[c] + boulder[c];

                        double absD = Math.Abs(dSoil);
                        if (absD > maxSlumpDelta) maxSlumpDelta = absD;
                    }
                }

                (blk.SoilThicknessMeters, blk.NextSoilThickness) = (blk.NextSoilThickness, blk.SoilThicknessMeters);
                (blk.SubsurfaceWaterMeters, blk.NextSubsurfaceWater) = (blk.NextSubsurfaceWater, blk.SubsurfaceWaterMeters);
                if (maxSlumpDelta > blk.LastMaxBedDeltaMeters)
                    blk.LastMaxBedDeltaMeters = maxSlumpDelta;
            });
        }

        double frameMaxDelta = 0.0;
        for (int i = 0; i < _awakeList.Count; i++)
        {
            if (_awakeList[i].LastMaxBedDeltaMeters > frameMaxDelta)
                frameMaxDelta = _awakeList[i].LastMaxBedDeltaMeters;
        }
        _pendingBedRevisionDeltaMeters += frameMaxDelta;
        if (_pendingBedRevisionDeltaMeters >= 5e-4)
        {
            _pendingBedRevisionDeltaMeters = 0.0;
            BedRevision++;
        }

        ExhumeBuriedBoulders();
    }

    private void ExhumeBuriedBoulders()
    {
        if (_trackedBoulders.Count == 0)
            return;

        for (int i = 0; i < _trackedBoulders.Count; i++)
        {
            BuriedBoulder b = _trackedBoulders[i];
            if (b.IsExhumed) continue;

            double currentBed = SampleBedElevationMeters(b.XMeters, b.ZMeters);
            if (currentBed < b.TopElevMeters - 0.10)
            {
                b.IsExhumed = true;
                double protrudingHeight = Math.Clamp(b.TopElevMeters - currentBed, 0.14, b.HeightMeters);
                AddBoulder(b.XMeters, b.ZMeters, b.RadiusMeters, protrudingHeight);
                ExhumedBoulderCount++;
            }
        }
    }

    private void FillBedHalo(WaterBlock blk)
    {
        int n = BlockCells;
        int pad = n + 2;
        for (int iz = 0; iz < n; iz++)
            Array.Copy(blk.BedMeters, iz * n, blk.PadBed, (iz + 1) * pad + 1, n);

        if (_blocks.TryGetValue((blk.Bx - 1, blk.Bz), out WaterBlock? west))
        {
            for (int iz = 0; iz < n; iz++)
                blk.PadBed[(iz + 1) * pad] = west.BedMeters[iz * n + (n - 1)];
        }
        else
        {
            for (int iz = 0; iz < n; iz++)
                blk.PadBed[(iz + 1) * pad] = blk.BedMeters[iz * n];
        }

        if (_blocks.TryGetValue((blk.Bx + 1, blk.Bz), out WaterBlock? east))
        {
            for (int iz = 0; iz < n; iz++)
                blk.PadBed[(iz + 1) * pad + (n + 1)] = east.BedMeters[iz * n];
        }
        else
        {
            for (int iz = 0; iz < n; iz++)
                blk.PadBed[(iz + 1) * pad + (n + 1)] = blk.BedMeters[iz * n + (n - 1)];
        }

        if (_blocks.TryGetValue((blk.Bx, blk.Bz - 1), out WaterBlock? north))
            Array.Copy(north.BedMeters, (n - 1) * n, blk.PadBed, 1, n);
        else
            Array.Copy(blk.BedMeters, 0, blk.PadBed, 1, n);

        if (_blocks.TryGetValue((blk.Bx, blk.Bz + 1), out WaterBlock? south))
            Array.Copy(south.BedMeters, 0, blk.PadBed, (n + 1) * pad + 1, n);
        else
            Array.Copy(blk.BedMeters, (n - 1) * n, blk.PadBed, (n + 1) * pad + 1, n);
    }

    private void FillDarcyHalo(WaterBlock blk)
    {
        int n = BlockCells;
        int pad = n + 2;
        double[] pBed = blk.PadBedrock!;
        double[] pSoil = blk.PadSoilThickness!;
        double[] pSub = blk.PadSubsurface!;

        for (int iz = 0; iz < n; iz++)
        {
            int srcRow = iz * n;
            int dstRow = (iz + 1) * pad + 1;
            Array.Copy(blk.BedrockElevMeters!, srcRow, pBed, dstRow, n);
            Array.Copy(blk.SoilThicknessMeters!, srcRow, pSoil, dstRow, n);
            Array.Copy(blk.SubsurfaceWaterMeters!, srcRow, pSub, dstRow, n);
        }

        // West
        if (_blocks.TryGetValue((blk.Bx - 1, blk.Bz), out WaterBlock? west) && west.HasWatershedData)
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n + (n - 1);
                int dst = (iz + 1) * pad;
                pBed[dst] = west.BedrockElevMeters![src];
                pSoil[dst] = west.SoilThicknessMeters![src];
                pSub[dst] = west.SubsurfaceWaterMeters![src];
            }
        }
        else
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n;
                int dst = (iz + 1) * pad;
                pBed[dst] = blk.BedrockElevMeters![src];
                pSoil[dst] = blk.SoilThicknessMeters![src];
                pSub[dst] = -1.0;
            }
        }

        // East
        if (_blocks.TryGetValue((blk.Bx + 1, blk.Bz), out WaterBlock? east) && east.HasWatershedData)
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n;
                int dst = (iz + 1) * pad + (n + 1);
                pBed[dst] = east.BedrockElevMeters![src];
                pSoil[dst] = east.SoilThicknessMeters![src];
                pSub[dst] = east.SubsurfaceWaterMeters![src];
            }
        }
        else
        {
            bool openEast = OpenOutflowMaxX && !IsBlockInDomain(blk.Bx + 1, blk.Bz);
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n + (n - 1);
                int dst = (iz + 1) * pad + (n + 1);
                if (openEast)
                {
                    pBed[dst] = blk.BedrockElevMeters![src];
                    pSoil[dst] = blk.SoilThicknessMeters![src];
                    pSub[dst] = 0.0;
                }
                else
                {
                    pBed[dst] = blk.BedrockElevMeters![src];
                    pSoil[dst] = blk.SoilThicknessMeters![src];
                    pSub[dst] = -1.0;
                }
            }
        }

        // North
        if (_blocks.TryGetValue((blk.Bx, blk.Bz - 1), out WaterBlock? north) && north.HasWatershedData)
        {
            int srcRow = (n - 1) * n;
            Array.Copy(north.BedrockElevMeters!, srcRow, pBed, 1, n);
            Array.Copy(north.SoilThicknessMeters!, srcRow, pSoil, 1, n);
            Array.Copy(north.SubsurfaceWaterMeters!, srcRow, pSub, 1, n);
        }
        else
        {
            for (int ix = 0; ix < n; ix++)
            {
                pBed[ix + 1] = blk.BedrockElevMeters![ix];
                pSoil[ix + 1] = blk.SoilThicknessMeters![ix];
                pSub[ix + 1] = -1.0;
            }
        }

        // South
        if (_blocks.TryGetValue((blk.Bx, blk.Bz + 1), out WaterBlock? south) && south.HasWatershedData)
        {
            int dstRow = (n + 1) * pad + 1;
            Array.Copy(south.BedrockElevMeters!, 0, pBed, dstRow, n);
            Array.Copy(south.SoilThicknessMeters!, 0, pSoil, dstRow, n);
            Array.Copy(south.SubsurfaceWaterMeters!, 0, pSub, dstRow, n);
        }
        else
        {
            int dstRow = (n + 1) * pad + 1;
            int srcRow = (n - 1) * n;
            for (int ix = 0; ix < n; ix++)
            {
                pBed[dstRow + ix] = blk.BedrockElevMeters![srcRow + ix];
                pSoil[dstRow + ix] = blk.SoilThicknessMeters![srcRow + ix];
                pSub[dstRow + ix] = -1.0;
            }
        }
    }

    private void FillSlumpHalo(WaterBlock blk)
    {
        int n = BlockCells;
        int pad = n + 2;
        double[] pBed = blk.PadBedrock!;
        double[] pSoil = blk.PadSoilThickness!;
        double[] pSub = blk.PadSubsurface!;

        for (int iz = 0; iz < n; iz++)
        {
            int srcRow = iz * n;
            int dstRow = (iz + 1) * pad + 1;
            Array.Copy(blk.BedrockElevMeters!, srcRow, pBed, dstRow, n);
            Array.Copy(blk.SoilThicknessMeters!, srcRow, pSoil, dstRow, n);
            Array.Copy(blk.SubsurfaceWaterMeters!, srcRow, pSub, dstRow, n);
        }

        if (_blocks.TryGetValue((blk.Bx - 1, blk.Bz), out WaterBlock? west) && west.HasWatershedData)
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n + (n - 1);
                int dst = (iz + 1) * pad;
                pBed[dst] = west.BedrockElevMeters![src];
                pSoil[dst] = west.SoilThicknessMeters![src];
                pSub[dst] = west.SubsurfaceWaterMeters![src];
            }
        }
        else
        {
            for (int iz = 0; iz < n; iz++)
                pSoil[(iz + 1) * pad] = -1.0;
        }

        if (_blocks.TryGetValue((blk.Bx + 1, blk.Bz), out WaterBlock? east) && east.HasWatershedData)
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n;
                int dst = (iz + 1) * pad + (n + 1);
                pBed[dst] = east.BedrockElevMeters![src];
                pSoil[dst] = east.SoilThicknessMeters![src];
                pSub[dst] = east.SubsurfaceWaterMeters![src];
            }
        }
        else
        {
            for (int iz = 0; iz < n; iz++)
                pSoil[(iz + 1) * pad + (n + 1)] = -1.0;
        }

        if (_blocks.TryGetValue((blk.Bx, blk.Bz - 1), out WaterBlock? north) && north.HasWatershedData)
        {
            int srcRow = (n - 1) * n;
            Array.Copy(north.BedrockElevMeters!, srcRow, pBed, 1, n);
            Array.Copy(north.SoilThicknessMeters!, srcRow, pSoil, 1, n);
            Array.Copy(north.SubsurfaceWaterMeters!, srcRow, pSub, 1, n);
        }
        else
        {
            for (int ix = 0; ix < n; ix++)
                pSoil[ix + 1] = -1.0;
        }

        if (_blocks.TryGetValue((blk.Bx, blk.Bz + 1), out WaterBlock? south) && south.HasWatershedData)
        {
            int dstRow = (n + 1) * pad + 1;
            Array.Copy(south.BedrockElevMeters!, 0, pBed, dstRow, n);
            Array.Copy(south.SoilThicknessMeters!, 0, pSoil, dstRow, n);
            Array.Copy(south.SubsurfaceWaterMeters!, 0, pSub, dstRow, n);
        }
        else
        {
            int dstRow = (n + 1) * pad + 1;
            for (int ix = 0; ix < n; ix++)
                pSoil[dstRow + ix] = -1.0;
        }
    }

    private void FillSedimentAdvectionHalo(WaterBlock blk)
    {
        int n = BlockCells;
        int pad = n + 2;
        double[] pSed = blk.PadSediment!;
        double[] pH = blk.PadDepth;
        double[] pQx = blk.PadQx;
        double[] pQz = blk.PadQz;

        for (int iz = 0; iz < n; iz++)
        {
            int srcRow = iz * n;
            int dstRow = (iz + 1) * pad + 1;
            Array.Copy(blk.SedimentDepthMeters!, srcRow, pSed, dstRow, n);
            Array.Copy(blk.DepthMeters, srcRow, pH, dstRow, n);
            Array.Copy(blk.QxM2PerSec, srcRow, pQx, dstRow, n);
            Array.Copy(blk.QzM2PerSec, srcRow, pQz, dstRow, n);
        }

        if (_blocks.TryGetValue((blk.Bx - 1, blk.Bz), out WaterBlock? west) && west.HasWatershedData)
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n + (n - 1);
                int dst = (iz + 1) * pad;
                pSed[dst] = west.SedimentDepthMeters![src];
                pH[dst] = west.DepthMeters[src];
                pQx[dst] = west.QxM2PerSec[src];
                pQz[dst] = west.QzM2PerSec[src];
            }
        }
        else
        {
            for (int iz = 0; iz < n; iz++)
            {
                int dst = (iz + 1) * pad;
                pSed[dst] = 0.0; pH[dst] = 0.0; pQx[dst] = 0.0; pQz[dst] = 0.0;
            }
        }

        if (_blocks.TryGetValue((blk.Bx + 1, blk.Bz), out WaterBlock? east) && east.HasWatershedData)
        {
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n;
                int dst = (iz + 1) * pad + (n + 1);
                pSed[dst] = east.SedimentDepthMeters![src];
                pH[dst] = east.DepthMeters[src];
                pQx[dst] = east.QxM2PerSec[src];
                pQz[dst] = east.QzM2PerSec[src];
            }
        }
        else
        {
            bool openEast = OpenOutflowMaxX && !IsBlockInDomain(blk.Bx + 1, blk.Bz);
            for (int iz = 0; iz < n; iz++)
            {
                int src = iz * n + (n - 1);
                int dst = (iz + 1) * pad + (n + 1);
                if (openEast)
                {
                    pSed[dst] = blk.SedimentDepthMeters![src];
                    pH[dst] = blk.DepthMeters[src];
                    pQx[dst] = Math.Max(0.0, blk.QxM2PerSec[src]);
                    pQz[dst] = blk.QzM2PerSec[src];
                }
                else
                {
                    pSed[dst] = 0.0; pH[dst] = 0.0; pQx[dst] = 0.0; pQz[dst] = 0.0;
                }
            }
        }

        if (_blocks.TryGetValue((blk.Bx, blk.Bz - 1), out WaterBlock? north) && north.HasWatershedData)
        {
            int srcRow = (n - 1) * n;
            Array.Copy(north.SedimentDepthMeters!, srcRow, pSed, 1, n);
            Array.Copy(north.DepthMeters, srcRow, pH, 1, n);
            Array.Copy(north.QxM2PerSec, srcRow, pQx, 1, n);
            Array.Copy(north.QzM2PerSec, srcRow, pQz, 1, n);
        }
        else
        {
            for (int ix = 0; ix < n; ix++)
            {
                int dst = ix + 1;
                pSed[dst] = 0.0; pH[dst] = 0.0; pQx[dst] = 0.0; pQz[dst] = 0.0;
            }
        }

        if (_blocks.TryGetValue((blk.Bx, blk.Bz + 1), out WaterBlock? south) && south.HasWatershedData)
        {
            int dstRow = (n + 1) * pad + 1;
            Array.Copy(south.SedimentDepthMeters!, 0, pSed, dstRow, n);
            Array.Copy(south.DepthMeters, 0, pH, dstRow, n);
            Array.Copy(south.QxM2PerSec, 0, pQx, dstRow, n);
            Array.Copy(south.QzM2PerSec, 0, pQz, dstRow, n);
        }
        else
        {
            int dstRow = (n + 1) * pad + 1;
            for (int ix = 0; ix < n; ix++)
            {
                int dst = dstRow + ix;
                pSed[dst] = 0.0; pH[dst] = 0.0; pQx[dst] = 0.0; pQz[dst] = 0.0;
            }
        }
    }

    private static double ComputeDarcyFaceFlux(
        double bedrockL, double soilL, double subL,
        double bedrockR, double soilR, double subR,
        double dx, double dtDarcy)
    {
        if (subL < 0.0 || subR < 0.0)
            return 0.0;

        double hSatL = soilL > 0.01 ? subL / SoilEffectivePorosityFrac : 0.0;
        double hSatR = soilR > 0.01 ? subR / SoilEffectivePorosityFrac : 0.0;
        double headL = bedrockL + hSatL;
        double headR = bedrockR + hSatR;
        double dH = headL - headR;

        double hSatUp = dH >= 0.0 ? hSatL : hSatR;
        double soilUp = dH >= 0.0 ? soilL : soilR;
        double subUp = dH >= 0.0 ? subL : subR;
        if (hSatUp <= 1e-7 || soilUp <= 0.01 || subUp <= 1e-8)
            return 0.0;

        double satFrac = Math.Clamp(hSatUp / soilUp, 0.0, 1.0);
        double kLatEff = SoilKLatMps * (1.0 + 3.0 * satFrac * satFrac);
        double flux = kLatEff * hSatUp * (dH / dx);
        double maxFlux = 0.20 * subUp * dx / dtDarcy;
        return Math.Clamp(flux, -maxFlux, maxFlux);
    }

    private static double ComputeSedimentFaceFluxX(
        double hL, double qxL, double sedL,
        double hR, double qxR, double sedR,
        double dx, double dtAdv)
    {
        if (sedL <= 1e-10 && sedR <= 1e-10) return 0.0;
        DesingularizeVel(hL, qxL, 0.0, out double uL, out _);
        DesingularizeVel(hR, qxR, 0.0, out double uR, out _);
        double uFace = 0.5 * (uL + uR);
        if (Math.Abs(uFace) < 1e-6) return 0.0;
        double sedUp = uFace >= 0.0 ? sedL : sedR;
        if (sedUp <= 1e-10) return 0.0;
        double flux = uFace * sedUp;
        double maxFlux = 0.20 * sedUp * dx / dtAdv;
        return Math.Clamp(flux, -maxFlux, maxFlux);
    }

    private static double ComputeSedimentFaceFluxZ(
        double hL, double qzL, double sedL,
        double hR, double qzR, double sedR,
        double dx, double dtAdv)
    {
        if (sedL <= 1e-10 && sedR <= 1e-10) return 0.0;
        DesingularizeVel(hL, 0.0, qzL, out _, out double vL);
        DesingularizeVel(hR, 0.0, qzR, out _, out double vR);
        double vFace = 0.5 * (vL + vR);
        if (Math.Abs(vFace) < 1e-6) return 0.0;
        double sedUp = vFace >= 0.0 ? sedL : sedR;
        if (sedUp <= 1e-10) return 0.0;
        double flux = vFace * sedUp;
        double maxFlux = 0.20 * sedUp * dx / dtAdv;
        return Math.Clamp(flux, -maxFlux, maxFlux);
    }

    private static void ComputeSlumpPair(
        double bedL, double soilL, double subL,
        double bedR, double soilR, double subR,
        double maxAngleDelta, double slumpAlpha,
        out double soilFlux, out double subFlux)
    {
        if (soilL < 0.0 || soilR < 0.0)
        {
            soilFlux = 0.0;
            subFlux = 0.0;
            return;
        }

        double elevL = bedL + soilL;
        double elevR = bedR + soilR;
        double diff = elevL - elevR;
        if (Math.Abs(diff) <= maxAngleDelta)
        {
            soilFlux = 0.0;
            subFlux = 0.0;
            return;
        }

        if (diff > 0.0)
        {
            if (soilL <= 0.001) { soilFlux = 0.0; subFlux = 0.0; return; }
            double excess = diff - maxAngleDelta;
            double transfer = Math.Min(0.22 * soilL, 0.22 * excess * slumpAlpha);
            soilFlux = transfer;
            subFlux = transfer * (subL / soilL);
        }
        else
        {
            if (soilR <= 0.001) { soilFlux = 0.0; subFlux = 0.0; return; }
            double excess = -diff - maxAngleDelta;
            double transfer = Math.Min(0.22 * soilR, 0.22 * excess * slumpAlpha);
            soilFlux = -transfer;
            subFlux = -transfer * (subR / soilR);
        }
    }

    private bool IsBlockInDomain(int bx, int bz)
    {
        double ox = bx * BlockSpanMeters;
        double oz = bz * BlockSpanMeters;
        return ox + BlockSpanMeters > MinDomainXMeters + 1e-6
            && ox < MaxDomainXMeters - 1e-6
            && oz + BlockSpanMeters > MinDomainZMeters + 1e-6
            && oz < MaxDomainZMeters - 1e-6;
    }

    private int WorldToBlockCoord(double w) => (int)Math.Floor(w / BlockSpanMeters);

    private void ForEachCellInBounds(
        double minX, double minZ, double maxX, double maxZ,
        Action<WaterBlock, int, int, double, double> action)
    {
        int bx0 = WorldToBlockCoord(minX);
        int bx1 = WorldToBlockCoord(maxX);
        int bz0 = WorldToBlockCoord(minZ);
        int bz1 = WorldToBlockCoord(maxZ);
        double half = CellSizeMeters * 0.5;

        for (int bz = bz0; bz <= bz1; bz++)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                if (!_blocks.TryGetValue((bx, bz), out WaterBlock? blk)) continue;
                int lx0 = Math.Max(0, (int)Math.Floor((minX - blk.OriginXMeters) / CellSizeMeters));
                int lx1 = Math.Min(BlockCells - 1, (int)Math.Floor((maxX - blk.OriginXMeters) / CellSizeMeters));
                int lz0 = Math.Max(0, (int)Math.Floor((minZ - blk.OriginZMeters) / CellSizeMeters));
                int lz1 = Math.Min(BlockCells - 1, (int)Math.Floor((maxZ - blk.OriginZMeters) / CellSizeMeters));
                for (int lz = lz0; lz <= lz1; lz++)
                {
                    double wz = blk.OriginZMeters + lz * CellSizeMeters + half;
                    for (int lx = lx0; lx <= lx1; lx++)
                    {
                        double wx = blk.OriginXMeters + lx * CellSizeMeters + half;
                        action(blk, lx, lz, wx, wz);
                    }
                }
            }
        }
    }

    private static double DistPointToSegment(double ax, double az, double bx, double bz, double px, double pz)
    {
        double dx = bx - ax;
        double dz = bz - az;
        double lenSq = dx * dx + dz * dz;
        double t = lenSq > 1e-9 ? Math.Clamp(((px - ax) * dx + (pz - az) * dz) / lenSq, 0.0, 1.0) : 0.0;
        double cx = ax + dx * t;
        double cz = az + dz * t;
        return Math.Sqrt((px - cx) * (px - cx) + (pz - cz) * (pz - cz));
    }

    private static double SmoothStep(double e0, double e1, double x)
    {
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }

    private sealed class WaterBlock
    {
        public readonly int Bx;
        public readonly int Bz;
        public readonly double OriginXMeters;
        public readonly double OriginZMeters;

        public readonly double[] BaseBedMeters;
        public readonly double[] BedDeltaMeters;
        public readonly double[] BoulderLiftMeters;
        public readonly double[] BedMeters;

        public double[] DepthMeters;
        public double[] QxM2PerSec;
        public double[] QzM2PerSec;
        public double[] NextDepth;
        public double[] NextQx;
        public double[] NextQz;

        public readonly double[] FaceXWeirMeters;
        public readonly double[] FaceXOpenFrac;
        public readonly double[] FaceZWeirMeters;
        public readonly double[] FaceZOpenFrac;
        public readonly double[] HaloRightWeirX;
        public readonly double[] HaloRightOpenX;
        public readonly double[] HaloBottomWeirZ;
        public readonly double[] HaloBottomOpenZ;

        public readonly double[] Froude;
        public readonly double[] Turbulence;
        public readonly bool[] IsJumpCell;

        // Pre-allocated scratch buffers (zero GC per step).
        public readonly double[] PadBed;
        public readonly double[] PadDepth;
        public readonly double[] PadQx;
        public readonly double[] PadQz;
        public readonly double[] FxH, FxQx, FxQz, SxLeft, SxRight;
        public readonly double[] FzH, FzQx, FzQz, SzLeft, SzRight;

        public bool IsAwake = true;
        public double CalmDurationSeconds;
        public double MaxWaveSpeedMps = 1.0;
        public int WetCellCount;
        public int TurbulentCellCount;
        public bool TouchWest, TouchEast, TouchNorth, TouchSouth;
        public double LastEastOutflowM3PerSec;
        public double LastRainInflowM3;
        public double LastMaxBedDeltaMeters;

        // Optional watershed & fluvial morphodynamics buffers (allocated only in watershed mode).
        public bool HasWatershedData;
        public double[]? BedrockElevMeters;
        public double[]? SoilThicknessMeters;
        public double[]? InitialSoilThicknessMeters;
        public double[]? ArmorFrac;
        public double[]? SnowSweMeters;
        public double[]? SubsurfaceWaterMeters;
        public double[]? CumulativeInfiltrationMeters;
        public double[]? SedimentDepthMeters;
        public double[]? NextSubsurfaceWater;
        public double[]? NextSedimentDepth;
        public double[]? NextSoilThickness;
        public double[]? PadBedrock;
        public double[]? PadSoilThickness;
        public double[]? PadSubsurface;
        public double[]? PadSediment;
        public double[]? DarcyFx, DarcyFz;
        public double[]? SedFx, SedFz;
        public double[]? SlumpFx, SlumpFz;
        public double[]? BaseGrainD50Meters;
        public double[]? EffectiveAslMeters;
        public double[]? RockTensileStrengthMpa;
        public double[]? FractureWeaknessFrac;
        public double[]? BedrockErodibilityFactor;

        private readonly int _n;

        public WaterBlock(int bx, int bz, double ox, double oz, int n, double dx, Func<double, double, double> terrain)
        {
            Bx = bx;
            Bz = bz;
            OriginXMeters = ox;
            OriginZMeters = oz;
            _n = n;

            int count = n * n;
            int padCount = (n + 2) * (n + 2);
            int fxCount = n * (n + 1);
            int fzCount = (n + 1) * n;

            BaseBedMeters = new double[count];
            BedDeltaMeters = new double[count];
            BoulderLiftMeters = new double[count];
            BedMeters = new double[count];
            DepthMeters = new double[count];
            QxM2PerSec = new double[count];
            QzM2PerSec = new double[count];
            NextDepth = new double[count];
            NextQx = new double[count];
            NextQz = new double[count];

            FaceXWeirMeters = new double[count];
            FaceXOpenFrac = new double[count];
            FaceZWeirMeters = new double[count];
            FaceZOpenFrac = new double[count];
            HaloRightWeirX = new double[n];
            HaloRightOpenX = new double[n];
            HaloBottomWeirZ = new double[n];
            HaloBottomOpenZ = new double[n];

            Array.Fill(FaceXWeirMeters, NoWeirSentinel);
            Array.Fill(FaceXOpenFrac, 1.0);
            Array.Fill(FaceZWeirMeters, NoWeirSentinel);
            Array.Fill(FaceZOpenFrac, 1.0);
            Array.Fill(HaloRightWeirX, NoWeirSentinel);
            Array.Fill(HaloRightOpenX, 1.0);
            Array.Fill(HaloBottomWeirZ, NoWeirSentinel);
            Array.Fill(HaloBottomOpenZ, 1.0);

            Froude = new double[count];
            Turbulence = new double[count];
            IsJumpCell = new bool[count];

            PadBed = new double[padCount];
            PadDepth = new double[padCount];
            PadQx = new double[padCount];
            PadQz = new double[padCount];

            FxH = new double[fxCount];
            FxQx = new double[fxCount];
            FxQz = new double[fxCount];
            SxLeft = new double[fxCount];
            SxRight = new double[fxCount];

            FzH = new double[fzCount];
            FzQx = new double[fzCount];
            FzQz = new double[fzCount];
            SzLeft = new double[fzCount];
            SzRight = new double[fzCount];

            double half = dx * 0.5;
            for (int lz = 0; lz < n; lz++)
            {
                double wz = oz + lz * dx + half;
                int row = lz * n;
                for (int lx = 0; lx < n; lx++)
                {
                    double wx = ox + lx * dx + half;
                    double b = terrain(wx, wz);
                    BaseBedMeters[row + lx] = b;
                    BedMeters[row + lx] = b;
                }
            }
        }

        public void EnsureWatershedArrays()
        {
            if (HasWatershedData) return;
            int n = _n;
            int count = n * n;
            int padCount = (n + 2) * (n + 2);
            int fxCount = n * (n + 1);
            int fzCount = (n + 1) * n;

            BedrockElevMeters = new double[count];
            SoilThicknessMeters = new double[count];
            InitialSoilThicknessMeters = new double[count];
            ArmorFrac = new double[count];
            SnowSweMeters = new double[count];
            SubsurfaceWaterMeters = new double[count];
            CumulativeInfiltrationMeters = new double[count];
            SedimentDepthMeters = new double[count];
            NextSubsurfaceWater = new double[count];
            NextSedimentDepth = new double[count];
            NextSoilThickness = new double[count];

            PadBedrock = new double[padCount];
            PadSoilThickness = new double[padCount];
            PadSubsurface = new double[padCount];
            PadSediment = new double[padCount];

            DarcyFx = new double[fxCount];
            DarcyFz = new double[fzCount];
            SedFx = new double[fxCount];
            SedFz = new double[fzCount];
            SlumpFx = new double[fxCount];
            SlumpFz = new double[fzCount];

            BaseGrainD50Meters = new double[count];
            EffectiveAslMeters = new double[count];
            RockTensileStrengthMpa = new double[count];
            FractureWeaknessFrac = new double[count];
            BedrockErodibilityFactor = new double[count];

            Array.Fill(BaseGrainD50Meters, BaseD50Meters);
            Array.Fill(EffectiveAslMeters, 3020.0);
            Array.Fill(RockTensileStrengthMpa, 7.0);
            Array.Fill(FractureWeaknessFrac, 0.0);
            Array.Fill(BedrockErodibilityFactor, 1.0);

            HasWatershedData = true;
        }

        public void Wake()
        {
            IsAwake = true;
            CalmDurationSeconds = 0.0;
        }
    }
}
