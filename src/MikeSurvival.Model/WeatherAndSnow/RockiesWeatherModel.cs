using System;
using System.Globalization;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>
/// Full-year Colorado Front Range subalpine/alpine weather model grounded in:
/// - Niwot Ridge LTER C1 (3,022 m) and D1 (3,739 m) climatology (Greenland 1989; Barry 1973; Kittel et al. 2015)
/// - Hock (1999, 2003) and Duffie-Beckman 40 deg N solar geometry and enhanced temperature-index snowmelt
/// - Musselman, Molotch &amp; Brooks (2008) subalpine conifer canopy solar transmittance and snowfall interception
/// - Link &amp; Marks (1999) and Pomeroy et al. (2009) sub-canopy wind attenuation
/// - Hood, Williams &amp; Cline (1999) aerodynamic snowpack sublimation
/// - Jennings et al. (2018) humidity-dependent continental rain/snow phase threshold
/// - NOAA Atlas 14 Vol. 8 storm intensities (spring upslope and summer afternoon convective monsoons)
/// - Sturm et al. (2010) Alpine snowpack densification
/// </summary>
public sealed partial class RockiesWeatherModel
{
    public static readonly Meter DefaultBaseElevAslMeters = Meter.Create(3022.0);
    public static readonly Meter SnowpackTableMinElevAslMeters = Meter.Create(2400.0);
    public static readonly Meter SnowpackTableMaxElevAslMeters = Meter.Create(4400.0);
    public static readonly Fraction DefaultStartDayOfYear = Fraction.Of(121.0); // May 1
    public static readonly HourOfDay DefaultStartHourOfDay = HourOfDay.Hours(7.0);
    public static readonly Fraction LatitudeDegrees = Fraction.Of(40.0);
    public static readonly IrradianceWPerM2 SolarConstantWPerM2 = IrradianceWPerM2.WPerM2(Fraction.Of(1361.0));
    public static readonly SpeedMps ConvectiveSteerSpeedMps = SpeedMps.Mps(6.0); // 5-18 m/s Front Range storm advection [D]

    public const int SnowpackTableElevBands = 8;
    public const int SnowpackTableChannels = 6;
    public static readonly Fraction CanopySolarTransmittanceFrac = Fraction.Of(0.24);
    public static readonly Fraction CanopyWindAttenuationFrac = Fraction.Of(0.35);
    public static readonly Fraction CanopySnowInterceptionPassFrac = Fraction.Of(0.80);

    public const int UsgsWaterYearStartDayOfYear = 274; // October 1 (non-leap year)

    private const int MinWaterYearSpinupDays = 120; // Guarantee >= 120 days of prior winter/autumn accumulation
    private const int DefaultAstronomyBaseYear = 2026;

    private static readonly Fraction DaysPerYear = Fraction.Of(365.0);
    private static readonly Fraction HoursPerDay = Fraction.Of(24.0);
    private static readonly Fraction SecondsPerHour = Fraction.Of(3600.0);
    private static readonly Fraction SecondsPerDay = Fraction.Of(86400.0);
    private static readonly Second SlotDurationSeconds = Second.Create(6.0 * 3600.0);
    private static readonly Second TransitionDurationSeconds = Second.Create(2700.0);
    private static readonly Second MaxSnowIntegrationStepSeconds = Second.Create(900.0);
    private static readonly Second SpinupIntegrationStepSeconds = Second.Create(7200.0); // 2 h diurnal resolution for Oct-1 water-year spin-up
    private static readonly Fraction SnowStepToleranceSeconds = Fraction.Of(1e-6);
    private static readonly Second RoutingLagSeconds = Second.Create(7200.0);
    private static readonly Second OverridePeakOffsetSeconds = Second.Create(2592.0); // 0.48 * 5400 s: mature peak at WorldTimeSeconds.Zero [D]
    private static readonly Fraction AbsoluteZeroC = Fraction.Of(-273.15);

    private static readonly Fraction SnowMeltTempFactorMmPerDayC = Fraction.Of(4.5);
    private static readonly Fraction SnowMeltRadFactorMmPerDayCWPerM2 = Fraction.Of(0.008);
    private static readonly Fraction SnowSublimationBaseMmPerDayKpa = Fraction.Of(0.95);
    private static readonly Fraction SnowSublimationWindCoeffPerMps = Fraction.Of(0.45);
    private static readonly Fraction SnowSublimationMaxMmPerDay = Fraction.Of(2.2);
    private static readonly Fraction CanopyDiffuseSkyViewFrac = Fraction.Of(0.48);

    // Kaimal et al. (1972) / Wieringa (1973) multi-harmonic surface-layer turbulent wind gusts [D].
    // Four incommensurate periods span the energy-containing eddy band (~0.02-0.2 Hz).
    private static readonly Second GustPeriod1Seconds = Second.Create(5.3);  // [D]
    private static readonly Second GustPeriod2Seconds = Second.Create(11.7); // [D]
    private static readonly Second GustPeriod3Seconds = Second.Create(23.1); // [D]
    private static readonly Second GustPeriod4Seconds = Second.Create(47.0); // [D]
    private static readonly Fraction GustWaveEnvelopeGain = Fraction.Of(1.18); // [D]
    private static readonly Fraction ClearHighGustAmpFrac = Fraction.Of(0.12); // [D]
    private static readonly Fraction StormGustAmpFrac = Fraction.Of(0.26); // [D]
    private static readonly Fraction SevereGustAmpFrac = Fraction.Of(0.38); // [D]
    private static readonly AngleRad ClearHighVeerRad = AngleRad.Degrees(4.0); // [D]
    private static readonly AngleRad StormVeerRad = AngleRad.Degrees(9.0); // [D]
    private static readonly AngleRad SevereVeerRad = AngleRad.Degrees(14.0); // [D]

    private static readonly Fraction TwoPi = Fraction.Of(2.0) * Fraction.Pi;
    private static readonly Fraction DegToRad = Fraction.Pi / Fraction.Of(180.0);
    private static readonly Fraction RadToDeg = Fraction.Of(180.0) / Fraction.Pi;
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

    // Physical constants for hydrostatic pressure, fronts, convective lifecycles, Chinooks, orographics, and acoustics.
    private static readonly Fraction DryAirGasConstantJPerKgK = Fraction.Of(287.05);
    private static readonly Fraction KelvinOffset = Fraction.Of(273.15);
    private static readonly TempLapseCPerMeter MeanColumnLapseCPerMeter = TempLapseCPerMeter.CPerMeter(0.0065);
    private static readonly Fraction VirtualTempMoistureFactor = Fraction.Of(1.003);
    private static readonly Fraction MinColumnTempK = Fraction.Of(200.0);
    private static readonly Fraction AirGammaHeatRatio = Fraction.Of(1.40);
    private static readonly Fraction UniversalGasConstantJPerMolK = Fraction.Of(8.3144626);
    private static readonly Fraction DryAirMolarMassKgPerMol = Fraction.Of(0.0289647);
    private static readonly Fraction OrographicAlpha = Fraction.Of(0.65); // Smith & Barstad (2004) [D]
    private static readonly SpeedMps OrographicRefAscentMps = SpeedMps.Mps(0.80); // [D]
    private static readonly Fraction OrographicMinMult = Fraction.Of(0.35);
    private static readonly Fraction OrographicMaxMult = Fraction.Of(2.15);
    private static readonly Meter WindElevValleyMeters = Meter.Create(2650.0);
    private static readonly Meter WindElevC1Meters = Meter.Create(3022.0);
    private static readonly Meter WindElevD1Meters = Meter.Create(3739.0);
    private static readonly Meter WindElevSummitMeters = Meter.Create(4350.0);
    private static readonly Fraction FrontCycleDays = Fraction.Of(5.0);
    private static readonly Fraction FrontAzimuthMinDeg = Fraction.Of(102.0);
    private static readonly Fraction FrontAzimuthRangeDeg = Fraction.Of(20.0);
    private static readonly SpeedMps FrontMinSpeedMps = SpeedMps.Mps(10.0);
    private static readonly SpeedMps FrontSpeedRangeMps = SpeedMps.Mps(5.0);
    private static readonly SpeedMps FrontMaxSpeedMps = FrontMinSpeedMps + FrontSpeedRangeMps;
    private static readonly Fraction FrontNormalMinXFrac = (FrontAzimuthMinDeg * DegToRad).Sin();
    private static readonly Fraction FrontNormalMinZFrac = -(FrontAzimuthMinDeg * DegToRad).Cos();
    private static readonly Fraction FrontNormalMaxXFrac = ((FrontAzimuthMinDeg + FrontAzimuthRangeDeg) * DegToRad).Sin();
    private static readonly Fraction FrontNormalMaxZFrac = -((FrontAzimuthMinDeg + FrontAzimuthRangeDeg) * DegToRad).Cos();
    private static readonly Fraction FrontTangentMinXFrac = (FrontAzimuthMinDeg * DegToRad).Cos();
    private static readonly Fraction FrontTangentMinZFrac = (FrontAzimuthMinDeg * DegToRad).Sin();
    private static readonly Fraction FrontTangentMaxXFrac = ((FrontAzimuthMinDeg + FrontAzimuthRangeDeg) * DegToRad).Cos();
    private static readonly Fraction FrontTangentMaxZFrac = ((FrontAzimuthMinDeg + FrontAzimuthRangeDeg) * DegToRad).Sin();
    private static readonly Fraction ChinookCycleDays = Fraction.Of(14.0);
    private static readonly Meter ConvectiveTileSpanMeters = Meter.Create(8000.0);
    private static readonly Meter PrimaryMonsoonTileSpanMeters = Meter.Create(10000.0);
    private static readonly Meter OverrideConvectiveTileSpanMeters = Meter.Create(16000.0);
    private static readonly Fraction ConvectiveSteerDirXFrac = Fraction.Of(0.93969262); // blowing toward ENE (~70 deg)
    private static readonly Fraction ConvectiveSteerDirZFrac = Fraction.Of(-0.34202014);
    private static readonly Meter ColdPoolDepthMeters = Meter.Create(1400.0); // Wakimoto (1982) Fig. 12: 1.0-1.5 km [D]
    private static readonly Fraction GustFrontFroudeK = Fraction.Of(0.90); // Wakimoto (1982): k ~ 0.7-1.0
    private static readonly Fraction QuarterHourDays = Fraction.Of(0.25 / 24.0);
    private static readonly WorldHours TendencySpanHours = WorldHours.Hours(0.5);
    private static readonly Fraction MagnusCoeffA = Fraction.Of(17.625);
    private static readonly Fraction MagnusCoeffBCelsius = Fraction.Of(243.04);
    private static readonly Fraction MinDewpointRhFrac = Fraction.Of(0.01);
    private static readonly Fraction EspyCloudBaseMetersPerC = Fraction.Of(125.0);
    private static readonly Meter CloudBaseMinAglMeters = Meter.Create(50.0);
    private static readonly Meter CloudBaseMaxAglMeters = Meter.Create(5000.0);
    private static readonly Meter ConvectiveCloudSearchRadiusMeters = Meter.Create(35000.0);
    private static readonly Meter ConvectiveEvalSearchRadiusMeters = Meter.Create(11000.0);
    private static readonly Fraction ConvectiveAnvilShiftRatio = Fraction.Of(0.45);
    private static readonly Fraction ConvectiveMaxRadiusFactor = Fraction.Of(3.7);
    private static readonly Fraction ConvectiveTaperStartFactor = Fraction.Of(3.1);
    private static readonly Fraction ConvectiveTileActiveProbFrac = Fraction.Of(0.26);
    private static readonly Fraction PressureGradientWaveGain = Fraction.Of(0.72);
    private static readonly Fraction FrontRangeLongitudeEastDegrees = Fraction.Of(-105.0);
    private static readonly Fraction FrontRangeUtcOffsetDays = Fraction.Of(7.0 / 24.0);
    private static readonly Fraction JulianCenturyDays = Fraction.Of(36525.0);
    private static readonly Fraction JulianJanMonthTerm = Fraction.Of(428.0); // floor(30.6001 * (13 + 1)) in Meeus Ch. 7
    private static readonly Fraction EarthMoonToAuRatio = Fraction.Of(0.00257);
    private static readonly Fraction Ln10 = Fraction.Of(Math.Log(10.0));
    private static readonly Fraction TetensE0Kpa = Fraction.Of(0.6108);
    private static readonly Fraction TetensWaterA = Fraction.Of(17.27);
    private static readonly Fraction TetensWaterB = Fraction.Of(237.3);
    private static readonly Fraction TetensIceA = Fraction.Of(21.875);
    private static readonly Fraction TetensIceB = Fraction.Of(265.5);
    private static readonly Fraction MinVaporKpa = Fraction.Of(1e-6);

    private enum WeatherHashDomain : uint
    {
        FrontCycle = 3,
        ChinookCycle = 4,
        SummerMonsoonDay = 5,
        MonsoonWindDrift = 6,
        ConvectiveTile = 7,
        PrimaryMonsoonTile = 8,
        LightningCurrent = 9,
    }

    private readonly record struct ChannelBasis(
        Fraction Nx,
        Fraction Ny,
        Fraction Nz,
        Fraction DirectTrans,
        Fraction DiffuseTrans,
        Fraction WindMult,
        Fraction SnowThroughfallMult);

    /// <summary>Seed-derived climate wave phases precomputed once at model construction.</summary>
    private readonly record struct SeedClimatePriors(
        Fraction TempWavePhaseARad,
        Fraction TempWavePhaseBRad,
        Fraction SlpWavePhase1Rad,
        Fraction SlpWavePhase2Rad,
        Fraction WindDriftPhase1Rad,
        Fraction WindDriftPhase2Rad,
        Fraction MonsoonSwingPhaseRad,
        Fraction GustSpeedPhase1Rad,
        Fraction GustSpeedPhase2Rad,
        Fraction GustSpeedPhase3Rad,
        Fraction GustSpeedPhase4Rad,
        Fraction GustVeerPhase1Rad,
        Fraction GustVeerPhase2Rad,
        Fraction GustVeerPhase3Rad,
        Fraction GustVeerPhase4Rad,
        Fraction PressureGradPhase1Rad,
        Fraction PressureGradPhase2Rad,
        Fraction PressureGradPhase3Rad);

    /// <summary>
    /// Immutable point-in-time state snapshot published atomically via <see cref="Volatile.Write{T}(ref T, T)"/>
    /// so concurrent readers never observe torn updates across calendar, solar, wind, override, or snowpack table state.
    /// </summary>
    internal sealed record WeatherStateSnapshot(
        Fraction StartDayOfYear,
        Fraction StartHourOfDay,
        Fraction HourScrubOffsetHours,
        Second SimTimeSeconds,
        Second SnowLutIntegratedTimeSeconds,
        TempDeltaC LastTempOffsetC,
        RockiesWeatherOverride Override,
        int YearNumber,
        Fraction CurrentDayOfYear,
        HourOfDay CurrentHourOfDay,
        RockiesSeason Season,
        RockiesWeatherRegime CurrentRegime,
        TempC BaseTempC,
        TempLapseCPerMeter LapseRateCPerMeter,
        Fraction EccentricityFactor,
        Fraction CloudCoverFrac,
        Fraction RelativeHumidityFrac,
        SpeedMps MeanWindSpeedMps,
        SpeedMps SurfaceWindSpeedMps,
        Fraction SurfaceWindDirXFrac,
        Fraction SurfaceWindDirZFrac,
        AngleRad SurfaceWindAzimuthRadians,
        PrecipRateMmPerHour CurrentPrecipRateMmPerHour,
        Fraction SunDirX,
        Fraction SunDirY,
        Fraction SunDirZ,
        PressureKpa SeaLevelPressureKpa,
        Fraction ChinookWeightFrac,
        LunarState LunarState,
        Meter[] SnowLutSweMeters,
        Fraction[] RoutedLiquidInputMmPerHour,
        int SnowpackRevision,
        int ResetRevision);

    /// <summary>
    /// Explicit uncommitted forecast handle passed into <see cref="TryAdvanceWithForecast"/>
    /// so terrain workers inspect candidate atmosphere and snowpack fields without ambient thread-local state.
    /// </summary>
    internal readonly struct WeatherForecastHandle
    {
        internal readonly WeatherStateSnapshot Snapshot;

        internal WeatherForecastHandle(WeatherStateSnapshot snapshot) => Snapshot = snapshot;

        internal Second SimTimeSeconds => Snapshot.SimTimeSeconds;
        internal RockiesWeatherOverride Override => Snapshot.Override;
        internal RockiesWeatherRegime CurrentRegime => Snapshot.CurrentRegime;
        internal Fraction DayOfYear => Snapshot.CurrentDayOfYear;
        internal HourOfDay HourOfDay => Snapshot.CurrentHourOfDay;
        internal int SnowpackRevision => Snapshot.SnowpackRevision;
        internal int ResetRevision => Snapshot.ResetRevision;
    }

    internal WeatherForecastHandle CaptureCurrentForecast() => new(CurrentState);

    private readonly int _seed;
    private readonly bool _skipSnowpackLut;
    private readonly SeedClimatePriors _priors;
    private readonly object _mutationLock = new();
    private WeatherStateSnapshot _state = null!;

    private WeatherStateSnapshot CurrentState => Volatile.Read(ref _state);

    public Meter BaseElevAslMeters { get; }
    public int SnowpackRevision => CurrentState.SnowpackRevision;
    public int ResetRevision => CurrentState.ResetRevision;
    public Second SimTimeSeconds => CurrentState.SimTimeSeconds;
    public int YearNumber => CurrentState.YearNumber;
    public Fraction DayOfYear => CurrentState.CurrentDayOfYear;
    public HourOfDay HourOfDay => CurrentState.CurrentHourOfDay;
    public RockiesSeason Season => CurrentState.Season;
    public RockiesWeatherRegime CurrentRegime => CurrentState.CurrentRegime;
    public Fraction CurrentChinookWeightFrac => CurrentState.ChinookWeightFrac;
    public LunarState CurrentLunarState => CurrentState.LunarState;

    public Fraction CloudCoverFrac => CurrentState.CloudCoverFrac;
    public Fraction RelativeHumidityFrac => CurrentState.RelativeHumidityFrac;
    public SpeedMps WindSpeedMps => CurrentState.SurfaceWindSpeedMps;
    /// <summary>Unit X (+East) component of instantaneous surface wind direction (including surface gusts).</summary>
    public Fraction SurfaceWindDirXFrac => CurrentState.SurfaceWindDirXFrac;
    /// <summary>Unit Z (+South, -North) component of instantaneous surface wind direction (including surface gusts).</summary>
    public Fraction SurfaceWindDirZFrac => CurrentState.SurfaceWindDirZFrac;
    /// <summary>Compass azimuth in [0, 2pi) toward which instantaneous surface wind blows (0 = North -Z, pi/2 = East +X).</summary>
    public AngleRad SurfaceWindAzimuthRadians => CurrentState.SurfaceWindAzimuthRadians;
    public PrecipRateMmPerHour CurrentPrecipRateMmPerHour => CurrentState.CurrentPrecipRateMmPerHour;

    /// <summary>Unit vector pointing toward the sun in world space (+X East, +Y Up, +Z South).</summary>
    public Fraction SunDirX => CurrentState.SunDirX;
    public Fraction SunDirY => CurrentState.SunDirY;
    public Fraction SunDirZ => CurrentState.SunDirZ;

    /// <summary>Reads calendar, clock, revision, override, and effective Day-0 epoch from a single atomic snapshot.</summary>
    public WeatherClockState ReadClockState()
    {
        WeatherStateSnapshot s = CurrentState;
        Fraction epochAbsDays = WorldTimeToAbsDays(s, WorldTimeSeconds.Zero);
        DecomposeCalendar(epochAbsDays, out _, out Fraction epochDoy, out Fraction epochHour, out _);
        return new WeatherClockState(
            SimTimeSeconds: WorldSeconds.Seconds(s.SimTimeSeconds.Seconds()),
            DayOfYear: s.CurrentDayOfYear,
            HourOfDay: s.CurrentHourOfDay,
            YearNumber: s.YearNumber,
            ResetRevision: s.ResetRevision,
            SnowpackRevision: s.SnowpackRevision,
            Override: s.Override,
            LastTempOffsetC: s.LastTempOffsetC,
            EffectiveEpochDayOfYear: epochDoy,
            EffectiveEpochHourOfDay: HourOfDay.Hours(epochHour));
    }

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

                FlushPendingSnowpackLagLocked(
                    cur,
                    out Meter[] flushedLut,
                    out Fraction[] flushedLiquid,
                    out Second integratedTime,
                    out bool flushedChanged);
                int snowRev = flushedChanged ? cur.SnowpackRevision + 1 : cur.SnowpackRevision;

                WeatherStateSnapshot published = BuildEvaluatedSnapshot(
                    startDayOfYear: cur.StartDayOfYear,
                    startHourOfDay: cur.StartHourOfDay,
                    hourScrubOffsetHours: cur.HourScrubOffsetHours,
                    simTimeSeconds: cur.SimTimeSeconds,
                    snowLutIntegratedTimeSeconds: integratedTime,
                    lastTempOffsetC: cur.LastTempOffsetC,
                    weatherOverride: value,
                    snowLutSweMeters: flushedLut,
                    routedLiquidInputMmPerHour: flushedLiquid,
                    reseedRoutedLiquid: !_skipSnowpackLut,
                    snowpackRevision: snowRev,
                    resetRevision: cur.ResetRevision);

                Volatile.Write(ref _state, published);
            }
        }
    }

    public RockiesWeatherModel(
        int seed = 42,
        Meter? baseElevAslMeters = null,
        Fraction? startDayOfYear = null,
        HourOfDay? startHourOfDay = null,
        bool skipSnowpackLut = false)
    {
        _seed = seed;
        _skipSnowpackLut = skipSnowpackLut;
        _priors = BuildSeedClimatePriors(seed);
        BaseElevAslMeters = baseElevAslMeters ?? DefaultBaseElevAslMeters;
        Reset(startDayOfYear ?? DefaultStartDayOfYear, startHourOfDay ?? DefaultStartHourOfDay);
    }

    /// <summary>
    /// Resets simulation elapsed time to zero at the specified calendar day (integer day of year) and hour.
    /// Preserves the current <see cref="Override"/> unless <paramref name="weatherOverride"/> is explicitly provided.
    /// </summary>
    public void Reset(
        Fraction? startDayOfYear = null,
        HourOfDay? startHourOfDay = null,
        RockiesWeatherOverride? weatherOverride = null)
    {
        Fraction rawDoy = startDayOfYear ?? DefaultStartDayOfYear;
        Fraction rawHour = (startHourOfDay ?? DefaultStartHourOfDay).Hours();
        if (!rawDoy.IsFinite())
            throw new ArgumentOutOfRangeException(nameof(startDayOfYear));
        if (!rawHour.IsFinite())
            throw new ArgumentOutOfRangeException(nameof(startHourOfDay));

        // Floor fractional day-of-year before adding explicit startHourOfDay so round-tripping
        // (weather.DayOfYear, explicitHour) never double-counts the prior time-of-day fraction.
        Fraction wholeDoy = Fraction.Of(rawDoy.FloorToLong());
        Fraction wrappedDoy = WrapDayOfYear(wholeDoy);
        Fraction wrappedHour = WrapHourOfDay(rawHour);

        lock (_mutationLock)
        {
            WeatherStateSnapshot? prev = _state;
            RockiesWeatherOverride activeOverride = weatherOverride ?? prev?.Override ?? RockiesWeatherOverride.Auto;
            int nextSnowRev = (prev?.SnowpackRevision ?? 0) + 1;
            int nextResetRev = (prev?.ResetRevision ?? 0) + 1;

            Meter[] seededLut = _skipSnowpackLut
                ? Array.Empty<Meter>()
                : IntegrateWaterYearSnowpackLut(wrappedDoy, wrappedHour);
            Fraction[] routedLiquid = _skipSnowpackLut
                ? Array.Empty<Fraction>()
                : new Fraction[SnowpackTableElevBands];

            WeatherStateSnapshot published = BuildEvaluatedSnapshot(
                startDayOfYear: wrappedDoy,
                startHourOfDay: wrappedHour,
                hourScrubOffsetHours: Fraction.Zero,
                simTimeSeconds: Second.Zero,
                snowLutIntegratedTimeSeconds: Second.Zero,
                lastTempOffsetC: TempDeltaC.Zero,
                weatherOverride: activeOverride,
                snowLutSweMeters: seededLut,
                routedLiquidInputMmPerHour: routedLiquid,
                reseedRoutedLiquid: !_skipSnowpackLut,
                snowpackRevision: nextSnowRev,
                resetRevision: nextResetRev);

            Volatile.Write(ref _state, published);
        }
    }

    /// <summary>
    /// Fast intra-day clock scrub (changes hour of day within the current calendar day without
    /// re-seeding the annual snowpack table or incrementing <see cref="ResetRevision"/> or
    /// <see cref="SnowpackRevision"/>, so 60 FPS time-of-day scrubbing never wipes watershed history).
    /// </summary>
    public void SetHourOfDayWithinCurrentDay(HourOfDay targetHourOfDay)
    {
        Fraction wrappedHours = WrapHourOfDay(targetHourOfDay.Hours());

        lock (_mutationLock)
        {
            WeatherStateSnapshot cur = _state;
            FlushPendingSnowpackLagLocked(
                cur,
                out Meter[] flushedLut,
                out Fraction[] flushedLiquid,
                out Second integratedTime,
                out _);

            WorldTimeSeconds now = WorldTimeSeconds.Seconds(cur.SimTimeSeconds.Seconds());
            Fraction currentAbsDays = WorldTimeToAbsDays(cur, now);
            Fraction currentDayFloor = currentAbsDays.Floor();
            Fraction desiredAbsDays = currentDayFloor + wrappedHours / HoursPerDay;

            Fraction baseAbsDays = (cur.StartDayOfYear - Fraction.One)
                + cur.StartHourOfDay / HoursPerDay
                + now.Seconds() / SecondsPerDay;
            Fraction nextScrub = (desiredAbsDays - baseAbsDays) * HoursPerDay;

            WeatherStateSnapshot next = BuildEvaluatedSnapshot(
                startDayOfYear: cur.StartDayOfYear,
                startHourOfDay: cur.StartHourOfDay,
                hourScrubOffsetHours: nextScrub,
                simTimeSeconds: cur.SimTimeSeconds,
                snowLutIntegratedTimeSeconds: integratedTime,
                lastTempOffsetC: cur.LastTempOffsetC,
                weatherOverride: cur.Override,
                snowLutSweMeters: flushedLut,
                routedLiquidInputMmPerHour: flushedLiquid,
                reseedRoutedLiquid: !_skipSnowpackLut,
                snowpackRevision: cur.SnowpackRevision,
                resetRevision: cur.ResetRevision);

            Volatile.Write(ref _state, next);
        }
    }

    /// <summary>
    /// Creates an immutable-origin <see cref="RockiesWeatherOverride.Auto"/> baseline copy sharing this
    /// model's seed, base elevation, and Day-0 calendar anchor for pre-Epoch historical climate spin-up.
    /// </summary>
    internal RockiesWeatherModel CreateAutoBaselineClone(bool skipSnowpackLut = false)
    {
        WeatherStateSnapshot s = CurrentState;
        return new RockiesWeatherModel(_seed, BaseElevAslMeters, s.StartDayOfYear, HourOfDay.Hours(s.StartHourOfDay), skipSnowpackLut);
    }

    /// <summary>Advances weather simulation time by <paramref name="deltaSeconds"/>.</summary>
    public void Advance(Second deltaSeconds) => Advance(deltaSeconds, TempDeltaC.Zero);

    /// <summary>
    /// Advances weather simulation time by <paramref name="deltaSeconds"/> with an additive air-temperature
    /// offset, integrating the 8-band x 6-channel directional snowpack table in &lt;= 900 s midpoint substeps.
    /// </summary>
    public void Advance(Second deltaSeconds, TempDeltaC tempOffsetC)
        => AdvanceCore(deltaSeconds, tempOffsetC, onForecast: null);

    internal bool TryAdvanceWithForecast(
        Second deltaSeconds,
        TempDeltaC tempOffsetC,
        Func<WeatherForecastHandle, bool> onForecast)
    {
        if (onForecast is null)
            throw new ArgumentNullException(nameof(onForecast));
        return AdvanceCore(deltaSeconds, tempOffsetC, onForecast);
    }

    private bool AdvanceCore(
        Second deltaSeconds,
        TempDeltaC tempOffsetC,
        Func<WeatherForecastHandle, bool>? onForecast)
    {
        ThrowIfSnowpackLutSkipped();
        if (!deltaSeconds.IsFinite() || deltaSeconds < Second.Zero)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "Weather delta time must be finite and non-negative.");
        if (!tempOffsetC.IsFinite())
            throw new ArgumentOutOfRangeException(nameof(tempOffsetC), "Temperature offset must be finite.");

        lock (_mutationLock)
        {
            WeatherStateSnapshot cur = _state;
            if (deltaSeconds == Second.Zero && tempOffsetC == cur.LastTempOffsetC)
                return onForecast is null || onForecast(new WeatherForecastHandle(cur));

            Meter[]? workingLut = null;
            Fraction[]? workingLiquid = null;
            Second integratedTime = cur.SnowLutIntegratedTimeSeconds;
            bool anySnowChanged = false;

            // Flush any pending sub-900 s snowpack lag under the prior offset before switching offsets.
            if (tempOffsetC != cur.LastTempOffsetC && cur.SimTimeSeconds > integratedTime)
            {
                FlushPendingSnowpackLagLocked(
                    cur,
                    out Meter[] flushedLut,
                    out Fraction[] flushedLiquid,
                    out integratedTime,
                    out bool flushedChanged);
                workingLut = flushedLut;
                workingLiquid = flushedLiquid;
                anySnowChanged = flushedChanged;
            }

            Second targetTime = cur.SimTimeSeconds + deltaSeconds;
            Fraction stepSec = MaxSnowIntegrationStepSeconds.Seconds();
            Fraction halfStepSec = HalfFrac * stepSec;

            while (targetTime.Seconds() - integratedTime.Seconds() >= stepSec - SnowStepToleranceSeconds)
            {
                if (workingLut is null)
                {
                    workingLut = (Meter[])cur.SnowLutSweMeters.Clone();
                    workingLiquid = (Fraction[])cur.RoutedLiquidInputMmPerHour.Clone();
                }

                Second stepMidTime = Second.Seconds(integratedTime.Seconds() + halfStepSec);
                integratedTime = integratedTime + MaxSnowIntegrationStepSeconds;
                if (StepSnowpackAndRunoffInPlace(
                        cur.StartDayOfYear, cur.StartHourOfDay, cur.HourScrubOffsetHours,
                        stepMidTime, cur.Override, MaxSnowIntegrationStepSeconds,
                        tempOffsetC, workingLut, workingLiquid!))
                    anySnowChanged = true;
            }

            Meter[] finalLut = workingLut ?? cur.SnowLutSweMeters;
            Fraction[] finalLiquid = workingLiquid ?? cur.RoutedLiquidInputMmPerHour;
            int nextSnowRev = anySnowChanged ? cur.SnowpackRevision + 1 : cur.SnowpackRevision;

            WeatherStateSnapshot finalSnap = BuildEvaluatedSnapshot(
                startDayOfYear: cur.StartDayOfYear,
                startHourOfDay: cur.StartHourOfDay,
                hourScrubOffsetHours: cur.HourScrubOffsetHours,
                simTimeSeconds: targetTime,
                snowLutIntegratedTimeSeconds: integratedTime,
                lastTempOffsetC: tempOffsetC,
                weatherOverride: cur.Override,
                snowLutSweMeters: finalLut,
                routedLiquidInputMmPerHour: finalLiquid,
                reseedRoutedLiquid: false,
                snowpackRevision: nextSnowRev,
                resetRevision: cur.ResetRevision);

            if (onForecast is not null && !onForecast(new WeatherForecastHandle(finalSnap)))
                return false;

            Volatile.Write(ref _state, finalSnap);
            return true;
        }
    }

    private void FlushPendingSnowpackLagLocked(
        WeatherStateSnapshot cur,
        out Meter[] lut,
        out Fraction[] routedLiquid,
        out Second integratedTime,
        out bool anySnowChanged)
    {
        lut = cur.SnowLutSweMeters;
        routedLiquid = cur.RoutedLiquidInputMmPerHour;
        integratedTime = cur.SnowLutIntegratedTimeSeconds;
        anySnowChanged = false;

        if (_skipSnowpackLut)
            return;

        Fraction remainingSec = cur.SimTimeSeconds.Seconds() - integratedTime.Seconds();
        if (remainingSec <= SnowStepToleranceSeconds)
            return;

        lut = (Meter[])cur.SnowLutSweMeters.Clone();
        routedLiquid = (Fraction[])cur.RoutedLiquidInputMmPerHour.Clone();
        Fraction maxStepSec = MaxSnowIntegrationStepSeconds.Seconds();

        while (cur.SimTimeSeconds.Seconds() - integratedTime.Seconds() > SnowStepToleranceSeconds)
        {
            Fraction stepSec = Fraction.Min(maxStepSec, cur.SimTimeSeconds.Seconds() - integratedTime.Seconds());
            Second stepDt = Second.Seconds(stepSec);
            Second stepMidTime = Second.Seconds(integratedTime.Seconds() + HalfFrac * stepSec);
            integratedTime = integratedTime + stepDt;

            if (StepSnowpackAndRunoffInPlace(
                    cur.StartDayOfYear, cur.StartHourOfDay, cur.HourScrubOffsetHours,
                    stepMidTime, cur.Override, stepDt,
                    cur.LastTempOffsetC, lut, routedLiquid))
                anySnowChanged = true;
        }

        integratedTime = cur.SimTimeSeconds;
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

        return string.Format(
            CultureInfo.InvariantCulture,
            "Yr {0} {1} {2:00} {3}",
            s.YearNumber,
            MonthNames[monthIndex],
            remaining,
            s.CurrentHourOfDay.ToClockText());
    }

    private static Meter[] BuildBandElevations()
    {
        var bands = new Meter[SnowpackTableElevBands];
        Meter span = SnowpackTableMaxElevAslMeters - SnowpackTableMinElevAslMeters;
        Fraction denom = Fraction.Of(SnowpackTableElevBands - 1);
        for (int b = 0; b < SnowpackTableElevBands; b++)
            bands[b] = SnowpackTableMinElevAslMeters + span * (Fraction.Of(b) / denom);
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

    private static SeedClimatePriors BuildSeedClimatePriors(int seed)
    {
        Fraction Phase(int salt) => ModelMath.HashUnit(seed, salt) * TwoPi;
        return new SeedClimatePriors(
            TempWavePhaseARad: Phase(901),
            TempWavePhaseBRad: Phase(902),
            SlpWavePhase1Rad: Phase(951),
            SlpWavePhase2Rad: Phase(952),
            WindDriftPhase1Rad: Phase(911),
            WindDriftPhase2Rad: Phase(912),
            MonsoonSwingPhaseRad: Phase(914),
            GustSpeedPhase1Rad: Phase(921),
            GustSpeedPhase2Rad: Phase(922),
            GustSpeedPhase3Rad: Phase(923),
            GustSpeedPhase4Rad: Phase(924),
            GustVeerPhase1Rad: Phase(931),
            GustVeerPhase2Rad: Phase(932),
            GustVeerPhase3Rad: Phase(933),
            GustVeerPhase4Rad: Phase(934),
            PressureGradPhase1Rad: Phase(941),
            PressureGradPhase2Rad: Phase(942),
            PressureGradPhase3Rad: Phase(943));
    }

    private static Fraction WrapPeriodic(Fraction value, Fraction period)
    {
        Fraction wrapped = value - (value / period).Floor() * period;
        return wrapped >= period || wrapped < Fraction.Zero ? Fraction.Zero : wrapped;
    }

    private static Fraction WrapDayOfYear(Fraction rawDoy)
        => WrapPeriodic(rawDoy - Fraction.One, DaysPerYear) + Fraction.One;

    private static Fraction WrapHourOfDay(Fraction rawHour)
        => WrapPeriodic(rawHour, HoursPerDay);

    private static Fraction WorldTimeToAbsDays(
        Fraction startDayOfYear,
        Fraction startHourOfDay,
        Fraction hourScrubOffsetHours,
        WorldTimeSeconds worldTime)
    {
        Fraction absHours = (startDayOfYear - Fraction.One) * HoursPerDay
            + startHourOfDay
            + hourScrubOffsetHours
            + worldTime.Seconds() / SecondsPerHour;
        return absHours / HoursPerDay;
    }

    private static Fraction WorldTimeToAbsDays(WeatherStateSnapshot s, WorldTimeSeconds worldTime)
        => WorldTimeToAbsDays(s.StartDayOfYear, s.StartHourOfDay, s.HourScrubOffsetHours, worldTime);

    private static WorldTimeSeconds AbsDaysToWorldTime(WeatherStateSnapshot s, Fraction absDays)
    {
        Fraction startAbsDays = (s.StartDayOfYear - Fraction.One)
            + (s.StartHourOfDay + s.HourScrubOffsetHours) / HoursPerDay;
        return WorldTimeSeconds.Seconds((absDays - startAbsDays) * SecondsPerDay);
    }

    private static void DecomposeCalendar(
        Fraction absDays,
        out int yearNumber,
        out Fraction doy,
        out Fraction hour,
        out RockiesSeason season)
    {
        long dayIndex = absDays.FloorToLong();
        Fraction fracDay = absDays - Fraction.Of(dayIndex);
        if (fracDay >= Fraction.One)
        {
            dayIndex++;
            fracDay = Fraction.Zero;
        }
        else if (fracDay < Fraction.Zero)
        {
            fracDay = Fraction.Zero;
        }

        long yearIdx = FloorDivLong(dayIndex, 365L);
        long dayInYear = dayIndex - yearIdx * 365L;
        yearNumber = (int)yearIdx + 1;
        doy = Fraction.Of(dayInYear + 1L) + fracDay;
        hour = fracDay * HoursPerDay;
        if (hour >= HoursPerDay || hour < Fraction.Zero)
            hour = Fraction.Zero;

        season = GetSeasonForDayOfYear(doy);
    }

    private static long FloorDivLong(long dividend, long divisor)
    {
        long q = dividend / divisor;
        long r = dividend % divisor;
        return r < 0L ? q - 1L : q;
    }

    private static Fraction HashLongUnit(int seed, WeatherHashDomain domain, long index, int channel)
    {
        int hiMix = unchecked((int)((index >> 32) * 16777619L));
        int salt = domain switch
        {
            WeatherHashDomain.FrontCycle => unchecked((int)(index * 19L + 4100 + channel) ^ hiMix),
            WeatherHashDomain.ChinookCycle => unchecked((int)(index * 19L + 5100 + channel) ^ hiMix),
            WeatherHashDomain.SummerMonsoonDay => channel == 5
                ? unchecked((int)(index * 19L + 6101) ^ hiMix)
                : unchecked(((int)(index * 13L) ^ hiMix) + 700 + channel),
            WeatherHashDomain.MonsoonWindDrift => unchecked(((int)(index * 17L) ^ hiMix) + 913),
            WeatherHashDomain.LightningCurrent => unchecked((int)index + channel - 1),
            _ => unchecked((int)(index * 19L + (int)domain * 1000 + channel) ^ hiMix),
        };
        return ModelMath.HashUnit(seed, salt);
    }

    private static Fraction HashTileUnit(int seed, WeatherHashDomain domain, long dayIdx, long tx, long tz, int channel)
    {
        int ch = domain == WeatherHashDomain.PrimaryMonsoonTile ? 6101 + channel : channel;
        long h = unchecked(dayIdx * 73856093L ^ tx * 19349663L ^ tz * 83492791L ^ (ch * 2654435761L));
        int salt = unchecked((int)h ^ (int)(h >> 32));
        return ModelMath.HashUnit(seed, salt);
    }

    private static TempC ClampTempC(Fraction tempC)
        => TempC.C(Fraction.Max(AbsoluteZeroC, tempC));

    private void ThrowIfSnowpackLutSkipped()
    {
        if (_skipSnowpackLut)
            throw new InvalidOperationException("This RockiesWeatherModel was created with skipSnowpackLut: true and does not maintain a snowpack table.");
    }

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

    /// <summary>Cloud attenuation included. Apply slope, sky view and canopy at the receiving surface.</summary>
    public readonly record struct ShortwaveRadiation(
        IrradianceWPerM2 DirectNormalWPerM2,
        IrradianceWPerM2 DiffuseHorizontalWPerM2,
        Fraction SunDirX,
        Fraction SunDirY,
        Fraction SunDirZ);

    /// <summary>
    /// Parses a case-insensitive weather override token or alias into <see cref="RockiesWeatherOverride"/>.
    /// Returns <c>false</c> and <see cref="RockiesWeatherOverride.Auto"/> for null, empty, or unknown tokens.
    /// </summary>
    public static bool TryParseWeatherOverride(string? name, out RockiesWeatherOverride weatherOverride)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            weatherOverride = RockiesWeatherOverride.Auto;
            return false;
        }

        switch (name.Trim().ToLowerInvariant())
        {
            case "auto":
                weatherOverride = RockiesWeatherOverride.Auto;
                return true;
            case "clear":
            case "sunny":
            case "warm":
            case "clearwarm":
                weatherOverride = RockiesWeatherOverride.ClearWarm;
                return true;
            case "snow":
            case "snowstorm":
            case "winter":
            case "wintersnowstorm":
                weatherOverride = RockiesWeatherOverride.WinterSnowstorm;
                return true;
            case "rain":
            case "upslope":
            case "spring":
            case "springupslopestorm":
                weatherOverride = RockiesWeatherOverride.SpringUpslopeStorm;
                return true;
            case "thunderstorm":
            case "tstorm":
            case "monsoon":
            case "lightning":
            case "summermonsoonstorm":
                weatherOverride = RockiesWeatherOverride.SummerMonsoonStorm;
                return true;
            case "cold":
            case "freeze":
            case "freezing":
            case "freezingnight":
            case "freezing_night":
                weatherOverride = RockiesWeatherOverride.FreezingNight;
                return true;
            case "wind":
            case "windy":
            case "ridge":
            case "windyridge":
                weatherOverride = RockiesWeatherOverride.WindyRidge;
                return true;
            case "storm":
            case "blizzard":
            case "alpineblizzard":
                weatherOverride = RockiesWeatherOverride.AlpineBlizzard;
                return true;
            case "chinook":
            case "chinookwindstorm":
                weatherOverride = RockiesWeatherOverride.ChinookWindstorm;
                return true;
            default:
                weatherOverride = RockiesWeatherOverride.Auto;
                return false;
        }
    }
}
