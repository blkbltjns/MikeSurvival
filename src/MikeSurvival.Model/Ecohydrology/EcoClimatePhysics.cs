using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Pure deterministic Colorado Front Range (40°N; Barry 1973; Knowles et al. 2015) thermodynamics
/// and 12-month climatology helper composed strictly through <see cref="MikeSurvival.Model"/> units.
/// </summary>
public static class EcoClimatePhysics
{
    public static readonly AngleRad LatitudeRad = AngleRad.Degrees(Fraction.Of(40.0));
    public static readonly Meter ReferenceElevationMeters = Meter.Create(3000.0);
    private static readonly TempLapseCPerMeter EnvironmentalLapseRate = TempLapseCPerMeter.CPerMeter(-0.0065); // -6.5 C / km (Barry 1973)
    private static readonly PressureKpa SeaLevelPressureKpa = PressureKpa.Kpa(101.325);
    private static readonly Fraction BarometricLapsePerMeter = Fraction.Of(2.25577e-5);
    private static readonly Fraction BarometricExponent = Fraction.Of(5.25588);
    private static readonly Fraction MagnusA = Fraction.Of(0.6108);
    private static readonly Fraction MagnusB = Fraction.Of(17.27);
    private static readonly Fraction MagnusC = Fraction.Of(237.3);
    private static readonly Fraction MagnusSlopeCoeff = Fraction.Of(4098.0);
    private static readonly Fraction Sin20Deg = AngleRad.Degrees(Fraction.Of(20.0)).Sin();
    private static readonly Fraction DaysPerYear = Fraction.Of(365.0);
    private static readonly Fraction HoursPerDay = Fraction.Of(24.0);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);
    private static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);
    private static readonly WorldSeconds QuarterDaySeconds = WorldSeconds.Seconds(21600.0);
    private static readonly TempC GddBaseTempC = TempC.C(5.0);
    private static readonly TempC MeanAnnualRefTempC = TempC.C(1.6);
    private static readonly TempDeltaC SeasonalTempAmpC = TempDeltaC.DeltaC(11.0);
    private static readonly TempDeltaC AspectTempBiasMaxC = TempDeltaC.DeltaC(-1.4);
    private static readonly TempDeltaC DaytimeTempWarmingC = TempDeltaC.DeltaC(3.5);
    private static readonly TempDeltaC SynopticTempNoiseAmpC = TempDeltaC.DeltaC(2.8);
    private static readonly TempDeltaC DiurnalTempAmpC = TempDeltaC.DeltaC(5.5);
    private static readonly TempDeltaC CanonicalDailyMinDropC = TempDeltaC.DeltaC(4.0);
    private static readonly IrradianceWPerM2 ClearSkySubDailyPeakWPerM2 = IrradianceWPerM2.WPerM2(1050.0);
    private static readonly AngleRad MaxSolarDeclinationRad = AngleRad.Radians(Fraction.Of(0.409));
    private static readonly Fraction SeasonalPhaseOffsetDays = Fraction.Of(108.0);
    private static readonly Fraction EquinoxDayOffset = Fraction.Of(81.0);

    // Precomputed 12-month climatology table (mid-month DOYs)
    private static readonly Fraction[] MonthSeasonalPhase;
    private static readonly Fraction[] MonthDays = new Fraction[]
    {
        Fraction.Of(31), Fraction.Of(28), Fraction.Of(31), Fraction.Of(30),
        Fraction.Of(31), Fraction.Of(30), Fraction.Of(31), Fraction.Of(31),
        Fraction.Of(30), Fraction.Of(31), Fraction.Of(30), Fraction.Of(31),
    };
    private static readonly bool[] MonthIsGrowing = new bool[]
    {
        false, false, false, false, true, true, true, true, true, false, false, false,
    };

    static EcoClimatePhysics()
    {
        MonthSeasonalPhase = new Fraction[12];
        int[] midDoys = new int[] { 15, 45, 75, 105, 135, 166, 196, 227, 258, 288, 319, 349 };
        for (int m = 0; m < 12; m++)
        {
            Fraction doy = Fraction.Of(midDoys[m]);
            MonthSeasonalPhase[m] = (AngleRad.TwoPi * ((doy - SeasonalPhaseOffsetDays) / DaysPerYear)).Sin();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureKpa SatVaporPressure(TempC tempC)
    {
        Fraction t = tempC.Celsius();
        return PressureKpa.Kpa(MagnusA * (MagnusB * t / (t + MagnusC)).Exp());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC VaporPressureSlope(TempC tempC)
    {
        PressureKpa es = SatVaporPressure(tempC);
        Fraction denom = tempC.Celsius() + MagnusC;
        return VaporPressureSlopeKpaPerC.KpaPerC(MagnusSlopeCoeff * es.Kpa() / (denom * denom));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureKpa BarometricPressure(Meter elevationAslMeters)
    {
        Fraction baseTerm = Fraction.Max(Fraction.Of(0.1), Fraction.One - BarometricLapsePerMeter * elevationAslMeters.Meters());
        return SeaLevelPressureKpa * baseTerm.Pow(BarometricExponent);
    }

    /// <summary>40°N slope-aspect irradiance multiplier relative to horizontal.</summary>
    private static Fraction SlopeAspectSolarFactor(AngleRad slopeRad, Fraction aspectNorthCos, AngleRad declRad)
    {
        Fraction cosZ = Fraction.Max(Fraction.Of(0.12), (LatitudeRad - declRad).Cos());
        Fraction sinZ = Fraction.Max(Fraction.Zero, Fraction.One - cosZ * cosZ).Sqrt();
        Fraction cosThetaI = cosZ * slopeRad.Cos() - sinZ * slopeRad.Sin() * aspectNorthCos;
        Fraction directRatio = (cosThetaI / cosZ).LimitTo(Fraction.Of(0.25), Fraction.Of(1.45));
        Fraction skyView = Fraction.Of(0.5) * (Fraction.One + slopeRad.Cos());
        return Fraction.Of(0.80) * directRatio + Fraction.Of(0.20) * skyView;
    }

    /// <summary>Computes 12-month climatological summary for 300-year historical forest spin-up.</summary>
    public static EcoAnnualClimateSummary ComputeAnnualSummary(in EcoSiteCondition site)
    {
        TempC meanAnnualBase = MeanAnnualRefTempC + EnvironmentalLapseRate * (site.ElevationMeters - ReferenceElevationMeters);
        TempDeltaC aspectTempBias = AspectTempBiasMaxC * (site.AspectNorthCos * site.SlopeRad.Sin() / Sin20Deg);

        DegreeDaysC gdd5 = DegreeDaysC.Zero;
        Fraction growTempSum = Fraction.Zero;
        Fraction growVpdSum = Fraction.Zero;
        Fraction growWeight = Fraction.Zero;
        Fraction baseRh = (Fraction.Of(0.54)
            + Fraction.Of(0.10) * site.AspectNorthCos
            - Fraction.Of(0.00004) * (ReferenceElevationMeters - site.ElevationMeters).Meters())
            .LimitTo(Fraction.Of(0.30), Fraction.Of(0.78));

        for (int m = 0; m < 12; m++)
        {
            Fraction phase = MonthSeasonalPhase[m];
            Fraction days = MonthDays[m];
            TempC tMean = meanAnnualBase
                + SeasonalTempAmpC * phase
                + aspectTempBias * (Fraction.Of(0.5) + Fraction.Of(0.5) * Fraction.Max(Fraction.Zero, phase));
            gdd5 = gdd5 + DegreeDaysC.FromDailyExcess(tMean, GddBaseTempC, days);

            if (MonthIsGrowing[m])
            {
                TempC tDay = tMean + DaytimeTempWarmingC;
                growTempSum = growTempSum + tDay.Celsius() * days;
                PressureKpa vpdM = SatVaporPressure(tDay) * (Fraction.One - baseRh);
                growVpdSum = growVpdSum + vpdM.Kpa() * days;
                growWeight = growWeight + days;
            }
        }

        Fraction gddFactor = ((gdd5.DegreeDays() - Fraction.Of(240.0)) / Fraction.Of(180.0)).Limit01();
        SpeedMps windDwarfThresholdMps = SpeedMps.Mps(Fraction.Of(7.0));
        Fraction windDwarf = site.MeanWindSpeedMps <= windDwarfThresholdMps
            ? Fraction.One
            : (Fraction.One - (site.MeanWindSpeedMps - windDwarfThresholdMps).Mps() / Fraction.Of(5.5)).LimitTo(Fraction.Of(0.08), Fraction.One);
        Fraction krummholz = gddFactor * windDwarf;

        return new EcoAnnualClimateSummary(
            growingMeanTempC: TempC.C(growTempSum / growWeight),
            annualGdd5: gdd5,
            growingVpdKpa: PressureKpa.Kpa(growVpdSum / growWeight),
            krummholzHeightFactor: krummholz);
    }

    /// <summary>Default Day-0 epoch day-of-year (May 1 = DOY 121) when no weather-model start DOY is supplied.</summary>
    public const int DefaultEpochStartDayOfYear = 121;

    /// <summary>
    /// Stateless deterministic Colorado Front Range meteorological tick keyed strictly by
    /// <c>(worldSeed, worldTime, site)</c>. Defaults Day 0 (<see cref="WorldTimeSeconds.Zero"/>) to
    /// DOY 121 (May 1) when no custom epoch start DOY is supplied.
    /// </summary>
    public static EcoMetTick SampleDeterministicTick(
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        WorldSeconds dt,
        in EcoSiteCondition site,
        bool drySummerSpell = false)
        => SampleDeterministicTick(worldSeed, worldTime, dt, in site, drySummerSpell, DefaultEpochStartDayOfYear);

    /// <summary>
    /// Stateless deterministic Colorado Front Range meteorological tick keyed strictly by
    /// <c>(worldSeed, worldTime, site, epochStartDayOfYear)</c>. Daily and multi-day ticks evaluate
    /// the canonical 4-quarter diurnal quadrature (<c>+3h, +9h, +15h, +21h</c>); sub-daily ticks
    /// (&lt; 24 h) evaluate instantaneous solar elevation and diurnal temperature at tick midpoint.
    /// </summary>
    public static EcoMetTick SampleDeterministicTick(
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        WorldSeconds dt,
        in EcoSiteCondition site,
        bool drySummerSpell,
        int epochStartDayOfYear)
    {
        if (dt >= SecondsPerDay)
            return SampleCanonicalDailyTick(worldSeed, worldTime, dt, in site, drySummerSpell, epochStartDayOfYear);

        return SampleSubDailyDeterministicTick(worldSeed, worldTime, dt, in site, drySummerSpell, epochStartDayOfYear);
    }

    private static EcoMetTick SampleCanonicalDailyTick(
        ulong worldSeed,
        WorldTimeSeconds dayStart,
        WorldSeconds durationSeconds,
        in EcoSiteCondition site,
        bool drySummerSpell,
        int epochStartDayOfYear)
    {
        EcoMetTick q0 = SampleSubDailyDeterministicTick(worldSeed, dayStart, QuarterDaySeconds, in site, drySummerSpell, epochStartDayOfYear);
        EcoMetTick q1 = SampleSubDailyDeterministicTick(worldSeed, dayStart + QuarterDaySeconds, QuarterDaySeconds, in site, drySummerSpell, epochStartDayOfYear);
        EcoMetTick q2 = SampleSubDailyDeterministicTick(worldSeed, dayStart + QuarterDaySeconds * Fraction.Of(2.0), QuarterDaySeconds, in site, drySummerSpell, epochStartDayOfYear);
        EcoMetTick q3 = SampleSubDailyDeterministicTick(worldSeed, dayStart + QuarterDaySeconds * Fraction.Of(3.0), QuarterDaySeconds, in site, drySummerSpell, epochStartDayOfYear);

        TempC meanT = TempC.C(QuarterFrac * (q0.AirTempC.Celsius() + q1.AirTempC.Celsius() + q2.AirTempC.Celsius() + q3.AirTempC.Celsius()));
        Fraction meanRh = (QuarterFrac * (q0.RelativeHumidityFrac + q1.RelativeHumidityFrac + q2.RelativeHumidityFrac + q3.RelativeHumidityFrac)).Limit01();
        IrradianceWPerM2 meanSol = IrradianceWPerM2.WPerM2(QuarterFrac * (q0.SolarOpenWPerM2.WPerM2() + q1.SolarOpenWPerM2.WPerM2() + q2.SolarOpenWPerM2.WPerM2() + q3.SolarOpenWPerM2.WPerM2()));
        SpeedMps meanWind = SpeedMps.Mps(QuarterFrac * (q0.OpenWindSpeedMps.Mps() + q1.OpenWindSpeedMps.Mps() + q2.OpenWindSpeedMps.Mps() + q3.OpenWindSpeedMps.Mps()));

        EcoMetTick peakFirst = q0.OpenWindSpeedMps >= q1.OpenWindSpeedMps ? q0 : q1;
        EcoMetTick peakSecond = q2.OpenWindSpeedMps >= q3.OpenWindSpeedMps ? q2 : q3;
        AngleRad? peakYaw = peakFirst.OpenWindSpeedMps >= peakSecond.OpenWindSpeedMps
            ? peakFirst.WindYawRadians
            : peakSecond.WindYawRadians;

        Fraction durationScale = durationSeconds / SecondsPerDay;
        Meter totalRain = (q0.RainDepthMeters + q1.RainDepthMeters + q2.RainDepthMeters + q3.RainDepthMeters) * durationScale;
        Meter totalSnow = (q0.SnowSweDepthMeters + q1.SnowSweDepthMeters + q2.SnowSweDepthMeters + q3.SnowSweDepthMeters) * durationScale;
        PressureKpa vpd = SatVaporPressure(meanT) * (Fraction.One - meanRh);
        PressureKpa pressure = BarometricPressure(site.ElevationMeters);

        return new EcoMetTick(
            dayOfYear: q0.DayOfYear,
            airTempC: meanT,
            dailyMinTempC: meanT - CanonicalDailyMinDropC,
            solarOpenWPerM2: meanSol,
            relativeHumidityFrac: meanRh,
            vpdKpa: vpd,
            barometricPressureKpa: pressure,
            openWindSpeedMps: meanWind,
            rainDepthMeters: totalRain,
            snowSweDepthMeters: totalSnow,
            durationSeconds: durationSeconds,
            windYawRadians: peakYaw);
    }

    private static EcoMetTick SampleSubDailyDeterministicTick(
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        WorldSeconds dt,
        in EcoSiteCondition site,
        bool drySummerSpell,
        int epochStartDayOfYear)
    {
        long startOffset = Math.Clamp(epochStartDayOfYear, 1, 365) - 1L;
        long dayIndex = worldTime.Days().FloorToLong();
        int doy = (int)(((startOffset + dayIndex) % 365L + 365L) % 365L) + 1;
        Fraction dayStartSec = Fraction.Of(dayIndex) * SecondsPerDay.Seconds();
        Fraction hourOfDay = ((worldTime.Seconds() - dayStartSec) + Fraction.Of(0.5) * dt.Seconds()) / Fraction.Of(3600.0);

        ulong hSyn = EcoDeterministicHash.Hash5(worldSeed, dayIndex, 101, 0, 0);
        ulong hStorm = EcoDeterministicHash.Hash5(worldSeed, WorldGrid.FloorDiv(dayIndex, 3L), 202, 0, 0);
        Fraction uTemp = EcoDeterministicHash.ToUnitFraction(hSyn) * Fraction.Of(2.0) - Fraction.One;
        Fraction uStorm = EcoDeterministicHash.ToUnitFraction(hStorm);
        Fraction uDayRain = EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hSyn ^ 0x55AAUL));

        Fraction doyFrac = Fraction.Of(doy);
        Fraction seasonalPhase = (AngleRad.TwoPi * ((doyFrac - SeasonalPhaseOffsetDays) / DaysPerYear)).Sin();
        AngleRad decl = MaxSolarDeclinationRad * (AngleRad.TwoPi * ((doyFrac - EquinoxDayOffset) / DaysPerYear)).Sin();

        TempC meanAnnualBase = MeanAnnualRefTempC + EnvironmentalLapseRate * (site.ElevationMeters - ReferenceElevationMeters);
        TempDeltaC aspectTempBias = AspectTempBiasMaxC * (site.AspectNorthCos * site.SlopeRad.Sin() / Sin20Deg);

        TempC tDailyMean = meanAnnualBase
            + SeasonalTempAmpC * seasonalPhase
            + aspectTempBias * (Fraction.Of(0.5) + Fraction.Of(0.5) * Fraction.Max(Fraction.Zero, seasonalPhase))
            + SynopticTempNoiseAmpC * uTemp;

        TempC tMin = tDailyMean - DiurnalTempAmpC;
        TempC tAir = tDailyMean + DiurnalTempAmpC * (AngleRad.TwoPi * ((hourOfDay - Fraction.Of(9.0)) / HoursPerDay)).Sin();

        bool isDryWindow = drySummerSpell && doy >= 185 && doy <= 240;
        bool isStorm = !isDryWindow && uStorm < Fraction.Of(0.30) && uDayRain < Fraction.Of(0.72);
        Fraction cloudTrans = isStorm ? Fraction.Of(0.48) : Fraction.Of(0.92);

        Fraction aspectFactor = SlopeAspectSolarFactor(site.SlopeRad, site.AspectNorthCos, decl);
        Fraction sinLat = LatitudeRad.Sin();
        Fraction cosLat = LatitudeRad.Cos();

        AngleRad hourAngle = AngleRad.Pi * ((hourOfDay - Fraction.Of(12.0)) / Fraction.Of(12.0));
        Fraction sinElev = sinLat * decl.Sin() + cosLat * decl.Cos() * hourAngle.Cos();
        IrradianceWPerM2 solarI0 = sinElev > Fraction.Zero
            ? ClearSkySubDailyPeakWPerM2 * (sinElev * aspectFactor * site.HorizonSkyOpenFrac * cloudTrans)
            : IrradianceWPerM2.Zero;

        Fraction baseRh = isStorm ? Fraction.Of(0.84) : (isDryWindow ? Fraction.Of(0.30) : Fraction.Of(0.52));
        Fraction rh = (baseRh
            + Fraction.Of(0.08) * site.AspectNorthCos
            - Fraction.Of(0.008) * Fraction.Max(Fraction.Zero, tAir.Celsius() - Fraction.Of(10.0)))
            .LimitTo(Fraction.Of(0.18), Fraction.Of(0.96));
        PressureKpa vpd = SatVaporPressure(tAir) * (Fraction.One - rh);

        Fraction windFactor = isStorm
            ? Fraction.Of(1.55)
            : Fraction.Of(0.85) + Fraction.Of(0.35) * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hSyn ^ 0x1234UL));
        SpeedMps openWind = SpeedMps.Max(SpeedMps.Mps(Fraction.Of(0.25)), site.MeanWindSpeedMps * windFactor);

        Meter precipM = Meter.Zero;
        if (isStorm)
        {
            Fraction orogScale = (Fraction.One + Fraction.Of(0.0005) * (site.ElevationMeters - ReferenceElevationMeters).Meters())
                .LimitTo(Fraction.Of(0.65), Fraction.Of(1.65));
            Fraction seasonalPrecip = (doy < 140 || doy > 285) ? Fraction.Of(1.25) : Fraction.Of(0.85);
            Fraction dailyMm = (Fraction.Of(5.0) + Fraction.Of(13.0) * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hSyn ^ 0x7777UL)))
                * orogScale * seasonalPrecip;
            precipM = Meter.Meters(dailyMm * Fraction.Of(0.001) * (dt / SecondsPerDay));
        }

        TempC allSnowMaxC = TempC.C(-1.0);
        TempC allRainMinC = TempC.C(2.0);
        Fraction snowFrac = tAir <= allSnowMaxC
            ? Fraction.One
            : (tAir >= allRainMinC ? Fraction.Zero : (allRainMinC - tAir) / Fraction.Of(3.0));
        Meter snowSwe = precipM * snowFrac;
        Meter rainM = precipM - snowSwe;

        return new EcoMetTick(
            dayOfYear: doy,
            airTempC: tAir,
            dailyMinTempC: tMin,
            solarOpenWPerM2: solarI0,
            relativeHumidityFrac: rh,
            vpdKpa: vpd,
            barometricPressureKpa: BarometricPressure(site.ElevationMeters),
            openWindSpeedMps: openWind,
            rainDepthMeters: rainM,
            snowSweDepthMeters: snowSwe,
            durationSeconds: dt,
            windYawRadians: site.PrevailingWindYawRad);
    }
}
