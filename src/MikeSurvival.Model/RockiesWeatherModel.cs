using System;
using System.Globalization;
using System.Threading;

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
    public static readonly Meter SnowLutMinElevMeters = Meter.Create(2400.0);
    public static readonly Meter SnowLutMaxElevMeters = Meter.Create(4400.0);
    public static readonly Fraction DefaultStartDayOfYear = Fraction.Of(121.0); // May 1
    public static readonly HourOfDay DefaultStartHourOfDay = HourOfDay.Hours(7.0);
    public static readonly Fraction LatitudeDeg = Fraction.Of(40.0);
    public static readonly IrradianceWPerM2 SolarConstantWPerM2 = IrradianceWPerM2.WPerM2(Fraction.Of(1361.0));
    public static readonly DensityKgPerM3 FreshSnowDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(85.0));

    public const int SnowLutElevBands = 8;
    public const int SnowLutChannels = 6;
    public static readonly Fraction CanopySolarTransmittanceFrac = Fraction.Of(0.24);
    public static readonly Fraction CanopyWindAttenuationFrac = Fraction.Of(0.35);
    public static readonly Fraction CanopySnowInterceptionPassFrac = Fraction.Of(0.80);

    public const int UsgsWaterYearStartDayOfYear = 274; // October 1 (non-leap year)

    private static readonly Fraction DaysPerYearFrac = Fraction.Of(365.0);
    private static readonly Fraction SecondsPerHourFrac = Fraction.Of(3600.0);
    private static readonly Fraction SecondsPerDayFrac = Fraction.Of(86400.0);
    private static readonly Fraction SlotDurationSecFrac = Fraction.Of(6.0 * 3600.0);
    private static readonly Fraction TransitionDurationSecFrac = Fraction.Of(2700.0);
    private static readonly Second MaxSnowIntegrationStepSeconds = Second.Create(900.0);
    private static readonly Second SpinupIntegrationStepSeconds = Second.Create(7200.0); // 2 h diurnal resolution for Oct-1 water-year spin-up
    private static readonly Fraction DdfMmPerDayC = Fraction.Of(4.5);
    private static readonly Fraction ASnowMeltMmPerDayCWPerM2 = Fraction.Of(0.008);
    private static readonly Fraction SnowSublimationBaseMmPerDayKpa = Fraction.Of(0.95);
    private static readonly Fraction SnowSublimationWindCoeffPerMps = Fraction.Of(0.45);
    private static readonly Fraction SnowSublimationMaxMmPerDay = Fraction.Of(2.2);
    private static readonly Fraction CanopyDiffuseSkyViewFrac = Fraction.Of(0.48);
    private static readonly Fraction RoutingLagSecFrac = Fraction.Of(7200.0);

    // Kaimal et al. (1972) / Wieringa (1973) multi-harmonic surface-layer turbulent wind gusts [D].
    // Four incommensurate periods span the energy-containing eddy band (~0.02-0.2 Hz).
    private static readonly Fraction GustPeriod1Sec = Fraction.Of(5.3); // [D]
    private static readonly Fraction GustPeriod2Sec = Fraction.Of(11.7); // [D]
    private static readonly Fraction GustPeriod3Sec = Fraction.Of(23.1); // [D]
    private static readonly Fraction GustPeriod4Sec = Fraction.Of(47.0); // [D]
    private static readonly Fraction GustWaveEnvelopeGain = Fraction.Of(1.18); // [D]
    private static readonly Fraction ClearHighGustAmpFrac = Fraction.Of(0.12); // [D]
    private static readonly Fraction StormGustAmpFrac = Fraction.Of(0.26); // [D]
    private static readonly Fraction SevereGustAmpFrac = Fraction.Of(0.38); // [D]
    private static readonly Fraction ClearHighVeerDeg = Fraction.Of(4.0); // [D]
    private static readonly Fraction StormVeerDeg = Fraction.Of(9.0); // [D]
    private static readonly Fraction SevereVeerDeg = Fraction.Of(14.0); // [D]

    private static readonly Fraction TwoPiFrac = Fraction.Of(2.0 * Math.PI);
    private static readonly Fraction DegToRadFrac = Fraction.Of(Math.PI / 180.0);
    private static readonly Fraction RadToDegFrac = Fraction.Of(180.0 / Math.PI);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction Sin25Frac = AngleRad.Degrees(25.0).Sin();
    private static readonly Fraction Cos25Frac = AngleRad.Degrees(25.0).Cos();
    private static readonly Fraction[] ChannelWeights =
    {
        Fraction.Of(0.25), Fraction.Of(0.15), Fraction.Of(0.15),
        Fraction.Of(0.125), Fraction.Of(0.125), Fraction.Of(0.20),
    };

    private static readonly Meter[] BandElevsMeters = BuildBandElevations();
    private static readonly ChannelBasis[] ChannelBases = BuildChannelBases();

    private static readonly int[] MonthDays = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
    private static readonly string[] MonthNames =
    {
        "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
    };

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
    private static readonly Fraction PrimaryMonsoonTileSpanMeters = Fraction.Of(10000.0);
    private static readonly Fraction OverrideConvectiveTileSpanMeters = Fraction.Of(16000.0);
    private static readonly Fraction ConvectiveSteerSpeedMps = Fraction.Of(6.0); // 5-18 m/s Front Range storm advection [D]
    private static readonly Fraction ConvectiveSteerDirX = Fraction.Of(0.93969262); // blowing toward ENE (~70 deg)
    private static readonly Fraction ConvectiveSteerDirZ = Fraction.Of(-0.34202014);
    private static readonly Fraction ColdPoolDepthMeters = Fraction.Of(1400.0); // Wakimoto (1982) Fig. 12: 1.0-1.5 km [D]
    private static readonly Fraction GustFrontFroudeK = Fraction.Of(0.90); // Wakimoto (1982): k ~ 0.7-1.0
    private static readonly Fraction QuarterHourDaysFrac = Fraction.Of(0.25 / 24.0);
    private static readonly WorldHours TendencySpanHours = WorldHours.Hours(0.5);
    private static readonly Fraction MagnusCoeffA = Fraction.Of(17.625);
    private static readonly Fraction MagnusCoeffBC = Fraction.Of(243.04);
    private static readonly Fraction MinDewpointRhFrac = Fraction.Of(0.01);
    private static readonly Fraction EspyLclMetersPerC = Fraction.Of(125.0);
    private static readonly Meter LclMinAglMeters = Meter.Create(50.0);
    private static readonly Meter LclMaxAglMeters = Meter.Create(5000.0);
    private static readonly Fraction ConvectiveCloudSearchRadiusMeters = Fraction.Of(35000.0);
    private static readonly Fraction ConvectiveAnvilShiftRatio = Fraction.Of(0.45);
    private const int DefaultAstronomyBaseYear = 2026;
    private static readonly Fraction FrontRangeLongitudeEastDeg = Fraction.Of(-105.0);
    private static readonly Fraction FrontRangeUtcOffsetDays = Fraction.Of(7.0 / 24.0);
    private static readonly Fraction JulianCenturyDays = Fraction.Of(36525.0);
    private static readonly Fraction EarthMoonToAuRatio = Fraction.Of(0.00257);
    private static readonly Fraction Ln10Frac = Fraction.Of(Math.Log(10.0));
    private static readonly Fraction TetensE0Kpa = Fraction.Of(0.6108);
    private static readonly Fraction TetensWaterA = Fraction.Of(17.27);
    private static readonly Fraction TetensWaterB = Fraction.Of(237.3);
    private static readonly Fraction MinVaporKpa = Fraction.Of(1e-6);

    private readonly struct ChannelBasis
    {
        internal readonly Fraction Nx;
        internal readonly Fraction Ny;
        internal readonly Fraction Nz;
        internal readonly Fraction DirectTrans;
        internal readonly Fraction DiffuseTrans;
        internal readonly Fraction WindMult;
        internal readonly Fraction SnowThroughfallMult;

        internal ChannelBasis(
            Fraction nx, Fraction ny, Fraction nz,
            Fraction directTrans, Fraction diffuseTrans,
            Fraction windMult, Fraction snowThroughfallMult)
        {
            Nx = nx;
            Ny = ny;
            Nz = nz;
            DirectTrans = directTrans;
            DiffuseTrans = diffuseTrans;
            WindMult = windMult;
            SnowThroughfallMult = snowThroughfallMult;
        }
    }

    /// <summary>
    /// Immutable point-in-time state snapshot published atomically via <see cref="Volatile.Write{T}(ref T, T)"/>
    /// so concurrent reader threads never observe torn updates across calendar, solar, wind, override, or snowpack LUT state.
    /// </summary>
    private sealed class WeatherStateSnapshot
    {
        internal readonly Fraction StartDayOfYear;
        internal readonly Fraction StartHourOfDay;
        internal readonly Fraction HourScrubOffsetHours;
        internal readonly Second SimTimeSeconds;
        internal readonly Second SnowLutIntegratedTimeSeconds;
        internal readonly Fraction LastTempOffsetC;
        internal readonly RockiesWeatherOverride Override;

        internal readonly int YearNumber;
        internal readonly Fraction CurrentDayOfYear;
        internal readonly HourOfDay CurrentHourOfDay;
        internal readonly RockiesSeason Season;
        internal readonly RockiesWeatherRegime CurrentRegime;

        internal readonly Fraction BaseTempC;
        internal readonly Fraction LapseRateCPerKm;
        internal readonly Fraction EccentricityFactor;
        internal readonly Fraction CloudCoverFrac;
        internal readonly Fraction RelativeHumidityFrac;
        internal readonly Fraction MeanWindSpeedMps;
        internal readonly Fraction WindSpeedMps;
        internal readonly Fraction SynopticWindDirX;
        internal readonly Fraction SynopticWindDirZ;
        internal readonly AngleRad SynopticWindAzimuthRad;
        internal readonly Fraction PrecipRateMmPerHour;
        internal readonly Fraction SunDirX;
        internal readonly Fraction SunDirY;
        internal readonly Fraction SunDirZ;
        internal readonly Fraction ClearSkyDirectWPerM2;

        internal readonly PressureKpa SeaLevelPressureKpa;
        internal readonly PressureTendencyKpaPerHour PressureTendencyKpaPerHour;
        internal readonly SynopticFrontPhase FrontPhase;
        internal readonly ConvectiveStage ConvectiveStage;
        internal readonly Fraction GraupelFrac;
        internal readonly Fraction ConvectiveFlashDensityPerKm2PerHour;
        internal readonly Fraction PositiveCgFrac;
        internal readonly SpeedMps OutflowGustFrontSpeedMps;
        internal readonly Fraction ColdPoolTempDeltaC;
        internal readonly Fraction ChinookWeightFrac;
        internal readonly LunarState LunarState;

        internal readonly Meter[] SnowLutSweMeters; // length 48 (band * 6 + channel), immutable once published
        internal readonly Fraction[] RoutedMeltMmPerHour; // length 8, immutable once published
        internal readonly Fraction[] RoutedRainMmPerHour; // length 8, immutable once published
        internal readonly int SnowpackRevision;
        internal readonly int ResetRevision;

        internal WeatherStateSnapshot(
            Fraction startDayOfYear,
            Fraction startHourOfDay,
            Fraction hourScrubOffsetHours,
            Second simTimeSeconds,
            Second snowLutIntegratedTimeSeconds,
            Fraction lastTempOffsetC,
            RockiesWeatherOverride weatherOverride,
            int yearNumber,
            Fraction currentDayOfYear,
            HourOfDay currentHourOfDay,
            RockiesSeason season,
            RockiesWeatherRegime currentRegime,
            Fraction baseTempC,
            Fraction lapseRateCPerKm,
            Fraction eccentricityFactor,
            Fraction cloudCoverFrac,
            Fraction relativeHumidityFrac,
            Fraction meanWindSpeedMps,
            Fraction windSpeedMps,
            Fraction synopticWindDirX,
            Fraction synopticWindDirZ,
            AngleRad synopticWindAzimuthRad,
            Fraction precipRateMmPerHour,
            Fraction sunDirX,
            Fraction sunDirY,
            Fraction sunDirZ,
            Fraction clearSkyDirectWPerM2,
            PressureKpa seaLevelPressureKpa,
            PressureTendencyKpaPerHour pressureTendencyKpaPerHour,
            SynopticFrontPhase frontPhase,
            ConvectiveStage convectiveStage,
            Fraction graupelFrac,
            Fraction convectiveFlashDensityPerKm2PerHour,
            Fraction positiveCgFrac,
            SpeedMps outflowGustFrontSpeedMps,
            Fraction coldPoolTempDeltaC,
            Fraction chinookWeightFrac,
            LunarState lunarState,
            Meter[] snowLutSweMeters,
            Fraction[] routedMeltMmPerHour,
            Fraction[] routedRainMmPerHour,
            int snowpackRevision,
            int resetRevision)
        {
            StartDayOfYear = startDayOfYear;
            StartHourOfDay = startHourOfDay;
            HourScrubOffsetHours = hourScrubOffsetHours;
            SimTimeSeconds = simTimeSeconds;
            SnowLutIntegratedTimeSeconds = snowLutIntegratedTimeSeconds;
            LastTempOffsetC = lastTempOffsetC;
            Override = weatherOverride;
            YearNumber = yearNumber;
            CurrentDayOfYear = currentDayOfYear;
            CurrentHourOfDay = currentHourOfDay;
            Season = season;
            CurrentRegime = currentRegime;
            BaseTempC = baseTempC;
            LapseRateCPerKm = lapseRateCPerKm;
            EccentricityFactor = eccentricityFactor;
            CloudCoverFrac = cloudCoverFrac;
            RelativeHumidityFrac = relativeHumidityFrac;
            MeanWindSpeedMps = meanWindSpeedMps;
            WindSpeedMps = windSpeedMps;
            SynopticWindDirX = synopticWindDirX;
            SynopticWindDirZ = synopticWindDirZ;
            SynopticWindAzimuthRad = synopticWindAzimuthRad;
            PrecipRateMmPerHour = precipRateMmPerHour;
            SunDirX = sunDirX;
            SunDirY = sunDirY;
            SunDirZ = sunDirZ;
            ClearSkyDirectWPerM2 = clearSkyDirectWPerM2;
            SeaLevelPressureKpa = seaLevelPressureKpa;
            PressureTendencyKpaPerHour = pressureTendencyKpaPerHour;
            FrontPhase = frontPhase;
            ConvectiveStage = convectiveStage;
            GraupelFrac = graupelFrac;
            ConvectiveFlashDensityPerKm2PerHour = convectiveFlashDensityPerKm2PerHour;
            PositiveCgFrac = positiveCgFrac;
            OutflowGustFrontSpeedMps = outflowGustFrontSpeedMps;
            ColdPoolTempDeltaC = coldPoolTempDeltaC;
            ChinookWeightFrac = chinookWeightFrac;
            LunarState = lunarState;
            SnowLutSweMeters = snowLutSweMeters;
            RoutedMeltMmPerHour = routedMeltMmPerHour;
            RoutedRainMmPerHour = routedRainMmPerHour;
            SnowpackRevision = snowpackRevision;
            ResetRevision = resetRevision;
        }
    }

    private readonly int _seed;
    private readonly object _mutationLock = new();
    private WeatherStateSnapshot _state = null!;

    // Only the advancing thread may inspect an uncommitted forecast. Other
    // readers continue using the last published atmosphere and snow fields.
    [ThreadStatic] private static ProposedWeather? _proposal;
    private sealed record ProposedWeather(RockiesWeatherModel Owner, WeatherStateSnapshot State);
    private WeatherStateSnapshot CurrentState => _proposal is { } p && ReferenceEquals(p.Owner, this)
        ? p.State : Volatile.Read(ref _state);

    public Meter BaseElevAslMeters { get; }
    public Meter SnowLutMinElevAslMeters => SnowLutMinElevMeters;
    public Meter SnowLutMaxElevAslMeters => SnowLutMaxElevMeters;
    public int SnowpackRevision => CurrentState.SnowpackRevision;
    public int ResetRevision => CurrentState.ResetRevision;
    public Second SimTimeSeconds => CurrentState.SimTimeSeconds;
    public int YearNumber => CurrentState.YearNumber;
    public Fraction DayOfYear => CurrentState.CurrentDayOfYear;
    public HourOfDay HourOfDay => CurrentState.CurrentHourOfDay;
    public RockiesSeason Season => CurrentState.Season;
    public RockiesWeatherRegime CurrentRegime => CurrentState.CurrentRegime;
    public PressureKpa SeaLevelPressureKpa => CurrentState.SeaLevelPressureKpa;
    public PressureTendencyKpaPerHour PressureTendencyKpaPerHour => CurrentState.PressureTendencyKpaPerHour;
    public SynopticFrontPhase CurrentFrontPhase => CurrentState.FrontPhase;
    public ConvectiveStage CurrentConvectiveStage => CurrentState.ConvectiveStage;
    public Fraction CurrentGraupelFrac => CurrentState.GraupelFrac;
    public Fraction CurrentConvectiveFlashDensityPerKm2PerHour => CurrentState.ConvectiveFlashDensityPerKm2PerHour;
    public Fraction CurrentPositiveCgFrac => CurrentState.PositiveCgFrac;
    public SpeedMps CurrentOutflowGustFrontSpeedMps => CurrentState.OutflowGustFrontSpeedMps;
    public Fraction CurrentColdPoolTempDeltaC => CurrentState.ColdPoolTempDeltaC;
    public Fraction CurrentChinookWeightFrac => CurrentState.ChinookWeightFrac;
    public LunarState CurrentLunarState => CurrentState.LunarState;

    public Fraction CloudCoverFrac => CurrentState.CloudCoverFrac;
    public Fraction RelativeHumidityFrac => CurrentState.RelativeHumidityFrac;
    public SpeedMps WindSpeedMps => SpeedMps.Mps(CurrentState.WindSpeedMps);
    /// <summary>Unit X (+East) component of direction toward which synoptic wind blows.</summary>
    public Fraction SynopticWindDirX => CurrentState.SynopticWindDirX;
    /// <summary>Unit Z (+South, -North) component of direction toward which synoptic wind blows.</summary>
    public Fraction SynopticWindDirZ => CurrentState.SynopticWindDirZ;
    /// <summary>Compass azimuth in [0, 2pi) toward which synoptic wind blows (0 = North -Z, pi/2 = East +X).</summary>
    public AngleRad SynopticWindAzimuthRad => CurrentState.SynopticWindAzimuthRad;
    public Fraction PrecipRateMmPerHour => CurrentState.PrecipRateMmPerHour;

    /// <summary>Unit vector pointing toward the sun in world space (+X East, +Y Up, +Z South).</summary>
    public Fraction SunDirX => CurrentState.SunDirX;
    public Fraction SunDirY => CurrentState.SunDirY;
    public Fraction SunDirZ => CurrentState.SunDirZ;
    public Fraction ClearSkyDirectWPerM2 => CurrentState.ClearSkyDirectWPerM2;

    public RockiesWeatherOverride Override
    {
        get => CurrentState.Override;
        set
        {
            lock (_mutationLock)
            {
                WeatherStateSnapshot cur = _state;
                if (cur.Override == value)
                    return;

                WeatherStateSnapshot updated = BuildEvaluatedSnapshot(
                    startDayOfYear: cur.StartDayOfYear,
                    startHourOfDay: cur.StartHourOfDay,
                    hourScrubOffsetHours: cur.HourScrubOffsetHours,
                    simTimeSeconds: cur.SimTimeSeconds,
                    snowLutIntegratedTimeSeconds: cur.SnowLutIntegratedTimeSeconds,
                    lastTempOffsetC: cur.LastTempOffsetC,
                    weatherOverride: value,
                    snowLutSweMeters: cur.SnowLutSweMeters,
                    routedMeltMmPerHour: cur.RoutedMeltMmPerHour,
                    routedRainMmPerHour: cur.RoutedRainMmPerHour,
                    snowpackRevision: cur.SnowpackRevision,
                    resetRevision: cur.ResetRevision);

                SeedRoutedRunoffFromSnapshot(updated, out Fraction[] routedMelt, out Fraction[] routedRain);
                WeatherStateSnapshot published = WithRoutedRunoff(updated, routedMelt, routedRain);
                Volatile.Write(ref _state, published);
            }
        }
    }

    private readonly struct RegimeSlot
    {
        internal readonly RockiesWeatherRegime Regime;
        internal readonly Fraction CloudFrac;
        internal readonly Fraction RhFrac;
        internal readonly Fraction WindMps;
        internal readonly Fraction PeakPrecipMmPerHour;
        internal readonly Fraction TempBiasC;
        internal readonly Fraction PhaseOffsetRad;

        internal RegimeSlot(
            RockiesWeatherRegime regime,
            Fraction cloudFrac,
            Fraction rhFrac,
            Fraction windMps,
            Fraction peakPrecipMmPerHour,
            Fraction tempBiasC,
            Fraction phaseOffsetRad)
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
        internal readonly Fraction StartHour;
        internal readonly Fraction DurationHours;
        internal readonly Fraction PeakMmPerHour;

        internal MonsoonEvent(
            bool isActive,
            Fraction startHour,
            Fraction durationHours,
            Fraction peakMmPerHour)
        {
            IsActive = isActive;
            StartHour = startHour;
            DurationHours = durationHours;
            PeakMmPerHour = peakMmPerHour;
        }
    }

    public RockiesWeatherModel(
        int seed = 42,
        Meter? baseElevAslMeters = null,
        Fraction? startDayOfYear = null,
        HourOfDay? startHourOfDay = null)
    {
        _seed = seed;
        BaseElevAslMeters = baseElevAslMeters ?? DefaultBaseElevAslMeters;
        Reset(startDayOfYear ?? DefaultStartDayOfYear, startHourOfDay ?? DefaultStartHourOfDay);
    }

    /// <summary>Resets simulation elapsed time to zero at the specified calendar day and hour.</summary>
    public void Reset(
        Fraction? startDayOfYear = null,
        HourOfDay? startHourOfDay = null)
    {
        Fraction rawDoy = startDayOfYear ?? DefaultStartDayOfYear;
        Fraction rawHour = (startHourOfDay ?? DefaultStartHourOfDay).Hours();
        if (!rawDoy.IsFinite())
            throw new ArgumentOutOfRangeException(nameof(startDayOfYear));
        if (!rawHour.IsFinite())
            throw new ArgumentOutOfRangeException(nameof(startHourOfDay));

        Fraction wrappedDoy = WrapDayOfYear(rawDoy);
        Fraction wrappedHour = WrapHourOfDay(rawHour);

        lock (_mutationLock)
        {
            WeatherStateSnapshot? prev = _state;
            RockiesWeatherOverride activeOverride = prev?.Override ?? RockiesWeatherOverride.Auto;
            int nextSnowRev = (prev?.SnowpackRevision ?? 0) + 1;
            int nextResetRev = (prev?.ResetRevision ?? 0) + 1;

            Meter[] seededLut = IntegrateWaterYearSnowpackLut(wrappedDoy, wrappedHour);
            Fraction[] emptyMelt = new Fraction[SnowLutElevBands];
            Fraction[] emptyRain = new Fraction[SnowLutElevBands];

            WeatherStateSnapshot evalSnap = BuildEvaluatedSnapshot(
                startDayOfYear: wrappedDoy,
                startHourOfDay: wrappedHour,
                hourScrubOffsetHours: Fraction.Zero,
                simTimeSeconds: Second.Zero,
                snowLutIntegratedTimeSeconds: Second.Zero,
                lastTempOffsetC: Fraction.Zero,
                weatherOverride: activeOverride,
                snowLutSweMeters: seededLut,
                routedMeltMmPerHour: emptyMelt,
                routedRainMmPerHour: emptyRain,
                snowpackRevision: nextSnowRev,
                resetRevision: nextResetRev);

            SeedRoutedRunoffFromSnapshot(evalSnap, out Fraction[] routedMelt, out Fraction[] routedRain);
            WeatherStateSnapshot published = WithRoutedRunoff(evalSnap, routedMelt, routedRain);
            Volatile.Write(ref _state, published);
        }
    }

    /// <summary>
    /// Fast intra-day clock scrub (changes hour of day within the current calendar day without
    /// re-seeding the annual snowpack LUT or incrementing ResetRevision, so 60 FPS time-of-day
    /// scrubbing never wipes watershed history).
    /// </summary>
    public void SetHourOfDayWithinCurrentDay(HourOfDay targetHourOfDay)
    {
        Fraction wrappedHours = WrapHourOfDay(targetHourOfDay.Hours());

        lock (_mutationLock)
        {
            WeatherStateSnapshot cur = _state;
            WorldTimeSeconds now = WorldTimeSeconds.Seconds(cur.SimTimeSeconds.Seconds());
            Fraction currentAbsDays = WorldTimeToAbsDays(cur, now);
            Fraction currentDayFloor = currentAbsDays.Floor();
            Fraction desiredAbsDays = currentDayFloor + wrappedHours / Fraction.Of(24.0);

            Fraction baseAbsDays = (cur.StartDayOfYear - Fraction.One)
                + cur.StartHourOfDay / Fraction.Of(24.0)
                + now.Seconds() / SecondsPerDayFrac;
            Fraction nextScrub = (desiredAbsDays - baseAbsDays) * Fraction.Of(24.0);

            WeatherStateSnapshot next = BuildEvaluatedSnapshot(
                startDayOfYear: cur.StartDayOfYear,
                startHourOfDay: cur.StartHourOfDay,
                hourScrubOffsetHours: nextScrub,
                simTimeSeconds: cur.SimTimeSeconds,
                snowLutIntegratedTimeSeconds: cur.SnowLutIntegratedTimeSeconds,
                lastTempOffsetC: cur.LastTempOffsetC,
                weatherOverride: cur.Override,
                snowLutSweMeters: cur.SnowLutSweMeters,
                routedMeltMmPerHour: cur.RoutedMeltMmPerHour,
                routedRainMmPerHour: cur.RoutedRainMmPerHour,
                snowpackRevision: cur.SnowpackRevision,
                resetRevision: cur.ResetRevision);

            Volatile.Write(ref _state, next);
        }
    }

    /// <summary>
    /// Creates an immutable-origin <see cref="RockiesWeatherOverride.Auto"/> baseline copy sharing this
    /// model's seed, base elevation, and Day-0 calendar anchor for pre-Epoch historical climate spin-up.
    /// </summary>
    internal RockiesWeatherModel CreateAutoBaselineClone()
    {
        WeatherStateSnapshot s = CurrentState;
        return new RockiesWeatherModel(_seed, BaseElevAslMeters, s.StartDayOfYear, HourOfDay.Hours(s.StartHourOfDay));
    }

    /// <summary>Advances weather simulation time by <paramref name="deltaSec"/>.</summary>
    public void Advance(Second deltaSec) => Advance(deltaSec, TempC.C(0.0));

    /// <summary>
    /// Advances weather simulation time by <paramref name="deltaSec"/> with an additive air-temperature
    /// offset, integrating the 8-band x 6-channel directional snowpack LUT in &lt;= 900 s substeps.
    /// </summary>
    public void Advance(Second deltaSec, TempC tempOffsetC) => AdvanceIf(deltaSec, tempOffsetC, null);

    internal bool AdvanceIf(Second deltaSec, TempC tempOffsetC, Func<bool>? supported)
    {
        if (!deltaSec.IsFinite() || deltaSec < Second.Zero)
            throw new ArgumentOutOfRangeException(nameof(deltaSec), "Weather delta time must be finite and non-negative.");
        if (deltaSec == Second.Zero)
            return supported?.Invoke() ?? true;

        if (!tempOffsetC.IsFinite())
            throw new ArgumentOutOfRangeException(nameof(tempOffsetC));
        Fraction offsetC = tempOffsetC.Celsius();

        lock (_mutationLock)
        {
            WeatherStateSnapshot cur = _state;
            Second targetTime = cur.SimTimeSeconds + deltaSec;
            Second integratedTime = cur.SnowLutIntegratedTimeSeconds;
            Second eps = Second.Create(1e-9);

            Meter[]? workingLut = null;
            Fraction[]? workingMelt = null;
            Fraction[]? workingRain = null;
            bool anySnowChanged = false;

            while (integratedTime + MaxSnowIntegrationStepSeconds <= targetTime + eps)
            {
                if (workingLut is null)
                {
                    workingLut = (Meter[])cur.SnowLutSweMeters.Clone();
                    workingMelt = (Fraction[])cur.RoutedMeltMmPerHour.Clone();
                    workingRain = (Fraction[])cur.RoutedRainMmPerHour.Clone();
                }

                integratedTime = integratedTime + MaxSnowIntegrationStepSeconds;
                WeatherStateSnapshot stepSnap = BuildEvaluatedSnapshot(
                    startDayOfYear: cur.StartDayOfYear,
                    startHourOfDay: cur.StartHourOfDay,
                    hourScrubOffsetHours: cur.HourScrubOffsetHours,
                    simTimeSeconds: integratedTime,
                    snowLutIntegratedTimeSeconds: integratedTime,
                    lastTempOffsetC: offsetC,
                    weatherOverride: cur.Override,
                    snowLutSweMeters: workingLut,
                    routedMeltMmPerHour: workingMelt!,
                    routedRainMmPerHour: workingRain!,
                    snowpackRevision: cur.SnowpackRevision,
                    resetRevision: cur.ResetRevision);

                if (StepSnowpackAndRunoffInPlace(stepSnap, MaxSnowIntegrationStepSeconds, offsetC, workingLut, workingMelt!, workingRain!))
                    anySnowChanged = true;
            }

            Meter[] finalLut = workingLut ?? cur.SnowLutSweMeters;
            Fraction[] finalMelt = workingMelt ?? cur.RoutedMeltMmPerHour;
            Fraction[] finalRain = workingRain ?? cur.RoutedRainMmPerHour;
            int nextSnowRev = anySnowChanged ? cur.SnowpackRevision + 1 : cur.SnowpackRevision;

            WeatherStateSnapshot finalSnap = BuildEvaluatedSnapshot(
                startDayOfYear: cur.StartDayOfYear,
                startHourOfDay: cur.StartHourOfDay,
                hourScrubOffsetHours: cur.HourScrubOffsetHours,
                simTimeSeconds: targetTime,
                snowLutIntegratedTimeSeconds: integratedTime,
                lastTempOffsetC: offsetC,
                weatherOverride: cur.Override,
                snowLutSweMeters: finalLut,
                routedMeltMmPerHour: finalMelt,
                routedRainMmPerHour: finalRain,
                snowpackRevision: nextSnowRev,
                resetRevision: cur.ResetRevision);

            if (supported != null)
            {
                var outer = _proposal;
                _proposal = new ProposedWeather(this, finalSnap);
                try { if (!supported()) return false; }
                finally { _proposal = outer; }
            }
            Volatile.Write(ref _state, finalSnap);
            return true;
        }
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
    {
        WeatherStateSnapshot s = CurrentState;
        Meter elev = elevAslMeters.LimitTo(SnowLutMinElevMeters, SnowLutMaxElevMeters);
        Fraction bandF = ((elev - SnowLutMinElevMeters) / (SnowLutMaxElevMeters - SnowLutMinElevMeters))
            * Fraction.Of(SnowLutElevBands - 1);
        int b0 = Math.Clamp(bandF.FloorToInt(), 0, SnowLutElevBands - 1);
        int b1 = Math.Min(b0 + 1, SnowLutElevBands - 1);
        Fraction tb = bandF - Fraction.Of(b0);

        Fraction nx = normalXFrac;
        Fraction ny = normalYFrac;
        Fraction nz = normalZFrac;
        Fraction lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= Fraction.Of(1e-12))
        {
            nx = Fraction.Zero;
            ny = Fraction.One;
            nz = Fraction.Zero;
        }
        else if ((lenSq - Fraction.One).Abs() > Fraction.Of(1e-4))
        {
            Fraction inv = Fraction.One / lenSq.Sqrt();
            nx = nx * inv;
            ny = ny * inv;
            nz = nz * inv;
        }

        Fraction sinSlope = Fraction.Max(Fraction.Zero, Fraction.One - ny * ny).Sqrt();
        Fraction slopeTilt = (sinSlope / Sin25Frac).Limit01();
        Fraction wS = Fraction.Max(Fraction.Zero, nz);
        Fraction wN = Fraction.Max(Fraction.Zero, -nz);
        Fraction wE = Fraction.Max(Fraction.Zero, nx);
        Fraction wW = Fraction.Max(Fraction.Zero, -nx);
        Fraction wSum = wS + wN + wE + wW;

        Fraction shade = canopyShadeFrac.Limit01();

        Meter swe0 = EvalBandSweMeters(s.SnowLutSweMeters, b0, slopeTilt, wS, wN, wE, wW, wSum, shade);
        Meter swe1 = b1 == b0 ? swe0 : EvalBandSweMeters(s.SnowLutSweMeters, b1, slopeTilt, wS, wN, wE, wW, wSum, shade);
        return swe0 + (swe1 - swe0) * tb;
    }

    /// <summary>
    /// Fills a 48-element row-major buffer (<c>band * 6 + channel</c>) with the current
    /// 8 elevation band x 6 microclimate channel SWE values in meters.
    /// </summary>
    public void FillSnowpackLutSweMeters(Span<Meter> destination48)
    {
        int total = SnowLutElevBands * SnowLutChannels;
        if (destination48.Length < total)
            throw new ArgumentException($"Destination length must be at least {total}.", nameof(destination48));

        WeatherStateSnapshot s = CurrentState;
        s.SnowLutSweMeters.AsSpan(0, total).CopyTo(destination48);
    }

    /// <summary>Elevation-adjusted air temperature in Celsius using current Niwot Ridge lapse rate.</summary>
    public TempC SampleAirTempC(Meter elevAslMeters)
    {
        WeatherStateSnapshot s = CurrentState;
        return SampleAirTempFromSnapshot(s, elevAslMeters);
    }

    /// <summary>
    /// Published Niwot Ridge January mean climatology (-8.5 C at C1 3,022 m, 6.5 C/km lapse rate;
    /// Barry 1973; Greenland 1989) for synoptic winter blowing-snow evaluation when no live weather clock is active.
    /// </summary>
    public static TempC ComputeWinterClimatologyAirTempC(Meter elevAslMeters)
    {
        Fraction elevDiffM = elevAslMeters.Meters() - DefaultBaseElevAslMeters.Meters();
        return TempC.C(Fraction.Of(-8.5) - Fraction.Of(6.5) * elevDiffM * Fraction.Of(0.001));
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
    /// (<paramref name="normalXFrac"/>, <paramref name="normalYFrac"/>, <paramref name="normalZFrac"/>) at
    /// <paramref name="elevAslMeters"/>. Returns 0 at night (SunDirY &lt;= 0).
    /// </summary>
    public Fraction SampleSlopeSolarWPerM2(
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Meter elevAslMeters)
    {
        WeatherStateSnapshot s = CurrentState;
        return SampleSlopeSolarFromSnapshot(
            s, normalXFrac, normalYFrac, normalZFrac, elevAslMeters,
            directTransmittance: Fraction.One,
            diffuseTransmittance: Fraction.One);
    }

    public IrradianceWPerM2 SampleSlopeSolarIrradiance(
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Meter elevAslMeters)
    {
        WeatherStateSnapshot s = CurrentState;
        return IrradianceWPerM2.WPerM2(SampleSlopeSolarFromSnapshot(
            s, normalXFrac, normalYFrac, normalZFrac, elevAslMeters,
            directTransmittance: Fraction.One,
            diffuseTransmittance: Fraction.One));
    }

    internal void SampleSlopeSolarComponents(
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Meter elevAslMeters,
        out Fraction directSlopeWPerM2,
        out Fraction diffuseSlopeWPerM2,
        out Fraction globalHorizontalWPerM2)
    {
        WeatherStateSnapshot s = CurrentState;
        ComputeSlopeSolarComponentsFromSnapshot(
            s, normalXFrac, normalYFrac, normalZFrac, elevAslMeters,
            out directSlopeWPerM2, out diffuseSlopeWPerM2, out globalHorizontalWPerM2);
    }

    public Fraction SamplePrecipRateMmPerHour() => PrecipRateMmPerHour;

    /// <summary>
    /// Free-atmosphere synoptic wind speed scaled smoothly with true ASL elevation
    /// (0.88x at 2,650 m, 1.00x at 3,022 m Niwot C1, 1.55x at 3,739 m D1, 1.85x at 4,350+ m 14ers).
    /// </summary>
    public SpeedMps SampleSynopticWindSpeedAt(Meter elevAslMeters)
    {
        WeatherStateSnapshot s = CurrentState;
        return SpeedMps.Mps(s.WindSpeedMps * ComputeAltitudeWindScale(elevAslMeters));
    }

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
        out Fraction dirZFrac,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        WorldTimeSeconds now = WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds());
        SampleSynopticWindVectorCore(
            s, xMeters, zMeters, elevAslMeters, now, applyKaimalGusts: true,
            weatherOverride ?? s.Override,
            out windSpeedMps, out dirXFrac, out dirZFrac);
    }

    /// <summary>
    /// Stateless, lock-free thread-safe spatially resolved synoptic + frontal + convective outflow gust-front wind vector
    /// at an arbitrary signed world timestamp (mean wind without Kaimal high-frequency gust aliasing).
    /// </summary>
    public void SampleSynopticWindVectorAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        SampleSynopticWindVectorCore(
            s, xMeters, zMeters, elevAslMeters, worldTime, applyKaimalGusts: false,
            weatherOverride ?? s.Override,
            out windSpeedMps, out dirXFrac, out dirZFrac);
    }

    private void SampleSynopticWindVectorCore(
        WeatherStateSnapshot state,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        bool applyKaimalGusts,
        RockiesWeatherOverride effectiveOverride,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        AtmosphereEval eval = EvaluateAtmosphereCore(
            state, xMeters, zMeters, elevAslMeters, worldTime,
            mesoSlopeDhDxFrac: Fraction.Zero, mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: false,
            effectiveOverride: effectiveOverride);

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
        Fraction? mesoSlopeDhDzFrac = null,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        WorldTimeSeconds t = worldTime ?? WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds());
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;

        RockiesWeatherSample sample = SampleAtCore(
            s,
            worldXMeters,
            worldZMeters,
            elevAslMeters,
            t,
            normalXFrac,
            normalYFrac,
            normalZFrac,
            mesoSlopeDhDxFrac ?? Fraction.Zero,
            mesoSlopeDhDzFrac ?? Fraction.Zero,
            effOverride, out _);

        SpeedMps windMps;
        if (!worldTime.HasValue)
            SampleSynopticWindVectorCore(s, worldXMeters, worldZMeters, elevAslMeters, t, applyKaimalGusts: true, effOverride, out windMps, out _, out _);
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
    /// Samples an <see cref="EnvironmentState"/> on a flat surface at <paramref name="elevAslMeters"/>.
    /// </summary>
    public EnvironmentState SampleEnvironmentAt(Meter elevAslMeters)
        => SampleEnvironmentAt(elevAslMeters, Fraction.Zero, Fraction.One, Fraction.Zero);

    /// <summary>
    /// Samples an <see cref="EnvironmentState"/> directly consumable by <c>ThermalState</c>
    /// and <c>TerrainWorld</c>.
    /// </summary>
    public EnvironmentState SampleEnvironmentAt(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        WeatherStateSnapshot s = CurrentState;
        TempC airTempC = SampleAirTempFromSnapshot(s, elevAslMeters);
        Fraction solar = SampleSlopeSolarFromSnapshot(
            s, normalXFrac, normalYFrac, normalZFrac, elevAslMeters, Fraction.One, Fraction.One);
        Fraction rainFrac = ComputeRainFrac(airTempC, s.RelativeHumidityFrac);

        // Dry cold snow wets outer shell fabric far less than warm rain or wet sleet.
        Fraction precipFrac = s.PrecipRateMmPerHour <= Fraction.Zero
            ? Fraction.Zero
            : (s.PrecipRateMmPerHour * (Fraction.Of(0.25) + Fraction.Of(0.75) * rainFrac) / Fraction.Of(10.0)).Limit01();

        return new EnvironmentState
        {
            AmbientTempC = airTempC,
            WindSpeedMps = SpeedMps.Mps(s.WindSpeedMps * ComputeAltitudeWindScale(elevAslMeters)),
            RelativeHumidityFrac = s.RelativeHumidityFrac,
            SolarRadiationWPerM2 = solar,
            PrecipitationFrac = precipFrac,
        };
    }

    /// <summary>Samples complete atmospheric and precipitation state on a flat surface at current live time.</summary>
    public RockiesWeatherSample SampleCell(Meter elevAslMeters)
        => SampleCell(elevAslMeters, Fraction.Zero, Fraction.One, Fraction.Zero);

    /// <summary>Samples complete atmospheric and precipitation state at a terrain point at current live time.</summary>
    public RockiesWeatherSample SampleCell(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        WeatherStateSnapshot s = CurrentState;
        TempC airTempC = SampleAirTempFromSnapshot(s, elevAslMeters);
        Fraction solar = SampleSlopeSolarFromSnapshot(
            s, normalXFrac, normalYFrac, normalZFrac, elevAslMeters, Fraction.One, Fraction.One);
        Fraction clampedRh = s.RelativeHumidityFrac.Limit01();
        Fraction rainFrac = ComputeRainFrac(airTempC, clampedRh);
        Fraction graupelFrac = s.GraupelFrac.Limit01();
        Fraction nonGraupel = Fraction.One - graupelFrac;
        Fraction graupelMmH = s.PrecipRateMmPerHour * graupelFrac;
        Fraction rainMmH = s.PrecipRateMmPerHour * nonGraupel * rainFrac;
        Fraction snowMmH = s.PrecipRateMmPerHour * nonGraupel * (Fraction.One - rainFrac);
        PressureKpa stationP = ComputeStationPressureKpa(s.SeaLevelPressureKpa, elevAslMeters, airTempC);

        return new RockiesWeatherSample(
            airTempC: airTempC,
            relativeHumidityFrac: clampedRh,
            solarRadiationWPerM2: solar,
            precipRateMmPerHour: s.PrecipRateMmPerHour,
            rainRateMmPerHour: rainMmH,
            snowSweRateMmPerHour: snowMmH,
            rainFrac: rainFrac,
            windSpeedMps: SpeedMps.Mps(s.WindSpeedMps * ComputeAltitudeWindScale(elevAslMeters)),
            cloudCoverFrac: s.CloudCoverFrac,
            stationPressureKpa: stationP,
            seaLevelPressureKpa: s.SeaLevelPressureKpa,
            pressureTendencyKpaPerHour: s.PressureTendencyKpaPerHour,
            graupelRateMmPerHour: graupelMmH,
            graupelFrac: graupelFrac,
            synopticWindDirX: s.SynopticWindDirX,
            synopticWindDirZ: s.SynopticWindDirZ,
            orographicMultiplierFrac: Fraction.One,
            frontPhase: s.FrontPhase,
            convectiveStage: s.ConvectiveStage,
            convectiveFlashDensityPerKm2PerHour: s.ConvectiveFlashDensityPerKm2PerHour,
            positiveCgFrac: s.PositiveCgFrac,
            outflowGustFrontSpeedMps: s.OutflowGustFrontSpeedMps,
            coldPoolTempDeltaC: s.ColdPoolTempDeltaC);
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
        Fraction? mesoSlopeDhDzFrac = null,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        return SampleAtCore(
            s,
            worldXMeters,
            worldZMeters,
            elevAslMeters,
            worldTime ?? WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds()),
            normalXFrac,
            normalYFrac,
            normalZFrac,
            mesoSlopeDhDxFrac ?? Fraction.Zero,
            mesoSlopeDhDzFrac ?? Fraction.Zero,
            weatherOverride ?? s.Override, out _);
    }

    /// <summary>
    /// Stateless, lock-free thread-safe meteorological query at an arbitrary signed world timestamp
    /// (including negative pre-Day-0 timestamps such as Oct 1 water-year spin-up) on a flat surface.
    /// Does not mutate live simulation state.
    /// </summary>
    public RockiesWeatherSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride? weatherOverride = null)
        => SampleAt(xMeters, zMeters, elevAslMeters, worldTime, out _, weatherOverride);

    /// <summary>The unobstructed beam, sky and direction at the same instant as the flat weather sample.</summary>
    public RockiesWeatherSample SampleAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        out ShortwaveRadiation shortwave,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        return SampleAtCore(
            s, xMeters, zMeters, elevAslMeters, worldTime,
            Fraction.Zero, Fraction.One, Fraction.Zero,
            Fraction.Zero, Fraction.Zero,
            weatherOverride ?? s.Override, out shortwave);
    }

    /// <summary>
    /// Stateless, lock-free thread-safe meteorological query at an arbitrary signed world timestamp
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
        Fraction normalZFrac,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        return SampleAtCore(
            s, xMeters, zMeters, elevAslMeters, worldTime,
            normalXFrac, normalYFrac, normalZFrac,
            Fraction.Zero, Fraction.Zero,
            weatherOverride ?? s.Override, out _);
    }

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
        Fraction mesoSlopeDhDzFrac,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        return SampleAtCore(
            s, xMeters, zMeters, elevAslMeters, worldTime,
            normalXFrac, normalYFrac, normalZFrac,
            mesoSlopeDhDxFrac, mesoSlopeDhDzFrac,
            weatherOverride ?? s.Override, out _);
    }

    private RockiesWeatherSample SampleAtCore(
        WeatherStateSnapshot state,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction mesoSlopeDhDxFrac,
        Fraction mesoSlopeDhDzFrac,
        RockiesWeatherOverride effectiveOverride,
        out ShortwaveRadiation shortwave)
    {
        AtmosphereEval eval = EvaluateAtmosphereCore(
            state, xMeters, zMeters, elevAslMeters, worldTime,
            mesoSlopeDhDxFrac, mesoSlopeDhDzFrac,
            computeTendency: true,
            effectiveOverride: effectiveOverride);

        TempC airTempC = eval.LocalAirTempC;
        PressureKpa stationP = ComputeStationPressureKpa(eval.SeaLevelPressureKpa, elevAslMeters, airTempC);
        Fraction solar = ComputeSlopeSolarFrac(
            eval.DayOfYear, eval.HourOfDay, stationP, eval.CloudCoverFrac,
            normalXFrac, normalYFrac, normalZFrac, out shortwave);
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
    public bool HasSpatialVariationAt(
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;
        if (effOverride == RockiesWeatherOverride.SummerMonsoonStorm)
            return true;
        if (effOverride != RockiesWeatherOverride.Auto)
            return false;

        Fraction absDays = WorldTimeToAbsDays(s, worldTime);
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
        Meter? zMeters = null,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;
        if (effOverride != RockiesWeatherOverride.Auto)
        {
            passageTime = searchStart;
            return false;
        }

        Meter xm = xMeters ?? Meter.Zero;
        Meter zm = zMeters ?? Meter.Zero;
        Fraction startAbsDays = WorldTimeToAbsDays(s, searchStart);
        Fraction endAbsDays = WorldTimeToAbsDays(s, searchStart + maxHorizon);
        long cStart = (startAbsDays / FrontCycleDays).FloorToLong() - 1L;
        long cEnd = (endAbsDays / FrontCycleDays).FloorToLong() + 1L;

        for (long c = cStart; c <= cEnd; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (xm.Meters() * p.NormalX + zm.Meters() * p.NormalZ)
                / (p.SpeedMps * SecondsPerDayFrac);
            Fraction localPassageAbsDays = p.OriginPassageAbsDays + spatialDelayDays;
            if (localPassageAbsDays >= startAbsDays && localPassageAbsDays <= endAbsDays)
            {
                passageTime = AbsDaysToWorldTime(s, localPassageAbsDays);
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
        out Meter coreRadiusMeters,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        Fraction absDays = WorldTimeToAbsDays(s, worldTime);
        DecomposeCalendar(absDays, out _, out _, out Fraction hour, out RockiesSeason season);

        bool found = TryFindNearestConvectiveCellCore(
            absDays, hour, season, worldTime, xMeters, zMeters,
            weatherOverride ?? s.Override,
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
        WorldTimeSeconds? worldTime = null,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        RockiesWeatherSample sample = SampleAtCore(
            s,
            worldXMeters,
            worldZMeters,
            surfaceAslMeters,
            worldTime ?? WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds()),
            Fraction.Zero, Fraction.One, Fraction.Zero,
            Fraction.Zero, Fraction.Zero,
            weatherOverride ?? s.Override, out _);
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
        Span<ConvectiveCloudCellInfo> destination,
        RockiesWeatherOverride? weatherOverride = null)
    {
        if (destination.Length == 0)
            return 0;

        WeatherStateSnapshot s = CurrentState;
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;
        Fraction absDays = WorldTimeToAbsDays(s, worldTime);
        DecomposeCalendar(absDays, out _, out _, out Fraction hour, out RockiesSeason season);

        bool isOverride = effOverride == RockiesWeatherOverride.SummerMonsoonStorm;
        if (!isOverride)
        {
            if (effOverride != RockiesWeatherOverride.Auto || season != RockiesSeason.Summer)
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
        Fraction tDaySec = (hour - Fraction.Of(12.0)) * SecondsPerHourFrac;

        // 1. Primary summer monsoon storm cells on active monsoon days, seeded stochastically across
        //    translationally homogeneous convective tiles (zero special (0, 0) origin anchor).
        MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
        if (monsoon.IsActive)
        {
            Fraction durHr = Fraction.Max(Fraction.Of(0.95), monsoon.DurationHours * Fraction.Of(1.35));
            Fraction midHr = monsoon.StartHour + HalfFrac * monsoon.DurationHours;
            Fraction startHr = Fraction.Max(Fraction.Of(12.1), midHr - durHr * Fraction.Of(0.48));
            Fraction ageU = (hour - startHr) / durHr;
            if (ageU > Fraction.Zero && ageU < Fraction.One)
            {
                Fraction dtFromMidSec = (hour - midHr) * SecondsPerHourFrac;
                Fraction advXPrimary = worldXMeters.Meters() - steerVx * dtFromMidSec;
                Fraction advZPrimary = worldZMeters.Meters() - steerVz * dtFromMidSec;
                long pBaseTx = (advXPrimary / PrimaryMonsoonTileSpanMeters).FloorToLong();
                long pBaseTz = (advZPrimary / PrimaryMonsoonTileSpanMeters).FloorToLong();

                // Tile span 10 km -> +/-4 tiles covers > 40 km (> 35 km search radius).
                for (long tz = pBaseTz - 4L; tz <= pBaseTz + 4L; tz++)
                {
                    for (long tx = pBaseTx - 4L; tx <= pBaseTx + 4L; tx++)
                    {
                        ComputePrimaryMonsoonTileCenter(
                            absDayIdx, tx, tz, steerVx, steerVz, dtFromMidSec,
                            out Fraction cx, out Fraction cz);
                        TryInsertConvectiveCloudCell(
                            destination, ref count, worldXMeters, worldZMeters, maxDistSq,
                            cx, cz,
                            coreRadiusM: Fraction.Of(2400.0),
                            ageU: ageU,
                            peakMmPerHour: monsoon.PeakMmPerHour);
                    }
                }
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
    /// matching <see cref="SampleAt(Meter, Meter, Meter, WorldTimeSeconds, RockiesWeatherOverride?)"/> 1:1.
    /// Returns false when weather is locked to a non-Auto override or no cold front is active.
    /// </summary>
    public bool TryGetActiveColdFrontGeometry(
        Meter worldXMeters,
        Meter worldZMeters,
        WorldTimeSeconds worldTime,
        out ColdFrontCloudGeometry front,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;
        if (effOverride != RockiesWeatherOverride.Auto)
        {
            front = default;
            return false;
        }

        Fraction absDays = WorldTimeToAbsDays(s, worldTime);
        long cCenter = (absDays / FrontCycleDays).FloorToLong();
        Fraction bestActivity = Fraction.Zero;
        ColdFrontCloudGeometry best = default;

        for (long c = cCenter - 1L; c <= cCenter + 1L; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (worldXMeters.Meters() * p.NormalX + worldZMeters.Meters() * p.NormalZ)
                / (p.SpeedMps * SecondsPerDayFrac);
            Fraction dtHr = (absDays - p.OriginPassageAbsDays - spatialDelayDays) * Fraction.Of(24.0);
            if (dtHr <= -p.PreHours || dtHr >= p.PostHours + Fraction.Of(10.0))
                continue;

            Fraction coldOut = Fraction.One - SmoothStepFrac(p.PostHours, p.PostHours + Fraction.Of(10.0), dtHr);
            Fraction activity = SmoothStepFrac(-p.PreHours, -p.PreHours + Fraction.Of(3.0), dtHr) * coldOut;
            if (activity > bestActivity)
            {
                bestActivity = activity;
                Fraction dtSec = dtHr * SecondsPerHourFrac;
                Meter signedDistMeters = Meter.Meters(-dtSec * p.SpeedMps);
                best = new ColdFrontCloudGeometry(
                    normalXFrac: p.NormalX,
                    normalZFrac: p.NormalZ,
                    signedDistMeters: signedDistMeters,
                    preDurationSeconds: WorldSeconds.Seconds(p.PreHours * SecondsPerHourFrac),
                    postDurationSeconds: WorldSeconds.Seconds(p.PostHours * SecondsPerHourFrac),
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
    public Fraction SampleChinookWeightAt(
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;
        Fraction absDays = WorldTimeToAbsDays(s, worldTime);
        DecomposeCalendar(absDays, out _, out Fraction doy, out _, out _);
        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, Meter.Zero, Meter.Zero, effOverride);
        return EvaluateChinookAt(absDays, doy, cf.ActivityFrac, effOverride).WeightFrac;
    }

    /// <summary>
    /// Pure read-only O(1) deterministic 40 deg N lunar ephemeris, phase, Krisciunas-Schaefer (1991)
    /// opposition-surge moonlight brightness, and Local Sidereal Time at <paramref name="worldTime"/>
    /// anchored to this weather model's start calendar date.
    /// </summary>
    public LunarState SampleLunarStateAt(WorldTimeSeconds worldTime)
    {
        WeatherStateSnapshot s = CurrentState;
        return ComputeLunarStateFromAbsDays(WorldTimeToAbsDays(s, worldTime), DefaultAstronomyBaseYear);
    }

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
            + worldTime.Seconds() / SecondsPerDayFrac;
        return ComputeLunarStateFromAbsDays(absDays, year);
    }

    /// <summary>
    /// Lagged rain plus melt at the specified altitude. This supplies a weather
    /// diagnostic, independent of the ground storage and discharge calculations.
    /// </summary>
    public PrecipRateMmPerHour SampleLiquidInputMmPerHour(Meter elevAslMeters)
    {
        WeatherStateSnapshot s = CurrentState;
        Fraction Rate(int i) => s.RoutedMeltMmPerHour[i] + s.RoutedRainMmPerHour[i];
        for (int b = 1; b < SnowLutElevBands; b++)
        {
            if (elevAslMeters > BandElevsMeters[b]) continue;
            Fraction t = ((elevAslMeters - BandElevsMeters[b-1]) /
                (BandElevsMeters[b] - BandElevsMeters[b-1])).Limit01();
            return MikeSurvival.Model.PrecipRateMmPerHour.MmPerHour(Rate(b-1)*(Fraction.One-t)+Rate(b)*t);
        }
        return MikeSurvival.Model.PrecipRateMmPerHour.MmPerHour(Rate(SnowLutElevBands-1));
    }

    /// <summary>
    /// Sturm et al. (2010) Alpine snowpack bulk density (kg/m^3) from depth, day of year, and air temperature,
    /// transitioning smoothly across freeze/thaw [-1.5 C, +3.0 C] and keeping early-autumn storms as fresh pack.
    /// </summary>
    public Fraction ComputeSnowBulkDensityKgPerM3(
        Meter snowDepthMeters,
        Fraction dayOfYear,
        TempC airTempC)
    {
        Fraction rho0 = Fraction.Of(223.7);
        Fraction rhoMax = Fraction.Of(597.5);
        Fraction k1PerCm = Fraction.Of(0.0012);
        Fraction k2PerDay = Fraction.Of(0.0038);

        Fraction wrappedDoy = WrapDayOfYear(dayOfYear);
        Fraction depthCm = Fraction.Max(Fraction.Zero, snowDepthMeters.Meters()) * Fraction.Of(100.0);
        Fraction doyStar;
        if (wrappedDoy >= Fraction.Of(230.0))
            doyStar = wrappedDoy - DaysPerYearFrac;
        else if (wrappedDoy > Fraction.Of(200.0))
            doyStar = LerpFrac(wrappedDoy, wrappedDoy - DaysPerYearFrac, SmoothStepFrac(Fraction.Of(200.0), Fraction.Of(230.0), wrappedDoy));
        else
            doyStar = wrappedDoy;

        Fraction expArg = Fraction.Max(Fraction.Zero, k1PerCm * depthCm + k2PerDay * doyStar);
        Fraction sturmDensity = rho0 + (rhoMax - rho0) * (Fraction.One - (-expArg).Exp());

        Fraction tempC = airTempC.Celsius();
        Fraction meltProgress = SmoothStepFrac(Fraction.Of(-1.5), Fraction.Of(3.0), tempC);
        Fraction seasonWeight = SmoothStepFrac(Fraction.Of(85.0), Fraction.Of(95.0), wrappedDoy)
            * (Fraction.One - SmoothStepFrac(Fraction.Of(210.0), Fraction.Of(240.0), wrappedDoy));
        Fraction ripeTarget = Fraction.Max(
            sturmDensity,
            Fraction.Max(Fraction.Of(400.0), sturmDensity + Fraction.Of(35.0) * meltProgress))
            .LimitTo(Fraction.Of(400.0), Fraction.Of(500.0));
        Fraction blended = LerpFrac(sturmDensity, ripeTarget, meltProgress * seasonWeight);

        return blended.LimitTo(rho0, rhoMax);
    }

    /// <summary>Formats current simulation calendar timestamp, e.g. "Yr 1 May 04 14:30".</summary>
    public string FormatDateTimeLabel()
    {
        WeatherStateSnapshot s = CurrentState;
        int doyInt = Math.Clamp(s.CurrentDayOfYear.FloorToInt(), 1, 365);
        int remaining = doyInt;
        int monthIndex = 0;
        while (monthIndex < 11 && remaining > MonthDays[monthIndex])
        {
            remaining -= MonthDays[monthIndex];
            monthIndex++;
        }

        int totalMinutes = Math.Clamp((s.CurrentHourOfDay.Hours() * Fraction.Of(60.0) + Fraction.Of(1e-6)).FloorToInt(), 0, 1439);
        int hour = totalMinutes / 60;
        int minute = totalMinutes % 60;

        return string.Format(
            CultureInfo.InvariantCulture,
            "Yr {0} {1} {2:00} {3:00}:{4:00}",
            s.YearNumber,
            MonthNames[monthIndex],
            remaining,
            hour,
            minute);
    }

    /// <summary>Tetens saturation vapor pressure over liquid water (kPa).</summary>
    public static PressureKpa ComputeSaturationVaporPressureWaterKpa(TempC tempC)
    {
        Fraction tc = tempC.Celsius();
        Fraction es = TetensE0Kpa * (TetensWaterA * tc / (tc + TetensWaterB)).Exp();
        return PressureKpa.Kpa(Fraction.Max(MinVaporKpa, es));
    }

    /// <summary>
    /// Computes the canonical USGS Water Year spin-up start day (Oct 1, DOY 274) relative to Day 0.
    /// </summary>
    public static long ComputeWaterYearStartDay(Fraction day0DayOfYear, bool requireFullPriorWaterYear = false)
    {
        int doy0 = day0DayOfYear.FloorToInt();
        int daysSinceLastOct1 = doy0 >= UsgsWaterYearStartDayOfYear
            ? (doy0 - UsgsWaterYearStartDayOfYear)
            : (doy0 + 365 - UsgsWaterYearStartDayOfYear);

        if (requireFullPriorWaterYear)
            return -(daysSinceLastOct1 + 365);

        return daysSinceLastOct1 < 120 ? -(daysSinceLastOct1 + 365) : -daysSinceLastOct1;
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

    private static Meter[] BuildBandElevations()
    {
        var bands = new Meter[SnowLutElevBands];
        Meter span = SnowLutMaxElevMeters - SnowLutMinElevMeters;
        Fraction denom = Fraction.Of(SnowLutElevBands - 1);
        for (int b = 0; b < SnowLutElevBands; b++)
            bands[b] = SnowLutMinElevMeters + span * (Fraction.Of(b) / denom);
        return bands;
    }

    private static ChannelBasis[] BuildChannelBases() => new[]
    {
        // 0: OpenFlat
        new ChannelBasis(Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One, Fraction.One, Fraction.One, Fraction.One),
        // 1: OpenSouth (25 deg south-facing, +Z = South)
        new ChannelBasis(Fraction.Zero, Cos25Frac, Sin25Frac, Fraction.One, Fraction.One, Fraction.One, Fraction.One),
        // 2: OpenNorth (25 deg north-facing, -Z = North)
        new ChannelBasis(Fraction.Zero, Cos25Frac, -Sin25Frac, Fraction.One, Fraction.One, Fraction.One, Fraction.One),
        // 3: OpenEast (25 deg east-facing, +X = East, morning sun)
        new ChannelBasis(Sin25Frac, Cos25Frac, Fraction.Zero, Fraction.One, Fraction.One, Fraction.One, Fraction.One),
        // 4: OpenWest (25 deg west-facing, -X = West, warm afternoon sun)
        new ChannelBasis(-Sin25Frac, Cos25Frac, Fraction.Zero, Fraction.One, Fraction.One, Fraction.One, Fraction.One),
        // 5: CanopyShaded (flat under dense subalpine conifer canopy)
        new ChannelBasis(Fraction.Zero, Fraction.One, Fraction.Zero, CanopySolarTransmittanceFrac, CanopyDiffuseSkyViewFrac, CanopyWindAttenuationFrac, CanopySnowInterceptionPassFrac),
    };

    private static Fraction WrapDayOfYear(Fraction rawDoy)
    {
        Fraction shifted = rawDoy - Fraction.One;
        Fraction wrapped = shifted - (shifted / DaysPerYearFrac).Floor() * DaysPerYearFrac;
        if (wrapped >= DaysPerYearFrac || wrapped < Fraction.Zero)
            wrapped = Fraction.Zero;
        return wrapped + Fraction.One;
    }

    private static Fraction WrapHourOfDay(Fraction rawHour)
    {
        Fraction wrapped = rawHour - (rawHour / Fraction.Of(24.0)).Floor() * Fraction.Of(24.0);
        if (wrapped >= Fraction.Of(24.0) || wrapped < Fraction.Zero)
            wrapped = Fraction.Zero;
        return wrapped;
    }

    private static Fraction WorldTimeToAbsDays(
        Fraction startDayOfYear,
        Fraction startHourOfDay,
        Fraction hourScrubOffsetHours,
        WorldTimeSeconds worldTime)
    {
        Fraction absHours = (startDayOfYear - Fraction.One) * Fraction.Of(24.0)
            + startHourOfDay
            + hourScrubOffsetHours
            + worldTime.Seconds() / SecondsPerHourFrac;
        return absHours / Fraction.Of(24.0);
    }

    private static Fraction WorldTimeToAbsDays(WeatherStateSnapshot s, WorldTimeSeconds worldTime)
        => WorldTimeToAbsDays(s.StartDayOfYear, s.StartHourOfDay, s.HourScrubOffsetHours, worldTime);

    private static WorldTimeSeconds AbsDaysToWorldTime(WeatherStateSnapshot s, Fraction absDays)
    {
        Fraction startAbsDays = (s.StartDayOfYear - Fraction.One)
            + (s.StartHourOfDay + s.HourScrubOffsetHours) / Fraction.Of(24.0);
        return WorldTimeSeconds.Seconds((absDays - startAbsDays) * SecondsPerDayFrac);
    }

    private static void DecomposeCalendar(
        Fraction absDays,
        out int yearNumber,
        out Fraction doy,
        out Fraction hour,
        out RockiesSeason season)
    {
        long yearIdx = (absDays / DaysPerYearFrac).FloorToLong();
        Fraction daysInYear = absDays - Fraction.Of(yearIdx) * DaysPerYearFrac;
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

    private void ComputePrimaryMonsoonTileCenter(
        long absDayIdx,
        long tx,
        long tz,
        Fraction steerVx,
        Fraction steerVz,
        Fraction dtFromMidSec,
        out Fraction cx,
        out Fraction cz)
    {
        Fraction rx = HashTileUnit(_seed, absDayIdx, tx, tz, 6102);
        Fraction rz = HashTileUnit(_seed, absDayIdx, tx, tz, 6103);
        Fraction x0 = (Fraction.Of(tx) + Fraction.Of(0.15) + Fraction.Of(0.70) * rx) * PrimaryMonsoonTileSpanMeters;
        Fraction z0 = (Fraction.Of(tz) + Fraction.Of(0.15) + Fraction.Of(0.70) * rz) * PrimaryMonsoonTileSpanMeters;
        cx = x0 + steerVx * dtFromMidSec;
        cz = z0 + steerVz * dtFromMidSec;
    }

    private TempC SampleAirTempFromSnapshot(WeatherStateSnapshot s, Meter elevAslMeters)
    {
        Fraction elevDiffM = elevAslMeters.Meters() - BaseElevAslMeters.Meters();
        return TempC.C(s.BaseTempC - s.LapseRateCPerKm * elevDiffM * Fraction.Of(0.001));
    }

    private Fraction SampleSlopeSolarFromSnapshot(
        WeatherStateSnapshot s,
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ,
        Meter elevAslMeters,
        Fraction directTransmittance,
        Fraction diffuseTransmittance)
    {
        ComputeSlopeSolarComponentsFromSnapshot(
            s, normalX, normalY, normalZ, elevAslMeters,
            out Fraction directSlope, out Fraction diffuseSlope, out _);
        return directSlope * directTransmittance + diffuseSlope * diffuseTransmittance;
    }

    private void ComputeSlopeSolarComponentsFromSnapshot(
        WeatherStateSnapshot s,
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ,
        Meter elevAslMeters,
        out Fraction directSlopeWPerM2,
        out Fraction diffuseSlopeWPerM2,
        out Fraction globalHorizontalWPerM2)
    {
        if (s.SunDirY <= Fraction.Zero)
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

        TempC localTempC = SampleAirTempFromSnapshot(s, elevAslMeters);
        PressureKpa stationP = ComputeStationPressureKpa(s.SeaLevelPressureKpa, elevAslMeters, localTempC);
        Fraction clearDirect = ComputeClearSkyDirectFrac(stationP, s.SunDirY, s.EccentricityFactor);

        Fraction cloud = s.CloudCoverFrac.Limit01();
        Fraction cloudTrans = Fraction.One - Fraction.Of(0.74) * cloud.Pow(Fraction.Of(1.5));
        Fraction directNormal = clearDirect * cloudTrans;
        Fraction cosInc = Fraction.Max(Fraction.Zero, nx * s.SunDirX + ny * s.SunDirY + nz * s.SunDirZ);

        Fraction clearHorizontal = clearDirect * s.SunDirY;
        Fraction diffuseHorizontal = clearHorizontal * (Fraction.Of(0.14) * (Fraction.One - Fraction.Of(0.35) * cloud) + Fraction.Of(0.22) * cloud * cloudTrans);
        Fraction skyViewFrac = HalfFrac * (Fraction.One + ny.LimitTo(Fraction.Of(-1.0), Fraction.One));

        directSlopeWPerM2 = directNormal * cosInc;
        diffuseSlopeWPerM2 = diffuseHorizontal * skyViewFrac;
        globalHorizontalWPerM2 = directNormal * s.SunDirY + diffuseHorizontal;
    }

    private static LunarState ComputeLunarStateFromAbsDays(Fraction absDays, int baseYear)
    {
        // Meeus (1998) Ch. 7 exact Gregorian Jan 1 00:00 UT offset from J2000.0 (JD 2451545.0).
        int y = baseYear - 1;
        int a = y >= 0 ? y / 100 : (y - 99) / 100;
        int b = 2 - a + (a >= 0 ? a / 4 : (a - 3) / 4);
        Fraction jdJan1FromJ2000 =
            (Fraction.Of(365.25) * Fraction.Of(y + 4716)).Floor()
            + Fraction.Of(428)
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

        Fraction latRad = LatitudeDeg * DegToRadFrac;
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
        Fraction coldAdvC = Fraction.Of(6.2) + Fraction.Of(3.6) * rTemp; // -6.2 to -9.8 C cold sector
        Fraction preWindMps = Fraction.Of(9.5) + Fraction.Of(4.0) * rWind;
        Fraction postWindMps = Fraction.Of(12.0) + Fraction.Of(5.0) * rWind;

        Fraction preTowardDeg = Fraction.Of(38.0) + Fraction.Of(16.0) * rAz;
        Fraction veerDeg = Fraction.Of(88.0) + Fraction.Of(16.0) * rAz;
        Fraction preAzRad = preTowardDeg * DegToRadFrac;
        Fraction postAzRad = (preTowardDeg + veerDeg) * DegToRadFrac;

        Fraction frontAzRad = (Fraction.Of(102.0) + Fraction.Of(20.0) * rAz) * DegToRadFrac;
        Fraction normalX = frontAzRad.Sin();
        Fraction normalZ = -frontAzRad.Cos();
        Fraction speedMps = Fraction.Of(10.0) + Fraction.Of(5.0) * rWind;

        Fraction squallPeak = season == RockiesSeason.Summer
            ? Fraction.Of(1.1) + Fraction.Of(1.0) * rSquall
            : Fraction.Of(2.6) + Fraction.Of(3.8) * rSquall;

        p = new FrontCycleParams(
            originPassageAbsDays, preHours, postHours, pressureDropKpa,
            warmAdvC, coldAdvC, preWindMps, postWindMps,
            preAzRad, postAzRad, normalX, normalZ, speedMps, squallPeak);
        return true;
    }

    private ColdFrontContribution EvaluateColdFrontAt(
        Fraction absDays,
        Meter xMeters,
        Meter zMeters,
        RockiesWeatherOverride effectiveOverride)
    {
        if (effectiveOverride != RockiesWeatherOverride.Auto)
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
                / (p.SpeedMps * SecondsPerDayFrac);
            Fraction dtHr = (absDays - p.OriginPassageAbsDays - spatialDelayDays) * Fraction.Of(24.0);
            if (dtHr <= -p.PreHours || dtHr >= p.PostHours + Fraction.Of(10.0))
                continue;

            Fraction fallCurve = SmoothStepFrac(-p.PreHours, Fraction.Zero, dtHr);
            Fraction reboundCurve = SmoothStepFrac(Fraction.Zero, p.PostHours, dtHr);
            Fraction ridgeDecay = Fraction.One - SmoothStepFrac(p.PostHours + Fraction.Of(2.0), p.PostHours + Fraction.Of(10.0), dtHr);
            Fraction deltaSlp = (-p.PressureDropKpa) * fallCurve * (Fraction.One - reboundCurve)
                              + (p.PressureDropKpa * Fraction.Of(0.20)) * reboundCurve * ridgeDecay;
            totalDeltaSlp = totalDeltaSlp + deltaSlp;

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

                Fraction azRad = LerpFrac(p.PreTowardAzRad, p.PostTowardAzRad, frontPlunge);
                Fraction dirX = azRad.Sin();
                Fraction dirZ = -azRad.Cos();
                Fraction windMps = LerpFrac(p.PreWindMps, p.PostWindMps, frontPlunge);

                Fraction preBand = SmoothStepFrac(-p.PreHours * Fraction.Of(0.65), Fraction.Of(-0.5), dtHr)
                                 * (Fraction.One - SmoothStepFrac(Fraction.Of(1.4), Fraction.Of(4.5), dtHr));
                Fraction postClear = SmoothStepFrac(Fraction.Of(2.0), Fraction.Of(6.0), dtHr) * coldOut;
                Fraction cloudTarget = LerpFrac(Fraction.Of(0.92), Fraction.Of(0.20), postClear);
                Fraction cloudBlend = Fraction.Max(preBand, postClear * Fraction.Of(0.75));
                Fraction rhTarget = LerpFrac(Fraction.Of(0.88), Fraction.Of(0.46), postClear);
                Fraction rhBlend = Fraction.Max(preBand, postClear * Fraction.Of(0.65));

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

    private ChinookContribution EvaluateChinookAt(
        Fraction absDays,
        Fraction doy,
        Fraction frontActivity,
        RockiesWeatherOverride effectiveOverride)
    {
        Fraction azRad = Fraction.Of(100.0) * DegToRadFrac;
        Fraction dirX = azRad.Sin();
        Fraction dirZ = -azRad.Cos();

        if (effectiveOverride == RockiesWeatherOverride.ChinookWindstorm)
        {
            return new ChinookContribution(
                weightFrac: Fraction.One,
                deltaTempC: Fraction.Of(12.5),
                targetRhFrac: Fraction.Of(0.17),
                targetWindMps: Fraction.Of(19.0),
                deltaSlpKpa: Fraction.Of(-0.48),
                windDirX: dirX,
                windDirZ: dirZ);
        }

        if (effectiveOverride != RockiesWeatherOverride.Auto)
            return default;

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
            Fraction durHours = Fraction.Of(8.0) + Fraction.Of(12.0) * rDur;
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
                    deltaTempC: Fraction.Of(10.5) + Fraction.Of(4.0) * rAmp,
                    targetRhFrac: Fraction.Of(0.21) - Fraction.Of(0.07) * rAmp,
                    targetWindMps: Fraction.Of(16.5) + Fraction.Of(5.5) * rAmp,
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

        Fraction anvilShift = coreRadiusMeters * Fraction.Of(0.45);
        Fraction adx = dx - ConvectiveSteerDirX * anvilShift;
        Fraction adz = dz - ConvectiveSteerDirZ * anvilShift;
        Fraction rAnvil = (adx * adx + adz * adz).Sqrt();
        Fraction rOverAnvil = rAnvil / (coreRadiusMeters * Fraction.Of(1.7));
        Fraction gAnvil = (-(rOverAnvil * rOverAnvil)).Exp();

        Fraction cellCloudBlend = Fraction.Max(
            wCumulus * gCloud,
            Fraction.Max(wMature * gCloud, wAnvil * gAnvil));
        if (cellCloudBlend > maxCloudBlend)
        {
            maxCloudBlend = cellCloudBlend;
            maxCloudTarget = Fraction.Of(0.84) + Fraction.Of(0.11) * wMature;
        }

        Fraction cellRhBlend = Fraction.Max(
            wCumulus * gCloud * HalfFrac,
            Fraction.Max(wMature * gCloud, wAnvil * gAnvil * Fraction.Of(0.75)));
        if (cellRhBlend > maxRhBlend)
        {
            maxRhBlend = cellRhBlend;
            maxRhTarget = Fraction.Of(0.82) + Fraction.Of(0.08) * wMature;
        }

        totalDeltaSlpKpa = totalDeltaSlpKpa
            - Fraction.Of(0.14) * wCumulus * gCloud
            + Fraction.Of(0.18) * wMature * gCore;

        Fraction maturePrecip = peakMmPerHour * wMature * gCore;
        Fraction anvilPrecip = anvilRateMmPerHour * wAnvil * gAnvil;
        Fraction cellPrecip = Fraction.Max(maturePrecip, anvilPrecip);
        if (cellPrecip > maxPrecipMmH)
            maxPrecipMmH = cellPrecip;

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

        Fraction rOverCp = r / (coreRadiusMeters * Fraction.Of(1.35));
        Fraction gColdPool = (-(rOverCp * rOverCp)).Exp();
        Fraction cellColdPool = (-peakColdPoolC) * (wMature * gColdPool + Fraction.Of(0.28) * wAnvil * gAnvil);
        if (cellColdPool < minColdPoolDeltaC)
            minColdPoolDeltaC = cellColdPool;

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
                if (rLead > Fraction.One)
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

        Fraction stageFootprint = ageU < Fraction.Of(0.26)
            ? wCumulus * gCloud
            : (ageU < Fraction.Of(0.72) ? wMature * Fraction.Max(gCloud, gCore) : wAnvil * gAnvil);
        if (stageFootprint > bestStageWeight && stageFootprint > Fraction.Of(0.05))
        {
            bestStageWeight = stageFootprint;
            bestStage = ClassifyConvectiveStage(ageU);
        }
    }

    private ConvectiveContribution EvaluateConvectiveAt(
        Fraction absDays,
        Fraction hour,
        RockiesSeason season,
        WorldTimeSeconds worldTime,
        Meter xMeters,
        Meter zMeters,
        TempC ambientTempC,
        RockiesWeatherOverride effectiveOverride)
    {
        bool isOverride = effectiveOverride == RockiesWeatherOverride.SummerMonsoonStorm;
        if (!isOverride)
        {
            if (effectiveOverride != RockiesWeatherOverride.Auto || season != RockiesSeason.Summer)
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
            Fraction cycleSec = Fraction.Of(5400.0);
            Fraction peakOffsetSec = Fraction.Of(2592.0);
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
            Fraction tDaySec = (hour - Fraction.Of(12.0)) * SecondsPerHourFrac;

            // 1. Primary summer monsoon storm cells on active monsoon days, seeded stochastically across
            //    translationally homogeneous convective tiles (zero special (0, 0) origin anchor).
            MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
            if (monsoon.IsActive)
            {
                Fraction durHr = Fraction.Max(Fraction.Of(0.95), monsoon.DurationHours * Fraction.Of(1.35));
                Fraction midHr = monsoon.StartHour + HalfFrac * monsoon.DurationHours;
                Fraction startHr = Fraction.Max(Fraction.Of(12.1), midHr - durHr * Fraction.Of(0.48));
                Fraction ageU = (hour - startHr) / durHr;
                if (ageU > Fraction.Zero && ageU < Fraction.One)
                {
                    Fraction dtFromMidSec = (hour - midHr) * SecondsPerHourFrac;
                    Fraction advXPrimary = xMeters.Meters() - steerVx * dtFromMidSec;
                    Fraction advZPrimary = zMeters.Meters() - steerVz * dtFromMidSec;
                    long pBaseTx = (advXPrimary / PrimaryMonsoonTileSpanMeters).FloorToLong();
                    long pBaseTz = (advZPrimary / PrimaryMonsoonTileSpanMeters).FloorToLong();
                    Fraction peakCp = Fraction.Of(5.5) + Fraction.Of(3.5) * HashLongUnit(_seed, absDayIdx, 6101);

                    for (long tz = pBaseTz - 1L; tz <= pBaseTz + 1L; tz++)
                    {
                        for (long tx = pBaseTx - 1L; tx <= pBaseTx + 1L; tx++)
                        {
                            ComputePrimaryMonsoonTileCenter(
                                absDayIdx, tx, tz, steerVx, steerVz, dtFromMidSec,
                                out Fraction cx, out Fraction cz);
                            AccumulateConvectiveCell(
                                xMeters, zMeters, cx, cz,
                                coreRadiusMeters: Fraction.Of(2400.0),
                                ageU: ageU,
                                peakMmPerHour: monsoon.PeakMmPerHour,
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

                    Fraction durHr = Fraction.Of(0.85) + Fraction.Of(0.55) * rDur;
                    Fraction startHr = Fraction.Of(12.4) + (Fraction.Of(18.7) - durHr - Fraction.Of(12.4)) * rStart;
                    Fraction ageU = (hour - startHr) / durHr;
                    if (ageU <= Fraction.Zero || ageU >= Fraction.One)
                        continue;

                    Fraction cx = (Fraction.Of(tx) + Fraction.Of(0.2) + Fraction.Of(0.6) * rx) * ConvectiveTileSpanMeters + steerVx * tDaySec;
                    Fraction cz = (Fraction.Of(tz) + Fraction.Of(0.2) + Fraction.Of(0.6) * rz) * ConvectiveTileSpanMeters + steerVz * tDaySec;
                    Fraction radiusM = Fraction.Of(1500.0) + Fraction.Of(1300.0) * rRad;
                    Fraction peakRate = Fraction.Of(16.0) + Fraction.Of(29.0) * (rPeak * rPeak);
                    Fraction peakCp = Fraction.Of(4.5) + Fraction.Of(5.0) * rPeak;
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
        Fraction hour,
        RockiesSeason season,
        WorldTimeSeconds worldTime,
        Meter xMeters,
        Meter zMeters,
        RockiesWeatherOverride effectiveOverride,
        out Fraction bestCx,
        out Fraction bestCz,
        out ConvectiveStage bestStage,
        out Fraction bestRadius)
    {
        bestCx = Fraction.Zero;
        bestCz = Fraction.Zero;
        bestStage = ConvectiveStage.None;
        bestRadius = Fraction.Zero;

        bool isOverride = effectiveOverride == RockiesWeatherOverride.SummerMonsoonStorm;
        if (!isOverride && (effectiveOverride != RockiesWeatherOverride.Auto || season != RockiesSeason.Summer))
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
            ConvectiveStage st = ClassifyConvectiveStage(ageU);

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
        Fraction tDaySec = (hour - Fraction.Of(12.0)) * SecondsPerHourFrac;
        MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
        if (monsoon.IsActive)
        {
            Fraction durHr = Fraction.Max(Fraction.Of(0.95), monsoon.DurationHours * Fraction.Of(1.35));
            Fraction midHr = monsoon.StartHour + HalfFrac * monsoon.DurationHours;
            Fraction startHr = Fraction.Max(Fraction.Of(12.1), midHr - durHr * Fraction.Of(0.48));
            Fraction ageU = (hour - startHr) / durHr;
            if (ageU > Fraction.Zero && ageU < Fraction.One)
            {
                Fraction dtFromMidSec = (hour - midHr) * SecondsPerHourFrac;
                Fraction advXPrimary = xMeters.Meters() - steerVx * dtFromMidSec;
                Fraction advZPrimary = zMeters.Meters() - steerVz * dtFromMidSec;
                long pBaseTx = (advXPrimary / PrimaryMonsoonTileSpanMeters).FloorToLong();
                long pBaseTz = (advZPrimary / PrimaryMonsoonTileSpanMeters).FloorToLong();
                ConvectiveStage st = ClassifyConvectiveStage(ageU);

                for (long tz = pBaseTz - 1L; tz <= pBaseTz + 1L; tz++)
                {
                    for (long tx = pBaseTx - 1L; tx <= pBaseTx + 1L; tx++)
                    {
                        ComputePrimaryMonsoonTileCenter(
                            absDayIdx, tx, tz, steerVx, steerVz, dtFromMidSec,
                            out Fraction cx, out Fraction cz);
                        Fraction dx = xMeters.Meters() - cx;
                        Fraction dz = zMeters.Meters() - cz;
                        Fraction dSq = dx * dx + dz * dz;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            bestCx = cx;
                            bestCz = cz;
                            bestStage = st;
                            bestRadius = Fraction.Of(2400.0);
                            found = true;
                        }
                    }
                }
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
                    bestStage = ClassifyConvectiveStage(ageU);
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
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride effectiveOverride)
    {
        DecomposeCalendar(absDays, out _, out Fraction doy, out Fraction hour, out RockiesSeason season);

        Fraction p1 = ModelMath.HashUnit(_seed, 951) * TwoPiFrac;
        Fraction p2 = ModelMath.HashUnit(_seed, 952) * TwoPiFrac;
        Fraction baseWaveKpa = effectiveOverride == RockiesWeatherOverride.Auto
            ? Fraction.Of(0.28) * (TwoPiFrac * absDays / Fraction.Of(6.7) + p1).Sin()
              + Fraction.Of(0.16) * (TwoPiFrac * absDays / Fraction.Of(13.9) + p2).Sin()
            : Fraction.Zero;

        Fraction overrideDeltaKpa = effectiveOverride switch
        {
            RockiesWeatherOverride.ClearWarm => Fraction.Of(0.65),
            RockiesWeatherOverride.WinterSnowstorm => Fraction.Of(-0.85),
            RockiesWeatherOverride.SpringUpslopeStorm => Fraction.Of(-1.05),
            RockiesWeatherOverride.AlpineBlizzard => Fraction.Of(-1.35),
            RockiesWeatherOverride.WindyRidge => Fraction.Of(-0.45),
            RockiesWeatherOverride.FreezingNight => Fraction.Of(0.55),
            _ => Fraction.Zero,
        };

        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, xMeters, zMeters, effectiveOverride);
        ChinookContribution ch = EvaluateChinookAt(absDays, doy, cf.ActivityFrac, effectiveOverride);
        ConvectiveContribution cv = EvaluateConvectiveAt(absDays, hour, season, worldTime, xMeters, zMeters, TempC.C(10.0), effectiveOverride);

        Fraction slpKpa = StandardSeaLevelPressureKpa.Kpa()
            + baseWaveKpa
            + overrideDeltaKpa
            + cf.DeltaSlpKpa
            + ch.DeltaSlpKpa * ch.WeightFrac
            + cv.DeltaSlpKpa;

        return PressureKpa.Kpa(slpKpa.LimitTo(Fraction.Of(94.0), Fraction.Of(106.0)));
    }

    private AtmosphereEval EvaluateAtmosphereCore(
        WeatherStateSnapshot state,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        Fraction mesoSlopeDhDxFrac,
        Fraction mesoSlopeDhDzFrac,
        bool computeTendency,
        RockiesWeatherOverride effectiveOverride)
    {
        return EvaluateAtmosphereFromCalendar(
            startDayOfYear: state.StartDayOfYear,
            startHourOfDay: state.StartHourOfDay,
            hourScrubOffsetHours: state.HourScrubOffsetHours,
            xMeters: xMeters,
            zMeters: zMeters,
            elevAslMeters: elevAslMeters,
            worldTime: worldTime,
            mesoSlopeDhDxFrac: mesoSlopeDhDxFrac,
            mesoSlopeDhDzFrac: mesoSlopeDhDzFrac,
            computeTendency: computeTendency,
            effectiveOverride: effectiveOverride);
    }

    private AtmosphereEval EvaluateAtmosphereFromCalendar(
        Fraction startDayOfYear,
        Fraction startHourOfDay,
        Fraction hourScrubOffsetHours,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        Fraction mesoSlopeDhDxFrac,
        Fraction mesoSlopeDhDzFrac,
        bool computeTendency,
        RockiesWeatherOverride effectiveOverride)
    {
        Fraction worldTimeSec = worldTime.Seconds();
        Fraction absDays = WorldTimeToAbsDays(startDayOfYear, startHourOfDay, hourScrubOffsetHours, worldTime);
        DecomposeCalendar(absDays, out int yearNumber, out Fraction doy, out Fraction hour, out RockiesSeason season);
        Fraction absTimeSec = absDays * SecondsPerDayFrac;

        RockiesWeatherRegime regime;
        Fraction cloudCover;
        Fraction rh;
        Fraction baseWindMps;
        Fraction windDirX;
        Fraction windDirZ;
        Fraction precipMmPerHour;
        Fraction synopticBiasC;

        if (effectiveOverride == RockiesWeatherOverride.Auto)
        {
            long slotIdx = (absTimeSec / SlotDurationSecFrac).FloorToLong();
            ComputeSlotPair(slotIdx, out RegimeSlot prev, out RegimeSlot cur);

            Fraction inSlotSec = absTimeSec - Fraction.Of(slotIdx) * SlotDurationSecFrac;
            Fraction blend = SmoothStepFrac(Fraction.Zero, TransitionDurationSecFrac, inSlotSec);

            regime = cur.Regime;
            cloudCover = LerpFrac(prev.CloudFrac, cur.CloudFrac, blend);
            rh = LerpFrac(prev.RhFrac, cur.RhFrac, blend);
            baseWindMps = LerpFrac(prev.WindMps, cur.WindMps, blend);

            ComputeRegimeWindDirectionFrac(prev.Regime, absDays, worldTimeSec, out Fraction prevDirX, out Fraction prevDirZ);
            ComputeRegimeWindDirectionFrac(cur.Regime, absDays, worldTimeSec, out Fraction curDirX, out Fraction curDirZ);
            windDirX = LerpFrac(prevDirX, curDirX, blend);
            windDirZ = LerpFrac(prevDirZ, curDirZ, blend);

            Fraction curPrecip = ComputeSlotPrecipMmPerHourFrac(cur, inSlotSec);
            Fraction prevPrecip = ComputeSlotPrecipMmPerHourFrac(prev, SlotDurationSecFrac);
            precipMmPerHour = LerpFrac(prevPrecip, curPrecip, blend);
            synopticBiasC = LerpFrac(prev.TempBiasC, cur.TempBiasC, blend);

            Fraction phaseA = ModelMath.HashUnit(_seed, 901) * TwoPiFrac;
            Fraction phaseB = ModelMath.HashUnit(_seed, 902) * TwoPiFrac;
            synopticBiasC = synopticBiasC
                + Fraction.Of(2.3) * (TwoPiFrac * absDays / Fraction.Of(5.4) + phaseA).Sin()
                + Fraction.Of(1.2) * (TwoPiFrac * absDays / Fraction.Of(11.3) + phaseB).Sin();
        }
        else if (effectiveOverride == RockiesWeatherOverride.ClearWarm)
        {
            regime = RockiesWeatherRegime.ClearHigh;
            cloudCover = Fraction.Of(0.08);
            rh = Fraction.Of(0.40);
            baseWindMps = Fraction.Of(3.5);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Of(2.5);
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (effectiveOverride == RockiesWeatherOverride.WinterSnowstorm)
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
        else if (effectiveOverride == RockiesWeatherOverride.SpringUpslopeStorm)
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
        else if (effectiveOverride == RockiesWeatherOverride.SummerMonsoonStorm)
        {
            regime = RockiesWeatherRegime.SummerMonsoonStorm;
            cloudCover = Fraction.Of(0.28);
            rh = Fraction.Of(0.48);
            baseWindMps = Fraction.Of(6.0);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Zero;
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (effectiveOverride == RockiesWeatherOverride.WindyRidge)
        {
            regime = RockiesWeatherRegime.ClearHigh;
            cloudCover = Fraction.Of(0.16);
            rh = Fraction.Of(0.46);
            baseWindMps = Fraction.Of(12.5);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Of(-4.0);
            ComputeRegimeWindDirectionFrac(regime, absDays, worldTimeSec, out windDirX, out windDirZ);
        }
        else if (effectiveOverride == RockiesWeatherOverride.AlpineBlizzard)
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
        else if (effectiveOverride == RockiesWeatherOverride.ChinookWindstorm)
        {
            regime = RockiesWeatherRegime.ChinookWindstorm;
            cloudCover = Fraction.Of(0.22);
            rh = Fraction.Of(0.17);
            baseWindMps = Fraction.Of(19.0);
            precipMmPerHour = Fraction.Zero;
            synopticBiasC = Fraction.Zero;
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
        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, xMeters, zMeters, effectiveOverride);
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
        ChinookContribution ch = EvaluateChinookAt(absDays, doy, cf.ActivityFrac, effectiveOverride);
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
        Fraction annualCos = (TwoPiFrac * (doy - Fraction.Of(18.0)) / DaysPerYearFrac).Cos();
        Fraction annualMeanC = Fraction.Of(1.5) - Fraction.Of(10.0) * annualCos;
        Fraction clearDtrC = Fraction.Of(11.5) - Fraction.Of(2.5) * annualCos;
        Fraction diurnalNorm = ComputeDiurnalWaveFrac(hour);

        Fraction preConvEffectiveDtr = clearDtrC * (Fraction.One - Fraction.Of(0.56) * cloudCover.Limit01());
        Fraction preConvBaseTemp = annualMeanC + synopticBiasC + HalfFrac * preConvEffectiveDtr * diurnalNorm;
        if (effectiveOverride == RockiesWeatherOverride.SummerMonsoonStorm)
            preConvBaseTemp = Fraction.Max(preConvBaseTemp, Fraction.Of(11.5) + HalfFrac * diurnalNorm);
        Fraction preConvLapse = Fraction.Of(6.5);
        TempC preConvLocalTempC = TempC.C(
            preConvBaseTemp - preConvLapse * (elevAslMeters.Meters() - BaseElevAslMeters.Meters()) * Fraction.Of(0.001));

        // 3. 3-Stage Spatial Advected Convective Cells.
        ConvectiveContribution cv = EvaluateConvectiveAt(absDays, hour, season, worldTime, xMeters, zMeters, preConvLocalTempC, effectiveOverride);
        if (cv.CloudBlendFrac > Fraction.Zero)
            cloudCover = Fraction.Max(cloudCover, LerpFrac(cloudCover, cv.CloudTargetFrac, cv.CloudBlendFrac));
        if (cv.RhBlendFrac > Fraction.Zero)
            rh = Fraction.Max(rh, LerpFrac(rh, cv.RhTargetFrac, cv.RhBlendFrac));
        if (cv.PrecipMmPerHour > Fraction.Of(0.5))
        {
            precipMmPerHour = Fraction.Max(precipMmPerHour, cv.PrecipMmPerHour);
            if (effectiveOverride == RockiesWeatherOverride.SummerMonsoonStorm
                || (hour >= Fraction.Of(12.0) && hour <= Fraction.Of(19.0)))
                regime = RockiesWeatherRegime.SummerMonsoonStorm;
        }
        if (cv.CoreWindBlendFrac > Fraction.Zero)
            baseWindMps = Fraction.Max(baseWindMps, LerpFrac(baseWindMps, cv.CoreWindMps, cv.CoreWindBlendFrac));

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

        if (cv.OutflowGustSpeedMps > HalfFrac)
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
        Fraction baseTempC = effectiveOverride switch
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
        Fraction baseWaveKpa = effectiveOverride == RockiesWeatherOverride.Auto
            ? Fraction.Of(0.28) * (TwoPiFrac * absDays / Fraction.Of(6.7) + p1).Sin()
              + Fraction.Of(0.16) * (TwoPiFrac * absDays / Fraction.Of(13.9) + p2).Sin()
            : Fraction.Zero;
        Fraction overrideDeltaKpa = effectiveOverride switch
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
            PressureKpa slpMinus = EvaluateSeaLevelPressureKpaAt(absDays - QuarterHourDaysFrac, xMeters, zMeters, worldTime - quarterHour, effectiveOverride);
            PressureKpa slpPlus = EvaluateSeaLevelPressureKpaAt(absDays + QuarterHourDaysFrac, xMeters, zMeters, worldTime + quarterHour, effectiveOverride);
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

    private WeatherStateSnapshot BuildEvaluatedSnapshot(
        Fraction startDayOfYear,
        Fraction startHourOfDay,
        Fraction hourScrubOffsetHours,
        Second simTimeSeconds,
        Second snowLutIntegratedTimeSeconds,
        Fraction lastTempOffsetC,
        RockiesWeatherOverride weatherOverride,
        Meter[] snowLutSweMeters,
        Fraction[] routedMeltMmPerHour,
        Fraction[] routedRainMmPerHour,
        int snowpackRevision,
        int resetRevision)
    {
        WorldTimeSeconds now = WorldTimeSeconds.Seconds(simTimeSeconds.Seconds());
        AtmosphereEval eval = EvaluateAtmosphereFromCalendar(
            startDayOfYear, startHourOfDay, hourScrubOffsetHours,
            Meter.Zero, Meter.Zero, BaseElevAslMeters, now,
            mesoSlopeDhDxFrac: Fraction.Zero, mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: true,
            effectiveOverride: weatherOverride);

        Fraction gustWind = eval.MeanBaseWindMps;
        Fraction gustDirX = eval.WindDirX;
        Fraction gustDirZ = eval.WindDirZ;
        ApplyKaimalTurbulentGustsFrac(simTimeSeconds.Seconds(), ref gustWind, ref gustDirX, ref gustDirZ);

        Fraction rawAz = Fraction.Atan2(gustDirX, -gustDirZ);
        AngleRad synopticAz = AngleRad.Radians(rawAz < Fraction.Zero ? rawAz + TwoPiFrac : rawAz);

        ComputeSolarDirectionAndEccentricity(
            eval.DayOfYear, eval.HourOfDay,
            out Fraction sunDirX, out Fraction sunDirY, out Fraction sunDirZ, out Fraction ecc);
        PressureKpa baseStationP = ComputeStationPressureKpa(eval.SeaLevelPressureKpa, BaseElevAslMeters, TempC.C(eval.BaseTempC));
        Fraction clearSkyDirect = sunDirY > Fraction.Zero
            ? ComputeClearSkyDirectFrac(baseStationP, sunDirY, ecc)
            : Fraction.Zero;

        Fraction absDays = WorldTimeToAbsDays(startDayOfYear, startHourOfDay, hourScrubOffsetHours, now);
        LunarState lunar = ComputeLunarStateFromAbsDays(absDays, DefaultAstronomyBaseYear);

        return new WeatherStateSnapshot(
            startDayOfYear: startDayOfYear,
            startHourOfDay: startHourOfDay,
            hourScrubOffsetHours: hourScrubOffsetHours,
            simTimeSeconds: simTimeSeconds,
            snowLutIntegratedTimeSeconds: snowLutIntegratedTimeSeconds,
            lastTempOffsetC: lastTempOffsetC,
            weatherOverride: weatherOverride,
            yearNumber: eval.YearNumber,
            currentDayOfYear: eval.DayOfYear,
            currentHourOfDay: HourOfDay.Hours(eval.HourOfDay),
            season: eval.Season,
            currentRegime: eval.Regime,
            baseTempC: eval.BaseTempC,
            lapseRateCPerKm: eval.LapseRateCPerKm,
            eccentricityFactor: ecc,
            cloudCoverFrac: eval.CloudCoverFrac,
            relativeHumidityFrac: eval.RelativeHumidityFrac,
            meanWindSpeedMps: eval.MeanBaseWindMps,
            windSpeedMps: gustWind,
            synopticWindDirX: gustDirX,
            synopticWindDirZ: gustDirZ,
            synopticWindAzimuthRad: synopticAz,
            precipRateMmPerHour: eval.PrecipRateMmPerHour,
            sunDirX: sunDirX,
            sunDirY: sunDirY,
            sunDirZ: sunDirZ,
            clearSkyDirectWPerM2: clearSkyDirect,
            seaLevelPressureKpa: eval.SeaLevelPressureKpa,
            pressureTendencyKpaPerHour: eval.PressureTendencyKpaPerHour,
            frontPhase: eval.FrontPhase,
            convectiveStage: eval.ConvectiveStage,
            graupelFrac: eval.GraupelFrac,
            convectiveFlashDensityPerKm2PerHour: eval.ConvectiveFlashDensityPerKm2PerHour,
            positiveCgFrac: eval.PositiveCgFrac,
            outflowGustFrontSpeedMps: eval.OutflowGustFrontSpeedMps,
            coldPoolTempDeltaC: eval.ColdPoolTempDeltaC,
            chinookWeightFrac: eval.ChinookWeightFrac,
            lunarState: lunar,
            snowLutSweMeters: snowLutSweMeters,
            routedMeltMmPerHour: routedMeltMmPerHour,
            routedRainMmPerHour: routedRainMmPerHour,
            snowpackRevision: snowpackRevision,
            resetRevision: resetRevision);
    }

    private static WeatherStateSnapshot WithRoutedRunoff(
        WeatherStateSnapshot s,
        Fraction[] routedMeltMmPerHour,
        Fraction[] routedRainMmPerHour)
        => new WeatherStateSnapshot(
            s.StartDayOfYear, s.StartHourOfDay, s.HourScrubOffsetHours,
            s.SimTimeSeconds, s.SnowLutIntegratedTimeSeconds, s.LastTempOffsetC, s.Override,
            s.YearNumber, s.CurrentDayOfYear, s.CurrentHourOfDay, s.Season, s.CurrentRegime,
            s.BaseTempC, s.LapseRateCPerKm, s.EccentricityFactor,
            s.CloudCoverFrac, s.RelativeHumidityFrac, s.MeanWindSpeedMps, s.WindSpeedMps,
            s.SynopticWindDirX, s.SynopticWindDirZ, s.SynopticWindAzimuthRad,
            s.PrecipRateMmPerHour, s.SunDirX, s.SunDirY, s.SunDirZ, s.ClearSkyDirectWPerM2,
            s.SeaLevelPressureKpa, s.PressureTendencyKpaPerHour,
            s.FrontPhase, s.ConvectiveStage, s.GraupelFrac,
            s.ConvectiveFlashDensityPerKm2PerHour, s.PositiveCgFrac,
            s.OutflowGustFrontSpeedMps, s.ColdPoolTempDeltaC, s.ChinookWeightFrac,
            s.LunarState,
            s.SnowLutSweMeters, routedMeltMmPerHour, routedRainMmPerHour,
            s.SnowpackRevision, s.ResetRevision);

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
            towardAzDeg = Fraction.Of(252.0) + Fraction.Of(0.6) * driftDeg;
        }
        else if (regime == RockiesWeatherRegime.ChinookWindstorm)
        {
            towardAzDeg = Fraction.Of(100.0) + Fraction.Of(0.25) * driftDeg;
        }
        else if (regime == RockiesWeatherRegime.SummerMonsoonStorm)
        {
            long absDayIdx = absDays.FloorToLong();
            int outflowSalt = unchecked((int)(absDayIdx * 17L) ^ (int)((absDayIdx >> 32) * 16777619L) + 913);
            Fraction baseOutflowDeg = ModelMath.HashUnit(_seed, outflowSalt) * Fraction.Of(360.0);
            Fraction swingPhase = ModelMath.HashUnit(_seed, 914) * TwoPiFrac;
            towardAzDeg = baseOutflowDeg + Fraction.Of(65.0) * (worldTimeSec / Fraction.Of(720.0) + swingPhase).Sin();
        }
        else
        {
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
            LerpFrac(ClearHighGustAmpFrac, StormGustAmpFrac, moderateRamp),
            SevereGustAmpFrac,
            severeRamp);
        Fraction veerDeg = LerpFrac(
            LerpFrac(ClearHighVeerDeg, StormVeerDeg, moderateRamp),
            SevereVeerDeg,
            severeRamp);

        Fraction p1 = ModelMath.HashUnit(_seed, 921) * TwoPiFrac;
        Fraction p2 = ModelMath.HashUnit(_seed, 922) * TwoPiFrac;
        Fraction p3 = ModelMath.HashUnit(_seed, 923) * TwoPiFrac;
        Fraction p4 = ModelMath.HashUnit(_seed, 924) * TwoPiFrac;

        Fraction speedWave = Fraction.Of(0.14) * (TwoPiFrac * simTimeSec / GustPeriod1Sec + p1).Sin()
                           + Fraction.Of(0.24) * (TwoPiFrac * simTimeSec / GustPeriod2Sec + p2).Sin()
                           + Fraction.Of(0.32) * (TwoPiFrac * simTimeSec / GustPeriod3Sec + p3).Sin()
                           + Fraction.Of(0.30) * (TwoPiFrac * simTimeSec / GustPeriod4Sec + p4).Sin();
        Fraction gustFactor = Fraction.Max(Fraction.Zero, Fraction.One + gustAmpFrac * GustWaveEnvelopeGain * speedWave);
        windSpeedMps = meanWindMps * gustFactor;

        Fraction v1 = ModelMath.HashUnit(_seed, 931) * TwoPiFrac;
        Fraction v2 = ModelMath.HashUnit(_seed, 932) * TwoPiFrac;
        Fraction v3 = ModelMath.HashUnit(_seed, 933) * TwoPiFrac;
        Fraction v4 = ModelMath.HashUnit(_seed, 934) * TwoPiFrac;

        Fraction veerWave = Fraction.Of(0.16) * (TwoPiFrac * simTimeSec / GustPeriod1Sec + v1).Sin()
                          + Fraction.Of(0.26) * (TwoPiFrac * simTimeSec / GustPeriod2Sec + v2).Sin()
                          + Fraction.Of(0.30) * (TwoPiFrac * simTimeSec / GustPeriod3Sec + v3).Sin()
                          + Fraction.Of(0.28) * (TwoPiFrac * simTimeSec / GustPeriod4Sec + v4).Sin();
        Fraction veerRad = veerDeg * GustWaveEnvelopeGain * veerWave * DegToRadFrac;
        Fraction cosV = veerRad.Cos();
        Fraction sinV = veerRad.Sin();
        Fraction rotX = dirX * cosV - dirZ * sinV;
        Fraction rotZ = dirX * sinV + dirZ * cosV;
        dirX = rotX;
        dirZ = rotZ;
    }

    private static void ComputeSolarDirectionAndEccentricity(
        Fraction doy,
        Fraction hour,
        out Fraction sunDirX,
        out Fraction sunDirY,
        out Fraction sunDirZ,
        out Fraction eccentricityFactor)
    {
        Fraction latRad = LatitudeDeg * DegToRadFrac;
        Fraction declDeg = Fraction.Of(23.44) * (TwoPiFrac * (Fraction.Of(284.0) + doy) / DaysPerYearFrac).Sin();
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
        sunDirX = x * invLen;
        sunDirY = y * invLen;
        sunDirZ = z * invLen;
        eccentricityFactor = Fraction.One + Fraction.Of(0.033) * (TwoPiFrac * doy / DaysPerYearFrac).Cos();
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
        return SolarConstantWPerM2.WPerM2() * eccentricityFactor * Fraction.Of(0.75).Pow(airMassExp);
    }

    private MonsoonEvent GetSummerMonsoonEvent(long absDayIdx)
    {
        int saltBase = unchecked((int)(absDayIdx * 13L) ^ (int)((absDayIdx >> 32) * 16777619L));
        Fraction r0 = ModelMath.HashUnit(_seed, unchecked(saltBase + 701));
        if (r0 >= Fraction.Of(0.28))
            return default;

        Fraction r1 = ModelMath.HashUnit(_seed, unchecked(saltBase + 702));
        Fraction r2 = ModelMath.HashUnit(_seed, unchecked(saltBase + 703));
        Fraction r3 = ModelMath.HashUnit(_seed, unchecked(saltBase + 704));

        Fraction durationHours = Fraction.Of(0.55) + Fraction.Of(0.95) * r2; // 33 to 90 min
        Fraction startHour = Fraction.Of(13.0) + (Fraction.Of(18.0) - durationHours - Fraction.Of(13.0)) * r1;
        Fraction peakMmPerHour = Fraction.Of(15.0) + Fraction.Of(25.0) * (r3 * r3); // 15 to 40 mm/h

        return new MonsoonEvent(true, startHour, durationHours, peakMmPerHour);
    }

    private Fraction HashSlotUnitFrac(long slotIdx, int channel)
    {
        int salt = unchecked((int)(slotIdx * 5L + channel) ^ (int)((slotIdx >> 32) * 16777619L));
        return ModelMath.HashUnit(_seed, salt);
    }

    private static RockiesSeason GetSlotSeason(long slotIdx)
    {
        Fraction slotMidDays = (Fraction.Of(slotIdx) * SlotDurationSecFrac + HalfFrac * SlotDurationSecFrac) / SecondsPerDayFrac;
        Fraction wrappedDays = slotMidDays - (slotMidDays / DaysPerYearFrac).Floor() * DaysPerYearFrac;
        return GetSeasonForDayOfYear(wrappedDays + Fraction.One);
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
                Fraction r0 = HashSlotUnitFrac(s, 0);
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
            fallback = PickRegime(GetSlotSeason(s), fallback, HashSlotUnitFrac(s, 0));
        return fallback;
    }

    private void ComputeSlotPair(long slotIdx, out RegimeSlot prev, out RegimeSlot cur)
    {
        RockiesWeatherRegime prevRegime = ComputeStationaryRegime(slotIdx - 1);
        prev = BuildRegimeSlot(slotIdx - 1, prevRegime);

        RockiesSeason curSeason = GetSlotSeason(slotIdx);
        Fraction r0 = HashSlotUnitFrac(slotIdx, 0);
        RockiesWeatherRegime curRegime = PickRegime(curSeason, prevRegime, r0);
        cur = BuildRegimeSlot(slotIdx, curRegime);
    }

    private RegimeSlot BuildRegimeSlot(long slotIdx, RockiesWeatherRegime regime)
    {
        Fraction r1 = HashSlotUnitFrac(slotIdx, 1);
        Fraction r2 = HashSlotUnitFrac(slotIdx, 2);
        Fraction r3 = HashSlotUnitFrac(slotIdx, 3);
        Fraction r4 = HashSlotUnitFrac(slotIdx, 4);

        Fraction slotMidDays = (Fraction.Of(slotIdx) * SlotDurationSecFrac + HalfFrac * SlotDurationSecFrac) / SecondsPerDayFrac;
        RockiesSeason slotSeason = GetSlotSeason(slotIdx);

        Fraction pressureGrad = SampleSynopticPressureGradientFrac(slotMidDays);
        Fraction windExposure = (Fraction.Of(0.65) * pressureGrad + Fraction.Of(0.35) * r3).Limit01();
        Fraction activeExposure = ((windExposure - Fraction.Of(0.14)) / Fraction.Of(0.86)).Limit01();
        bool strongJetSeason = slotSeason == RockiesSeason.Winter || slotSeason == RockiesSeason.Spring;
        Fraction expPow = activeExposure.Pow(Fraction.Of(2.3));
        Fraction emergentWindMps = strongJetSeason
            ? Fraction.Of(6.5) * activeExposure + Fraction.Of(15.0) * expPow
            : Fraction.Of(5.0) * activeExposure + Fraction.Of(9.0) * expPow;
        Fraction phaseOffset = r2 * TwoPiFrac;

        return regime switch
        {
            RockiesWeatherRegime.ClearHigh => new RegimeSlot(
                RockiesWeatherRegime.ClearHigh,
                cloudFrac: Fraction.Of(0.04) + Fraction.Of(0.12) * r1,
                rhFrac: slotSeason == RockiesSeason.Summer
                    ? Fraction.Of(0.34) + Fraction.Of(0.16) * r2
                    : Fraction.Of(0.40) + Fraction.Of(0.16) * r2,
                windMps: emergentWindMps,
                peakPrecipMmPerHour: Fraction.Zero,
                tempBiasC: Fraction.Of(-0.3) + Fraction.Of(0.9) * r4,
                phaseOffsetRad: phaseOffset),

            RockiesWeatherRegime.PartlyCloudy => new RegimeSlot(
                RockiesWeatherRegime.PartlyCloudy,
                cloudFrac: Fraction.Of(0.34) + Fraction.Of(0.26) * r1,
                rhFrac: Fraction.Of(0.50) + Fraction.Of(0.18) * r2,
                windMps: emergentWindMps,
                peakPrecipMmPerHour: slotSeason == RockiesSeason.Autumn
                    ? Fraction.Of(0.25) * r4
                    : Fraction.Of(0.45) * r4,
                tempBiasC: Fraction.Of(-0.4) + Fraction.Of(0.8) * r4,
                phaseOffsetRad: phaseOffset),

            RockiesWeatherRegime.WinterSnowstorm => new RegimeSlot(
                RockiesWeatherRegime.WinterSnowstorm,
                cloudFrac: Fraction.Of(0.86) + Fraction.Of(0.12) * r1,
                rhFrac: Fraction.Of(0.84) + Fraction.Of(0.12) * r2,
                windMps: emergentWindMps,
                peakPrecipMmPerHour: Fraction.Of(1.6) + Fraction.Of(3.4) * r4,
                tempBiasC: Fraction.Of(-2.8) + Fraction.Of(1.2) * r1,
                phaseOffsetRad: phaseOffset),

            _ => new RegimeSlot( // SpringUpslopeStorm
                RockiesWeatherRegime.SpringUpslopeStorm,
                cloudFrac: Fraction.Of(0.85) + Fraction.Of(0.13) * r1,
                rhFrac: Fraction.Of(0.85) + Fraction.Of(0.12) * r2,
                windMps: emergentWindMps,
                peakPrecipMmPerHour: Fraction.Of(4.5) + Fraction.Of(7.5) * r4,
                tempBiasC: Fraction.Of(-2.6) + Fraction.Of(1.0) * r1,
                phaseOffsetRad: phaseOffset),
        };
    }

    private Fraction SampleSynopticPressureGradientFrac(Fraction absDays)
    {
        Fraction p1 = ModelMath.HashUnit(_seed, 941) * TwoPiFrac;
        Fraction p2 = ModelMath.HashUnit(_seed, 942) * TwoPiFrac;
        Fraction p3 = ModelMath.HashUnit(_seed, 943) * TwoPiFrac;
        Fraction wave = Fraction.Of(0.45) * (TwoPiFrac * absDays / Fraction.Of(2.7) + p1).Sin()
                      + Fraction.Of(0.35) * (TwoPiFrac * absDays / Fraction.Of(6.1) + p2).Sin()
                      + Fraction.Of(0.20) * (TwoPiFrac * absDays / Fraction.Of(13.4) + p3).Sin();
        return (HalfFrac + Fraction.Of(0.72) * wave).Limit01();
    }

    private static RockiesWeatherRegime PickRegime(
        RockiesSeason season,
        RockiesWeatherRegime prev,
        Fraction r0)
    {
        return season switch
        {
            RockiesSeason.Winter => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < Fraction.Of(0.75) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < Fraction.Of(0.51) ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < Fraction.Of(0.93) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.WinterSnowstorm),
                RockiesWeatherRegime.WinterSnowstorm => r0 < Fraction.Of(0.55) ? RockiesWeatherRegime.WinterSnowstorm
                                                     : (r0 < Fraction.Of(0.88) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh),
                _ => r0 < HalfFrac ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh,
            },

            RockiesSeason.Spring => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < Fraction.Of(0.77) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < Fraction.Of(0.55) ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < Fraction.Of(0.955) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.SpringUpslopeStorm),
                RockiesWeatherRegime.SpringUpslopeStorm => r0 < Fraction.Of(0.65) ? RockiesWeatherRegime.SpringUpslopeStorm
                                                        : (r0 < Fraction.Of(0.90) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh),
                _ => r0 < Fraction.Of(0.55) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh,
            },

            RockiesSeason.Summer => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < Fraction.Of(0.74) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                _ => r0 < Fraction.Of(0.58) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
            },

            _ => prev switch // Autumn
            {
                RockiesWeatherRegime.ClearHigh => r0 < Fraction.Of(0.82) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < Fraction.Of(0.68) ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < Fraction.Of(0.985) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.WinterSnowstorm),
                RockiesWeatherRegime.WinterSnowstorm => r0 < Fraction.Of(0.30) ? RockiesWeatherRegime.WinterSnowstorm : RockiesWeatherRegime.PartlyCloudy,
                _ => r0 < Fraction.Of(0.65) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
            },
        };
    }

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

        Fraction u = (inSlotSec / SlotDurationSecFrac).Limit01();
        Fraction phase = slot.PhaseOffsetRad;
        Fraction peak = slot.PeakPrecipMmPerHour;

        if (slot.Regime == RockiesWeatherRegime.PartlyCloudy)
        {
            Fraction pulse = Fraction.Max(Fraction.Zero, (u * TwoPiFrac + phase).Sin());
            return peak * pulse;
        }

        if (slot.Regime == RockiesWeatherRegime.WinterSnowstorm)
        {
            Fraction wave = Fraction.Of(0.65) + Fraction.Of(0.35) * (u * TwoPiFrac + phase).Sin();
            Fraction rate = Fraction.Of(1.5) + (peak - Fraction.Of(1.5)) * wave;
            return rate.LimitTo(Fraction.Of(1.5), Fraction.Of(5.0));
        }

        Fraction envelope = (u * Fraction.Pi).Sin();
        Fraction squall = HalfFrac + HalfFrac * (u * Fraction.Of(Math.PI * 3.0) + phase).Sin();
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

    /// <summary>Cloud attenuation included. Apply slope, sky view and canopy at the receiving surface.</summary>
    public readonly struct ShortwaveRadiation
    {
        public IrradianceWPerM2 DirectNormalWPerM2 { get; }
        public IrradianceWPerM2 DiffuseHorizontalWPerM2 { get; }
        public Fraction SunDirX { get; }
        public Fraction SunDirY { get; }
        public Fraction SunDirZ { get; }

        internal ShortwaveRadiation(IrradianceWPerM2 direct, IrradianceWPerM2 diffuse, Fraction x, Fraction y, Fraction z)
            => (DirectNormalWPerM2, DiffuseHorizontalWPerM2, SunDirX, SunDirY, SunDirZ) = (direct, diffuse, x, y, z);
    }

    private static Fraction ComputeSlopeSolarFrac(
        Fraction doy,
        Fraction hour,
        PressureKpa stationPressureKpa,
        Fraction cloudCover,
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ,
        out ShortwaveRadiation shortwave)
    {
        ComputeSolarDirectionAndEccentricity(doy, hour, out Fraction sunX, out Fraction sunY, out Fraction sunZ, out Fraction ecc);
        shortwave = new ShortwaveRadiation(IrradianceWPerM2.Zero, IrradianceWPerM2.Zero, sunX, sunY, sunZ);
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

        Fraction clearDirect = ComputeClearSkyDirectFrac(stationPressureKpa, sunY, ecc);
        Fraction cloud = cloudCover.Limit01();
        Fraction cloudTrans = Fraction.One - Fraction.Of(0.74) * cloud.Pow(Fraction.Of(1.5));
        Fraction directNormal = clearDirect * cloudTrans;
        Fraction cosInc = Fraction.Max(Fraction.Zero, nx * sunX + ny * sunY + nz * sunZ);

        Fraction clearHorizontal = clearDirect * sunY;
        Fraction diffuseHorizontal = clearHorizontal * (Fraction.Of(0.14) * (Fraction.One - Fraction.Of(0.35) * cloud) + Fraction.Of(0.22) * cloud * cloudTrans);
        Fraction skyViewFrac = HalfFrac * (Fraction.One + ny.LimitTo(Fraction.Of(-1.0), Fraction.One));

        shortwave = new ShortwaveRadiation(IrradianceWPerM2.WPerM2(directNormal),
            IrradianceWPerM2.WPerM2(diffuseHorizontal), sunX, sunY, sunZ);
        return directNormal * cosInc + diffuseHorizontal * skyViewFrac;
    }

    private static Meter EvalBandSweMeters(
        Meter[] snowLutSweMeters,
        int band,
        Fraction slopeTilt,
        Fraction wS,
        Fraction wN,
        Fraction wE,
        Fraction wW,
        Fraction wSum,
        Fraction shade)
    {
        int row = band * SnowLutChannels;
        Meter sweFlat = snowLutSweMeters[row];
        Meter sweOpen;
        if (slopeTilt > Fraction.Of(1e-6) && wSum > Fraction.Of(1e-6))
        {
            Fraction sweSlopeM = (wS * snowLutSweMeters[row + 1].Meters()
                                + wN * snowLutSweMeters[row + 2].Meters()
                                + wE * snowLutSweMeters[row + 3].Meters()
                                + wW * snowLutSweMeters[row + 4].Meters()) / wSum;
            Meter sweSlope = Meter.Meters(sweSlopeM);
            sweOpen = sweFlat + (sweSlope - sweFlat) * slopeTilt;
        }
        else
        {
            sweOpen = sweFlat;
        }

        Meter sweShade = snowLutSweMeters[row + 5];
        return sweOpen + (sweShade - sweOpen) * shade;
    }

    /// <summary>
    /// Integrates the 8x6 directional snowpack LUT forward from SWE = 0 at the USGS Water Year
    /// boundary (Oct 1, DOY = 274) over this model's worldSeed-driven synoptic slots, cold fronts,
    /// and Chinooks across all 8 elevation bands [2,400..4,400 m] and 6 aspect/canopy channels
    /// using real Jennings rain/snow partitioning, Hock enhanced temperature-index melt, and
    /// Hood aerodynamic sublimation (design/weather-design.md §5).
    /// </summary>
    private Meter[] IntegrateWaterYearSnowpackLut(Fraction startDayOfYear, Fraction startHourOfDay)
    {
        var lut = new Meter[SnowLutElevBands * SnowLutChannels];
        long startDayOffset = ComputeWaterYearStartDay(startDayOfYear);
        Fraction day0FloorAbsDays = (startDayOfYear - Fraction.One).Floor();
        Fraction startAbsDays = day0FloorAbsDays + Fraction.Of(startDayOffset);
        Fraction targetAbsDays = (startDayOfYear - Fraction.One) + startHourOfDay / Fraction.Of(24.0);
        if (targetAbsDays <= startAbsDays)
            return lut;

        Fraction stepSecFrac = SpinupIntegrationStepSeconds.Seconds();
        Fraction startAbsSec = startAbsDays * SecondsPerDayFrac;
        Fraction targetAbsSec = targetAbsDays * SecondsPerDayFrac;

        // Coalesce Markov chain once at the start slot, then advance sequentially in O(1) per slot
        // (bit-identical to Propp-Wilson ComputeStationaryRegime at every slot).
        long curSlotIdx = (startAbsSec / SlotDurationSecFrac).FloorToLong();
        RockiesWeatherRegime prevRegime = ComputeStationaryRegime(curSlotIdx - 1L);
        RegimeSlot prevSlot = BuildRegimeSlot(curSlotIdx - 1L, prevRegime);
        RockiesWeatherRegime curRegime = PickRegime(GetSlotSeason(curSlotIdx), prevRegime, HashSlotUnitFrac(curSlotIdx, 0));
        RegimeSlot curSlot = BuildRegimeSlot(curSlotIdx, curRegime);

        Fraction phaseA = ModelMath.HashUnit(_seed, 901) * TwoPiFrac;
        Fraction phaseB = ModelMath.HashUnit(_seed, 902) * TwoPiFrac;
        Fraction pSlp1 = ModelMath.HashUnit(_seed, 951) * TwoPiFrac;
        Fraction pSlp2 = ModelMath.HashUnit(_seed, 952) * TwoPiFrac;
        Fraction mmPerHourToMps = Fraction.Of(0.001) / SecondsPerHourFrac;
        Fraction mmPerDayToMps = Fraction.Of(0.001) / SecondsPerDayFrac;
        Fraction baseElevM = BaseElevAslMeters.Meters();

        Fraction tSec = startAbsSec;
        while (tSec < targetAbsSec - Fraction.Of(1e-6))
        {
            Fraction dtSec = Fraction.Min(stepSecFrac, targetAbsSec - tSec);
            Fraction midSec = tSec + HalfFrac * dtSec;
            Fraction midAbsDays = midSec / SecondsPerDayFrac;
            long slotIdx = (midSec / SlotDurationSecFrac).FloorToLong();

            while (curSlotIdx < slotIdx)
            {
                prevSlot = curSlot;
                prevRegime = curRegime;
                curSlotIdx++;
                curRegime = PickRegime(GetSlotSeason(curSlotIdx), prevRegime, HashSlotUnitFrac(curSlotIdx, 0));
                curSlot = BuildRegimeSlot(curSlotIdx, curRegime);
            }

            DecomposeCalendar(midAbsDays, out _, out Fraction doy, out Fraction hour, out _);

            Fraction inSlotSec = midSec - Fraction.Of(slotIdx) * SlotDurationSecFrac;
            Fraction blend = SmoothStepFrac(Fraction.Zero, TransitionDurationSecFrac, inSlotSec);

            Fraction cloudCover = LerpFrac(prevSlot.CloudFrac, curSlot.CloudFrac, blend);
            Fraction rh = LerpFrac(prevSlot.RhFrac, curSlot.RhFrac, blend);
            Fraction meanWindMps = LerpFrac(prevSlot.WindMps, curSlot.WindMps, blend);
            Fraction curPrecip = ComputeSlotPrecipMmPerHourFrac(curSlot, inSlotSec);
            Fraction prevPrecip = ComputeSlotPrecipMmPerHourFrac(prevSlot, SlotDurationSecFrac);
            Fraction precipMmH = LerpFrac(prevPrecip, curPrecip, blend);
            Fraction synopticBiasC = LerpFrac(prevSlot.TempBiasC, curSlot.TempBiasC, blend)
                + Fraction.Of(2.3) * (TwoPiFrac * midAbsDays / Fraction.Of(5.4) + phaseA).Sin()
                + Fraction.Of(1.2) * (TwoPiFrac * midAbsDays / Fraction.Of(11.3) + phaseB).Sin();

            ColdFrontContribution cf = EvaluateColdFrontAt(midAbsDays, Meter.Zero, Meter.Zero, RockiesWeatherOverride.Auto);
            if (cf.ActivityFrac > Fraction.Zero)
            {
                synopticBiasC = synopticBiasC + cf.DeltaTempC;
                cloudCover = LerpFrac(cloudCover, cf.CloudTargetFrac, cf.CloudBlendFrac);
                rh = LerpFrac(rh, cf.RhTargetFrac, cf.RhBlendFrac);
                meanWindMps = LerpFrac(meanWindMps, cf.WindMps, cf.WindBlendFrac);
                precipMmH = Fraction.Max(precipMmH, cf.PrecipMmPerHour);
            }

            ChinookContribution ch = EvaluateChinookAt(midAbsDays, doy, cf.ActivityFrac, RockiesWeatherOverride.Auto);
            if (ch.WeightFrac > Fraction.Zero)
            {
                synopticBiasC = synopticBiasC + ch.DeltaTempC * ch.WeightFrac;
                rh = LerpFrac(rh, ch.TargetRhFrac, ch.WeightFrac);
                cloudCover = LerpFrac(cloudCover, Fraction.Of(0.22), ch.WeightFrac * Fraction.Of(0.85));
                meanWindMps = LerpFrac(meanWindMps, ch.TargetWindMps, ch.WeightFrac);
                precipMmH = precipMmH * (Fraction.One - ch.WeightFrac);
            }

            cloudCover = cloudCover.Limit01();
            rh = rh.Limit01();
            meanWindMps = Fraction.Max(Fraction.Zero, meanWindMps);

            Fraction annualCos = (TwoPiFrac * (doy - Fraction.Of(18.0)) / DaysPerYearFrac).Cos();
            Fraction annualMeanC = Fraction.Of(1.5) - Fraction.Of(10.0) * annualCos;
            Fraction clearDtrC = Fraction.Of(11.5) - Fraction.Of(2.5) * annualCos;
            Fraction diurnalNorm = ComputeDiurnalWaveFrac(hour);
            Fraction effectiveDtrC = clearDtrC * (Fraction.One - Fraction.Of(0.56) * cloudCover);
            Fraction baseTempC = annualMeanC + synopticBiasC + HalfFrac * effectiveDtrC * diurnalNorm;

            Fraction clearFactor = Fraction.One - Fraction.Of(0.60) * cloudCover;
            Fraction dayPhase = HalfFrac * (diurnalNorm + Fraction.One);
            Fraction lapseRateCPerKm = Fraction.Of(4.6) + Fraction.Of(3.3) * dayPhase * clearFactor + Fraction.Of(1.4) * (Fraction.One - clearFactor);

            Fraction baseWaveKpa = Fraction.Of(0.28) * (TwoPiFrac * midAbsDays / Fraction.Of(6.7) + pSlp1).Sin()
                                 + Fraction.Of(0.16) * (TwoPiFrac * midAbsDays / Fraction.Of(13.9) + pSlp2).Sin();
            PressureKpa slpKpa = PressureKpa.Kpa(
                (StandardSeaLevelPressureKpa.Kpa() + baseWaveKpa + cf.DeltaSlpKpa + ch.DeltaSlpKpa * ch.WeightFrac)
                    .LimitTo(Fraction.Of(94.0), Fraction.Of(106.0)));

            ComputeSolarDirectionAndEccentricity(doy, hour, out Fraction sunX, out Fraction sunY, out Fraction sunZ, out Fraction ecc);
            bool hasSun = sunY > Fraction.Zero;
            Fraction cloudTrans = Fraction.One - Fraction.Of(0.74) * cloudCover.Pow(Fraction.Of(1.5));
            Fraction diffuseCoeff = Fraction.Of(0.14) * (Fraction.One - Fraction.Of(0.35) * cloudCover) + Fraction.Of(0.22) * cloudCover * cloudTrans;

            for (int b = 0; b < SnowLutElevBands; b++)
            {
                Meter bandElev = BandElevsMeters[b];
                Fraction airTempC = baseTempC - lapseRateCPerKm * (bandElev.Meters() - baseElevM) * Fraction.Of(0.001);
                Fraction rainFrac = ComputeRainFrac(TempC.C(airTempC), rh);
                Fraction rainMmH = precipMmH * rainFrac;
                Fraction snowRateMmH = precipMmH - rainMmH;
                Fraction snowFallBaseM = snowRateMmH * mmPerHourToMps * dtSec;

                int row = b * SnowLutChannels;
                bool anyBandSwe = snowFallBaseM > Fraction.Zero;
                if (!anyBandSwe)
                {
                    for (int c = 0; c < SnowLutChannels; c++)
                    {
                        if (lut[row + c] > Meter.Zero)
                        {
                            anyBandSwe = true;
                            break;
                        }
                    }
                }
                if (!anyBandSwe)
                    continue;

                Fraction clampedTetensTempC = Fraction.Max(Fraction.Of(-200.0), airTempC);
                Fraction esWaterKpa = Fraction.Of(0.6108) * (Fraction.Of(17.27) * clampedTetensTempC / (clampedTetensTempC + Fraction.Of(237.3))).Exp();
                Fraction esIceKpa = clampedTetensTempC <= Fraction.Zero
                    ? Fraction.Of(0.6108) * (Fraction.Of(21.875) * clampedTetensTempC / (clampedTetensTempC + Fraction.Of(265.5))).Exp()
                    : esWaterKpa;
                Fraction vpdIceKpa = Fraction.Max(Fraction.Zero, esIceKpa - rh * esWaterKpa);

                Fraction directNormal = Fraction.Zero;
                Fraction diffuseHorizontal = Fraction.Zero;
                if (hasSun && airTempC > Fraction.Zero)
                {
                    PressureKpa stationP = ComputeStationPressureKpa(slpKpa, bandElev, TempC.C(airTempC));
                    Fraction clearDirect = ComputeClearSkyDirectFrac(stationP, sunY, ecc);
                    directNormal = clearDirect * cloudTrans;
                    diffuseHorizontal = clearDirect * sunY * diffuseCoeff;
                }

                Fraction bandWindScale = ComputeAltitudeWindScale(bandElev);

                for (int c = 0; c < SnowLutChannels; c++)
                {
                    Fraction sweOld = lut[row + c].Meters();
                    if (sweOld <= Fraction.Zero && snowFallBaseM <= Fraction.Zero)
                        continue;

                    ref readonly ChannelBasis cb = ref ChannelBases[c];
                    Fraction swe = sweOld + snowFallBaseM * cb.SnowThroughfallMult;

                    if (airTempC > Fraction.Zero && swe > Fraction.Zero)
                    {
                        Fraction iSlope = Fraction.Zero;
                        if (hasSun)
                        {
                            Fraction cosInc = Fraction.Max(Fraction.Zero, cb.Nx * sunX + cb.Ny * sunY + cb.Nz * sunZ);
                            Fraction skyViewFrac = HalfFrac * (Fraction.One + cb.Ny);
                            iSlope = directNormal * cosInc * cb.DirectTrans
                                + diffuseHorizontal * skyViewFrac * cb.DiffuseTrans;
                        }
                        Fraction meltRateMps = (DdfMmPerDayC + ASnowMeltMmPerDayCWPerM2 * iSlope)
                            * airTempC / (Fraction.Of(1000.0) * SecondsPerDayFrac);
                        Fraction meltedM = Fraction.Min(swe, meltRateMps * dtSec);
                        swe = swe - meltedM;
                    }

                    if (swe > Fraction.Of(1e-8) && rainMmH <= Fraction.Of(1e-6) && vpdIceKpa > Fraction.Zero)
                    {
                        Fraction localWindMps = meanWindMps * bandWindScale * cb.WindMult;
                        Fraction sublimMmPerDay = (SnowSublimationBaseMmPerDayKpa
                            * (Fraction.One + SnowSublimationWindCoeffPerMps * localWindMps)
                            * vpdIceKpa).LimitTo(Fraction.Zero, SnowSublimationMaxMmPerDay);
                        Fraction sublimM = Fraction.Min(swe, sublimMmPerDay * mmPerDayToMps * dtSec);
                        swe = swe - sublimM;
                    }

                    if (swe < Fraction.Of(1e-9))
                        swe = Fraction.Zero;
                    lut[row + c] = Meter.Meters(swe);
                }
            }

            tSec = tSec + dtSec;
        }

        return lut;
    }

    private void SeedRoutedRunoffFromSnapshot(
        WeatherStateSnapshot s,
        out Fraction[] routedMelt,
        out Fraction[] routedRain)
    {
        routedMelt = new Fraction[SnowLutElevBands];
        routedRain = new Fraction[SnowLutElevBands];

        Fraction rh = s.RelativeHumidityFrac.Limit01();
        Fraction precipMmH = s.PrecipRateMmPerHour;
        Fraction offsetC = s.LastTempOffsetC;
        Fraction nonGraupel = Fraction.One - s.GraupelFrac.Limit01();

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            Meter bandElev = BandElevsMeters[b];
            Fraction airTempC = s.BaseTempC - s.LapseRateCPerKm * (bandElev.Meters() - BaseElevAslMeters.Meters()) * Fraction.Of(0.001) + offsetC;
            Fraction rainFrac = ComputeRainFrac(TempC.C(airTempC), rh);
            Fraction bandMeltMmH = Fraction.Zero;
            int row = b * SnowLutChannels;

            for (int c = 0; c < SnowLutChannels; c++)
            {
                Meter swe = s.SnowLutSweMeters[row + c];
                if (airTempC > Fraction.Zero && swe > Meter.Create(1e-6))
                {
                    ref readonly ChannelBasis cb = ref ChannelBases[c];
                    Fraction iSlope = SampleSlopeSolarFromSnapshot(
                        s, cb.Nx, cb.Ny, cb.Nz, bandElev, cb.DirectTrans, cb.DiffuseTrans);
                    Fraction potMeltMmH = (DdfMmPerDayC + ASnowMeltMmPerDayCWPerM2 * iSlope)
                        * airTempC / Fraction.Of(24.0);
                    bandMeltMmH = bandMeltMmH + potMeltMmH * ChannelWeights[c];
                }
            }

            routedMelt[b] = bandMeltMmH;
            routedRain[b] = precipMmH * nonGraupel * rainFrac;
        }
    }

    private bool StepSnowpackAndRunoffInPlace(
        WeatherStateSnapshot s,
        Second stepDt,
        Fraction tempOffsetC,
        Meter[] lut,
        Fraction[] routedMelt,
        Fraction[] routedRain)
    {
        Fraction stepDtFrac = stepDt.Seconds();
        Fraction mmPerHourToMps = Fraction.Of(0.001) / SecondsPerHourFrac;
        Fraction mmPerDayToMps = Fraction.Of(0.001) / SecondsPerDayFrac;

        Fraction rh = s.RelativeHumidityFrac.Limit01();
        Fraction windMps = Fraction.Max(Fraction.Zero, s.MeanWindSpeedMps);
        Fraction precipMmH = s.PrecipRateMmPerHour;
        Fraction nonGraupel = Fraction.One - s.GraupelFrac.Limit01();
        Fraction routeAlpha = Fraction.One - (-(stepDtFrac / RoutingLagSecFrac)).Exp();
        bool anySnowChanged = false;

        for (int b = 0; b < SnowLutElevBands; b++)
        {
            Meter bandElev = BandElevsMeters[b];
            Fraction airTempC = s.BaseTempC - s.LapseRateCPerKm * (bandElev.Meters() - BaseElevAslMeters.Meters()) * Fraction.Of(0.001) + tempOffsetC;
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
            int row = b * SnowLutChannels;

            for (int c = 0; c < SnowLutChannels; c++)
            {
                Fraction sweOld = lut[row + c].Meters();
                if (sweOld <= Fraction.Zero && snowFallBaseM <= Fraction.Zero)
                    continue;

                ref readonly ChannelBasis cb = ref ChannelBases[c];
                Fraction swe = sweOld + snowFallBaseM * cb.SnowThroughfallMult;
                Fraction meltedM = Fraction.Zero;

                if (airTempC > Fraction.Zero && swe > Fraction.Zero)
                {
                    Fraction iSlope = SampleSlopeSolarFromSnapshot(
                        s, cb.Nx, cb.Ny, cb.Nz, bandElev, cb.DirectTrans, cb.DiffuseTrans);
                    Fraction meltRateMps = (DdfMmPerDayC + ASnowMeltMmPerDayCWPerM2 * iSlope)
                        * airTempC / (Fraction.Of(1000.0) * SecondsPerDayFrac);
                    meltedM = Fraction.Min(swe, meltRateMps * stepDtFrac);
                    swe = swe - meltedM;
                }

                // Hood, Williams & Cline (1999) aerodynamic snowpack sublimation (wind scaled by ASL elevation & canopy).
                if (swe > Fraction.Of(1e-8) && rainMmH <= Fraction.Of(1e-6) && vpdIceKpa > Fraction.Zero)
                {
                    Fraction localWindMps = windMps * bandWindScale * cb.WindMult;
                    Fraction sublimMmPerDay = (SnowSublimationBaseMmPerDayKpa
                        * (Fraction.One + SnowSublimationWindCoeffPerMps * localWindMps)
                        * vpdIceKpa).LimitTo(Fraction.Zero, SnowSublimationMaxMmPerDay);
                    Fraction sublimM = Fraction.Min(swe, sublimMmPerDay * mmPerDayToMps * stepDtFrac);
                    swe = swe - sublimM;
                }

                if (swe < Fraction.Of(1e-9))
                    swe = Fraction.Zero;
                lut[row + c] = Meter.Meters(swe);
                if ((swe - sweOld).Abs() > Fraction.Of(1e-10))
                    anySnowChanged = true;

                actualMeltMWeighted = actualMeltMWeighted + meltedM * ChannelWeights[c];
            }

            Fraction actualMeltMmH = stepDtFrac > Fraction.Of(1e-9)
                ? actualMeltMWeighted * (Fraction.Of(1000.0) * SecondsPerHourFrac / stepDtFrac)
                : Fraction.Zero;
            routedMelt[b] = routedMelt[b] + routeAlpha * (actualMeltMmH - routedMelt[b]);
            routedRain[b] = routedRain[b] + routeAlpha * (rainMmH - routedRain[b]);
        }

        return anySnowChanged;
    }
}
