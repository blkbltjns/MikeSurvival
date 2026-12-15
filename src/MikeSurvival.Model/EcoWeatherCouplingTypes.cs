using System;

namespace MikeSurvival.Model;

/// <summary>
/// Vegetation-to-hydrology coupling state for a single L3 (54 m) unified container cell.
/// Drives canopy rain/snow interception, Beer-Lambert snowmelt shading, separated bare-soil
/// evaporation, and LAI-driven stomatal conductance / transpiration coupling.
/// </summary>
public readonly struct SubCellVegetationCoupling
{
    private static readonly Fraction DefaultBeerK = Fraction.Of(0.50);
    private static readonly Fraction CioncoWindAttenExpCoeff = Fraction.Of(-0.36); // Cionco (1978) exp(-0.36 * LAI_woody), matching EcohydrologyField
    private static readonly Meter RainCapPerLaiMeters = Meter.Create(0.0002); // Rutter et al. (1971): 0.2 mm / LAI
    private static readonly Meter HedstromSnowLoadBarSRefMeters = Meter.Create(0.0059); // Hedstrom & Pomeroy (1998) SubalpineConifer bar_S
    private static readonly Fraction RefSnowRhoFactor = Fraction.Of(0.8112); // 0.27 + 46 / 85 kg m^-3 fresh Rockies snow density

    public LeafAreaIndex OverstoryLai { get; }
    public LeafAreaIndex UnderstoryLai { get; }
    public LeafAreaIndex ActiveTranspirationLai { get; }
    public Fraction OverstoryCoverFrac { get; }
    public Fraction CanopyInterceptionFrac { get; }
    public Fraction CanopyTransmittance { get; }
    public Fraction GroundWindMultiplier { get; }
    public Fraction BareGroundFrac { get; }
    public Meter RainInterceptionCapacityMeters { get; }
    public Meter SnowInterceptionCapacityMeters { get; }
    public ConductanceMps CanopyConductanceMps { get; }
    public Fraction DaysSinceRain { get; }

    public SubCellVegetationCoupling(
        LeafAreaIndex overstoryLai,
        LeafAreaIndex understoryLai,
        LeafAreaIndex activeTranspirationLai,
        Fraction overstoryCoverFrac,
        Fraction canopyInterceptionFrac,
        Fraction canopyTransmittance,
        Fraction groundWindMultiplier,
        Fraction bareGroundFrac,
        Meter rainInterceptionCapacityMeters,
        Meter snowInterceptionCapacityMeters,
        ConductanceMps canopyConductanceMps,
        Fraction daysSinceRain)
    {
        OverstoryLai = overstoryLai;
        UnderstoryLai = understoryLai;
        ActiveTranspirationLai = activeTranspirationLai;
        OverstoryCoverFrac = overstoryCoverFrac.Limit01();
        CanopyInterceptionFrac = canopyInterceptionFrac.Limit01();
        CanopyTransmittance = canopyTransmittance.Limit01();
        GroundWindMultiplier = groundWindMultiplier.Limit01();
        BareGroundFrac = bareGroundFrac.Limit01();
        RainInterceptionCapacityMeters = Meter.Max(Meter.Zero, rainInterceptionCapacityMeters);
        SnowInterceptionCapacityMeters = Meter.Max(Meter.Zero, snowInterceptionCapacityMeters);
        CanopyConductanceMps = canopyConductanceMps;
        DaysSinceRain = Fraction.Max(Fraction.Zero, daysSinceRain);
    }

    /// <summary>Completely bare / cleared patch with zero canopy interception and full solar exposure.</summary>
    public static SubCellVegetationCoupling Bare { get; } = FromLai(LeafAreaIndex.Zero, LeafAreaIndex.Zero);

    /// <summary>
    /// Builds a consistent Beer-Lambert vegetation coupling view from overstory and understory LAI.
    /// </summary>
    public static SubCellVegetationCoupling FromLai(
        LeafAreaIndex overstoryLai,
        LeafAreaIndex understoryLai,
        Fraction? extinctionK = null,
        LeafAreaIndex? activeTranspirationLai = null,
        ConductanceMps? canopyConductanceMps = null,
        Fraction? daysSinceRain = null)
    {
        Fraction k = extinctionK ?? DefaultBeerK;
        LeafAreaIndex totalLai = overstoryLai + understoryLai;
        LeafAreaIndex activeLai = activeTranspirationLai ?? totalLai;

        Fraction overstoryTrans = (-(k * overstoryLai.Index())).Exp().Limit01();
        Fraction overstoryCover = (Fraction.One - overstoryTrans).Limit01();
        Fraction totalTrans = (-(k * totalLai.Index())).Exp().Limit01();
        Fraction totalInterception = (Fraction.One - totalTrans).Limit01();
        Fraction windMult = (CioncoWindAttenExpCoeff * overstoryLai.Index()).Exp().Limit01();

        Meter rainCap = RainCapPerLaiMeters * totalLai.Index();
        Meter snowCap = HedstromSnowLoadBarSRefMeters * (overstoryLai.Index() * RefSnowRhoFactor);

        return new SubCellVegetationCoupling(
            overstoryLai: overstoryLai,
            understoryLai: understoryLai,
            activeTranspirationLai: activeLai,
            overstoryCoverFrac: overstoryCover,
            canopyInterceptionFrac: totalInterception,
            canopyTransmittance: totalTrans,
            groundWindMultiplier: windMult,
            bareGroundFrac: totalTrans,
            rainInterceptionCapacityMeters: rainCap,
            snowInterceptionCapacityMeters: snowCap,
            canopyConductanceMps: canopyConductanceMps ?? ConductanceMps.Zero,
            daysSinceRain: daysSinceRain ?? Fraction.Zero);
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

    public TempC AirTempC { get; }
    public Fraction RelativeHumidityFrac { get; }
    public IrradianceWPerM2 SolarIrradianceWPerM2 { get; }
    public SpeedMps RainRateMps { get; }
    public SpeedMps SnowSweRateMps { get; }
    public SpeedMps WindSpeedMps { get; }
    public AngleRad? WindYawRad { get; }
    public Fraction CloudCoverFrac { get; }

    public WatershedWeatherForcing(
        TempC airTempC,
        Fraction relativeHumidityFrac,
        IrradianceWPerM2 solarIrradianceWPerM2,
        SpeedMps rainRateMps,
        SpeedMps snowSweRateMps,
        SpeedMps windSpeedMps,
        Fraction cloudCoverFrac,
        AngleRad? windYawRad = null)
    {
        AirTempC = airTempC;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        SolarIrradianceWPerM2 = solarIrradianceWPerM2;
        RainRateMps = rainRateMps;
        SnowSweRateMps = snowSweRateMps;
        WindSpeedMps = windSpeedMps;
        WindYawRad = windYawRad;
        CloudCoverFrac = cloudCoverFrac.Limit01();
    }

    /// <summary>Converts a stateless <see cref="RockiesWeatherSample"/> into SI weather forcing.</summary>
    public static WatershedWeatherForcing FromRockiesSample(in RockiesWeatherSample sample)
    {
        IrradianceWPerM2 solar = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, sample.SolarRadiationWPerM2));
        SpeedMps rain = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.RainRateMmPerHour) * MmPerHourToMps);
        SpeedMps snow = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.SnowSweRateMmPerHour + sample.GraupelRateMmPerHour) * MmPerHourToMps);

        return new WatershedWeatherForcing(
            airTempC: sample.AirTempC,
            relativeHumidityFrac: sample.RelativeHumidityFrac,
            solarIrradianceWPerM2: solar,
            rainRateMps: rain,
            snowSweRateMps: snow,
            windSpeedMps: sample.WindSpeedMps,
            cloudCoverFrac: sample.CloudCoverFrac,
            windYawRad: AngleRad.Atan2(sample.SynopticWindDirZ, sample.SynopticWindDirX));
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
/// <see cref="RockiesWeatherModel"/> (2 probes total per instant).
/// Evaluates exact temperature lapse, wind elevation scaling, humidity-dependent rain/snow
/// phase partitioning, and 40°N slope-aspect irradiance per cell.
/// </summary>
public readonly struct WatershedSynopticInstant
{
    private static readonly PressureKpa StandardSeaLevelPressureKpa = PressureKpa.Kpa(Fraction.Of(101.325));
    private static readonly Fraction LatitudeRad = Fraction.Of(40.0 * Math.PI / 180.0);
    private static readonly Fraction SinLat = LatitudeRad.Sin();
    private static readonly Fraction CosLat = LatitudeRad.Cos();
    private static readonly Fraction SolarConstantWPerM2 = Fraction.Of(1361.0);
    private static readonly Fraction ClearSkyTransmittance = Fraction.Of(0.75);
    private static readonly Fraction MmPerHourToMps = Fraction.Of(0.001 / 3600.0);
    private static readonly Fraction MinSinSun = Fraction.Of(0.08);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction DaysPerYearFrac = Fraction.Of(365.0);
    private static readonly Fraction HoursPerDayFrac = Fraction.Of(24.0);
    private static readonly Fraction SecondsPerDayFrac = Fraction.Of(86400.0);

    public Meter BaseElevAslMeters { get; }
    public TempC BaseAirTempC { get; }
    public Fraction LapseRateCPerKm { get; }
    public Fraction RelativeHumidityFrac { get; }
    public Fraction CloudCoverFrac { get; }
    public SpeedMps BaseWindSpeedMps { get; }
    public AngleRad? WindYawRad { get; }
    public SpeedMps TotalPrecipRateMps { get; }
    public Fraction RainT50LowC { get; }
    public Fraction RainT50HighC { get; }
    public PressureKpa SeaLevelPressureKpa { get; }
    public Fraction GraupelFrac { get; }

    public bool SunIsUp { get; }
    public Fraction SunDirX { get; }
    public Fraction SunDirY { get; }
    public Fraction SunDirZ { get; }
    public Fraction SolarEccentricity { get; }
    public Fraction CloudTransmittance { get; }
    public Fraction DiffuseMultiplier { get; }

    public WatershedSynopticInstant(
        Meter baseElevAslMeters,
        TempC baseAirTempC,
        Fraction lapseRateCPerKm,
        Fraction relativeHumidityFrac,
        Fraction cloudCoverFrac,
        SpeedMps baseWindSpeedMps,
        SpeedMps totalPrecipRateMps,
        bool sunIsUp,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        Fraction solarEccentricity,
        Fraction cloudTransmittance,
        Fraction diffuseMultiplier,
        PressureKpa? seaLevelPressureKpa = null,
        Fraction? graupelFrac = null,
        AngleRad? windYawRad = null)
    {
        BaseElevAslMeters = baseElevAslMeters;
        BaseAirTempC = baseAirTempC;
        LapseRateCPerKm = lapseRateCPerKm;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        CloudCoverFrac = cloudCoverFrac.Limit01();
        BaseWindSpeedMps = baseWindSpeedMps;
        WindYawRad = windYawRad;
        TotalPrecipRateMps = totalPrecipRateMps;
        SeaLevelPressureKpa = seaLevelPressureKpa ?? StandardSeaLevelPressureKpa;
        GraupelFrac = (graupelFrac ?? Fraction.Zero).Limit01();

        // Jennings et al. (2018) continental humidity-dependent rain/snow phase transition.
        Fraction t50 = (Fraction.Of(2.2) + (Fraction.Of(0.65) - RelativeHumidityFrac) * Fraction.Of(2.5))
            .LimitTo(Fraction.Of(0.6), Fraction.Of(3.4));
        RainT50LowC = t50 - Fraction.Of(1.2);
        RainT50HighC = t50 + Fraction.Of(1.2);

        SunIsUp = sunIsUp;
        SunDirX = sunDirX;
        SunDirY = sunDirY;
        SunDirZ = sunDirZ;
        SolarEccentricity = solarEccentricity;
        CloudTransmittance = cloudTransmittance;
        DiffuseMultiplier = diffuseMultiplier;
    }

    /// <summary>
    /// Builds an exact synoptic instant frame from <paramref name="weatherModel"/> at <paramref name="worldTime"/>
    /// using 2 stateless <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/> probes.
    /// </summary>
    public static WatershedSynopticInstant BuildFromRockiesModel(
        RockiesWeatherModel weatherModel,
        Fraction immutableStartTotalDays,
        WorldTimeSeconds worldTime)
    {
        Meter elev0 = weatherModel.BaseElevAslMeters;
        Meter elev1 = elev0 + Meter.Create(1000.0);

        RockiesWeatherSample s0 = weatherModel.SampleAt(Meter.Zero, Meter.Zero, elev0, worldTime);
        RockiesWeatherSample s1 = weatherModel.SampleAt(Meter.Zero, Meter.Zero, elev1, worldTime);

        Fraction lapseCPerKm = s0.AirTempC - s1.AirTempC;
        Fraction windScale0 = RockiesWeatherModel.ComputeAltitudeWindScale(elev0);
        SpeedMps baseWind = SpeedMps.Mps(s0.WindSpeedMps.Mps() / windScale0);
        SpeedMps totalPrecipMps = SpeedMps.Mps(Fraction.Max(Fraction.Zero, s0.PrecipRateMmPerHour) * MmPerHourToMps);

        // Exact 40°N solar geometry matching RockiesWeatherModel.ComputeSlopeSolarFrac.
        Fraction absDays = immutableStartTotalDays + worldTime.Seconds() / SecondsPerDayFrac;
        long yearIdx = (absDays / DaysPerYearFrac).FloorToLong();
        Fraction daysInYear = absDays - Fraction.Of(yearIdx) * DaysPerYearFrac;
        Fraction doy = Fraction.One + daysInYear;
        if (doy >= Fraction.Of(366.0))
            doy = Fraction.One;
        Fraction hour = (daysInYear - daysInYear.Floor()) * HoursPerDayFrac;
        if (hour >= HoursPerDayFrac || hour < Fraction.Zero)
            hour = Fraction.Zero;

        Fraction degToRad = Fraction.Pi / Fraction.Of(180.0);
        Fraction twoPi = Fraction.Of(2.0) * Fraction.Pi;
        Fraction declDeg = Fraction.Of(23.44) * (twoPi * (Fraction.Of(284.0) + doy) / DaysPerYearFrac).Sin();
        Fraction declRad = declDeg * degToRad;
        Fraction haRad = (hour - Fraction.Of(12.0)) * Fraction.Of(15.0) * degToRad;

        Fraction sinDec = declRad.Sin();
        Fraction cosDec = declRad.Cos();
        Fraction sinHa = haRad.Sin();
        Fraction cosHa = haRad.Cos();

        Fraction sx = -(cosDec * sinHa);
        Fraction sy = SinLat * sinDec + CosLat * cosDec * cosHa;
        Fraction sz = SinLat * cosDec * cosHa - CosLat * sinDec;

        Fraction invLen = Fraction.One / (sx * sx + sy * sy + sz * sz).Sqrt();
        Fraction sunX = sx * invLen;
        Fraction sunY = sy * invLen;
        Fraction sunZ = sz * invLen;
        bool sunUp = sunY > Fraction.Zero;

        Fraction cloud = s0.CloudCoverFrac.Limit01();
        Fraction ecc = Fraction.Zero;
        Fraction cloudTrans = Fraction.Zero;
        Fraction diffMult = Fraction.Zero;
        if (sunUp)
        {
            ecc = Fraction.One + Fraction.Of(0.033) * (twoPi * doy / DaysPerYearFrac).Cos();
            cloudTrans = Fraction.One - Fraction.Of(0.74) * cloud.Pow(Fraction.Of(1.5));
            diffMult = sunY * (Fraction.Of(0.14) * (Fraction.One - Fraction.Of(0.35) * cloud)
                     + Fraction.Of(0.22) * cloud * cloudTrans);
        }

        return new WatershedSynopticInstant(
            baseElevAslMeters: elev0,
            baseAirTempC: s0.AirTempC,
            lapseRateCPerKm: lapseCPerKm,
            relativeHumidityFrac: s0.RelativeHumidityFrac,
            cloudCoverFrac: cloud,
            baseWindSpeedMps: baseWind,
            totalPrecipRateMps: totalPrecipMps,
            sunIsUp: sunUp,
            sunDirX: sunX,
            sunDirY: sunY,
            sunDirZ: sunZ,
            solarEccentricity: ecc,
            cloudTransmittance: cloudTrans,
            diffuseMultiplier: diffMult,
            seaLevelPressureKpa: s0.SeaLevelPressureKpa,
            graupelFrac: s0.GraupelFrac,
            windYawRad: AngleRad.Atan2(s0.SynopticWindDirZ,s0.SynopticWindDirX));
    }

    /// <summary>Evaluates exact local meteorological forcing at (<paramref name="elevAslMeters"/>, normal).</summary>
    public WatershedWeatherForcing EvaluateAt(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        Fraction elevM = elevAslMeters.Meters();
        Fraction elevDiffKm = (elevM - BaseElevAslMeters.Meters()) * Fraction.Of(0.001);
        TempC airTempC = TempC.C(BaseAirTempC.Celsius() - LapseRateCPerKm * elevDiffKm);

        SpeedMps rainMps = SpeedMps.Zero;
        SpeedMps snowMps = SpeedMps.Zero;
        if (TotalPrecipRateMps.Mps() > Fraction.Zero)
        {
            Fraction rainFrac = RockiesWeatherModel.ComputeRainFrac(airTempC, RelativeHumidityFrac);
            Fraction localGraupelFrac = RockiesWeatherModel.ScaleGraupelFracForTemperature(
                GraupelFrac, BaseAirTempC, airTempC);
            Fraction liquidFrac = (Fraction.One - localGraupelFrac) * rainFrac;
            rainMps = TotalPrecipRateMps * liquidFrac;
            snowMps = TotalPrecipRateMps - rainMps;
        }

        IrradianceWPerM2 solar = IrradianceWPerM2.Zero;
        if (SunIsUp)
        {
            Fraction nx = normalXFrac;
            Fraction ny = normalYFrac;
            Fraction nz = normalZFrac;
            Fraction lenSq = nx * nx + ny * ny + nz * nz;
            if (lenSq > Fraction.Of(1e-12))
            {
                if ((lenSq - Fraction.One).Abs() > Fraction.Of(1e-4))
                {
                    Fraction invLen = Fraction.One / lenSq.Sqrt();
                    nx = nx * invLen;
                    ny = ny * invLen;
                    nz = nz * invLen;
                }

                PressureKpa stationP = RockiesWeatherModel.ComputeStationPressureKpa(SeaLevelPressureKpa, elevAslMeters, airTempC);
                Fraction pressureRatio = (stationP.Kpa() / StandardSeaLevelPressureKpa.Kpa())
                    .LimitTo(Fraction.Of(0.20), Fraction.Of(1.15));
                Fraction airMass = pressureRatio / Fraction.Max(MinSinSun, SunDirY);
                Fraction clearDirect = SolarConstantWPerM2 * SolarEccentricity * ClearSkyTransmittance.Pow(airMass);
                Fraction directNormal = clearDirect * CloudTransmittance;
                Fraction cosInc = Fraction.Max(Fraction.Zero, nx * SunDirX + ny * SunDirY + nz * SunDirZ);
                Fraction skyView = HalfFrac * (Fraction.One + ny.LimitTo(Fraction.Of(-1.0), Fraction.One));
                Fraction totalW = directNormal * cosInc + clearDirect * DiffuseMultiplier * skyView;
                solar = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, totalW));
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
            windYawRad: WindYawRad);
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
            return AverageFourQuarters(in f0, in f1, in f2, in f3);
        }

        WatershedWeatherSampler sampler = _customSampler!;
        if (!_isDaily)
            return sampler(wx, wz, elevAslMeters, _tickStartTime + _dt * HalfFrac, nx, ny, nz);

        WorldSeconds qDt = _dt * QuarterFrac;
        WatershedWeatherForcing q0 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * HalfFrac, nx, ny, nz);
        WatershedWeatherForcing q1 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(1.5), nx, ny, nz);
        WatershedWeatherForcing q2 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(2.5), nx, ny, nz);
        WatershedWeatherForcing q3 = sampler(wx, wz, elevAslMeters, _tickStartTime + qDt * Fraction.Of(3.5), nx, ny, nz);
        return AverageFourQuarters(in q0, in q1, in q2, in q3);
    }

    private static WatershedWeatherForcing AverageFourQuarters(
        in WatershedWeatherForcing q0,
        in WatershedWeatherForcing q1,
        in WatershedWeatherForcing q2,
        in WatershedWeatherForcing q3)
    {
        TempC meanT = TempC.C(QuarterFrac * (q0.AirTempC.Celsius() + q1.AirTempC.Celsius() + q2.AirTempC.Celsius() + q3.AirTempC.Celsius()));
        Fraction meanRh = QuarterFrac * (q0.RelativeHumidityFrac + q1.RelativeHumidityFrac + q2.RelativeHumidityFrac + q3.RelativeHumidityFrac);
        IrradianceWPerM2 meanSol = IrradianceWPerM2.WPerM2(QuarterFrac * (q0.SolarIrradianceWPerM2.WPerM2() + q1.SolarIrradianceWPerM2.WPerM2() + q2.SolarIrradianceWPerM2.WPerM2() + q3.SolarIrradianceWPerM2.WPerM2()));
        SpeedMps meanRain = SpeedMps.Mps(QuarterFrac * (q0.RainRateMps.Mps() + q1.RainRateMps.Mps() + q2.RainRateMps.Mps() + q3.RainRateMps.Mps()));
        SpeedMps meanSnow = SpeedMps.Mps(QuarterFrac * (q0.SnowSweRateMps.Mps() + q1.SnowSweRateMps.Mps() + q2.SnowSweRateMps.Mps() + q3.SnowSweRateMps.Mps()));
        SpeedMps meanWind = SpeedMps.Mps(QuarterFrac * (q0.WindSpeedMps.Mps() + q1.WindSpeedMps.Mps() + q2.WindSpeedMps.Mps() + q3.WindSpeedMps.Mps()));
        Fraction meanCloud = QuarterFrac * (q0.CloudCoverFrac + q1.CloudCoverFrac + q2.CloudCoverFrac + q3.CloudCoverFrac);
        var first = q0.WindSpeedMps >= q1.WindSpeedMps ? q0 : q1;
        var second = q2.WindSpeedMps >= q3.WindSpeedMps ? q2 : q3;
        AngleRad? peakYaw = first.WindSpeedMps >= second.WindSpeedMps ? first.WindYawRad : second.WindYawRad;
        return new WatershedWeatherForcing(meanT, meanRh, meanSol, meanRain, meanSnow, meanWind, meanCloud, peakYaw);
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
    private static readonly Fraction DaysPerYearFrac = Fraction.Of(365.0);
    private static readonly Fraction HoursPerDayFrac = Fraction.Of(24.0);
    private static readonly Fraction SecondsPerDayFrac = Fraction.Of(86400.0);

    /// <summary>
    /// Back-computes the immutable Day-0 epoch offset in days within [0, 365) from
    /// <see cref="RockiesWeatherModel.DayOfYear"/> and <see cref="RockiesWeatherModel.SimTimeSeconds"/>,
    /// eliminating drift when constructing ecohydrology anchors after the weather model has already advanced.
    /// </summary>
    public static Fraction ComputeImmutableStartTotalDays(RockiesWeatherModel weatherModel)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        int currentDayInt = weatherModel.DayOfYear.FloorToInt();
        Fraction currentDaysInYear = Fraction.Of(currentDayInt - 1)
            + weatherModel.HourOfDay.Hours() / HoursPerDayFrac;
        Fraction elapsedDays = weatherModel.SimTimeSeconds.Seconds() / SecondsPerDayFrac;
        Fraction rawStartDays = currentDaysInYear - elapsedDays;
        long wrapYears = (rawStartDays / DaysPerYearFrac).FloorToLong();
        return rawStartDays - Fraction.Of(wrapYears) * DaysPerYearFrac;
    }

    /// <summary>Immutable Day-0 day-of-year in [1, 366) recovered from <paramref name="weatherModel"/>.</summary>
    public static Fraction ComputeImmutableStartDayOfYear(RockiesWeatherModel weatherModel)
        => Fraction.One + ComputeImmutableStartTotalDays(weatherModel);

    /// <summary>
    /// Wraps <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds, Fraction, Fraction, Fraction)"/>
    /// as a stateless, thread-safe <see cref="WatershedWeatherSampler"/> supporting unclamped negative pre-Day-0 timestamps
    /// and spatially resolved storm cells.
    /// </summary>
    public static WatershedWeatherSampler FromRockiesModel(RockiesWeatherModel weatherModel)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        return (x, z, elev, worldTime, nx, ny, nz) =>
        {
            RockiesWeatherSample sample = weatherModel.SampleAt(x, z, elev, worldTime, nx, ny, nz);
            return WatershedWeatherForcing.FromRockiesSample(in sample);
        };
    }

    /// <summary>
    /// Wraps <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds, Fraction, Fraction, Fraction, Fraction, Fraction)"/>
    /// with an optional mesoscale slope gradient sampler for Smith-Barstad (2004) orographic enhancement and rain shadow.
    /// </summary>
    public static WatershedWeatherSampler FromRockiesModel(
        RockiesWeatherModel weatherModel,
        Func<Meter, Meter, (Fraction DhDx, Fraction DhDz)>? mesoscaleSlopeSampler)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));
        if (mesoscaleSlopeSampler is null)
            return FromRockiesModel(weatherModel);

        return (x, z, elev, worldTime, nx, ny, nz) =>
        {
            (Fraction dhdx, Fraction dhdz) = mesoscaleSlopeSampler(x, z);
            RockiesWeatherSample sample = weatherModel.SampleAt(x, z, elev, worldTime, nx, ny, nz, dhdx, dhdz);
            return WatershedWeatherForcing.FromRockiesSample(in sample);
        };
    }

    /// <summary>
    /// Builds a per-tick weather frame builder backed by <paramref name="weatherModel"/>.
    /// Uses the fast 2-probe hoisted <see cref="WatershedSynopticInstant"/> path on dry uniform ticks,
    /// and automatically resolves each L3 (54 m) cell spatially (including advected convective storm cells,
    /// sweeping baroclinic cold fronts, elevation-dependent graupel, and optional Smith-Barstad mesoscale
    /// orographics) whenever active storm/frontal variation or a <paramref name="mesoscaleSlopeSampler"/> is present.
    /// </summary>
    public static WatershedTickWeatherFrameBuilder CreateRockiesTickFrameBuilder(
        RockiesWeatherModel weatherModel,
        Func<Meter, Meter, (Fraction DhDx, Fraction DhDz)>? mesoscaleSlopeSampler = null)
    {
        if (weatherModel is null)
            throw new ArgumentNullException(nameof(weatherModel));

        Fraction startTotalDays = ComputeImmutableStartTotalDays(weatherModel);
        WatershedWeatherSampler spatialSampler = FromRockiesModel(weatherModel, mesoscaleSlopeSampler);

        return (tickStartTime, dt, isDailyTick) =>
        {
            if (mesoscaleSlopeSampler is not null)
                return WatershedTickWeatherFrame.FromCustomSampler(spatialSampler, tickStartTime, dt, isDailyTick);

            if (!isDailyTick)
            {
                WorldTimeSeconds midTime = tickStartTime + dt * HalfFrac;
                if (weatherModel.HasSpatialVariationAt(midTime))
                    return WatershedTickWeatherFrame.FromCustomSampler(spatialSampler, tickStartTime, dt, false);

                WatershedSynopticInstant inst = WatershedSynopticInstant.BuildFromRockiesModel(
                    weatherModel, startTotalDays, midTime);
                return WatershedTickWeatherFrame.FromHoistedSubDaily(in inst);
            }

            WorldSeconds qDt = dt * QuarterFrac;
            WatershedSynopticInstant q0 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, tickStartTime + qDt * HalfFrac);
            WatershedSynopticInstant q1 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, tickStartTime + qDt * Fraction.Of(1.5));
            WatershedSynopticInstant q2 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, tickStartTime + qDt * Fraction.Of(2.5));
            WatershedSynopticInstant q3 = WatershedSynopticInstant.BuildFromRockiesModel(
                weatherModel, startTotalDays, tickStartTime + qDt * Fraction.Of(3.5));
            return WatershedTickWeatherFrame.FromHoistedDaily(in q0, in q1, in q2, in q3);
        };
    }
}
