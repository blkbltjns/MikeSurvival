using System;
using System.Collections.Generic;
using Xunit;

namespace DynamicWater.Sim.Tests;

public sealed class RockiesAnnualWeatherTests
{
    private const double C1ElevMeters = 3022.0;
    private const double D1ElevMeters = 3739.0;

    [Fact]
    public void AnnualTemperatureCycle_MatchesNiwotRidgeWinterSummerAndLapse()
    {
        var weather = new RockiesAnnualWeather(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 1.0, startHourOfDay: 0.0);

        double janSumC1 = 0.0;
        double janSumD1 = 0.0;
        int janSamples = 0;

        double julSumC1 = 0.0;
        double julSumD1 = 0.0;
        int julSamples = 0;

        for (int hour = 0; hour < 365 * 24; hour++)
        {
            double doy = weather.DayOfYear;
            double c1Temp = weather.SampleAirTempC(C1ElevMeters);
            double d1Temp = weather.SampleAirTempC(D1ElevMeters);

            if (doy >= 1.0 && doy < 32.0)
            {
                janSumC1 += c1Temp;
                janSumD1 += d1Temp;
                janSamples++;
            }
            else if (doy >= 182.0 && doy < 213.0)
            {
                julSumC1 += c1Temp;
                julSumD1 += d1Temp;
                julSamples++;
            }

            weather.Advance(3600.0);
        }

        double janMeanC1 = janSumC1 / janSamples;
        double janMeanD1 = janSumD1 / janSamples;
        double julMeanC1 = julSumC1 / julSamples;
        double julMeanD1 = julSumD1 / julSamples;

        Assert.InRange(janMeanC1, -11.5, -5.5);
        Assert.InRange(julMeanC1, 8.5, 14.5);

        double janLapseDiff = janMeanC1 - janMeanD1;
        double julLapseDiff = julMeanC1 - julMeanD1;
        Assert.InRange(janLapseDiff, 4.0, 5.5);
        Assert.InRange(julLapseDiff, 4.0, 5.5);

        // Clear spring day swings across freezing (below 0 C at 05:00 dawn, above +5 C at 15:00 afternoon).
        var springWeather = new RockiesAnnualWeather(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 105.0, startHourOfDay: 5.0);
        springWeather.Override = AnnualWeatherOverride.ClearWarm;
        double dawnTempC = springWeather.SampleAirTempC(C1ElevMeters);
        springWeather.Advance(10.0 * 3600.0); // 15:00
        double afternoonTempC = springWeather.SampleAirTempC(C1ElevMeters);

        Assert.True(dawnTempC < 0.0, $"Expected clear spring dawn below freezing, got {dawnTempC:F2} C");
        Assert.True(afternoonTempC > 5.0, $"Expected clear spring afternoon > +5 C, got {afternoonTempC:F2} C");
        Assert.True(afternoonTempC - dawnTempC >= 9.0, $"Expected large diurnal swing >= 9 C, got {afternoonTempC - dawnTempC:F2} C");
    }

    [Fact]
    public void SolarGeometry_PeaksHigherInSummerThanWinterAndHeatsSouthSlopesMoreThanNorth()
    {
        // Summer solstice (DOY 172) at solar noon 12:00.
        var summer = new RockiesAnnualWeather(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 172.0, startHourOfDay: 12.0);
        summer.Override = AnnualWeatherOverride.ClearWarm;
        double summerNoonHoriz = summer.SampleSlopeSolarWPerM2(0.0, 1.0, 0.0, C1ElevMeters);
        double summerSouthSlope = summer.SampleSlopeSolarWPerM2(0.0, 0.8660254, 0.5, C1ElevMeters);
        double summerNorthSlope = summer.SampleSlopeSolarWPerM2(0.0, 0.8660254, -0.5, C1ElevMeters);

        // Winter solstice (DOY 355) at solar noon 12:00.
        var winter = new RockiesAnnualWeather(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 355.0, startHourOfDay: 12.0);
        winter.Override = AnnualWeatherOverride.ClearWarm;
        double winterNoonHoriz = winter.SampleSlopeSolarWPerM2(0.0, 1.0, 0.0, C1ElevMeters);
        double winterSouthSlope = winter.SampleSlopeSolarWPerM2(0.0, 0.8660254, 0.5, C1ElevMeters);
        double winterNorthSlope = winter.SampleSlopeSolarWPerM2(0.0, 0.8660254, -0.5, C1ElevMeters);

        Assert.True(summerNoonHoriz > 950.0, $"Expected summer midday horizontal irradiance > 950 W/m^2, got {summerNoonHoriz:F1}");
        Assert.True(summerNoonHoriz > winterNoonHoriz + 350.0,
            $"Expected summer midday ({summerNoonHoriz:F1}) >> winter midday ({winterNoonHoriz:F1})");
        Assert.True(summerSouthSlope > summerNorthSlope,
            $"Expected south-facing slope ({summerSouthSlope:F1}) > north-facing ({summerNorthSlope:F1}) in summer");
        Assert.True(winterSouthSlope > winterNorthSlope * 1.5,
            $"Expected south-facing slope ({winterSouthSlope:F1}) >> north-facing ({winterNorthSlope:F1}) in winter");

        // Midnight solar irradiance must be exactly 0.
        winter.Advance(12.0 * 3600.0);
        Assert.Equal(0.0, winter.SampleSlopeSolarWPerM2(0.0, 1.0, 0.0, C1ElevMeters));
    }

    [Fact]
    public void JenningsRainSnowPartition_ShiftsWarmerInDryAirAndSplitsValleyRainFromRidgeSnow()
    {
        var weather = new RockiesAnnualWeather(seed: 42, baseElevAslMeters: C1ElevMeters);

        // At 2.0 C: dry air (RH 25%, T50 ~ 3.2 C) keeps precip mostly snow; humid air (RH 90%, T50 ~ 1.58 C) shifts to mostly rain.
        double dryAt2C = weather.SampleRainFrac(2.0, 0.25);
        double humidAt2C = weather.SampleRainFrac(2.0, 0.90);
        Assert.True(dryAt2C < 0.2, $"Expected dry air at 2 C to be mostly snow, got rainFrac={dryAt2C:F2}");
        Assert.True(humidAt2C > 0.65, $"Expected humid air at 2 C to be mostly rain, got rainFrac={humidAt2C:F2}");

        // Spring storm: lower valley (2,500 m) receives rain while high alpine ridge (3,739 m) receives snow.
        weather.Reset(startDayOfYear: 125.0, startHourOfDay: 14.0);
        weather.Override = AnnualWeatherOverride.SpringUpslopeStorm;

        WeatherCellSample valley = weather.SampleCell(2500.0, 0.0, 1.0, 0.0);
        WeatherCellSample ridge = weather.SampleCell(D1ElevMeters, 0.0, 1.0, 0.0);

        Assert.True(valley.RainFrac > 0.85, $"Expected valley rain at 2,500 m (T={valley.AirTempC:F2} C), got rainFrac={valley.RainFrac:F2}");
        Assert.True(ridge.RainFrac < 0.15, $"Expected ridge snow at 3,739 m (T={ridge.AirTempC:F2} C), got rainFrac={ridge.RainFrac:F2}");
        Assert.True(valley.RainMetersPerSec > ridge.RainMetersPerSec);
        Assert.True(ridge.SnowSweMetersPerSec > valley.SnowSweMetersPerSec);
    }

    [Fact]
    public void MultiYearPrecipitation_ProducesAllFourSeasonsIncludingSummerAfternoonMonsoonsAndWinterSnowpack()
    {
        var weather = new RockiesAnnualWeather(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 1.0, startHourOfDay: 0.0);

        var seasonsSeen = new HashSet<RockiesSeason>();
        double totalPrecipMm = 0.0;
        double winterPrecipMm = 0.0;
        double winterSnowMm = 0.0;
        double springPrecipMm = 0.0;
        double summerPrecipMm = 0.0;
        double autumnPrecipMm = 0.0;

        double summerAfternoonPrecipMm = 0.0;
        double summerMorningPrecipMm = 0.0;
        int monsoonHours = 0;

        for (int hour = 0; hour < 365 * 24; hour++)
        {
            seasonsSeen.Add(weather.Season);
            WeatherCellSample cell = weather.SampleCell(C1ElevMeters, 0.0, 1.0, 0.0);
            double hourTotalMm = cell.PrecipTotalMetersPerSec * 3_600_000.0;
            double hourSnowMm = cell.SnowSweMetersPerSec * 3_600_000.0;

            totalPrecipMm += hourTotalMm;

            switch (weather.Season)
            {
                case RockiesSeason.Winter:
                    winterPrecipMm += hourTotalMm;
                    winterSnowMm += hourSnowMm;
                    break;
                case RockiesSeason.Spring:
                    springPrecipMm += hourTotalMm;
                    break;
                case RockiesSeason.Summer:
                    summerPrecipMm += hourTotalMm;
                    if (weather.HourOfDay >= 12.0 && weather.HourOfDay <= 19.0)
                        summerAfternoonPrecipMm += hourTotalMm;
                    else if (weather.HourOfDay >= 5.0 && weather.HourOfDay < 12.0)
                        summerMorningPrecipMm += hourTotalMm;
                    if (weather.CurrentRegime == AnnualWeatherRegime.SummerMonsoonStorm)
                    {
                        monsoonHours++;
                        Assert.InRange(weather.HourOfDay, 12.0, 19.0);
                    }
                    break;
                case RockiesSeason.Autumn:
                    autumnPrecipMm += hourTotalMm;
                    break;
            }

            weather.Advance(3600.0);
        }

        Assert.Equal(2, weather.YearNumber);
        Assert.Equal(4, seasonsSeen.Count);
        Assert.InRange(totalPrecipMm, 550.0, 1200.0);

        double winterSnowFrac = winterPrecipMm > 0.0 ? winterSnowMm / winterPrecipMm : 0.0;
        Assert.True(winterSnowFrac > 0.70, $"Expected winter snow fraction > 0.70 at 3,022 m, got {winterSnowFrac:F2}");

        Assert.True(monsoonHours >= 3, $"Expected multiple summer afternoon monsoon detections, got {monsoonHours}");
        Assert.True(summerAfternoonPrecipMm > summerMorningPrecipMm * 3.0,
            $"Expected summer afternoon precip ({summerAfternoonPrecipMm:F1} mm) >> morning ({summerMorningPrecipMm:F1} mm)");

        Assert.True(autumnPrecipMm < springPrecipMm,
            $"Expected autumn ({autumnPrecipMm:F1} mm) drier than spring ({springPrecipMm:F1} mm)");
        Assert.True(autumnPrecipMm < summerPrecipMm,
            $"Expected autumn ({autumnPrecipMm:F1} mm) drier than summer ({summerPrecipMm:F1} mm)");
    }

    [Fact]
    public void SnowBulkDensity_ProgressesFromWinterToRipeSpringPerSturm2010()
    {
        var weather = new RockiesAnnualWeather(seed: 42, baseElevAslMeters: C1ElevMeters);

        double earlyWinterDensity = weather.ComputeSnowBulkDensityKgPerM3(snowDepthMeters: 0.40, dayOfYear: 320.0, airTempC: -6.0);
        double midWinterDensity = weather.ComputeSnowBulkDensityKgPerM3(snowDepthMeters: 0.90, dayOfYear: 20.0, airTempC: -8.0);
        double lateWinterDensity = weather.ComputeSnowBulkDensityKgPerM3(snowDepthMeters: 1.30, dayOfYear: 75.0, airTempC: -3.0);
        double ripeSpringDensity = weather.ComputeSnowBulkDensityKgPerM3(snowDepthMeters: 1.20, dayOfYear: 145.0, airTempC: 6.0);

        Assert.InRange(RockiesAnnualWeather.FreshSnowDensityKgPerM3, 50.0, 100.0);
        Assert.InRange(earlyWinterDensity, 220.0, 260.0);
        Assert.True(midWinterDensity > earlyWinterDensity,
            $"Expected mid-winter density ({midWinterDensity:F1}) > early winter ({earlyWinterDensity:F1})");
        Assert.True(lateWinterDensity > midWinterDensity,
            $"Expected late-winter density ({lateWinterDensity:F1}) > mid-winter ({midWinterDensity:F1})");
        Assert.InRange(ripeSpringDensity, 400.0, 500.0);
        Assert.True(ripeSpringDensity > lateWinterDensity,
            $"Expected ripe spring density ({ripeSpringDensity:F1}) > late winter ({lateWinterDensity:F1})");
    }
}
