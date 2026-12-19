using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Controls obstacle source precedence when collecting nearby micro-shelter geometry.
/// </summary>
public enum ObstacleSourcePreference
{
    /// <summary>Read committed <see cref="WorldCellStore"/> features without mutating cells; fall back to resident ecohydrology cells.</summary>
    WorldFeaturesFirst = 0,
    /// <summary>Materialize and project live ecohydrology cell trees/shrubs/logs first, then append non-eco features from optional <see cref="WorldCellStore"/>.</summary>
    EcoCellsFirst = 1,
}

/// <summary>
/// Physical dimensions, optical porosity, and surface albedo of one micro-scale
/// terrain or vegetation obstacle (boulder, overhang, log, tree, shrub, or snowbank).
/// Local length axis lies along (+cos(YawRadians), -sin(YawRadians)) and local width axis
/// lies along (+sin(YawRadians), +cos(YawRadians)) in world (+X East, +Z South) coordinates.
/// </summary>
public readonly record struct MicroObstacle
{
    public Meter CenterXMeters { get; }
    public Meter CenterZMeters { get; }
    public Meter BaseElevMeters { get; }
    public Meter WidthMeters { get; }
    public Meter LengthMeters { get; }
    public Meter HeightMeters { get; }
    public AngleRad YawRadians { get; }
    public Fraction PorosityFrac { get; }
    public Fraction AlbedoFrac { get; }
    public bool IsTreeCanopy { get; }

    public MicroObstacle(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter baseElevMeters,
        Meter widthMeters,
        Meter lengthMeters,
        Meter heightMeters,
        AngleRad yawRadians,
        Fraction porosityFrac,
        Fraction albedoFrac,
        bool isTreeCanopy = false)
    {
        CenterXMeters = centerXMeters;
        CenterZMeters = centerZMeters;
        BaseElevMeters = baseElevMeters;
        WidthMeters = widthMeters;
        LengthMeters = lengthMeters;
        HeightMeters = heightMeters;
        YawRadians = yawRadians;
        PorosityFrac = porosityFrac.Limit01();
        AlbedoFrac = albedoFrac.Limit01();
        IsTreeCanopy = isTreeCanopy;
    }
}

/// <summary>
/// Micro-scale obstacle-perturbed wind, wake turbulence, convective uplift, direct sun
/// transmission, sky-view factor, and reflected solar gain at a survivor's position.
/// </summary>
public readonly record struct MicroShelterSample(
    SpeedMps MeanWindSpeedMps,
    SpeedMps WindXMps,
    SpeedMps WindZMps,
    Fraction TurbulenceIntensityFrac,
    SpeedMps EffectiveConvectiveWindMps,
    Fraction DirectSunTransmitFrac,
    Fraction SkyViewFactorFrac,
    Fraction ReflectedSolarGainFrac,
    bool IsInLeePocket,
    bool IsInWrapAroundJet,
    bool IsShadedByObstacle);

/// <summary>
/// Micro-scale obstacle wind shelter, horseshoe wrap-around jets, wake turbulence,
/// convective velocity uplift, and horizon solar shading/reflection grounded in:
/// - Hunt, Abell, Peterka &amp; Woo (1978, J. Fluid Mech. 86) bluff-body wake and corner speedup
/// - Martinuzzi &amp; Tropea (1993, ASME J. Fluids Eng. 115) aspect-dependent cavity reattachment X_R/H
/// - Oke (1987) boundary-layer obstacle flow, stagnation cushion, and lateral jet deflection
/// - Heisler &amp; DeWalle (1988), Wang &amp; Takle (1995-1997), and Cleugh (1998) porous vs. solid windbreaks
/// - Fanger &amp; Melikov (1988, ASHRAE 55 / ISO 7730) and Yu et al. (2020) turbulence-amplified convection
/// - Dozier &amp; Frew (1990, IEEE TGRS 28) azimuthal horizon shading, sky-view factor V_d, and terrain reflection C_t
/// </summary>
public static class MicroShelterField
{
    public static readonly Fraction AmbientTurbulenceBase = Fraction.Of(0.12);
    private static readonly Fraction ConvectiveTurbulenceGain = Fraction.Of(1.15);
    private static readonly Fraction MinWindShelterFloor = Fraction.Of(0.15);
    private static readonly Fraction MaxWrapSpeedupCap = Fraction.Of(1.45);
    private static readonly Fraction MaxTurbulenceIntensity = Fraction.Of(0.58);
    private static readonly Fraction MinSkyViewFactor = Fraction.Of(0.15);
    private const int HorizonSectorCount = 16;
    private static readonly Fraction HorizonSectorCountFrac = Fraction.Of(HorizonSectorCount);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly AngleRad MaxHorizonElevRad = AngleRad.Pi * Fraction.Of(0.48);
    private static readonly AngleRad SectorWidthRad = AngleRad.TwoPi / HorizonSectorCountFrac;
    private static readonly Meter MinBodyHeightMeters = Meter.Create(0.25);
    private static readonly Meter MinObstacleDimensionMeters = Meter.Create(0.02);
    private static readonly Meter MinEffectiveSpanMeters = Meter.Create(0.20);
    private static readonly Meter MinEdgeDistMeters = Meter.Create(0.25);
    private static readonly Meter MaxObstacleHalfLengthMeters = Meter.Create(12.0); // Covers up to 24 m fallen logs crossing cell seams
    private static readonly Meter SnowbankRiseThresholdMeters = Meter.Create(0.35);
    private static readonly Meter SnowCoveredDepthThresholdMeters = Meter.Create(0.05);

    private static readonly Meter[] SnowbankRingRadiiMeters = { Meter.Create(4.0), Meter.Create(10.0) };
    private static readonly Meter[] SnowbankRingWidthsMeters = { Meter.Create(3.2), Meter.Create(6.8) };

    /// <summary>
    /// Evaluates micro-scale wind speed/deflection, wake turbulence, convective effective wind,
    /// direct beam sun transmission, Dozier &amp; Frew (1990) sky-view factor, and reflected solar
    /// gain at (<paramref name="queryXMeters"/>, <paramref name="queryYMeters"/>, <paramref name="queryZMeters"/>).
    /// </summary>
    public static MicroShelterSample Evaluate(
        Meter queryXMeters,
        Meter queryYMeters,
        Meter queryZMeters,
        Meter bodyHeightMeters,
        LocalWindSample ambientWind,
        Fraction sunDirX,
        Fraction sunDirY,
        Fraction sunDirZ,
        IReadOnlyList<MicroObstacle> obstacles,
        bool skipTreeCanopyWind = false)
    {
        Meter bodyH = Meter.Max(MinBodyHeightMeters, bodyHeightMeters);
        Meter queryMidY = queryYMeters + bodyH * HalfFrac;

        Fraction ambX = ambientWind.WindXMps.Mps();
        Fraction ambZ = ambientWind.WindZMps.Mps();
        Fraction ambSpeed = (ambX * ambX + ambZ * ambZ).Sqrt();
        if (ambSpeed < Fraction.Of(1e-6))
        {
            Fraction scalarSpeed = Fraction.Max(Fraction.Zero, ambientWind.SpeedMps.Mps());
            ambX = scalarSpeed * ambientWind.WindAzimuthRadians.Sin();
            ambZ = scalarSpeed * (-ambientWind.WindAzimuthRadians.Cos());
            ambSpeed = scalarSpeed;
        }

        Fraction uX = Fraction.One;
        Fraction uZ = Fraction.Zero;
        if (ambSpeed > Fraction.Of(1e-6))
        {
            uX = ambX / ambSpeed;
            uZ = ambZ / ambSpeed;
        }
        Fraction lX = -uZ;
        Fraction lZ = uX;

        Fraction sunLen = (sunDirX * sunDirX + sunDirY * sunDirY + sunDirZ * sunDirZ).Sqrt();
        Fraction sunX = Fraction.Zero;
        Fraction sunY = Fraction.Of(-1.0);
        Fraction sunZ = Fraction.Zero;
        Fraction sunHorizLen = Fraction.Zero;
        Fraction sunHorizX = Fraction.One;
        Fraction sunHorizZ = Fraction.Zero;
        bool sunAboveHorizon = false;
        if (sunLen > Fraction.Of(1e-6))
        {
            sunX = sunDirX / sunLen;
            sunY = sunDirY / sunLen;
            sunZ = sunDirZ / sunLen;
            sunHorizLen = (sunX * sunX + sunZ * sunZ).Sqrt();
            sunAboveHorizon = sunY > Fraction.Zero;
            if (sunHorizLen > Fraction.Of(1e-6))
            {
                sunHorizX = sunX / sunHorizLen;
                sunHorizZ = sunZ / sunHorizLen;
            }
        }

        Fraction prodShelter = Fraction.One;
        Fraction maxWrapSpeedup = Fraction.One;
        Fraction deflectLateralAccum = Fraction.Zero;
        Fraction deflectWeightSum = Fraction.Zero;
        Fraction maxExcessTu = Fraction.Zero;
        Fraction sumSqExcessTu = Fraction.Zero;
        bool isInLeePocket = false;
        bool isInWrapAroundJet = false;

        Fraction directSunTransmit = sunAboveHorizon ? Fraction.One : Fraction.Zero;
        Span<AngleRad> sectorMaxHorizon = stackalloc AngleRad[HorizonSectorCount];
        Span<Fraction> sectorAlbedoLit = stackalloc Fraction[HorizonSectorCount];
        sectorMaxHorizon.Clear();
        sectorAlbedoLit.Clear();

        if (obstacles != null && obstacles.Count > 0)
        {
            for (int i = 0; i < obstacles.Count; i++)
            {
                MicroObstacle obs = obstacles[i];
                if (obs.WidthMeters <= MinObstacleDimensionMeters
                    || obs.LengthMeters <= MinObstacleDimensionMeters
                    || obs.HeightMeters <= MinObstacleDimensionMeters)
                    continue;

                Fraction porosity = obs.PorosityFrac.Limit01();
                Fraction albedo = obs.AlbedoFrac.Limit01();

                Fraction cosYaw = obs.YawRadians.Cos();
                Fraction sinYaw = obs.YawRadians.Sin();
                Fraction axX = cosYaw;
                Fraction axZ = -sinYaw;
                Fraction azX = sinYaw;
                Fraction azZ = cosYaw;

                if (ambSpeed > Fraction.Of(1e-4) && porosity < Fraction.Of(0.999) && !(skipTreeCanopyWind && obs.IsTreeCanopy))
                {
                    EvaluateObstacleWind(
                        queryXMeters, queryYMeters, queryZMeters, bodyH,
                        uX, uZ, lX, lZ,
                        obs.CenterXMeters, obs.CenterZMeters, obs.BaseElevMeters,
                        obs.WidthMeters, obs.LengthMeters, obs.HeightMeters,
                        axX, axZ, azX, azZ, porosity,
                        ref prodShelter,
                        ref maxWrapSpeedup,
                        ref deflectLateralAccum,
                        ref deflectWeightSum,
                        ref maxExcessTu,
                        ref sumSqExcessTu,
                        ref isInLeePocket,
                        ref isInWrapAroundJet);
                }

                EvaluateObstacleRadiation(
                    queryXMeters, queryMidY, queryZMeters,
                    sunX, sunY, sunZ, sunHorizLen, sunHorizX, sunHorizZ, sunAboveHorizon,
                    obs.CenterXMeters, obs.CenterZMeters, obs.BaseElevMeters,
                    obs.WidthMeters, obs.LengthMeters, obs.HeightMeters,
                    axX, axZ, azX, azZ, porosity, albedo,
                    ref directSunTransmit,
                    sectorMaxHorizon,
                    sectorAlbedoLit);
            }
        }

        Fraction shelterFactor = Fraction.Max(MinWindShelterFloor, prodShelter);
        Fraction wrapFactor = Fraction.Min(MaxWrapSpeedupCap, maxWrapSpeedup);
        Fraction speedScale = Fraction.Max(MinWindShelterFloor, shelterFactor * wrapFactor);
        Fraction meanSpeed = ambSpeed * speedScale;

        Fraction dirLat = deflectWeightSum > Fraction.Of(1e-6)
            ? deflectLateralAccum / (Fraction.One + deflectWeightSum)
            : Fraction.Zero;
        Fraction outDirX = uX + dirLat * lX;
        Fraction outDirZ = uZ + dirLat * lZ;
        Fraction outDirLen = (outDirX * outDirX + outDirZ * outDirZ).Sqrt();
        if (outDirLen > Fraction.Of(1e-6))
        {
            outDirX = outDirX / outDirLen;
            outDirZ = outDirZ / outDirLen;
        }
        else
        {
            outDirX = uX;
            outDirZ = uZ;
        }

        Fraction rssExcessTu = sumSqExcessTu.Sqrt();
        Fraction combinedExcessTu = Fraction.Min(
            MaxTurbulenceIntensity - AmbientTurbulenceBase,
            Fraction.Max(maxExcessTu, Fraction.Of(0.70) * rssExcessTu));
        Fraction tu = ambSpeed > Fraction.Of(1e-4)
            ? (AmbientTurbulenceBase + combinedExcessTu).LimitTo(AmbientTurbulenceBase, MaxTurbulenceIntensity)
            : AmbientTurbulenceBase;

        Fraction excessTu = Fraction.Max(Fraction.Zero, tu - AmbientTurbulenceBase);
        Fraction effectiveConvectiveSpeed = meanSpeed * (Fraction.One + ConvectiveTurbulenceGain * excessTu);

        // Dozier & Frew (1990) discrete azimuthal horizon sky-view factor V_d = (1/N) sum cos^2(H_i).
        Fraction skyViewSum = Fraction.Zero;
        Fraction reflectedSum = Fraction.Zero;
        for (int s = 0; s < HorizonSectorCount; s++)
        {
            Fraction c = sectorMaxHorizon[s].Cos();
            Fraction cosSq = c * c;
            skyViewSum = skyViewSum + cosSq;
            if (sunAboveHorizon)
                reflectedSum = reflectedSum + (Fraction.One - cosSq) * sectorAlbedoLit[s];
        }
        Fraction skyViewFactor = (skyViewSum / HorizonSectorCountFrac).LimitTo(MinSkyViewFactor, Fraction.One);
        Fraction reflectedGain = sunAboveHorizon
            ? (reflectedSum / HorizonSectorCountFrac).LimitTo(Fraction.Zero, Fraction.Of(0.85))
            : Fraction.Zero;

        bool isShaded = sunAboveHorizon && directSunTransmit < Fraction.Of(0.85);

        return new MicroShelterSample(
            MeanWindSpeedMps: SpeedMps.Mps(meanSpeed),
            WindXMps: SpeedMps.Mps(meanSpeed * outDirX),
            WindZMps: SpeedMps.Mps(meanSpeed * outDirZ),
            TurbulenceIntensityFrac: tu,
            EffectiveConvectiveWindMps: SpeedMps.Mps(effectiveConvectiveSpeed),
            DirectSunTransmitFrac: directSunTransmit.Limit01(),
            SkyViewFactorFrac: skyViewFactor,
            ReflectedSolarGainFrac: reflectedGain,
            IsInLeePocket: isInLeePocket,
            IsInWrapAroundJet: isInWrapAroundJet,
            IsShadedByObstacle: isShaded);
    }

    /// <summary>
    /// Collects nearby committed <see cref="WorldFeature"/> obstacles plus 8 terrain/snowbank mounds
    /// around (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>) without mutating <paramref name="cells"/>.
    /// </summary>
    public static void CollectWorldObstacles(
        TerrainField terrain,
        WorldCellStore cells,
        RockiesWeatherModel weather,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination)
    {
        if (cells is null) throw new ArgumentNullException(nameof(cells));
        CollectObstacles(terrain, cells, weather, centerXMeters, centerZMeters, searchRadiusMeters, destination, ObstacleSourcePreference.WorldFeaturesFirst);
    }

    /// <summary>
    /// Forecast-aware overload of <see cref="CollectWorldObstacles(TerrainField, WorldCellStore, RockiesWeatherModel, Meter, Meter, Meter, List{MicroObstacle})"/>
    /// evaluating snowbank mound heights against an uncommitted <paramref name="forecast"/> snapshot.
    /// </summary>
    internal static void CollectWorldObstacles(
        TerrainField terrain,
        WorldCellStore cells,
        RockiesWeatherModel weather,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination)
    {
        if (cells is null) throw new ArgumentNullException(nameof(cells));
        CollectObstaclesCore(
            terrain, cells, weather, in forecast,
            centerXMeters, centerZMeters, searchRadiusMeters, destination,
            ObstacleSourcePreference.WorldFeaturesFirst);
    }

    /// <summary>
    /// Collects micro-shelter obstacles directly from <see cref="TerrainField.GetCellFeatures"/>
    /// (history-grown trees, shrubs, and fallen logs), optional committed fixture cells, and snowbanks.
    /// </summary>
    public static void CollectCellObstacles(
        TerrainField terrain,
        WorldCellStore? cells,
        RockiesWeatherModel weather,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination)
        => CollectObstacles(terrain, cells, weather, centerXMeters, centerZMeters, searchRadiusMeters, destination, ObstacleSourcePreference.EcoCellsFirst);

    /// <summary>
    /// Unified obstacle collector supporting explicit <see cref="ObstacleSourcePreference"/> and
    /// 24 m cell-border padding (<c>2 * MaxObstacleHalfLengthMeters</c>) with obstacle half-extent
    /// reach culling for full-length fallen logs indexed by butt-end origin.
    /// </summary>
    public static void CollectObstacles(
        TerrainField terrain,
        WorldCellStore? cells,
        RockiesWeatherModel weather,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination,
        ObstacleSourcePreference sourcePreference = ObstacleSourcePreference.WorldFeaturesFirst)
    {
        if (weather is null) throw new ArgumentNullException(nameof(weather));
        RockiesWeatherModel.WeatherForecastHandle current = weather.CaptureCurrentForecast();
        CollectObstaclesCore(
            terrain, cells, weather, in current,
            centerXMeters, centerZMeters, searchRadiusMeters, destination, sourcePreference);
    }

    private static void CollectObstaclesCore(
        TerrainField terrain,
        WorldCellStore? cells,
        RockiesWeatherModel weather,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination,
        ObstacleSourcePreference sourcePreference)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        if (weather is null) throw new ArgumentNullException(nameof(weather));
        if (destination is null) throw new ArgumentNullException(nameof(destination));

        destination.Clear();
        if (searchRadiusMeters <= Meter.Zero)
            return;

        Fraction searchRadiusM = searchRadiusMeters.Meters();
        Meter maxReachPadMeters = MaxObstacleHalfLengthMeters * Fraction.Of(2.0);
        Fraction coarseRadius = searchRadiusM + maxReachPadMeters.Meters();
        Fraction coarseSq = coarseRadius * coarseRadius;

        Meter pad = searchRadiusMeters + maxReachPadMeters;
        int minSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerXMeters - pad);
        int maxSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerXMeters + pad);
        int minSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerZMeters - pad);
        int maxSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerZMeters + pad);

        bool preferEco = sourcePreference == ObstacleSourcePreference.EcoCellsFirst;

        for (int subZ = minSubZ; subZ <= maxSubZ; subZ++)
        {
            for (int subX = minSubX; subX <= maxSubX; subX++)
            {
                CellState? cell = null;
                bool hasCell = cells is not null
                    && cells.TryGet(new CellCoord(subX, subZ), out cell)
                    && cell is not null;

                if (preferEco)
                {
                    EcoCellFeaturesView eco = terrain.GetCellFeatures(subX, subZ);
                    AppendEcoCellObstacles(terrain, in eco, centerXMeters, centerZMeters, searchRadiusM, destination);
                    if (hasCell)
                        AppendCellFeatures(terrain, cell!, centerXMeters, centerZMeters, searchRadiusM, coarseSq, skipEcoFeatures: true, destination);
                }
                else if (hasCell)
                {
                    AppendCellFeatures(terrain, cell!, centerXMeters, centerZMeters, searchRadiusM, coarseSq, skipEcoFeatures: false, destination);
                }
                else if (terrain.HasEcohydrologyCell(subX, subZ))
                {
                    EcoCellFeaturesView eco = terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: false);
                    AppendEcoCellObstacles(terrain, in eco, centerXMeters, centerZMeters, searchRadiusM, destination);
                }
            }
        }

        AppendSnowbankMoundObstacles(terrain, weather, in forecast, centerXMeters, centerZMeters, searchRadiusMeters, destination);
    }

    private static void AppendCellFeatures(
        TerrainField terrain,
        CellState cell,
        Meter centerXMeters,
        Meter centerZMeters,
        Fraction searchRadiusM,
        Fraction coarseSq,
        bool skipEcoFeatures,
        List<MicroObstacle> destination)
    {
        IReadOnlyList<WorldFeature> features = cell.Features;
        for (int i = 0; i < features.Count; i++)
        {
            WorldFeature f = features[i];
            if (skipEcoFeatures && f.EcoStableId != 0UL)
                continue;
            Fraction dx = (f.XMeters - centerXMeters).Meters();
            Fraction dz = (f.ZMeters - centerZMeters).Meters();
            if (dx * dx + dz * dz > coarseSq)
                continue;
            AppendFeatureObstacles(terrain, f, centerXMeters, centerZMeters, searchRadiusM, destination);
        }
    }

    private static void AppendEcoCellObstacles(
        TerrainField terrain,
        in EcoCellFeaturesView eco,
        Meter centerXMeters,
        Meter centerZMeters,
        Fraction searchRadiusM,
        List<MicroObstacle> destination)
    {
        ReadOnlySpan<EcoTree> trees = eco.Trees.Span;
        for (int i = 0; i < trees.Length; i++)
        {
            ref readonly EcoTree t = ref trees[i];
            bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
            Meter crownRadius = t.CrownRadiusMeters > Meter.Zero
                ? t.CrownRadiusMeters
                : Meter.Max(MinBodyHeightMeters, t.HeightMeters) * Fraction.Of(0.21);
            if (!IsWithinReach(t.XMeters, t.ZMeters, centerXMeters, centerZMeters, searchRadiusM, crownRadius.Meters()))
                continue;

            AppendTreeObstacles(
                terrain, t.XMeters, t.ZMeters, isConifer,
                t.HeightMeters, crownRadius, t.DeadnessFrac, t.YawRadians, destination);
        }

        ReadOnlySpan<EcoShrubPatch> shrubs = eco.Shrubs.Span;
        for (int i = 0; i < shrubs.Length; i++)
        {
            ref readonly EcoShrubPatch s = ref shrubs[i];
            FeatureObstacleBounds bounds = SnowpackPhysics.GetEcoShrubObstacleBounds(in s);
            if (!IsWithinReach(bounds.CenterXMeters, bounds.CenterZMeters, centerXMeters, centerZMeters, searchRadiusM, bounds.HalfLengthMeters.Meters()))
                continue;

            Meter baseY = terrain.ElevationAt(bounds.CenterXMeters, bounds.CenterZMeters);
            destination.Add(new MicroObstacle(
                bounds.CenterXMeters, bounds.CenterZMeters, baseY,
                bounds.WidthMeters, bounds.LengthMeters, bounds.ExposedHeightMeters,
                bounds.ObsYawRadians, bounds.PorosityFrac, bounds.AlbedoFrac));
        }

        ReadOnlySpan<EcoFallenLog> logs = eco.FallenLogs.Span;
        for (int i = 0; i < logs.Length; i++)
        {
            ref readonly EcoFallenLog lg = ref logs[i];
            FeatureObstacleBounds bounds = SnowpackPhysics.GetEcoFallenLogObstacleBounds(in lg);
            if (!IsWithinReach(bounds.CenterXMeters, bounds.CenterZMeters, centerXMeters, centerZMeters, searchRadiusM, bounds.HalfLengthMeters.Meters()))
                continue;

            Meter baseY = terrain.ElevationAt(bounds.CenterXMeters, bounds.CenterZMeters);
            destination.Add(new MicroObstacle(
                bounds.CenterXMeters, bounds.CenterZMeters, baseY,
                bounds.WidthMeters, bounds.LengthMeters, bounds.ExposedHeightMeters,
                bounds.ObsYawRadians, bounds.PorosityFrac, bounds.AlbedoFrac));
        }
    }

    private static void AppendFeatureObstacles(
        TerrainField terrain,
        WorldFeature f,
        Meter centerXMeters,
        Meter centerZMeters,
        Fraction searchRadiusM,
        List<MicroObstacle> destination)
    {
        switch (f.Kind)
        {
            case FeatureKind.Boulder:
            case FeatureKind.RockOverhang:
            case FeatureKind.DeadfallLog:
            case FeatureKind.BrushPatch:
            {
                if (!SnowpackPhysics.TryGetFeatureObstacleBounds(f, out FeatureObstacleBounds bounds))
                    return;
                Meter halfExtent = Meter.Max(bounds.HalfLengthMeters, bounds.HalfWidthMeters);
                if (!IsWithinReach(bounds.CenterXMeters, bounds.CenterZMeters, centerXMeters, centerZMeters, searchRadiusM, halfExtent.Meters()))
                    return;
                Meter obsBaseY = terrain.ElevationAt(bounds.CenterXMeters, bounds.CenterZMeters);
                destination.Add(new MicroObstacle(
                    bounds.CenterXMeters, bounds.CenterZMeters, obsBaseY,
                    bounds.WidthMeters, bounds.LengthMeters, bounds.ExposedHeightMeters,
                    bounds.ObsYawRadians, bounds.PorosityFrac, bounds.AlbedoFrac));
                break;
            }
            case FeatureKind.ConiferTree:
            case FeatureKind.DeciduousTree:
            {
                bool isConifer = f.Kind == FeatureKind.ConiferTree;
                Meter h = Meter.Max(MinBodyHeightMeters, f.HeightMeters);
                Fraction s = Fraction.Max(Fraction.Of(0.25), f.ScaleFrac);
                Meter crownRadius = f.CrownRadiusMeters > Meter.Zero
                    ? f.CrownRadiusMeters
                    : h * (isConifer ? Fraction.Of(0.21) : Fraction.Of(0.20)) * s;
                if (!IsWithinReach(f.XMeters, f.ZMeters, centerXMeters, centerZMeters, searchRadiusM, crownRadius.Meters()))
                    return;

                AppendTreeObstacles(
                    terrain, f.XMeters, f.ZMeters, isConifer,
                    f.HeightMeters, crownRadius, f.DeadnessFrac.Limit01(), f.YawRadians, destination);
                break;
            }
        }
    }

    private static void AppendTreeObstacles(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        bool isConifer,
        Meter rawHeightMeters,
        Meter crownRadiusMeters,
        Fraction deadnessFrac,
        AngleRad yawRadians,
        List<MicroObstacle> destination)
    {
        Meter h = Meter.Max(MinBodyHeightMeters, rawHeightMeters);
        Meter baseY = terrain.ElevationAt(xMeters, zMeters);
        Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(h);

        if (isConifer)
        {
            Meter trunkDiam = (trunkR * Fraction.Of(1.4)).LimitTo(Meter.Create(0.25), Meter.Create(0.95));
            destination.Add(new MicroObstacle(
                xMeters, zMeters, baseY,
                trunkDiam, trunkDiam, h * Fraction.Of(0.85),
                yawRadians, Fraction.Zero, Fraction.Of(0.16)));

            Fraction boughPorosity = (Fraction.Of(0.42) + Fraction.Of(0.24) * Fraction.Max(Fraction.Zero, deadnessFrac.Limit01() - HalfFrac))
                .LimitTo(Fraction.Of(0.42), Fraction.Of(0.66));
            Meter canopyDiam = (crownRadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(1.8), Meter.Create(5.2));
            Meter canopyH = (h * Fraction.Of(0.72)).LimitTo(Meter.Create(1.6), Meter.Create(8.0));
            destination.Add(new MicroObstacle(
                xMeters, zMeters, baseY + Meter.Create(0.25),
                canopyDiam, canopyDiam, canopyH,
                yawRadians, boughPorosity, Fraction.Of(0.14), isTreeCanopy: true));
        }
        else
        {
            Meter trunkDiam = (trunkR * Fraction.Of(1.2)).LimitTo(Meter.Create(0.20), Meter.Create(0.70));
            destination.Add(new MicroObstacle(
                xMeters, zMeters, baseY,
                trunkDiam, trunkDiam, h * Fraction.Of(0.85),
                yawRadians, Fraction.Zero, Fraction.Of(0.24)));

            Meter crownBaseOffset = Meter.Max(Meter.Create(1.8), h * Fraction.Of(0.36));
            Meter crownDiam = (crownRadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(1.6), Meter.Create(4.8));
            Meter crownH = Meter.Max(Meter.Create(1.2), h - crownBaseOffset);
            destination.Add(new MicroObstacle(
                xMeters, zMeters, baseY + crownBaseOffset,
                crownDiam, crownDiam, crownH,
                yawRadians, Fraction.Of(0.55), Fraction.Of(0.18), isTreeCanopy: true));
        }
    }

    private static void EvaluateObstacleWind(
        Meter qx, Meter qy, Meter qz, Meter bodyH,
        Fraction uX, Fraction uZ, Fraction lX, Fraction lZ,
        Meter obsX, Meter obsZ, Meter obsBaseY, Meter obsW, Meter obsL, Meter obsH,
        Fraction axX, Fraction axZ, Fraction azX, Fraction azZ, Fraction porosity,
        ref Fraction prodShelter,
        ref Fraction maxWrapSpeedup,
        ref Fraction deflectLateralAccum,
        ref Fraction deflectWeightSum,
        ref Fraction maxExcessTu,
        ref Fraction sumSqExcessTu,
        ref bool isInLeePocket,
        ref bool isInWrapAroundJet)
    {
        Meter overlapBot = Meter.Max(qy, obsBaseY);
        Meter overlapTop = Meter.Min(qy + bodyH, obsBaseY + obsH);
        if (overlapTop <= overlapBot)
            return;

        Fraction verticalCover = ((overlapTop - overlapBot) / bodyH).Limit01();
        Fraction heightScaleRatio = (obsH / Meter.Max(MinBodyHeightMeters, bodyH)).Limit01();
        Fraction heightWeight = (verticalCover.Pow(Fraction.Of(1.25)) * (Fraction.Of(0.25) + Fraction.Of(0.75) * heightScaleRatio)).Limit01();
        if (heightWeight <= Fraction.Of(0.01))
            return;

        Meter dx = qx - obsX;
        Meter dz = qz - obsZ;
        Meter alongWind = dx * uX + dz * uZ;
        Meter crossWind = dx * lX + dz * lZ;

        SnowpackPhysics.ProjectOrientedEllipseSpans(
            obsL, obsW, axX, axZ, azX, azZ, uX, uZ, lX, lZ,
            MinEffectiveSpanMeters, out Meter dEff, out Meter wEff);

        Meter absCross = crossWind.Abs();
        Fraction aspectW = wEff / obsH;
        Fraction solidness = Fraction.One - porosity;

        // 1. Upwind stagnation cushion smoothly handing off into interior wake across [-0.40, -0.10] * dEff.
        Meter upwindStart = -dEff * Fraction.Of(0.40) - obsH * Fraction.Of(1.10);
        Meter upwindPeak = -dEff * Fraction.Of(0.40);
        Meter handoffEnd = -dEff * Fraction.Of(0.10);
        if (alongWind > upwindStart && alongWind < handoffEnd && absCross < wEff * Fraction.Of(0.65))
        {
            Fraction axial = alongWind <= upwindPeak
                ? ModelMath.SmoothStep(upwindStart, upwindPeak, alongWind)
                : Fraction.One - ModelMath.SmoothStep(upwindPeak, handoffEnd, alongWind);
            Fraction lat = Fraction.One - ModelMath.SmoothStep(wEff * Fraction.Of(0.35), wEff * Fraction.Of(0.65), absCross);
            Fraction cushionDrop = Fraction.Of(0.36) * (Fraction.Of(0.45) + Fraction.Of(0.55) * solidness) * axial * lat * heightWeight;
            prodShelter = prodShelter * Fraction.Max(Fraction.Of(0.20), Fraction.One - cushionDrop);
        }

        // 2. Lateral wrap-around horseshoe vortex jet (Hunt et al. 1978; Oke 1987).
        Meter jetAlongStart = -obsH * HalfFrac - dEff * Fraction.Of(0.35);
        Meter jetAlongEnd = obsH * Fraction.Of(1.25) + dEff * Fraction.Of(0.35);
        Meter jetInner = wEff * Fraction.Of(0.46);
        Meter jetOuter = wEff * HalfFrac + obsH * Fraction.Of(0.95);
        if (alongWind > jetAlongStart && alongWind < jetAlongEnd && absCross > jetInner && absCross < jetOuter)
        {
            Fraction uAlong = ((alongWind - jetAlongStart) / (jetAlongEnd - jetAlongStart)).Limit01();
            Fraction axialEnv = (Fraction.Pi * uAlong).Sin();
            Meter jetPeakCross = jetInner + obsH * Fraction.Of(0.32);
            Fraction latEnv = absCross <= jetPeakCross
                ? ModelMath.SmoothStep(jetInner, jetPeakCross, absCross)
                : Fraction.One - ModelMath.SmoothStep(jetPeakCross, jetOuter, absCross);

            Fraction jetAmp = Fraction.Of(0.32) * (Fraction.One - Fraction.Of(0.72) * porosity).Limit01() * heightWeight * axialEnv * latEnv;
            Fraction speedup = Fraction.One + jetAmp;
            if (speedup > maxWrapSpeedup)
                maxWrapSpeedup = speedup;

            if (jetAmp >= Fraction.Of(0.14))
                isInWrapAroundJet = true;

            Fraction signCross = crossWind >= Meter.Zero ? Fraction.One : Fraction.Of(-1.0);
            Fraction wrapTurn = ModelMath.Lerp(
                Fraction.Of(0.24),
                Fraction.Of(-0.14),
                ModelMath.SmoothStep(obsH * Fraction.Of(0.05), obsH * Fraction.Of(0.25), alongWind));
            deflectLateralAccum = deflectLateralAccum + signCross * wrapTurn * jetAmp;
            deflectWeightSum = deflectWeightSum + jetAmp;

            Fraction jetExcessTu = Fraction.Of(0.06) * jetAmp / Fraction.Of(0.32);
            maxExcessTu = Fraction.Max(maxExcessTu, jetExcessTu);
            sumSqExcessTu = sumSqExcessTu + jetExcessTu * jetExcessTu;
        }

        // 3. Lee wake shelter & shear turbulence ramping smoothly across [-0.40, -0.10] * dEff.
        if (alongWind > upwindPeak)
        {
            Fraction leeOnset = ModelMath.SmoothStep(upwindPeak, handoffEnd, alongWind);
            Meter leeDist = alongWind - dEff * Fraction.Of(0.35);
            Meter clampedLee = Meter.Max(Meter.Zero, leeDist);
            Fraction dOverH = clampedLee / obsH;
            Meter halfWakeW = wEff * HalfFrac + clampedLee * Fraction.Of(0.12);
            Fraction latEnv = Fraction.One - ModelMath.SmoothStep(halfWakeW * Fraction.Of(0.35), halfWakeW + obsH * Fraction.Of(0.35), absCross);
            if (latEnv <= Fraction.Of(0.005))
                return;

            Fraction bleedFactor = (porosity / Fraction.Of(0.45)).Limit01();
            Fraction openFade = porosity <= HalfFrac
                ? Fraction.One
                : (Fraction.One - (porosity - HalfFrac) / HalfFrac).Limit01();

            ComputeSolidWakeProfile(dOverH, aspectW, out Fraction solidDrop, out Fraction solidExcessTu);
            ComputePorousWakeProfile(dOverH, aspectW, out Fraction porousDrop, out Fraction porousExcessTu);

            Fraction drop = ModelMath.Lerp(solidDrop, porousDrop, bleedFactor) * openFade * latEnv * heightWeight * leeOnset;
            Fraction excessTu = ModelMath.Lerp(solidExcessTu, porousExcessTu, bleedFactor) * openFade * latEnv * heightWeight.Sqrt() * leeOnset;

            prodShelter = prodShelter * Fraction.Max(MinWindShelterFloor, Fraction.One - drop);
            maxExcessTu = Fraction.Max(maxExcessTu, excessTu);
            sumSqExcessTu = sumSqExcessTu + excessTu * excessTu;

            if (drop >= Fraction.Of(0.28))
                isInLeePocket = true;
        }
    }

    private static void ComputeSolidWakeProfile(
        Fraction dOverH,
        Fraction aspectW,
        out Fraction drop,
        out Fraction excessTu)
    {
        Fraction wideT = ((aspectW - Fraction.One) / Fraction.Of(5.0)).Limit01();
        Fraction xr = Fraction.Of(1.5) + Fraction.Of(5.5) * wideT.Pow(Fraction.Of(0.75));
        Fraction recoveryEnd = Fraction.Max(Fraction.Of(4.5), xr * Fraction.Of(1.75));
        Fraction maxDrop = Fraction.Of(0.74) * (Fraction.Of(0.94) + Fraction.Of(0.06) * wideT);

        if (dOverH <= xr)
        {
            Fraction u = dOverH / xr;
            drop = maxDrop * (Fraction.One - Fraction.Of(0.38) * u * u);
        }
        else if (dOverH < recoveryEnd)
        {
            Fraction v = (dOverH - xr) / (recoveryEnd - xr);
            drop = (maxDrop * Fraction.Of(0.62)) * (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, Fraction.One, v));
        }
        else
        {
            drop = Fraction.Zero;
        }

        Fraction tuPeakPos = Fraction.Of(0.95) * xr;
        Fraction tuRise = ModelMath.SmoothStep(Fraction.Of(0.05) * xr, tuPeakPos, dOverH);
        Fraction tuDecay = Fraction.One - ModelMath.SmoothStep(tuPeakPos, recoveryEnd * Fraction.Of(1.25), dOverH);
        Fraction pocketBase = Fraction.Of(0.09) * (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, Fraction.Of(0.55) * xr, dOverH));
        excessTu = (pocketBase + Fraction.Of(0.31) * tuRise * tuDecay).LimitTo(Fraction.Zero, Fraction.Of(0.34));
    }

    private static void ComputePorousWakeProfile(
        Fraction dOverH,
        Fraction aspectW,
        out Fraction drop,
        out Fraction excessTu)
    {
        Fraction wideT = ((aspectW - HalfFrac) / Fraction.Of(2.5)).Limit01();
        Fraction reach = Fraction.Of(10.0) + Fraction.Of(14.0) * wideT;

        if (dOverH >= reach)
        {
            drop = Fraction.Zero;
            excessTu = Fraction.Zero;
            return;
        }

        Fraction peakDist = Fraction.Of(2.8);
        if (dOverH <= peakDist)
        {
            Fraction u = dOverH / peakDist;
            drop = HalfFrac + Fraction.Of(0.07) * ModelMath.SmoothStep(Fraction.Zero, Fraction.One, u);
        }
        else
        {
            Fraction v = (dOverH - peakDist) / (reach - peakDist);
            drop = Fraction.Of(0.57) * (Fraction.One - v).Pow(Fraction.Of(1.35));
        }

        Fraction tuEnv = ModelMath.SmoothStep(Fraction.Zero, Fraction.Of(3.5), dOverH)
            * (Fraction.One - ModelMath.SmoothStep(Fraction.Of(4.0), reach * Fraction.Of(0.95), dOverH));
        excessTu = Fraction.Of(0.065) * tuEnv;
    }

    private static void EvaluateObstacleRadiation(
        Meter qx, Meter queryMidY, Meter qz,
        Fraction sunX, Fraction sunY, Fraction sunZ, Fraction sunHorizLen, Fraction sunHorizX, Fraction sunHorizZ, bool sunAboveHorizon,
        Meter obsX, Meter obsZ, Meter obsBaseY, Meter obsW, Meter obsL, Meter obsH,
        Fraction axX, Fraction axZ, Fraction azX, Fraction azZ, Fraction porosity, Fraction albedo,
        ref Fraction directSunTransmit,
        Span<AngleRad> sectorMaxHorizon,
        Span<Fraction> sectorAlbedoLit)
    {
        Meter obsTopY = obsBaseY + obsH;
        if (obsTopY <= queryMidY)
            return;

        Fraction ox = (obsX - qx).Meters();
        Fraction oz = (obsZ - qz).Meters();
        Fraction distM = (ox * ox + oz * oz).Sqrt();

        Fraction rx;
        Fraction rz;
        Fraction spanT;
        Fraction depthR;
        if (distM < Fraction.Of(1e-4))
        {
            rx = Fraction.One;
            rz = Fraction.Zero;
            spanT = Meter.Max(obsW, obsL).Meters();
            depthR = Meter.Min(obsW, obsL).Meters();
        }
        else
        {
            rx = ox / distM;
            rz = oz / distM;
            SnowpackPhysics.ProjectOrientedEllipseSpans(
                obsL, obsW, axX, axZ, azX, azZ, rx, rz, -rz, rx,
                Meter.Zero, out Meter depthRMeters, out Meter spanTMeters);
            depthR = depthRMeters.Meters();
            spanT = spanTMeters.Meters();
        }

        // Smoothly expand to full overhead 180 deg half-span when standing beneath a canopy or rock overhang.
        Fraction projRadius = HalfFrac * depthR;
        Fraction underCoverFrac = projRadius > Fraction.Of(1e-4)
            ? Fraction.One - ModelMath.SmoothStep(projRadius * Fraction.Of(0.55), projRadius * Fraction.Of(1.15), distM)
            : Fraction.Zero;

        Fraction edgeDist = Fraction.Max(MinEdgeDistMeters.Meters(), distM - Fraction.Of(0.35) * depthR);
        Fraction exteriorElevRad = Fraction.Atan2((obsTopY - queryMidY).Meters(), edgeDist);
        Fraction elevRad = ModelMath.Lerp(exteriorElevRad, MaxHorizonElevRad.Radians(), underCoverFrac);
        Fraction skyOpacity = (Fraction.One - Fraction.Of(0.65) * porosity).Limit01();
        AngleRad effElev = AngleRad.Radians((elevRad * skyOpacity).LimitTo(Fraction.Zero, MaxHorizonElevRad.Radians()));

        Fraction exteriorHalfAz = Fraction.Atan2(HalfFrac * spanT, edgeDist);
        AngleRad halfAzSpan = AngleRad.Radians(ModelMath.Lerp(exteriorHalfAz, Fraction.Pi, underCoverFrac));
        AngleRad centerAz = AngleRad.Atan2(ox, oz).Wrap0To2Pi();

        Fraction faceLit = Fraction.Zero;
        if (sunAboveHorizon)
        {
            Fraction sunDot = (-rx) * sunX + (-rz) * sunZ;
            faceLit = (Fraction.Of(0.18) + Fraction.Of(0.82) * Fraction.Max(Fraction.Zero, sunDot) + Fraction.Of(0.15) * sunY).Limit01();
        }
        Fraction sectorReflect = albedo * faceLit * (Fraction.One - HalfFrac * porosity);
        AngleRad halfSector = SectorWidthRad * HalfFrac;

        for (int s = 0; s < HorizonSectorCount; s++)
        {
            AngleRad sectorAz = SectorWidthRad * (Fraction.Of(s) + HalfFrac);
            AngleRad dAz = WrapAnglePi(sectorAz - centerAz).Abs();
            if (dAz <= halfAzSpan + halfSector)
            {
                if (effElev > sectorMaxHorizon[s])
                {
                    sectorMaxHorizon[s] = effElev;
                    sectorAlbedoLit[s] = sectorReflect;
                }
                else if (effElev > sectorMaxHorizon[s] * Fraction.Of(0.90) && sectorReflect > sectorAlbedoLit[s])
                {
                    sectorAlbedoLit[s] = sectorReflect;
                }
            }
        }

        // Direct beam intersection along sun direction (including directly under an overhead obstacle).
        if (sunAboveHorizon)
        {
            if (sunHorizLen < Fraction.Of(1e-4))
            {
                if (distM < HalfFrac * Meter.Max(obsW, obsL).Meters())
                {
                    Fraction beamTransmit = (Fraction.Of(0.65) * porosity).LimitTo(Fraction.Zero, Fraction.Of(0.98));
                    directSunTransmit = Fraction.Min(directSunTransmit, beamTransmit);
                }
                return;
            }

            Fraction alongSun = ox * sunHorizX + oz * sunHorizZ;
            Fraction perpX = -sunHorizZ;
            Fraction perpZ = sunHorizX;
            Fraction perpSun = (ox * perpX + oz * perpZ).Abs();

            SnowpackPhysics.ProjectOrientedEllipseSpans(
                obsL, obsW, axX, axZ, azX, azZ, sunHorizX, sunHorizZ, perpX, perpZ,
                Meter.Zero, out Meter depthSunMeters, out Meter spanSunMeters);
            Fraction halfSpanSun = HalfFrac * spanSunMeters.Meters();
            Fraction halfDepthSun = HalfFrac * depthSunMeters.Meters();

            Fraction tEnter = Fraction.Max(Fraction.Zero, alongSun - halfDepthSun);
            Fraction tExit = alongSun + halfDepthSun;
            if (tExit > Fraction.Zero && tExit > tEnter && perpSun < halfSpanSun + Fraction.Of(0.15))
            {
                Fraction tanSunElev = sunY / sunHorizLen;
                Meter rayYEnter = queryMidY + Meter.Meters(tEnter * tanSunElev);
                Meter rayYExit = queryMidY + Meter.Meters(tExit * tanSunElev);
                Meter hitMinY = Meter.Max(obsBaseY, rayYEnter);
                Meter hitMaxY = Meter.Min(obsTopY, rayYExit);
                if (hitMaxY > hitMinY)
                {
                    Fraction lateralAtten = Fraction.One - ModelMath.SmoothStep(
                        Fraction.Max(Fraction.Zero, halfSpanSun - Fraction.Of(0.12)),
                        halfSpanSun + Fraction.Of(0.15),
                        perpSun);
                    Fraction topAtten = Fraction.One - ModelMath.SmoothStep(obsTopY - Meter.Create(0.12), obsTopY, hitMinY);
                    Fraction hitWeight = lateralAtten * topAtten;
                    Fraction blockedTransmit = (Fraction.Of(0.65) * porosity).LimitTo(Fraction.Zero, Fraction.Of(0.98));
                    Fraction thisTransmit = ModelMath.Lerp(Fraction.One, blockedTransmit, hitWeight);
                    directSunTransmit = directSunTransmit * thisTransmit;
                }
            }
        }
    }

    private static void AppendSnowbankMoundObstacles(
        TerrainField terrain,
        RockiesWeatherModel weather,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination)
    {
        Meter centerGroundY = terrain.ElevationAt(centerXMeters, centerZMeters);
        Meter centerSnowDepth = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthAtForecastMeters(
            terrain, weather, in forecast, centerXMeters, centerZMeters, centerGroundY);
        Meter centerSurfaceY = centerGroundY + centerSnowDepth;

        const int azimuthCount = 8;
        AngleRad azStep = AngleRad.TwoPi / Fraction.Of(azimuthCount); // 45 deg
        for (int r = 0; r < SnowbankRingRadiiMeters.Length; r++)
        {
            Meter ringR = SnowbankRingRadiiMeters[r];
            if (ringR > searchRadiusMeters)
                continue;

            Meter moundWidth = SnowbankRingWidthsMeters[r];
            AngleRad azOffset = r == 0 ? AngleRad.Zero : azStep;
            const int step = 2;

            for (int k = 0; k < azimuthCount; k += step)
            {
                AngleRad az = azStep * Fraction.Of(k) + azOffset;
                Meter xm = centerXMeters + ringR * az.Sin();
                Meter zm = centerZMeters - ringR * az.Cos();

                Meter groundY = terrain.ElevationAt(xm, zm);
                Meter snowDepth = SnowpackPhysics.ComputeAuthoritativeSnowSurfaceDepthAtForecastMeters(
                    terrain, weather, in forecast, xm, zm, groundY);
                Meter riseAboveCenter = (groundY + snowDepth) - centerSurfaceY;
                if (riseAboveCenter < SnowbankRiseThresholdMeters)
                    continue;

                bool snowCovered = snowDepth >= SnowCoveredDepthThresholdMeters || terrain.SurfaceAt(xm, zm) == "snow";
                Fraction albedo = snowCovered ? Fraction.Of(0.72) : Fraction.Of(0.24);

                destination.Add(new MicroObstacle(
                    xm, zm, centerSurfaceY,
                    moundWidth, moundWidth, riseAboveCenter,
                    AngleRad.Zero, Fraction.Zero, albedo));
            }
        }
    }

    private static bool IsWithinReach(
        Meter x,
        Meter z,
        Meter cx,
        Meter cz,
        Fraction searchRadiusM,
        Fraction halfExtentM)
    {
        Fraction maxReach = searchRadiusM + Fraction.Max(Fraction.Zero, halfExtentM);
        Fraction dx = (x - cx).Meters();
        Fraction dz = (z - cz).Meters();
        return dx * dx + dz * dz <= maxReach * maxReach;
    }

    private static AngleRad WrapAnglePi(AngleRad angle)
    {
        AngleRad shifted = (angle + AngleRad.Pi).Wrap0To2Pi();
        return shifted - AngleRad.Pi;
    }
}
