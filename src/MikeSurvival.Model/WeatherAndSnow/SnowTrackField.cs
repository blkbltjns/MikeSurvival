using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Single persisted snow footprint or posthole crater stamped by a survivor's boot.
/// <see cref="YawRadians"/> uses the terrain/Godot heading convention where forward on the XZ plane
/// is <c>(-sin(yaw), -cos(yaw))</c> and right is <c>(cos(yaw), -sin(yaw))</c>.
/// </summary>
public readonly record struct SnowTrackStamp(
    Meter XMeters,
    Meter ZMeters,
    AngleRad YawRadians,
    bool IsRightFoot,
    Meter LengthMeters,
    Meter WidthMeters,
    Meter DepthMeters,
    Meter RimHeightMeters,
    Fraction EdgeSharpnessFrac,
    Fraction PostholeIntensityFrac,
    DensityKgPerM3 SnowDensityKgPerM3,
    WorldSeconds StampedAtWorldSeconds);

/// <summary>
/// Spatially indexed field of dynamic 3D snow footprints and postholes whose geometry evolves from
/// four physical processes rather than decay timers:
/// - Fresh snowfall and graupel infill with canopy interception (Hedstrom &amp; Pomeroy 1998)
/// - Wind-driven blowing-snow cavity trapping above the shared Li &amp; Pomeroy (1997) threshold
///   (Pomeroy &amp; Gray 1990; Tabler 2003)
/// - Thermal and radiative snowmelt ablation with enhanced exposed-rim melt (Hock 1999, 2003; Colbeck 1982)
/// - Curvature-driven vapor-diffusion corner rounding scaled by ice saturation vapor pressure
///   (Kelvin curvature law: Colbeck 1982; Kaempfer &amp; Plapp 2009)
/// </summary>
public sealed class SnowTrackField
{
    public const int MaxTrackCount = 4096;

    private struct TrackEntry
    {
        internal SnowTrackStamp Stamp;
        internal Meter StampSnowDepthMeters;
        internal Meter StampBaseSnowDepthMeters;
    }

    private readonly record struct TrackSiteCache(
        Meter ElevAslMeters,
        Fraction SunNormalXFrac,
        Fraction SunNormalYFrac,
        Fraction SunNormalZFrac,
        bool IsSubmergedInOpenWater,
        Fraction CanopyShadeFrac,
        Fraction SnowThroughfallFrac,
        bool IsEvicted = false);

    private static readonly Meter BucketSizeMeters = Meter.Create(16.0); // [D]
    private static readonly Meter UninitializedBaseDepthSentinel = Meter.Create(-1.0);
    private static readonly Meter MinSnowDepthForTrackMeters = Meter.Create(0.02); // [D]
    private static readonly Meter MinBootSinkageForTrackMeters = Meter.Create(0.005); // [D]
    private static readonly Meter MergeTrackRadiusMeters = Meter.Create(0.10); // [D]
    private static readonly Meter PruneDepthMeters = Meter.Create(0.003); // [D]
    private static readonly Meter PruneRimHeightMeters = Meter.Create(0.002); // [D]
    private static readonly Meter PackedTrailReliefRadiusMeters = Meter.Create(0.46); // [D]
    private static readonly Meter PackedTrailReliefInnerRadiusMeters = Meter.Create(0.14); // [D]
    private static readonly Meter PackedTrailMinDepthMeters = Meter.Create(0.08); // [D]
    private static readonly Meter PackedTrailFullDepthMeters = Meter.Create(0.25); // [D]
    private static readonly Fraction MaxPackedTrailReliefFrac = Fraction.Of(0.72); // [D]

    // Footprint and posthole geometry anchored to Mellor (1975), Abele (1990), and Richmond et al. (2015) [D].
    private static readonly Meter MaxTrackDepthMeters = Meter.Create(1.10); // [D]
    private static readonly Meter PostholeOnsetSinkageMeters = Meter.Create(0.14); // [D]
    private static readonly Meter PostholeFullSinkageMeters = Meter.Create(0.45); // [D]
    private static readonly Meter BaseBootLengthMeters = Meter.Create(0.29); // [D]
    private static readonly Meter PostholeLengthGainMeters = Meter.Create(0.14); // [D]
    private static readonly Meter BaseBootWidthMeters = Meter.Create(0.12); // [D]
    private static readonly Meter PostholeWidthGainMeters = Meter.Create(0.16); // [D]
    private static readonly Fraction RimHeightSinkageScaleFrac = Fraction.Of(0.18); // [D]
    private static readonly Meter MinRimHeightMeters = Meter.Create(0.004); // [D]
    private static readonly Meter MaxRimHeightMeters = Meter.Create(0.16); // [D]
    private static readonly DensityKgPerM3 MinStampDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(50.0));
    private static readonly DensityKgPerM3 MaxStampDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(650.0));
    private static readonly DensityKgPerM3 WaterDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));

    // Hedstrom & Pomeroy (1998) fresh snow density rho_new(T) = clamp(67.9 + 51.3 exp(T / 2.6), 50, 250) kg/m^3.
    private static readonly DensityKgPerM3 FreshDensityBaseKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(67.9));
    private static readonly DensityKgPerM3 FreshDensityGainKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(51.3));
    private static readonly Fraction FreshDensityScaleTempC = Fraction.Of(2.6);
    private static readonly DensityKgPerM3 FreshDensityMinKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(50.0));
    private static readonly DensityKgPerM3 FreshDensityMaxKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(250.0));
    private static readonly DensityKgPerM3 GraupelInfillDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(350.0)); // [D]
    private static readonly Fraction SnowfallCavityCatchFactor = Fraction.Of(1.15); // [D]
    private static readonly Fraction GraupelCavityCatchFactor = Fraction.Of(0.65); // [D] denser ice pellets fill cavities less efficiently
    private static readonly Fraction SnowfallRimBurialFactor = Fraction.Of(0.85); // [D]
    private static readonly Meter SnowfallSharpnessScaleMeters = Meter.Create(0.035); // [D]

    // Blowing-snow drift infill (Li & Pomeroy 1997; Pomeroy & Gray 1990; Tabler 2003).
    private static readonly SpeedMps DriftCavityTrapMps = SpeedMps.Mps(Fraction.Of(1.0e-5)); // [D]
    private static readonly SpeedMps DriftExcessRefMps = SpeedMps.Mps(Fraction.Of(5.0)); // [D]
    private static readonly Fraction DriftRimScourFactor = Fraction.Of(1.15); // [D]
    private static readonly Meter DriftSharpnessScaleMeters = Meter.Create(0.025); // [D]
    private static readonly Meter MinDriftSupplySnowDepthMeters = Meter.Create(0.02); // [D]
    private static readonly SpeedMps MaxThermalSlopeWindUpperBoundMps = SpeedMps.Mps(Fraction.Of(6.0)); // [D] covers cold steep downslope drainage
    private static readonly Fraction MaxSynopticTerrainSpeedupUpperBound = Fraction.Of(2.5 * 1.85);

    // Hock (1999, 2003) melt ablation and Colbeck (1982) exposed-rim enhancement.
    private static readonly Fraction TempMeltFactorMmPerDayC = Fraction.Of(4.5);
    private static readonly Fraction RadMeltFactorMmPerDayCWPerM2 = Fraction.Of(0.008);
    private static readonly Fraction CanopySolarTransmittanceFrac = Fraction.Of(0.24); // Musselman et al. (2008) [D]
    private static readonly Fraction MeltRimEnhancementFactor = Fraction.Of(1.6); // [D]
    private static readonly Fraction MeltCavityFactor = Fraction.Of(0.75); // [D]
    private static readonly Meter MeltSharpnessScaleMeters = Meter.Create(0.015); // [D]

    // Curvature-driven vapor-diffusion rounding (Kelvin curvature equation: Colbeck 1982; Kaempfer & Plapp 2009) [D].
    private static readonly Second VaporRoundingTimeScaleSeconds = Second.Create(18.0 * 3600.0); // [D]
    private static readonly Fraction VaporRoundingRimSlumpFrac = Fraction.Of(0.20); // [D]

    private static readonly Second MaxTrackSubstepSeconds = Second.Create(900.0);
    private static readonly Meter MinEffectiveSnowDepthMeters = Meter.Create(0.005); // [D]
    private static readonly Meter RevisionDepthThresholdMeters = Meter.Create(5e-4);
    private static readonly Meter RevisionRimThresholdMeters = Meter.Create(5e-4);
    private static readonly Fraction RevisionSharpnessThresholdFrac = Fraction.Of(2e-3);

    private readonly object _sync = new();
    private readonly List<TrackEntry> _entries = new(256);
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
                return _entries.Count;
        }
    }

    /// <summary>Clears all active snow tracks and bumps <see cref="Revision"/> if any were present.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            if (_entries.Count == 0)
                return;
            _entries.Clear();
            _buckets.Clear();
            _accumDepthDeltaMeters = Meter.Zero;
            _accumRimDeltaMeters = Meter.Zero;
            _accumSharpnessDeltaFrac = Fraction.Zero;
            _revision++;
        }
    }

    /// <summary>
    /// Zero-allocation spatial query returning the broken-trail snow relief fraction in [0, 0.72] [D]
    /// at (<paramref name="xMeters"/>, <paramref name="zMeters"/>) from existing stamped tracks within 0.46 m.
    /// </summary>
    public Fraction SamplePackedTrailReliefFrac(Meter xMeters, Meter zMeters)
    {
        if (!xMeters.IsFinite() || !zMeters.IsFinite())
            return Fraction.Zero;

        lock (_sync)
        {
            if (_entries.Count == 0)
                return Fraction.Zero;

            Fraction radiusSq = PackedTrailReliefRadiusMeters.Meters() * PackedTrailReliefRadiusMeters.Meters();
            GetBucketBounds(xMeters, zMeters, PackedTrailReliefRadiusMeters, out int minBx, out int maxBx, out int minBz, out int maxBz);

            Fraction bestRelief = Fraction.Zero;
            for (int bz = minBz; bz <= maxBz; bz++)
            {
                for (int bx = minBx; bx <= maxBx; bx++)
                {
                    if (!_buckets.TryGetValue(BucketKey(bx, bz), out List<int>? list) || list is null)
                        continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        SnowTrackStamp stamp = _entries[list[i]].Stamp;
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
    /// Merges and deepens if within 0.10 m of an existing track. Pass <paramref name="baseSnowDepthMeters"/>
    /// (unmodulated local snow depth before tree-well/drift factors) so subsequent snowpack changes preserve
    /// the local canopy well or drift ratio.
    /// </summary>
    public bool StampFootstep(
        Meter xMeters,
        Meter zMeters,
        AngleRad yawRadians,
        bool isRightFoot,
        SnowSupportSample snowSupport,
        DensityKgPerM3 snowBulkDensityKgPerM3,
        WorldSeconds worldTimeSeconds,
        Meter? baseSnowDepthMeters = null)
    {
        Meter snowDepth = snowSupport.SnowDepthMeters;
        Meter bootSinkage = snowSupport.BootSinkageMeters;
        if (!snowDepth.IsFinite() || !bootSinkage.IsFinite()
            || snowDepth < MinSnowDepthForTrackMeters
            || bootSinkage < MinBootSinkageForTrackMeters)
            return false;

        if (!xMeters.IsFinite() || !zMeters.IsFinite() || !worldTimeSeconds.IsFinite())
            return false;

        Meter capturedBaseDepth = baseSnowDepthMeters.HasValue
            && baseSnowDepthMeters.Value.IsFinite()
            && baseSnowDepthMeters.Value > Meter.Zero
            ? baseSnowDepthMeters.Value
            : UninitializedBaseDepthSentinel;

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
            int existingIdx = FindMergeIndexLocked(xMeters, zMeters);
            if (existingIdx >= 0)
            {
                TrackEntry entry = _entries[existingIdx];
                SnowTrackStamp existing = entry.Stamp;
                entry.Stamp = new SnowTrackStamp(
                    XMeters: existing.XMeters,
                    ZMeters: existing.ZMeters,
                    YawRadians: existing.YawRadians,
                    IsRightFoot: existing.IsRightFoot,
                    LengthMeters: Meter.Max(existing.LengthMeters, length),
                    WidthMeters: Meter.Max(existing.WidthMeters, width),
                    DepthMeters: Meter.Max(existing.DepthMeters, sinkage),
                    RimHeightMeters: Meter.Max(existing.RimHeightMeters, rimHeight),
                    EdgeSharpnessFrac: Fraction.One,
                    PostholeIntensityFrac: Fraction.Max(existing.PostholeIntensityFrac, postholeFrac),
                    SnowDensityKgPerM3: density,
                    StampedAtWorldSeconds: worldTimeSeconds);
                entry.StampSnowDepthMeters = Meter.Max(entry.StampSnowDepthMeters, snowDepth);
                if (capturedBaseDepth >= Meter.Zero)
                    entry.StampBaseSnowDepthMeters = capturedBaseDepth;
                _entries[existingIdx] = entry;
                _revision++;
                return true;
            }

            if (_entries.Count >= MaxTrackCount)
                EvictOldestTrackLocked();

            var stamp = new SnowTrackStamp(
                XMeters: xMeters,
                ZMeters: zMeters,
                YawRadians: yawRadians,
                IsRightFoot: isRightFoot,
                LengthMeters: length,
                WidthMeters: width,
                DepthMeters: sinkage,
                RimHeightMeters: rimHeight,
                EdgeSharpnessFrac: Fraction.One,
                PostholeIntensityFrac: postholeFrac,
                SnowDensityKgPerM3: density,
                StampedAtWorldSeconds: worldTimeSeconds);

            int newIdx = _entries.Count;
            _entries.Add(new TrackEntry
            {
                Stamp = stamp,
                StampSnowDepthMeters = snowDepth,
                StampBaseSnowDepthMeters = capturedBaseDepth,
            });
            AddToBucketLocked(newIdx, xMeters, zMeters);
            _revision++;
            return true;
        }
    }

    /// <summary>
    /// Advances all active snow tracks by <paramref name="dtSeconds"/> under fresh snowfall/graupel infill,
    /// wind-driven blowing-snow trapping, thermal/radiative melt ablation, and curvature vapor-diffusion rounding,
    /// advancing timestamp monotonically across canonical &lt;= 900 s midpoint substeps.
    /// </summary>
    /// <remarks>
    /// Precondition: callers must advance <paramref name="weather"/> by <paramref name="dtSeconds"/> (for example via
    /// <see cref="RockiesWeatherModel.Advance"/>) before calling <see cref="Step"/>; substeps sample meteorological
    /// forcing across <c>[weather.SimTimeSeconds - dtSeconds, weather.SimTimeSeconds]</c>.
    /// </remarks>
    public void Step(
        Second dtSeconds,
        TerrainField terrain,
        RockiesWeatherModel weather,
        WorldCellStore? cells,
        TempDeltaC? tempOffsetC = null)
    {
        if (terrain is null || weather is null)
            return;

        if (!dtSeconds.IsFinite() || dtSeconds <= Second.Zero)
            return;

        Fraction extraTempOffsetC = (tempOffsetC.HasValue && tempOffsetC.Value.IsFinite())
            ? tempOffsetC.Value.DeltaC()
            : Fraction.Zero;

        lock (_sync)
        {
            if (_entries.Count == 0)
                return;

            // Hoist static per-track terrain/canopy site lookups once across all substeps.
            Fraction dayOfYear = weather.DayOfYear;
            var sites = new TrackSiteCache[_entries.Count];
            for (int i = 0; i < _entries.Count; i++)
                sites[i] = BuildTrackSiteCache(_entries[i].Stamp, terrain, cells, dayOfYear);

            WorldTimeSeconds endTime = WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds());
            WorldTimeSeconds cursorTime = endTime - WorldSeconds.Seconds(dtSeconds.Seconds());
            Second remaining = dtSeconds;
            bool anyRemovedAnySubstep = false;

            while (remaining > Second.Zero && _entries.Count > 0)
            {
                Second subDt = remaining > MaxTrackSubstepSeconds ? MaxTrackSubstepSeconds : remaining;
                WorldTimeSeconds substepMidTime = cursorTime + WorldSeconds.Seconds(subDt.Seconds() * Fraction.Of(0.5));
                cursorTime = cursorTime + WorldSeconds.Seconds(subDt.Seconds());
                remaining -= subDt;

                if (StepSingleSubstepLocked(subDt, substepMidTime, terrain, weather, sites, extraTempOffsetC))
                    anyRemovedAnySubstep = true;
            }

            if (anyRemovedAnySubstep)
                RebuildBucketsLocked();
        }
    }

    private static TrackSiteCache BuildTrackSiteCache(
        in SnowTrackStamp stamp,
        TerrainField terrain,
        WorldCellStore? cells,
        Fraction dayOfYear)
    {
        try
        {
            terrain.SampleSite(stamp.XMeters, stamp.ZMeters, out Meter localElev, out _, out WaterSample water, out _);
            Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(localElev);

            (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(stamp.XMeters, stamp.ZMeters);
            Fraction nx = -dhdx;
            Fraction ny = Fraction.One;
            Fraction nz = -dhdz;
            Fraction invLen = Fraction.One / (nx * nx + ny * ny + nz * nz).Sqrt();

            LocalCanopySample canopy = SnowpackPhysics.EvaluateLocalCanopy(
                stamp.XMeters, stamp.ZMeters, cells, terrain, dayOfYear);

            return new TrackSiteCache(
                ElevAslMeters: elevAsl,
                SunNormalXFrac: nx * invLen,
                SunNormalYFrac: ny * invLen,
                SunNormalZFrac: nz * invLen,
                IsSubmergedInOpenWater: water.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters,
                CanopyShadeFrac: canopy.TotalShadeFrac,
                SnowThroughfallFrac: canopy.SnowThroughfallFrac);
        }
        catch (StageBCoverageManager.PageRequiredException)
        {
            // Historical track lies on an evicted terrain page while stepping inside PublishedRead:
            // preserve the track untouched instead of triggering a synchronous Stage B solve.
            return new TrackSiteCache(
                ElevAslMeters: Meter.Zero,
                SunNormalXFrac: Fraction.Zero,
                SunNormalYFrac: Fraction.One,
                SunNormalZFrac: Fraction.Zero,
                IsSubmergedInOpenWater: false,
                CanopyShadeFrac: Fraction.Zero,
                SnowThroughfallFrac: Fraction.One,
                IsEvicted: true);
        }
    }

    private bool StepSingleSubstepLocked(
        Second dtSeconds,
        WorldTimeSeconds substepMidTime,
        TerrainField terrain,
        RockiesWeatherModel weather,
        TrackSiteCache[] sites,
        Fraction extraTempOffsetC)
    {
        Meter minX = Meter.Zero;
        Meter maxX = Meter.Zero;
        Meter minZ = Meter.Zero;
        Meter maxZ = Meter.Zero;
        Meter maxElevAsl = weather.BaseElevAslMeters;
        bool hasActiveTrack = false;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (sites[i].IsEvicted)
                continue;
            SnowTrackStamp stamp = _entries[i].Stamp;
            if (!hasActiveTrack)
            {
                minX = maxX = stamp.XMeters;
                minZ = maxZ = stamp.ZMeters;
                maxElevAsl = sites[i].ElevAslMeters;
                hasActiveTrack = true;
            }
            else
            {
                minX = Meter.Min(minX, stamp.XMeters);
                maxX = Meter.Max(maxX, stamp.XMeters);
                minZ = Meter.Min(minZ, stamp.ZMeters);
                maxZ = Meter.Max(maxZ, stamp.ZMeters);
                maxElevAsl = Meter.Max(maxElevAsl, sites[i].ElevAslMeters);
            }
        }
        if (!hasActiveTrack)
            return false;

        Meter regionCenterX = (minX + maxX) * Fraction.Of(0.5);
        Meter regionCenterZ = (minZ + maxZ) * Fraction.Of(0.5);
        Meter regionRadius = Meter.Hypot(maxX - regionCenterX, maxZ - regionCenterZ);

        bool hasSpatialWeather = weather.HasSpatialVariationAt(substepMidTime, regionCenterX, regionCenterZ, regionRadius);
        weather.SampleAmbientWindVectorAt(
            regionCenterX, regionCenterZ, maxElevAsl,
            out SpeedMps substepRefWindMps, out _, out _,
            WindSampleMode.InstantGusted, worldTime: substepMidTime);
        SpeedMps synopticWind = SpeedMps.Max(SpeedMps.Zero, substepRefWindMps);

        bool anyRemoved = false;
        Meter stepMaxDepthDelta = Meter.Zero;
        Meter stepMaxRimDelta = Meter.Zero;
        Fraction stepMaxSharpDelta = Fraction.Zero;

        int writeIdx = 0;
        for (int i = 0; i < _entries.Count; i++)
        {
            TrackEntry entry = _entries[i];
            TrackSiteCache site = sites[i];
            if (site.IsEvicted)
            {
                _entries[writeIdx] = entry;
                sites[writeIdx] = site;
                writeIdx++;
                continue;
            }
            SnowTrackStamp t = entry.Stamp;
            Meter origDepth = t.DepthMeters;
            Meter origRim = t.RimHeightMeters;
            Fraction origSharp = t.EdgeSharpnessFrac;
            Meter depth = origDepth;
            Meter rim = origRim;
            Fraction sharpness = origSharp;

            RockiesWeatherSample trackWeather = weather.SampleAt(
                t.XMeters, t.ZMeters, site.ElevAslMeters, substepMidTime,
                site.SunNormalXFrac, site.SunNormalYFrac, site.SunNormalZFrac);
            PrecipRateMmPerHour precipRate = trackWeather.PrecipRateMmPerHour;
            Fraction rhFrac = trackWeather.RelativeHumidityFrac.Limit01();
            Fraction graupelFrac = trackWeather.GraupelFrac.Limit01();
            TempC airTempC = extraTempOffsetC == Fraction.Zero
                ? trackWeather.AirTempC
                : TempC.C(Fraction.Max(Fraction.Of(-273.15), trackWeather.AirTempC.Celsius() + extraTempOffsetC));

            Meter baseLocalSnowDepth = site.IsSubmergedInOpenWater
                ? Meter.Zero
                : SnowpackPhysics.ComputeAuthoritativeUnclippedSnowDepthMeters(
                    terrain, weather, t.XMeters, t.ZMeters, site.ElevAslMeters,
                    site.SunNormalXFrac, site.SunNormalYFrac, site.SunNormalZFrac, site.CanopyShadeFrac);

            Meter localSnowDepth;
            if (baseLocalSnowDepth < MinEffectiveSnowDepthMeters)
            {
                localSnowDepth = Meter.Zero;
            }
            else
            {
                // Lazily capture the flat base snow depth when omitted at stamp time so local
                // drift/tree-well ratios (e.g., deep lee-drift postholes) are preserved across Step calls.
                if (entry.StampBaseSnowDepthMeters < Meter.Zero)
                    entry.StampBaseSnowDepthMeters = baseLocalSnowDepth;
                Fraction stampRatio = (entry.StampSnowDepthMeters / Meter.Max(entry.StampBaseSnowDepthMeters, MinEffectiveSnowDepthMeters))
                    .LimitTo(Fraction.Of(0.20), Fraction.Of(2.20));
                localSnowDepth = baseLocalSnowDepth * stampRatio;
                if (depth > localSnowDepth)
                {
                    Fraction topoDrift = SnowpackPhysics.ComputeTopographicDriftMultiplierFrac(
                        terrain, weather, t.XMeters, t.ZMeters, site.CanopyShadeFrac);
                    localSnowDepth = Meter.Max(
                        localSnowDepth,
                        baseLocalSnowDepth * topoDrift.LimitTo(Fraction.Of(0.20), Fraction.Of(2.20)));
                }
            }

            // 1. Fresh dendritic snowfall and graupel infill (Hedstrom & Pomeroy 1998).
            if (precipRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
            {
                Fraction rainFrac = RockiesWeatherModel.ComputeRainFrac(airTempC, rhFrac);
                Fraction nonGraupel = (Fraction.One - graupelFrac).Limit01();
                PrecipRateMmPerHour dendriticSnowRate = precipRate * (nonGraupel * (Fraction.One - rainFrac).Limit01()) * site.SnowThroughfallFrac;
                PrecipRateMmPerHour graupelRate = precipRate * graupelFrac * site.SnowThroughfallFrac;

                Meter dhFallCavity = Meter.Zero;
                Meter dhFallRim = Meter.Zero;
                if (dendriticSnowRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
                {
                    Fraction rhoNewVal = FreshDensityBaseKgPerM3.KgPerM3()
                        + FreshDensityGainKgPerM3.KgPerM3()
                        * (airTempC.LimitTo(TempC.C(-60.0), TempC.C(5.0)).Celsius() / FreshDensityScaleTempC).Exp();
                    DensityKgPerM3 rhoNew = DensityKgPerM3.KgPerM3(rhoNewVal)
                        .LimitTo(FreshDensityMinKgPerM3, FreshDensityMaxKgPerM3);
                    Meter dhDendritic = dendriticSnowRate.WaterEquivalentOver(dtSeconds) * (WaterDensityKgPerM3 / rhoNew);
                    dhFallCavity += dhDendritic * SnowfallCavityCatchFactor;
                    dhFallRim += dhDendritic * SnowfallRimBurialFactor;
                }

                if (graupelRate > PrecipRateMmPerHour.MmPerHour(Fraction.Of(1e-6)))
                {
                    Meter dhGraupel = graupelRate.WaterEquivalentOver(dtSeconds) * (WaterDensityKgPerM3 / GraupelInfillDensityKgPerM3);
                    dhFallCavity += dhGraupel * GraupelCavityCatchFactor;
                    dhFallRim += dhGraupel * SnowfallRimBurialFactor;
                }

                if (dhFallCavity > Meter.Zero)
                {
                    depth = Meter.Max(Meter.Zero, depth - dhFallCavity);
                    rim = Meter.Max(Meter.Zero, rim - dhFallRim);
                    sharpness *= (-(dhFallCavity / SnowfallSharpnessScaleMeters)).Exp();
                }
            }

            // 2. Wind-driven blowing-snow drift infill (Li & Pomeroy 1997; Pomeroy & Gray 1990; Tabler 2003).
            if (localSnowDepth > MinDriftSupplySnowDepthMeters)
            {
                SpeedMps blowingThresh = PrecipitationPhysics.ComputeBlowingSnowThresholdMps(airTempC);
                // Only skip RockiesWindField when even maximum terrain speedup + katabatic drainage cannot reach threshold.
                SpeedMps maxPossibleLocalWind = synopticWind * MaxSynopticTerrainSpeedupUpperBound + MaxThermalSlopeWindUpperBoundMps;
                if (hasSpatialWeather || maxPossibleLocalWind > blowingThresh)
                {
                    weather.SampleAmbientWindVectorAt(
                        t.XMeters, t.ZMeters, site.ElevAslMeters,
                        out SpeedMps ambWindMps, out Fraction ambWindDirX, out Fraction ambWindDirZ,
                        WindSampleMode.InstantGusted, worldTime: substepMidTime);
                    LocalWindSample localWind = RockiesWindField.SampleAtPrecomputedForcing(
                        terrain,
                        t.XMeters,
                        t.ZMeters,
                        ambWindMps,
                        ambWindDirX,
                        ambWindDirZ,
                        airTempC,
                        trackWeather.SolarRadiationWPerM2,
                        trackWeather.CloudCoverFrac,
                        site.CanopyShadeFrac);
                    if (localWind.SpeedMps > blowingThresh)
                    {
                        SpeedMps windExcess = localWind.SpeedMps - blowingThresh;
                        Fraction excessRatio = windExcess / DriftExcessRefMps;
                        Meter dhDrift = DriftCavityTrapMps * dtSeconds * (excessRatio * excessRatio * excessRatio);
                        depth = Meter.Max(Meter.Zero, depth - dhDrift);
                        rim = Meter.Max(Meter.Zero, rim - dhDrift * DriftRimScourFactor);
                        sharpness *= (-(dhDrift / DriftSharpnessScaleMeters)).Exp();
                    }
                }
            }

            // 3. Thermal and radiative melt ablation (Hock 1999, 2003; Colbeck 1982).
            if (airTempC > TempC.C(0.0))
            {
                IrradianceWPerM2 slopeSolar = trackWeather.SolarRadiationWPerM2;
                Fraction canopyTrans = Fraction.One - (Fraction.One - CanopySolarTransmittanceFrac) * site.CanopyShadeFrac;
                IrradianceWPerM2 effectiveSolar = slopeSolar * canopyTrans;
                PrecipRateMmPerHour meltSwe = PrecipRateMmPerHour.MmPerHour(
                    (TempMeltFactorMmPerDayC + RadMeltFactorMmPerDayCWPerM2 * effectiveSolar.WPerM2())
                    * airTempC.Celsius() / Fraction.Of(24.0));
                DensityKgPerM3 trackDensity = DensityKgPerM3.Max(FreshDensityMinKgPerM3, t.SnowDensityKgPerM3);
                Meter dhMelt = meltSwe.WaterEquivalentOver(dtSeconds) * (WaterDensityKgPerM3 / trackDensity);
                rim = Meter.Max(Meter.Zero, rim - dhMelt * MeltRimEnhancementFactor);
                depth = Meter.Max(Meter.Zero, depth - dhMelt * MeltCavityFactor);
                sharpness *= (-(dhMelt / MeltSharpnessScaleMeters)).Exp();
            }

            if (depth > localSnowDepth)
                depth = localSnowDepth;
            if (localSnowDepth < MinEffectiveSnowDepthMeters)
                rim = Meter.Zero;

            // 4. Curvature vapor-diffusion rounding (Kelvin curvature law: Colbeck 1982; Kaempfer & Plapp 2009).
            Fraction iceTemp = airTempC.LimitTo(TempC.C(-60.0), TempC.C(0.0)).Celsius();
            Fraction vaporPressureRatio = ((Fraction.Of(21.875) * iceTemp) / (iceTemp + Fraction.Of(265.5))).Exp();
            Fraction vaporRoundingStep = vaporPressureRatio * (dtSeconds / VaporRoundingTimeScaleSeconds);
            sharpness = (sharpness * (-vaporRoundingStep).Exp()).Limit01();
            rim *= (-VaporRoundingRimSlumpFrac * vaporRoundingStep).Exp();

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

            entry.Stamp = t with
            {
                DepthMeters = depth,
                RimHeightMeters = rim,
                EdgeSharpnessFrac = sharpness,
            };
            _entries[writeIdx] = entry;
            sites[writeIdx] = site;
            writeIdx++;
        }

        if (anyRemoved)
            _entries.RemoveRange(writeIdx, _entries.Count - writeIdx);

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

        return anyRemoved;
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
            if (_entries.Count == 0)
                return;

            Fraction radiusSq = radiusMeters.Meters() * radiusMeters.Meters();
            GetBucketBounds(centerXMeters, centerZMeters, radiusMeters, out int minBx, out int maxBx, out int minBz, out int maxBz);

            long bucketSpanX = (long)maxBx - minBx + 1L;
            long bucketSpanZ = (long)maxBz - minBz + 1L;
            if (bucketSpanX > _entries.Count || bucketSpanZ > _entries.Count || bucketSpanX * bucketSpanZ > _entries.Count)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    SnowTrackStamp t = _entries[i].Stamp;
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
                        SnowTrackStamp t = _entries[list[i]].Stamp;
                        Fraction dx = (t.XMeters - centerXMeters).Meters();
                        Fraction dz = (t.ZMeters - centerZMeters).Meters();
                        if (dx * dx + dz * dz <= radiusSq)
                            destination.Add(t);
                    }
                }
            }
        }
    }

    private int FindMergeIndexLocked(Meter xMeters, Meter zMeters)
    {
        Fraction radiusSq = MergeTrackRadiusMeters.Meters() * MergeTrackRadiusMeters.Meters();
        GetBucketBounds(xMeters, zMeters, MergeTrackRadiusMeters, out int minBx, out int maxBx, out int minBz, out int maxBz);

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
                    SnowTrackStamp t = _entries[idx].Stamp;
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

    private void EvictOldestTrackLocked()
    {
        int oldestIdx = 0;
        WorldSeconds oldestTime = _entries[0].Stamp.StampedAtWorldSeconds;
        for (int i = 1; i < _entries.Count; i++)
        {
            WorldSeconds stampTime = _entries[i].Stamp.StampedAtWorldSeconds;
            if (stampTime < oldestTime)
            {
                oldestTime = stampTime;
                oldestIdx = i;
            }
        }

        // O(1) swap-remove with incremental bucket update (avoids O(N + B) full bucket rebuild per footstep).
        int lastIdx = _entries.Count - 1;
        SnowTrackStamp evicted = _entries[oldestIdx].Stamp;
        RemoveFromBucketLocked(oldestIdx, evicted.XMeters, evicted.ZMeters);

        if (oldestIdx != lastIdx)
        {
            TrackEntry moved = _entries[lastIdx];
            _entries[oldestIdx] = moved;
            ReplaceBucketIndexLocked(lastIdx, oldestIdx, moved.Stamp.XMeters, moved.Stamp.ZMeters);
        }

        _entries.RemoveAt(lastIdx);
    }

    private void AddToBucketLocked(int trackIdx, Meter xMeters, Meter zMeters)
    {
        long key = BucketKey(BucketCoord(xMeters), BucketCoord(zMeters));
        if (!_buckets.TryGetValue(key, out List<int>? list) || list is null)
        {
            list = new List<int>(8);
            _buckets[key] = list;
        }
        list.Add(trackIdx);
    }

    private void RemoveFromBucketLocked(int trackIdx, Meter xMeters, Meter zMeters)
    {
        long key = BucketKey(BucketCoord(xMeters), BucketCoord(zMeters));
        if (!_buckets.TryGetValue(key, out List<int>? list) || list is null)
            return;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == trackIdx)
            {
                int last = list.Count - 1;
                list[i] = list[last];
                list.RemoveAt(last);
                break;
            }
        }
        if (list.Count == 0)
            _buckets.Remove(key);
    }

    private void ReplaceBucketIndexLocked(int oldIdx, int newIdx, Meter xMeters, Meter zMeters)
    {
        long key = BucketKey(BucketCoord(xMeters), BucketCoord(zMeters));
        if (!_buckets.TryGetValue(key, out List<int>? list) || list is null)
            return;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == oldIdx)
            {
                list[i] = newIdx;
                return;
            }
        }
    }

    private void RebuildBucketsLocked()
    {
        // Clear dictionary completely so empty buckets never accumulate across long walks.
        _buckets.Clear();
        for (int i = 0; i < _entries.Count; i++)
            AddToBucketLocked(i, _entries[i].Stamp.XMeters, _entries[i].Stamp.ZMeters);
    }

    private static void GetBucketBounds(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter radiusMeters,
        out int minBx,
        out int maxBx,
        out int minBz,
        out int maxBz)
    {
        minBx = BucketCoord(centerXMeters - radiusMeters);
        maxBx = BucketCoord(centerXMeters + radiusMeters);
        minBz = BucketCoord(centerZMeters - radiusMeters);
        maxBz = BucketCoord(centerZMeters + radiusMeters);
    }

    private static int BucketCoord(Meter coordMeters) => (coordMeters / BucketSizeMeters).FloorToInt();

    private static long BucketKey(int bx, int bz) => ((long)bx << 32) | (uint)bz;
}
