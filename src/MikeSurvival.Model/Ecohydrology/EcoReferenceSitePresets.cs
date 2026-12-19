namespace MikeSurvival.Model;

/// <summary>
/// Reference Colorado Front Range site presets shared by verification tools (such as
/// <c>DeadfallCheck</c>) and model tests, kept separate from pure <see cref="EcoClimatePhysics"/>.
/// </summary>
public static class EcoReferenceSitePresets
{
    /// <summary>Reference Front Range cool moist north-facing subalpine site (3,050 m, 18°N).</summary>
    public static EcoSiteCondition NorthSubalpine => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(3050.0), slopeDegrees: Fraction.Of(18.0), aspectNorthCos: Fraction.One,
        horizonSkyOpenFrac: Fraction.Of(0.90), regolithDepthMeters: Meter.Create(1.40), equilSoilSaturationFrac: Fraction.Of(0.58),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.4)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(18.0)));

    /// <summary>Reference Front Range warm dry south-facing montane site (2,650 m, 20°S).</summary>
    public static EcoSiteCondition SouthMontane => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(2650.0), slopeDegrees: Fraction.Of(20.0), aspectNorthCos: -Fraction.One,
        horizonSkyOpenFrac: Fraction.Of(0.98), regolithDepthMeters: Meter.Create(0.75), equilSoilSaturationFrac: Fraction.Of(0.34),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(4.2)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(19.0)));

    /// <summary>Reference Front Range exposed alpine ridge site (3,550 m, shallow regolith, 10.8 m/s wind).</summary>
    public static EcoSiteCondition AlpineRidge => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(3550.0), slopeDegrees: Fraction.Of(8.0), aspectNorthCos: Fraction.Zero,
        horizonSkyOpenFrac: Fraction.One, regolithDepthMeters: Meter.Create(0.08), equilSoilSaturationFrac: Fraction.Of(0.42),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(10.8)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(34.0)));

    /// <summary>Reference Front Range perennial wet riparian stream-bank site (2,750 m, S_sat = 0.88).</summary>
    public static EcoSiteCondition WetRiparianBank => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(2750.0), slopeDegrees: Fraction.Of(3.0), aspectNorthCos: Fraction.Of(0.2),
        horizonSkyOpenFrac: Fraction.Of(0.92), regolithDepthMeters: Meter.Create(1.60), equilSoilSaturationFrac: Fraction.Of(0.88),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.4)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(14.0)));

    /// <summary>Reference Front Range moist aspen bench site (2,880 m, 7°S, S_sat = 0.62).</summary>
    public static EcoSiteCondition MixedAspenBench => EcoSiteCondition.FromSlopeDegrees(
        elevationMeters: Meter.Create(2880.0), slopeDegrees: Fraction.Of(7.0), aspectNorthCos: Fraction.Of(-0.25),
        horizonSkyOpenFrac: Fraction.Of(0.95), regolithDepthMeters: Meter.Create(1.25), equilSoilSaturationFrac: Fraction.Of(0.62),
        meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.0)), gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(16.0)));
}
