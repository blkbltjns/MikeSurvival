using System;

namespace MikeSurvival.Model;

public static partial class StageBPhysicsConstants
{
    // [D] Field analogues and uncertainties are described in stage-b-materials.md.
    public static readonly Meter InitialMobileDepthMeters = Meter.Create(0.39);
    public static readonly Meter InitialGrainDiameterMeters = Meter.Create(0.014);
    public static readonly Meter SubstrateGrainDiameterMeters = Meter.Create(0.024);
    public static readonly Meter SoilProdDepthScaleHStarMeters = Meter.Create(0.50);
    public static readonly Fraction RockToSoilDensityRatioFrac = Fraction.Of(1.35);
    public static readonly Fraction GraniticBaseCdfFrac = Fraction.Of(0.24);
    public static readonly Fraction GraniticFractureCdfBoostFrac = Fraction.Of(0.14);
    public static Meter BareProductionPerStepMeters =>
        Meter.Create(0.065) * (WeatheringStepYears / WorldYears.Years(Fraction.Of(1000)));
    public static Meter WallRetreatPerStepMeters =>
        Meter.Create(1.9) * (WeatheringStepYears / WorldYears.Years(Fraction.Of(1000)));

    // Roering et al. (1999), Oregon Coast Range fit transferred to this scenario [D].
    public static readonly DiffusivityM2PerYear BaseHillslopeDiffusivityM2PerYr =
        DiffusivityM2PerYear.M2PerYear(Fraction.Of(0.0032));
    public static readonly Fraction HillsideCriticalSlopeScSqFrac = Fraction.Of(1.25 * 1.25);
    public static readonly Fraction HillsideReposeSlopeTanFrac = Fraction.Of(Math.Tan(33.0 * Math.PI / 180.0));
}
