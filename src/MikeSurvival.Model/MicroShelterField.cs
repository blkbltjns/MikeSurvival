using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Physical dimensions, optical porosity, and surface albedo of one micro-scale
/// terrain or vegetation obstacle (boulder, overhang, log, tree, shrub, or snowbank).
/// Local length axis lies along (+cos(YawRadians), -sin(YawRadians)) and local width axis
/// lies along (+sin(YawRadians), +cos(YawRadians)) in world (+X East, +Z South) coordinates.
/// </summary>
public readonly struct MicroObstacle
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
public readonly struct MicroShelterSample
{
    public SpeedMps MeanWindSpeedMps { get; }
    public SpeedMps WindXMps { get; }
    public SpeedMps WindZMps { get; }
    public Fraction TurbulenceIntensityFrac { get; }
    public SpeedMps EffectiveConvectiveWindMps { get; }
    public Fraction DirectSunTransmitFrac { get; }
    public Fraction SkyViewFactorFrac { get; }
    public Fraction ReflectedSolarGainFrac { get; }
    public bool IsInLeePocket { get; }
    public bool IsInWrapAroundJet { get; }
    public bool IsShadedByObstacle { get; }

    public MicroShelterSample(
        SpeedMps meanWindSpeedMps,
        SpeedMps windXMps,
        SpeedMps windZMps,
        Fraction turbulenceIntensityFrac,
        SpeedMps effectiveConvectiveWindMps,
        Fraction directSunTransmitFrac,
        Fraction skyViewFactorFrac,
        Fraction reflectedSolarGainFrac,
        bool isInLeePocket,
        bool isInWrapAroundJet,
        bool isShadedByObstacle)
    {
        MeanWindSpeedMps = meanWindSpeedMps;
        WindXMps = windXMps;
        WindZMps = windZMps;
        TurbulenceIntensityFrac = turbulenceIntensityFrac;
        EffectiveConvectiveWindMps = effectiveConvectiveWindMps;
        DirectSunTransmitFrac = directSunTransmitFrac;
        SkyViewFactorFrac = skyViewFactorFrac;
        ReflectedSolarGainFrac = reflectedSolarGainFrac;
        IsInLeePocket = isInLeePocket;
        IsInWrapAroundJet = isInWrapAroundJet;
        IsShadedByObstacle = isShadedByObstacle;
    }
}

internal readonly struct FeatureObstacleBounds
{
    public Meter CenterXMeters { get; }
    public Meter CenterZMeters { get; }
    public Meter WidthMeters { get; }
    public Meter LengthMeters { get; }
    public Meter HeightMeters { get; }
    public Fraction PorosityFrac { get; }
    public Fraction AlbedoFrac { get; }
    public Meter WeaknessCheckRadiusMeters { get; }
    public bool IsRockOrLog { get; }

    public FeatureObstacleBounds(
        Meter centerXMeters,
        Meter centerZMeters,
        Meter widthMeters,
        Meter lengthMeters,
        Meter heightMeters,
        Fraction porosityFrac,
        Fraction albedoFrac,
        Meter weaknessCheckRadiusMeters,
        bool isRockOrLog)
    {
        CenterXMeters = centerXMeters;
        CenterZMeters = centerZMeters;
        WidthMeters = widthMeters;
        LengthMeters = lengthMeters;
        HeightMeters = heightMeters;
        PorosityFrac = porosityFrac;
        AlbedoFrac = albedoFrac;
        WeaknessCheckRadiusMeters = weaknessCheckRadiusMeters;
        IsRockOrLog = isRockOrLog;
    }
}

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
    private static readonly Fraction AmbientTurbulenceBase = Fraction.Of(0.12);
    private static readonly Fraction ConvectiveTurbulenceGain = Fraction.Of(1.15);
    private static readonly Fraction MinWindShelterFloor = Fraction.Of(0.15);
    private static readonly Fraction MaxWrapSpeedupCap = Fraction.Of(1.45);
    private static readonly Fraction MaxTurbulenceIntensity = Fraction.Of(0.58);
    private static readonly Fraction MinSkyViewFactor = Fraction.Of(0.15);
    private const int HorizonSectorCount = 16;
    private static readonly Fraction HorizonSectorCountFrac = Fraction.Of(HorizonSectorCount);
    private static readonly Fraction TwoPiFrac = Fraction.Of(Math.PI * 2.0);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction MaxHorizonElevRad = Fraction.Pi * Fraction.Of(0.48);
    private static readonly Fraction SectorWidthRad = TwoPiFrac / HorizonSectorCountFrac;
    private static readonly Meter MinBodyHeightMeters = Meter.Create(0.25);
    private static readonly Meter MinObstacleDimensionMeters = Meter.Create(0.02);
    private static readonly Meter MinEffectiveSpanMeters = Meter.Create(0.20);
    private static readonly Meter MinEdgeDistMeters = Meter.Create(0.25);
    private static readonly Meter SnowbankRiseThresholdMeters = Meter.Create(0.35);
    private static readonly Meter SnowCoveredDepthThresholdMeters = Meter.Create(0.05);
    private static readonly Meter MinCreepShoulderMeters = Meter.Create(0.06);
    private static readonly Meter MaxShorelineSearchReachMeters = Meter.Create(3.5);
    private static readonly Meter MinSnowSweMeters = Meter.Create(1e-5);
    private static readonly DensityKgPerM3 WaterDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(1000.0));
    private static readonly DensityKgPerM3 MinSnowBulkDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(85.0));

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
            ambX = scalarSpeed * ambientWind.WindAzimuthRad.Sin();
            ambZ = scalarSpeed * (-ambientWind.WindAzimuthRad.Cos());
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
        Span<Fraction> sectorMaxHorizonRad = stackalloc Fraction[HorizonSectorCount];
        Span<Fraction> sectorAlbedoLit = stackalloc Fraction[HorizonSectorCount];
        sectorMaxHorizonRad.Clear();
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
                    sectorMaxHorizonRad,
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

        // Dozier & Frew (1990) discrete azimuthal horizon sky-view factor V_d = (1/N) sum cos^2(H_i)
        // and terrain/obstacle view reflection gain C_t * alpha.
        Fraction skyViewSum = Fraction.Zero;
        Fraction reflectedSum = Fraction.Zero;
        for (int s = 0; s < HorizonSectorCount; s++)
        {
            Fraction c = sectorMaxHorizonRad[s].Cos();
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
            meanWindSpeedMps: SpeedMps.Mps(meanSpeed),
            windXMps: SpeedMps.Mps(meanSpeed * outDirX),
            windZMps: SpeedMps.Mps(meanSpeed * outDirZ),
            turbulenceIntensityFrac: tu,
            effectiveConvectiveWindMps: SpeedMps.Mps(effectiveConvectiveSpeed),
            directSunTransmitFrac: directSunTransmit.Limit01(),
            skyViewFactorFrac: skyViewFactor,
            reflectedSolarGainFrac: reflectedGain,
            isInLeePocket: isInLeePocket,
            isInWrapAroundJet: isInWrapAroundJet,
            isShadedByObstacle: isShaded);
    }

    /// <summary>
    /// Collects nearby committed <see cref="WorldFeature"/> obstacles (boulders, rock overhangs,
    /// deadfall logs, conifer/deciduous trees, brush patches) plus 8 terrain/snowbank mounds at
    /// 4 m (cardinal) and 10 m (45 deg intercardinal) radii around (<paramref name="centerXMeters"/>,
    /// <paramref name="centerZMeters"/>) without mutating <paramref name="cells"/>.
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
        CollectObstaclesCore(terrain, cells, weather, centerXMeters, centerZMeters, searchRadiusMeters, destination, materializeEcoCells: false);
    }

    /// <summary>
    /// Collects micro-shelter obstacles directly from <see cref="TerrainField.GetCellFeatures"/>
    /// (history-grown trees, shrubs, and fallen logs), optional committed fixture cells, and snowbanks.
    /// </summary>
    public static void CollectCellObstacles(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination,
        WorldCellStore? extraCells = null)
        => CollectObstaclesCore(terrain, extraCells, weather, centerXMeters, centerZMeters, searchRadiusMeters, destination, materializeEcoCells: true);

    private static void CollectObstaclesCore(
        TerrainField terrain,
        WorldCellStore? cells,
        RockiesWeatherModel weather,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination,
        bool materializeEcoCells)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        if (weather is null) throw new ArgumentNullException(nameof(weather));
        if (destination is null) throw new ArgumentNullException(nameof(destination));

        destination.Clear();
        if (searchRadiusMeters <= Meter.Zero)
            return;

        Fraction radius = Fraction.Max(Fraction.Zero, searchRadiusMeters.Meters());
        Fraction radiusSq = radius * radius;
        Fraction coarseRadius = radius + Fraction.Of(12.0);
        Fraction coarseSq = coarseRadius * coarseRadius;

        Meter pad = searchRadiusMeters + Meter.Create(4.0);
        int minSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerXMeters - pad);
        int maxSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerXMeters + pad);
        int minSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerZMeters - pad);
        int maxSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, centerZMeters + pad);

        for (int subZ = minSubZ; subZ <= maxSubZ; subZ++)
        {
            for (int subX = minSubX; subX <= maxSubX; subX++)
            {
                CellState? cell = null;
                bool hasCell = cells is not null
                    && cells.TryGet(new CellCoord(subX, subZ), out cell)
                    && cell is not null;

                if (materializeEcoCells)
                {
                    EcoCellFeaturesView eco = terrain.GetCellFeatures(subX, subZ);
                    AppendEcoCellObstacles(terrain, in eco, centerXMeters, centerZMeters, searchRadiusMeters, destination);
                    if (hasCell)
                        AppendCellFeatures(terrain, cell!, centerXMeters, centerZMeters, radiusSq, coarseSq, skipEcoFeatures: true, destination);
                }
                else if (hasCell)
                {
                    // Strictly read-only query: never mutate WorldCellStore on worker threads.
                    AppendCellFeatures(terrain, cell!, centerXMeters, centerZMeters, radiusSq, coarseSq, skipEcoFeatures: false, destination);
                }
                else if (terrain.HasEcohydrologyCell(subX, subZ))
                {
                    EcoCellFeaturesView eco = terrain.GetCellFeatures(subX, subZ, materializeIfCompacted: materializeEcoCells);
                    AppendEcoCellObstacles(terrain, in eco, centerXMeters, centerZMeters, searchRadiusMeters, destination);
                }
            }
        }

        AppendSnowbankMoundObstacles(terrain, weather, centerXMeters, centerZMeters, searchRadiusMeters, destination);
    }

    private static void AppendCellFeatures(
        TerrainField terrain,
        CellState cell,
        Meter centerXMeters,
        Meter centerZMeters,
        Fraction radiusSq,
        Fraction coarseSq,
        bool skipEcoFeatures,
        List<MicroObstacle> destination)
    {
        List<WorldFeature> features = cell.Features;
        for (int i = 0; i < features.Count; i++)
        {
            WorldFeature f = features[i];
            if (skipEcoFeatures && f.EcoStableId != 0UL)
                continue;
            Fraction dx = (f.XMeters - centerXMeters).Meters();
            Fraction dz = (f.ZMeters - centerZMeters).Meters();
            if (dx * dx + dz * dz > coarseSq)
                continue;
            AppendFeatureObstacles(terrain, f, centerXMeters, centerZMeters, radiusSq, destination);
        }
    }

    private static void AppendEcoCellObstacles(
        TerrainField terrain,
        in EcoCellFeaturesView eco,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination)
    {
        Fraction rSq = searchRadiusMeters.Meters() * searchRadiusMeters.Meters();
        ReadOnlySpan<EcoTree> trees = eco.Trees.Span;
        for (int i = 0; i < trees.Length; i++)
        {
            ref readonly EcoTree t = ref trees[i];
            Fraction dx = (t.XMeters - centerXMeters).Meters();
            Fraction dz = (t.ZMeters - centerZMeters).Meters();
            if (dx * dx + dz * dz > rSq)
                continue;

            Meter baseY = terrain.ElevationAt(t.XMeters, t.ZMeters);
            Meter h = Meter.Max(MinBodyHeightMeters, t.HeightMeters);
            Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(h);
            bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
            AngleRad yawRad = AngleRad.Radians(Fraction.Of(t.YawByte) * (TwoPiFrac / Fraction.Of(256.0)));

            if (isConifer)
            {
                Meter trunkDiam = (trunkR * Fraction.Of(1.4)).LimitTo(Meter.Create(0.25), Meter.Create(0.95));
                destination.Add(new MicroObstacle(
                    t.XMeters, t.ZMeters, baseY,
                    trunkDiam, trunkDiam, h * Fraction.Of(0.85),
                    yawRad, Fraction.Zero, Fraction.Of(0.16)));

                Fraction deadness = t.DeadnessFrac;
                Fraction boughPorosity = (Fraction.Of(0.42) + Fraction.Of(0.24) * Fraction.Max(Fraction.Zero, deadness - HalfFrac))
                    .LimitTo(Fraction.Of(0.42), Fraction.Of(0.66));
                Meter canopyDiam = (t.CrownRadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(1.8), Meter.Create(5.2));
                Meter canopyH = (h * Fraction.Of(0.72)).LimitTo(Meter.Create(1.6), Meter.Create(8.0));
                destination.Add(new MicroObstacle(
                    t.XMeters, t.ZMeters, baseY + Meter.Create(0.25),
                    canopyDiam, canopyDiam, canopyH,
                    yawRad, boughPorosity, Fraction.Of(0.14), isTreeCanopy: true));
            }
            else
            {
                Meter trunkDiam = (trunkR * Fraction.Of(1.2)).LimitTo(Meter.Create(0.20), Meter.Create(0.70));
                destination.Add(new MicroObstacle(
                    t.XMeters, t.ZMeters, baseY,
                    trunkDiam, trunkDiam, h * Fraction.Of(0.85),
                    yawRad, Fraction.Zero, Fraction.Of(0.24)));

                Meter crownBaseOffset = Meter.Max(Meter.Create(1.8), h * Fraction.Of(0.36));
                Meter crownDiam = (t.CrownRadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(1.6), Meter.Create(4.8));
                Meter crownH = Meter.Max(Meter.Create(1.2), h - crownBaseOffset);
                destination.Add(new MicroObstacle(
                    t.XMeters, t.ZMeters, baseY + crownBaseOffset,
                    crownDiam, crownDiam, crownH,
                    yawRad, Fraction.Of(0.55), Fraction.Of(0.18), isTreeCanopy: true));
            }
        }

        ReadOnlySpan<EcoShrubPatch> shrubs = eco.Shrubs.Span;
        for (int i = 0; i < shrubs.Length; i++)
        {
            ref readonly EcoShrubPatch s = ref shrubs[i];
            Fraction dx = (s.XMeters - centerXMeters).Meters();
            Fraction dz = (s.ZMeters - centerZMeters).Meters();
            if (dx * dx + dz * dz > rSq)
                continue;

            Meter baseY = terrain.ElevationAt(s.XMeters, s.ZMeters);
            Meter diam = (s.CrownRadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(1.4), Meter.Create(3.6));
            Meter obsH = (s.HeightMeters * Fraction.Of(0.75)).LimitTo(Meter.Create(0.55), Meter.Create(1.45));
            destination.Add(new MicroObstacle(
                s.XMeters, s.ZMeters, baseY,
                diam, diam, obsH,
                AngleRad.Zero, Fraction.Of(0.45), Fraction.Of(0.16)));
        }

        ReadOnlySpan<EcoFallenLog> logs = eco.FallenLogs.Span;
        for (int i = 0; i < logs.Length; i++)
        {
            ref readonly EcoFallenLog lg = ref logs[i];
            Fraction dx = (lg.XMeters - centerXMeters).Meters();
            Fraction dz = (lg.ZMeters - centerZMeters).Meters();
            if (dx * dx + dz * dz > rSq)
                continue;

            Meter baseY = terrain.ElevationAt(lg.XMeters, lg.ZMeters);
            Meter logDiam = (lg.RadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(0.30), Meter.Create(0.75));
            // Preserve real Rockies fallen trunk lengths (6-22 m) without artificial upper clamps.
            Meter logLen = Meter.Max(Meter.Create(2.0), lg.LengthMeters);
            destination.Add(new MicroObstacle(
                lg.XMeters, lg.ZMeters, baseY,
                logDiam, logLen, logDiam,
                lg.FallYawRad, Fraction.Zero, Fraction.Of(0.18)));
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
        // Logarithmic boundary-layer wind weighting: upper exposed torso receives faster skimming flow.
        Fraction heightScaleRatio = (obsH / Meter.Max(MinBodyHeightMeters, bodyH)).Limit01();
        Fraction heightWeight = (verticalCover.Pow(Fraction.Of(1.25)) * (Fraction.Of(0.25) + Fraction.Of(0.75) * heightScaleRatio)).Limit01();
        if (heightWeight <= Fraction.Of(0.01))
            return;

        Meter dx = qx - obsX;
        Meter dz = qz - obsZ;
        Meter alongWind = dx * uX + dz * uZ;
        Meter crossWind = dx * lX + dz * lZ;

        Fraction projCrossL = (obsL * (axX * lX + axZ * lZ)).Meters();
        Fraction projCrossW = (obsW * (azX * lX + azZ * lZ)).Meters();
        Meter wEff = Meter.Max(MinEffectiveSpanMeters, Meter.Meters((projCrossL * projCrossL + projCrossW * projCrossW).Sqrt()));

        Fraction projAlongL = (obsL * (axX * uX + axZ * uZ)).Meters();
        Fraction projAlongW = (obsW * (azX * uX + azZ * uZ)).Meters();
        Meter dEff = Meter.Max(MinEffectiveSpanMeters, Meter.Meters((projAlongL * projAlongL + projAlongW * projAlongW).Sqrt()));

        Meter absCross = crossWind.Abs();
        Fraction aspectW = wEff / obsH;
        Fraction solidness = Fraction.One - porosity;

        // 1. Upwind stagnation cushion (Martinuzzi & Tropea 1993: ~1.0 H upwind).
        Meter upwindDist = alongWind + dEff * Fraction.Of(0.40);
        if (upwindDist > -obsH * Fraction.Of(1.10) && upwindDist < Meter.Zero && absCross < wEff * Fraction.Of(0.65))
        {
            Fraction axial = Fraction.One - SmoothStepMeters(Meter.Zero, obsH * Fraction.Of(1.10), -upwindDist);
            Fraction lat = Fraction.One - SmoothStepMeters(wEff * Fraction.Of(0.35), wEff * Fraction.Of(0.65), absCross);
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
                ? SmoothStepMeters(jetInner, jetPeakCross, absCross)
                : Fraction.One - SmoothStepMeters(jetPeakCross, jetOuter, absCross);

            Fraction jetAmp = Fraction.Of(0.32) * (Fraction.One - Fraction.Of(0.72) * porosity).Limit01() * heightWeight * axialEnv * latEnv;
            Fraction speedup = Fraction.One + jetAmp;
            if (speedup > maxWrapSpeedup)
                maxWrapSpeedup = speedup;

            if (jetAmp >= Fraction.Of(0.14))
                isInWrapAroundJet = true;

            Fraction signCross = crossWind >= Meter.Zero ? Fraction.One : Fraction.Of(-1.0);
            Fraction wrapTurn = alongWind < obsH * Fraction.Of(0.15) ? Fraction.Of(0.24) : Fraction.Of(-0.14);
            deflectLateralAccum = deflectLateralAccum + signCross * wrapTurn * jetAmp;
            deflectWeightSum = deflectWeightSum + jetAmp;

            Fraction jetExcessTu = Fraction.Of(0.06) * jetAmp / Fraction.Of(0.32);
            maxExcessTu = Fraction.Max(maxExcessTu, jetExcessTu);
            sumSqExcessTu = sumSqExcessTu + jetExcessTu * jetExcessTu;
        }

        // 3. Lee wake shelter & shear turbulence (solid Martinuzzi & Tropea vs. porous Heisler & DeWalle / Wang & Takle).
        Meter leeDist = alongWind - dEff * Fraction.Of(0.35);
        if (alongWind > -dEff * Fraction.Of(0.15))
        {
            Meter clampedLee = Meter.Max(Meter.Zero, leeDist);
            Fraction dOverH = clampedLee / obsH;
            Meter halfWakeW = wEff * HalfFrac + clampedLee * Fraction.Of(0.12);
            Fraction latEnv = Fraction.One - SmoothStepMeters(halfWakeW * Fraction.Of(0.35), halfWakeW + obsH * Fraction.Of(0.35), absCross);
            if (latEnv <= Fraction.Of(0.005))
                return;

            Fraction bleedFactor = (porosity / Fraction.Of(0.45)).Limit01();
            Fraction openFade = porosity <= HalfFrac
                ? Fraction.One
                : (Fraction.One - (porosity - HalfFrac) / HalfFrac).Limit01();

            ComputeSolidWakeProfile(dOverH, aspectW, out Fraction solidDrop, out Fraction solidExcessTu);
            ComputePorousWakeProfile(dOverH, aspectW, out Fraction porousDrop, out Fraction porousExcessTu);

            Fraction drop = ModelMath.Lerp(solidDrop, porousDrop, bleedFactor) * openFade * latEnv * heightWeight;
            Fraction excessTu = ModelMath.Lerp(solidExcessTu, porousExcessTu, bleedFactor) * openFade * latEnv * heightWeight.Sqrt();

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
        // Martinuzzi & Tropea (1993): solid reattachment X_R/H spans ~1.5 (W/H=1) to ~7.0 (W/H>=6).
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
            drop = (maxDrop * Fraction.Of(0.62)) * (Fraction.One - SmoothStepFrac(Fraction.Zero, Fraction.One, v));
        }
        else
        {
            drop = Fraction.Zero;
        }

        // Detached shear layer plunges near 0.65..1.5 X_R, while tight < 0.45 X_R pocket remains calmer.
        Fraction tuPeakPos = Fraction.Of(0.95) * xr;
        Fraction tuRise = SmoothStepFrac(Fraction.Of(0.05) * xr, tuPeakPos, dOverH);
        Fraction tuDecay = Fraction.One - SmoothStepFrac(tuPeakPos, recoveryEnd * Fraction.Of(1.25), dOverH);
        Fraction pocketBase = Fraction.Of(0.09) * (Fraction.One - SmoothStepFrac(Fraction.Zero, Fraction.Of(0.55) * xr, dOverH));
        excessTu = (pocketBase + Fraction.Of(0.31) * tuRise * tuDecay).LimitTo(Fraction.Zero, Fraction.Of(0.34));
    }

    private static void ComputePorousWakeProfile(
        Fraction dOverH,
        Fraction aspectW,
        out Fraction drop,
        out Fraction excessTu)
    {
        // Heisler & DeWalle (1988); Wang & Takle (1995-1997); Cleugh (1998):
        // ~40-50% porous windbreaks shelter out to 20-25 H with minimal shear turbulence.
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
            drop = HalfFrac + Fraction.Of(0.07) * SmoothStepFrac(Fraction.Zero, Fraction.One, u);
        }
        else
        {
            Fraction v = (dOverH - peakDist) / (reach - peakDist);
            drop = Fraction.Of(0.57) * (Fraction.One - v).Pow(Fraction.Of(1.35));
        }

        Fraction tuEnv = SmoothStepFrac(Fraction.Zero, Fraction.Of(3.5), dOverH)
            * (Fraction.One - SmoothStepFrac(Fraction.Of(4.0), reach * Fraction.Of(0.95), dOverH));
        excessTu = Fraction.Of(0.065) * tuEnv;
    }

    private static void EvaluateObstacleRadiation(
        Meter qx, Meter queryMidY, Meter qz,
        Fraction sunX, Fraction sunY, Fraction sunZ, Fraction sunHorizLen, Fraction sunHorizX, Fraction sunHorizZ, bool sunAboveHorizon,
        Meter obsX, Meter obsZ, Meter obsBaseY, Meter obsW, Meter obsL, Meter obsH,
        Fraction axX, Fraction axZ, Fraction azX, Fraction azZ, Fraction porosity, Fraction albedo,
        ref Fraction directSunTransmit,
        Span<Fraction> sectorMaxHorizonRad,
        Span<Fraction> sectorAlbedoLit)
    {
        Meter obsTopY = obsBaseY + obsH;
        if (obsTopY <= queryMidY)
            return;

        Fraction ox = (obsX - qx).Meters();
        Fraction oz = (obsZ - qz).Meters();
        Fraction distM = (ox * ox + oz * oz).Sqrt();
        if (distM < Fraction.Of(1e-4))
            return;

        Fraction rx = ox / distM;
        Fraction rz = oz / distM;
        Fraction tx = -rz;
        Fraction tz = rx;

        Fraction spanTL = (axX * tx + axZ * tz) * obsL.Meters();
        Fraction spanTW = (azX * tx + azZ * tz) * obsW.Meters();
        Fraction spanT = (spanTL * spanTL + spanTW * spanTW).Sqrt();

        Fraction depthRL = (axX * rx + axZ * rz) * obsL.Meters();
        Fraction depthRW = (azX * rx + azZ * rz) * obsW.Meters();
        Fraction depthR = (depthRL * depthRL + depthRW * depthRW).Sqrt();

        Fraction edgeDist = Fraction.Max(MinEdgeDistMeters.Meters(), distM - Fraction.Of(0.35) * depthR);
        Fraction elevAngle = Fraction.Atan2((obsTopY - queryMidY).Meters(), edgeDist);
        Fraction skyOpacity = (Fraction.One - Fraction.Of(0.65) * porosity).Limit01();
        Fraction effElev = (elevAngle * skyOpacity).LimitTo(Fraction.Zero, MaxHorizonElevRad);

        Fraction halfAzSpan = Fraction.Atan2(HalfFrac * spanT, edgeDist);
        Fraction centerAz = WrapAngle0To2Pi(Fraction.Atan2(ox, oz));

        // Sunlit reflection intensity on the query-facing side of this obstacle.
        Fraction faceLit = Fraction.Zero;
        if (sunAboveHorizon)
        {
            Fraction sunDot = (-rx) * sunX + (-rz) * sunZ;
            faceLit = (Fraction.Of(0.18) + Fraction.Of(0.82) * Fraction.Max(Fraction.Zero, sunDot) + Fraction.Of(0.15) * sunY).Limit01();
        }
        Fraction sectorReflect = albedo * faceLit * (Fraction.One - HalfFrac * porosity);

        for (int s = 0; s < HorizonSectorCount; s++)
        {
            Fraction sectorAz = (Fraction.Of(s) + HalfFrac) * SectorWidthRad;
            Fraction dAz = WrapAnglePi(sectorAz - centerAz).Abs();
            if (dAz <= halfAzSpan + HalfFrac * SectorWidthRad)
            {
                if (effElev > sectorMaxHorizonRad[s])
                {
                    sectorMaxHorizonRad[s] = effElev;
                    sectorAlbedoLit[s] = sectorReflect;
                }
                else if (effElev > sectorMaxHorizonRad[s] * Fraction.Of(0.90) && sectorReflect > sectorAlbedoLit[s])
                {
                    sectorAlbedoLit[s] = sectorReflect;
                }
            }
        }

        // Direct beam intersection along sun direction.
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

            Fraction pSpanL = (axX * perpX + axZ * perpZ) * obsL.Meters();
            Fraction pSpanW = (azX * perpX + azZ * perpZ) * obsW.Meters();
            Fraction halfSpanSun = HalfFrac * (pSpanL * pSpanL + pSpanW * pSpanW).Sqrt();

            Fraction pDepthL = (axX * sunHorizX + axZ * sunHorizZ) * obsL.Meters();
            Fraction pDepthW = (azX * sunHorizX + azZ * sunHorizZ) * obsW.Meters();
            Fraction halfDepthSun = HalfFrac * (pDepthL * pDepthL + pDepthW * pDepthW).Sqrt();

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
                    Fraction lateralAtten = Fraction.One - SmoothStepFrac(
                        Fraction.Max(Fraction.Zero, halfSpanSun - Fraction.Of(0.12)),
                        halfSpanSun + Fraction.Of(0.15),
                        perpSun);
                    Fraction topAtten = Fraction.One - SmoothStepMeters(obsTopY - Meter.Create(0.12), obsTopY, hitMinY);
                    Fraction hitWeight = lateralAtten * topAtten;
                    Fraction blockedTransmit = (Fraction.Of(0.65) * porosity).LimitTo(Fraction.Zero, Fraction.Of(0.98));
                    Fraction thisTransmit = ModelMath.Lerp(Fraction.One, blockedTransmit, hitWeight);
                    directSunTransmit = directSunTransmit * thisTransmit;
                }
            }
        }
    }

    private static void AppendFeatureObstacles(
        TerrainField terrain,
        WorldFeature f,
        Meter centerXMeters,
        Meter centerZMeters,
        Fraction radiusSq,
        List<MicroObstacle> destination)
    {
        Meter h = Meter.Max(MinBodyHeightMeters, f.HeightMeters);
        Fraction s = Fraction.Max(Fraction.Of(0.25), f.ScaleFrac);
        AngleRad yaw = AngleRad.Radians(f.YawRadians);
        Meter baseY = terrain.ElevationAt(f.XMeters, f.ZMeters);

        switch (f.Kind)
        {
            case FeatureKind.Boulder:
            case FeatureKind.RockOverhang:
            case FeatureKind.DeadfallLog:
            case FeatureKind.BrushPatch:
            {
                if (!TryGetFeatureObstacleBounds(f, out FeatureObstacleBounds bounds))
                    return;
                if (!IsWithinRadiusSq(bounds.CenterXMeters, bounds.CenterZMeters, centerXMeters, centerZMeters, radiusSq))
                    return;
                destination.Add(new MicroObstacle(
                    bounds.CenterXMeters, bounds.CenterZMeters, baseY,
                    bounds.WidthMeters, bounds.LengthMeters, bounds.HeightMeters,
                    yaw, bounds.PorosityFrac, bounds.AlbedoFrac));
                break;
            }
            case FeatureKind.ConiferTree:
            {
                if (!IsWithinRadiusSq(f.XMeters, f.ZMeters, centerXMeters, centerZMeters, radiusSq))
                    return;
                Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters);
                Meter trunkDiam = (trunkR * Fraction.Of(1.4)).LimitTo(Meter.Create(0.25), Meter.Create(0.95));
                destination.Add(new MicroObstacle(
                    f.XMeters, f.ZMeters, baseY,
                    trunkDiam, trunkDiam, h * Fraction.Of(0.85),
                    yaw, Fraction.Zero, Fraction.Of(0.16)));

                Fraction deadness = f.DeadnessFrac.Limit01();
                Fraction boughPorosity = (Fraction.Of(0.42) + Fraction.Of(0.24) * Fraction.Max(Fraction.Zero, deadness - HalfFrac))
                    .LimitTo(Fraction.Of(0.42), Fraction.Of(0.66));
                Meter canopyDiam = (h * Fraction.Of(0.42) * s).LimitTo(Meter.Create(1.8), Meter.Create(5.2));
                Meter canopyH = (h * Fraction.Of(0.72)).LimitTo(Meter.Create(1.6), Meter.Create(8.0));
                destination.Add(new MicroObstacle(
                    f.XMeters, f.ZMeters, baseY + Meter.Create(0.25),
                    canopyDiam, canopyDiam, canopyH,
                    yaw, boughPorosity, Fraction.Of(0.14), isTreeCanopy: true));
                break;
            }
            case FeatureKind.DeciduousTree:
            {
                if (!IsWithinRadiusSq(f.XMeters, f.ZMeters, centerXMeters, centerZMeters, radiusSq))
                    return;
                Meter trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters);
                Meter trunkDiam = (trunkR * Fraction.Of(1.2)).LimitTo(Meter.Create(0.20), Meter.Create(0.70));
                destination.Add(new MicroObstacle(
                    f.XMeters, f.ZMeters, baseY,
                    trunkDiam, trunkDiam, h * Fraction.Of(0.85),
                    yaw, Fraction.Zero, Fraction.Of(0.24)));

                Meter crownBaseOffset = Meter.Max(Meter.Create(1.8), h * Fraction.Of(0.36));
                Meter crownDiam = (h * Fraction.Of(0.40) * s).LimitTo(Meter.Create(1.6), Meter.Create(4.8));
                Meter crownH = Meter.Max(Meter.Create(1.2), h - crownBaseOffset);
                destination.Add(new MicroObstacle(
                    f.XMeters, f.ZMeters, baseY + crownBaseOffset,
                    crownDiam, crownDiam, crownH,
                    yaw, Fraction.Of(0.55), Fraction.Of(0.18), isTreeCanopy: true));
                break;
            }
        }
    }

    internal static bool TryGetFeatureObstacleBounds(WorldFeature feature, out FeatureObstacleBounds bounds)
    {
        Meter h = Meter.Max(MinBodyHeightMeters, feature.HeightMeters);
        Fraction s = Fraction.Max(Fraction.Of(0.25), feature.ScaleFrac);

        switch (feature.Kind)
        {
            case FeatureKind.Boulder:
            {
                Meter rockR = WorldCellStore.EstimateRockLandmarkRadiusMeters(
                    FeatureKind.Boulder, feature.HeightMeters, feature.ScaleFrac);
                Meter diam = Meter.Max(Meter.Create(1.0), rockR * Fraction.Of(1.65));
                Meter obsH = Meter.Max(Meter.Create(0.55), h * Fraction.Of(0.85));
                bounds = new FeatureObstacleBounds(
                    feature.XMeters,
                    feature.ZMeters,
                    diam,
                    diam,
                    obsH,
                    Fraction.Zero,
                    Fraction.Of(0.22),
                    diam * HalfFrac + Meter.Create(1.8),
                    isRockOrLog: true);
                return true;
            }
            case FeatureKind.RockOverhang:
            {
                Meter targetH = Meter.Max(Meter.Create(2.0), h);
                Meter shiftDist = Meter.Create(0.35) * s + targetH * Fraction.Of(0.12);
                AngleRad yaw = AngleRad.Radians(feature.YawRadians);
                Meter obsX = feature.XMeters - shiftDist * yaw.Sin();
                Meter obsZ = feature.ZMeters - shiftDist * yaw.Cos();
                Meter rockR = WorldCellStore.EstimateRockLandmarkRadiusMeters(
                    FeatureKind.RockOverhang, feature.HeightMeters, feature.ScaleFrac);
                Meter obsW = Meter.Max(Meter.Create(1.8), rockR * Fraction.Of(1.3));
                Meter obsL = Meter.Max(Meter.Create(2.4), rockR * Fraction.Of(1.8));
                Meter obsH = targetH * Fraction.Of(0.92);
                bounds = new FeatureObstacleBounds(
                    obsX,
                    obsZ,
                    obsW,
                    obsL,
                    obsH,
                    Fraction.Zero,
                    Fraction.Of(0.20),
                    rockR + Meter.Create(2.5),
                    isRockOrLog: true);
                return true;
            }
            case FeatureKind.DeadfallLog:
            {
                Meter logDiam = feature.RadiusMeters > Meter.Zero
                    ? (feature.RadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(0.30), Meter.Create(0.75))
                    : Meter.Meters((Fraction.Of(0.45) + Fraction.Of(0.16) * s).LimitTo(Fraction.Of(0.45), Fraction.Of(0.75)));
                // Preserve real Rockies fallen trunk lengths (6-22 m) without artificial upper clamps.
                Meter logLen = feature.LengthMeters > Meter.Zero
                    ? Meter.Max(Meter.Create(2.0), feature.LengthMeters)
                    : Meter.Max(Meter.Create(3.0), Meter.Create(3.6) * s);
                bounds = new FeatureObstacleBounds(
                    feature.XMeters,
                    feature.ZMeters,
                    logDiam,
                    logLen,
                    logDiam,
                    Fraction.Zero,
                    Fraction.Of(0.18),
                    logLen * HalfFrac + Meter.Create(1.6),
                    isRockOrLog: true);
                return true;
            }
            case FeatureKind.BrushPatch:
            {
                Meter brushDiam = Meter.Meters((Fraction.Of(1.6) + Fraction.Of(0.9) * s).LimitTo(Fraction.Of(1.4), Fraction.Of(3.6)));
                Meter brushH = (h * Fraction.Of(0.75)).LimitTo(Meter.Create(0.55), Meter.Create(1.45));
                bounds = new FeatureObstacleBounds(
                    feature.XMeters,
                    feature.ZMeters,
                    brushDiam,
                    brushDiam,
                    brushH,
                    Fraction.Of(0.45),
                    Fraction.Of(0.18),
                    Meter.Create(3.2),
                    isRockOrLog: false);
                return true;
            }
            default:
                bounds = default;
                return false;
        }
    }

    private static void AppendSnowbankMoundObstacles(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination)
    {
        Meter centerGroundY = terrain.ElevationAt(centerXMeters, centerZMeters);
        Meter centerSnowDepth = ComputeSnowDepthMeters(terrain, weather, centerXMeters, centerZMeters, centerGroundY);
        Meter centerSurfaceY = centerGroundY + centerSnowDepth;

        // 8 azimuthal mound directions staggered across the 4 m cardinal (0, 90, 180, 270 deg)
        // and 10 m intercardinal (45, 135, 225, 315 deg) rings (micro-shelter-design.md §1).
        const int azimuthCount = 8;
        AngleRad azStep = AngleRad.TwoPi / Fraction.Of(azimuthCount); // 45 deg
        for (int r = 0; r < SnowbankRingRadiiMeters.Length; r++)
        {
            Meter ringR = SnowbankRingRadiiMeters[r];
            if (ringR > searchRadiusMeters)
                continue;

            Meter moundWidth = SnowbankRingWidthsMeters[r];
            AngleRad azOffset = r == 0 ? AngleRad.Zero : azStep; // 0 deg for 4 m ring, 45 deg for 10 m ring
            int step = 2; // 4 samples per ring => 8 total terrain + snowbank mounds (4 at 4 m, 4 at 10 m)

            for (int k = 0; k < azimuthCount; k += step)
            {
                AngleRad az = azStep * Fraction.Of(k) + azOffset;
                Meter xm = centerXMeters + ringR * az.Sin();
                Meter zm = centerZMeters - ringR * az.Cos();

                Meter groundY = terrain.ElevationAt(xm, zm);
                Meter snowDepth = ComputeSnowDepthMeters(terrain, weather, xm, zm, groundY);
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

    internal static Meter ComputeSnowDepthFromSweMeters(
        RockiesWeatherModel weather,
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac)
    {
        Meter sweM = Meter.Max(
            Meter.Zero,
            weather.SampleSnowSweMeters(elevAslMeters, normalXFrac, normalYFrac, normalZFrac, canopyShadeFrac));
        if (sweM <= MinSnowSweMeters)
            return Meter.Zero;

        TempC airTemp = weather.SampleAirTempC(elevAslMeters);
        Meter estDepth = sweM * Fraction.Of(3.5);
        DensityKgPerM3 bulkDensity = DensityKgPerM3.Max(
            MinSnowBulkDensityKgPerM3,
            DensityKgPerM3.KgPerM3(weather.ComputeSnowBulkDensityKgPerM3(estDepth, weather.DayOfYear, airTemp)));
        return sweM * (WaterDensityKgPerM3 / bulkDensity);
    }

    internal static Meter ComputeSnowSurfaceDepthMeters(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Meter localGroundYMeters)
        => ComputeSnowDepthMeters(terrain, weather, xMeters, zMeters, localGroundYMeters);

    private static Meter ComputeSnowDepthMeters(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Meter localGroundY)
    {
        WaterSample water = terrain.WaterAt(xMeters, zMeters);
        if (water.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters)
            return Meter.Zero;

        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(localGroundY);
        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(xMeters, zMeters);
        Fraction invNorm = Fraction.One / (dhdx * dhdx + Fraction.One + dhdz * dhdz).Sqrt();
        Fraction nx = -dhdx * invNorm;
        Fraction ny = invNorm;
        Fraction nz = -dhdz * invNorm;

        Meter fullDepth = ComputeSnowDepthFromSweMeters(weather, elevAsl, nx, ny, nz, Fraction.Zero);
        if (fullDepth <= Meter.Zero)
            return Meter.Zero;

        Fraction tanRepose = SnowpackPhysics.SnowAngleOfReposeTanFrac;
        Meter kCreep = Meter.Min(fullDepth, Meter.Max(MinCreepShoulderMeters, fullDepth * SnowpackPhysics.SnowCreepShoulderFrac));
        Meter fullReach = Meter.Min(MaxShorelineSearchReachMeters, (fullDepth + kCreep) / tanRepose);
        if (fullReach > Meter.Create(1e-4))
        {
            bool foundWater = false;
            Meter minOpenWaterDist = Meter.Zero;
            Meter prevNonHitR = Meter.Zero;
            Meter r = Meter.Min(Meter.Create(0.15), fullReach);
            Meter eps = Meter.Create(1e-6);

            while (r <= fullReach + eps)
            {
                bool foundAtRing = false;
                Fraction hitCos = Fraction.One;
                Fraction hitSin = Fraction.Zero;
                for (int dir = 0; dir < 8; dir++)
                {
                    AngleRad ang = AngleRad.Pi * (Fraction.Of(0.25) * Fraction.Of(dir));
                    Fraction cosA = ang.Cos();
                    Fraction sinA = ang.Sin();
                    Meter sx = xMeters + r * cosA;
                    Meter sz = zMeters + r * sinA;
                    if (terrain.WaterAt(sx, sz).WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters)
                    {
                        hitCos = cosA;
                        hitSin = sinA;
                        foundAtRing = true;
                        break;
                    }
                }
                if (foundAtRing)
                {
                    // Refine shoreline distance between prevNonHitR and r so thin snowpacks taper smoothly without stair-steps.
                    Meter lo = prevNonHitR;
                    Meter hi = r;
                    for (int b = 0; b < 3; b++)
                    {
                        Meter mid = (lo + hi) * HalfFrac;
                        Meter mx = xMeters + mid * hitCos;
                        Meter mz = zMeters + mid * hitSin;
                        if (terrain.WaterAt(mx, mz).WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters)
                            hi = mid;
                        else
                            lo = mid;
                    }
                    minOpenWaterDist = hi;
                    foundWater = true;
                    break;
                }

                prevNonHitR = r;
                if (r >= fullReach - eps)
                    break;
                Meter stepR = r < Meter.Create(0.60) - eps ? Meter.Create(0.15) : Meter.Create(0.35);
                r = Meter.Min(fullReach, r + stepR);
            }

            if (foundWater)
                return SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(fullDepth, minOpenWaterDist);
        }

        return fullDepth;
    }

    private static bool IsWithinRadiusSq(Meter x, Meter z, Meter cx, Meter cz, Fraction radiusSq)
    {
        Fraction dx = (x - cx).Meters();
        Fraction dz = (z - cz).Meters();
        return dx * dx + dz * dz <= radiusSq;
    }

    private static Fraction SmoothStepFrac(Fraction e0, Fraction e1, Fraction x)
    {
        if (e1 <= e0)
            return x >= e1 ? Fraction.One : Fraction.Zero;
        Fraction u = ((x - e0) / (e1 - e0)).Limit01();
        return u * u * (Fraction.Of(3.0) - Fraction.Of(2.0) * u);
    }

    private static Fraction SmoothStepMeters(Meter e0, Meter e1, Meter x)
    {
        if (e1 <= e0)
            return x >= e1 ? Fraction.One : Fraction.Zero;
        Fraction u = ((x - e0) / (e1 - e0)).Limit01();
        return u * u * (Fraction.Of(3.0) - Fraction.Of(2.0) * u);
    }

    private static Fraction WrapAngle0To2Pi(Fraction rad)
    {
        Fraction r = rad - (rad / TwoPiFrac).Floor() * TwoPiFrac;
        return r >= TwoPiFrac ? Fraction.Zero : r;
    }

    private static Fraction WrapAnglePi(Fraction rad)
    {
        Fraction shifted = rad + Fraction.Pi;
        Fraction r = shifted - (shifted / TwoPiFrac).Floor() * TwoPiFrac;
        return r - Fraction.Pi;
    }
}
