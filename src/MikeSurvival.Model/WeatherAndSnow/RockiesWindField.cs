using System;

namespace MikeSurvival.Model;

/// <summary>Dominant local topographic, thermal, or canopy wind regime at a terrain point.</summary>
public enum LocalWindCharacter
{
    Valley = 0,
    Ridge = 1,
    Lee = 2,
    Upslope = 3,
    Downslope = 4,
    Sheltered = 5,
}

/// <summary>
/// Local terrain-, thermal-, and canopy-adjusted mountain wind state sampled at a point.
/// </summary>
public readonly record struct LocalWindSample(
    SpeedMps WindXMps,
    SpeedMps WindZMps,
    SpeedMps SpeedMps,
    /// <summary>Compass azimuth in [0, 2pi) toward which local wind blows (0 = North -Z, pi/2 = East +X).</summary>
    AngleRad WindAzimuthRadians,
    /// <summary>Winstral, Elder &amp; Davis (2002) upwind shelter angle Sx (&lt; 0 exposed ridge, &gt; 0 sheltered lee).</summary>
    AngleRad UpwindShelterAngleRadians,
    /// <summary>Liston &amp; Elder (2006) MicroMet topographic wind weight Ww.</summary>
    Fraction TopographicWeightFrac,
    /// <summary>Whiteman (2000) canopy-attenuated slope thermal flow (+ upslope anabatic, - downslope katabatic).</summary>
    SpeedMps ThermalSlopeSpeedMps,
    /// <summary>SnowTran-3D / Winstral snow accumulation multiplier [0.35, 1.85] (&lt; 1 windward scour, &gt; 1 lee drift).</summary>
    Fraction SnowDriftMultiplierFrac,
    LocalWindCharacter Character);

/// <summary>
/// Colorado Rockies topographic mountain wind model grounded in:
/// - Liston &amp; Elder (2006) MicroMet curvature and windward slope speedup (Eqs. 14-16)
/// - Ryan (1977) slope-azimuth mechanical wind deflection
/// - Winstral, Elder &amp; Davis (2002) upwind maximum slope shelter parameter Sx
/// - Whiteman (2000) diurnal upslope (anabatic) and downslope cold-air drainage (katabatic) flows
/// - Cionco (1978) / Liston &amp; Sturm (1998) SnowModel canopy attenuation and SnowTran-3D drift multiplier
/// </summary>
public static class RockiesWindField
{
    private static readonly Fraction CioncoWindAttenExpCoeff = Fraction.Of(-0.36);
    private static readonly Meter GradientStepMeters = Meter.Create(5.0);
    private static readonly Meter CurvatureScaleEtaMeters = Meter.Create(120.0);
    private static readonly Meter CurvatureDiagMeters = CurvatureScaleEtaMeters * Fraction.Of(0.7071067811865476);
    private static readonly AngleRad SxRayOffsetAngle = AngleRad.Degrees(15.0);
    private static readonly Meter[] SxDistancesMeters =
    {
        Meter.Create(25.0),
        Meter.Create(60.0),
        Meter.Create(110.0),
        Meter.Create(160.0),
    };
    private static readonly AngleRad[] SxRayOffsets =
    {
        -SxRayOffsetAngle,
        AngleRad.Zero,
        SxRayOffsetAngle,
    };
    private static readonly AngleRad HalfPiAngle = AngleRad.Pi * Fraction.Of(0.5);
    private static readonly Fraction RadToDeg = Fraction.Of(180.0) / Fraction.Pi;
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly string[] CompassLabels16 =
    {
        "N", "NNE", "NE", "ENE",
        "E", "ESE", "SE", "SSE",
        "S", "SSW", "SW", "WSW",
        "W", "WNW", "NW", "NNW",
    };

    private readonly record struct SynopticWindForcing(
        SpeedMps WindSpeedMps,
        Fraction WindDirXFrac,
        Fraction WindDirZFrac,
        TempC AirTempC,
        IrradianceWPerM2? SlopeSolarWPerM2,
        Fraction CloudCoverFrac);

    /// <summary>
    /// Exponential Cionco (1978) / Liston &amp; Elder (2006) sub-canopy wind attenuation
    /// <c>exp(-0.36 * LAI)</c>, giving ~0.28x under closed conifer canopy (LAI = 3.5).
    /// </summary>
    internal static Fraction ComputeCanopyWindAttenuation(LeafAreaIndex lai)
        => (CioncoWindAttenExpCoeff * Fraction.Max(Fraction.Zero, lai.Index())).Exp().Limit01();

    /// <summary>
    /// Samples local topographic, thermal, and canopy-attenuated wind on a <see cref="TerrainField"/>
    /// using pure Stage A <see cref="TerrainField.RawElevationAt"/> across the +/-160 m stencil so wind
    /// queries never trigger synchronous Stage B watershed solves.
    /// </summary>
    public static LocalWindSample SampleAt(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Fraction canopyShadeFrac)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        if (weather is null) throw new ArgumentNullException(nameof(weather));

        Meter zCenter = terrain.RawElevationAt(xMeters, zMeters);
        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(zCenter);
        ComputeLocalSlope(terrain.RawElevationAt, xMeters, zMeters, out Fraction dhdx, out Fraction dhdz, out Fraction slopeMag, out Fraction nx, out Fraction ny, out Fraction nz);
        SynopticWindForcing forcing = ResolveWeatherForcing(weather, xMeters, zMeters, elevAsl, nx, ny, nz);
        return SampleTerrainWindCore(terrain.RawElevationAt, zCenter, dhdx, dhdz, slopeMag, in forcing, xMeters, zMeters, canopyShadeFrac);
    }

    /// <summary>
    /// Samples local topographic and canopy-attenuated wind on a <see cref="TerrainField"/> for an explicit
    /// site-level free-stream wind speed (NOT rescaled by altitude) and <paramref name="airTempC"/> without
    /// diurnal thermal slope bias.
    /// </summary>
    public static LocalWindSample SampleAtFreeStreamWind(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        SpeedMps freeStreamSpeedMps,
        Fraction windDirXFrac,
        Fraction windDirZFrac,
        Fraction canopyShadeFrac,
        TempC airTempC)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        Meter zCenter = terrain.RawElevationAt(xMeters, zMeters);
        ComputeLocalSlope(terrain.RawElevationAt, xMeters, zMeters, out Fraction dhdx, out Fraction dhdz, out Fraction slopeMag, out _, out _, out _);
        SynopticWindForcing forcing = new(
            WindSpeedMps: SpeedMps.Max(SpeedMps.Zero, freeStreamSpeedMps),
            WindDirXFrac: windDirXFrac,
            WindDirZFrac: windDirZFrac,
            AirTempC: airTempC,
            SlopeSolarWPerM2: null,
            CloudCoverFrac: Fraction.Zero);
        return SampleTerrainWindCore(terrain.RawElevationAt, zCenter, dhdx, dhdz, slopeMag, in forcing, xMeters, zMeters, canopyShadeFrac);
    }

    /// <summary>
    /// Samples local topographic, thermal, and canopy-attenuated wind from precomputed atmospheric forcing
    /// while evaluating both the center elevation and local slope on Stage A <see cref="TerrainField.RawElevationAt"/>
    /// so the center point and +/-160 m shelter/curvature probes share one consistent surface datum.
    /// </summary>
    internal static LocalWindSample SampleAtPrecomputedForcing(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        SpeedMps ambientWindSpeedMps,
        Fraction ambientWindDirXFrac,
        Fraction ambientWindDirZFrac,
        TempC airTempC,
        IrradianceWPerM2 slopeSolarWPerM2,
        Fraction cloudCoverFrac,
        Fraction canopyShadeFrac)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        Meter zCenter = terrain.RawElevationAt(xMeters, zMeters);
        ComputeLocalSlope(terrain.RawElevationAt, xMeters, zMeters, out Fraction dhdx, out Fraction dhdz, out Fraction slopeMag, out _, out _, out _);
        SynopticWindForcing forcing = new(
            WindSpeedMps: SpeedMps.Max(SpeedMps.Zero, ambientWindSpeedMps),
            WindDirXFrac: ambientWindDirXFrac,
            WindDirZFrac: ambientWindDirZFrac,
            AirTempC: airTempC,
            SlopeSolarWPerM2: slopeSolarWPerM2,
            CloudCoverFrac: cloudCoverFrac);
        return SampleTerrainWindCore(terrain.RawElevationAt, zCenter, dhdx, dhdz, slopeMag, in forcing, xMeters, zMeters, canopyShadeFrac);
    }

    /// <summary>
    /// Samples local topographic and canopy-attenuated wind on a <see cref="TerrainField"/> for a prescribed
    /// valley-datum synoptic wind speed, explicitly applying Front Range ASL altitude wind scaling.
    /// </summary>
    public static LocalWindSample SampleAtValleySynopticWind(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        SpeedMps valleySynopticSpeedMps,
        Fraction windDirXFrac,
        Fraction windDirZFrac,
        Fraction canopyShadeFrac,
        TempC airTempC)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        Meter zCenter = terrain.RawElevationAt(xMeters, zMeters);
        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(zCenter);
        Fraction elevScale = RockiesWeatherModel.ComputeAltitudeWindScale(elevAsl);
        SpeedMps scaledSpeed = SpeedMps.Mps(Fraction.Max(Fraction.Zero, valleySynopticSpeedMps.Mps()) * elevScale);
        ComputeLocalSlope(terrain.RawElevationAt, xMeters, zMeters, out Fraction dhdx, out Fraction dhdz, out Fraction slopeMag, out _, out _, out _);
        SynopticWindForcing forcing = new(
            WindSpeedMps: scaledSpeed,
            WindDirXFrac: windDirXFrac,
            WindDirZFrac: windDirZFrac,
            AirTempC: airTempC,
            SlopeSolarWPerM2: null,
            CloudCoverFrac: Fraction.Zero);
        return SampleTerrainWindCore(terrain.RawElevationAt, zCenter, dhdx, dhdz, slopeMag, in forcing, xMeters, zMeters, canopyShadeFrac);
    }

    /// <summary>
    /// Samples local topographic, thermal, and canopy-attenuated wind on an arbitrary elevation field
    /// with zero per-call closure allocations.
    /// </summary>
    public static LocalWindSample SampleAt(
        Func<Meter, Meter, Meter> sampleElevationMeters,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Fraction canopyShadeFrac,
        Meter? valleyDatumAslMeters = null,
        bool elevationsAreAsl = false)
    {
        if (sampleElevationMeters is null) throw new ArgumentNullException(nameof(sampleElevationMeters));
        if (weather is null) throw new ArgumentNullException(nameof(weather));

        Meter datum = valleyDatumAslMeters ?? RockiesGeologyField.DefaultValleyDatumAslMeters;
        Meter zCenter = sampleElevationMeters(xMeters, zMeters);
        Meter elevAsl = elevationsAreAsl ? zCenter : datum + zCenter;
        ComputeLocalSlope(sampleElevationMeters, xMeters, zMeters, out Fraction dhdx, out Fraction dhdz, out Fraction slopeMag, out Fraction nx, out Fraction ny, out Fraction nz);
        SynopticWindForcing forcing = ResolveWeatherForcing(weather, xMeters, zMeters, elevAsl, nx, ny, nz);
        return SampleTerrainWindCore(sampleElevationMeters, zCenter, dhdx, dhdz, slopeMag, in forcing, xMeters, zMeters, canopyShadeFrac);
    }

    /// <summary>
    /// Returns the meteorological 16-point compass direction FROM which wind blows (e.g. "WNW", "ENE", "calm"),
    /// or empty string for non-finite inputs.
    /// </summary>
    public static string FormatCompassFrom(SpeedMps windXMps, SpeedMps windZMps)
    {
        if (!windXMps.IsFinite() || !windZMps.IsFinite())
            return string.Empty;

        Fraction wx = windXMps.Mps();
        Fraction wz = windZMps.Mps();
        Fraction speed = (wx * wx + wz * wz).Sqrt();
        if (speed < Fraction.Of(0.15))
            return "calm";

        // Direction FROM which wind blows is (-wx, -wz); 0 = North (-Z), +pi/2 = East (+X).
        Fraction fromRad = Fraction.Atan2(-wx, wz);
        Fraction deg = fromRad * RadToDeg;
        if (deg < Fraction.Zero)
            deg = deg + Fraction.Of(360.0);
        int idx = (int)(deg / Fraction.Of(22.5)).RoundToLong() & 15;
        return CompassLabels16[idx];
    }

    private static void ComputeLocalSlope(
        Func<Meter, Meter, Meter> sampleElevM,
        Meter xM,
        Meter zM,
        out Fraction dhdx,
        out Fraction dhdz,
        out Fraction slopeMag,
        out Fraction nx,
        out Fraction ny,
        out Fraction nz)
    {
        Meter hx1 = sampleElevM(xM + GradientStepMeters, zM);
        Meter hx0 = sampleElevM(xM - GradientStepMeters, zM);
        Meter hz1 = sampleElevM(xM, zM + GradientStepMeters);
        Meter hz0 = sampleElevM(xM, zM - GradientStepMeters);
        Meter twoStep = GradientStepMeters * Fraction.Of(2.0);
        dhdx = (hx1 - hx0) / twoStep;
        dhdz = (hz1 - hz0) / twoStep;
        slopeMag = (dhdx * dhdx + dhdz * dhdz).Sqrt();

        Fraction invNorm = Fraction.One / (dhdx * dhdx + Fraction.One + dhdz * dhdz).Sqrt();
        nx = -dhdx * invNorm;
        ny = invNorm;
        nz = -dhdz * invNorm;
    }

    private static SynopticWindForcing ResolveWeatherForcing(
        RockiesWeatherModel weather,
        Meter xM,
        Meter zM,
        Meter elevAsl,
        Fraction nx,
        Fraction ny,
        Fraction nz)
    {
        weather.SampleAmbientWindVectorAt(
            xM, zM, elevAsl,
            out SpeedMps ambSpeed, out Fraction ambDirX, out Fraction ambDirZ,
            WindSampleMode.InstantGusted);

        RockiesWeatherSample spatialSample = weather.SampleAt(
            xM, zM, elevAsl,
            WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds()),
            nx, ny, nz);

        return new SynopticWindForcing(
            WindSpeedMps: ambSpeed,
            WindDirXFrac: ambDirX,
            WindDirZFrac: ambDirZ,
            AirTempC: spatialSample.AirTempC,
            SlopeSolarWPerM2: spatialSample.SolarRadiationWPerM2,
            CloudCoverFrac: spatialSample.CloudCoverFrac);
    }

    private static LocalWindSample SampleTerrainWindCore(
        Func<Meter, Meter, Meter> sampleElevM,
        Meter zCenter,
        Fraction dhdx,
        Fraction dhdz,
        Fraction slopeMag,
        in SynopticWindForcing forcing,
        Meter xM,
        Meter zM,
        Fraction rawCanopyShadeFrac)
    {
        Fraction slopeAngleRad = slopeMag.Atan();
        Fraction freeSpeedMps = Fraction.Max(Fraction.Zero, forcing.WindSpeedMps.Mps());
        Fraction windDirX = forcing.WindDirXFrac;
        Fraction windDirZ = forcing.WindDirZFrac;
        Fraction windDirLen = (windDirX * windDirX + windDirZ * windDirZ).Sqrt();
        if (windDirLen > Fraction.Of(1e-6))
        {
            windDirX = windDirX / windDirLen;
            windDirZ = windDirZ / windDirLen;
        }
        else
        {
            windDirX = Fraction.One;
            windDirZ = Fraction.Zero;
        }
        AngleRad windAzimuth = AngleRad.Atan2(windDirX, -windDirZ);

        // 1. Liston & Elder (2006) MicroMet 8-direction terrain curvature (Eq. 14).
        Meter eta = CurvatureScaleEtaMeters;
        Meter diag = CurvatureDiagMeters;
        Meter twoEta = eta * Fraction.Of(2.0);
        Meter zN = sampleElevM(xM, zM - eta);
        Meter zS = sampleElevM(xM, zM + eta);
        Meter zE = sampleElevM(xM + eta, zM);
        Meter zW = sampleElevM(xM - eta, zM);
        Meter zNE = sampleElevM(xM + diag, zM - diag);
        Meter zNW = sampleElevM(xM - diag, zM - diag);
        Meter zSE = sampleElevM(xM + diag, zM + diag);
        Meter zSW = sampleElevM(xM - diag, zM + diag);

        Fraction rawCurvature = Fraction.Of(0.25) * (
            (zCenter - (zW + zE) * HalfFrac) / twoEta +
            (zCenter - (zS + zN) * HalfFrac) / twoEta +
            (zCenter - (zSW + zNE) * HalfFrac) / twoEta +
            (zCenter - (zNW + zSE) * HalfFrac) / twoEta);
        Fraction curvatureIndex = (rawCurvature * Fraction.Of(2.0)).LimitTo(Fraction.Of(-0.5), Fraction.Of(0.5));

        // 2. Windward slope index (MicroMet Eq. 15), topographic weight, and Ryan (1977) deflection.
        Fraction windwardSlopeIndex = Fraction.Zero;
        AngleRad deflectionAngle = AngleRad.Zero;
        Fraction upSlopeX = Fraction.Zero;
        Fraction upSlopeZ = Fraction.Zero;
        if (slopeMag > Fraction.Of(1e-5))
        {
            upSlopeX = dhdx / slopeMag;
            upSlopeZ = dhdz / slopeMag;
            AngleRad slopeAspectAngle = AngleRad.Atan2(dhdx, -dhdz);
            windwardSlopeIndex = (slopeAngleRad * (windAzimuth - slopeAspectAngle).Cos()).LimitTo(Fraction.Of(-0.5), Fraction.Of(0.5));
            deflectionAngle = AngleRad.Radians(-HalfFrac * windwardSlopeIndex * ((slopeAspectAngle - windAzimuth) * Fraction.Of(2.0)).Sin());
        }

        Fraction topographicWeight = (Fraction.One + Fraction.Of(0.58) * windwardSlopeIndex + Fraction.Of(0.42) * curvatureIndex)
            .LimitTo(Fraction.Of(0.35), Fraction.Of(1.85));
        AngleRad deflectedAzimuth = windAzimuth + deflectionAngle;
        Fraction mechDirX = deflectedAzimuth.Sin();
        Fraction mechDirZ = -deflectedAzimuth.Cos();

        // 3. Winstral, Elder & Davis (2002) 3-ray upwind shelter angle Sx (d_max = 160 m).
        AngleRad upwindAzimuth = windAzimuth + AngleRad.Pi;
        AngleRad shelterSum = AngleRad.Zero;
        for (int r = 0; r < SxRayOffsets.Length; r++)
        {
            AngleRad rayAz = upwindAzimuth + SxRayOffsets[r];
            Fraction rayX = rayAz.Sin();
            Fraction rayZ = -rayAz.Cos();
            AngleRad rayMaxAngle = -HalfPiAngle;
            for (int i = 0; i < SxDistancesMeters.Length; i++)
            {
                Meter d = SxDistancesMeters[i];
                Meter zUp = sampleElevM(xM + d * rayX, zM + d * rayZ);
                AngleRad angle = AngleRad.Atan((zUp - zCenter) / d);
                if (angle > rayMaxAngle)
                    rayMaxAngle = angle;
            }
            shelterSum = shelterSum + rayMaxAngle;
        }
        AngleRad shelterAngle = shelterSum / Fraction.Of(SxRayOffsets.Length);
        Fraction shelterRad = shelterAngle.Radians();

        Fraction shelterFactor = shelterRad > Fraction.Zero
            ? Fraction.One / (Fraction.One + Fraction.Of(2.6) * shelterRad)
            : Fraction.One + Fraction.Min(Fraction.Of(0.35), Fraction.Of(-1.2) * shelterRad);
        Fraction mechSpeedMps = freeSpeedMps * topographicWeight * shelterFactor;

        // 4. Whiteman (2000) diurnal upslope / downslope thermal winds.
        Fraction openThermalSlopeMps = Fraction.Zero;
        if (forcing.SlopeSolarWPerM2.HasValue)
        {
            Fraction slopeSolarWPerM2 = forcing.SlopeSolarWPerM2.Value.WPerM2();
            Fraction cloud = forcing.CloudCoverFrac.Limit01();
            Fraction synOverRef = freeSpeedMps / Fraction.Of(6.5);
            Fraction thermalDamp = (Fraction.One - Fraction.Of(0.75) * cloud)
                / (Fraction.One + synOverRef * synOverRef);
            Fraction slopeFactor = ModelMath.SmoothStep(Fraction.Of(0.04), Fraction.Of(0.30), slopeMag);

            Fraction upslopeMps = Fraction.Zero;
            if (slopeSolarWPerM2 > Fraction.Of(120.0) && slopeFactor > Fraction.Zero)
            {
                Fraction heatGate = ModelMath.SmoothStep(Fraction.Of(120.0), Fraction.Of(220.0), slopeSolarWPerM2);
                Fraction heatScale = ModelMath.SmoothStep(Fraction.Of(180.0), Fraction.Of(650.0), slopeSolarWPerM2);
                upslopeMps = heatGate * (Fraction.One + Fraction.Of(2.5) * heatScale) * slopeFactor * thermalDamp;
            }

            Fraction downslopeMps = Fraction.Zero;
            if (slopeSolarWPerM2 < Fraction.Of(20.0) && slopeFactor > Fraction.Zero)
            {
                Fraction coolGate = Fraction.One - ModelMath.SmoothStep(Fraction.Of(5.0), Fraction.Of(20.0), slopeSolarWPerM2);
                Fraction channelBoost = Fraction.One + Fraction.Of(0.55) * Fraction.Max(Fraction.Zero, -curvatureIndex) / HalfFrac;
                downslopeMps = coolGate * (Fraction.Of(1.5) + Fraction.Of(1.4) * slopeFactor) * channelBoost * thermalDamp;
            }

            openThermalSlopeMps = upslopeMps - downslopeMps;
        }

        // 5. SnowModel / Cionco (1978) conifer canopy attenuation applied consistently to mechanical & thermal wind.
        Fraction shade = rawCanopyShadeFrac.Limit01();
        LeafAreaIndex laiEff = LeafAreaIndex.Of(Fraction.Of(3.5) * shade);
        Fraction canopyFactor = ComputeCanopyWindAttenuation(laiEff);

        Fraction mechAttenMps = mechSpeedMps * canopyFactor;
        Fraction thermalAttenMps = openThermalSlopeMps * canopyFactor;
        Fraction windXMps = mechAttenMps * mechDirX + thermalAttenMps * upSlopeX;
        Fraction windZMps = mechAttenMps * mechDirZ + thermalAttenMps * upSlopeZ;

        Fraction localSpeedMps = (windXMps * windXMps + windZMps * windZMps).Sqrt();
        AngleRad localAzimuth = localSpeedMps > Fraction.Of(1e-5)
            ? AngleRad.Atan2(windXMps, -windZMps).Wrap0To2Pi()
            : windAzimuth.Wrap0To2Pi();

        // 6. SnowTran-3D (Liston & Sturm 1998) + Winstral Sx snowdrift multiplier.
        Fraction transportThreshMps = PrecipitationPhysics.ComputeBlowingSnowThresholdMps(forcing.AirTempC).Mps();
        Fraction transportIntensity = ModelMath.SmoothStep(
            transportThreshMps * Fraction.Of(0.70),
            transportThreshMps * Fraction.Of(1.65),
            localSpeedMps);
        Fraction calmGate = ModelMath.SmoothStep(Fraction.Of(0.10), Fraction.Of(2.0), localSpeedMps);
        Fraction topoDrift = shelterRad < Fraction.Zero
            ? (shelterRad * Fraction.Of(2.2) - Fraction.Max(Fraction.Zero, curvatureIndex) * Fraction.Of(0.45)).LimitTo(Fraction.Of(-0.65), Fraction.Zero)
            : (shelterRad * Fraction.Of(2.4) + Fraction.Max(Fraction.Zero, -curvatureIndex) * Fraction.Of(0.45)).LimitTo(Fraction.Zero, Fraction.Of(0.85));
        Fraction snowDriftMult = (Fraction.One
            + topoDrift * (Fraction.Of(0.35) * calmGate + Fraction.Of(0.65) * transportIntensity) * (Fraction.One - Fraction.Of(0.75) * shade))
            .LimitTo(Fraction.Of(0.35), Fraction.Of(1.85));

        LocalWindCharacter character;
        if (shade >= Fraction.Of(0.40))
            character = LocalWindCharacter.Sheltered;
        else if (thermalAttenMps.Abs() > Fraction.Max(Fraction.Of(0.75), mechAttenMps * Fraction.Of(0.65)))
            character = thermalAttenMps > Fraction.Zero ? LocalWindCharacter.Upslope : LocalWindCharacter.Downslope;
        else if (shelterRad <= Fraction.Of(-0.06) || topographicWeight >= Fraction.Of(1.15))
            character = LocalWindCharacter.Ridge;
        else if (shelterRad >= Fraction.Of(0.08) || topographicWeight <= Fraction.Of(0.82))
            character = LocalWindCharacter.Lee;
        else
            character = LocalWindCharacter.Valley;

        return new LocalWindSample(
            WindXMps: SpeedMps.Mps(windXMps),
            WindZMps: SpeedMps.Mps(windZMps),
            SpeedMps: SpeedMps.Mps(localSpeedMps),
            WindAzimuthRadians: localAzimuth,
            UpwindShelterAngleRadians: shelterAngle,
            TopographicWeightFrac: topographicWeight,
            ThermalSlopeSpeedMps: SpeedMps.Mps(thermalAttenMps),
            SnowDriftMultiplierFrac: snowDriftMult,
            Character: character);
    }
}
