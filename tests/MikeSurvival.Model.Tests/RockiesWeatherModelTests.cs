using System;
using System.Threading.Tasks;

namespace MikeSurvival.Model.Tests;

public sealed class RockiesWeatherModelTests
{
    private static readonly Meter C1ElevMeters = Meter.Create(3022.0);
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
            double doy = weather.DayOfYear.ToDisplayDouble();
            double c1Temp = weather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();
            double d1Temp = weather.SampleAirTempC(D1ElevMeters).Celsius().ToDisplayDouble();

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
            startHourOfDay: HourOfDay.Hours(5.0));
        springWeather.Override = RockiesWeatherOverride.ClearWarm;
        double dawnTempC = springWeather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();
        springWeather.Advance(Second.Create(10.0 * 3600.0));
        double afternoonTempC = springWeather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();

        Assert.True(dawnTempC < 0.0, $"Expected clear spring dawn below freezing, got {dawnTempC:F2} C");
        Assert.True(afternoonTempC > 5.0, $"Expected clear spring afternoon > +5 C, got {afternoonTempC:F2} C");
        Assert.True(afternoonTempC - dawnTempC >= 9.0, $"Expected large diurnal swing >= 9 C, got {afternoonTempC - dawnTempC:F2} C");
    }

    [Fact]
    public void SolarGeometry_PeaksHigherInSummerThanWinterAndHeatsSouthSlopesMoreThanNorth()
    {
        var summer = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(172.0), startHourOfDay: HourOfDay.Hours(12.0));
        summer.Override = RockiesWeatherOverride.ClearWarm;
        double summerNoonHoriz = summer.SampleSlopeSolarWPerM2(Fraction.Zero, Fraction.One, Fraction.Zero, C1ElevMeters).ToDisplayDouble();
        double summerSouthSlope = summer.SampleSlopeSolarWPerM2(Fraction.Zero, Fraction.Of(0.8660254), Fraction.Of(0.5), C1ElevMeters).ToDisplayDouble();
        double summerNorthSlope = summer.SampleSlopeSolarWPerM2(Fraction.Zero, Fraction.Of(0.8660254), Fraction.Of(-0.5), C1ElevMeters).ToDisplayDouble();

        var winter = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(355.0), startHourOfDay: HourOfDay.Hours(12.0));
        winter.Override = RockiesWeatherOverride.ClearWarm;
        double winterNoonHoriz = winter.SampleSlopeSolarWPerM2(Fraction.Zero, Fraction.One, Fraction.Zero, C1ElevMeters).ToDisplayDouble();
        double winterSouthSlope = winter.SampleSlopeSolarWPerM2(Fraction.Zero, Fraction.Of(0.8660254), Fraction.Of(0.5), C1ElevMeters).ToDisplayDouble();
        double winterNorthSlope = winter.SampleSlopeSolarWPerM2(Fraction.Zero, Fraction.Of(0.8660254), Fraction.Of(-0.5), C1ElevMeters).ToDisplayDouble();

        Assert.True(summerNoonHoriz > 950.0, $"Expected summer midday horizontal irradiance > 950 W/m^2, got {summerNoonHoriz:F1}");
        Assert.True(summerNoonHoriz > winterNoonHoriz + 350.0,
            $"Expected summer midday ({summerNoonHoriz:F1}) >> winter midday ({winterNoonHoriz:F1})");
        Assert.True(summerSouthSlope > summerNorthSlope,
            $"Expected south-facing slope ({summerSouthSlope:F1}) > north-facing ({summerNorthSlope:F1}) in summer");
        Assert.True(winterSouthSlope > winterNorthSlope * 1.5,
            $"Expected south-facing slope ({winterSouthSlope:F1}) >> north-facing ({winterNorthSlope:F1}) in winter");

        winter.Advance(Second.Create(12.0 * 3600.0));
        Assert.Equal(0.0, winter.SampleSlopeSolarWPerM2(Fraction.Zero, Fraction.One, Fraction.Zero, C1ElevMeters).ToDisplayDouble());
    }

    [Fact]
    public void JenningsRainSnowPartition_ShiftsWarmerInDryAirAndSplitsValleyRainFromRidgeSnow()
    {
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters);

        double dryAt2C = weather.SampleRainFrac(TempC.C(2.0), Fraction.Of(0.25)).ToDisplayDouble();
        double humidAt2C = weather.SampleRainFrac(TempC.C(2.0), Fraction.Of(0.90)).ToDisplayDouble();
        Assert.True(dryAt2C < 0.2, $"Expected dry air at 2 C to be mostly snow, got rainFrac={dryAt2C:F2}");
        Assert.True(humidAt2C > 0.65, $"Expected humid air at 2 C to be mostly rain, got rainFrac={humidAt2C:F2}");

        weather.Reset(startDayOfYear: Fraction.Of(125.0), startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.SpringUpslopeStorm;

        RockiesWeatherSample valley = weather.SampleCell(Meter.Create(2500.0), Fraction.Zero, Fraction.One, Fraction.Zero);
        RockiesWeatherSample ridge = weather.SampleCell(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero);

        Assert.True(valley.RainFrac.ToDisplayDouble() > 0.85);
        Assert.True(ridge.RainFrac.ToDisplayDouble() < 0.15);
        Assert.True(valley.RainRateMmPerHour > ridge.RainRateMmPerHour);
        Assert.True(ridge.SnowSweRateMmPerHour > valley.SnowSweRateMmPerHour);
    }

    [Fact]
    public void MultiYearPrecipitation_ProducesAllFourSeasonsIncludingSummerAfternoonMonsoonsAndWinterSnowpack()
    {
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(1.0), startHourOfDay: HourOfDay.Hours(0.0));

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

        Second oneHour = Second.Create(3600.0);
        for (int hour = 0; hour < 365 * 24; hour++)
        {
            seasonsSeen.Add(weather.Season);
            RockiesWeatherSample cell = weather.SampleCell(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero);
            double hourTotalMm = cell.PrecipRateMmPerHour.ToDisplayDouble();
            double hourSnowMm = cell.SnowSweRateMmPerHour.ToDisplayDouble();
            double hourOfDay = weather.HourOfDay.Hours().ToDisplayDouble();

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
                    if (hourOfDay >= 12.0 && hourOfDay <= 19.0)
                        summerAfternoonPrecipMm += hourTotalMm;
                    else if (hourOfDay >= 5.0 && hourOfDay < 12.0)
                        summerMorningPrecipMm += hourTotalMm;
                    if (weather.CurrentRegime == RockiesWeatherRegime.SummerMonsoonStorm)
                    {
                        monsoonHours++;
                        Assert.InRange(hourOfDay, 12.0, 19.0);
                    }
                    break;
                case RockiesSeason.Autumn:
                    autumnPrecipMm += hourTotalMm;
                    break;
            }

            weather.Advance(oneHour);
        }

        Assert.Equal(2, weather.YearNumber);
        Assert.Equal(4, seasonsSeen.Count);
        Assert.InRange(totalPrecipMm, 550.0, 1200.0);

        double winterSnowFrac = winterPrecipMm > 0.0 ? winterSnowMm / winterPrecipMm : 0.0;
        Assert.True(winterSnowFrac > 0.70, $"Expected winter snow fraction > 0.70 at 3,022 m, got {winterSnowFrac:F2}");
        Assert.True(monsoonHours >= 3, $"Expected multiple summer afternoon monsoon detections, got {monsoonHours}");
        Assert.True(summerAfternoonPrecipMm > summerMorningPrecipMm * 3.0);
        Assert.True(autumnPrecipMm < springPrecipMm);
        Assert.True(autumnPrecipMm < summerPrecipMm);
    }

    [Fact]
    public void SnowBulkDensity_ProgressesFromWinterToRipeSpringPerSturm2010()
    {
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters);

        double earlyWinter = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.40), Fraction.Of(320.0), TempC.C(-6.0)).ToDisplayDouble();
        double midWinter = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.90), Fraction.Of(20.0), TempC.C(-8.0)).ToDisplayDouble();
        double lateWinter = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(1.30), Fraction.Of(75.0), TempC.C(-3.0)).ToDisplayDouble();
        double ripeSpring = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(1.20), Fraction.Of(145.0), TempC.C(6.0)).ToDisplayDouble();

        Assert.InRange(RockiesWeatherModel.FreshSnowDensityKgPerM3.KgPerM3().ToDisplayDouble(), 50.0, 100.0);
        Assert.InRange(earlyWinter, 220.0, 260.0);
        Assert.True(midWinter > earlyWinter);
        Assert.True(lateWinter > midWinter);
        Assert.InRange(ripeSpring, 400.0, 500.0);
        Assert.True(ripeSpring > lateWinter);
    }

    [Fact]
    public void SnowBulkDensity_IsContinuousAcrossAutumnBoundaryAndZeroDegreeMelt()
    {
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters);

        // Early autumn (DOY 230..273) treats new snow as fresh early-season pack with no jump at DOY 274.
        double sepFresh = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), Fraction.Of(250.0), TempC.C(-4.0)).ToDisplayDouble();
        double preOct = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), Fraction.Of(273.9), TempC.C(-4.0)).ToDisplayDouble();
        double postOct = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), Fraction.Of(274.1), TempC.C(-4.0)).ToDisplayDouble();
        Assert.InRange(sepFresh, 220.0, 260.0);
        Assert.True(Math.Abs(postOct - preOct) < 1.0, $"Discontinuity across DOY 274: {preOct:F2} -> {postOct:F2}");

        // Smooth ramp across [-1.5 C, +3.0 C] in spring melt season (no abrupt pop at 0 C).
        double belowZero = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.50), Fraction.Of(100.0), TempC.C(-0.05)).ToDisplayDouble();
        double aboveZero = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.50), Fraction.Of(100.0), TempC.C(0.05)).ToDisplayDouble();
        Assert.True(Math.Abs(aboveZero - belowZero) < 3.0,
            $"Abrupt jump across 0 C freeze/thaw: {belowZero:F2} -> {aboveZero:F2} kg/m^3");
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
            startHourOfDay: HourOfDay.Hours(0.0));
        nightWeather.Override = RockiesWeatherOverride.FreezingNight;
        double nightStartSwe = nightWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        nightWeather.Advance(Second.Create(4.0 * 3600.0));
        double nightEndSwe = nightWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double nightTempC = nightWeather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();
        double nightRunoff = nightWeather.SampleLiquidInputMmPerHour(C1ElevMeters).MmPerHour().ToDisplayDouble();

        Assert.True(nightTempC < 0.0, $"Expected freezing night temp < 0 C, got {nightTempC:F2}");
        Assert.True(nightStartSwe - nightEndSwe < 0.001,
            $"Expected zero snowmelt below freezing (only tiny sublimation), lost {nightStartSwe - nightEndSwe:F5} m");
        Assert.InRange(nightRunoff, 0.0, 0.01);

        // 2. Clear warm late-April day (April 25, 05:00 -> 19:00): directional solar + diurnal T(t) asymmetry
        //    after OpenFlat has melted below CanopyShaded while both retain active snowpack all day.
        var dayWeather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(115.0),
            startHourOfDay: HourOfDay.Hours(5.0));
        dayWeather.Override = RockiesWeatherOverride.ClearWarm;

        double startFlat = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double startEast = dayWeather.SampleSnowSweMeters(C1ElevMeters, sin25, cos25, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double startWest = dayWeather.SampleSnowSweMeters(C1ElevMeters, -sin25, cos25, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double startShade = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One).Meters().ToDisplayDouble();

        dayWeather.Advance(Second.Create(14.0 * 3600.0)); // 05:00 -> 19:00

        double flat = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double south = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, cos25, sin25, Fraction.Zero).Meters().ToDisplayDouble();
        double north = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, cos25, -sin25, Fraction.Zero).Meters().ToDisplayDouble();
        double east = dayWeather.SampleSnowSweMeters(C1ElevMeters, sin25, cos25, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double west = dayWeather.SampleSnowSweMeters(C1ElevMeters, -sin25, cos25, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double shade = dayWeather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One).Meters().ToDisplayDouble();
        double afternoonRunoff = dayWeather.SampleLiquidInputMmPerHour(C1ElevMeters).MmPerHour().ToDisplayDouble();

        Assert.True(flat < startFlat, $"Expected warm May day to melt OpenFlat ({startFlat:F4} -> {flat:F4})");
        Assert.True(south < north, $"Expected OpenSouth ({south:F4}) < OpenNorth ({north:F4})");
        Assert.True(west < east, $"Expected OpenWest ({west:F4}) < OpenEast ({east:F4})");
        Assert.True((startWest - west) > (startEast - east),
            $"Expected afternoon-sun West melt ({startWest - west:F4}) > morning-sun East melt ({startEast - east:F4})");
        Assert.True(shade > flat, $"Expected CanopyShaded ({shade:F4}) > OpenFlat ({flat:F4})");
        Assert.True((startShade - shade) < (startFlat - flat),
            $"Expected CanopyShaded melt ({startShade - shade:F4}) < OpenFlat melt ({startFlat - flat:F4})");
        Assert.True(afternoonRunoff > nightRunoff + 0.15,
            $"Expected afternoon snowmelt to swell stream runoff ({afternoonRunoff:F2} > {nightRunoff:F2})");
    }

    [Fact]
    public void SnowpackEnergyBalance_WinterSnowstormAccumulatesSweAndWarmSunnyDayDepletesIt()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(15.0),
            startHourOfDay: HourOfDay.Hours(6.0));
        weather.Override = RockiesWeatherOverride.WinterSnowstorm;

        double beforeFlat = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double beforeShade = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One).Meters().ToDisplayDouble();

        weather.Advance(Second.Create(12.0 * 3600.0));

        double afterStormFlat = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double afterStormShade = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.One).Meters().ToDisplayDouble();
        int stormRev = weather.SnowpackRevision;

        Assert.True(afterStormFlat > beforeFlat + 0.01,
            $"Expected winter snowstorm to accumulate SWE ({beforeFlat:F4} -> {afterStormFlat:F4})");
        Assert.True(afterStormShade > beforeShade,
            $"Expected canopy under-story to accumulate SWE during storm ({beforeShade:F4} -> {afterStormShade:F4})");
        Assert.True((afterStormFlat - beforeFlat) > (afterStormShade - beforeShade),
            "Expected canopy snowfall interception to reduce under-canopy accumulation relative to open flat");

        // Warm sunny spring day with positive temperature offset monotonically depletes SWE.
        weather.Reset(startDayOfYear: Fraction.Of(105.0), startHourOfDay: HourOfDay.Hours(8.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;

        var lut = new Meter[RockiesWeatherModel.SnowLutElevBands * RockiesWeatherModel.SnowLutChannels];
        weather.FillSnowpackLutSweMeters(lut);
        // Band 2 (~2,971 m ASL, near C1) holds active spring snowpack even when 2,400 m foothills may be bare.
        Assert.True(lut[2 * RockiesWeatherModel.SnowLutChannels] > Meter.Zero);

        double prevSwe = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        for (int hour = 0; hour < 8; hour++)
        {
            weather.Advance(Second.Create(3600.0), TempC.C(6.0));
            double nextSwe = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
            Assert.True(nextSwe < prevSwe,
                $"Expected monotonic warm afternoon melt at step {hour}: {prevSwe:F4} -> {nextSwe:F4}");
            prevSwe = nextSwe;
        }
        Assert.True(weather.SnowpackRevision > stormRev);

        // Late-summer bare terrain (zero SWE) has no meltwater supply in clear weather.
        weather.Reset(startDayOfYear: Fraction.Of(225.0), startHourOfDay: HourOfDay.Hours(12.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;
        weather.Advance(Second.Create(6.0 * 3600.0));
        double summerBareSwe = weather.SampleSnowSweMeters(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double summerLiquidInput = weather.SampleLiquidInputMmPerHour(C1ElevMeters).MmPerHour().ToDisplayDouble();
        Assert.Equal(0.0, summerBareSwe, 6);
        Assert.InRange(summerLiquidInput, 0.0, 0.01);
    }

    [Fact]
    public void AlpineBlizzard_ProducesHeavySnowbandRatesAndKaimalWindGustsWithVeering()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.AlpineBlizzard;

        double minWindMps = double.MaxValue;
        double maxWindMps = 0.0;
        double sumWindMps = 0.0;
        double minAzRad = double.MaxValue;
        double maxAzRad = double.MinValue;
        double minRateMmH = double.MaxValue;
        double maxRateMmH = 0.0;

        // Sample every 0.5 s over 60 s (covers the 47 s Kaimal gust period and verifies 30 s surge dynamics).
        int steps = 120;
        double minWindFirst30Sec = double.MaxValue;
        double maxWindFirst30Sec = 0.0;
        for (int i = 0; i <= steps; i++)
        {
            double windMps = weather.WindSpeedMps.Mps().ToDisplayDouble();
            double azRad = weather.SynopticWindAzimuthRad.Radians().ToDisplayDouble();
            double rateMmH = weather.PrecipRateMmPerHour.ToDisplayDouble();

            minWindMps = Math.Min(minWindMps, windMps);
            maxWindMps = Math.Max(maxWindMps, windMps);
            sumWindMps += windMps;
            minAzRad = Math.Min(minAzRad, azRad);
            maxAzRad = Math.Max(maxAzRad, azRad);
            minRateMmH = Math.Min(minRateMmH, rateMmH);
            maxRateMmH = Math.Max(maxRateMmH, rateMmH);

            if (i <= 60)
            {
                minWindFirst30Sec = Math.Min(minWindFirst30Sec, windMps);
                maxWindFirst30Sec = Math.Max(maxWindFirst30Sec, windMps);
            }

            if (i < steps)
                weather.Advance(Second.Create(0.5));
        }

        double meanWindMps = sumWindMps / (steps + 1);
        double veerSpanDeg = (maxAzRad - minAzRad) * (180.0 / Math.PI);

        // Heavy blizzard SWE band (5.5-8.5 mm/h) and ~20 m/s sustained mean with strong gusts/lulls.
        Assert.InRange(minRateMmH, 5.5, 8.5);
        Assert.InRange(maxRateMmH, 5.5, 8.5);
        Assert.InRange(meanWindMps, 18.0, 22.0);
        Assert.True(maxWindFirst30Sec - minWindFirst30Sec > 8.0,
            $"Expected significant 30 s gust range in AlpineBlizzard, got {minWindFirst30Sec:F1}..{maxWindFirst30Sec:F1} m/s.");
        Assert.True(maxWindMps >= 25.5, $"Expected blizzard gust peak >= 25.5 m/s, got {maxWindMps:F1} m/s.");
        Assert.True(minWindMps <= 16.0 && minWindMps > 8.0, $"Expected blizzard lull in (8, 16] m/s, got {minWindMps:F1} m/s.");
        Assert.True(veerSpanDeg >= 12.0, $"Expected crosswind gust veering >= 12 deg over 60 s, got {veerSpanDeg:F1} deg.");

        // Confirm zero-wind WinterSnowstorm (0.0 m/s, 3.8-5.0 mm/h) and SpringUpslopeStorm (0.0 m/s, 5.5-10.5 mm/h).
        weather.Reset(startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.WinterSnowstorm;
        double winterRate = weather.PrecipRateMmPerHour.ToDisplayDouble();
        Assert.InRange(winterRate, 3.8, 5.0);
        Assert.Equal(SpeedMps.Zero, weather.WindSpeedMps);

        weather.Override = RockiesWeatherOverride.SpringUpslopeStorm;
        double springRate = weather.PrecipRateMmPerHour.ToDisplayDouble();
        Assert.InRange(springRate, 5.5, 10.5);
        Assert.Equal(SpeedMps.Zero, weather.WindSpeedMps);
    }

    [Fact]
    public void AutoModeSnowfalls_SpanCalmPowderToWindyBlizzardEmergently()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(1.0),
            startHourOfDay: HourOfDay.Hours(0.0));

        int calmSnowHours = 0;
        int breezySnowHours = 0;
        int windySnowHours = 0;
        double minSnowWindMps = double.MaxValue;
        double maxSnowWindMps = 0.0;

        Second threeHours = Second.Create(3.0 * 3600.0);
        for (int step = 0; step < 365 * 8 * 2; step++)
        {
            RockiesWeatherSample sample = weather.SampleCell(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero);
            if (sample.SnowSweRateMmPerHour.ToDisplayDouble() >= 1.5)
            {
                double windMps = weather.WindSpeedMps.Mps().ToDisplayDouble();
                minSnowWindMps = Math.Min(minSnowWindMps, windMps);
                maxSnowWindMps = Math.Max(maxSnowWindMps, windMps);
                if (windMps < 1.0)
                    calmSnowHours++;
                else if (windMps <= 10.0)
                    breezySnowHours++;
                else
                    windySnowHours++;
            }

            weather.Advance(threeHours);
        }

        Assert.True(calmSnowHours >= 3, $"Expected calm Auto snowfalls (< 1 m/s), got {calmSnowHours} (min={minSnowWindMps:F2} m/s).");
        Assert.True(breezySnowHours >= 5, $"Expected breezy Auto snowfalls (1-10 m/s), got {breezySnowHours}.");
        Assert.True(windySnowHours >= 3, $"Expected windy/blizzard Auto snowfalls (> 10 m/s), got {windySnowHours} (max={maxSnowWindMps:F2} m/s).");
    }

    [Fact]
    public void NegativePreDay0Timestamps_ProduceDistinctSeasonalDeterministicWeatherAndSmoothDayZeroTransition()
    {
        // May 1 00:00 start (DOY 121): Oct 1 of prior autumn is Day -212 (absDays = -92, slotIdx = -368);
        // Oct 1 of the prior water year is Day -577 (absDays = -457, slotIdx = -1828).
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
        WorldTimeSeconds oct1PriorWy = WorldTimeSeconds.FromDays(-577.0) + WorldSeconds.Seconds(12.0 * 3600.0);
        WorldTimeSeconds slotZeroTime = WorldTimeSeconds.FromDays(-120.0); // Jan 1 Yr 1 00:00 (slotIdx = 0)

        RockiesWeatherSample sampleOct1 = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, oct1Prev);
        RockiesWeatherSample sampleOct1Repeat = twin.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, oct1Prev);
        RockiesWeatherSample sampleOct1PriorWy = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, oct1PriorWy);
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
        bool oct1DiffersFromPriorWy =
            sampleOct1.CloudCoverFrac != sampleOct1PriorWy.CloudCoverFrac
            || sampleOct1.RelativeHumidityFrac != sampleOct1PriorWy.RelativeHumidityFrac
            || sampleOct1.WindSpeedMps != sampleOct1PriorWy.WindSpeedMps
            || sampleOct1.AirTempC != sampleOct1PriorWy.AirTempC;
        Assert.True(oct1DiffersFromPriorWy,
            "Expected Day -212 (Oct 1) and Day -577 (prior water-year Oct 1) to produce distinct synoptic weather, not clamped to slot 0.");

        bool oct1DiffersFromSlotZero =
            sampleOct1.CloudCoverFrac != sampleSlotZero.CloudCoverFrac
            || sampleOct1.RelativeHumidityFrac != sampleSlotZero.RelativeHumidityFrac
            || sampleOct1.WindSpeedMps != sampleSlotZero.WindSpeedMps;
        Assert.True(oct1DiffersFromSlotZero,
            "Expected negative-slot weather (Oct 1, slot -368) to differ from slot 0 weather.");

        // 3. Seasonal physics over negative pre-Day-0 year: prior July is much warmer than prior January,
        //    and prior Oct 1 autumn sits between them.
        double priorJanSum = 0.0;
        double priorJulSum = 0.0;
        double priorOctSum = 0.0;
        int samplesPerMonth = 30 * 4;
        for (int i = 0; i < samplesPerMonth; i++)
        {
            double dayOffset = i * 0.25;
            // Prior Jan (Jan 1..30 of Yr 0 = Day -485..-455 from May 1 Yr 1)
            priorJanSum += weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromDays(-485.0 + dayOffset)).AirTempC.Celsius().ToDisplayDouble();
            // Prior Jul (Jul 1..30 of Yr 0 = Day -304..-274 from May 1 Yr 1)
            priorJulSum += weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromDays(-304.0 + dayOffset)).AirTempC.Celsius().ToDisplayDouble();
            // Prior Oct (Oct 1..30 of Yr 0 = Day -212..-182 from May 1 Yr 1)
            priorOctSum += weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromDays(-212.0 + dayOffset)).AirTempC.Celsius().ToDisplayDouble();
        }
        double priorJanMean = priorJanSum / samplesPerMonth;
        double priorJulMean = priorJulSum / samplesPerMonth;
        double priorOctMean = priorOctSum / samplesPerMonth;
        Assert.InRange(priorJanMean, -12.0, -4.5);
        Assert.InRange(priorJulMean, 7.5, 15.0);
        Assert.True(priorOctMean > priorJanMean + 5.0 && priorOctMean < priorJulMean - 3.0,
            $"Expected prior-year Oct mean ({priorOctMean:F2} C) between Jan ({priorJanMean:F2} C) and Jul ({priorJulMean:F2} C).");

        // 4. Smooth C0 transition across Day -1 -> Day 0 -> Day +1 AND across slotIdx -1 -> 0 -> +1.
        var janStart = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(1.0),
            startHourOfDay: HourOfDay.Hours(0.0));
        RockiesWeatherSample prevSample = janStart.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromDays(-1.0));
        double maxTempJumpPer5Min = 0.0;
        double maxCloudJumpPer5Min = 0.0;
        double maxRhJumpPer5Min = 0.0;
        double maxWindJumpPer5Min = 0.0;
        int total5MinSteps = 48 * 12; // Day -1 00:00 -> Day +1 00:00 across slotIdx = -1 -> 0 -> +1
        for (int step = 1; step <= total5MinSteps; step++)
        {
            WorldTimeSeconds t = WorldTimeSeconds.FromDays(-1.0) + WorldSeconds.Seconds(step * 300.0);
            RockiesWeatherSample curSample = janStart.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, t);
            maxTempJumpPer5Min = Math.Max(maxTempJumpPer5Min, Math.Abs((curSample.AirTempC - prevSample.AirTempC).ToDisplayDouble()));
            maxCloudJumpPer5Min = Math.Max(maxCloudJumpPer5Min, Math.Abs((curSample.CloudCoverFrac - prevSample.CloudCoverFrac).ToDisplayDouble()));
            maxRhJumpPer5Min = Math.Max(maxRhJumpPer5Min, Math.Abs((curSample.RelativeHumidityFrac - prevSample.RelativeHumidityFrac).ToDisplayDouble()));
            maxWindJumpPer5Min = Math.Max(maxWindJumpPer5Min, Math.Abs((curSample.WindSpeedMps.Mps() - prevSample.WindSpeedMps.Mps()).ToDisplayDouble()));
            prevSample = curSample;
        }
        Assert.True(maxTempJumpPer5Min < 0.8, $"Discontinuity in temperature across Day -1..+1 / slot -1->0: max 5-min jump {maxTempJumpPer5Min:F3} C");
        Assert.True(maxCloudJumpPer5Min < 0.25, $"Discontinuity in cloud cover across Day -1..+1 / slot -1->0: max 5-min jump {maxCloudJumpPer5Min:F3}");
        Assert.True(maxRhJumpPer5Min < 0.25, $"Discontinuity in RH across Day -1..+1 / slot -1->0: max 5-min jump {maxRhJumpPer5Min:F3}");
        Assert.True(maxWindJumpPer5Min < 3.5, $"Discontinuity in wind across Day -1..+1 / slot -1->0: max 5-min jump {maxWindJumpPer5Min:F3} m/s");

        // Exact boundary continuity right across t = 0 (slot -1 -> slot 0): 1-second step across 0 must be tiny.
        RockiesWeatherSample justBeforeZero = janStart.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Seconds(-1.0));
        RockiesWeatherSample justAfterZero = janStart.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Seconds(1.0));
        Assert.True(Math.Abs((justAfterZero.AirTempC - justBeforeZero.AirTempC).ToDisplayDouble()) < 0.05);
        Assert.True(Math.Abs((justAfterZero.CloudCoverFrac - justBeforeZero.CloudCoverFrac).ToDisplayDouble()) < 0.01);
        Assert.True(Math.Abs((justAfterZero.RelativeHumidityFrac - justBeforeZero.RelativeHumidityFrac).ToDisplayDouble()) < 0.01);
        Assert.True(Math.Abs((justAfterZero.WindSpeedMps.Mps() - justBeforeZero.WindSpeedMps.Mps()).ToDisplayDouble()) < 0.05);

        // 5. Stateless SampleAt matches live Advance + SampleCell on Day >= 0.
        var live = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(121.0), startHourOfDay: HourOfDay.Hours(7.0));
        live.Advance(Second.Create(18.0 * 3600.0));
        RockiesWeatherSample liveSample = live.SampleCell(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero);
        RockiesWeatherSample statelessSample = live.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromHours(18.0));
        Assert.Equal(liveSample.AirTempC.Celsius().ToDisplayDouble(), statelessSample.AirTempC.Celsius().ToDisplayDouble(), 9);
        Assert.Equal(liveSample.CloudCoverFrac.ToDisplayDouble(), statelessSample.CloudCoverFrac.ToDisplayDouble(), 9);
        Assert.Equal(liveSample.RelativeHumidityFrac.ToDisplayDouble(), statelessSample.RelativeHumidityFrac.ToDisplayDouble(), 9);
        Assert.Equal(liveSample.SolarRadiationWPerM2.ToDisplayDouble(), statelessSample.SolarRadiationWPerM2.ToDisplayDouble(), 9);
        Assert.Equal(liveSample.PrecipRateMmPerHour.ToDisplayDouble(), statelessSample.PrecipRateMmPerHour.ToDisplayDouble(), 9);
    }

    // -------------------------------------------------------------------------
    // Real Science-Based Colorado Rockies Storms — Coupled System-Invariant Tests
    // (design/weather-design.md §11)
    // -------------------------------------------------------------------------

    [Fact]
    public void SynopticColdFrontPassage_ProducesPressureFallClockwiseWindVeerCoolingSquallAndRebound()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(45.0),
            startHourOfDay: HourOfDay.Hours(0.0));

        bool foundFront = weather.TryFindNextColdFrontPassageTime(
            WorldTimeSeconds.FromDays(1.0),
            WorldSeconds.Seconds(30.0 * 86400.0),
            out WorldTimeSeconds frontTime);
        Assert.True(foundFront, "Expected at least one synoptic cold front within 30 winter/spring days.");

        double preMaxSlpKpa = double.MinValue;
        double minPassageSlpKpa = double.MaxValue;
        double postMaxSlpKpa = double.MinValue;
        double minPreTendencyKpaPerHr = double.MaxValue;
        double maxPostTendencyKpaPerHr = double.MinValue;
        double maxPreWarmTempC = double.MinValue;
        double minPostColdTempC = double.MaxValue;
        double maxSquallPrecipMmH = 0.0;
        bool sawPreFrontal = false;
        bool sawPassage = false;
        bool sawPostFrontal = false;

        // Sample across [frontTime - 16h, frontTime + 14h] at 30-minute cadence.
        for (int halfHr = -32; halfHr <= 28; halfHr++)
        {
            WorldTimeSeconds t = halfHr >= 0
                ? frontTime + WorldSeconds.Seconds(halfHr * 1800.0)
                : frontTime - WorldSeconds.Seconds(-halfHr * 1800.0);
            RockiesWeatherSample s = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, t);
            double slp = s.SeaLevelPressureKpa.Kpa().ToDisplayDouble();
            double tend = s.PressureTendencyKpaPerHour.KpaPerHour().ToDisplayDouble();
            double temp = s.AirTempC.Celsius().ToDisplayDouble();
            double precip = s.PrecipRateMmPerHour.ToDisplayDouble();

            if (s.FrontPhase == SynopticFrontPhase.PreFrontal) sawPreFrontal = true;
            if (s.FrontPhase == SynopticFrontPhase.FrontalPassage) sawPassage = true;
            if (s.FrontPhase == SynopticFrontPhase.PostFrontal) sawPostFrontal = true;

            if (halfHr <= -2)
            {
                preMaxSlpKpa = Math.Max(preMaxSlpKpa, slp);
                minPreTendencyKpaPerHr = Math.Min(minPreTendencyKpaPerHr, tend);
                maxPreWarmTempC = Math.Max(maxPreWarmTempC, temp);
            }

            if (halfHr >= -2 && halfHr <= 3)
            {
                minPassageSlpKpa = Math.Min(minPassageSlpKpa, slp);
                maxSquallPrecipMmH = Math.Max(maxSquallPrecipMmH, precip);
            }

            if (halfHr >= 4)
            {
                postMaxSlpKpa = Math.Max(postMaxSlpKpa, slp);
                maxPostTendencyKpaPerHr = Math.Max(maxPostTendencyKpaPerHr, tend);
                minPostColdTempC = Math.Min(minPostColdTempC, temp);
            }
        }

        // Measure clockwise wind azimuth veer from 3 h pre-frontal (SW) to 3 h post-frontal (NW/N).
        RockiesWeatherSample preWind = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, frontTime - WorldSeconds.Seconds(3.0 * 3600.0));
        RockiesWeatherSample postWind = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, frontTime + WorldSeconds.Seconds(3.0 * 3600.0));
        double preAzDeg = Math.Atan2(preWind.SynopticWindDirX.ToDisplayDouble(), -preWind.SynopticWindDirZ.ToDisplayDouble()) * (180.0 / Math.PI);
        if (preAzDeg < 0.0) preAzDeg += 360.0;
        double postAzDeg = Math.Atan2(postWind.SynopticWindDirX.ToDisplayDouble(), -postWind.SynopticWindDirZ.ToDisplayDouble()) * (180.0 / Math.PI);
        if (postAzDeg < 0.0) postAzDeg += 360.0;
        double clockwiseVeerDeg = ((postAzDeg - preAzDeg) % 360.0 + 360.0) % 360.0;

        double preDropKpa = preMaxSlpKpa - minPassageSlpKpa;
        double postReboundKpa = postMaxSlpKpa - minPassageSlpKpa;
        double tempPlungeC = maxPreWarmTempC - minPostColdTempC;

        Assert.True(sawPreFrontal && sawPassage && sawPostFrontal,
            $"Expected full PreFrontal/FrontalPassage/PostFrontal sequence (got pre={sawPreFrontal}, pass={sawPassage}, post={sawPostFrontal}).");
        Assert.True(preDropKpa >= 0.30, $"Expected pre-frontal pressure fall >= 0.30 kPa, got {preDropKpa:F3} kPa.");
        Assert.True(minPreTendencyKpaPerHr < -0.02, $"Expected negative pre-frontal pressure tendency, got {minPreTendencyKpaPerHr:F4} kPa/h.");
        Assert.InRange(clockwiseVeerDeg, 45.0, 150.0);
        Assert.True(tempPlungeC >= 6.0, $"Expected post-frontal cooling >= 6.0 C, got {tempPlungeC:F2} C.");
        Assert.True(maxSquallPrecipMmH >= 1.5, $"Expected frontal squall band >= 1.5 mm/h, got {maxSquallPrecipMmH:F2} mm/h.");
        Assert.True(postReboundKpa >= 0.30, $"Expected post-frontal pressure rebound >= 0.30 kPa, got {postReboundKpa:F3} kPa.");
        Assert.True(maxPostTendencyKpaPerHr > 0.02, $"Expected positive post-frontal pressure tendency, got {maxPostTendencyKpaPerHr:F4} kPa/h.");
    }

    [Fact]
    public void ConvectiveStormLifecycle_EvolvesThroughCumulusMatureGraupelGustFrontAndPositiveCgAnvil()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(200.0),
            startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.SummerMonsoonStorm;

        // 1. Stage 1 (Cumulus): t = -32 min, sample directly at the advected cell center.
        WorldTimeSeconds tCumulus = WorldTimeSeconds.Seconds(-32.0 * 60.0);
        Assert.True(weather.TryGetNearestConvectiveCellCenterAt(
            Meter.Zero, Meter.Zero, tCumulus,
            out Meter cumX, out Meter cumZ, out ConvectiveStage cumStageFound, out _));
        RockiesWeatherSample cumulus = weather.SampleAt(cumX, cumZ, C1ElevMeters, tCumulus);
        Assert.Equal(ConvectiveStage.Cumulus, cumStageFound);
        Assert.Equal(ConvectiveStage.Cumulus, cumulus.ConvectiveStage);
        Assert.True(cumulus.CloudCoverFrac.ToDisplayDouble() >= 0.70,
            $"Expected Cumulus cloud thickening >= 0.70, got {cumulus.CloudCoverFrac}");
        Assert.True(cumulus.SeaLevelPressureKpa.Kpa().ToDisplayDouble() < 101.325 - 0.06,
            $"Expected Cumulus sub-cloud pressure dip, got {cumulus.SeaLevelPressureKpa}");
        Assert.Equal(0.0, cumulus.PrecipRateMmPerHour.ToDisplayDouble(), 3);

        // 2. Stage 2 (Mature): t = 0 at (0, 0) — heavy core, freezing-level graupel, cold pool,
        //    Böhm (1989) graupel fall speed, leading radial gust front via RockiesWindField, and peak -CG lightning.
        WorldTimeSeconds tMature = WorldTimeSeconds.Zero;
        RockiesWeatherSample mature = weather.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, tMature);
        Assert.Equal(ConvectiveStage.Mature, mature.ConvectiveStage);
        Assert.True(mature.PrecipRateMmPerHour.ToDisplayDouble() >= 25.0,
            $"Expected Mature convective core >= 25 mm/h, got {mature.PrecipRateMmPerHour}");
        Assert.InRange(mature.GraupelFrac.ToDisplayDouble(), 0.10, 0.45);
        Assert.True(mature.GraupelRateMmPerHour.ToDisplayDouble() > 3.0);
        Assert.InRange(mature.ColdPoolTempDeltaC.ToDisplayDouble(), -10.0, -4.0);
        Assert.True(mature.ConvectiveFlashDensityPerKm2PerHour.ToDisplayDouble() >= 4.0);
        Assert.InRange(mature.PositiveCgFrac.ToDisplayDouble(), 0.04, 0.15); // 85-96% -CG

        // Coupled PrecipitationPhysics graupel evaluation (Böhm 1989: 4-14 mm, 4-14 m/s fall speed).
        PrecipitationDynamicsSample micro = PrecipitationPhysics.Evaluate(
            precipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(mature.PrecipRateMmPerHour),
            airTempC: mature.AirTempC,
            relativeHumidityFrac: mature.RelativeHumidityFrac,
            localWindSpeedMps: mature.WindSpeedMps,
            turbulenceIntensityFrac: Fraction.Of(0.25),
            groundSnowDepthMeters: Meter.Zero,
            canopyShelterFrac: Fraction.Zero,
            graupelFractionFrac: mature.GraupelFrac,
            stationPressureKpa: mature.StationPressureKpa);
        Assert.InRange(micro.GraupelDiameterMeters.Meters().ToDisplayDouble(), 0.004, 0.014);
        Assert.InRange(micro.GraupelFallSpeedMps.Mps().ToDisplayDouble(), 4.0, 14.0);

        // Leading radial outflow gust front 1-4 km ahead of the core (along steering vector ENE) coupled into RockiesWindField.
        double steerX = 0.93969262;
        double steerZ = -0.34202014;
        Meter gustFrontX = Meter.Create(steerX * 3200.0);
        Meter gustFrontZ = Meter.Create(steerZ * 3200.0);
        RockiesWeatherSample gustFrontAtm = weather.SampleAt(gustFrontX, gustFrontZ, C1ElevMeters, tMature);
        Assert.True(gustFrontAtm.OutflowGustFrontSpeedMps.Mps().ToDisplayDouble() >= 12.0,
            $"Expected leading density-current gust front >= 12 m/s 3.2 km ahead of core, got {gustFrontAtm.OutflowGustFrontSpeedMps}");

        Meter FlatC1Terrain(Meter xM, Meter zM) => Meter.Create(150.0);
        LocalWindSample localGust = RockiesWindField.SampleAt(FlatC1Terrain, weather, gustFrontX, gustFrontZ, Fraction.Zero);
        Assert.True(localGust.SpeedMps.Mps().ToDisplayDouble() >= 12.0,
            $"Expected RockiesWindField to carry convective outflow gust front >= 12 m/s, got {localGust.SpeedMps}");
        double radialDot = (localGust.WindXMps.Mps().ToDisplayDouble() * steerX
                          + localGust.WindZMps.Mps().ToDisplayDouble() * steerZ)
                          / localGust.SpeedMps.Mps().ToDisplayDouble();
        Assert.True(radialDot > 0.70, $"Expected gust front to blow radially outward ahead of core (dot={radialDot:F2}).");

        // 3. Stage 3 (DissipatingAnvil): t = +28 min at advected cell center — trailing rain & 25-45% +CG polarity.
        WorldTimeSeconds tAnvil = WorldTimeSeconds.Seconds(28.0 * 60.0);
        Assert.True(weather.TryGetNearestConvectiveCellCenterAt(
            Meter.Create(steerX * 10000.0), Meter.Create(steerZ * 10000.0), tAnvil,
            out Meter anvilX, out Meter anvilZ, out ConvectiveStage anvilStageFound, out _));
        RockiesWeatherSample anvil = weather.SampleAt(anvilX, anvilZ, C1ElevMeters, tAnvil);
        Assert.Equal(ConvectiveStage.DissipatingAnvil, anvilStageFound);
        Assert.Equal(ConvectiveStage.DissipatingAnvil, anvil.ConvectiveStage);
        Assert.InRange(anvil.PrecipRateMmPerHour.ToDisplayDouble(), 1.0, 6.0);
        Assert.InRange(anvil.PositiveCgFrac.ToDisplayDouble(), 0.25, 0.45);
        Assert.True(anvil.PositiveCgFrac > mature.PositiveCgFrac * Fraction.Of(2.5));

        // Berger (1975) / Rakov & Uman (2003): +CG upper-tail currents (50-150 kA) exceed -CG median (~30 kA).
        double posSum = 0.0;
        double negSum = 0.0;
        for (int i = 0; i < 64; i++)
        {
            double posKa = RockiesWeatherModel.SampleLightningPeakCurrentKiloAmps(42, 100 + i * 2, isPositiveCg: true).ToDisplayDouble();
            double negKa = RockiesWeatherModel.SampleLightningPeakCurrentKiloAmps(42, 100 + i * 2, isPositiveCg: false).ToDisplayDouble();
            Assert.InRange(posKa, 50.0, 150.0);
            Assert.InRange(negKa, 5.0, 180.0);
            posSum += posKa;
            negSum += negKa;
        }
        Assert.True(posSum / 64.0 > negSum / 64.0 + 30.0,
            $"Expected +CG mean current ({posSum / 64.0:F1} kA) >> -CG mean ({negSum / 64.0:F1} kA).");
    }

    [Fact]
    public void ChinookWindstorm_ProducesAdiabaticWarmingDrynessRidgeGalesSublimationAndWindthrowHazard()
    {
        var calmBaseline = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(12.0));
        calmBaseline.Override = RockiesWeatherOverride.FreezingNight;

        var chinook = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(12.0));
        chinook.Override = RockiesWeatherOverride.ChinookWindstorm;

        RockiesWeatherSample calmC1 = calmBaseline.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Zero);
        RockiesWeatherSample chinookC1 = chinook.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Zero);
        RockiesWeatherSample chinookD1 = chinook.SampleAt(Meter.Zero, Meter.Zero, D1ElevMeters, WorldTimeSeconds.Zero);

        double warmingC = (chinookC1.AirTempC - calmC1.AirTempC).ToDisplayDouble();
        Assert.Equal(RockiesWeatherRegime.ChinookWindstorm, chinook.CurrentRegime);
        Assert.True(warmingC >= 8.0, $"Expected Chinook dry-adiabatic warming >= +8 C, got +{warmingC:F2} C.");
        Assert.True(chinookC1.RelativeHumidityFrac.ToDisplayDouble() <= 0.25,
            $"Expected Chinook RH <= 0.25, got {chinookC1.RelativeHumidityFrac}");
        Assert.Equal(0.0, chinookC1.PrecipRateMmPerHour.ToDisplayDouble(), 6);
        Assert.True(chinookD1.WindSpeedMps.Mps().ToDisplayDouble() >= 24.0,
            $"Expected Chinook alpine ridge wind >= 24 m/s at D1 (3,739 m), got {chinookD1.WindSpeedMps}");

        // Exposed ridge gusts via RockiesWindField exceed 18 m/s (and 24+ m/s on alpine ridges).
        Meter ExposedAlpineRidge(Meter xM, Meter zM)
        {
            double x = xM.Meters().ToDisplayDouble();
            return Meter.Create(3620.0 + 120.0 * Math.Exp(-(x * x) / (70.0 * 70.0)));
        }
        LocalWindSample ridgeChinookWind = RockiesWindField.SampleAt(ExposedAlpineRidge, chinook, Meter.Zero, Meter.Zero, Fraction.Zero);
        LocalWindSample ridgeCalmWind = RockiesWindField.SampleAt(ExposedAlpineRidge, calmBaseline, Meter.Zero, Meter.Zero, Fraction.Zero);
        Assert.True(ridgeChinookWind.SpeedMps.Mps().ToDisplayDouble() >= 24.0,
            $"Expected Chinook exposed ridge local wind >= 24 m/s, got {ridgeChinookWind.SpeedMps}");

        // Coupled aerodynamic snowpack sublimation at high-alpine D1 (3,739 m, sub-freezing so pure sublimation, zero melt):
        // Chinook wind + low RH accelerates SWE sublimation >= 3x over calm baseline.
        double calmStartSwe = calmBaseline.SampleSnowSweMeters(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double chinookStartSwe = chinook.SampleSnowSweMeters(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        for (int h = 0; h < 18; h++)
        {
            // Keep both strictly sub-freezing at D1 (-4 C offset on Chinook) to isolate pure Hood (1999) sublimation.
            calmBaseline.Advance(Second.Create(3600.0), TempC.C(-6.0));
            chinook.Advance(Second.Create(3600.0), TempC.C(-6.0));
        }
        double calmSublimM = calmStartSwe - calmBaseline.SampleSnowSweMeters(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        double chinookSublimM = chinookStartSwe - chinook.SampleSnowSweMeters(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Zero).Meters().ToDisplayDouble();
        Assert.True(chinookSublimM > calmSublimM * 3.0 && chinookSublimM > 0.0005,
            $"Expected Chinook snowpack sublimation ({chinookSublimM * 1000.0:F3} mm) >= 3x calm baseline ({calmSublimM * 1000.0:F3} mm).");

        // Coupled Gardiner (2000) windthrow / snag-toppling hazard in EcohydrologyField:
        // Chinook ridge gusts exceed critical overturning speed for weathered shallow-rooted ridge snags,
        // whereas calm baseline ridge wind leaves them standing.
        SpeedMps ridgeSnagCrit = EcohydrologyField.ComputeSnagCriticalWindSpeed(
            dbhMeters: Meter.Create(0.24), heightMeters: Meter.Create(17.0),
            guild: PlantGuild.SubalpineConifer,
            yearsSinceDeath: WorldYears.Years(16.0), maxSnagLifeYears: WorldYears.Years(25.0),
            rootAnchorage: Fraction.Of(0.35));
        Assert.True(ridgeChinookWind.SpeedMps > ridgeSnagCrit,
            $"Expected Chinook ridge wind ({ridgeChinookWind.SpeedMps}) to exceed Gardiner u_crit ({ridgeSnagCrit}).");
        Assert.True(ridgeCalmWind.SpeedMps < ridgeSnagCrit * Fraction.Of(0.75),
            $"Expected calm baseline ridge wind ({ridgeCalmWind.SpeedMps}) well below Gardiner u_crit ({ridgeSnagCrit}).");

        int chinookToppled = 0;
        int calmToppled = 0;
        for (ulong i = 0; i < 64; i++)
        {
            if (EcohydrologyField.EvaluateSnagToppling(
                    worldSeed: 42UL, snagStableId: 1000UL + i, periodKey: 7L,
                    dbhMeters: Meter.Create(0.24), heightMeters: Meter.Create(17.0),
                    guild: PlantGuild.SubalpineConifer,
                    yearsSinceDeath: WorldYears.Years(16.0), maxSnagLifeYears: WorldYears.Years(25.0),
                    rootAnchorage: Fraction.Of(0.35),
                    gustSpeedMps: ridgeChinookWind.SpeedMps,
                    dtYears: WorldYears.Years(1.0 / 365.0)))
                chinookToppled++;

            if (EcohydrologyField.EvaluateSnagToppling(
                    worldSeed: 42UL, snagStableId: 1000UL + i, periodKey: 7L,
                    dbhMeters: Meter.Create(0.24), heightMeters: Meter.Create(17.0),
                    guild: PlantGuild.SubalpineConifer,
                    yearsSinceDeath: WorldYears.Years(16.0), maxSnagLifeYears: WorldYears.Years(25.0),
                    rootAnchorage: Fraction.Of(0.35),
                    gustSpeedMps: ridgeCalmWind.SpeedMps,
                    dtYears: WorldYears.Years(1.0 / 365.0)))
                calmToppled++;
        }
        Assert.Equal(0, calmToppled);
        Assert.True(chinookToppled >= 20,
            $"Expected Chinook ridge gusts ({ridgeChinookWind.SpeedMps}) to trigger substantial Gardiner windthrow/snag-fall, got {chinookToppled}/64.");
    }

    [Fact]
    public void SpatialStormAdvection_OrographicContrastThunderCountdownAndEmergentDownstreamFlashFlood()
    {
        var storm = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(205.0),
            startHourOfDay: HourOfDay.Hours(15.0));
        storm.Override = RockiesWeatherOverride.SummerMonsoonStorm;

        // 1. Spatial storm localization: upstream headwater at (0, 0) gets slammed (>= 30 mm/h)
        //    while downstream valley 6 km south at (0, +6,144 m) stays dry (< 1 mm/h).
        RockiesWeatherSample headwaterCore = storm.SampleAt(Meter.Zero, Meter.Zero, Meter.Create(3650.0), WorldTimeSeconds.Zero);
        RockiesWeatherSample dryValley = storm.SampleAt(Meter.Zero, Meter.Create(6144.0), Meter.Create(2850.0), WorldTimeSeconds.Zero);
        Assert.True(headwaterCore.PrecipRateMmPerHour.ToDisplayDouble() >= 30.0,
            $"Expected localized upstream storm core >= 30 mm/h, got {headwaterCore.PrecipRateMmPerHour}");
        Assert.True(dryValley.PrecipRateMmPerHour.ToDisplayDouble() < 1.0,
            $"Expected downstream valley 6 km away to stay dry (< 1 mm/h), got {dryValley.PrecipRateMmPerHour}");
        Assert.True(dryValley.CloudCoverFrac.ToDisplayDouble() < 0.45,
            $"Expected downstream valley under partly sunny sky, got cloud={dryValley.CloudCoverFrac}");

        // Production CreateRockiesTickFrameBuilder automatically switches to spatial sampling on active storm ticks:
        // upstream headwater receives heavy storm rain while 6 km downstream valley stays dry on the same tick frame.
        WatershedTickWeatherFrameBuilder prodFrameBuilder = WatershedWeatherSamplers.CreateRockiesTickFrameBuilder(storm);
        WatershedTickWeatherFrame stormFrame = prodFrameBuilder(
            WorldTimeSeconds.Seconds(-1800.0), WorldSeconds.Seconds(3600.0), isDailyTick: false);
        WatershedWeatherForcing frameHeadwater = stormFrame.EvaluateAt(
            Meter.Zero, Meter.Zero, Meter.Create(3650.0), Fraction.Zero, Fraction.One, Fraction.Zero);
        WatershedWeatherForcing frameValley = stormFrame.EvaluateAt(
            Meter.Zero, Meter.Create(6144.0), Meter.Create(2850.0), Fraction.Zero, Fraction.One, Fraction.Zero);
        double frameHeadwaterMmH = (frameHeadwater.RainRateMps.Mps() + frameHeadwater.SnowSweRateMps.Mps()).ToDisplayDouble() * 3600.0 * 1000.0;
        double frameValleyMmH = (frameValley.RainRateMps.Mps() + frameValley.SnowSweRateMps.Mps()).ToDisplayDouble() * 3600.0 * 1000.0;
        Assert.True(frameHeadwaterMmH >= 25.0 && frameValleyMmH < 1.0,
            $"Expected production tick frame builder to resolve spatial storm contrast (headwater={frameHeadwaterMmH:F1} mm/h vs valley={frameValleyMmH:F2} mm/h).");

        // Spatial SampleEnvironmentAt reflects local storm core vs dry valley 6 km away.
        EnvironmentState envCore = storm.SampleEnvironmentAt(
            Meter.Zero, Meter.Zero, C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, WorldTimeSeconds.Zero);
        EnvironmentState envValley = storm.SampleEnvironmentAt(
            Meter.Zero, Meter.Create(6144.0), C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero, WorldTimeSeconds.Zero);
        Assert.True(envCore.PrecipitationFrac > Fraction.Of(0.50) && envValley.PrecipitationFrac < Fraction.Of(0.05));
        Assert.True((envValley.AmbientTempC - envCore.AmbientTempC).ToDisplayDouble() >= 4.0,
            $"Expected spatial SampleEnvironmentAt to capture downdraft cold pool (valley={envValley.AmbientTempC} vs core={envCore.AmbientTempC}).");

        // 2. Smith & Barstad (2004) windward orographic enhancement (> 1.2) vs lee rain shadow (< 0.8).
        Fraction windX = headwaterCore.SynopticWindDirX;
        Fraction windZ = headwaterCore.SynopticWindDirZ;
        RockiesWeatherSample windward = storm.SampleAt(
            Meter.Zero, Meter.Zero, Meter.Create(3650.0), WorldTimeSeconds.Zero,
            Fraction.Zero, Fraction.One, Fraction.Zero,
            mesoSlopeDhDxFrac: windX * Fraction.Of(0.10),
            mesoSlopeDhDzFrac: windZ * Fraction.Of(0.10));
        RockiesWeatherSample leeward = storm.SampleAt(
            Meter.Zero, Meter.Zero, Meter.Create(3650.0), WorldTimeSeconds.Zero,
            Fraction.Zero, Fraction.One, Fraction.Zero,
            mesoSlopeDhDxFrac: -windX * Fraction.Of(0.10),
            mesoSlopeDhDzFrac: -windZ * Fraction.Of(0.10));
        Assert.True(windward.OrographicMultiplierFrac.ToDisplayDouble() > 1.20,
            $"Expected windward M_oro > 1.20, got {windward.OrographicMultiplierFrac}");
        Assert.True(leeward.OrographicMultiplierFrac.ToDisplayDouble() < 0.80,
            $"Expected lee rain-shadow M_oro < 0.80, got {leeward.OrographicMultiplierFrac}");
        Assert.True(windward.PrecipRateMmPerHour > leeward.PrecipRateMmPerHour * Fraction.Of(1.6));

        // 3. Ideal-gas acoustic thunder countdown (dt = d / c_s) shrinks monotonically as the advected cell approaches.
        double speedOfSoundMps = RockiesWeatherModel.ComputeSpeedOfSoundMps(headwaterCore.AirTempC).Mps().ToDisplayDouble();
        Assert.InRange(speedOfSoundMps, 325.0, 345.0);
        double[] approachMinutes = { -18.0, -12.0, -6.0, -2.0 };
        double prevDelaySec = double.MaxValue;
        for (int i = 0; i < approachMinutes.Length; i++)
        {
            WorldTimeSeconds tApproach = WorldTimeSeconds.Seconds(approachMinutes[i] * 60.0);
            Assert.True(storm.TryGetNearestConvectiveCellCenterAt(
                Meter.Zero, Meter.Zero, tApproach,
                out Meter cx, out Meter cz, out _, out _));
            double distM = Math.Sqrt(cx.Meters().ToDisplayDouble() * cx.Meters().ToDisplayDouble()
                                   + cz.Meters().ToDisplayDouble() * cz.Meters().ToDisplayDouble());
            TempC localT = storm.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, tApproach).AirTempC;
            double delaySec = RockiesWeatherModel.ComputeThunderDelay(Meter.Create(distM), localT).Seconds().ToDisplayDouble();
            Assert.True(delaySec < prevDelaySec - 2.0,
                $"Expected monotonically shrinking thunder delay as storm approaches: step {i} delay={delaySec:F2}s vs prev={prevDelaySec:F2}s.");
            prevDelaySec = delaySec;
        }
    }

    [Fact]
    public void SignedTimeParallelDeterminism_TrueAslElevationScalingAndUnitsDomainGuards()
    {
        var weather = new RockiesWeatherModel(
            seed: 777,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(121.0),
            startHourOfDay: HourOfDay.Hours(6.0));

        // 1. Strict O(1) signed-time + spatial + Parallel.For bit-exact determinism across negative pre-Day-0 and positive times.
        const int count = 64;
        var xs = new Meter[count];
        var zs = new Meter[count];
        var elevs = new Meter[count];
        var times = new WorldTimeSeconds[count];
        var seqSamples = new RockiesWeatherSample[count];
        var revSamples = new RockiesWeatherSample[count];
        var parSamples = new RockiesWeatherSample[count];

        for (int i = 0; i < count; i++)
        {
            xs[i] = Meter.Create((i - 32) * 350.0);
            zs[i] = Meter.Create(((i * 7) % 41 - 20) * 420.0);
            elevs[i] = Meter.Create(2650.0 + (i % 18) * 100.0);
            times[i] = WorldTimeSeconds.FromDays(-365.0 + i * 7.625);
        }

        for (int i = 0; i < count; i++)
            seqSamples[i] = weather.SampleAt(xs[i], zs[i], elevs[i], times[i]);

        for (int i = count - 1; i >= 0; i--)
            revSamples[i] = weather.SampleAt(xs[i], zs[i], elevs[i], times[i]);

        Parallel.For(0, count, i =>
        {
            parSamples[i] = weather.SampleAt(xs[i], zs[i], elevs[i], times[i]);
        });

        for (int i = 0; i < count; i++)
        {
            Assert.Equal(seqSamples[i].AirTempC, revSamples[i].AirTempC);
            Assert.Equal(seqSamples[i].AirTempC, parSamples[i].AirTempC);
            Assert.Equal(seqSamples[i].StationPressureKpa, parSamples[i].StationPressureKpa);
            Assert.Equal(seqSamples[i].SeaLevelPressureKpa, parSamples[i].SeaLevelPressureKpa);
            Assert.Equal(seqSamples[i].PressureTendencyKpaPerHour, parSamples[i].PressureTendencyKpaPerHour);
            Assert.Equal(seqSamples[i].WindSpeedMps, parSamples[i].WindSpeedMps);
            Assert.Equal(seqSamples[i].PrecipRateMmPerHour, parSamples[i].PrecipRateMmPerHour);
            Assert.Equal(seqSamples[i].GraupelFrac, parSamples[i].GraupelFrac);
            Assert.Equal(seqSamples[i].FrontPhase, parSamples[i].FrontPhase);
            Assert.Equal(seqSamples[i].ConvectiveStage, parSamples[i].ConvectiveStage);
            Assert.Equal(seqSamples[i].OutflowGustFrontSpeedMps, parSamples[i].OutflowGustFrontSpeedMps);
            Assert.Equal(seqSamples[i].ColdPoolTempDeltaC, parSamples[i].ColdPoolTempDeltaC);
        }

        // 2. True 1:1 Colorado Front Range ASL scale (2,400-4,400 m): wind speedup & hydrostatic pressure lapse.
        Assert.Equal(2400.0, weather.SnowLutMinElevAslMeters.Meters().ToDisplayDouble(), 6);
        Assert.Equal(4400.0, weather.SnowLutMaxElevAslMeters.Meters().ToDisplayDouble(), 6);

        double wValley = RockiesWeatherModel.ComputeAltitudeWindScale(Meter.Create(2650.0)).ToDisplayDouble();
        double wC1 = RockiesWeatherModel.ComputeAltitudeWindScale(C1ElevMeters).ToDisplayDouble();
        double wD1 = RockiesWeatherModel.ComputeAltitudeWindScale(D1ElevMeters).ToDisplayDouble();
        double w14er = RockiesWeatherModel.ComputeAltitudeWindScale(Meter.Create(4350.0)).ToDisplayDouble();
        Assert.Equal(0.88, wValley, 6);
        Assert.Equal(1.00, wC1, 6);
        Assert.Equal(1.55, wD1, 6);
        Assert.Equal(1.85, w14er, 6);

        PressureKpa stdSlp = PressureKpa.Kpa(Fraction.Of(101.325));
        double pValley = RockiesWeatherModel.ComputeStationPressureKpa(stdSlp, Meter.Create(2650.0), TempC.C(4.0)).Kpa().ToDisplayDouble();
        double pC1 = RockiesWeatherModel.ComputeStationPressureKpa(stdSlp, C1ElevMeters, TempC.C(1.5)).Kpa().ToDisplayDouble();
        double pD1 = RockiesWeatherModel.ComputeStationPressureKpa(stdSlp, D1ElevMeters, TempC.C(-3.2)).Kpa().ToDisplayDouble();
        double p14er = RockiesWeatherModel.ComputeStationPressureKpa(stdSlp, Meter.Create(4350.0), TempC.C(-7.0)).Kpa().ToDisplayDouble();
        Assert.InRange(pValley, 72.0, 76.0);
        Assert.InRange(pC1, 69.0, 72.5);
        Assert.InRange(pD1, 63.0, 66.5);
        Assert.InRange(p14er, 58.0, 62.0);
        Assert.True(pValley > pC1 && pC1 > pD1 && pD1 > p14er);

        // 3. PressureTendencyKpaPerHour unit conversions and finite domain guards.
        PressureTendencyKpaPerHour fall = PressureTendencyKpaPerHour.FromDelta(
            PressureKpa.Kpa(Fraction.Of(100.1)),
            PressureKpa.Kpa(Fraction.Of(100.7)),
            WorldHours.Hours(3.0));
        Assert.Equal(-0.2, fall.KpaPerHour().ToDisplayDouble(), 6);
        Assert.Equal(-2.0, fall.HpaPerHour().ToDisplayDouble(), 6);
        Assert.Equal(-0.6, (fall * WorldHours.Hours(3.0)).ToDisplayDouble(), 6);
        Assert.Throws<ArgumentOutOfRangeException>(() => PressureTendencyKpaPerHour.KpaPerHour(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PressureTendencyKpaPerHour.KpaPerHour(double.PositiveInfinity));

        // 4. 1-arg SampleCell(elev) scales wind by true ASL elevation, and TryFindNextColdFrontPassageTime returns false for overrides.
        var overrideModel = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(12.0));
        overrideModel.Override = RockiesWeatherOverride.ChinookWindstorm;
        RockiesWeatherSample c1Cell = overrideModel.SampleCell(C1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero);
        RockiesWeatherSample d1Cell = overrideModel.SampleCell(D1ElevMeters, Fraction.Zero, Fraction.One, Fraction.Zero);
        Assert.Equal(1.55, (d1Cell.WindSpeedMps / c1Cell.WindSpeedMps).ToDisplayDouble(), 6);
        Assert.False(overrideModel.TryFindNextColdFrontPassageTime(
            WorldTimeSeconds.Zero, WorldSeconds.Seconds(30.0 * 86400.0), out _));
    }

    [Fact]
    public void CloudPhysicsExposure_LclConvectiveCellsColdFrontPlaneAndChinookWeightAreDeterministicAndCoupled()
    {
        // 1. Magnus-Tetens dewpoint (Lawrence 2005) & Espy LCL cloud base monotonicity, bounds, and regime contrast.
        TempC satDew = RockiesWeatherModel.ComputeDewpointC(TempC.C(20.0), Fraction.One);
        Assert.InRange(satDew.Celsius().ToDisplayDouble(), 19.99, 20.01);
        Meter satLcl = RockiesWeatherModel.ComputeLclCloudBaseAslMeters(TempC.C(20.0), Fraction.One, C1ElevMeters);
        Assert.Equal((C1ElevMeters + Meter.Create(50.0)).Meters().ToDisplayDouble(), satLcl.Meters().ToDisplayDouble(), 6);

        TempC midDew = RockiesWeatherModel.ComputeDewpointC(TempC.C(20.0), Fraction.Of(0.50));
        Assert.InRange(midDew.Celsius().ToDisplayDouble(), 9.0, 9.5);
        Meter midLcl = RockiesWeatherModel.ComputeLclCloudBaseAslMeters(TempC.C(20.0), Fraction.Of(0.50), C1ElevMeters);
        Assert.InRange((midLcl - C1ElevMeters).Meters().ToDisplayDouble(), 1300.0, 1400.0);

        Meter dryLcl = RockiesWeatherModel.ComputeLclCloudBaseAslMeters(TempC.C(20.0), Fraction.Of(0.01), C1ElevMeters);
        Assert.Equal((C1ElevMeters + Meter.Create(5000.0)).Meters().ToDisplayDouble(), dryLcl.Meters().ToDisplayDouble(), 6);
        Assert.True(satLcl < midLcl && midLcl < dryLcl, "Expected LCL to rise monotonically as RH falls.");

        var clear = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ClearWarm };
        var chinook = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ChinookWindstorm };
        var upslope = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(105.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.SpringUpslopeStorm };
        var monsoon = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(15.0))
            { Override = RockiesWeatherOverride.SummerMonsoonStorm };

        double clearAgl = (clear.SampleLclCloudBaseAslMeters(Meter.Zero, Meter.Zero, C1ElevMeters) - C1ElevMeters).Meters().ToDisplayDouble();
        double chinookAgl = (chinook.SampleLclCloudBaseAslMeters(Meter.Zero, Meter.Zero, C1ElevMeters) - C1ElevMeters).Meters().ToDisplayDouble();
        double upslopeAgl = (upslope.SampleLclCloudBaseAslMeters(Meter.Zero, Meter.Zero, C1ElevMeters) - C1ElevMeters).Meters().ToDisplayDouble();
        double monsoonCoreAgl = (monsoon.SampleLclCloudBaseAslMeters(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Zero) - C1ElevMeters).Meters().ToDisplayDouble();

        Assert.True(upslopeAgl < 450.0 && monsoonCoreAgl < 550.0,
            $"Expected humid storm cloud bases low above terrain: upslope={upslopeAgl:F0} m, monsoon={monsoonCoreAgl:F0} m.");
        Assert.True(clearAgl > 1400.0 && chinookAgl > 2200.0,
            $"Expected dry ClearWarm/Chinook LCL cloud bases high: clear={clearAgl:F0} m, chinook={chinookAgl:F0} m.");
        Assert.True(upslopeAgl < clearAgl * 0.35 && monsoonCoreAgl < chinookAgl * 0.30);

        // 2. FillActiveConvectiveCells: SummerMonsoonStorm override overhead Mature core, distance ordering, anvil shift, and 1:1 SampleAt alignment.
        ConvectiveCloudCellInfo[] overrideCells = new ConvectiveCloudCellInfo[6];
        int overrideCount = monsoon.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, overrideCells);
        Assert.Equal(6, overrideCount);
        Assert.Equal(ConvectiveStage.Mature, overrideCells[0].Stage);
        Assert.InRange(overrideCells[0].CenterXMeters.Meters().ToDisplayDouble(), -1.0, 1.0);
        Assert.InRange(overrideCells[0].CenterZMeters.Meters().ToDisplayDouble(), -1.0, 1.0);
        Assert.Equal(2200.0, overrideCells[0].CoreRadiusMeters.Meters().ToDisplayDouble(), 4);
        Assert.Equal(36.0, overrideCells[0].PeakPrecipMmPerHour.MmPerHour().ToDisplayDouble(), 4);
        Assert.True(overrideCells[0].AnvilShiftXMeters > Meter.Create(500.0),
            $"Expected down-shear ENE anvil shift > 500 m, got dx={overrideCells[0].AnvilShiftXMeters}, dz={overrideCells[0].AnvilShiftZMeters}.");

        double prevDist = -1.0;
        for (int i = 0; i < overrideCount; i++)
        {
            double cx = overrideCells[i].CenterXMeters.Meters().ToDisplayDouble();
            double cz = overrideCells[i].CenterZMeters.Meters().ToDisplayDouble();
            double dist = Math.Sqrt(cx * cx + cz * cz);
            Assert.True(dist <= 35000.0 + 1e-6, $"Cell {i} exceeded 35 km search radius: {dist:F1} m.");
            Assert.True(dist >= prevDist - 1e-6, $"Cells not sorted ascending by distance at index {i}: {dist:F1} < {prevDist:F1}.");
            prevDist = dist;
        }

        RockiesWeatherSample coreSample = monsoon.SampleAt(
            overrideCells[0].CenterXMeters, overrideCells[0].CenterZMeters, C1ElevMeters, WorldTimeSeconds.Zero);
        Assert.Equal(overrideCells[0].Stage, coreSample.ConvectiveStage);
        Assert.True(coreSample.PrecipRateMmPerHour.ToDisplayDouble() >= 30.0,
            $"Expected SampleAt at cell[0] core to match heavy convective rain >= 30 mm/h, got {coreSample.PrecipRateMmPerHour}.");

        // Bit-exact determinism across parallel queries + zero cells in non-convective overrides.
        ConvectiveCloudCellInfo[] parallelCells = new ConvectiveCloudCellInfo[6];
        Parallel.For(0, 8, idx =>
        {
            if (idx == 0)
                monsoon.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, parallelCells);
            else
            {
                Span<ConvectiveCloudCellInfo> scratch = stackalloc ConvectiveCloudCellInfo[6];
                monsoon.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, scratch);
            }
        });
        for (int i = 0; i < overrideCount; i++)
        {
            Assert.Equal(overrideCells[i].CenterXMeters, parallelCells[i].CenterXMeters);
            Assert.Equal(overrideCells[i].CenterZMeters, parallelCells[i].CenterZMeters);
            Assert.Equal(overrideCells[i].AgeFrac, parallelCells[i].AgeFrac);
            Assert.Equal(overrideCells[i].Stage, parallelCells[i].Stage);
            Assert.Equal(overrideCells[i].PeakPrecipMmPerHour, parallelCells[i].PeakPrecipMmPerHour);
        }
        Assert.Equal(0, clear.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, overrideCells));
        Assert.Equal(0, chinook.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, overrideCells));

        // Natural Auto summer monsoon cells align 1:1 with SampleAt at their mature core.
        var summerAuto = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(200.0), startHourOfDay: HourOfDay.Hours(14.5));
        bool foundNaturalMatureCell = false;
        ConvectiveCloudCellInfo[] autoCells = new ConvectiveCloudCellInfo[6];
        for (int day = 0; day < 25 && !foundNaturalMatureCell; day++)
        {
            WorldTimeSeconds tProbe = WorldTimeSeconds.FromDays(day);
            int n = summerAuto.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, tProbe, autoCells);
            for (int i = 0; i < n; i++)
            {
                if (autoCells[i].Stage == ConvectiveStage.Mature
                    && autoCells[i].AgeFrac > Fraction.Of(0.35)
                    && autoCells[i].AgeFrac < Fraction.Of(0.65))
                {
                    RockiesWeatherSample s = summerAuto.SampleAt(
                        autoCells[i].CenterXMeters, autoCells[i].CenterZMeters, C1ElevMeters, tProbe);
                    Assert.Equal(ConvectiveStage.Mature, s.ConvectiveStage);
                    Assert.True(s.PrecipRateMmPerHour.ToDisplayDouble() >= autoCells[i].PeakPrecipMmPerHour.MmPerHour().ToDisplayDouble() * 0.85,
                        $"Expected natural mature cell center precip ({s.PrecipRateMmPerHour}) close to PeakPrecip ({autoCells[i].PeakPrecipMmPerHour}).");
                    foundNaturalMatureCell = true;
                    break;
                }
            }
        }
        Assert.True(foundNaturalMatureCell, "Expected at least one active natural summer monsoon Mature cell within 25 July/Aug afternoons.");

        // 3. TryGetActiveColdFrontGeometry: monotonic signed-distance progression at front speed, spatial plane identity, and override guard.
        var frontModel = new RockiesWeatherModel(seed: 101, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(75.0), startHourOfDay: HourOfDay.Hours(6.0));
        Assert.True(frontModel.TryFindNextColdFrontPassageTime(
            WorldTimeSeconds.Zero, WorldSeconds.Seconds(30.0 * 86400.0), out WorldTimeSeconds passageTime));

        Assert.True(frontModel.TryGetActiveColdFrontGeometry(Meter.Zero, Meter.Zero, passageTime - WorldSeconds.Seconds(14400.0), out ColdFrontCloudGeometry preFront));
        Assert.True(frontModel.TryGetActiveColdFrontGeometry(Meter.Zero, Meter.Zero, passageTime, out ColdFrontCloudGeometry atFront));
        Assert.True(frontModel.TryGetActiveColdFrontGeometry(Meter.Zero, Meter.Zero, passageTime + WorldSeconds.Seconds(14400.0), out ColdFrontCloudGeometry postFront));

        double normalLen = Math.Sqrt(
            atFront.NormalXFrac.ToDisplayDouble() * atFront.NormalXFrac.ToDisplayDouble()
            + atFront.NormalZFrac.ToDisplayDouble() * atFront.NormalZFrac.ToDisplayDouble());
        Assert.InRange(normalLen, 0.9999, 1.0001);
        Assert.True(preFront.SignedDistMeters > Meter.Create(100000.0), $"Expected pre-frontal signed distance > 100 km ahead of front, got {preFront.SignedDistMeters}.");
        Assert.InRange(atFront.SignedDistMeters.Meters().ToDisplayDouble(), -1.0, 1.0);
        Assert.True(postFront.SignedDistMeters < Meter.Create(-100000.0), $"Expected post-frontal signed distance < -100 km behind front, got {postFront.SignedDistMeters}.");

        // Constant front speed check: d(SignedDist)/dt == -FrontSpeedMps.
        double observedSpeedMps = (preFront.SignedDistMeters - postFront.SignedDistMeters).Meters().ToDisplayDouble() / 28800.0;
        Assert.Equal(atFront.FrontSpeedMps.Mps().ToDisplayDouble(), observedSpeedMps, 4);
        Assert.InRange(atFront.FrontSpeedMps.Mps().ToDisplayDouble(), 10.0, 15.0);
        Assert.InRange(atFront.PreDurationSeconds.Seconds().ToDisplayDouble(), 9.0 * 3600.0, 16.0 * 3600.0);
        Assert.InRange(atFront.PostDurationSeconds.Seconds().ToDisplayDouble(), 9.0 * 3600.0, 14.0 * 3600.0);
        Assert.True(atFront.ActivityFrac > Fraction.Of(0.95));
        Assert.True(atFront.SquallPeakMmPerHour > PrecipRateMmPerHour.Zero);

        // Affine plane identity: stepping +5 km along front normal adds exactly +5 km to SignedDistMeters.
        Meter shiftedX = Meter.Meters(atFront.NormalXFrac * Fraction.Of(5000.0));
        Meter shiftedZ = Meter.Meters(atFront.NormalZFrac * Fraction.Of(5000.0));
        Assert.True(frontModel.TryGetActiveColdFrontGeometry(shiftedX, shiftedZ, passageTime, out ColdFrontCloudGeometry shiftedFront));
        Assert.InRange((shiftedFront.SignedDistMeters - atFront.SignedDistMeters).Meters().ToDisplayDouble(), 4999.0, 5001.0);
        Assert.False(clear.TryGetActiveColdFrontGeometry(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, out _));

        // 4. CurrentChinookWeightFrac & SampleChinookWeightAt: override == 1, natural cool-season Chinook peaks > 0.5, summer == 0.
        Assert.Equal(Fraction.One, chinook.CurrentChinookWeightFrac);
        Assert.Equal(Fraction.One, chinook.SampleChinookWeightAt(WorldTimeSeconds.Zero));
        Assert.Equal(Fraction.Zero, clear.CurrentChinookWeightFrac);
        Assert.Equal(Fraction.Zero, clear.SampleChinookWeightAt(WorldTimeSeconds.Zero));
        Assert.Equal(Fraction.Zero, summerAuto.SampleChinookWeightAt(WorldTimeSeconds.Zero));

        var winterAuto = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(15.0), startHourOfDay: HourOfDay.Hours(0.0));
        Fraction peakNaturalChinook = Fraction.Zero;
        WorldTimeSeconds peakChinookTime = WorldTimeSeconds.Zero;
        for (int h = 0; h < 90 * 24; h += 2)
        {
            WorldTimeSeconds t = WorldTimeSeconds.FromHours(h);
            Fraction w = winterAuto.SampleChinookWeightAt(t);
            if (w > peakNaturalChinook)
            {
                peakNaturalChinook = w;
                peakChinookTime = t;
            }
        }
        Assert.True(peakNaturalChinook > Fraction.Of(0.50),
            $"Expected natural cool-season Chinook event weight > 0.50 over 90 winter days, got {peakNaturalChinook}.");

        // Live CurrentChinookWeightFrac matches stateless SampleChinookWeightAt at the exact same timestamp.
        var liveAtPeak = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(15.0), startHourOfDay: HourOfDay.Hours(0.0));
        liveAtPeak.Advance(Second.Seconds(peakChinookTime.Seconds()));
        Assert.Equal(peakNaturalChinook.ToDisplayDouble(), liveAtPeak.CurrentChinookWeightFrac.ToDisplayDouble(), 6);
    }

    [Fact]
    public void LunarEphemeris40N_SynodicPeriodOppositionSurgeTransitDelayUnitVectorAndSiderealRate()
    {
        // 1. Track full/new moon extrema across 13 lunations (~385 days from 2026 Jan 1) to verify
        //    true ~29.53059-day synodic cycle, Krisciunas-Schaefer (1991) opposition surge (~10x quarter dimming),
        //    and unit-length MoonDir everywhere.
        const int totalHours = 385 * 24;
        var fullMoonHours = new List<int>();
        var newMoonHours = new List<int>();
        double[] illum = new double[totalHours];
        LunarState[] states = new LunarState[totalHours];

        for (int h = 0; h < totalHours; h++)
        {
            LunarState st = RockiesWeatherModel.SampleLunarState(
                WorldTimeSeconds.FromHours(h), startDayOfYear: 1, startHourOfDay: HourOfDay.Hours(0.0), year: 2026);
            states[h] = st;
            illum[h] = st.IlluminationFrac.ToDisplayDouble();

            double mx = st.MoonDirXFrac.ToDisplayDouble();
            double my = st.MoonDirYFrac.ToDisplayDouble();
            double mz = st.MoonDirZFrac.ToDisplayDouble();
            Assert.InRange(mx * mx + my * my + mz * mz, 0.99999999, 1.00000001);
            Assert.InRange(st.PhaseAngleRad.ToDisplayDouble(), 0.0, Math.PI + 1e-9);
            Assert.InRange(st.ElongationRad.ToDisplayDouble(), 0.0, 2.0 * Math.PI);
            Assert.InRange(st.LocalSiderealTimeRad.ToDisplayDouble(), 0.0, 2.0 * Math.PI);
        }

        for (int h = 1; h < totalHours - 1; h++)
        {
            if (illum[h] > 0.99 && illum[h] >= illum[h - 1] && illum[h] > illum[h + 1])
                fullMoonHours.Add(h);
            if (illum[h] < 0.01 && illum[h] <= illum[h - 1] && illum[h] < illum[h + 1])
                newMoonHours.Add(h);
        }

        Assert.True(fullMoonHours.Count >= 12, $"Expected >= 12 full moons in 385 days, found {fullMoonHours.Count}.");
        Assert.True(newMoonHours.Count >= 12, $"Expected >= 12 new moons in 385 days, found {newMoonHours.Count}.");

        for (int i = 1; i < fullMoonHours.Count; i++)
        {
            double synodicDays = (fullMoonHours[i] - fullMoonHours[i - 1]) / 24.0;
            Assert.InRange(synodicDays, 29.1, 29.95);
        }
        double meanSynodicDays = (fullMoonHours[fullMoonHours.Count - 1] - fullMoonHours[0]) / (24.0 * (fullMoonHours.Count - 1));
        Assert.InRange(meanSynodicDays, 29.45, 29.62); // True synodic month = 29.53059 d

        // Full moon vs Quarter moon vs New moon Krisciunas-Schaefer (1991) opposition surge.
        LunarState fullState = states[fullMoonHours[0]];
        LunarState newState = states[newMoonHours[0]];
        Assert.True(fullState.IlluminationFrac.ToDisplayDouble() > 0.995);
        Assert.True(fullState.RelativeMoonlightFluxFrac.ToDisplayDouble() > 0.85,
            $"Expected full moon relative flux > 0.85, got {fullState.RelativeMoonlightFluxFrac}.");
        Assert.True(newState.IlluminationFrac.ToDisplayDouble() < 0.005);
        Assert.True(newState.RelativeMoonlightFluxFrac.ToDisplayDouble() < 0.001,
            $"Expected new moon relative flux < 0.001, got {newState.RelativeMoonlightFluxFrac}.");

        // Locate exact quarter moon (~50% illuminated, phase angle ~pi/2) between first full & next new moon.
        int quarterHour = -1;
        double bestQuarterErr = double.MaxValue;
        for (int h = fullMoonHours[0]; h < fullMoonHours[1]; h++)
        {
            double err = Math.Abs(illum[h] - 0.50);
            if (err < bestQuarterErr)
            {
                bestQuarterErr = err;
                quarterHour = h;
            }
        }
        LunarState quarterState = states[quarterHour];
        Assert.InRange(quarterState.IlluminationFrac.ToDisplayDouble(), 0.48, 0.52);
        Assert.InRange(quarterState.RelativeMoonlightFluxFrac.ToDisplayDouble(), 0.08, 0.12); // ~10x dimmer than full moon!

        // 2. Daily upper meridian transit occurs ~50 min later per solar day; rises East (+X), transits South (+Z), sets West (-X).
        var transitHours = new List<double>();
        double searchStartH = fullMoonHours[1] - 13.0;
        for (int day = 0; day < 10; day++)
        {
            // Scan at 1-min resolution (26 h window on day 0, then [prev + 22 h, prev + 27 h] on subsequent days).
            double bestH = searchStartH;
            double bestY = double.MinValue;
            double scanStart = day == 0 ? searchStartH : transitHours[day - 1] + 22.0;
            int totalMin = day == 0 ? 26 * 60 : 5 * 60;
            for (int m = 0; m <= totalMin; m++)
            {
                double h = scanStart + m / 60.0;
                LunarState s = RockiesWeatherModel.SampleLunarState(
                    WorldTimeSeconds.FromHours(h), 1, HourOfDay.Hours(0.0), 2026);
                double y = s.MoonDirYFrac.ToDisplayDouble();
                if (y > bestY)
                {
                    bestY = y;
                    bestH = h;
                }
            }
            transitHours.Add(bestH);
        }

        double totalDelayMin = 0.0;
        for (int i = 1; i < transitHours.Count; i++)
        {
            double delayMin = (transitHours[i] - transitHours[i - 1] - 24.0) * 60.0;
            Assert.InRange(delayMin, 38.0, 68.0);
            totalDelayMin += delayMin;
        }
        double meanDelayMin = totalDelayMin / (transitHours.Count - 1);
        Assert.InRange(meanDelayMin, 44.0, 58.0); // Mean lunar transit retardation ~50.4 min/day

        // Verify East-rising (+X), South-transiting (+Z, +Y), West-setting (-X) geometry around full moon transit.
        double fullTransitH = transitHours[0];
        LunarState rising = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.FromHours(fullTransitH - 5.5), 1, HourOfDay.Hours(0.0), 2026);
        LunarState transiting = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.FromHours(fullTransitH), 1, HourOfDay.Hours(0.0), 2026);
        LunarState setting = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.FromHours(fullTransitH + 5.5), 1, HourOfDay.Hours(0.0), 2026);
        Assert.True(rising.MoonDirXFrac.ToDisplayDouble() > 0.50, $"Expected Moon rising in East (+X), got {rising.MoonDirXFrac}.");
        Assert.True(transiting.MoonDirYFrac.ToDisplayDouble() > 0.35 && transiting.MoonDirZFrac.ToDisplayDouble() > 0.10,
            $"Expected Moon high in South (+Z) at 40N transit, got y={transiting.MoonDirYFrac}, z={transiting.MoonDirZFrac}.");
        Assert.True(setting.MoonDirXFrac.ToDisplayDouble() < -0.50, $"Expected Moon setting in West (-X), got {setting.MoonDirXFrac}.");

        // 3. Exact sidereal-day advance rate: 2*pi * (366.2422 / 365.2422) per mean solar day.
        LunarState lst0 = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.Zero, 121, HourOfDay.Hours(0.0), 2026);
        LunarState lst1 = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.FromDays(1.0), 121, HourOfDay.Hours(0.0), 2026);
        double deltaLst = lst1.LocalSiderealTimeRad.ToDisplayDouble() - lst0.LocalSiderealTimeRad.ToDisplayDouble();
        if (deltaLst < 0.0) deltaLst += 2.0 * Math.PI;
        double expectedSolarDaySiderealAdvance = 2.0 * Math.PI * (366.2422 / 365.2422 - 1.0); // ~0.0172028 rad
        Assert.InRange(Math.Abs(deltaLst - expectedSolarDaySiderealAdvance), 0.0, 1e-4);

        // 4. Live CurrentLunarState matches stateless SampleLunarStateAt & SampleLunarState bit-for-bit across Parallel.For.
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(22.0));
        weather.Advance(Second.Create(18000.0)); // +5 hours
        LunarState expectedLive = RockiesWeatherModel.SampleLunarState(
            WorldTimeSeconds.Seconds(18000.0), startDayOfYear: 205, startHourOfDay: HourOfDay.Hours(22.0), year: 2026);
        LunarState statelessInst = weather.SampleLunarStateAt(WorldTimeSeconds.Seconds(18000.0));
        Assert.Equal(expectedLive.MoonDirXFrac, weather.CurrentLunarState.MoonDirXFrac);
        Assert.Equal(expectedLive.MoonDirYFrac, weather.CurrentLunarState.MoonDirYFrac);
        Assert.Equal(expectedLive.MoonDirZFrac, weather.CurrentLunarState.MoonDirZFrac);
        Assert.Equal(expectedLive.PhaseAngleRad, weather.CurrentLunarState.PhaseAngleRad);
        Assert.Equal(expectedLive.IlluminationFrac, weather.CurrentLunarState.IlluminationFrac);
        Assert.Equal(expectedLive.RelativeMoonlightFluxFrac, weather.CurrentLunarState.RelativeMoonlightFluxFrac);
        Assert.Equal(expectedLive.LocalSiderealTimeRad, weather.CurrentLunarState.LocalSiderealTimeRad);
        Assert.Equal(expectedLive.LocalSiderealTimeRad, statelessInst.LocalSiderealTimeRad);

        LunarState[] parLunar = new LunarState[16];
        Parallel.For(0, 16, i =>
        {
            parLunar[i] = weather.SampleLunarStateAt(WorldTimeSeconds.FromDays(-120.0 + i * 17.3));
        });
        for (int i = 0; i < 16; i++)
        {
            LunarState seq = weather.SampleLunarStateAt(WorldTimeSeconds.FromDays(-120.0 + i * 17.3));
            Assert.Equal(seq.MoonDirXFrac, parLunar[i].MoonDirXFrac);
            Assert.Equal(seq.PhaseAngleRad, parLunar[i].PhaseAngleRad);
            Assert.Equal(seq.LocalSiderealTimeRad, parLunar[i].LocalSiderealTimeRad);
        }

        // 5. Fast intra-day SetHourOfDayWithinCurrentDay updates HourOfDay, SunDirY, and CurrentLunarState
        //    on the same calendar day without bumping ResetRevision or SnowpackRevision.
        int resetRevBefore = weather.ResetRevision;
        int snowRevBefore = weather.SnowpackRevision;
        int doyBefore = (int)Math.Floor(weather.DayOfYear.ToDisplayDouble());
        weather.SetHourOfDayWithinCurrentDay(HourOfDay.Hours(12.5));
        double noonSunY = weather.SunDirY.ToDisplayDouble();
        LunarState noonLunar = weather.CurrentLunarState;
        Assert.Equal(resetRevBefore, weather.ResetRevision);
        Assert.Equal(snowRevBefore, weather.SnowpackRevision);
        Assert.Equal(doyBefore, (int)Math.Floor(weather.DayOfYear.ToDisplayDouble()));
        Assert.InRange(weather.HourOfDay.Hours().ToDisplayDouble(), 12.49, 12.51);
        Assert.True(noonSunY > 0.70, $"Expected high summer midday sun, got SunDirY={noonSunY}.");

        weather.SetHourOfDayWithinCurrentDay(HourOfDay.Hours(23.5));
        Assert.Equal(resetRevBefore, weather.ResetRevision);
        Assert.Equal(snowRevBefore, weather.SnowpackRevision);
        Assert.Equal(doyBefore, (int)Math.Floor(weather.DayOfYear.ToDisplayDouble()));
        Assert.InRange(weather.HourOfDay.Hours().ToDisplayDouble(), 23.49, 23.51);
        Assert.True(weather.SunDirY < Fraction.Of(-0.25), $"Expected midnight sun below horizon, got SunDirY={weather.SunDirY}.");
        Assert.NotEqual(noonLunar.LocalSiderealTimeRad, weather.CurrentLunarState.LocalSiderealTimeRad);
        Assert.True(weather.SimTimeSeconds.Seconds().ToDisplayDouble() >= 0.0);
    }

    [Fact]
    public void Oct1SeedDrivenSnowpackLut_ExtendsTo2400mVariesBySeed_AndMonsoonTracksAreUnanchored()
    {
        // 1. Oct-1 water-year snowpack LUT integrates down to 2,400 m ASL and varies across world seeds.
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

        Assert.Equal(2400.0, seedA.SnowLutMinElevAslMeters.Meters().ToDisplayDouble(), 6);
        Assert.Equal(4400.0, seedA.SnowLutMaxElevAslMeters.Meters().ToDisplayDouble(), 6);

        int lutLen = RockiesWeatherModel.SnowLutElevBands * RockiesWeatherModel.SnowLutChannels;
        var lutA = new Meter[lutLen];
        var lutB = new Meter[lutLen];
        seedA.FillSnowpackLutSweMeters(lutA);
        seedB.FillSnowpackLutSweMeters(lutB);

        // Band 0 (2,400 m ASL) holds non-zero winter snowpack and top alpine band (4,400 m) holds strictly deeper snowpack.
        Meter lowBandA = lutA[0];
        Meter highBandA = lutA[(RockiesWeatherModel.SnowLutElevBands - 1) * RockiesWeatherModel.SnowLutChannels];
        Assert.True(lowBandA > Meter.Create(0.02),
            $"Expected non-trivial March 1 snowpack SWE at 2,400 m ASL (band 0), got {lowBandA}.");
        Assert.True(highBandA > lowBandA * Fraction.Of(1.5),
            $"Expected 4,400 m alpine snowpack ({highBandA}) >> 2,400 m foothills ({lowBandA}).");

        // Different world seeds integrate distinct Oct-1 synoptic storm histories into distinct snowpack LUTs.
        double maxSeedDiffM = 0.0;
        for (int i = 0; i < lutLen; i++)
        {
            double diff = Math.Abs((lutA[i] - lutB[i]).Meters().ToDisplayDouble());
            if (diff > maxSeedDiffM) maxSeedDiffM = diff;
        }
        Assert.True(maxSeedDiffM > 0.02,
            $"Expected worldSeed-driven Oct-1 snowpack integration to produce distinct SWE across seeds (maxDiff={maxSeedDiffM:F4} m).");

        // 2. Natural Auto summer monsoon storm tracks are tiled across the infinite world (unanchored from origin).
        var summer = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(195.0),
            startHourOfDay: HourOfDay.Hours(15.0));

        (Meter ProbeX, Meter ProbeZ)[] farRegions =
        {
            (Meter.Zero, Meter.Zero),
            (Meter.Create(18_000.0), Meter.Create(-14_000.0)),
            (Meter.Create(-24_000.0), Meter.Create(21_000.0)),
        };

        var cells = new ConvectiveCloudCellInfo[6];
        int regionsWithMonsoonCells = 0;
        var uniqueNearestCenters = new HashSet<(int CellXKm, int CellZKm)>();
        foreach ((Meter px, Meter pz) in farRegions)
        {
            bool sawCellInRegion = false;
            for (int day = 0; day < 25; day++)
            {
                WorldTimeSeconds t = WorldTimeSeconds.FromDays(day);
                int count = summer.FillActiveConvectiveCells(px, pz, t, cells);
                if (count > 0)
                {
                    sawCellInRegion = true;
                    double dx = (cells[0].CenterXMeters - px).Meters().ToDisplayDouble();
                    double dz = (cells[0].CenterZMeters - pz).Meters().ToDisplayDouble();
                    Assert.True(Math.Sqrt(dx * dx + dz * dz) <= 35_000.0 + 1e-3);
                    uniqueNearestCenters.Add((
                        (int)Math.Round(cells[0].CenterXMeters.Meters().ToDisplayDouble() / 1000.0),
                        (int)Math.Round(cells[0].CenterZMeters.Meters().ToDisplayDouble() / 1000.0)));
                }
            }
            if (sawCellInRegion)
                regionsWithMonsoonCells++;
        }

        Assert.Equal(farRegions.Length, regionsWithMonsoonCells);
        Assert.True(uniqueNearestCenters.Count >= 6,
            $"Expected unanchored monsoon storm cells distributed across distant regions & days, got only {uniqueNearestCenters.Count} distinct centers.");
    }
}
