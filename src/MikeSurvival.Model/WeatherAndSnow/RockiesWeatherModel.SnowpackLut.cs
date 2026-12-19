using System;

namespace MikeSurvival.Model;

public sealed partial class RockiesWeatherModel
{
    /// <summary>
    /// Samples directional snow water equivalent (m SWE) blended smoothly across elevation bands,
    /// terrain slope/aspect normal (+X East, +Y Up, +Z South), and subalpine conifer canopy shade.
    /// </summary>
    public Meter SampleSnowSweMeters(
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac)
    {
        ThrowIfSnowpackLutSkipped();
        return SampleSnowSweFromSnapshot(CurrentState, elevAslMeters, normalXFrac, normalYFrac, normalZFrac, canopyShadeFrac);
    }

    internal Meter SampleSnowSweAtForecast(
        in WeatherForecastHandle forecast,
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac)
    {
        ThrowIfSnowpackLutSkipped();
        return SampleSnowSweFromSnapshot(forecast.Snapshot, elevAslMeters, normalXFrac, normalYFrac, normalZFrac, canopyShadeFrac);
    }

    private static Meter SampleSnowSweFromSnapshot(
        WeatherStateSnapshot s,
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac)
    {
        ComputeElevationBandIndices(elevAslMeters, out int b0, out int b1, out Fraction tb);

        Fraction nx = normalXFrac;
        Fraction ny = normalYFrac;
        Fraction nz = normalZFrac;
        Fraction lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= Fraction.Of(1e-12))
        {
            nx = Fraction.Zero;
            ny = Fraction.One;
            nz = Fraction.Zero;
        }
        else if ((lenSq - Fraction.One).Abs() > Fraction.Of(1e-4))
        {
            Fraction inv = Fraction.One / lenSq.Sqrt();
            nx = nx * inv;
            ny = ny * inv;
            nz = nz * inv;
        }

        Fraction sinSlope = Fraction.Max(Fraction.Zero, Fraction.One - ny * ny).Sqrt();
        Fraction slopeTilt = (sinSlope / Sin25Frac).Limit01();
        Fraction wS = Fraction.Max(Fraction.Zero, nz);
        Fraction wN = Fraction.Max(Fraction.Zero, -nz);
        Fraction wE = Fraction.Max(Fraction.Zero, nx);
        Fraction wW = Fraction.Max(Fraction.Zero, -nx);
        Fraction wSum = wS + wN + wE + wW;
        Fraction shade = canopyShadeFrac.Limit01();

        Meter swe0 = EvalBandSweMeters(s.SnowLutSweMeters, b0, slopeTilt, wS, wN, wE, wW, wSum, shade);
        Meter swe1 = b1 == b0 ? swe0 : EvalBandSweMeters(s.SnowLutSweMeters, b1, slopeTilt, wS, wN, wE, wW, wSum, shade);
        return swe0 + (swe1 - swe0) * tb;
    }

    /// <summary>
    /// Fills a 48-element row-major buffer (<c>band * 6 + channel</c>) with the current
    /// 8 elevation band x 6 microclimate channel SWE values in meters.
    /// </summary>
    public void FillSnowpackLutSweMeters(Span<Meter> destination48)
    {
        ThrowIfSnowpackLutSkipped();
        int total = SnowpackTableElevBands * SnowpackTableChannels;
        if (destination48.Length < total)
            throw new ArgumentException($"Destination length must be at least {total}.", nameof(destination48));

        WeatherStateSnapshot s = CurrentState;
        s.SnowLutSweMeters.AsSpan(0, total).CopyTo(destination48);
    }

    /// <summary>
    /// Lagged rain plus snowmelt at the specified altitude. Supplies a weather diagnostic
    /// independent of ground storage and stream discharge calculations.
    /// </summary>
    public PrecipRateMmPerHour SampleLiquidInputMmPerHour(Meter elevAslMeters)
    {
        ThrowIfSnowpackLutSkipped();
        WeatherStateSnapshot s = CurrentState;
        ComputeElevationBandIndices(elevAslMeters, out int b0, out int b1, out Fraction tb);
        Fraction rate = ModelMath.Lerp(s.RoutedLiquidInputMmPerHour[b0], s.RoutedLiquidInputMmPerHour[b1], tb);
        return PrecipRateMmPerHour.MmPerHour(Fraction.Max(Fraction.Zero, rate));
    }

    /// <summary>
    /// Sturm et al. (2010) Alpine snowpack bulk density (kg/m^3) from depth, day of year, and air temperature,
    /// transitioning smoothly across freeze/thaw [-1.5 C, +3.0 C] and keeping early-autumn storms as fresh pack.
    /// Never lowers density of deep alpine snowpacks during spring melt ripening.
    /// </summary>
    public static DensityKgPerM3 ComputeSnowBulkDensityKgPerM3(
        Meter snowDepthMeters,
        Fraction dayOfYear,
        TempC airTempC)
    {
        Fraction baseSnowDensityKgPerM3 = Fraction.Of(223.7);
        Fraction maxSnowDensityKgPerM3 = Fraction.Of(597.5);
        Fraction k1PerCm = Fraction.Of(0.0012);
        Fraction k2PerDay = Fraction.Of(0.0038);

        Fraction wrappedDoy = WrapDayOfYear(dayOfYear);
        Fraction depthCm = Fraction.Max(Fraction.Zero, snowDepthMeters.Meters()) * Fraction.Of(100.0);
        Fraction seasonalPhaseDay;
        if (wrappedDoy >= Fraction.Of(230.0))
            seasonalPhaseDay = wrappedDoy - DaysPerYear;
        else if (wrappedDoy > Fraction.Of(200.0))
            seasonalPhaseDay = ModelMath.Lerp(
                wrappedDoy,
                wrappedDoy - DaysPerYear,
                ModelMath.SmoothStep(Fraction.Of(200.0), Fraction.Of(230.0), wrappedDoy));
        else
            seasonalPhaseDay = wrappedDoy;

        Fraction expArg = Fraction.Max(Fraction.Zero, k1PerCm * depthCm + k2PerDay * seasonalPhaseDay);
        Fraction sturmDensity = baseSnowDensityKgPerM3 + (maxSnowDensityKgPerM3 - baseSnowDensityKgPerM3) * (Fraction.One - (-expArg).Exp());

        Fraction meltProgress = ModelMath.SmoothStep(Fraction.Of(-1.5), Fraction.Of(3.0), airTempC.Celsius());
        Fraction seasonWeight = ModelMath.SmoothStep(Fraction.Of(85.0), Fraction.Of(95.0), wrappedDoy)
            * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(210.0), Fraction.Of(240.0), wrappedDoy));
        Fraction ripeTarget = Fraction.Max(
            sturmDensity,
            (sturmDensity + Fraction.Of(35.0) * meltProgress).LimitTo(Fraction.Of(400.0), Fraction.Of(500.0)));
        Fraction blended = ModelMath.Lerp(sturmDensity, ripeTarget, meltProgress * seasonWeight);

        return DensityKgPerM3.KgPerM3(blended.LimitTo(baseSnowDensityKgPerM3, maxSnowDensityKgPerM3));
    }

    /// <summary>
    /// Computes the signed day offset (relative to Day 0) of the canonical USGS Water Year start (Oct 1, DOY 274),
    /// ensuring at least <see cref="MinWaterYearSpinupDays"/> (120 days) of prior autumn/winter accumulation.
    /// </summary>
    public static long ComputeWaterYearStartOffsetDays(Fraction day0DayOfYear)
    {
        int doy0 = WrapDayOfYear(day0DayOfYear).FloorToInt();
        int daysSinceLastOct1 = doy0 >= UsgsWaterYearStartDayOfYear
            ? (doy0 - UsgsWaterYearStartDayOfYear)
            : (doy0 + 365 - UsgsWaterYearStartDayOfYear);

        return daysSinceLastOct1 < MinWaterYearSpinupDays
            ? -(daysSinceLastOct1 + 365L)
            : -daysSinceLastOct1;
    }

    private static void ComputeElevationBandIndices(
        Meter elevAslMeters,
        out int band0,
        out int band1,
        out Fraction blend)
    {
        Meter elev = elevAslMeters.LimitTo(SnowpackTableMinElevAslMeters, SnowpackTableMaxElevAslMeters);
        Fraction bandPos = ((elev - SnowpackTableMinElevAslMeters) / (SnowpackTableMaxElevAslMeters - SnowpackTableMinElevAslMeters))
            * Fraction.Of(SnowpackTableElevBands - 1);
        band0 = Math.Clamp(bandPos.FloorToInt(), 0, SnowpackTableElevBands - 1);
        band1 = Math.Min(band0 + 1, SnowpackTableElevBands - 1);
        blend = bandPos - Fraction.Of(band0);
    }

    private static Meter EvalBandSweMeters(
        Meter[] snowLutSweMeters,
        int band,
        Fraction slopeTilt,
        Fraction wS,
        Fraction wN,
        Fraction wE,
        Fraction wW,
        Fraction wSum,
        Fraction shade)
    {
        int row = band * SnowpackTableChannels;
        Meter sweFlat = snowLutSweMeters[row];
        Meter sweOpen;
        if (slopeTilt > Fraction.Of(1e-6) && wSum > Fraction.Of(1e-6))
        {
            Meter sweSlope = (snowLutSweMeters[row + 1] * wS
                            + snowLutSweMeters[row + 2] * wN
                            + snowLutSweMeters[row + 3] * wE
                            + snowLutSweMeters[row + 4] * wW) / wSum;
            sweOpen = sweFlat + (sweSlope - sweFlat) * slopeTilt;
        }
        else
        {
            sweOpen = sweFlat;
        }

        Meter sweShade = snowLutSweMeters[row + 5];
        return sweOpen + (sweShade - sweOpen) * shade;
    }

    /// <summary>
    /// Integrates the 8x6 directional snowpack table forward from SWE = 0 at the USGS Water Year
    /// boundary (Oct 1, DOY = 274) over worldSeed-driven synoptic slots, cold fronts, and Chinooks
    /// across all 8 elevation bands [2,400..4,400 m] and 6 aspect/canopy channels using the shared
    /// <see cref="StepAllSnowpackBands"/> ablation physics (design/weather-design.md).
    /// </summary>
    private Meter[] IntegrateWaterYearSnowpackLut(Fraction startDayOfYear, Fraction startHourOfDay)
    {
        var lut = new Meter[SnowpackTableElevBands * SnowpackTableChannels];
        long startDayOffset = ComputeWaterYearStartOffsetDays(startDayOfYear);
        Fraction day0FloorAbsDays = (startDayOfYear - Fraction.One).Floor();
        Fraction startAbsDays = day0FloorAbsDays + Fraction.Of(startDayOffset);
        Fraction targetAbsDays = (startDayOfYear - Fraction.One) + startHourOfDay / HoursPerDay;
        if (targetAbsDays <= startAbsDays)
            return lut;

        Fraction stepSecFrac = SpinupIntegrationStepSeconds.Seconds();
        Fraction startAbsSec = startAbsDays * SecondsPerDay;
        Fraction targetAbsSec = targetAbsDays * SecondsPerDay;
        Fraction slotDurSec = SlotDurationSeconds.Seconds();

        // Coalesce Markov chain once at the start slot, then advance sequentially in O(1) per slot
        // (bit-identical to Propp-Wilson ComputeStationaryRegime at every slot).
        long curSlotIdx = (startAbsSec / slotDurSec).FloorToLong();
        RockiesWeatherRegime prevRegime = ComputeStationaryRegime(curSlotIdx - 1L);
        RegimeSlot prevSlot = BuildRegimeSlot(curSlotIdx - 1L, prevRegime);
        RockiesWeatherRegime curRegime = PickRegime(GetSlotSeason(curSlotIdx), prevRegime, HashSlotUnit(curSlotIdx, 0));
        RegimeSlot curSlot = BuildRegimeSlot(curSlotIdx, curRegime);

        Fraction tSec = startAbsSec;
        while (tSec < targetAbsSec - SnowStepToleranceSeconds)
        {
            Fraction dtSec = Fraction.Min(stepSecFrac, targetAbsSec - tSec);
            Fraction midSec = tSec + HalfFrac * dtSec;
            Fraction midAbsDays = midSec / SecondsPerDay;
            long slotIdx = (midSec / slotDurSec).FloorToLong();

            while (curSlotIdx < slotIdx)
            {
                prevSlot = curSlot;
                prevRegime = curRegime;
                curSlotIdx++;
                curRegime = PickRegime(GetSlotSeason(curSlotIdx), prevRegime, HashSlotUnit(curSlotIdx, 0));
                curSlot = BuildRegimeSlot(curSlotIdx, curRegime);
            }

            AtmosphereEval synoptic = EvaluateRegionalSynopticAtSlotPair(
                midAbsDays, midSec, slotIdx, in prevSlot, in curSlot);
            StepAllSnowpackBands(in synoptic, Second.Seconds(dtSec), lut, routedLiquidInput: null, routeAlpha: Fraction.Zero);
            tSec = tSec + dtSec;
        }

        return lut;
    }

    private Fraction[] SeedRoutedLiquidInputFromEval(in AtmosphereEval synoptic, Meter[] lut)
    {
        var routedLiquid = new Fraction[SnowpackTableElevBands];
        SolarGeometryAndIrradiance.ComputeSolarDirectionAndEccentricity(
            synoptic.DayOfYear, synoptic.HourOfDay,
            out Fraction sunX, out Fraction sunY, out Fraction sunZ, out Fraction ecc);
        bool hasSun = sunY > Fraction.Zero;
        Fraction rh = synoptic.RelativeHumidityFrac.Limit01();
        Fraction precipMmH = synoptic.PrecipRateMmPerHour.MmPerHour();
        Fraction stepHours = MaxSnowIntegrationStepSeconds.Seconds() / SecondsPerHour;

        for (int b = 0; b < SnowpackTableElevBands; b++)
        {
            Meter bandElev = BandElevsMeters[b];
            TempC airTempC = ComputeBandAirTempC(synoptic.BaseTempC, synoptic.LapseRateCPerMeter, bandElev);
            Fraction rainFrac = ComputeRainFrac(airTempC, rh);
            Fraction bandMeltMmH = Fraction.Zero;
            int row = b * SnowpackTableChannels;

            if (airTempC.Celsius() > Fraction.Zero)
            {
                IrradianceWPerM2 directNormal = IrradianceWPerM2.Zero;
                IrradianceWPerM2 diffuseHorizontal = IrradianceWPerM2.Zero;
                if (hasSun)
                {
                    PressureKpa stationP = ComputeStationPressureKpa(synoptic.SeaLevelPressureKpa, bandElev, airTempC);
                    SolarGeometryAndIrradiance.ComputeHorizontalShortwave(
                        stationP, sunY, ecc, synoptic.CloudCoverFrac,
                        out directNormal, out diffuseHorizontal);
                }

                for (int c = 0; c < SnowpackTableChannels; c++)
                {
                    Meter swe = lut[row + c];
                    if (swe <= Meter.Create(1e-6))
                        continue;

                    ref readonly ChannelBasis cb = ref ChannelBases[c];
                    Fraction iSlopeWPerM2 = ComputeChannelSlopeIrradianceWPerM2(
                        directNormal, diffuseHorizontal, sunX, sunY, sunZ, in cb);
                    Fraction potMeltMmH = (SnowMeltTempFactorMmPerDayC + SnowMeltRadFactorMmPerDayCWPerM2 * iSlopeWPerM2)
                        * airTempC.Celsius() / HoursPerDay;
                    Fraction maxAvailableMeltMmH = swe.Meters() * Fraction.Of(1000.0) / stepHours;
                    bandMeltMmH = bandMeltMmH + Fraction.Min(potMeltMmH, maxAvailableMeltMmH) * ChannelWeights[c];
                }
            }

            routedLiquid[b] = bandMeltMmH + precipMmH * rainFrac;
        }

        return routedLiquid;
    }

    private bool StepSnowpackAndRunoffInPlace(
        Fraction startDayOfYear,
        Fraction startHourOfDay,
        Fraction hourScrubOffsetHours,
        Second stepMidTimeSeconds,
        RockiesWeatherOverride weatherOverride,
        Second stepDt,
        TempDeltaC tempOffsetC,
        Meter[] lut,
        Fraction[] routedLiquidInput)
    {
        AtmosphereEval synoptic = EvaluateRegionalSynopticForSnowpackLut(
            startDayOfYear, startHourOfDay, hourScrubOffsetHours,
            stepMidTimeSeconds, tempOffsetC, weatherOverride);
        Fraction routeAlpha = Fraction.One - (-(stepDt.Seconds() / RoutingLagSeconds.Seconds())).Exp();
        return StepAllSnowpackBands(in synoptic, stepDt, lut, routedLiquidInput, routeAlpha);
    }

    private bool StepAllSnowpackBands(
        in AtmosphereEval synoptic,
        Second stepDt,
        Meter[] lut,
        Fraction[]? routedLiquidInput,
        Fraction routeAlpha)
    {
        Fraction stepDtFrac = stepDt.Seconds();
        Fraction mmPerHourToMps = Fraction.Of(0.001) / SecondsPerHour;
        Fraction mmPerDayToMps = Fraction.Of(0.001) / SecondsPerDay;

        SolarGeometryAndIrradiance.ComputeSolarDirectionAndEccentricity(
            synoptic.DayOfYear, synoptic.HourOfDay,
            out Fraction sunX, out Fraction sunY, out Fraction sunZ, out Fraction ecc);
        bool hasSun = sunY > Fraction.Zero;

        Fraction rh = synoptic.RelativeHumidityFrac.Limit01();
        Fraction meanWindMps = synoptic.SynopticMeanBaseWindMps.Mps();
        Fraction precipMmH = synoptic.PrecipRateMmPerHour.MmPerHour();
        bool anySnowChanged = false;

        for (int b = 0; b < SnowpackTableElevBands; b++)
        {
            Meter bandElev = BandElevsMeters[b];
            TempC airTempC = ComputeBandAirTempC(synoptic.BaseTempC, synoptic.LapseRateCPerMeter, bandElev);
            Fraction airTempVal = airTempC.Celsius();
            Fraction rainFrac = ComputeRainFrac(airTempC, rh);
            Fraction rainMmH = precipMmH * rainFrac;
            Fraction snowRateMmH = precipMmH - rainMmH;
            Fraction snowFallBaseM = snowRateMmH * mmPerHourToMps * stepDtFrac;

            int row = b * SnowpackTableChannels;
            bool anyBandSwe = snowFallBaseM > Fraction.Zero;
            if (!anyBandSwe)
            {
                for (int c = 0; c < SnowpackTableChannels; c++)
                {
                    if (lut[row + c] > Meter.Zero)
                    {
                        anyBandSwe = true;
                        break;
                    }
                }
            }

            if (!anyBandSwe)
            {
                if (routedLiquidInput is not null)
                    routedLiquidInput[b] = routedLiquidInput[b] + routeAlpha * (rainMmH - routedLiquidInput[b]);
                continue;
            }

            Fraction clampedTetensTempC = Fraction.Max(Fraction.Of(-200.0), airTempVal);
            Fraction esWaterKpa = TetensE0Kpa * (TetensWaterA * clampedTetensTempC / (clampedTetensTempC + TetensWaterB)).Exp();
            Fraction esIceKpa = clampedTetensTempC <= Fraction.Zero
                ? TetensE0Kpa * (TetensIceA * clampedTetensTempC / (clampedTetensTempC + TetensIceB)).Exp()
                : esWaterKpa;
            Fraction vpdIceKpa = Fraction.Max(Fraction.Zero, esIceKpa - rh * esWaterKpa);

            IrradianceWPerM2 directNormal = IrradianceWPerM2.Zero;
            IrradianceWPerM2 diffuseHorizontal = IrradianceWPerM2.Zero;
            if (hasSun && airTempVal > Fraction.Zero)
            {
                PressureKpa stationP = ComputeStationPressureKpa(synoptic.SeaLevelPressureKpa, bandElev, airTempC);
                SolarGeometryAndIrradiance.ComputeHorizontalShortwave(
                    stationP, sunY, ecc, synoptic.CloudCoverFrac,
                    out directNormal, out diffuseHorizontal);
            }

            Fraction bandWindScale = ComputeAltitudeWindScale(bandElev);
            Fraction actualMeltMWeighted = Fraction.Zero;

            for (int c = 0; c < SnowpackTableChannels; c++)
            {
                Fraction sweOld = lut[row + c].Meters();
                if (sweOld <= Fraction.Zero && snowFallBaseM <= Fraction.Zero)
                    continue;

                ref readonly ChannelBasis cb = ref ChannelBases[c];
                Fraction swe = sweOld + snowFallBaseM * cb.SnowThroughfallMult;
                Fraction meltedM = Fraction.Zero;

                if (airTempVal > Fraction.Zero && swe > Fraction.Zero)
                {
                    Fraction iSlopeWPerM2 = hasSun
                        ? ComputeChannelSlopeIrradianceWPerM2(directNormal, diffuseHorizontal, sunX, sunY, sunZ, in cb)
                        : Fraction.Zero;
                    Fraction meltRateMps = (SnowMeltTempFactorMmPerDayC + SnowMeltRadFactorMmPerDayCWPerM2 * iSlopeWPerM2)
                        * airTempVal / (Fraction.Of(1000.0) * SecondsPerDay);
                    meltedM = Fraction.Min(swe, meltRateMps * stepDtFrac);
                    swe = swe - meltedM;
                }

                // Hood, Williams & Cline (1999) aerodynamic snowpack sublimation (wind scaled by ASL elevation & canopy).
                if (swe > Fraction.Of(1e-8) && rainMmH <= Fraction.Of(1e-6) && vpdIceKpa > Fraction.Zero)
                {
                    Fraction localWindMps = meanWindMps * bandWindScale * cb.WindMult;
                    Fraction sublimMmPerDay = (SnowSublimationBaseMmPerDayKpa
                        * (Fraction.One + SnowSublimationWindCoeffPerMps * localWindMps)
                        * vpdIceKpa).LimitTo(Fraction.Zero, SnowSublimationMaxMmPerDay);
                    Fraction sublimM = Fraction.Min(swe, sublimMmPerDay * mmPerDayToMps * stepDtFrac);
                    swe = swe - sublimM;
                }

                if (swe < Fraction.Of(1e-9))
                    swe = Fraction.Zero;
                lut[row + c] = Meter.Meters(swe);
                if ((swe - sweOld).Abs() > Fraction.Of(1e-10))
                    anySnowChanged = true;

                actualMeltMWeighted = actualMeltMWeighted + meltedM * ChannelWeights[c];
            }

            if (routedLiquidInput is not null)
            {
                Fraction actualMeltMmH = stepDtFrac > Fraction.Of(1e-9)
                    ? actualMeltMWeighted * (Fraction.Of(1000.0) * SecondsPerHour / stepDtFrac)
                    : Fraction.Zero;
                Fraction totalLiquidMmH = actualMeltMmH + rainMmH;
                routedLiquidInput[b] = routedLiquidInput[b] + routeAlpha * (totalLiquidMmH - routedLiquidInput[b]);
            }
        }

        return anySnowChanged;
    }

    private TempC ComputeBandAirTempC(TempC baseTempC, TempLapseCPerMeter lapseRate, Meter bandElevMeters)
    {
        TempDeltaC deltaC = lapseRate * (bandElevMeters - BaseElevAslMeters);
        return ClampTempC(baseTempC.Celsius() - deltaC.DeltaC());
    }

    private static Fraction ComputeChannelSlopeIrradianceWPerM2(
        IrradianceWPerM2 directNormalWPerM2,
        IrradianceWPerM2 diffuseHorizontalWPerM2,
        Fraction sunX,
        Fraction sunY,
        Fraction sunZ,
        in ChannelBasis cb)
    {
        Fraction cosInc = Fraction.Max(Fraction.Zero, cb.Nx * sunX + cb.Ny * sunY + cb.Nz * sunZ);
        Fraction skyViewFrac = HalfFrac * (Fraction.One + cb.Ny);
        return directNormalWPerM2.WPerM2() * cosInc * cb.DirectTrans
            + diffuseHorizontalWPerM2.WPerM2() * skyViewFrac * cb.DiffuseTrans;
    }
}
