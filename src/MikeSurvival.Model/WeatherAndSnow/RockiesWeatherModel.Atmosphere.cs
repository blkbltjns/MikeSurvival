using System;

namespace MikeSurvival.Model;

public sealed partial class RockiesWeatherModel
{
    private readonly record struct RegimeSlot(
        RockiesWeatherRegime Regime,
        Fraction CloudFrac,
        Fraction RhFrac,
        SpeedMps WindMps,
        PrecipRateMmPerHour PeakPrecipMmPerHour,
        TempDeltaC TempBiasC,
        AngleRad PhaseOffsetRad);

    private readonly record struct MonsoonEvent(
        bool IsActive,
        Fraction StartHour,
        Fraction DurationHours,
        PrecipRateMmPerHour PeakMmPerHour);

    private readonly record struct FrontCycleParams(
        Fraction OriginPassageAbsDays,
        Fraction PreHours,
        Fraction PostHours,
        Fraction PressureDropKpa,
        TempDeltaC WarmAdvC,
        TempDeltaC ColdAdvC,
        SpeedMps PreWindMps,
        SpeedMps PostWindMps,
        AngleRad PreTowardAzRad,
        AngleRad PostTowardAzRad,
        Fraction NormalXFrac,
        Fraction NormalZFrac,
        SpeedMps SpeedMps,
        PrecipRateMmPerHour SquallPeakMmPerHour);

    private readonly record struct ColdFrontContribution(
        SynopticFrontPhase Phase,
        Fraction ActivityFrac,
        Fraction DeltaSlpKpa,
        TempDeltaC DeltaTempC,
        Fraction CloudTargetFrac,
        Fraction CloudBlendFrac,
        Fraction RhTargetFrac,
        Fraction RhBlendFrac,
        SpeedMps WindMps,
        Fraction WindBlendFrac,
        Fraction WindDirXFrac,
        Fraction WindDirZFrac,
        PrecipRateMmPerHour PrecipMmPerHour);

    private readonly record struct ChinookContribution(
        Fraction WeightFrac,
        TempDeltaC DeltaTempC,
        Fraction TargetRhFrac,
        SpeedMps TargetWindMps,
        Fraction DeltaSlpKpa,
        Fraction WindDirXFrac,
        Fraction WindDirZFrac);

    private readonly record struct ConvectiveContribution(
        ConvectiveStage Stage,
        Fraction CloudTargetFrac,
        Fraction CloudBlendFrac,
        Fraction RhTargetFrac,
        Fraction RhBlendFrac,
        PrecipRateMmPerHour PrecipMmPerHour,
        Fraction GraupelFrac,
        TempDeltaC ColdPoolDeltaC,
        Fraction DeltaSlpKpa,
        SpeedMps OutflowGustSpeedMps,
        Fraction OutflowDirXFrac,
        Fraction OutflowDirZFrac,
        SpeedMps CoreWindMps,
        Fraction CoreWindBlendFrac,
        FlashDensityPerKm2PerHour FlashDensityPerKm2PerHour,
        Fraction PositiveCgFrac);

    private readonly record struct ActiveConvectiveCell(
        Meter CenterXMeters,
        Meter CenterZMeters,
        Meter CoreRadiusMeters,
        Fraction AgeFrac,
        PrecipRateMmPerHour PeakPrecipMmPerHour,
        TempDeltaC PeakColdPoolDeltaC,
        PrecipRateMmPerHour AnvilPrecipMmPerHour);

    private readonly record struct BaseRegimeState(
        RockiesWeatherRegime Regime,
        Fraction CloudCoverFrac,
        Fraction RelativeHumidityFrac,
        SpeedMps BaseWindMps,
        Fraction WindDirXFrac,
        Fraction WindDirZFrac,
        PrecipRateMmPerHour PrecipMmPerHour,
        TempDeltaC SynopticBiasC);

    private readonly record struct AtmosphereEval(
        int YearNumber,
        Fraction DayOfYear,
        Fraction HourOfDay,
        RockiesSeason Season,
        RockiesWeatherRegime Regime,
        Fraction CloudCoverFrac,
        Fraction RelativeHumidityFrac,
        SpeedMps SynopticMeanBaseWindMps,
        Fraction SynopticWindDirXFrac,
        Fraction SynopticWindDirZFrac,
        SpeedMps OutflowGustFrontSpeedMps,
        Fraction OutflowDirXFrac,
        Fraction OutflowDirZFrac,
        PrecipRateMmPerHour PrecipRateMmPerHour,
        Fraction GraupelFrac,
        Fraction OrographicMultiplierFrac,
        TempC BaseTempC,
        TempLapseCPerMeter LapseRateCPerMeter,
        TempC LocalAirTempC,
        PressureKpa SeaLevelPressureKpa,
        PressureTendencyKpaPerHour PressureTendencyKpaPerHour,
        SynopticFrontPhase FrontPhase,
        ConvectiveStage ConvectiveStage,
        FlashDensityPerKm2PerHour ConvectiveFlashDensityPerKm2PerHour,
        Fraction PositiveCgFrac,
        TempDeltaC ColdPoolTempDeltaC,
        Fraction ChinookWeightFrac);

    private struct ConvectiveAccum
    {
        internal ConvectiveStage BestStage;
        internal Fraction BestStageWeight;
        internal Fraction MaxCloudTarget;
        internal Fraction MaxCloudBlend;
        internal Fraction MaxRhTarget;
        internal Fraction MaxRhBlend;
        internal Fraction MaxPrecipMmH;
        internal Fraction MaxGraupelFrac;
        internal Fraction MinColdPoolDeltaC;
        internal Fraction TotalDeltaSlpKpa;
        internal Fraction BestOutflowSpeedMps;
        internal Fraction BestOutflowDirX;
        internal Fraction BestOutflowDirZ;
        internal Fraction MaxCoreWindBlend;
        internal Fraction TotalFlashDensity;
        internal Fraction WeightedPosCgNumerator;
    }

    private ref struct ConvectiveCellSink
    {
        internal readonly bool AccumulatePhysics;
        internal readonly Meter QueryXMeters;
        internal readonly Meter QueryZMeters;
        internal readonly TempC AmbientTempC;
        internal readonly Fraction MaxDistSq;
        internal readonly Span<ConvectiveCloudCellInfo> Destination;
        internal int Count;
        internal ConvectiveAccum Accum;

        internal ConvectiveCellSink(Meter queryXMeters, Meter queryZMeters, TempC ambientTempC)
        {
            AccumulatePhysics = true;
            QueryXMeters = queryXMeters;
            QueryZMeters = queryZMeters;
            AmbientTempC = ambientTempC;
            MaxDistSq = Fraction.Zero;
            Destination = Span<ConvectiveCloudCellInfo>.Empty;
            Count = 0;
            Accum = new ConvectiveAccum
            {
                BestOutflowDirX = ConvectiveSteerDirXFrac,
                BestOutflowDirZ = ConvectiveSteerDirZFrac,
            };
        }

        internal ConvectiveCellSink(
            Meter queryXMeters,
            Meter queryZMeters,
            Fraction maxDistSq,
            Span<ConvectiveCloudCellInfo> destination)
        {
            AccumulatePhysics = false;
            QueryXMeters = queryXMeters;
            QueryZMeters = queryZMeters;
            AmbientTempC = TempC.C(0.0);
            MaxDistSq = maxDistSq;
            Destination = destination;
            Count = 0;
            Accum = default;
        }

        internal void Accept(in ActiveConvectiveCell cell)
        {
            if (AccumulatePhysics)
                AccumulateConvectiveCell(in cell, QueryXMeters, QueryZMeters, AmbientTempC, ref Accum);
            else
                TryInsertConvectiveCloudCell(Destination, ref Count, QueryXMeters, QueryZMeters, MaxDistSq, in cell);
        }
    }

    private static readonly SpeedMps MatureCoreWindTargetMps = SpeedMps.Mps(13.5);
    private static readonly Fraction ConvectiveCycleSeconds = Fraction.Of(5400.0);
    private static readonly Meter OverrideCellCoreRadiusMeters = Meter.Create(2200.0);
    private static readonly Meter PrimaryMonsoonCoreRadiusMeters = Meter.Create(2400.0);

    private void ComputePrimaryMonsoonTileCenter(
        long absDayIdx,
        long tx,
        long tz,
        Fraction steerVx,
        Fraction steerVz,
        Fraction dtFromMidSec,
        out Meter cxMeters,
        out Meter czMeters)
    {
        Fraction rx = HashTileUnit(_seed, WeatherHashDomain.PrimaryMonsoonTile, absDayIdx, tx, tz, 1);
        Fraction rz = HashTileUnit(_seed, WeatherHashDomain.PrimaryMonsoonTile, absDayIdx, tx, tz, 2);
        Fraction spanM = PrimaryMonsoonTileSpanMeters.Meters();
        Fraction x0 = (Fraction.Of(tx) + Fraction.Of(0.15) + Fraction.Of(0.70) * rx) * spanM;
        Fraction z0 = (Fraction.Of(tz) + Fraction.Of(0.15) + Fraction.Of(0.70) * rz) * spanM;
        cxMeters = Meter.Meters(x0 + steerVx * dtFromMidSec);
        czMeters = Meter.Meters(z0 + steerVz * dtFromMidSec);
    }

    private bool TryGetFrontCycleParams(long cycleIdx, out FrontCycleParams p)
    {
        Fraction midAbsDays = (Fraction.Of(cycleIdx) + HalfFrac) * FrontCycleDays;
        DecomposeCalendar(midAbsDays, out _, out _, out _, out RockiesSeason season);

        Fraction prob = season == RockiesSeason.Summer ? Fraction.Of(0.35) : Fraction.Of(0.68);
        Fraction rActive = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 1);
        if (rActive >= prob)
        {
            p = default;
            return false;
        }

        Fraction rTime = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 2);
        Fraction rPre = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 3);
        Fraction rPost = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 4);
        Fraction rDp = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 5);
        Fraction rTemp = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 6);
        Fraction rWind = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 7);
        Fraction rAz = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 8);
        Fraction rSquall = HashLongUnit(_seed, WeatherHashDomain.FrontCycle, cycleIdx, 9);

        Fraction originPassageAbsDays = (Fraction.Of(cycleIdx) + Fraction.Of(0.24) + Fraction.Of(0.52) * rTime) * FrontCycleDays;
        Fraction preHours = Fraction.Of(9.0) + Fraction.Of(7.0) * rPre; // 9-16 h pre-frontal fall
        Fraction postHours = Fraction.Of(9.0) + Fraction.Of(5.0) * rPost; // 9-14 h post-frontal rebound
        Fraction pressureDropKpa = Fraction.Of(0.55) + Fraction.Of(0.60) * rDp; // -5.5 to -11.5 hPa
        TempDeltaC warmAdvC = TempDeltaC.DeltaC(Fraction.Of(2.2) + Fraction.Of(1.6) * rTemp);
        TempDeltaC coldAdvC = TempDeltaC.DeltaC(Fraction.Of(6.2) + Fraction.Of(3.6) * rTemp);
        SpeedMps preWindMps = SpeedMps.Mps(Fraction.Of(9.5) + Fraction.Of(4.0) * rWind);
        SpeedMps postWindMps = SpeedMps.Mps(Fraction.Of(12.0) + Fraction.Of(5.0) * rWind);

        Fraction preTowardDeg = Fraction.Of(38.0) + Fraction.Of(16.0) * rAz;
        Fraction veerDeg = Fraction.Of(88.0) + Fraction.Of(16.0) * rAz;
        AngleRad preAzRad = AngleRad.Radians(preTowardDeg * DegToRad);
        AngleRad postAzRad = AngleRad.Radians((preTowardDeg + veerDeg) * DegToRad);

        Fraction frontAzRad = (FrontAzimuthMinDeg + FrontAzimuthRangeDeg * rAz) * DegToRad;
        Fraction normalX = frontAzRad.Sin();
        Fraction normalZ = -frontAzRad.Cos();
        SpeedMps speedMps = FrontMinSpeedMps + FrontSpeedRangeMps * rWind;

        PrecipRateMmPerHour squallPeak = PrecipRateMmPerHour.MmPerHour(season == RockiesSeason.Summer
            ? Fraction.Of(1.1) + Fraction.Of(1.0) * rSquall
            : Fraction.Of(2.6) + Fraction.Of(3.8) * rSquall);

        p = new FrontCycleParams(
            originPassageAbsDays, preHours, postHours, pressureDropKpa,
            warmAdvC, coldAdvC, preWindMps, postWindMps,
            preAzRad, postAzRad, normalX, normalZ, speedMps, squallPeak);
        return true;
    }

    /// <summary>
    /// Computes the exact inclusive cold-front cycle index window [<paramref name="cStart"/>, <paramref name="cEnd"/>]
    /// that can intersect [<paramref name="startAbsDays"/>, <paramref name="endAbsDays"/>] anywhere inside the
    /// horizontal disk (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>, <paramref name="radiusMeters"/>),
    /// shifting by the exact min/max frontal travel delay so fronts are never dropped far from (0, 0).
    /// </summary>
    private static void ComputeFrontCycleWindow(
        Fraction startAbsDays,
        Fraction endAbsDays,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter radiusMeters,
        out long cStart,
        out long cEnd)
    {
        Fraction cx = centerXMeters.Meters();
        Fraction cz = centerZMeters.Meters();
        Fraction r = Meter.Max(Meter.Zero, radiusMeters).Meters();

        // Front normal n(theta) = (sin(theta), -cos(theta)) across [FrontAzimuthMinDeg, FrontAzimuthMinDeg + FrontAzimuthRangeDeg].
        // Extrema of f(theta) = cx * sin(theta) - cz * cos(theta) occur at endpoints or an interior
        // stationary point where f'(theta) = cx * cos(theta) + cz * sin(theta) changes sign.
        Fraction p0 = cx * FrontNormalMinXFrac + cz * FrontNormalMinZFrac;
        Fraction p1 = cx * FrontNormalMaxXFrac + cz * FrontNormalMaxZFrac;
        Fraction minProj = Fraction.Min(p0, p1);
        Fraction maxProj = Fraction.Max(p0, p1);

        Fraction d0 = cx * FrontTangentMinXFrac + cz * FrontTangentMinZFrac;
        Fraction d1 = cx * FrontTangentMaxXFrac + cz * FrontTangentMaxZFrac;
        if (d0 > Fraction.Zero && d1 < Fraction.Zero)
            maxProj = (cx * cx + cz * cz).Sqrt();
        else if (d0 < Fraction.Zero && d1 > Fraction.Zero)
            minProj = -(cx * cx + cz * cz).Sqrt();

        minProj -= r;
        maxProj += r;

        Fraction minSpeedPerDay = FrontMinSpeedMps.Mps() * SecondsPerDay;
        Fraction maxSpeedPerDay = FrontMaxSpeedMps.Mps() * SecondsPerDay;

        Fraction minDelayDays = minProj >= Fraction.Zero
            ? minProj / maxSpeedPerDay
            : minProj / minSpeedPerDay;
        Fraction maxDelayDays = maxProj >= Fraction.Zero
            ? maxProj / minSpeedPerDay
            : maxProj / maxSpeedPerDay;

        cStart = ((startAbsDays - maxDelayDays) / FrontCycleDays).FloorToLong() - 1L;
        cEnd = ((endAbsDays - minDelayDays) / FrontCycleDays).FloorToLong() + 1L;
    }

    private ColdFrontContribution EvaluateColdFrontAt(
        Fraction absDays,
        Meter xMeters,
        Meter zMeters,
        RockiesWeatherOverride effectiveOverride)
    {
        if (effectiveOverride != RockiesWeatherOverride.Auto)
            return default;

        ComputeFrontCycleWindow(absDays, absDays, xMeters, zMeters, Meter.Zero, out long cStart, out long cEnd);
        Fraction bestActivity = Fraction.Zero;
        ColdFrontContribution best = default;
        Fraction totalDeltaSlp = Fraction.Zero;
        Fraction totalDeltaTemp = Fraction.Zero;

        for (long c = cStart; c <= cEnd; c++)
        {
            if (!TryGetFrontCycleParams(c, out FrontCycleParams p))
                continue;

            Fraction spatialDelayDays = (xMeters.Meters() * p.NormalXFrac + zMeters.Meters() * p.NormalZFrac)
                / (p.SpeedMps.Mps() * SecondsPerDay);
            Fraction dtHr = (absDays - p.OriginPassageAbsDays - spatialDelayDays) * HoursPerDay;
            if (dtHr <= -p.PreHours || dtHr >= p.PostHours + Fraction.Of(10.0))
                continue;

            Fraction fallCurve = ModelMath.SmoothStep(-p.PreHours, Fraction.Zero, dtHr);
            Fraction reboundCurve = ModelMath.SmoothStep(Fraction.Zero, p.PostHours, dtHr);
            Fraction ridgeDecay = Fraction.One - ModelMath.SmoothStep(p.PostHours + Fraction.Of(2.0), p.PostHours + Fraction.Of(10.0), dtHr);
            Fraction deltaSlp = (-p.PressureDropKpa) * fallCurve * (Fraction.One - reboundCurve)
                              + (p.PressureDropKpa * Fraction.Of(0.20)) * reboundCurve * ridgeDecay;
            totalDeltaSlp = totalDeltaSlp + deltaSlp;

            Fraction warmIn = ModelMath.SmoothStep(-p.PreHours, -p.PreHours * Fraction.Of(0.35), dtHr);
            Fraction frontPlunge = ModelMath.SmoothStep(Fraction.Of(-0.5), Fraction.Of(2.0), dtHr);
            Fraction coldOut = Fraction.One - ModelMath.SmoothStep(p.PostHours, p.PostHours + Fraction.Of(10.0), dtHr);
            Fraction deltaTemp = p.WarmAdvC.DeltaC() * warmIn * (Fraction.One - frontPlunge)
                               - p.ColdAdvC.DeltaC() * frontPlunge * coldOut;
            totalDeltaTemp = totalDeltaTemp + deltaTemp;

            Fraction activity = ModelMath.SmoothStep(-p.PreHours, -p.PreHours + Fraction.Of(3.0), dtHr) * coldOut;
            if (activity > bestActivity)
            {
                bestActivity = activity;
                SynopticFrontPhase phase;
                if (dtHr < Fraction.Of(-0.5))
                    phase = dtHr >= -p.PreHours + Fraction.Of(1.0) ? SynopticFrontPhase.PreFrontal : SynopticFrontPhase.None;
                else if (dtHr <= Fraction.Of(2.0))
                    phase = SynopticFrontPhase.FrontalPassage;
                else if (dtHr <= p.PostHours)
                    phase = SynopticFrontPhase.PostFrontal;
                else
                    phase = SynopticFrontPhase.None;

                Fraction azRad = ModelMath.Lerp(p.PreTowardAzRad.Radians(), p.PostTowardAzRad.Radians(), frontPlunge);
                Fraction dirX = azRad.Sin();
                Fraction dirZ = -azRad.Cos();
                SpeedMps windMps = SpeedMps.Mps(ModelMath.Lerp(p.PreWindMps.Mps(), p.PostWindMps.Mps(), frontPlunge));

                Fraction preBand = ModelMath.SmoothStep(-p.PreHours * Fraction.Of(0.65), Fraction.Of(-0.5), dtHr)
                                 * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(1.4), Fraction.Of(4.5), dtHr));
                Fraction postClear = ModelMath.SmoothStep(Fraction.Of(2.0), Fraction.Of(6.0), dtHr) * coldOut;
                Fraction cloudTarget = ModelMath.Lerp(Fraction.Of(0.92), Fraction.Of(0.20), postClear);
                Fraction cloudBlend = Fraction.Max(preBand, postClear * Fraction.Of(0.75));
                Fraction rhTarget = ModelMath.Lerp(Fraction.Of(0.88), Fraction.Of(0.46), postClear);
                Fraction rhBlend = Fraction.Max(preBand, postClear * Fraction.Of(0.65));

                Fraction squallEnv = ModelMath.SmoothStep(Fraction.Of(-0.6), Fraction.Zero, dtHr)
                                   * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.25), Fraction.Of(1.4), dtHr));
                PrecipRateMmPerHour precipMmH = p.SquallPeakMmPerHour * squallEnv;

                best = new ColdFrontContribution(
                    Phase: phase,
                    ActivityFrac: activity,
                    DeltaSlpKpa: totalDeltaSlp,
                    DeltaTempC: TempDeltaC.DeltaC(totalDeltaTemp),
                    CloudTargetFrac: cloudTarget,
                    CloudBlendFrac: cloudBlend,
                    RhTargetFrac: rhTarget,
                    RhBlendFrac: rhBlend,
                    WindMps: windMps,
                    WindBlendFrac: activity * Fraction.Of(0.92),
                    WindDirXFrac: dirX,
                    WindDirZFrac: dirZ,
                    PrecipMmPerHour: precipMmH);
            }
        }

        if (bestActivity <= Fraction.Zero)
            return default;

        return best with
        {
            DeltaSlpKpa = totalDeltaSlp,
            DeltaTempC = TempDeltaC.DeltaC(totalDeltaTemp),
        };
    }

    private ChinookContribution EvaluateChinookAt(
        Fraction absDays,
        Fraction frontActivity,
        RockiesWeatherOverride effectiveOverride)
    {
        Fraction azRad = Fraction.Of(100.0) * DegToRad;
        Fraction dirX = azRad.Sin();
        Fraction dirZ = -azRad.Cos();

        if (effectiveOverride == RockiesWeatherOverride.ChinookWindstorm)
        {
            return new ChinookContribution(
                WeightFrac: Fraction.One,
                DeltaTempC: TempDeltaC.DeltaC(12.5),
                TargetRhFrac: Fraction.Of(0.17),
                TargetWindMps: SpeedMps.Mps(19.0),
                DeltaSlpKpa: Fraction.Of(-0.48),
                WindDirXFrac: dirX,
                WindDirZFrac: dirZ);
        }

        if (effectiveOverride != RockiesWeatherOverride.Auto)
            return default;

        long cCenter = (absDays / ChinookCycleDays).FloorToLong();
        Fraction bestWeight = Fraction.Zero;
        ChinookContribution best = default;

        for (long c = cCenter - 1L; c <= cCenter + 1L; c++)
        {
            Fraction rActive = HashLongUnit(_seed, WeatherHashDomain.ChinookCycle, c, 1);
            if (rActive >= Fraction.Of(0.65))
                continue;

            Fraction rStart = HashLongUnit(_seed, WeatherHashDomain.ChinookCycle, c, 2);
            Fraction rDur = HashLongUnit(_seed, WeatherHashDomain.ChinookCycle, c, 3);
            Fraction rAmp = HashLongUnit(_seed, WeatherHashDomain.ChinookCycle, c, 4);

            Fraction startAbsDays = (Fraction.Of(c) + Fraction.Of(0.15) + Fraction.Of(0.60) * rStart) * ChinookCycleDays;
            Fraction durHours = Fraction.Of(8.0) + Fraction.Of(12.0) * rDur;
            Fraction elapsedHr = (absDays - startAbsDays) * HoursPerDay;
            if (elapsedHr <= Fraction.Zero || elapsedHr >= durHours)
                continue;

            // Gate cool-season Chinooks on each cycle's midpoint with smooth shoulder ramps covering
            // all of Nov 1 through Apr 30 (DOY [305, 366) U [1, 121)) so midnight transitions are C1 smooth.
            Fraction midAbsDays = startAbsDays + (HalfFrac * durHours) / HoursPerDay;
            DecomposeCalendar(midAbsDays, out _, out Fraction midDoy, out _, out _);
            Fraction seasonEnvelope = ComputeCoolSeasonShoulderEnvelope(midDoy);
            if (seasonEnvelope <= Fraction.Zero)
                continue;

            Fraction rampIn = ModelMath.SmoothStep(Fraction.Zero, Fraction.Of(2.5), elapsedHr);
            Fraction rampOut = Fraction.One - ModelMath.SmoothStep(durHours - Fraction.Of(2.5), durHours, elapsedHr);
            Fraction weight = rampIn * rampOut * seasonEnvelope * (Fraction.One - frontActivity).Limit01();
            if (weight > bestWeight)
            {
                bestWeight = weight;
                best = new ChinookContribution(
                    WeightFrac: weight,
                    DeltaTempC: TempDeltaC.DeltaC(Fraction.Of(10.5) + Fraction.Of(4.0) * rAmp),
                    TargetRhFrac: Fraction.Of(0.21) - Fraction.Of(0.07) * rAmp,
                    TargetWindMps: SpeedMps.Mps(Fraction.Of(16.5) + Fraction.Of(5.5) * rAmp),
                    DeltaSlpKpa: -(Fraction.Of(0.35) + Fraction.Of(0.20) * rAmp),
                    WindDirXFrac: dirX,
                    WindDirZFrac: dirZ);
            }
        }

        return best;
    }

    private static Fraction ComputeCoolSeasonShoulderEnvelope(Fraction midDoy)
    {
        if (midDoy >= Fraction.Of(298.0))
            return ModelMath.SmoothStep(Fraction.Of(298.0), Fraction.Of(312.0), midDoy);
        if (midDoy <= Fraction.Of(128.0))
            return Fraction.One - ModelMath.SmoothStep(Fraction.Of(114.0), Fraction.Of(128.0), midDoy);
        return Fraction.Zero;
    }

    private static void ComputeConvectiveCellFlashes(
        Fraction ageU,
        Fraction r,
        Fraction dx,
        Fraction dz,
        Fraction coreRadiusM,
        Fraction anvilShiftXMeters,
        Fraction anvilShiftZMeters,
        Fraction peakMmPerHour,
        out Fraction matureFlashes,
        out Fraction anvilFlashes)
    {
        Fraction edgeTaper = Fraction.One - ModelMath.SmoothStep(
            coreRadiusM * ConvectiveTaperStartFactor,
            coreRadiusM * ConvectiveMaxRadiusFactor,
            r);
        if (edgeTaper <= Fraction.Zero)
        {
            matureFlashes = Fraction.Zero;
            anvilFlashes = Fraction.Zero;
            return;
        }

        Fraction wMature = ModelMath.SmoothStep(Fraction.Of(0.22), Fraction.Of(0.32), ageU)
                         * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.68), Fraction.Of(0.76), ageU));
        Fraction wAnvil = ModelMath.SmoothStep(Fraction.Of(0.68), Fraction.Of(0.78), ageU)
                        * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.92), Fraction.One, ageU));

        matureFlashes = Fraction.Zero;
        if (wMature > Fraction.Zero)
        {
            Fraction rOverCore = r / coreRadiusM;
            Fraction gCore = (-(rOverCore * rOverCore)).Exp() * edgeTaper;
            Fraction rOverCloud = r / (coreRadiusM * Fraction.Of(1.8));
            Fraction gCloud = (-(rOverCloud * rOverCloud)).Exp() * edgeTaper;
            Fraction maturePrecip = peakMmPerHour * wMature * gCore;
            matureFlashes = (Fraction.Of(2.5) + Fraction.Of(8.5) * ModelMath.SmoothStep(Fraction.Of(10.0), Fraction.Of(36.0), maturePrecip))
                          * wMature * gCloud;
        }

        anvilFlashes = Fraction.Zero;
        if (wAnvil > Fraction.Zero)
        {
            Fraction adx = dx - anvilShiftXMeters;
            Fraction adz = dz - anvilShiftZMeters;
            Fraction rAnvil = (adx * adx + adz * adz).Sqrt();
            Fraction rOverAnvil = rAnvil / (coreRadiusM * Fraction.Of(1.7));
            Fraction gAnvil = (-(rOverAnvil * rOverAnvil)).Exp() * edgeTaper;
            anvilFlashes = Fraction.Of(1.8) * wAnvil * gAnvil;
        }
    }

    /// <summary>
    /// Evaluates convective cloud-to-ground lightning flash density and positive-polarity fraction at
    /// (<paramref name="queryXMeters"/>, <paramref name="queryZMeters"/>) from active cells returned by
    /// <see cref="FillActiveConvectiveCells"/>, matching <see cref="SampleAt(Meter, Meter, Meter, WorldTimeSeconds, RockiesWeatherOverride?)"/>.
    /// </summary>
    internal static void EvaluateConvectiveFlashDensity(
        ReadOnlySpan<ConvectiveCloudCellInfo> cells,
        Meter queryXMeters,
        Meter queryZMeters,
        out FlashDensityPerKm2PerHour flashDensityPerKm2PerHour,
        out Fraction positiveCgFrac)
    {
        Fraction totalFlashDensity = Fraction.Zero;
        Fraction weightedPosCgNumerator = Fraction.Zero;
        Fraction qx = queryXMeters.Meters();
        Fraction qz = queryZMeters.Meters();

        for (int i = 0; i < cells.Length; i++)
        {
            ref readonly ConvectiveCloudCellInfo c = ref cells[i];
            Fraction ageU = c.AgeFrac;
            if (ageU <= Fraction.Zero || ageU >= Fraction.One)
                continue;

            Fraction dx = qx - c.CenterXMeters.Meters();
            Fraction dz = qz - c.CenterZMeters.Meters();
            Fraction rSq = dx * dx + dz * dz;
            Fraction coreR = c.CoreRadiusMeters.Meters();
            Fraction maxR = coreR * ConvectiveMaxRadiusFactor;
            if (rSq >= maxR * maxR)
                continue;

            ComputeConvectiveCellFlashes(
                ageU, rSq.Sqrt(), dx, dz, coreR,
                c.AnvilShiftXMeters.Meters(), c.AnvilShiftZMeters.Meters(),
                c.PeakPrecipMmPerHour.MmPerHour(),
                out Fraction matureFlashes, out Fraction anvilFlashes);

            Fraction cellFlashes = matureFlashes + anvilFlashes;
            if (cellFlashes > Fraction.Zero)
            {
                totalFlashDensity = totalFlashDensity + cellFlashes;
                weightedPosCgNumerator = weightedPosCgNumerator
                    + matureFlashes * Fraction.Of(0.08)
                    + anvilFlashes * Fraction.Of(0.35);
            }
        }

        flashDensityPerKm2PerHour = FlashDensityPerKm2PerHour.PerKm2PerHour(totalFlashDensity);
        positiveCgFrac = totalFlashDensity > Fraction.Of(1e-6)
            ? (weightedPosCgNumerator / totalFlashDensity).Limit01()
            : Fraction.Zero;
    }

    private static void AccumulateConvectiveCell(
        in ActiveConvectiveCell cell,
        Meter queryXMeters,
        Meter queryZMeters,
        TempC ambientTempC,
        ref ConvectiveAccum accum)
    {
        Fraction ageU = cell.AgeFrac;
        if (ageU <= Fraction.Zero || ageU >= Fraction.One)
            return;

        Fraction coreRadiusM = cell.CoreRadiusMeters.Meters();
        Fraction dx = queryXMeters.Meters() - cell.CenterXMeters.Meters();
        Fraction dz = queryZMeters.Meters() - cell.CenterZMeters.Meters();
        Fraction rSq = dx * dx + dz * dz;
        Fraction maxRadius = coreRadiusM * ConvectiveMaxRadiusFactor;
        if (rSq >= maxRadius * maxRadius)
            return;

        Fraction r = rSq.Sqrt();
        Fraction edgeTaper = Fraction.One - ModelMath.SmoothStep(
            coreRadiusM * ConvectiveTaperStartFactor,
            maxRadius,
            r);
        if (edgeTaper <= Fraction.Zero)
            return;

        Fraction wCumulus = ModelMath.SmoothStep(Fraction.Zero, Fraction.Of(0.08), ageU)
                          * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.22), Fraction.Of(0.30), ageU));
        Fraction wMature = ModelMath.SmoothStep(Fraction.Of(0.22), Fraction.Of(0.32), ageU)
                         * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.68), Fraction.Of(0.76), ageU));
        Fraction wAnvil = ModelMath.SmoothStep(Fraction.Of(0.68), Fraction.Of(0.78), ageU)
                        * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.92), Fraction.One, ageU));

        Fraction rOverCore = r / coreRadiusM;
        Fraction gCore = (-(rOverCore * rOverCore)).Exp() * edgeTaper;
        Fraction rOverCloud = r / (coreRadiusM * Fraction.Of(1.8));
        Fraction gCloud = (-(rOverCloud * rOverCloud)).Exp() * edgeTaper;

        Fraction anvilShift = coreRadiusM * ConvectiveAnvilShiftRatio;
        Fraction anvilShiftX = ConvectiveSteerDirXFrac * anvilShift;
        Fraction anvilShiftZ = ConvectiveSteerDirZFrac * anvilShift;
        Fraction adx = dx - anvilShiftX;
        Fraction adz = dz - anvilShiftZ;
        Fraction rAnvil = (adx * adx + adz * adz).Sqrt();
        Fraction rOverAnvil = rAnvil / (coreRadiusM * Fraction.Of(1.7));
        Fraction gAnvil = (-(rOverAnvil * rOverAnvil)).Exp() * edgeTaper;

        Fraction cellCloudBlend = Fraction.Max(
            wCumulus * gCloud,
            Fraction.Max(wMature * gCloud, wAnvil * gAnvil));
        if (cellCloudBlend > accum.MaxCloudBlend)
        {
            accum.MaxCloudBlend = cellCloudBlend;
            accum.MaxCloudTarget = Fraction.Of(0.84) + Fraction.Of(0.11) * wMature;
        }

        Fraction cellRhBlend = Fraction.Max(
            wCumulus * gCloud * HalfFrac,
            Fraction.Max(wMature * gCloud, wAnvil * gAnvil * Fraction.Of(0.75)));
        if (cellRhBlend > accum.MaxRhBlend)
        {
            accum.MaxRhBlend = cellRhBlend;
            accum.MaxRhTarget = Fraction.Of(0.82) + Fraction.Of(0.08) * wMature;
        }

        accum.TotalDeltaSlpKpa = accum.TotalDeltaSlpKpa
            - Fraction.Of(0.14) * wCumulus * gCloud
            + Fraction.Of(0.18) * wMature * gCore;

        Fraction peakMmH = cell.PeakPrecipMmPerHour.MmPerHour();
        Fraction maturePrecip = peakMmH * wMature * gCore;
        Fraction anvilPrecip = cell.AnvilPrecipMmPerHour.MmPerHour() * wAnvil * gAnvil;
        Fraction cellPrecip = Fraction.Max(maturePrecip, anvilPrecip);
        if (cellPrecip > accum.MaxPrecipMmH)
            accum.MaxPrecipMmH = cellPrecip;

        Fraction graupelOnset = ModelMath.SmoothStep(Fraction.Of(4.0), Fraction.Of(8.0), maturePrecip);
        if (graupelOnset > Fraction.Zero)
        {
            Fraction freezeProximity = Fraction.One - ModelMath.SmoothStep(Fraction.Of(4.0), Fraction.Of(20.0), ambientTempC.Celsius());
            Fraction intensityFactor = ModelMath.SmoothStep(Fraction.Of(10.0), Fraction.Of(34.0), maturePrecip);
            Fraction cellGraupel = ((Fraction.Of(0.12) + Fraction.Of(0.32) * freezeProximity * intensityFactor) * wMature * gCore * graupelOnset)
                .LimitTo(Fraction.Zero, Fraction.Of(0.45));
            if (cellGraupel > accum.MaxGraupelFrac)
                accum.MaxGraupelFrac = cellGraupel;
        }

        Fraction rOverColdPool = r / (coreRadiusM * Fraction.Of(1.35));
        Fraction gColdPool = (-(rOverColdPool * rOverColdPool)).Exp() * edgeTaper;
        Fraction peakColdPoolMagC = cell.PeakColdPoolDeltaC.DeltaC().Abs();
        Fraction cellColdPoolDeltaC = (-peakColdPoolMagC) * (wMature * gColdPool + Fraction.Of(0.28) * wAnvil * gAnvil);
        if (cellColdPoolDeltaC < accum.MinColdPoolDeltaC)
            accum.MinColdPoolDeltaC = cellColdPoolDeltaC;

        if (wMature > Fraction.Of(0.05))
        {
            Fraction gustFrontSpeed = ComputeOutflowGustFrontSpeedMps(cell.PeakColdPoolDeltaC, ambientTempC).Mps();
            Fraction leadOffset = coreRadiusM * Fraction.Of(0.35);
            Fraction ldx = dx - ConvectiveSteerDirXFrac * leadOffset;
            Fraction ldz = dz - ConvectiveSteerDirZFrac * leadOffset;
            Fraction rLead = (ldx * ldx + ldz * ldz).Sqrt();

            Fraction matureProgress = ((ageU - Fraction.Of(0.25)) / Fraction.Of(0.47)).Limit01();
            Fraction gustRingRadius = ModelMath.Lerp(coreRadiusM * Fraction.Of(0.85), coreRadiusM * Fraction.Of(1.45), matureProgress);
            Fraction ringSigma = coreRadiusM * Fraction.Of(0.42);
            Fraction ringDist = (rLead - gustRingRadius) / ringSigma;
            Fraction ringEnv = (-(ringDist * ringDist)).Exp() * edgeTaper;
            Fraction localOutflowSpeed = gustFrontSpeed * wMature * ringEnv;

            if (localOutflowSpeed > accum.BestOutflowSpeedMps)
            {
                accum.BestOutflowSpeedMps = localOutflowSpeed;
                if (rLead > Fraction.One)
                {
                    accum.BestOutflowDirX = ldx / rLead;
                    accum.BestOutflowDirZ = ldz / rLead;
                }
                else
                {
                    accum.BestOutflowDirX = ConvectiveSteerDirXFrac;
                    accum.BestOutflowDirZ = ConvectiveSteerDirZFrac;
                }
            }

            Fraction coreWindBlend = wMature * gCore;
            if (coreWindBlend > accum.MaxCoreWindBlend)
                accum.MaxCoreWindBlend = coreWindBlend;
        }

        Fraction matureFlashes = (Fraction.Of(2.5) + Fraction.Of(8.5) * ModelMath.SmoothStep(Fraction.Of(10.0), Fraction.Of(36.0), maturePrecip))
                               * wMature * gCloud;
        Fraction anvilFlashes = Fraction.Of(1.8) * wAnvil * gAnvil;
        Fraction cellFlashes = matureFlashes + anvilFlashes;
        if (cellFlashes > Fraction.Zero)
        {
            accum.TotalFlashDensity = accum.TotalFlashDensity + cellFlashes;
            accum.WeightedPosCgNumerator = accum.WeightedPosCgNumerator
                + matureFlashes * Fraction.Of(0.08)
                + anvilFlashes * Fraction.Of(0.35);
        }

        // Use continuous blended footprint so ConvectiveStage advances monotonically without None flickers.
        if (cellCloudBlend > accum.BestStageWeight && cellCloudBlend > Fraction.Of(0.05))
        {
            accum.BestStageWeight = cellCloudBlend;
            accum.BestStage = ClassifyConvectiveStage(ageU);
        }
    }

    /// <summary>
    /// Single canonical storm-following (Lagrangian) convective cell enumerator shared by both
    /// atmospheric physics (<see cref="EvaluateConvectiveAt"/>) and sky-cloud queries
    /// (<see cref="FillActiveConvectiveCells"/>) so visuals and physics are 1:1 identical.
    /// </summary>
    private void EnumerateActiveConvectiveCells(
        Fraction absDays,
        Fraction hour,
        RockiesSeason season,
        WorldTimeSeconds worldTime,
        Meter queryXMeters,
        Meter queryZMeters,
        Meter searchRadiusMeters,
        RockiesWeatherOverride effectiveOverride,
        ref ConvectiveCellSink sink)
    {
        bool isOverride = effectiveOverride == RockiesWeatherOverride.SummerMonsoonStorm;
        if (!isOverride)
        {
            if (effectiveOverride != RockiesWeatherOverride.Auto || season != RockiesSeason.Summer)
                return;
            if (hour < Fraction.Of(11.5) || hour > Fraction.Of(19.2))
                return;
        }

        Fraction steerVx = ConvectiveSteerSpeedMps.Mps() * ConvectiveSteerDirXFrac;
        Fraction steerVz = ConvectiveSteerSpeedMps.Mps() * ConvectiveSteerDirZFrac;
        Fraction searchM = searchRadiusMeters.Meters();

        if (isOverride)
        {
            Fraction peakOffsetSec = OverridePeakOffsetSeconds.Seconds();
            Fraction shiftedSec = worldTime.Seconds() + peakOffsetSec;
            long cycleIdx = (shiftedSec / ConvectiveCycleSeconds).FloorToLong();
            Fraction tInCycleSec = shiftedSec - Fraction.Of(cycleIdx) * ConvectiveCycleSeconds;
            Fraction ageU = tInCycleSec / ConvectiveCycleSeconds;
            if (ageU <= Fraction.Zero || ageU >= Fraction.One)
                return;

            Fraction dtFromPeakSec = tInCycleSec - peakOffsetSec;
            Fraction tileSpanM = OverrideConvectiveTileSpanMeters.Meters();
            Fraction advX = queryXMeters.Meters() - steerVx * dtFromPeakSec;
            Fraction advZ = queryZMeters.Meters() - steerVz * dtFromPeakSec;
            long baseTx = ((advX + tileSpanM * HalfFrac) / tileSpanM).FloorToLong();
            long baseTz = ((advZ + tileSpanM * HalfFrac) / tileSpanM).FloorToLong();
            long halfTiles = (searchM / tileSpanM).CeilingToLong() + 1L;

            for (long tz = baseTz - halfTiles; tz <= baseTz + halfTiles; tz++)
            {
                for (long tx = baseTx - halfTiles; tx <= baseTx + halfTiles; tx++)
                {
                    Meter cx = Meter.Meters(Fraction.Of(tx) * tileSpanM + steerVx * dtFromPeakSec);
                    Meter cz = Meter.Meters(Fraction.Of(tz) * tileSpanM + steerVz * dtFromPeakSec);
                    ActiveConvectiveCell cell = new(
                        CenterXMeters: cx,
                        CenterZMeters: cz,
                        CoreRadiusMeters: OverrideCellCoreRadiusMeters,
                        AgeFrac: ageU,
                        PeakPrecipMmPerHour: PrecipRateMmPerHour.MmPerHour(36.0),
                        PeakColdPoolDeltaC: TempDeltaC.DeltaC(-7.0),
                        AnvilPrecipMmPerHour: PrecipRateMmPerHour.MmPerHour(3.4));
                    sink.Accept(in cell);
                }
            }

            return;
        }

        long absDayIdx = absDays.FloorToLong();
        Fraction tDaySec = (hour - Fraction.Of(12.0)) * SecondsPerHour;

        // 1. Primary summer monsoon storm cells on active monsoon days, distributed homogeneously across tiles.
        MonsoonEvent monsoon = GetSummerMonsoonEvent(absDayIdx);
        if (monsoon.IsActive)
        {
            Fraction durHr = Fraction.Max(Fraction.Of(0.95), monsoon.DurationHours * Fraction.Of(1.35));
            Fraction midHr = monsoon.StartHour + HalfFrac * monsoon.DurationHours;
            Fraction startHr = Fraction.Max(Fraction.Of(12.1), midHr - durHr * Fraction.Of(0.48));
            Fraction ageU = (hour - startHr) / durHr;
            if (ageU > Fraction.Zero && ageU < Fraction.One)
            {
                Fraction dtFromMidSec = (hour - midHr) * SecondsPerHour;
                Fraction primarySpanM = PrimaryMonsoonTileSpanMeters.Meters();
                Fraction advXPrimary = queryXMeters.Meters() - steerVx * dtFromMidSec;
                Fraction advZPrimary = queryZMeters.Meters() - steerVz * dtFromMidSec;
                long pBaseTx = (advXPrimary / primarySpanM).FloorToLong();
                long pBaseTz = (advZPrimary / primarySpanM).FloorToLong();
                long primaryHalfTiles = (searchM / primarySpanM).CeilingToLong() + 1L;
                TempDeltaC peakColdPool = TempDeltaC.DeltaC(
                    -(Fraction.Of(5.5) + Fraction.Of(3.5) * HashLongUnit(_seed, WeatherHashDomain.SummerMonsoonDay, absDayIdx, 5)));

                for (long tz = pBaseTz - primaryHalfTiles; tz <= pBaseTz + primaryHalfTiles; tz++)
                {
                    for (long tx = pBaseTx - primaryHalfTiles; tx <= pBaseTx + primaryHalfTiles; tx++)
                    {
                        ComputePrimaryMonsoonTileCenter(
                            absDayIdx, tx, tz, steerVx, steerVz, dtFromMidSec,
                            out Meter cx, out Meter cz);
                        ActiveConvectiveCell cell = new(
                            CenterXMeters: cx,
                            CenterZMeters: cz,
                            CoreRadiusMeters: PrimaryMonsoonCoreRadiusMeters,
                            AgeFrac: ageU,
                            PeakPrecipMmPerHour: monsoon.PeakMmPerHour,
                            PeakColdPoolDeltaC: peakColdPool,
                            AnvilPrecipMmPerHour: PrecipRateMmPerHour.MmPerHour(2.8));
                        sink.Accept(in cell);
                    }
                }
            }
        }

        // 2. Distributed 8 km advected tile grid of independent localized Rockies thunderstorms (2-6 km wide).
        Fraction autoSpanM = ConvectiveTileSpanMeters.Meters();
        Fraction advXAuto = queryXMeters.Meters() - steerVx * tDaySec;
        Fraction advZAuto = queryZMeters.Meters() - steerVz * tDaySec;
        long baseTxAuto = (advXAuto / autoSpanM).FloorToLong();
        long baseTzAuto = (advZAuto / autoSpanM).FloorToLong();
        long autoHalfTiles = (searchM / autoSpanM).CeilingToLong() + 1L;

        for (long tz = baseTzAuto - autoHalfTiles; tz <= baseTzAuto + autoHalfTiles; tz++)
        {
            for (long tx = baseTxAuto - autoHalfTiles; tx <= baseTxAuto + autoHalfTiles; tx++)
            {
                if (HashTileUnit(_seed, WeatherHashDomain.ConvectiveTile, absDayIdx, tx, tz, 1) >= ConvectiveTileActiveProbFrac)
                    continue;

                Fraction rx = HashTileUnit(_seed, WeatherHashDomain.ConvectiveTile, absDayIdx, tx, tz, 2);
                Fraction rz = HashTileUnit(_seed, WeatherHashDomain.ConvectiveTile, absDayIdx, tx, tz, 3);
                Fraction rStart = HashTileUnit(_seed, WeatherHashDomain.ConvectiveTile, absDayIdx, tx, tz, 4);
                Fraction rDur = HashTileUnit(_seed, WeatherHashDomain.ConvectiveTile, absDayIdx, tx, tz, 5);
                Fraction rPeak = HashTileUnit(_seed, WeatherHashDomain.ConvectiveTile, absDayIdx, tx, tz, 6);
                Fraction rRad = HashTileUnit(_seed, WeatherHashDomain.ConvectiveTile, absDayIdx, tx, tz, 7);

                Fraction durHr = Fraction.Of(0.85) + Fraction.Of(0.55) * rDur;
                Fraction startHr = Fraction.Of(12.4) + (Fraction.Of(18.7) - durHr - Fraction.Of(12.4)) * rStart;
                Fraction ageU = (hour - startHr) / durHr;
                if (ageU <= Fraction.Zero || ageU >= Fraction.One)
                    continue;

                Meter cx = Meter.Meters((Fraction.Of(tx) + Fraction.Of(0.2) + Fraction.Of(0.6) * rx) * autoSpanM + steerVx * tDaySec);
                Meter cz = Meter.Meters((Fraction.Of(tz) + Fraction.Of(0.2) + Fraction.Of(0.6) * rz) * autoSpanM + steerVz * tDaySec);
                Meter radiusM = Meter.Meters(Fraction.Of(1500.0) + Fraction.Of(1300.0) * rRad);
                PrecipRateMmPerHour peakRate = PrecipRateMmPerHour.MmPerHour(Fraction.Of(16.0) + Fraction.Of(29.0) * (rPeak * rPeak));
                TempDeltaC peakColdPool = TempDeltaC.DeltaC(-(Fraction.Of(4.5) + Fraction.Of(5.0) * rPeak));
                PrecipRateMmPerHour anvilRate = PrecipRateMmPerHour.MmPerHour(Fraction.Of(1.6) + Fraction.Of(3.2) * rPeak);

                ActiveConvectiveCell cell = new(
                    CenterXMeters: cx,
                    CenterZMeters: cz,
                    CoreRadiusMeters: radiusM,
                    AgeFrac: ageU,
                    PeakPrecipMmPerHour: peakRate,
                    PeakColdPoolDeltaC: peakColdPool,
                    AnvilPrecipMmPerHour: anvilRate);
                sink.Accept(in cell);
            }
        }
    }

    private ConvectiveContribution EvaluateConvectiveAt(
        Fraction absDays,
        Fraction hour,
        RockiesSeason season,
        WorldTimeSeconds worldTime,
        Meter xMeters,
        Meter zMeters,
        TempC ambientTempC,
        RockiesWeatherOverride effectiveOverride)
    {
        var sink = new ConvectiveCellSink(xMeters, zMeters, ambientTempC);
        EnumerateActiveConvectiveCells(
            absDays, hour, season, worldTime,
            xMeters, zMeters, ConvectiveEvalSearchRadiusMeters,
            effectiveOverride, ref sink);

        ref ConvectiveAccum a = ref sink.Accum;
        Fraction posCgFrac = a.TotalFlashDensity > Fraction.Of(1e-6)
            ? (a.WeightedPosCgNumerator / a.TotalFlashDensity).Limit01()
            : Fraction.Zero;

        return new ConvectiveContribution(
            Stage: a.BestStage,
            CloudTargetFrac: a.MaxCloudTarget,
            CloudBlendFrac: a.MaxCloudBlend,
            RhTargetFrac: a.MaxRhTarget,
            RhBlendFrac: a.MaxRhBlend,
            PrecipMmPerHour: PrecipRateMmPerHour.MmPerHour(a.MaxPrecipMmH),
            GraupelFrac: a.MaxGraupelFrac,
            ColdPoolDeltaC: TempDeltaC.DeltaC(a.MinColdPoolDeltaC),
            DeltaSlpKpa: a.TotalDeltaSlpKpa,
            OutflowGustSpeedMps: SpeedMps.Mps(a.BestOutflowSpeedMps),
            OutflowDirXFrac: a.BestOutflowDirX,
            OutflowDirZFrac: a.BestOutflowDirZ,
            CoreWindMps: a.MaxCoreWindBlend > Fraction.Zero ? MatureCoreWindTargetMps : SpeedMps.Zero,
            CoreWindBlendFrac: a.MaxCoreWindBlend,
            FlashDensityPerKm2PerHour: FlashDensityPerKm2PerHour.PerKm2PerHour(a.TotalFlashDensity),
            PositiveCgFrac: posCgFrac);
    }

    private PressureKpa ComputeSeaLevelPressureKpa(
        Fraction absDays,
        RockiesWeatherOverride effectiveOverride,
        Fraction frontDeltaSlpKpa,
        Fraction chinookDeltaSlpKpa,
        Fraction chinookWeightFrac,
        Fraction convectiveDeltaSlpKpa)
    {
        Fraction baseWaveKpa = effectiveOverride == RockiesWeatherOverride.Auto
            ? Fraction.Of(0.28) * (TwoPi * absDays / Fraction.Of(6.7) + _priors.SlpWavePhase1Rad).Sin()
              + Fraction.Of(0.16) * (TwoPi * absDays / Fraction.Of(13.9) + _priors.SlpWavePhase2Rad).Sin()
            : Fraction.Zero;

        Fraction overrideDeltaKpa = effectiveOverride switch
        {
            RockiesWeatherOverride.ClearWarm => Fraction.Of(0.65),
            RockiesWeatherOverride.WinterSnowstorm => Fraction.Of(-0.85),
            RockiesWeatherOverride.SpringUpslopeStorm => Fraction.Of(-1.05),
            RockiesWeatherOverride.AlpineBlizzard => Fraction.Of(-1.35),
            RockiesWeatherOverride.WindyRidge => Fraction.Of(-0.45),
            RockiesWeatherOverride.FreezingNight => Fraction.Of(0.55),
            _ => Fraction.Zero,
        };

        Fraction slpKpa = EnvironmentState.StandardSeaLevelPressureKpa.Kpa()
            + baseWaveKpa
            + overrideDeltaKpa
            + frontDeltaSlpKpa
            + chinookDeltaSlpKpa * chinookWeightFrac
            + convectiveDeltaSlpKpa;

        return PressureKpa.Kpa(slpKpa.LimitTo(Fraction.Of(94.0), Fraction.Of(106.0)));
    }

    private PressureKpa EvaluateSynopticSeaLevelPressureKpaAt(
        Fraction absDays,
        Meter xMeters,
        Meter zMeters,
        RockiesWeatherOverride effectiveOverride)
    {
        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, xMeters, zMeters, effectiveOverride);
        ChinookContribution ch = EvaluateChinookAt(absDays, cf.ActivityFrac, effectiveOverride);
        return ComputeSeaLevelPressureKpa(
            absDays, effectiveOverride,
            cf.DeltaSlpKpa, ch.DeltaSlpKpa, ch.WeightFrac, Fraction.Zero);
    }

    private AtmosphereEval EvaluateAtmosphereCore(
        WeatherStateSnapshot state,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        Fraction mesoSlopeDhDxFrac,
        Fraction mesoSlopeDhDzFrac,
        bool computeTendency,
        RockiesWeatherOverride effectiveOverride,
        bool includeConvective = true)
    {
        return EvaluateAtmosphereFromCalendar(
            startDayOfYear: state.StartDayOfYear,
            startHourOfDay: state.StartHourOfDay,
            hourScrubOffsetHours: state.HourScrubOffsetHours,
            xMeters: xMeters,
            zMeters: zMeters,
            elevAslMeters: elevAslMeters,
            worldTime: worldTime,
            tempOffsetC: state.LastTempOffsetC,
            mesoSlopeDhDxFrac: mesoSlopeDhDxFrac,
            mesoSlopeDhDzFrac: mesoSlopeDhDzFrac,
            computeTendency: computeTendency,
            effectiveOverride: effectiveOverride,
            includeConvective: includeConvective);
    }

    private BaseRegimeState EvaluateBaseRegime(
        Fraction absDays,
        Fraction absTimeSec,
        Fraction worldTimeSec,
        RockiesWeatherOverride effectiveOverride)
    {
        if (effectiveOverride == RockiesWeatherOverride.Auto)
        {
            Fraction slotDurSec = SlotDurationSeconds.Seconds();
            long slotIdx = (absTimeSec / slotDurSec).FloorToLong();
            ComputeSlotPair(slotIdx, out RegimeSlot prev, out RegimeSlot cur);

            Fraction inSlotSec = absTimeSec - Fraction.Of(slotIdx) * slotDurSec;
            Fraction blend = ModelMath.SmoothStep(Fraction.Zero, TransitionDurationSeconds.Seconds(), inSlotSec);

            ComputeRegimeWindDirection(prev.Regime, absDays, worldTimeSec, out Fraction prevDirX, out Fraction prevDirZ);
            ComputeRegimeWindDirection(cur.Regime, absDays, worldTimeSec, out Fraction curDirX, out Fraction curDirZ);
            LerpDirection(prevDirX, prevDirZ, curDirX, curDirZ, blend, out Fraction windDirX, out Fraction windDirZ);

            Fraction curPrecip = ComputeSlotPrecipRateMmPerHour(cur, inSlotSec);
            Fraction prevPrecip = ComputeSlotPrecipRateMmPerHour(prev, slotDurSec);
            Fraction synopticBias = ModelMath.Lerp(prev.TempBiasC.DeltaC(), cur.TempBiasC.DeltaC(), blend)
                + Fraction.Of(2.3) * (TwoPi * absDays / Fraction.Of(5.4) + _priors.TempWavePhaseARad).Sin()
                + Fraction.Of(1.2) * (TwoPi * absDays / Fraction.Of(11.3) + _priors.TempWavePhaseBRad).Sin();

            return new BaseRegimeState(
                Regime: cur.Regime,
                CloudCoverFrac: ModelMath.Lerp(prev.CloudFrac, cur.CloudFrac, blend),
                RelativeHumidityFrac: ModelMath.Lerp(prev.RhFrac, cur.RhFrac, blend),
                BaseWindMps: SpeedMps.Mps(ModelMath.Lerp(prev.WindMps.Mps(), cur.WindMps.Mps(), blend)),
                WindDirXFrac: windDirX,
                WindDirZFrac: windDirZ,
                PrecipMmPerHour: PrecipRateMmPerHour.MmPerHour(ModelMath.Lerp(prevPrecip, curPrecip, blend)),
                SynopticBiasC: TempDeltaC.DeltaC(synopticBias));
        }

        // [D] WinterSnowstorm & SpringUpslopeStorm overrides intentionally use calm 0 m/s synoptic wind so
        // precipitation and snow-accumulation test scenarios isolate snowfall from alpine blizzard wind-chill
        // (design/weather-design.md; use AlpineBlizzard for 20 m/s wind-driven storms).
        RockiesWeatherRegime regime;
        Fraction cloudCover;
        Fraction rh;
        SpeedMps baseWindMps;
        PrecipRateMmPerHour precipMmPerHour;
        TempDeltaC synopticBiasC;

        switch (effectiveOverride)
        {
            case RockiesWeatherOverride.ClearWarm:
                regime = RockiesWeatherRegime.ClearHigh;
                cloudCover = Fraction.Of(0.08);
                rh = Fraction.Of(0.40);
                baseWindMps = SpeedMps.Mps(3.5);
                precipMmPerHour = PrecipRateMmPerHour.Zero;
                synopticBiasC = TempDeltaC.DeltaC(2.5);
                break;
            case RockiesWeatherOverride.WinterSnowstorm:
            {
                regime = RockiesWeatherRegime.WinterSnowstorm;
                cloudCover = Fraction.Of(0.94);
                rh = Fraction.Of(0.91);
                baseWindMps = SpeedMps.Zero;
                Fraction pulse = HalfFrac + HalfFrac * (worldTimeSec / Fraction.Of(2400.0)).Sin();
                precipMmPerHour = PrecipRateMmPerHour.MmPerHour(Fraction.Of(3.8) + Fraction.Of(1.2) * pulse);
                synopticBiasC = TempDeltaC.DeltaC(-3.5);
                break;
            }
            case RockiesWeatherOverride.SpringUpslopeStorm:
            {
                regime = RockiesWeatherRegime.SpringUpslopeStorm;
                cloudCover = Fraction.Of(0.92);
                rh = Fraction.Of(0.90);
                baseWindMps = SpeedMps.Zero;
                Fraction pulse = HalfFrac + HalfFrac * (worldTimeSec / Fraction.Of(2400.0)).Sin();
                precipMmPerHour = PrecipRateMmPerHour.MmPerHour(Fraction.Of(5.5) + Fraction.Of(5.0) * pulse);
                synopticBiasC = TempDeltaC.DeltaC(-2.2);
                break;
            }
            case RockiesWeatherOverride.SummerMonsoonStorm:
                regime = RockiesWeatherRegime.SummerMonsoonStorm;
                cloudCover = Fraction.Of(0.28);
                rh = Fraction.Of(0.48);
                baseWindMps = SpeedMps.Mps(6.0);
                precipMmPerHour = PrecipRateMmPerHour.Zero;
                synopticBiasC = TempDeltaC.Zero;
                break;
            case RockiesWeatherOverride.WindyRidge:
                regime = RockiesWeatherRegime.ClearHigh;
                cloudCover = Fraction.Of(0.16);
                rh = Fraction.Of(0.46);
                baseWindMps = SpeedMps.Mps(12.5);
                precipMmPerHour = PrecipRateMmPerHour.Zero;
                synopticBiasC = TempDeltaC.DeltaC(-4.0);
                break;
            case RockiesWeatherOverride.AlpineBlizzard:
            {
                regime = RockiesWeatherRegime.WinterSnowstorm;
                cloudCover = Fraction.Of(0.98);
                rh = Fraction.Of(0.94);
                baseWindMps = SpeedMps.Mps(20.0);
                Fraction pulse = HalfFrac + HalfFrac * (worldTimeSec / Fraction.Of(1800.0)).Sin();
                precipMmPerHour = PrecipRateMmPerHour.MmPerHour(Fraction.Of(5.5) + Fraction.Of(3.0) * pulse);
                synopticBiasC = TempDeltaC.DeltaC(-6.0);
                break;
            }
            case RockiesWeatherOverride.ChinookWindstorm:
                regime = RockiesWeatherRegime.ChinookWindstorm;
                cloudCover = Fraction.Of(0.22);
                rh = Fraction.Of(0.17);
                baseWindMps = SpeedMps.Mps(19.0);
                precipMmPerHour = PrecipRateMmPerHour.Zero;
                synopticBiasC = TempDeltaC.Zero;
                break;
            default: // RockiesWeatherOverride.FreezingNight
                regime = RockiesWeatherRegime.ClearHigh;
                cloudCover = Fraction.Of(0.08);
                rh = Fraction.Of(0.52);
                baseWindMps = SpeedMps.Mps(2.5);
                precipMmPerHour = PrecipRateMmPerHour.Zero;
                synopticBiasC = TempDeltaC.Zero;
                break;
        }

        ComputeRegimeWindDirection(regime, absDays, worldTimeSec, out Fraction dirX, out Fraction dirZ);
        return new BaseRegimeState(regime, cloudCover, rh, baseWindMps, dirX, dirZ, precipMmPerHour, synopticBiasC);
    }

    private static TempLapseCPerMeter ComputeSynopticLapseRate(Fraction cloudCover, Fraction diurnalNorm)
    {
        Fraction clearFactor = Fraction.One - Fraction.Of(0.60) * cloudCover.Limit01();
        Fraction dayPhase = HalfFrac * (diurnalNorm + Fraction.One);
        return TempLapseCPerMeter.FromCPerKm(
            Fraction.Of(4.6) + Fraction.Of(3.3) * dayPhase * clearFactor + Fraction.Of(1.4) * (Fraction.One - clearFactor));
    }

    private static Fraction ComputeBaseTemperatureC(
        Fraction annualMeanC,
        Fraction clearDiurnalRangeC,
        Fraction cloudCover,
        Fraction synopticBiasC,
        Fraction diurnalNorm,
        RockiesWeatherOverride effectiveOverride)
    {
        Fraction effectiveDiurnalRangeC = clearDiurnalRangeC * (Fraction.One - Fraction.Of(0.56) * cloudCover.Limit01());
        Fraction computedBaseTempC = annualMeanC + synopticBiasC + HalfFrac * effectiveDiurnalRangeC * diurnalNorm;
        return effectiveOverride switch
        {
            RockiesWeatherOverride.FreezingNight => Fraction.Of(-4.5) + Fraction.Of(0.8) * diurnalNorm,
            RockiesWeatherOverride.WinterSnowstorm => Fraction.Min(computedBaseTempC, Fraction.Of(-4.5) + HalfFrac * diurnalNorm),
            RockiesWeatherOverride.AlpineBlizzard => Fraction.Min(computedBaseTempC, Fraction.Of(-10.5) + HalfFrac * diurnalNorm),
            RockiesWeatherOverride.WindyRidge => Fraction.Min(computedBaseTempC, Fraction.Of(-5.0) + Fraction.Of(0.8) * diurnalNorm),
            RockiesWeatherOverride.SummerMonsoonStorm => Fraction.Max(computedBaseTempC, Fraction.Of(11.5) + HalfFrac * diurnalNorm),
            _ => computedBaseTempC,
        };
    }

    private AtmosphereEval EvaluateAtmosphereFromCalendar(
        Fraction startDayOfYear,
        Fraction startHourOfDay,
        Fraction hourScrubOffsetHours,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        WorldTimeSeconds worldTime,
        TempDeltaC tempOffsetC,
        Fraction mesoSlopeDhDxFrac,
        Fraction mesoSlopeDhDzFrac,
        bool computeTendency,
        RockiesWeatherOverride effectiveOverride,
        bool includeConvective = true)
    {
        Fraction worldTimeSec = worldTime.Seconds();
        Fraction absDays = WorldTimeToAbsDays(startDayOfYear, startHourOfDay, hourScrubOffsetHours, worldTime);
        DecomposeCalendar(absDays, out int yearNumber, out Fraction doy, out Fraction hour, out RockiesSeason season);
        Fraction absTimeSec = absDays * SecondsPerDay;

        BaseRegimeState baseState = EvaluateBaseRegime(absDays, absTimeSec, worldTimeSec, effectiveOverride);
        RockiesWeatherRegime regime = baseState.Regime;
        Fraction cloudCover = baseState.CloudCoverFrac;
        Fraction rh = baseState.RelativeHumidityFrac;
        Fraction baseWindMps = baseState.BaseWindMps.Mps();
        Fraction windDirX = baseState.WindDirXFrac;
        Fraction windDirZ = baseState.WindDirZFrac;
        Fraction precipMmPerHour = baseState.PrecipMmPerHour.MmPerHour();
        Fraction synopticBiasC = baseState.SynopticBiasC.DeltaC();

        // 1. Synoptic baroclinic (pressure-driven) cold fronts (Auto mode).
        ColdFrontContribution cf = EvaluateColdFrontAt(absDays, xMeters, zMeters, effectiveOverride);
        if (cf.ActivityFrac > Fraction.Zero)
        {
            synopticBiasC = synopticBiasC + cf.DeltaTempC.DeltaC();
            cloudCover = ModelMath.Lerp(cloudCover, cf.CloudTargetFrac, cf.CloudBlendFrac);
            rh = ModelMath.Lerp(rh, cf.RhTargetFrac, cf.RhBlendFrac);
            baseWindMps = ModelMath.Lerp(baseWindMps, cf.WindMps.Mps(), cf.WindBlendFrac);
            LerpDirection(windDirX, windDirZ, cf.WindDirXFrac, cf.WindDirZFrac, cf.WindBlendFrac, out windDirX, out windDirZ);
            precipMmPerHour = Fraction.Max(precipMmPerHour, cf.PrecipMmPerHour.MmPerHour());
        }

        // 2. Front Range Chinook downslope windstorms (Auto cool season or ChinookWindstorm override).
        ChinookContribution ch = EvaluateChinookAt(absDays, cf.ActivityFrac, effectiveOverride);
        if (ch.WeightFrac > Fraction.Zero)
        {
            synopticBiasC = synopticBiasC + ch.DeltaTempC.DeltaC() * ch.WeightFrac;
            rh = ModelMath.Lerp(rh, ch.TargetRhFrac, ch.WeightFrac);
            cloudCover = ModelMath.Lerp(cloudCover, Fraction.Of(0.22), ch.WeightFrac * Fraction.Of(0.85));
            baseWindMps = ModelMath.Lerp(baseWindMps, ch.TargetWindMps.Mps(), ch.WeightFrac);
            LerpDirection(windDirX, windDirZ, ch.WindDirXFrac, ch.WindDirZFrac, ch.WeightFrac, out windDirX, out windDirZ);
            precipMmPerHour = precipMmPerHour * (Fraction.One - ch.WeightFrac);
            if (ch.WeightFrac >= HalfFrac)
                regime = RockiesWeatherRegime.ChinookWindstorm;
        }

        // Pre-convective ambient temperature using actual dynamic synoptic lapse rate (S13-11).
        Fraction annualCos = (TwoPi * (doy - Fraction.Of(18.0)) / DaysPerYear).Cos();
        Fraction annualMeanC = Fraction.Of(1.5) - Fraction.Of(10.0) * annualCos;
        Fraction clearDiurnalRangeC = Fraction.Of(11.5) - Fraction.Of(2.5) * annualCos;
        Fraction diurnalNorm = ComputeDiurnalWave(hour);
        Meter elevDiffMeters = elevAslMeters - BaseElevAslMeters;

        TempLapseCPerMeter preConvLapse = ComputeSynopticLapseRate(cloudCover, diurnalNorm);
        Fraction preConvBaseTemp = ComputeBaseTemperatureC(
            annualMeanC, clearDiurnalRangeC, cloudCover, synopticBiasC, diurnalNorm, effectiveOverride)
            + tempOffsetC.DeltaC();
        TempC preConvLocalTempC = ClampTempC(preConvBaseTemp - (preConvLapse * elevDiffMeters).DeltaC());

        // 3. 3-Stage spatial advected convective cells.
        ConvectiveContribution cv = includeConvective
            ? EvaluateConvectiveAt(absDays, hour, season, worldTime, xMeters, zMeters, preConvLocalTempC, effectiveOverride)
            : default;
        if (cv.CloudBlendFrac > Fraction.Zero)
            cloudCover = Fraction.Max(cloudCover, ModelMath.Lerp(cloudCover, cv.CloudTargetFrac, cv.CloudBlendFrac));
        if (cv.RhBlendFrac > Fraction.Zero)
            rh = Fraction.Max(rh, ModelMath.Lerp(rh, cv.RhTargetFrac, cv.RhBlendFrac));
        if (cv.PrecipMmPerHour.MmPerHour() > Fraction.Of(0.5))
        {
            precipMmPerHour = Fraction.Max(precipMmPerHour, cv.PrecipMmPerHour.MmPerHour());
            regime = RockiesWeatherRegime.SummerMonsoonStorm;
        }
        if (cv.CoreWindBlendFrac > Fraction.Zero)
            baseWindMps = Fraction.Max(baseWindMps, ModelMath.Lerp(baseWindMps, cv.CoreWindMps.Mps(), cv.CoreWindBlendFrac));

        NormalizeDirection(ref windDirX, ref windDirZ);
        cloudCover = cloudCover.Limit01();
        rh = rh.Limit01();
        baseWindMps = Fraction.Max(Fraction.Zero, baseWindMps);

        // Keep surface outflow separate from synoptic wind before altitude scaling (S13-02).
        SpeedMps synopticMeanWind = SpeedMps.Mps(baseWindMps);
        SpeedMps outflowSpeed = cv.OutflowGustSpeedMps;
        Fraction outflowDirX = cv.OutflowGustSpeedMps > SpeedMps.Zero ? cv.OutflowDirXFrac : windDirX;
        Fraction outflowDirZ = cv.OutflowGustSpeedMps > SpeedMps.Zero ? cv.OutflowDirZFrac : windDirZ;

        // 4. Smith & Barstad (2004) mesoscale orographic enhancement / lee rain shadow.
        Fraction oroMult = Fraction.One;
        if (mesoSlopeDhDxFrac != Fraction.Zero || mesoSlopeDhDzFrac != Fraction.Zero)
        {
            CombineScaledSynopticAndOutflow(
                synopticMeanWind, windDirX, windDirZ,
                outflowSpeed, outflowDirX, outflowDirZ,
                elevAslMeters,
                out SpeedMps effWind, out Fraction effDirX, out Fraction effDirZ);
            oroMult = ComputeOrographicMultiplier(effWind, effDirX, effDirZ, mesoSlopeDhDxFrac, mesoSlopeDhDzFrac);
        }
        PrecipRateMmPerHour finalPrecip = PrecipRateMmPerHour.MmPerHour(Fraction.Max(Fraction.Zero, precipMmPerHour * oroMult));

        // 5. Final temperature with diurnal range, override guards, additive offset, and convective cold pool.
        Fraction rawBaseTempC = ComputeBaseTemperatureC(
            annualMeanC, clearDiurnalRangeC, cloudCover, synopticBiasC, diurnalNorm, effectiveOverride)
            + tempOffsetC.DeltaC()
            + cv.ColdPoolDeltaC.DeltaC();
        TempC baseTempC = ClampTempC(rawBaseTempC);
        TempLapseCPerMeter lapseRate = ComputeSynopticLapseRate(cloudCover, diurnalNorm);
        TempC localAirTempC = ClampTempC(baseTempC.Celsius() - (lapseRate * elevDiffMeters).DeltaC());

        // 6. Sea-level barometric pressure & central-difference synoptic tendency.
        PressureKpa seaLevelPressureKpa = ComputeSeaLevelPressureKpa(
            absDays, effectiveOverride,
            cf.DeltaSlpKpa, ch.DeltaSlpKpa, ch.WeightFrac, cv.DeltaSlpKpa);

        PressureTendencyKpaPerHour tendency = PressureTendencyKpaPerHour.Zero;
        if (computeTendency)
        {
            PressureKpa slpMinus = EvaluateSynopticSeaLevelPressureKpaAt(absDays - QuarterHourDays, xMeters, zMeters, effectiveOverride);
            PressureKpa slpPlus = EvaluateSynopticSeaLevelPressureKpaAt(absDays + QuarterHourDays, xMeters, zMeters, effectiveOverride);
            tendency = PressureTendencyKpaPerHour.FromDelta(slpPlus, slpMinus, TendencySpanHours);
        }

        return new AtmosphereEval(
            YearNumber: yearNumber,
            DayOfYear: doy,
            HourOfDay: hour,
            Season: season,
            Regime: regime,
            CloudCoverFrac: cloudCover,
            RelativeHumidityFrac: rh,
            SynopticMeanBaseWindMps: synopticMeanWind,
            SynopticWindDirXFrac: windDirX,
            SynopticWindDirZFrac: windDirZ,
            OutflowGustFrontSpeedMps: outflowSpeed,
            OutflowDirXFrac: outflowDirX,
            OutflowDirZFrac: outflowDirZ,
            PrecipRateMmPerHour: finalPrecip,
            GraupelFrac: cv.GraupelFrac,
            OrographicMultiplierFrac: oroMult,
            BaseTempC: baseTempC,
            LapseRateCPerMeter: lapseRate,
            LocalAirTempC: localAirTempC,
            SeaLevelPressureKpa: seaLevelPressureKpa,
            PressureTendencyKpaPerHour: tendency,
            FrontPhase: cf.Phase,
            ConvectiveStage: cv.Stage,
            ConvectiveFlashDensityPerKm2PerHour: cv.FlashDensityPerKm2PerHour,
            PositiveCgFrac: cv.PositiveCgFrac,
            ColdPoolTempDeltaC: cv.ColdPoolDeltaC,
            ChinookWeightFrac: ch.WeightFrac);
    }

    /// <summary>
    /// Fast sequential-slot regional synoptic evaluator used during Oct-1 water-year snowpack spin-up,
    /// sharing identical front, Chinook, temperature, lapse, and pressure physics with live stepping.
    /// </summary>
    private AtmosphereEval EvaluateRegionalSynopticAtSlotPair(
        Fraction midAbsDays,
        Fraction midSec,
        long slotIdx,
        in RegimeSlot prevSlot,
        in RegimeSlot curSlot)
    {
        DecomposeCalendar(midAbsDays, out int yearNumber, out Fraction doy, out Fraction hour, out RockiesSeason season);
        Fraction slotDurSec = SlotDurationSeconds.Seconds();
        Fraction inSlotSec = midSec - Fraction.Of(slotIdx) * slotDurSec;
        Fraction blend = ModelMath.SmoothStep(Fraction.Zero, TransitionDurationSeconds.Seconds(), inSlotSec);

        Fraction cloudCover = ModelMath.Lerp(prevSlot.CloudFrac, curSlot.CloudFrac, blend);
        Fraction rh = ModelMath.Lerp(prevSlot.RhFrac, curSlot.RhFrac, blend);
        Fraction meanWindMps = ModelMath.Lerp(prevSlot.WindMps.Mps(), curSlot.WindMps.Mps(), blend);
        Fraction curPrecip = ComputeSlotPrecipRateMmPerHour(curSlot, inSlotSec);
        Fraction prevPrecip = ComputeSlotPrecipRateMmPerHour(prevSlot, slotDurSec);
        Fraction precipMmH = ModelMath.Lerp(prevPrecip, curPrecip, blend);
        Fraction synopticBiasC = ModelMath.Lerp(prevSlot.TempBiasC.DeltaC(), curSlot.TempBiasC.DeltaC(), blend)
            + Fraction.Of(2.3) * (TwoPi * midAbsDays / Fraction.Of(5.4) + _priors.TempWavePhaseARad).Sin()
            + Fraction.Of(1.2) * (TwoPi * midAbsDays / Fraction.Of(11.3) + _priors.TempWavePhaseBRad).Sin();

        ColdFrontContribution cf = EvaluateColdFrontAt(midAbsDays, Meter.Zero, Meter.Zero, RockiesWeatherOverride.Auto);
        if (cf.ActivityFrac > Fraction.Zero)
        {
            synopticBiasC = synopticBiasC + cf.DeltaTempC.DeltaC();
            cloudCover = ModelMath.Lerp(cloudCover, cf.CloudTargetFrac, cf.CloudBlendFrac);
            rh = ModelMath.Lerp(rh, cf.RhTargetFrac, cf.RhBlendFrac);
            meanWindMps = ModelMath.Lerp(meanWindMps, cf.WindMps.Mps(), cf.WindBlendFrac);
            precipMmH = Fraction.Max(precipMmH, cf.PrecipMmPerHour.MmPerHour());
        }

        ChinookContribution ch = EvaluateChinookAt(midAbsDays, cf.ActivityFrac, RockiesWeatherOverride.Auto);
        if (ch.WeightFrac > Fraction.Zero)
        {
            synopticBiasC = synopticBiasC + ch.DeltaTempC.DeltaC() * ch.WeightFrac;
            rh = ModelMath.Lerp(rh, ch.TargetRhFrac, ch.WeightFrac);
            cloudCover = ModelMath.Lerp(cloudCover, Fraction.Of(0.22), ch.WeightFrac * Fraction.Of(0.85));
            meanWindMps = ModelMath.Lerp(meanWindMps, ch.TargetWindMps.Mps(), ch.WeightFrac);
            precipMmH = precipMmH * (Fraction.One - ch.WeightFrac);
        }

        cloudCover = cloudCover.Limit01();
        rh = rh.Limit01();
        meanWindMps = Fraction.Max(Fraction.Zero, meanWindMps);

        Fraction annualCos = (TwoPi * (doy - Fraction.Of(18.0)) / DaysPerYear).Cos();
        Fraction annualMeanC = Fraction.Of(1.5) - Fraction.Of(10.0) * annualCos;
        Fraction clearDiurnalRangeC = Fraction.Of(11.5) - Fraction.Of(2.5) * annualCos;
        Fraction diurnalNorm = ComputeDiurnalWave(hour);
        TempC baseTempC = ClampTempC(ComputeBaseTemperatureC(
            annualMeanC, clearDiurnalRangeC, cloudCover, synopticBiasC, diurnalNorm, RockiesWeatherOverride.Auto));
        TempLapseCPerMeter lapseRate = ComputeSynopticLapseRate(cloudCover, diurnalNorm);
        PressureKpa slpKpa = ComputeSeaLevelPressureKpa(
            midAbsDays, RockiesWeatherOverride.Auto,
            cf.DeltaSlpKpa, ch.DeltaSlpKpa, ch.WeightFrac, Fraction.Zero);

        return new AtmosphereEval(
            YearNumber: yearNumber,
            DayOfYear: doy,
            HourOfDay: hour,
            Season: season,
            Regime: curSlot.Regime,
            CloudCoverFrac: cloudCover,
            RelativeHumidityFrac: rh,
            SynopticMeanBaseWindMps: SpeedMps.Mps(meanWindMps),
            SynopticWindDirXFrac: Fraction.One,
            SynopticWindDirZFrac: Fraction.Zero,
            OutflowGustFrontSpeedMps: SpeedMps.Zero,
            OutflowDirXFrac: Fraction.One,
            OutflowDirZFrac: Fraction.Zero,
            PrecipRateMmPerHour: PrecipRateMmPerHour.MmPerHour(Fraction.Max(Fraction.Zero, precipMmH)),
            GraupelFrac: Fraction.Zero,
            OrographicMultiplierFrac: Fraction.One,
            BaseTempC: baseTempC,
            LapseRateCPerMeter: lapseRate,
            LocalAirTempC: baseTempC,
            SeaLevelPressureKpa: slpKpa,
            PressureTendencyKpaPerHour: PressureTendencyKpaPerHour.Zero,
            FrontPhase: cf.Phase,
            ConvectiveStage: ConvectiveStage.None,
            ConvectiveFlashDensityPerKm2PerHour: FlashDensityPerKm2PerHour.Zero,
            PositiveCgFrac: Fraction.Zero,
            ColdPoolTempDeltaC: TempDeltaC.Zero,
            ChinookWeightFrac: ch.WeightFrac);
    }

    /// <summary>
    /// Evaluates regional synoptic + reference-phase cold-front + Chinook forcing (<c>includeConvective: false</c>)
    /// for the global 8 x 6 snowpack table, keeping it immune to localized convective cells.
    /// </summary>
    private AtmosphereEval EvaluateRegionalSynopticForSnowpackLut(
        Fraction startDayOfYear,
        Fraction startHourOfDay,
        Fraction hourScrubOffsetHours,
        Second simTimeSeconds,
        TempDeltaC tempOffsetC,
        RockiesWeatherOverride effectiveOverride)
    {
        return EvaluateAtmosphereFromCalendar(
            startDayOfYear, startHourOfDay, hourScrubOffsetHours,
            Meter.Zero, Meter.Zero, BaseElevAslMeters,
            WorldTimeSeconds.Seconds(simTimeSeconds.Seconds()),
            tempOffsetC: tempOffsetC,
            mesoSlopeDhDxFrac: Fraction.Zero, mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: false,
            effectiveOverride: effectiveOverride,
            includeConvective: false);
    }

    private WeatherStateSnapshot BuildEvaluatedSnapshot(
        Fraction startDayOfYear,
        Fraction startHourOfDay,
        Fraction hourScrubOffsetHours,
        Second simTimeSeconds,
        Second snowLutIntegratedTimeSeconds,
        TempDeltaC lastTempOffsetC,
        RockiesWeatherOverride weatherOverride,
        Meter[] snowLutSweMeters,
        Fraction[] routedLiquidInputMmPerHour,
        bool reseedRoutedLiquid,
        int snowpackRevision,
        int resetRevision)
    {
        WorldTimeSeconds now = WorldTimeSeconds.Seconds(simTimeSeconds.Seconds());
        // Location-independent regional synoptic snapshot (includeConvective: false preserves observer independence).
        AtmosphereEval eval = EvaluateAtmosphereFromCalendar(
            startDayOfYear, startHourOfDay, hourScrubOffsetHours,
            Meter.Zero, Meter.Zero, BaseElevAslMeters, now,
            tempOffsetC: lastTempOffsetC,
            mesoSlopeDhDxFrac: Fraction.Zero, mesoSlopeDhDzFrac: Fraction.Zero,
            computeTendency: false,
            effectiveOverride: weatherOverride,
            includeConvective: false);

        SpeedMps surfaceWind = eval.SynopticMeanBaseWindMps;
        Fraction surfaceDirX = eval.SynopticWindDirXFrac;
        Fraction surfaceDirZ = eval.SynopticWindDirZFrac;
        ApplyTurbulentWindGusts(simTimeSeconds.Seconds(), ref surfaceWind, ref surfaceDirX, ref surfaceDirZ);
        AngleRad surfaceAzimuth = AngleRad.Atan2(surfaceDirX, -surfaceDirZ).Wrap0To2Pi();

        SolarGeometryAndIrradiance.ComputeSolarDirectionAndEccentricity(
            eval.DayOfYear, eval.HourOfDay,
            out Fraction sunDirX, out Fraction sunDirY, out Fraction sunDirZ, out Fraction ecc);

        Fraction absDays = WorldTimeToAbsDays(startDayOfYear, startHourOfDay, hourScrubOffsetHours, now);
        LunarState lunar = ComputeLunarStateFromAbsDays(absDays, DefaultAstronomyBaseYear);

        Fraction[] finalRoutedLiquid = reseedRoutedLiquid
            ? SeedRoutedLiquidInputFromEval(in eval, snowLutSweMeters)
            : routedLiquidInputMmPerHour;

        return new WeatherStateSnapshot(
            StartDayOfYear: startDayOfYear,
            StartHourOfDay: startHourOfDay,
            HourScrubOffsetHours: hourScrubOffsetHours,
            SimTimeSeconds: simTimeSeconds,
            SnowLutIntegratedTimeSeconds: snowLutIntegratedTimeSeconds,
            LastTempOffsetC: lastTempOffsetC,
            Override: weatherOverride,
            YearNumber: eval.YearNumber,
            CurrentDayOfYear: eval.DayOfYear,
            CurrentHourOfDay: HourOfDay.Hours(eval.HourOfDay),
            Season: eval.Season,
            CurrentRegime: eval.Regime,
            BaseTempC: eval.BaseTempC,
            LapseRateCPerMeter: eval.LapseRateCPerMeter,
            EccentricityFactor: ecc,
            CloudCoverFrac: eval.CloudCoverFrac,
            RelativeHumidityFrac: eval.RelativeHumidityFrac,
            MeanWindSpeedMps: eval.SynopticMeanBaseWindMps,
            SurfaceWindSpeedMps: surfaceWind,
            SurfaceWindDirXFrac: surfaceDirX,
            SurfaceWindDirZFrac: surfaceDirZ,
            SurfaceWindAzimuthRadians: surfaceAzimuth,
            CurrentPrecipRateMmPerHour: eval.PrecipRateMmPerHour,
            SunDirX: sunDirX,
            SunDirY: sunDirY,
            SunDirZ: sunDirZ,
            SeaLevelPressureKpa: eval.SeaLevelPressureKpa,
            ChinookWeightFrac: eval.ChinookWeightFrac,
            LunarState: lunar,
            SnowLutSweMeters: snowLutSweMeters,
            RoutedLiquidInputMmPerHour: finalRoutedLiquid,
            SnowpackRevision: snowpackRevision,
            ResetRevision: resetRevision);
    }

    /// <summary>
    /// Combines altitude-scaled synoptic mean wind with surface cold-pool outflow using a smooth
    /// vector sum (never over-scaling surface outflow by alpine altitude or clamping to an opposing floor).
    /// </summary>
    private static void CombineScaledSynopticAndOutflow(
        SpeedMps synopticBaseWindMps,
        Fraction synopticDirXFrac,
        Fraction synopticDirZFrac,
        SpeedMps outflowSpeedMps,
        Fraction outflowDirXFrac,
        Fraction outflowDirZFrac,
        Meter elevAslMeters,
        out SpeedMps combinedSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
    {
        Fraction synScaledMps = synopticBaseWindMps.Mps() * ComputeAltitudeWindScale(elevAslMeters);
        Fraction outflowMps = outflowSpeedMps.Mps();
        if (outflowMps <= Fraction.Of(1e-6))
        {
            combinedSpeedMps = SpeedMps.Mps(synScaledMps);
            dirXFrac = synopticDirXFrac;
            dirZFrac = synopticDirZFrac;
            return;
        }

        Fraction gustWeight = ModelMath.SmoothStep(Fraction.Of(2.0), Fraction.Of(10.0), outflowMps);
        Fraction synRemain = Fraction.One - HalfFrac * gustWeight;
        Fraction vx = synopticDirXFrac * (synScaledMps * synRemain) + outflowDirXFrac * outflowMps;
        Fraction vz = synopticDirZFrac * (synScaledMps * synRemain) + outflowDirZFrac * outflowMps;
        Fraction vMag = (vx * vx + vz * vz).Sqrt();
        if (vMag > Fraction.Of(1e-6))
        {
            combinedSpeedMps = SpeedMps.Mps(vMag);
            dirXFrac = vx / vMag;
            dirZFrac = vz / vMag;
        }
        else
        {
            combinedSpeedMps = SpeedMps.Zero;
            dirXFrac = outflowDirXFrac;
            dirZFrac = outflowDirZFrac;
        }
    }

    private static void CombineScaledSynopticAndOutflow(
        in AtmosphereEval eval,
        Meter elevAslMeters,
        out SpeedMps combinedSpeedMps,
        out Fraction dirXFrac,
        out Fraction dirZFrac)
        => CombineScaledSynopticAndOutflow(
            eval.SynopticMeanBaseWindMps,
            eval.SynopticWindDirXFrac,
            eval.SynopticWindDirZFrac,
            eval.OutflowGustFrontSpeedMps,
            eval.OutflowDirXFrac,
            eval.OutflowDirZFrac,
            elevAslMeters,
            out combinedSpeedMps,
            out dirXFrac,
            out dirZFrac);

    private static void NormalizeDirection(ref Fraction dirX, ref Fraction dirZ)
    {
        Fraction lenSq = dirX * dirX + dirZ * dirZ;
        if (lenSq > Fraction.Of(1e-12))
        {
            Fraction invLen = Fraction.One / lenSq.Sqrt();
            dirX = dirX * invLen;
            dirZ = dirZ * invLen;
        }
        else
        {
            dirX = Fraction.One;
            dirZ = Fraction.Zero;
        }
    }

    /// <summary>
    /// Shortest-arc unit-vector angular interpolation with deterministic clockwise tie-breaking at 180 deg,
    /// guaranteeing unit length across opposing synoptic transitions.
    /// </summary>
    private static void LerpDirection(
        Fraction dx0,
        Fraction dz0,
        Fraction dx1,
        Fraction dz1,
        Fraction t,
        out Fraction outX,
        out Fraction outZ)
    {
        Fraction clampedT = t.Limit01();
        if (clampedT <= Fraction.Zero)
        {
            outX = dx0;
            outZ = dz0;
            return;
        }
        if (clampedT >= Fraction.One)
        {
            outX = dx1;
            outZ = dz1;
            return;
        }

        Fraction az0 = Fraction.Atan2(dx0, -dz0);
        Fraction az1 = Fraction.Atan2(dx1, -dz1);
        Fraction delta = az1 - az0;
        if (delta > Fraction.Pi)
            delta = delta - TwoPi;
        else if (delta <= -Fraction.Pi)
            delta = delta + TwoPi;

        Fraction az = az0 + delta * clampedT;
        outX = az.Sin();
        outZ = -az.Cos();
    }

    private void ComputeRegimeWindDirection(
        RockiesWeatherRegime regime,
        Fraction absDays,
        Fraction worldTimeSec,
        out Fraction dirX,
        out Fraction dirZ)
    {
        Fraction driftDeg = (Fraction.Of(25.0) * (
            Fraction.Of(0.65) * (TwoPi * absDays / Fraction.Of(6.2) + _priors.WindDriftPhase1Rad).Sin()
          + Fraction.Of(0.35) * (TwoPi * absDays / Fraction.Of(13.7) + _priors.WindDriftPhase2Rad).Sin()))
            .LimitTo(Fraction.Of(-25.0), Fraction.Of(25.0));

        Fraction towardAzDeg;
        if (regime == RockiesWeatherRegime.SpringUpslopeStorm)
        {
            towardAzDeg = Fraction.Of(252.0) + Fraction.Of(0.6) * driftDeg;
        }
        else if (regime == RockiesWeatherRegime.SummerMonsoonStorm)
        {
            // Smoothly interpolate daily monsoon wind direction across midnight to eliminate 00:00 jumps.
            long day0 = absDays.FloorToLong();
            Fraction dayFrac = (absDays - Fraction.Of(day0)).Limit01();
            Fraction az0 = HashLongUnit(_seed, WeatherHashDomain.MonsoonWindDrift, day0, 1) * TwoPi;
            Fraction az1 = HashLongUnit(_seed, WeatherHashDomain.MonsoonWindDrift, day0 + 1L, 1) * TwoPi;
            LerpDirection(az0.Sin(), -az0.Cos(), az1.Sin(), -az1.Cos(), dayFrac, out Fraction baseX, out Fraction baseZ);
            Fraction baseAzRad = Fraction.Atan2(baseX, -baseZ);
            Fraction swingRad = Fraction.Of(65.0) * DegToRad * (worldTimeSec / Fraction.Of(720.0) + _priors.MonsoonSwingPhaseRad).Sin();
            Fraction finalAzRad = baseAzRad + swingRad;
            dirX = finalAzRad.Sin();
            dirZ = -finalAzRad.Cos();
            return;
        }
        else
        {
            towardAzDeg = Fraction.Of(104.0) + driftDeg;
        }

        Fraction azRad = towardAzDeg * DegToRad;
        dirX = azRad.Sin();
        dirZ = -azRad.Cos();
    }

    private void ApplyTurbulentWindGusts(
        Fraction simTimeSec,
        ref SpeedMps windSpeedMps,
        ref Fraction dirX,
        ref Fraction dirZ)
    {
        Fraction meanWindMps = windSpeedMps.Mps();
        Fraction moderateRamp = ModelMath.SmoothStep(Fraction.Of(3.0), Fraction.Of(9.0), meanWindMps);
        Fraction severeRamp = ModelMath.SmoothStep(Fraction.Of(9.0), Fraction.Of(12.5), meanWindMps);
        Fraction gustAmpFrac = ModelMath.Lerp(
            ModelMath.Lerp(ClearHighGustAmpFrac, StormGustAmpFrac, moderateRamp),
            SevereGustAmpFrac,
            severeRamp);
        Fraction veerMaxRad = ModelMath.Lerp(
            ModelMath.Lerp(ClearHighVeerRad.Radians(), StormVeerRad.Radians(), moderateRamp),
            SevereVeerRad.Radians(),
            severeRamp);

        Fraction speedWave = Fraction.Of(0.14) * (TwoPi * simTimeSec / GustPeriod1Seconds.Seconds() + _priors.GustSpeedPhase1Rad).Sin()
                           + Fraction.Of(0.24) * (TwoPi * simTimeSec / GustPeriod2Seconds.Seconds() + _priors.GustSpeedPhase2Rad).Sin()
                           + Fraction.Of(0.32) * (TwoPi * simTimeSec / GustPeriod3Seconds.Seconds() + _priors.GustSpeedPhase3Rad).Sin()
                           + Fraction.Of(0.30) * (TwoPi * simTimeSec / GustPeriod4Seconds.Seconds() + _priors.GustSpeedPhase4Rad).Sin();
        Fraction gustFactor = Fraction.Max(Fraction.Zero, Fraction.One + gustAmpFrac * GustWaveEnvelopeGain * speedWave);
        windSpeedMps = SpeedMps.Mps(meanWindMps * gustFactor);

        Fraction veerWave = Fraction.Of(0.16) * (TwoPi * simTimeSec / GustPeriod1Seconds.Seconds() + _priors.GustVeerPhase1Rad).Sin()
                          + Fraction.Of(0.26) * (TwoPi * simTimeSec / GustPeriod2Seconds.Seconds() + _priors.GustVeerPhase2Rad).Sin()
                          + Fraction.Of(0.30) * (TwoPi * simTimeSec / GustPeriod3Seconds.Seconds() + _priors.GustVeerPhase3Rad).Sin()
                          + Fraction.Of(0.28) * (TwoPi * simTimeSec / GustPeriod4Seconds.Seconds() + _priors.GustVeerPhase4Rad).Sin();
        Fraction veerRad = veerMaxRad * GustWaveEnvelopeGain * veerWave;
        Fraction cosV = veerRad.Cos();
        Fraction sinV = veerRad.Sin();
        Fraction rotX = dirX * cosV - dirZ * sinV;
        Fraction rotZ = dirX * sinV + dirZ * cosV;
        dirX = rotX;
        dirZ = rotZ;
    }

    private MonsoonEvent GetSummerMonsoonEvent(long absDayIdx)
    {
        Fraction r0 = HashLongUnit(_seed, WeatherHashDomain.SummerMonsoonDay, absDayIdx, 1);
        if (r0 >= Fraction.Of(0.28))
            return default;

        Fraction r1 = HashLongUnit(_seed, WeatherHashDomain.SummerMonsoonDay, absDayIdx, 2);
        Fraction r2 = HashLongUnit(_seed, WeatherHashDomain.SummerMonsoonDay, absDayIdx, 3);
        Fraction r3 = HashLongUnit(_seed, WeatherHashDomain.SummerMonsoonDay, absDayIdx, 4);

        Fraction durationHours = Fraction.Of(0.55) + Fraction.Of(0.95) * r2; // 33 to 90 min
        Fraction startHour = Fraction.Of(13.0) + (Fraction.Of(18.0) - durationHours - Fraction.Of(13.0)) * r1;
        PrecipRateMmPerHour peakMmPerHour = PrecipRateMmPerHour.MmPerHour(Fraction.Of(15.0) + Fraction.Of(25.0) * (r3 * r3));

        return new MonsoonEvent(true, startHour, durationHours, peakMmPerHour);
    }

    private Fraction HashSlotUnit(long slotIdx, int channel)
    {
        int salt = unchecked((int)(slotIdx * 5L + channel) ^ (int)((slotIdx >> 32) * 16777619L));
        return ModelMath.HashUnit(_seed, salt);
    }

    private static RockiesSeason GetSlotSeason(long slotIdx)
    {
        Fraction slotDurSec = SlotDurationSeconds.Seconds();
        Fraction slotMidDays = (Fraction.Of(slotIdx) * slotDurSec + HalfFrac * slotDurSec) / SecondsPerDay;
        return GetSeasonForDayOfYear(WrapPeriodic(slotMidDays, DaysPerYear) + Fraction.One);
    }

    /// <summary>
    /// Stateless exact-coalescing Markov weather regime solver (Propp-Wilson coupling from the past over
    /// the 4 synoptic regimes) giving C0 continuity across every 6-hour boundary including negative slots.
    /// </summary>
    private RockiesWeatherRegime ComputeStationaryRegime(long targetSlot)
    {
        RockiesWeatherRegime lastFromClear = RockiesWeatherRegime.ClearHigh;
        int window = 8;
        while (window <= 64)
        {
            long start = targetSlot - window;
            RockiesWeatherRegime s0 = RockiesWeatherRegime.ClearHigh;
            RockiesWeatherRegime s1 = RockiesWeatherRegime.PartlyCloudy;
            RockiesWeatherRegime s2 = RockiesWeatherRegime.WinterSnowstorm;
            RockiesWeatherRegime s3 = RockiesWeatherRegime.SpringUpslopeStorm;

            for (long s = start; s <= targetSlot; s++)
            {
                RockiesSeason season = GetSlotSeason(s);
                Fraction r0 = HashSlotUnit(s, 0);
                s0 = PickRegime(season, s0, r0);
                s1 = PickRegime(season, s1, r0);
                s2 = PickRegime(season, s2, r0);
                s3 = PickRegime(season, s3, r0);
            }

            if (s0 == s1 && s1 == s2 && s2 == s3)
                return s0;

            lastFromClear = s0;
            window *= 2;
        }

        return lastFromClear;
    }

    private void ComputeSlotPair(long slotIdx, out RegimeSlot prev, out RegimeSlot cur)
    {
        RockiesWeatherRegime prevRegime = ComputeStationaryRegime(slotIdx - 1L);
        prev = BuildRegimeSlot(slotIdx - 1L, prevRegime);

        RockiesSeason curSeason = GetSlotSeason(slotIdx);
        Fraction r0 = HashSlotUnit(slotIdx, 0);
        RockiesWeatherRegime curRegime = PickRegime(curSeason, prevRegime, r0);
        cur = BuildRegimeSlot(slotIdx, curRegime);
    }

    private RegimeSlot BuildRegimeSlot(long slotIdx, RockiesWeatherRegime regime)
    {
        Fraction rCloud = HashSlotUnit(slotIdx, 1);
        Fraction rRh = HashSlotUnit(slotIdx, 2);
        Fraction rWind = HashSlotUnit(slotIdx, 3);
        Fraction rPrecip = HashSlotUnit(slotIdx, 4);

        Fraction slotDurSec = SlotDurationSeconds.Seconds();
        Fraction slotMidDays = (Fraction.Of(slotIdx) * slotDurSec + HalfFrac * slotDurSec) / SecondsPerDay;
        RockiesSeason slotSeason = GetSlotSeason(slotIdx);

        Fraction pressureGrad = SampleSynopticPressureGradientFrac(slotMidDays);
        Fraction windExposure = (Fraction.Of(0.65) * pressureGrad + Fraction.Of(0.35) * rWind).Limit01();
        Fraction activeExposure = ((windExposure - Fraction.Of(0.14)) / Fraction.Of(0.86)).Limit01();
        bool strongJetSeason = slotSeason == RockiesSeason.Winter || slotSeason == RockiesSeason.Spring;
        Fraction expPow = activeExposure.Pow(Fraction.Of(2.3));
        SpeedMps emergentWindMps = SpeedMps.Mps(strongJetSeason
            ? Fraction.Of(6.5) * activeExposure + Fraction.Of(15.0) * expPow
            : Fraction.Of(5.0) * activeExposure + Fraction.Of(9.0) * expPow);
        AngleRad phaseOffset = AngleRad.Radians(rRh * TwoPi);

        return regime switch
        {
            RockiesWeatherRegime.ClearHigh => new RegimeSlot(
                RockiesWeatherRegime.ClearHigh,
                CloudFrac: Fraction.Of(0.04) + Fraction.Of(0.12) * rCloud,
                RhFrac: slotSeason == RockiesSeason.Summer
                    ? Fraction.Of(0.34) + Fraction.Of(0.16) * rRh
                    : Fraction.Of(0.40) + Fraction.Of(0.16) * rRh,
                WindMps: emergentWindMps,
                PeakPrecipMmPerHour: PrecipRateMmPerHour.Zero,
                TempBiasC: TempDeltaC.DeltaC(Fraction.Of(-0.3) + Fraction.Of(0.9) * rPrecip),
                PhaseOffsetRad: phaseOffset),

            RockiesWeatherRegime.PartlyCloudy => new RegimeSlot(
                RockiesWeatherRegime.PartlyCloudy,
                CloudFrac: Fraction.Of(0.34) + Fraction.Of(0.26) * rCloud,
                RhFrac: Fraction.Of(0.50) + Fraction.Of(0.18) * rRh,
                WindMps: emergentWindMps,
                PeakPrecipMmPerHour: PrecipRateMmPerHour.MmPerHour(slotSeason == RockiesSeason.Autumn
                    ? Fraction.Of(0.25) * rPrecip
                    : Fraction.Of(0.45) * rPrecip),
                TempBiasC: TempDeltaC.DeltaC(Fraction.Of(-0.4) + Fraction.Of(0.8) * rPrecip),
                PhaseOffsetRad: phaseOffset),

            RockiesWeatherRegime.WinterSnowstorm => new RegimeSlot(
                RockiesWeatherRegime.WinterSnowstorm,
                CloudFrac: Fraction.Of(0.86) + Fraction.Of(0.12) * rCloud,
                RhFrac: Fraction.Of(0.84) + Fraction.Of(0.12) * rRh,
                WindMps: emergentWindMps,
                PeakPrecipMmPerHour: PrecipRateMmPerHour.MmPerHour(Fraction.Of(1.6) + Fraction.Of(3.4) * rPrecip),
                TempBiasC: TempDeltaC.DeltaC(Fraction.Of(-2.8) + Fraction.Of(1.2) * rCloud),
                PhaseOffsetRad: phaseOffset),

            _ => new RegimeSlot( // SpringUpslopeStorm
                RockiesWeatherRegime.SpringUpslopeStorm,
                CloudFrac: Fraction.Of(0.85) + Fraction.Of(0.13) * rCloud,
                RhFrac: Fraction.Of(0.85) + Fraction.Of(0.12) * rRh,
                WindMps: emergentWindMps,
                PeakPrecipMmPerHour: PrecipRateMmPerHour.MmPerHour(Fraction.Of(4.5) + Fraction.Of(7.5) * rPrecip),
                TempBiasC: TempDeltaC.DeltaC(Fraction.Of(-2.6) + Fraction.Of(1.0) * rCloud),
                PhaseOffsetRad: phaseOffset),
        };
    }

    private Fraction SampleSynopticPressureGradientFrac(Fraction absDays)
    {
        Fraction wave = Fraction.Of(0.45) * (TwoPi * absDays / Fraction.Of(2.7) + _priors.PressureGradPhase1Rad).Sin()
                      + Fraction.Of(0.35) * (TwoPi * absDays / Fraction.Of(6.1) + _priors.PressureGradPhase2Rad).Sin()
                      + Fraction.Of(0.20) * (TwoPi * absDays / Fraction.Of(13.4) + _priors.PressureGradPhase3Rad).Sin();
        return (HalfFrac + PressureGradientWaveGain * wave).Limit01();
    }

    private static RockiesWeatherRegime PickRegime(
        RockiesSeason season,
        RockiesWeatherRegime prev,
        Fraction r0)
    {
        return season switch
        {
            RockiesSeason.Winter => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < Fraction.Of(0.75) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < Fraction.Of(0.51) ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < Fraction.Of(0.93) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.WinterSnowstorm),
                RockiesWeatherRegime.WinterSnowstorm => r0 < Fraction.Of(0.55) ? RockiesWeatherRegime.WinterSnowstorm
                                                     : (r0 < Fraction.Of(0.88) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh),
                _ => r0 < HalfFrac ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh,
            },

            RockiesSeason.Spring => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < Fraction.Of(0.77) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < Fraction.Of(0.55) ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < Fraction.Of(0.955) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.SpringUpslopeStorm),
                RockiesWeatherRegime.SpringUpslopeStorm => r0 < Fraction.Of(0.65) ? RockiesWeatherRegime.SpringUpslopeStorm
                                                        : (r0 < Fraction.Of(0.90) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh),
                _ => r0 < Fraction.Of(0.55) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.ClearHigh,
            },

            RockiesSeason.Summer => prev switch
            {
                RockiesWeatherRegime.ClearHigh => r0 < Fraction.Of(0.74) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                _ => r0 < Fraction.Of(0.58) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
            },

            _ => prev switch // Autumn
            {
                RockiesWeatherRegime.ClearHigh => r0 < Fraction.Of(0.82) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
                RockiesWeatherRegime.PartlyCloudy => r0 < Fraction.Of(0.68) ? RockiesWeatherRegime.ClearHigh
                                                  : (r0 < Fraction.Of(0.985) ? RockiesWeatherRegime.PartlyCloudy : RockiesWeatherRegime.WinterSnowstorm),
                RockiesWeatherRegime.WinterSnowstorm => r0 < Fraction.Of(0.30) ? RockiesWeatherRegime.WinterSnowstorm : RockiesWeatherRegime.PartlyCloudy,
                _ => r0 < Fraction.Of(0.65) ? RockiesWeatherRegime.ClearHigh : RockiesWeatherRegime.PartlyCloudy,
            },
        };
    }

    private static Fraction ComputeSlotPrecipRateMmPerHour(RegimeSlot slot, Fraction inSlotSec)
    {
        if (slot.Regime == RockiesWeatherRegime.ClearHigh)
            return Fraction.Zero;

        Fraction u = (inSlotSec / SlotDurationSeconds.Seconds()).Limit01();
        Fraction phase = slot.PhaseOffsetRad.Radians();
        Fraction peak = slot.PeakPrecipMmPerHour.MmPerHour();

        if (slot.Regime == RockiesWeatherRegime.PartlyCloudy)
        {
            Fraction pulse = Fraction.Max(Fraction.Zero, (u * TwoPi + phase).Sin());
            return peak * pulse;
        }

        if (slot.Regime == RockiesWeatherRegime.WinterSnowstorm)
        {
            Fraction wave = Fraction.Of(0.65) + Fraction.Of(0.35) * (u * TwoPi + phase).Sin();
            Fraction rate = Fraction.Of(1.5) + (peak - Fraction.Of(1.5)) * wave;
            return rate.LimitTo(Fraction.Of(1.5), Fraction.Of(5.0));
        }

        Fraction envelope = (u * Fraction.Pi).Sin();
        Fraction squall = HalfFrac + HalfFrac * (u * Fraction.Of(Math.PI * 3.0) + phase).Sin();
        Fraction upslopeRate = Fraction.Of(2.0) + (peak - Fraction.Of(2.0)) * (Fraction.Of(0.65) * envelope + Fraction.Of(0.35) * squall);
        return upslopeRate.LimitTo(Fraction.Of(2.0), Fraction.Of(12.0));
    }

    private static Fraction ComputeDiurnalWave(Fraction hour)
    {
        Fraction h = WrapHourOfDay(hour);
        if (h >= Fraction.Of(5.0) && h <= Fraction.Of(15.0))
        {
            Fraction u = (h - Fraction.Of(5.0)) / Fraction.Of(10.0);
            return -(Fraction.Pi * u).Cos();
        }

        Fraction elapsed = h > Fraction.Of(15.0) ? h - Fraction.Of(15.0) : h + Fraction.Of(9.0);
        Fraction uCool = elapsed / Fraction.Of(14.0);
        return (Fraction.Pi * uCool).Cos();
    }
}
