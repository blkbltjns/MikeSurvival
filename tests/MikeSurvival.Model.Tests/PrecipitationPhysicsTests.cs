using System;

namespace MikeSurvival.Model.Tests;

public sealed class PrecipitationPhysicsTests
{
    [Fact]
    public void TerminalFallSpeed_FollowsLocatelliHobbsAndAtlasGunnKinzer_ColdBelowWarmBelowRain()
    {
        PrecipitationDynamicsSample coldDendrites = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(2.0),
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.85),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.0)),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.5),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample warmRimedSnow = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(2.0),
            airTempC: TempC.C(-0.5),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.0)),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.5),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample rain = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(2.0),
            airTempC: TempC.C(10.0),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.0)),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Zero,
            canopyShelterFrac: Fraction.Zero);

        double vCold = coldDendrites.SnowFallSpeedMps.Mps().ToDisplayDouble();
        double vWarm = warmRimedSnow.SnowFallSpeedMps.Mps().ToDisplayDouble();
        double vRain = rain.RainFallSpeedMps.Mps().ToDisplayDouble();

        Assert.InRange(vCold, 0.65, 1.05);
        Assert.InRange(vWarm, 1.35, 2.15);
        Assert.InRange(vRain, 3.5, 5.5);
        Assert.True(vCold < vWarm && vWarm < vRain,
            $"Expected cold snow ({vCold:F3} m/s) < warm rimed snow ({vWarm:F3} m/s) < rain ({vRain:F3} m/s).");
        Assert.Equal(SpeedMps.Zero, coldDendrites.RainFallSpeedMps);
        Assert.Equal(SpeedMps.Zero, rain.SnowFallSpeedMps);
    }

    [Fact]
    public void SnowSizeSpectrum_FollowsGunnMarshallSlope_AndCarriesTheSnowfallMassFlux()
    {
        double[] ratesMmPerHour = { 0.25, 1.0, 2.5, 6.0, 12.0 };
        double prevDiam = 0.0;

        foreach (double rate in ratesMmPerHour)
        {
            PrecipitationDynamicsSample sample = PrecipitationPhysics.Evaluate(
                precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(rate),
                airTempC: TempC.C(-8.0),
                relativeHumidityFrac: Fraction.Of(0.88),
                localWindSpeedMps: SpeedMps.Mps(Fraction.Of(1.5)),
                turbulenceIntensityFrac: Fraction.Of(0.12),
                groundSnowDepthMeters: Meter.Create(0.4),
                canopyShelterFrac: Fraction.Zero);

            double diamM = sample.MedianFlakeDiameterMeters.Meters().ToDisplayDouble();
            double numDensity = sample.FlakeNumberDensityPerM3.PerM3().ToDisplayDouble();
            double vFall = sample.SnowFallSpeedMps.Mps().ToDisplayDouble();

            Assert.True(diamM > prevDiam,
                $"Expected flake diameter to increase with rate={rate} mm/h ({diamM:F5} m vs prev {prevDiam:F5} m).");
            prevDiam = diamM;

            if (rate > 6.0)
                continue; // flake diameter is clamped at 18 mm above this rate

            // Melted diameter of the reported flake from the Brandes et al. (2007) density law,
            // rho_s(D) = 0.178 D_mm^-0.922 g/cm3: rho_w D_melt^3 = rho_s(D) D^3.
            double flakeDiamMm = diamM * 1000.0;
            double flakeDensityGPerCm3 = 0.178 * Math.Pow(flakeDiamMm, -0.922);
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
            double rateGPerM2Sec = rate / 3.6; // 1 mm/h = 1 kg/m2/h

            // Implied fall speed of the full spectrum is ~1 m/s; the model speed must be of that order.
            double massFluxRatio = vFall * gmLiquidWaterGPerM3 / rateGPerM2Sec;
            Assert.InRange(massFluxRatio, 0.6, 1.6);

            // The effective monodisperse count is the total count divided by the median-volume to mean-volume
            // ratio of the exponential spectrum (3.67^3 / 3! = 8.2), so it sits well below N0 / Lambda.
            Assert.InRange(numDensity / gmTotalNumberPerM3, 0.05, 0.30);
        }
    }

    [Fact]
    public void KajikawaFlutter_IsStrongestInColdDryDendrites_SuppressedInWarmWetSnow_AndZeroForRain()
    {
        PrecipitationDynamicsSample coldDry = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(1.5),
            airTempC: TempC.C(-14.0),
            relativeHumidityFrac: Fraction.Of(0.80),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(1.0)),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.3),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample warmWet = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(1.5),
            airTempC: TempC.C(0.0),
            relativeHumidityFrac: Fraction.Of(0.95),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(1.0)),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.3),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample rain = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(5.0),
            airTempC: TempC.C(12.0),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(2.0)),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Zero,
            canopyShelterFrac: Fraction.Zero);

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

    [Fact]
    public void LiPomeroyBlowingSnow_TemperatureThreshold_BareGroundZero_AndHighWindSpindrift()
    {
        PrecipitationDynamicsSample coldCalm = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.Zero,
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.75),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(4.0)),
            turbulenceIntensityFrac: Fraction.Of(0.15),
            groundSnowDepthMeters: Meter.Create(0.6),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample warmCalm = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.Zero,
            airTempC: TempC.C(-1.0),
            relativeHumidityFrac: Fraction.Of(0.85),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(4.0)),
            turbulenceIntensityFrac: Fraction.Of(0.15),
            groundSnowDepthMeters: Meter.Create(0.6),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample bareGroundGale = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.Zero,
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.75),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(14.0)),
            turbulenceIntensityFrac: Fraction.Of(0.20),
            groundSnowDepthMeters: Meter.Zero,
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample openGaleBlizzard = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(4.5),
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(14.0)),
            turbulenceIntensityFrac: Fraction.Of(0.22),
            groundSnowDepthMeters: Meter.Create(0.6),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample shelteredGaleBlizzard = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(4.5),
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(14.0)),
            turbulenceIntensityFrac: Fraction.Of(0.22),
            groundSnowDepthMeters: Meter.Create(0.6),
            canopyShelterFrac: Fraction.Of(0.90));

        double utCold = coldCalm.SaltationThresholdMps.Mps().ToDisplayDouble();
        double utWarm = warmCalm.SaltationThresholdMps.Mps().ToDisplayDouble();

        Assert.InRange(utCold, 5.9, 6.4);
        Assert.InRange(utWarm, 7.4, 7.9);
        Assert.True(utCold < utWarm, $"Expected Ut(-12 C)={utCold:F2} < Ut(-1 C)={utWarm:F2}.");
        Assert.Equal(PrecipitationPhysics.ComputeSaltationThresholdMps(TempC.C(-12.0)), coldCalm.SaltationThresholdMps);

        Assert.Equal(Fraction.Zero, coldCalm.BlowingSnowIntensityFrac);
        Assert.Equal(Meter.Zero, coldCalm.SpindriftHeightMeters);

        Assert.Equal(Fraction.Zero, bareGroundGale.BlowingSnowIntensityFrac);
        Assert.Equal(Meter.Zero, bareGroundGale.SpindriftHeightMeters);

        Assert.True(openGaleBlizzard.BlowingSnowIntensityFrac > Fraction.Of(0.7));
        Assert.InRange(openGaleBlizzard.SpindriftHeightMeters.Meters().ToDisplayDouble(), 1.8, 4.2);
        // Canopy wind attenuation is applied once, in RockiesWindField; the canopy argument does not attenuate again.
        Assert.Equal(openGaleBlizzard.BlowingSnowIntensityFrac, shelteredGaleBlizzard.BlowingSnowIntensityFrac);
        Assert.Equal(openGaleBlizzard.SpindriftHeightMeters, shelteredGaleBlizzard.SpindriftHeightMeters);
        Assert.InRange(openGaleBlizzard.TurbulenceRmsSpeedMps.Mps().ToDisplayDouble(), 3.0, 3.2);
    }

    [Fact]
    public void SaltationThreshold_UsesOneLogLawRatioForDryAndWetSnow_WithoutAJumpNearZeroCelsius()
    {
        // Neutral log-law ratio u(2 m) / u(10 m) for z0 = 0.005 m.
        double ratio = Math.Log(2.0 / 0.005) / Math.Log(10.0 / 0.005);
        Assert.InRange(ratio, 0.787, 0.789);

        double dryAtMinus30 = PrecipitationPhysics.ComputeSaltationThresholdMps(TempC.C(-30.0)).Mps().ToDisplayDouble();
        double dryAtMinus12 = PrecipitationPhysics.ComputeSaltationThresholdMps(TempC.C(-12.0)).Mps().ToDisplayDouble();
        double wetAtPlus3 = PrecipitationPhysics.ComputeSaltationThresholdMps(TempC.C(3.0)).Mps().ToDisplayDouble();

        // Li & Pomeroy (1997) 10 m values scaled by the same ratio.
        Assert.InRange(dryAtMinus12, (9.43 - 0.18 * 12.0 + 0.0033 * 144.0) * ratio * 0.999, (9.43 - 0.18 * 12.0 + 0.0033 * 144.0) * ratio * 1.001);
        Assert.InRange(dryAtMinus30, (9.43 - 0.18 * 30.0 + 0.0033 * 900.0) * ratio * 0.999, (9.43 - 0.18 * 30.0 + 0.0033 * 900.0) * ratio * 1.001);
        Assert.InRange(wetAtPlus3, 9.9 * ratio * 0.999, 9.9 * ratio * 1.001);

        // Continuity across the dry-wet blend: a 0.1 C step moves the threshold by far less than the old 3.5 m/s jump.
        for (double tempC = -4.0; tempC < 1.0; tempC += 0.1)
        {
            double here = PrecipitationPhysics.ComputeSaltationThresholdMps(TempC.C(tempC)).Mps().ToDisplayDouble();
            double next = PrecipitationPhysics.ComputeSaltationThresholdMps(TempC.C(tempC + 0.1)).Mps().ToDisplayDouble();
            Assert.True(Math.Abs(next - here) < 0.15, $"Threshold jump {next - here:F3} m/s at {tempC:F1} C.");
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
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(14.0)),
            turbulenceIntensityFrac: Fraction.Of(0.20),
            groundSnowDepthMeters: Meter.Zero,
            canopyShelterFrac: Fraction.Zero);

        Assert.True(warmSleet.SnowFractionFrac > Fraction.Of(0.45));
        Assert.Equal(Fraction.Zero, warmSleet.BlowingSnowIntensityFrac);
        Assert.Equal(Meter.Zero, warmSleet.SpindriftHeightMeters);

        // Sweep across both the melting ramp (-1.0..+0.5 C) and the snowFrac = 0.50 transition (~1.58 C at RH 0.90):
        // blowing-snow intensity decreases monotonically and visibility changes smoothly without any step jump.
        double prevBlowing = 1.0;
        double prevVis = 0.0;
        bool crossedHalfSnowFrac = false;
        double prevSnowFrac = 1.0;

        for (double tempC = -2.0; tempC <= 2.501; tempC += 0.05)
        {
            PrecipitationDynamicsSample sample = PrecipitationPhysics.Evaluate(
                precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(4.0),
                airTempC: TempC.C(tempC),
                relativeHumidityFrac: Fraction.Of(0.90),
                localWindSpeedMps: SpeedMps.Mps(Fraction.Of(14.0)),
                turbulenceIntensityFrac: Fraction.Of(0.20),
                groundSnowDepthMeters: Meter.Zero,
                canopyShelterFrac: Fraction.Zero);

            double blowing = sample.BlowingSnowIntensityFrac.ToDisplayDouble();
            double vis = sample.VisibilityMeters.Meters().ToDisplayDouble();
            double snowFrac = sample.SnowFractionFrac.ToDisplayDouble();

            if (prevSnowFrac > 0.5 && snowFrac <= 0.5)
                crossedHalfSnowFrac = true;

            if (tempC > -2.0)
            {
                Assert.True(blowing <= prevBlowing + 1e-9,
                    $"Blowing snow jumped up from {prevBlowing:F4} to {blowing:F4} at {tempC:F2} C.");
                Assert.True(Math.Abs(blowing - prevBlowing) < 0.12,
                    $"Blowing snow discontinuity {blowing - prevBlowing:F4} across 0.05 C step at {tempC:F2} C.");
                Assert.True(vis / Math.Max(prevVis, 1.0) < 1.35,
                    $"Visibility jumped from {prevVis:F1} m to {vis:F1} m across 0.05 C step at {tempC:F2} C.");
            }

            prevBlowing = blowing;
            prevVis = vis;
            prevSnowFrac = snowFrac;
        }

        Assert.True(crossedHalfSnowFrac, "Sweep should cross snowFrac = 0.50.");
    }

    [Fact]
    public void VisibilityAndExtinction_SatisfyKoschmiederIdentity_InClearSnowAndBlizzard()
    {
        PrecipitationDynamicsSample clearCalm = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.Zero,
            airTempC: TempC.C(5.0),
            relativeHumidityFrac: Fraction.Of(0.45),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(1.5)),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Zero,
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample moderateSnow = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(2.5),
            airTempC: TempC.C(-8.0),
            relativeHumidityFrac: Fraction.Of(0.90),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(3.0)),
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.5),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample heavyBlizzard = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(4.5),
            airTempC: TempC.C(-12.0),
            relativeHumidityFrac: Fraction.Of(0.92),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(11.5)),
            turbulenceIntensityFrac: Fraction.Of(0.20),
            groundSnowDepthMeters: Meter.Create(0.6),
            canopyShelterFrac: Fraction.Zero);

        PrecipitationDynamicsSample heavyRain = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(20.0),
            airTempC: TempC.C(14.0),
            relativeHumidityFrac: Fraction.Of(0.92),
            localWindSpeedMps: SpeedMps.Mps(Fraction.Of(8.0)),
            turbulenceIntensityFrac: Fraction.Of(0.15),
            groundSnowDepthMeters: Meter.Zero,
            canopyShelterFrac: Fraction.Zero);

        var drifting = PrecipitationPhysics.Evaluate(
            PrecipRateMmPerHour.Zero, TempC.C(-8), Fraction.Of(0.45), SpeedMps.Mps(Fraction.Of(18)),
            Fraction.Of(0.12), Meter.Create(0.5), Fraction.Zero);
        Assert.True(drifting.BlowingExtinctionPerMeter > ExtinctionPerMeter.Zero);
        Assert.Equal(ExtinctionPerMeter.Zero, drifting.FallingExtinctionPerMeter);
        Assert.True(drifting.VisibilityMeters < Meter.Create(500));
        Assert.True(moderateSnow.FallingExtinctionPerMeter > ExtinctionPerMeter.Zero);
        Assert.True(clearCalm.VisibilityMeters > Meter.Create(10000.0));
        Assert.InRange(heavyBlizzard.VisibilityMeters.Meters().ToDisplayDouble(), 40.0, 250.0);
        Assert.True(heavyBlizzard.VisibilityMeters < moderateSnow.VisibilityMeters);
        Assert.True(moderateSnow.VisibilityMeters < clearCalm.VisibilityMeters);

        // Rasmussen et al. (1999): V = 1100 R^-0.75 m for 2.5 mm/h snow, 0.85-1.30 habit factor [D].
        Assert.InRange(moderateSnow.VisibilityMeters.Meters().ToDisplayDouble(), 450.0, 600.0);

        // Wiscombe & Warren (1980) g ~ 0.89 is the single-grain value; the model uses [D] flake-field lobes.
        Assert.InRange(moderateSnow.HenyeyGreensteinGFrac.ToDisplayDouble(), 0.65, 0.75);
        Assert.InRange(heavyRain.HenyeyGreensteinGFrac.ToDisplayDouble(), 0.80, 0.84);
    }

    private static double ContrastRemaining(PrecipitationDynamicsSample sample, double distanceMeters)
        => (-(sample.ExtinctionCoeffPerMeter.PerMeter() * Fraction.Of(distanceMeters))).Exp().ToDisplayDouble();

    private static PrecipitationDynamicsSample EvaluateWeatherState(RockiesWeatherModel weather, RockiesWeatherOverride weatherOverride, Meter elevAslMeters)
    {
        RockiesWeatherSample s = weather.SampleAt(Meter.Zero, Meter.Zero, elevAslMeters, WorldTimeSeconds.FromDays(0.0), weatherOverride);
        return PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(s.PrecipRateMmPerHour),
            airTempC: s.AirTempC,
            relativeHumidityFrac: s.RelativeHumidityFrac,
            localWindSpeedMps: s.WindSpeedMps,
            turbulenceIntensityFrac: Fraction.Of(0.12),
            groundSnowDepthMeters: Meter.Create(0.5),
            canopyShelterFrac: Fraction.Zero,
            graupelFractionFrac: s.GraupelFrac,
            stationPressureKpa: s.StationPressureKpa);
    }

    [Fact]
    public void ClearAirOptics_RealWeatherStatesAt3000m_KeepFarRingCrispAndExtinctionMonotonic()
    {
        var weather = new RockiesWeatherModel(seed: 20260412, startDayOfYear: Fraction.Of(200.0), startHourOfDay: HourOfDay.Hours(13.0));
        Meter elev = Meter.Create(3000.0);

        PrecipitationDynamicsSample clear = EvaluateWeatherState(weather, RockiesWeatherOverride.ClearWarm, elev);
        PrecipitationDynamicsSample snowstorm = EvaluateWeatherState(weather, RockiesWeatherOverride.WinterSnowstorm, elev);
        PrecipitationDynamicsSample blizzard = EvaluateWeatherState(weather, RockiesWeatherOverride.AlpineBlizzard, elev);

        // Colorado clear-day visibility is 100+ km and terrain 20 km away keeps well over half of its contrast.
        Assert.True(clear.VisibilityMeters >= Meter.Create(100000.0), $"clear visibility {clear.VisibilityMeters}");
        Assert.True(ContrastRemaining(clear, 19700.0) >= 0.50, $"clear contrast at 19.7 km {ContrastRemaining(clear, 19700.0):F3}");
        Assert.True(ContrastRemaining(clear, 20000.0) >= 0.50);

        // Precipitation and blowing snow only ever add extinction on top of clear air.
        Assert.True(snowstorm.ExtinctionCoeffPerMeter > clear.ExtinctionCoeffPerMeter * Fraction.Of(10.0));
        Assert.True(blizzard.ExtinctionCoeffPerMeter >= snowstorm.ExtinctionCoeffPerMeter);
        Assert.True(ContrastRemaining(blizzard, 2000.0) < ContrastRemaining(snowstorm, 2000.0) + 1e-9);
        Assert.True(ContrastRemaining(snowstorm, 2000.0) < ContrastRemaining(clear, 2000.0));

        // Clear-air extinction rises with relative humidity (hygroscopic growth) and with pressure (Rayleigh + aerosol),
        // so air above 3,000 m is thinner and cleaner.
        TempC cool = TempC.C(0.0);
        ExtinctionPerMeter dry = PrecipitationPhysics.ComputeClearAirExtinction(Fraction.Of(0.20), cool, elevationAslMeters: elev);
        ExtinctionPerMeter humid = PrecipitationPhysics.ComputeClearAirExtinction(Fraction.Of(0.90), cool, elevationAslMeters: elev);
        ExtinctionPerMeter saturated = PrecipitationPhysics.ComputeClearAirExtinction(Fraction.One, cool, elevationAslMeters: elev);
        Assert.True(dry < humid);
        Assert.True(humid < saturated);
        Assert.True(saturated < dry * Fraction.Of(6.0), "hygroscopic growth must stay physically bounded");
        ExtinctionPerMeter at4300 = PrecipitationPhysics.ComputeClearAirExtinction(Fraction.Of(0.40), cool, elevationAslMeters: Meter.Create(4300.0));
        ExtinctionPerMeter at3000 = PrecipitationPhysics.ComputeClearAirExtinction(Fraction.Of(0.40), cool, elevationAslMeters: elev);
        ExtinctionPerMeter at1600 = PrecipitationPhysics.ComputeClearAirExtinction(Fraction.Of(0.40), cool, elevationAslMeters: Meter.Create(1600.0));
        Assert.True(at4300 < at3000);
        Assert.True(at3000 < at1600);

        // Rain extinction rises monotonically with rate on top of the clear-air floor.
        double previous = clear.ExtinctionCoeffPerMeter.PerMeter().ToDisplayDouble();
        foreach (double rate in new[] { 1.0, 5.0, 20.0, 60.0 })
        {
            PrecipitationDynamicsSample rain = PrecipitationPhysics.Evaluate(
                PrecipRateMmPerHour.MmPerHour(rate), TempC.C(14.0), Fraction.Of(0.85), SpeedMps.Mps(Fraction.Of(3.0)),
                Fraction.Of(0.12), Meter.Zero, Fraction.Zero, stationPressureKpa: PressureKpa.Kpa(70.0));
            double sigma = rain.ExtinctionCoeffPerMeter.PerMeter().ToDisplayDouble();
            Assert.True(sigma > previous, $"rain {rate} mm/h sigma {sigma} must exceed {previous}");
            previous = sigma;
        }
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void TerrainWorld_SyncDynamicEnvironment_UpdatesCurrentPrecipitationFromWeatherOverride()
    {
        var terrain = TestTerrainCache.CreateWithCachedStageB(123);
        var world = new TerrainWorld(terrain)
        {
            UseDynamicWeather = true,
        };

        world.Weather.Override = RockiesWeatherOverride.ClearWarm;
        world.SyncDynamicEnvironment();
        PrecipitationDynamicsSample clearSample = world.CurrentPrecipitation;
        Assert.Equal(PrecipRateMmPerHour.Zero, clearSample.PrecipRateMmPerHour);
        Assert.True(clearSample.VisibilityMeters > Meter.Create(10000.0));

        world.Weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        world.SyncDynamicEnvironment();
        PrecipitationDynamicsSample stormSample = world.CurrentPrecipitation;
        Assert.True(stormSample.PrecipRateMmPerHour > PrecipRateMmPerHour.MmPerHour(1.0));
        Assert.True(stormSample.SnowFractionFrac > Fraction.Of(0.5));
        Assert.True(stormSample.VisibilityMeters < clearSample.VisibilityMeters);
        Assert.Equal(PrecipRateMmPerHour.MmPerHour(world.Weather.PrecipRateMmPerHour), stormSample.PrecipRateMmPerHour);
    }
}
