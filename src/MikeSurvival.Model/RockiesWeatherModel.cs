using System;
using System.Globalization;

namespace MikeSurvival.Model;

/// <summary>Colorado Front Range hydrological seasons.</summary>
public enum RockiesSeason
{
    Winter = 0,
    Spring = 1,
    Summer = 2,
    Autumn = 3,
}

/// <summary>Synoptic Colorado Front Range annual weather regimes.</summary>
public enum RockiesWeatherRegime
{
    ClearHigh = 0,
    PartlyCloudy = 1,
    WinterSnowstorm = 2,
    SpringUpslopeStorm = 3,
    SummerMonsoonStorm = 4,
    ChinookWindstorm = 5,
}

/// <summary>Interactive override for testing and scenario forcing.</summary>
public enum RockiesWeatherOverride
{
    Auto = 0,
    ClearWarm = 1,
    WinterSnowstorm = 2,
    SpringUpslopeStorm = 3,
    SummerMonsoonStorm = 4,
    FreezingNight = 5,
    WindyRidge = 6,
    AlpineBlizzard = 7,
    ChinookWindstorm = 8,
}

/// <summary>Mid-latitude baroclinic cold-front passage phase (Holton &amp; Hakim 2013; Bluestein 1993).</summary>
public enum SynopticFrontPhase
{
    None = 0,
    PreFrontal = 1,
    FrontalPassage = 2,
    PostFrontal = 3,
}

/// <summary>Classical 3-stage convective thunderstorm lifecycle (Byers &amp; Braham 1949; Wakimoto 1982).</summary>
public enum ConvectiveStage
{
    None = 0,
    Cumulus = 1,
    Mature = 2,
    DissipatingAnvil = 3,
}

/// <summary>Instantaneous meteorological, barometric, storm-phase, and convective state sampled at a terrain point.</summary>
public readonly struct RockiesWeatherSample
{
    private static readonly PressureKpa StandardSeaLevelPressureKpa = PressureKpa.Kpa(Fraction.Of(101.325));

    public TempC AirTempC { get; }
    public Fraction RelativeHumidityFrac { get; }
    public Fraction SolarRadiationWPerM2 { get; }
    public Fraction PrecipRateMmPerHour { get; }
    public Fraction RainRateMmPerHour { get; }
    public Fraction SnowSweRateMmPerHour { get; }
    public Fraction GraupelRateMmPerHour { get; }
    public Fraction RainFrac { get; }
    public Fraction GraupelFrac { get; }
    public SpeedMps WindSpeedMps { get; }
    public Fraction SynopticWindDirX { get; }
    public Fraction SynopticWindDirZ { get; }
    public Fraction CloudCoverFrac { get; }
    public PressureKpa StationPressureKpa { get; }
    public PressureKpa SeaLevelPressureKpa { get; }
    public PressureTendencyKpaPerHour PressureTendencyKpaPerHour { get; }
    public Fraction OrographicMultiplierFrac { get; }
    public SynopticFrontPhase FrontPhase { get; }
    public ConvectiveStage ConvectiveStage { get; }
    public Fraction ConvectiveFlashDensityPerKm2PerHour { get; }
    public Fraction PositiveCgFrac { get; }
    public SpeedMps OutflowGustFrontSpeedMps { get; }
    public Fraction ColdPoolTempDeltaC { get; }

    public RockiesWeatherSample(
        TempC airTempC,
        Fraction relativeHumidityFrac,
        Fraction solarRadiationWPerM2,
        Fraction precipRateMmPerHour,
        Fraction rainRateMmPerHour,
        Fraction snowSweRateMmPerHour,
        Fraction rainFrac,
        SpeedMps windSpeedMps,
        Fraction cloudCoverFrac)
        : this(
            airTempC,
            relativeHumidityFrac,
            solarRadiationWPerM2,
            precipRateMmPerHour,
            rainRateMmPerHour,
            snowSweRateMmPerHour,
            Fraction.Zero,
            rainFrac,
            Fraction.Zero,
            windSpeedMps,
            Fraction.One,
            Fraction.Zero,
            cloudCoverFrac,
            StandardSeaLevelPressureKpa,
            StandardSeaLevelPressureKpa,
            PressureTendencyKpaPerHour.Zero,
            Fraction.One,
            SynopticFrontPhase.None,
            ConvectiveStage.None,
            Fraction.Zero,
            Fraction.Zero,
            SpeedMps.Zero,
            Fraction.Zero)
    {
    }

    public RockiesWeatherSample(
        TempC airTempC,
        Fraction relativeHumidityFrac,
        Fraction solarRadiationWPerM2,
        Fraction precipRateMmPerHour,
        Fraction rainRateMmPerHour,
        Fraction snowSweRateMmPerHour,
        Fraction graupelRateMmPerHour,
        Fraction rainFrac,
        Fraction graupelFrac,
        SpeedMps windSpeedMps,
        Fraction synopticWindDirX,
        Fraction synopticWindDirZ,
        Fraction cloudCoverFrac,
        PressureKpa stationPressureKpa,
        PressureKpa seaLevelPressureKpa,
        PressureTendencyKpaPerHour pressureTendencyKpaPerHour,
        Fraction orographicMultiplierFrac,
        SynopticFrontPhase frontPhase,
        ConvectiveStage convectiveStage,
        Fraction convectiveFlashDensityPerKm2PerHour,
        Fraction positiveCgFrac,
        SpeedMps outflowGustFrontSpeedMps,
        Fraction coldPoolTempDeltaC)
    {
        AirTempC = airTempC;
        RelativeHumidityFrac = relativeHumidityFrac;
        SolarRadiationWPerM2 = solarRadiationWPerM2;
        PrecipRateMmPerHour = precipRateMmPerHour;
        RainRateMmPerHour = rainRateMmPerHour;
        SnowSweRateMmPerHour = snowSweRateMmPerHour;
        GraupelRateMmPerHour = graupelRateMmPerHour;
        RainFrac = rainFrac;
        GraupelFrac = graupelFrac;
        WindSpeedMps = windSpeedMps;
        SynopticWindDirX = synopticWindDirX;
        SynopticWindDirZ = synopticWindDirZ;
        CloudCoverFrac = cloudCoverFrac;
        StationPressureKpa = stationPressureKpa;
        SeaLevelPressureKpa = seaLevelPressureKpa;
        PressureTendencyKpaPerHour = pressureTendencyKpaPerHour;
        OrographicMultiplierFrac = orographicMultiplierFrac;
        FrontPhase = frontPhase;
        ConvectiveStage = convectiveStage;
        ConvectiveFlashDensityPerKm2PerHour = convectiveFlashDensityPerKm2PerHour;
        PositiveCgFrac = positiveCgFrac;
        OutflowGustFrontSpeedMps = outflowGustFrontSpeedMps;
        ColdPoolTempDeltaC = coldPoolTempDeltaC;
    }
}

/// <summary>
/// Deterministic 3-stage advected convective thunderstorm cell descriptor (Byers &amp; Braham 1949)
/// exposed for volumetric cumulonimbus and trailing anvil cloud rendering.
/// </summary>
public readonly struct ConvectiveCloudCellInfo
{
    public Meter CenterXMeters { get; }
    public Meter CenterZMeters { get; }
    public Meter CoreRadiusMeters { get; }
    public Fraction AgeFrac { get; }
    public ConvectiveStage Stage { get; }
    public PrecipRateMmPerHour PeakPrecipMmPerHour { get; }
    public Meter AnvilShiftXMeters { get; }
    public Meter AnvilShiftZMeters { get; }

    public ConvectiveCloudCellInfo(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter coreRadiusMeters,
        Fraction ageFrac,
        ConvectiveStage stage,
        PrecipRateMmPerHour peakPrecipMmPerHour,
        Meter anvilShiftXMeters,
        Meter anvilShiftZMeters)
    {
        CenterXMeters = centerXMeters;
        CenterZMeters = centerZMeters;
        CoreRadiusMeters = coreRadiusMeters;
        AgeFrac = ageFrac;
        Stage = stage;
        PeakPrecipMmPerHour = peakPrecipMmPerHour;
        AnvilShiftXMeters = anvilShiftXMeters;
        AnvilShiftZMeters = anvilShiftZMeters;
    }
}

/// <summary>
/// Deterministic synoptic baroclinic cold-front plane geometry (Holton &amp; Hakim 2013)
/// exposed for pre-frontal cloud wedge, squall-line wall, and post-frontal clearing rendering.
/// <see cref="SignedDistMeters"/> is <c>(x*NormalX + z*NormalZ) - frontPlanePos(t)</c>: positive ahead of
/// the advancing front (pre-frontal warm sector), zero on the frontal boundary, negative behind the front.
/// </summary>
public readonly struct ColdFrontCloudGeometry
{
    public Fraction NormalXFrac { get; }
    public Fraction NormalZFrac { get; }
    public Meter SignedDistMeters { get; }
    public WorldSeconds PreDurationSeconds { get; }
    public WorldSeconds PostDurationSeconds { get; }
    public Fraction ActivityFrac { get; }
    public PrecipRateMmPerHour SquallPeakMmPerHour { get; }
    public SpeedMps FrontSpeedMps { get; }

    public ColdFrontCloudGeometry(
        Fraction normalXFrac,
        Fraction normalZFrac,
        Meter signedDistMeters,
        WorldSeconds preDurationSeconds,
        WorldSeconds postDurationSeconds,
        Fraction activityFrac,
        PrecipRateMmPerHour squallPeakMmPerHour,
        SpeedMps frontSpeedMps)
    {
        NormalXFrac = normalXFrac;
        NormalZFrac = normalZFrac;
        SignedDistMeters = signedDistMeters;
        PreDurationSeconds = preDurationSeconds;
        PostDurationSeconds = postDurationSeconds;
        ActivityFrac = activityFrac;
        SquallPeakMmPerHour = squallPeakMmPerHour;
        FrontSpeedMps = frontSpeedMps;
    }
}

/// <summary>
/// Deterministic 40 deg N Colorado lunar ephemeris, phase, opposition-surge moonlight brightness,
/// and Local Sidereal Time (Meeus 1998 Ch. 12/25/47/48; Krisciunas &amp; Schaefer 1991).
/// World direction uses the same frame as solar geometry: <c>+X</c> East, <c>+Y</c> Up, <c>+Z</c> South (<c>-Z</c> North).
/// </summary>
public readonly struct LunarState
{
    /// <summary>Unit X (+East) component of direction toward the Moon in world space.</summary>
    public Fraction MoonDirXFrac { get; }
    /// <summary>Unit Y (+Up, sin altitude) component of direction toward the Moon in world space.</summary>
    public Fraction MoonDirYFrac { get; }
    /// <summary>Unit Z (+South, -North) component of direction toward the Moon in world space.</summary>
    public Fraction MoonDirZFrac { get; }
    /// <summary>Selenocentric lunar phase angle in [0, pi] rad (0 = full moon, pi/2 = quarter, pi = new moon).</summary>
    public Fraction PhaseAngleRad { get; }
    /// <summary>Ecliptic Moon-Sun elongation in [0, 2pi) rad (0 = new, pi/2 = first quarter waxing, pi = full, 3pi/2 = last quarter waning).</summary>
    public Fraction ElongationRad { get; }
    /// <summary>Illuminated fraction of the lunar disc in [0, 1] (<c>(1 + cos(PhaseAngleRad)) / 2</c>).</summary>
    public Fraction IlluminationFrac { get; }
    /// <summary>
    /// Krisciunas &amp; Schaefer (1991) phase-angle opposition-surge relative moonlight flux in [0, 1]
    /// (1.0 at exact full moon, ~0.09 at quarter moon, 0.0 at new moon).
    /// </summary>
    public Fraction RelativeMoonlightFluxFrac { get; }
    /// <summary>Exact 40 deg N, 105 deg W Colorado Local Sidereal Time in [0, 2pi) rad for J2000 star catalog rotation.</summary>
    public Fraction LocalSiderealTimeRad { get; }

    public LunarState(
        Fraction moonDirXFrac,
        Fraction moonDirYFrac,
        Fraction moonDirZFrac,
        Fraction phaseAngleRad,
        Fraction elongationRad,
        Fraction illuminationFrac,
        Fraction relativeMoonlightFluxFrac,
        Fraction localSiderealTimeRad)
    {
        MoonDirXFrac = moonDirXFrac;
        MoonDirYFrac = moonDirYFrac;
        MoonDirZFrac = moonDirZFrac;
        PhaseAngleRad = phaseAngleRad;
        ElongationRad = elongationRad;
        IlluminationFrac = illuminationFrac;
        RelativeMoonlightFluxFrac = relativeMoonlightFluxFrac;
        LocalSiderealTimeRad = localSiderealTimeRad;
    }
}

/// <summary>
/// Full-year Colorado Front Range subalpine/alpine weather model grounded in:
/// - Niwot Ridge LTER C1 (3,022 m) and D1 (3,739 m) climatology (Greenland 1989; Barry 1973; Kittel et al. 2015)
/// - Hock (1999, 2003) and Duffie-Beckman 40 deg N solar geometry and enhanced temperature-index snowmelt
/// - Musselman, Molotch &amp; Brooks (2008) subalpine conifer canopy solar transmittance and snowfall interception
/// - Link &amp; Marks (1999) and Pomeroy et al. (2009) sub-canopy wind attenuation
/// - Hood, Williams &amp; Cline (1999) aerodynamic snowpack sublimation
/// - Kahn et al. (2008) alpine groundwater baseflow contribution
/// - Jennings et al. (2018) humidity-dependent continental rain/snow phase threshold
/// - NOAA Atlas 14 Vol. 8 storm intensities (spring upslope and summer afternoon convective monsoons)
/// - Judson and Doesken (2000) fresh snow density and Sturm et al. (2010) Alpine snowpack densification
/// </summary>
public sealed class RockiesWeatherModel
{
    public static readonly Meter DefaultBaseElevAslMeters = Meter.Create(3022.0);
    public const float DefaultStartDayOfYear = 121f; // May 1
    public const float DefaultStartHourOfDay = 7f;
    public const float LatitudeDeg = 40.0f;
    public const float SolarConstantWPerM2 = 1361.0f;
    public const float FreshSnowDensityKgPerM3 = 85.0f;

    public const int SnowLutElevBands = 8;
    public const int SnowLutChannels = 6;
    public const float CanopySolarTransmittanceFrac = 0.24f;
    public const float CanopyWindAttenuationFrac = 0.35f;
    public const float CanopySnowInterceptionPassFrac = 0.80f;

    private const double DaysPerYear = 365.0;
    private const double SecondsPerHour = 3600.0;
    private const double SecondsPerDay = 86400.0;
    private const double SlotDurationSec = 6.0 * SecondsPerHour;
    private const double TransitionDurationSec = 2700.0;
    private const double ScaleHeightMeters = 8434.5;

    private const double SnowLutMinElevM = 2600.0;
    private const double SnowLutMaxElevM = 4400.0;
    private const double MaxSnowIntegrationStepSec = 900.0;
    private const double DdfMmPerDayC = 4.5;
    private const double ASnowMeltMmPerDayCWPerM2 = 0.008;
    private const double SnowSublimationBaseMmPerDayKpa = 0.95;
    private const double SnowSublimationWindCoeffPerMps = 0.45;
    private const double SnowSublimationMaxMmPerDay = 2.2;
    private const double CanopyDiffuseSkyViewFrac = 0.48;
    private const double RoutingLagSec = 7200.0;
    private const double WinterGroundwaterBaseflowFrac = 0.25;

    // Kaimal et al. (1972) / Wieringa (1973) multi-harmonic surface-layer turbulent wind gusts [D].
    // Four incommensurate periods span the energy-containing eddy band (~0.02-0.2 Hz).
    private const double GustPeriod1Sec = 5.3; // [D]
    private const double GustPeriod2Sec = 11.7; // [D]
    private const double GustPeriod3Sec = 23.1; // [D]
    private const double GustPeriod4Sec = 47.0; // [D]
    private const double GustWaveEnvelopeGain = 1.18; // [D] keeps 30 s peaks near nominal amplitude while preserving exact zero mean
    private const double ClearHighGustAmpFrac = 0.12; // [D]
    private const double StormGustAmpFrac = 0.26; // [D] ~+/-24% typical swings at moderate storm winds
    private const double SevereGustAmpFrac = 0.38; // [D] strong +/-38% surges in severe gales/blizzards/monsoons
    private const double ClearHighVeerDeg = 4.0; // [D]
    private const double StormVeerDeg = 9.0; // [D]
    private const double SevereVeerDeg = 14.0; // [D]
    private static readonly double Sin25 = Math.Sin(25.0 * Math.PI / 180.0);
    private static readonly double Cos25 = Math.Cos(25.0 * Math.PI / 180.0);
    private static readonly double[] ChannelWeights = { 0.25, 0.15, 0.15, 0.125, 0.125, 0.20 };

    private static readonly int[] MonthDays = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
    private static readonly string[] MonthNames =
    {
        "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
    };

    private readonly int _seed;
    private readonly double _baseElevAslM;
    private readonly double[,] _snowLutSweMeters = new double[SnowLutElevBands, SnowLutChannels];
    private readonly double[] _routedMeltMmPerHour = new double[SnowLutElevBands];
    private readonly double[] _routedRainMmPerHour = new double[SnowLutElevBands];
    private double _startDayOfYear;
    private double _startHourOfDay;
    private double _simTimeSec;
    private double _snowLutIntegratedTimeSec;
    private double _dayOfYear;
    private double _hourOfDay;
    private Fraction _baseTempC;
    private Fraction _lapseRateCPerKm;
    private Fraction _eccentricityFactor;
    private Fraction _cloudCoverFrac;
    private Fraction _relativeHumidityFrac;
    private Fraction _meanWindSpeedMps;
    private Fraction _windSpeedMps;
    private Fraction _synopticWindDirX = Fraction.Of(0.9702957);
    private Fraction _synopticWindDirZ = Fraction.Of(0.2419219);
    private Fraction _synopticWindAzimuthRad = Fraction.Of(1.8151424);
    private Fraction _precipRateMmPerHour;
    private Fraction _sunDirX;
    private Fraction _sunDirY;
    private Fraction _sunDirZ;
    private Fraction _clearSkyDirectWPerM2;
    private double _lastTempOffsetC;
    private RockiesWeatherOverride _override = RockiesWeatherOverride.Auto;
    private PressureKpa _seaLevelPressureKpa = PressureKpa.Kpa(Fraction.Of(101.325));
    private PressureTendencyKpaPerHour _pressureTendencyKpaPerHour = PressureTendencyKpaPerHour.Zero;
    private SynopticFrontPhase _frontPhase = SynopticFrontPhase.None;
    private ConvectiveStage _convectiveStage = ConvectiveStage.None;
    private Fraction _graupelFrac = Fraction.Zero;
    private Fraction _convectiveFlashDensityPerKm2PerHour = Fraction.Zero;
    private Fraction _positiveCgFrac = Fraction.Zero;
    private SpeedMps _outflowGustFrontSpeedMps = SpeedMps.Zero;
    private Fraction _coldPoolTempDeltaC = Fraction.Zero;
    private Fraction _chinookWeightFrac = Fraction.Zero;
    private LunarState _lunarState;
    private Fraction _hourScrubOffsetHours = Fraction.Zero;
    private Fraction _currentDayOfYear = Fraction.One;
    private HourOfDay _currentHourOfDay = HourOfDay.Hours(0.0);

    // Pure Units-strict physical constants for barometric pressure, fronts, convective lifecycles, Chinooks, orographics, and acoustics.
    private static readonly PressureKpa StandardSeaLevelPressureKpa = PressureKpa.Kpa(Fraction.Of(101.325));
    private static readonly Fraction GravityMps2 = Fraction.Of(9.80665);
    private static readonly Fraction DryAirGasConstantJPerKgK = Fraction.Of(287.05);
    private static readonly Fraction KelvinOffset = Fraction.Of(273.15);
    private static readonly Fraction MeanLapseCPerMeter = Fraction.Of(0.0065);
    private static readonly Fraction VirtualTempMoistureFactor = Fraction.Of(1.003);
    private static readonly Fraction MinColumnTempK = Fraction.Of(200.0);
    private static readonly Fraction AirGammaHeatRatio = Fraction.Of(1.40);
    private static readonly Fraction UniversalGasConstantJPerMolK = Fraction.Of(8.3144626);
    private static readonly Fraction DryAirMolarMassKgPerMol = Fraction.Of(0.0289647);
    private static readonly Fraction OrographicAlpha = Fraction.Of(0.65); // Smith & Barstad (2004) [D]
    private static readonly Fraction OrographicRefAscentMps = Fraction.Of(0.80); // [D]
    private static readonly Fraction OrographicMinMult = Fraction.Of(0.35);
    private static readonly Fraction OrographicMaxMult = Fraction.Of(2.15);
    private static readonly Fraction WindElevValleyM = Fraction.Of(2650.0);
    private static readonly Fraction WindElevC1M = Fraction.Of(3022.0);
    private static readonly Fraction WindElevD1M = Fraction.Of(3739.0);
    private static readonly Fraction WindElevSummitM = Fraction.Of(4350.0);
    private static readonly Fraction FrontCycleDays = Fraction.Of(5.0);
    private static readonly Fraction ChinookCycleDays = Fraction.Of(14.0);
    private static readonly Fraction ConvectiveTileSpanMeters = Fraction.Of(8000.0);
    private static readonly Fraction OverrideConvectiveTileSpanMeters = Fraction.Of(16000.0);
    private static readonly Fraction ConvectiveSteerSpeedMps = Fraction.Of(6.0); // 5-18 m/s Front Range storm advection [D]
    private static readonly Fraction ConvectiveSteerDirX = Fraction.Of(0.93969262); // blowing toward ENE (~70 deg)
    private static readonly Fraction ConvectiveSteerDirZ = Fraction.Of(-0.34202014);
    private static readonly Fraction ColdPoolDepthMeters = Fraction.Of(1400.0); // Wakimoto (1982) Fig. 12: 1.0-1.5 km [D]
    private static readonly Fraction GustFrontFroudeK = Fraction.Of(0.90); // Wakimoto (1982): k ~ 0.7-1.0
    private static readonly Fraction TwoPiFrac = Fraction.Of(2.0 * Math.PI);
    private static readonly Fraction DegToRadFrac = Fraction.Of(Math.PI / 180.0);
    private static readonly Fraction RadToDegFrac = Fraction.Of(180.0 / Math.PI);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction QuarterHourDaysFrac = Fraction.Of(0.25 / 24.0);
    private static readonly WorldHours TendencySpanHours = WorldHours.Hours(0.5);
    // Magnus-Tetens / Alduchov-Eskridge / Lawrence (2005) dewpoint and Espy LCL constants.
    private static readonly Fraction MagnusCoeffA = Fraction.Of(17.625);
    private static readonly Fraction MagnusCoeffBC = Fraction.Of(243.04);
    private static readonly Fraction MinDewpointRhFrac = Fraction.Of(0.01);
    private static readonly Fraction EspyLclMetersPerC = Fraction.Of(125.0);
    private static readonly Meter LclMinAglMeters = Meter.Create(50.0);
    private static readonly Meter LclMaxAglMeters = Meter.Create(5000.0);
    private static readonly Fraction ConvectiveCloudSearchRadiusMeters = Fraction.Of(35000.0);
    private static readonly Fraction ConvectiveAnvilShiftRatio = Fraction.Of(0.45);
    // Meeus (1998) 40 deg N, 105 deg W Colorado Front Range astronomy & Krisciunas-Schaefer (1991) moonlight constants.
    private const int DefaultAstronomyBaseYear = 2026;
    private static readonly Fraction FrontRangeLongitudeEastDeg = Fraction.Of(-105.0);
    private static readonly Fraction FrontRangeUtcOffsetDays = Fraction.Of(7.0 / 24.0);
    private static readonly Fraction JulianCenturyDays = Fraction.Of(36525.0);
    private static readonly Fraction EarthMoonToAuRatio = Fraction.Of(0.00257);
    private static readonly Fraction Ln10Frac = Fraction.Of(Math.Log(10.0));

    public Meter BaseElevAslMeters { get; }
    public Meter SnowLutMinElevAslMeters => Meter.Create(SnowLutMinElevM);
    public Meter SnowLutMaxElevAslMeters => Meter.Create(SnowLutMaxElevM);
    public int SnowpackRevision { get; private set; }
    public int ResetRevision { get; private set; }
    public Second SimTimeSeconds => Second.Create(_simTimeSec);
    public int YearNumber { get; private set; }
    public float DayOfYear => (float)_dayOfYear;
    public HourOfDay HourOfDay => _currentHourOfDay;
    public RockiesSeason Season { get; private set; }
    public RockiesWeatherRegime CurrentRegime { get; private set; }
    public PressureKpa SeaLevelPressureKpa => _seaLevelPressureKpa;
    public PressureTendencyKpaPerHour PressureTendencyKpaPerHour => _pressureTendencyKpaPerHour;
    public SynopticFrontPhase CurrentFrontPhase => _frontPhase;
    public ConvectiveStage CurrentConvectiveStage => _convectiveStage;
    public Fraction CurrentGraupelFrac => _graupelFrac;
    public Fraction CurrentConvectiveFlashDensityPerKm2PerHour => _convectiveFlashDensityPerKm2PerHour;
    public Fraction CurrentPositiveCgFrac => _positiveCgFrac;
    public SpeedMps CurrentOutflowGustFrontSpeedMps => _outflowGustFrontSpeedMps;
    public Fraction CurrentColdPoolTempDeltaC => _coldPoolTempDeltaC;
    public Fraction CurrentChinookWeightFrac => _chinookWeightFrac;
    public LunarState CurrentLunarState => _lunarState;

    public Fraction CloudCoverFrac => _cloudCoverFrac;
    public Fraction RelativeHumidityFrac => _relativeHumidityFrac;
    public SpeedMps WindSpeedMps => SpeedMps.Mps(_windSpeedMps);
    /// <summary>Unit X (+East) component of direction toward which synoptic wind blows.</summary>
    public float SynopticWindDirX => (float)_synopticWindDirX.ToDisplayDouble();
    /// <summary>Unit Z (+South, -North) component of direction toward which synoptic wind blows.</summary>
    public float SynopticWindDirZ => (float)_synopticWindDirZ.ToDisplayDouble();
    /// <summary>Compass azimuth in radians [0, 2pi) toward which synoptic wind blows (0 = North -Z, pi/2 = East +X).</summary>
    public float SynopticWindAzimuthRad => (float)_synopticWindAzimuthRad.ToDisplayDouble();
    public Fraction PrecipRateMmPerHour => _precipRateMmPerHour;

    /// <summary>Unit vector pointing toward the sun in world space (+X East, +Y Up, +Z South).</summary>
    public float SunDirX => (float)_sunDirX.ToDisplayDouble();
    public float SunDirY => (float)_sunDirY.ToDisplayDouble();
    public float SunDirZ => (float)_sunDirZ.ToDisplayDouble();
    public Fraction ClearSkyDirectWPerM2 => _clearSkyDirectWPerM2;

    public RockiesWeatherOverride Override
    {
        get => _override;
        set
        {
            if (_override == value) return;
            _override = value;
            RecomputeCurrentState();
            SeedRoutedRunoffFromCurrentState();
        }
    }

    private readonly struct RegimeSlot
    {
        internal readonly RockiesWeatherRegime Regime;
        internal readonly float CloudFrac;
        internal readonly float RhFrac;
        internal readonly float WindMps;
        internal readonly float PeakPrecipMmPerHour;
        internal readonly float TempBiasC;
        internal readonly float PhaseOffsetRad;

        internal RegimeSlot(
            RockiesWeatherRegime regime,
            float cloudFrac,
            float rhFrac,
            float windMps,
            float peakPrecipMmPerHour,
            float tempBiasC,
            float phaseOffsetRad)
        {
            Regime = regime;
            CloudFrac = cloudFrac;
            RhFrac = rhFrac;
            WindMps = windMps;
            PeakPrecipMmPerHour = peakPrecipMmPerHour;
            TempBiasC = tempBiasC;
            PhaseOffsetRad = phaseOffsetRad;
        }
    }

    private readonly struct MonsoonEvent
    {
        internal readonly bool IsActive;
        internal readonly float StartHour;
        internal readonly float DurationHours;
        internal readonly float PeakMmPerHour;
        internal readonly float PeakWindMps;

        internal MonsoonEvent(
            bool isActive,
            float startHour,
            float durationHours,
            float peakMmPerHour,
            float peakWindMps)
        {
            IsActive = isActive;
            StartHour = startHour;
            DurationHours = durationHours;
            PeakMmPerHour = peakMmPerHour;
            PeakWindMps = peakWindMps;
        }
    }

    public RockiesWeatherModel(
        int seed = 42,
        Meter? baseElevAslMeters = null,
        float startDayOfYear = DefaultStartDayOfYear,
        float startHourOfDay = DefaultStartHourOfDay)
    {
        _seed = seed;
        BaseElevAslMeters = baseElevAslMeters ?? DefaultBaseElevAslMeters;
        _baseElevAslM = BaseElevAslMeters.Meters().ToDisplayDouble();
        Reset(startDayOfYear, startHourOfDay);
    }

    /// <summary>Resets simulation elapsed time to zero at the specified calendar day and hour.</summary>
    public void Reset(
        float startDayOfYear = DefaultStartDayOfYear,
        float startHourOfDay = DefaultStartHourOfDay)
    {
        if (!float.IsFinite(startDayOfYear))
            throw new ArgumentOutOfRangeException(nameof(startDayOfYear));
        if (!float.IsFinite(startHourOfDay))
            throw new ArgumentOutOfRangeException(nameof(startHourOfDay));

        double wrappedDoy = ((startDayOfYear - 1.0) % DaysPerYear + DaysPerYear) % DaysPerYear + 1.0;
        double wrappedHour = ((startHourOfDay % 24.0) + 24.0) % 24.0;

        _startDayOfYear = wrappedDoy;
        _startHourOfDay = wrappedHour;
        _simTimeSec = 0.0;
        _snowLutIntegratedTimeSec = 0.0;
        _lastTempOffsetC = 0.0;
        _hourScrubOffsetHours = Fraction.Zero;
        RecomputeCurrentState();
        SeedSnowpackLut();
        SeedRoutedRunoffFromCurrentState();
        SnowpackRevision++;
        ResetRevision++;
    }

    /// <summary>
    /// Fast intra-day clock scrub (changes hour of day within the current calendar day without
    /// re-seeding the annual snowpack LUT or incrementing ResetRevision, so 60 FPS time-of-day
    /// scrubbing never wipes watershed history).
    /// </summary>
    public void SetHourOfDayWithinCurrentDay(HourOfDay targetHourOfDay)
    {
        Fraction rawHours = targetHourOfDay.Hours();
        Fraction wrappedHours = rawHours - (rawHours / Fraction.Of(24.0)).Floor() * Fraction.Of(24.0);
        if (wrappedHours >= Fraction.Of(24.0) || wrappedHours < Fraction.Zero)
            wrappedHours = Fraction.Zero;

        WorldTimeSeconds now = WorldTimeSeconds.Seconds(_simTimeSec);
        Fraction currentAbsDays = WorldTimeToAbsDays(now);
        Fraction currentDayFloor = currentAbsDays.Floor();
        Fraction desiredAbsDays = currentDayFloor + wrappedHours / Fraction.Of(24.0);

        Fraction baseAbsDays = Fraction.Of((_startDayOfYear - 1.0) + _startHourOfDay / 24.0)
            + now.Seconds() / Fraction.Of(SecondsPerDay);
        _hourScrubOffsetHours = (desiredAbsDays - baseAbsDays) * Fraction.Of(24.0);

        RecomputeCurrentState();
    }

    /// <summary>
    /// Creates an immutable-origin <see cref="RockiesWeatherOverride.Auto"/> baseline copy sharing this
    /// model's seed, base elevation, and Day-0 calendar anchor for pre-Epoch historical climate spin-up.
    /// </summary>
    internal RockiesWeatherModel CreateAutoBaselineClone()
        => new RockiesWeatherModel(_seed, BaseElevAslMeters, (float)_startDayOfYear, (float)_startHourOfDay);

    /// <summary>Advances weather simulation time by <paramref name="deltaSec"/>.</summary>
    public void Advance(Second deltaSec) => Advance(deltaSec, TempC.C(0.0));

    /// <summary>
    /// Advances weather simulation time by <paramref name="deltaSec"/> with an additive air-temperature
    /// offset, integrating the 8-band × 6-channel directional snowpack LUT in &lt;= 900 s substeps.
    /// </summary>
    public void Advance(Second deltaSec, TempC tempOffsetC)
    {
        double dt = deltaSec.Seconds().ToDisplayDouble();
        if (!double.IsFinite(dt) || dt < 0.0)
            throw new ArgumentOutOfRangeException(nameof(deltaSec), "Weather delta time must be finite and non-negative.");
        if (dt == 0.0) return;

        double offsetC = tempOffsetC.Celsius().ToDisplayDouble();
        if (!double.IsFinite(offsetC))
            throw new ArgumentOutOfRangeException(nameof(tempOffsetC));
        _lastTempOffsetC = offsetC;

        // Fixed canonical 900 s slot integration so live play (dt = 0.016-1.0 s) and
        // multi-hour sleep/fast-forward execute the exact same sequence of snowpack & runoff steps.
        double targetTime = _simTimeSec + dt;
        bool anySnowChanged = false;
        while (_snowLutIntegratedTimeSec + MaxSnowIntegrationStepSec <= targetTime + 1e-9)
        {
            _snowLutIntegratedTimeSec += MaxSnowIntegrationStepSec;
            _simTimeSec = _snowLutIntegratedTimeSec;
            RecomputeCurrentState();
            if (StepSnowpackAndRunoff(MaxSnowIntegrationStepSec, offsetC))
                anySnowChanged = true;
        }
        _simTimeSec = targetTime;
        RecomputeCurrentState();

        if (anySnowChanged)
            SnowpackRevision++;
    }

    /// <summary>
    /// Samples directional snow water equivalent (m SWE) blended smoothly across elevation bands,
    /// terrain slope/aspect normal (+X East, +Y Up, +Z South), and subalpine conifer canopy shade.
    /// </summary>
    public Meter SampleSnowSweMeters(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac)
        => SampleSnowSweMetersDouble(
            elevAslMeters,
            normalXFrac.ToDisplayDouble(),
            normalYFrac.ToDisplayDouble(),
            normalZFrac.ToDisplayDouble(),
            canopyShadeFrac);

    public Meter SampleSnowSweMeters(
        Meter elevAslMeters,
        float normalX,
        float normalY,
        float normalZ,
        Fraction canopyShadeFrac)
        => SampleSnowSweMetersDouble(elevAslMeters, normalX, normalY, normalZ, canopyShadeFrac);

    private Meter SampleSnowSweMetersDouble(
        Meter elevAslMeters,
        double normalX,
        double normalY,
        double normalZ,
        Fraction canopyShadeFrac)
    {
        double elevM = Math.Clamp(elevAslMeters.Meters().ToDisplayDouble(), SnowLutMinElevM, SnowLutMaxElevM);
        double bandF = (elevM - SnowLutMinElevM) / (SnowLutMaxElevM - SnowLutMinElevM) * (SnowLutElevBands - 1);
        int b0 = Math.Clamp((int)Math.Floor(bandF), 0, SnowLutElevBands - 1);
        int b1 = Math.Min(b0 + 1, SnowLutElevBands - 1);
        double tb = bandF - b0;

        double nx = normalX;
        double ny = normalY;
        double nz = normalZ;
        double lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= 1e-12)
        {
            nx = 0.0;
            ny = 1.0;
            nz = 0.0;
        }
        else if (Math.Abs(lenSq - 1.0) > 1e-4)
        {
            double inv = 1.0 / Math.Sqrt(lenSq);
            nx *= inv;
            ny *= inv;
            nz *= inv;
        }

        double sinSlope = Math.Sqrt(Math.Max(0.0, 1.0 - ny * ny));
        double slopeTilt = Math.Clamp(sinSlope / Sin25, 0.0, 1.0);
        double wS = Math.Max(0.0, nz);
        double wN = Math.Max(0.0, -nz);
        double wE = Math.Max(0.0, nx);
        double wW = Math.Max(0.0, -nx);
        double wSum = wS + wN + wE + wW;

        double shade = Math.Clamp(canopyShadeFrac.ToDisplayDouble(), 0.0, 1.0);

        double swe0 = EvalBandSweMeters(b0, slopeTilt, wS, wN, wE, wW, wSum, shade);
        double swe1 = b1 == b0 ? swe0 : EvalBandSweMeters(b1, slopeTilt, wS, wN, wE, wW, wSum, shade);
        return Meter.Create(Lerp(swe0, swe1, tb));
    }

    /// <summary>
    /// Fills a 48-element row-major buffer (<c>band * 6 + channel</c>) with the current
    /// 8 elevation band × 6 microclimate channel SWE values in meters.
    /// </summary>
    public void FillSnowpackLutSweMeters(float[] destination48)
    {
        if (destination48 is null)
            throw new ArgumentNullException(nameof(destination48));
        if (destination48.Length < SnowLutElevBands * SnowLutChannels)
            throw new ArgumentException($"Destination length must be at least {SnowLutElevBands * SnowLutChannels}.", nameof(destination48));

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            int row = b * SnowLutChannels;
            for (int c = 0; c < SnowLutChannels; c++)
                destination48[row + c] = (float)_snowLutSweMeters[b, c];
        }
    }

    /// <summary>Elevation-adjusted air temperature in Celsius using current Niwot Ridge lapse rate.</summary>
    public TempC SampleAirTempC(Meter elevAslMeters)
    {
        Fraction elevDiffM = elevAslMeters.Meters() - BaseElevAslMeters.Meters();
        return TempC.C(_baseTempC - _lapseRateCPerKm * elevDiffM * Fraction.Of(0.001));
    }

    /// <summary>
    /// True 1:1 Colorado Front Range free-atmosphere synoptic wind scaling with ASL elevation
    /// (0.88x at 2,650 m valley floor, 1.00x at 3,022 m Niwot C1, 1.55x at 3,739 m D1, 1.85x at 4,350+ m 14ers) [D].
    /// </summary>
    public static Fraction ComputeAltitudeWindScale(Meter elevAslMeters)
    {
        Fraction z = elevAslMeters.Meters();
        return Fraction.Of(0.88)
            + Fraction.Of(0.12) * SmoothStepFrac(WindElevValleyM, WindElevC1M, z)
            + Fraction.Of(0.55) * SmoothStepFrac(WindElevC1M, WindElevD1M, z)
            + Fraction.Of(0.30) * SmoothStepFrac(WindElevD1M, WindElevSummitM, z);
    }

    /// <summary>
    /// Hypsometric / hydrostatic barometric pressure at true ASL elevation:
    /// P(z, t) = P_sl(t) * exp(-g * z / (R_d * T_v_bar)).
    /// </summary>
    public static PressureKpa ComputeStationPressureKpa(
        PressureKpa seaLevelPressureKpa,
        Meter elevAslMeters,
        TempC airTempC)
    {
        Fraction z = elevAslMeters.Meters();
        Fraction columnMeanTempK = Fraction.Max(
            MinColumnTempK,
            (airTempC.Celsius() + KelvinOffset + HalfFrac * MeanLapseCPerMeter * z) * VirtualTempMoistureFactor);
        Fraction exponent = -(GravityMps2 * z) / (DryAirGasConstantJPerKgK * columnMeanTempK);
        return PressureKpa.Kpa(Fraction.Max(Fraction.Of(10.0), seaLevelPressureKpa.Kpa() * exponent.Exp()));
    }

    /// <summary>
    /// Smith &amp; Barstad (2004) linear orographic precipitation enhancement / lee rain-shadow multiplier:
    /// M_oro = clamp(1 + 0.65 * (U . grad z_meso) / 0.80, 0.35, 2.15) [D].
    /// </summary>
    public static Fraction ComputeOrographicMultiplier(
        SpeedMps windSpeedMps,
        Fraction windDirXFrac,
        Fraction windDirZFrac,
        Fraction mesoSlopeDhDxFrac,
        Fraction mesoSlopeDhDzFrac)
    {
        Fraction wOroMps = windSpeedMps.Mps() * (windDirXFrac * mesoSlopeDhDxFrac + windDirZFrac * mesoSlopeDhDzFrac);
        return (Fraction.One + OrographicAlpha * (wOroMps / OrographicRefAscentMps))
            .LimitTo(OrographicMinMult, OrographicMaxMult);
    }

    /// <summary>
    /// Wakimoto (1982) thunderstorm outflow density-current gust-front speed:
    /// g' = g * |DeltaT_cp| / T_amb_K, U_gf = k_gf * sqrt(g' * H_cp).
    /// </summary>
    public static SpeedMps ComputeOutflowGustFrontSpeedMps(
        Fraction coldPoolTempDeltaC,
        TempC ambientTempC,
        Meter? coldPoolDepthMeters = null,
        Fraction? froudeK = null)
    {
        Fraction deltaAbs = coldPoolTempDeltaC.Abs();
        if (deltaAbs <= Fraction.Zero)
            return SpeedMps.Zero;

        Fraction ambientK = Fraction.Max(MinColumnTempK, ambientTempC.Celsius() + KelvinOffset);
        Fraction gPrime = GravityMps2 * (deltaAbs / ambientK);
        Fraction hCp = coldPoolDepthMeters.HasValue
            ? Fraction.Max(Fraction.Zero, coldPoolDepthMeters.Value.Meters())
            : ColdPoolDepthMeters;
        Fraction k = froudeK ?? GustFrontFroudeK;
        return SpeedMps.Mps(Fraction.Max(Fraction.Zero, k * (gPrime * hCp).Sqrt()));
    }

    /// <summary>Ideal-gas acoustic speed of sound in dry mountain air: c_s = sqrt(gamma * R * T_K / M).</summary>
    public static SpeedMps ComputeSpeedOfSoundMps(TempC airTempC)
    {
        Fraction tempK = Fraction.Max(MinColumnTempK, airTempC.Celsius() + KelvinOffset);
        return SpeedMps.Mps((AirGammaHeatRatio * UniversalGasConstantJPerMolK * tempK / DryAirMolarMassKgPerMol).Sqrt());
    }

    /// <summary>Acoustic flash-to-thunder propagation delay dt = d / c_s(T_air).</summary>
    public static WorldSeconds ComputeThunderDelay(Meter distanceMeters, TempC airTempC)
    {
        Fraction distM = Fraction.Max(Fraction.Zero, distanceMeters.Meters());
        Fraction cs = ComputeSpeedOfSoundMps(airTempC).Mps();
        return WorldSeconds.Seconds(distM / cs);
    }

    /// <summary>
    /// Deterministic log-normal CG lightning peak current (kA) grounded in Berger et al. (1975) &amp;
    /// Rakov &amp; Uman (2003): -CG median 30 kA (sigma_ln = 0.61), +CG upper-tail 50-150 kA.
    /// </summary>
    public static Fraction SampleLightningPeakCurrentKiloAmps(int seed, int salt, bool isPositiveCg)
    {
        Fraction u1 = Fraction.Max(Fraction.Of(1e-6), ModelMath.HashUnit(seed, salt));
        Fraction u2 = ModelMath.HashUnit(seed, unchecked(salt + 1));
        Fraction z = (Fraction.Of(-2.0) * u1.Log()).Sqrt() * (TwoPiFrac * u2).Cos();
        if (isPositiveCg)
        {
            Fraction current = (Fraction.Of(85.0).Log() + Fraction.Of(0.32) * z).Exp();
            return current.LimitTo(Fraction.Of(50.0), Fraction.Of(150.0));
        }

        Fraction negCurrent = (Fraction.Of(30.0).Log() + Fraction.Of(0.61) * z).Exp();
        return negCurrent.LimitTo(Fraction.Of(5.0), Fraction.Of(180.0));
    }

    /// <summary>
    /// Jennings et al. (2018) continental Rockies rain fraction (0 = all snow, 1 = all rain)
    /// using current relative humidity.
    /// </summary>
    public Fraction SampleRainFrac(TempC airTempC) => SampleRainFrac(airTempC, RelativeHumidityFrac);

    /// <summary>
    /// Jennings et al. (2018) continental Rockies rain fraction (0 = all snow, 1 = all rain)
    /// with T50 = clamp(2.2 + (0.65 - RH) * 2.5, 0.6, 3.4) C and +/-1.2 C transition width.
    /// </summary>
    public Fraction SampleRainFrac(TempC airTempC, Fraction relativeHumidityFrac)
        => ComputeRainFrac(airTempC, relativeHumidityFrac);

    /// <summary>Static Jennings et al. (2018) continental rain/snow phase partitioning helper.</summary>
    public static Fraction ComputeRainFrac(TempC airTempC, Fraction relativeHumidityFrac)
    {
        Fraction rh = relativeHumidityFrac.Limit01();
        Fraction t50C = (Fraction.Of(2.2) + (Fraction.Of(0.65) - rh) * Fraction.Of(2.5))
            .LimitTo(Fraction.Of(0.6), Fraction.Of(3.4));
        return SmoothStepFrac(t50C - Fraction.Of(1.2), t50C + Fraction.Of(1.2), airTempC.Celsius());
    }

    /// <summary>
    /// Incident direct + isotropic diffuse solar irradiance (W/m^2) on a surface with world normal
    /// (<paramref name="normalX"/>, <paramref name="normalY"/>, <paramref name="normalZ"/>) at
    /// <paramref name="elevAslMeters"/>. Returns 0 at night (SunDirY &lt;= 0).
    /// </summary>
    public Fraction SampleSlopeSolarWPerM2(
        float normalX,
        float normalY,
        float normalZ,
        Meter elevAslMeters)
        => SampleSlopeSolarFrac(
            Fraction.Of(normalX),
            Fraction.Of(normalY),
            Fraction.Of(normalZ),
            elevAslMeters,
            directTransmittance: Fraction.One,
            diffuseTransmittance: Fraction.One);

    public IrradianceWPerM2 SampleSlopeSolarIrradiance(
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Meter elevAslMeters)
        => IrradianceWPerM2.WPerM2(SampleSlopeSolarFrac(
            normalXFrac,
            normalYFrac,
            normalZFrac,
            elevAslMeters,
            directTransmittance: Fraction.One,
            diffuseTransmittance: Fraction.One));

    private Fraction SampleSlopeSolarFrac(
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ,
        Meter elevAslMeters,
        Fraction directTransmittance,
        Fraction diffuseTransmittance)
    {
        ComputeSlopeSolarComponentsFrac(
            normalX, normalY, normalZ, elevAslMeters,
            out Fraction directSlope, out Fraction diffuseSlope, out _);
        return directSlope * directTransmittance + diffuseSlope * diffuseTransmittance;
    }

    internal void SampleSlopeSolarComponents(
        float normalX,
        float normalY,
        float normalZ,
        Meter elevAslMeters,
        out Fraction directSlopeWPerM2,
        out Fraction diffuseSlopeWPerM2,
        out Fraction globalHorizontalWPerM2)
    {
        ComputeSlopeSolarComponentsFrac(
            Fraction.Of(normalX), Fraction.Of(normalY), Fraction.Of(normalZ),
            elevAslMeters,
            out directSlopeWPerM2, out diffuseSlopeWPerM2, out globalHorizontalWPerM2);
    }

    private void ComputeSlopeSolarComponentsFrac(
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ,
        Meter elevAslMeters,
        out Fraction directSlopeWPerM2,
        out Fraction diffuseSlopeWPerM2,
        out Fraction globalHorizontalWPerM2)
    {
        if (_sunDirY <= Fraction.Zero)
        {
            directSlopeWPerM2 = Fraction.Zero;
            diffuseSlopeWPerM2 = Fraction.Zero;
            globalHorizontalWPerM2 = Fraction.Zero;
            return;
        }

        Fraction nx = normalX;
        Fraction ny = normalY;
        Fraction nz = normalZ;
        Fraction lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= Fraction.Of(1e-12))
        {
            directSlopeWPerM2 = Fraction.Zero;
            diffuseSlopeWPerM2 = Fraction.Zero;
            globalHorizontalWPerM2 = Fraction.Zero;
            return;
        }

        if ((lenSq - Fraction.One).Abs() > Fraction.Of(1e-4))
        {
            Fraction invLen = Fraction.One / lenSq.Sqrt();
            nx = nx * invLen;
            ny = ny * invLen;
            nz = nz * invLen;
        }

        TempC localTempC = SampleAirTempC(elevAslMeters);
        PressureKpa stationP = ComputeStationPressureKpa(_seaLevelPressureKpa, elevAslMeters, localTempC);
        Fraction clearDirect = ComputeClearSkyDirectFrac(stationP, _sunDirY, _eccentricityFactor);

        Fraction cloud = _cloudCoverFrac.Limit01();
        Fraction cloudTrans = Fraction.One - Fraction.Of(0.74) * cloud.Pow(Fraction.Of(1.5));
        Fraction directNormal = clearDirect * cloudTrans;
        Fraction cosInc = Fraction.Max(Fraction.Zero, nx * _sunDirX + ny * _sunDirY + nz * _sunDirZ);

        Fraction clearHorizontal = clearDirect * _sunDirY;
        Fraction diffuseHorizontal = clearHorizontal * (Fraction.Of(0.14) * (Fraction.One - Fraction.Of(0.35) * cloud) + Fraction.Of(0.22) * cloud * cloudTrans);
        Fraction skyViewFrac = HalfFrac * (Fraction.One + ny.LimitTo(Fraction.Of(-1.0), Fraction.One));

        directSlopeWPerM2 = directNormal * cosInc;
        diffuseSlopeWPerM2 = diffuseHorizontal * skyViewFrac;
        globalHorizontalWPerM2 = directNormal * _sunDirY + diffuseHorizontal;
    }

    public Fraction SamplePrecipRateMmPerHour() => PrecipRateMmPerHour;

    /// <summary>
    /// Free-atmosphere synoptic wind speed scaled smoothly with true ASL elevation
    /// (0.88x at 2,650 m, 1.00x at 3,022 m Niwot C1, 1.55x at 3,739 m D1, 1.85x at 4,350+ m 14ers).
    /// </summary>
    public SpeedMps SampleSynopticWindSpeedAt(Meter elevAslMeters)
        => SpeedMps.Mps(_windSpeedMps * ComputeAltitudeWindScale(elevAslMeters));

    /// <summary>
    /// Samples the spatially resolved synoptic + frontal + convective radial outflow gust-front wind vector
    /// at (<paramref name="xMeters"/>, <paramref name="zMeters"/>, <paramref name="elevAslMeters"/>) at current live time,
    /// including Kaimal surface-layer turbulent gusts and true-ASL altitude scaling.
    /// </summary>
    public void SampleSynopticWindVectorAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        WorldTimeSeconds now = WorldTimeSeconds.Seconds(_simTimeSec);
        SampleSynopticWindVectorCore(
            xMeters, zMeters, elevAslMeters, now, applyKaimalGusts: true,
            out windSpeedMps, out dirXFrac, out dirZFrac);
    }

    /// <summary>
    /// Stateless, thread-safe spatially resolved synoptic + frontal + convective outflow gust-front wind vector
    /// at an arbitrary signed world timestamp (mean wind without Kaimal high-frequency gust aliasing).
    /// </summary>
    public void SampleSynopticWindVectorAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        SampleSynopticWindVectorCore(
            xMeters, zMeters, elevAslMeters, worldTime, applyKaimalGusts: false,
            out windSpeedMps, out dirXFrac, out dirZFrac);
    }

    private void SampleSynopticWindVectorCore(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        bool applyKaimalGusts,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        AtmosphereEval eval = EvaluateAtmosphereCore(
            xMeters, zMeters, elevAslMeters, worldTime,
            mesoSlopeDhDxFrac: Fraction.Zero, mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: false);

        Fraction speedMps = eval.MeanBaseWindMps;
        Fraction dx = eval.WindDirX;
        Fraction dz = eval.WindDirZ;
        if (applyKaimalGusts)
            ApplyKaimalTurbulentGustsFrac(worldTime.Seconds(), ref speedMps, ref dx, ref dz);

        Fraction scaledSpeed = Fraction.Max(Fraction.Zero, speedMps) * ComputeAltitudeWindScale(elevAslMeters);
        windSpeedMps = SpeedMps.Mps(scaledSpeed);
        dirXFrac = dx;
        dirZFrac = dz;
    }

    /// <summary>
    /// Samples a spatially resolved <see cref="EnvironmentState"/> at (<paramref name="worldXMeters"/>,
    /// <paramref name="worldZMeters"/>, <paramref name="elevAslMeters"/>) with local convective cold pool,
    /// localized storm precipitation, radial outflow gust front, and optional Smith-Barstad mesoscale orographics.
    /// Defaults to current live simulation time when <paramref name="worldTime"/> is omitted.
    /// </summary>
    public EnvironmentState SampleEnvironmentAt(
        Meter worldXMeters,
        Meter worldZMeters,
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        WorldTimeSeconds? worldTime = null,
        Fraction? mesoSlopeDhDxFrac = null,
        Fraction? mesoSlopeDhDzFrac = null)
    {
        WorldTimeSeconds t = worldTime ?? WorldTimeSeconds.Seconds(_simTimeSec);
        RockiesWeatherSample sample = SampleAt(
            worldXMeters,
            worldZMeters,
            elevAslMeters,
            t,
            normalXFrac,
            normalYFrac,
            normalZFrac,
            mesoSlopeDhDxFrac ?? Fraction.Zero,
            mesoSlopeDhDzFrac ?? Fraction.Zero);

        SpeedMps windMps;
        if (!worldTime.HasValue)
            SampleSynopticWindVectorCore(worldXMeters, worldZMeters, elevAslMeters, t, applyKaimalGusts: true, out windMps, out _, out _);
        else
            windMps = sample.WindSpeedMps;

        // Dry cold snow/graupel wets outer shell fabric far less than warm rain or wet sleet.
        Fraction effectiveWetFrac = (Fraction.One - sample.GraupelFrac) * sample.RainFrac;
        Fraction precipFrac = sample.PrecipRateMmPerHour <= Fraction.Zero
            ? Fraction.Zero
            : (sample.PrecipRateMmPerHour * (Fraction.Of(0.25) + Fraction.Of(0.75) * effectiveWetFrac) / Fraction.Of(10.0)).Limit01();

        return new EnvironmentState
        {
            AmbientTempC = sample.AirTempC,
            WindSpeedMps = windMps,
            RelativeHumidityFrac = sample.RelativeHumidityFrac,
            SolarRadiationWPerM2 = sample.SolarRadiationWPerM2,
            PrecipitationFrac = precipFrac,
        };
    }

    /// <summary>
    /// Samples an <see cref="EnvironmentState"/> directly consumable by <c>ThermalState</c>
    /// and <c>TerrainWorld</c>.
    /// </summary>
    public EnvironmentState SampleEnvironmentAt(
        Meter elevAslMeters,
        float normalX = 0f,
        float normalY = 1f,
        float normalZ = 0f)
    {
        TempC airTempC = SampleAirTempC(elevAslMeters);
        Fraction solar = SampleSlopeSolarWPerM2(normalX, normalY, normalZ, elevAslMeters);
        Fraction rainFrac = ComputeRainFrac(airTempC, RelativeHumidityFrac);

        // Dry cold snow wets outer shell fabric far less than warm rain or wet sleet.
        Fraction precipFrac = _precipRateMmPerHour <= Fraction.Zero
            ? Fraction.Zero
            : (_precipRateMmPerHour * (Fraction.Of(0.25) + Fraction.Of(0.75) * rainFrac) / Fraction.Of(10.0)).Limit01();

        return new EnvironmentState
        {
            AmbientTempC = airTempC,
            WindSpeedMps = SampleSynopticWindSpeedAt(elevAslMeters),
            RelativeHumidityFrac = RelativeHumidityFrac,
            SolarRadiationWPerM2 = solar,
            PrecipitationFrac = precipFrac,
        };
    }

    /// <summary>Samples complete atmospheric and precipitation state at a terrain point at current live time.</summary>
    public RockiesWeatherSample SampleCell(
        Meter elevAslMeters,
        float normalX = 0f,
        float normalY = 1f,
        float normalZ = 0f)
    {
        TempC airTempC = SampleAirTempC(elevAslMeters);
        Fraction solar = SampleSlopeSolarWPerM2(normalX, normalY, normalZ, elevAslMeters);
        Fraction clampedRh = RelativeHumidityFrac.Limit01();
        Fraction rainFrac = ComputeRainFrac(airTempC, clampedRh);
        Fraction graupelFrac = _graupelFrac.Limit01();
        Fraction nonGraupel = Fraction.One - graupelFrac;
        Fraction graupelMmH = _precipRateMmPerHour * graupelFrac;
        Fraction rainMmH = _precipRateMmPerHour * nonGraupel * rainFrac;
        Fraction snowMmH = _precipRateMmPerHour * nonGraupel * (Fraction.One - rainFrac);
        PressureKpa stationP = ComputeStationPressureKpa(_seaLevelPressureKpa, elevAslMeters, airTempC);

        return new RockiesWeatherSample(
            airTempC: airTempC,
            relativeHumidityFrac: clampedRh,
            solarRadiationWPerM2: solar,
            precipRateMmPerHour: _precipRateMmPerHour,
            rainRateMmPerHour: rainMmH,
            snowSweRateMmPerHour: snowMmH,
            rainFrac: rainFrac,
            windSpeedMps: SampleSynopticWindSpeedAt(elevAslMeters),
            cloudCoverFrac: CloudCoverFrac,
            stationPressureKpa: stationP,
            seaLevelPressureKpa: _seaLevelPressureKpa,
            pressureTendencyKpaPerHour: _pressureTendencyKpaPerHour,
            graupelRateMmPerHour: graupelMmH,
            graupelFrac: graupelFrac,
            synopticWindDirX: _synopticWindDirX,
            synopticWindDirZ: _synopticWindDirZ,
            orographicMultiplierFrac: Fraction.One,
            frontPhase: _frontPhase,
            convectiveStage: _convectiveStage,
            convectiveFlashDensityPerKm2PerHour: _convectiveFlashDensityPerKm2PerHour,
            positiveCgFrac: _positiveCgFrac,
            outflowGustFrontSpeedMps: _outflowGustFrontSpeedMps,
            coldPoolTempDeltaC: _coldPoolTempDeltaC);
    }

    /// <summary>
    /// Spatially resolved atmospheric query at (<paramref name="worldXMeters"/>, <paramref name="worldZMeters"/>,
    /// <paramref name="elevAslMeters"/>) with optional mesoscale slope gradient for Smith-Barstad orographic enhancement.
    /// Defaults to current live simulation time when <paramref name="worldTime"/> is omitted.
    /// </summary>
    public RockiesWeatherSample SampleCell(
        Meter worldXMeters,
        Meter worldZMeters,
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        WorldTimeSeconds? worldTime = null,
        Fraction? mesoSlopeDhDxFrac = null,
        Fraction? mesoSlopeDhDzFrac = null)
        => SampleAt(
            worldXMeters,
            worldZMeters,
            elevAslMeters,
            worldTime ?? WorldTimeSeconds.Seconds(_simTimeSec),
            normalXFrac,
            normalYFrac,
            normalZFrac,
            mesoSlopeDhDxFrac ?? Fraction.Zero,
            mesoSlopeDhDzFrac ?? Fraction.Zero);

    /// <summary>
    /// Stateless, thread-safe meteorological query at an arbitrary signed world timestamp
    /// (including negative pre-Day-0 timestamps such as Oct 1 water-year spin-up) on a flat surface.
    /// Does not mutate live simulation state.
    /// </summary>
    public RockiesWeatherSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime)
        => SampleAt(
            xMeters, zMeters, elevAslMeters, worldTime,
            Fraction.Zero, Fraction.One, Fraction.Zero,
            Fraction.Zero, Fraction.Zero);

    /// <summary>
    /// Stateless, thread-safe meteorological query at an arbitrary signed world timestamp
    /// (including negative pre-Day-0 timestamps such as Oct 1 water-year spin-up) for a terrain point
    /// with world surface normal (<paramref name="normalXFrac"/>, <paramref name="normalYFrac"/>, <paramref name="normalZFrac"/>).
    /// Uses mean synoptic wind scaled by elevation without short-period Kaimal gust aliasing, and does not mutate live state.
    /// </summary>
    public RockiesWeatherSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
        => SampleAt(
            xMeters, zMeters, elevAslMeters, worldTime,
            normalXFrac, normalYFrac, normalZFrac,
            Fraction.Zero, Fraction.Zero);

    /// <summary>
    /// Full spatial, orographic, and signed-time stateless meteorological query grounded in
    /// baroclinic cold fronts, 3-stage advected convective lifecycles, Front Range Chinooks,
    /// hydrostatic pressure, and Smith-Barstad (2004) mesoscale orographic enhancement/rain shadow.
    /// Does not mutate live simulation state.
    /// </summary>
    public RockiesWeatherSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction mesoSlopeDhDxFrac,
        Fraction mesoSlopeDhDzFrac)
    {
        AtmosphereEval eval = EvaluateAtmosphereCore(
            xMeters, zMeters, elevAslMeters, worldTime,
            mesoSlopeDhDxFrac, mesoSlopeDhDzFrac, computeTendency: true);

        TempC airTempC = eval.LocalAirTempC;
        PressureKpa stationP = ComputeStationPressureKpa(eval.SeaLevelPressureKpa, elevAslMeters, airTempC);
        Fraction solar = ComputeSlopeSolarFrac(
            eval.DayOfYear, eval.HourOfDay, stationP, eval.CloudCoverFrac,
            normalXFrac, normalYFrac, normalZFrac);
        Fraction clampedRh = eval.RelativeHumidityFrac.Limit01();
        Fraction rainFrac = ComputeRainFrac(airTempC, clampedRh);
        Fraction graupelFrac = eval.GraupelFrac.Limit01();
        Fraction nonGraupel = Fraction.One - graupelFrac;
        Fraction precipMmH = eval.PrecipRateMmPerHour;
        Fraction graupelMmH = precipMmH * graupelFrac;
        Fraction rainMmH = precipMmH * nonGraupel * rainFrac;
        Fraction snowMmH = precipMmH * nonGraupel * (Fraction.One - rainFrac);

        SpeedMps windMps = SpeedMps.Mps(
            Fraction.Max(Fraction.Zero, eval.MeanBaseWindMps) * ComputeAltitudeWindScale(elevAslMeters));

        return new RockiesWeatherSample(
            airTempC: airTempC,
            relativeHumidityFrac: clampedRh,
            solarRadiationWPerM2: solar,
            precipRateMmPerHour: precipMmH,
            rainRateMmPerHour: rainMmH,
            snowSweRateMmPerHour: snowMmH,
            rainFrac: rainFrac,
            windSpeedMps: windMps,
            cloudCoverFrac: eval.CloudCoverFrac.Limit01(),
            stationPressureKpa: stationP,
            seaLevelPressureKpa: eval.SeaLevelPressureKpa,
            pressureTendencyKpaPerHour: eval.PressureTendencyKpaPerHour,
            graupelRateMmPerHour: graupelMmH,
            graupelFrac: graupelFrac,
            synopticWindDirX: eval.WindDirX,
            synopticWindDirZ: eval.WindDirZ,
            orographicMultiplierFrac: eval.OrographicMultiplierFrac,
            frontPhase: eval.FrontPhase,
            convectiveStage: eval.ConvectiveStage,
            convectiveFlashDensityPerKm2PerHour: eval.ConvectiveFlashDensityPerKm2PerHour,
            positiveCgFrac: eval.PositiveCgFrac,
            outflowGustFrontSpeedMps: eval.OutflowGustFrontSpeedMps,
            coldPoolTempDeltaC: eval.ColdPoolTempDeltaC);
    }

    /// <summary>
    /// Returns true when precipitation, wind, or temperature varies spatially across the watershed
    /// at <paramref name="worldTime"/> (advected convective storm cells or sweeping baroclinic cold fronts),
    /// signaling watershed tick frames to resolve (x, z) spatially instead of broadcasting a single origin probe.
    /// </summary>
    public bool HasSpatialVariationAt(WorldTimeSeconds worldTime)
    {
        if (_override == RockiesWeatherOverride.SummerMonsoonStorm)
            return true;
        if (_override != RockiesWeatherOverride.Auto)
            return false;

        Fraction absDays = WorldTimeToAbsDays(worldTime);
        DecomposeCalendar(absDays, out _, out _, out Fraction hour, out RockiesSeason season);

        if (season == RockiesSeason.Summer && hour >= Fraction.Of(11.5) && hour <= Fraction.Of(19.2))
            return true;

        long cCenter = (absDays / FrontCycleDays).FloorToLong();
        for (long c = cCenter - 1L; c <= cCenter + 1L; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction dtHr = (absDays - p.OriginPassageAbsDays) * Fraction.Of(24.0);
            if (dtHr > -(p.PreHours + Fraction.Of(3.0)) && dtHr < p.PostHours + Fraction.Of(13.0))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Scales a reference convective graupel fraction from <paramref name="baseTempC"/> to
    /// <paramref name="localTempC"/> using Knight &amp; Knight (2001) freezing-level proximity.
    /// </summary>
    public static Fraction ScaleGraupelFracForTemperature(
        Fraction baseGraupelFrac,
        TempC baseTempC,
        TempC localTempC)
    {
        if (baseGraupelFrac <= Fraction.Zero)
            return Fraction.Zero;

        Fraction baseProx = Fraction.Of(0.12) + Fraction.Of(0.32) * (Fraction.One - SmoothStepFrac(Fraction.Of(4.0), Fraction.Of(20.0), baseTempC.Celsius()));
        Fraction localProx = Fraction.Of(0.12) + Fraction.Of(0.32) * (Fraction.One - SmoothStepFrac(Fraction.Of(4.0), Fraction.Of(20.0), localTempC.Celsius()));
        return (baseGraupelFrac * (localProx / baseProx)).LimitTo(Fraction.Zero, Fraction.Of(0.45));
    }

    /// <summary>
    /// Pure O(1) deterministic locator for the next synoptic cold-front passage time at
    /// (<paramref name="xMeters"/>, <paramref name="zMeters"/>) within [<paramref name="searchStart"/>,
    /// <paramref name="searchStart"/> + <paramref name="maxHorizon"/>].
    /// Returns false when weather is locked to a non-Auto override.
    /// </summary>
    public bool TryFindNextColdFrontPassageTime(
        WorldTimeSeconds searchStart,
        WorldSeconds maxHorizon,
        out WorldTimeSeconds passageTime,
        Meter? xMeters = null,
        Meter? zMeters = null)
    {
        if (_override != RockiesWeatherOverride.Auto)
        {
            passageTime = searchStart;
            return false;
        }

        Meter xm = xMeters ?? Meter.Zero;
        Meter zm = zMeters ?? Meter.Zero;
        Fraction startAbsDays = WorldTimeToAbsDays(searchStart);
        Fraction endAbsDays = WorldTimeToAbsDays(searchStart + maxHorizon);
        long cStart = (startAbsDays / FrontCycleDays).FloorToLong() - 1L;
        long cEnd = (endAbsDays / FrontCycleDays).FloorToLong() + 1L;

        for (long c = cStart; c <= cEnd; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (xm.Meters() * p.NormalX + zm.Meters() * p.NormalZ)
                / (p.SpeedMps * Fraction.Of(SecondsPerDay));
            Fraction localPassageAbsDays = p.OriginPassageAbsDays + spatialDelayDays;
            if (localPassageAbsDays >= startAbsDays && localPassageAbsDays <= endAbsDays)
            {
                passageTime = AbsDaysToWorldTime(localPassageAbsDays);
                return true;
            }
        }

        passageTime = searchStart;
        return false;
    }

    /// <summary>
    /// Pure O(1) locator for the nearest active advected convective thunderstorm cell center at
    /// (<paramref name="xMeters"/>, <paramref name="zMeters"/>, <paramref name="worldTime"/>),
    /// enabling physically grounded approaching-storm thunder countdowns (dt = d / c_s).
    /// </summary>
    public bool TryGetNearestConvectiveCellCenterAt(
        Meter xMeters,
        Meter zMeters,
        WorldTimeSeconds worldTime,
        out Meter cellCenterX,
        out Meter cellCenterZ,
        out ConvectiveStage stage,
        out Meter coreRadiusMeters)
    {
        Fraction absDays = WorldTimeToAbsDays(worldTime);
        DecomposeCalendar(absDays, out _, out Fraction doy, out Fraction hour, out RockiesSeason season);

        bool found = TryFindNearestConvectiveCellCore(
            absDays, doy, hour, season, worldTime, xMeters, zMeters,
            out Fraction bestCx, out Fraction bestCz, out stage, out Fraction bestRadius);

        cellCenterX = Meter.Meters(bestCx);
        cellCenterZ = Meter.Meters(bestCz);
        coreRadiusMeters = Meter.Meters(bestRadius);
        return found;
    }

    /// <summary>
    /// Computes dewpoint temperature via the Magnus-Tetens / Lawrence (2005) formulation
    /// (<c>a = 17.625</c>, <c>b = 243.04 C</c>), clamped safely to <c>[-273.15 C, airTempC]</c>.
    /// </summary>
    public static TempC ComputeDewpointC(TempC airTempC, Fraction relHumidityFrac)
    {
        Fraction rh = relHumidityFrac.LimitTo(MinDewpointRhFrac, Fraction.One);
        Fraction tC = airTempC.Celsius();
        Fraction denom = Fraction.Max(Fraction.One, MagnusCoeffBC + tC);
        Fraction gamma = rh.Log() + (MagnusCoeffA * tC) / denom;
        Fraction dewDenom = Fraction.Max(Fraction.Of(1e-6), MagnusCoeffA - gamma);
        Fraction tdC = (MagnusCoeffBC * gamma) / dewDenom;
        Fraction clampedTdC = Fraction.Min(tC, Fraction.Max(Fraction.Of(-273.15), tdC));
        return TempC.C(clampedTdC);
    }

    /// <summary>
    /// Computes the Lifting Condensation Level (LCL) cloud base altitude ASL via Espy's equation
    /// <c>h_LCL = z_surface + 125 * (T_a - T_d)</c>, clamped to <c>[z_surface + 50 m, z_surface + 5000 m]</c>.
    /// </summary>
    public static Meter ComputeLclCloudBaseAslMeters(TempC airTempC, Fraction relHumidityFrac, Meter surfaceAslMeters)
    {
        TempC dewpointC = ComputeDewpointC(airTempC, relHumidityFrac);
        Fraction spreadC = Fraction.Max(Fraction.Zero, airTempC - dewpointC);
        Meter aglMeters = Meter.Meters(EspyLclMetersPerC * spreadC).LimitTo(LclMinAglMeters, LclMaxAglMeters);
        return surfaceAslMeters + aglMeters;
    }

    /// <summary>
    /// Pure read-only O(1) Lifting Condensation Level (LCL) cloud base ASL at
    /// (<paramref name="worldXMeters"/>, <paramref name="worldZMeters"/>, <paramref name="surfaceAslMeters"/>).
    /// Defaults to current live simulation time when <paramref name="worldTime"/> is omitted.
    /// </summary>
    public Meter SampleLclCloudBaseAslMeters(
        Meter worldXMeters,
        Meter worldZMeters,
        Meter surfaceAslMeters,
        WorldTimeSeconds? worldTime = null)
    {
        RockiesWeatherSample sample = SampleAt(
            worldXMeters,
            worldZMeters,
            surfaceAslMeters,
            worldTime ?? WorldTimeSeconds.Seconds(_simTimeSec));
        return ComputeLclCloudBaseAslMeters(sample.AirTempC, sample.RelativeHumidityFrac, surfaceAslMeters);
    }

    /// <summary>
    /// Pure read-only O(1) deterministic query returning up to <paramref name="destination"/>.Length
    /// nearest active advected convective thunderstorm cells within 35 km of
    /// (<paramref name="worldXMeters"/>, <paramref name="worldZMeters"/>) at <paramref name="worldTime"/>,
    /// sorted ascending by horizontal distance with canonical <c>(CenterZMeters, CenterXMeters)</c> tie-breaking.
    /// </summary>
    public int FillActiveConvectiveCells(
        Meter worldXMeters,
        Meter worldZMeters,
        WorldTimeSeconds worldTime,
        Span<ConvectiveCloudCellInfo> destination)
    {
        if (destination.Length == 0)
            return 0;

        Fraction absDays = WorldTimeToAbsDays(worldTime);
        DecomposeCalendar(absDays, out _, out _, out Fraction hour, out RockiesSeason season);

        bool isOverride = _override == RockiesWeatherOverride.SummerMonsoonStorm;
        if (!isOverride)
        {
            if (_override != RockiesWeatherOverride.Auto || season != RockiesSeason.Summer)
                return 0;
            if (hour < Fraction.Of(11.5) || hour > Fraction.Of(19.2))
                return 0;
        }

        Fraction maxDistSq = ConvectiveCloudSearchRadiusMeters * ConvectiveCloudSearchRadiusMeters;
        Fraction steerVx = ConvectiveSteerSpeedMps * ConvectiveSteerDirX;
        Fraction steerVz = ConvectiveSteerSpeedMps * ConvectiveSteerDirZ;
        int count = 0;

        if (isOverride)
        {
            Fraction cycleSec = Fraction.Of(5400.0);
            Fraction peakOffsetSec = Fraction.Of(2592.0);
            Fraction shiftedSec = worldTime.Seconds() + peakOffsetSec;
            long cycleIdx = (shiftedSec / cycleSec).FloorToLong();
            Fraction tInCycleSec = shiftedSec - Fraction.Of(cycleIdx) * cycleSec;
            Fraction ageU = tInCycleSec / cycleSec;
            Fraction dtFromPeakSec = tInCycleSec - peakOffsetSec;

            Fraction advX = worldXMeters.Meters() - steerVx * dtFromPeakSec;
            Fraction advZ = worldZMeters.Meters() - steerVz * dtFromPeakSec;
            long baseTx = ((advX + OverrideConvectiveTileSpanMeters * HalfFrac) / OverrideConvectiveTileSpanMeters).FloorToLong();
            long baseTz = ((advZ + OverrideConvectiveTileSpanMeters * HalfFrac) / OverrideConvectiveTileSpanMeters).FloorToLong();

            // Tile span 16 km -> +/-3 tiles covers > 40 km (> 35 km search radius).
            for (long tz = baseTz - 3L; tz <= baseTz + 3L; tz++)
            {
                for (long tx = baseTx - 3L; tx <= baseTx + 3L; tx++)
                {
                    Fraction cx = Fraction.Of(tx) * OverrideConvectiveTileSpanMeters + steerVx * dtFromPeakSec;
                    Fraction cz = Fraction.Of(tz) * OverrideConvectiveTileSpanMeters + steerVz * dtFromPeakSec;
                    TryInsertConvectiveCloudCell(
                        destination, ref count, worldXMeters, worldZMeters, maxDistSq,
                        cx, cz,
                        coreRadiusM: Fraction.Of(2200.0),
                        ageU: ageU,
                        peakMmPerHour: Fraction.Of(36.0));
                }
            }

            return count;
        }

        long absDayIdx = absDays.FloorToLong();
        Fraction tDaySec = (hour - Fraction.Of(12.0)) * Fraction.Of(SecondsPerHour);

        // 1. Primary summer monsoon storm cell on active monsoon days.
        MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
        if (monsoon.IsActive)
        {
            Fraction durHr = Fraction.Max(Fraction.Of(0.95), Fraction.Of(monsoon.DurationHours) * Fraction.Of(1.35));
            Fraction midHr = Fraction.Of(monsoon.StartHour) + HalfFrac * Fraction.Of(monsoon.DurationHours);
            Fraction startHr = Fraction.Max(Fraction.Of(12.1), midHr - durHr * Fraction.Of(0.48));
            Fraction ageU = (hour - startHr) / durHr;
            if (ageU > Fraction.Zero && ageU < Fraction.One)
            {
                Fraction dtFromMidSec = (hour - midHr) * Fraction.Of(SecondsPerHour);
                Fraction cx = steerVx * dtFromMidSec;
                Fraction cz = steerVz * dtFromMidSec;
                TryInsertConvectiveCloudCell(
                    destination, ref count, worldXMeters, worldZMeters, maxDistSq,
                    cx, cz,
                    coreRadiusM: Fraction.Of(2400.0),
                    ageU: ageU,
                    peakMmPerHour: Fraction.Of(monsoon.PeakMmPerHour));
            }
        }

        // 2. Distributed 8 km advected Lagrangian tile grid; +/-5 tiles covers > 40 km (> 35 km search radius).
        Fraction advXAuto = worldXMeters.Meters() - steerVx * tDaySec;
        Fraction advZAuto = worldZMeters.Meters() - steerVz * tDaySec;
        long bTx = (advXAuto / ConvectiveTileSpanMeters).FloorToLong();
        long bTz = (advZAuto / ConvectiveTileSpanMeters).FloorToLong();

        for (long tz = bTz - 5L; tz <= bTz + 5L; tz++)
        {
            for (long tx = bTx - 5L; tx <= bTx + 5L; tx++)
            {
                if (HashTileUnit(_seed, absDayIdx, tx, tz, 1) >= Fraction.Of(0.26))
                    continue;

                Fraction rx = HashTileUnit(_seed, absDayIdx, tx, tz, 2);
                Fraction rz = HashTileUnit(_seed, absDayIdx, tx, tz, 3);
                Fraction rStart = HashTileUnit(_seed, absDayIdx, tx, tz, 4);
                Fraction rDur = HashTileUnit(_seed, absDayIdx, tx, tz, 5);
                Fraction rPeak = HashTileUnit(_seed, absDayIdx, tx, tz, 6);
                Fraction rRad = HashTileUnit(_seed, absDayIdx, tx, tz, 7);

                Fraction durHr = Fraction.Of(0.85) + Fraction.Of(0.55) * rDur;
                Fraction startHr = Fraction.Of(12.4) + (Fraction.Of(18.7) - durHr - Fraction.Of(12.4)) * rStart;
                Fraction ageU = (hour - startHr) / durHr;
                if (ageU <= Fraction.Zero || ageU >= Fraction.One)
                    continue;

                Fraction cx = (Fraction.Of(tx) + Fraction.Of(0.2) + Fraction.Of(0.6) * rx) * ConvectiveTileSpanMeters + steerVx * tDaySec;
                Fraction cz = (Fraction.Of(tz) + Fraction.Of(0.2) + Fraction.Of(0.6) * rz) * ConvectiveTileSpanMeters + steerVz * tDaySec;
                Fraction radiusM = Fraction.Of(1500.0) + Fraction.Of(1300.0) * rRad;
                Fraction peakRate = Fraction.Of(16.0) + Fraction.Of(29.0) * (rPeak * rPeak);

                TryInsertConvectiveCloudCell(
                    destination, ref count, worldXMeters, worldZMeters, maxDistSq,
                    cx, cz,
                    coreRadiusM: radiusM,
                    ageU: ageU,
                    peakMmPerHour: peakRate);
            }
        }

        return count;
    }

    /// <summary>
    /// Pure read-only O(1) deterministic query exposing the active synoptic baroclinic cold-front plane
    /// geometry at (<paramref name="worldXMeters"/>, <paramref name="worldZMeters"/>, <paramref name="worldTime"/>),
    /// matching <see cref="SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/> 1:1.
    /// Returns false when weather is locked to a non-Auto override or no cold front is active.
    /// </summary>
    public bool TryGetActiveColdFrontGeometry(
        Meter worldXMeters,
        Meter worldZMeters,
        WorldTimeSeconds worldTime,
        out ColdFrontCloudGeometry front)
    {
        if (_override != RockiesWeatherOverride.Auto)
        {
            front = default;
            return false;
        }

        Fraction absDays = WorldTimeToAbsDays(worldTime);
        long cCenter = (absDays / FrontCycleDays).FloorToLong();
        Fraction bestActivity = Fraction.Zero;
        ColdFrontCloudGeometry best = default;

        for (long c = cCenter - 1L; c <= cCenter + 1L; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (worldXMeters.Meters() * p.NormalX + worldZMeters.Meters() * p.NormalZ)
                / (p.SpeedMps * Fraction.Of(SecondsPerDay));
            Fraction dtHr = (absDays - p.OriginPassageAbsDays - spatialDelayDays) * Fraction.Of(24.0);
            if (dtHr <= -p.PreHours || dtHr >= p.PostHours + Fraction.Of(10.0))
                continue;

            Fraction coldOut = Fraction.One - SmoothStepFrac(p.PostHours, p.PostHours + Fraction.Of(10.0), dtHr);
            Fraction activity = SmoothStepFrac(-p.PreHours, -p.PreHours + Fraction.Of(3.0), dtHr) * coldOut;
            if (activity > bestActivity)
            {
                bestActivity = activity;
                Fraction dtSec = dtHr * Fraction.Of(SecondsPerHour);
                Meter signedDistMeters = Meter.Meters(-dtSec * p.SpeedMps);
                best = new ColdFrontCloudGeometry(
                    normalXFrac: p.NormalX,
                    normalZFrac: p.NormalZ,
                    signedDistMeters: signedDistMeters,
                    preDurationSeconds: WorldSeconds.Seconds(p.PreHours * Fraction.Of(SecondsPerHour)),
                    postDurationSeconds: WorldSeconds.Seconds(p.PostHours * Fraction.Of(SecondsPerHour)),
                    activityFrac: activity,
                    squallPeakMmPerHour: global::MikeSurvival.Model.PrecipRateMmPerHour.MmPerHour(p.SquallPeakMmPerHour),
                    frontSpeedMps: SpeedMps.Mps(p.SpeedMps));
            }
        }

        if (bestActivity <= Fraction.Zero)
        {
            front = default;
            return false;
        }

        front = best;
        return true;
    }

    /// <summary>
    /// Pure read-only O(1) deterministic query exposing the Front Range Chinook downslope wave weight
    /// in [0, 1] at <paramref name="worldTime"/> (1.0 during <see cref="RockiesWeatherOverride.ChinookWindstorm"/>,
    /// positive during natural cool-season Chinook events, 0 outside), driving Chinook arch lenticular clouds.
    /// </summary>
    public Fraction SampleChinookWeightAt(WorldTimeSeconds worldTime)
    {
        Fraction absDays = WorldTimeToAbsDays(worldTime);
        DecomposeCalendar(absDays, out _, out Fraction doy, out _, out _);
        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, Meter.Zero, Meter.Zero);
        return EvaluateChinookAt(absDays, doy, cf.ActivityFrac).WeightFrac;
    }

    /// <summary>
    /// Pure read-only O(1) deterministic 40 deg N lunar ephemeris, phase, Krisciunas-Schaefer (1991)
    /// opposition-surge moonlight brightness, and Local Sidereal Time at <paramref name="worldTime"/>
    /// anchored to this weather model's start calendar date.
    /// </summary>
    public LunarState SampleLunarStateAt(WorldTimeSeconds worldTime)
        => ComputeLunarStateFromAbsDays(WorldTimeToAbsDays(worldTime), DefaultAstronomyBaseYear);

    /// <summary>
    /// Pure read-only O(1) deterministic Meeus (1998) low-precision lunar ephemeris and 40 deg N
    /// Local Sidereal Time for an arbitrary signed <paramref name="worldTime"/> relative to
    /// (<paramref name="year"/>, <paramref name="startDayOfYear"/>, <paramref name="startHourOfDay"/>).
    /// </summary>
    public static LunarState SampleLunarState(
        WorldTimeSeconds worldTime,
        int startDayOfYear,
        HourOfDay startHourOfDay,
        int year = DefaultAstronomyBaseYear)
    {
        Fraction absDays = Fraction.Of(startDayOfYear - 1)
            + startHourOfDay.Hours() / Fraction.Of(24.0)
            + worldTime.Seconds() / Fraction.Of(SecondsPerDay);
        return ComputeLunarStateFromAbsDays(absDays, year);
    }

    private static LunarState ComputeLunarStateFromAbsDays(Fraction absDays, int baseYear)
    {
        // Meeus (1998) Ch. 7 exact Gregorian Jan 1 00:00 UT offset from J2000.0 (JD 2451545.0).
        int y = baseYear - 1;
        int a = y >= 0 ? y / 100 : (y - 99) / 100;
        int b = 2 - a + (a >= 0 ? a / 4 : (a - 3) / 4);
        Fraction jdJan1FromJ2000 =
            (Fraction.Of(365.25) * Fraction.Of(y + 4716)).Floor()
            + Fraction.Of(428) // floor(30.6001 * 14)
            + Fraction.Of(1 + b)
            - Fraction.Of(1524.5)
            - Fraction.Of(2451545.0);

        // Local Colorado Front Range solar time (105 deg W) -> UT = local + 7 h.
        Fraction d = jdJan1FromJ2000 + absDays + FrontRangeUtcOffsetDays;
        Fraction t = d / JulianCenturyDays;
        Fraction t2 = t * t;
        Fraction t3 = t2 * t;

        // 1. Exact Local Sidereal Time at 40 deg N, 105 deg W (Meeus 1998 Ch. 12 Eq. 12.4).
        Fraction gmstDeg = Fraction.Of(280.46061837)
            + Fraction.Of(360.98564736629) * d
            + Fraction.Of(0.000387933) * t2
            - t3 / Fraction.Of(38710000.0);
        Fraction lstRad = WrapRadTwoPi(WrapDeg360(gmstDeg + FrontRangeLongitudeEastDeg) * DegToRadFrac);

        // 2. Solar true ecliptic longitude & mean obliquity (Meeus 1998 Ch. 25).
        Fraction sunL0 = WrapDeg360(Fraction.Of(280.46646) + Fraction.Of(36000.76983) * t + Fraction.Of(0.0003032) * t2);
        Fraction sunM = WrapDeg360(Fraction.Of(357.52911) + Fraction.Of(35999.05029) * t - Fraction.Of(0.0001537) * t2);
        Fraction sunMRad = sunM * DegToRadFrac;
        Fraction sunCenter = (Fraction.Of(1.914602) - Fraction.Of(0.004817) * t) * sunMRad.Sin()
            + Fraction.Of(0.019993) * (Fraction.Of(2.0) * sunMRad).Sin()
            + Fraction.Of(0.000289) * (Fraction.Of(3.0) * sunMRad).Sin();
        Fraction sunLambdaDeg = WrapDeg360(sunL0 + sunCenter);
        Fraction epsRad = (Fraction.Of(23.439291) - Fraction.Of(0.0130042) * t) * DegToRadFrac;

        // 3. Lunar ecliptic longitude & latitude (Meeus 1998 Ch. 47 principal periodic terms).
        Fraction moonLPrime = WrapDeg360(Fraction.Of(218.3164477) + Fraction.Of(481267.88123421) * t - Fraction.Of(0.0015786) * t2);
        Fraction moonD = WrapDeg360(Fraction.Of(297.8501921) + Fraction.Of(445267.1114034) * t - Fraction.Of(0.0018819) * t2);
        Fraction moonM = WrapDeg360(Fraction.Of(357.5291092) + Fraction.Of(35999.0502909) * t - Fraction.Of(0.0001536) * t2);
        Fraction moonMPrime = WrapDeg360(Fraction.Of(134.9633964) + Fraction.Of(477198.8675055) * t + Fraction.Of(0.0087414) * t2);
        Fraction moonF = WrapDeg360(Fraction.Of(93.2720950) + Fraction.Of(483202.0175233) * t - Fraction.Of(0.0036539) * t2);

        Fraction dRad = moonD * DegToRadFrac;
        Fraction mRad = moonM * DegToRadFrac;
        Fraction mpRad = moonMPrime * DegToRadFrac;
        Fraction fRad = moonF * DegToRadFrac;
        Fraction twoDRad = Fraction.Of(2.0) * dRad;

        Fraction deltaLambdaDeg =
            Fraction.Of(6.288774) * mpRad.Sin()
            + Fraction.Of(1.274027) * (twoDRad - mpRad).Sin()
            + Fraction.Of(0.658314) * twoDRad.Sin()
            + Fraction.Of(0.213618) * (Fraction.Of(2.0) * mpRad).Sin()
            - Fraction.Of(0.185116) * mRad.Sin()
            - Fraction.Of(0.114332) * (Fraction.Of(2.0) * fRad).Sin()
            + Fraction.Of(0.058793) * (twoDRad - Fraction.Of(2.0) * mpRad).Sin()
            + Fraction.Of(0.057066) * (twoDRad - mRad - mpRad).Sin()
            + Fraction.Of(0.053322) * (twoDRad + mpRad).Sin()
            + Fraction.Of(0.045758) * (twoDRad - mRad).Sin();

        Fraction moonLambdaDeg = WrapDeg360(moonLPrime + deltaLambdaDeg);

        Fraction moonBetaDeg =
            Fraction.Of(5.128122) * fRad.Sin()
            + Fraction.Of(0.280602) * (mpRad + fRad).Sin()
            + Fraction.Of(0.277693) * (mpRad - fRad).Sin()
            + Fraction.Of(0.173237) * (twoDRad - fRad).Sin()
            + Fraction.Of(0.055413) * (twoDRad - mpRad + fRad).Sin()
            + Fraction.Of(0.046271) * (twoDRad - mpRad - fRad).Sin();

        // 4. Ecliptic -> Equatorial (RA, Dec) -> 40 deg N local horizontal (+X East, +Y Up, +Z South).
        Fraction lamRad = moonLambdaDeg * DegToRadFrac;
        Fraction betRad = moonBetaDeg * DegToRadFrac;
        Fraction sinLam = lamRad.Sin();
        Fraction cosLam = lamRad.Cos();
        Fraction sinBet = betRad.Sin();
        Fraction cosBet = betRad.Cos();
        Fraction sinEps = epsRad.Sin();
        Fraction cosEps = epsRad.Cos();

        Fraction raRad = Fraction.Atan2(sinLam * cosEps * cosBet - sinBet * sinEps, cosLam * cosBet);
        Fraction sinDec = (sinBet * cosEps + cosBet * sinEps * sinLam).LimitTo(Fraction.Of(-1.0), Fraction.One);
        Fraction cosDec = Fraction.Max(Fraction.Zero, Fraction.One - sinDec * sinDec).Sqrt();

        Fraction latRad = Fraction.Of(LatitudeDeg) * DegToRadFrac;
        Fraction sinLat = latRad.Sin();
        Fraction cosLat = latRad.Cos();
        Fraction hourAngleRad = lstRad - raRad;
        Fraction sinHa = hourAngleRad.Sin();
        Fraction cosHa = hourAngleRad.Cos();

        Fraction mx = -cosDec * sinHa;
        Fraction my = sinLat * sinDec + cosLat * cosDec * cosHa;
        Fraction mz = sinLat * cosDec * cosHa - cosLat * sinDec;
        Fraction invLen = Fraction.One / (mx * mx + my * my + mz * mz).Sqrt();

        // 5. Geocentric elongation, selenocentric phase angle i in [0, pi], illumination k, & Krisciunas-Schaefer (1991) flux.
        Fraction elongationRad = WrapRadTwoPi((moonLambdaDeg - sunLambdaDeg) * DegToRadFrac);
        Fraction cosPsi = (cosBet * elongationRad.Cos()).LimitTo(Fraction.Of(-1.0), Fraction.One);
        Fraction sinPsi = Fraction.Max(Fraction.Zero, Fraction.One - cosPsi * cosPsi).Sqrt();
        Fraction phaseAngleRad = Fraction.Atan2(sinPsi, EarthMoonToAuRatio - cosPsi);
        Fraction illuminationFrac = (HalfFrac * (Fraction.One + phaseAngleRad.Cos())).Limit01();

        Fraction phaseDeg = (phaseAngleRad * RadToDegFrac).LimitTo(Fraction.Zero, Fraction.Of(180.0));
        Fraction phaseDeg2 = phaseDeg * phaseDeg;
        Fraction deltaMag = Fraction.Of(0.026) * phaseDeg + Fraction.Of(4.0e-9) * phaseDeg2 * phaseDeg2;
        Fraction rawFlux = (-Fraction.Of(0.4) * Ln10Frac * deltaMag).Exp();
        Fraction newMoonCutoff = Fraction.One - SmoothStepFrac(Fraction.Of(175.0), Fraction.Of(180.0), phaseDeg);
        Fraction relFlux = (rawFlux * newMoonCutoff).Limit01();

        return new LunarState(
            moonDirXFrac: mx * invLen,
            moonDirYFrac: my * invLen,
            moonDirZFrac: mz * invLen,
            phaseAngleRad: phaseAngleRad,
            elongationRad: elongationRad,
            illuminationFrac: illuminationFrac,
            relativeMoonlightFluxFrac: relFlux,
            localSiderealTimeRad: lstRad);
    }

    private static Fraction WrapDeg360(Fraction deg)
    {
        Fraction w = deg - (deg / Fraction.Of(360.0)).Floor() * Fraction.Of(360.0);
        return w >= Fraction.Of(360.0) ? Fraction.Zero : w;
    }

    private static Fraction WrapRadTwoPi(Fraction rad)
    {
        Fraction w = rad - (rad / TwoPiFrac).Floor() * TwoPiFrac;
        return w >= TwoPiFrac ? Fraction.Zero : w;
    }

    private static ConvectiveStage ClassifyConvectiveStage(Fraction ageU)
        => ageU < Fraction.Of(0.26)
            ? ConvectiveStage.Cumulus
            : (ageU < Fraction.Of(0.72) ? ConvectiveStage.Mature : ConvectiveStage.DissipatingAnvil);

    private static void TryInsertConvectiveCloudCell(
        Span<ConvectiveCloudCellInfo> destination,
        ref int count,
        Meter queryXMeters,
        Meter queryZMeters,
        Fraction maxDistSq,
        Fraction cxFrac,
        Fraction czFrac,
        Fraction coreRadiusM,
        Fraction ageU,
        Fraction peakMmPerHour)
    {
        Fraction dx = queryXMeters.Meters() - cxFrac;
        Fraction dz = queryZMeters.Meters() - czFrac;
        Fraction dSq = dx * dx + dz * dz;
        if (dSq > maxDistSq)
            return;

        Meter cx = Meter.Meters(cxFrac);
        Meter cz = Meter.Meters(czFrac);
        int insertAt = count;
        for (int i = 0; i < count; i++)
        {
            Fraction ex = queryXMeters.Meters() - destination[i].CenterXMeters.Meters();
            Fraction ez = queryZMeters.Meters() - destination[i].CenterZMeters.Meters();
            Fraction eSq = ex * ex + ez * ez;
            bool isCloser = dSq != eSq
                ? dSq < eSq
                : (cz != destination[i].CenterZMeters
                    ? cz < destination[i].CenterZMeters
                    : cx < destination[i].CenterXMeters);
            if (isCloser)
            {
                insertAt = i;
                break;
            }
        }

        if (insertAt >= destination.Length)
            return;

        int newCount = count < destination.Length ? count + 1 : destination.Length;
        for (int j = newCount - 1; j > insertAt; j--)
            destination[j] = destination[j - 1];

        Fraction anvilShiftM = coreRadiusM * ConvectiveAnvilShiftRatio;
        destination[insertAt] = new ConvectiveCloudCellInfo(
            centerXMeters: cx,
            centerZMeters: cz,
            coreRadiusMeters: Meter.Meters(coreRadiusM),
            ageFrac: ageU,
            stage: ClassifyConvectiveStage(ageU),
            peakPrecipMmPerHour: global::MikeSurvival.Model.PrecipRateMmPerHour.MmPerHour(peakMmPerHour),
            anvilShiftXMeters: Meter.Meters(ConvectiveSteerDirX * anvilShiftM),
            anvilShiftZMeters: Meter.Meters(ConvectiveSteerDirZ * anvilShiftM));
        count = newCount;
    }

    /// <summary>
    /// Dimensionless seasonal runoff multiplier coupled to the live 8×6 directional Hock snowmelt
    /// and liquid rainfall across upstream elevation bands (with a 2-hour alpine watershed routing lag),
    /// floored at Kahn et al. (2008) groundwater baseflow (~0.25).
    /// </summary>
    public Fraction SampleRunoffMultiplierFrac(Meter elevAslMeters)
    {
        double elevM = elevAslMeters.Meters().ToDisplayDouble();
        double minBandCutoffM = elevM - 180.0;
        double meltWeightedSum = 0.0;
        double rainWeightedSum = 0.0;
        double weightSum = 0.0;

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            double bandElevM = BandElevMeters(b);
            double bandWeight = bandElevM >= minBandCutoffM
                ? 1.0 + 0.35 * SmoothStep(minBandCutoffM, minBandCutoffM + 400.0, bandElevM)
                : 0.20;
            meltWeightedSum += _routedMeltMmPerHour[b] * bandWeight;
            rainWeightedSum += _routedRainMmPerHour[b] * bandWeight;
            weightSum += bandWeight;
        }

        double meanMeltMmH = weightSum > 0.0 ? meltWeightedSum / weightSum : 0.0;
        double meanRainMmH = weightSum > 0.0 ? rainWeightedSum / weightSum : 0.0;

        double snowmeltContrib = 0.16 * meanMeltMmH;
        double rainContrib = meanRainMmH > 0.0 ? 0.24 * Math.Pow(meanRainMmH, 0.88) : 0.0;

        return Fraction.Of(Math.Clamp(WinterGroundwaterBaseflowFrac + snowmeltContrib + rainContrib, 0.20, 2.50));
    }

    /// <summary>
    /// Sturm et al. (2010) Alpine snowpack bulk density (kg/m^3) from depth, day of year, and air temperature,
    /// transitioning smoothly across freeze/thaw [-1.5 C, +3.0 C] and keeping early-autumn storms as fresh pack.
    /// </summary>
    public Fraction ComputeSnowBulkDensityKgPerM3(
        Meter snowDepthMeters,
        float dayOfYear,
        TempC airTempC)
    {
        const double rho0 = 223.7;
        const double rhoMax = 597.5;
        const double k1PerCm = 0.0012;
        const double k2PerDay = 0.0038;

        double wrappedDoy = ((dayOfYear - 1.0) % DaysPerYear + DaysPerYear) % DaysPerYear + 1.0;
        double depthCm = Math.Max(0.0, snowDepthMeters.Meters().ToDisplayDouble()) * 100.0;
        double doyStar;
        if (wrappedDoy >= 230.0)
            doyStar = wrappedDoy - DaysPerYear;
        else if (wrappedDoy > 200.0)
            doyStar = Lerp(wrappedDoy, wrappedDoy - DaysPerYear, SmoothStep(200.0, 230.0, wrappedDoy));
        else
            doyStar = wrappedDoy;

        double expArg = Math.Max(0.0, k1PerCm * depthCm + k2PerDay * doyStar);
        double sturmDensity = rho0 + (rhoMax - rho0) * (1.0 - Math.Exp(-expArg));

        double tempC = airTempC.Celsius().ToDisplayDouble();
        double meltProgress = SmoothStep(-1.5, 3.0, tempC);
        double seasonWeight = SmoothStep(85.0, 95.0, wrappedDoy) * (1.0 - SmoothStep(210.0, 240.0, wrappedDoy));
        double ripeTarget = Math.Clamp(Math.Max(sturmDensity, Math.Max(400.0, sturmDensity + 35.0 * meltProgress)), 400.0, 500.0);
        double blended = Lerp(sturmDensity, ripeTarget, meltProgress * seasonWeight);

        return Fraction.Of(Math.Clamp(blended, rho0, rhoMax));
    }

    /// <summary>Formats current simulation calendar timestamp, e.g. "Yr 1 May 04 14:30".</summary>
    public string FormatDateTimeLabel()
    {
        int doyInt = Math.Clamp(_currentDayOfYear.FloorToInt(), 1, 365);
        int remaining = doyInt;
        int monthIndex = 0;
        while (monthIndex < 11 && remaining > MonthDays[monthIndex])
        {
            remaining -= MonthDays[monthIndex];
            monthIndex++;
        }

        int totalMinutes = Math.Clamp((_currentHourOfDay.Hours() * Fraction.Of(60.0) + Fraction.Of(1e-6)).FloorToInt(), 0, 1439);
        int hour = totalMinutes / 60;
        int minute = totalMinutes % 60;

        return string.Format(
            CultureInfo.InvariantCulture,
            "Yr {0} {1} {2:00} {3:00}:{4:00}",
            YearNumber,
            MonthNames[monthIndex],
            remaining,
            hour,
            minute);
    }

    private readonly struct FrontCycleParams
    {
        internal readonly Fraction OriginPassageAbsDays;
        internal readonly Fraction PreHours;
        internal readonly Fraction PostHours;
        internal readonly Fraction PressureDropKpa;
        internal readonly Fraction WarmAdvC;
        internal readonly Fraction ColdAdvC;
        internal readonly Fraction PreWindMps;
        internal readonly Fraction PostWindMps;
        internal readonly Fraction PreTowardAzRad;
        internal readonly Fraction PostTowardAzRad;
        internal readonly Fraction NormalX;
        internal readonly Fraction NormalZ;
        internal readonly Fraction SpeedMps;
        internal readonly Fraction SquallPeakMmPerHour;

        internal FrontCycleParams(
            Fraction originPassageAbsDays,
            Fraction preHours,
            Fraction postHours,
            Fraction pressureDropKpa,
            Fraction warmAdvC,
            Fraction coldAdvC,
            Fraction preWindMps,
            Fraction postWindMps,
            Fraction preTowardAzRad,
            Fraction postTowardAzRad,
            Fraction normalX,
            Fraction normalZ,
            Fraction speedMps,
            Fraction squallPeakMmPerHour)
        {
            OriginPassageAbsDays = originPassageAbsDays;
            PreHours = preHours;
            PostHours = postHours;
            PressureDropKpa = pressureDropKpa;
            WarmAdvC = warmAdvC;
            ColdAdvC = coldAdvC;
            PreWindMps = preWindMps;
            PostWindMps = postWindMps;
            PreTowardAzRad = preTowardAzRad;
            PostTowardAzRad = postTowardAzRad;
            NormalX = normalX;
            NormalZ = normalZ;
            SpeedMps = speedMps;
            SquallPeakMmPerHour = squallPeakMmPerHour;
        }
    }

    private readonly struct ColdFrontContribution
    {
        internal readonly SynopticFrontPhase Phase;
        internal readonly Fraction ActivityFrac;
        internal readonly Fraction DeltaSlpKpa;
        internal readonly Fraction DeltaTempC;
        internal readonly Fraction CloudTargetFrac;
        internal readonly Fraction CloudBlendFrac;
        internal readonly Fraction RhTargetFrac;
        internal readonly Fraction RhBlendFrac;
        internal readonly Fraction WindMps;
        internal readonly Fraction WindBlendFrac;
        internal readonly Fraction WindDirX;
        internal readonly Fraction WindDirZ;
        internal readonly Fraction PrecipMmPerHour;

        internal ColdFrontContribution(
            SynopticFrontPhase phase,
            Fraction activityFrac,
            Fraction deltaSlpKpa,
            Fraction deltaTempC,
            Fraction cloudTargetFrac,
            Fraction cloudBlendFrac,
            Fraction rhTargetFrac,
            Fraction rhBlendFrac,
            Fraction windMps,
            Fraction windBlendFrac,
            Fraction windDirX,
            Fraction windDirZ,
            Fraction precipMmPerHour)
        {
            Phase = phase;
            ActivityFrac = activityFrac;
            DeltaSlpKpa = deltaSlpKpa;
            DeltaTempC = deltaTempC;
            CloudTargetFrac = cloudTargetFrac;
            CloudBlendFrac = cloudBlendFrac;
            RhTargetFrac = rhTargetFrac;
            RhBlendFrac = rhBlendFrac;
            WindMps = windMps;
            WindBlendFrac = windBlendFrac;
            WindDirX = windDirX;
            WindDirZ = windDirZ;
            PrecipMmPerHour = precipMmPerHour;
        }
    }

    private readonly struct ChinookContribution
    {
        internal readonly Fraction WeightFrac;
        internal readonly Fraction DeltaTempC;
        internal readonly Fraction TargetRhFrac;
        internal readonly Fraction TargetWindMps;
        internal readonly Fraction DeltaSlpKpa;
        internal readonly Fraction WindDirX;
        internal readonly Fraction WindDirZ;

        internal ChinookContribution(
            Fraction weightFrac,
            Fraction deltaTempC,
            Fraction targetRhFrac,
            Fraction targetWindMps,
            Fraction deltaSlpKpa,
            Fraction windDirX,
            Fraction windDirZ)
        {
            WeightFrac = weightFrac;
            DeltaTempC = deltaTempC;
            TargetRhFrac = targetRhFrac;
            TargetWindMps = targetWindMps;
            DeltaSlpKpa = deltaSlpKpa;
            WindDirX = windDirX;
            WindDirZ = windDirZ;
        }
    }

    private readonly struct ConvectiveContribution
    {
        internal readonly ConvectiveStage Stage;
        internal readonly Fraction CloudTargetFrac;
        internal readonly Fraction CloudBlendFrac;
        internal readonly Fraction RhTargetFrac;
        internal readonly Fraction RhBlendFrac;
        internal readonly Fraction PrecipMmPerHour;
        internal readonly Fraction GraupelFrac;
        internal readonly Fraction ColdPoolDeltaC;
        internal readonly Fraction DeltaSlpKpa;
        internal readonly Fraction OutflowGustSpeedMps;
        internal readonly Fraction OutflowDirX;
        internal readonly Fraction OutflowDirZ;
        internal readonly Fraction CoreWindMps;
        internal readonly Fraction CoreWindBlendFrac;
        internal readonly Fraction FlashDensityPerKm2PerHour;
        internal readonly Fraction PositiveCgFrac;

        internal ConvectiveContribution(
            ConvectiveStage stage,
            Fraction cloudTargetFrac,
            Fraction cloudBlendFrac,
            Fraction rhTargetFrac,
            Fraction rhBlendFrac,
            Fraction precipMmPerHour,
            Fraction graupelFrac,
            Fraction coldPoolDeltaC,
            Fraction deltaSlpKpa,
            Fraction outflowGustSpeedMps,
            Fraction outflowDirX,
            Fraction outflowDirZ,
            Fraction coreWindMps,
            Fraction coreWindBlendFrac,
            Fraction flashDensityPerKm2PerHour,
            Fraction positiveCgFrac)
        {
            Stage = stage;
            CloudTargetFrac = cloudTargetFrac;
            CloudBlendFrac = cloudBlendFrac;
            RhTargetFrac = rhTargetFrac;
            RhBlendFrac = rhBlendFrac;
            PrecipMmPerHour = precipMmPerHour;
            GraupelFrac = graupelFrac;
            ColdPoolDeltaC = coldPoolDeltaC;
            DeltaSlpKpa = deltaSlpKpa;
            OutflowGustSpeedMps = outflowGustSpeedMps;
            OutflowDirX = outflowDirX;
            OutflowDirZ = outflowDirZ;
            CoreWindMps = coreWindMps;
            CoreWindBlendFrac = coreWindBlendFrac;
            FlashDensityPerKm2PerHour = flashDensityPerKm2PerHour;
            PositiveCgFrac = positiveCgFrac;
        }
    }

    private readonly struct AtmosphereEval
    {
        internal readonly int YearNumber;
        internal readonly Fraction DayOfYear;
        internal readonly Fraction HourOfDay;
        internal readonly RockiesSeason Season;
        internal readonly RockiesWeatherRegime Regime;
        internal readonly Fraction CloudCoverFrac;
        internal readonly Fraction RelativeHumidityFrac;
        internal readonly Fraction MeanBaseWindMps;
        internal readonly Fraction WindDirX;
        internal readonly Fraction WindDirZ;
        internal readonly Fraction PrecipRateMmPerHour;
        internal readonly Fraction GraupelFrac;
        internal readonly Fraction OrographicMultiplierFrac;
        internal readonly Fraction BaseTempC;
        internal readonly Fraction LapseRateCPerKm;
        internal readonly TempC LocalAirTempC;
        internal readonly PressureKpa SeaLevelPressureKpa;
        internal readonly PressureTendencyKpaPerHour PressureTendencyKpaPerHour;
        internal readonly SynopticFrontPhase FrontPhase;
        internal readonly ConvectiveStage ConvectiveStage;
        internal readonly Fraction ConvectiveFlashDensityPerKm2PerHour;
        internal readonly Fraction PositiveCgFrac;
        internal readonly SpeedMps OutflowGustFrontSpeedMps;
        internal readonly Fraction ColdPoolTempDeltaC;
        internal readonly Fraction ChinookWeightFrac;

        internal AtmosphereEval(
            int yearNumber,
            Fraction dayOfYear,
            Fraction hourOfDay,
            RockiesSeason season,
            RockiesWeatherRegime regime,
            Fraction cloudCoverFrac,
            Fraction relativeHumidityFrac,
            Fraction meanBaseWindMps,
            Fraction windDirX,
            Fraction windDirZ,
            Fraction precipRateMmPerHour,
            Fraction graupelFrac,
            Fraction orographicMultiplierFrac,
            Fraction baseTempC,
            Fraction lapseRateCPerKm,
            TempC localAirTempC,
            PressureKpa seaLevelPressureKpa,
            PressureTendencyKpaPerHour pressureTendencyKpaPerHour,
            SynopticFrontPhase frontPhase,
            ConvectiveStage convectiveStage,
            Fraction convectiveFlashDensityPerKm2PerHour,
            Fraction positiveCgFrac,
            SpeedMps outflowGustFrontSpeedMps,
            Fraction coldPoolTempDeltaC,
            Fraction chinookWeightFrac)
        {
            YearNumber = yearNumber;
            DayOfYear = dayOfYear;
            HourOfDay = hourOfDay;
            Season = season;
            Regime = regime;
            CloudCoverFrac = cloudCoverFrac;
            RelativeHumidityFrac = relativeHumidityFrac;
            MeanBaseWindMps = meanBaseWindMps;
            WindDirX = windDirX;
            WindDirZ = windDirZ;
            PrecipRateMmPerHour = precipRateMmPerHour;
            GraupelFrac = graupelFrac;
            OrographicMultiplierFrac = orographicMultiplierFrac;
            BaseTempC = baseTempC;
            LapseRateCPerKm = lapseRateCPerKm;
            LocalAirTempC = localAirTempC;
            SeaLevelPressureKpa = seaLevelPressureKpa;
            PressureTendencyKpaPerHour = pressureTendencyKpaPerHour;
            FrontPhase = frontPhase;
            ConvectiveStage = convectiveStage;
            ConvectiveFlashDensityPerKm2PerHour = convectiveFlashDensityPerKm2PerHour;
            PositiveCgFrac = positiveCgFrac;
            OutflowGustFrontSpeedMps = outflowGustFrontSpeedMps;
            ColdPoolTempDeltaC = coldPoolTempDeltaC;
            ChinookWeightFrac = chinookWeightFrac;
        }
    }

    private Fraction WorldTimeToAbsDays(WorldTimeSeconds worldTime)
    {
        Fraction absHours = Fraction.Of((_startDayOfYear - 1.0) * 24.0 + _startHourOfDay)
            + _hourScrubOffsetHours
            + worldTime.Seconds() / Fraction.Of(SecondsPerHour);
        return absHours / Fraction.Of(24.0);
    }

    private WorldTimeSeconds AbsDaysToWorldTime(Fraction absDays)
    {
        Fraction startAbsDays = Fraction.Of(_startDayOfYear - 1.0)
            + (Fraction.Of(_startHourOfDay) + _hourScrubOffsetHours) / Fraction.Of(24.0);
        return WorldTimeSeconds.Seconds((absDays - startAbsDays) * Fraction.Of(SecondsPerDay));
    }

    private static void DecomposeCalendar(
        Fraction absDays,
        out int yearNumber,
        out Fraction doy,
        out Fraction hour,
        out RockiesSeason season)
    {
        long yearIdx = (absDays / Fraction.Of(DaysPerYear)).FloorToLong();
        Fraction daysInYear = absDays - Fraction.Of(yearIdx) * Fraction.Of(DaysPerYear);
        yearNumber = (int)yearIdx + 1;

        doy = Fraction.One + daysInYear;
        if (doy >= Fraction.Of(366.0))
            doy = Fraction.One;

        hour = (daysInYear - daysInYear.Floor()) * Fraction.Of(24.0);
        if (hour >= Fraction.Of(24.0) || hour < Fraction.Zero)
            hour = Fraction.Zero;

        season = GetSeasonForDayOfYear(doy);
    }

    private static Fraction HashLongUnit(int seed, long index, int channel)
    {
        int salt = unchecked((int)(index * 19L + channel) ^ (int)((index >> 32) * 16777619L));
        return ModelMath.HashUnit(seed, salt);
    }

    private static Fraction HashTileUnit(int seed, long dayIdx, long tx, long tz, int channel)
    {
        long h = unchecked(dayIdx * 73856093L ^ tx * 19349663L ^ tz * 83492791L ^ (channel * 2654435761L));
        int salt = unchecked((int)h ^ (int)(h >> 32));
        return ModelMath.HashUnit(seed, salt);
    }

    private bool TryGetFrontCycleParams(long cycleIdx, out FrontCycleParams p)
    {
        Fraction midAbsDays = (Fraction.Of(cycleIdx) + HalfFrac) * FrontCycleDays;
        DecomposeCalendar(midAbsDays, out _, out _, out _, out RockiesSeason season);

        Fraction prob = season == RockiesSeason.Summer ? Fraction.Of(0.35) : Fraction.Of(0.68);
        Fraction rActive = HashLongUnit(_seed, cycleIdx, 4101);
        if (rActive >= prob)
        {
            p = default;
            return false;
        }

        Fraction rTime = HashLongUnit(_seed, cycleIdx, 4102);
        Fraction rPre = HashLongUnit(_seed, cycleIdx, 4103);
        Fraction rPost = HashLongUnit(_seed, cycleIdx, 4104);
        Fraction rDp = HashLongUnit(_seed, cycleIdx, 4105);
        Fraction rTemp = HashLongUnit(_seed, cycleIdx, 4106);
        Fraction rWind = HashLongUnit(_seed, cycleIdx, 4107);
        Fraction rAz = HashLongUnit(_seed, cycleIdx, 4108);
        Fraction rSquall = HashLongUnit(_seed, cycleIdx, 4109);

        Fraction originPassageAbsDays = (Fraction.Of(cycleIdx) + Fraction.Of(0.24) + Fraction.Of(0.52) * rTime) * FrontCycleDays;
        Fraction preHours = Fraction.Of(9.0) + Fraction.Of(7.0) * rPre; // 9-16 h pre-frontal fall
        Fraction postHours = Fraction.Of(9.0) + Fraction.Of(5.0) * rPost; // 9-14 h post-frontal rebound
        Fraction pressureDropKpa = Fraction.Of(0.55) + Fraction.Of(0.60) * rDp; // -5.5 to -11.5 hPa
        Fraction warmAdvC = Fraction.Of(2.2) + Fraction.Of(1.6) * rTemp; // +2.2 to +3.8 C pre-frontal warm sector
        Fraction coldAdvC = Fraction.Of(6.2) + Fraction.Of(3.6) * rTemp; // -6.2 to -9.8 C cold sector (total drop 8.4-13.6 C)
        Fraction preWindMps = Fraction.Of(9.5) + Fraction.Of(4.0) * rWind;
        Fraction postWindMps = Fraction.Of(12.0) + Fraction.Of(5.0) * rWind;

        // Pre-frontal SW wind (FROM 215-235 -> TOWARD 35-55 deg) veering clockwise 85-105 deg to NW/N (FROM 310-335 -> TOWARD 130-155 deg).
        Fraction preTowardDeg = Fraction.Of(38.0) + Fraction.Of(16.0) * rAz;
        Fraction veerDeg = Fraction.Of(88.0) + Fraction.Of(16.0) * rAz;
        Fraction preAzRad = preTowardDeg * DegToRadFrac;
        Fraction postAzRad = (preTowardDeg + veerDeg) * DegToRadFrac;

        // Frontal boundary sweeps from WNW toward ESE (~110 deg azimuth) at 10-15 m/s.
        Fraction frontAzRad = (Fraction.Of(102.0) + Fraction.Of(20.0) * rAz) * DegToRadFrac;
        Fraction normalX = frontAzRad.Sin();
        Fraction normalZ = -frontAzRad.Cos();
        Fraction speedMps = Fraction.Of(10.0) + Fraction.Of(5.0) * rWind;

        // Keep summer frontal squall rates modest so afternoon monsoon remains dominant.
        Fraction squallPeak = season == RockiesSeason.Summer
            ? Fraction.Of(1.1) + Fraction.Of(1.0) * rSquall
            : Fraction.Of(2.6) + Fraction.Of(3.8) * rSquall;

        p = new FrontCycleParams(
            originPassageAbsDays, preHours, postHours, pressureDropKpa,
            warmAdvC, coldAdvC, preWindMps, postWindMps,
            preAzRad, postAzRad, normalX, normalZ, speedMps, squallPeak);
        return true;
    }

    private ColdFrontContribution EvaluateColdFrontAt(Fraction absDays, Meter xMeters, Meter zMeters)
    {
        if (_override != RockiesWeatherOverride.Auto)
            return default;

        long cCenter = (absDays / FrontCycleDays).FloorToLong();
        Fraction bestActivity = Fraction.Zero;
        ColdFrontContribution best = default;
        Fraction totalDeltaSlp = Fraction.Zero;
        Fraction totalDeltaTemp = Fraction.Zero;

        for (long c = cCenter - 1L; c <= cCenter + 1L; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (xMeters.Meters() * p.NormalX + zMeters.Meters() * p.NormalZ)
                / (p.SpeedMps * Fraction.Of(SecondsPerDay));
            Fraction dtHr = (absDays - p.OriginPassageAbsDays - spatialDelayDays) * Fraction.Of(24.0);
            if (dtHr <= -p.PreHours || dtHr >= p.PostHours + Fraction.Of(10.0))
                continue;

            // Smooth C1 pressure trough (-dp at dtHr=0) followed by post-frontal ridge rebound (+0.20*dp).
            Fraction fallCurve = SmoothStepFrac(-p.PreHours, Fraction.Zero, dtHr);
            Fraction reboundCurve = SmoothStepFrac(Fraction.Zero, p.PostHours, dtHr);
            Fraction ridgeDecay = Fraction.One - SmoothStepFrac(p.PostHours + Fraction.Of(2.0), p.PostHours + Fraction.Of(10.0), dtHr);
            Fraction deltaSlp = (-p.PressureDropKpa) * fallCurve * (Fraction.One - reboundCurve)
                              + (p.PressureDropKpa * Fraction.Of(0.20)) * reboundCurve * ridgeDecay;
            totalDeltaSlp = totalDeltaSlp + deltaSlp;

            // Smooth C1 temperature transition: warm sector -> 2.5 h frontal plunge -> post-frontal cold pool decay.
            Fraction warmIn = SmoothStepFrac(-p.PreHours, -p.PreHours * Fraction.Of(0.35), dtHr);
            Fraction frontPlunge = SmoothStepFrac(Fraction.Of(-0.5), Fraction.Of(2.0), dtHr);
            Fraction coldOut = Fraction.One - SmoothStepFrac(p.PostHours, p.PostHours + Fraction.Of(10.0), dtHr);
            Fraction deltaTemp = p.WarmAdvC * warmIn * (Fraction.One - frontPlunge)
                               - p.ColdAdvC * frontPlunge * coldOut;
            totalDeltaTemp = totalDeltaTemp + deltaTemp;

            Fraction activity = SmoothStepFrac(-p.PreHours, -p.PreHours + Fraction.Of(3.0), dtHr) * coldOut;
            if (activity > bestActivity)
            {
                bestActivity = activity;
                SynopticFrontPhase phase;
                if (dtHr < Fraction.Of(-0.5))
                    phase = dtHr >= -p.PreHours + Fraction.Of(1.0) ? SynopticFrontPhase.PreFrontal : SynopticFrontPhase.None;
                else if (dtHr <= Fraction.Of(2.0))
                    phase = SynopticFrontPhase.FrontalPassage;
                else if (dtHr <= p.PostHours)
                    phase = SynopticFrontPhase.PostFrontal;
                else
                    phase = SynopticFrontPhase.None;

                // Clockwise wind veer (SW -> NW/N) smoothly across frontal passage.
                Fraction azRad = LerpFrac(p.PreTowardAzRad, p.PostTowardAzRad, frontPlunge);
                Fraction dirX = azRad.Sin();
                Fraction dirZ = -azRad.Cos();
                Fraction windMps = LerpFrac(p.PreWindMps, p.PostWindMps, frontPlunge);

                // Cloud & RH thicken strongly ahead of and on the front, then clear in post-frontal subsidence.
                Fraction preBand = SmoothStepFrac(-p.PreHours * Fraction.Of(0.65), Fraction.Of(-0.5), dtHr)
                                 * (Fraction.One - SmoothStepFrac(Fraction.Of(1.4), Fraction.Of(4.5), dtHr));
                Fraction postClear = SmoothStepFrac(Fraction.Of(2.0), Fraction.Of(6.0), dtHr) * coldOut;
                Fraction cloudTarget = LerpFrac(Fraction.Of(0.92), Fraction.Of(0.20), postClear);
                Fraction cloudBlend = Fraction.Max(preBand, postClear * Fraction.Of(0.75));
                Fraction rhTarget = LerpFrac(Fraction.Of(0.88), Fraction.Of(0.46), postClear);
                Fraction rhBlend = Fraction.Max(preBand, postClear * Fraction.Of(0.65));

                // Narrow 30-90 min frontal squall band along dtHr in [-0.6, +1.4] h.
                Fraction squallEnv = SmoothStepFrac(Fraction.Of(-0.6), Fraction.Zero, dtHr)
                                   * (Fraction.One - SmoothStepFrac(Fraction.Of(0.25), Fraction.Of(1.4), dtHr));
                Fraction precipMmH = p.SquallPeakMmPerHour * squallEnv;

                best = new ColdFrontContribution(
                    phase: phase,
                    activityFrac: activity,
                    deltaSlpKpa: totalDeltaSlp,
                    deltaTempC: totalDeltaTemp,
                    cloudTargetFrac: cloudTarget,
                    cloudBlendFrac: cloudBlend,
                    rhTargetFrac: rhTarget,
                    rhBlendFrac: rhBlend,
                    windMps: windMps,
                    windBlendFrac: activity * Fraction.Of(0.92),
                    windDirX: dirX,
                    windDirZ: dirZ,
                    precipMmPerHour: precipMmH);
            }
        }

        if (bestActivity <= Fraction.Zero)
            return default;

        return new ColdFrontContribution(
            best.Phase, best.ActivityFrac, totalDeltaSlp, totalDeltaTemp,
            best.CloudTargetFrac, best.CloudBlendFrac, best.RhTargetFrac, best.RhBlendFrac,
            best.WindMps, best.WindBlendFrac, best.WindDirX, best.WindDirZ, best.PrecipMmPerHour);
    }

    private ChinookContribution EvaluateChinookAt(Fraction absDays, Fraction doy, Fraction frontActivity)
    {
        // Westerly downslope flow FROM ~280 deg -> blowing TOWARD ~100 deg (+E, slight S).
        Fraction azRad = Fraction.Of(100.0) * DegToRadFrac;
        Fraction dirX = azRad.Sin();
        Fraction dirZ = -azRad.Cos();

        if (_override == RockiesWeatherOverride.ChinookWindstorm)
        {
            return new ChinookContribution(
                weightFrac: Fraction.One,
                deltaTempC: Fraction.Of(12.5), // Dry-adiabatic foehn warming (+8 to +16 C)
                targetRhFrac: Fraction.Of(0.17), // RH crash into 12-25%
                targetWindMps: Fraction.Of(19.0), // 19 m/s at C1 -> ~29.5 m/s on D1 ridge, ~35 m/s 14er summit
                deltaSlpKpa: Fraction.Of(-0.48), // Lee-trough pressure dip
                windDirX: dirX,
                windDirZ: dirZ);
        }

        if (_override != RockiesWeatherOverride.Auto)
            return default;

        // Front Range Chinooks occur Nov-Apr (DOY >= 305 or DOY <= 120), 4-12 events per season.
        bool isCoolSeason = doy >= Fraction.Of(305.0) || doy <= Fraction.Of(120.0);
        if (!isCoolSeason)
            return default;

        long cCenter = (absDays / ChinookCycleDays).FloorToLong();
        Fraction bestWeight = Fraction.Zero;
        ChinookContribution best = default;

        for (long c = cCenter - 1L; c <= cCenter + 1L; c++)
        {
            Fraction rActive = HashLongUnit(_seed, c, 5101);
            if (rActive >= Fraction.Of(0.65))
                continue;

            Fraction rStart = HashLongUnit(_seed, c, 5102);
            Fraction rDur = HashLongUnit(_seed, c, 5103);
            Fraction rAmp = HashLongUnit(_seed, c, 5104);

            Fraction startAbsDays = (Fraction.Of(c) + Fraction.Of(0.15) + Fraction.Of(0.60) * rStart) * ChinookCycleDays;
            Fraction durHours = Fraction.Of(8.0) + Fraction.Of(12.0) * rDur; // 8-20 h (within 6-24 h)
            Fraction elapsedHr = (absDays - startAbsDays) * Fraction.Of(24.0);
            if (elapsedHr <= Fraction.Zero || elapsedHr >= durHours)
                continue;

            Fraction rampIn = SmoothStepFrac(Fraction.Zero, Fraction.Of(2.5), elapsedHr);
            Fraction rampOut = Fraction.One - SmoothStepFrac(durHours - Fraction.Of(2.5), durHours, elapsedHr);
            Fraction weight = rampIn * rampOut * (Fraction.One - frontActivity).Limit01();
            if (weight > bestWeight)
            {
                bestWeight = weight;
                best = new ChinookContribution(
                    weightFrac: weight,
                    deltaTempC: Fraction.Of(10.5) + Fraction.Of(4.0) * rAmp, // +10.5 to +14.5 C
                    targetRhFrac: Fraction.Of(0.21) - Fraction.Of(0.07) * rAmp, // 14-21%
                    targetWindMps: Fraction.Of(16.5) + Fraction.Of(5.5) * rAmp, // 16.5-22 m/s at C1
                    deltaSlpKpa: -(Fraction.Of(0.35) + Fraction.Of(0.20) * rAmp),
                    windDirX: dirX,
                    windDirZ: dirZ);
            }
        }

        return best;
    }

    private void AccumulateConvectiveCell(
        Meter queryXMeters,
        Meter queryZMeters,
        Fraction cellCenterXMeters,
        Fraction cellCenterZMeters,
        Fraction coreRadiusMeters,
        Fraction ageU,
        Fraction peakMmPerHour,
        Fraction peakColdPoolC,
        Fraction anvilRateMmPerHour,
        TempC ambientTempC,
        ref ConvectiveStage bestStage,
        ref Fraction bestStageWeight,
        ref Fraction maxCloudTarget,
        ref Fraction maxCloudBlend,
        ref Fraction maxRhTarget,
        ref Fraction maxRhBlend,
        ref Fraction maxPrecipMmH,
        ref Fraction maxGraupelFrac,
        ref Fraction minColdPoolDeltaC,
        ref Fraction totalDeltaSlpKpa,
        ref Fraction bestOutflowSpeedMps,
        ref Fraction bestOutflowDirX,
        ref Fraction bestOutflowDirZ,
        ref Fraction maxCoreWindMps,
        ref Fraction maxCoreWindBlend,
        ref Fraction totalFlashDensity,
        ref Fraction weightedPosCgNumerator)
    {
        if (ageU <= Fraction.Zero || ageU >= Fraction.One)
            return;

        Fraction dx = queryXMeters.Meters() - cellCenterXMeters;
        Fraction dz = queryZMeters.Meters() - cellCenterZMeters;
        Fraction rSq = dx * dx + dz * dz;
        Fraction maxRadius = coreRadiusMeters * Fraction.Of(3.2);
        if (rSq >= maxRadius * maxRadius)
            return;

        Fraction r = rSq.Sqrt();
        Fraction wCumulus = SmoothStepFrac(Fraction.Zero, Fraction.Of(0.08), ageU)
                          * (Fraction.One - SmoothStepFrac(Fraction.Of(0.22), Fraction.Of(0.30), ageU));
        Fraction wMature = SmoothStepFrac(Fraction.Of(0.22), Fraction.Of(0.32), ageU)
                         * (Fraction.One - SmoothStepFrac(Fraction.Of(0.68), Fraction.Of(0.76), ageU));
        Fraction wAnvil = SmoothStepFrac(Fraction.Of(0.68), Fraction.Of(0.78), ageU)
                        * (Fraction.One - SmoothStepFrac(Fraction.Of(0.92), Fraction.One, ageU));

        Fraction rOverCore = r / coreRadiusMeters;
        Fraction gCore = (-(rOverCore * rOverCore)).Exp();
        Fraction rOverCloud = r / (coreRadiusMeters * Fraction.Of(1.8));
        Fraction gCloud = (-(rOverCloud * rOverCloud)).Exp();

        // Trailing stratiform anvil displaced slightly down-shear along steering vector.
        Fraction anvilShift = coreRadiusMeters * Fraction.Of(0.45);
        Fraction adx = dx - ConvectiveSteerDirX * anvilShift;
        Fraction adz = dz - ConvectiveSteerDirZ * anvilShift;
        Fraction rAnvil = (adx * adx + adz * adz).Sqrt();
        Fraction rOverAnvil = rAnvil / (coreRadiusMeters * Fraction.Of(1.7));
        Fraction gAnvil = (-(rOverAnvil * rOverAnvil)).Exp();

        // Cloud & RH thickening across all three lifecycle stages.
        Fraction cellCloudBlend = Fraction.Max(
            wCumulus * gCloud,
            Fraction.Max(wMature * gCloud, wAnvil * gAnvil));
        if (cellCloudBlend > maxCloudBlend)
        {
            maxCloudBlend = cellCloudBlend;
            maxCloudTarget = Fraction.Of(0.84) + Fraction.Of(0.11) * wMature;
        }

        Fraction cellRhBlend = Fraction.Max(wCumulus * gCloud * Fraction.Of(0.5), Fraction.Max(wMature * gCloud, wAnvil * gAnvil * Fraction.Of(0.75)));
        if (cellRhBlend > maxRhBlend)
        {
            maxRhBlend = cellRhBlend;
            maxRhTarget = Fraction.Of(0.82) + Fraction.Of(0.08) * wMature;
        }

        // Sub-cloud Cumulus pressure dip (-0.14 kPa) and Mature cold-pool meso-high (+0.18 kPa).
        totalDeltaSlpKpa = totalDeltaSlpKpa
            - Fraction.Of(0.14) * wCumulus * gCloud
            + Fraction.Of(0.18) * wMature * gCore;

        // Stage 2 (Mature) core rain, graupel, cold pool, radial density-current outflow gust front, and -CG lightning.
        Fraction maturePrecip = peakMmPerHour * wMature * gCore;
        Fraction anvilPrecip = anvilRateMmPerHour * wAnvil * gAnvil;
        Fraction cellPrecip = Fraction.Max(maturePrecip, anvilPrecip);
        if (cellPrecip > maxPrecipMmH)
            maxPrecipMmH = cellPrecip;

        // Freezing-level graupel/hail (Knight & Knight 2001): C1 smooth onset across 4-8 mm/h, 0.10-0.45 in strong mature cores.
        Fraction graupelOnset = SmoothStepFrac(Fraction.Of(4.0), Fraction.Of(8.0), maturePrecip);
        if (graupelOnset > Fraction.Zero)
        {
            Fraction freezeProximity = Fraction.One - SmoothStepFrac(Fraction.Of(4.0), Fraction.Of(20.0), ambientTempC.Celsius());
            Fraction intensityFactor = SmoothStepFrac(Fraction.Of(10.0), Fraction.Of(34.0), maturePrecip);
            Fraction cellGraupel = ((Fraction.Of(0.12) + Fraction.Of(0.32) * freezeProximity * intensityFactor) * wMature * gCore * graupelOnset)
                .LimitTo(Fraction.Zero, Fraction.Of(0.45));
            if (cellGraupel > maxGraupelFrac)
                maxGraupelFrac = cellGraupel;
        }

        // Rain-cooled downdraft cold pool (-4 to -10 C in mature core, decaying in anvil).
        Fraction rOverCp = r / (coreRadiusMeters * Fraction.Of(1.35));
        Fraction gColdPool = (-(rOverCp * rOverCp)).Exp();
        Fraction cellColdPool = (-peakColdPoolC) * (wMature * gColdPool + Fraction.Of(0.28) * wAnvil * gAnvil);
        if (cellColdPool < minColdPoolDeltaC)
            minColdPoolDeltaC = cellColdPool;

        // Wakimoto (1982) radial density-current outflow gust front ring 1-4 km ahead of core (biased down-shear).
        if (wMature > Fraction.Of(0.05))
        {
            Fraction gfSpeed = ComputeOutflowGustFrontSpeedMps(peakColdPoolC, ambientTempC).Mps();
            Fraction leadOffset = coreRadiusMeters * Fraction.Of(0.35);
            Fraction ldx = dx - ConvectiveSteerDirX * leadOffset;
            Fraction ldz = dz - ConvectiveSteerDirZ * leadOffset;
            Fraction rLead = (ldx * ldx + ldz * ldz).Sqrt();

            Fraction matureProgress = ((ageU - Fraction.Of(0.25)) / Fraction.Of(0.47)).Limit01();
            Fraction gustRingRadius = LerpFrac(coreRadiusMeters * Fraction.Of(0.85), coreRadiusMeters * Fraction.Of(1.45), matureProgress);
            Fraction ringSigma = coreRadiusMeters * Fraction.Of(0.42);
            Fraction ringDist = (rLead - gustRingRadius) / ringSigma;
            Fraction ringEnv = (-(ringDist * ringDist)).Exp();
            Fraction localOutflowSpeed = gfSpeed * wMature * ringEnv;

            if (localOutflowSpeed > bestOutflowSpeedMps)
            {
                bestOutflowSpeedMps = localOutflowSpeed;
                if (rLead > Fraction.Of(1.0))
                {
                    bestOutflowDirX = ldx / rLead;
                    bestOutflowDirZ = ldz / rLead;
                }
                else
                {
                    bestOutflowDirX = ConvectiveSteerDirX;
                    bestOutflowDirZ = ConvectiveSteerDirZ;
                }
            }

            Fraction coreWindBlend = wMature * gCore;
            if (coreWindBlend > maxCoreWindBlend)
            {
                maxCoreWindBlend = coreWindBlend;
                maxCoreWindMps = Fraction.Of(13.5);
            }
        }

        // Stage-dependent CG lightning flash density & polarity (Mature: 90-95% -CG; DissipatingAnvil: 25-45% +CG).
        Fraction matureFlashes = (Fraction.Of(2.5) + Fraction.Of(8.5) * SmoothStepFrac(Fraction.Of(10.0), Fraction.Of(36.0), maturePrecip))
                               * wMature * gCloud;
        Fraction anvilFlashes = Fraction.Of(1.8) * wAnvil * gAnvil;
        Fraction cellFlashes = matureFlashes + anvilFlashes;
        if (cellFlashes > Fraction.Zero)
        {
            totalFlashDensity = totalFlashDensity + cellFlashes;
            weightedPosCgNumerator = weightedPosCgNumerator
                + matureFlashes * Fraction.Of(0.08)
                + anvilFlashes * Fraction.Of(0.35);
        }

        // Dominant stage classification at query point.
        Fraction stageFootprint = ageU < Fraction.Of(0.26)
            ? wCumulus * gCloud
            : (ageU < Fraction.Of(0.72) ? wMature * Fraction.Max(gCloud, gCore) : wAnvil * gAnvil);
        if (stageFootprint > bestStageWeight && stageFootprint > Fraction.Of(0.05))
        {
            bestStageWeight = stageFootprint;
            bestStage = ageU < Fraction.Of(0.26)
                ? ConvectiveStage.Cumulus
                : (ageU < Fraction.Of(0.72) ? ConvectiveStage.Mature : ConvectiveStage.DissipatingAnvil);
        }
    }

    private ConvectiveContribution EvaluateConvectiveAt(
        Fraction absDays,
        Fraction hour,
        RockiesSeason season,
        WorldTimeSeconds worldTime,
        Meter xMeters,
        Meter zMeters,
        TempC ambientTempC)
    {
        bool isOverride = _override == RockiesWeatherOverride.SummerMonsoonStorm;
        if (!isOverride)
        {
            if (_override != RockiesWeatherOverride.Auto || season != RockiesSeason.Summer)
                return default;
            if (hour < Fraction.Of(11.5) || hour > Fraction.Of(19.2))
                return default;
        }

        ConvectiveStage bestStage = ConvectiveStage.None;
        Fraction bestStageWeight = Fraction.Zero;
        Fraction maxCloudTarget = Fraction.Zero;
        Fraction maxCloudBlend = Fraction.Zero;
        Fraction maxRhTarget = Fraction.Zero;
        Fraction maxRhBlend = Fraction.Zero;
        Fraction maxPrecipMmH = Fraction.Zero;
        Fraction maxGraupelFrac = Fraction.Zero;
        Fraction minColdPoolDeltaC = Fraction.Zero;
        Fraction totalDeltaSlpKpa = Fraction.Zero;
        Fraction bestOutflowSpeedMps = Fraction.Zero;
        Fraction bestOutflowDirX = ConvectiveSteerDirX;
        Fraction bestOutflowDirZ = ConvectiveSteerDirZ;
        Fraction maxCoreWindMps = Fraction.Zero;
        Fraction maxCoreWindBlend = Fraction.Zero;
        Fraction totalFlashDensity = Fraction.Zero;
        Fraction weightedPosCgNumerator = Fraction.Zero;

        Fraction steerVx = ConvectiveSteerSpeedMps * ConvectiveSteerDirX;
        Fraction steerVz = ConvectiveSteerSpeedMps * ConvectiveSteerDirZ;

        if (isOverride)
        {
            // Repeating 90-minute (5,400 s) advected convective cell lattice spaced 16 km apart;
            // at worldTime = 0, tile (0,0) places its Mature core (u = 0.48) directly at (0, 0).
            Fraction cycleSec = Fraction.Of(5400.0);
            Fraction peakOffsetSec = Fraction.Of(2592.0); // 0.48 * 5400 s
            Fraction shiftedSec = worldTime.Seconds() + peakOffsetSec;
            long cycleIdx = (shiftedSec / cycleSec).FloorToLong();
            Fraction tInCycleSec = shiftedSec - Fraction.Of(cycleIdx) * cycleSec;
            Fraction ageU = tInCycleSec / cycleSec;
            Fraction dtFromPeakSec = tInCycleSec - peakOffsetSec;

            Fraction advX = xMeters.Meters() - steerVx * dtFromPeakSec;
            Fraction advZ = zMeters.Meters() - steerVz * dtFromPeakSec;
            long baseTx = ((advX + OverrideConvectiveTileSpanMeters * HalfFrac) / OverrideConvectiveTileSpanMeters).FloorToLong();
            long baseTz = ((advZ + OverrideConvectiveTileSpanMeters * HalfFrac) / OverrideConvectiveTileSpanMeters).FloorToLong();

            for (long tz = baseTz - 1L; tz <= baseTz + 1L; tz++)
            {
                for (long tx = baseTx - 1L; tx <= baseTx + 1L; tx++)
                {
                    Fraction cx = Fraction.Of(tx) * OverrideConvectiveTileSpanMeters + steerVx * dtFromPeakSec;
                    Fraction cz = Fraction.Of(tz) * OverrideConvectiveTileSpanMeters + steerVz * dtFromPeakSec;
                    AccumulateConvectiveCell(
                        xMeters, zMeters, cx, cz,
                        coreRadiusMeters: Fraction.Of(2200.0),
                        ageU: ageU,
                        peakMmPerHour: Fraction.Of(36.0),
                        peakColdPoolC: Fraction.Of(7.0),
                        anvilRateMmPerHour: Fraction.Of(3.4),
                        ambientTempC: ambientTempC,
                        ref bestStage, ref bestStageWeight,
                        ref maxCloudTarget, ref maxCloudBlend,
                        ref maxRhTarget, ref maxRhBlend,
                        ref maxPrecipMmH, ref maxGraupelFrac,
                        ref minColdPoolDeltaC, ref totalDeltaSlpKpa,
                        ref bestOutflowSpeedMps, ref bestOutflowDirX, ref bestOutflowDirZ,
                        ref maxCoreWindMps, ref maxCoreWindBlend,
                        ref totalFlashDensity, ref weightedPosCgNumerator);
                }
            }
        }
        else
        {
            long absDayIdx = absDays.FloorToLong();
            Fraction tDaySec = (hour - Fraction.Of(12.0)) * Fraction.Of(SecondsPerHour);

            // 1. Guaranteed primary summer monsoon storm cell on active monsoon days, passing through (0, 0) at peak maturity.
            MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
            if (monsoon.IsActive)
            {
                Fraction durHr = Fraction.Max(Fraction.Of(0.95), Fraction.Of(monsoon.DurationHours) * Fraction.Of(1.35));
                Fraction midHr = Fraction.Of(monsoon.StartHour) + HalfFrac * Fraction.Of(monsoon.DurationHours);
                Fraction startHr = Fraction.Max(Fraction.Of(12.1), midHr - durHr * Fraction.Of(0.48));
                Fraction ageU = (hour - startHr) / durHr;
                if (ageU > Fraction.Zero && ageU < Fraction.One)
                {
                    Fraction dtFromMidSec = (hour - midHr) * Fraction.Of(SecondsPerHour);
                    Fraction cx = steerVx * dtFromMidSec;
                    Fraction cz = steerVz * dtFromMidSec;
                    Fraction peakCp = Fraction.Of(5.5) + Fraction.Of(3.5) * HashLongUnit(_seed, absDayIdx, 6101);
                    AccumulateConvectiveCell(
                        xMeters, zMeters, cx, cz,
                        coreRadiusMeters: Fraction.Of(2400.0),
                        ageU: ageU,
                        peakMmPerHour: Fraction.Of(monsoon.PeakMmPerHour),
                        peakColdPoolC: peakCp,
                        anvilRateMmPerHour: Fraction.Of(2.8),
                        ambientTempC: ambientTempC,
                        ref bestStage, ref bestStageWeight,
                        ref maxCloudTarget, ref maxCloudBlend,
                        ref maxRhTarget, ref maxRhBlend,
                        ref maxPrecipMmH, ref maxGraupelFrac,
                        ref minColdPoolDeltaC, ref totalDeltaSlpKpa,
                        ref bestOutflowSpeedMps, ref bestOutflowDirX, ref bestOutflowDirZ,
                        ref maxCoreWindMps, ref maxCoreWindBlend,
                        ref totalFlashDensity, ref weightedPosCgNumerator);
                }
            }

            // 2. Distributed 8 km advected Lagrangian tile grid of independent localized Rockies thunderstorms (2-6 km wide).
            Fraction advX = xMeters.Meters() - steerVx * tDaySec;
            Fraction advZ = zMeters.Meters() - steerVz * tDaySec;
            long baseTx = (advX / ConvectiveTileSpanMeters).FloorToLong();
            long baseTz = (advZ / ConvectiveTileSpanMeters).FloorToLong();

            for (long tz = baseTz - 1L; tz <= baseTz + 1L; tz++)
            {
                for (long tx = baseTx - 1L; tx <= baseTx + 1L; tx++)
                {
                    Fraction rProb = HashTileUnit(_seed, absDayIdx, tx, tz, 1);
                    if (rProb >= Fraction.Of(0.26))
                        continue;

                    Fraction rx = HashTileUnit(_seed, absDayIdx, tx, tz, 2);
                    Fraction rz = HashTileUnit(_seed, absDayIdx, tx, tz, 3);
                    Fraction rStart = HashTileUnit(_seed, absDayIdx, tx, tz, 4);
                    Fraction rDur = HashTileUnit(_seed, absDayIdx, tx, tz, 5);
                    Fraction rPeak = HashTileUnit(_seed, absDayIdx, tx, tz, 6);
                    Fraction rRad = HashTileUnit(_seed, absDayIdx, tx, tz, 7);

                    Fraction durHr = Fraction.Of(0.85) + Fraction.Of(0.55) * rDur; // 51-84 min
                    Fraction startHr = Fraction.Of(12.4) + (Fraction.Of(18.7) - durHr - Fraction.Of(12.4)) * rStart;
                    Fraction ageU = (hour - startHr) / durHr;
                    if (ageU <= Fraction.Zero || ageU >= Fraction.One)
                        continue;

                    Fraction cx = (Fraction.Of(tx) + Fraction.Of(0.2) + Fraction.Of(0.6) * rx) * ConvectiveTileSpanMeters + steerVx * tDaySec;
                    Fraction cz = (Fraction.Of(tz) + Fraction.Of(0.2) + Fraction.Of(0.6) * rz) * ConvectiveTileSpanMeters + steerVz * tDaySec;
                    Fraction radiusM = Fraction.Of(1500.0) + Fraction.Of(1300.0) * rRad; // 3.0-5.6 km diameter
                    Fraction peakRate = Fraction.Of(16.0) + Fraction.Of(29.0) * (rPeak * rPeak); // 16-45 mm/h
                    Fraction peakCp = Fraction.Of(4.5) + Fraction.Of(5.0) * rPeak; // -4.5 to -9.5 C cold pool
                    Fraction anvilRate = Fraction.Of(1.6) + Fraction.Of(3.2) * rPeak;

                    AccumulateConvectiveCell(
                        xMeters, zMeters, cx, cz, radiusM, ageU, peakRate, peakCp, anvilRate, ambientTempC,
                        ref bestStage, ref bestStageWeight,
                        ref maxCloudTarget, ref maxCloudBlend,
                        ref maxRhTarget, ref maxRhBlend,
                        ref maxPrecipMmH, ref maxGraupelFrac,
                        ref minColdPoolDeltaC, ref totalDeltaSlpKpa,
                        ref bestOutflowSpeedMps, ref bestOutflowDirX, ref bestOutflowDirZ,
                        ref maxCoreWindMps, ref maxCoreWindBlend,
                        ref totalFlashDensity, ref weightedPosCgNumerator);
                }
            }
        }

        Fraction posCgFrac = totalFlashDensity > Fraction.Of(1e-6)
            ? (weightedPosCgNumerator / totalFlashDensity).Limit01()
            : Fraction.Zero;

        return new ConvectiveContribution(
            stage: bestStage,
            cloudTargetFrac: maxCloudTarget,
            cloudBlendFrac: maxCloudBlend,
            rhTargetFrac: maxRhTarget,
            rhBlendFrac: maxRhBlend,
            precipMmPerHour: maxPrecipMmH,
            graupelFrac: maxGraupelFrac,
            coldPoolDeltaC: minColdPoolDeltaC,
            deltaSlpKpa: totalDeltaSlpKpa,
            outflowGustSpeedMps: bestOutflowSpeedMps,
            outflowDirX: bestOutflowDirX,
            outflowDirZ: bestOutflowDirZ,
            coreWindMps: maxCoreWindMps,
            coreWindBlendFrac: maxCoreWindBlend,
            flashDensityPerKm2PerHour: totalFlashDensity,
            positiveCgFrac: posCgFrac);
    }

    private bool TryFindNearestConvectiveCellCore(
        Fraction absDays,
        Fraction doy,
        Fraction hour,
        RockiesSeason season,
        WorldTimeSeconds worldTime,
        Meter xMeters,
        Meter zMeters,
        out Fraction bestCx,
        out Fraction bestCz,
        out ConvectiveStage bestStage,
        out Fraction bestRadius)
    {
        _ = doy;
        bestCx = Fraction.Zero;
        bestCz = Fraction.Zero;
        bestStage = ConvectiveStage.None;
        bestRadius = Fraction.Zero;

        bool isOverride = _override == RockiesWeatherOverride.SummerMonsoonStorm;
        if (!isOverride && (_override != RockiesWeatherOverride.Auto || season != RockiesSeason.Summer))
            return false;

        Fraction steerVx = ConvectiveSteerSpeedMps * ConvectiveSteerDirX;
        Fraction steerVz = ConvectiveSteerSpeedMps * ConvectiveSteerDirZ;
        bool found = false;
        Fraction bestDistSq = Fraction.Of(1e18);

        if (isOverride)
        {
            Fraction cycleSec = Fraction.Of(5400.0);
            Fraction peakOffsetSec = Fraction.Of(2592.0);
            Fraction shiftedSec = worldTime.Seconds() + peakOffsetSec;
            long cycleIdx = (shiftedSec / cycleSec).FloorToLong();
            Fraction tInCycleSec = shiftedSec - Fraction.Of(cycleIdx) * cycleSec;
            Fraction ageU = tInCycleSec / cycleSec;
            Fraction dtFromPeakSec = tInCycleSec - peakOffsetSec;
            ConvectiveStage st = ageU < Fraction.Of(0.26)
                ? ConvectiveStage.Cumulus
                : (ageU < Fraction.Of(0.72) ? ConvectiveStage.Mature : ConvectiveStage.DissipatingAnvil);

            Fraction advX = xMeters.Meters() - steerVx * dtFromPeakSec;
            Fraction advZ = zMeters.Meters() - steerVz * dtFromPeakSec;
            long baseTx = ((advX + OverrideConvectiveTileSpanMeters * HalfFrac) / OverrideConvectiveTileSpanMeters).FloorToLong();
            long baseTz = ((advZ + OverrideConvectiveTileSpanMeters * HalfFrac) / OverrideConvectiveTileSpanMeters).FloorToLong();

            for (long tz = baseTz - 1L; tz <= baseTz + 1L; tz++)
            {
                for (long tx = baseTx - 1L; tx <= baseTx + 1L; tx++)
                {
                    Fraction cx = Fraction.Of(tx) * OverrideConvectiveTileSpanMeters + steerVx * dtFromPeakSec;
                    Fraction cz = Fraction.Of(tz) * OverrideConvectiveTileSpanMeters + steerVz * dtFromPeakSec;
                    Fraction dx = xMeters.Meters() - cx;
                    Fraction dz = zMeters.Meters() - cz;
                    Fraction dSq = dx * dx + dz * dz;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestCx = cx;
                        bestCz = cz;
                        bestStage = st;
                        bestRadius = Fraction.Of(2200.0);
                        found = true;
                    }
                }
            }
            return found;
        }

        long absDayIdx = absDays.FloorToLong();
        Fraction tDaySec = (hour - Fraction.Of(12.0)) * Fraction.Of(SecondsPerHour);
        MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
        if (monsoon.IsActive)
        {
            Fraction durHr = Fraction.Max(Fraction.Of(0.95), Fraction.Of(monsoon.DurationHours) * Fraction.Of(1.35));
            Fraction midHr = Fraction.Of(monsoon.StartHour) + HalfFrac * Fraction.Of(monsoon.DurationHours);
            Fraction startHr = Fraction.Max(Fraction.Of(12.1), midHr - durHr * Fraction.Of(0.48));
            Fraction ageU = (hour - startHr) / durHr;
            if (ageU > Fraction.Zero && ageU < Fraction.One)
            {
                Fraction dtFromMidSec = (hour - midHr) * Fraction.Of(SecondsPerHour);
                Fraction cx = steerVx * dtFromMidSec;
                Fraction cz = steerVz * dtFromMidSec;
                Fraction dx = xMeters.Meters() - cx;
                Fraction dz = zMeters.Meters() - cz;
                bestDistSq = dx * dx + dz * dz;
                bestCx = cx;
                bestCz = cz;
                bestStage = ageU < Fraction.Of(0.26)
                    ? ConvectiveStage.Cumulus
                    : (ageU < Fraction.Of(0.72) ? ConvectiveStage.Mature : ConvectiveStage.DissipatingAnvil);
                bestRadius = Fraction.Of(2400.0);
                found = true;
            }
        }

        Fraction advXAuto = xMeters.Meters() - steerVx * tDaySec;
        Fraction advZAuto = zMeters.Meters() - steerVz * tDaySec;
        long bTx = (advXAuto / ConvectiveTileSpanMeters).FloorToLong();
        long bTz = (advZAuto / ConvectiveTileSpanMeters).FloorToLong();
        for (long tz = bTz - 1L; tz <= bTz + 1L; tz++)
        {
            for (long tx = bTx - 1L; tx <= bTx + 1L; tx++)
            {
                if (HashTileUnit(_seed, absDayIdx, tx, tz, 1) >= Fraction.Of(0.26))
                    continue;

                Fraction rx = HashTileUnit(_seed, absDayIdx, tx, tz, 2);
                Fraction rz = HashTileUnit(_seed, absDayIdx, tx, tz, 3);
                Fraction rStart = HashTileUnit(_seed, absDayIdx, tx, tz, 4);
                Fraction rDur = HashTileUnit(_seed, absDayIdx, tx, tz, 5);
                Fraction rRad = HashTileUnit(_seed, absDayIdx, tx, tz, 7);

                Fraction durHr = Fraction.Of(0.85) + Fraction.Of(0.55) * rDur;
                Fraction startHr = Fraction.Of(12.4) + (Fraction.Of(18.7) - durHr - Fraction.Of(12.4)) * rStart;
                Fraction ageU = (hour - startHr) / durHr;
                if (ageU <= Fraction.Zero || ageU >= Fraction.One)
                    continue;

                Fraction cx = (Fraction.Of(tx) + Fraction.Of(0.2) + Fraction.Of(0.6) * rx) * ConvectiveTileSpanMeters + steerVx * tDaySec;
                Fraction cz = (Fraction.Of(tz) + Fraction.Of(0.2) + Fraction.Of(0.6) * rz) * ConvectiveTileSpanMeters + steerVz * tDaySec;
                Fraction dx = xMeters.Meters() - cx;
                Fraction dz = zMeters.Meters() - cz;
                Fraction dSq = dx * dx + dz * dz;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestCx = cx;
                    bestCz = cz;
                    bestStage = ageU < Fraction.Of(0.26)
                        ? ConvectiveStage.Cumulus
                        : (ageU < Fraction.Of(0.72) ? ConvectiveStage.Mature : ConvectiveStage.DissipatingAnvil);
                    bestRadius = Fraction.Of(1500.0) + Fraction.Of(1300.0) * rRad;
                    found = true;
                }
            }
        }

        return found;
    }

    private PressureKpa EvaluateSeaLevelPressureKpaAt(
        Fraction absDays,
        Meter xMeters,
        Meter zMeters,
        WorldTimeSeconds worldTime)
    {
        DecomposeCalendar(absDays, out _, out Fraction doy, out Fraction hour, out RockiesSeason season);

        Fraction p1 = ModelMath.HashUnit(_seed, 951) * TwoPiFrac;
        Fraction p2 = ModelMath.HashUnit(_seed, 952) * TwoPiFrac;
        Fraction baseWaveKpa = _override == RockiesWeatherOverride.Auto
            ? Fraction.Of(0.28) * (TwoPiFrac * absDays / Fraction.Of(6.7) + p1).Sin()
              + Fraction.Of(0.16) * (TwoPiFrac * absDays / Fraction.Of(13.9) + p2).Sin()
            : Fraction.Zero;

        Fraction overrideDeltaKpa = _override switch
        {
            RockiesWeatherOverride.ClearWarm => Fraction.Of(0.65),
            RockiesWeatherOverride.WinterSnowstorm => Fraction.Of(-0.85),
            RockiesWeatherOverride.SpringUpslopeStorm => Fraction.Of(-1.05),
            RockiesWeatherOverride.AlpineBlizzard => Fraction.Of(-1.35),
            RockiesWeatherOverride.WindyRidge => Fraction.Of(-0.45),
            RockiesWeatherOverride.FreezingNight => Fraction.Of(0.55),
            _ => Fraction.Zero,
        };

        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, xMeters, zMeters);
        ChinookContribution ch = EvaluateChinookAt(absDays, doy, cf.ActivityFrac);
        ConvectiveContribution cv = EvaluateConvectiveAt(absDays, hour, season, worldTime, xMeters, zMeters, TempC.C(10.0));

        Fraction slpKpa = StandardSeaLevelPressureKpa.Kpa()
            + baseWaveKpa
            + overrideDeltaKpa
            + cf.DeltaSlpKpa
            + ch.DeltaSlpKpa * ch.WeightFrac
            + cv.DeltaSlpKpa;

        return PressureKpa.Kpa(slpKpa.LimitTo(Fraction.Of(94.0), Fraction.Of(106.0)));
    }

    private AtmosphereEval EvaluateAtmosphereCore(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        Fraction mesoSlopeDhDxFrac,
        Fraction mesoSlopeDhDzFrac,
        bool computeTendency)
    {
        Fraction worldTimeSec = worldTime.Seconds();
        Fraction absDays = WorldTimeToAbsDays(worldTime);
        DecomposeCalendar(absDays, out int yearNumber, out Fraction doy, out Fraction hour, out RockiesSeason season);
        Fraction absTimeSec = absDays * Fraction.Of(SecondsPerDay);

        RockiesWeatherRegime regime;
        Fraction cloudCover;
        Fraction rh;
        Fraction baseWindMps;
        Fraction windDirX;
        Fraction windDirZ;
        Fraction precipMmPerHour;
        Fraction synopticBiasC;

        if (_override == RockiesWeatherOverride.Auto)
        {
            long slotIdx = (absTimeSec / Fraction.Of(SlotDurationSec)).FloorToLong();
            ComputeSlotPair(slotIdx, out RegimeSlot prev, out RegimeSlot cur);

            Fraction inSlotSec = absTimeSec - Fraction.Of(slotIdx) * Fraction.Of(SlotDurationSec);
            Fraction blend = SmoothStepFrac(Fraction.Zero, Fraction.Of(TransitionDurationSec), inSlotSec);

            regime = cur.Regime;
            cloudCover = LerpFrac(Fraction.Of(prev.CloudFrac), Fraction.Of(cur.CloudFrac), blend);
            rh = LerpFrac(Fraction.Of(prev.RhFrac), Fraction.Of(cur.RhFrac), blend);
            baseWindMps = LerpFrac(Fraction.Of(prev.WindMps), Fraction.Of(cur.WindMps), blend);

            ComputeRegimeWindDirectionFrac(prev.Regime, absDays, worldTimeSec, out Fraction prevDirX, out Fraction prevDirZ);
            ComputeRegimeWindDirectionFrac(cur.Regime, absDays, worldTimeSec, out Fraction curDirX, out Fraction curDirZ);
            windDirX = LerpFrac(prevDirX, curDirX, blend);
            windDirZ = LerpFrac(prevDirZ, curDirZ, blend);

            Fraction curPrecip = ComputeSlotPrecipMmPerHourFrac(cur, inSlotSec);
            Fraction prevPrecip = ComputeSlotPrecipMmPerHourFrac(prev, Fraction.Of(SlotDurationSec));
            precipMmPerHour = LerpFrac(prevPrecip, curPrecip, blend);
            synopticBiasC = LerpFrac(Fraction.Of(prev.TempBiasC), Fraction.Of(cur.TempBiasC), blend);

            Fraction phaseA = ModelMath.HashUnit(_seed, 901) * TwoPiFrac;
            Fraction phaseB = ModelMath.HashUnit(_seed, 902) * TwoPiFrac;
            synopticBiasC = synopticBiasC
                + Fraction.Of(2.3) * (TwoPiFrac * absDays / Fraction.Of(5.4) + phaseA).Sin()
                + Fraction.Of(1.2) * (TwoPiFrac * absDays / Fraction.Of(11.3) + phaseB).Sin();
        }
        else if (_override == RockiesWeatherOverride.ClearWarm)
        {
            regime = RockiesWeatherRegime.ClearHigh;
            cloudCover = Fraction.Of(0.08);
            rh = Fraction.Of(0.40);
            baseWindMps = Fraction.Of(3.5);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Of(2.5);
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.WinterSnowstorm)
        {
            regime = RockiesWeatherRegime.WinterSnowstorm;
            cloudCover = Fraction.Of(0.94);
            rh = Fraction.Of(0.91);
            baseWindMps = Fraction.Zero;
            Fraction pulse = HalfFrac + HalfFrac * (worldTimeSec / Fraction.Of(2400.0)).Sin();
            precipMmPerHour = Fraction.Of(3.8) + Fraction.Of(1.2) * pulse;
            synopticBiasC = Fraction.Of(-3.5);
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.SpringUpslopeStorm)
        {
            regime = RockiesWeatherRegime.SpringUpslopeStorm;
            cloudCover = Fraction.Of(0.92);
            rh = Fraction.Of(0.90);
            baseWindMps = Fraction.Zero;
            Fraction pulse = HalfFrac + HalfFrac * (worldTimeSec / Fraction.Of(2400.0)).Sin();
            precipMmPerHour = Fraction.Of(5.5) + Fraction.Of(5.0) * pulse;
            synopticBiasC = Fraction.Of(-2.2);
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.SummerMonsoonStorm)
        {
            regime = RockiesWeatherRegime.SummerMonsoonStorm;
            cloudCover = Fraction.Of(0.28);
            rh = Fraction.Of(0.48);
            baseWindMps = Fraction.Of(6.0);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Zero;
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.WindyRidge)
        {
            regime = RockiesWeatherRegime.ClearHigh;
            cloudCover = Fraction.Of(0.16);
            rh = Fraction.Of(0.46);
            baseWindMps = Fraction.Of(12.5);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Of(-4.0);
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.AlpineBlizzard)
        {
            regime = RockiesWeatherRegime.WinterSnowstorm;
            cloudCover = Fraction.Of(0.98);
            rh = Fraction.Of(0.94);
            baseWindMps = Fraction.Of(20.0);
            Fraction pulse = HalfFrac + HalfFrac * (worldTimeSec / Fraction.Of(1800.0)).Sin();
            precipMmPerHour = Fraction.Of(5.5) + Fraction.Of(3.0) * pulse;
            synopticBiasC = Fraction.Of(-6.0);
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (_override == RockiesWeatherOverride.ChinookWindstorm)
        {
            regime = RockiesWeatherRegime.ChinookWindstorm;
            cloudCover = Fraction.Of(0.22); // Foehn arch lenticular cloud deck
            rh = Fraction.Of(0.17);
            baseWindMps = Fraction.Of(19.0);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Zero; // Chinook contribution adds +12.5 C dry-adiabatic warming below
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else // RockiesWeatherOverride.FreezingNight
        {
            regime = RockiesWeatherRegime.ClearHigh;
            cloudCover = Fraction.Of(0.08);
            rh = Fraction.Of(0.52);
            baseWindMps = Fraction.Of(2.5);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Zero;
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }

        // 1. Synoptic Baroclinic Cold Fronts (Auto mode).
        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, xMeters, zMeters);
        if (cf.ActivityFrac > Fraction.Zero)
        {
            synopticBiasC = synopticBiasC + cf.DeltaTempC;
            cloudCover = LerpFrac(cloudCover, cf.CloudTargetFrac, cf.CloudBlendFrac);
            rh = LerpFrac(rh, cf.RhTargetFrac, cf.RhBlendFrac);
            baseWindMps = LerpFrac(baseWindMps, cf.WindMps, cf.WindBlendFrac);
            windDirX = LerpFrac(windDirX, cf.WindDirX, cf.WindBlendFrac);
            windDirZ = LerpFrac(windDirZ, cf.WindDirZ, cf.WindBlendFrac);
            precipMmPerHour = Fraction.Max(precipMmPerHour, cf.PrecipMmPerHour);
        }

        // 2. Front Range Chinook Downslope Windstorms (Auto cool season or ChinookWindstorm override).
        ChinookContribution ch = EvaluateChinookAt(absDays, doy, cf.ActivityFrac);
        if (ch.WeightFrac > Fraction.Zero)
        {
            synopticBiasC = synopticBiasC + ch.DeltaTempC * ch.WeightFrac;
            rh = LerpFrac(rh, ch.TargetRhFrac, ch.WeightFrac);
            cloudCover = LerpFrac(cloudCover, Fraction.Of(0.22), ch.WeightFrac * Fraction.Of(0.85));
            baseWindMps = LerpFrac(baseWindMps, ch.TargetWindMps, ch.WeightFrac);
            windDirX = LerpFrac(windDirX, ch.WindDirX, ch.WeightFrac);
            windDirZ = LerpFrac(windDirZ, ch.WindDirZ, ch.WeightFrac);
            precipMmPerHour = precipMmPerHour * (Fraction.One - ch.WeightFrac);
            if (ch.WeightFrac >= HalfFrac)
                regime = RockiesWeatherRegime.ChinookWindstorm;
        }

        // Pre-convective ambient temperature for convective cold-pool buoyancy & freezing-level graupel.
        Fraction annualCos = (TwoPiFrac * (doy - Fraction.Of(18.0)) / Fraction.Of(DaysPerYear)).Cos();
        Fraction annualMeanC = Fraction.Of(1.5) - Fraction.Of(10.0) * annualCos;
        Fraction clearDtrC = Fraction.Of(11.5) - Fraction.Of(2.5) * annualCos;
        Fraction diurnalNorm = ComputeDiurnalWaveFrac(hour);

        Fraction preConvEffectiveDtr = clearDtrC * (Fraction.One - Fraction.Of(0.56) * cloudCover.Limit01());
        Fraction preConvBaseTemp = annualMeanC + synopticBiasC + HalfFrac * preConvEffectiveDtr * diurnalNorm;
        if (_override == RockiesWeatherOverride.SummerMonsoonStorm)
            preConvBaseTemp = Fraction.Max(preConvBaseTemp, Fraction.Of(11.5) + HalfFrac * diurnalNorm);
        Fraction preConvLapse = Fraction.Of(6.5);
        TempC preConvLocalTempC = TempC.C(
            preConvBaseTemp - preConvLapse * (elevAslMeters.Meters() - BaseElevAslMeters.Meters()) * Fraction.Of(0.001));

        // 3. 3-Stage Spatial Advected Convective Cells (Cumulus -> Mature + Graupel + Cold Pool + Outflow Gust Front -> DissipatingAnvil +CG).
        ConvectiveContribution cv = EvaluateConvectiveAt(absDays, hour, season, worldTime, xMeters, zMeters, preConvLocalTempC);
        if (cv.CloudBlendFrac > Fraction.Zero)
            cloudCover = Fraction.Max(cloudCover, LerpFrac(cloudCover, cv.CloudTargetFrac, cv.CloudBlendFrac));
        if (cv.RhBlendFrac > Fraction.Zero)
            rh = Fraction.Max(rh, LerpFrac(rh, cv.RhTargetFrac, cv.RhBlendFrac));
        if (cv.PrecipMmPerHour > Fraction.Of(0.5))
        {
            precipMmPerHour = Fraction.Max(precipMmPerHour, cv.PrecipMmPerHour);
            if (_override == RockiesWeatherOverride.SummerMonsoonStorm
                || (hour >= Fraction.Of(12.0) && hour <= Fraction.Of(19.0)))
                regime = RockiesWeatherRegime.SummerMonsoonStorm;
        }
        if (cv.CoreWindBlendFrac > Fraction.Zero)
            baseWindMps = Fraction.Max(baseWindMps, LerpFrac(baseWindMps, cv.CoreWindMps, cv.CoreWindBlendFrac));

        // Normalize synoptic wind direction before combining with convective radial outflow gust front.
        Fraction synLenSq = windDirX * windDirX + windDirZ * windDirZ;
        if (synLenSq > Fraction.Of(1e-12))
        {
            Fraction invLen = Fraction.One / synLenSq.Sqrt();
            windDirX = windDirX * invLen;
            windDirZ = windDirZ * invLen;
        }
        else
        {
            windDirX = Fraction.One;
            windDirZ = Fraction.Zero;
        }

        // Combine radial outflow density-current gust front vectorially into local wind when active.
        if (cv.OutflowGustSpeedMps > Fraction.Of(0.5))
        {
            Fraction gustWeight = SmoothStepFrac(Fraction.Of(2.0), Fraction.Of(10.0), cv.OutflowGustSpeedMps);
            Fraction vx = windDirX * baseWindMps * (Fraction.One - HalfFrac * gustWeight) + cv.OutflowDirX * cv.OutflowGustSpeedMps;
            Fraction vz = windDirZ * baseWindMps * (Fraction.One - HalfFrac * gustWeight) + cv.OutflowDirZ * cv.OutflowGustSpeedMps;
            Fraction vMag = (vx * vx + vz * vz).Sqrt();
            if (vMag > Fraction.Of(1e-6))
            {
                baseWindMps = Fraction.Max(baseWindMps, vMag);
                windDirX = vx / vMag;
                windDirZ = vz / vMag;
            }
        }

        cloudCover = cloudCover.Limit01();
        rh = rh.Limit01();
        baseWindMps = Fraction.Max(Fraction.Zero, baseWindMps);

        // 4. Smith & Barstad (2004) mesoscale orographic enhancement / lee rain shadow.
        Fraction oroMult = (mesoSlopeDhDxFrac == Fraction.Zero && mesoSlopeDhDzFrac == Fraction.Zero)
            ? Fraction.One
            : ComputeOrographicMultiplier(
                SpeedMps.Mps(baseWindMps * ComputeAltitudeWindScale(elevAslMeters)),
                windDirX, windDirZ, mesoSlopeDhDxFrac, mesoSlopeDhDzFrac);
        precipMmPerHour = Fraction.Max(Fraction.Zero, precipMmPerHour * oroMult);

        // 5. Final temperature with diurnal range, override guards, and convective downdraft cold pool.
        Fraction effectiveDtrC = clearDtrC * (Fraction.One - Fraction.Of(0.56) * cloudCover);
        Fraction computedBaseTempC = annualMeanC + synopticBiasC + HalfFrac * effectiveDtrC * diurnalNorm;
        Fraction baseTempC = _override switch
        {
            RockiesWeatherOverride.FreezingNight => Fraction.Of(-4.5) + Fraction.Of(0.8) * diurnalNorm,
            RockiesWeatherOverride.WinterSnowstorm => Fraction.Min(computedBaseTempC, Fraction.Of(-4.5) + HalfFrac * diurnalNorm),
            RockiesWeatherOverride.AlpineBlizzard => Fraction.Min(computedBaseTempC, Fraction.Of(-10.5) + HalfFrac * diurnalNorm),
            RockiesWeatherOverride.WindyRidge => Fraction.Min(computedBaseTempC, Fraction.Of(-5.0) + Fraction.Of(0.8) * diurnalNorm),
            RockiesWeatherOverride.SummerMonsoonStorm => Fraction.Max(computedBaseTempC, Fraction.Of(11.5) + HalfFrac * diurnalNorm),
            _ => computedBaseTempC,
        };
        baseTempC = baseTempC + cv.ColdPoolDeltaC;

        Fraction clearFactor = Fraction.One - Fraction.Of(0.60) * cloudCover;
        Fraction dayPhase = HalfFrac * (diurnalNorm + Fraction.One);
        Fraction lapseRateCPerKm = Fraction.Of(4.6) + Fraction.Of(3.3) * dayPhase * clearFactor + Fraction.Of(1.4) * (Fraction.One - clearFactor);

        Fraction elevDiffM = elevAslMeters.Meters() - BaseElevAslMeters.Meters();
        TempC localAirTempC = TempC.C(baseTempC - lapseRateCPerKm * elevDiffM * Fraction.Of(0.001));

        // 6. Sea-level barometric pressure & central-difference tendency.
        Fraction p1 = ModelMath.HashUnit(_seed, 951) * TwoPiFrac;
        Fraction p2 = ModelMath.HashUnit(_seed, 952) * TwoPiFrac;
        Fraction baseWaveKpa = _override == RockiesWeatherOverride.Auto
            ? Fraction.Of(0.28) * (TwoPiFrac * absDays / Fraction.Of(6.7) + p1).Sin()
              + Fraction.Of(0.16) * (TwoPiFrac * absDays / Fraction.Of(13.9) + p2).Sin()
            : Fraction.Zero;
        Fraction overrideDeltaKpa = _override switch
        {
            RockiesWeatherOverride.ClearWarm => Fraction.Of(0.65),
            RockiesWeatherOverride.WinterSnowstorm => Fraction.Of(-0.85),
            RockiesWeatherOverride.SpringUpslopeStorm => Fraction.Of(-1.05),
            RockiesWeatherOverride.AlpineBlizzard => Fraction.Of(-1.35),
            RockiesWeatherOverride.WindyRidge => Fraction.Of(-0.45),
            RockiesWeatherOverride.FreezingNight => Fraction.Of(0.55),
            _ => Fraction.Zero,
        };
        PressureKpa seaLevelPressureKpa = PressureKpa.Kpa(
            (StandardSeaLevelPressureKpa.Kpa()
             + baseWaveKpa
             + overrideDeltaKpa
             + cf.DeltaSlpKpa
             + ch.DeltaSlpKpa * ch.WeightFrac
             + cv.DeltaSlpKpa).LimitTo(Fraction.Of(94.0), Fraction.Of(106.0)));

        PressureTendencyKpaPerHour tendency = PressureTendencyKpaPerHour.Zero;
        if (computeTendency)
        {
            WorldSeconds quarterHour = WorldSeconds.Seconds(900.0);
            PressureKpa slpMinus = EvaluateSeaLevelPressureKpaAt(absDays - QuarterHourDaysFrac, xMeters, zMeters, worldTime - quarterHour);
            PressureKpa slpPlus = EvaluateSeaLevelPressureKpaAt(absDays + QuarterHourDaysFrac, xMeters, zMeters, worldTime + quarterHour);
            tendency = PressureTendencyKpaPerHour.FromDelta(slpPlus, slpMinus, TendencySpanHours);
        }

        return new AtmosphereEval(
            yearNumber: yearNumber,
            dayOfYear: doy,
            hourOfDay: hour,
            season: season,
            regime: regime,
            cloudCoverFrac: cloudCover,
            relativeHumidityFrac: rh,
            meanBaseWindMps: baseWindMps,
            windDirX: windDirX,
            windDirZ: windDirZ,
            precipRateMmPerHour: precipMmPerHour,
            graupelFrac: cv.GraupelFrac,
            orographicMultiplierFrac: oroMult,
            baseTempC: baseTempC,
            lapseRateCPerKm: lapseRateCPerKm,
            localAirTempC: localAirTempC,
            seaLevelPressureKpa: seaLevelPressureKpa,
            pressureTendencyKpaPerHour: tendency,
            frontPhase: cf.Phase,
            convectiveStage: cv.Stage,
            convectiveFlashDensityPerKm2PerHour: cv.FlashDensityPerKm2PerHour,
            positiveCgFrac: cv.PositiveCgFrac,
            outflowGustFrontSpeedMps: SpeedMps.Mps(cv.OutflowGustSpeedMps),
            coldPoolTempDeltaC: cv.ColdPoolDeltaC,
            chinookWeightFrac: ch.WeightFrac);
    }

    private void RecomputeCurrentState()
    {
        WorldTimeSeconds now = WorldTimeSeconds.Seconds(_simTimeSec);
        AtmosphereEval eval = EvaluateAtmosphereCore(
            Meter.Zero, Meter.Zero, BaseElevAslMeters, now,
            mesoSlopeDhDxFrac: Fraction.Zero, mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: true);

        int doyInt = Math.Clamp(eval.DayOfYear.FloorToInt(), 1, 365);
        int secOfDay = Math.Clamp((int)(eval.HourOfDay * Fraction.Of(SecondsPerHour)).RoundToLong(), 0, 86399);

        YearNumber = eval.YearNumber;
        _currentDayOfYear = eval.DayOfYear;
        _currentHourOfDay = HourOfDay.Hours(eval.HourOfDay);
        _dayOfYear = doyInt + secOfDay / SecondsPerDay;
        _hourOfDay = secOfDay / SecondsPerHour;
        Season = eval.Season;
        CurrentRegime = eval.Regime;

        _cloudCoverFrac = eval.CloudCoverFrac;
        _relativeHumidityFrac = eval.RelativeHumidityFrac;
        _precipRateMmPerHour = eval.PrecipRateMmPerHour;
        _baseTempC = eval.BaseTempC;
        _lapseRateCPerKm = eval.LapseRateCPerKm;
        _seaLevelPressureKpa = eval.SeaLevelPressureKpa;
        _pressureTendencyKpaPerHour = eval.PressureTendencyKpaPerHour;
        _frontPhase = eval.FrontPhase;
        _convectiveStage = eval.ConvectiveStage;
        _graupelFrac = eval.GraupelFrac;
        _convectiveFlashDensityPerKm2PerHour = eval.ConvectiveFlashDensityPerKm2PerHour;
        _positiveCgFrac = eval.PositiveCgFrac;
        _outflowGustFrontSpeedMps = eval.OutflowGustFrontSpeedMps;
        _coldPoolTempDeltaC = eval.ColdPoolTempDeltaC;
        _chinookWeightFrac = eval.ChinookWeightFrac;

        _meanWindSpeedMps = eval.MeanBaseWindMps;
        Fraction gustWind = eval.MeanBaseWindMps;
        Fraction gustDirX = eval.WindDirX;
        Fraction gustDirZ = eval.WindDirZ;
        ApplyKaimalTurbulentGustsFrac(Fraction.Of(_simTimeSec), ref gustWind, ref gustDirX, ref gustDirZ);

        _windSpeedMps = gustWind;
        _synopticWindDirX = gustDirX;
        _synopticWindDirZ = gustDirZ;

        Fraction rawAz = Fraction.Atan2(_synopticWindDirX, -_synopticWindDirZ);
        _synopticWindAzimuthRad = rawAz < Fraction.Zero ? rawAz + TwoPiFrac : rawAz;

        UpdateSolarGeometry(eval.DayOfYear, eval.HourOfDay);
        _lunarState = SampleLunarStateAt(now);
    }

    private void ComputeRegimeWindDirectionFrac(
        RockiesWeatherRegime regime,
        Fraction absDays,
        Fraction worldTimeSec,
        out Fraction dirX,
        out Fraction dirZ)
    {
        Fraction p1 = ModelMath.HashUnit(_seed, 911) * TwoPiFrac;
        Fraction p2 = ModelMath.HashUnit(_seed, 912) * TwoPiFrac;
        Fraction driftDeg = (Fraction.Of(25.0) * (
            Fraction.Of(0.65) * (TwoPiFrac * absDays / Fraction.Of(6.2) + p1).Sin()
          + Fraction.Of(0.35) * (TwoPiFrac * absDays / Fraction.Of(13.7) + p2).Sin()))
            .LimitTo(Fraction.Of(-25.0), Fraction.Of(25.0));

        Fraction towardAzDeg;
        if (regime == RockiesWeatherRegime.SpringUpslopeStorm)
        {
            // Front Range easterly / ENE upslope blowing from East (+X) toward West (-X).
            towardAzDeg = Fraction.Of(252.0) + Fraction.Of(0.6) * driftDeg;
        }
        else if (regime == RockiesWeatherRegime.ChinookWindstorm)
        {
            // Strong westerly Front Range downslope blowing from ~280 deg toward ~100 deg (+E).
            towardAzDeg = Fraction.Of(100.0) + Fraction.Of(0.25) * driftDeg;
        }
        else if (regime == RockiesWeatherRegime.SummerMonsoonStorm)
        {
            // Gusty convective outflow shifting continuously with storm phase.
            long absDayIdx = absDays.FloorToLong();
            int outflowSalt = unchecked((int)(absDayIdx * 17L) ^ (int)((absDayIdx >> 32) * 16777619L) + 913);
            Fraction baseOutflowDeg = ModelMath.HashUnit(_seed, outflowSalt) * Fraction.Of(360.0);
            Fraction swingPhase = ModelMath.HashUnit(_seed, 914) * TwoPiFrac;
            towardAzDeg = baseOutflowDeg + Fraction.Of(65.0) * (worldTimeSec / Fraction.Of(720.0) + swingPhase).Sin();
        }
        else
        {
            // Prevailing Rockies Westerly / WNW blowing from West (-X) toward East (+X, ~ESE).
            towardAzDeg = Fraction.Of(104.0) + driftDeg;
        }

        Fraction azRad = towardAzDeg * DegToRadFrac;
        dirX = azRad.Sin();
        dirZ = -azRad.Cos();
    }

    private void ApplyKaimalTurbulentGustsFrac(
        Fraction simTimeSec,
        ref Fraction windSpeedMps,
        ref Fraction dirX,
        ref Fraction dirZ)
    {
        Fraction meanWindMps = Fraction.Max(Fraction.Zero, windSpeedMps);
        Fraction moderateRamp = SmoothStepFrac(Fraction.Of(3.0), Fraction.Of(9.0), meanWindMps);
        Fraction severeRamp = SmoothStepFrac(Fraction.Of(9.0), Fraction.Of(12.5), meanWindMps);
        Fraction gustAmpFrac = LerpFrac(
            LerpFrac(Fraction.Of(ClearHighGustAmpFrac), Fraction.Of(StormGustAmpFrac), moderateRamp),
            Fraction.Of(SevereGustAmpFrac),
            severeRamp);
        Fraction veerDeg = LerpFrac(
            LerpFrac(Fraction.Of(ClearHighVeerDeg), Fraction.Of(StormVeerDeg), moderateRamp),
            Fraction.Of(SevereVeerDeg),
            severeRamp);

        Fraction p1 = ModelMath.HashUnit(_seed, 921) * TwoPiFrac;
        Fraction p2 = ModelMath.HashUnit(_seed, 922) * TwoPiFrac;
        Fraction p3 = ModelMath.HashUnit(_seed, 923) * TwoPiFrac;
        Fraction p4 = ModelMath.HashUnit(_seed, 924) * TwoPiFrac;

        Fraction speedWave = Fraction.Of(0.14) * (TwoPiFrac * simTimeSec / Fraction.Of(GustPeriod1Sec) + p1).Sin()
                           + Fraction.Of(0.24) * (TwoPiFrac * simTimeSec / Fraction.Of(GustPeriod2Sec) + p2).Sin()
                           + Fraction.Of(0.32) * (TwoPiFrac * simTimeSec / Fraction.Of(GustPeriod3Sec) + p3).Sin()
                           + Fraction.Of(0.30) * (TwoPiFrac * simTimeSec / Fraction.Of(GustPeriod4Sec) + p4).Sin();
        Fraction gustFactor = Fraction.Max(Fraction.Zero, Fraction.One + gustAmpFrac * Fraction.Of(GustWaveEnvelopeGain) * speedWave);
        windSpeedMps = meanWindMps * gustFactor;

        Fraction v1 = ModelMath.HashUnit(_seed, 931) * TwoPiFrac;
        Fraction v2 = ModelMath.HashUnit(_seed, 932) * TwoPiFrac;
        Fraction v3 = ModelMath.HashUnit(_seed, 933) * TwoPiFrac;
        Fraction v4 = ModelMath.HashUnit(_seed, 934) * TwoPiFrac;

        Fraction veerWave = Fraction.Of(0.16) * (TwoPiFrac * simTimeSec / Fraction.Of(GustPeriod1Sec) + v1).Sin()
                          + Fraction.Of(0.26) * (TwoPiFrac * simTimeSec / Fraction.Of(GustPeriod2Sec) + v2).Sin()
                          + Fraction.Of(0.30) * (TwoPiFrac * simTimeSec / Fraction.Of(GustPeriod3Sec) + v3).Sin()
                          + Fraction.Of(0.28) * (TwoPiFrac * simTimeSec / Fraction.Of(GustPeriod4Sec) + v4).Sin();
        Fraction veerRad = veerDeg * Fraction.Of(GustWaveEnvelopeGain) * veerWave * DegToRadFrac;
        Fraction cosV = veerRad.Cos();
        Fraction sinV = veerRad.Sin();
        Fraction rotX = dirX * cosV - dirZ * sinV;
        Fraction rotZ = dirX * sinV + dirZ * cosV;
        dirX = rotX;
        dirZ = rotZ;
    }

    private void UpdateSolarGeometry(Fraction doy, Fraction hour)
    {
        Fraction latRad = Fraction.Of(LatitudeDeg) * DegToRadFrac;
        Fraction declDeg = Fraction.Of(23.44) * (TwoPiFrac * (Fraction.Of(284.0) + doy) / Fraction.Of(DaysPerYear)).Sin();
        Fraction declRad = declDeg * DegToRadFrac;
        Fraction hourAngleRad = (hour - Fraction.Of(12.0)) * Fraction.Of(15.0) * DegToRadFrac;

        Fraction sinLat = latRad.Sin();
        Fraction cosLat = latRad.Cos();
        Fraction sinDec = declRad.Sin();
        Fraction cosDec = declRad.Cos();
        Fraction sinHa = hourAngleRad.Sin();
        Fraction cosHa = hourAngleRad.Cos();

        // +X = East, +Y = Up, +Z = South.
        Fraction x = -cosDec * sinHa;
        Fraction y = sinLat * sinDec + cosLat * cosDec * cosHa;
        Fraction z = sinLat * cosDec * cosHa - cosLat * sinDec;

        Fraction invLen = Fraction.One / (x * x + y * y + z * z).Sqrt();
        _sunDirX = x * invLen;
        _sunDirY = y * invLen;
        _sunDirZ = z * invLen;

        _eccentricityFactor = Fraction.One + Fraction.Of(0.033) * (TwoPiFrac * doy / Fraction.Of(DaysPerYear)).Cos();
        PressureKpa baseStationP = ComputeStationPressureKpa(_seaLevelPressureKpa, BaseElevAslMeters, TempC.C(_baseTempC));
        _clearSkyDirectWPerM2 = _sunDirY > Fraction.Zero
            ? ComputeClearSkyDirectFrac(baseStationP, _sunDirY, _eccentricityFactor)
            : Fraction.Zero;
    }

    private static Fraction ComputeClearSkyDirectFrac(
        PressureKpa stationPressureKpa,
        Fraction sinSolarAltitude,
        Fraction eccentricityFactor)
    {
        if (sinSolarAltitude <= Fraction.Zero)
            return Fraction.Zero;

        Fraction pressureRatio = (stationPressureKpa.Kpa() / StandardSeaLevelPressureKpa.Kpa())
            .LimitTo(Fraction.Of(0.20), Fraction.Of(1.15));
        Fraction airMassExp = pressureRatio / Fraction.Max(Fraction.Of(0.08), sinSolarAltitude);
        return Fraction.Of(SolarConstantWPerM2) * eccentricityFactor * Fraction.Of(0.75).Pow(airMassExp);
    }

    private MonsoonEvent GetSummerMonsoonEvent(long absDayIdx)
    {
        int saltBase = unchecked((int)(absDayIdx * 13L) ^ (int)((absDayIdx >> 32) * 16777619L));
        double r0 = HashUnit(_seed, unchecked(saltBase + 701));
        if (r0 >= 0.28)
            return default;

        double r1 = HashUnit(_seed, unchecked(saltBase + 702));
        double r2 = HashUnit(_seed, unchecked(saltBase + 703));
        double r3 = HashUnit(_seed, unchecked(saltBase + 704));
        double r4 = HashUnit(_seed, unchecked(saltBase + 705));

        float durationHours = (float)(0.55 + 0.95 * r2); // 33 to 90 min
        float startHour = (float)(13.0 + (18.0 - durationHours - 13.0) * r1);
        float peakMmPerHour = (float)(15.0 + 25.0 * (r3 * r3)); // 15 to 40 mm/h
        float peakWindMps = (float)(10.0 + 6.0 * r4);

        return new MonsoonEvent(true, startHour, durationHours, peakMmPerHour, peakWindMps);
    }

    private double HashSlotUnit(long slotIdx, int channel)
    {
        int salt = unchecked((int)(slotIdx * 5L + channel) ^ (int)((slotIdx >> 32) * 16777619L));
        return HashUnit(_seed, salt);
    }

    private static RockiesSeason GetSlotSeason(long slotIdx)
    {
        double slotMidDays = (slotIdx * SlotDurationSec + 0.5 * SlotDurationSec) / SecondsPerDay;
        double wrappedDays = ((slotMidDays % DaysPerYear) + DaysPerYear) % DaysPerYear;
        return GetSeasonForDayOfYear(wrappedDays + 1.0);
    }

    /// <summary>
    /// Stateless, exact-coalescing signed-slot Markov evaluation (Propp-Wilson CFTP over the
    /// 4 synoptic regimes) with zero clamping at slot 0 and exact C0 continuity across every
    /// boundary (including -1 -&gt; 0 -&gt; +1).
    /// </summary>
    private RockiesWeatherRegime ComputeStationaryRegime(long targetSlot)
    {
        int window = 8;
        while (window <= 64)
        {
            long start = targetSlot - window;
            RockiesWeatherRegime s0 = RockiesWeatherRegime.ClearHigh;
            RockiesWeatherRegime s1 = RockiesWeatherRegime.PartlyCloudy;
            RockiesWeatherRegime s2 = RockiesWeatherRegime.WinterSnowstorm;
            RockiesWeatherRegime s3 = RockiesWeatherRegime.SpringUpslopeStorm;

            for (long s = start; s <= targetSlot; s++)
            {
                RockiesSeason season = GetSlotSeason(s);
                double r0 = HashSlotUnit(s, 0);
                s0 = PickRegime(season, s0, r0);
                s1 = PickRegime(season, s1, r0);
                s2 = PickRegime(season, s2, r0);
                s3 = PickRegime(season, s3, r0);
            }

            if (s0 == s1 && s1 == s2 && s2 == s3)
                return s0;

            window *= 2;
        }

        RockiesWeatherRegime fallback = RockiesWeatherRegime.ClearHigh;
        for (long s = targetSlot - 64; s <= targetSlot; s++)
            fallback = PickRegime(GetSlotSeason(s), fallback, HashSlotUnit(s, 0));
        return fallback;
    }

    private void ComputeSlotPair(long slotIdx, out RegimeSlot prev, out RegimeSlot cur)
    {
        RockiesWeatherRegime prevRegime = ComputeStationaryRegime(slotIdx - 1);
        prev = BuildRegimeSlot(slotIdx - 1, prevRegime);

        RockiesSeason curSeason = GetSlotSeason(slotIdx);
        double r0 = HashSlotUnit(slotIdx, 0);
        RockiesWeatherRegime curRegime = PickRegime(curSeason, prevRegime, r0);
        cur = BuildRegimeSlot(slotIdx, curRegime);
    }

    private RegimeSlot BuildRegimeSlot(long slotIdx, RockiesWeatherRegime regime)
    {
        double r1 = HashSlotUnit(slotIdx, 1);
        double r2 = HashSlotUnit(slotIdx, 2);
        double r3 = HashSlotUnit(slotIdx, 3);
        double r4 = HashSlotUnit(slotIdx, 4);

        double slotMidDays = (slotIdx * SlotDurationSec + 0.5 * SlotDurationSec) / SecondsPerDay;
        RockiesSeason slotSeason = GetSlotSeason(slotIdx);

        // Emergent continuous synoptic wind driven by an independent multi-day pressure-gradient wave
        // plus mesoscale slot variability [D], decoupled from precipitation regime so snowfalls span
        // windless calm powder (0.0-2.5 m/s), breezy snow (4-9 m/s), and emergent blizzards (14-21.5 m/s).
        double pressureGrad = SampleSynopticPressureGradientFrac(slotMidDays);
        double windExposure = Math.Clamp(0.65 * pressureGrad + 0.35 * r3, 0.0, 1.0);
        double activeExposure = Math.Clamp((windExposure - 0.14) / 0.86, 0.0, 1.0); // [D] calm deadband reaching 0 m/s
        bool strongJetSeason = slotSeason == RockiesSeason.Winter || slotSeason == RockiesSeason.Spring;
        double emergentWindMps = strongJetSeason
            ? 6.5 * activeExposure + 15.0 * Math.Pow(activeExposure, 2.3)
            : 5.0 * activeExposure + 9.0 * Math.Pow(activeExposure, 2.3);

        return regime switch
        {
            RockiesWeatherRegime.ClearHigh => new RegimeSlot(
                RockiesWeatherRegime.ClearHigh,
                cloudFrac: (float)(0.04 + 0.12 * r1),
                rhFrac: (float)(slotSeason == RockiesSeason.Summer ? 0.34 + 0.16 * r2 : 0.40 + 0.16 * r2),
                windMps: (float)emergentWindMps,
                peakPrecipMmPerHour: 0.0f,
                tempBiasC: (float)(-0.3 + 0.9 * r4),
                phaseOffsetRad: (float)(r2 * Math.PI * 2.0)),

            RockiesWeatherRegime.PartlyCloudy => new RegimeSlot(
                RockiesWeatherRegime.PartlyCloudy,
                cloudFrac: (float)(0.34 + 0.26 * r1),
                rhFrac: (float)(0.50 + 0.18 * r2),
                windMps: (float)emergentWindMps,
                peakPrecipMmPerHour: (float)(slotSeason == RockiesSeason.Autumn ? 0.25 * r4 : 0.45 * r4),
                tempBiasC: (float)(-0.4 + 0.8 * r4),
                phaseOffsetRad: (float)(r2 * Math.PI * 2.0)),

            RockiesWeatherRegime.WinterSnowstorm => new RegimeSlot(
                RockiesWeatherRegime.WinterSnowstorm,
                cloudFrac: (float)(0.86 + 0.12 * r1),
                rhFrac: (float)(0.84 + 0.12 * r2),
                windMps: (float)emergentWindMps,
                peakPrecipMmPerHour: (float)(1.6 + 3.4 * r4), // 1.6 - 5.0 mm/h SWE [D]
                tempBiasC: (float)(-2.8 + 1.2 * r1),
                phaseOffsetRad: (float)(r2 * Math.PI * 2.0)),

            _ => new RegimeSlot( // SpringUpslopeStorm
                RockiesWeatherRegime.SpringUpslopeStorm,
                cloudFrac: (float)(0.85 + 0.13 * r1),
                rhFrac: (float)(0.85 + 0.12 * r2),
                windMps: (float)emergentWindMps,
                peakPrecipMmPerHour: (float)(4.5 + 7.5 * r4), // ramps 2.0 - 12.0 mm/h
                tempBiasC: (float)(-2.6 + 1.0 * r1),
                phaseOffsetRad: (float)(r2 * Math.PI * 2.0))
        };
    }

    private double SampleSynopticPressureGradientFrac(double absDays)
    {
        double twoPi = Math.PI * 2.0;
        double p1 = HashUnit(_seed, 941) * twoPi;
        double p2 = HashUnit(_seed, 942) * twoPi;
        double p3 = HashUnit(_seed, 943) * twoPi;
        double wave = 0.45 * Math.Sin(twoPi * absDays / 2.7 + p1)
                    + 0.35 * Math.Sin(twoPi * absDays / 6.1 + p2)
                    + 0.20 * Math.Sin(twoPi * absDays / 13.4 + p3);
        return Math.Clamp(0.5 + 0.72 * wave, 0.0, 1.0);
    }

    private static RockiesWeatherRegime PickRegime(
        RockiesSeason season,
        RockiesWeatherRegime prev,
        double r0)
    {
        return season switch
        {
            RockiesSeason.Winter => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < 0.75 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < 0.51 ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < 0.93 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.WinterSnowstorm),
                RockiesWeatherRegime.WinterSnowstorm => r0 < 0.55 ? RockiesWeatherRegime.WinterSnowstorm
                                                     : (r0 < 0.88 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh),
                _ => r0 < 0.50 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh
            },

            RockiesSeason.Spring => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < 0.77 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < 0.55 ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < 0.955 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.SpringUpslopeStorm),
                RockiesWeatherRegime.SpringUpslopeStorm => r0 < 0.65 ? RockiesWeatherRegime.SpringUpslopeStorm
                                                        : (r0 < 0.90 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh),
                _ => r0 < 0.55 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh
            },

            RockiesSeason.Summer => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < 0.74 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                _ => r0 < 0.58 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy
            },

            _ => prev switch // Autumn: predominantly clear, cool, dry transition
            {
                RockiesWeatherRegime.ClearHigh => r0 < 0.82 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < 0.68 ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < 0.985 ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.WinterSnowstorm),
                RockiesWeatherRegime.WinterSnowstorm => r0 < 0.30 ? RockiesWeatherRegime.WinterSnowstorm : RockiesWeatherRegime.PartlyCloudy,
                _ => r0 < 0.65 ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy
            }
        };
    }

    private static double ComputeSlotPrecipMmPerHour(RegimeSlot slot, double inSlotSec)
    {
        if (slot.Regime == RockiesWeatherRegime.ClearHigh)
            return 0.0;

        double u = Math.Clamp(inSlotSec / SlotDurationSec, 0.0, 1.0);
        if (slot.Regime == RockiesWeatherRegime.PartlyCloudy)
        {
            double pulse = Math.Max(0.0, Math.Sin(u * Math.PI * 2.0 + slot.PhaseOffsetRad));
            return slot.PeakPrecipMmPerHour * pulse;
        }

        if (slot.Regime == RockiesWeatherRegime.WinterSnowstorm)
        {
            double wave = 0.65 + 0.35 * Math.Sin(u * Math.PI * 2.0 + slot.PhaseOffsetRad);
            double rate = 1.5 + (slot.PeakPrecipMmPerHour - 1.5) * wave;
            return Math.Clamp(rate, 1.5, 5.0);
        }

        // SpringUpslopeStorm: 2.0 - 12.0 mm/h.
        double envelope = Math.Sin(u * Math.PI);
        double squall = 0.5 + 0.5 * Math.Sin(u * Math.PI * 3.0 + slot.PhaseOffsetRad);
        double upslopeRate = 2.0 + (slot.PeakPrecipMmPerHour - 2.0) * (0.65 * envelope + 0.35 * squall);
        return Math.Clamp(upslopeRate, 2.0, 12.0);
    }

    private static RockiesSeason GetSeasonForDayOfYear(double dayOfYear)
    {
        int doy = Math.Clamp((int)Math.Floor(dayOfYear), 1, 365);
        if (doy <= 90 || doy >= 305)
            return RockiesSeason.Winter; // Nov-Mar
        if (doy <= 181)
            return RockiesSeason.Spring; // Apr-Jun
        if (doy <= 243)
            return RockiesSeason.Summer; // Jul-Aug
        return RockiesSeason.Autumn; // Sep-Oct
    }

    private static double ComputeDiurnalWave(double hour)
    {
        double h = ((hour % 24.0) + 24.0) % 24.0;
        if (h >= 5.0 && h <= 15.0)
        {
            double u = (h - 5.0) / 10.0;
            return -Math.Cos(Math.PI * u);
        }

        double elapsed = h > 15.0 ? h - 15.0 : h + 9.0;
        double uCool = elapsed / 14.0;
        return Math.Cos(Math.PI * uCool);
    }

    private static double HashUnit(int seed, int salt) => ModelMath.HashUnit(seed, salt).ToDisplayDouble();

    private static double SmoothStep(double e0, double e1, double x)
    {
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static Fraction SmoothStepFrac(Fraction e0, Fraction e1, Fraction x)
    {
        Fraction u = ((x - e0) / (e1 - e0)).Limit01();
        return u * u * (Fraction.Of(3.0) - Fraction.Of(2.0) * u);
    }

    private static Fraction LerpFrac(Fraction a, Fraction b, Fraction t) => a + (b - a) * t;

    private static RockiesSeason GetSeasonForDayOfYear(Fraction dayOfYear)
    {
        int doy = Math.Clamp(dayOfYear.FloorToInt(), 1, 365);
        if (doy <= 90 || doy >= 305)
            return RockiesSeason.Winter;
        if (doy <= 181)
            return RockiesSeason.Spring;
        if (doy <= 243)
            return RockiesSeason.Summer;
        return RockiesSeason.Autumn;
    }

    private static Fraction ComputeSlotPrecipMmPerHourFrac(RegimeSlot slot, Fraction inSlotSec)
    {
        if (slot.Regime == RockiesWeatherRegime.ClearHigh)
            return Fraction.Zero;

        Fraction u = (inSlotSec / Fraction.Of(SlotDurationSec)).Limit01();
        Fraction phase = Fraction.Of(slot.PhaseOffsetRad);
        Fraction peak = Fraction.Of(slot.PeakPrecipMmPerHour);
        Fraction twoPi = Fraction.Of(Math.PI * 2.0);

        if (slot.Regime == RockiesWeatherRegime.PartlyCloudy)
        {
            Fraction pulse = Fraction.Max(Fraction.Zero, (u * twoPi + phase).Sin());
            return peak * pulse;
        }

        if (slot.Regime == RockiesWeatherRegime.WinterSnowstorm)
        {
            Fraction wave = Fraction.Of(0.65) + Fraction.Of(0.35) * (u * twoPi + phase).Sin();
            Fraction rate = Fraction.Of(1.5) + (peak - Fraction.Of(1.5)) * wave;
            return rate.LimitTo(Fraction.Of(1.5), Fraction.Of(5.0));
        }

        Fraction envelope = (u * Fraction.Pi).Sin();
        Fraction squall = Fraction.Of(0.5) + Fraction.Of(0.5) * (u * Fraction.Of(Math.PI * 3.0) + phase).Sin();
        Fraction upslopeRate = Fraction.Of(2.0) + (peak - Fraction.Of(2.0)) * (Fraction.Of(0.65) * envelope + Fraction.Of(0.35) * squall);
        return upslopeRate.LimitTo(Fraction.Of(2.0), Fraction.Of(12.0));
    }

    private static Fraction ComputeDiurnalWaveFrac(Fraction hour)
    {
        Fraction h = hour - (hour / Fraction.Of(24.0)).Floor() * Fraction.Of(24.0);
        if (h >= Fraction.Of(5.0) && h <= Fraction.Of(15.0))
        {
            Fraction u = (h - Fraction.Of(5.0)) / Fraction.Of(10.0);
            return -(Fraction.Pi * u).Cos();
        }

        Fraction elapsed = h > Fraction.Of(15.0) ? h - Fraction.Of(15.0) : h + Fraction.Of(9.0);
        Fraction uCool = elapsed / Fraction.Of(14.0);
        return (Fraction.Pi * uCool).Cos();
    }

    private static Fraction ComputeSlopeSolarFrac(
        Fraction doy,
        Fraction hour,
        PressureKpa stationPressureKpa,
        Fraction cloudCover,
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ)
    {
        Fraction latRad = Fraction.Of(LatitudeDeg) * DegToRadFrac;
        Fraction declDeg = Fraction.Of(23.44) * (TwoPiFrac * (Fraction.Of(284.0) + doy) / Fraction.Of(DaysPerYear)).Sin();
        Fraction declRad = declDeg * DegToRadFrac;
        Fraction hourAngleRad = (hour - Fraction.Of(12.0)) * Fraction.Of(15.0) * DegToRadFrac;

        Fraction sinLat = latRad.Sin();
        Fraction cosLat = latRad.Cos();
        Fraction sinDec = declRad.Sin();
        Fraction cosDec = declRad.Cos();
        Fraction sinHa = hourAngleRad.Sin();
        Fraction cosHa = hourAngleRad.Cos();

        Fraction sx = -cosDec * sinHa;
        Fraction sy = sinLat * sinDec + cosLat * cosDec * cosHa;
        Fraction sz = sinLat * cosDec * cosHa - cosLat * sinDec;

        Fraction sunInvLen = Fraction.One / (sx * sx + sy * sy + sz * sz).Sqrt();
        Fraction sunX = sx * sunInvLen;
        Fraction sunY = sy * sunInvLen;
        Fraction sunZ = sz * sunInvLen;

        if (sunY <= Fraction.Zero)
            return Fraction.Zero;

        Fraction nx = normalX;
        Fraction ny = normalY;
        Fraction nz = normalZ;
        Fraction lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= Fraction.Of(1e-12))
            return Fraction.Zero;

        if ((lenSq - Fraction.One).Abs() > Fraction.Of(1e-4))
        {
            Fraction invLen = Fraction.One / lenSq.Sqrt();
            nx = nx * invLen;
            ny = ny * invLen;
            nz = nz * invLen;
        }

        Fraction ecc = Fraction.One + Fraction.Of(0.033) * (TwoPiFrac * doy / Fraction.Of(DaysPerYear)).Cos();
        Fraction clearDirect = ComputeClearSkyDirectFrac(stationPressureKpa, sunY, ecc);

        Fraction cloud = cloudCover.Limit01();
        Fraction cloudTrans = Fraction.One - Fraction.Of(0.74) * cloud.Pow(Fraction.Of(1.5));
        Fraction directNormal = clearDirect * cloudTrans;
        Fraction cosInc = Fraction.Max(Fraction.Zero, nx * sunX + ny * sunY + nz * sunZ);

        Fraction clearHorizontal = clearDirect * sunY;
        Fraction diffuseHorizontal = clearHorizontal * (Fraction.Of(0.14) * (Fraction.One - Fraction.Of(0.35) * cloud) + Fraction.Of(0.22) * cloud * cloudTrans);
        Fraction skyViewFrac = HalfFrac * (Fraction.One + ny.LimitTo(Fraction.Of(-1.0), Fraction.One));

        return directNormal * cosInc + diffuseHorizontal * skyViewFrac;
    }

    private static double BandElevMeters(int bandIndex)
        => SnowLutMinElevM + bandIndex * ((SnowLutMaxElevM - SnowLutMinElevM) / (SnowLutElevBands - 1));

    private static void GetChannelBasis(
        int channel,
        out double nx,
        out double ny,
        out double nz,
        out double directTrans,
        out double diffuseTrans,
        out double windMult,
        out double snowThroughfallMult)
    {
        switch (channel)
        {
            case 1: // OpenSouth (25 deg south-facing, +Z = South)
                nx = 0.0;
                ny = Cos25;
                nz = Sin25;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
            case 2: // OpenNorth (25 deg north-facing, -Z = North)
                nx = 0.0;
                ny = Cos25;
                nz = -Sin25;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
            case 3: // OpenEast (25 deg east-facing, +X = East, morning sun)
                nx = Sin25;
                ny = Cos25;
                nz = 0.0;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
            case 4: // OpenWest (25 deg west-facing, -X = West, warm afternoon sun)
                nx = -Sin25;
                ny = Cos25;
                nz = 0.0;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
            case 5: // CanopyShaded (flat under dense subalpine conifer canopy)
                nx = 0.0;
                ny = 1.0;
                nz = 0.0;
                directTrans = CanopySolarTransmittanceFrac;
                diffuseTrans = CanopyDiffuseSkyViewFrac;
                windMult = CanopyWindAttenuationFrac;
                snowThroughfallMult = CanopySnowInterceptionPassFrac;
                break;
            default: // 0: OpenFlat
                nx = 0.0;
                ny = 1.0;
                nz = 0.0;
                directTrans = 1.0;
                diffuseTrans = 1.0;
                windMult = 1.0;
                snowThroughfallMult = 1.0;
                break;
        }
    }

    private double EvalBandSweMeters(
        int band,
        double slopeTilt,
        double wS,
        double wN,
        double wE,
        double wW,
        double wSum,
        double shade)
    {
        double sweFlat = _snowLutSweMeters[band, 0];
        double sweOpen;
        if (slopeTilt > 1e-6 && wSum > 1e-6)
        {
            double sweSlope = (wS * _snowLutSweMeters[band, 1]
                             + wN * _snowLutSweMeters[band, 2]
                             + wE * _snowLutSweMeters[band, 3]
                             + wW * _snowLutSweMeters[band, 4]) / wSum;
            sweOpen = Lerp(sweFlat, sweSlope, slopeTilt);
        }
        else
        {
            sweOpen = sweFlat;
        }

        return Lerp(sweOpen, _snowLutSweMeters[band, 5], shade);
    }

    private void SeedSnowpackLut()
    {
        double doy = _dayOfYear;
        for (int b = 0; b < SnowLutElevBands; b++)
        {
            double elevM = BandElevMeters(b);
            double elevFrac = Math.Clamp((elevM - SnowLutMinElevM) / (SnowLutMaxElevM - SnowLutMinElevM), 0.0, 1.0);

            // True 1:1 Rockies ASL 2,600-4,400 m: Niwot SNOTEL #663 (3,021 m) ~370 mm peak SWE; D1 (3,739 m) ~585 mm; 14ers ~780 mm.
            double peakSweM = 0.22 + 0.56 * Math.Pow(elevFrac, 0.92);
            double peakDoy = 88.0 + 54.0 * elevFrac;
            double startAccumDoy = 310.0 - 30.0 * elevFrac;
            double meltOutDoy = 142.0 + 84.0 * elevFrac;

            double flatSweM;
            double meltProgress;
            if (doy >= startAccumDoy || doy <= peakDoy)
            {
                double accumSpan = (peakDoy + DaysPerYear) - startAccumDoy;
                double daysIn = doy >= startAccumDoy ? doy - startAccumDoy : doy + DaysPerYear - startAccumDoy;
                double u = Math.Clamp(daysIn / accumSpan, 0.0, 1.0);
                flatSweM = peakSweM * Math.Pow(u, 1.15);
                meltProgress = SmoothStep(peakDoy - 14.0, peakDoy, doy) * 0.25;
            }
            else if (doy < meltOutDoy)
            {
                double u = Math.Clamp((doy - peakDoy) / Math.Max(1.0, meltOutDoy - peakDoy), 0.0, 1.0);
                flatSweM = peakSweM * (1.0 - SmoothStep(0.0, 1.0, u));
                meltProgress = 0.25 + 0.75 * SmoothStep(0.0, 0.45, u);
            }
            else if (elevFrac > 0.65 && doy >= 268.0 && doy < startAccumDoy)
            {
                // Trace early-autumn high-alpine ridge dustings above ~3,770 m.
                flatSweM = 0.025 * ((elevFrac - 0.65) / 0.35) * SmoothStep(268.0, startAccumDoy, doy);
                meltProgress = 0.0;
            }
            else
            {
                flatSweM = 0.0;
                meltProgress = 1.0;
            }

            // Channel 0..5 modifiers blend smoothly from winter accumulation (canopy interception)
            // to spring/summer differential melt (south/west bare first, north/shade persist).
            _snowLutSweMeters[b, 0] = flatSweM;
            _snowLutSweMeters[b, 1] = flatSweM * Lerp(0.94, 0.72, meltProgress);
            _snowLutSweMeters[b, 2] = flatSweM * Lerp(1.06, 1.24, meltProgress);
            _snowLutSweMeters[b, 3] = flatSweM * Lerp(1.00, 0.96, meltProgress);
            _snowLutSweMeters[b, 4] = flatSweM * Lerp(0.98, 0.82, meltProgress);
            _snowLutSweMeters[b, 5] = flatSweM * Lerp(0.85, 1.08, meltProgress);

            // Preserve lingering high-alpine north-chute snow into mid-summer above ~3,640 m.
            if (elevFrac > 0.58 && doy >= meltOutDoy && doy <= 228.0)
            {
                double chuteFade = 1.0 - SmoothStep(meltOutDoy, 228.0, doy);
                double chuteBase = 0.095 * ((elevFrac - 0.58) / 0.42) * chuteFade;
                _snowLutSweMeters[b, 2] = Math.Max(_snowLutSweMeters[b, 2], chuteBase);
                _snowLutSweMeters[b, 5] = Math.Max(_snowLutSweMeters[b, 5], chuteBase * 0.45);
            }
        }
    }

    private void SeedRoutedRunoffFromCurrentState()
    {
        Fraction rh = _relativeHumidityFrac.Limit01();
        Fraction precipMmH = _precipRateMmPerHour;
        Fraction offsetC = Fraction.Of(_lastTempOffsetC);

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            Meter bandElev = Meter.Create(BandElevMeters(b));
            Fraction airTempC = _baseTempC - _lapseRateCPerKm * (bandElev.Meters() - BaseElevAslMeters.Meters()) * Fraction.Of(0.001) + offsetC;
            Fraction rainFrac = ComputeRainFrac(TempC.C(airTempC), rh);
            Fraction bandMeltMmH = Fraction.Zero;

            for (int c = 0; c < SnowLutChannels; c++)
            {
                double swe = _snowLutSweMeters[b, c];
                if (airTempC > Fraction.Zero && swe > 1e-6)
                {
                    GetChannelBasis(c, out double nx, out double ny, out double nz, out double directT, out double diffT, out _, out _);
                    Fraction iSlope = SampleSlopeSolarFrac(
                        Fraction.Of(nx), Fraction.Of(ny), Fraction.Of(nz), bandElev,
                        Fraction.Of(directT), Fraction.Of(diffT));
                    Fraction potMeltMmH = (Fraction.Of(DdfMmPerDayC) + Fraction.Of(ASnowMeltMmPerDayCWPerM2) * iSlope)
                        * airTempC / Fraction.Of(24.0);
                    bandMeltMmH = bandMeltMmH + potMeltMmH * Fraction.Of(ChannelWeights[c]);
                }
            }

            _routedMeltMmPerHour[b] = bandMeltMmH.ToDisplayDouble();
            Fraction nonGraupel = Fraction.One - _graupelFrac.Limit01();
            _routedRainMmPerHour[b] = (precipMmH * nonGraupel * rainFrac).ToDisplayDouble();
        }
    }

    private bool StepSnowpackAndRunoff(double stepDt, double tempOffsetC)
    {
        Fraction mmPerHourToMps = Fraction.Of(0.001 / SecondsPerHour);
        Fraction mmPerDayToMps = Fraction.Of(0.001 / SecondsPerDay);
        Fraction stepDtFrac = Fraction.Of(stepDt);
        Fraction offsetCFrac = Fraction.Of(tempOffsetC);

        Fraction rh = _relativeHumidityFrac.Limit01();
        Fraction windMps = Fraction.Max(Fraction.Zero, _meanWindSpeedMps);
        Fraction precipMmH = _precipRateMmPerHour;
        Fraction nonGraupel = Fraction.One - _graupelFrac.Limit01();
        double routeAlpha = 1.0 - Math.Exp(-stepDt / RoutingLagSec);
        bool anySnowChanged = false;

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            Meter bandElev = Meter.Create(BandElevMeters(b));
            Fraction airTempC = _baseTempC - _lapseRateCPerKm * (bandElev.Meters() - BaseElevAslMeters.Meters()) * Fraction.Of(0.001) + offsetCFrac;
            Fraction rainFrac = ComputeRainFrac(TempC.C(airTempC), rh);
            Fraction rainMmH = precipMmH * nonGraupel * rainFrac;
            Fraction snowRateMmH = precipMmH - rainMmH;
            Fraction snowFallBaseM = snowRateMmH * mmPerHourToMps * stepDtFrac;

            Fraction clampedTetensTempC = Fraction.Max(Fraction.Of(-200.0), airTempC);
            Fraction esWaterKpa = Fraction.Of(0.6108) * (Fraction.Of(17.27) * clampedTetensTempC / (clampedTetensTempC + Fraction.Of(237.3))).Exp();
            Fraction esIceKpa = clampedTetensTempC <= Fraction.Zero
                ? Fraction.Of(0.6108) * (Fraction.Of(21.875) * clampedTetensTempC / (clampedTetensTempC + Fraction.Of(265.5))).Exp()
                : esWaterKpa;
            Fraction vpdIceKpa = Fraction.Max(Fraction.Zero, esIceKpa - rh * esWaterKpa);

            Fraction actualMeltMWeighted = Fraction.Zero;
            Fraction bandWindScale = ComputeAltitudeWindScale(bandElev);

            for (int c = 0; c < SnowLutChannels; c++)
            {
                Fraction sweOld = Fraction.Of(_snowLutSweMeters[b, c]);
                if (sweOld <= Fraction.Zero && snowFallBaseM <= Fraction.Zero)
                    continue;

                GetChannelBasis(
                    c,
                    out double nx,
                    out double ny,
                    out double nz,
                    out double directTrans,
                    out double diffuseTrans,
                    out double windMult,
                    out double snowThroughfallMult);

                Fraction swe = sweOld + snowFallBaseM * Fraction.Of(snowThroughfallMult);
                Fraction meltedM = Fraction.Zero;

                if (airTempC > Fraction.Zero && swe > Fraction.Zero)
                {
                    Fraction iSlope = SampleSlopeSolarFrac(
                        Fraction.Of(nx), Fraction.Of(ny), Fraction.Of(nz), bandElev,
                        Fraction.Of(directTrans), Fraction.Of(diffuseTrans));
                    Fraction meltRateMps = (Fraction.Of(DdfMmPerDayC) + Fraction.Of(ASnowMeltMmPerDayCWPerM2) * iSlope)
                        * airTempC / Fraction.Of(1000.0 * SecondsPerDay);
                    meltedM = Fraction.Min(swe, meltRateMps * stepDtFrac);
                    swe = swe - meltedM;
                }

                // Hood, Williams & Cline (1999) aerodynamic snowpack sublimation (wind scaled by ASL elevation & canopy).
                if (swe > Fraction.Of(1e-8) && rainMmH <= Fraction.Of(1e-6) && vpdIceKpa > Fraction.Zero)
                {
                    Fraction localWindMps = windMps * bandWindScale * Fraction.Of(windMult);
                    Fraction sublimMmPerDay = (Fraction.Of(SnowSublimationBaseMmPerDayKpa)
                        * (Fraction.One + Fraction.Of(SnowSublimationWindCoeffPerMps) * localWindMps)
                        * vpdIceKpa).LimitTo(Fraction.Zero, Fraction.Of(SnowSublimationMaxMmPerDay));
                    Fraction sublimM = Fraction.Min(swe, sublimMmPerDay * mmPerDayToMps * stepDtFrac);
                    swe = swe - sublimM;
                }

                if (swe < Fraction.Of(1e-9)) swe = Fraction.Zero;
                double sweOut = swe.ToDisplayDouble();
                double sweOldDouble = _snowLutSweMeters[b, c];
                _snowLutSweMeters[b, c] = sweOut;
                if (Math.Abs(sweOut - sweOldDouble) > 1e-10)
                    anySnowChanged = true;

                actualMeltMWeighted = actualMeltMWeighted + meltedM * Fraction.Of(ChannelWeights[c]);
            }

            Fraction actualMeltMmH = stepDt > 1e-9 ? actualMeltMWeighted * Fraction.Of(1000.0 * SecondsPerHour / stepDt) : Fraction.Zero;
            _routedMeltMmPerHour[b] += routeAlpha * (actualMeltMmH.ToDisplayDouble() - _routedMeltMmPerHour[b]);
            _routedRainMmPerHour[b] += routeAlpha * (rainMmH.ToDisplayDouble() - _routedRainMmPerHour[b]);
        }

        return anySnowChanged;
    }
}
