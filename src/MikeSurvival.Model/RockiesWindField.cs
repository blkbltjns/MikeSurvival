using System;

namespace MikeSurvival.Model;

/// <summary>Dominant local topographic/thermal/canopy wind regime at a terrain point.</summary>
public enum LocalWindCharacter
{
    Valley = 0,
    Ridge = 1,
    Lee = 2,
    Anabatic = 3,
    Katabatic = 4,
    Sheltered = 5,
}

/// <summary>
/// Local terrain-, thermal-, and canopy-adjusted mountain wind state sampled at a point.
/// </summary>
public readonly struct LocalWindSample
{
    public SpeedMps WindXMps { get; }
    public SpeedMps WindZMps { get; }
    public SpeedMps SpeedMps { get; }
    /// <summary>Compass azimuth in [0, 2pi) toward which local wind blows (0 = North -Z, pi/2 = East +X).</summary>
    public AngleRad WindAzimuthRad { get; }
    /// <summary>Winstral, Elder &amp; Davis (2002) upwind shelter index Sx (&lt; 0 exposed ridge, &gt; 0 sheltered lee).</summary>
    public AngleRad ShelterIndexSxRad { get; }
    /// <summary>Liston &amp; Elder (2006) MicroMet topographic wind weight Ww.</summary>
    public Fraction TopographicWeightFrac { get; }
    /// <summary>Whiteman (2000) slope thermal flow (+ upslope anabatic, - downslope katabatic).</summary>
    public SpeedMps ThermalSlopeSpeedMps { get; }
    /// <summary>SnowTran-3D / Winstral snow accumulation multiplier [0.35, 1.85] (&lt; 1 windward scour, &gt; 1 lee drift).</summary>
    public Fraction SnowDriftMultiplierFrac { get; }
    public LocalWindCharacter Character { get; }

    public LocalWindSample(
        SpeedMps windXMps,
        SpeedMps windZMps,
        SpeedMps speedMps,
        AngleRad windAzimuthRad,
        AngleRad shelterIndexSxRad,
        Fraction topographicWeightFrac,
        SpeedMps thermalSlopeSpeedMps,
        Fraction snowDriftMultiplierFrac,
        LocalWindCharacter character)
    {
        WindXMps = windXMps;
        WindZMps = windZMps;
        SpeedMps = speedMps;
        WindAzimuthRad = windAzimuthRad;
        ShelterIndexSxRad = shelterIndexSxRad;
        TopographicWeightFrac = topographicWeightFrac;
        ThermalSlopeSpeedMps = thermalSlopeSpeedMps;
        SnowDriftMultiplierFrac = snowDriftMultiplierFrac;
        Character = character;
    }
}

/// <summary>
/// Colorado Rockies topographic mountain wind model grounded in:
/// - Liston &amp; Elder (2006) MicroMet curvature and windward slope speedup (Eqs. 14-16)
/// - Ryan (1977) slope-azimuth mechanical wind deflection
/// - Winstral, Elder &amp; Davis (2002) upwind maximum slope shelter parameter Sx
/// - Whiteman (2000) diurnal anabatic upslope and katabatic cold-air drainage flows
/// - Cionco (1978) / Liston &amp; Sturm (1998) SnowModel canopy attenuation and SnowTran-3D drift multiplier
/// </summary>
public static class RockiesWindField
{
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
    private static readonly Fraction TwoPiFrac = Fraction.Of(2.0 * Math.PI);
    private static readonly Fraction RadToDegFrac = Fraction.Of(180.0 / Math.PI);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly string[] CompassLabels16 =
    {
        "N", "NNE", "NE", "ENE",
        "E", "ESE", "SE", "SSE",
        "S", "SSW", "SW", "WSW",
        "W", "WNW", "NW", "NNW",
    };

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

        return SampleCore(
            terrain.RawElevationAt,
            terrain.Geology.SampleEffectiveAslMeters,
            weather,
            explicitAirTempC: null,
            SpeedMps.Zero,
            Fraction.Zero,
            Fraction.Zero,
            xMeters,
            zMeters,
            canopyShadeFrac);
    }

    /// <summary>
    /// Samples local topographic and canopy-attenuated wind on a <see cref="TerrainField"/>
    /// for a prescribed synoptic wind vector and explicit <paramref name="airTempC"/> without diurnal
    /// thermal slope bias, using pure Stage A <see cref="TerrainField.RawElevationAt"/>.
    /// </summary>
    public static LocalWindSample SampleAtSynoptic(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        SpeedMps synopticSpeedMps,
        Fraction synopticDirXFrac,
        Fraction synopticDirZFrac,
        Fraction canopyShadeFrac,
        TempC airTempC)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        return SampleCore(
            terrain.RawElevationAt,
            terrain.Geology.SampleEffectiveAslMeters,
            weather: null,
            explicitAirTempC: airTempC,
            synopticSpeedMps,
            synopticDirXFrac,
            synopticDirZFrac,
            xMeters,
            zMeters,
            canopyShadeFrac);
    }

    /// <summary>
    /// Samples local topographic, thermal, and canopy-attenuated wind on an arbitrary elevation field.
    /// Local elevations below 1,500 m convert to true ASL via <paramref name="valleyDatumAslMeters"/>
    /// (defaulting to <see cref="RockiesGeologyField.DefaultValleyDatumAslMeters"/> = 2,400 m).
    /// </summary>
    public static LocalWindSample SampleAt(
        Func<Meter, Meter, Meter> sampleElevationMeters,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Fraction canopyShadeFrac,
        Meter? valleyDatumAslMeters = null)
    {
        if (sampleElevationMeters is null) throw new ArgumentNullException(nameof(sampleElevationMeters));
        if (weather is null) throw new ArgumentNullException(nameof(weather));

        Meter datum = valleyDatumAslMeters ?? RockiesGeologyField.DefaultValleyDatumAslMeters;
        return SampleCore(
            sampleElevationMeters,
            localElevM => RockiesGeologyField.MapLocalOrAslElevationMeters(localElevM, datum),
            weather,
            explicitAirTempC: null,
            SpeedMps.Zero,
            Fraction.Zero,
            Fraction.Zero,
            xMeters,
            zMeters,
            canopyShadeFrac);
    }

    /// <summary>Returns the meteorological 16-point compass direction FROM which wind blows (e.g. "WNW", "ENE", "calm").</summary>
    public static string FormatCompassFrom(SpeedMps windXMps, SpeedMps windZMps)
    {
        Fraction wx = windXMps.Mps();
        Fraction wz = windZMps.Mps();
        Fraction speed = (wx * wx + wz * wz).Sqrt();
        if (speed < Fraction.Of(0.15))
            return "calm";

        // Direction FROM which wind blows is (-wx, -wz); 0 = North (-Z), +pi/2 = East (+X).
        Fraction fromRad = Fraction.Atan2(-wx, wz);
        Fraction deg = fromRad * RadToDegFrac;
        if (deg < Fraction.Zero)
            deg = deg + Fraction.Of(360.0);
        int idx = (int)(deg / Fraction.Of(22.5)).RoundToLong() & 15;
        return CompassLabels16[idx];
    }

    private static LocalWindSample SampleCore(
        Func<Meter, Meter, Meter> sampleElevM,
        Func<Meter, Meter> toElevAslM,
        RockiesWeatherModel? weather,
        TempC? explicitAirTempC,
        SpeedMps overrideSynSpeed,
        Fraction overrideSynDirXFrac,
        Fraction overrideSynDirZFrac,
        Meter xM,
        Meter zM,
        Fraction rawCanopyShadeFrac)
    {
        if (weather is null && !explicitAirTempC.HasValue)
            throw new ArgumentNullException(nameof(weather), "RockiesWindField requires either a RockiesWeatherModel or an explicit airTempC.");

        Meter zCenter = sampleElevM(xM, zM);
        Meter elevAsl = toElevAslM(zCenter);

        // 1. Local gradient and surface normal (+X East, +Y Up, +Z South).
        Meter hx1 = sampleElevM(xM + GradientStepMeters, zM);
        Meter hx0 = sampleElevM(xM - GradientStepMeters, zM);
        Meter hz1 = sampleElevM(xM, zM + GradientStepMeters);
        Meter hz0 = sampleElevM(xM, zM - GradientStepMeters);
        Meter twoStep = GradientStepMeters * Fraction.Of(2.0);
        Fraction dhdx = (hx1 - hx0) / twoStep;
        Fraction dhdz = (hz1 - hz0) / twoStep;
        Fraction slopeMag = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction beta = slopeMag.Atan();

        Fraction invNorm = Fraction.One / (dhdx * dhdx + Fraction.One + dhdz * dhdz).Sqrt();
        Fraction nx = -dhdx * invNorm;
        Fraction ny = invNorm;
        Fraction nz = -dhdz * invNorm;

        // Spatially resolved synoptic + frontal + convective radial outflow gust-front wind vector
        // scaled to true 1:1 Front Range ASL elevation (2,400-4,400+ m).
        SpeedMps synSpeedUnit;
        Fraction synDirX;
        Fraction synDirZ;
        if (weather is not null)
        {
            weather.SampleSynopticWindVectorAt(
                xM, zM, elevAsl,
                out synSpeedUnit, out synDirX, out synDirZ);
        }
        else
        {
            Fraction elevScale = RockiesWeatherModel.ComputeAltitudeWindScale(elevAsl);
            synSpeedUnit = SpeedMps.Mps(Fraction.Max(Fraction.Zero, overrideSynSpeed.Mps()) * elevScale);
            synDirX = overrideSynDirXFrac;
            synDirZ = overrideSynDirZFrac;
        }

        Fraction synSpeedMps = Fraction.Max(Fraction.Zero, synSpeedUnit.Mps());
        Fraction synDirLen = (synDirX * synDirX + synDirZ * synDirZ).Sqrt();
        if (synDirLen > Fraction.Of(1e-6))
        {
            synDirX = synDirX / synDirLen;
            synDirZ = synDirZ / synDirLen;
        }
        else
        {
            synDirX = Fraction.One;
            synDirZ = Fraction.Zero;
        }
        AngleRad theta = AngleRad.Atan2(synDirX, -synDirZ);

        // 2. Liston & Elder (2006) MicroMet 8-direction curvature Omega_c (Eq. 14).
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

        Fraction rawCurv = Fraction.Of(0.25) * (
            (zCenter - (zW + zE) * HalfFrac) / twoEta +
            (zCenter - (zS + zN) * HalfFrac) / twoEta +
            (zCenter - (zSW + zNE) * HalfFrac) / twoEta +
            (zCenter - (zNW + zSE) * HalfFrac) / twoEta);
        Fraction omegaC = (rawCurv * Fraction.Of(2.0)).LimitTo(Fraction.Of(-0.5), Fraction.Of(0.5));

        // 3. Windward slope Omega_s (MicroMet Eq. 15), topographic weight Ww, and Ryan (1977) deflection.
        Fraction omegaS = Fraction.Zero;
        AngleRad thetaDeflect = AngleRad.Zero;
        Fraction upSlopeX = Fraction.Zero;
        Fraction upSlopeZ = Fraction.Zero;
        if (slopeMag > Fraction.Of(1e-5))
        {
            upSlopeX = dhdx / slopeMag;
            upSlopeZ = dhdz / slopeMag;
            AngleRad xi = AngleRad.Atan2(dhdx, -dhdz);
            omegaS = (beta * (theta - xi).Cos()).LimitTo(Fraction.Of(-0.5), Fraction.Of(0.5));
            thetaDeflect = AngleRad.Radians(-HalfFrac * omegaS * ((xi - theta) * Fraction.Of(2.0)).Sin());
        }

        Fraction ww = (Fraction.One + Fraction.Of(0.58) * omegaS + Fraction.Of(0.42) * omegaC)
            .LimitTo(Fraction.Of(0.35), Fraction.Of(1.85));
        AngleRad thetaTerrain = theta + thetaDeflect;
        Fraction mechDirX = thetaTerrain.Sin();
        Fraction mechDirZ = -thetaTerrain.Cos();

        // 4. Winstral, Elder & Davis (2002) 3-ray upwind shelter index Sx (d_max = 160 m).
        AngleRad upAz = theta + AngleRad.Pi;
        AngleRad sxSum = AngleRad.Zero;
        for (int r = 0; r < SxRayOffsets.Length; r++)
        {
            AngleRad rayAz = upAz + SxRayOffsets[r];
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
            sxSum = sxSum + rayMaxAngle;
        }
        AngleRad sxAngle = sxSum / Fraction.Of(SxRayOffsets.Length);
        Fraction sxRad = sxAngle.Radians();

        Fraction sxFactor = sxRad > Fraction.Zero
            ? Fraction.One / (Fraction.One + Fraction.Of(2.6) * sxRad)
            : Fraction.One + Fraction.Min(Fraction.Of(0.35), Fraction.Of(-1.2) * sxRad);
        Fraction mechSpeedMps = synSpeedMps * ww * sxFactor;

        // 5. Whiteman (2000) diurnal anabatic / katabatic slope winds (active when weather is sampled).
        Fraction thermalSlopeSpeedMps = Fraction.Zero;
        if (weather is not null)
        {
            Fraction iSlopeWPerM2 = weather.SampleSlopeSolarIrradiance(nx, ny, nz, elevAsl).WPerM2();
            Fraction cloud = weather.CloudCoverFrac.Limit01();
            Fraction synOverRef = synSpeedMps / Fraction.Of(6.5);
            Fraction thermalDamp = (Fraction.One - Fraction.Of(0.75) * cloud)
                / (Fraction.One + synOverRef * synOverRef);
            Fraction slopeFactor = ModelMath.SmoothStep(Fraction.Of(0.04), Fraction.Of(0.30), slopeMag);

            Fraction anaSpeedMps = Fraction.Zero;
            if (iSlopeWPerM2 > Fraction.Of(120.0) && slopeFactor > Fraction.Zero)
            {
                Fraction heatGate = ModelMath.SmoothStep(Fraction.Of(120.0), Fraction.Of(220.0), iSlopeWPerM2);
                Fraction heatScale = ModelMath.SmoothStep(Fraction.Of(180.0), Fraction.Of(650.0), iSlopeWPerM2);
                anaSpeedMps = heatGate * (Fraction.One + Fraction.Of(2.5) * heatScale) * slopeFactor * thermalDamp;
            }

            Fraction kataSpeedMps = Fraction.Zero;
            if (iSlopeWPerM2 < Fraction.Of(20.0) && slopeFactor > Fraction.Zero)
            {
                Fraction coolGate = Fraction.One - ModelMath.SmoothStep(Fraction.Of(5.0), Fraction.Of(20.0), iSlopeWPerM2);
                Fraction channelBoost = Fraction.One + Fraction.Of(0.55) * Fraction.Max(Fraction.Zero, -omegaC) / HalfFrac;
                kataSpeedMps = coolGate * (Fraction.Of(1.5) + Fraction.Of(1.4) * slopeFactor) * channelBoost * thermalDamp;
            }

            thermalSlopeSpeedMps = anaSpeedMps - kataSpeedMps;
        }

        Fraction windXMps = mechSpeedMps * mechDirX + thermalSlopeSpeedMps * upSlopeX;
        Fraction windZMps = mechSpeedMps * mechDirZ + thermalSlopeSpeedMps * upSlopeZ;

        // 6. SnowModel / Cionco (1978) conifer canopy attenuation.
        Fraction shade = rawCanopyShadeFrac.Limit01();
        Fraction laiEff = Fraction.Of(3.5) * shade;
        Fraction canopyFactor = (-Fraction.Of(0.9) * laiEff * (Fraction.One - Fraction.Of(0.6))).Exp();
        windXMps = windXMps * canopyFactor;
        windZMps = windZMps * canopyFactor;

        Fraction localSpeedMps = (windXMps * windXMps + windZMps * windZMps).Sqrt();
        AngleRad localAz = localSpeedMps > Fraction.Of(1e-5)
            ? WrapAngle0To2Pi(AngleRad.Atan2(windXMps, -windZMps))
            : (weather is not null ? weather.SynopticWindAzimuthRad : WrapAngle0To2Pi(theta));

        // 7. SnowTran-3D (Liston & Sturm 1998) + Winstral Sx snowdrift multiplier.
        // Scale sub-threshold gust baseline to zero when local wind is calm (<= 0.1 m/s) so zero wind produces 1.0.
        TempC airTempC = weather is not null
            ? weather.SampleAirTempC(elevAsl)
            : explicitAirTempC!.Value;
        // Same Li & Pomeroy (1997) temperature-dependent threshold that drives blowing-snow visibility.
        Fraction transportThreshMps = PrecipitationPhysics.ComputeSaltationThresholdMps(airTempC).Mps();
        Fraction transportIntensity = ModelMath.SmoothStep(
            transportThreshMps * Fraction.Of(0.70),
            transportThreshMps * Fraction.Of(1.65),
            localSpeedMps);
        Fraction calmGate = ModelMath.SmoothStep(Fraction.Of(0.10), Fraction.Of(2.0), localSpeedMps);
        Fraction topoDrift = sxRad < Fraction.Zero
            ? (sxRad * Fraction.Of(2.2) - Fraction.Max(Fraction.Zero, omegaC) * Fraction.Of(0.45)).LimitTo(Fraction.Of(-0.65), Fraction.Zero)
            : (sxRad * Fraction.Of(2.4) + Fraction.Max(Fraction.Zero, -omegaC) * Fraction.Of(0.45)).LimitTo(Fraction.Zero, Fraction.Of(0.85));
        Fraction snowDriftMult = (Fraction.One
            + topoDrift * (Fraction.Of(0.35) * calmGate + Fraction.Of(0.65) * transportIntensity) * (Fraction.One - Fraction.Of(0.75) * shade))
            .LimitTo(Fraction.Of(0.35), Fraction.Of(1.85));

        LocalWindCharacter character;
        if (shade >= Fraction.Of(0.40))
            character = LocalWindCharacter.Sheltered;
        else if (thermalSlopeSpeedMps.Abs() > Fraction.Max(Fraction.Of(0.75), mechSpeedMps * Fraction.Of(0.65)))
            character = thermalSlopeSpeedMps > Fraction.Zero ? LocalWindCharacter.Anabatic : LocalWindCharacter.Katabatic;
        else if (sxRad <= Fraction.Of(-0.06) || ww >= Fraction.Of(1.15))
            character = LocalWindCharacter.Ridge;
        else if (sxRad >= Fraction.Of(0.08) || ww <= Fraction.Of(0.82))
            character = LocalWindCharacter.Lee;
        else
            character = LocalWindCharacter.Valley;

        return new LocalWindSample(
            windXMps: SpeedMps.Mps(windXMps),
            windZMps: SpeedMps.Mps(windZMps),
            speedMps: SpeedMps.Mps(localSpeedMps),
            windAzimuthRad: localAz,
            shelterIndexSxRad: sxAngle,
            topographicWeightFrac: ww,
            thermalSlopeSpeedMps: SpeedMps.Mps(thermalSlopeSpeedMps),
            snowDriftMultiplierFrac: snowDriftMult,
            character: character);
    }

    private static AngleRad WrapAngle0To2Pi(AngleRad angle)
    {
        Fraction rad = angle.Radians();
        Fraction wrapped = rad - (rad / TwoPiFrac).Floor() * TwoPiFrac;
        return AngleRad.Radians(wrapped >= TwoPiFrac ? Fraction.Zero : wrapped);
    }
}
