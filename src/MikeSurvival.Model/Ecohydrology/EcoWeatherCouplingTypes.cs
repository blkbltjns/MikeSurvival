using System;

namespace MikeSurvival.Model;

/// <summary>
/// Vegetation-to-hydrology coupling state for a single L3 (54 m) unified container cell.
/// Drives canopy rain/snow interception, Beer-Lambert snowmelt shading, separated bare-soil
/// evaporation, and LAI-driven stomatal conductance / transpiration coupling.
/// </summary>
public readonly struct SubCellVegetationCoupling
{
    public LeafAreaIndex OverstoryLai { get; }
    public LeafAreaIndex UnderstoryLai { get; }
    public LeafAreaIndex ActiveTranspirationLai { get; }
    public Fraction OverstoryCoverFrac { get; }
    public Fraction CanopyInterceptionFrac { get; }
    public Fraction CanopyTransmittanceFrac { get; }
    public Fraction GroundWindMultiplierFrac { get; }
    public Fraction BareGroundFrac { get; }
    public Meter RainInterceptionCapacityMeters { get; }
    public Meter SnowInterceptionCapacityMeters { get; }
    public ConductanceMps CanopyConductanceMps { get; }
    public WorldSeconds TimeSinceRainSeconds { get; }

    public SubCellVegetationCoupling(
        LeafAreaIndex overstoryLai,
        LeafAreaIndex understoryLai,
        LeafAreaIndex activeTranspirationLai,
        Fraction overstoryCoverFrac,
        Fraction canopyInterceptionFrac,
        Fraction canopyTransmittanceFrac,
        Fraction groundWindMultiplierFrac,
        Fraction bareGroundFrac,
        Meter rainInterceptionCapacityMeters,
        Meter snowInterceptionCapacityMeters,
        ConductanceMps canopyConductanceMps,
        WorldSeconds timeSinceRainSeconds)
    {
        OverstoryLai = overstoryLai;
        UnderstoryLai = understoryLai;
        ActiveTranspirationLai = activeTranspirationLai;
        OverstoryCoverFrac = overstoryCoverFrac.Limit01();
        CanopyInterceptionFrac = canopyInterceptionFrac.Limit01();
        CanopyTransmittanceFrac = canopyTransmittanceFrac.Limit01();
        GroundWindMultiplierFrac = groundWindMultiplierFrac.Limit01();
        BareGroundFrac = bareGroundFrac.Limit01();
        RainInterceptionCapacityMeters = Meter.Max(Meter.Zero, rainInterceptionCapacityMeters);
        SnowInterceptionCapacityMeters = Meter.Max(Meter.Zero, snowInterceptionCapacityMeters);
        CanopyConductanceMps = canopyConductanceMps;
        TimeSinceRainSeconds = WorldSeconds.Max(WorldSeconds.Zero, timeSinceRainSeconds);
    }
}

/// <summary>
/// Dynamic per-L3 vegetation coupling provider allowing <see cref="EcohydrologyField"/>
/// (or scenario fixtures) to supply live phenology, LAI, transmittance, and drying state.
/// </summary>
public delegate SubCellVegetationCoupling SubCellVegetationCouplingProvider(
    int worldSubX,
    int worldSubZ,
    WorldTimeSeconds tickStartTime,
    Fraction soilSaturationFrac);

/// <summary>Instantaneous meteorological forcing for an L3 (54 m) ecohydrology cell.</summary>
public readonly struct WatershedWeatherForcing
{
    private static readonly Fraction MmPerHourToMps = Fraction.Of(0.001 / 3600.0);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);

    public TempC AirTempC { get; }
    public Fraction RelativeHumidityFrac { get; }
    public IrradianceWPerM2 SolarIrradianceWPerM2 { get; }
    public SpeedMps RainRateMps { get; }
    public SpeedMps SnowSweRateMps { get; }
    public SpeedMps WindSpeedMps { get; }
    public AngleRad? WindYawRadians { get; }
    public Fraction CloudCoverFrac { get; }
    public PressureKpa? StationPressureKpa { get; }

    public WatershedWeatherForcing(
        TempC airTempC,
        Fraction relativeHumidityFrac,
        IrradianceWPerM2 solarIrradianceWPerM2,
        SpeedMps rainRateMps,
        SpeedMps snowSweRateMps,
        SpeedMps windSpeedMps,
        Fraction cloudCoverFrac,
        AngleRad? windYawRadians = null,
        PressureKpa? stationPressureKpa = null)
    {
        AirTempC = airTempC;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        SolarIrradianceWPerM2 = solarIrradianceWPerM2;
        RainRateMps = rainRateMps;
        SnowSweRateMps = snowSweRateMps;
        WindSpeedMps = windSpeedMps;
        WindYawRadians = windYawRadians;
        CloudCoverFrac = cloudCoverFrac.Limit01();
        StationPressureKpa = stationPressureKpa;
    }

    /// <summary>Converts a stateless <see cref="RockiesWeatherSample"/> into SI weather forcing.</summary>
    public static WatershedWeatherForcing FromRockiesSample(in RockiesWeatherSample sample)
    {
        IrradianceWPerM2 solar = sample.SolarRadiationWPerM2;
        SpeedMps rain = SpeedMps.Mps(sample.RainRateMmPerHour.MmPerHour() * MmPerHourToMps);
        SpeedMps snow = SpeedMps.Mps((sample.SnowSweRateMmPerHour + sample.GraupelRateMmPerHour).MmPerHour() * MmPerHourToMps);

        return new WatershedWeatherForcing(
            airTempC: sample.AirTempC,
            relativeHumidityFrac: sample.RelativeHumidityFrac,
            solarIrradianceWPerM2: solar,
            rainRateMps: rain,
            snowSweRateMps: snow,
            windSpeedMps: sample.WindSpeedMps,
            cloudCoverFrac: sample.CloudCoverFrac,
            windYawRadians: AngleRad.Atan2(sample.SurfaceWindDirZFrac, sample.SurfaceWindDirXFrac),
            stationPressureKpa: sample.StationPressureKpa);
    }

    /// <summary>Averages four diurnal quarter-day forcings, preserving wind direction from the peak-wind quarter.</summary>
    internal static WatershedWeatherForcing AverageFourQuarters(
        in WatershedWeatherForcing q0,
        in WatershedWeatherForcing q1,
        in WatershedWeatherForcing q2,
        in WatershedWeatherForcing q3)
    {
        TempC meanT = TempC.C(QuarterFrac * (q0.AirTempC.Celsius() + q1.AirTempC.Celsius() + q2.AirTempC.Celsius() + q3.AirTempC.Celsius()));
        Fraction meanRh = QuarterFrac * (q0.RelativeHumidityFrac + q1.RelativeHumidityFrac + q2.RelativeHumidityFrac + q3.RelativeHumidityFrac);
        IrradianceWPerM2 meanSol = (q0.SolarIrradianceWPerM2 + q1.SolarIrradianceWPerM2 + q2.SolarIrradianceWPerM2 + q3.SolarIrradianceWPerM2) * QuarterFrac;
        SpeedMps meanRain = (q0.RainRateMps + q1.RainRateMps + q2.RainRateMps + q3.RainRateMps) * QuarterFrac;
        SpeedMps meanSnow = (q0.SnowSweRateMps + q1.SnowSweRateMps + q2.SnowSweRateMps + q3.SnowSweRateMps) * QuarterFrac;
        SpeedMps meanWind = (q0.WindSpeedMps + q1.WindSpeedMps + q2.WindSpeedMps + q3.WindSpeedMps) * QuarterFrac;
        Fraction meanCloud = QuarterFrac * (q0.CloudCoverFrac + q1.CloudCoverFrac + q2.CloudCoverFrac + q3.CloudCoverFrac);
        WatershedWeatherForcing first = q0.WindSpeedMps >= q1.WindSpeedMps ? q0 : q1;
        WatershedWeatherForcing second = q2.WindSpeedMps >= q3.WindSpeedMps ? q2 : q3;
        AngleRad? peakYaw = first.WindSpeedMps >= second.WindSpeedMps ? first.WindYawRadians : second.WindYawRadians;
        PressureKpa? meanPressure = q0.StationPressureKpa is PressureKpa p0
            && q1.StationPressureKpa is PressureKpa p1
            && q2.StationPressureKpa is PressureKpa p2
            && q3.StationPressureKpa is PressureKpa p3
            ? (p0 + p1 + p2 + p3) * QuarterFrac
            : null;
        return new WatershedWeatherForcing(meanT, meanRh, meanSol, meanRain, meanSnow, meanWind, meanCloud, peakYaw, meanPressure);
    }
}

/// <summary>Pure deterministic weather sampler evaluated at signed <see cref="WorldTimeSeconds"/>.</summary>
public delegate WatershedWeatherForcing WatershedWeatherSampler(
    Meter xMeters,
    Meter zMeters,
    Meter elevAslMeters,
    WorldTimeSeconds worldTime,
    Fraction normalXFrac,
    Fraction normalYFrac,
    Fraction normalZFrac);

/// <summary>
/// Hoisted per-instant synoptic weather snapshot built once per tick from
/// <see cref="RockiesWeatherModel"/> (2 elevation probes per instant).
/// Evaluates exact temperature lapse, wind elevation scaling, humidity-dependent rain/snow
/// phase partitioning, and 40°N slope-aspect irradiance per cell via
/// <see cref="SolarGeometryAndIrradiance.ComputeSlopeIrradiance"/>.
/// </summary>
public readonly struct WatershedSynopticInstant
{
    private static readonly PressureKpa StandardSeaLevelPressureKpa = PressureKpa.Kpa(Fraction.Of(101.325));
    private static readonly Fraction MmPerHourToMps = Fraction.Of(0.001 / 3600.0);
    private static readonly Fraction DaysPerYear = Fraction.Of(365.0);
    private static readonly Fraction HoursPerDay = Fraction.Of(24.0);
    private static readonly Fraction SecondsPerDay = Fraction.Of(86400.0);
    private static readonly Meter ElevationProbeSpanMeters = Meter.Create(1000.0);

    public Meter BaseElevAslMeters { get; }
    public TempC BaseAirTempC { get; }
    public TempLapseCPerMeter LapseRateCPerMeter { get; }
    public Fraction RelativeHumidityFrac { get; }
    public Fraction CloudCoverFrac { get; }
    public SpeedMps BaseWindSpeedMps { get; }
    public AngleRad? WindYawRadians { get; }
    public SpeedMps TotalPrecipRateMps { get; }
    public PressureKpa SeaLevelPressureKpa { get; }
    public Fraction GraupelFrac { get; }

    public bool SunIsUp { get; }
    public Fraction SunDirX { get; }
    public Fraction SunDirY { get; }
    public Fraction SunDirZ { get; }

    public WatershedSynopticInstant(
        Meter baseElevAslMeters,
        TempC baseAirTempC,
        TempLapseCPerMeter lapseRateCPerMeter,
        Fraction relativeHumidityFrac,
        Fraction cloudCoverFrac,
        SpeedMps baseWindSpeedMps,
        SpeedMps totalPrecipRateMps,
        bool sunIsUp,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        PressureKpa? seaLevelPressureKpa = null,
        Fraction? graupelFrac = null,
        AngleRad? windYawRadians = null)
    {
        BaseElevAslMeters = baseElevAslMeters;
        BaseAirTempC = baseAirTempC;
        LapseRateCPerMeter = lapseRateCPerMeter;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        CloudCoverFrac = cloudCoverFrac.Limit01();
        BaseWindSpeedMps = baseWindSpeedMps;
        WindYawRadians = windYawRadians;
        TotalPrecipRateMps = totalPrecipRateMps;
        SeaLevelPressureKpa = seaLevelPressureKpa ?? StandardSeaLevelPressureKpa;
        GraupelFrac = (graupelFrac ?? Fraction.Zero).Limit01();
        SunIsUp = sunIsUp;
        SunDirX = sunDirX;
        SunDirY = sunDirY;
        SunDirZ = sunDirZ;
    }

    /// <summary>
    /// Builds an exact synoptic instant frame from <paramref name="weatherModel"/> at <paramref name="worldTime"/>
    /// reading the atomic calendar origin directly from <paramref name="weatherModel"/>.
    /// </summary>
    public static WatershedSynopticInstant BuildFromRockiesModel(
        RockiesWeatherModel weatherModel,
        WorldTimeSeconds worldTime,
        Meter probeXMeters = default,
        Meter probeZMeters = default)
        => BuildFromRockiesModel(
            weatherModel,
            WatershedWeatherSamplers.ComputeImmutableStartTotalDays(weatherModel),
            worldTime,
            probeXMeters,
            probeZMeters);

    /// <summary>
    /// Builds an exact synoptic instant frame from <paramref name="weatherModel"/> at <paramref name="worldTime"/>
    /// using 2 stateless <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/> probes
    /// at (<paramref name="probeXMeters"/>, <paramref name="probeZMeters"/>).
    /// </summary>
    public static WatershedSynopticInstant BuildFromRockiesModel(
        RockiesWeatherModel weatherModel,
        Fraction immutableStartTotalDays,
        WorldTimeSeconds worldTime,
        Meter probeXMeters = default,
        Meter probeZMeters = default)
    {
        Meter elev0 = weatherModel.BaseElevAslMeters;
        Meter elev1 = elev0 + ElevationProbeSpanMeters;

        RockiesWeatherSample s0 = weatherModel.SampleAt(probeXMeters, probeZMeters, elev0, worldTime);
        RockiesWeatherSample s1 = weatherModel.SampleAt(probeXMeters, probeZMeters, elev1, worldTime);

        TempLapseCPerMeter lapseRateCPerMeter = TempLapseCPerMeter.FromCPerKm(s0.AirTempC - s1.AirTempC);
        Fraction windScale0 = RockiesWeatherModel.ComputeAltitudeWindScale(elev0);
        SpeedMps baseWind = s0.WindSpeedMps / windScale0;
        SpeedMps totalPrecipMps = SpeedMps.Mps(s0.PrecipRateMmPerHour.MmPerHour() * MmPerHourToMps);

        // Exact 40°N solar geometry delegated to SolarGeometryAndIrradiance.
        Fraction absDays = immutableStartTotalDays + worldTime.Seconds() / SecondsPerDay;
        long yearIdx = (absDays / DaysPerYear).FloorToLong();
        Fraction daysInYear = absDays - Fraction.Of(yearIdx) * DaysPerYear;
        Fraction doy = Fraction.One + daysInYear;
        if (doy >= Fraction.Of(366.0))
            doy = Fraction.One;
        Fraction hour = (daysInYear - daysInYear.Floor()) * HoursPerDay;
        if (hour >= HoursPerDay || hour < Fraction.Zero)
            hour = Fraction.Zero;

        SolarGeometryAndIrradiance.ComputeSolarDirectionAndEccentricity(
            doy, hour, out Fraction sunX, out Fraction sunY, out Fraction sunZ, out _);
        bool sunUp = sunY > Fraction.Zero;

        return new WatershedSynopticInstant(
            baseElevAslMeters: elev0,
            baseAirTempC: s0.AirTempC,
            lapseRateCPerMeter: lapseRateCPerMeter,
            relativeHumidityFrac: s0.RelativeHumidityFrac,
            cloudCoverFrac: s0.CloudCoverFrac.Limit01(),
            baseWindSpeedMps: baseWind,
            totalPrecipRateMps: totalPrecipMps,
            sunIsUp: sunUp,
            sunDirX: sunX,
            sunDirY: sunY,
            sunDirZ: sunZ,
            seaLevelPressureKpa: s0.SeaLevelPressureKpa,
            graupelFrac: s0.GraupelFrac,
            windYawRadians: AngleRad.Atan2(s0.SurfaceWindDirZFrac, s0.SurfaceWindDirXFrac));
    }

    /// <summary>Evaluates exact local meteorological forcing at (<paramref name="elevAslMeters"/>, normal).</summary>
    public WatershedWeatherForcing EvaluateAt(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        TempC airTempC = BaseAirTempC - LapseRateCPerMeter * (elevAslMeters - BaseElevAslMeters);

        SpeedMps rainMps = SpeedMps.Zero;
        SpeedMps snowMps = SpeedMps.Zero;
        if (TotalPrecipRateMps > SpeedMps.Zero)
        {
            Fraction rainFrac = RockiesWeatherModel.ComputeRainFrac(airTempC, RelativeHumidityFrac);
            Fraction localGraupelFrac = RockiesWeatherModel.ScaleGraupelFracForTemperature(
                GraupelFrac, BaseAirTempC, airTempC);
            Fraction liquidFrac = (Fraction.One - localGraupelFrac) * rainFrac;
            rainMps = TotalPrecipRateMps * liquidFrac;
            snowMps = TotalPrecipRateMps - rainMps;
        }

        PressureKpa stationP = RockiesWeatherModel.ComputeStationPressureKpa(SeaLevelPressureKpa, elevAslMeters, airTempC);

        IrradianceWPerM2 solar = IrradianceWPerM2.Zero;
        if (SunIsUp)
        {
            Fraction lenSq = normalXFrac * normalXFrac + normalYFrac * normalYFrac + normalZFrac * normalZFrac;
            if (lenSq > Fraction.Of(1e-12))
            {
                (IrradianceWPerM2 direct, IrradianceWPerM2 diffuse) = SolarGeometryAndIrradiance.ComputeSlopeIrradiance(
                    SunDirX,
                    SunDirY,
                    SunDirZ,
                    elevAslMeters,
                    airTempC,
                    CloudCoverFrac,
                    normalXFrac,
                    normalYFrac,
                    normalZFrac);
                solar = direct + diffuse;
            }
        }

        SpeedMps windMps = BaseWindSpeedMps * RockiesWeatherModel.ComputeAltitudeWindScale(elevAslMeters);

        return new WatershedWeatherForcing(
            airTempC: airTempC,
            relativeHumidityFrac: RelativeHumidityFrac,
            solarIrradianceWPerM2: solar,
            rainRateMps: rainMps,
            snowSweRateMps: snowMps,
            windSpeedMps: windMps,
            cloudCoverFrac: CloudCoverFrac,
            windYawRadians: WindYawRadians,
            stationPressureKpa: stationP);
    }
}

/// <summary>
/// Per-tick immutable weather frame hoisted once per canonical tick outside all cell loops.
/// Either evaluates fast hoisted <see cref="WatershedSynopticInstant"/> frames (1 for sub-daily,
/// 4 diurnal quadrature instants for daily) or delegates to a custom <see cref="WatershedWeatherSampler"/>.
/// </summary>
public readonly struct WatershedTickWeatherFrame
{
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);

    private readonly bool _useHoistedSynoptic;
    private readonly bool _isDaily;
    private readonly WatershedSynopticInstant _q0;
    private readonly WatershedSynopticInstant _q1;
    private readonly WatershedSynopticInstant _q2;
    private readonly WatershedSynopticInstant _q3;
    private readonly WatershedWeatherSampler? _customSampler;
    private readonly WorldTimeSeconds _tickStartTime;
    private readonly WorldSeconds _dt;

    public static WatershedTickWeatherFrame FromHoistedSubDaily(in WatershedSynopticInstant instant)
        => new(useHoisted: true, isDaily: false, in instant, default, default, default, null, WorldTimeSeconds.Zero, WorldSeconds.Zero);

    public static WatershedTickWeatherFrame FromHoistedDaily(
        in WatershedSynopticInstant q0,
        in WatershedSynopticInstant q1,
        in WatershedSynopticInstant q2,
        in WatershedSynopticInstant q3)
        => new(useHoisted: true, isDaily: true, in q0, in q1, in q2, in q3, null, WorldTimeSeconds.Zero, WorldSeconds.Zero);

    public static WatershedTickWeatherFrame FromCustomSampler(
        WatershedWeatherSampler sampler,
        WorldTimeSeconds tickStartTime,
        WorldSeconds dt,
        bool isDaily)
        => new(useHoisted: false, isDaily: isDaily, default, default, default, default, sampler, tickStartTime, dt);

    private WatershedTickWeatherFrame(
        bool useHoisted,
        bool isDaily,
        in WatershedSynopticInstant q0,
        in WatershedSynopticInstant q1,
        in WatershedSynopticInstant q2,
        in WatershedSynopticInstant q3,
        WatershedWeatherSampler? customSampler,
        WorldTimeSeconds tickStartTime,
        WorldSeconds dt)
    {
        _useHoistedSynoptic = useHoisted;
        _isDaily = isDaily;
        _q0 = q0;
        _q1 = q1;
        _q2 = q2;
        _q3 = q3;
        _customSampler = customSampler;
        _tickStartTime = tickStartTime;
        _dt = dt;
    }

    public WatershedWeatherForcing EvaluateAt(
        Meter wx,
        Meter wz,
        Meter elevAslMeters,
        Fraction nx,
        Fraction ny,
        Fraction nz)
    {
        if (_useHoistedSynoptic)
        {
            if (!_isDaily)
                return _q0.EvaluateAt(elevAslMeters, nx, ny, nz);

            WatershedWeatherForcing f0 = _q0.EvaluateAt(elevAslMeters, nx, ny, nz);
            WatershedWeatherForcing f1 = _q1.EvaluateAt(elevAslMeters, nx, ny, nz);
            WatershedWeatherForcing f2 = _q2.EvaluateAt(elevAslMeters, nx, ny, nz);
            WatershedWeatherForcing f3 = _q3.EvaluateAt(elevAslMeters, nx, ny, nz);
            return WatershedWeatherForcing.AverageFourQuarters(in f0, in f1, in f2, in f3);
        }

        WatershedWeatherSampler sampler = _customSampler!;
        if (!_isDaily)
            return sampler(wx, wz, elevAslMeters, _tickStartTime + _dt * HalfFrac, nx, ny, nz);

        WorldSeconds qDt = _dt * QuarterFrac;
        WatershedWeatherForcing q0 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * HalfFrac, nx, ny, nz);
        WatershedWeatherForcing q1 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(1.5), nx, ny, nz);
        WatershedWeatherForcing q2 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(2.5), nx, ny, nz);
        WatershedWeatherForcing q3 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(3.5), nx, ny, nz);
        return WatershedWeatherForcing.AverageFourQuarters(in q0, in q1, in q2, in q3);
    }
}

/// <summary>Per-tick weather frame builder hoisted outside cell stepping loops.</summary>
public delegate WatershedTickWeatherFrame WatershedTickWeatherFrameBuilder(
    WorldTimeSeconds tickStartTime,
    WorldSeconds dt,
    bool isDailyTick);

/// <summary>Standard pure deterministic weather sampler adapters.</summary>
public static class WatershedWeatherSamplers
{
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);
    private static readonly Fraction DaysPerYear = Fraction.Of(365.0);
    private static readonly Fraction HoursPerDay = Fraction.Of(24.0);
    private static readonly Fraction SecondsPerDay = Fraction.Of(86400.0);
    private static readonly Meter DefaultSpatialVariationRadiusMeters = Meter.Create(35000.0);

    /// <summary>
    /// Atomically reads the effective Day-0 calendar offset in days within [0, 365) from
    /// <see cref="RockiesWeatherModel.ReadClockState"/>, eliminating torn multi-property reads
    /// and staying synchronized after intra-day time scrubbing.
    /// </summary>
    public static Fraction ComputeImmutableStartTotalDays(RockiesWeatherModel weatherModel)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        WeatherClockState clock = weatherModel.ReadClockState();
        return ComputeImmutableStartTotalDays(in clock);
    }

    private static Fraction ComputeImmutableStartTotalDays(in WeatherClockState clock)
    {
        int currentDayInt = clock.DayOfYear.FloorToInt();
        Fraction currentDaysInYear = Fraction.Of(currentDayInt - 1)
            + clock.HourOfDay.Hours() / HoursPerDay;
        Fraction elapsedDays = clock.SimTimeSeconds.Seconds() / SecondsPerDay;
        Fraction rawStartDays = currentDaysInYear - elapsedDays;
        long wrapYears = (rawStartDays / DaysPerYear).FloorToLong();
        return rawStartDays - Fraction.Of(wrapYears) * DaysPerYear;
    }

    /// <summary>Effective Day-0 day-of-year in [1, 366) recovered atomically from <paramref name="weatherModel"/>.</summary>
    public static Fraction ComputeImmutableStartDayOfYear(RockiesWeatherModel weatherModel)
        => Fraction.One + ComputeImmutableStartTotalDays(weatherModel);

    private static WatershedWeatherSampler FromRockiesModel(
        RockiesWeatherModel weatherModel,
        Func<Meter, Meter, (Fraction DhDx, Fraction DhDz)>? mesoscaleSlopeSampler)
    {
        if (mesoscaleSlopeSampler is null)
        {
            return (x, z, elev, worldTime, nx, ny, nz) =>
            {
                RockiesWeatherSample sample = weatherModel.SampleAt(x, z, elev, worldTime, nx, ny, nz);
                return WatershedWeatherForcing.FromRockiesSample(in sample);
            };
        }

        return (x, z, elev, worldTime, nx, ny, nz) =>
        {
            (Fraction dhdx, Fraction dhdz) = mesoscaleSlopeSampler(x, z);
            RockiesWeatherSample sample = weatherModel.SampleAt(x, z, elev, worldTime, nx, ny, nz, dhdx, dhdz);
            return WatershedWeatherForcing.FromRockiesSample(in sample);
        };
    }

    /// <summary>
    /// Builds a per-tick weather frame builder backed by <paramref name="weatherModel"/>.
    /// Uses the fast 2-probe hoisted <see cref="WatershedSynopticInstant"/> path whenever the
    /// bounded region (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>,
    /// <paramref name="radiusMeters"/>) is spatially uniform on the tick (or when a spatially
    /// uniform weather override is active), reading the atomic calendar origin per tick so
    /// intra-day time scrubbing immediately updates solar geometry, and resolves each query
    /// spatially whenever active storm/frontal variation, a <paramref name="mesoscaleSlopeSampler"/>,
    /// or unbounded Auto/SummerMonsoonStorm weather is present.
    /// </summary>
    public static WatershedTickWeatherFrameBuilder CreateRockiesTickFrameBuilder(
        RockiesWeatherModel weatherModel,
        Func<Meter, Meter, (Fraction DhDx, Fraction DhDz)>? mesoscaleSlopeSampler = null,
        Meter? centerXMeters = null,
        Meter? centerZMeters = null,
        Meter? radiusMeters = null)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        bool hasExplicitRegion = centerXMeters.HasValue || centerZMeters.HasValue || radiusMeters.HasValue;
        Meter probeXMeters = centerXMeters ?? Meter.Zero;
        Meter probeZMeters = centerZMeters ?? Meter.Zero;
        Meter effRadiusMeters = radiusMeters ?? DefaultSpatialVariationRadiusMeters;
        WatershedWeatherSampler spatialSampler = FromRockiesModel(weatherModel, mesoscaleSlopeSampler);

        return (tickStartTime, dt, isDailyTick) =>
        {
            if (mesoscaleSlopeSampler is not null)
                return WatershedTickWeatherFrame.FromCustomSampler(spatialSampler, tickStartTime, dt, isDailyTick);

            WeatherClockState clock = weatherModel.ReadClockState();
            if (!hasExplicitRegion
                && (clock.Override == RockiesWeatherOverride.Auto
                    || clock.Override == RockiesWeatherOverride.SummerMonsoonStorm))
            {
                return WatershedTickWeatherFrame.FromCustomSampler(spatialSampler, tickStartTime, dt, isDailyTick);
            }

            Fraction startTotalDays = ComputeImmutableStartTotalDays(in clock);

            if (!isDailyTick)
            {
                WorldTimeSeconds midTime = tickStartTime + dt * HalfFrac;
                if (hasExplicitRegion
                    && weatherModel.HasSpatialVariationAt(midTime, probeXMeters, probeZMeters, effRadiusMeters, clock.Override))
                {
                    return WatershedTickWeatherFrame.FromCustomSampler(spatialSampler, tickStartTime, dt, false);
                }

                WatershedSynopticInstant inst = WatershedSynopticInstant.BuildFromRockiesModel(
                    weatherModel, startTotalDays, midTime, probeXMeters, probeZMeters);
                return WatershedTickWeatherFrame.FromHoistedSubDaily(in inst);
            }

            WorldSeconds qDt = dt * QuarterFrac;
            WorldTimeSeconds q0Time = tickStartTime + qDt * HalfFrac;
            WorldTimeSeconds q1Time = tickStartTime + qDt * Fraction.Of(1.5);
            WorldTimeSeconds q2Time = tickStartTime + qDt * Fraction.Of(2.5);
            WorldTimeSeconds q3Time = tickStartTime + qDt * Fraction.Of(3.5);
            if (hasExplicitRegion
                && (weatherModel.HasSpatialVariationAt(q0Time, probeXMeters, probeZMeters, effRadiusMeters, clock.Override)
                    || weatherModel.HasSpatialVariationAt(q1Time, probeXMeters, probeZMeters, effRadiusMeters, clock.Override)
                    || weatherModel.HasSpatialVariationAt(q2Time, probeXMeters, probeZMeters, effRadiusMeters, clock.Override)
                    || weatherModel.HasSpatialVariationAt(q3Time, probeXMeters, probeZMeters, effRadiusMeters, clock.Override)))
            {
                return WatershedTickWeatherFrame.FromCustomSampler(spatialSampler, tickStartTime, dt, true);
            }

            WatershedSynopticInstant q0 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, q0Time, probeXMeters, probeZMeters);
            WatershedSynopticInstant q1 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, q1Time, probeXMeters, probeZMeters);
            WatershedSynopticInstant q2 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, q2Time, probeXMeters, probeZMeters);
            WatershedSynopticInstant q3 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, q3Time, probeXMeters, probeZMeters);
            return WatershedTickWeatherFrame.FromHoistedDaily(in q0, in q1, in q2, in q3);
        };
    }
}
