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

/// <summary>Mid-latitude baroclinic (pressure-driven) cold-front passage phase (Holton &amp; Hakim 2013; Bluestein 1993).</summary>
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

/// <summary>Controls whether wind queries return smooth synoptic mean flow or instantaneous turbulent gusts.</summary>
public enum WindSampleMode
{
    SynopticMean = 0,
    InstantGusted = 1,
}

/// <summary>
/// Atomic point-in-time clock, calendar, revision, and override snapshot read from a single volatile reference.
/// </summary>
public readonly record struct WeatherClockState(
    WorldSeconds SimTimeSeconds,
    Fraction DayOfYear,
    HourOfDay HourOfDay,
    int YearNumber,
    int ResetRevision,
    int SnowpackRevision,
    RockiesWeatherOverride Override,
    TempDeltaC LastTempOffsetC,
    Fraction EffectiveEpochDayOfYear,
    HourOfDay EffectiveEpochHourOfDay);

/// <summary>
/// Instantaneous meteorological, barometric, storm-phase, and convective state sampled at a terrain point.
/// </summary>
/// <param name="PositiveCgFrac">
/// Fraction in [0, 1] of cloud-to-ground (CG) lightning flashes carrying positive polarity (+CG),
/// which produce higher peak currents and stronger wildfire ignition potential than negative cloud-to-ground flashes.
/// </param>
public readonly record struct RockiesWeatherSample(
    TempC AirTempC,
    Fraction RelativeHumidityFrac,
    IrradianceWPerM2 SolarRadiationWPerM2,
    PrecipRateMmPerHour PrecipRateMmPerHour,
    PrecipRateMmPerHour RainRateMmPerHour,
    PrecipRateMmPerHour SnowSweRateMmPerHour,
    PrecipRateMmPerHour GraupelRateMmPerHour,
    Fraction RainFrac,
    Fraction GraupelFrac,
    SpeedMps WindSpeedMps,
    Fraction SurfaceWindDirXFrac,
    Fraction SurfaceWindDirZFrac,
    Fraction CloudCoverFrac,
    PressureKpa StationPressureKpa,
    PressureKpa SeaLevelPressureKpa,
    PressureTendencyKpaPerHour PressureTendencyKpaPerHour,
    Fraction OrographicMultiplierFrac,
    SynopticFrontPhase FrontPhase,
    ConvectiveStage ConvectiveStage,
    FlashDensityPerKm2PerHour ConvectiveFlashDensityPerKm2PerHour,
    Fraction PositiveCgFrac,
    SpeedMps OutflowGustFrontSpeedMps,
    TempDeltaC ColdPoolTempDeltaC);

/// <summary>
/// Deterministic 3-stage advected convective thunderstorm cell descriptor (Byers &amp; Braham 1949)
/// exposed for volumetric cumulonimbus and trailing anvil cloud rendering.
/// </summary>
public readonly record struct ConvectiveCloudCellInfo(
    Meter CenterXMeters,
    Meter CenterZMeters,
    Meter CoreRadiusMeters,
    Fraction AgeFrac,
    ConvectiveStage Stage,
    PrecipRateMmPerHour PeakPrecipMmPerHour,
    Meter AnvilShiftXMeters,
    Meter AnvilShiftZMeters);

/// <summary>
/// Deterministic synoptic baroclinic (pressure-driven) cold-front plane geometry (Holton &amp; Hakim 2013)
/// exposed for pre-frontal cloud wedge, squall-line wall, and post-frontal clearing rendering.
/// <see cref="SignedDistMeters"/> is <c>(x*NormalXFrac + z*NormalZFrac) - frontPlanePos(t)</c>: positive ahead of
/// the advancing front (pre-frontal warm sector), zero on the frontal boundary, negative behind the front.
/// </summary>
public readonly record struct ColdFrontCloudGeometry(
    Fraction NormalXFrac,
    Fraction NormalZFrac,
    Meter SignedDistMeters,
    WorldSeconds PreDurationSeconds,
    WorldSeconds PostDurationSeconds,
    Fraction ActivityFrac,
    PrecipRateMmPerHour SquallPeakMmPerHour,
    SpeedMps FrontSpeedMps);

/// <summary>
/// Deterministic 40 deg N Colorado lunar orbital position (ephemeris), phase, opposition-surge moonlight
/// brightness, and Local Sidereal Time (Meeus 1998 Ch. 12/25/47/48; Krisciunas &amp; Schaefer 1991).
/// World direction uses the same frame as solar geometry: <c>+X</c> East, <c>+Y</c> Up, <c>+Z</c> South (<c>-Z</c> North).
/// </summary>
public readonly record struct LunarState(
    Fraction MoonDirXFrac,
    Fraction MoonDirYFrac,
    Fraction MoonDirZFrac,
    AngleRad PhaseAngleRad,
    AngleRad ElongationRad,
    Fraction IlluminationFrac,
    Fraction RelativeMoonlightFluxFrac,
    AngleRad LocalSiderealTimeRad);
