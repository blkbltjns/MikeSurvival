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
            startDayOfYear: 1f,
            startHourOfDay: 0f);

        double janSumC1 = 0.0;
        double janSumD1 = 0.0;
        int janSamples = 0;

        double julSumC1 = 0.0;
        double julSumD1 = 0.0;
        int julSamples = 0;

        Second oneHour = Second.Create(3600.0);
        for (int hour = 0; hour < 365 * 24; hour++)
        {
            float doy = weather.DayOfYear;
            double c1Temp = weather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();
            double d1Temp = weather.SampleAirTempC(D1ElevMeters).Celsius().ToDisplayDouble();

            if (doy >= 1f && doy < 32f)
            {
                janSumC1 += c1Temp;
                janSumD1 += d1Temp;
                janSamples++;
            }
            else if (doy >= 182f && doy < 213f)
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
            startDayOfYear: 105f,
            startHourOfDay: 5f);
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
        var summer = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 172f, startHourOfDay: 12f);
        summer.Override = RockiesWeatherOverride.ClearWarm;
        double summerNoonHoriz = summer.SampleSlopeSolarWPerM2(0f, 1f, 0f, C1ElevMeters).ToDisplayDouble();
        double summerSouthSlope = summer.SampleSlopeSolarWPerM2(0f, 0.8660254f, 0.5f, C1ElevMeters).ToDisplayDouble();
        double summerNorthSlope = summer.SampleSlopeSolarWPerM2(0f, 0.8660254f, -0.5f, C1ElevMeters).ToDisplayDouble();

        var winter = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 355f, startHourOfDay: 12f);
        winter.Override = RockiesWeatherOverride.ClearWarm;
        double winterNoonHoriz = winter.SampleSlopeSolarWPerM2(0f, 1f, 0f, C1ElevMeters).ToDisplayDouble();
        double winterSouthSlope = winter.SampleSlopeSolarWPerM2(0f, 0.8660254f, 0.5f, C1ElevMeters).ToDisplayDouble();
        double winterNorthSlope = winter.SampleSlopeSolarWPerM2(0f, 0.8660254f, -0.5f, C1ElevMeters).ToDisplayDouble();

        Assert.True(summerNoonHoriz > 950.0, $"Expected summer midday horizontal irradiance > 950 W/m^2, got {summerNoonHoriz:F1}");
        Assert.True(summerNoonHoriz > winterNoonHoriz + 350.0,
            $"Expected summer midday ({summerNoonHoriz:F1}) >> winter midday ({winterNoonHoriz:F1})");
        Assert.True(summerSouthSlope > summerNorthSlope,
            $"Expected south-facing slope ({summerSouthSlope:F1}) > north-facing ({summerNorthSlope:F1}) in summer");
        Assert.True(winterSouthSlope > winterNorthSlope * 1.5,
            $"Expected south-facing slope ({winterSouthSlope:F1}) >> north-facing ({winterNorthSlope:F1}) in winter");

        winter.Advance(Second.Create(12.0 * 3600.0));
        Assert.Equal(0.0, winter.SampleSlopeSolarWPerM2(0f, 1f, 0f, C1ElevMeters).ToDisplayDouble());
    }

    [Fact]
    public void JenningsRainSnowPartition_ShiftsWarmerInDryAirAndSplitsValleyRainFromRidgeSnow()
    {
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters);

        double dryAt2C = weather.SampleRainFrac(TempC.C(2.0), Fraction.Of(0.25)).ToDisplayDouble();
        double humidAt2C = weather.SampleRainFrac(TempC.C(2.0), Fraction.Of(0.90)).ToDisplayDouble();
        Assert.True(dryAt2C < 0.2, $"Expected dry air at 2 C to be mostly snow, got rainFrac={dryAt2C:F2}");
        Assert.True(humidAt2C > 0.65, $"Expected humid air at 2 C to be mostly rain, got rainFrac={humidAt2C:F2}");

        weather.Reset(startDayOfYear: 125f, startHourOfDay: 14f);
        weather.Override = RockiesWeatherOverride.SpringUpslopeStorm;

        RockiesWeatherSample valley = weather.SampleCell(Meter.Create(2500.0), 0f, 1f, 0f);
        RockiesWeatherSample ridge = weather.SampleCell(D1ElevMeters, 0f, 1f, 0f);

        Assert.True(valley.RainFrac.ToDisplayDouble() > 0.85);
        Assert.True(ridge.RainFrac.ToDisplayDouble() < 0.15);
        Assert.True(valley.RainRateMmPerHour > ridge.RainRateMmPerHour);
        Assert.True(ridge.SnowSweRateMmPerHour > valley.SnowSweRateMmPerHour);
    }

    [Fact]
    public void MultiYearPrecipitation_ProducesAllFourSeasonsIncludingSummerAfternoonMonsoonsAndWinterSnowpack()
    {
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 1f, startHourOfDay: 0f);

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
            RockiesWeatherSample cell = weather.SampleCell(C1ElevMeters, 0f, 1f, 0f);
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

        double earlyWinter = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.40), 320f, TempC.C(-6.0)).ToDisplayDouble();
        double midWinter = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.90), 20f, TempC.C(-8.0)).ToDisplayDouble();
        double lateWinter = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(1.30), 75f, TempC.C(-3.0)).ToDisplayDouble();
        double ripeSpring = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(1.20), 145f, TempC.C(6.0)).ToDisplayDouble();

        Assert.InRange(RockiesWeatherModel.FreshSnowDensityKgPerM3, 50f, 100f);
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
        double sepFresh = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), 250f, TempC.C(-4.0)).ToDisplayDouble();
        double preOct = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), 273.9f, TempC.C(-4.0)).ToDisplayDouble();
        double postOct = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.30), 274.1f, TempC.C(-4.0)).ToDisplayDouble();
        Assert.InRange(sepFresh, 220.0, 260.0);
        Assert.True(Math.Abs(postOct - preOct) < 1.0, $"Discontinuity across DOY 274: {preOct:F2} -> {postOct:F2}");

        // Smooth ramp across [-1.5 C, +3.0 C] in spring melt season (no abrupt pop at 0 C).
        double belowZero = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.50), 100f, TempC.C(-0.05)).ToDisplayDouble();
        double aboveZero = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(0.50), 100f, TempC.C(0.05)).ToDisplayDouble();
        Assert.True(Math.Abs(aboveZero - belowZero) < 3.0,
            $"Abrupt jump across 0 C freeze/thaw: {belowZero:F2} -> {aboveZero:F2} kg/m^3");
    }

    [Fact]
    public void SnowpackEnergyBalance_SouthAndWestSlopesMeltFasterThanNorthEastAndCanopyShade()
    {
        float sin25 = MathF.Sin(25f * MathF.PI / 180f);
        float cos25 = MathF.Cos(25f * MathF.PI / 180f);

        // 1. Sub-freezing night: zero liquid snowmelt occurs and runoff stays at groundwater baseflow.
        var nightWeather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: 121f,
            startHourOfDay: 0f);
        nightWeather.Override = RockiesWeatherOverride.FreezingNight;
        double nightStartSwe = nightWeather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        nightWeather.Advance(Second.Create(4.0 * 3600.0));
        double nightEndSwe = nightWeather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double nightTempC = nightWeather.SampleAirTempC(C1ElevMeters).Celsius().ToDisplayDouble();
        double nightRunoff = nightWeather.SampleRunoffMultiplierFrac(C1ElevMeters).ToDisplayDouble();

        Assert.True(nightTempC < 0.0, $"Expected freezing night temp < 0 C, got {nightTempC:F2}");
        Assert.True(nightStartSwe - nightEndSwe < 0.001,
            $"Expected zero snowmelt below freezing (only tiny sublimation), lost {nightStartSwe - nightEndSwe:F5} m");
        Assert.InRange(nightRunoff, 0.20, 0.26);

        // 2. Clear warm May day (05:00 -> 19:00): directional solar + diurnal T(t) asymmetry.
        var dayWeather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: 121f,
            startHourOfDay: 5f);
        dayWeather.Override = RockiesWeatherOverride.ClearWarm;

        double startFlat = dayWeather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double startEast = dayWeather.SampleSnowSweMeters(C1ElevMeters, sin25, cos25, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double startWest = dayWeather.SampleSnowSweMeters(C1ElevMeters, -sin25, cos25, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double startShade = dayWeather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.One).Meters().ToDisplayDouble();

        dayWeather.Advance(Second.Create(14.0 * 3600.0)); // 05:00 -> 19:00

        double flat = dayWeather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double south = dayWeather.SampleSnowSweMeters(C1ElevMeters, 0f, cos25, sin25, Fraction.Zero).Meters().ToDisplayDouble();
        double north = dayWeather.SampleSnowSweMeters(C1ElevMeters, 0f, cos25, -sin25, Fraction.Zero).Meters().ToDisplayDouble();
        double east = dayWeather.SampleSnowSweMeters(C1ElevMeters, sin25, cos25, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double west = dayWeather.SampleSnowSweMeters(C1ElevMeters, -sin25, cos25, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double shade = dayWeather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.One).Meters().ToDisplayDouble();
        double afternoonRunoff = dayWeather.SampleRunoffMultiplierFrac(C1ElevMeters).ToDisplayDouble();

        Assert.True(flat < startFlat, $"Expected warm May day to melt OpenFlat ({startFlat:F4} -> {flat:F4})");
        Assert.True(south < north, $"Expected OpenSouth ({south:F4}) < OpenNorth ({north:F4})");
        Assert.True(west < east, $"Expected OpenWest ({west:F4}) < OpenEast ({east:F4})");
        Assert.True((startWest - west) > (startEast - east),
            $"Expected afternoon-sun West melt ({startWest - west:F4}) > morning-sun East melt ({startEast - east:F4})");
        Assert.True(shade > flat, $"Expected CanopyShaded ({shade:F4}) > OpenFlat ({flat:F4})");
        Assert.True((startShade - shade) < (startFlat - flat),
            $"Expected CanopyShaded melt ({startShade - shade:F4}) < OpenFlat melt ({startFlat - flat:F4})");
        Assert.True(afternoonRunoff > nightRunoff + 0.25,
            $"Expected afternoon snowmelt to swell stream runoff ({afternoonRunoff:F2} > {nightRunoff:F2})");
    }

    [Fact]
    public void SnowpackEnergyBalance_WinterSnowstormAccumulatesSweAndWarmSunnyDayDepletesIt()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: 15f,
            startHourOfDay: 6f);
        weather.Override = RockiesWeatherOverride.WinterSnowstorm;

        double beforeFlat = weather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double beforeShade = weather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.One).Meters().ToDisplayDouble();

        weather.Advance(Second.Create(12.0 * 3600.0));

        double afterStormFlat = weather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double afterStormShade = weather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.One).Meters().ToDisplayDouble();
        int stormRev = weather.SnowpackRevision;

        Assert.True(afterStormFlat > beforeFlat + 0.01,
            $"Expected winter snowstorm to accumulate SWE ({beforeFlat:F4} -> {afterStormFlat:F4})");
        Assert.True(afterStormShade > beforeShade,
            $"Expected canopy under-story to accumulate SWE during storm ({beforeShade:F4} -> {afterStormShade:F4})");
        Assert.True((afterStormFlat - beforeFlat) > (afterStormShade - beforeShade),
            "Expected canopy snowfall interception to reduce under-canopy accumulation relative to open flat");

        // Warm sunny spring day with positive temperature offset monotonically depletes SWE.
        weather.Reset(startDayOfYear: 121f, startHourOfDay: 8f);
        weather.Override = RockiesWeatherOverride.ClearWarm;

        var lut = new float[RockiesWeatherModel.SnowLutElevBands * RockiesWeatherModel.SnowLutChannels];
        weather.FillSnowpackLutSweMeters(lut);
        Assert.True(lut[0] > 0f);

        double prevSwe = weather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        for (int hour = 0; hour < 8; hour++)
        {
            weather.Advance(Second.Create(3600.0), TempC.C(6.0));
            double nextSwe = weather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
            Assert.True(nextSwe < prevSwe,
                $"Expected monotonic warm afternoon melt at step {hour}: {prevSwe:F4} -> {nextSwe:F4}");
            prevSwe = nextSwe;
        }
        Assert.True(weather.SnowpackRevision > stormRev);

        // Late-summer bare terrain (zero SWE) subsides to groundwater baseflow.
        weather.Reset(startDayOfYear: 225f, startHourOfDay: 12f);
        weather.Override = RockiesWeatherOverride.ClearWarm;
        weather.Advance(Second.Create(6.0 * 3600.0));
        double summerBareSwe = weather.SampleSnowSweMeters(C1ElevMeters, 0f, 1f, 0f, Fraction.Zero).Meters().ToDisplayDouble();
        double summerBaseflow = weather.SampleRunoffMultiplierFrac(C1ElevMeters).ToDisplayDouble();
        Assert.Equal(0.0, summerBareSwe, 6);
        Assert.InRange(summerBaseflow, 0.24, 0.28);
    }

    [Fact]
    public void AlpineBlizzard_ProducesHeavySnowbandRatesAndKaimalWindGustsWithVeering()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: 20f,
            startHourOfDay: 14f);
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
            double azRad = weather.SynopticWindAzimuthRad;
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
        weather.Reset(startDayOfYear: 20f, startHourOfDay: 14f);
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
            startDayOfYear: 1f,
            startHourOfDay: 0f);

        int calmSnowHours = 0;
        int breezySnowHours = 0;
        int windySnowHours = 0;
        double minSnowWindMps = double.MaxValue;
        double maxSnowWindMps = 0.0;

        Second threeHours = Second.Create(3.0 * 3600.0);
        for (int step = 0; step < 365 * 8 * 2; step++)
        {
            RockiesWeatherSample sample = weather.SampleCell(C1ElevMeters, 0f, 1f, 0f);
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
            startDayOfYear: 121f,
            startHourOfDay: 0f);
        var twin = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: 121f,
            startHourOfDay: 0f);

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
        Assert.Equal(121f, weather.DayOfYear, 3);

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
            startDayOfYear: 1f,
            startHourOfDay: 0f);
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
        var live = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: 121f, startHourOfDay: 7f);
        live.Advance(Second.Create(18.0 * 3600.0));
        RockiesWeatherSample liveSample = live.SampleCell(C1ElevMeters, 0f, 1f, 0f);
        RockiesWeatherSample statelessSample = live.SampleAt(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.FromHours(18.0));
        Assert.Equal(liveSample.AirTempC.Celsius().ToDisplayDouble(), statelessSample.AirTempC.Celsius().ToDisplayDouble(), 9);
        Assert.Equal(liveSample.CloudCoverFrac.ToDisplayDouble(), statelessSample.CloudCoverFrac.ToDisplayDouble(), 9);
        Assert.Equal(liveSample.RelativeHumidityFrac.ToDisplayDouble(), statelessSample.RelativeHumidityFrac.ToDisplayDouble(), 9);
        Assert.Equal(liveSample.SolarRadiationWPerM2.ToDisplayDouble(), statelessSample.SolarRadiationWPerM2.ToDisplayDouble(), 9);
        Assert.Equal(liveSample.PrecipRateMmPerHour.ToDisplayDouble(), statelessSample.PrecipRateMmPerHour.ToDisplayDouble(), 9);
    }
}
