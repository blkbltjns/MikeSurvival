using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MikeSurvival.Model.Tests;

/// <summary>Annual climatology, solar geometry, precipitation regimes, snowpack
/// table energy balance, and stateless determinism tests for <see cref="RockiesWeatherModel"/>.</summary>
public sealed class RockiesClimatologyAndSnowLutTests
{
    private static readonly Meter C1ElevMeters = RockiesWeatherModel.DefaultBaseElevAslMeters;
    private static readonly Meter D1ElevMeters = Meter.Create(3739.0);

    [Fact]
    public void AnnualTemperatureCycle_MatchesNiwotRidgeWinterSummerAndLapse()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(1.0),
            startHourOfDay: HourOfDay.Hours(0.0));

        double janSumC1 = 0.0;
        double janSumD1 = 0.0;
        int janSamples = 0;
        double julSumC1 = 0.0;
        double julSumD1 = 0.0;
        int julSamples = 0;

        Second oneHour = Second.Create(3600.0);
        for (int hour = 0; hour < 365 * 24; hour++)
        {
            double dayOfYear = weather.DayOfYear.ToDisplayDouble();
            double c1TempC = weather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();
            double d1TempC = weather.SampleAirTempC(D1ElevMeters).Celsius().ToDisplayDouble();

            if (dayOfYear >= 1.0 && dayOfYear < 32.0)
            {
                janSumC1 += c1TempC;
                janSumD1 += d1TempC;
                janSamples++;
            }
            else if (dayOfYear >= 182.0 && dayOfYear < 213.0)
            {
                julSumC1 += c1TempC;
                julSumD1 += d1TempC;
                julSamples++;
            }

            weather.Advance(oneHour);
        }

        double janMeanC1 = janSumC1 / janSamples;
        double janMeanD1 = janSumD1 / janSamples;
        double julMeanC1 = julSumC1 / julSamples;
        double julMeanD1 = julSumD1 / julSamples;

        Assert.InRange(janMeanC1, -11.5, -5.5);
        Assert.InRange(julMeanC1, 8.5, 14.5);
        Assert.InRange(janMeanC1 - janMeanD1, 4.0, 5.5);
        Assert.InRange(julMeanC1 - julMeanD1, 4.0, 5.5);

        var springWeather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(105.0),
            startHourOfDay: HourOfDay.Hours(5.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };
        double dawnTempC = springWeather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();
        springWeather.Advance(Second.Create(10.0 * 3600.0));
        double afternoonTempC = springWeather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();

        Assert.True(dawnTempC < 0.0, $"Expected clear spring dawn below freezing, got {dawnTempC:F2} C.");
        Assert.True(afternoonTempC > 5.0, $"Expected clear spring afternoon > +5 C, got {afternoonTempC:F2} C.");
        Assert.True(afternoonTempC - dawnTempC >= 9.0, $"Expected large diurnal swing >= 9 C, got {afternoonTempC - dawnTempC:F2} C.");
    }

    [Fact]
    public void SolarGeometry_PeaksHigherInSummerThanWinterAndHeatsSouthSlopesMoreThanNorth()
    {
        var summer = new RockiesWeatherModel(
            seed: 42, baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(172.0), startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };
        double summerNoonHorizWPerM2 = summer.SampleSlopeSolarIrradianceWPerM2(Fraction.Zero, Fraction.One, Fraction.Zero, C1ElevMeters).WPerM2().ToDisplayDouble();
        double summerSouthSlopeWPerM2 = summer.SampleSlopeSolarIrradianceWPerM2(Fraction.Zero, Fraction.Of(0.8660254), Fraction.Of(0.5), C1ElevMeters).WPerM2().ToDisplayDouble();
        double summerNorthSlopeWPerM2 = summer.SampleSlopeSolarIrradianceWPerM2(Fraction.Zero, Fraction.Of(0.8660254), Fraction.Of(-0.5), C1ElevMeters).WPerM2().ToDisplayDouble();

        var winter = new RockiesWeatherModel(
            seed: 42, baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(355.0), startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };
        double winterNoonHorizWPerM2 = winter.SampleSlopeSolarIrradianceWPerM2(Fraction.Zero, Fraction.One, Fraction.Zero, C1ElevMeters).WPerM2().ToDisplayDouble();
        double winterSouthSlopeWPerM2 = winter.SampleSlopeSolarIrradianceWPerM2(Fraction.Zero, Fraction.Of(0.8660254), Fraction.Of(0.5), C1ElevMeters).WPerM2().ToDisplayDouble();
        double winterNorthSlopeWPerM2 = winter.SampleSlopeSolarIrradianceWPerM2(Fraction.Zero, Fraction.Of(0.8660254), Fraction.Of(-0.5), C1ElevMeters).WPerM2().ToDisplayDouble();

        Assert.True(summerNoonHorizWPerM2 > 950.0, $"Expected summer midday horizontal irradiance > 950 W/m^2, got {summerNoonHorizWPerM2:F1}.");
        Assert.True(summerNoonHorizWPerM2 > winterNoonHorizWPerM2 + 350.0,
            $"Expected summer midday ({summerNoonHorizWPerM2:F1}) >> winter midday ({winterNoonHorizWPerM2:F1}).");
        Assert.True(summerSouthSlopeWPerM2 > summerNorthSlopeWPerM2,
            $"Expected south-facing slope ({summerSouthSlopeWPerM2:F1}) > north-facing ({summerNorthSlopeWPerM2:F1}) in summer.");
        Assert.True(winterSouthSlopeWPerM2 > winterNorthSlopeWPerM2 * 1.5,
            $"Expected south-facing slope ({winterSouthSlopeWPerM2:F1}) >> north-facing ({winterNorthSlopeWPerM2:F1}) in winter.");

        winter.Advance(Second.Create(12.0 * 3600.0));
        Assert.Equal(0.0, winter.SampleSlopeSolarIrradianceWPerM2(Fraction.Zero, Fraction.One, Fraction.Zero, C1ElevMeters).WPerM2().ToDisplayDouble());
    }

    /// <summary>Verifies humidity-dependent rain-snow partitioning (Jennings et al. 2018) across valley and ridge elevations.</summary>
    [Fact]
    public void RainSnowPartition_ShiftsWarmerInDryAirAndSplitsValleyRainFromRidgeSnow()
    {
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters);

        double dryAt2CFrac = weather.SampleRainFrac(TempC.C(2.0), Fraction.Of(0.25)).ToDisplayDouble();
        double humidAt2CFrac = weather.SampleRainFrac(TempC.C(2.0), Fraction.Of(0.90)).ToDisplayDouble();
        Assert.True(dryAt2CFrac < 0.2, $"Expected dry air at 2 C to be mostly snow, got rainFrac={dryAt2CFrac:F2}.");
        Assert.True(humidAt2CFrac > 0.65, $"Expected humid air at 2 C to be mostly rain, got rainFrac={humidAt2CFrac:F2}.");

        weather.Reset(startDayOfYear: Fraction.Of(125.0), startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.SpringUpslopeStorm;

        RockiesWeatherSample valley = weather.SampleAt(Meter.Zero, Meter.Zero, Meter.Create(2500.0), WorldTimeSeconds.Zero);
        RockiesWeatherSample ridge = weather.SampleAt(Meter.Zero, Meter.Zero, D1ElevMeters, WorldTimeSeconds.Zero);

        Assert.True(valley.RainFrac.ToDisplayDouble() > 0.85);
        Assert.True(ridge.RainFrac.ToDisplayDouble() < 0.15);
        Assert.True(valley.RainRateMmPerHour > ridge.RainRateMmPerHour);
        Assert.True(ridge.SnowSweRateMmPerHour > valley.SnowSweRateMmPerHour);
    }

    [Fact]
    public void AnnualPrecipitation_ProducesAllFourSeasonsIncludingSummerAfternoonMonsoonsAndWinterSnowpack()
    {
        int[] seeds = new[] { 42, 101, 2026 };
        double sumTotalPrecipMm = 0.0;
        double sumWinterSnowFrac = 0.0;
        double sumSpringPrecipMm = 0.0;
        double sumSummerPrecipMm = 0.0;
        double sumAutumnPrecipMm = 0.0;
        double sumSummerAfternoonPrecipMm = 0.0;
        double sumSummerMorningPrecipMm = 0.0;
        int sumMonsoonHours = 0;

        Second oneHour = Second.Create(3600.0);
        foreach (int seed in seeds)
        {
            var weather = new RockiesWeatherModel(
                seed: seed, baseElevAslMeters: C1ElevMeters,
                startDayOfYear: Fraction.Of(1.0), startHourOfDay: HourOfDay.Hours(0.0));

            var seasonsSeen = new HashSet<RockiesSeason>();
            double totalPrecipMm = 0.0;
            double winterPrecipMm = 0.0;
            double winterSnowMm = 0.0;

            for (int hour = 0; hour < 365 * 24; hour++)
            {
                seasonsSeen.Add(weather.Season);
                WorldTimeSeconds now = WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds());
                RockiesWeatherSample sample = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, now);
                double hourTotalMm = sample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble();
                double hourSnowMm = sample.SnowSweRateMmPerHour.MmPerHour().ToDisplayDouble();
                double hourOfDay = weather.HourOfDay.Hours().ToDisplayDouble();

                totalPrecipMm += hourTotalMm;

                switch (weather.Season)
                {
                    case RockiesSeason.Winter:
                        winterPrecipMm += hourTotalMm;
                        winterSnowMm += hourSnowMm;
                        break;
                    case RockiesSeason.Spring:
                        sumSpringPrecipMm += hourTotalMm;
                        break;
                    case RockiesSeason.Summer:
                        sumSummerPrecipMm += hourTotalMm;
                        if (hourOfDay >= 12.0 && hourOfDay <= 19.0)
                            sumSummerAfternoonPrecipMm += hourTotalMm;
                        else if (hourOfDay >= 5.0 && hourOfDay < 12.0)
                            sumSummerMorningPrecipMm += hourTotalMm;
                        if (sample.ConvectiveStage != ConvectiveStage.None && hourTotalMm > 0.5)
                        {
                            sumMonsoonHours++;
                            Assert.InRange(hourOfDay, 12.0, 19.0);
                        }
                        break;
                    case RockiesSeason.Autumn:
                        sumAutumnPrecipMm += hourTotalMm;
                        break;
                }

                weather.Advance(oneHour);
            }

            Assert.Equal(2, weather.YearNumber);
            Assert.Equal(4, seasonsSeen.Count);
            sumTotalPrecipMm += totalPrecipMm;
            sumWinterSnowFrac += winterPrecipMm > 0.0 ? winterSnowMm / winterPrecipMm : 0.0;
        }

        double seedCount = seeds.Length;
        double meanAnnualPrecipMm = sumTotalPrecipMm / seedCount;
        double meanWinterSnowFrac = sumWinterSnowFrac / seedCount;
        double meanMonsoonHours = sumMonsoonHours / seedCount;
        double meanSpringPrecipMm = sumSpringPrecipMm / seedCount;
        double meanSummerPrecipMm = sumSummerPrecipMm / seedCount;
        double meanAutumnPrecipMm = sumAutumnPrecipMm / seedCount;
        double meanSummerAfternoonPrecipMm = sumSummerAfternoonPrecipMm / seedCount;
        double meanSummerMorningPrecipMm = sumSummerMorningPrecipMm / seedCount;

        Assert.InRange(meanAnnualPrecipMm, 550.0, 1200.0);
        Assert.True(meanWinterSnowFrac > 0.70, $"Expected mean winter snow fraction > 0.70 at 3,022 m, got {meanWinterSnowFrac:F2}.");
        Assert.True(meanMonsoonHours >= 3.0, $"Expected multiple summer afternoon monsoon detections (mean >= 3), got {meanMonsoonHours:F2}.");
        Assert.True(meanSummerAfternoonPrecipMm > meanSummerMorningPrecipMm * 3.0);
        Assert.True(meanAutumnPrecipMm < meanSpringPrecipMm);
        Assert.True(meanAutumnPrecipMm < meanSummerPrecipMm);
    }

    /// <summary>Verifies seasonal alpine snowpack bulk density progression against Sturm et al. (2010).</summary>
    [Fact]
    public void SnowBulkDensity_ProgressesFromWinterPowderToRipeSpringSnow()
    {
        double earlyWinterKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.40), Fraction.Of(320.0), TempC.C(-6.0)).KgPerM3().ToDisplayDouble();
        double midWinterKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.90), Fraction.Of(20.0), TempC.C(-8.0)).KgPerM3().ToDisplayDouble();
        double lateWinterKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(1.30), Fraction.Of(75.0), TempC.C(-3.0)).KgPerM3().ToDisplayDouble();
        double ripeSpringKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(1.20), Fraction.Of(145.0), TempC.C(6.0)).KgPerM3().ToDisplayDouble();

        Assert.InRange(earlyWinterKgPerM3, 220.0, 260.0);
        Assert.True(midWinterKgPerM3 > earlyWinterKgPerM3);
        Assert.True(lateWinterKgPerM3 > midWinterKgPerM3);
        Assert.InRange(ripeSpringKgPerM3, 400.0, 500.0);
        Assert.True(ripeSpringKgPerM3 > lateWinterKgPerM3);
    }

    [Fact]
    public void SnowBulkDensity_IsContinuousAcrossAutumnBoundaryAndZeroDegreeMelt()
    {
        // Early autumn (DOY 230..273) treats new snow as fresh early-season pack with no jump at DOY 274.
        double sepFreshKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), Fraction.Of(250.0), TempC.C(-4.0)).KgPerM3().ToDisplayDouble();
        double preOctKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), Fraction.Of(273.9), TempC.C(-4.0)).KgPerM3().ToDisplayDouble();
        double postOctKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), Fraction.Of(274.1), TempC.C(-4.0)).KgPerM3().ToDisplayDouble();
        Assert.InRange(sepFreshKgPerM3, 220.0, 260.0);
        Assert.True(Math.Abs(postOctKgPerM3 - preOctKgPerM3) < 1.0,
            $"Discontinuity across DOY 274: {preOctKgPerM3:F2} -> {postOctKgPerM3:F2}.");

        // Smooth ramp across [-1.5 C, +3.0 C] in spring melt season (no abrupt pop at 0 C).
        double belowZeroKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.50), Fraction.Of(100.0), TempC.C(-0.05)).KgPerM3().ToDisplayDouble();
        double aboveZeroKgPerM3 = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.50), Fraction.Of(100.0), TempC.C(0.05)).KgPerM3().ToDisplayDouble();
        Assert.True(Math.Abs(aboveZeroKgPerM3 - belowZeroKgPerM3) < 3.0,
            $"Abrupt jump across 0 C freeze/thaw: {belowZeroKgPerM3:F2} -> {aboveZeroKgPerM3:F2} kg/m^3.");
    }

    [Fact]
    public void SnowpackEnergyBalance_SouthAndWestSlopesMeltFasterThanNorthEastAndCanopyShade()
    {
        Fraction sin25 = Fraction.Of(Math.Sin(25.0 * Math.PI / 180.0));
        Fraction cos25 = Fraction.Of(Math.Cos(25.0 * Math.PI / 180.0));

        // 1. Sub-freezing night: zero liquid snowmelt occurs and the routed liquid input decays.
        var nightWeather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(121.0),
            startHourOfDay: HourOfDay.Hours(0.0))
        {
            Override = RockiesWeatherOverride.FreezingNight,
        };
        double nightStartSweMeters = nightWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        nightWeather.Advance(Second.Create(4.0 * 3600.0));
        double nightEndSweMeters = nightWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double nightTempC = nightWeather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();
        double nightRunoffMmPerHour = nightWeather.SampleLiquidInputMmPerHour(C1ElevMeters).MmPerHour().ToDisplayDouble();

        Assert.True(nightTempC < 0.0, $"Expected freezing night temp < 0 C, got {nightTempC:F2}.");
        Assert.True(nightStartSweMeters - nightEndSweMeters < 0.001,
            $"Expected zero snowmelt below freezing (only tiny sublimation), lost {nightStartSweMeters - nightEndSweMeters:F5} m.");
        Assert.InRange(nightRunoffMmPerHour, 0.0, 0.01);

        // 2. Clear warm late-April day (April 25, 05:00 -> 19:00): directional solar + diurnal T(t) asymmetry.
        var dayWeather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(115.0),
            startHourOfDay: HourOfDay.Hours(5.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };

        double startFlatMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double startEastMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, sin25, cos25, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double startWestMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, -sin25, cos25, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double startShadeMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One).Meters().ToDisplayDouble();

        dayWeather.Advance(Second.Create(14.0 * 3600.0)); // 05:00 -> 19:00

        double flatMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double southMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, cos25, sin25, Fraction.Zero).Meters().ToDisplayDouble();
        double northMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, cos25, -sin25, Fraction.Zero).Meters().ToDisplayDouble();
        double eastMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, sin25, cos25, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double westMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, -sin25, cos25, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double shadeMeters = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One).Meters().ToDisplayDouble();
        double afternoonRunoffMmPerHour = dayWeather.SampleLiquidInputMmPerHour(C1ElevMeters).MmPerHour().ToDisplayDouble();

        Assert.True(flatMeters < startFlatMeters, $"Expected warm spring day to melt OpenFlat ({startFlatMeters:F4} -> {flatMeters:F4}).");
        Assert.True(southMeters < northMeters, $"Expected OpenSouth ({southMeters:F4}) < OpenNorth ({northMeters:F4}).");
        Assert.True(westMeters < eastMeters, $"Expected OpenWest ({westMeters:F4}) < OpenEast ({eastMeters:F4}).");
        Assert.True((startWestMeters - westMeters) > (startEastMeters - eastMeters),
            $"Expected afternoon-sun West melt ({startWestMeters - westMeters:F4}) > morning-sun East melt ({startEastMeters - eastMeters:F4}).");
        Assert.True(shadeMeters > flatMeters, $"Expected CanopyShaded ({shadeMeters:F4}) > OpenFlat ({flatMeters:F4}).");
        Assert.True((startShadeMeters - shadeMeters) < (startFlatMeters - flatMeters),
            $"Expected CanopyShaded melt ({startShadeMeters - shadeMeters:F4}) < OpenFlat melt ({startFlatMeters - flatMeters:F4}).");
        Assert.True(afternoonRunoffMmPerHour > nightRunoffMmPerHour + 0.15,
            $"Expected afternoon snowmelt to swell stream runoff ({afternoonRunoffMmPerHour:F2} > {nightRunoffMmPerHour:F2}).");
    }

    [Fact]
    public void SnowpackEnergyBalance_WinterSnowstormAccumulatesSweAndWarmSunnyDayDepletesIt()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(15.0),
            startHourOfDay: HourOfDay.Hours(6.0))
        {
            Override = RockiesWeatherOverride.WinterSnowstorm,
        };

        double beforeFlatMeters = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double beforeShadeMeters = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One).Meters().ToDisplayDouble();

        weather.Advance(Second.Create(12.0 * 3600.0));

        double afterStormFlatMeters = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double afterStormShadeMeters = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One).Meters().ToDisplayDouble();
        int stormRev = weather.SnowpackRevision;

        Assert.True(afterStormFlatMeters > beforeFlatMeters + 0.01,
            $"Expected winter snowstorm to accumulate SWE ({beforeFlatMeters:F4} -> {afterStormFlatMeters:F4}).");
        Assert.True(afterStormShadeMeters > beforeShadeMeters,
            $"Expected canopy under-story to accumulate SWE during storm ({beforeShadeMeters:F4} -> {afterStormShadeMeters:F4}).");
        Assert.True((afterStormFlatMeters - beforeFlatMeters) > (afterStormShadeMeters - beforeShadeMeters),
            "Expected canopy snowfall interception to reduce under-canopy accumulation relative to open flat.");

        // Warm sunny spring day with positive temperature offset monotonically depletes SWE.
        weather.Reset(startDayOfYear: Fraction.Of(105.0), startHourOfDay: HourOfDay.Hours(8.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;

        var snowpackTable = new Meter[RockiesWeatherModel.SnowpackTableElevBands * RockiesWeatherModel.SnowpackTableChannels];
        weather.FillSnowpackLutSweMeters(snowpackTable);
        // Band 2 (~2,971 m ASL, near C1) holds active spring snowpack even when 2,400 m foothills may be bare.
        Assert.True(snowpackTable[2 * RockiesWeatherModel.SnowpackTableChannels] > Meter.Zero);

        double prevSweMeters = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        for (int hour = 0; hour < 8; hour++)
        {
            weather.Advance(Second.Create(3600.0), TempDeltaC.DeltaC(6.0));
            double nextSweMeters = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
            Assert.True(nextSweMeters < prevSweMeters,
                $"Expected monotonic warm afternoon melt at step {hour}: {prevSweMeters:F4} -> {nextSweMeters:F4}.");
            prevSweMeters = nextSweMeters;
        }
        Assert.True(weather.SnowpackRevision > stormRev);

        // Late-summer bare terrain (zero SWE) has no meltwater supply in clear weather.
        weather.Reset(startDayOfYear: Fraction.Of(225.0), startHourOfDay: HourOfDay.Hours(12.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;
        weather.Advance(Second.Create(6.0 * 3600.0));
        double summerBareSweMeters = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double summerLiquidInputMmPerHour = weather.SampleLiquidInputMmPerHour(C1ElevMeters).MmPerHour().ToDisplayDouble();
        Assert.Equal(0.0, summerBareSweMeters, 6);
        Assert.InRange(summerLiquidInputMmPerHour, 0.0, 0.01);
    }

    [Fact]
    public void NegativePreDay0Timestamps_ProduceDistinctSeasonalDeterministicWeatherAndSmoothDayZeroTransition()
    {
        // May 1 00:00 start (DOY 121): Oct 1 of prior autumn is Day -212; prior water-year Oct 1 is Day -577.
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(121.0),
            startHourOfDay: HourOfDay.Hours(0.0));
        var twin = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(121.0),
            startHourOfDay: HourOfDay.Hours(0.0));

        WorldTimeSeconds oct1Prev = WorldTimeSeconds.FromDays(-212.0) + WorldSeconds.Seconds(12.0 * 3600.0);
        WorldTimeSeconds oct1PriorWaterYear = WorldTimeSeconds.FromDays(-577.0) + WorldSeconds.Seconds(12.0 * 3600.0);
        WorldTimeSeconds slotZeroTime = WorldTimeSeconds.FromDays(-120.0); // Jan 1 Yr 1 00:00 (slotIdx = 0)

        RockiesWeatherSample sampleOct1 = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, oct1Prev);
        RockiesWeatherSample sampleOct1Repeat = twin.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, oct1Prev);
        RockiesWeatherSample sampleOct1PriorWaterYear = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, oct1PriorWaterYear);
        RockiesWeatherSample sampleSlotZero = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, slotZeroTime);

        // 1. Bit-exact determinism and zero mutation of live simulation state.
        Assert.Equal(sampleOct1.AirTempC, sampleOct1Repeat.AirTempC);
        Assert.Equal(sampleOct1.CloudCoverFrac, sampleOct1Repeat.CloudCoverFrac);
        Assert.Equal(sampleOct1.RelativeHumidityFrac, sampleOct1Repeat.RelativeHumidityFrac);
        Assert.Equal(sampleOct1.WindSpeedMps, sampleOct1Repeat.WindSpeedMps);
        Assert.Equal(sampleOct1.PrecipRateMmPerHour, sampleOct1Repeat.PrecipRateMmPerHour);
        Assert.Equal(Second.Zero, weather.SimTimeSeconds);
        Assert.Equal(121.0, weather.DayOfYear.ToDisplayDouble(), 3);

        // 2. Negative timestamps are NOT clamped to slot 0 and differ across years/slots.
        bool oct1DiffersFromPriorWaterYear =
            sampleOct1.CloudCoverFrac != sampleOct1PriorWaterYear.CloudCoverFrac
            || sampleOct1.RelativeHumidityFrac != sampleOct1PriorWaterYear.RelativeHumidityFrac
            || sampleOct1.WindSpeedMps != sampleOct1PriorWaterYear.WindSpeedMps
            || sampleOct1.AirTempC != sampleOct1PriorWaterYear.AirTempC;
        Assert.True(oct1DiffersFromPriorWaterYear,
            "Expected Day -212 (Oct 1) and Day -577 (prior water-year Oct 1) to produce distinct synoptic weather.");

        bool oct1DiffersFromSlotZero =
            sampleOct1.CloudCoverFrac != sampleSlotZero.CloudCoverFrac
            || sampleOct1.RelativeHumidityFrac != sampleSlotZero.RelativeHumidityFrac
            || sampleOct1.WindSpeedMps != sampleSlotZero.WindSpeedMps;
        Assert.True(oct1DiffersFromSlotZero,
            "Expected negative-slot weather (Oct 1, slot -368) to differ from slot 0 weather.");

        // 3. Seasonal physics over negative pre-Day-0 year.
        double priorJanSumC = 0.0;
        double priorJulSumC = 0.0;
        double priorOctSumC = 0.0;
        int samplesPerMonth = 30 * 4;
        for (int i = 0; i < samplesPerMonth; i++)
        {
            double dayOffset = i * 0.25;
            priorJanSumC += weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromDays(-485.0 + dayOffset)).AirTempC.Celsius().ToDisplayDouble();
            priorJulSumC += weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromDays(-304.0 + dayOffset)).AirTempC.Celsius().ToDisplayDouble();
            priorOctSumC += weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromDays(-212.0 + dayOffset)).AirTempC.Celsius().ToDisplayDouble();
        }
        double priorJanMeanC = priorJanSumC / samplesPerMonth;
        double priorJulMeanC = priorJulSumC / samplesPerMonth;
        double priorOctMeanC = priorOctSumC / samplesPerMonth;
        Assert.InRange(priorJanMeanC, -12.0, -4.5);
        Assert.InRange(priorJulMeanC, 7.5, 15.0);
        Assert.True(priorOctMeanC > priorJanMeanC + 5.0 && priorOctMeanC < priorJulMeanC - 3.0,
            $"Expected prior-year Oct mean ({priorOctMeanC:F2} C) between Jan ({priorJanMeanC:F2} C) and Jul ({priorJulMeanC:F2} C).");

        // 4. Smooth C0 transition across Day -1 -> Day 0 -> Day +1 and slotIdx -1 -> 0 -> +1.
        var janStart = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(1.0),
            startHourOfDay: HourOfDay.Hours(0.0));
        RockiesWeatherSample prevSample = janStart.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromDays(-1.0));
        double maxTempJumpC = 0.0;
        double maxCloudJumpFrac = 0.0;
        double maxRhJumpFrac = 0.0;
        double maxWindJumpMps = 0.0;
        int total5MinSteps = 48 * 12;
        for (int step = 1; step <= total5MinSteps; step++)
        {
            WorldTimeSeconds t = WorldTimeSeconds.FromDays(-1.0) + WorldSeconds.Seconds(step * 300.0);
            RockiesWeatherSample curSample = janStart.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, t);
            maxTempJumpC = Math.Max(maxTempJumpC, Math.Abs((curSample.AirTempC - prevSample.AirTempC).ToDisplayDouble()));
            maxCloudJumpFrac = Math.Max(maxCloudJumpFrac, Math.Abs((curSample.CloudCoverFrac - prevSample.CloudCoverFrac).ToDisplayDouble()));
            maxRhJumpFrac = Math.Max(maxRhJumpFrac, Math.Abs((curSample.RelativeHumidityFrac - prevSample.RelativeHumidityFrac).ToDisplayDouble()));
            maxWindJumpMps = Math.Max(maxWindJumpMps, Math.Abs((curSample.WindSpeedMps.Mps() - prevSample.WindSpeedMps.Mps()).ToDisplayDouble()));
            prevSample = curSample;
        }
        Assert.True(maxTempJumpC < 0.8, $"Discontinuity in temperature across Day -1..+1: max 5-min jump {maxTempJumpC:F3} C.");
        Assert.True(maxCloudJumpFrac < 0.25, $"Discontinuity in cloud cover across Day -1..+1: max 5-min jump {maxCloudJumpFrac:F3}.");
        Assert.True(maxRhJumpFrac < 0.25, $"Discontinuity in RH across Day -1..+1: max 5-min jump {maxRhJumpFrac:F3}.");
        Assert.True(maxWindJumpMps < 3.5, $"Discontinuity in wind across Day -1..+1: max 5-min jump {maxWindJumpMps:F3} m/s.");

        // Exact boundary continuity across t = 0 (slot -1 -> slot 0).
        RockiesWeatherSample justBeforeZero = janStart.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Seconds(-1.0));
        RockiesWeatherSample justAfterZero = janStart.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Seconds(1.0));
        Assert.True(Math.Abs((justAfterZero.AirTempC - justBeforeZero.AirTempC).ToDisplayDouble()) < 0.05);
        Assert.True(Math.Abs((justAfterZero.CloudCoverFrac - justBeforeZero.CloudCoverFrac).ToDisplayDouble()) < 0.01);
        Assert.True(Math.Abs((justAfterZero.RelativeHumidityFrac - justBeforeZero.RelativeHumidityFrac).ToDisplayDouble()) < 0.01);
        Assert.True(Math.Abs((justAfterZero.WindSpeedMps.Mps() - justBeforeZero.WindSpeedMps.Mps()).ToDisplayDouble()) < 0.05);

        // 5. Stateless SampleAt matches live Advance snapshot on Day >= 0 (spring non-convective night).
        var live = new RockiesWeatherModel(
            seed: 42, baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(121.0), startHourOfDay: HourOfDay.Hours(7.0));
        live.Advance(Second.Create(18.0 * 3600.0));
        RockiesWeatherSample statelessSample = live.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromHours(18.0));
        Assert.Equal(live.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble(), statelessSample.AirTempC.Celsius().ToDisplayDouble(), 9);
        Assert.Equal(live.CloudCoverFrac.ToDisplayDouble(), statelessSample.CloudCoverFrac.ToDisplayDouble(), 9);
        Assert.Equal(live.RelativeHumidityFrac.ToDisplayDouble(), statelessSample.RelativeHumidityFrac.ToDisplayDouble(), 9);
        Assert.Equal(
            live.SampleSlopeSolarIrradianceWPerM2(Fraction.Zero, Fraction.One, Fraction.Zero, C1ElevMeters).WPerM2().ToDisplayDouble(),
            statelessSample.SolarRadiationWPerM2.WPerM2().ToDisplayDouble(),
            9);
        Assert.Equal(live.CurrentPrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), statelessSample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), 9);
    }

    [Fact]
    public void SignedTimeParallelDeterminism_MatchesAcrossSequentialReversedAndParallelQueries()
    {
        var weather = new RockiesWeatherModel(
            seed: 777,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(121.0),
            startHourOfDay: HourOfDay.Hours(6.0));

        const int count = 64;
        var xs = new Meter[count];
        var zs = new Meter[count];
        var elevs = new Meter[count];
        var times = new WorldTimeSeconds[count];
        var sequentialSamples = new RockiesWeatherSample[count];
        var reversedSamples = new RockiesWeatherSample[count];
        var parallelSamples = new RockiesWeatherSample[count];

        for (int i = 0; i < count; i++)
        {
            xs[i] = Meter.Create((i - 32) * 350.0);
            zs[i] = Meter.Create(((i * 7) % 41 - 20) * 420.0);
            elevs[i] = Meter.Create(2650.0 + (i % 18) * 100.0);
            times[i] = WorldTimeSeconds.FromDays(-365.0 + i * 7.625);
        }

        for (int i = 0; i < count; i++)
            sequentialSamples[i] = weather.SampleAt(xs[i], zs[i], elevs[i], times[i]);

        for (int i = count - 1; i >= 0; i--)
            reversedSamples[i] = weather.SampleAt(xs[i], zs[i], elevs[i], times[i]);

        Parallel.For(0, count, i =>
        {
            parallelSamples[i] = weather.SampleAt(xs[i], zs[i], elevs[i], times[i]);
        });

        for (int i = 0; i < count; i++)
        {
            Assert.Equal(sequentialSamples[i].AirTempC, reversedSamples[i].AirTempC);
            Assert.Equal(sequentialSamples[i].AirTempC, parallelSamples[i].AirTempC);
            Assert.Equal(sequentialSamples[i].StationPressureKpa, parallelSamples[i].StationPressureKpa);
            Assert.Equal(sequentialSamples[i].SeaLevelPressureKpa, parallelSamples[i].SeaLevelPressureKpa);
            Assert.Equal(sequentialSamples[i].PressureTendencyKpaPerHour, parallelSamples[i].PressureTendencyKpaPerHour);
            Assert.Equal(sequentialSamples[i].WindSpeedMps, parallelSamples[i].WindSpeedMps);
            Assert.Equal(sequentialSamples[i].PrecipRateMmPerHour, parallelSamples[i].PrecipRateMmPerHour);
            Assert.Equal(sequentialSamples[i].GraupelFrac, parallelSamples[i].GraupelFrac);
            Assert.Equal(sequentialSamples[i].FrontPhase, parallelSamples[i].FrontPhase);
            Assert.Equal(sequentialSamples[i].ConvectiveStage, parallelSamples[i].ConvectiveStage);
            Assert.Equal(sequentialSamples[i].OutflowGustFrontSpeedMps, parallelSamples[i].OutflowGustFrontSpeedMps);
            Assert.Equal(sequentialSamples[i].ColdPoolTempDeltaC, parallelSamples[i].ColdPoolTempDeltaC);
        }
    }

    [Fact]
    public void FrontRangeAslScaling_WindSpeedupHydrostaticPressureAndTendencyGuards()
    {
        Assert.Equal(2400.0, RockiesWeatherModel.SnowpackTableMinElevAslMeters.Meters().ToDisplayDouble(), 6);
        Assert.Equal(4400.0, RockiesWeatherModel.SnowpackTableMaxElevAslMeters.Meters().ToDisplayDouble(), 6);

        Assert.Equal(0.88, RockiesWeatherModel.ComputeAltitudeWindScale(Meter.Create(2650.0)).ToDisplayDouble(), 6);
        Assert.Equal(1.00, RockiesWeatherModel.ComputeAltitudeWindScale(C1ElevMeters).ToDisplayDouble(), 6);
        Assert.Equal(1.55, RockiesWeatherModel.ComputeAltitudeWindScale(D1ElevMeters).ToDisplayDouble(), 6);
        Assert.Equal(1.85, RockiesWeatherModel.ComputeAltitudeWindScale(Meter.Create(4350.0)).ToDisplayDouble(), 6);

        PressureKpa standardSeaLevelPressure = PressureKpa.Kpa(101.325);
        double valleyPressureKpa = RockiesWeatherModel.ComputeStationPressureKpa(standardSeaLevelPressure, Meter.Create(2650.0), TempC.C(4.0)).Kpa().ToDisplayDouble();
        double c1PressureKpa = RockiesWeatherModel.ComputeStationPressureKpa(standardSeaLevelPressure, C1ElevMeters, TempC.C(1.5)).Kpa().ToDisplayDouble();
        double d1PressureKpa = RockiesWeatherModel.ComputeStationPressureKpa(standardSeaLevelPressure, D1ElevMeters, TempC.C(-3.2)).Kpa().ToDisplayDouble();
        double peakPressureKpa = RockiesWeatherModel.ComputeStationPressureKpa(standardSeaLevelPressure, Meter.Create(4350.0), TempC.C(-7.0)).Kpa().ToDisplayDouble();
        Assert.InRange(valleyPressureKpa, 72.0, 76.0);
        Assert.InRange(c1PressureKpa, 69.0, 72.5);
        Assert.InRange(d1PressureKpa, 63.0, 66.5);
        Assert.InRange(peakPressureKpa, 58.0, 62.0);
        Assert.True(valleyPressureKpa > c1PressureKpa && c1PressureKpa > d1PressureKpa && d1PressureKpa > peakPressureKpa);

        PressureTendencyKpaPerHour fall = PressureTendencyKpaPerHour.FromDelta(
            PressureKpa.Kpa(100.1), PressureKpa.Kpa(100.7), WorldHours.Hours(3.0));
        Assert.Equal(-0.2, fall.KpaPerHour().ToDisplayDouble(), 6);
        Assert.Equal(-2.0, fall.HpaPerHour().ToDisplayDouble(), 6);
        Assert.Equal(-0.6, (fall * WorldHours.Hours(3.0)).ToDisplayDouble(), 6);
        Assert.Throws<ArgumentOutOfRangeException>(() => PressureTendencyKpaPerHour.KpaPerHour(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PressureTendencyKpaPerHour.KpaPerHour(double.PositiveInfinity));

        var overrideModel = new RockiesWeatherModel(
            seed: 42, baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.ChinookWindstorm,
        };
        RockiesWeatherSample c1Sample = overrideModel.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Zero);
        RockiesWeatherSample d1Sample = overrideModel.SampleAt(Meter.Zero, Meter.Zero, D1ElevMeters, WorldTimeSeconds.Zero);
        Assert.Equal(1.55, (d1Sample.WindSpeedMps / c1Sample.WindSpeedMps).ToDisplayDouble(), 6);
        Assert.False(overrideModel.TryFindNextColdFrontPassageTime(
            WorldTimeSeconds.Zero, WorldSeconds.Seconds(30.0 * 86400.0), out _));
    }

    [Fact]
    public void Oct1SeedDrivenSnowpackLut_ExtendsTo2400mAndVariesBySeed()
    {
        var seedA = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(60.0), // March 1 — deep winter/early spring across full elevation span
            startHourOfDay: HourOfDay.Hours(12.0));
        var seedB = new RockiesWeatherModel(
            seed: 1337,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(60.0),
            startHourOfDay: HourOfDay.Hours(12.0));

        int tableLength = RockiesWeatherModel.SnowpackTableElevBands * RockiesWeatherModel.SnowpackTableChannels;
        var tableA = new Meter[tableLength];
        var tableB = new Meter[tableLength];
        seedA.FillSnowpackLutSweMeters(tableA);
        seedB.FillSnowpackLutSweMeters(tableB);

        // Band 0 (2,400 m ASL) holds non-zero winter snowpack and top alpine band (4,400 m) holds strictly deeper snowpack.
        Meter lowBandA = tableA[0];
        Meter highBandA = tableA[(RockiesWeatherModel.SnowpackTableElevBands - 1) * RockiesWeatherModel.SnowpackTableChannels];
        Assert.True(lowBandA > Meter.Create(0.02),
            $"Expected non-trivial March 1 snowpack SWE at 2,400 m ASL (band 0), got {lowBandA}.");
        Assert.True(highBandA > lowBandA * Fraction.Of(1.5),
            $"Expected 4,400 m alpine snowpack ({highBandA}) >> 2,400 m foothills ({lowBandA}).");

        // Different world seeds integrate distinct Oct-1 synoptic storm histories into distinct snowpack tables.
        double maxSeedDiffMeters = 0.0;
        for (int i = 0; i < tableLength; i++)
        {
            double diffMeters = Math.Abs((tableA[i] - tableB[i]).Meters().ToDisplayDouble());
            if (diffMeters > maxSeedDiffMeters) maxSeedDiffMeters = diffMeters;
        }
        Assert.True(maxSeedDiffMeters > 0.02,
            $"Expected worldSeed-driven Oct-1 snowpack integration to produce distinct SWE across seeds (maxDiff={maxSeedDiffMeters:F4} m).");
    }

    [Fact]
    public void CreateAutoBaselineClone_SkipSnowpackLut_MatchesSampleAtAndGuardsSnowpackMethods()
    {
        var source = new RockiesWeatherModel(
            seed: 777,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(32.0),
            startHourOfDay: HourOfDay.Hours(9.0))
        {
            Override = RockiesWeatherOverride.ChinookWindstorm,
        };
        source.Advance(Second.Create(7200.0));

        RockiesWeatherModel fullClone = source.CreateAutoBaselineClone(skipSnowpackLut: false);
        RockiesWeatherModel fastClone = source.CreateAutoBaselineClone(skipSnowpackLut: true);

        Assert.Equal(RockiesWeatherOverride.Auto, fastClone.Override);
        Assert.Equal(fullClone.CurrentRegime, fastClone.CurrentRegime);

        var probePoints = new (Meter X, Meter Z, Meter Elev, WorldTimeSeconds Time, Fraction Nx, Fraction Ny, Fraction Nz)[]
        {
            (Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Zero, Fraction.Zero, Fraction.One, Fraction.Zero),
            (Meter.Create(420.0), Meter.Create(-310.0), Meter.Create(2800.0), WorldTimeSeconds.Seconds(14400.0), Fraction.Of(0.20), Fraction.Of(0.96), Fraction.Of(-0.15)),
            (Meter.Create(-650.0), Meter.Create(510.0), D1ElevMeters, WorldTimeSeconds.Seconds(172800.0), Fraction.Of(-0.18), Fraction.Of(0.97), Fraction.Of(0.16)),
            (Meter.Create(150.0), Meter.Create(200.0), Meter.Create(3350.0), WorldTimeSeconds.Seconds(864000.0), Fraction.Zero, Fraction.One, Fraction.Zero),
        };

        foreach (var p in probePoints)
        {
            RockiesWeatherSample expected = fullClone.SampleAt(p.X, p.Z, p.Elev, p.Time, p.Nx, p.Ny, p.Nz);
            RockiesWeatherSample actual = fastClone.SampleAt(p.X, p.Z, p.Elev, p.Time, p.Nx, p.Ny, p.Nz);

            Assert.Equal(expected.AirTempC.Celsius().ToDisplayDouble(), actual.AirTempC.Celsius().ToDisplayDouble(), 10);
            Assert.Equal(expected.RelativeHumidityFrac.ToDisplayDouble(), actual.RelativeHumidityFrac.ToDisplayDouble(), 10);
            Assert.Equal(expected.SolarRadiationWPerM2.WPerM2().ToDisplayDouble(), actual.SolarRadiationWPerM2.WPerM2().ToDisplayDouble(), 10);
            Assert.Equal(expected.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), actual.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble(), 10);
            Assert.Equal(expected.RainRateMmPerHour.MmPerHour().ToDisplayDouble(), actual.RainRateMmPerHour.MmPerHour().ToDisplayDouble(), 10);
            Assert.Equal(expected.SnowSweRateMmPerHour.MmPerHour().ToDisplayDouble(), actual.SnowSweRateMmPerHour.MmPerHour().ToDisplayDouble(), 10);
            Assert.Equal(expected.WindSpeedMps.Mps().ToDisplayDouble(), actual.WindSpeedMps.Mps().ToDisplayDouble(), 10);
            Assert.Equal(expected.CloudCoverFrac.ToDisplayDouble(), actual.CloudCoverFrac.ToDisplayDouble(), 10);
            Assert.Equal(expected.StationPressureKpa.Kpa().ToDisplayDouble(), actual.StationPressureKpa.Kpa().ToDisplayDouble(), 10);
            Assert.Equal(expected.SurfaceWindDirXFrac.ToDisplayDouble(), actual.SurfaceWindDirXFrac.ToDisplayDouble(), 10);
            Assert.Equal(expected.SurfaceWindDirZFrac.ToDisplayDouble(), actual.SurfaceWindDirZFrac.ToDisplayDouble(), 10);
        }

        int tableLength = RockiesWeatherModel.SnowpackTableElevBands * RockiesWeatherModel.SnowpackTableChannels;
        Assert.Throws<InvalidOperationException>(() =>
            fastClone.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero));
        Assert.Throws<InvalidOperationException>(() =>
            fastClone.FillSnowpackLutSweMeters(new Meter[tableLength]));
        Assert.Throws<InvalidOperationException>(() =>
            fastClone.SampleLiquidInputMmPerHour(C1ElevMeters));
        Assert.Throws<InvalidOperationException>(() =>
            fastClone.Advance(Second.Create(900.0)));
        Assert.Throws<InvalidOperationException>(() =>
            fastClone.Advance(Second.Create(900.0), TempDeltaC.DeltaC(1.0)));
    }
}
