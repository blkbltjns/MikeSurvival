namespace MikeSurvival.Model;

/// <summary>
/// Instantaneous physical precipitation microphysics, blowing-snow transport,
/// and optical visibility diagnostics evaluated at a survivor's terrain position.
/// </summary>
/// <remarks>
/// <see cref="FlakeNumberDensityPerM3"/> is the effective monodisperse concentration: the number of
/// median-volume flakes per m^3 that carries the whole snowfall mass flux at <see cref="SnowFallSpeedMps"/>.
/// It is smaller than the Gunn &amp; Marshall (1958) total concentration N0/Lambda of the full size spectrum.
/// </remarks>
public readonly record struct PrecipitationDynamicsSample(
    PrecipRateMmPerHour PrecipRateMmPerHour,
    Fraction SnowFractionFrac,
    SpeedMps SnowFallSpeedMps,
    SpeedMps RainFallSpeedMps,
    Meter MedianFlakeDiameterMeters,
    SpeedMps FlutterSpeedMps,
    FrequencyHz FlutterFrequencyHz,
    NumberDensityPerM3 FlakeNumberDensityPerM3,
    SpeedMps SaltationThresholdMps,
    Fraction BlowingSnowIntensityFrac,
    Meter SpindriftHeightMeters,
    Meter VisibilityMeters,
    ExtinctionPerMeter ExtinctionCoeffPerMeter,
    Fraction HenyeyGreensteinGFrac,
    SpeedMps TurbulenceRmsSpeedMps,
    Fraction GraupelFractionFrac = default,
    Meter GraupelDiameterMeters = default,
    SpeedMps GraupelFallSpeedMps = default,
    ExtinctionPerMeter FallingExtinctionPerMeter = default,
    ExtinctionPerMeter BlowingExtinctionPerMeter = default);

/// <summary>
/// Precipitation microphysics, aerodynamic crystal flutter, blowing-snow saltation/suspension,
/// and optical extinction. Published relations used:
/// - Jennings et al. (2018, Nat. Commun.): humidity-dependent continental rain/snow phase split
/// - Gunn &amp; Marshall (1958, J. Meteor.): exponential snow size spectrum, Lambda = 25.5 R^-0.48 cm^-1 (melted diameter)
/// - Brandes et al. (2007, JAMC): Colorado snow aggregate density rho_s(D) = 0.178 D^-0.922
/// - Marshall &amp; Palmer (1948, J. Meteor.): rain size spectrum, Lambda = 41 R^-0.21 cm^-1
/// - Atlas, Srivastava &amp; Sekhon (1973, Rev. Geophys. Space Phys.) fit to Gunn &amp; Kinzer (1949): raindrop fall speed
/// - Li &amp; Pomeroy (1997, J. Appl. Meteor.): 10 m blowing-snow threshold U_t(T) and 9.9 m/s wet-snow mean
/// - Liston &amp; Sturm (1998, J. Glaciol.) and Brock et al. (2006, J. Glaciol.): snow aerodynamic roughness length range
/// - Rasmussen et al. (1999, J. Appl. Meteor.): snowfall visibility
/// - Atlas (1953, J. Meteor.): rain optical extinction
/// - Tabler (1979): blowing-snow visibility
/// - Koschmieder (1924): visibility from extinction
/// Constants marked [D] are design choices anchored to, but not transcribed from, the cited ranges.
/// </summary>
public static class PrecipitationPhysics
{
    private static readonly Fraction KoschmiederConstant = Fraction.Of(3.912); // -ln(0.02) (Koschmieder 1924)

    // Clear-air extinction (see ComputeClearAirExtinction): Rayleigh (Hansen & Travis 1974) + dry continental aerosol with Kasten (1969) / Hanel (1976) growth.
    // Rayleigh at 550 nm: standard-atmosphere column optical depth 0.0973 / scale height 8,430 m (288.15 K) = 1.154e-5 /m at 101.325 kPa.
    private static readonly ExtinctionPerMeter RayleighExtinctionStandardPerMeter = ExtinctionPerMeter.PerMeter(Fraction.Of(1.154e-5));
    private static readonly Fraction StandardAirTempK = Fraction.Of(288.15);
    private static readonly PressureKpa ClearAirReferencePressureKpa = PressureKpa.Kpa(Fraction.Of(70.12)); // ISA pressure at 3,000 m ASL (reference alpine station)
    private static readonly PressureKpa MinClearAirPressureKpa = PressureKpa.Kpa(Fraction.Of(10.0));
    private static readonly ExtinctionPerMeter DryAerosolExtinctionAtReferencePerMeter = ExtinctionPerMeter.PerMeter(Fraction.Of(1.2e-5)); // [D] Western US clean-to-median dry fine-particle extinction (Malm 1999)
    private static readonly Fraction AerosolPressureExponent = Fraction.Of(4.0); // [D] aerosol scale height ~2.1 km vs 8.43 km air scale height
    private static readonly Fraction HygroscopicGrowthExponent = Fraction.Of(0.45); // [D] Kasten (1969) / Hanel (1976) continental aerosol gamma 0.3-0.7
    private static readonly Fraction MaxHygroscopicRhFrac = Fraction.Of(0.95); // growth is bounded where droplet activation takes over
    private static readonly DensityKgPerM3 WaterDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));
    private static readonly Second SecondsPerHour = Second.Create(3600.0);

    // Input bounds: non-finite or out-of-range values clamp to these (+Infinity -> upper bound, NaN/negative -> 0).
    private static readonly PrecipRateMmPerHour MaxPrecipRateMmPerHour = PrecipRateMmPerHour.MmPerHour(Fraction.Of(500.0)); // [D] above any sustained rate; 1-min record extrapolations are ~1,000 mm/h
    private static readonly SpeedMps MaxWindSpeedMps = SpeedMps.Mps(Fraction.Of(100.0)); // [D] near the Mt. Washington surface record (103 m/s)
    private static readonly Meter MaxSnowDepthMeters = Meter.Create(50.0); // [D]
    private static readonly Fraction MaxTurbulenceIntensityFrac = Fraction.Of(5.0); // [D]

    // Marshall & Palmer (1948) rain size spectrum and Atlas et al. (1973) fit to Gunn & Kinzer (1949) fall speeds
    private static readonly Fraction MarshallPalmerRainSlopeCoeffPerCm = Fraction.Of(41.0);
    private static readonly Fraction MarshallPalmerRainSlopeExponent = Fraction.Of(-0.21);
    private static readonly Fraction MedianVolumeFactor = Fraction.Of(3.67); // exponential spectrum N0 exp(-Lambda D): half the water volume is in drops larger than D0, Lambda * D0 = 3.67
    private static readonly SpeedMps AtlasV0Mps = SpeedMps.Mps(Fraction.Of(9.65));
    private static readonly SpeedMps AtlasV1Mps = SpeedMps.Mps(Fraction.Of(10.3));
    private static readonly Fraction AtlasDecayPerMm = Fraction.Of(0.6);
    private static readonly Fraction AtlasMinValidDiameterMm = Fraction.Of(0.6);
    private static readonly Fraction RainMedianDiameterMinMm = Fraction.Of(0.12); // [D]
    private static readonly Fraction RainMedianDiameterMaxMm = Fraction.Of(5.8); // [D] raindrop breakup limit region
    private static readonly ExtinctionPerMeter RainOpticalExtinctionPerMeter = ExtinctionPerMeter.PerMeter(Fraction.Of(3.65e-4)); // 0.365 km^-1 at 1 mm/h (Atlas 1953, Marshall-Palmer spectrum)
    private static readonly Fraction RainOpticalExtinctionExponent = Fraction.Of(0.63);

    // Gunn & Kinzer (1949) Table 2 terminal speeds of small drops (diameter mm, speed m/s)
    private static readonly Fraction[] GunnKinzerSmallDropDiameterMm =
    {
        Fraction.Zero, Fraction.Of(0.1), Fraction.Of(0.2), Fraction.Of(0.3),
        Fraction.Of(0.4), Fraction.Of(0.5), Fraction.Of(0.6)
    };
    private static readonly SpeedMps[] GunnKinzerSmallDropSpeedMps =
    {
        SpeedMps.Zero, SpeedMps.Mps(Fraction.Of(0.27)), SpeedMps.Mps(Fraction.Of(0.72)),
        SpeedMps.Mps(Fraction.Of(1.17)), SpeedMps.Mps(Fraction.Of(1.62)),
        SpeedMps.Mps(Fraction.Of(2.06)), SpeedMps.Mps(Fraction.Of(2.47))
    };

    // Gunn & Marshall (1958): N(D) = N0 exp(-Lambda D), melted diameter D; Lambda = 25.5 R^-0.48 cm^-1 = 2.55 R^-0.48 mm^-1
    private static readonly Fraction GunnMarshallSlopeAt1MmHPerMm = Fraction.Of(2.55);
    private static readonly Fraction GunnMarshallSlopeRateExponent = Fraction.Of(-0.48);
    private static readonly Fraction BrandesDensityCoeffGPerCm3 = Fraction.Of(0.178); // rho_s(D) = 0.178 * D_mm^-0.922 (Brandes et al. 2007)
    private static readonly Fraction BrandesDensityExponent = Fraction.Of(-0.922);
    private static readonly Fraction MinFlakeDiameterMm = Fraction.Of(0.6); // [D]
    private static readonly Fraction MaxFlakeDiameterMm = Fraction.Of(18.0); // [D]
    private static readonly Fraction TemperatureAggregationColdMult = Fraction.Of(0.68); // [D] cold dry crystals aggregate less
    private static readonly Fraction TemperatureAggregationWarmGain = Fraction.Of(0.57); // [D] wet near-0 C aggregates grow larger
    private static readonly TempC RimingColdTempC = TempC.C(-12.0); // [D] riming ramp start
    private static readonly TempC RimingWarmTempC = TempC.C(0.5); // [D] riming ramp end

    // Fall speed v = a * D_mm^b: [D] power-law fits chosen to span the Locatelli & Hobbs (1974) and
    // Brandes et al. (2008) ranges (unrimed dendrites ~0.5-1 m/s, rimed aggregates ~1-2 m/s); not a transcribed fit.
    private static readonly SpeedMps ColdUnrimedSpeedCoeffMps = SpeedMps.Mps(Fraction.Of(0.65)); // [D]
    private static readonly Fraction ColdUnrimedSpeedExponent = Fraction.Of(0.22); // [D]
    private static readonly SpeedMps WarmRimedSpeedCoeffMps = SpeedMps.Mps(Fraction.Of(0.92)); // [D]
    private static readonly Fraction WarmRimedSpeedExponent = Fraction.Of(0.28); // [D]
    private static readonly SpeedMps SnowSpeedMinMps = SpeedMps.Mps(Fraction.Of(0.55)); // [D]
    private static readonly SpeedMps SnowSpeedMaxMps = SpeedMps.Mps(Fraction.Of(2.20)); // [D]

    // Kajikawa (1982, 1992) documents gliding/oscillating fall of planar crystals; amplitudes and frequencies are [D].
    private static readonly Fraction FlutterAmplitudeColdRatio = Fraction.Of(0.25); // [D] flutter speed / fall speed, cold unrimed
    private static readonly Fraction FlutterAmplitudeRimingDamping = Fraction.Of(0.17); // [D]
    private static readonly FrequencyHz FlutterFrequencyReferenceHz = FrequencyHz.Hz(Fraction.Of(1.15)); // [D] at 3 mm
    private static readonly FrequencyHz FlutterFrequencyMinHz = FrequencyHz.Hz(Fraction.Of(0.65)); // [D]
    private static readonly FrequencyHz FlutterFrequencyMaxHz = FrequencyHz.Hz(Fraction.Of(1.40)); // [D]
    private static readonly Fraction FlutterFrequencyRimingDamping = Fraction.Of(0.45); // [D]

    // Li & Pomeroy (1997) 10 m dry-snow threshold U_t(T) = 9.43 + 0.18*T + 0.0033*T^2, wet-snow mean 9.9 m/s.
    private static readonly SpeedMps LiPomeroyDryInterceptMps = SpeedMps.Mps(Fraction.Of(9.43));
    private static readonly Fraction LiPomeroyDryLinearMpsPerC = Fraction.Of(0.18);
    private static readonly Fraction LiPomeroyDryQuadraticMpsPerCSquared = Fraction.Of(0.0033);
    private static readonly SpeedMps LiPomeroyWetThreshold10mMps = SpeedMps.Mps(Fraction.Of(9.9));
    private static readonly TempC WetCohesionOnsetTempC = TempC.C(-3.0); // [D] capillary liquid bonding ramp start
    private static readonly TempC WetCohesionFullTempC = TempC.C(0.0); // [D]

    // Neutral log-law ratio u(2 m) / u(10 m) = ln(2 / z0) / ln(10 / z0) over snow.
    // z0 = 0.005 m [D] lies within the 1-10 mm snow roughness range of Liston & Sturm (1998) and Brock et al. (2006).
    private static readonly Meter SnowRoughnessLengthMeters = Meter.Create(0.005); // [D]
    private static readonly Meter ThresholdReferenceHeightMeters = Meter.Create(2.0);
    private static readonly Meter StandardWindHeightMeters = Meter.Create(10.0);
    private static readonly Fraction LogLawRatio2mTo10m =
        (ThresholdReferenceHeightMeters / SnowRoughnessLengthMeters).Log()
        / (StandardWindHeightMeters / SnowRoughnessLengthMeters).Log(); // ~0.788

    private static readonly Meter MinSaltationSnowDepthMeters = Meter.Create(0.02); // [D]
    private static readonly Meter FullSaltationSnowDepthMeters = Meter.Create(0.06); // [D]
    private static readonly PrecipRateMmPerHour FallingSnowSupplyOnsetMmPerHour = PrecipRateMmPerHour.MmPerHour(Fraction.Of(0.25)); // [D] fresh snowfall begins supplying loose snow
    private static readonly PrecipRateMmPerHour FallingSnowSupplyFullMmPerHour = PrecipRateMmPerHour.MmPerHour(Fraction.Of(1.0)); // [D]
    private static readonly Fraction FallingSnowSupplyMinSnowFrac = Fraction.Of(0.5); // [D]
    private static readonly Fraction FallingSnowSupplyFullSnowFrac = Fraction.Of(0.85); // [D]
    private static readonly TempC FallingSnowSupplyColdTempC = TempC.C(-1.0); // [D]
    private static readonly TempC FallingSnowSupplyMeltTempC = TempC.C(0.5); // [D]
    private static readonly SpeedMps BlowingSnowFluxRefExcessMps = SpeedMps.Mps(Fraction.Of(8.5)); // [D] cubic scaling reference excess wind
    private static readonly SpeedMps BlowingOnsetRampMps = SpeedMps.Mps(Fraction.Of(2.5)); // [D]

    // Suspension layer depth: Pomeroy & Male (1992) and Liston & Sturm (1998) place it at meters in gales; scale and exponent are [D].
    private static readonly Meter SpindriftHeightScaleMeters = Meter.Create(4.0); // [D]
    private static readonly SpeedMps SpindriftHeightExcessRefMps = SpeedMps.Mps(Fraction.Of(10.0)); // [D]
    private static readonly Fraction SpindriftHeightExponent = Fraction.Of(1.15); // [D]
    private static readonly Meter MaxSpindriftHeightMeters = Meter.Create(4.5); // [D]

    // Rasmussen et al. (1999) snow visibility, V = 1100 R^-0.75 m, and Tabler (1979) blowing-snow visibility V = A / U10^5.
    // A = 1.1e8 m (m/s)^5 is the unlimited-loose-snow coefficient; the model scales the resulting extinction by the snow supply gate [D].
    private static readonly Meter RasmussenVisCoeffMeters = Meter.Create(1100.0);
    private static readonly Fraction RasmussenVisRateExponent = Fraction.Of(0.75);
    private static readonly Fraction RasmussenHabitColdFactor = Fraction.Of(0.85); // [D]
    private static readonly Fraction RasmussenHabitWarmGain = Fraction.Of(0.45); // [D]
    private static readonly Meter TablerVisCoeffMetersMpsFifth = Meter.Create(1.1e8);
    private static readonly Fraction TablerVisWindExponent = Fraction.Of(5.0);
    private static readonly Meter MinBlowingVisMeters = Meter.Create(8.0); // [D]

    // Henyey-Greenstein asymmetry g: Wiscombe & Warren (1980) report g ~ 0.89 for single snow grains in visible light.
    // The lobes below are narrower [D] values for the multiply scattering flake field, not published single-scattering g.
    private static readonly Fraction ColdIceAsymmetryG = Fraction.Of(0.68); // [D]
    private static readonly Fraction WarmSnowAsymmetryG = Fraction.Of(0.74); // [D]
    private static readonly Fraction BlowingSnowAsymmetryG = Fraction.Of(0.72); // [D]
    private static readonly Fraction RaindropAsymmetryG = Fraction.Of(0.82); // [D]
    private static readonly Fraction GraupelAsymmetryG = Fraction.Of(0.76); // [D]

    // Graupel / small alpine hail microphysics (Knight & Knight 2001; Böhm 1989).
    private static readonly Fraction GravityMps2 = Fraction.Of(9.80665);
    private static readonly Fraction DryAirGasConstantJPerKgK = Fraction.Of(287.05);
    private static readonly Fraction KelvinOffset = Fraction.Of(273.15);
    private static readonly Fraction GraupelDragCoeffCd = Fraction.Of(0.60); // Böhm (1989)
    private static readonly Meter GraupelMinDiameterMeters = Meter.Create(0.004); // 4 mm [D]
    private static readonly Meter GraupelMaxDiameterMeters = Meter.Create(0.014); // 14 mm [D]
    private static readonly DensityKgPerM3 GraupelMinDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(400.0)); // Knight & Knight (2001)
    private static readonly DensityKgPerM3 GraupelMaxDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(850.0));
    private static readonly PressureKpa StandardSeaLevelPressureKpa = PressureKpa.Kpa(Fraction.Of(101.325));
    private static readonly DensityKgPerM3 MinAirDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(0.40));
    private static readonly ExtinctionPerMeter GraupelOpticalExtinctionPerMeter = ExtinctionPerMeter.PerMeter(Fraction.Of(2.8e-4)); // [D]
    private static readonly Fraction GraupelOpticalExtinctionExponent = Fraction.Of(0.60);

    /// <summary>
    /// Ideal-gas dry air density rho_air = P / (R_d * T_K) in kg/m^3.
    /// Requires explicit finite positive <paramref name="stationPressureKpa"/> (no silent altitude pressure fallback).
    /// </summary>
    public static DensityKgPerM3 ComputeAirDensityKgPerM3(PressureKpa stationPressureKpa, TempC airTempC)
    {
        if (!stationPressureKpa.IsFinite() || stationPressureKpa <= PressureKpa.Zero)
            throw new System.ArgumentOutOfRangeException(
                nameof(stationPressureKpa),
                "Station pressure must be finite and positive.");

        TempC sanitizedTemp = airTempC.IsFinite() ? airTempC : TempC.C(0.0);
        Fraction tempK = Fraction.Max(Fraction.Of(180.0), sanitizedTemp.Celsius() + KelvinOffset);
        Fraction pressurePa = stationPressureKpa.Kpa() * Fraction.Of(1000.0);
        return DensityKgPerM3.Max(MinAirDensityKgPerM3, DensityKgPerM3.KgPerM3(pressurePa / (DryAirGasConstantJPerKgK * tempK)));
    }

    /// <summary>
    /// Böhm (1989) / Knight &amp; Knight (2001) spherical-equivalent terminal fall speed for graupel and small
    /// alpine hail: v_t = sqrt(4 * g * rho_g * D_g / (3 * rho_air * C_D)), with C_D = 0.60 (~4-14 m/s).
    /// </summary>
    public static SpeedMps ComputeGraupelFallSpeedMps(
        Meter diameterMeters,
        DensityKgPerM3 graupelDensityKgPerM3,
        DensityKgPerM3 airDensityKgPerM3)
    {
        if (!diameterMeters.IsFinite() || diameterMeters <= Meter.Zero)
            return SpeedMps.Zero;
        Fraction dM = diameterMeters.Meters();
        Fraction rhoG = graupelDensityKgPerM3.KgPerM3();
        Fraction rhoAir = Fraction.Max(MinAirDensityKgPerM3.KgPerM3(), airDensityKgPerM3.KgPerM3());
        if (rhoG <= Fraction.Zero)
            return SpeedMps.Zero;

        Fraction vSq = (Fraction.Of(4.0) * GravityMps2 * rhoG * dM)
            / (Fraction.Of(3.0) * rhoAir * GraupelDragCoeffCd);
        return SpeedMps.Mps(vSq.Sqrt());
    }

    /// <summary>
    /// Wind speed at which loose snow starts to move, used by both blowing-snow visibility and
    /// snow redistribution. Li &amp; Pomeroy (1997) 10 m dry threshold, blended to their 9.9 m/s wet-snow mean
    /// across -3..0 C [D], both scaled by the same log-law ratio (z0 = 0.005 m [D], ~0.788) to the 2 m
    /// basis on which the model treats every local wind speed [D].
    /// </summary>
    public static SpeedMps ComputeSaltationThresholdMps(TempC airTempC)
    {
        TempC sanitizedTemp = airTempC.IsFinite() ? airTempC : TempC.C(0.0);
        return ComputeSaltationThresholdSpeed(sanitizedTemp);
    }

    /// <summary>
    /// Evaluates precipitation microphysics, snowflake aerodynamic flutter, blowing-snow
    /// saltation/spindrift transport, optical extinction, visibility, and scattering asymmetry.
    /// <paramref name="localWindSpeedMps"/> is the path-scale local wind, already attenuated by terrain and
    /// canopy in <see cref="RockiesWindField"/>, and is treated as a 2 m wind [D].
    /// <paramref name="canopyShelterFrac"/> is not applied again: wind canopy attenuation (Cionco 1978) is
    /// already in <paramref name="localWindSpeedMps"/>.
    /// Safe against non-finite and negative inputs; zero heap allocations.
    /// </summary>
    public static PrecipitationDynamicsSample Evaluate(
        PrecipRateMmPerHour precipRateMmPerHour,
        TempC airTempC,
        Fraction relativeHumidityFrac,
        SpeedMps localWindSpeedMps,
        Fraction turbulenceIntensityFrac,
        Meter groundSnowDepthMeters,
        Fraction canopyShelterFrac,
        Fraction? graupelFractionFrac = null,
        PressureKpa? stationPressureKpa = null,
        Meter? elevationAslMeters = null)
    {
        PrecipRateMmPerHour rate = PrecipRateMmPerHour.Min(precipRateMmPerHour, MaxPrecipRateMmPerHour);
        TempC sanitizedTemp = airTempC.IsFinite() ? airTempC : TempC.C(0.0);
        Fraction humidityFrac = relativeHumidityFrac.IsFinite() ? relativeHumidityFrac.Limit01() : Fraction.Of(0.5);
        SpeedMps windSpeed = SanitizeBounded(localWindSpeedMps, MaxWindSpeedMps);
        Fraction turbulenceFrac = SanitizeBounded(turbulenceIntensityFrac, MaxTurbulenceIntensityFrac);
        Meter snowDepth = SanitizeBounded(groundSnowDepthMeters, MaxSnowDepthMeters);
        Fraction graupelFrac = graupelFractionFrac.HasValue && graupelFractionFrac.Value.IsFinite()
            ? graupelFractionFrac.Value.Limit01()
            : Fraction.Zero;

        // 1. Jennings et al. (2018) humidity-dependent continental rain/snow phase partitioning
        //    plus optional convective graupel / small alpine hail fraction (Knight & Knight 2001).
        Fraction liquidSolidRemaining = (Fraction.One - graupelFrac).Limit01();
        Fraction baseRainFrac = RockiesWeatherModel.ComputeRainFrac(sanitizedTemp, humidityFrac);
        Fraction rainFrac = (baseRainFrac * liquidSolidRemaining).Limit01();
        Fraction snowFrac = ((Fraction.One - baseRainFrac) * liquidSolidRemaining).Limit01();
        PrecipRateMmPerHour snowRate = rate * snowFrac;
        PrecipRateMmPerHour rainRate = rate * rainFrac;
        PrecipRateMmPerHour graupelRate = rate * graupelFrac;

        Meter graupelDiameter = Meter.Zero;
        SpeedMps graupelFallSpeed = SpeedMps.Zero;
        if (graupelRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
        {
            Fraction intensityScale = ModelMath.SmoothStep(
                PrecipRateMmPerHour.MmPerHour(Fraction.Of(2.0)),
                PrecipRateMmPerHour.MmPerHour(Fraction.Of(22.0)),
                graupelRate);
            graupelDiameter = GraupelMinDiameterMeters
                + (GraupelMaxDiameterMeters - GraupelMinDiameterMeters) * intensityScale;
            DensityKgPerM3 graupelDensity = GraupelMinDensityKgPerM3
                + (GraupelMaxDensityKgPerM3 - GraupelMinDensityKgPerM3) * intensityScale;
            PressureKpa resolvedPressureKpa;
            if (stationPressureKpa.HasValue)
            {
                resolvedPressureKpa = stationPressureKpa.Value;
            }
            else if (elevationAslMeters.HasValue && elevationAslMeters.Value.IsFinite())
            {
                resolvedPressureKpa = RockiesWeatherModel.ComputeStationPressureKpa(
                    StandardSeaLevelPressureKpa,
                    elevationAslMeters.Value,
                    sanitizedTemp);
            }
            else
            {
                throw new System.ArgumentException(
                    "Graupel terminal-velocity evaluation requires explicit stationPressureKpa or elevationAslMeters.",
                    nameof(stationPressureKpa));
            }

            DensityKgPerM3 airDensity = ComputeAirDensityKgPerM3(
                resolvedPressureKpa,
                sanitizedTemp);
            graupelFallSpeed = ComputeGraupelFallSpeedMps(graupelDiameter, graupelDensity, airDensity);
        }

        // Temperature-driven riming and wet aggregation factor: 0 = cold dry dendrites, 1 = wet rimed snow near 0 C [D].
        Fraction rimingFrac = ModelMath.SmoothStep(RimingColdTempC, RimingWarmTempC, sanitizedTemp);

        // 2. Rain microphysics: Marshall-Palmer (1948) D0 and Atlas et al. (1973) / Gunn-Kinzer (1949) terminal velocity.
        SpeedMps rainFallSpeed = SpeedMps.Zero;
        if (rainRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
        {
            Fraction rainSlopePerCm = MarshallPalmerRainSlopeCoeffPerCm * rainRate.MmPerHour().Pow(MarshallPalmerRainSlopeExponent);
            Fraction rainMedianDiameterMm = (Fraction.Of(10.0) * MedianVolumeFactor / rainSlopePerCm)
                .LimitTo(RainMedianDiameterMinMm, RainMedianDiameterMaxMm);
            rainFallSpeed = rainMedianDiameterMm >= AtlasMinValidDiameterMm
                ? AtlasV0Mps - AtlasV1Mps * (-AtlasDecayPerMm * rainMedianDiameterMm).Exp()
                : InterpolateGunnKinzerSmallDropSpeed(rainMedianDiameterMm);
        }

        // 3. Snow microphysics: Gunn & Marshall (1958) + Brandes et al. (2007) density.
        Meter medianFlakeDiameter = Meter.Zero;
        SpeedMps snowFallSpeed = SpeedMps.Zero;
        SpeedMps flutterSpeed = SpeedMps.Zero;
        FrequencyHz flutterFrequency = FrequencyHz.Zero;
        NumberDensityPerM3 flakeNumberDensity = NumberDensityPerM3.Zero;

        if (snowRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
        {
            // Median-volume melted diameter of the exponential spectrum: D0 = 3.67 / Lambda, Lambda = 2.55 R^-0.48 mm^-1.
            Fraction slopePerMm = GunnMarshallSlopeAt1MmHPerMm * snowRate.MmPerHour().Pow(GunnMarshallSlopeRateExponent);
            Fraction medianMeltedDiameterMm = MedianVolumeFactor / slopePerMm;

            // Melted mass of a flake equals (pi/6) rho_w D_melt^3 = (pi/6) rho_s(D) D^3, so D^(3 + b) = D_melt^3 / a (D in mm, rho in g/cm^3).
            Fraction meltedVolumeFactor = medianMeltedDiameterMm.Pow(Fraction.Of(3.0)) / BrandesDensityCoeffGPerCm3;
            Fraction aggregateBaseDiameterMm = meltedVolumeFactor.Pow(Fraction.One / (Fraction.Of(3.0) + BrandesDensityExponent));
            Fraction temperatureAggregationMult = TemperatureAggregationColdMult
                + TemperatureAggregationWarmGain * ModelMath.SmoothStep(TempC.C(-16.0), TempC.C(0.0), sanitizedTemp); // [D]
            Fraction flakeDiameterMm = (aggregateBaseDiameterMm * temperatureAggregationMult)
                .LimitTo(MinFlakeDiameterMm, MaxFlakeDiameterMm);
            medianFlakeDiameter = Meter.Meters(flakeDiameterMm * Fraction.Of(0.001));

            SpeedMps coldUnrimedSpeed = ColdUnrimedSpeedCoeffMps * flakeDiameterMm.Pow(ColdUnrimedSpeedExponent);
            SpeedMps warmRimedSpeed = WarmRimedSpeedCoeffMps * flakeDiameterMm.Pow(WarmRimedSpeedExponent);
            snowFallSpeed = (coldUnrimedSpeed + (warmRimedSpeed - coldUnrimedSpeed) * rimingFrac)
                .LimitTo(SnowSpeedMinMps, SnowSpeedMaxMps);

            // Kajikawa (1982, 1992): gliding/tumbling of planar/dendritic crystals, suppressed when rimed/wet [D].
            // Snow fraction scales the amplitude only; the oscillation frequency belongs to the crystal.
            Fraction flutterAmplitudeRatio = (FlutterAmplitudeColdRatio - FlutterAmplitudeRimingDamping * rimingFrac) * snowFrac;
            flutterSpeed = snowFallSpeed * flutterAmplitudeRatio;
            FrequencyHz baseFrequency = (FlutterFrequencyReferenceHz * (Fraction.Of(3.0) / flakeDiameterMm).Pow(Fraction.Of(0.25)))
                .LimitTo(FlutterFrequencyMinHz, FlutterFrequencyMaxHz);
            flutterFrequency = baseFrequency * (Fraction.One - FlutterFrequencyRimingDamping * rimingFrac);

            // Effective monodisperse concentration: R_mass = rho_w * R_snow / 3600 = N_eff * m_flake * v_t.
            DensityKgPerM3 flakeDensity = DensityKgPerM3.KgPerM3(
                (BrandesDensityCoeffGPerCm3 * Fraction.Of(1000.0)) * flakeDiameterMm.Pow(BrandesDensityExponent));
            Fraction diamM = medianFlakeDiameter.Meters();
            Fraction flakeMassKg = (Fraction.Pi / Fraction.Of(6.0)) * flakeDensity.KgPerM3() * (diamM * diamM * diamM);
            Fraction massFluxKgPerM2Sec = (WaterDensityKgPerM3.KgPerM3() * (snowRate.MmPerHour() * Fraction.Of(0.001)))
                / SecondsPerHour.Seconds();
            flakeNumberDensity = NumberDensityPerM3.PerM3(
                massFluxKgPerM2Sec / Fraction.Max(flakeMassKg * snowFallSpeed.Mps(), Fraction.Of(1e-12)));
        }

        // 4. Blowing snow: shared threshold, Pomeroy & Gray (1990) / Liston & Sturm (1998) flux scaling [D].
        SpeedMps saltationThreshold = ComputeSaltationThresholdSpeed(sanitizedTemp);

        // Loose snow comes from the ground pack or from active snowfall (fresh snow over scoured rock or a storm onset).
        Fraction groundSupplyFrac = ModelMath.SmoothStep(MinSaltationSnowDepthMeters, FullSaltationSnowDepthMeters, snowDepth);
        Fraction fallingSupplyFrac = ModelMath.SmoothStep(FallingSnowSupplyMinSnowFrac, FallingSnowSupplyFullSnowFrac, snowFrac)
            * (Fraction.One - ModelMath.SmoothStep(FallingSnowSupplyColdTempC, FallingSnowSupplyMeltTempC, sanitizedTemp))
            * ModelMath.SmoothStep(FallingSnowSupplyOnsetMmPerHour, FallingSnowSupplyFullMmPerHour, snowRate); // [D]
        Fraction snowSupplyFrac = Fraction.Max(groundSupplyFrac, fallingSupplyFrac);
        SpeedMps windExcess = SpeedMps.Max(SpeedMps.Zero, windSpeed - saltationThreshold);

        Fraction blowingSnowIntensityFrac = Fraction.Zero;
        Meter spindriftHeight = Meter.Zero;
        Fraction blowingOnsetGate = Fraction.Zero;
        if (windExcess > SpeedMps.Zero && snowSupplyFrac > Fraction.Zero)
        {
            Fraction normalizedExcess = windExcess / BlowingSnowFluxRefExcessMps;
            Fraction cubicSaltationFlux = (normalizedExcess * normalizedExcess * normalizedExcess).Limit01();
            blowingSnowIntensityFrac = (cubicSaltationFlux * snowSupplyFrac).Limit01();

            spindriftHeight = (SpindriftHeightScaleMeters
                * (windExcess / SpindriftHeightExcessRefMps).Pow(SpindriftHeightExponent)
                * snowSupplyFrac).LimitTo(Meter.Zero, MaxSpindriftHeightMeters);

            blowingOnsetGate = ModelMath.SmoothStep(saltationThreshold, saltationThreshold + BlowingOnsetRampMps, windSpeed) * snowSupplyFrac;
        }

        // 5. Optical extinction and Koschmieder (1924) visibility:
        //    extinction_total = background + snow + rain + blowing snow, V = 3.912 / extinction_total.
        ExtinctionPerMeter backgroundExtinction = ComputeClearAirExtinction(humidityFrac, sanitizedTemp, stationPressureKpa, elevationAslMeters);

        ExtinctionPerMeter snowExtinction = ExtinctionPerMeter.Zero;
        if (snowRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
        {
            Fraction habitFactor = RasmussenHabitColdFactor + RasmussenHabitWarmGain * rimingFrac; // [D] cold dendrites obscure more per unit SWE
            Meter snowVisibility = RasmussenVisCoeffMeters * snowRate.MmPerHour().Pow(-RasmussenVisRateExponent) * habitFactor;
            snowExtinction = KoschmiederConstant / Meter.Max(snowVisibility, Meter.Create(1.0));
        }

        ExtinctionPerMeter rainExtinction = rainRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6))
            ? RainOpticalExtinctionPerMeter * rainRate.MmPerHour().Pow(RainOpticalExtinctionExponent)
            : ExtinctionPerMeter.Zero;

        ExtinctionPerMeter graupelExtinction = graupelRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6))
            ? GraupelOpticalExtinctionPerMeter * graupelRate.MmPerHour().Pow(GraupelOpticalExtinctionExponent)
            : ExtinctionPerMeter.Zero;

        ExtinctionPerMeter blowingExtinction = ExtinctionPerMeter.Zero;
        if (blowingOnsetGate > Fraction.Zero)
        {
            SpeedMps wind10m = SpeedMps.Max(windSpeed / LogLawRatio2mTo10m, SpeedMps.Mps(Fraction.One));
            Meter blowingVisibility = TablerVisCoeffMetersMpsFifth / wind10m.Mps().Pow(TablerVisWindExponent);
            blowingExtinction = (KoschmiederConstant / Meter.Max(blowingVisibility, MinBlowingVisMeters)) * blowingOnsetGate;
        }

        ExtinctionPerMeter totalExtinction = backgroundExtinction + snowExtinction + rainExtinction + graupelExtinction + blowingExtinction;
        Meter visibility = KoschmiederConstant / totalExtinction;

        // 6. Extinction-weighted Henyey-Greenstein asymmetry parameter g [D].
        Fraction snowAsymmetryG = ModelMath.Lerp(ColdIceAsymmetryG, WarmSnowAsymmetryG, rimingFrac);
        ExtinctionPerMeter particulateExtinction = snowExtinction + rainExtinction + graupelExtinction + blowingExtinction;
        Fraction henyeyGreensteinG = particulateExtinction > ExtinctionPerMeter.PerMeter(Fraction.Of(1e-9))
            ? (snowExtinction.PerMeter() * snowAsymmetryG
                + blowingExtinction.PerMeter() * BlowingSnowAsymmetryG
                + graupelExtinction.PerMeter() * GraupelAsymmetryG
                + rainExtinction.PerMeter() * RaindropAsymmetryG) / particulateExtinction.PerMeter()
            : snowFrac * snowAsymmetryG + graupelFrac * GraupelAsymmetryG + rainFrac * RaindropAsymmetryG;

        // 7. Turbulent eddy RMS speed u'_rms = T_u * U_local.
        SpeedMps turbulenceRmsSpeed = windSpeed * turbulenceFrac;

        return new PrecipitationDynamicsSample(
            PrecipRateMmPerHour: rate,
            SnowFractionFrac: snowFrac,
            SnowFallSpeedMps: snowFallSpeed,
            RainFallSpeedMps: rainFallSpeed,
            MedianFlakeDiameterMeters: medianFlakeDiameter,
            FlutterSpeedMps: flutterSpeed,
            FlutterFrequencyHz: flutterFrequency,
            FlakeNumberDensityPerM3: flakeNumberDensity,
            SaltationThresholdMps: saltationThreshold,
            BlowingSnowIntensityFrac: blowingSnowIntensityFrac,
            SpindriftHeightMeters: spindriftHeight,
            VisibilityMeters: visibility,
            ExtinctionCoeffPerMeter: totalExtinction,
            HenyeyGreensteinGFrac: henyeyGreensteinG,
            TurbulenceRmsSpeedMps: turbulenceRmsSpeed,
            GraupelFractionFrac: graupelFrac,
            GraupelDiameterMeters: graupelDiameter,
            GraupelFallSpeedMps: graupelFallSpeed,
            FallingExtinctionPerMeter: snowExtinction + rainExtinction + graupelExtinction,
            BlowingExtinctionPerMeter: blowingExtinction);
    }

    /// <summary>
    /// Clear-air (precipitation-free) optical extinction at 550 nm:
    /// sigma = sigma_R (P/P0)(T0/T) + sigma_a,dry (1-RH)^-gamma (P/P_ref)^k.
    /// Rayleigh follows air number density (Hansen &amp; Travis 1974); the aerosol term follows the
    /// Kasten (1969) / Hanel (1976) hygroscopic growth law and falls with altitude through pressure.
    /// Pressure comes from <paramref name="stationPressureKpa"/>, else from <paramref name="elevationAslMeters"/>,
    /// else the 3,000 m ISA reference (70.12 kPa).
    /// </summary>
    public static ExtinctionPerMeter ComputeClearAirExtinction(
        Fraction relativeHumidityFrac,
        TempC airTempC,
        PressureKpa? stationPressureKpa = null,
        Meter? elevationAslMeters = null)
    {
        TempC temp = airTempC.IsFinite() ? airTempC.LimitTo(TempC.C(-60.0), TempC.C(50.0)) : TempC.C(0.0);
        Fraction humidityFrac = relativeHumidityFrac.IsFinite() ? relativeHumidityFrac.Limit01() : Fraction.Of(0.5);

        PressureKpa pressure = ClearAirReferencePressureKpa;
        if (stationPressureKpa.HasValue)
        {
            pressure = stationPressureKpa.Value;
        }
        else if (elevationAslMeters.HasValue && elevationAslMeters.Value.IsFinite())
        {
            pressure = RockiesWeatherModel.ComputeStationPressureKpa(StandardSeaLevelPressureKpa, elevationAslMeters.Value, temp);
        }
        pressure = PressureKpa.Max(pressure, MinClearAirPressureKpa);

        Fraction tempK = Fraction.Max(Fraction.Of(180.0), temp.Celsius() + KelvinOffset);
        ExtinctionPerMeter rayleigh = RayleighExtinctionStandardPerMeter
            * (pressure / StandardSeaLevelPressureKpa)
            * (StandardAirTempK / tempK);

        Fraction growth = (Fraction.One - Fraction.Min(humidityFrac, MaxHygroscopicRhFrac)).Pow(-HygroscopicGrowthExponent);
        ExtinctionPerMeter aerosol = DryAerosolExtinctionAtReferencePerMeter
            * growth
            * (pressure / ClearAirReferencePressureKpa).Pow(AerosolPressureExponent);

        return rayleigh + aerosol;
    }

    private static SpeedMps ComputeSaltationThresholdSpeed(TempC airTempC)
    {
        Fraction dryTempCelsius = airTempC.LimitTo(TempC.C(-30.0), TempC.C(0.0)).Celsius();
        SpeedMps dry10m = LiPomeroyDryInterceptMps
            + SpeedMps.Mps(LiPomeroyDryLinearMpsPerC * dryTempCelsius
                + LiPomeroyDryQuadraticMpsPerCSquared * dryTempCelsius * dryTempCelsius);
        SpeedMps dry2m = dry10m * LogLawRatio2mTo10m;
        SpeedMps wet2m = LiPomeroyWetThreshold10mMps * LogLawRatio2mTo10m;
        Fraction wetCohesionBlend = ModelMath.SmoothStep(WetCohesionOnsetTempC, WetCohesionFullTempC, airTempC);
        return dry2m + (wet2m - dry2m) * wetCohesionBlend;
    }

    private static SpeedMps InterpolateGunnKinzerSmallDropSpeed(Fraction diameterMm)
    {
        int last = GunnKinzerSmallDropDiameterMm.Length - 1;
        if (diameterMm <= Fraction.Zero)
            return SpeedMps.Zero;
        if (diameterMm >= GunnKinzerSmallDropDiameterMm[last])
            return GunnKinzerSmallDropSpeedMps[last];

        int i = 1;
        while (diameterMm > GunnKinzerSmallDropDiameterMm[i])
            i++;
        Fraction t = (diameterMm - GunnKinzerSmallDropDiameterMm[i - 1])
            / (GunnKinzerSmallDropDiameterMm[i] - GunnKinzerSmallDropDiameterMm[i - 1]);
        return GunnKinzerSmallDropSpeedMps[i - 1] + (GunnKinzerSmallDropSpeedMps[i] - GunnKinzerSmallDropSpeedMps[i - 1]) * t;
    }

    // NaN and negatives become 0; +Infinity and values above the bound clamp to the bound.
    private static Fraction SanitizeBounded(Fraction value, Fraction upperBound)
    {
        if (value.IsNaN() || value <= Fraction.Zero)
            return Fraction.Zero;
        return Fraction.Min(value, upperBound);
    }

    private static SpeedMps SanitizeBounded(SpeedMps value, SpeedMps upperBound)
    {
        if (value.Mps().IsNaN() || value <= SpeedMps.Zero)
            return SpeedMps.Zero;
        return SpeedMps.Min(value, upperBound);
    }

    private static Meter SanitizeBounded(Meter value, Meter upperBound)
    {
        if (value.Meters().IsNaN() || value <= Meter.Zero)
            return Meter.Zero;
        return Meter.Min(value, upperBound);
    }
}
