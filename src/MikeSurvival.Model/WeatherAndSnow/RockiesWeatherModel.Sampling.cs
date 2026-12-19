using System;

namespace MikeSurvival.Model;

public sealed partial class RockiesWeatherModel
{
    /// <summary>Elevation-adjusted air temperature in Celsius using current Niwot Ridge lapse rate.</summary>
    public TempC SampleAirTempC(Meter elevAslMeters)
        => SampleAirTempFromSnapshot(CurrentState, elevAslMeters);

    /// <summary>
    /// Published Niwot Ridge January mean climatology (-8.5 C at C1 3,022 m, 6.5 C/km lapse rate;
    /// Barry 1973; Greenland 1989) for synoptic winter blowing-snow evaluation when no live weather clock is active.
    /// </summary>
    public static TempC ComputeWinterClimatologyAirTempC(Meter elevAslMeters)
    {
        Fraction elevDiffM = (elevAslMeters - DefaultBaseElevAslMeters).Meters();
        return ClampTempC(Fraction.Of(-8.5) - Fraction.Of(6.5) * elevDiffM * Fraction.Of(0.001));
    }

    /// <summary>
    /// True 1:1 Colorado Front Range free-atmosphere synoptic wind scaling with ASL elevation
    /// (0.88x at 2,650 m valley floor, 1.00x at 3,022 m Niwot C1, 1.55x at 3,739 m D1, 1.85x at 4,350+ m 14ers) [D].
    /// </summary>
    public static Fraction ComputeAltitudeWindScale(Meter elevAslMeters)
    {
        return Fraction.Of(0.88)
            + Fraction.Of(0.12) * ModelMath.SmoothStep(WindElevValleyMeters, WindElevC1Meters, elevAslMeters)
            + Fraction.Of(0.55) * ModelMath.SmoothStep(WindElevC1Meters, WindElevD1Meters, elevAslMeters)
            + Fraction.Of(0.30) * ModelMath.SmoothStep(WindElevD1Meters, WindElevSummitMeters, elevAslMeters);
    }

    /// <summary>
    /// Hydrostatic barometric pressure at true ASL elevation:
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
            (airTempC.Celsius() + KelvinOffset + HalfFrac * MeanColumnLapseCPerMeter.CPerMeter() * z) * VirtualTempMoistureFactor);
        Fraction exponent = -(AccelerationMps2.StandardGravity.Mps2() * z) / (DryAirGasConstantJPerKgK * columnMeanTempK);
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
        Fraction ascentMps = windSpeedMps.Mps() * (windDirXFrac * mesoSlopeDhDxFrac + windDirZFrac * mesoSlopeDhDzFrac);
        return (Fraction.One + OrographicAlpha * (ascentMps / OrographicRefAscentMps.Mps()))
            .LimitTo(OrographicMinMult, OrographicMaxMult);
    }

    /// <summary>
    /// Wakimoto (1982) thunderstorm outflow density-current gust-front speed:
    /// g' = g * |DeltaT_cp| / T_amb_K, U_gf = k_gf * sqrt(g' * H_cp).
    /// </summary>
    public static SpeedMps ComputeOutflowGustFrontSpeedMps(
        TempDeltaC coldPoolTempDeltaC,
        TempC ambientTempC,
        Meter? coldPoolDepthMeters = null,
        Fraction? froudeK = null)
    {
        Fraction deltaAbs = coldPoolTempDeltaC.DeltaC().Abs();
        if (deltaAbs <= Fraction.Zero)
            return SpeedMps.Zero;

        Fraction ambientK = Fraction.Max(MinColumnTempK, ambientTempC.Celsius() + KelvinOffset);
        Fraction reducedGravityMps2 = AccelerationMps2.StandardGravity.Mps2() * (deltaAbs / ambientK);
        Fraction depthM = coldPoolDepthMeters.HasValue
            ? Fraction.Max(Fraction.Zero, coldPoolDepthMeters.Value.Meters())
            : ColdPoolDepthMeters.Meters();
        Fraction k = froudeK ?? GustFrontFroudeK;
        return SpeedMps.Mps(Fraction.Max(Fraction.Zero, k * (reducedGravityMps2 * depthM).Sqrt()));
    }

    /// <summary>Ideal-gas acoustic speed of sound in dry mountain air: c_s = sqrt(gamma * R * T_K / M).</summary>
    public static SpeedMps ComputeSpeedOfSoundMps(TempC airTempC)
    {
        Fraction tempK = Fraction.Max(MinColumnTempK, airTempC.Celsius() + KelvinOffset);
        return SpeedMps.Mps((AirGammaHeatRatio * UniversalGasConstantJPerMolK * tempK / DryAirMolarMassKgPerMol).Sqrt());
    }

    /// <summary>Acoustic flash-to-thunder propagation delay dt = d / c_s(T_air).</summary>
    public static WorldSeconds ComputeThunderDelaySeconds(Meter distanceMeters, TempC airTempC)
        => Meter.Max(Meter.Zero, distanceMeters) / ComputeSpeedOfSoundMps(airTempC);

    /// <summary>
    /// Deterministic log-normal cloud-to-ground lightning peak current (kA) grounded in Berger et al. (1975) &amp;
    /// Rakov &amp; Uman (2003): negative strikes median 30 kA (sigma_ln = 0.61), positive anvil strikes median 75 kA (50-150 kA).
    /// </summary>
    public static CurrentKiloAmps SampleLightningPeakCurrentKiloAmps(int seed, int salt, bool isPositiveCg)
    {
        Fraction u1 = Fraction.Max(Fraction.Of(1e-6), HashLongUnit(seed, WeatherHashDomain.LightningCurrent, salt, 1));
        Fraction u2 = HashLongUnit(seed, WeatherHashDomain.LightningCurrent, salt, 2);
        Fraction z = (Fraction.Of(-2.0) * u1.Log()).Sqrt() * (TwoPi * u2).Cos();
        if (isPositiveCg)
        {
            Fraction posCurrent = (Fraction.Of(75.0).Log() + Fraction.Of(0.32) * z).Exp();
            return CurrentKiloAmps.KiloAmps(posCurrent.LimitTo(Fraction.Of(50.0), Fraction.Of(150.0)));
        }

        Fraction negCurrent = (Fraction.Of(30.0).Log() + Fraction.Of(0.61) * z).Exp();
        return CurrentKiloAmps.KiloAmps(negCurrent.LimitTo(Fraction.Of(5.0), Fraction.Of(180.0)));
    }

    /// <summary>
    /// Jennings et al. (2018) continental Rockies rain fraction (0 = all snow, 1 = all rain)
    /// using current relative humidity.
    /// </summary>
    public Fraction SampleRainFrac(TempC airTempC) => ComputeRainFrac(airTempC, RelativeHumidityFrac);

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
        return ModelMath.SmoothStep(t50C - Fraction.Of(1.2), t50C + Fraction.Of(1.2), airTempC.Celsius());
    }

    /// <summary>
    /// Incident direct + isotropic diffuse solar irradiance (W/m^2) on a surface with world normal
    /// (<paramref name="normalXFrac"/>, <paramref name="normalYFrac"/>, <paramref name="normalZFrac"/>) at
    /// <paramref name="elevAslMeters"/>. Returns 0 at night (SunDirY &lt;= 0).
    /// </summary>
    public IrradianceWPerM2 SampleSlopeSolarIrradianceWPerM2(
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Meter elevAslMeters)
    {
        WeatherStateSnapshot s = CurrentState;
        ComputeSlopeSolarComponentsFromSnapshot(
            s, normalXFrac, normalYFrac, normalZFrac, elevAslMeters,
            out IrradianceWPerM2 directSlope, out IrradianceWPerM2 diffuseSlope, out _);
        return directSlope + diffuseSlope;
    }

    /// <summary>
    /// Samples pure altitude-scaled synoptic mean wind (synoptic + frontal + Chinook, excluding
    /// Kaimal surface gusts and convective outflow) at (<paramref name="xMeters"/>, <paramref name="zMeters"/>,
    /// <paramref name="elevAslMeters"/>) at current live time.
    /// </summary>
    public void SampleSynopticMeanWindVectorAt(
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
        SampleSynopticMeanWindCore(s, xMeters, zMeters, elevAslMeters, now, weatherOverride ?? s.Override,
            out windSpeedMps, out dirXFrac, out dirZFrac);
    }

    /// <summary>
    /// Stateless, lock-free thread-safe pure synoptic mean wind (excluding Kaimal gusts and convective outflow)
    /// at an arbitrary signed world timestamp.
    /// </summary>
    public void SampleSynopticMeanWindVectorAt(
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
        SampleSynopticMeanWindCore(s, xMeters, zMeters, elevAslMeters, worldTime, weatherOverride ?? s.Override,
            out windSpeedMps, out dirXFrac, out dirZFrac);
    }

    /// <summary>
    /// Samples spatially resolved ambient wind combining altitude-scaled synoptic/frontal/Chinook flow
    /// with surface convective outflow gusts and optional Kaimal surface-layer turbulence (<paramref name="mode"/>).
    /// </summary>
    public void SampleAmbientWindVectorAt(
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac,
        WindSampleMode mode = WindSampleMode.InstantGusted,
        WorldTimeSeconds? worldTime = null,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        WorldTimeSeconds t = worldTime ?? WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds());
        SampleAmbientWindCore(
            s, xMeters, zMeters, elevAslMeters, t, mode,
            weatherOverride ?? s.Override,
            out windSpeedMps, out dirXFrac, out dirZFrac);
    }

    private void SampleSynopticMeanWindCore(
        WeatherStateSnapshot state,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride effectiveOverride,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        AtmosphereEval eval = EvaluateAtmosphereCore(
            state, xMeters, zMeters, elevAslMeters, worldTime,
            mesoSlopeDhDxFrac: Fraction.Zero, mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: false,
            effectiveOverride: effectiveOverride,
            includeConvective: false);

        windSpeedMps = SpeedMps.Mps(eval.SynopticMeanBaseWindMps.Mps() * ComputeAltitudeWindScale(elevAslMeters));
        dirXFrac = eval.SynopticWindDirXFrac;
        dirZFrac = eval.SynopticWindDirZFrac;
    }

    private void SampleAmbientWindCore(
        WeatherStateSnapshot state,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        WindSampleMode mode,
        RockiesWeatherOverride effectiveOverride,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        AtmosphereEval eval = EvaluateAtmosphereCore(
            state, xMeters, zMeters, elevAslMeters, worldTime,
            mesoSlopeDhDxFrac: Fraction.Zero, mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: false,
            effectiveOverride: effectiveOverride,
            includeConvective: true);

        ResolveAmbientWind(in eval, elevAslMeters, worldTime, mode, out windSpeedMps, out dirXFrac, out dirZFrac);
    }

    private void ResolveAmbientWind(
        in AtmosphereEval eval,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        WindSampleMode mode,
        out SpeedMps windSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        // Apply Kaimal surface-layer gusts to base synoptic wind before alpine altitude scaling
        // so gust ramps stay calibrated to base wind while surface outflow stays unscaled by altitude.
        SpeedMps synopticWind = eval.SynopticMeanBaseWindMps;
        Fraction synDirX = eval.SynopticWindDirXFrac;
        Fraction synDirZ = eval.SynopticWindDirZFrac;
        if (mode == WindSampleMode.InstantGusted)
            ApplyTurbulentWindGusts(worldTime.Seconds(), ref synopticWind, ref synDirX, ref synDirZ);

        CombineScaledSynopticAndOutflow(
            synopticWind, synDirX, synDirZ,
            eval.OutflowGustFrontSpeedMps, eval.OutflowDirXFrac, eval.OutflowDirZFrac,
            elevAslMeters,
            out windSpeedMps, out dirXFrac, out dirZFrac);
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
        RockiesWeatherOverride? weatherOverride = null,
        WindSampleMode windSampleMode = WindSampleMode.InstantGusted)
    {
        WeatherStateSnapshot s = CurrentState;
        WorldTimeSeconds t = worldTime ?? WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds());
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;

        AtmosphereEval eval = EvaluateAtmosphereCore(
            s, worldXMeters, worldZMeters, elevAslMeters, t,
            mesoSlopeDhDxFrac ?? Fraction.Zero,
            mesoSlopeDhDzFrac ?? Fraction.Zero,
            computeTendency: false,
            effectiveOverride: effOverride,
            includeConvective: true);

        TempC airTempC = eval.LocalAirTempC;
        PressureKpa stationP = ComputeStationPressureKpa(eval.SeaLevelPressureKpa, elevAslMeters, airTempC);
        SolarGeometryAndIrradiance.ComputeSolarDirectionAndEccentricity(
            eval.DayOfYear, eval.HourOfDay,
            out Fraction sunX, out Fraction sunY, out Fraction sunZ, out Fraction ecc);
        (IrradianceWPerM2 directSlope, IrradianceWPerM2 diffuseSlope, _, _) =
            SolarGeometryAndIrradiance.ComputeSlopeAndHorizontalIrradiance(
                sunX, sunY, sunZ, stationP, ecc, eval.CloudCoverFrac,
                normalXFrac, normalYFrac, normalZFrac);
        IrradianceWPerM2 solar = directSlope + diffuseSlope;

        ResolveAmbientWind(in eval, elevAslMeters, t, windSampleMode, out SpeedMps windMps, out _, out _);

        Fraction rh = eval.RelativeHumidityFrac.Limit01();
        Fraction rainFrac = ComputeRainFrac(airTempC, rh);
        Fraction graupelFrac = eval.GraupelFrac.Limit01();
        Fraction precipFrac = ComputeFabricWettingPrecipFrac(eval.PrecipRateMmPerHour, rainFrac, graupelFrac);

        return new EnvironmentState
        {
            AmbientTempC = airTempC,
            WindSpeedMps = windMps,
            RelativeHumidityFrac = rh,
            SolarRadiationWPerM2 = solar,
            PrecipitationFrac = precipFrac,
            ElevationAslMeters = elevAslMeters,
            StationPressureOverrideKpa = stationP,
        };
    }

    /// <summary>
    /// Samples a location-independent regional synoptic <see cref="EnvironmentState"/> directly consumable by
    /// <c>ThermalState</c> and <c>TerrainWorld</c>.
    /// </summary>
    public EnvironmentState SampleEnvironmentAt(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        WeatherStateSnapshot s = CurrentState;
        TempC airTempC = SampleAirTempFromSnapshot(s, elevAslMeters);
        PressureKpa stationP = ComputeStationPressureKpa(s.SeaLevelPressureKpa, elevAslMeters, airTempC);
        ComputeSlopeSolarComponentsFromSnapshot(
            s, normalXFrac, normalYFrac, normalZFrac, elevAslMeters,
            out IrradianceWPerM2 directSlope, out IrradianceWPerM2 diffuseSlope, out _);
        Fraction rainFrac = ComputeRainFrac(airTempC, s.RelativeHumidityFrac);
        Fraction precipFrac = ComputeFabricWettingPrecipFrac(s.CurrentPrecipRateMmPerHour, rainFrac, Fraction.Zero);

        return new EnvironmentState
        {
            AmbientTempC = airTempC,
            WindSpeedMps = SpeedMps.Mps(s.SurfaceWindSpeedMps.Mps() * ComputeAltitudeWindScale(elevAslMeters)),
            RelativeHumidityFrac = s.RelativeHumidityFrac,
            SolarRadiationWPerM2 = directSlope + diffuseSlope,
            PrecipitationFrac = precipFrac,
            ElevationAslMeters = elevAslMeters,
            StationPressureOverrideKpa = stationP,
        };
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
    /// for a terrain point with world surface normal (<paramref name="normalXFrac"/>, <paramref name="normalYFrac"/>,
    /// <paramref name="normalZFrac"/>). Uses mean wind without short-period Kaimal gust aliasing.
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

    internal RockiesWeatherSample SampleAtForecast(
        in WeatherForecastHandle forecast,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        out ShortwaveRadiation shortwave,
        out SpeedMps gustedWindSpeedMps,
        out Fraction gustedWindDirXFrac,
        out Fraction gustedWindDirZFrac)
    {
        WeatherStateSnapshot s = forecast.Snapshot;
        WorldTimeSeconds now = WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds());
        RockiesWeatherSample sample = SampleAtCore(
            s, xMeters, zMeters, elevAslMeters, now,
            Fraction.Zero, Fraction.One, Fraction.Zero,
            Fraction.Zero, Fraction.Zero,
            s.Override, out shortwave, out AtmosphereEval eval);

        ResolveAmbientWind(
            in eval, elevAslMeters, now, WindSampleMode.InstantGusted,
            out gustedWindSpeedMps, out gustedWindDirXFrac, out gustedWindDirZFrac);
        return sample;
    }

    internal TempC SampleAirTempAtForecastC(in WeatherForecastHandle forecast, Meter elevAslMeters)
        => SampleAirTempFromSnapshot(forecast.Snapshot, elevAslMeters);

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
        => SampleAtCore(
            state, xMeters, zMeters, elevAslMeters, worldTime,
            normalXFrac, normalYFrac, normalZFrac,
            mesoSlopeDhDxFrac, mesoSlopeDhDzFrac,
            effectiveOverride, out shortwave, out _);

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
        out ShortwaveRadiation shortwave,
        out AtmosphereEval eval)
    {
        eval = EvaluateAtmosphereCore(
            state, xMeters, zMeters, elevAslMeters, worldTime,
            mesoSlopeDhDxFrac, mesoSlopeDhDzFrac,
            computeTendency: true,
            effectiveOverride: effectiveOverride,
            includeConvective: true);

        TempC airTempC = eval.LocalAirTempC;
        PressureKpa stationP = ComputeStationPressureKpa(eval.SeaLevelPressureKpa, elevAslMeters, airTempC);
        SolarGeometryAndIrradiance.ComputeSolarDirectionAndEccentricity(
            eval.DayOfYear, eval.HourOfDay,
            out Fraction sunX, out Fraction sunY, out Fraction sunZ, out Fraction ecc);
        (IrradianceWPerM2 directSlope, IrradianceWPerM2 diffuseSlope, IrradianceWPerM2 directNormal, IrradianceWPerM2 diffuseHoriz) =
            SolarGeometryAndIrradiance.ComputeSlopeAndHorizontalIrradiance(
                sunX, sunY, sunZ, stationP, ecc, eval.CloudCoverFrac,
                normalXFrac, normalYFrac, normalZFrac);
        shortwave = new ShortwaveRadiation(directNormal, diffuseHoriz, sunX, sunY, sunZ);
        IrradianceWPerM2 solar = directSlope + diffuseSlope;

        Fraction clampedRh = eval.RelativeHumidityFrac.Limit01();
        Fraction rainFrac = ComputeRainFrac(airTempC, clampedRh);
        Fraction graupelFrac = eval.GraupelFrac.Limit01();
        Fraction nonGraupel = Fraction.One - graupelFrac;
        PrecipRateMmPerHour precipMmH = eval.PrecipRateMmPerHour;
        PrecipRateMmPerHour graupelMmH = precipMmH * graupelFrac;
        PrecipRateMmPerHour rainMmH = precipMmH * (nonGraupel * rainFrac);
        PrecipRateMmPerHour snowMmH = precipMmH * (nonGraupel * (Fraction.One - rainFrac));

        CombineScaledSynopticAndOutflow(in eval, elevAslMeters, out SpeedMps windMps, out Fraction windDirX, out Fraction windDirZ);

        return new RockiesWeatherSample(
            AirTempC: airTempC,
            RelativeHumidityFrac: clampedRh,
            SolarRadiationWPerM2: solar,
            PrecipRateMmPerHour: precipMmH,
            RainRateMmPerHour: rainMmH,
            SnowSweRateMmPerHour: snowMmH,
            GraupelRateMmPerHour: graupelMmH,
            RainFrac: rainFrac,
            GraupelFrac: graupelFrac,
            WindSpeedMps: windMps,
            SurfaceWindDirXFrac: windDirX,
            SurfaceWindDirZFrac: windDirZ,
            CloudCoverFrac: eval.CloudCoverFrac.Limit01(),
            StationPressureKpa: stationP,
            SeaLevelPressureKpa: eval.SeaLevelPressureKpa,
            PressureTendencyKpaPerHour: eval.PressureTendencyKpaPerHour,
            OrographicMultiplierFrac: eval.OrographicMultiplierFrac,
            FrontPhase: eval.FrontPhase,
            ConvectiveStage: eval.ConvectiveStage,
            ConvectiveFlashDensityPerKm2PerHour: eval.ConvectiveFlashDensityPerKm2PerHour,
            PositiveCgFrac: eval.PositiveCgFrac,
            OutflowGustFrontSpeedMps: eval.OutflowGustFrontSpeedMps,
            ColdPoolTempDeltaC: eval.ColdPoolTempDeltaC);
    }

    /// <summary>
    /// Returns true when precipitation, wind, or temperature varies spatially across the horizontal region
    /// centered at (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>) with radius
    /// <paramref name="radiusMeters"/> at <paramref name="worldTime"/> (advected convective storm cells or an
    /// active baroclinic cold front sweeping through the region), signaling callers to resolve (x, z) spatially.
    /// </summary>
    public bool HasSpatialVariationAt(
        WorldTimeSeconds worldTime,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter radiusMeters,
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

        Meter clampedRadius = Meter.Max(Meter.Zero, radiusMeters);
        Fraction clampedRadiusM = clampedRadius.Meters();
        ComputeFrontCycleWindow(absDays, absDays, centerXMeters, centerZMeters, clampedRadius, out long cStart, out long cEnd);
        for (long c = cStart; c <= cEnd; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction speedPerDay = p.SpeedMps.Mps() * SecondsPerDay;
            Fraction centerDelayDays = (centerXMeters.Meters() * p.NormalXFrac + centerZMeters.Meters() * p.NormalZFrac)
                / speedPerDay;
            Fraction radiusMarginHours = (clampedRadiusM / p.SpeedMps.Mps()) / SecondsPerHour;
            Fraction centerDtHr = (absDays - p.OriginPassageAbsDays - centerDelayDays) * HoursPerDay;
            if (centerDtHr >= -p.PreHours - radiusMarginHours
                && centerDtHr <= p.PostHours + Fraction.Of(10.0) + radiusMarginHours)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Origin-centered 35 km watershed overload of <see cref="HasSpatialVariationAt(WorldTimeSeconds, Meter, Meter, Meter, RockiesWeatherOverride?)"/>
    /// retained for region-unbounded watershed tick frame builders; callers with known spatial bounds should
    /// pass them explicitly to preserve observer independence.
    /// </summary>
    public bool HasSpatialVariationAt(
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride? weatherOverride = null)
        => HasSpatialVariationAt(worldTime, Meter.Zero, Meter.Zero, ConvectiveCloudSearchRadiusMeters, weatherOverride);

    /// <summary>
    /// Returns true when a synoptic cold front is actively within its <c>[-PreHours, +PostHours]</c>
    /// passage window at (<paramref name="xMeters"/>, <paramref name="zMeters"/>, <paramref name="worldTime"/>).
    /// </summary>
    public bool HasActiveFrontAt(
        WorldTimeSeconds worldTime,
        Meter xMeters,
        Meter zMeters,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;
        if (effOverride != RockiesWeatherOverride.Auto)
            return false;

        Fraction absDays = WorldTimeToAbsDays(s, worldTime);
        ComputeFrontCycleWindow(absDays, absDays, xMeters, zMeters, Meter.Zero, out long cStart, out long cEnd);
        for (long c = cStart; c <= cEnd; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (xMeters.Meters() * p.NormalXFrac + zMeters.Meters() * p.NormalZFrac)
                / (p.SpeedMps.Mps() * SecondsPerDay);
            Fraction relHours = (absDays - p.OriginPassageAbsDays - spatialDelayDays) * HoursPerDay;
            if (relHours >= -p.PreHours && relHours <= p.PostHours)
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
        TempC localTempC,
        Fraction? intensityFactor = null)
    {
        if (baseGraupelFrac <= Fraction.Zero)
            return Fraction.Zero;

        Fraction intensity = (intensityFactor ?? Fraction.One).Limit01();
        Fraction baseProx = Fraction.Of(0.12) + Fraction.Of(0.32) * intensity
            * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(4.0), Fraction.Of(20.0), baseTempC.Celsius()));
        Fraction localProx = Fraction.Of(0.12) + Fraction.Of(0.32) * intensity
            * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(4.0), Fraction.Of(20.0), localTempC.Celsius()));
        return (baseGraupelFrac * (localProx / baseProx)).LimitTo(Fraction.Zero, Fraction.Of(0.45));
    }

    /// <summary>
    /// Pure O(1) deterministic locator for the next synoptic cold-front passage time at
    /// (<paramref name="xMeters"/>, <paramref name="zMeters"/>) within [<paramref name="searchStart"/>,
    /// <paramref name="searchStart"/> + <paramref name="maxHorizon"/>].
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
        ComputeFrontCycleWindow(startAbsDays, endAbsDays, xm, zm, Meter.Zero, out long cStart, out long cEnd);

        bool found = false;
        Fraction earliestPassageAbsDays = Fraction.Zero;
        for (long c = cStart; c <= cEnd; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (xm.Meters() * p.NormalXFrac + zm.Meters() * p.NormalZFrac)
                / (p.SpeedMps.Mps() * SecondsPerDay);
            Fraction localPassageAbsDays = p.OriginPassageAbsDays + spatialDelayDays;
            if (localPassageAbsDays >= startAbsDays && localPassageAbsDays <= endAbsDays
                && (!found || localPassageAbsDays < earliestPassageAbsDays))
            {
                earliestPassageAbsDays = localPassageAbsDays;
                found = true;
            }
        }

        if (found)
        {
            passageTime = AbsDaysToWorldTime(s, earliestPassageAbsDays);
            return true;
        }

        passageTime = searchStart;
        return false;
    }

    /// <summary>
    /// Computes dewpoint temperature via the Magnus-Tetens / Lawrence (2005) formulation
    /// (<c>a = 17.625</c>, <c>b = 243.04 C</c>), clamped safely to <c>[-273.15 C, airTempC]</c>.
    /// </summary>
    public static TempC ComputeDewpointC(TempC airTempC, Fraction relHumidityFrac)
    {
        Fraction rh = relHumidityFrac.LimitTo(MinDewpointRhFrac, Fraction.One);
        Fraction tC = airTempC.Celsius();
        Fraction denom = Fraction.Max(Fraction.One, MagnusCoeffBCelsius + tC);
        Fraction gamma = rh.Log() + (MagnusCoeffA * tC) / denom;
        Fraction dewDenom = Fraction.Max(Fraction.Of(1e-6), MagnusCoeffA - gamma);
        Fraction tdC = (MagnusCoeffBCelsius * gamma) / dewDenom;
        return ClampTempC(Fraction.Min(tC, tdC));
    }

    /// <summary>
    /// Computes the Lifting Condensation Level (LCL) cloud base altitude ASL via Espy's equation
    /// <c>h_LCL = z_surface + 125 * (T_a - T_d)</c>, clamped to <c>[z_surface + 50 m, z_surface + 5000 m]</c>.
    /// </summary>
    public static Meter ComputeCloudBaseAslMeters(TempC airTempC, Fraction relHumidityFrac, Meter surfaceAslMeters)
    {
        TempC dewpointC = ComputeDewpointC(airTempC, relHumidityFrac);
        Fraction spreadC = Fraction.Max(Fraction.Zero, airTempC - dewpointC);
        Meter aglMeters = Meter.Meters(EspyCloudBaseMetersPerC * spreadC).LimitTo(CloudBaseMinAglMeters, CloudBaseMaxAglMeters);
        return surfaceAslMeters + aglMeters;
    }

    /// <summary>
    /// Pure read-only O(1) cloud base ASL at (<paramref name="worldXMeters"/>, <paramref name="worldZMeters"/>,
    /// <paramref name="surfaceAslMeters"/>). Defaults to current live simulation time when <paramref name="worldTime"/> is omitted.
    /// </summary>
    public Meter SampleCloudBaseAslMeters(
        Meter worldXMeters,
        Meter worldZMeters,
        Meter surfaceAslMeters,
        WorldTimeSeconds? worldTime = null,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        AtmosphereEval eval = EvaluateAtmosphereCore(
            s,
            worldXMeters,
            worldZMeters,
            surfaceAslMeters,
            worldTime ?? WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds()),
            mesoSlopeDhDxFrac: Fraction.Zero,
            mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: false,
            effectiveOverride: weatherOverride ?? s.Override,
            includeConvective: true);
        return ComputeCloudBaseAslMeters(eval.LocalAirTempC, eval.RelativeHumidityFrac.Limit01(), surfaceAslMeters);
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

        Fraction searchM = ConvectiveCloudSearchRadiusMeters.Meters();
        var sink = new ConvectiveCellSink(worldXMeters, worldZMeters, searchM * searchM, destination);
        EnumerateActiveConvectiveCells(
            absDays, hour, season, worldTime,
            worldXMeters, worldZMeters, ConvectiveCloudSearchRadiusMeters,
            effOverride, ref sink);
        return sink.Count;
    }

    /// <summary>
    /// Pure read-only O(1) deterministic query exposing the active synoptic cold-front plane geometry at
    /// (<paramref name="worldXMeters"/>, <paramref name="worldZMeters"/>, <paramref name="worldTime"/>),
    /// matching <see cref="SampleAt(Meter, Meter, Meter, WorldTimeSeconds, RockiesWeatherOverride?)"/> 1:1.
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
        ComputeFrontCycleWindow(absDays, absDays, worldXMeters, worldZMeters, Meter.Zero, out long cStart, out long cEnd);
        Fraction bestActivity = Fraction.Zero;
        ColdFrontCloudGeometry best = default;

        for (long c = cStart; c <= cEnd; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (worldXMeters.Meters() * p.NormalXFrac + worldZMeters.Meters() * p.NormalZFrac)
                / (p.SpeedMps.Mps() * SecondsPerDay);
            Fraction dtHr = (absDays - p.OriginPassageAbsDays - spatialDelayDays) * HoursPerDay;
            if (dtHr <= -p.PreHours || dtHr >= p.PostHours + Fraction.Of(10.0))
                continue;

            Fraction coldOut = Fraction.One - ModelMath.SmoothStep(p.PostHours, p.PostHours + Fraction.Of(10.0), dtHr);
            Fraction activity = ModelMath.SmoothStep(-p.PreHours, -p.PreHours + Fraction.Of(3.0), dtHr) * coldOut;
            if (activity > bestActivity)
            {
                bestActivity = activity;
                Fraction dtSec = dtHr * SecondsPerHour;
                Meter signedDistMeters = Meter.Meters(-dtSec * p.SpeedMps.Mps());
                best = new ColdFrontCloudGeometry(
                    NormalXFrac: p.NormalXFrac,
                    NormalZFrac: p.NormalZFrac,
                    SignedDistMeters: signedDistMeters,
                    PreDurationSeconds: WorldSeconds.Seconds(p.PreHours * SecondsPerHour),
                    PostDurationSeconds: WorldSeconds.Seconds(p.PostHours * SecondsPerHour),
                    ActivityFrac: activity,
                    SquallPeakMmPerHour: p.SquallPeakMmPerHour,
                    FrontSpeedMps: p.SpeedMps);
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
    /// Pure read-only O(1) query exposing the Front Range Chinook downslope wave weight in [0, 1] at
    /// <paramref name="worldTime"/> (1.0 during <see cref="RockiesWeatherOverride.ChinookWindstorm"/>).
    /// </summary>
    public Fraction SampleChinookWeightAt(
        WorldTimeSeconds worldTime,
        RockiesWeatherOverride? weatherOverride = null)
        => SampleChinookWeightAt(Meter.Zero, Meter.Zero, worldTime, weatherOverride);

    /// <summary>
    /// Pure read-only O(1) spatially resolved query exposing the Front Range Chinook downslope wave weight
    /// in [0, 1] at (<paramref name="xMeters"/>, <paramref name="zMeters"/>, <paramref name="worldTime"/>).
    /// </summary>
    public Fraction SampleChinookWeightAt(
        Meter xMeters,
        Meter zMeters,
        WorldTimeSeconds? worldTime = null,
        RockiesWeatherOverride? weatherOverride = null)
    {
        WeatherStateSnapshot s = CurrentState;
        RockiesWeatherOverride effOverride = weatherOverride ?? s.Override;
        WorldTimeSeconds t = worldTime ?? WorldTimeSeconds.Seconds(s.SimTimeSeconds.Seconds());
        Fraction absDays = WorldTimeToAbsDays(s, t);
        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, xMeters, zMeters, effOverride);
        return EvaluateChinookAt(absDays, cf.ActivityFrac, effOverride).WeightFrac;
    }

    /// <summary>
    /// Pure read-only O(1) deterministic 40 deg N lunar orbital position, phase, Krisciunas-Schaefer (1991)
    /// opposition-surge moonlight brightness, and Local Sidereal Time at <paramref name="worldTime"/>.
    /// </summary>
    public LunarState SampleLunarStateAt(WorldTimeSeconds worldTime)
    {
        WeatherStateSnapshot s = CurrentState;
        return ComputeLunarStateFromAbsDays(WorldTimeToAbsDays(s, worldTime), DefaultAstronomyBaseYear);
    }

    /// <summary>
    /// Pure read-only O(1) deterministic Meeus (1998) low-precision lunar orbital position and 40 deg N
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
            + startHourOfDay.Hours() / HoursPerDay
            + worldTime.Seconds() / SecondsPerDay;
        return ComputeLunarStateFromAbsDays(absDays, year);
    }

    /// <summary>Tetens saturation vapor pressure over liquid water (kPa).</summary>
    public static PressureKpa ComputeSaturationVaporPressureWaterKpa(TempC tempC)
    {
        Fraction tc = tempC.Celsius();
        Fraction es = TetensE0Kpa * (TetensWaterA * tc / (tc + TetensWaterB)).Exp();
        return PressureKpa.Kpa(Fraction.Max(MinVaporKpa, es));
    }

    private TempC SampleAirTempFromSnapshot(WeatherStateSnapshot s, Meter elevAslMeters)
        => ComputeBandAirTempC(s.BaseTempC, s.LapseRateCPerMeter, elevAslMeters);

    internal static Fraction ComputeFabricWettingPrecipFrac(
        PrecipRateMmPerHour precipRateMmPerHour,
        Fraction rainFrac,
        Fraction graupelFrac)
    {
        // Dry cold snow/graupel wets outer shell fabric far less than warm rain or wet sleet.
        Fraction precipMmH = precipRateMmPerHour.MmPerHour();
        if (precipMmH <= Fraction.Zero)
            return Fraction.Zero;

        Fraction effectiveWetFrac = (Fraction.One - graupelFrac.Limit01()) * rainFrac.Limit01();
        return (precipMmH * (Fraction.Of(0.25) + Fraction.Of(0.75) * effectiveWetFrac) / Fraction.Of(10.0)).Limit01();
    }

    private void ComputeSlopeSolarComponentsFromSnapshot(
        WeatherStateSnapshot s,
        Fraction normalX,
        Fraction normalY,
        Fraction normalZ,
        Meter elevAslMeters,
        out IrradianceWPerM2 directSlopeWPerM2,
        out IrradianceWPerM2 diffuseSlopeWPerM2,
        out IrradianceWPerM2 globalHorizontalWPerM2)
    {
        if (s.SunDirY <= Fraction.Zero)
        {
            directSlopeWPerM2 = IrradianceWPerM2.Zero;
            diffuseSlopeWPerM2 = IrradianceWPerM2.Zero;
            globalHorizontalWPerM2 = IrradianceWPerM2.Zero;
            return;
        }

        TempC localTempC = TempC.Max(SampleAirTempFromSnapshot(s, elevAslMeters), TempC.C(-200.0));
        PressureKpa stationP = ComputeStationPressureKpa(s.SeaLevelPressureKpa, elevAslMeters, localTempC);
        (directSlopeWPerM2, diffuseSlopeWPerM2, IrradianceWPerM2 directNormal, IrradianceWPerM2 diffuseHoriz) =
            SolarGeometryAndIrradiance.ComputeSlopeAndHorizontalIrradiance(
                s.SunDirX, s.SunDirY, s.SunDirZ,
                stationP, s.EccentricityFactor, s.CloudCoverFrac,
                normalX, normalY, normalZ);
        globalHorizontalWPerM2 = directNormal * s.SunDirY + diffuseHoriz;
    }

    private static LunarState ComputeLunarStateFromAbsDays(Fraction absDays, int baseYear)
    {
        // Meeus (1998) Ch. 7 exact Gregorian Jan 1 00:00 UT offset from J2000.0 (JD 2451545.0).
        int y = baseYear - 1;
        int a = y >= 0 ? y / 100 : (y - 99) / 100;
        int b = 2 - a + (a >= 0 ? a / 4 : (a - 3) / 4);
        Fraction jdJan1FromJ2000 =
            (Fraction.Of(365.25) * Fraction.Of(y + 4716)).Floor()
            + JulianJanMonthTerm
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
        Fraction lstRad = WrapPeriodic(WrapPeriodic(gmstDeg + FrontRangeLongitudeEastDegrees, Fraction.Of(360.0)) * DegToRad, TwoPi);

        // 2. Solar true ecliptic longitude & mean obliquity (Meeus 1998 Ch. 25).
        Fraction sunL0 = WrapPeriodic(Fraction.Of(280.46646) + Fraction.Of(36000.76983) * t + Fraction.Of(0.0003032) * t2, Fraction.Of(360.0));
        Fraction sunM = WrapPeriodic(Fraction.Of(357.52911) + Fraction.Of(35999.05029) * t - Fraction.Of(0.0001537) * t2, Fraction.Of(360.0));
        Fraction sunMRad = sunM * DegToRad;
        Fraction sunCenter = (Fraction.Of(1.914602) - Fraction.Of(0.004817) * t) * sunMRad.Sin()
            + Fraction.Of(0.019993) * (Fraction.Of(2.0) * sunMRad).Sin()
            + Fraction.Of(0.000289) * (Fraction.Of(3.0) * sunMRad).Sin();
        Fraction sunLambdaDeg = WrapPeriodic(sunL0 + sunCenter, Fraction.Of(360.0));
        Fraction epsRad = (Fraction.Of(23.439291) - Fraction.Of(0.0130042) * t) * DegToRad;

        // 3. Lunar ecliptic longitude & latitude (Meeus 1998 Ch. 47 principal periodic terms).
        Fraction moonLPrime = WrapPeriodic(Fraction.Of(218.3164477) + Fraction.Of(481267.88123421) * t - Fraction.Of(0.0015786) * t2, Fraction.Of(360.0));
        Fraction moonD = WrapPeriodic(Fraction.Of(297.8501921) + Fraction.Of(445267.1114034) * t - Fraction.Of(0.0018819) * t2, Fraction.Of(360.0));
        Fraction moonM = WrapPeriodic(Fraction.Of(357.5291092) + Fraction.Of(35999.0502909) * t - Fraction.Of(0.0001536) * t2, Fraction.Of(360.0));
        Fraction moonMPrime = WrapPeriodic(Fraction.Of(134.9633964) + Fraction.Of(477198.8675055) * t + Fraction.Of(0.0087414) * t2, Fraction.Of(360.0));
        Fraction moonF = WrapPeriodic(Fraction.Of(93.2720950) + Fraction.Of(483202.0175233) * t - Fraction.Of(0.0036539) * t2, Fraction.Of(360.0));

        Fraction dRad = moonD * DegToRad;
        Fraction mRad = moonM * DegToRad;
        Fraction mpRad = moonMPrime * DegToRad;
        Fraction fRad = moonF * DegToRad;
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

        Fraction moonLambdaDeg = WrapPeriodic(moonLPrime + deltaLambdaDeg, Fraction.Of(360.0));

        Fraction moonBetaDeg =
            Fraction.Of(5.128122) * fRad.Sin()
            + Fraction.Of(0.280602) * (mpRad + fRad).Sin()
            + Fraction.Of(0.277693) * (mpRad - fRad).Sin()
            + Fraction.Of(0.173237) * (twoDRad - fRad).Sin()
            + Fraction.Of(0.055413) * (twoDRad - mpRad + fRad).Sin()
            + Fraction.Of(0.046271) * (twoDRad - mpRad - fRad).Sin();

        // 4. Ecliptic -> Equatorial (RA, Dec) -> 40 deg N local horizontal (+X East, +Y Up, +Z South).
        Fraction lamRad = moonLambdaDeg * DegToRad;
        Fraction betRad = moonBetaDeg * DegToRad;
        Fraction sinLam = lamRad.Sin();
        Fraction cosLam = lamRad.Cos();
        Fraction sinBet = betRad.Sin();
        Fraction cosBet = betRad.Cos();
        Fraction sinEps = epsRad.Sin();
        Fraction cosEps = epsRad.Cos();

        Fraction raRad = Fraction.Atan2(sinLam * cosEps * cosBet - sinBet * sinEps, cosLam * cosBet);
        Fraction sinDec = (sinBet * cosEps + cosBet * sinEps * sinLam).LimitTo(Fraction.Of(-1.0), Fraction.One);
        Fraction cosDec = Fraction.Max(Fraction.Zero, Fraction.One - sinDec * sinDec).Sqrt();

        Fraction latRad = LatitudeDegrees * DegToRad;
        Fraction sinLat = latRad.Sin();
        Fraction cosLat = latRad.Cos();
        Fraction hourAngleRad = lstRad - raRad;
        Fraction sinHa = hourAngleRad.Sin();
        Fraction cosHa = hourAngleRad.Cos();

        Fraction mx = -cosDec * sinHa;
        Fraction my = sinLat * sinDec + cosLat * cosDec * cosHa;
        Fraction mz = sinLat * cosDec * cosHa - cosLat * sinDec;
        Fraction invLen = Fraction.One / (mx * mx + my * my + mz * mz).Sqrt();

        // 5. Geocentric elongation, Moon-centered (selenocentric) phase angle i in [0, pi], & Krisciunas-Schaefer (1991) flux.
        Fraction elongationRad = WrapPeriodic((moonLambdaDeg - sunLambdaDeg) * DegToRad, TwoPi);
        Fraction cosPsi = (cosBet * elongationRad.Cos()).LimitTo(Fraction.Of(-1.0), Fraction.One);
        Fraction sinPsi = Fraction.Max(Fraction.Zero, Fraction.One - cosPsi * cosPsi).Sqrt();
        Fraction phaseAngleRad = Fraction.Atan2(sinPsi, EarthMoonToAuRatio - cosPsi);
        Fraction illuminationFrac = (HalfFrac * (Fraction.One + phaseAngleRad.Cos())).Limit01();

        Fraction phaseDeg = (phaseAngleRad * RadToDeg).LimitTo(Fraction.Zero, Fraction.Of(180.0));
        Fraction phaseDeg2 = phaseDeg * phaseDeg;
        Fraction deltaMag = Fraction.Of(0.026) * phaseDeg + Fraction.Of(4.0e-9) * phaseDeg2 * phaseDeg2;
        Fraction rawFlux = (-Fraction.Of(0.4) * Ln10 * deltaMag).Exp();
        Fraction newMoonCutoff = Fraction.One - ModelMath.SmoothStep(Fraction.Of(175.0), Fraction.Of(180.0), phaseDeg);
        Fraction relFlux = (rawFlux * newMoonCutoff).Limit01();

        return new LunarState(
            MoonDirXFrac: mx * invLen,
            MoonDirYFrac: my * invLen,
            MoonDirZFrac: mz * invLen,
            PhaseAngleRad: AngleRad.Radians(phaseAngleRad),
            ElongationRad: AngleRad.Radians(elongationRad),
            IlluminationFrac: illuminationFrac,
            RelativeMoonlightFluxFrac: relFlux,
            LocalSiderealTimeRad: AngleRad.Radians(lstRad));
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
        in ActiveConvectiveCell cell)
    {
        Fraction dx = (queryXMeters - cell.CenterXMeters).Meters();
        Fraction dz = (queryZMeters - cell.CenterZMeters).Meters();
        Fraction dSq = dx * dx + dz * dz;
        if (dSq > maxDistSq)
            return;

        int insertAt = count;
        for (int i = 0; i < count; i++)
        {
            Fraction ex = (queryXMeters - destination[i].CenterXMeters).Meters();
            Fraction ez = (queryZMeters - destination[i].CenterZMeters).Meters();
            Fraction eSq = ex * ex + ez * ez;
            bool isCloser = dSq != eSq
                ? dSq < eSq
                : (cell.CenterZMeters != destination[i].CenterZMeters
                    ? cell.CenterZMeters < destination[i].CenterZMeters
                    : cell.CenterXMeters < destination[i].CenterXMeters);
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

        Meter anvilShift = cell.CoreRadiusMeters * ConvectiveAnvilShiftRatio;
        destination[insertAt] = new ConvectiveCloudCellInfo(
            CenterXMeters: cell.CenterXMeters,
            CenterZMeters: cell.CenterZMeters,
            CoreRadiusMeters: cell.CoreRadiusMeters,
            AgeFrac: cell.AgeFrac,
            Stage: ClassifyConvectiveStage(cell.AgeFrac),
            PeakPrecipMmPerHour: cell.PeakPrecipMmPerHour,
            AnvilShiftXMeters: anvilShift * ConvectiveSteerDirXFrac,
            AnvilShiftZMeters: anvilShift * ConvectiveSteerDirZFrac);
        count = newCount;
    }
}
