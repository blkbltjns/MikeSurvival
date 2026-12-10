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
    public float YawRadians { get; }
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
        float yawRadians,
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
    private const double AmbientTurbulenceBase = 0.12;
    private const double ConvectiveTurbulenceGain = 1.15;
    private const double MinWindShelterFloor = 0.15;
    private const double MaxWrapSpeedupCap = 1.45;
    private const double MaxTurbulenceIntensity = 0.58;
    private const double MinSkyViewFactor = 0.15;
    private const int HorizonSectorCount = 16;
    private const double TwoPi = Math.PI * 2.0;

    private static readonly double[] SnowbankRingRadiiMeters = { 4.0, 10.0 };
    private static readonly double[] SnowbankRingWidthsMeters = { 3.2, 6.8 };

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
        float sunDirX,
        float sunDirY,
        float sunDirZ,
        IReadOnlyList<MicroObstacle> obstacles,
        bool skipTreeCanopyWind = false)
    {
        double qx = queryXMeters.Meters().ToDisplayDouble();
        double qy = queryYMeters.Meters().ToDisplayDouble();
        double qz = queryZMeters.Meters().ToDisplayDouble();
        double bodyH = Math.Max(0.25, bodyHeightMeters.Meters().ToDisplayDouble());
        double queryMidY = qy + 0.50 * bodyH;

        double ambX = ambientWind.WindXMps.Mps().ToDisplayDouble();
        double ambZ = ambientWind.WindZMps.Mps().ToDisplayDouble();
        double ambSpeed = Math.Sqrt(ambX * ambX + ambZ * ambZ);
        if (ambSpeed < 1e-6)
        {
            double scalarSpeed = Math.Max(0.0, ambientWind.SpeedMps.Mps().ToDisplayDouble());
            ambX = scalarSpeed * Math.Sin(ambientWind.WindAzimuthRad);
            ambZ = scalarSpeed * (-Math.Cos(ambientWind.WindAzimuthRad));
            ambSpeed = scalarSpeed;
        }

        double uX = 1.0;
        double uZ = 0.0;
        if (ambSpeed > 1e-6)
        {
            uX = ambX / ambSpeed;
            uZ = ambZ / ambSpeed;
        }
        double lX = -uZ;
        double lZ = uX;

        double sunLen = Math.Sqrt((double)sunDirX * sunDirX + (double)sunDirY * sunDirY + (double)sunDirZ * sunDirZ);
        double sunX = 0.0;
        double sunY = -1.0;
        double sunZ = 0.0;
        double sunHorizLen = 0.0;
        double sunHorizX = 1.0;
        double sunHorizZ = 0.0;
        bool sunAboveHorizon = false;
        if (sunLen > 1e-6)
        {
            sunX = sunDirX / sunLen;
            sunY = sunDirY / sunLen;
            sunZ = sunDirZ / sunLen;
            sunHorizLen = Math.Sqrt(sunX * sunX + sunZ * sunZ);
            sunAboveHorizon = sunY > 0.0;
            if (sunHorizLen > 1e-6)
            {
                sunHorizX = sunX / sunHorizLen;
                sunHorizZ = sunZ / sunHorizLen;
            }
        }

        double prodShelter = 1.0;
        double maxWrapSpeedup = 1.0;
        double deflectLateralAccum = 0.0;
        double deflectWeightSum = 0.0;
        double maxExcessTu = 0.0;
        double sumSqExcessTu = 0.0;
        bool isInLeePocket = false;
        bool isInWrapAroundJet = false;

        double directSunTransmit = sunAboveHorizon ? 1.0 : 0.0;
        Span<double> sectorMaxHorizonRad = stackalloc double[HorizonSectorCount];
        Span<double> sectorAlbedoLit = stackalloc double[HorizonSectorCount];
        sectorMaxHorizonRad.Clear();
        sectorAlbedoLit.Clear();

        if (obstacles != null && obstacles.Count > 0)
        {
            for (int i = 0; i < obstacles.Count; i++)
            {
                MicroObstacle obs = obstacles[i];
                double obsW = obs.WidthMeters.Meters().ToDisplayDouble();
                double obsL = obs.LengthMeters.Meters().ToDisplayDouble();
                double obsH = obs.HeightMeters.Meters().ToDisplayDouble();
                if (obsW <= 0.02 || obsL <= 0.02 || obsH <= 0.02)
                    continue;

                double obsX = obs.CenterXMeters.Meters().ToDisplayDouble();
                double obsZ = obs.CenterZMeters.Meters().ToDisplayDouble();
                double obsBaseY = obs.BaseElevMeters.Meters().ToDisplayDouble();
                double porosity = Math.Clamp(obs.PorosityFrac.ToDisplayDouble(), 0.0, 1.0);
                double albedo = Math.Clamp(obs.AlbedoFrac.ToDisplayDouble(), 0.0, 1.0);

                double cosYaw = Math.Cos(obs.YawRadians);
                double sinYaw = Math.Sin(obs.YawRadians);
                double axX = cosYaw;
                double axZ = -sinYaw;
                double azX = sinYaw;
                double azZ = cosYaw;

                if (ambSpeed > 1e-4 && porosity < 0.999 && !(skipTreeCanopyWind && obs.IsTreeCanopy))
                {
                    EvaluateObstacleWind(
                        qx, qy, qz, bodyH,
                        uX, uZ, lX, lZ,
                        obsX, obsZ, obsBaseY, obsW, obsL, obsH,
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
                    qx, queryMidY, qz,
                    sunX, sunY, sunZ, sunHorizLen, sunHorizX, sunHorizZ, sunAboveHorizon,
                    obsX, obsZ, obsBaseY, obsW, obsL, obsH,
                    axX, axZ, azX, azZ, porosity, albedo,
                    ref directSunTransmit,
                    sectorMaxHorizonRad,
                    sectorAlbedoLit);
            }
        }

        double shelterFactor = Math.Max(MinWindShelterFloor, prodShelter);
        double wrapFactor = Math.Min(MaxWrapSpeedupCap, maxWrapSpeedup);
        double speedScale = Math.Max(MinWindShelterFloor, shelterFactor * wrapFactor);
        double meanSpeed = ambSpeed * speedScale;

        double dirLat = deflectWeightSum > 1e-6 ? deflectLateralAccum / (1.0 + deflectWeightSum) : 0.0;
        double outDirX = uX + dirLat * lX;
        double outDirZ = uZ + dirLat * lZ;
        double outDirLen = Math.Sqrt(outDirX * outDirX + outDirZ * outDirZ);
        if (outDirLen > 1e-6)
        {
            outDirX /= outDirLen;
            outDirZ /= outDirLen;
        }
        else
        {
            outDirX = uX;
            outDirZ = uZ;
        }

        double rssExcessTu = Math.Sqrt(sumSqExcessTu);
        double combinedExcessTu = Math.Min(MaxTurbulenceIntensity - AmbientTurbulenceBase,
            Math.Max(maxExcessTu, 0.70 * rssExcessTu));
        double tu = ambSpeed > 1e-4
            ? Math.Clamp(AmbientTurbulenceBase + combinedExcessTu, AmbientTurbulenceBase, MaxTurbulenceIntensity)
            : AmbientTurbulenceBase;

        double excessTu = Math.Max(0.0, tu - AmbientTurbulenceBase);
        double effectiveConvectiveSpeed = meanSpeed * (1.0 + ConvectiveTurbulenceGain * excessTu);

        // Dozier & Frew (1990) discrete azimuthal horizon sky-view factor V_d = (1/N) sum cos^2(H_i)
        // and terrain/obstacle view reflection gain C_t * alpha.
        double skyViewSum = 0.0;
        double reflectedSum = 0.0;
        for (int s = 0; s < HorizonSectorCount; s++)
        {
            double c = Math.Cos(sectorMaxHorizonRad[s]);
            double cosSq = c * c;
            skyViewSum += cosSq;
            if (sunAboveHorizon)
                reflectedSum += (1.0 - cosSq) * sectorAlbedoLit[s];
        }
        double skyViewFactor = Math.Clamp(skyViewSum / HorizonSectorCount, MinSkyViewFactor, 1.0);
        double reflectedGain = sunAboveHorizon
            ? Math.Clamp(reflectedSum / HorizonSectorCount, 0.0, 0.85)
            : 0.0;

        bool isShaded = sunAboveHorizon && directSunTransmit < 0.85;

        return new MicroShelterSample(
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(meanSpeed)),
            windXMps: SpeedMps.Mps(Fraction.Of(meanSpeed * outDirX)),
            windZMps: SpeedMps.Mps(Fraction.Of(meanSpeed * outDirZ)),
            turbulenceIntensityFrac: Fraction.Of(tu),
            effectiveConvectiveWindMps: SpeedMps.Mps(Fraction.Of(effectiveConvectiveSpeed)),
            directSunTransmitFrac: Fraction.Of(Math.Clamp(directSunTransmit, 0.0, 1.0)),
            skyViewFactorFrac: Fraction.Of(skyViewFactor),
            reflectedSolarGainFrac: Fraction.Of(reflectedGain),
            isInLeePocket: isInLeePocket,
            isInWrapAroundJet: isInWrapAroundJet,
            isShadedByObstacle: isShaded);
    }

    /// <summary>
    /// Collects nearby committed <see cref="WorldFeature"/> obstacles (boulders, rock overhangs,
    /// deadfall logs, conifer/deciduous trees, brush patches) plus 8 terrain/snowbank mounds at
    /// 4 m and 10 m radii around (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>).
    /// </summary>
    public static void CollectWorldObstacles(
        TerrainField terrain,
        WorldChunkStore chunks,
        RockiesWeatherModel weather,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination)
    {
        if (chunks is null) throw new ArgumentNullException(nameof(chunks));
        CollectObstaclesCore(terrain, chunks, weather, centerXMeters, centerZMeters, searchRadiusMeters, destination, materializeEcoCells: false);
    }

    /// <summary>
    /// Collects micro-shelter obstacles directly from <see cref="TerrainField.GetCellFeatures"/>
    /// (history-grown trees, shrubs, and fallen logs), optional committed fixture chunks, and snowbanks.
    /// </summary>
    public static void CollectCellObstacles(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter centerXMeters,
        Meter centerZMeters,
        Meter searchRadiusMeters,
        List<MicroObstacle> destination,
        WorldChunkStore? extraChunks = null)
        => CollectObstaclesCore(terrain, extraChunks, weather, centerXMeters, centerZMeters, searchRadiusMeters, destination, materializeEcoCells: true);

    private static void CollectObstaclesCore(
        TerrainField terrain,
        WorldChunkStore? chunks,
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

        double cx = centerXMeters.Meters().ToDisplayDouble();
        double cz = centerZMeters.Meters().ToDisplayDouble();
        double radius = Math.Max(0.0, searchRadiusMeters.Meters().ToDisplayDouble());
        double radiusSq = radius * radius;
        double coarseSq = (radius + 6.0) * (radius + 6.0);

        Meter pad = searchRadiusMeters + Meter.Create(4.0);
        int minSubX = WatershedHistoryConstants.WorldToSubCoord(centerXMeters - pad);
        int maxSubX = WatershedHistoryConstants.WorldToSubCoord(centerXMeters + pad);
        int minSubZ = WatershedHistoryConstants.WorldToSubCoord(centerZMeters - pad);
        int maxSubZ = WatershedHistoryConstants.WorldToSubCoord(centerZMeters + pad);

        for (int subZ = minSubZ; subZ <= maxSubZ; subZ++)
        {
            for (int subX = minSubX; subX <= maxSubX; subX++)
            {
                ChunkState? chunk = null;
                bool hasChunk = chunks is not null
                    && chunks.TryGet(new ChunkCoord(subX, subZ), out chunk)
                    && chunk is not null;

                if (materializeEcoCells)
                {
                    EcoCellFeaturesView eco = terrain.GetCellFeatures(subX, subZ);
                    AppendEcoCellObstacles(terrain, in eco, centerXMeters, centerZMeters, searchRadiusMeters, destination);
                    if (hasChunk)
                        AppendChunkFeatures(terrain, chunk!, cx, cz, radiusSq, coarseSq, skipEcoFeatures: true, destination);
                }
                else if (hasChunk)
                {
                    chunks!.SyncEcoFeaturesIfStale(terrain, chunk!);
                    AppendChunkFeatures(terrain, chunk!, cx, cz, radiusSq, coarseSq, skipEcoFeatures: false, destination);
                }
                else if (terrain.HasEcohydrologyCell(subX, subZ))
                {
                    EcoCellFeaturesView eco = terrain.GetCellFeatures(subX, subZ);
                    AppendEcoCellObstacles(terrain, in eco, centerXMeters, centerZMeters, searchRadiusMeters, destination);
                }
            }
        }

        AppendSnowbankMoundObstacles(terrain, weather, centerXMeters, centerZMeters, cx, cz, radius, destination);
    }

    private static void AppendChunkFeatures(
        TerrainField terrain,
        ChunkState chunk,
        double cx,
        double cz,
        double radiusSq,
        double coarseSq,
        bool skipEcoFeatures,
        List<MicroObstacle> destination)
    {
        List<WorldFeature> features = chunk.Features;
        for (int i = 0; i < features.Count; i++)
        {
            WorldFeature f = features[i];
            if (skipEcoFeatures && f.EcoStableId != 0UL)
                continue;
            double fx = f.XMeters.Meters().ToDisplayDouble();
            double fz = f.ZMeters.Meters().ToDisplayDouble();
            double dx = fx - cx;
            double dz = fz - cz;
            if (dx * dx + dz * dz > coarseSq)
                continue;
            AppendFeatureObstacles(terrain, f, fx, fz, cx, cz, radiusSq, destination);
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
            Meter h = Meter.Max(Meter.Create(0.25), t.HeightMeters);
            Meter trunkR = WorldChunkStore.EstimateTreeTrunkClearanceRadiusMeters(h);
            bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
            float yawRad = (float)(t.YawByte * (TwoPi / 256.0));

            if (isConifer)
            {
                Meter trunkDiam = (trunkR * Fraction.Of(1.4)).LimitTo(Meter.Create(0.25), Meter.Create(0.95));
                destination.Add(new MicroObstacle(
                    t.XMeters, t.ZMeters, baseY,
                    trunkDiam, trunkDiam, h * Fraction.Of(0.85),
                    yawRad, Fraction.Zero, Fraction.Of(0.16)));

                Fraction deadness = t.DeadnessFrac;
                Fraction boughPorosity = (Fraction.Of(0.42) + Fraction.Of(0.24) * Fraction.Max(Fraction.Zero, deadness - Fraction.Of(0.50)))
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
                0.0f, Fraction.Of(0.45), Fraction.Of(0.16)));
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
            Meter logLen = lg.LengthMeters.LimitTo(Meter.Create(2.0), Meter.Create(6.0));
            float yawRad = (float)lg.FallYawRad.Radians().ToDisplayDouble();
            destination.Add(new MicroObstacle(
                lg.XMeters, lg.ZMeters, baseY,
                logDiam, logLen, logDiam,
                yawRad, Fraction.Zero, Fraction.Of(0.18)));
        }
    }

    private static void EvaluateObstacleWind(
        double qx, double qy, double qz, double bodyH,
        double uX, double uZ, double lX, double lZ,
        double obsX, double obsZ, double obsBaseY, double obsW, double obsL, double obsH,
        double axX, double axZ, double azX, double azZ, double porosity,
        ref double prodShelter,
        ref double maxWrapSpeedup,
        ref double deflectLateralAccum,
        ref double deflectWeightSum,
        ref double maxExcessTu,
        ref double sumSqExcessTu,
        ref bool isInLeePocket,
        ref bool isInWrapAroundJet)
    {
        double overlapBot = Math.Max(qy, obsBaseY);
        double overlapTop = Math.Min(qy + bodyH, obsBaseY + obsH);
        if (overlapTop <= overlapBot)
            return;

        double verticalCover = Math.Clamp((overlapTop - overlapBot) / bodyH, 0.0, 1.0);
        // Logarithmic boundary-layer wind weighting: upper exposed torso receives faster skimming flow.
        double heightScaleRatio = Math.Clamp(obsH / Math.Max(0.25, bodyH), 0.0, 1.0);
        double heightWeight = Math.Clamp(Math.Pow(verticalCover, 1.25) * (0.25 + 0.75 * heightScaleRatio), 0.0, 1.0);
        if (heightWeight <= 0.01)
            return;

        double dx = qx - obsX;
        double dz = qz - obsZ;
        double alongWind = dx * uX + dz * uZ;
        double crossWind = dx * lX + dz * lZ;

        double projCrossL = (axX * lX + axZ * lZ) * obsL;
        double projCrossW = (azX * lX + azZ * lZ) * obsW;
        double wEff = Math.Max(0.20, Math.Sqrt(projCrossL * projCrossL + projCrossW * projCrossW));

        double projAlongL = (axX * uX + axZ * uZ) * obsL;
        double projAlongW = (azX * uX + azZ * uZ) * obsW;
        double dEff = Math.Max(0.20, Math.Sqrt(projAlongL * projAlongL + projAlongW * projAlongW));

        double absCross = Math.Abs(crossWind);
        double aspectW = wEff / obsH;
        double solidness = 1.0 - porosity;

        // 1. Upwind stagnation cushion (Martinuzzi & Tropea 1993: ~1.0 H upwind).
        double upwindDist = alongWind + 0.40 * dEff;
        if (upwindDist > -1.10 * obsH && upwindDist < 0.0 && absCross < 0.65 * wEff)
        {
            double axial = 1.0 - SmoothStep(0.0, 1.10 * obsH, -upwindDist);
            double lat = 1.0 - SmoothStep(0.35 * wEff, 0.65 * wEff, absCross);
            double cushionDrop = 0.36 * (0.45 + 0.55 * solidness) * axial * lat * heightWeight;
            prodShelter *= Math.Max(0.20, 1.0 - cushionDrop);
        }

        // 2. Lateral wrap-around horseshoe vortex jet (Hunt et al. 1978; Oke 1987).
        double jetAlongStart = -0.50 * obsH - 0.35 * dEff;
        double jetAlongEnd = 1.25 * obsH + 0.35 * dEff;
        double jetInner = 0.46 * wEff;
        double jetOuter = 0.50 * wEff + 0.95 * obsH;
        if (alongWind > jetAlongStart && alongWind < jetAlongEnd && absCross > jetInner && absCross < jetOuter)
        {
            double uAlong = (alongWind - jetAlongStart) / (jetAlongEnd - jetAlongStart);
            double axialEnv = Math.Sin(Math.PI * Math.Clamp(uAlong, 0.0, 1.0));
            double jetPeakCross = jetInner + 0.32 * obsH;
            double latEnv = absCross <= jetPeakCross
                ? SmoothStep(jetInner, jetPeakCross, absCross)
                : 1.0 - SmoothStep(jetPeakCross, jetOuter, absCross);

            double jetAmp = 0.32 * Math.Clamp(1.0 - 0.72 * porosity, 0.0, 1.0) * heightWeight * axialEnv * latEnv;
            double speedup = 1.0 + jetAmp;
            if (speedup > maxWrapSpeedup)
                maxWrapSpeedup = speedup;

            if (jetAmp >= 0.14)
                isInWrapAroundJet = true;

            double signCross = crossWind >= 0.0 ? 1.0 : -1.0;
            double wrapTurn = alongWind < 0.15 * obsH ? 0.24 : -0.14;
            deflectLateralAccum += signCross * wrapTurn * jetAmp;
            deflectWeightSum += jetAmp;

            double jetExcessTu = 0.06 * jetAmp / 0.32;
            maxExcessTu = Math.Max(maxExcessTu, jetExcessTu);
            sumSqExcessTu += jetExcessTu * jetExcessTu;
        }

        // 3. Lee wake shelter & shear turbulence (solid Martinuzzi & Tropea vs. porous Heisler & DeWalle / Wang & Takle).
        double leeDist = alongWind - 0.35 * dEff;
        if (alongWind > -0.15 * dEff)
        {
            double clampedLee = Math.Max(0.0, leeDist);
            double dOverH = clampedLee / obsH;
            double halfWakeW = 0.50 * wEff + 0.12 * clampedLee;
            double latEnv = 1.0 - SmoothStep(0.35 * halfWakeW, halfWakeW + 0.35 * obsH, absCross);
            if (latEnv <= 0.005)
                return;

            double bleedFactor = Math.Clamp(porosity / 0.45, 0.0, 1.0);
            double openFade = porosity <= 0.50 ? 1.0 : Math.Clamp(1.0 - (porosity - 0.50) / 0.50, 0.0, 1.0);

            ComputeSolidWakeProfile(dOverH, aspectW, out double solidDrop, out double solidExcessTu);
            ComputePorousWakeProfile(dOverH, aspectW, out double porousDrop, out double porousExcessTu);

            double drop = Lerp(solidDrop, porousDrop, bleedFactor) * openFade * latEnv * heightWeight;
            double excessTu = Lerp(solidExcessTu, porousExcessTu, bleedFactor) * openFade * latEnv * Math.Sqrt(heightWeight);

            prodShelter *= Math.Max(MinWindShelterFloor, 1.0 - drop);
            maxExcessTu = Math.Max(maxExcessTu, excessTu);
            sumSqExcessTu += excessTu * excessTu;

            if (drop >= 0.28)
                isInLeePocket = true;
        }
    }

    private static void ComputeSolidWakeProfile(
        double dOverH,
        double aspectW,
        out double drop,
        out double excessTu)
    {
        // Martinuzzi & Tropea (1993): solid reattachment X_R/H spans ~1.5 (W/H=1) to ~7.0 (W/H>=6).
        double wideT = Math.Clamp((aspectW - 1.0) / 5.0, 0.0, 1.0);
        double xr = 1.5 + 5.5 * Math.Pow(wideT, 0.75);
        double recoveryEnd = Math.Max(4.5, xr * 1.75);
        double maxDrop = 0.74 * (0.94 + 0.06 * wideT);

        if (dOverH <= xr)
        {
            double u = dOverH / xr;
            drop = maxDrop * (1.0 - 0.38 * u * u);
        }
        else if (dOverH < recoveryEnd)
        {
            double v = (dOverH - xr) / (recoveryEnd - xr);
            drop = (maxDrop * 0.62) * (1.0 - SmoothStep(0.0, 1.0, v));
        }
        else
        {
            drop = 0.0;
        }

        // Detached shear layer plunges near 0.65..1.5 X_R, while tight < 0.45 X_R pocket remains calmer.
        double tuPeakPos = 0.95 * xr;
        double tuRise = SmoothStep(0.05 * xr, tuPeakPos, dOverH);
        double tuDecay = 1.0 - SmoothStep(tuPeakPos, recoveryEnd * 1.25, dOverH);
        double pocketBase = 0.09 * (1.0 - SmoothStep(0.0, 0.55 * xr, dOverH));
        excessTu = Math.Clamp(pocketBase + 0.31 * tuRise * tuDecay, 0.0, 0.34);
    }

    private static void ComputePorousWakeProfile(
        double dOverH,
        double aspectW,
        out double drop,
        out double excessTu)
    {
        // Heisler & DeWalle (1988); Wang & Takle (1995-1997); Cleugh (1998):
        // ~40-50% porous windbreaks shelter out to 20-25 H with minimal shear turbulence.
        double wideT = Math.Clamp((aspectW - 0.5) / 2.5, 0.0, 1.0);
        double reach = 10.0 + 14.0 * wideT;

        if (dOverH >= reach)
        {
            drop = 0.0;
            excessTu = 0.0;
            return;
        }

        double peakDist = 2.8;
        if (dOverH <= peakDist)
        {
            double u = dOverH / peakDist;
            drop = 0.50 + 0.07 * SmoothStep(0.0, 1.0, u);
        }
        else
        {
            double v = (dOverH - peakDist) / (reach - peakDist);
            drop = 0.57 * Math.Pow(1.0 - v, 1.35);
        }

        double tuEnv = SmoothStep(0.0, 3.5, dOverH) * (1.0 - SmoothStep(4.0, reach * 0.95, dOverH));
        excessTu = 0.065 * tuEnv;
    }

    private static void EvaluateObstacleRadiation(
        double qx, double queryMidY, double qz,
        double sunX, double sunY, double sunZ, double sunHorizLen, double sunHorizX, double sunHorizZ, bool sunAboveHorizon,
        double obsX, double obsZ, double obsBaseY, double obsW, double obsL, double obsH,
        double axX, double axZ, double azX, double azZ, double porosity, double albedo,
        ref double directSunTransmit,
        Span<double> sectorMaxHorizonRad,
        Span<double> sectorAlbedoLit)
    {
        double obsTopY = obsBaseY + obsH;
        if (obsTopY <= queryMidY)
            return;

        double ox = obsX - qx;
        double oz = obsZ - qz;
        double dist = Math.Sqrt(ox * ox + oz * oz);
        if (dist < 1e-4)
            return;

        double rx = ox / dist;
        double rz = oz / dist;
        double tx = -rz;
        double tz = rx;

        double spanT = Math.Sqrt(
            Math.Pow((axX * tx + axZ * tz) * obsL, 2.0) +
            Math.Pow((azX * tx + azZ * tz) * obsW, 2.0));
        double depthR = Math.Sqrt(
            Math.Pow((axX * rx + axZ * rz) * obsL, 2.0) +
            Math.Pow((azX * rx + azZ * rz) * obsW, 2.0));

        double edgeDist = Math.Max(0.25, dist - 0.35 * depthR);
        double elevAngle = Math.Atan2(obsTopY - queryMidY, edgeDist);
        double skyOpacity = Math.Clamp(1.0 - 0.65 * porosity, 0.0, 1.0);
        double effElev = Math.Clamp(elevAngle * skyOpacity, 0.0, Math.PI * 0.48);

        double halfAzSpan = Math.Atan2(0.5 * spanT, edgeDist);
        double centerAz = WrapAngle0To2Pi(Math.Atan2(ox, oz));

        // Sunlit reflection intensity on the query-facing side of this obstacle.
        double faceLit = 0.0;
        if (sunAboveHorizon)
        {
            double sunDot = (-rx) * sunX + (-rz) * sunZ;
            faceLit = Math.Clamp(0.18 + 0.82 * Math.Max(0.0, sunDot) + 0.15 * sunY, 0.0, 1.0);
        }
        double sectorReflect = albedo * faceLit * (1.0 - 0.50 * porosity);

        double sectorWidth = TwoPi / HorizonSectorCount;
        for (int s = 0; s < HorizonSectorCount; s++)
        {
            double sectorAz = (s + 0.5) * sectorWidth;
            double dAz = Math.Abs(WrapAnglePi(sectorAz - centerAz));
            if (dAz <= halfAzSpan + 0.5 * sectorWidth)
            {
                if (effElev > sectorMaxHorizonRad[s])
                {
                    sectorMaxHorizonRad[s] = effElev;
                    sectorAlbedoLit[s] = sectorReflect;
                }
                else if (effElev > sectorMaxHorizonRad[s] * 0.90 && sectorReflect > sectorAlbedoLit[s])
                {
                    sectorAlbedoLit[s] = sectorReflect;
                }
            }
        }

        // Direct beam intersection along sun direction.
        if (sunAboveHorizon)
        {
            if (sunHorizLen < 1e-4)
            {
                if (dist < 0.5 * Math.Max(obsW, obsL))
                {
                    double beamTransmit = Math.Clamp(0.65 * porosity, 0.0, 0.98);
                    directSunTransmit = Math.Min(directSunTransmit, beamTransmit);
                }
                return;
            }

            double alongSun = ox * sunHorizX + oz * sunHorizZ;
            double perpX = -sunHorizZ;
            double perpZ = sunHorizX;
            double perpSun = Math.Abs(ox * perpX + oz * perpZ);

            double halfSpanSun = 0.5 * Math.Sqrt(
                Math.Pow((axX * perpX + axZ * perpZ) * obsL, 2.0) +
                Math.Pow((azX * perpX + azZ * perpZ) * obsW, 2.0));
            double halfDepthSun = 0.5 * Math.Sqrt(
                Math.Pow((axX * sunHorizX + axZ * sunHorizZ) * obsL, 2.0) +
                Math.Pow((azX * sunHorizX + azZ * sunHorizZ) * obsW, 2.0));

            double tEnter = Math.Max(0.0, alongSun - halfDepthSun);
            double tExit = alongSun + halfDepthSun;
            if (tExit > 0.0 && tExit > tEnter && perpSun < halfSpanSun + 0.15)
            {
                double tanSunElev = sunY / sunHorizLen;
                double rayYEnter = queryMidY + tEnter * tanSunElev;
                double rayYExit = queryMidY + tExit * tanSunElev;
                double hitMinY = Math.Max(obsBaseY, rayYEnter);
                double hitMaxY = Math.Min(obsTopY, rayYExit);
                if (hitMaxY > hitMinY)
                {
                    double lateralAtten = 1.0 - SmoothStep(Math.Max(0.0, halfSpanSun - 0.12), halfSpanSun + 0.15, perpSun);
                    double topAtten = 1.0 - SmoothStep(obsTopY - 0.12, obsTopY, hitMinY);
                    double hitWeight = lateralAtten * topAtten;
                    double blockedTransmit = Math.Clamp(0.65 * porosity, 0.0, 0.98);
                    double thisTransmit = Lerp(1.0, blockedTransmit, hitWeight);
                    directSunTransmit *= thisTransmit;
                }
            }
        }
    }

    private static void AppendFeatureObstacles(
        TerrainField terrain,
        WorldFeature f,
        double fx,
        double fz,
        double cx,
        double cz,
        double radiusSq,
        List<MicroObstacle> destination)
    {
        double h = Math.Max(0.25, f.HeightMeters.Meters().ToDisplayDouble());
        double s = Math.Max(0.25, f.ScaleFrac.ToDisplayDouble());
        float yaw = (float)f.YawRadians.ToDisplayDouble();
        double baseY = terrain.ElevationAt(f.XMeters, f.ZMeters).Meters().ToDisplayDouble();

        switch (f.Kind)
        {
            case FeatureKind.Boulder:
            case FeatureKind.RockOverhang:
            case FeatureKind.DeadfallLog:
            case FeatureKind.BrushPatch:
            {
                if (!TryGetFeatureObstacleBounds(f, out FeatureObstacleBounds bounds))
                    return;
                double obsX = bounds.CenterXMeters.Meters().ToDisplayDouble();
                double obsZ = bounds.CenterZMeters.Meters().ToDisplayDouble();
                if (!IsWithinRadiusSq(obsX, obsZ, cx, cz, radiusSq))
                    return;
                destination.Add(new MicroObstacle(
                    bounds.CenterXMeters, bounds.CenterZMeters, Meter.Create(baseY),
                    bounds.WidthMeters, bounds.LengthMeters, bounds.HeightMeters,
                    yaw, bounds.PorosityFrac, bounds.AlbedoFrac));
                break;
            }
            case FeatureKind.ConiferTree:
            {
                if (!IsWithinRadiusSq(fx, fz, cx, cz, radiusSq))
                    return;
                double trunkR = WorldChunkStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters).Meters().ToDisplayDouble();
                double trunkDiam = Math.Clamp(trunkR * 1.4, 0.25, 0.95);
                destination.Add(new MicroObstacle(
                    f.XMeters, f.ZMeters, Meter.Create(baseY),
                    Meter.Create(trunkDiam), Meter.Create(trunkDiam), Meter.Create(h * 0.85),
                    yaw, Fraction.Zero, Fraction.Of(0.16)));

                double deadness = Math.Clamp(f.DeadnessFrac.ToDisplayDouble(), 0.0, 1.0);
                double boughPorosity = Math.Clamp(0.42 + 0.24 * Math.Max(0.0, deadness - 0.50), 0.42, 0.66);
                double canopyDiam = Math.Clamp(h * 0.42 * s, 1.8, 5.2);
                double canopyH = Math.Clamp(h * 0.72, 1.6, 8.0);
                destination.Add(new MicroObstacle(
                    f.XMeters, f.ZMeters, Meter.Create(baseY + 0.25),
                    Meter.Create(canopyDiam), Meter.Create(canopyDiam), Meter.Create(canopyH),
                    yaw, Fraction.Of(boughPorosity), Fraction.Of(0.14), isTreeCanopy: true));
                break;
            }
            case FeatureKind.DeciduousTree:
            {
                if (!IsWithinRadiusSq(fx, fz, cx, cz, radiusSq))
                    return;
                double trunkR = WorldChunkStore.EstimateTreeTrunkClearanceRadiusMeters(f.HeightMeters).Meters().ToDisplayDouble();
                double trunkDiam = Math.Clamp(trunkR * 1.2, 0.20, 0.70);
                destination.Add(new MicroObstacle(
                    f.XMeters, f.ZMeters, Meter.Create(baseY),
                    Meter.Create(trunkDiam), Meter.Create(trunkDiam), Meter.Create(h * 0.85),
                    yaw, Fraction.Zero, Fraction.Of(0.24)));

                double crownBaseOffset = Math.Max(1.8, h * 0.36);
                double crownDiam = Math.Clamp(h * 0.40 * s, 1.6, 4.8);
                double crownH = Math.Max(1.2, h - crownBaseOffset);
                destination.Add(new MicroObstacle(
                    f.XMeters, f.ZMeters, Meter.Create(baseY + crownBaseOffset),
                    Meter.Create(crownDiam), Meter.Create(crownDiam), Meter.Create(crownH),
                    yaw, Fraction.Of(0.55), Fraction.Of(0.18), isTreeCanopy: true));
                break;
            }
        }
    }

    internal static bool TryGetFeatureObstacleBounds(WorldFeature feature, out FeatureObstacleBounds bounds)
    {
        Meter h = Meter.Max(Meter.Create(0.25), feature.HeightMeters);
        Fraction s = Fraction.Max(Fraction.Of(0.25), feature.ScaleFrac);

        switch (feature.Kind)
        {
            case FeatureKind.Boulder:
            {
                Meter rockR = WorldChunkStore.EstimateRockLandmarkRadiusMeters(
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
                    diam * Fraction.Of(0.5) + Meter.Create(1.8),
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
                Meter rockR = WorldChunkStore.EstimateRockLandmarkRadiusMeters(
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
                Meter logDiam = Meter.Meters((Fraction.Of(0.45) + Fraction.Of(0.16) * s).LimitTo(Fraction.Of(0.45), Fraction.Of(0.75)));
                Meter logLen = Meter.Meters((Fraction.Of(3.6) * s).LimitTo(Fraction.Of(3.0), Fraction.Of(4.5)));
                bounds = new FeatureObstacleBounds(
                    feature.XMeters,
                    feature.ZMeters,
                    logDiam,
                    logLen,
                    logDiam,
                    Fraction.Zero,
                    Fraction.Of(0.18),
                    Meter.Create(3.6),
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
        double cx,
        double cz,
        double searchRadiusMeters,
        List<MicroObstacle> destination)
    {
        double centerGroundY = terrain.ElevationAt(centerXMeters, centerZMeters).Meters().ToDisplayDouble();
        double centerSnowDepth = ComputeSnowDepthMeters(terrain, weather, centerXMeters, centerZMeters, centerGroundY);
        double centerSurfaceY = centerGroundY + centerSnowDepth;

        // 8 azimuthal mound directions staggered across the 4 m (cardinal) and 10 m (intercardinal) rings,
        // plus inner 4 m intercardinal / outer 10 m cardinal sampling when searchRadius permits.
        const int azimuthCount = 8;
        for (int r = 0; r < SnowbankRingRadiiMeters.Length; r++)
        {
            double ringR = SnowbankRingRadiiMeters[r];
            if (ringR > searchRadiusMeters)
                continue;

            double moundWidth = SnowbankRingWidthsMeters[r];
            double azOffset = r == 0 ? 0.0 : Math.PI / azimuthCount;
            int step = 2; // 4 samples per ring => 8 total terrain + snowbank mounds (4 at 4 m, 4 at 10 m)

            for (int k = 0; k < azimuthCount; k += step)
            {
                double az = k * (TwoPi / azimuthCount) + azOffset;
                double sx = cx + ringR * Math.Sin(az);
                double sz = cz - ringR * Math.Cos(az);
                Meter xm = Meter.Create(sx);
                Meter zm = Meter.Create(sz);

                double groundY = terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                double snowDepth = ComputeSnowDepthMeters(terrain, weather, xm, zm, groundY);
                double riseAboveCenter = (groundY + snowDepth) - centerSurfaceY;
                if (riseAboveCenter < 0.35)
                    continue;

                bool snowCovered = snowDepth >= 0.05 || terrain.SurfaceAt(xm, zm) == "snow";
                double albedo = snowCovered ? 0.72 : 0.24;

                destination.Add(new MicroObstacle(
                    xm, zm, Meter.Create(centerSurfaceY),
                    Meter.Create(moundWidth), Meter.Create(moundWidth), Meter.Create(riseAboveCenter),
                    0.0f, Fraction.Zero, Fraction.Of(albedo)));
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
        double sweM = Math.Max(0.0, weather.SampleSnowSweMeters(elevAslMeters, normalXFrac, normalYFrac, normalZFrac, canopyShadeFrac).Meters().ToDisplayDouble());
        if (sweM <= 1e-5)
            return Meter.Zero;

        TempC airTemp = weather.SampleAirTempC(elevAslMeters);
        double estDepth = sweM * 3.5;
        double bulkDensity = weather.ComputeSnowBulkDensityKgPerM3(Meter.Create(estDepth), weather.DayOfYear, airTemp).ToDisplayDouble();
        return Meter.Create(sweM * (1000.0 / Math.Max(85.0, bulkDensity)));
    }

    internal static Meter ComputeSnowDepthFromSweMeters(
        RockiesWeatherModel weather,
        Meter elevAslMeters,
        float normalX,
        float normalY,
        float normalZ,
        Fraction canopyShadeFrac)
        => ComputeSnowDepthFromSweMeters(
            weather,
            elevAslMeters,
            Fraction.Of(normalX),
            Fraction.Of(normalY),
            Fraction.Of(normalZ),
            canopyShadeFrac);

    internal static Meter ComputeSnowSurfaceDepthMeters(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Meter localGroundYMeters)
    {
        return Meter.Create(ComputeSnowDepthMeters(
            terrain, weather, xMeters, zMeters, localGroundYMeters.Meters().ToDisplayDouble()));
    }

    private static double ComputeSnowDepthMeters(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        double localGroundY)
    {
        WaterSample water = terrain.WaterAt(xMeters, zMeters);
        if (water.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters)
            return 0.0;

        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(Meter.Create(localGroundY));
        (Fraction dhdxFrac, Fraction dhdzFrac) = terrain.GradientAt(xMeters, zMeters);
        double dhdx = dhdxFrac.ToDisplayDouble();
        double dhdz = dhdzFrac.ToDisplayDouble();
        double invNorm = 1.0 / Math.Sqrt(dhdx * dhdx + 1.0 + dhdz * dhdz);
        float nx = (float)(-dhdx * invNorm);
        float ny = (float)invNorm;
        float nz = (float)(-dhdz * invNorm);

        Meter fullDepth = ComputeSnowDepthFromSweMeters(weather, elevAsl, nx, ny, nz, Fraction.Zero);
        double fullDepthM = fullDepth.Meters().ToDisplayDouble();
        if (fullDepthM <= 0.0)
            return 0.0;

        double tanRepose = SnowpackPhysics.SnowAngleOfReposeTanFrac.ToDisplayDouble();
        double kCreep = Math.Min(fullDepthM, Math.Max(0.06, fullDepthM * SnowpackPhysics.SnowCreepShoulderFrac.ToDisplayDouble()));
        double fullReachM = Math.Min(3.5, (fullDepthM + kCreep) / tanRepose);
        if (fullReachM > 1e-4)
        {
            double cx = xMeters.Meters().ToDisplayDouble();
            double cz = zMeters.Meters().ToDisplayDouble();
            double minOpenWaterDistM = double.PositiveInfinity;
            double prevNonHitR = 0.0;
            double r = Math.Min(0.15, fullReachM);

            while (r <= fullReachM + 1e-6)
            {
                bool foundAtRing = false;
                double hitCos = 1.0;
                double hitSin = 0.0;
                for (int dir = 0; dir < 8; dir++)
                {
                    double ang = dir * (Math.PI * 0.25);
                    double cosA = Math.Cos(ang);
                    double sinA = Math.Sin(ang);
                    Meter sx = Meter.Create(cx + r * cosA);
                    Meter sz = Meter.Create(cz + r * sinA);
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
                    double lo = prevNonHitR;
                    double hi = r;
                    for (int b = 0; b < 3; b++)
                    {
                        double mid = 0.5 * (lo + hi);
                        Meter mx = Meter.Create(cx + mid * hitCos);
                        Meter mz = Meter.Create(cz + mid * hitSin);
                        if (terrain.WaterAt(mx, mz).WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters)
                            hi = mid;
                        else
                            lo = mid;
                    }
                    minOpenWaterDistM = hi;
                    break;
                }

                prevNonHitR = r;
                if (r >= fullReachM - 1e-6)
                    break;
                double stepR = r < 0.60 - 1e-6 ? 0.15 : 0.35;
                r = Math.Min(fullReachM, r + stepR);
            }

            if (double.IsFinite(minOpenWaterDistM))
                return SnowpackPhysics.ComputeCreekReposeSnowDepthMeters(
                    fullDepth, Meter.Create(minOpenWaterDistM)).Meters().ToDisplayDouble();
        }

        return fullDepthM;
    }

    private static bool IsWithinRadiusSq(double x, double z, double cx, double cz, double radiusSq)
    {
        double dx = x - cx;
        double dz = z - cz;
        return dx * dx + dz * dz <= radiusSq;
    }

    private static double SmoothStep(double e0, double e1, double x)
    {
        if (e1 <= e0)
            return x >= e1 ? 1.0 : 0.0;
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double WrapAngle0To2Pi(double rad)
    {
        double r = rad % TwoPi;
        return r < 0.0 ? r + TwoPi : r;
    }

    private static double WrapAnglePi(double rad)
    {
        double r = (rad + Math.PI) % TwoPi;
        if (r < 0.0) r += TwoPi;
        return r - Math.PI;
    }
}
