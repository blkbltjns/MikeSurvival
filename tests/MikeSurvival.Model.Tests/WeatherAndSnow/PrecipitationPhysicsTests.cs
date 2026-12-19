using System;

namespace MikeSurvival.Model.Tests;

public sealed class PrecipitationPhysicsTests
{
    /// <summary>Verifies hydrometeor terminal fall speed ordering across cold snow (Locatelli &amp; Hobbs 1974),
    /// warm rimed snow (Brandes et al. 2008), and rain (Atlas, Srivastava &amp; Sekhon 1973; Gunn &amp; Kinzer 1949).</summary>
    [Fact]
    public void TerminalFallSpeed_IncreasesFromColdSnowThroughWarmSnowToRain()
    {
        PrecipitationDynamicsSample coldDendrites = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(2.0),
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.85),
            localWindSpeedMps: TestValues.Mps(2.0),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.5));

        PrecipitationDynamicsSample warmRimedSnow = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(2.0),
            airTempC: TempC.C(-0.5),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: TestValues.Mps(2.0),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.5));

        PrecipitationDynamicsSample rain = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(2.0),
            airTempC: TempC.C(10.0),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: TestValues.Mps(2.0),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Zero);

        double coldSpeedMps = coldDendrites.SnowFallSpeedMps.Mps().ToDisplayDouble();
        double warmSpeedMps = warmRimedSnow.SnowFallSpeedMps.Mps().ToDisplayDouble();
        double rainSpeedMps = rain.RainFallSpeedMps.Mps().ToDisplayDouble();

        Assert.InRange(coldSpeedMps, 0.65, 1.05);
        Assert.InRange(warmSpeedMps, 1.35, 2.15);
        Assert.InRange(rainSpeedMps, 3.5, 5.5);
        Assert.True(coldSpeedMps < warmSpeedMps && warmSpeedMps < rainSpeedMps,
            $"Expected cold snow ({coldSpeedMps:F3} m/s) < warm rimed snow ({warmSpeedMps:F3} m/s) < rain ({rainSpeedMps:F3} m/s).");
        Assert.Equal(SpeedMps.Zero, coldDendrites.RainFallSpeedMps);
        Assert.Equal(SpeedMps.Zero, rain.SnowFallSpeedMps);
    }

    /// <summary>Verifies exponential snow size spectrum slope (Gunn &amp; Marshall 1958) and snowfall mass flux closure.</summary>
    [Fact]
    public void SnowSizeSpectrum_FollowsExponentialDistributionSlope_AndCarriesSnowfallMassFlux()
    {
        double[] ratesMmPerHour = { 0.25, 1.0, 2.5, 6.0, 12.0 };
        double prevDiamMeters = 0.0;

        foreach (double rate in ratesMmPerHour)
        {
            PrecipitationDynamicsSample sample = PrecipitationPhysics.Evaluate(
                precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(rate),
                airTempC: TempC.C(-8.0),
                relativeHumidityFrac: Fraction.Of(0.88),
                localWindSpeedMps: TestValues.Mps(1.5),
                turbulenceIntensityFrac: Fraction.Of(0.12),
                groundSnowDepthMeters: Meter.Create(0.4));

            double diamMeters = sample.MedianFlakeDiameterMeters.Meters().ToDisplayDouble();
            double numDensityPerM3 = sample.FlakeNumberDensityPerM3.PerM3().ToDisplayDouble();
            double fallSpeedMps = sample.SnowFallSpeedMps.Mps().ToDisplayDouble();

            Assert.True(diamMeters > prevDiamMeters,
                $"Expected flake diameter to increase with rate={rate} mm/h ({diamMeters:F5} m vs prev {prevDiamMeters:F5} m).");
            prevDiamMeters = diamMeters;

            // Brandes et al. (2007) snow aggregate density: rho_s(D) = 0.178 * D_mm^-0.922 g/cm^3 = 178 * D_mm^-0.922 kg/m^3.
            // Effective monodisperse flake density must carry the exact snowfall mass flux (rate / 3600 kg/(m^2*s)) for every rate.
            double flakeDiamMm = diamMeters * 1000.0;
            double flakeDensityGPerCm3 = 0.178 * Math.Pow(flakeDiamMm, -0.922);
            double flakeMassKg = (Math.PI / 6.0) * (flakeDensityGPerCm3 * 1000.0) * diamMeters * diamMeters * diamMeters;
            double carriedMassFluxKgPerM2Sec = numDensityPerM3 * flakeMassKg * fallSpeedMps;
            double expectedMassFluxKgPerM2Sec = rate / 3600.0;
            Assert.InRange(carriedMassFluxKgPerM2Sec / expectedMassFluxKgPerM2Sec, 0.9999, 1.0001);

            if (rate > 6.0)
            {
                // Flake diameter hits the 18 mm physical upper clamp at 12 mm/h before skipping only the unclamped Gunn-Marshall slope check.
                Assert.Equal(0.018, diamMeters, 6);
                continue;
            }

            // Melted diameter of the reported flake from Brandes et al. (2007): rho_w D_melt^3 = rho_s(D) D^3.
            double meltedDiamMm = flakeDiamMm * Math.Cbrt(flakeDensityGPerCm3);

            // Gunn & Marshall (1958): Lambda = 25.5 R^-0.48 cm^-1, median-volume melted diameter 3.67 / Lambda.
            double gmLambdaPerMm = 2.55 * Math.Pow(rate, -0.48);
            double gmMedianMeltedDiamMm = 3.67 / gmLambdaPerMm;
            // The temperature aggregation multiplier spans 0.68-1.25 on flake diameter, i.e. 0.77-1.17 on melted diameter.
            Assert.InRange(meltedDiamMm / gmMedianMeltedDiamMm, 0.77, 1.17);

            // Liquid water content of the Gunn & Marshall spectrum, N0 = 3.8e3 R^-0.87 m^-3 mm^-1:
            // integral of (pi/6) rho_w D^3 N0 exp(-Lambda D) dD = (pi/6) rho_w N0 * 6 / Lambda^4.
            double gmN0 = 3800.0 * Math.Pow(rate, -0.87);
            double gmLiquidWaterGPerM3 = (Math.PI / 6.0) * gmN0 * 6.0 / Math.Pow(gmLambdaPerMm, 4.0) * 1e-3;
            double gmTotalNumberPerM3 = gmN0 / gmLambdaPerMm;
            double rateGPerM2Sec = rate / 3.6; // 1 mm/h = 1 kg/m^2/h

            // Implied fall speed of the full spectrum is ~1 m/s; the model speed must be of that order.
            double massFluxRatio = fallSpeedMps * gmLiquidWaterGPerM3 / rateGPerM2Sec;
            Assert.InRange(massFluxRatio, 0.6, 1.6);

            // The effective monodisperse count is the total count divided by the median-volume to mean-volume
            // ratio of the exponential spectrum (3.67^3 / 3! = 8.2), so it sits well below N0 / Lambda.
            Assert.InRange(numDensityPerM3 / gmTotalNumberPerM3, 0.05, 0.30);
        }
    }

    /// <summary>Verifies aerodynamic snowflake flutter (Kajikawa 1982, 1992) across cold dendrites, wet snow, and rain.</summary>
    [Fact]
    public void SnowflakeFlutter_IsStrongestInColdDryDendrites_SuppressedInWarmWetSnow_AndZeroForRain()
    {
        PrecipitationDynamicsSample coldDry = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(1.5),
            airTempC: TempC.C(-14.0),
            relativeHumidityFrac: Fraction.Of(0.80),
            localWindSpeedMps: TestValues.Mps(1.0),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.3));

        PrecipitationDynamicsSample warmWet = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(1.5),
            airTempC: TempC.C(0.0),
            relativeHumidityFrac: Fraction.Of(0.95),
            localWindSpeedMps: TestValues.Mps(1.0),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.3));

        PrecipitationDynamicsSample rain = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(5.0),
            airTempC: TempC.C(12.0),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: TestValues.Mps(2.0),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Zero);

        double coldFlutterRatio = coldDry.FlutterSpeedMps.Mps().ToDisplayDouble()
            / coldDry.SnowFallSpeedMps.Mps().ToDisplayDouble();
        double warmFlutterRatio = warmWet.FlutterSpeedMps.Mps().ToDisplayDouble()
            / warmWet.SnowFallSpeedMps.Mps().ToDisplayDouble();

        Assert.InRange(coldFlutterRatio, 0.20, 0.28);
        Assert.InRange(coldDry.FlutterFrequencyHz.Hz().ToDisplayDouble(), 0.6, 1.4);
        Assert.True(coldDry.FlutterSpeedMps > warmWet.FlutterSpeedMps && warmFlutterRatio < coldFlutterRatio);
        Assert.True(coldDry.FlutterFrequencyHz > warmWet.FlutterFrequencyHz);
        Assert.Equal(SpeedMps.Zero, rain.FlutterSpeedMps);
        Assert.Equal(FrequencyHz.Zero, rain.FlutterFrequencyHz);
    }

    /// <summary>Verifies blowing-snow temperature threshold (Li &amp; Pomeroy 1997), bare-ground cutoff, and spindrift height.</summary>
    [Fact]
    public void BlowingSnow_TemperatureThreshold_BareGroundZero_AndHighWindSpindrift()
    {
        PrecipitationDynamicsSample coldCalm = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.Zero,
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.75),
            localWindSpeedMps: TestValues.Mps(4.0),
            turbulenceIntensityFrac: Fraction.Of(0.15),
            groundSnowDepthMeters: Meter.Create(0.6));

        PrecipitationDynamicsSample warmCalm = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.Zero,
            airTempC: TempC.C(-1.0),
            relativeHumidityFrac: Fraction.Of(0.85),
            localWindSpeedMps: TestValues.Mps(4.0),
            turbulenceIntensityFrac: Fraction.Of(0.15),
            groundSnowDepthMeters: Meter.Create(0.6));

        PrecipitationDynamicsSample bareGroundGale = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.Zero,
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.75),
            localWindSpeedMps: TestValues.Mps(14.0),
            turbulenceIntensityFrac: Fraction.Of(0.20),
            groundSnowDepthMeters: Meter.Zero);

        PrecipitationDynamicsSample openGaleBlizzard = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(4.5),
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: TestValues.Mps(14.0),
            turbulenceIntensityFrac: Fraction.Of(0.22),
            groundSnowDepthMeters: Meter.Create(0.6));

        double thresholdColdMps = coldCalm.BlowingSnowThresholdMps.Mps().ToDisplayDouble();
        double thresholdWarmMps = warmCalm.BlowingSnowThresholdMps.Mps().ToDisplayDouble();

        Assert.InRange(thresholdColdMps, 5.9, 6.4);
        Assert.InRange(thresholdWarmMps, 7.4, 7.9);
        Assert.True(thresholdColdMps < thresholdWarmMps,
            $"Expected blowing-snow threshold Ut(-12 C)={thresholdColdMps:F2} < Ut(-1 C)={thresholdWarmMps:F2}.");
        Assert.Equal(PrecipitationPhysics.ComputeBlowingSnowThresholdMps(TempC.C(-12.0)), coldCalm.BlowingSnowThresholdMps);

        Assert.Equal(Fraction.Zero, coldCalm.BlowingSnowIntensityFrac);
        Assert.Equal(Meter.Zero, coldCalm.SpindriftHeightMeters);

        Assert.Equal(Fraction.Zero, bareGroundGale.BlowingSnowIntensityFrac);
        Assert.Equal(Meter.Zero, bareGroundGale.SpindriftHeightMeters);

        Assert.True(openGaleBlizzard.BlowingSnowIntensityFrac > Fraction.Of(0.7));
        Assert.InRange(openGaleBlizzard.SpindriftHeightMeters.Meters().ToDisplayDouble(), 1.8, 4.2);
        Assert.InRange(openGaleBlizzard.TurbulenceRmsSpeedMps.Mps().ToDisplayDouble(), 3.0, 3.2);
    }

    [Fact]
    public void BlowingSnowThreshold_UsesOneLogLawRatioForDryAndWetSnow_WithoutAJumpNearZeroCelsius()
    {
        // Neutral log-law ratio u(2 m) / u(10 m) for z0 = 0.005 m.
        double ratio = Math.Log(2.0 / 0.005) / Math.Log(10.0 / 0.005);
        Assert.InRange(ratio, 0.787, 0.789);

        double dryAtMinus30Mps = PrecipitationPhysics.ComputeBlowingSnowThresholdMps(TempC.C(-30.0)).Mps().ToDisplayDouble();
        double dryAtMinus12Mps = PrecipitationPhysics.ComputeBlowingSnowThresholdMps(TempC.C(-12.0)).Mps().ToDisplayDouble();
        double wetAtPlus3Mps = PrecipitationPhysics.ComputeBlowingSnowThresholdMps(TempC.C(3.0)).Mps().ToDisplayDouble();

        // Li & Pomeroy (1997) 10 m values scaled by the same ratio.
        Assert.InRange(dryAtMinus12Mps, (9.43 - 0.18 * 12.0 + 0.0033 * 144.0) * ratio * 0.999, (9.43 - 0.18 * 12.0 + 0.0033 * 144.0) * ratio * 1.001);
        Assert.InRange(dryAtMinus30Mps, (9.43 - 0.18 * 30.0 + 0.0033 * 900.0) * ratio * 0.999, (9.43 - 0.18 * 30.0 + 0.0033 * 900.0) * ratio * 1.001);
        Assert.InRange(wetAtPlus3Mps, 9.9 * ratio * 0.999, 9.9 * ratio * 1.001);

        // Continuity across the dry-wet blend: a 0.1 C step moves the threshold smoothly without a jump.
        for (double tempC = -4.0; tempC < 1.0; tempC += 0.1)
        {
            double hereMps = PrecipitationPhysics.ComputeBlowingSnowThresholdMps(TempC.C(tempC)).Mps().ToDisplayDouble();
            double nextMps = PrecipitationPhysics.ComputeBlowingSnowThresholdMps(TempC.C(tempC + 0.1)).Mps().ToDisplayDouble();
            Assert.True(Math.Abs(nextMps - hereMps) < 0.15, $"Threshold jump {nextMps - hereMps:F3} m/s at {tempC:F1} C.");
        }
    }

    [Fact]
    public void BareGroundFallingSnowSupply_IsZeroForWarmSleet_AndSmoothAcrossPhaseAndMeltingTransition()
    {
        // Warm sleet (+1.5 C, RH 0.90) over bare rock in gale wind must not generate dry blowing snow or spindrift.
        PrecipitationDynamicsSample warmSleet = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(4.0),
            airTempC: TempC.C(1.5),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: TestValues.Mps(14.0),
            turbulenceIntensityFrac: Fraction.Of(0.20),
            groundSnowDepthMeters: Meter.Zero);

        Assert.True(warmSleet.SnowFrac > Fraction.Of(0.45));
        Assert.Equal(Fraction.Zero, warmSleet.BlowingSnowIntensityFrac);
        Assert.Equal(Meter.Zero, warmSleet.SpindriftHeightMeters);

        // Sweep across both the melting ramp (-1.0..+0.5 C) and the snowFrac = 0.50 transition (~1.58 C at RH 0.90):
        // blowing-snow intensity decreases monotonically and visibility changes smoothly without any step jump.
        double prevBlowingFrac = 1.0;
        double prevVisMeters = 0.0;
        bool crossedHalfSnowFrac = false;
        double prevSnowFrac = 1.0;

        for (double tempC = -2.0; tempC <= 2.501; tempC += 0.05)
        {
            PrecipitationDynamicsSample sample = PrecipitationPhysics.Evaluate(
                precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(4.0),
                airTempC: TempC.C(tempC),
                relativeHumidityFrac: Fraction.Of(0.90),
                localWindSpeedMps: TestValues.Mps(14.0),
                turbulenceIntensityFrac: Fraction.Of(0.20),
                groundSnowDepthMeters: Meter.Zero);

            double blowingFrac = sample.BlowingSnowIntensityFrac.ToDisplayDouble();
            double visMeters = sample.VisibilityMeters.Meters().ToDisplayDouble();
            double snowFrac = sample.SnowFrac.ToDisplayDouble();

            if (prevSnowFrac > 0.5 && snowFrac <= 0.5)
                crossedHalfSnowFrac = true;

            if (tempC > -2.0)
            {
                Assert.True(blowingFrac <= prevBlowingFrac + 1e-9,
                    $"Blowing snow jumped up from {prevBlowingFrac:F4} to {blowingFrac:F4} at {tempC:F2} C.");
                Assert.True(Math.Abs(blowingFrac - prevBlowingFrac) < 0.12,
                    $"Blowing snow discontinuity {blowingFrac - prevBlowingFrac:F4} across 0.05 C step at {tempC:F2} C.");
                Assert.True(visMeters / Math.Max(prevVisMeters, 1.0) < 1.35,
                    $"Visibility jumped from {prevVisMeters:F1} m to {visMeters:F1} m across 0.05 C step at {tempC:F2} C.");
            }

            prevBlowingFrac = blowingFrac;
            prevVisMeters = visMeters;
            prevSnowFrac = snowFrac;
        }

        Assert.True(crossedHalfSnowFrac, "Sweep should cross snowFrac = 0.50.");
    }

    /// <summary>Verifies meteorological visibility and total extinction satisfy Koschmieder's (1924) optical range law.</summary>
    [Fact]
    public void VisibilityAndExtinction_SatisfyOpticalRangeLaw_InClearSnowRainAndBlizzard()
    {
        (PrecipitationDynamicsSample Sample, Fraction RhFrac, TempC AirTempC)[] conditions =
        {
            (PrecipitationPhysics.Evaluate(
                PrecipRateMmPerHour.Zero, TempC.C(5.0), Fraction.Of(0.45),
                TestValues.Mps(1.5), Fraction.Of(0.12), Meter.Zero),
                Fraction.Of(0.45), TempC.C(5.0)),
            (PrecipitationPhysics.Evaluate(
                PrecipRateMmPerHour.MmPerHour(2.5), TempC.C(-8.0), Fraction.Of(0.90),
                TestValues.Mps(3.0), Fraction.Of(0.12), Meter.Create(0.5)),
                Fraction.Of(0.90), TempC.C(-8.0)),
            (PrecipitationPhysics.Evaluate(
                PrecipRateMmPerHour.MmPerHour(4.5), TempC.C(-12.0), Fraction.Of(0.92),
                TestValues.Mps(11.5), Fraction.Of(0.20), Meter.Create(0.6)),
                Fraction.Of(0.92), TempC.C(-12.0)),
            (PrecipitationPhysics.Evaluate(
                PrecipRateMmPerHour.MmPerHour(20.0), TempC.C(14.0), Fraction.Of(0.92),
                TestValues.Mps(8.0), Fraction.Of(0.15), Meter.Zero),
                Fraction.Of(0.92), TempC.C(14.0)),
            (PrecipitationPhysics.Evaluate(
                PrecipRateMmPerHour.Zero, TempC.C(-8.0), Fraction.Of(0.45),
                TestValues.Mps(18.0), Fraction.Of(0.12), Meter.Create(0.5)),
                Fraction.Of(0.45), TempC.C(-8.0)),
        };

        // Koschmieder (1924) visual-range identity V * sigma = 3.912 and additive extinction across all 5 conditions.
        foreach ((PrecipitationDynamicsSample sample, Fraction rhFrac, TempC airTempC) in conditions)
        {
            double visMeters = sample.VisibilityMeters.Meters().ToDisplayDouble();
            double totalExtPerMeter = sample.ExtinctionCoeffPerMeter.PerMeter().ToDisplayDouble();
            Assert.InRange(visMeters * totalExtPerMeter, 3.902, 3.922);

            double backgroundExtPerMeter = PrecipitationPhysics
                .ComputeClearAirExtinctionPerMeter(rhFrac, airTempC)
                .PerMeter().ToDisplayDouble();
            double expectedTotalPerMeter = backgroundExtPerMeter
                + sample.FallingExtinctionPerMeter.PerMeter().ToDisplayDouble()
                + sample.BlowingExtinctionPerMeter.PerMeter().ToDisplayDouble();
            Assert.Equal(expectedTotalPerMeter, totalExtPerMeter, 9);
        }

        PrecipitationDynamicsSample clearCalm = conditions[0].Sample;
        PrecipitationDynamicsSample moderateSnow = conditions[1].Sample;
        PrecipitationDynamicsSample heavyBlizzard = conditions[2].Sample;
        PrecipitationDynamicsSample heavyRain = conditions[3].Sample;
        PrecipitationDynamicsSample drifting = conditions[4].Sample;

        Assert.True(drifting.BlowingExtinctionPerMeter > ExtinctionPerMeter.Zero);
        Assert.Equal(ExtinctionPerMeter.Zero, drifting.FallingExtinctionPerMeter);
        Assert.True(drifting.VisibilityMeters < Meter.Create(500.0));
        Assert.True(moderateSnow.FallingExtinctionPerMeter > ExtinctionPerMeter.Zero);
        Assert.True(heavyRain.FallingExtinctionPerMeter > ExtinctionPerMeter.Zero);
        Assert.True(heavyRain.VisibilityMeters < clearCalm.VisibilityMeters);
        Assert.InRange(heavyRain.VisibilityMeters.Meters().ToDisplayDouble(), 500.0, 4000.0);
        Assert.True(clearCalm.VisibilityMeters > Meter.Create(10000.0));
        Assert.InRange(heavyBlizzard.VisibilityMeters.Meters().ToDisplayDouble(), 40.0, 250.0);
        Assert.True(heavyBlizzard.VisibilityMeters < moderateSnow.VisibilityMeters);
        Assert.True(moderateSnow.VisibilityMeters < clearCalm.VisibilityMeters);

        // Rasmussen et al. (1999): V = 1100 R^-0.75 m for 2.5 mm/h snow, 0.85-1.30 habit factor [D].
        Assert.InRange(moderateSnow.VisibilityMeters.Meters().ToDisplayDouble(), 450.0, 600.0);

        // Wiscombe & Warren (1980) g ~ 0.89 is the single-grain value; the model uses [D] flake-field lobes.
        Assert.InRange(moderateSnow.ForwardScatterAsymmetry.ToDisplayDouble(), 0.65, 0.75);
        Assert.InRange(heavyRain.ForwardScatterAsymmetry.ToDisplayDouble(), 0.80, 0.84);
    }

    private static double ContrastRemaining(PrecipitationDynamicsSample sample, double distanceMeters)
        => (-(sample.ExtinctionCoeffPerMeter.PerMeter() * Fraction.Of(distanceMeters))).Exp().ToDisplayDouble();

    private static PrecipitationDynamicsSample EvaluateWeatherState(
        RockiesWeatherModel weather, RockiesWeatherOverride weatherOverride, Meter elevAslMeters)
    {
        RockiesWeatherSample sample = weather.SampleAt(
            Meter.Zero, Meter.Zero, elevAslMeters, WorldTimeSeconds.Zero, weatherOverride);
        return PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: sample.PrecipRateMmPerHour,
            airTempC: sample.AirTempC,
            relativeHumidityFrac: sample.RelativeHumidityFrac,
            localWindSpeedMps: sample.WindSpeedMps,
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.5),
            graupelFrac: sample.GraupelFrac,
            stationPressureKpa: sample.StationPressureKpa);
    }

    [Fact]
    public void ClearAirOptics_RealWeatherStatesAt3000m_KeepDistantHorizonClearAndExtinctionMonotonic()
    {
        var weather = new RockiesWeatherModel(
            seed: 20260412,
            startDayOfYear: Fraction.Of(200.0),
            startHourOfDay: HourOfDay.Hours(13.0));
        Meter elevAslMeters = Meter.Create(3000.0);

        PrecipitationDynamicsSample clear = EvaluateWeatherState(weather, RockiesWeatherOverride.ClearWarm, elevAslMeters);
        PrecipitationDynamicsSample monsoon = EvaluateWeatherState(weather, RockiesWeatherOverride.SummerMonsoonStorm, elevAslMeters);
        PrecipitationDynamicsSample snowstorm = EvaluateWeatherState(weather, RockiesWeatherOverride.WinterSnowstorm, elevAslMeters);
        PrecipitationDynamicsSample blizzard = EvaluateWeatherState(weather, RockiesWeatherOverride.AlpineBlizzard, elevAslMeters);

        // Colorado clear-day visibility is 100+ km and terrain 20 km away keeps well over half of its contrast.
        Assert.True(clear.VisibilityMeters >= Meter.Create(100000.0), $"clear visibility {clear.VisibilityMeters}");
        Assert.True(ContrastRemaining(clear, 20000.0) >= 0.50, $"clear contrast at 20 km {ContrastRemaining(clear, 20000.0):F3}");

        // Precipitation and blowing snow only ever add extinction on top of clear air.
        Assert.True(monsoon.ExtinctionCoeffPerMeter > clear.ExtinctionCoeffPerMeter * Fraction.Of(10.0));
        Assert.True(monsoon.VisibilityMeters < clear.VisibilityMeters);
        Assert.True(snowstorm.ExtinctionCoeffPerMeter > clear.ExtinctionCoeffPerMeter * Fraction.Of(10.0));
        Assert.True(blizzard.ExtinctionCoeffPerMeter > snowstorm.ExtinctionCoeffPerMeter);
        Assert.True(ContrastRemaining(snowstorm, 2000.0) < ContrastRemaining(clear, 2000.0));

        // Clear-air extinction rises with relative humidity (hygroscopic growth) and with pressure (Rayleigh + aerosol),
        // so air above 3,000 m is thinner and cleaner.
        TempC cool = TempC.C(0.0);
        ExtinctionPerMeter dry = PrecipitationPhysics.ComputeClearAirExtinctionPerMeter(Fraction.Of(0.20), cool, elevationAslMeters: elevAslMeters);
        ExtinctionPerMeter humid = PrecipitationPhysics.ComputeClearAirExtinctionPerMeter(Fraction.Of(0.90), cool, elevationAslMeters: elevAslMeters);
        ExtinctionPerMeter saturated = PrecipitationPhysics.ComputeClearAirExtinctionPerMeter(Fraction.One, cool, elevationAslMeters: elevAslMeters);
        Assert.True(dry < humid);
        Assert.True(humid < saturated);
        Assert.True(saturated < dry * Fraction.Of(6.0), "hygroscopic growth must stay physically bounded");

        ExtinctionPerMeter at4300 = PrecipitationPhysics.ComputeClearAirExtinctionPerMeter(Fraction.Of(0.40), cool, elevationAslMeters: Meter.Create(4300.0));
        ExtinctionPerMeter at3000 = PrecipitationPhysics.ComputeClearAirExtinctionPerMeter(Fraction.Of(0.40), cool, elevationAslMeters: elevAslMeters);
        ExtinctionPerMeter at1600 = PrecipitationPhysics.ComputeClearAirExtinctionPerMeter(Fraction.Of(0.40), cool, elevationAslMeters: Meter.Create(1600.0));
        Assert.True(at4300 < at3000);
        Assert.True(at3000 < at1600);

        // Rain extinction rises monotonically with rate on top of the clear-air floor.
        double previousPerMeter = clear.ExtinctionCoeffPerMeter.PerMeter().ToDisplayDouble();
        foreach (double rate in new[] { 1.0, 5.0, 20.0, 60.0 })
        {
            PrecipitationDynamicsSample rain = PrecipitationPhysics.Evaluate(
                PrecipRateMmPerHour.MmPerHour(rate), TempC.C(14.0), Fraction.Of(0.85), TestValues.Mps(3.0),
                Fraction.Of(0.12), Meter.Zero, stationPressureKpa: PressureKpa.Kpa(70.0));
            double extinctionPerMeter = rain.ExtinctionCoeffPerMeter.PerMeter().ToDisplayDouble();
            Assert.True(extinctionPerMeter > previousPerMeter,
                $"rain {rate} mm/h extinction {extinctionPerMeter} must exceed {previousPerMeter}");
            previousPerMeter = extinctionPerMeter;
        }
    }
}
