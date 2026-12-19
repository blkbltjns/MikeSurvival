using System;
using System.Collections.Generic;
using System.Threading;

namespace MikeSurvival.Model;

public sealed partial class TerrainField
{
    private const int MaxActiveConvectiveCells = 32;

    private static readonly Fraction DefaultDayOfYear = Fraction.Of(121.0);
    private static readonly Fraction QuarterDayFrac = Fraction.Of(0.25);
    private static readonly Fraction NorthnessRegularizationSq = Fraction.Of(0.04);
    private static readonly Fraction LaplacianCenterWeight = Fraction.Of(4.0);
    private static readonly AreaM2 ValleyDrainageLowAreaM2 = AreaM2.SquareMeters(80_000.0);
    private static readonly AreaM2 ValleyDrainageHighAreaM2 = AreaM2.SquareMeters(2_500_000.0);
    private static readonly Fraction ValleyMoistureBonus = Fraction.Of(0.24);
    private static readonly Fraction AspectMoistureWeight = Fraction.Of(0.11);
    private static readonly Fraction SlopeDrainageLowFrac = Fraction.Of(0.12);
    private static readonly Fraction SlopeDrainageHighFrac = Fraction.Of(0.55);
    private static readonly Fraction SlopeDrainagePenalty = Fraction.Of(0.18);
    private static readonly Fraction MoistureNoiseAmplitude = Fraction.Of(0.14);
    private static readonly Fraction BaseEquilibriumSatFrac = Fraction.Of(0.46);
    private static readonly Fraction MinEquilibriumSatFrac = Fraction.Of(0.20);
    private static readonly Fraction MaxEquilibriumSatFrac = Fraction.Of(0.92);
    private static readonly Fraction OpenSkyBaselineFrac = Fraction.Of(0.96);
    private static readonly Fraction NorthSlopeSkyBlockMaxFrac = Fraction.Of(0.08);
    private static readonly Fraction SkyBlockSlopeCeilingFrac = Fraction.Of(0.60);
    private static readonly Fraction MinSiteHorizonSkyOpenFrac = Fraction.Of(0.65);

    /// <summary>
    /// Attaches a shared <see cref="RockiesWeatherModel"/> to this terrain field so
    /// <see cref="Ecohydrology"/> and <see cref="DynamicWater"/> evaluate identical calendar forcing from one weather clock.
    /// </summary>
    public void AttachWeather(RockiesWeatherModel weather)
    {
        if (weather is null)
            throw new ArgumentNullException(nameof(weather));

        lock (_couplingLock)
        {
            RockiesWeatherModel? prevWeather = Volatile.Read(ref _attachedWeather);
            bool changed = !ReferenceEquals(prevWeather, weather)
                || _weatherResetRevision != weather.ResetRevision;
            Volatile.Write(ref _attachedWeather, weather);
            if (changed)
            {
                _windClimate.EnsureFresh(GetOrCreateBaselineAutoWeatherLocked(weather));
                if (Volatile.Read(ref _ecohydrology) is { } eco)
                {
                    (WorldTimeSeconds waterYearStart, EcoMetTickSampler metSampler, EcoConvectiveLightningProvider convectiveProvider) =
                        CreateEcoWeatherAnchor(weather);
                    eco.ReanchorWeather(waterYearStart, metSampler, convectiveProvider);
                }
                _weatherResetRevision = weather.ResetRevision;
            }
        }
    }

    /// <summary>True when the L3 (54 m) ecohydrology cell (<paramref name="subX"/>, <paramref name="subZ"/>) has been spun up.</summary>
    public bool HasEcohydrologyCell(int subX, int subZ)
        => Volatile.Read(ref _ecohydrology) is { } eco && eco.HasCell(subX, subZ);

    /// <summary>Returns the clean read-only L3 (54 m) cell feature and ecohydrology coupling view.</summary>
    public EcoCellFeaturesView GetCellFeatures(int subX, int subZ, bool materializeIfCompacted = true)
        => Ecohydrology.GetCellFeatures(subX, subZ, materializeIfCompacted);

    /// <summary>
    /// Fast O(1) far-ring canopy summary for distant unvisited L3 (54 m) cells (0.5–3.8 km billboard rings).
    /// Returns the exact live/compacted cell summary when the cell already exists in <see cref="Ecohydrology"/>;
    /// otherwise evaluates equilibrium Peet (1981) guild LAI and seasonal phenology/curing from a single
    /// center-point site stencil without triggering 300-yr spin-up, Stage B solves, or persistent allocations.
    /// </summary>
    public EcoCompactedCellSummary SampleFarCanopySummary(int subX, int subZ)
        => _farCanopy.SampleSummary(subX, subZ, useHorizonElevation: false);

    public EcoCompactedCellSummary SampleFarCanopySummary(int subX, int subZ, bool useHorizonElevation)
        => _farCanopy.SampleSummary(subX, subZ, useHorizonElevation);

    internal Fraction ComputeDayOfYearForAttachedWeather()
    {
        RockiesWeatherModel? weather = Volatile.Read(ref _attachedWeather);
        if (weather is null)
            return DefaultDayOfYear;

        WeatherClockState clock = weather.ReadClockState();
        long dayFloor = clock.DayOfYear.FloorToLong() - 1L;
        return Fraction.Of(((dayFloor % 365L) + 365L) % 365L + 1L);
    }

    /// <summary>Persists a player tree felling stamp on L3 (54 m) sub-cell (<paramref name="subX"/>, <paramref name="subZ"/>).</summary>
    public bool ApplyPlayerTreeFelling(int subX, int subZ, PlayerFellingStamp stamp)
        => Ecohydrology.ApplyPlayerFelling(subX, subZ, stamp);

    /// <summary>Persists a player tree felling stamp at world coordinates (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public bool ApplyPlayerTreeFelling(
        Meter xMeters,
        Meter zMeters,
        ulong treeStableId,
        WorldTimeSeconds worldTime,
        AngleRad fallYawRad)
    {
        int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters);
        int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters);
        return Ecohydrology.ApplyPlayerFelling(subX, subZ, new PlayerFellingStamp(worldTime, treeStableId, fallYawRad));
    }

    /// <summary>Persists a player stick pickup stamp at world coordinates (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public bool ApplyPlayerStickPickup(
        Meter xMeters,
        Meter zMeters,
        ulong stickStableId,
        WorldTimeSeconds worldTime)
    {
        int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters);
        int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters);
        return Ecohydrology.ApplyPlayerStickPickup(subX, subZ, new PlayerStickPickupStamp(worldTime, stickStableId));
    }

    /// <summary>
    /// Deterministically polls canonical 10-second live thunderstorm cloud-to-ground lightning slots in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// L3 (54 m) sub-cell <c>(centerSubX, centerSubZ)</c>.
    /// </summary>
    public int PollLiveThunderstormStrikes(
        int centerSubX,
        int centerSubZ,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate,
        List<EcoLightningStrikeEvent> eventsOut)
        => Ecohydrology.PollLiveThunderstormStrikes(
            centerSubX, centerSubZ, cellRadius, windowStart, windowEnd,
            weatherRegime, airTempC, precipRate, eventsOut);

    private int PollLiveThunderstormStrikes(
        Meter centerXMeters,
        Meter centerZMeters,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate,
        List<EcoLightningStrikeEvent> eventsOut)
    {
        int centerSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerXMeters);
        int centerSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerZMeters);
        return Ecohydrology.PollLiveThunderstormStrikes(
            centerSubX, centerSubZ, cellRadius, windowStart, windowEnd,
            weatherRegime, airTempC, precipRate, eventsOut);
    }

    /// <summary>
    /// Deterministically polls live thunderstorm cloud-to-ground lightning slots in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// world coordinates <c>(centerXMeters, centerZMeters)</c> using the attached <see cref="Weather"/> state.
    /// </summary>
    public int PollLiveThunderstormStrikes(
        Meter centerXMeters,
        Meter centerZMeters,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        List<EcoLightningStrikeEvent> eventsOut)
    {
        RockiesWeatherModel weather = Weather;
        RockiesWeatherOverride activeOverride = weather.Override;
        if (activeOverride is RockiesWeatherOverride.Auto or RockiesWeatherOverride.SummerMonsoonStorm)
        {
            int centerSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerXMeters);
            int centerSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerZMeters);
            return Ecohydrology.PollLiveThunderstormStrikes(
                centerSubX, centerSubZ, cellRadius, windowStart, windowEnd, eventsOut);
        }

        Meter elevAsl = Geology.SampleEffectiveAslMeters(SampleMacroElevationMeters(centerXMeters, centerZMeters));
        RockiesWeatherSample sample = weather.SampleAt(centerXMeters, centerZMeters, elevAsl, windowEnd);
        return PollLiveThunderstormStrikes(
            centerXMeters, centerZMeters, cellRadius, windowStart, windowEnd,
            weather.CurrentRegime, sample.AirTempC, sample.PrecipRateMmPerHour, eventsOut);
    }

    /// <summary>
    /// Deterministic storm-horizon distant cloud-to-ground lightning strikes (540–2,200 m) driven by
    /// convective flash density over 256 m outer storm sectors without materializing distant eco cells.
    /// </summary>
    public int PollDistantHorizonThunderstormStrikes(
        Meter centerXMeters,
        Meter centerZMeters,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        List<EcoLightningStrikeEvent> eventsOut,
        int maxEvents = 2)
        => ConvectiveLightningSampler.PollDistantHorizonStrikes(
            this, centerXMeters, centerZMeters, windowStart, windowEnd, eventsOut, maxEvents);

    /// <summary>
    /// Triggers a deterministic convective cloud-to-ground lightning strike near
    /// (<paramref name="targetXMeters"/>, <paramref name="targetZMeters"/>) via <see cref="Ecohydrology"/>.
    /// </summary>
    public EcoLightningStrikeEvent TriggerLightningStrikeNear(
        Meter targetXMeters,
        Meter targetZMeters,
        WorldTimeSeconds worldTime,
        Meter preferredRadiusMeters,
        Meter minPreferredHeightMeters,
        CurrentKiloAmps? peakCurrentOverrideKiloAmps = null)
        => Ecohydrology.TriggerLightningStrikeNear(
            targetXMeters, targetZMeters, worldTime,
            preferredRadiusMeters, minPreferredHeightMeters,
            peakCurrentOverrideKiloAmps);

    /// <summary>
    /// First-class queryable soil saturation fraction [0, 1] at world coordinates (<paramref name="xMeters"/>, <paramref name="zMeters"/>),
    /// reading live 2 m <see cref="Unified2mHydrology"/> when attached and covered, then
    /// <see cref="Ecohydrology"/> or deterministic terrain equilibrium saturation when uninitialized.
    /// </summary>
    public Fraction SampleSoilSaturationFrac(Meter xMeters, Meter zMeters)
    {
        IUnified2mHydrologySource? unified = Unified2mHydrology;
        if (unified is not null
            && unified.TrySampleAt(xMeters, zMeters, out _, out Fraction sat2m, out _, out _, out _, out _))
        {
            return sat2m.Limit01();
        }

        int subX = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters);
        int subZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters);

        EcohydrologyField? eco = Volatile.Read(ref _ecohydrology);
        if (eco is not null && eco.TryGetCellSoilSaturationFrac(subX, subZ, out Fraction soilSatFrac))
            return soilSatFrac;

        return SampleEcoSiteCondition(xMeters, zMeters).EquilSoilSaturationFrac;
    }

    /// <summary>
    /// Re-entrancy-safe authoritative soil saturation fraction [0, 1] at (<paramref name="xMeters"/>, <paramref name="zMeters"/>)
    /// intended for direct binding into <see cref="EcohydrologyField"/> per-tree/per-log/per-stick moisture queries:
    /// prefers 2 m <see cref="Unified2mHydrology"/>, then equilibrium site moisture
    /// without recursing back into <see cref="Ecohydrology"/>.
    /// </summary>
    public Fraction SampleAuthoritative2mSoilSaturationFrac(Meter xMeters, Meter zMeters)
    {
        IUnified2mHydrologySource? unified = Unified2mHydrology;
        if (unified is not null
            && unified.TrySampleAt(xMeters, zMeters, out _, out Fraction sat2m, out _, out _, out _, out _))
        {
            return sat2m.Limit01();
        }

        return SampleEcoSiteCondition(xMeters, zMeters).EquilSoilSaturationFrac;
    }

    /// <summary>
    /// Samples the static physical site condition (ASL elevation, slope, signed aspect,
    /// regolith depth, equilibrium soil saturation, wind exposure, and standing-water mask)
    /// for <see cref="EcohydrologyField"/> without invoking fine 2 m erosion tiles on dry slopes.
    /// </summary>
    public EcoSiteCondition SampleEcoSiteCondition(Meter xMeters, Meter zMeters)
        => SampleEcoSiteConditionsCore(
            xMeters, zMeters,
            useHorizonElevation: false,
            includeUnified2mHydroperiod: true,
            includeWindDirection: true,
            out _);

    internal EcoSiteCondition SampleEcoSiteConditionsCore(
        Meter xMeters,
        Meter zMeters,
        bool useHorizonElevation,
        bool includeUnified2mHydroperiod,
        bool includeWindDirection,
        out Fraction rockFade)
    {
        Meter centerElev = useHorizonElevation
            ? SampleHorizonElevationMeters(xMeters, zMeters)
            : SampleRawHeight(xMeters, zMeters);
        Meter elevationAslMeters = Geology.SampleEffectiveAslMeters(centerElev);

        Meter stepMeters = GradientCoarseStepMeters;
        Meter twoStepMeters = stepMeters * TwoFrac;
        Meter elevXPlus = useHorizonElevation
            ? SampleHorizonElevationMeters(xMeters + stepMeters, zMeters)
            : SampleRawHeight(xMeters + stepMeters, zMeters);
        Meter elevXMinus = useHorizonElevation
            ? SampleHorizonElevationMeters(xMeters - stepMeters, zMeters)
            : SampleRawHeight(xMeters - stepMeters, zMeters);
        Meter elevZPlus = useHorizonElevation
            ? SampleHorizonElevationMeters(xMeters, zMeters + stepMeters)
            : SampleRawHeight(xMeters, zMeters + stepMeters);
        Meter elevZMinus = useHorizonElevation
            ? SampleHorizonElevationMeters(xMeters, zMeters - stepMeters)
            : SampleRawHeight(xMeters, zMeters - stepMeters);

        Fraction dhdx = (elevXPlus - elevXMinus) / twoStepMeters;
        Fraction dhdz = (elevZPlus - elevZMinus) / twoStepMeters;
        Fraction slopeSq = dhdx * dhdx + dhdz * dhdz;
        Fraction slope = slopeSq.Sqrt();
        AngleRad slopeRad = AngleRad.Atan2(slope, Fraction.One);
        Fraction aspectNorthCos = slope > MinSlopeForAspect
            ? (dhdz / slope).LimitTo(-Fraction.One, Fraction.One)
            : Fraction.Zero;
        Fraction aspectEastSin = slope > MinSlopeForAspect
            ? (-dhdx / slope).LimitTo(-Fraction.One, Fraction.One)
            : Fraction.Zero;
        CurvaturePerMeter laplacianPerMeter = CurvaturePerMeter.PerMeter(
            ((elevXPlus + elevXMinus + elevZPlus + elevZMinus - centerElev * LaplacianCenterWeight) / stepMeters)
            / stepMeters.Meters());
        Fraction northness = dhdz / (slopeSq + NorthnessRegularizationSq).Sqrt();

        RockiesGeologySample geologySample = Geology.SampleAtPrecomputedSurface(
            xMeters, zMeters, centerElev, slope, laplacianPerMeter, northness);
        Meter regolithDepthMeters = geologySample.RegolithDepthMeters;
        rockFade = ComputeHillslopeRockFade(slope);
        if (rockFade > Fraction.Zero)
            regolithDepthMeters = Meter.Meters(ModelMath.Lerp(
                regolithDepthMeters.Meters(), RockPocketRegolithMeters.Meters(), rockFade));

        UnifiedCell2mClimateSummary hydroperiod = default;
        bool hasHydroperiod = includeUnified2mHydroperiod
            && TrySampleUnified2mClimateSummary(xMeters, zMeters, out hydroperiod);
        bool isFluvialChannel = hasHydroperiod
            && EcohydrologySpinupEngine.ExcludesTerrestrialStems(in hydroperiod);

        Fraction equilibriumSatFrac;
        if (hasHydroperiod && hydroperiod.HasObservation)
        {
            equilibriumSatFrac = hydroperiod.MeanGrowingSeasonSoilSatFrac;
        }
        else
        {
            AreaM2 drainageArea = useHorizonElevation
                ? VoronoiTerrain.SampleKnownHorizonDrainageAreaM2(xMeters, zMeters)
                : VoronoiTerrain.SampleDrainageAreaM2(xMeters, zMeters);
            Fraction valleyMoisture = ModelMath.SmoothStep(
                ValleyDrainageLowAreaM2.SquareMeters(),
                ValleyDrainageHighAreaM2.SquareMeters(),
                drainageArea.SquareMeters()) * ValleyMoistureBonus;
            Fraction aspectMoisture = AspectMoistureWeight * aspectNorthCos;
            Fraction slopeDrainage = SlopeDrainagePenalty * ModelMath.SmoothStep(SlopeDrainageLowFrac, SlopeDrainageHighFrac, slope);
            Fraction moistureNoise = (Fbm2(
                xMeters.Meters() * MoistureNoiseFreqPerMeter,
                zMeters.Meters() * MoistureNoiseFreqPerMeter,
                _seedMoisture) - HalfFrac) * MoistureNoiseAmplitude;
            equilibriumSatFrac = (BaseEquilibriumSatFrac + aspectMoisture + valleyMoisture + moistureNoise - slopeDrainage)
                .LimitTo(MinEquilibriumSatFrac, MaxEquilibriumSatFrac);
        }

        (SpeedMps meanWindMps, SpeedMps gustWindMps) = ComputeElevationWindExposure(elevationAslMeters);
        Fraction horizonSkyOpenFrac = (OpenSkyBaselineFrac
            - NorthSlopeSkyBlockMaxFrac
            * ModelMath.SmoothStep(Fraction.Zero, SkyBlockSlopeCeilingFrac, slope)
            * Fraction.Max(Fraction.Zero, aspectNorthCos))
            .LimitTo(MinSiteHorizonSkyOpenFrac, Fraction.One);

        return new EcoSiteCondition(
            elevationMeters: elevationAslMeters,
            slopeRad: slopeRad,
            aspectNorthCos: aspectNorthCos,
            horizonSkyOpenFrac: horizonSkyOpenFrac,
            regolithDepthMeters: regolithDepthMeters,
            equilSoilSaturationFrac: equilibriumSatFrac,
            meanWindSpeedMps: meanWindMps,
            gustWindSpeedMps: gustWindMps,
            prevailingWindYawRad: includeWindDirection ? _windClimate.At(xMeters, zMeters).PrevailingYawRad : default,
            isFluvialChannel: isFluvialChannel,
            worldXMeters: xMeters,
            worldZMeters: zMeters,
            aspectEastSin: aspectEastSin,
            hasWorldCoords: true);
    }

    private bool IsEcoStemSiteClear(Meter xMeters, Meter zMeters, Meter clearanceRadiusMeters)
    {
        // 1. Pure static raw-surface gradients (zero DynamicWater bed edits or Stage B solves).
        (Fraction dhdx, Fraction dhdz) = SampleRawGradient(xMeters, zMeters, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * PercentScale;

        // Bedrock is exposed only where hillslope soil retention fails (no altitude wall).
        if (ComputeHillslopeRockFade(slope) >= BedrockExposureFadeThreshold)
            return false;

        if (IsTrailAt(xMeters, zMeters))
            return false;

        if (slopePct >= FracturedFaceCoarseSlopePct)
        {
            (Fraction fineDhDx, Fraction fineDhDz) = SampleRawGradient(xMeters, zMeters, GradientFineStepMeters);
            Fraction localSlopePct = (fineDhDx * fineDhDx + fineDhDz * fineDhDz).Sqrt() * PercentScale;
            if (localSlopePct >= FracturedFaceLocalSlopePct)
                return false;
        }

        // Read only committed pages during ecological generation. Sample the trunk
        // perimeter directly so a dry bar inside a meander remains available.
        bool IsProbeClear(Meter px, Meter pz)
            => !TrySampleUnified2mClimateSummary(px, pz, out UnifiedCell2mClimateSummary history)
               || !EcohydrologySpinupEngine.ExcludesTerrestrialStems(in history);

        Meter radius = clearanceRadiusMeters;
        Meter diagOffset = radius * DiagonalRootOffset;
        return IsProbeClear(xMeters, zMeters) && (radius <= Meter.Zero
            || (IsProbeClear(xMeters - radius, zMeters)
                && IsProbeClear(xMeters + radius, zMeters)
                && IsProbeClear(xMeters, zMeters - radius)
                && IsProbeClear(xMeters, zMeters + radius)
                && IsProbeClear(xMeters - diagOffset, zMeters - diagOffset)
                && IsProbeClear(xMeters + diagOffset, zMeters - diagOffset)
                && IsProbeClear(xMeters - diagOffset, zMeters + diagOffset)
                && IsProbeClear(xMeters + diagOffset, zMeters + diagOffset)));
    }

    private RockiesWeatherModel GetOrCreateBaselineAutoWeather()
    {
        lock (_couplingLock)
        {
            RockiesWeatherModel weather = Volatile.Read(ref _attachedWeather) ?? CreateDefaultWeatherLocked();
            return GetOrCreateBaselineAutoWeatherLocked(weather);
        }
    }

    private RockiesWeatherModel GetOrCreateBaselineAutoWeatherLocked(RockiesWeatherModel weather)
    {
        if (!ReferenceEquals(weather, _baselineAutoSourceWeather)
            || weather.ResetRevision != _baselineAutoResetRevision
            || _baselineAutoWeather is null)
        {
            _baselineAutoSourceWeather = weather;
            _baselineAutoWeather = weather.CreateAutoBaselineClone(skipSnowpackLut: true);
            _baselineAutoResetRevision = weather.ResetRevision;
            _windClimate.EnsureFresh(_baselineAutoWeather);
        }
        return _baselineAutoWeather;
    }

    private (WorldTimeSeconds WaterYearStart, EcoMetTickSampler MetSampler, EcoConvectiveLightningProvider ConvectiveProvider) CreateEcoWeatherAnchor(
        RockiesWeatherModel weather)
    {
        long waterYearStartOffsetDays = RockiesWeatherModel.ComputeWaterYearStartOffsetDays(
            WatershedWeatherSamplers.ComputeImmutableStartDayOfYear(weather));
        WorldTimeSeconds waterYearStart = WorldTimeSeconds.FromDays(Fraction.Of(waterYearStartOffsetDays));
        RockiesWeatherModel baselineAutoWeather = GetOrCreateBaselineAutoWeatherLocked(weather);
        Fraction onePointFive = Fraction.Of(1.5);
        Fraction twoPointFive = Fraction.Of(2.5);
        Fraction threePointFive = Fraction.Of(3.5);

        EcoMetTickSampler sampler = (ulong _, WorldTimeSeconds worldTime, WorldSeconds durationSeconds, in EcoSiteCondition site, bool _) =>
        {
            RockiesWeatherModel activeWeather = worldTime < WorldTimeSeconds.Zero ? baselineAutoWeather : weather;
            Fraction startTotalDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(activeWeather);
            Fraction totalDays = startTotalDays + worldTime.Days();
            long dayFloor = totalDays.FloorToLong();
            int dayOfYear = (int)(((dayFloor % 365L) + 365L) % 365L) + 1;

            Fraction sinSlope = site.SlopeRad.Sin();
            Fraction normalX = site.AspectEastSin * sinSlope;
            Fraction normalY = site.SlopeRad.Cos();
            Fraction normalZ = -site.AspectNorthCos * sinSlope;

            if (durationSeconds >= SecondsPerDay)
            {
                WorldSeconds qDt = durationSeconds * QuarterDayFrac;
                RockiesWeatherSample s0 = activeWeather.SampleAt(
                    site.WorldXMeters, site.WorldZMeters, site.ElevationMeters,
                    worldTime + qDt * HalfFrac, normalX, normalY, normalZ);
                RockiesWeatherSample s1 = activeWeather.SampleAt(
                    site.WorldXMeters, site.WorldZMeters, site.ElevationMeters,
                    worldTime + qDt * onePointFive, normalX, normalY, normalZ);
                RockiesWeatherSample s2 = activeWeather.SampleAt(
                    site.WorldXMeters, site.WorldZMeters, site.ElevationMeters,
                    worldTime + qDt * twoPointFive, normalX, normalY, normalZ);
                RockiesWeatherSample s3 = activeWeather.SampleAt(
                    site.WorldXMeters, site.WorldZMeters, site.ElevationMeters,
                    worldTime + qDt * threePointFive, normalX, normalY, normalZ);

                WatershedWeatherForcing f0 = WatershedWeatherForcing.FromRockiesSample(in s0);
                WatershedWeatherForcing f1 = WatershedWeatherForcing.FromRockiesSample(in s1);
                WatershedWeatherForcing f2 = WatershedWeatherForcing.FromRockiesSample(in s2);
                WatershedWeatherForcing f3 = WatershedWeatherForcing.FromRockiesSample(in s3);
                WatershedWeatherForcing forcing = WatershedWeatherForcing.AverageFourQuarters(in f0, in f1, in f2, in f3);
                return EcohydrologyField.BuildDailyEcoMetTickFromForcing(in site, in forcing, dayOfYear, durationSeconds);
            }

            RockiesWeatherSample sample = activeWeather.SampleAt(
                site.WorldXMeters,
                site.WorldZMeters,
                site.ElevationMeters,
                worldTime + durationSeconds * HalfFrac,
                normalX,
                normalY,
                normalZ);
            WorldTimeSeconds dawnTime = WorldTimeSeconds.FromDays(Fraction.Of(dayFloor) + QuarterDayFrac - startTotalDays);
            RockiesWeatherSample dawnSample = activeWeather.SampleAt(
                site.WorldXMeters,
                site.WorldZMeters,
                site.ElevationMeters,
                dawnTime,
                normalX,
                normalY,
                normalZ);
            TempC dailyMinTempC = TempC.Min(sample.AirTempC, dawnSample.AirTempC);
            return EcoMetTick.FromWeatherSample(in sample, dayOfYear, dailyMinTempC, site.ElevationMeters, durationSeconds);
        };

        EcoConvectiveLightningProvider convectiveProvider = (
            Meter worldXMeters,
            Meter worldZMeters,
            WorldTimeSeconds worldTime,
            out FlashDensityPerKm2PerHour flashDensityPerKm2PerHour,
            out Fraction positiveCgFrac) =>
        {
            RockiesWeatherModel activeWeather = worldTime < WorldTimeSeconds.Zero ? baselineAutoWeather : weather;
            Span<ConvectiveCloudCellInfo> cells = stackalloc ConvectiveCloudCellInfo[MaxActiveConvectiveCells];
            int count = activeWeather.FillActiveConvectiveCells(worldXMeters, worldZMeters, worldTime, cells);
            if (count == 0)
            {
                flashDensityPerKm2PerHour = FlashDensityPerKm2PerHour.Zero;
                positiveCgFrac = Fraction.Zero;
                return false;
            }
            RockiesWeatherModel.EvaluateConvectiveFlashDensity(
                cells.Slice(0, count), worldXMeters, worldZMeters,
                out flashDensityPerKm2PerHour, out positiveCgFrac);
            return flashDensityPerKm2PerHour > FlashDensityPerKm2PerHour.Zero;
        };

        return (waterYearStart, sampler, convectiveProvider);
    }
}
