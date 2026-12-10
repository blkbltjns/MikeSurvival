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
    /// <summary>Compass azimuth in radians [0, 2pi) toward which local wind blows (0 = North -Z, pi/2 = East +X).</summary>
    public float WindAzimuthRad { get; }
    /// <summary>Winstral, Elder &amp; Davis (2002) upwind shelter index Sx in radians (&lt; 0 exposed ridge, &gt; 0 sheltered lee).</summary>
    public float ShelterIndexSxRad { get; }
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
        float windAzimuthRad,
        float shelterIndexSxRad,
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
    private const double GradientStepMeters = 5.0;
    private const double CurvatureScaleEtaMeters = 120.0;
    private const double SxRayOffsetRad = 15.0 * Math.PI / 180.0;
    private static readonly double[] SxDistancesMeters = { 25.0, 60.0, 110.0, 160.0 };
    private static readonly double[] SxRayOffsetsRad = { -SxRayOffsetRad, 0.0, SxRayOffsetRad };
    private static readonly string[] CompassLabels16 =
    {
        "N", "NNE", "NE", "ENE",
        "E", "ESE", "SE", "SSE",
        "S", "SSW", "SW", "WSW",
        "W", "WNW", "NW", "NNW",
    };

    /// <summary>Samples local topographic, thermal, and canopy-attenuated wind on a <see cref="TerrainField"/>.</summary>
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
            (xM, zM) => terrain.ElevationAt(Meter.Create(xM), Meter.Create(zM)).Meters().ToDisplayDouble(),
            localElevM => terrain.Geology.SampleEffectiveAslMeters(Meter.Create(localElevM)).Meters().ToDisplayDouble(),
            weather,
            SpeedMps.Zero,
            Fraction.Zero,
            Fraction.Zero,
            xMeters.Meters().ToDisplayDouble(),
            zMeters.Meters().ToDisplayDouble(),
            canopyShadeFrac);
    }

    /// <summary>
    /// Samples local topographic and canopy-attenuated wind on a <see cref="TerrainField"/>
    /// for a prescribed synoptic wind speed and direction without diurnal thermal slope bias.
    /// </summary>
    public static LocalWindSample SampleAtSynoptic(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        SpeedMps synopticSpeedMps,
        Fraction synopticDirXFrac,
        Fraction synopticDirZFrac,
        Fraction canopyShadeFrac)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        return SampleCore(
            (xM, zM) => terrain.ElevationAt(Meter.Create(xM), Meter.Create(zM)).Meters().ToDisplayDouble(),
            localElevM => terrain.Geology.SampleEffectiveAslMeters(Meter.Create(localElevM)).Meters().ToDisplayDouble(),
            null,
            synopticSpeedMps,
            synopticDirXFrac,
            synopticDirZFrac,
            xMeters.Meters().ToDisplayDouble(),
            zMeters.Meters().ToDisplayDouble(),
            canopyShadeFrac);
    }

    /// <summary>Samples local topographic, thermal, and canopy-attenuated wind on an arbitrary elevation field.</summary>
    public static LocalWindSample SampleAt(
        Func<Meter, Meter, Meter> sampleElevationMeters,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Fraction canopyShadeFrac)
    {
        if (sampleElevationMeters is null) throw new ArgumentNullException(nameof(sampleElevationMeters));
        if (weather is null) throw new ArgumentNullException(nameof(weather));

        return SampleCore(
            (xM, zM) => sampleElevationMeters(Meter.Create(xM), Meter.Create(zM)).Meters().ToDisplayDouble(),
            localElevM => RockiesGeologyField.MapLocalOrAslElevationMeters(Meter.Create(localElevM)).Meters().ToDisplayDouble(),
            weather,
            SpeedMps.Zero,
            Fraction.Zero,
            Fraction.Zero,
            xMeters.Meters().ToDisplayDouble(),
            zMeters.Meters().ToDisplayDouble(),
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
        Fraction deg = fromRad * Fraction.Of(180.0 / Math.PI);
        if (deg < Fraction.Zero)
            deg = deg + Fraction.Of(360.0);
        int idx = (int)(deg / Fraction.Of(22.5)).RoundToLong() & 15;
        return CompassLabels16[idx];
    }

    private static LocalWindSample SampleCore(
        Func<double, double, double> sampleElevM,
        Func<double, double> toElevAslM,
        RockiesWeatherModel? weather,
        SpeedMps overrideSynSpeed,
        Fraction overrideSynDirXFrac,
        Fraction overrideSynDirZFrac,
        double xM,
        double zM,
        Fraction rawCanopyShadeFrac)
    {
        double zCenter = sampleElevM(xM, zM);
        double elevAslM = toElevAslM(zCenter);
        Meter elevAsl = Meter.Create(elevAslM);

        // 1. Local gradient and surface normal (+X East, +Y Up, +Z South).
        double hx1 = sampleElevM(xM + GradientStepMeters, zM);
        double hx0 = sampleElevM(xM - GradientStepMeters, zM);
        double hz1 = sampleElevM(xM, zM + GradientStepMeters);
        double hz0 = sampleElevM(xM, zM - GradientStepMeters);
        double invTwoStep = 1.0 / (2.0 * GradientStepMeters);
        double dhdx = (hx1 - hx0) * invTwoStep;
        double dhdz = (hz1 - hz0) * invTwoStep;
        double slopeMag = Math.Sqrt(dhdx * dhdx + dhdz * dhdz);
        double beta = Math.Atan(slopeMag);

        double invNorm = 1.0 / Math.Sqrt(dhdx * dhdx + 1.0 + dhdz * dhdz);
        float nx = (float)(-dhdx * invNorm);
        float ny = (float)invNorm;
        float nz = (float)(-dhdz * invNorm);

        // Spatially resolved synoptic + frontal + convective radial outflow gust-front wind vector
        // scaled to true 1:1 Front Range ASL elevation (2,600-4,400+ m).
        SpeedMps synSpeedUnit;
        Fraction synDirXUnit;
        Fraction synDirZUnit;
        if (weather is not null)
        {
            weather.SampleSynopticWindVectorAt(
                Meter.Create(xM), Meter.Create(zM), elevAsl,
                out synSpeedUnit, out synDirXUnit, out synDirZUnit);
        }
        else
        {
            Fraction elevScale = RockiesWeatherModel.ComputeAltitudeWindScale(elevAsl);
            synSpeedUnit = SpeedMps.Mps(Fraction.Max(Fraction.Zero, overrideSynSpeed.Mps()) * elevScale);
            synDirXUnit = overrideSynDirXFrac;
            synDirZUnit = overrideSynDirZFrac;
        }

        double synSpeedMps = Math.Max(0.0, synSpeedUnit.Mps().ToDisplayDouble());
        double synDirX = synDirXUnit.ToDisplayDouble();
        double synDirZ = synDirZUnit.ToDisplayDouble();
        double synDirLen = Math.Sqrt(synDirX * synDirX + synDirZ * synDirZ);
        if (synDirLen > 1e-6)
        {
            synDirX /= synDirLen;
            synDirZ /= synDirLen;
        }
        else
        {
            synDirX = 1.0;
            synDirZ = 0.0;
        }
        double theta = Math.Atan2(synDirX, -synDirZ);

        // 2. Liston & Elder (2006) MicroMet 8-direction curvature Omega_c (Eq. 14).
        double eta = CurvatureScaleEtaMeters;
        double diag = CurvatureScaleEtaMeters * 0.7071067811865476;
        double zN = sampleElevM(xM, zM - eta);
        double zS = sampleElevM(xM, zM + eta);
        double zE = sampleElevM(xM + eta, zM);
        double zW = sampleElevM(xM - eta, zM);
        double zNE = sampleElevM(xM + diag, zM - diag);
        double zNW = sampleElevM(xM - diag, zM - diag);
        double zSE = sampleElevM(xM + diag, zM + diag);
        double zSW = sampleElevM(xM - diag, zM + diag);

        double rawCurv = 0.25 * (
            (zCenter - 0.5 * (zW + zE)) / (2.0 * eta) +
            (zCenter - 0.5 * (zS + zN)) / (2.0 * eta) +
            (zCenter - 0.5 * (zSW + zNE)) / (2.0 * eta) +
            (zCenter - 0.5 * (zNW + zSE)) / (2.0 * eta));
        double omegaC = Math.Clamp(rawCurv * 2.0, -0.5, 0.5);

        // 3. Windward slope Omega_s (MicroMet Eq. 15), topographic weight Ww, and Ryan (1977) deflection.
        double omegaS = 0.0;
        double thetaDeflect = 0.0;
        double upSlopeX = 0.0;
        double upSlopeZ = 0.0;
        if (slopeMag > 1e-5)
        {
            upSlopeX = dhdx / slopeMag;
            upSlopeZ = dhdz / slopeMag;
            double xi = Math.Atan2(dhdx, -dhdz);
            omegaS = Math.Clamp(beta * Math.Cos(theta - xi), -0.5, 0.5);
            thetaDeflect = -0.5 * omegaS * Math.Sin(2.0 * (xi - theta));
        }

        double ww = Math.Clamp(1.0 + 0.58 * omegaS + 0.42 * omegaC, 0.35, 1.85);
        double thetaTerrain = theta + thetaDeflect;
        double mechDirX = Math.Sin(thetaTerrain);
        double mechDirZ = -Math.Cos(thetaTerrain);

        // 4. Winstral, Elder & Davis (2002) 3-ray upwind shelter index Sx (d_max = 160 m).
        double upAz = theta + Math.PI;
        double sxSum = 0.0;
        for (int r = 0; r < SxRayOffsetsRad.Length; r++)
        {
            double rayAz = upAz + SxRayOffsetsRad[r];
            double rayX = Math.Sin(rayAz);
            double rayZ = -Math.Cos(rayAz);
            double rayMaxAngle = -Math.PI * 0.5;
            for (int i = 0; i < SxDistancesMeters.Length; i++)
            {
                double d = SxDistancesMeters[i];
                double zUp = sampleElevM(xM + rayX * d, zM + rayZ * d);
                double angle = Math.Atan((zUp - zCenter) / d);
                if (angle > rayMaxAngle)
                    rayMaxAngle = angle;
            }
            sxSum += rayMaxAngle;
        }
        double sxRad = sxSum / SxRayOffsetsRad.Length;

        double sxFactor = sxRad > 0.0
            ? 1.0 / (1.0 + 2.6 * sxRad)
            : 1.0 + Math.Min(0.35, -1.2 * sxRad);
        double mechSpeedMps = synSpeedMps * ww * sxFactor;

        // 5. Whiteman (2000) diurnal anabatic / katabatic slope winds (active when weather is sampled).
        double thermalSlopeSpeedMps = 0.0;
        if (weather is not null)
        {
            double iSlopeWPerM2 = weather.SampleSlopeSolarWPerM2(nx, ny, nz, elevAsl).ToDisplayDouble();
            double cloud = Math.Clamp(weather.CloudCoverFrac.ToDisplayDouble(), 0.0, 1.0);
            double thermalDamp = (1.0 - 0.75 * cloud) / (1.0 + Math.Pow(synSpeedMps / 6.5, 2.0));
            double slopeFactor = SmoothStep(0.04, 0.30, slopeMag);

            double anaSpeedMps = 0.0;
            if (iSlopeWPerM2 > 120.0 && slopeFactor > 0.0)
            {
                double heatGate = SmoothStep(120.0, 220.0, iSlopeWPerM2);
                double heatScale = SmoothStep(180.0, 650.0, iSlopeWPerM2);
                anaSpeedMps = heatGate * (1.0 + 2.5 * heatScale) * slopeFactor * thermalDamp;
            }

            double kataSpeedMps = 0.0;
            if (iSlopeWPerM2 < 20.0 && slopeFactor > 0.0)
            {
                double coolGate = 1.0 - SmoothStep(5.0, 20.0, iSlopeWPerM2);
                double channelBoost = 1.0 + 0.55 * Math.Max(0.0, -omegaC) / 0.5;
                kataSpeedMps = coolGate * (1.5 + 1.4 * slopeFactor) * channelBoost * thermalDamp;
            }

            thermalSlopeSpeedMps = anaSpeedMps - kataSpeedMps;
        }

        double windXMps = mechSpeedMps * mechDirX + thermalSlopeSpeedMps * upSlopeX;
        double windZMps = mechSpeedMps * mechDirZ + thermalSlopeSpeedMps * upSlopeZ;

        // 6. SnowModel / Cionco (1978) conifer canopy attenuation.
        double shade = rawCanopyShadeFrac.Limit01().ToDisplayDouble();
        double laiEff = 3.5 * shade;
        double canopyFactor = Math.Exp(-0.9 * laiEff * (1.0 - 0.6));
        windXMps *= canopyFactor;
        windZMps *= canopyFactor;

        double localSpeedMps = Math.Sqrt(windXMps * windXMps + windZMps * windZMps);
        double localAzRad = localSpeedMps > 1e-5
            ? WrapAngle0To2Pi(Math.Atan2(windXMps, -windZMps))
            : (weather is not null ? weather.SynopticWindAzimuthRad : WrapAngle0To2Pi(theta));

        // 7. SnowTran-3D (Liston & Sturm 1998) + Winstral Sx snowdrift multiplier.
        // Scale sub-threshold gust baseline to zero when local wind is calm (<= 0.1 m/s) so zero wind produces 1.0.
        double airTempC = weather is not null ? weather.SampleAirTempC(elevAsl).Celsius().ToDisplayDouble() : -5.0;
        // Same Li & Pomeroy (1997) temperature-dependent threshold that drives blowing-snow visibility.
        double transportThreshMps = PrecipitationPhysics.ComputeSaltationThresholdMps(TempC.C(airTempC)).Mps().ToDisplayDouble();
        double transportIntensity = SmoothStep(transportThreshMps * 0.70, transportThreshMps * 1.65, localSpeedMps);
        double calmGate = SmoothStep(0.10, 2.0, localSpeedMps);
        double topoDrift = sxRad < 0.0
            ? Math.Clamp(sxRad * 2.2 - Math.Max(0.0, omegaC) * 0.45, -0.65, 0.0)
            : Math.Clamp(sxRad * 2.4 + Math.Max(0.0, -omegaC) * 0.45, 0.0, 0.85);
        double snowDriftMult = Math.Clamp(
            1.0 + topoDrift * (0.35 * calmGate + 0.65 * transportIntensity) * (1.0 - 0.75 * shade),
            0.35,
            1.85);

        LocalWindCharacter character;
        if (shade >= 0.40)
            character = LocalWindCharacter.Sheltered;
        else if (Math.Abs(thermalSlopeSpeedMps) > Math.Max(0.75, mechSpeedMps * 0.65))
            character = thermalSlopeSpeedMps > 0.0 ? LocalWindCharacter.Anabatic : LocalWindCharacter.Katabatic;
        else if (sxRad <= -0.06 || ww >= 1.15)
            character = LocalWindCharacter.Ridge;
        else if (sxRad >= 0.08 || ww <= 0.82)
            character = LocalWindCharacter.Lee;
        else
            character = LocalWindCharacter.Valley;

        return new LocalWindSample(
            windXMps: SpeedMps.Mps(Fraction.Of(windXMps)),
            windZMps: SpeedMps.Mps(Fraction.Of(windZMps)),
            speedMps: SpeedMps.Mps(Fraction.Of(localSpeedMps)),
            windAzimuthRad: (float)localAzRad,
            shelterIndexSxRad: (float)sxRad,
            topographicWeightFrac: Fraction.Of(ww),
            thermalSlopeSpeedMps: SpeedMps.Mps(Fraction.Of(thermalSlopeSpeedMps)),
            snowDriftMultiplierFrac: Fraction.Of(snowDriftMult),
            character: character);
    }

    private static double SmoothStep(double e0, double e1, double x)
    {
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }

    private static double WrapAngle0To2Pi(double rad)
    {
        double r = rad % (Math.PI * 2.0);
        return r < 0.0 ? r + Math.PI * 2.0 : r;
    }
}
