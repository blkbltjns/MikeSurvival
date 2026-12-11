using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Canonical meteorological forcing bundle for a single vertical step of the unified 2 m watershed solver.
/// Mirrors <c>VertParamsBuf</c> in <c>godot/Shaders/watershed_2m_vertical.glsl</c> field-for-field.
/// </summary>
public readonly struct UnifiedWatershedForcing
{
    private static readonly Fraction MmPerHourToMpsDivisor = Fraction.Of(3_600_000.0);
    private static readonly Fraction SecondsPerDay = Fraction.Of(86_400.0);
    private static readonly Fraction HoursPerDay = Fraction.Of(24.0);
    private static readonly Fraction DaysPerYear = Fraction.Of(365.0);
    private static readonly Fraction TwoPi = Fraction.Of(6.2831853071795865);
    private static readonly Fraction DegToRad = Fraction.Of(0.017453292519943295);
    private static readonly Fraction RockiesLatitudeRad = Fraction.Of(40.0 * 0.017453292519943295);
    private static readonly Fraction AxialTiltRad = Fraction.Of(23.44 * 0.017453292519943295);
    private static readonly Fraction SpringEquinoxDoy = Fraction.Of(81.0);
    private static readonly Fraction SolarNoonHour = Fraction.Of(12.0);
    private static readonly Fraction FifteenDegRad = Fraction.Of(15.0 * 0.017453292519943295);
    private static readonly Fraction MinNormSq = Fraction.Of(1.0e-12);

    public SpeedMps PrecipRateMps { get; }
    public TempC TempRefC { get; }
    public Meter RefElevAslMeters { get; }
    public IrradianceWPerM2 SolarIrradianceWPerM2 { get; }
    public Fraction SunDirX { get; }
    public Fraction SunDirY { get; }
    public Fraction SunDirZ { get; }
    public SpeedMps WindSpeedMps { get; }
    public PressureKpa VpdKpa { get; }

    public UnifiedWatershedForcing(
        SpeedMps precipRateMps,
        TempC tempRefC,
        Meter refElevAslMeters,
        IrradianceWPerM2 solarIrradianceWPerM2,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        SpeedMps windSpeedMps,
        PressureKpa vpdKpa)
    {
        PrecipRateMps = precipRateMps;
        TempRefC = tempRefC;
        RefElevAslMeters = refElevAslMeters;
        SolarIrradianceWPerM2 = solarIrradianceWPerM2;
        SunDirX = sunDirX;
        SunDirY = sunDirY;
        SunDirZ = sunDirZ;
        WindSpeedMps = windSpeedMps;
        VpdKpa = vpdKpa;
    }

    public static UnifiedWatershedForcing FromPrecipMmPerHour(
        PrecipRateMmPerHour precipRateMmPerHour,
        TempC tempRefC,
        Meter refElevAslMeters,
        IrradianceWPerM2 solarIrradianceWPerM2,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        SpeedMps windSpeedMps,
        PressureKpa vpdKpa)
    {
        SpeedMps precipMps = SpeedMps.Mps(precipRateMmPerHour.MmPerHour() / MmPerHourToMpsDivisor);
        return new UnifiedWatershedForcing(
            precipMps, tempRefC, refElevAslMeters, solarIrradianceWPerM2,
            sunDirX, sunDirY, sunDirZ, windSpeedMps, vpdKpa);
    }

    /// <summary>
    /// Stateless, observer-invariant forcing extraction from <see cref="RockiesWeatherModel"/> at any
    /// signed world timestamp (including negative pre-Day-0 water-year timestamps).
    /// </summary>
    public static UnifiedWatershedForcing FromRockiesWeather(
        RockiesWeatherModel weather,
        Meter sampleXMeters,
        Meter sampleZMeters,
        Meter refElevAslMeters,
        WorldTimeSeconds worldTime,
        int day0DayOfYear = 121)
    {
        if (weather is null)
            throw new ArgumentNullException(nameof(weather));

        RockiesWeatherSample sample = weather.SampleAt(sampleXMeters, sampleZMeters, refElevAslMeters, worldTime);
        SpeedMps precipMps = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.PrecipRateMmPerHour) / MmPerHourToMpsDivisor);
        IrradianceWPerM2 solar = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, sample.SolarRadiationWPerM2));
        PressureKpa esKpa = WatershedHydrologyPhysics.ComputeSaturationVaporPressureWaterKpa(sample.AirTempC);
        Fraction deficit = (Fraction.One - sample.RelativeHumidityFrac.Limit01()).Limit01();
        PressureKpa vpdKpa = PressureKpa.Kpa(esKpa.Kpa() * deficit);

        ComputeSolarUnitDirection40N(worldTime, day0DayOfYear, out Fraction sx, out Fraction sy, out Fraction sz);

        return new UnifiedWatershedForcing(
            precipRateMps: precipMps,
            tempRefC: sample.AirTempC,
            refElevAslMeters: refElevAslMeters,
            solarIrradianceWPerM2: solar,
            sunDirX: sx,
            sunDirY: sy,
            sunDirZ: sz,
            windSpeedMps: sample.WindSpeedMps,
            vpdKpa: vpdKpa);
    }

    /// <summary>
    /// Deterministic 40 deg N Colorado Front Range solar unit direction vector (+X east, +Y up, +Z south)
    /// for any signed world timestamp.
    /// </summary>
    public static void ComputeSolarUnitDirection40N(
        WorldTimeSeconds worldTime,
        int day0DayOfYear,
        out Fraction sunDirX,
        out Fraction sunDirY,
        out Fraction sunDirZ)
    {
        Fraction worldDays = worldTime.Seconds() / SecondsPerDay;
        Fraction dayFloor = worldDays.Floor();
        Fraction hourOfDay = (worldDays - dayFloor) * HoursPerDay;

        Fraction rawDoy = Fraction.Of(day0DayOfYear) + dayFloor;
        Fraction doy = rawDoy - (rawDoy / DaysPerYear).Floor() * DaysPerYear;

        Fraction decl = AxialTiltRad * (TwoPi * (doy - SpringEquinoxDoy) / DaysPerYear).Sin();
        Fraction hourAngle = (hourOfDay - SolarNoonHour) * FifteenDegRad;

        Fraction sinLat = RockiesLatitudeRad.Sin();
        Fraction cosLat = RockiesLatitudeRad.Cos();
        Fraction sinDecl = decl.Sin();
        Fraction cosDecl = decl.Cos();
        Fraction cosHa = hourAngle.Cos();
        Fraction sinHa = hourAngle.Sin();

        // Standard ENU solar vector (+X east, +Y up, +Z south):
        // east = -cos(decl)*sin(ha), up = sin(lat)*sin(decl) + cos(lat)*cos(decl)*cos(ha),
        // south = cos(lat)*sin(decl) - sin(lat)*cos(decl)*cos(ha) -> negated for +Z south when sun is south
        Fraction sy = sinLat * sinDecl + cosLat * cosDecl * cosHa;
        Fraction sx = -(cosDecl * sinHa);
        Fraction sz = -(cosLat * sinDecl - sinLat * cosDecl * cosHa);

        Fraction normSq = sx * sx + sy * sy + sz * sz;
        if (normSq > MinNormSq)
        {
            Fraction inv = Fraction.One / normSq.Sqrt();
            sunDirX = sx * inv;
            sunDirY = sy * inv;
            sunDirZ = sz * inv;
        }
        else
        {
            sunDirX = Fraction.Zero;
            sunDirY = Fraction.One;
            sunDirZ = Fraction.Zero;
        }
    }
}

/// <summary>
/// Single-source-of-truth physical parameter bundle shared equation-for-equation between
/// <see cref="UnifiedWatershedSolver"/> and <c>godot/Shaders/watershed_2m_*.glsl</c>.
/// </summary>
public readonly struct UnifiedWatershedPhysicsParams
{
    private static readonly Fraction MmPerDayToMpsDivisor = Fraction.Of(86_400_000.0);

    public SpeedMps KSatVertMps { get; }
    public SpeedMps KSatLatMps { get; }
    public Meter PsiFMeters { get; }
    public Fraction ThetaE { get; }
    public Fraction SFc { get; }
    public Fraction SWp { get; }
    public Fraction LapseCPerM { get; }
    public Fraction HockTempFactorMpsPerC { get; }
    public Fraction HockRadFactorMpsPerCWm2 { get; }
    public Fraction HoodSublimRateCoeff { get; }
    public ManningRoughness ManningN { get; }
    public Fraction GravityMps2 { get; }

    public UnifiedWatershedPhysicsParams(
        SpeedMps kSatVertMps,
        SpeedMps kSatLatMps,
        Meter psiFMeters,
        Fraction thetaE,
        Fraction sFc,
        Fraction sWp,
        Fraction lapseCPerM,
        Fraction hockTempFactorMpsPerC,
        Fraction hockRadFactorMpsPerCWm2,
        Fraction hoodSublimRateCoeff,
        ManningRoughness manningN,
        Fraction gravityMps2)
    {
        KSatVertMps = kSatVertMps;
        KSatLatMps = kSatLatMps;
        PsiFMeters = Meter.Max(Meter.Zero, psiFMeters);
        ThetaE = thetaE.LimitTo(Fraction.Of(0.05), Fraction.Of(0.85));
        SFc = sFc.LimitTo(Fraction.Of(0.10), Fraction.Of(0.95));
        SWp = sWp.LimitTo(Fraction.Of(0.01), SFc);
        LapseCPerM = Fraction.Max(Fraction.Zero, lapseCPerM);
        HockTempFactorMpsPerC = Fraction.Max(Fraction.Zero, hockTempFactorMpsPerC);
        HockRadFactorMpsPerCWm2 = Fraction.Max(Fraction.Zero, hockRadFactorMpsPerCWm2);
        HoodSublimRateCoeff = Fraction.Max(Fraction.Zero, hoodSublimRateCoeff);
        ManningN = manningN;
        GravityMps2 = Fraction.Max(Fraction.Of(0.1), gravityMps2);
    }

    public static UnifiedWatershedPhysicsParams Default { get; } = new(
        kSatVertMps: UnifiedWatershedConstants.KsMps,
        kSatLatMps: UnifiedWatershedConstants.DarcyLateralK,
        psiFMeters: UnifiedWatershedConstants.PsiF,
        thetaE: UnifiedWatershedConstants.ThetaE,
        sFc: UnifiedWatershedConstants.SFc,
        sWp: Fraction.Of(0.14),
        lapseCPerM: Fraction.Of(0.0065),
        hockTempFactorMpsPerC: UnifiedWatershedConstants.HockMeltFactor / MmPerDayToMpsDivisor,
        hockRadFactorMpsPerCWm2: UnifiedWatershedConstants.HockRadiationMeltFactor / MmPerDayToMpsDivisor,
        hoodSublimRateCoeff: (UnifiedWatershedConstants.HoodSublimCoeff * UnifiedWatershedConstants.HoodSublimWindCoeff) / MmPerDayToMpsDivisor,
        manningN: UnifiedWatershedConstants.ManningN,
        gravityMps2: UnifiedWatershedConstants.GravityMps2);
}

/// <summary>
/// Upstream tributary inflow injection applied at a specific 2 m entry cell during an SWE substep.
/// Mirrors <c>EntryInflow</c> in <c>godot/Shaders/watershed_2m_surface_swe.glsl</c>.
/// </summary>
public readonly struct UnifiedUpstreamEntryInflow
{
    public int CellX { get; }
    public int CellZ { get; }
    public Meter AddDepthMeters { get; }

    public UnifiedUpstreamEntryInflow(int cellX, int cellZ, Meter addDepthMeters)
    {
        CellX = cellX;
        CellZ = cellZ;
        AddDepthMeters = Meter.Max(Meter.Zero, addDepthMeters);
    }

    public static UnifiedUpstreamEntryInflow FromDischarge(
        int cellX,
        int cellZ,
        DischargeM3PerSec discharge,
        WorldSeconds subStepDuration,
        AreaM2 cellAreaM2)
    {
        VolumeM3 vol = discharge * subStepDuration;
        Meter depth = vol / cellAreaM2;
        return new UnifiedUpstreamEntryInflow(cellX, cellZ, depth);
    }
}

/// <summary>
/// Exact SI volumetric water-budget audit across all in-basin 2 m cells of a sub-basin.
/// </summary>
public readonly struct UnifiedBasinMassAudit
{
    public VolumeM3 SweVolumeM3 { get; }
    public VolumeM3 SoilWaterVolumeM3 { get; }
    public VolumeM3 SurfaceWaterVolumeM3 { get; }
    public VolumeM3 CanopyStoreVolumeM3 { get; }
    public VolumeM3 TotalStoredVolumeM3 { get; }
    public VolumeM3 CumulativeLossVolumeM3 { get; }
    public VolumeM3 TotalAccountedVolumeM3 { get; }
    public VolumeM3 CumulativeMouthOutflowVolumeM3 { get; }
    public VolumeM3 InitialStoredVolumeM3 { get; }
    public VolumeM3 CumulativeEffectiveInputVolumeM3 { get; }
    public VolumeM3 CumulativeUpstreamInflowVolumeM3 { get; }
    public VolumeM3 AbsoluteResidualVolumeM3 { get; }
    public Fraction RelativeMassErrorFrac { get; }

    public UnifiedBasinMassAudit(
        VolumeM3 sweVolumeM3,
        VolumeM3 soilWaterVolumeM3,
        VolumeM3 surfaceWaterVolumeM3,
        VolumeM3 canopyStoreVolumeM3,
        VolumeM3 cumulativeLossVolumeM3,
        VolumeM3 cumulativeMouthOutflowVolumeM3,
        VolumeM3 initialStoredVolumeM3,
        VolumeM3 cumulativeEffectiveInputVolumeM3,
        VolumeM3 cumulativeUpstreamInflowVolumeM3)
    {
        SweVolumeM3 = sweVolumeM3;
        SoilWaterVolumeM3 = soilWaterVolumeM3;
        SurfaceWaterVolumeM3 = surfaceWaterVolumeM3;
        CanopyStoreVolumeM3 = canopyStoreVolumeM3;
        TotalStoredVolumeM3 = sweVolumeM3 + soilWaterVolumeM3 + surfaceWaterVolumeM3 + canopyStoreVolumeM3;
        CumulativeLossVolumeM3 = cumulativeLossVolumeM3;
        TotalAccountedVolumeM3 = TotalStoredVolumeM3 + cumulativeLossVolumeM3;
        CumulativeMouthOutflowVolumeM3 = cumulativeMouthOutflowVolumeM3;
        InitialStoredVolumeM3 = initialStoredVolumeM3;
        CumulativeEffectiveInputVolumeM3 = cumulativeEffectiveInputVolumeM3;
        CumulativeUpstreamInflowVolumeM3 = cumulativeUpstreamInflowVolumeM3;

        Fraction expected = (initialStoredVolumeM3 + cumulativeEffectiveInputVolumeM3 + cumulativeUpstreamInflowVolumeM3).CubicMeters();
        Fraction actual = TotalAccountedVolumeM3.CubicMeters();
        Fraction absDiff = (actual - expected).Abs();
        AbsoluteResidualVolumeM3 = VolumeM3.CubicMeters(absDiff);
        Fraction denom = Fraction.Max(expected, Fraction.Of(1.0e-9));
        RelativeMassErrorFrac = absDiff / denom;
    }
}

/// <summary>
/// Canonical C# reference implementation of the unified 2 m two-layer full-watershed hydrology engine.
/// Maintains equation-for-equation parity with <c>godot/Shaders/watershed_2m_vertical.glsl</c> and
/// <c>godot/Shaders/watershed_2m_surface_swe.glsl</c>:
/// <list type="bullet">
///   <item>1-minute canonical vertical pass: precipitation partitioning, canopy interception &amp; evaporation,
///         Winstral wind drift, 2 m slope/aspect Hock snowmelt &amp; Hood sublimation, bounded Green-Ampt infiltration
///         (0 on bare bedrock -&gt; instant sheet runoff), Priestley-Taylor ET with plant root uptake, and symmetric
///         conservative Darcy lateral seepage strictly above field capacity <c>S_fc</c> with headwater spring exfiltration.</item>
///   <item>Sparse <c>Tile16x16</c> 2D shallow-water gravity-wave pass (<c>dt = 0.25 s</c>): Bates et al. (2010)
///         Manning-damped inertial flux with Audusse hydrostatic reconstruction (exact lake-at-rest C-property and
///         dry-pond rim filling), downslope Green-Ampt re-infiltration, upstream <see cref="SubBasinMouthHydrograph"/>
///         injection, and pour-point mouth outflow recording.</item>
///   <item>100% deterministic, strictly observer-invariant fixed-cadence stepping, live 2 m terrain edit support
///         (<see cref="ApplyTerrainDelta2m(int, int, Meter)"/>), and pre-Day-1 climate-year summary generation.</item>
/// </list>
/// </summary>
public sealed class UnifiedWatershedSolver
{
    private const byte FlagInBasin = 1;
    private const byte FlagIsOutlet = 2;
    private const int TileSize = UnifiedWatershedConstants.TileSize; // 16
    private const int ParallelCellThreshold = 4096;

    // Exact shared shader thresholds & coefficients (strictly pure Fraction)
    private static readonly Fraction Half = Fraction.Of(0.5);
    private static readonly Fraction Two = Fraction.Of(2.0);
    private static readonly Fraction TwoPointFive = Fraction.Of(2.5);
    private static readonly Fraction MinNormYSq = Fraction.Of(0.01);
    private static readonly Fraction CanopyShadeRadAtten = Fraction.Of(0.72);
    private static readonly Fraction CanopyShadeSublAtten = Fraction.Of(0.55);
    private static readonly Fraction CanopyEvapBaseRate = Fraction.Of(3.5e-8);
    private static readonly Fraction CanopyEvapMinFactor = Fraction.Of(0.25);
    private static readonly Fraction CanopyEvapRadScale = Fraction.Of(0.002);
    private static readonly Fraction CanopyCapPerLaiM = UnifiedWatershedConstants.CanopyStoragePerLaiMeters.Meters();
    private static readonly Fraction TinySwe = Fraction.Of(1.0e-7);
    private static readonly Fraction TinySoilCap = Fraction.Of(1.0e-5);
    private static readonly Fraction TinyDepth = Fraction.Of(1.0e-6);
    private static readonly Fraction WetTileSurfThreshold = Fraction.Of(1.0e-5);
    private static readonly Fraction WetTileFluxThreshold = Fraction.Of(1.0e-6);
    private static readonly Fraction MinDeficitTheta = Fraction.Of(0.02);
    private static readonly Fraction MinCumInfilM = Fraction.Of(0.005);
    private static readonly Fraction WetFrontRecoveryMps = Fraction.Of(2.0e-6);
    private static readonly Fraction EtSnowMaskM = Fraction.Of(0.005);
    private static readonly Fraction EtMinTempC = Fraction.Of(0.5);
    private static readonly Fraction MinStressSpan = Fraction.Of(0.05);
    private static readonly Fraction MinRootRegolithM = Fraction.Of(0.05);
    private static readonly Fraction MinRootEff = Fraction.Of(0.15);
    private static readonly Fraction BeerExtinctionK = Fraction.Of(0.55);
    private static readonly Fraction PtAlpha = UnifiedWatershedConstants.PriestleyTaylorAlpha;
    private static readonly Fraction PtRadCoeff = Fraction.Of(1.2e-10);
    private static readonly Fraction PtVpdCoeff = Fraction.Of(4.0e-9);
    private static readonly Fraction PtTempScaleC = Fraction.Of(15.0);
    private static readonly Fraction PtTempMaxScale = Fraction.Of(1.5);
    private static readonly Fraction BareSoilEtWeight = Fraction.Of(0.20);
    private static readonly Fraction VegEtWeight = Fraction.Of(0.80);
    private static readonly Fraction MinDarcyRegolithM = Fraction.Of(0.001);
    private static readonly Fraction MinDarcyWtRegolithM = Fraction.Of(1.0e-4);
    private static readonly Fraction MaxDarcySat = Fraction.Of(1.2);
    private static readonly Fraction MinDarcyMob = Fraction.Of(1.0e-7);
    private static readonly Fraction DarcyMinKFrac = Fraction.Of(0.05);
    private static readonly Fraction DarcyRelKFrac = Fraction.Of(0.95);
    private static readonly Fraction FaceFluxDrainCap = Fraction.Of(0.22);
    private static readonly Fraction SweMinHFlowPow = Fraction.Of(0.002);
    private static readonly Fraction SweSevenThirds = Fraction.Of(7.0 / 3.0);
    private static readonly Fraction SweMaxFroudeScale = Fraction.Of(0.70);
    private static readonly Fraction SweMaxVelMps = Fraction.Of(6.0);
    private static readonly Fraction OutletWeirCoeff = Fraction.Of(0.65);
    private static readonly Fraction ClimateStandingThresholdM = Fraction.Of(0.015);
    private static readonly Fraction SnowToSweDensityRatio =
        UnifiedWatershedConstants.WaterDensityKgM3.KgPerM3() / UnifiedWatershedConstants.SnowDensityKgM3.KgPerM3();

    public UnifiedSubBasinDescriptor Descriptor { get; }
    public UnifiedWatershedPhysicsParams Physics { get; }
    public SubBasinMouthHydrograph MouthHydrograph { get; }

    public int GridWidth { get; }
    public int GridHeight { get; }
    public int CellCount { get; }
    public int TilesX { get; }
    public int TilesY { get; }
    public int TileCount { get; }
    public Meter CellSizeMeters { get; }
    public AreaM2 CellAreaM2 { get; }

    public WorldTimeSeconds CurrentWorldTime { get; private set; }
    public VolumeM3 CumulativeMouthOutflowM3 => VolumeM3.CubicMeters(_cumulativeMouthOutflowM3);

    // Static 2 m cell arrays (SI values stored in exact IEEE-754 Fraction)
    private readonly Fraction[] _elevM;
    private readonly Fraction[] _regolithM;
    private readonly Fraction[] _nx;
    private readonly Fraction[] _ny;
    private readonly Fraction[] _nz;
    private readonly Fraction[] _canopyShade;
    private readonly Fraction[] _snowPass;
    private readonly Fraction[] _windDrift;
    private readonly Fraction[] _treeLai;
    private readonly Fraction[] _rootDepthM;
    private readonly byte[] _flags;

    // Ping-pong dynamic 2 m cell arrays
    private Fraction[] _sweCur;
    private Fraction[] _soilCur;
    private Fraction[] _surfCur;
    private Fraction[] _cumInfCur;
    private Fraction[] _qxCur;
    private Fraction[] _qzCur;
    private Fraction[] _canopyCur;
    private Fraction[] _lossCur;

    private Fraction[] _sweNext;
    private Fraction[] _soilNext;
    private Fraction[] _surfNext;
    private Fraction[] _cumInfNext;
    private Fraction[] _qxNext;
    private Fraction[] _qzNext;
    private Fraction[] _canopyNext;
    private Fraction[] _lossNext;

    // Sparse Tile16x16 active list buffers
    private readonly byte[] _tileActive;
    private readonly int[] _activeTiles;
    private int _activeTileCount;
    private readonly Fraction[] _tileOutflowScratch;
    private readonly Fraction[] _rowInputScratch;

    // Mass-conservation accounting (exact SI m^3)
    private Fraction _initialStoredVolumeM3;
    private Fraction _cumulativeEffectiveInputM3;
    private Fraction _cumulativeUpstreamInflowM3;
    private Fraction _cumulativeMouthOutflowM3;

    public UnifiedWatershedSolver(
        UnifiedBasinStaticGrid staticGrid,
        UnifiedWatershedPhysicsParams? physics = null,
        WorldTimeSeconds? initialTime = null,
        int hydrographCapacityMinutes = SubBasinMouthHydrograph.DefaultCapacityMinutes)
    {
        if (staticGrid is null)
            throw new ArgumentNullException(nameof(staticGrid));

        Descriptor = staticGrid.Descriptor;
        Physics = physics ?? UnifiedWatershedPhysicsParams.Default;
        GridWidth = Descriptor.GridWidth;
        GridHeight = Descriptor.GridHeight;
        CellCount = GridWidth * GridHeight;
        CellSizeMeters = Descriptor.CellSizeMeters;
        Fraction dxM = CellSizeMeters.Meters();
        CellAreaM2 = AreaM2.SquareMeters(dxM * dxM);

        TilesX = (GridWidth + TileSize - 1) / TileSize;
        TilesY = (GridHeight + TileSize - 1) / TileSize;
        TileCount = TilesX * TilesY;

        CurrentWorldTime = initialTime ?? WorldTimeSeconds.Zero;
        MouthHydrograph = new SubBasinMouthHydrograph(Descriptor.Id, hydrographCapacityMinutes);

        _elevM = new Fraction[CellCount];
        _regolithM = new Fraction[CellCount];
        _nx = new Fraction[CellCount];
        _ny = new Fraction[CellCount];
        _nz = new Fraction[CellCount];
        _canopyShade = new Fraction[CellCount];
        _snowPass = new Fraction[CellCount];
        _windDrift = new Fraction[CellCount];
        _treeLai = new Fraction[CellCount];
        _rootDepthM = new Fraction[CellCount];
        _flags = new byte[CellCount];

        _sweCur = new Fraction[CellCount];
        _soilCur = new Fraction[CellCount];
        _surfCur = new Fraction[CellCount];
        _cumInfCur = new Fraction[CellCount];
        _qxCur = new Fraction[CellCount];
        _qzCur = new Fraction[CellCount];
        _canopyCur = new Fraction[CellCount];
        _lossCur = new Fraction[CellCount];

        _sweNext = new Fraction[CellCount];
        _soilNext = new Fraction[CellCount];
        _surfNext = new Fraction[CellCount];
        _cumInfNext = new Fraction[CellCount];
        _qxNext = new Fraction[CellCount];
        _qzNext = new Fraction[CellCount];
        _canopyNext = new Fraction[CellCount];
        _lossNext = new Fraction[CellCount];

        _tileActive = new byte[TileCount];
        _activeTiles = new int[TileCount];
        _tileOutflowScratch = new Fraction[TileCount];
        _rowInputScratch = new Fraction[GridHeight];

        UnifiedCell2mStatic[] cells = staticGrid.Cells;
        for (int i = 0; i < CellCount; i++)
        {
            UnifiedCell2mStatic c = cells[i];
            _elevM[i] = c.ElevAslMeters.Meters();
            _regolithM[i] = c.RegolithDepthMeters.Meters();
            _nx[i] = c.NormalX;
            _nz[i] = c.NormalZ;
            Fraction nySq = Fraction.Max(Fraction.One - c.NormalX * c.NormalX - c.NormalZ * c.NormalZ, MinNormYSq);
            _ny[i] = c.NormalY > Fraction.Zero ? c.NormalY : nySq.Sqrt();
            _canopyShade[i] = c.CanopyShadeFrac;
            _snowPass[i] = c.CanopySnowPassFrac;
            _windDrift[i] = c.WindDriftMultFrac;
            _treeLai[i] = c.TreeLai.Index();
            _rootDepthM[i] = c.RootDepthMeters.Meters();
            _flags[i] = c.InBasin ? FlagInBasin : (byte)0;
        }

        if ((uint)Descriptor.PourPointCellX < (uint)GridWidth && (uint)Descriptor.PourPointCellZ < (uint)GridHeight)
        {
            int pourIdx = Descriptor.PourPointCellZ * GridWidth + Descriptor.PourPointCellX;
            if ((_flags[pourIdx] & FlagInBasin) != 0)
                _flags[pourIdx] |= FlagIsOutlet;
        }

        RebaselineMassAccounting();
    }

    /// <summary>Marks or clears an individual 2 m cell as a pour-point mouth outlet.</summary>
    public void SetOutletCell(int cellX, int cellZ, bool isOutlet)
    {
        if ((uint)cellX >= (uint)GridWidth || (uint)cellZ >= (uint)GridHeight)
            throw new ArgumentOutOfRangeException(nameof(cellX), "Outlet cell coordinates out of grid bounds.");
        int idx = cellZ * GridWidth + cellX;
        if (isOutlet)
            _flags[idx] |= FlagIsOutlet;
        else
            _flags[idx] = (byte)(_flags[idx] & ~FlagIsOutlet);
    }

    /// <summary>Clears all outlet cell flags (useful for synthetic closed-basin tests).</summary>
    public void ClearOutletCells()
    {
        for (int i = 0; i < CellCount; i++)
            _flags[i] = (byte)(_flags[i] & ~FlagIsOutlet);
    }

    /// <summary>Replaces the entire dynamic state array and resets mass-accounting baselines.</summary>
    public void InitializeDynamicState(UnifiedCell2mDynamic[] initialCells, WorldTimeSeconds? startTime = null)
    {
        if (initialCells is null)
            throw new ArgumentNullException(nameof(initialCells));
        if (initialCells.Length != CellCount)
            throw new ArgumentException("Dynamic array length must match GridWidth * GridHeight.", nameof(initialCells));

        Array.Clear(_tileActive, 0, _tileActive.Length);

        for (int z = 0; z < GridHeight; z++)
        {
            int ty = z / TileSize;
            int rowOff = z * GridWidth;
            for (int x = 0; x < GridWidth; x++)
            {
                int idx = rowOff + x;
                UnifiedCell2mDynamic d = initialCells[idx];
                Fraction swe = d.SweMeters.Meters();
                Fraction soil = d.SoilWaterMeters.Meters();
                Fraction surf = d.SurfaceDepthMeters.Meters();
                Fraction cumInf = d.CumInfilMeters.Meters();
                Fraction qx = d.QxM2PerSec;
                Fraction qz = d.QzM2PerSec;
                Fraction can = d.CanopyStoreMeters.Meters();
                Fraction loss = d.LossAccumMeters.Meters();

                _sweCur[idx] = swe;
                _soilCur[idx] = soil;
                _surfCur[idx] = surf;
                _cumInfCur[idx] = cumInf;
                _qxCur[idx] = qx;
                _qzCur[idx] = qz;
                _canopyCur[idx] = can;
                _lossCur[idx] = loss;

                _sweNext[idx] = swe;
                _soilNext[idx] = soil;
                _surfNext[idx] = surf;
                _cumInfNext[idx] = cumInf;
                _qxNext[idx] = qx;
                _qzNext[idx] = qz;
                _canopyNext[idx] = can;
                _lossNext[idx] = loss;

                if ((_flags[idx] & FlagInBasin) != 0 &&
                    (surf > WetTileSurfThreshold || qx.Abs() > WetTileFluxThreshold || qz.Abs() > WetTileFluxThreshold))
                {
                    _tileActive[ty * TilesX + (x / TileSize)] = 1;
                }
            }
        }

        if (startTime.HasValue)
            CurrentWorldTime = startTime.Value;

        MouthHydrograph.Clear();
        RebaselineMassAccounting();
    }

    /// <summary>Sets dynamic state for a single 2 m cell and marks its tile active if wet.</summary>
    public void SetCellDynamic(int cellX, int cellZ, UnifiedCell2mDynamic state)
    {
        if ((uint)cellX >= (uint)GridWidth || (uint)cellZ >= (uint)GridHeight)
            throw new ArgumentOutOfRangeException(nameof(cellX));

        int idx = cellZ * GridWidth + cellX;
        Fraction swe = state.SweMeters.Meters();
        Fraction soil = state.SoilWaterMeters.Meters();
        Fraction surf = state.SurfaceDepthMeters.Meters();
        Fraction cumInf = state.CumInfilMeters.Meters();
        Fraction qx = state.QxM2PerSec;
        Fraction qz = state.QzM2PerSec;
        Fraction can = state.CanopyStoreMeters.Meters();
        Fraction loss = state.LossAccumMeters.Meters();

        _sweCur[idx] = swe;
        _soilCur[idx] = soil;
        _surfCur[idx] = surf;
        _cumInfCur[idx] = cumInf;
        _qxCur[idx] = qx;
        _qzCur[idx] = qz;
        _canopyCur[idx] = can;
        _lossCur[idx] = loss;

        _sweNext[idx] = swe;
        _soilNext[idx] = soil;
        _surfNext[idx] = surf;
        _cumInfNext[idx] = cumInf;
        _qxNext[idx] = qx;
        _qzNext[idx] = qz;
        _canopyNext[idx] = can;
        _lossNext[idx] = loss;

        if ((_flags[idx] & FlagInBasin) != 0 &&
            (surf > WetTileSurfThreshold || qx.Abs() > WetTileFluxThreshold || qz.Abs() > WetTileFluxThreshold))
        {
            _tileActive[(cellZ / TileSize) * TilesX + (cellX / TileSize)] = 1;
        }
    }

    /// <summary>Recaptures the initial water storage baseline after manual test cell setup.</summary>
    public void RebaselineMassAccounting()
    {
        Fraction area = CellAreaM2.SquareMeters();
        Fraction sum = Fraction.Zero;
        for (int i = 0; i < CellCount; i++)
        {
            if ((_flags[i] & FlagInBasin) == 0)
                continue;
            sum += (_sweCur[i] + _soilCur[i] + _surfCur[i] + _canopyCur[i]) * area;
            _lossCur[i] = Fraction.Zero;
            _lossNext[i] = Fraction.Zero;
        }

        _initialStoredVolumeM3 = sum;
        _cumulativeEffectiveInputM3 = Fraction.Zero;
        _cumulativeUpstreamInflowM3 = Fraction.Zero;
        _cumulativeMouthOutflowM3 = Fraction.Zero;
    }

    public UnifiedCell2mStatic GetCellStatic(int cellX, int cellZ)
    {
        int idx = cellZ * GridWidth + cellX;
        return new UnifiedCell2mStatic(
            elevAslMeters: Meter.Meters(_elevM[idx]),
            regolithDepthMeters: Meter.Meters(_regolithM[idx]),
            normalX: _nx[idx],
            normalY: _ny[idx],
            normalZ: _nz[idx],
            canopyShadeFrac: _canopyShade[idx],
            canopySnowPassFrac: _snowPass[idx],
            windDriftMultFrac: _windDrift[idx],
            treeLai: LeafAreaIndex.Of(_treeLai[idx]),
            rootDepthMeters: Meter.Meters(_rootDepthM[idx]),
            inBasin: (_flags[idx] & FlagInBasin) != 0);
    }

    public UnifiedCell2mDynamic GetCellDynamic(int cellX, int cellZ)
    {
        int idx = cellZ * GridWidth + cellX;
        return new UnifiedCell2mDynamic(
            sweMeters: Meter.Meters(_sweCur[idx]),
            soilWaterMeters: Meter.Meters(_soilCur[idx]),
            surfaceDepthMeters: Meter.Meters(_surfCur[idx]),
            cumInfilMeters: Meter.Meters(_cumInfCur[idx]),
            qxM2PerSec: _qxCur[idx],
            qzM2PerSec: _qzCur[idx],
            canopyStoreMeters: Meter.Meters(_canopyCur[idx]),
            lossAccumMeters: Meter.Meters(_lossCur[idx]));
    }

    public void CopyDynamicStateTo(UnifiedCell2mDynamic[] destination)
    {
        if (destination is null)
            throw new ArgumentNullException(nameof(destination));
        if (destination.Length < CellCount)
            throw new ArgumentException("Destination buffer is smaller than CellCount.", nameof(destination));

        for (int i = 0; i < CellCount; i++)
        {
            destination[i] = new UnifiedCell2mDynamic(
                sweMeters: Meter.Meters(_sweCur[i]),
                soilWaterMeters: Meter.Meters(_soilCur[i]),
                surfaceDepthMeters: Meter.Meters(_surfCur[i]),
                cumInfilMeters: Meter.Meters(_cumInfCur[i]),
                qxM2PerSec: _qxCur[i],
                qzM2PerSec: _qzCur[i],
                canopyStoreMeters: Meter.Meters(_canopyCur[i]),
                lossAccumMeters: Meter.Meters(_lossCur[i]));
        }
    }

    public Fraction GetSoilSaturationFrac(int cellX, int cellZ)
    {
        int idx = cellZ * GridWidth + cellX;
        Fraction soilCap = _regolithM[idx] * Physics.ThetaE;
        if (soilCap <= TinySoilCap)
            return Fraction.Zero;
        return (_soilCur[idx] / soilCap).Limit01();
    }

    public Meter GetSnowDepthMeters(int cellX, int cellZ)
    {
        int idx = cellZ * GridWidth + cellX;
        return Meter.Meters(_sweCur[idx] * SnowToSweDensityRatio);
    }

    /// <summary>
    /// Live player terrain edit API: raises or lowers a 2 m cell immediately (digging a ditch or
    /// building a berm), updates local 2 m central-difference surface normals, and activates the
    /// owning 16 x 16 tile so the very next SWE substep reroutes water and soil wetting.
    /// </summary>
    public void ApplyTerrainDelta2m(int cellX, int cellZ, Meter deltaElevMeters)
    {
        if ((uint)cellX >= (uint)GridWidth || (uint)cellZ >= (uint)GridHeight)
            throw new ArgumentOutOfRangeException(nameof(cellX), "Terrain edit cell out of grid bounds.");

        int idx = cellZ * GridWidth + cellX;
        _elevM[idx] += deltaElevMeters.Meters();

        RecomputeCellNormal(cellX, cellZ);
        if (cellX > 0) RecomputeCellNormal(cellX - 1, cellZ);
        if (cellX + 1 < GridWidth) RecomputeCellNormal(cellX + 1, cellZ);
        if (cellZ > 0) RecomputeCellNormal(cellX, cellZ - 1);
        if (cellZ + 1 < GridHeight) RecomputeCellNormal(cellX, cellZ + 1);

        int tx = cellX / TileSize;
        int ty = cellZ / TileSize;
        _tileActive[ty * TilesX + tx] = 1;
        if (tx > 0 && (cellX % TileSize) == 0) _tileActive[ty * TilesX + (tx - 1)] = 1;
        if (tx + 1 < TilesX && (cellX % TileSize) == TileSize - 1) _tileActive[ty * TilesX + (tx + 1)] = 1;
        if (ty > 0 && (cellZ % TileSize) == 0) _tileActive[(ty - 1) * TilesX + tx] = 1;
        if (ty + 1 < TilesY && (cellZ % TileSize) == TileSize - 1) _tileActive[(ty + 1) * TilesX + tx] = 1;
    }

    /// <summary>World-coordinate convenience overload for <see cref="ApplyTerrainDelta2m(int, int, Meter)"/>.</summary>
    public bool ApplyTerrainDelta2m(Meter worldXMeters, Meter worldZMeters, Meter deltaElevMeters)
    {
        if (!Descriptor.TryWorldToCell(worldXMeters, worldZMeters, out int cx, out int cz))
            return false;
        ApplyTerrainDelta2m(cx, cz, deltaElevMeters);
        return true;
    }

    private void RecomputeCellNormal(int x, int z)
    {
        int xL = x > 0 ? x - 1 : x;
        int xR = x + 1 < GridWidth ? x + 1 : x;
        int zU = z > 0 ? z - 1 : z;
        int zD = z + 1 < GridHeight ? z + 1 : z;

        Fraction dx = CellSizeMeters.Meters();
        Fraction spanX = dx * Fraction.Of(xR - xL);
        Fraction spanZ = dx * Fraction.Of(zD - zU);

        Fraction dzdx = spanX > Fraction.Zero
            ? (_elevM[z * GridWidth + xR] - _elevM[z * GridWidth + xL]) / spanX
            : Fraction.Zero;
        Fraction dzdz = spanZ > Fraction.Zero
            ? (_elevM[zD * GridWidth + x] - _elevM[zU * GridWidth + x]) / spanZ
            : Fraction.Zero;

        Fraction nx = -dzdx;
        Fraction ny = Fraction.One;
        Fraction nz = -dzdz;
        Fraction invLen = Fraction.One / (nx * nx + ny * ny + nz * nz).Sqrt();

        int idx = z * GridWidth + x;
        _nx[idx] = nx * invLen;
        _ny[idx] = ny * invLen;
        _nz[idx] = nz * invLen;
    }

    /// <summary>
    /// Executes one canonical 1-minute vertical + subsurface Darcy seepage + headwater spring exfiltration pass.
    /// Exact equation-for-equation parity with <c>godot/Shaders/watershed_2m_vertical.glsl</c>.
    /// </summary>
    public void StepVertical1Min(in UnifiedWatershedForcing forcing)
        => StepVertical(in forcing, UnifiedWatershedConstants.CanonicalVerticalDtSec);

    /// <summary>
    /// Executes one vertical + subsurface Darcy seepage + headwater spring exfiltration pass over <paramref name="dtSec"/>.
    /// </summary>
    public void StepVertical(in UnifiedWatershedForcing forcing, WorldSeconds dtSec)
    {
        if (dtSec <= WorldSeconds.Zero)
            return;

        Fraction dt = dtSec.Seconds();
        Fraction dx = CellSizeMeters.Meters();
        Fraction cellArea = CellAreaM2.SquareMeters();
        Fraction precipMps = forcing.PrecipRateMps.Mps();
        Fraction tempRefC = forcing.TempRefC.Celsius();
        Fraction refElevM = forcing.RefElevAslMeters.Meters();
        Fraction solarWm2 = forcing.SolarIrradianceWPerM2.WPerM2();
        Fraction sunX = forcing.SunDirX;
        Fraction sunY = forcing.SunDirY;
        Fraction sunZ = forcing.SunDirZ;
        Fraction windMps = forcing.WindSpeedMps.Mps();
        Fraction vpd = forcing.VpdKpa.Kpa();

        Fraction kVert = Physics.KSatVertMps.Mps();
        Fraction kLat = Physics.KSatLatMps.Mps();
        Fraction psiF = Physics.PsiFMeters.Meters();
        Fraction thetaE = Physics.ThetaE;
        Fraction sFc = Physics.SFc;
        Fraction sWp = Physics.SWp;
        Fraction lapse = Physics.LapseCPerM;
        Fraction hockT = Physics.HockTempFactorMpsPerC;
        Fraction hockRad = Physics.HockRadFactorMpsPerCWm2;
        Fraction hoodSubl = Physics.HoodSublimRateCoeff;
        Fraction stressSpan = Fraction.Max(sFc - sWp, MinStressSpan);

        Array.Clear(_tileActive, 0, _tileActive.Length);

        int w = GridWidth;
        int h = GridHeight;

        void ProcessRow(int z)
        {
            Fraction rowInputM3 = Fraction.Zero;
            int rowOff = z * w;
            int ty = z / TileSize;

            for (int x = 0; x < w; x++)
            {
                int idx = rowOff + x;
                if ((_flags[idx] & FlagInBasin) == 0)
                {
                    _sweNext[idx] = _sweCur[idx];
                    _soilNext[idx] = _soilCur[idx];
                    _surfNext[idx] = _surfCur[idx];
                    _cumInfNext[idx] = _cumInfCur[idx];
                    _qxNext[idx] = _qxCur[idx];
                    _qzNext[idx] = _qzCur[idx];
                    _canopyNext[idx] = _canopyCur[idx];
                    _lossNext[idx] = _lossCur[idx];
                    continue;
                }

                Fraction elev = _elevM[idx];
                Fraction regolith = _regolithM[idx];
                Fraction nx = _nx[idx];
                Fraction ny = _ny[idx];
                Fraction nz = _nz[idx];
                Fraction canopyShade = _canopyShade[idx];
                Fraction snowPass = _snowPass[idx];
                Fraction windDrift = _windDrift[idx];
                Fraction treeLai = _treeLai[idx];
                Fraction rootDepth = _rootDepthM[idx];

                Fraction swe = _sweCur[idx];
                Fraction soilW = _soilCur[idx];
                Fraction surfH = _surfCur[idx];
                Fraction cumInf = _cumInfCur[idx];
                Fraction qx = _qxCur[idx];
                Fraction qz = _qzCur[idx];
                Fraction canStore = _canopyCur[idx];
                Fraction lossAcc = _lossCur[idx];

                Fraction tAir = tempRefC - (elev - refElevM) * lapse;

                // 1. Precipitation partitioning + canopy interception (strictly mass-conserving)
                Fraction pTot = precipMps * dt;
                Fraction snowFrac = ((Two - tAir) / TwoPointFive).Limit01();
                Fraction pSnow = pTot * snowFrac;
                Fraction pRain = pTot - pSnow;

                Fraction canCap = CanopyCapPerLaiM * treeLai;
                Fraction throughRain = pRain * (Fraction.One + (snowPass - Fraction.One) * Half);
                Fraction canAdd = (pRain - throughRain) + pSnow * (Fraction.One - snowPass);
                Fraction throughSnow = pSnow * snowPass;
                canStore += canAdd;
                Fraction drip = Fraction.Zero;
                if (canStore > canCap)
                {
                    drip = canStore - canCap;
                    canStore = canCap;
                    if (snowFrac > Half)
                        throughSnow += drip;
                    else
                        throughRain += drip;
                }

                // Exact effective water added to cell storage (accounts for Winstral snow-drift redistribution)
                Fraction driftedSnow = throughSnow * windDrift;
                Fraction netCanAdded = canAdd - drip;
                rowInputM3 += (throughRain + driftedSnow + netCanAdded) * cellArea;

                // 2. Hock (1999/2003) radiation-enhanced snowmelt + Hood et al. (1999) turbulent sublimation
                Fraction cosInc = Fraction.Max(nx * sunX + ny * sunY + nz * sunZ, Fraction.Zero);
                Fraction localRad = solarWm2 * cosInc * (Fraction.One - CanopyShadeRadAtten * canopyShade);

                swe += driftedSnow;
                Fraction meltM = Fraction.Zero;
                if (swe > TinySwe)
                {
                    Fraction tPos = Fraction.Max(tAir, Fraction.Zero);
                    Fraction meltRateMps = (hockT + hockRad * localRad) * tPos;
                    meltM = Fraction.Min(swe, meltRateMps * dt);
                    swe -= meltM;

                    Fraction sublRateMps = hoodSubl * windMps * vpd * (Fraction.One - CanopyShadeSublAtten * canopyShade);
                    Fraction sublM = Fraction.Min(swe, sublRateMps * dt);
                    swe -= sublM;
                    lossAcc += sublM;
                }

                // Canopy evaporation
                if (canStore > TinySwe)
                {
                    Fraction canEvap = Fraction.Min(
                        canStore,
                        CanopyEvapBaseRate * (CanopyEvapMinFactor + CanopyEvapRadScale * localRad) * vpd * dt);
                    canStore -= canEvap;
                    lossAcc += canEvap;
                }

                // 3. Add rain throughfall + snowmelt to surface water
                surfH += throughRain + meltM;

                // 4. Bounded Green-Ampt infiltration (bare bedrock regolith == 0 -> instant 100% sheet runoff!)
                Fraction soilCap = regolith * thetaE;
                if (soilCap > TinySoilCap && surfH > TinySwe && soilW < soilCap && kVert > Fraction.Zero)
                {
                    Fraction deficitTheta = Fraction.Max(thetaE * (Fraction.One - soilW / soilCap), MinDeficitTheta);
                    Fraction fCapMps = kVert * (Fraction.One + (psiF * deficitTheta) / Fraction.Max(cumInf, MinCumInfilM));
                    Fraction maxInf = Fraction.Min(surfH, Fraction.Min(soilCap - soilW, fCapMps * dt));
                    surfH -= maxInf;
                    soilW += maxInf;
                    cumInf += maxInf;
                }
                else if (surfH <= TinySwe && cumInf > Fraction.Zero)
                {
                    cumInf = Fraction.Max(Fraction.Zero, cumInf - WetFrontRecoveryMps * dt);
                }

                // 5. Priestley-Taylor ET + plant root water uptake
                if (soilCap > TinySoilCap && swe < EtSnowMaskM && tAir > EtMinTempC)
                {
                    Fraction sat = (soilW / soilCap).Limit01();
                    Fraction avail = Fraction.Max(soilW - sWp * soilCap, Fraction.Zero);
                    Fraction stress = ((sat - sWp) / stressSpan).Limit01();
                    Fraction rootEff = (rootDepth / Fraction.Max(regolith, MinRootRegolithM)).LimitTo(MinRootEff, Fraction.One);
                    Fraction vegFrac = Fraction.One - (-(BeerExtinctionK * treeLai)).Exp();
                    Fraction tempScale = (tAir / PtTempScaleC).LimitTo(Fraction.Zero, PtTempMaxScale);
                    Fraction petMps = PtAlpha * (PtRadCoeff * localRad + PtVpdCoeff * vpd) * tempScale;
                    Fraction etM = Fraction.Min(avail, petMps * stress * (BareSoilEtWeight + VegEtWeight * vegFrac * rootEff) * dt);
                    soilW -= etM;
                    lossAcc += etM;
                }

                // 6. Conservative symmetric Darcy subsurface seepage across E/W/N/S faces (strictly above S_fc)
                Fraction fE = (x + 1 < w) ? ComputeDarcyFaceFlux(idx, idx + 1, dt, dx, kLat, thetaE, sFc) : Fraction.Zero;
                Fraction fW = (x - 1 >= 0) ? ComputeDarcyFaceFlux(idx - 1, idx, dt, dx, kLat, thetaE, sFc) : Fraction.Zero;
                Fraction fS = (z + 1 < h) ? ComputeDarcyFaceFlux(idx, idx + w, dt, dx, kLat, thetaE, sFc) : Fraction.Zero;
                Fraction fN = (z - 1 >= 0) ? ComputeDarcyFaceFlux(idx - w, idx, dt, dx, kLat, thetaE, sFc) : Fraction.Zero;
                soilW = Fraction.Max(soilW + (fW - fE) + (fN - fS), Fraction.Zero);

                // Exfiltration: downslope Darcy seepage saturating beyond pore capacity -> real headwater spring!
                if (soilW > soilCap)
                {
                    Fraction exfil = soilW - soilCap;
                    soilW = soilCap;
                    surfH += exfil;
                }

                _sweNext[idx] = swe;
                _soilNext[idx] = soilW;
                _surfNext[idx] = surfH;
                _cumInfNext[idx] = cumInf;
                _qxNext[idx] = qx;
                _qzNext[idx] = qz;
                _canopyNext[idx] = canStore;
                _lossNext[idx] = lossAcc;

                if (surfH > WetTileSurfThreshold || qx.Abs() > WetTileFluxThreshold || qz.Abs() > WetTileFluxThreshold)
                {
                    _tileActive[ty * TilesX + (x / TileSize)] = 1;
                }
            }

            _rowInputScratch[z] = rowInputM3;
        }

        if (CellCount >= ParallelCellThreshold)
            Parallel.For(0, h, ProcessRow);
        else
            for (int z = 0; z < h; z++) ProcessRow(z);

        // Canonical deterministic row-order summation for mass accounting
        for (int z = 0; z < h; z++)
            _cumulativeEffectiveInputM3 += _rowInputScratch[z];

        SwapDynamicBuffers();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Fraction ComputeDarcyFaceFlux(
        int idxL,
        int idxR,
        Fraction dt,
        Fraction dx,
        Fraction kLat,
        Fraction thetaE,
        Fraction sFc)
    {
        if ((_flags[idxL] & FlagInBasin) == 0 || (_flags[idxR] & FlagInBasin) == 0)
            return Fraction.Zero;

        Fraction regL = _regolithM[idxL];
        Fraction regR = _regolithM[idxR];
        if (regL <= MinDarcyRegolithM && regR <= MinDarcyRegolithM)
            return Fraction.Zero;

        Fraction capL = regL * thetaE;
        Fraction capR = regR * thetaE;
        Fraction swL = _soilCur[idxL];
        Fraction swR = _soilCur[idxR];

        Fraction satL = capL > TinySoilCap ? (swL / capL).LimitTo(Fraction.Zero, MaxDarcySat) : Fraction.Zero;
        Fraction satR = capR > TinySoilCap ? (swR / capR).LimitTo(Fraction.Zero, MaxDarcySat) : Fraction.Zero;

        Fraction wtL = regL > MinDarcyWtRegolithM ? (swL / thetaE) : Fraction.Zero;
        Fraction wtR = regR > MinDarcyWtRegolithM ? (swR / thetaE) : Fraction.Zero;
        Fraction headL = (_elevM[idxL] - regL) + wtL;
        Fraction headR = (_elevM[idxR] - regR) + wtR;
        Fraction grad = (headL - headR) / dx;

        Fraction denomSpan = Fraction.Max(Fraction.One - sFc, MinStressSpan);

        if (grad > Fraction.Zero)
        {
            Fraction mobL = Fraction.Max(swL - sFc * capL, Fraction.Zero);
            if (mobL <= MinDarcyMob || regR <= MinDarcyRegolithM)
                return Fraction.Zero;
            Fraction sEff = ((satL - sFc) / denomSpan).Limit01();
            Fraction kUnsat = kLat * (DarcyMinKFrac + DarcyRelKFrac * sEff * sEff * sEff);
            Fraction trans = kUnsat * Fraction.Min(wtL, regL);
            Fraction dvolM = (trans * grad * dt) / dx;
            return Fraction.Min(dvolM, mobL * FaceFluxDrainCap);
        }

        if (grad < Fraction.Zero)
        {
            Fraction mobR = Fraction.Max(swR - sFc * capR, Fraction.Zero);
            if (mobR <= MinDarcyMob || regL <= MinDarcyRegolithM)
                return Fraction.Zero;
            Fraction sEff = ((satR - sFc) / denomSpan).Limit01();
            Fraction kUnsat = kLat * (DarcyMinKFrac + DarcyRelKFrac * sEff * sEff * sEff);
            Fraction trans = kUnsat * Fraction.Min(wtR, regR);
            Fraction dvolM = (trans * (-grad) * dt) / dx;
            return -Fraction.Min(dvolM, mobR * FaceFluxDrainCap);
        }

        return Fraction.Zero;
    }

    /// <summary>
    /// Executes <paramref name="subSteps"/> sparse <c>Tile16x16</c> 2D surface-water SWE substeps
    /// (default <c>dt = 0.25 s</c>) with Manning-damped gravity-wave flux, dry-pond rim filling,
    /// downslope Green-Ampt re-infiltration, upstream tributary entry injection, and pour-point
    /// mouth outflow accumulation. Exact equation-for-equation parity with
    /// <c>godot/Shaders/watershed_2m_surface_swe.glsl</c>.
    /// </summary>
    public VolumeM3 StepSurfaceSwe(
        int subSteps = UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute,
        WorldSeconds? subDtSec = null,
        ReadOnlySpan<UnifiedUpstreamEntryInflow> entryInflows = default)
    {
        if (subSteps <= 0)
            return VolumeM3.Zero;

        Fraction dt = (subDtSec ?? UnifiedWatershedConstants.CanonicalSweSubDtSec).Seconds();
        if (dt <= Fraction.Zero)
            return VolumeM3.Zero;

        Fraction dx = CellSizeMeters.Meters();
        Fraction dtOverDx = dt / dx;
        Fraction dxOverDt = dx / dt;
        Fraction cellArea = CellAreaM2.SquareMeters();
        Fraction manningN = Physics.ManningN.N();
        Fraction manningNSq = manningN * manningN;
        Fraction gravity = Physics.GravityMps2;
        Fraction kVert = Physics.KSatVertMps.Mps();
        Fraction psiF = Physics.PsiFMeters.Meters();
        Fraction thetaE = Physics.ThetaE;

        // Pack active upstream entry inflows (<= 32 matching shader limit) and mark their tiles active
        int entryCount = Math.Min(entryInflows.Length, 32);
        int[]? entryCellIndices = entryCount > 0 ? new int[entryCount] : null;
        Fraction[]? entryDepths = entryCount > 0 ? new Fraction[entryCount] : null;
        int validEntries = 0;

        for (int e = 0; e < entryCount; e++)
        {
            UnifiedUpstreamEntryInflow inf = entryInflows[e];
            Fraction addM = inf.AddDepthMeters.Meters();
            if (addM <= Fraction.Zero)
                continue;
            if ((uint)inf.CellX >= (uint)GridWidth || (uint)inf.CellZ >= (uint)GridHeight)
                continue;
            int idx = inf.CellZ * GridWidth + inf.CellX;
            if ((_flags[idx] & FlagInBasin) == 0)
                continue;
            entryCellIndices![validEntries] = idx;
            entryDepths![validEntries] = addM;
            validEntries++;
            _tileActive[(inf.CellZ / TileSize) * TilesX + (inf.CellX / TileSize)] = 1;
        }

        Fraction totalMouthOutflowM3 = Fraction.Zero;
        int w = GridWidth;
        int h = GridHeight;

        for (int step = 0; step < subSteps; step++)
        {
            BuildActiveTileList();
            if (_activeTileCount == 0)
                break;

            int activeCount = _activeTileCount;

            void ProcessTile(int listIdx)
            {
                int packed = _activeTiles[listIdx];
                int tx = packed & 0xFFFF;
                int ty = packed >> 16;

                int x0 = tx * TileSize;
                int z0 = ty * TileSize;
                int x1 = Math.Min(x0 + TileSize, w);
                int z1 = Math.Min(z0 + TileSize, h);

                bool tileWet = false;
                Fraction tileOutflowM3 = Fraction.Zero;

                for (int z = z0; z < z1; z++)
                {
                    int rowOff = z * w;
                    for (int x = x0; x < x1; x++)
                    {
                        int idx = rowOff + x;
                        byte flags = _flags[idx];
                        if ((flags & FlagInBasin) == 0)
                        {
                            _sweNext[idx] = _sweCur[idx];
                            _soilNext[idx] = _soilCur[idx];
                            _surfNext[idx] = _surfCur[idx];
                            _cumInfNext[idx] = _cumInfCur[idx];
                            _qxNext[idx] = _qxCur[idx];
                            _qzNext[idx] = _qzCur[idx];
                            _canopyNext[idx] = _canopyCur[idx];
                            _lossNext[idx] = _lossCur[idx];
                            continue;
                        }

                        Fraction qE = (x + 1 < w)
                            ? ComputeSweFaceFlux(idx, idx + 1, _qxCur[idx], dx, dt, dxOverDt, gravity, manningNSq)
                            : Fraction.Zero;
                        Fraction qW = (x - 1 >= 0)
                            ? ComputeSweFaceFlux(idx - 1, idx, _qxCur[idx - 1], dx, dt, dxOverDt, gravity, manningNSq)
                            : Fraction.Zero;
                        Fraction qS = (z + 1 < h)
                            ? ComputeSweFaceFlux(idx, idx + w, _qzCur[idx], dx, dt, dxOverDt, gravity, manningNSq)
                            : Fraction.Zero;
                        Fraction qN = (z - 1 >= 0)
                            ? ComputeSweFaceFlux(idx - w, idx, _qzCur[idx - w], dx, dt, dxOverDt, gravity, manningNSq)
                            : Fraction.Zero;

                        Fraction surfH = Fraction.Max(_surfCur[idx] + ((qW - qE) + (qN - qS)) * dtOverDx, Fraction.Zero);

                        if (validEntries > 0)
                        {
                            for (int e = 0; e < validEntries; e++)
                            {
                                if (entryCellIndices![e] == idx)
                                    surfH += entryDepths![e];
                            }
                        }

                        Fraction soilW = _soilCur[idx];
                        Fraction cumInf = _cumInfCur[idx];
                        Fraction lossAcc = _lossCur[idx];

                        // Re-infiltration into unsaturated downslope regolith during overland flow
                        Fraction soilCap = _regolithM[idx] * thetaE;
                        if (soilCap > TinySoilCap && surfH > TinyDepth && soilW < soilCap && kVert > Fraction.Zero)
                        {
                            Fraction deficitTheta = Fraction.Max(thetaE * (Fraction.One - soilW / soilCap), MinDeficitTheta);
                            Fraction fCapMps = kVert * (Fraction.One + (psiF * deficitTheta) / Fraction.Max(cumInf, MinCumInfilM));
                            Fraction infM = Fraction.Min(surfH, Fraction.Min(soilCap - soilW, fCapMps * dt));
                            surfH -= infM;
                            soilW += infM;
                            cumInf += infM;
                        }

                        // Open outlet drain at sub-basin pour-point mouth
                        if ((flags & FlagIsOutlet) != 0 && surfH > TinyDepth)
                        {
                            Fraction qOut = surfH * (gravity * surfH).Sqrt() * OutletWeirCoeff;
                            Fraction drainM = Fraction.Min(surfH, qOut * dtOverDx);
                            surfH -= drainM;
                            lossAcc += drainM;
                            tileOutflowM3 += drainM * cellArea;
                        }

                        _sweNext[idx] = _sweCur[idx];
                        _soilNext[idx] = soilW;
                        _surfNext[idx] = surfH;
                        _cumInfNext[idx] = cumInf;
                        _qxNext[idx] = qE;
                        _qzNext[idx] = qS;
                        _canopyNext[idx] = _canopyCur[idx];
                        _lossNext[idx] = lossAcc;

                        if (surfH > WetTileSurfThreshold || qE.Abs() > WetTileFluxThreshold || qS.Abs() > WetTileFluxThreshold)
                            tileWet = true;
                    }
                }

                _tileOutflowScratch[listIdx] = tileOutflowM3;
                if (tileWet)
                    _tileActive[ty * TilesX + tx] = 1;
            }

            if (activeCount >= 16)
                Parallel.For(0, activeCount, ProcessTile);
            else
                for (int i = 0; i < activeCount; i++) ProcessTile(i);

            // Deterministic copy-back of active tiles (exact parity with copy_back_tile.comp)
            void CopyBackTile(int listIdx)
            {
                int packed = _activeTiles[listIdx];
                int tx = packed & 0xFFFF;
                int ty = packed >> 16;
                int x0 = tx * TileSize;
                int z0 = ty * TileSize;
                int x1 = Math.Min(x0 + TileSize, w);
                int z1 = Math.Min(z0 + TileSize, h);

                for (int z = z0; z < z1; z++)
                {
                    int rowOff = z * w;
                    for (int x = x0; x < x1; x++)
                    {
                        int idx = rowOff + x;
                        _soilCur[idx] = _soilNext[idx];
                        _surfCur[idx] = _surfNext[idx];
                        _cumInfCur[idx] = _cumInfNext[idx];
                        _qxCur[idx] = _qxNext[idx];
                        _qzCur[idx] = _qzNext[idx];
                        _lossCur[idx] = _lossNext[idx];
                    }
                }
            }

            if (activeCount >= 16)
                Parallel.For(0, activeCount, CopyBackTile);
            else
                for (int i = 0; i < activeCount; i++) CopyBackTile(i);

            // Canonical deterministic summation of mouth outflow and upstream inflow volume
            for (int i = 0; i < activeCount; i++)
                totalMouthOutflowM3 += _tileOutflowScratch[i];

            for (int e = 0; e < validEntries; e++)
                _cumulativeUpstreamInflowM3 += entryDepths![e] * cellArea;
        }

        _cumulativeMouthOutflowM3 += totalMouthOutflowM3;
        return VolumeM3.CubicMeters(totalMouthOutflowM3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Fraction ComputeSweFaceFlux(
        int idxL,
        int idxR,
        Fraction qOld,
        Fraction dx,
        Fraction dt,
        Fraction dxOverDt,
        Fraction gravity,
        Fraction manningNSq)
    {
        if ((_flags[idxL] & FlagInBasin) == 0 || (_flags[idxR] & FlagInBasin) == 0)
            return Fraction.Zero;

        Fraction hL = _surfCur[idxL];
        Fraction hR = _surfCur[idxR];
        if (hL <= TinyDepth && hR <= TinyDepth)
            return Fraction.Zero;

        Fraction zL = _elevM[idxL];
        Fraction zR = _elevM[idxR];
        Fraction wseL = zL + hL;
        Fraction wseR = zR + hR;
        Fraction zMax = Fraction.Max(zL, zR);
        Fraction hFlow = Fraction.Max(Fraction.Max(wseL, wseR) - zMax, Fraction.Zero);
        if (hFlow <= TinyDepth)
            return Fraction.Zero;

        Fraction slope = (wseL - wseR) / dx;
        Fraction hPow = Fraction.Max(hFlow, SweMinHFlowPow).Pow(SweSevenThirds);
        Fraction fricDenom = Fraction.One + gravity * dt * manningNSq * qOld.Abs() / hPow;
        Fraction qNew = (qOld + gravity * hFlow * dt * slope) / fricDenom;

        Fraction maxVel = SweMaxFroudeScale * (gravity * hFlow).Sqrt();
        Fraction qVelCap = hFlow * Fraction.Min(maxVel, SweMaxVelMps);
        qNew = qNew.LimitTo(-qVelCap, qVelCap);

        Fraction maxOutL = FaceFluxDrainCap * dxOverDt * hL;
        Fraction maxOutR = FaceFluxDrainCap * dxOverDt * hR;
        if (wseL <= zR + TinyDepth && qNew > Fraction.Zero) qNew = Fraction.Zero;
        if (wseR <= zL + TinyDepth && qNew < Fraction.Zero) qNew = Fraction.Zero;
        return qNew.LimitTo(-maxOutR, maxOutL);
    }

    private void BuildActiveTileList()
    {
        int count = 0;
        int tw = TilesX;
        int th = TilesY;

        for (int ty = 0; ty < th; ty++)
        {
            int rowOff = ty * tw;
            for (int tx = 0; tx < tw; tx++)
            {
                int tidx = rowOff + tx;
                bool act = _tileActive[tidx] != 0
                    || (tx > 0 && _tileActive[tidx - 1] != 0)
                    || (tx + 1 < tw && _tileActive[tidx + 1] != 0)
                    || (ty > 0 && _tileActive[tidx - tw] != 0)
                    || (ty + 1 < th && _tileActive[tidx + tw] != 0);

                if (act)
                    _activeTiles[count++] = (ty << 16) | tx;
            }
        }

        _activeTileCount = count;
    }

    private void SwapDynamicBuffers()
    {
        (_sweCur, _sweNext) = (_sweNext, _sweCur);
        (_soilCur, _soilNext) = (_soilNext, _soilCur);
        (_surfCur, _surfNext) = (_surfNext, _surfCur);
        (_cumInfCur, _cumInfNext) = (_cumInfNext, _cumInfCur);
        (_qxCur, _qxNext) = (_qxNext, _qxCur);
        (_qzCur, _qzNext) = (_qzNext, _qzCur);
        (_canopyCur, _canopyNext) = (_canopyNext, _canopyCur);
        (_lossCur, _lossNext) = (_lossNext, _lossCur);
    }

    /// <summary>
    /// Advances the sub-basin along the canonical 1-minute clock grid (identical execution sequence
    /// in live play vs. multi-day catch-up -&gt; 100% bit-exact observer invariance!).
    /// Injects upstream tributary <see cref="SubBasinMouthHydrograph"/> discharge at entry cells
    /// and records pour-point mouth discharge into <see cref="MouthHydrograph"/> every minute.
    /// </summary>
    public void AdvanceCanonicalMinutes(
        int minutes,
        Func<WorldTimeSeconds, UnifiedWatershedForcing> forcingAtTimestamp,
        IReadOnlyDictionary<UnifiedSubBasinId, SubBasinMouthHydrograph>? upstreamHydrographs = null,
        int sweSubStepsPerMinute = UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute)
    {
        if (minutes <= 0)
            return;
        if (forcingAtTimestamp is null)
            throw new ArgumentNullException(nameof(forcingAtTimestamp));

        WorldSeconds vertDt = UnifiedWatershedConstants.CanonicalVerticalDtSec;
        WorldSeconds halfVertDt = vertDt * Half;
        WorldSeconds sweSubDt = UnifiedWatershedConstants.CanonicalSweSubDtSec;

        UnifiedUpstreamEntryCell[] entryCells = Descriptor.UpstreamEntryCells;
        UnifiedUpstreamEntryInflow[]? entryBuf = (upstreamHydrographs is not null && entryCells.Length > 0)
            ? new UnifiedUpstreamEntryInflow[Math.Min(entryCells.Length, 32)]
            : null;
        Fraction invSubSteps = sweSubStepsPerMinute > 0 ? Fraction.One / Fraction.Of(sweSubStepsPerMinute) : Fraction.Zero;

        for (int m = 0; m < minutes; m++)
        {
            WorldTimeSeconds tickStart = CurrentWorldTime;
            WorldTimeSeconds tickMid = tickStart + halfVertDt;
            UnifiedWatershedForcing forcing = forcingAtTimestamp(tickMid);

            StepVertical1Min(in forcing);

            int entryCount = 0;
            if (entryBuf is not null && sweSubStepsPerMinute > 0)
            {
                for (int i = 0; i < entryBuf.Length; i++)
                {
                    UnifiedUpstreamEntryCell ec = entryCells[i];
                    if (upstreamHydrographs!.TryGetValue(ec.UpstreamId, out SubBasinMouthHydrograph? upHydro))
                    {
                        DischargeM3PerSec qIn = upHydro.SampleOutflow(tickMid);
                        if (qIn > DischargeM3PerSec.Zero)
                        {
                            // Distribute the full canonical 1-minute upstream volume evenly across the minute's SWE substeps
                            VolumeM3 minuteVol = qIn * vertDt;
                            Meter depthPerSubStep = (minuteVol / CellAreaM2) * invSubSteps;
                            entryBuf[entryCount++] = new UnifiedUpstreamEntryInflow(ec.CellX, ec.CellZ, depthPerSubStep);
                        }
                    }
                }
            }

            ReadOnlySpan<UnifiedUpstreamEntryInflow> inflowSpan = entryBuf is not null && entryCount > 0
                ? entryBuf.AsSpan(0, entryCount)
                : ReadOnlySpan<UnifiedUpstreamEntryInflow>.Empty;

            VolumeM3 mouthOutflow = StepSurfaceSwe(sweSubStepsPerMinute, sweSubDt, inflowSpan);

            CurrentWorldTime = tickStart + vertDt;
            DischargeM3PerSec mouthQ = mouthOutflow / vertDt;
            MouthHydrograph.RecordOutflow(CurrentWorldTime, mouthQ);
        }
    }

    /// <summary>
    /// <see cref="RockiesWeatherModel"/> convenience overload for <see cref="AdvanceCanonicalMinutes(int, Func{WorldTimeSeconds, UnifiedWatershedForcing}, IReadOnlyDictionary{UnifiedSubBasinId, SubBasinMouthHydrograph}?, int)"/>.
    /// </summary>
    public void AdvanceCanonicalMinutes(
        int minutes,
        RockiesWeatherModel weatherModel,
        IReadOnlyDictionary<UnifiedSubBasinId, SubBasinMouthHydrograph>? upstreamHydrographs = null,
        int sweSubStepsPerMinute = UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute,
        int day0DayOfYear = 121)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        Meter centerX = Descriptor.CellCenterWorldXMeters(GridWidth / 2);
        Meter centerZ = Descriptor.CellCenterWorldZMeters(GridHeight / 2);
        Meter refElev = (Descriptor.MinElevAslMeters + Descriptor.MaxElevAslMeters) * Half;

        AdvanceCanonicalMinutes(
            minutes,
            ts => UnifiedWatershedForcing.FromRockiesWeather(weatherModel, centerX, centerZ, refElev, ts, day0DayOfYear),
            upstreamHydrographs,
            sweSubStepsPerMinute);
    }

    /// <summary>
    /// Runs a deterministic full pre-Day-1 climate water year (default 365 days starting Oct 1 = DOY 274)
    /// and computes per-2 m-cell <see cref="UnifiedCell2mClimateSummary"/> metrics feeding 300-year
    /// <c>EcohydrologySpinupEngine</c> (mean growing-season saturation, summer minimum saturation,
    /// snow-free day fraction, and standing-water fraction).
    /// </summary>
    public UnifiedCell2mClimateSummary[] BuildClimateSummary2m(
        Func<WorldTimeSeconds, UnifiedWatershedForcing> forcingAtTimestamp,
        WorldTimeSeconds waterYearStartTime,
        int totalDays = 365,
        int startDayOfYear = 274,
        int stepsPerActiveDay = 4,
        int sweSubStepsPerActiveStep = 6)
    {
        if (forcingAtTimestamp is null)
            throw new ArgumentNullException(nameof(forcingAtTimestamp));
        if (totalDays <= 0)
            throw new ArgumentOutOfRangeException(nameof(totalDays));
        if (stepsPerActiveDay <= 0)
            throw new ArgumentOutOfRangeException(nameof(stepsPerActiveDay));

        CurrentWorldTime = waterYearStartTime;
        WorldSeconds daySec = WorldSeconds.Seconds(86_400.0);
        WorldSeconds activeStepSec = daySec * (Fraction.One / Fraction.Of(stepsPerActiveDay));
        WorldSeconds sweSubDt = UnifiedWatershedConstants.CanonicalSweSubDtSec;
        Fraction thetaE = Physics.ThetaE;

        var sumGrowSat = new Fraction[CellCount];
        var minSummerSat = new Fraction[CellCount];
        var sumSnowFree = new Fraction[CellCount];
        var sumStanding = new Fraction[CellCount];

        for (int i = 0; i < CellCount; i++)
            minSummerSat[i] = Fraction.One;

        int growSamples = 0;
        int totalSamples = 0;
        bool hadSummer = false;

        for (int day = 0; day < totalDays; day++)
        {
            int doy = ((startDayOfYear - 1 + day) % 365) + 1;
            bool isGrowing = doy >= 121 && doy <= 273; // May 1 .. Sep 30
            bool isSummer = doy >= 182 && doy <= 243;  // Jul 1 .. Aug 31
            bool isWinterDormant = doy >= 315 || doy <= 75; // Mid-Nov .. Mid-Mar

            if (isWinterDormant)
            {
                WorldTimeSeconds midDay = CurrentWorldTime + daySec * Half;
                UnifiedWatershedForcing forcing = forcingAtTimestamp(midDay);
                StepVertical(in forcing, daySec);
                if (sweSubStepsPerActiveStep > 0)
                    StepSurfaceSwe(Math.Min(sweSubStepsPerActiveStep, 2), sweSubDt);
                CurrentWorldTime += daySec;
            }
            else
            {
                for (int s = 0; s < stepsPerActiveDay; s++)
                {
                    WorldTimeSeconds stepMid = CurrentWorldTime + activeStepSec * Half;
                    UnifiedWatershedForcing forcing = forcingAtTimestamp(stepMid);
                    StepVertical(in forcing, activeStepSec);
                    if (sweSubStepsPerActiveStep > 0)
                        StepSurfaceSwe(sweSubStepsPerActiveStep, sweSubDt);
                    CurrentWorldTime += activeStepSec;
                }
            }

            totalSamples++;
            if (isGrowing) growSamples++;
            if (isSummer) hadSummer = true;

            for (int i = 0; i < CellCount; i++)
            {
                if ((_flags[i] & FlagInBasin) == 0)
                    continue;

                Fraction soilCap = _regolithM[i] * thetaE;
                Fraction sat = soilCap > TinySoilCap ? (_soilCur[i] / soilCap).Limit01() : Fraction.Zero;

                if (isGrowing)
                    sumGrowSat[i] += sat;
                if (isSummer)
                    minSummerSat[i] = Fraction.Min(minSummerSat[i], sat);
                if (_sweCur[i] < EtSnowMaskM)
                    sumSnowFree[i] += Fraction.One;
                if (_surfCur[i] > ClimateStandingThresholdM)
                    sumStanding[i] += Fraction.One;
            }
        }

        Fraction invTotal = totalSamples > 0 ? Fraction.One / Fraction.Of(totalSamples) : Fraction.Zero;
        Fraction invGrow = growSamples > 0 ? Fraction.One / Fraction.Of(growSamples) : Fraction.Zero;

        var summaries = new UnifiedCell2mClimateSummary[CellCount];
        for (int i = 0; i < CellCount; i++)
        {
            if ((_flags[i] & FlagInBasin) == 0)
                continue;

            summaries[i] = new UnifiedCell2mClimateSummary(
                meanGrowingSeasonSoilSatFrac: growSamples > 0 ? sumGrowSat[i] * invGrow : Fraction.Zero,
                minSummerSoilSatFrac: hadSummer ? minSummerSat[i] : Fraction.Zero,
                snowFreeDaysFrac: sumSnowFree[i] * invTotal,
                standingWaterFrac: sumStanding[i] * invTotal);
        }

        return summaries;
    }

    /// <summary><see cref="RockiesWeatherModel"/> convenience overload for <see cref="BuildClimateSummary2m(Func{WorldTimeSeconds, UnifiedWatershedForcing}, WorldTimeSeconds, int, int, int, int)"/>.</summary>
    public UnifiedCell2mClimateSummary[] BuildClimateSummary2m(
        RockiesWeatherModel weatherModel,
        WorldTimeSeconds waterYearStartTime,
        int totalDays = 365,
        int day0DayOfYear = 121,
        int stepsPerActiveDay = 4,
        int sweSubStepsPerActiveStep = 6)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        Meter centerX = Descriptor.CellCenterWorldXMeters(GridWidth / 2);
        Meter centerZ = Descriptor.CellCenterWorldZMeters(GridHeight / 2);
        Meter refElev = (Descriptor.MinElevAslMeters + Descriptor.MaxElevAslMeters) * Half;
        int startDoy = ((day0DayOfYear - 1 + (int)(waterYearStartTime.Seconds() / Fraction.Of(86_400.0)).FloorToLong()) % 365 + 365) % 365 + 1;

        return BuildClimateSummary2m(
            ts => UnifiedWatershedForcing.FromRockiesWeather(weatherModel, centerX, centerZ, refElev, ts, day0DayOfYear),
            waterYearStartTime,
            totalDays,
            startDoy,
            stepsPerActiveDay,
            sweSubStepsPerActiveStep);
    }

    /// <summary>
    /// Deterministic pre-Day-1 Oct-1 winter spin-up advancing the sub-basin from <paramref name="waterYearStartTime"/>
    /// to <paramref name="targetTime"/> so Day 1 opens with realistic winter snowpack, soil moisture, and streams.
    /// </summary>
    public void RunWinterSpinUp(
        Func<WorldTimeSeconds, UnifiedWatershedForcing> forcingAtTimestamp,
        WorldTimeSeconds waterYearStartTime,
        WorldTimeSeconds targetTime,
        int stepsPerDay = 4,
        int sweSubStepsPerStep = 4)
    {
        if (forcingAtTimestamp is null)
            throw new ArgumentNullException(nameof(forcingAtTimestamp));
        if (targetTime <= waterYearStartTime)
            return;

        CurrentWorldTime = waterYearStartTime;
        WorldSeconds totalSec = targetTime - waterYearStartTime;
        WorldSeconds stepSec = WorldSeconds.Seconds(86_400.0) * (Fraction.One / Fraction.Of(Math.Max(1, stepsPerDay)));
        WorldSeconds sweSubDt = UnifiedWatershedConstants.CanonicalSweSubDtSec;

        while (CurrentWorldTime < targetTime)
        {
            WorldSeconds remaining = targetTime - CurrentWorldTime;
            WorldSeconds dt = WorldSeconds.Min(stepSec, remaining);
            WorldTimeSeconds mid = CurrentWorldTime + dt * Half;
            UnifiedWatershedForcing forcing = forcingAtTimestamp(mid);
            StepVertical(in forcing, dt);
            if (sweSubStepsPerStep > 0)
                StepSurfaceSwe(sweSubStepsPerStep, sweSubDt);
            CurrentWorldTime += dt;
        }
    }

    /// <summary>Computes an exact SI volumetric water mass-balance audit across all in-basin 2 m cells.</summary>
    public UnifiedBasinMassAudit ComputeMassAudit()
    {
        Fraction area = CellAreaM2.SquareMeters();
        Fraction sweVol = Fraction.Zero;
        Fraction soilVol = Fraction.Zero;
        Fraction surfVol = Fraction.Zero;
        Fraction canVol = Fraction.Zero;
        Fraction lossVol = Fraction.Zero;

        for (int i = 0; i < CellCount; i++)
        {
            if ((_flags[i] & FlagInBasin) == 0)
                continue;
            sweVol += _sweCur[i] * area;
            soilVol += _soilCur[i] * area;
            surfVol += _surfCur[i] * area;
            canVol += _canopyCur[i] * area;
            lossVol += _lossCur[i] * area;
        }

        return new UnifiedBasinMassAudit(
            sweVolumeM3: VolumeM3.CubicMeters(sweVol),
            soilWaterVolumeM3: VolumeM3.CubicMeters(soilVol),
            surfaceWaterVolumeM3: VolumeM3.CubicMeters(surfVol),
            canopyStoreVolumeM3: VolumeM3.CubicMeters(canVol),
            cumulativeLossVolumeM3: VolumeM3.CubicMeters(lossVol),
            cumulativeMouthOutflowVolumeM3: VolumeM3.CubicMeters(_cumulativeMouthOutflowM3),
            initialStoredVolumeM3: VolumeM3.CubicMeters(_initialStoredVolumeM3),
            cumulativeEffectiveInputVolumeM3: VolumeM3.CubicMeters(_cumulativeEffectiveInputM3),
            cumulativeUpstreamInflowVolumeM3: VolumeM3.CubicMeters(_cumulativeUpstreamInflowM3));
    }
}
