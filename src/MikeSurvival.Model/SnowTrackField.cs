using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Single persisted snow footprint or posthole crater stamped by a survivor's boot.
/// <see cref="YawRadians"/> uses the terrain/Godot heading convention where forward on the XZ plane
/// is <c>(-sin(yaw), -cos(yaw))</c> and right is <c>(cos(yaw), -sin(yaw))</c>.
/// </summary>
public readonly struct SnowTrackStamp
{
    public Meter XMeters { get; }
    public Meter ZMeters { get; }
    public AngleRad YawRadians { get; }
    public bool IsRightFoot { get; }
    public Meter LengthMeters { get; }
    public Meter WidthMeters { get; }
    public Meter DepthMeters { get; }
    public Meter InitialDepthMeters { get; }
    public Meter WallRimHeightMeters { get; }
    public Fraction EdgeSharpnessFrac { get; }
    public Fraction PostholeIntensityFrac { get; }
    public DensityKgPerM3 SnowDensityKgPerM3 { get; }
    public WorldSeconds StampedAtWorldSeconds { get; }

    public SnowTrackStamp(
        Meter xMeters,
        Meter zMeters,
        AngleRad yawRadians,
        bool isRightFoot,
        Meter lengthMeters,
        Meter widthMeters,
        Meter depthMeters,
        Meter initialDepthMeters,
        Meter wallRimHeightMeters,
        Fraction edgeSharpnessFrac,
        Fraction postholeIntensityFrac,
        DensityKgPerM3 snowDensityKgPerM3,
        WorldSeconds stampedAtWorldSeconds)
    {
        XMeters = xMeters;
        ZMeters = zMeters;
        YawRadians = yawRadians;
        IsRightFoot = isRightFoot;
        LengthMeters = lengthMeters;
        WidthMeters = widthMeters;
        DepthMeters = depthMeters;
        InitialDepthMeters = initialDepthMeters;
        WallRimHeightMeters = wallRimHeightMeters;
        EdgeSharpnessFrac = edgeSharpnessFrac;
        PostholeIntensityFrac = postholeIntensityFrac;
        SnowDensityKgPerM3 = snowDensityKgPerM3;
        StampedAtWorldSeconds = stampedAtWorldSeconds;
    }
}

/// <summary>
/// Spatially indexed field of dynamic 3D snow footprints and postholes whose geometry evolves from
/// four physical processes rather than decay timers:
/// - Fresh snowfall infill and canopy interception (Hedstrom &amp; Pomeroy 1998)
/// - Wind-driven blowing-snow cavity trapping above the shared Li &amp; Pomeroy (1997) saltation threshold
///   (Pomeroy &amp; Gray 1990; Tabler 2003)
/// - Thermal and radiative snowmelt ablation with enhanced exposed-rim melt (Hock 2003; Colbeck 1982)
/// - Kelvin-curvature vapor-diffusion corner rounding scaled by ice saturation vapor pressure
///   (Colbeck 1982; Kaempfer &amp; Plapp 2009)
/// </summary>
public sealed class SnowTrackField
{
    public const int MaxTrackCount = 4096;

    private static readonly Meter BucketSizeMeters = Meter.Create(16.0); // [D] spatial hash cell size
    private static readonly Meter MinSnowDepthForTrackMeters = Meter.Create(0.02); // [D]
    private static readonly Meter MinBootSinkageForTrackMeters = Meter.Create(0.005); // [D]
    private static readonly Meter CoalesceRadiusMeters = Meter.Create(0.10); // [D]
    private static readonly Meter PruneDepthMeters = Meter.Create(0.003); // [D]
    private static readonly Meter PruneRimHeightMeters = Meter.Create(0.002); // [D]
    private static readonly Meter PackedTrailReliefRadiusMeters = Meter.Create(0.46); // [D] broken-trough relief search radius (exceeds sqrt(0.39^2 + 0.11^2) = 0.405 m)
    private static readonly Meter PackedTrailReliefInnerRadiusMeters = Meter.Create(0.14); // [D] flat full-relief core inside boot trough
    private static readonly Meter PackedTrailMinDepthMeters = Meter.Create(0.08); // [D] minimum broken-track depth
    private static readonly Meter PackedTrailFullDepthMeters = Meter.Create(0.25); // [D] full broken-trail depth
    private static readonly Fraction MaxPackedTrailReliefFrac = Fraction.Of(0.72); // [D] ATP 3-90.97 broken-trail effort reduction ceiling

    // Footprint and posthole geometry anchored to Mellor (1975), Abele (1990), and Richmond et al. (2015) [D].
    private static readonly Meter MaxTrackDepthMeters = Meter.Create(1.10); // [D] up to 3.6 ft deep vertical posthole shaft
    private static readonly Meter PostholeOnsetSinkageMeters = Meter.Create(0.14); // [D]
    private static readonly Meter PostholeFullSinkageMeters = Meter.Create(0.45); // [D]
    private static readonly Meter BaseBootLengthMeters = Meter.Create(0.29); // [D]
    private static readonly Meter PostholeLengthGainMeters = Meter.Create(0.14); // [D]
    private static readonly Meter BaseBootWidthMeters = Meter.Create(0.12); // [D]
    private static readonly Meter PostholeWidthGainMeters = Meter.Create(0.16); // [D]
    private static readonly Fraction RimHeightSinkageScaleFrac = Fraction.Of(0.18); // [D] volume-conserving displaced snow lip
    private static readonly Meter MinRimHeightMeters = Meter.Create(0.004); // [D]
    private static readonly Meter MaxRimHeightMeters = Meter.Create(0.16); // [D] broken-crust posthole collar ceiling
    private static readonly DensityKgPerM3 MinStampDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(50.0));
    private static readonly DensityKgPerM3 MaxStampDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(650.0));
    private static readonly DensityKgPerM3 WaterDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));

    // Hedstrom & Pomeroy (1998) fresh snow density rho_new(T) = clamp(67.9 + 51.3 exp(T / 2.6), 50, 250) kg/m^3.
    private static readonly DensityKgPerM3 FreshDensityBaseKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(67.9));
    private static readonly DensityKgPerM3 FreshDensityGainKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(51.3));
    private static readonly Fraction FreshDensityScaleTempC = Fraction.Of(2.6);
    private static readonly DensityKgPerM3 FreshDensityMinKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(50.0));
    private static readonly DensityKgPerM3 FreshDensityMaxKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(250.0));
    private static readonly Fraction SnowfallCavityCatchFactor = Fraction.Of(1.15); // [D] depression catches slightly more snowfall than flat ground
    private static readonly Fraction SnowfallRimBurialFactor = Fraction.Of(0.85); // [D]
    private static readonly Meter SnowfallSharpnessScaleMeters = Meter.Create(0.035); // [D]

    // Blowing-snow drift infill (Li & Pomeroy 1997; Pomeroy & Gray 1990; Tabler 2003).
    // Calibrated [D] so an exposed 18 m/s blizzard fills a 15 cm footprint in ~15-25 min; zero below U_t.
    private static readonly SpeedMps DriftCavityTrapMps = SpeedMps.Mps(Fraction.Of(1.0e-5)); // [D]
    private static readonly SpeedMps DriftExcessRefMps = SpeedMps.Mps(Fraction.Of(5.0)); // [D]
    private static readonly Fraction DriftRimScourFactor = Fraction.Of(1.15); // [D]
    private static readonly Meter DriftSharpnessScaleMeters = Meter.Create(0.025); // [D]
    private static readonly Meter MinDriftSupplySnowDepthMeters = Meter.Create(0.02); // [D]

    // Hock (1999, 2003) melt ablation and Colbeck (1982) exposed-rim enhancement.
    private static readonly Fraction HockDegreeDayMmPerDayC = Fraction.Of(4.5);
    private static readonly Fraction HockRadiationCoeffMmPerDayCWPerM2 = Fraction.Of(0.008);
    private static readonly Fraction CanopySolarTransmittanceFrac = Fraction.Of(0.24); // Musselman et al. (2008) [D]
    private static readonly Fraction MeltRimEnhancementFactor = Fraction.Of(1.6); // [D] high-curvature rim ablates faster than flat snow
    private static readonly Fraction MeltCavityFactor = Fraction.Of(0.75); // [D]
    private static readonly Meter MeltSharpnessScaleMeters = Meter.Create(0.015); // [D]

    // Kelvin-curvature vapor-diffusion rounding (Colbeck 1982; Kaempfer & Plapp 2009) [D].
    // tau0 = 18 h at 0 C; scales inversely with ice saturation vapor pressure ratio (~67 h at -15 C).
    private static readonly Second KelvinBaseTauSeconds = Second.Create(18.0 * 3600.0); // [D]
    private static readonly Fraction KelvinRimSlumpWeightFrac = Fraction.Of(0.20); // [D]

    // Hedstrom & Pomeroy (1998) conifer interception exponent C_I = 1 - exp(-0.42 * LAI_winter).
    private static readonly Fraction ConiferInterceptionExtinctionCoeff = Fraction.Of(0.42);
    private static readonly Fraction LivingConiferWinterLai = Fraction.Of(3.2); // [D]

    private static readonly Meter MinEffectiveSnowDepthMeters = Meter.Create(0.005); // [D]
    private static readonly Meter UninitializedBaseDepthSentinel = Meter.Create(-1.0);
    private static readonly Meter RevisionDepthThresholdMeters = Meter.Create(5e-4);
    private static readonly Meter RevisionRimThresholdMeters = Meter.Create(5e-4);
    private static readonly Fraction RevisionSharpnessThresholdFrac = Fraction.Of(2e-3);

    private readonly object _sync = new();
    private readonly List<SnowTrackStamp> _tracks = new(256);
    private readonly List<Meter> _stampSnowDepthMeters = new(256);
    private readonly List<Meter> _stampBaseSnowDepthMeters = new(256);
    private readonly Dictionary<long, List<int>> _buckets = new();
    private Meter _accumDepthDeltaMeters = Meter.Zero;
    private Meter _accumRimDeltaMeters = Meter.Zero;
    private Fraction _accumSharpnessDeltaFrac = Fraction.Zero;
    private int _revision;

    public int Revision
    {
        get
        {
            lock (_sync)
                return _revision;
        }
    }

    public int ActiveTrackCount
    {
        get
        {
            lock (_sync)
                return _tracks.Count;
        }
    }

    /// <summary>Clears all active snow tracks and bumps <see cref="Revision"/> if any were present.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            if (_tracks.Count == 0)
                return;
            _tracks.Clear();
            _stampSnowDepthMeters.Clear();
            _stampBaseSnowDepthMeters.Clear();
            _buckets.Clear();
            _accumDepthDeltaMeters = Meter.Zero;
            _accumRimDeltaMeters = Meter.Zero;
            _accumSharpnessDeltaFrac = Fraction.Zero;
            _revision++;
        }
    }

    /// <summary>
    /// Zero-allocation spatial query returning the broken-trail snow relief fraction in [0, 0.72] [D]
    /// at (<paramref name="xMeters"/>, <paramref name="zMeters"/>) from existing stamped tracks within 0.46 m
    /// whose depth is at least 0.08 m (U.S. Army ATP 3-90.97 broken-trail vs. unbroken snow resistance).
    /// </summary>
    public Fraction SamplePackedTrailReliefFrac(Meter xMeters, Meter zMeters)
    {
        if (!xMeters.IsFinite() || !zMeters.IsFinite())
            return Fraction.Zero;

        lock (_sync)
        {
            if (_tracks.Count == 0)
                return Fraction.Zero;

            Fraction radiusSq = PackedTrailReliefRadiusMeters.Meters() * PackedTrailReliefRadiusMeters.Meters();
            int minBx = BucketCoord(xMeters - PackedTrailReliefRadiusMeters);
            int maxBx = BucketCoord(xMeters + PackedTrailReliefRadiusMeters);
            int minBz = BucketCoord(zMeters - PackedTrailReliefRadiusMeters);
            int maxBz = BucketCoord(zMeters + PackedTrailReliefRadiusMeters);

            Fraction bestRelief = Fraction.Zero;
            for (int bz = minBz; bz <= maxBz; bz++)
            {
                for (int bx = minBx; bx <= maxBx; bx++)
                {
                    if (!_buckets.TryGetValue(BucketKey(bx, bz), out List<int>? list) || list is null)
                        continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        SnowTrackStamp stamp = _tracks[list[i]];
                        if (stamp.DepthMeters < PackedTrailMinDepthMeters)
                            continue;

                        Fraction dx = (stamp.XMeters - xMeters).Meters();
                        Fraction dz = (stamp.ZMeters - zMeters).Meters();
                        Fraction dSq = dx * dx + dz * dz;
                        if (dSq >= radiusSq)
                            continue;

                        Meter dist = Meter.Meters(dSq.Sqrt());
                        Fraction radialWeight = Fraction.One - ModelMath.SmoothStep(PackedTrailReliefInnerRadiusMeters, PackedTrailReliefRadiusMeters, dist);
                        Fraction depthWeight = ModelMath.SmoothStep(PackedTrailMinDepthMeters, PackedTrailFullDepthMeters, stamp.DepthMeters);
                        Fraction relief = MaxPackedTrailReliefFrac * radialWeight * depthWeight;
                        if (relief > bestRelief)
                            bestRelief = relief;
                    }
                }
            }

            return bestRelief.LimitTo(Fraction.Zero, MaxPackedTrailReliefFrac);
        }
    }

    /// <summary>
    /// Stamps a boot footprint or posthole at <paramref name="xMeters"/>, <paramref name="zMeters"/>
    /// sized from <see cref="SnowSupportSample"/> bearing physics (Mellor 1975; Abele 1990; Richmond et al. 2015).
    /// Coalesces and deepens if within 0.10 m of an existing track.
    /// </summary>
    public bool StampFootstep(
        Meter xMeters,
        Meter zMeters,
        AngleRad yawRadians,
        bool isRightFoot,
        SnowSupportSample snowSupport,
        DensityKgPerM3 snowBulkDensityKgPerM3,
        WorldSeconds worldTimeSeconds)
    {
        Meter snowDepth = snowSupport.SnowDepthMeters;
        Meter bootSinkage = snowSupport.BootSinkageMeters;
        if (!snowDepth.IsFinite() || !bootSinkage.IsFinite()
            || snowDepth < MinSnowDepthForTrackMeters
            || bootSinkage < MinBootSinkageForTrackMeters)
            return false;

        if (!xMeters.IsFinite() || !zMeters.IsFinite() || !worldTimeSeconds.IsFinite())
            return false;

        Meter sinkage = bootSinkage.LimitTo(
            MinBootSinkageForTrackMeters,
            Meter.Min(snowDepth, MaxTrackDepthMeters));
        Fraction postholeFrac = ModelMath.SmoothStep(PostholeOnsetSinkageMeters, PostholeFullSinkageMeters, sinkage);
        Meter length = BaseBootLengthMeters + PostholeLengthGainMeters * postholeFrac;
        Meter width = BaseBootWidthMeters + PostholeWidthGainMeters * postholeFrac;
        Meter rimHeight = (sinkage * RimHeightSinkageScaleFrac * (Fraction.Of(0.55) + Fraction.Of(0.45) * postholeFrac))
            .LimitTo(MinRimHeightMeters, MaxRimHeightMeters);
        DensityKgPerM3 density = snowBulkDensityKgPerM3.LimitTo(MinStampDensityKgPerM3, MaxStampDensityKgPerM3);

        lock (_sync)
        {
            int existingIdx = FindCoalesceIndex(xMeters, zMeters);
            if (existingIdx >= 0)
            {
                SnowTrackStamp existing = _tracks[existingIdx];
                _tracks[existingIdx] = new SnowTrackStamp(
                    xMeters: existing.XMeters,
                    zMeters: existing.ZMeters,
                    yawRadians: existing.YawRadians,
                    isRightFoot: existing.IsRightFoot,
                    lengthMeters: Meter.Max(existing.LengthMeters, length),
                    widthMeters: Meter.Max(existing.WidthMeters, width),
                    depthMeters: Meter.Max(existing.DepthMeters, sinkage),
                    initialDepthMeters: Meter.Max(existing.InitialDepthMeters, sinkage),
                    wallRimHeightMeters: Meter.Max(existing.WallRimHeightMeters, rimHeight),
                    edgeSharpnessFrac: Fraction.One,
                    postholeIntensityFrac: Fraction.Max(existing.PostholeIntensityFrac, postholeFrac),
                    snowDensityKgPerM3: density,
                    stampedAtWorldSeconds: worldTimeSeconds);
                _stampSnowDepthMeters[existingIdx] = Meter.Max(_stampSnowDepthMeters[existingIdx], snowDepth);
                _revision++;
                return true;
            }

            if (_tracks.Count >= MaxTrackCount)
                EvictOldestTrack();

            var stamp = new SnowTrackStamp(
                xMeters: xMeters,
                zMeters: zMeters,
                yawRadians: yawRadians,
                isRightFoot: isRightFoot,
                lengthMeters: length,
                widthMeters: width,
                depthMeters: sinkage,
                initialDepthMeters: sinkage,
                wallRimHeightMeters: rimHeight,
                edgeSharpnessFrac: Fraction.One,
                postholeIntensityFrac: postholeFrac,
                snowDensityKgPerM3: density,
                stampedAtWorldSeconds: worldTimeSeconds);

            int newIdx = _tracks.Count;
            _tracks.Add(stamp);
            _stampSnowDepthMeters.Add(snowDepth);
            _stampBaseSnowDepthMeters.Add(UninitializedBaseDepthSentinel);
            AddToBucket(newIdx, xMeters, zMeters);
            _revision++;
            return true;
        }
    }

    private static readonly Second MaxTrackSubstepSeconds = Second.Create(900.0);

    /// <summary>
    /// Advances all active snow tracks by <paramref name="dtSeconds"/> under fresh snowfall infill,
    /// wind-driven blowing-snow trapping, thermal/radiative melt ablation, and Kelvin-curvature
    /// vapor-diffusion rounding, sliced into canonical &lt;= 900 s substeps for step-size stability.
    /// </summary>
    public void Step(
        Second dtSeconds,
        TerrainField terrain,
        RockiesWeatherModel weather,
        WorldCellStore? cells,
        TempC? tempOffsetC = null)
    {
        if (terrain is null || weather is null)
            return;

        if (!dtSeconds.IsFinite() || dtSeconds <= Second.Zero)
            return;

        lock (_sync)
        {
            if (_tracks.Count == 0)
                return;

            Second remaining = dtSeconds;
            while (remaining > Second.Zero && _tracks.Count > 0)
            {
                Second subDt = remaining > MaxTrackSubstepSeconds ? MaxTrackSubstepSeconds : remaining;
                StepSingleSubstep(subDt, terrain, weather, cells, tempOffsetC);
                remaining -= subDt;
            }
        }
    }

    private void StepSingleSubstep(
        Second dtSeconds,
        TerrainField terrain,
        RockiesWeatherModel weather,
        WorldCellStore? cells,
        TempC? tempOffsetC)
    {

        PrecipRateMmPerHour precipRate = PrecipRateMmPerHour.MmPerHour(weather.PrecipRateMmPerHour);
        Fraction rhFrac = weather.RelativeHumidityFrac.Limit01();
        SpeedMps synopticWind = SpeedMps.Max(SpeedMps.Zero, weather.WindSpeedMps);
        Fraction tempOffsetDelta = (tempOffsetC.HasValue && tempOffsetC.Value.IsFinite())
            ? tempOffsetC.Value.Celsius()
            : Fraction.Zero;

        bool anyRemoved = false;
        Meter stepMaxDepthDelta = Meter.Zero;
        Meter stepMaxRimDelta = Meter.Zero;
        Fraction stepMaxSharpDelta = Fraction.Zero;

        int writeIdx = 0;
        for (int i = 0; i < _tracks.Count; i++)
        {
            SnowTrackStamp t = _tracks[i];
            Meter stampSnowDepth = _stampSnowDepthMeters[i];
            Meter stampBaseSnowDepth = _stampBaseSnowDepthMeters[i];
            Meter origDepth = t.DepthMeters;
            Meter origRim = t.WallRimHeightMeters;
            Fraction origSharp = t.EdgeSharpnessFrac;
            Meter depth = origDepth;
            Meter rim = origRim;
            Fraction sharpness = origSharp;

            terrain.SampleSite(t.XMeters, t.ZMeters, out Meter localElev, out _, out WaterSample water, out _);
            Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(localElev);

            (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(t.XMeters, t.ZMeters);
            Fraction nx = -dhdx;
            Fraction ny = Fraction.One;
            Fraction nz = -dhdz;
            Fraction invLen = Fraction.One / (nx * nx + ny * ny + nz * nz).Sqrt();
            Fraction sunNx = nx * invLen;
            Fraction sunNy = ny * invLen;
            Fraction sunNz = nz * invLen;

            EvaluateLocalCanopy(
                t.XMeters, t.ZMeters, cells,
                out Fraction canopyShadeFrac, out Fraction snowThroughfallFrac);

            TempC airTempC = weather.SampleAirTempC(elevAsl) + tempOffsetDelta;
            Meter baseLocalSnowDepth = water.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters
                ? Meter.Zero
                : MicroShelterField.ComputeSnowDepthFromSweMeters(
                    weather, elevAsl, sunNx, sunNy, sunNz, canopyShadeFrac);

            Meter localSnowDepth;
            if (baseLocalSnowDepth < MinEffectiveSnowDepthMeters)
            {
                localSnowDepth = Meter.Zero;
            }
            else
            {
                if (stampBaseSnowDepth < Meter.Zero)
                    stampBaseSnowDepth = baseLocalSnowDepth;
                Fraction stampDriftRatio = (stampSnowDepth / Meter.Max(stampBaseSnowDepth, MinEffectiveSnowDepthMeters))
                    .LimitTo(Fraction.Of(0.20), Fraction.Of(2.20));
                localSnowDepth = baseLocalSnowDepth * stampDriftRatio;
                if (depth > localSnowDepth)
                {
                    Fraction topoDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                        terrain, weather, t.XMeters, t.ZMeters, canopyShadeFrac);
                    localSnowDepth = Meter.Max(
                        localSnowDepth,
                        baseLocalSnowDepth * topoDrift.LimitTo(Fraction.Of(0.20), Fraction.Of(2.20)));
                }
            }

            // 1. Fresh snowfall infill (Hedstrom & Pomeroy 1998).
            if (precipRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
            {
                Fraction rainFrac = RockiesWeatherModel.ComputeRainFrac(airTempC, rhFrac);
                PrecipRateMmPerHour snowRate = precipRate * (Fraction.One - rainFrac).Limit01() * snowThroughfallFrac;
                if (snowRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
                {
                    Fraction rhoNewVal = FreshDensityBaseKgPerM3.KgPerM3()
                        + FreshDensityGainKgPerM3.KgPerM3()
                        * (airTempC.LimitTo(TempC.C(-60.0), TempC.C(5.0)).Celsius() / FreshDensityScaleTempC).Exp();
                    DensityKgPerM3 rhoNew = DensityKgPerM3.KgPerM3(rhoNewVal)
                        .LimitTo(FreshDensityMinKgPerM3, FreshDensityMaxKgPerM3);
                    Meter dhFall = snowRate.WaterEquivalentOver(dtSeconds) * (WaterDensityKgPerM3 / rhoNew);
                    depth = Meter.Max(Meter.Zero, depth - dhFall * SnowfallCavityCatchFactor);
                    rim = Meter.Max(Meter.Zero, rim - dhFall * SnowfallRimBurialFactor);
                    sharpness *= (-(dhFall / SnowfallSharpnessScaleMeters)).Exp();
                }
            }

            // 2. Wind-driven blowing-snow drift infill (Li & Pomeroy 1997; Pomeroy & Gray 1990; Tabler 2003).
            // Fast-skip RockiesWindField.SampleAt when synoptic wind cannot physically reach saltation threshold
            // (1.85x 14er summit wind scale x 2.5x ridge speedup + 4.5 m/s thermal slope flow).
            if (localSnowDepth > MinDriftSupplySnowDepthMeters && synopticWind >= SpeedMps.Mps(Fraction.Of(0.25)))
            {
                SpeedMps saltationThresh = PrecipitationPhysics.ComputeSaltationThresholdMps(airTempC);
                if (synopticWind * Fraction.Of(2.5 * 1.85) + SpeedMps.Mps(Fraction.Of(4.5)) > saltationThresh)
                {
                    LocalWindSample localWind = RockiesWindField.SampleAt(terrain, weather, t.XMeters, t.ZMeters, canopyShadeFrac);
                    if (localWind.SpeedMps > saltationThresh)
                    {
                        SpeedMps windExcess = localWind.SpeedMps - saltationThresh;
                        Fraction excessRatio = windExcess / DriftExcessRefMps;
                        Meter dhDrift = DriftCavityTrapMps * dtSeconds * (excessRatio * excessRatio * excessRatio);
                        depth = Meter.Max(Meter.Zero, depth - dhDrift);
                        rim = Meter.Max(Meter.Zero, rim - dhDrift * DriftRimScourFactor);
                        sharpness *= (-(dhDrift / DriftSharpnessScaleMeters)).Exp();
                    }
                }
            }

            // 3. Thermal and radiative melt ablation (Hock 2003; Colbeck 1982).
            if (airTempC > TempC.C(0.0))
            {
                IrradianceWPerM2 slopeSolar = weather.SampleSlopeSolarIrradiance(sunNx, sunNy, sunNz, elevAsl);
                Fraction canopyTrans = Fraction.One - (Fraction.One - CanopySolarTransmittanceFrac) * canopyShadeFrac;
                IrradianceWPerM2 effectiveSolar = slopeSolar * canopyTrans;
                PrecipRateMmPerHour meltSwe = PrecipRateMmPerHour.MmPerHour(
                    (HockDegreeDayMmPerDayC + HockRadiationCoeffMmPerDayCWPerM2 * effectiveSolar.WPerM2())
                    * airTempC.Celsius() / Fraction.Of(24.0));
                DensityKgPerM3 trackDensity = DensityKgPerM3.Max(FreshDensityMinKgPerM3, t.SnowDensityKgPerM3);
                Meter dhMelt = meltSwe.WaterEquivalentOver(dtSeconds) * (WaterDensityKgPerM3 / trackDensity);
                rim = Meter.Max(Meter.Zero, rim - dhMelt * MeltRimEnhancementFactor);
                depth = Meter.Max(Meter.Zero, depth - dhMelt * MeltCavityFactor);
                sharpness *= (-(dhMelt / MeltSharpnessScaleMeters)).Exp();
            }

            // Snowpack melted bare or thinned below footprint depth.
            if (depth > localSnowDepth)
                depth = localSnowDepth;
            if (localSnowDepth < MinEffectiveSnowDepthMeters)
                rim = Meter.Zero;

            // 4. Kelvin-curvature vapor-diffusion rounding (Colbeck 1982; Kaempfer & Plapp 2009).
            // Clausius-Clapeyron saturation vapor pressure ratio over ice: e_s(T_a) / e_s(0 C).
            Fraction iceTemp = airTempC.LimitTo(TempC.C(-60.0), TempC.C(0.0)).Celsius();
            Fraction vaporPressureRatio = ((Fraction.Of(21.875) * iceTemp) / (iceTemp + Fraction.Of(265.5))).Exp();
            Fraction kelvinStep = vaporPressureRatio * (dtSeconds / KelvinBaseTauSeconds);
            sharpness = (sharpness * (-kelvinStep).Exp()).Limit01();
            rim *= (-KelvinRimSlumpWeightFrac * kelvinStep).Exp();

            // Prune erased tracks.
            if (depth < PruneDepthMeters && rim < PruneRimHeightMeters)
            {
                anyRemoved = true;
                continue;
            }

            Meter dDepth = (depth - origDepth).Abs();
            Meter dRim = (rim - origRim).Abs();
            Fraction dSharp = (sharpness - origSharp).Abs();
            if (dDepth > stepMaxDepthDelta) stepMaxDepthDelta = dDepth;
            if (dRim > stepMaxRimDelta) stepMaxRimDelta = dRim;
            if (dSharp > stepMaxSharpDelta) stepMaxSharpDelta = dSharp;

            _tracks[writeIdx] = new SnowTrackStamp(
                xMeters: t.XMeters,
                zMeters: t.ZMeters,
                yawRadians: t.YawRadians,
                isRightFoot: t.IsRightFoot,
                lengthMeters: t.LengthMeters,
                widthMeters: t.WidthMeters,
                depthMeters: depth,
                initialDepthMeters: t.InitialDepthMeters,
                wallRimHeightMeters: rim,
                edgeSharpnessFrac: sharpness,
                postholeIntensityFrac: t.PostholeIntensityFrac,
                snowDensityKgPerM3: t.SnowDensityKgPerM3,
                stampedAtWorldSeconds: t.StampedAtWorldSeconds);
            _stampSnowDepthMeters[writeIdx] = stampSnowDepth;
            _stampBaseSnowDepthMeters[writeIdx] = stampBaseSnowDepth;
            writeIdx++;
        }

        if (anyRemoved)
        {
            int removeCount = _tracks.Count - writeIdx;
            _tracks.RemoveRange(writeIdx, removeCount);
            _stampSnowDepthMeters.RemoveRange(writeIdx, removeCount);
            _stampBaseSnowDepthMeters.RemoveRange(writeIdx, removeCount);
            RebuildBuckets();
        }

        _accumDepthDeltaMeters += stepMaxDepthDelta;
        _accumRimDeltaMeters += stepMaxRimDelta;
        _accumSharpnessDeltaFrac += stepMaxSharpDelta;

        if (anyRemoved
            || _accumDepthDeltaMeters >= RevisionDepthThresholdMeters
            || _accumRimDeltaMeters >= RevisionRimThresholdMeters
            || _accumSharpnessDeltaFrac >= RevisionSharpnessThresholdFrac)
        {
            _accumDepthDeltaMeters = Meter.Zero;
            _accumRimDeltaMeters = Meter.Zero;
            _accumSharpnessDeltaFrac = Fraction.Zero;
            _revision++;
        }
    }

    /// <summary>
    /// Zero-allocation spatial query copying all active tracks within <paramref name="radiusMeters"/>
    /// of (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>) into <paramref name="destination"/>.
    /// </summary>
    public void CopyNearby(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter radiusMeters,
        List<SnowTrackStamp> destination)
    {
        if (destination is null)
            return;

        destination.Clear();
        if (!centerXMeters.IsFinite() || !centerZMeters.IsFinite()
            || !radiusMeters.IsFinite() || radiusMeters <= Meter.Zero)
            return;

        lock (_sync)
        {
            if (_tracks.Count == 0)
                return;

            Fraction radiusSq = radiusMeters.Meters() * radiusMeters.Meters();
            int minBx = BucketCoord(centerXMeters - radiusMeters);
            int maxBx = BucketCoord(centerXMeters + radiusMeters);
            int minBz = BucketCoord(centerZMeters - radiusMeters);
            int maxBz = BucketCoord(centerZMeters + radiusMeters);

            long bucketSpanX = (long)maxBx - minBx + 1;
            long bucketSpanZ = (long)maxBz - minBz + 1;
            if (bucketSpanX > _tracks.Count || bucketSpanZ > _tracks.Count || bucketSpanX * bucketSpanZ > _tracks.Count)
            {
                for (int i = 0; i < _tracks.Count; i++)
                {
                    SnowTrackStamp t = _tracks[i];
                    Fraction dx = (t.XMeters - centerXMeters).Meters();
                    Fraction dz = (t.ZMeters - centerZMeters).Meters();
                    if (dx * dx + dz * dz <= radiusSq)
                        destination.Add(t);
                }
                return;
            }

            for (int bz = minBz; bz <= maxBz; bz++)
            {
                for (int bx = minBx; bx <= maxBx; bx++)
                {
                    if (!_buckets.TryGetValue(BucketKey(bx, bz), out List<int>? list) || list is null)
                        continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        SnowTrackStamp t = _tracks[list[i]];
                        Fraction dx = (t.XMeters - centerXMeters).Meters();
                        Fraction dz = (t.ZMeters - centerZMeters).Meters();
                        if (dx * dx + dz * dz <= radiusSq)
                            destination.Add(t);
                    }
                }
            }
        }
    }

    private int FindCoalesceIndex(Meter xMeters, Meter zMeters)
    {
        Fraction radiusSq = CoalesceRadiusMeters.Meters() * CoalesceRadiusMeters.Meters();
        int minBx = BucketCoord(xMeters - CoalesceRadiusMeters);
        int maxBx = BucketCoord(xMeters + CoalesceRadiusMeters);
        int minBz = BucketCoord(zMeters - CoalesceRadiusMeters);
        int maxBz = BucketCoord(zMeters + CoalesceRadiusMeters);

        int bestIdx = -1;
        Fraction bestDistSq = radiusSq;
        for (int bz = minBz; bz <= maxBz; bz++)
        {
            for (int bx = minBx; bx <= maxBx; bx++)
            {
                if (!_buckets.TryGetValue(BucketKey(bx, bz), out List<int>? list) || list is null)
                    continue;
                for (int i = 0; i < list.Count; i++)
                {
                    int idx = list[i];
                    SnowTrackStamp t = _tracks[idx];
                    Fraction dx = (t.XMeters - xMeters).Meters();
                    Fraction dz = (t.ZMeters - zMeters).Meters();
                    Fraction dSq = dx * dx + dz * dz;
                    if (dSq <= bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = idx;
                    }
                }
            }
        }
        return bestIdx;
    }

    private void EvictOldestTrack()
    {
        int oldestIdx = 0;
        WorldSeconds oldestTime = _tracks[0].StampedAtWorldSeconds;
        for (int i = 1; i < _tracks.Count; i++)
        {
            WorldSeconds stampTime = _tracks[i].StampedAtWorldSeconds;
            if (stampTime < oldestTime)
            {
                oldestTime = stampTime;
                oldestIdx = i;
            }
        }
        _tracks.RemoveAt(oldestIdx);
        _stampSnowDepthMeters.RemoveAt(oldestIdx);
        _stampBaseSnowDepthMeters.RemoveAt(oldestIdx);
        RebuildBuckets();
    }

    private void AddToBucket(int trackIdx, Meter xMeters, Meter zMeters)
    {
        long key = BucketKey(BucketCoord(xMeters), BucketCoord(zMeters));
        if (!_buckets.TryGetValue(key, out List<int>? list) || list is null)
        {
            list = new List<int>(8);
            _buckets[key] = list;
        }
        list.Add(trackIdx);
    }

    private void RebuildBuckets()
    {
        foreach (List<int> list in _buckets.Values)
            list.Clear();
        for (int i = 0; i < _tracks.Count; i++)
            AddToBucket(i, _tracks[i].XMeters, _tracks[i].ZMeters);
    }

    private static void EvaluateLocalCanopy(
        Meter xMeters,
        Meter zMeters,
        WorldCellStore? cells,
        out Fraction canopyShadeFrac,
        out Fraction snowThroughfallFrac)
    {
        Fraction evergreenShade = Fraction.Zero;
        Fraction bareDeciduousShade = Fraction.Zero;
        Fraction maxConiferInterception = Fraction.Zero;

        if (cells is not null)
        {
            CellCoord centerCoord = CellCoord.FromWorld(xMeters, zMeters);
            for (int cz = -1; cz <= 1; cz++)
            {
                for (int cx = -1; cx <= 1; cx++)
                {
                    if (!cells.TryGet(new CellCoord(centerCoord.CellX + cx, centerCoord.CellZ + cz), out CellState? cell) || cell is null)
                        continue;

                    for (int i = 0; i < cell.Features.Count; i++)
                    {
                        WorldFeature f = cell.Features[i];
                        if (f.Kind != FeatureKind.ConiferTree && f.Kind != FeatureKind.DeciduousTree)
                            continue;

                        Fraction dx = (f.XMeters - xMeters).Meters();
                        Fraction dz = (f.ZMeters - zMeters).Meters();
                        Fraction dSq = dx * dx + dz * dz;
                        Fraction livingFrac = (Fraction.One - f.DeadnessFrac.Limit01()).Limit01();

                        if (f.Kind == FeatureKind.ConiferTree)
                        {
                            Fraction rShade = Fraction.Of(5.2);
                            Fraction rShadeSq = rShade * rShade;
                            if (dSq < rShadeSq * Fraction.Of(2.5) && livingFrac > Fraction.Zero)
                                evergreenShade += Fraction.Of(0.65) * livingFrac * (-(dSq / rShadeSq)).Exp();

                            if (livingFrac > Fraction.Zero)
                            {
                                Meter height = Meter.Max(Meter.Create(2.0), f.HeightMeters);
                                Fraction scale = f.ScaleFrac.Max(Fraction.Of(0.4));
                                Meter crownRadius = (height * Fraction.Of(0.21) * scale)
                                    .LimitTo(Meter.Create(0.75), Meter.Create(2.8));
                                Fraction crownRadiusSq = crownRadius.Meters() * crownRadius.Meters();
                                if (dSq <= crownRadiusSq)
                                {
                                    Meter dist = Meter.Meters(dSq.Sqrt());
                                    Fraction radialWeight = Fraction.One - ModelMath.SmoothStep(crownRadius * Fraction.Of(0.70), crownRadius, dist);
                                    Fraction laiWinter = LivingConiferWinterLai * livingFrac;
                                    Fraction interception = (Fraction.One - (-ConiferInterceptionExtinctionCoeff * laiWinter).Exp()) * radialWeight;
                                    if (interception > maxConiferInterception)
                                        maxConiferInterception = interception;
                                }
                            }
                        }
                        else
                        {
                            // Leafless winter deciduous trunks/branches cast modest optical shade only
                            // and hold zero evergreen needle snow interception.
                            Fraction rShade = Fraction.Of(4.2);
                            Fraction rShadeSq = rShade * rShade;
                            if (dSq < rShadeSq * Fraction.Of(2.5) && livingFrac > Fraction.Zero)
                                bareDeciduousShade += Fraction.Of(0.12) * livingFrac * (-(dSq / rShadeSq)).Exp();
                        }
                    }
                }
            }
        }

        canopyShadeFrac = (evergreenShade + bareDeciduousShade).Limit01();
        // Hedstrom & Pomeroy (1998) Beer-Lambert interception: evergreen conifer needles only
        // (open grass and leafless deciduous aspen hold zero snow interception).
        Fraction coniferInterceptionFromStand = Fraction.One
            - (-ConiferInterceptionExtinctionCoeff * (LivingConiferWinterLai * Fraction.Of(0.65) * evergreenShade.Limit01())).Exp();
        Fraction effectiveInterception = Fraction.Max(maxConiferInterception, coniferInterceptionFromStand);
        snowThroughfallFrac = (Fraction.One - effectiveInterception).LimitTo(Fraction.Of(0.15), Fraction.One);
    }

    private static int BucketCoord(Meter coordMeters) => (coordMeters / BucketSizeMeters).FloorToInt();

    private static long BucketKey(int bx, int bz) => ((long)bx << 32) | (uint)bz;
}
