using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Physical snowpack bearing support, bulk density, boot sinkage, and Richmond et al. (2019) / Pandolf (1976)
/// locomotion terrain resistance evaluated at a terrain point.
/// </summary>
public readonly record struct SnowSupportSample(
    Meter SnowDepthMeters,
    DensityKgPerM3 BulkDensityKgPerM3,
    PressureKpa CompressiveStrengthKpa,
    Meter BootSinkageMeters,
    TerrainMultiplier SnowTerrainMultiplier,
    Fraction WeakZoneFrac);

/// <summary>
/// Canonical centered obstacle geometry shared across wind micro-shelter, obstacle snow drift,
/// and sub-snow weakening queries.
/// <see cref="ObsYawRadians"/> is already normalized to the obstacle-frame length axis
/// <c>(+cos(ObsYawRadians), -sin(ObsYawRadians))</c> and width axis <c>(+sin(ObsYawRadians), +cos(ObsYawRadians))</c>,
/// while <see cref="WorldFeature.XMeters"/>/<see cref="WorldFeature.ZMeters"/> preserves the log butt-end seam.
/// </summary>
public readonly record struct FeatureObstacleBounds(
    Meter CenterXMeters,
    Meter CenterZMeters,
    AngleRad ObsYawRadians,
    Meter HalfLengthMeters,
    Meter HalfWidthMeters,
    Meter ExposedHeightMeters,
    Fraction PorosityFrac,
    Fraction AlbedoFrac,
    Meter WeaknessCheckRadiusMeters,
    bool IsRockOrLog)
{
    public Meter LengthMeters => HalfLengthMeters * Fraction.Of(2.0);
    public Meter WidthMeters => HalfWidthMeters * Fraction.Of(2.0);
}

internal readonly record struct LocalCanopySample(
    Fraction TotalShadeFrac,
    Fraction EvergreenShadeFrac,
    Fraction SnowThroughfallFrac);

/// <summary>
/// Snowpack physical constants, SWE-to-depth conversion, shoreline repose, and redistribution helpers grounded in:
/// - Perla (1978, J. Glaciol.) &amp; McClung &amp; Schaerer (2006, The Avalanche Handbook): 32° angle of repose
/// - Losleben (1990) &amp; Erickson et al. (2005): Niwot Ridge winter-spring prevailing WNW wind climatology
/// - Liston &amp; Sturm (1998, SnowTran-3D), Winstral et al. (2002), Liston &amp; Elder (2006), &amp; Cionco (1978)
/// - Tabler (1975, 2003), Pomeroy &amp; Gray (1995), &amp; Beyers et al. (2004): bluff-body &amp; porous-barrier drift/scour
/// - Hedstrom &amp; Pomeroy (1998), Pomeroy et al. (1998), Molotch et al. (2007), Sturm (1992), &amp; Musselman et al. (2008): conifer canopy snow interception &amp; sublimation
/// - Sicart et al. (2004) &amp; Musselman et al. (2008): dark-trunk radiative spring melt collars
/// - Colbeck (1982) &amp; Sturm et al. (1997): depth-hoar vapor gradient weakening around rocks and sub-snow voids
/// - Mellor (1975), Shapiro et al. (1997), Sturm et al. (2010), Pandolf, Haisman &amp; Goldman (1976), &amp; Richmond et al. (2015, 2019, Applied Ergonomics 74:48–54)
/// </summary>
public static class SnowpackPhysics
{
    /// <summary>
    /// Tangent of the settled alpine snowpack angle of repose, tan(32°) ≈ 0.62486935
    /// (Perla 1978, J. Glaciol.; McClung &amp; Schaerer 2006).
    /// </summary>
    public static readonly Fraction SnowAngleOfReposeTanFrac = Fraction.Of(0.62486935);

    /// <summary>
    /// Minimum open liquid water depth (0.005 m) that melts falling snow to zero depth [D].
    /// </summary>
    public static readonly Meter OpenWaterSnowMeltDepthMeters = Meter.Create(0.005);

    /// <summary>
    /// Depth-proportional thermal and viscous-creep shoulder rounding fraction [D]
    /// (McClung &amp; Schaerer 2006).
    /// </summary>
    public static readonly Fraction SnowCreepShoulderFrac = Fraction.Of(0.35);

    /// <summary>
    /// East (+X) unit component of Colorado Front Range winter-spring prevailing blowing-snow wind
    /// (from WNW 290° toward ESE 110° in +X East / +Z South coordinates; Losleben 1990; Erickson et al. 2005).
    /// </summary>
    public static readonly Fraction PrevailingWinterWindDirXFrac = Fraction.Of(0.93969262);

    /// <summary>
    /// South (+Z) unit component of Colorado Front Range winter-spring prevailing blowing-snow wind
    /// (from WNW 290° toward ESE 110° in +X East / +Z South coordinates; Losleben 1990; Erickson et al. 2005).
    /// </summary>
    public static readonly Fraction PrevailingWinterWindDirZFrac = Fraction.Of(0.34202014);

    /// <summary>
    /// Representative Niwot Ridge alpine winter blowing-snow event wind speed (9.5 m/s),
    /// well above the ~5 m/s snow saltation threshold (Liston &amp; Sturm 1998; Erickson et al. 2005).
    /// </summary>
    public static readonly SpeedMps PrevailingWinterBlowingWindSpeedMps = SpeedMps.Mps(Fraction.Of(9.5));

    // [D] Numerical & physical discretization constants
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Meter MinCreepShoulderMeters = Meter.Create(0.06); // [D]
    private static readonly Meter MaxShorelineSearchReachMeters = Meter.Create(3.5); // [D]
    private static readonly Meter MinSnowSweMeters = Meter.Create(1e-5); // [D]
    private static readonly Meter MinObstacleDimensionMeters = Meter.Create(0.02); // [D]
    private static readonly Meter MinEffectiveObstacleSpanMeters = Meter.Create(0.20); // [D]
    private static readonly Meter MinBoulderExposedHeightMeters = Meter.Create(0.35); // [D]
    private static readonly Fraction SolidPorosityBlendLow = Fraction.Of(0.10); // [D] Tabler (2003)
    private static readonly Fraction SolidPorosityBlendHigh = Fraction.Of(0.35); // [D]
    private static readonly Meter MaxObstacleWakeHeightMeters = Meter.Create(2.5); // [D]
    private static readonly Meter MaxObstacleWakeReachMeters = Meter.Create(16.0); // [D]
    private static readonly Fraction CanopySublimationFrac = Fraction.Of(0.35); // Molotch et al. (2007)
    private static readonly Fraction CanopyUnloadFrac = Fraction.One - CanopySublimationFrac; // 0.65
    private static readonly Fraction CanopyPitInnerFlatFrac = Fraction.Of(0.15); // [D]
    private static readonly Fraction CanopyPitDiskMeanWeight =
        CanopyPitInnerFlatFrac + Fraction.Of(0.30) * (Fraction.One - CanopyPitInnerFlatFrac) * (Fraction.One - CanopyPitInnerFlatFrac);
    private static readonly Fraction DripAnnulusInnerMult = Fraction.Of(0.85); // [D]
    private static readonly Fraction DripAnnulusOuterMult = Fraction.Of(1.65); // [D]
    private static readonly Fraction DripAnnulusAreaRatio =
        Fraction.One / (DripAnnulusOuterMult * DripAnnulusOuterMult - DripAnnulusInnerMult * DripAnnulusInnerMult);
    private static readonly Fraction DripBermAnnulusMeanWeight = Fraction.Of(0.50);
    private static readonly AreaM2 HikingBootSoleAreaM2 = AreaM2.SquareMeters(0.025); // Richmond et al. (2015)
    private static readonly Meter MaxHipSinkageMeters = Meter.Create(1.10); // [D]
    private static readonly Meter MinSnowLocomotionDepthMeters = Meter.Create(0.02); // [D] bare-ground / trace snow threshold
    private static readonly Meter FullSnowLocomotionDepthMeters = Meter.Create(0.04); // [D] full Richmond curve onset
    private static readonly Meter MinKinematicSinkageMeters = Meter.Create(0.02); // [D]
    private static readonly DensityKgPerM3 MinSnowBulkDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(85.0));
    private static readonly DensityKgPerM3 MaxSnowBulkDensityKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(597.5));
    private static readonly DensityKgPerM3 ReferenceSnowDensity100KgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(100.0));
    private static readonly DensityKgPerM3 ReferenceSnowDensity350KgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(350.0));
    private static readonly DensityKgPerM3 WindSlabMaxDensityBonusKgPerM3 = DensityKgPerM3.KgPerM3(Fraction.Of(85.0)); // [D]
    private static readonly PressureKpa MinEffectiveStrengthKpa = PressureKpa.Kpa(Fraction.Of(0.25)); // [D]
    private static readonly MassKg MinBodyMassKg = MassKg.Kg(Fraction.Of(20.0)); // [D]
    private static readonly MassKg DefaultBodyMassKg = MassKg.Kg(Fraction.Of(75.0)); // [D]
    private static readonly SpeedMps FirmCrustMaxSpeedMps = SpeedMps.Mps(Fraction.Of(5.3)); // [D]
    private static readonly SpeedMps DeepPostholeCrawlFloorMps = SpeedMps.Mps(Fraction.Of(0.12)); // [D]
    private static readonly Fraction ConiferInterceptionExtinctionCoeff = Fraction.Of(0.42); // Hedstrom & Pomeroy (1998)
    private static readonly Fraction LivingConiferWinterLai = Fraction.Of(3.2); // [D]
    private static readonly Meter ConiferShadeRadiusMeters = Meter.Create(5.2);
    private static readonly Meter DeciduousShadeRadiusMeters = Meter.Create(4.2);
    private static readonly Fraction CanopyShadeCutoffMult = Fraction.Of(2.5);
    private static readonly Fraction ConiferShadeWeight = Fraction.Of(0.65);
    private static readonly Fraction DeciduousShadeWeight = Fraction.Of(0.35);
    private static readonly Fraction MinLivingTreeFrac = Fraction.Of(0.05);
    private static readonly Fraction MinDeciduousPhenologyFrac = Fraction.Of(0.20);

    /// <summary>
    /// Projects an oriented ellipse/box footprint with length along <c>(+cos(obsYaw), -sin(obsYaw))</c>
    /// and width along <c>(+sin(obsYaw), +cos(obsYaw))</c> onto orthogonal horizontal unit axes
    /// (<paramref name="alongX"/>, <paramref name="alongZ"/>) and (<paramref name="crossX"/>, <paramref name="crossZ"/>).
    /// </summary>
    internal static void ProjectOrientedEllipseSpans(
        Meter lengthMeters,
        Meter widthMeters,
        Fraction axX,
        Fraction axZ,
        Fraction azX,
        Fraction azZ,
        Fraction alongX,
        Fraction alongZ,
        Fraction crossX,
        Fraction crossZ,
        Meter minSpanMeters,
        out Meter alongSpanMeters,
        out Meter crossSpanMeters)
    {
        Fraction projCrossL = (lengthMeters * (axX * crossX + axZ * crossZ)).Meters();
        Fraction projCrossW = (widthMeters * (azX * crossX + azZ * crossZ)).Meters();
        crossSpanMeters = Meter.Max(minSpanMeters, Meter.Meters((projCrossL * projCrossL + projCrossW * projCrossW).Sqrt()));

        Fraction projAlongL = (lengthMeters * (axX * alongX + axZ * alongZ)).Meters();
        Fraction projAlongW = (widthMeters * (azX * alongX + azZ * alongZ)).Meters();
        alongSpanMeters = Meter.Max(minSpanMeters, Meter.Meters((projAlongL * projAlongL + projAlongW * projAlongW).Sqrt()));
    }

    internal static LocalCanopySample EvaluateLocalCanopy(
        Meter xMeters,
        Meter zMeters,
        WorldCellStore? cells,
        TerrainField? terrain = null,
        Fraction? dayOfYear = null)
    {
        Fraction evergreenShade = Fraction.Zero;
        Fraction deciduousShade = Fraction.Zero;
        Fraction maxConiferInterception = Fraction.Zero;

        CellCoord centerCoord = CellCoord.FromWorld(xMeters, zMeters);
        Fraction coniferRSq = ConiferShadeRadiusMeters.Meters() * ConiferShadeRadiusMeters.Meters();
        Fraction deciduousRSq = DeciduousShadeRadiusMeters.Meters() * DeciduousShadeRadiusMeters.Meters();
        Fraction fallbackPhenology = ResolveFallbackDeciduousPhenology(dayOfYear);

        for (int cz = -1; cz <= 1; cz++)
        {
            for (int cx = -1; cx <= 1; cx++)
            {
                int subX = centerCoord.CellX + cx;
                int subZ = centerCoord.CellZ + cz;
                var coord = new CellCoord(subX, subZ);
                bool hasEcoCell = terrain is not null && terrain.HasEcohydrologyCell(subX, subZ);

                if (cells is not null && cells.TryGet(coord, out CellState? cell) && cell is not null)
                {
                    IReadOnlyList<WorldFeature> features = cell.Features;
                    Fraction? cachedPhen = null;
                    for (int i = 0; i < features.Count; i++)
                    {
                        WorldFeature f = features[i];
                        if (f.Kind != FeatureKind.ConiferTree && f.Kind != FeatureKind.DeciduousTree)
                            continue;

                        bool isConifer = f.Kind == FeatureKind.ConiferTree;
                        Fraction phen = isConifer
                            ? Fraction.One
                            : (cachedPhen ??= hasEcoCell
                                ? terrain!.GetCellFeatures(subX, subZ, materializeIfCompacted: false).PhenologyFrac.Max(MinDeciduousPhenologyFrac)
                                : fallbackPhenology);
                        Meter height = Meter.Max(Meter.Create(2.0), f.HeightMeters);
                        Fraction crownScale = f.CrownRadiusMeters > Meter.Zero && height > MinObstacleDimensionMeters
                            ? (f.CrownRadiusMeters / (height * Fraction.Of(0.21))).LimitTo(Fraction.Of(0.35), Fraction.Of(1.65))
                            : f.ScaleFrac.Max(Fraction.Of(0.4));

                        AccumulateTreeCanopy(
                            xMeters, zMeters,
                            f.XMeters, f.ZMeters,
                            isConifer, height, crownScale, f.DeadnessFrac.Limit01(), phen,
                            coniferRSq, deciduousRSq,
                            ref evergreenShade, ref deciduousShade, ref maxConiferInterception);
                    }
                }
                else if (hasEcoCell)
                {
                    EcoCellFeaturesView view = terrain!.GetCellFeatures(subX, subZ, materializeIfCompacted: false);
                    ReadOnlySpan<EcoTree> ecoTrees = view.Trees.Span;
                    Fraction phen = view.PhenologyFrac.Max(MinDeciduousPhenologyFrac);
                    for (int i = 0; i < ecoTrees.Length; i++)
                    {
                        ref readonly EcoTree t = ref ecoTrees[i];
                        if (t.IsDead)
                            continue;

                        bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
                        Meter height = Meter.Max(Meter.Create(2.0), t.HeightMeters);
                        Meter nominalCrown = height * Fraction.Of(0.21);
                        Fraction crownScale = t.CrownRadiusMeters > Meter.Zero && nominalCrown > MinObstacleDimensionMeters
                            ? (t.CrownRadiusMeters / nominalCrown).LimitTo(Fraction.Of(0.35), Fraction.Of(1.65))
                            : Fraction.One;

                        AccumulateTreeCanopy(
                            xMeters, zMeters,
                            t.XMeters, t.ZMeters,
                            isConifer, height, crownScale, t.DeadnessFrac, phen,
                            coniferRSq, deciduousRSq,
                            ref evergreenShade, ref deciduousShade, ref maxConiferInterception);
                    }
                }
            }
        }

        Fraction totalShadeFrac = (evergreenShade + deciduousShade).Limit01();
        Fraction clampedEvergreen = evergreenShade.Limit01();
        Fraction coniferInterceptionFromStand = Fraction.One
            - (-ConiferInterceptionExtinctionCoeff * (LivingConiferWinterLai * Fraction.Of(0.65) * clampedEvergreen)).Exp();
        Fraction effectiveInterception = Fraction.Max(maxConiferInterception, coniferInterceptionFromStand);
        Fraction snowThroughfallFrac = (Fraction.One - effectiveInterception).LimitTo(Fraction.Of(0.15), Fraction.One);

        return new LocalCanopySample(totalShadeFrac, clampedEvergreen, snowThroughfallFrac);
    }

    private static Fraction ResolveFallbackDeciduousPhenology(Fraction? dayOfYear)
    {
        // When no ecohydrology cell is present, default to dormant winter bare-branch phenology
        // in cold months rather than full summer leaf cover.
        if (!dayOfYear.HasValue || !dayOfYear.Value.IsFinite())
            return MinDeciduousPhenologyFrac;

        Fraction doy = dayOfYear.Value;
        Fraction springLeafOut = ModelMath.SmoothStep(Fraction.Of(125.0), Fraction.Of(165.0), doy);
        Fraction autumnLeafDrop = Fraction.One - ModelMath.SmoothStep(Fraction.Of(255.0), Fraction.Of(290.0), doy);
        return Fraction.Max(MinDeciduousPhenologyFrac, springLeafOut * autumnLeafDrop);
    }

    private static void AccumulateTreeCanopy(
        Meter queryXMeters,
        Meter queryZMeters,
        Meter treeXMeters,
        Meter treeZMeters,
        bool isConifer,
        Meter treeHeightMeters,
        Fraction crownScaleFrac,
        Fraction deadnessFrac,
        Fraction deciduousPhenologyFrac,
        Fraction coniferRSq,
        Fraction deciduousRSq,
        ref Fraction evergreenShade,
        ref Fraction deciduousShade,
        ref Fraction maxConiferInterception)
    {
        Fraction livingFrac = (Fraction.One - deadnessFrac.Limit01()).Limit01();
        if (livingFrac <= MinLivingTreeFrac)
            return;

        Fraction dx = (treeXMeters - queryXMeters).Meters();
        Fraction dz = (treeZMeters - queryZMeters).Meters();
        Fraction dSq = dx * dx + dz * dz;

        if (isConifer)
        {
            if (dSq < coniferRSq * CanopyShadeCutoffMult)
                evergreenShade += ConiferShadeWeight * livingFrac * (-(dSq / coniferRSq)).Exp();

            // Share exact radial interception profile with ComputeConiferCanopySnowFactors.
            Meter dist = Meter.Meters(dSq.Sqrt());
            ComputeConiferCanopySnowFactors(
                treeHeightMeters, crownScaleFrac, deadnessFrac, dist,
                out Fraction interceptionDeficitFrac, out _);
            if (interceptionDeficitFrac > maxConiferInterception)
                maxConiferInterception = interceptionDeficitFrac;
        }
        else if (dSq < deciduousRSq * CanopyShadeCutoffMult)
        {
            deciduousShade += DeciduousShadeWeight * deciduousPhenologyFrac * livingFrac * (-(dSq / deciduousRSq)).Exp();
        }
    }

    /// <summary>
    /// Converts snow water equivalent (SWE) to physical snowpack depth using Sturm et al. (2010)
    /// seasonal bulk snow density.
    /// </summary>
    internal static Meter ConvertSweToDepthMeters(Meter sweMeters, Fraction dayOfYear, TempC airTempC)
    {
        if (!sweMeters.IsFinite() || sweMeters <= MinSnowSweMeters)
            return Meter.Zero;

        Meter estDepth = sweMeters * Fraction.Of(3.5);
        DensityKgPerM3 bulkDensity = DensityKgPerM3.Max(
            MinSnowBulkDensityKgPerM3,
            RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(estDepth, dayOfYear, airTempC));
        return sweMeters * (UnifiedWatershedConstants.WaterDensityKgPerM3 / bulkDensity);
    }

    internal static Meter ComputeAuthoritativeUnclippedSnowDepthMeters(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac)
    {
        Meter sweMeters;
        if (weather.Override == RockiesWeatherOverride.Auto
            && terrain.TrySampleWatershedSnowSweMeters(xMeters, zMeters, out Meter wsSwe))
        {
            sweMeters = wsSwe;
        }
        else
        {
            sweMeters = Meter.Max(
                Meter.Zero,
                weather.SampleSnowSweMeters(elevAslMeters, normalXFrac, normalYFrac, normalZFrac, canopyShadeFrac));
        }

        if (sweMeters <= MinSnowSweMeters)
            return Meter.Zero;

        TempC airTemp = weather.SampleAirTempC(elevAslMeters);
        return ConvertSweToDepthMeters(sweMeters, weather.DayOfYear, airTemp);
    }

    /// <summary>
    /// Computes authoritative snow surface depth including open-water creek zeroing and 32° angle-of-repose
    /// shoreline taper by scanning all 8 compass rays and taking the minimum open-water distance.
    /// </summary>
    internal static Meter ComputeAuthoritativeSnowSurfaceDepthMeters(
        TerrainField terrain,
        RockiesWeatherModel weather,
        Meter xMeters,
        Meter zMeters,
        Meter localGroundYMeters,
        Fraction canopyShadeFrac = default,
        WaterSample? preSampledWater = null)
    {
        WaterSample water = preSampledWater ?? terrain.WaterAt(xMeters, zMeters);
        if (water.WaterDepthMeters > OpenWaterSnowMeltDepthMeters)
            return Meter.Zero;

        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(localGroundYMeters);
        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(xMeters, zMeters);
        Fraction invNorm = Fraction.One / (dhdx * dhdx + Fraction.One + dhdz * dhdz).Sqrt();
        Fraction nx = -dhdx * invNorm;
        Fraction ny = invNorm;
        Fraction nz = -dhdz * invNorm;

        Meter fullDepth = ComputeAuthoritativeUnclippedSnowDepthMeters(
            terrain, weather, xMeters, zMeters, elevAsl, nx, ny, nz, canopyShadeFrac);
        if (fullDepth <= Meter.Zero)
            return Meter.Zero;

        return ApplyShorelineReposeMeters(terrain, xMeters, zMeters, fullDepth);
    }

    internal static Meter ComputeAuthoritativeSnowSurfaceDepthAtForecastMeters(
        TerrainField terrain,
        RockiesWeatherModel weather,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        Meter xMeters,
        Meter zMeters,
        Meter localGroundYMeters,
        Fraction canopyShadeFrac = default,
        WaterSample? preSampledWater = null)
    {
        WaterSample water = preSampledWater ?? terrain.WaterAt(xMeters, zMeters);
        if (water.WaterDepthMeters > OpenWaterSnowMeltDepthMeters)
            return Meter.Zero;

        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(localGroundYMeters);
        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(xMeters, zMeters);
        Fraction invNorm = Fraction.One / (dhdx * dhdx + Fraction.One + dhdz * dhdz).Sqrt();
        Fraction nx = -dhdx * invNorm;
        Fraction ny = invNorm;
        Fraction nz = -dhdz * invNorm;

        return ComputeAuthoritativeSnowSurfaceDepthAtForecastMeters(
            terrain, weather, in forecast, xMeters, zMeters, elevAsl,
            nx, ny, nz, canopyShadeFrac, in water);
    }

    internal static Meter ComputeAuthoritativeSnowSurfaceDepthAtForecastMeters(
        TerrainField terrain,
        RockiesWeatherModel weather,
        in RockiesWeatherModel.WeatherForecastHandle forecast,
        Meter xMeters,
        Meter zMeters,
        Meter elevAslMeters,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac,
        Fraction canopyShadeFrac,
        in WaterSample preSampledWater)
    {
        if (preSampledWater.WaterDepthMeters > OpenWaterSnowMeltDepthMeters)
            return Meter.Zero;

        Meter sweMeters;
        if (forecast.Override == RockiesWeatherOverride.Auto
            && terrain.TrySampleWatershedSnowSweMeters(xMeters, zMeters, out Meter wsSwe))
        {
            sweMeters = wsSwe;
        }
        else
        {
            sweMeters = Meter.Max(
                Meter.Zero,
                weather.SampleSnowSweAtForecast(in forecast, elevAslMeters, normalXFrac, normalYFrac, normalZFrac, canopyShadeFrac));
        }

        if (sweMeters <= MinSnowSweMeters)
            return Meter.Zero;

        TempC airTemp = weather.SampleAirTempAtForecastC(in forecast, elevAslMeters);
        Meter fullDepth = ConvertSweToDepthMeters(sweMeters, forecast.DayOfYear, airTemp);
        if (fullDepth <= Meter.Zero)
            return Meter.Zero;

        return ApplyShorelineReposeMeters(terrain, xMeters, zMeters, fullDepth);
    }

    internal static Meter ApplyShorelineReposeMeters(
        TerrainField terrain,
        Meter xMeters,
        Meter zMeters,
        Meter fullDepthMeters)
    {
        if (fullDepthMeters <= Meter.Zero)
            return Meter.Zero;

        Meter kCreep = Meter.Min(fullDepthMeters, Meter.Max(MinCreepShoulderMeters, fullDepthMeters * SnowCreepShoulderFrac));
        Meter fullReach = Meter.Min(MaxShorelineSearchReachMeters, (fullDepthMeters + kCreep) / SnowAngleOfReposeTanFrac);
        if (fullReach <= Meter.Create(1e-4))
            return fullDepthMeters;

        Meter minOpenWaterDist = Meter.Zero;
        bool foundWater = false;
        Meter prevNonHitR = Meter.Zero;
        Meter r = Meter.Min(Meter.Create(0.15), fullReach);
        Meter eps = Meter.Create(1e-6);

        while (r <= fullReach + eps)
        {
            // Scan all 8 compass directions at this ring and refine every wet ray so the true minimum
            // distance to open water wins on asymmetric shorelines (e.g. close creek vs distant lake).
            for (int dir = 0; dir < 8; dir++)
            {
                AngleRad ang = AngleRad.Pi * (Fraction.Of(0.25) * Fraction.Of(dir));
                Fraction cosA = ang.Cos();
                Fraction sinA = ang.Sin();
                Meter sx = xMeters + r * cosA;
                Meter sz = zMeters + r * sinA;
                if (terrain.WaterAt(sx, sz).WaterDepthMeters <= OpenWaterSnowMeltDepthMeters)
                    continue;

                Meter lo = prevNonHitR;
                Meter hi = r;
                for (int b = 0; b < 3; b++)
                {
                    Meter mid = (lo + hi) * HalfFrac;
                    Meter mx = xMeters + mid * cosA;
                    Meter mz = zMeters + mid * sinA;
                    if (terrain.WaterAt(mx, mz).WaterDepthMeters > OpenWaterSnowMeltDepthMeters)
                        hi = mid;
                    else
                        lo = mid;
                }

                if (!foundWater || hi < minOpenWaterDist)
                {
                    minOpenWaterDist = hi;
                    foundWater = true;
                }
            }

            if (foundWater)
                return ComputeCreekReposeSnowDepthMeters(fullDepthMeters, minOpenWaterDist);

            prevNonHitR = r;
            if (r >= fullReach - eps)
                break;
            Meter stepR = r < Meter.Create(0.60) - eps ? Meter.Create(0.15) : Meter.Create(0.35);
            r = Meter.Min(fullReach, r + stepR);
        }

        return fullDepthMeters;
    }

    /// <summary>
    /// Computes snowpack depth tapering from zero at open water (<paramref name="distToOpenWaterMeters"/> = 0)
    /// up to <paramref name="fullSnowDepthMeters"/> along a 32° angle-of-repose bank profile with C1
    /// polynomial smooth-min creep rounding <c>k = min(d_full, max(0.06, 0.35 * d_full))</c> [D].
    /// </summary>
    public static Meter ComputeCreekReposeSnowDepthMeters(
        Meter fullSnowDepthMeters,
        Meter distToOpenWaterMeters)
    {
        if (!fullSnowDepthMeters.IsFinite() || !distToOpenWaterMeters.IsFinite()
            || fullSnowDepthMeters <= Meter.Zero || distToOpenWaterMeters <= Meter.Zero)
            return Meter.Zero;

        Meter dRepose = distToOpenWaterMeters * SnowAngleOfReposeTanFrac;
        Meter kCreep = Meter.Min(
            fullSnowDepthMeters,
            Meter.Max(MinCreepShoulderMeters, fullSnowDepthMeters * SnowCreepShoulderFrac));
        if (dRepose >= fullSnowDepthMeters + kCreep)
            return fullSnowDepthMeters;

        Fraction hRep = (HalfFrac + HalfFrac * ((dRepose - fullSnowDepthMeters) / kCreep)).Limit01();
        Meter depth = (dRepose + (fullSnowDepthMeters - dRepose) * hRep) - kCreep * hRep * (Fraction.One - hRep);
        return Meter.Max(Meter.Zero, depth);
    }

    /// <summary>
    /// Evaluates the seasonal topographic wind-drift snow accumulation multiplier via
    /// <see cref="RockiesWindField.SampleAtFreeStreamWind"/> under prevailing Niwot Ridge winter
    /// blowing-snow climatology (always using winter climatology temperature so drifts do not shift
    /// with live hourly air temperature or diverge between mesh generation and locomotion physics).
    /// </summary>
    public static Fraction ComputeTopographicDriftMultiplierFrac(
        TerrainField terrain,
        RockiesWeatherModel? weather,
        Meter xMeters,
        Meter zMeters,
        Fraction canopyShadeFrac)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        _ = weather;

        Meter elevAsl = terrain.Geology.SampleEffectiveAslMeters(terrain.RawElevationAt(xMeters, zMeters));
        TempC winterClimatologyTempC = RockiesWeatherModel.ComputeWinterClimatologyAirTempC(elevAsl);

        LocalWindSample wind = RockiesWindField.SampleAtFreeStreamWind(
            terrain,
            xMeters,
            zMeters,
            PrevailingWinterBlowingWindSpeedMps,
            PrevailingWinterWindDirXFrac,
            PrevailingWinterWindDirZFrac,
            canopyShadeFrac,
            winterClimatologyTempC);
        return wind.SnowDriftMultiplierFrac;
    }

    /// <summary>
    /// Evaluates bluff-body or porous-barrier snow redistribution around a single obstacle
    /// (Tabler 1975, 2003; Pomeroy &amp; Gray 1995; Beyers et al. 2004).
    /// </summary>
    public static Fraction EvaluateObstacleSnowRedistributionFrac(
        Meter queryXMeters,
        Meter queryZMeters,
        Meter obsXMeters,
        Meter obsZMeters,
        Meter obsWidthMeters,
        Meter obsLengthMeters,
        Meter obsHeightMeters,
        AngleRad obsYawRadians,
        Fraction obsPorosityFrac,
        Fraction windDirXFrac,
        Fraction windDirZFrac,
        Fraction canopyShelterFrac)
    {
        if (!obsWidthMeters.IsFinite() || !obsLengthMeters.IsFinite() || !obsHeightMeters.IsFinite()
            || obsWidthMeters <= MinObstacleDimensionMeters
            || obsLengthMeters <= MinObstacleDimensionMeters
            || obsHeightMeters <= MinObstacleDimensionMeters)
            return Fraction.One;

        if (!queryXMeters.IsFinite() || !queryZMeters.IsFinite()
            || !obsXMeters.IsFinite() || !obsZMeters.IsFinite())
            return Fraction.One;

        Fraction uX = windDirXFrac;
        Fraction uZ = windDirZFrac;
        Fraction windLen = (uX.IsFinite() && uZ.IsFinite())
            ? (uX * uX + uZ * uZ).Sqrt()
            : Fraction.Zero;
        if (windLen > Fraction.Of(1e-6))
        {
            uX /= windLen;
            uZ /= windLen;
        }
        else
        {
            uX = PrevailingWinterWindDirXFrac;
            uZ = PrevailingWinterWindDirZFrac;
        }
        Fraction lX = -uZ;
        Fraction lZ = uX;

        Meter dx = queryXMeters - obsXMeters;
        Meter dz = queryZMeters - obsZMeters;
        Meter along = dx * uX + dz * uZ;
        Meter cross = dx * lX + dz * lZ;
        Meter absCross = cross.Abs();

        Fraction cosYaw = obsYawRadians.Cos();
        Fraction sinYaw = obsYawRadians.Sin();
        ProjectOrientedEllipseSpans(
            obsLengthMeters, obsWidthMeters,
            cosYaw, -sinYaw, sinYaw, cosYaw,
            uX, uZ, lX, lZ,
            MinEffectiveObstacleSpanMeters,
            out Meter dEff, out Meter wEff);

        Fraction porosity = obsPorosityFrac.Limit01();
        Fraction shelter = canopyShelterFrac.Limit01();
        Fraction exposure = Fraction.One - Fraction.Of(0.80) * shelter;
        Meter hClamped = Meter.Min(obsHeightMeters, MaxObstacleWakeHeightMeters);
        Fraction hNorm = (hClamped / MaxObstacleWakeHeightMeters).Limit01();
        Fraction lowHeightScale = ModelMath.SmoothStep(Meter.Create(0.05), Meter.Create(0.85), hClamped);

        Fraction porousBlend = ModelMath.SmoothStep(SolidPorosityBlendLow, SolidPorosityBlendHigh, porosity);
        Fraction solidMult = porousBlend < Fraction.One
            ? EvaluateSolidObstacleMultiplier(along, cross, absCross, wEff, dEff, hClamped, hNorm, lowHeightScale, exposure)
            : Fraction.One;
        Fraction porousMult = porousBlend > Fraction.Zero
            ? EvaluatePorousObstacleMultiplier(along, cross, absCross, wEff, dEff, hClamped, hNorm, lowHeightScale, exposure, porosity)
            : Fraction.One;

        return ModelMath.Lerp(solidMult, porousMult, porousBlend);
    }

    /// <summary>
    /// Computes mass-conserving conifer canopy snow interception deficit and drip-line unloading berm gain
    /// directly from an <see cref="EcoTree"/>. Deciduous trees and dead snags return zero.
    /// </summary>
    public static void ComputeEcoTreeCanopySnowFactors(
        in EcoTree tree,
        Meter distFromTrunkMeters,
        out Fraction interceptionDeficitFrac,
        out Fraction dripBermGainFrac)
    {
        if (tree.IsDead || tree.Guild is not (PlantGuild.SubalpineConifer or PlantGuild.MontanePine)
            || tree.HeightMeters <= MinObstacleDimensionMeters)
        {
            interceptionDeficitFrac = Fraction.Zero;
            dripBermGainFrac = Fraction.Zero;
            return;
        }

        Meter nominalCrown = tree.HeightMeters * Fraction.Of(0.21);
        Fraction crownScale = nominalCrown > MinObstacleDimensionMeters
            ? (tree.CrownRadiusMeters / nominalCrown).LimitTo(Fraction.Of(0.35), Fraction.Of(1.65))
            : Fraction.One;
        ComputeConiferCanopySnowFactors(
            tree.HeightMeters,
            crownScale,
            tree.DeadnessFrac,
            distFromTrunkMeters,
            out interceptionDeficitFrac,
            out dripBermGainFrac);
    }

    /// <summary>
    /// Computes mass-conserving conifer canopy snow interception deficit and drip-line unloading berm gain
    /// (Hedstrom &amp; Pomeroy 1998; Pomeroy et al. 1998; Molotch et al. 2007; Sturm 1992; Musselman et al. 2008).
    /// </summary>
    public static void ComputeConiferCanopySnowFactors(
        Meter treeHeightMeters,
        Fraction crownScaleFrac,
        Fraction deadnessFrac,
        Meter distFromTrunkMeters,
        out Fraction interceptionDeficitFrac,
        out Fraction dripBermGainFrac)
    {
        Fraction deadness = deadnessFrac.Limit01();
        Fraction liveFoliage = (Fraction.One - deadness).Limit01();
        if (!treeHeightMeters.IsFinite() || !crownScaleFrac.IsFinite() || !distFromTrunkMeters.IsFinite()
            || treeHeightMeters <= MinObstacleDimensionMeters
            || crownScaleFrac <= Fraction.Zero
            || distFromTrunkMeters < Meter.Zero
            || liveFoliage <= Fraction.Of(1e-6))
        {
            interceptionDeficitFrac = Fraction.Zero;
            dripBermGainFrac = Fraction.Zero;
            return;
        }

        Fraction hMaturity = ModelMath.SmoothStep(Meter.Create(1.0), Meter.Create(15.0), treeHeightMeters);
        Fraction crownLaiScale = crownScaleFrac.Max(Fraction.Zero).Sqrt().LimitTo(Fraction.Zero, Fraction.Of(1.35));
        Fraction laiWinter = Fraction.Of(4.4) * liveFoliage * hMaturity * crownLaiScale;

        Fraction cI = Fraction.One - (-ConiferInterceptionExtinctionCoeff * laiWinter).Exp();
        Fraction clearanceAtten = Fraction.One - Fraction.Of(0.18) * ModelMath.SmoothStep(Meter.Create(16.0), Meter.Create(28.0), treeHeightMeters);
        Fraction cIEff = cI * clearanceAtten;

        Meter crownRadius = (treeHeightMeters * Fraction.Of(0.21) * crownScaleFrac.Max(Fraction.Zero))
            .LimitTo(Meter.Create(0.75), Meter.Create(2.8));
        Fraction u = distFromTrunkMeters / crownRadius;

        Fraction deficit = Fraction.Zero;
        if (u < Fraction.One)
        {
            Fraction radialPit = Fraction.One - ModelMath.SmoothStep(CanopyPitInnerFlatFrac, Fraction.One, u);
            deficit = cIEff * radialPit;
        }

        Fraction berm = Fraction.Zero;
        if (u > DripAnnulusInnerMult && u < DripAnnulusOuterMult)
        {
            Fraction t = (u - DripAnnulusInnerMult) / (DripAnnulusOuterMult - DripAnnulusInnerMult);
            Fraction sinPiT = (Fraction.Pi * t).Sin();
            Fraction radialBerm = sinPiT * sinPiT;
            Fraction peakBerm = CanopyUnloadFrac * cIEff * DripAnnulusAreaRatio * (CanopyPitDiskMeanWeight / DripBermAnnulusMeanWeight);
            berm = peakBerm * radialBerm;
        }

        interceptionDeficitFrac = deficit.Limit01();
        dripBermGainFrac = berm.Max(Fraction.Zero);
    }

    /// <summary>
    /// Computes dark-trunk shortwave absorption and longwave radiative thaw collar fraction around any tree trunk
    /// during spring melt across <c>[trunkR, trunkR + 0.65 m]</c> [D] (Sicart et al. 2004; Musselman et al. 2008).
    /// </summary>
    public static Fraction ComputeTrunkRadiativeMeltFrac(
        Meter trunkRadiusMeters,
        Meter distFromTrunkMeters,
        Fraction springMeltFrac)
    {
        Fraction melt = springMeltFrac.Limit01();
        if (melt <= Fraction.Of(1e-6) || !trunkRadiusMeters.IsFinite() || !distFromTrunkMeters.IsFinite()
            || distFromTrunkMeters < Meter.Zero)
            return Fraction.Zero;

        Meter effTrunkR = Meter.Max(Meter.Create(0.05), trunkRadiusMeters);
        Meter collarOuter = effTrunkR + Meter.Create(0.65); // [D]
        if (distFromTrunkMeters >= collarOuter)
            return Fraction.Zero;

        Fraction radial = distFromTrunkMeters <= effTrunkR
            ? Fraction.One
            : (Fraction.One - ModelMath.SmoothStep(effTrunkR, collarOuter, distFromTrunkMeters)).Pow(Fraction.Of(1.15));
        return (melt * radial).Limit01();
    }

    /// <summary>
    /// Evaluates mechanical snow-weakening fraction [0, 1] around a rotated obstacle footprint
    /// (Colbeck 1982; Sturm et al. 1997; McClung &amp; Schaerer 2006; Sicart et al. 2004).
    /// </summary>
    public static Fraction EvaluateObstacleSnowWeaknessFrac(
        Meter queryXMeters,
        Meter queryZMeters,
        Meter obsXMeters,
        Meter obsZMeters,
        Meter obsWidthMeters,
        Meter obsLengthMeters,
        Meter obsHeightMeters,
        AngleRad obsYawRadians,
        bool isRockOrLog,
        Fraction springMeltFrac)
    {
        if (!obsWidthMeters.IsFinite() || !obsLengthMeters.IsFinite() || !obsHeightMeters.IsFinite()
            || obsWidthMeters <= MinObstacleDimensionMeters
            || obsLengthMeters <= MinObstacleDimensionMeters
            || obsHeightMeters <= MinObstacleDimensionMeters)
            return Fraction.Zero;

        if (!queryXMeters.IsFinite() || !queryZMeters.IsFinite()
            || !obsXMeters.IsFinite() || !obsZMeters.IsFinite())
            return Fraction.Zero;

        Fraction melt = springMeltFrac.Limit01();
        if (!isRockOrLog && melt <= Fraction.Of(1e-6))
            return Fraction.Zero;

        Fraction cosYaw = obsYawRadians.Cos();
        Fraction sinYaw = obsYawRadians.Sin();
        Meter dx = queryXMeters - obsXMeters;
        Meter dz = queryZMeters - obsZMeters;
        Meter localAlongL = dx * cosYaw + dz * (-sinYaw);
        Meter localAlongW = dx * sinYaw + dz * cosYaw;

        Meter exL = Meter.Max(Meter.Zero, localAlongL.Abs() - obsLengthMeters * HalfFrac);
        Meter exW = Meter.Max(Meter.Zero, localAlongW.Abs() - obsWidthMeters * HalfFrac);
        Meter surfaceDist = Meter.Meters((exL.Meters() * exL.Meters() + exW.Meters() * exW.Meters()).Sqrt());

        Fraction winterWeak = Fraction.Zero;
        if (isRockOrLog)
        {
            Meter hScale = Meter.Min(obsHeightMeters, Meter.Create(2.2));
            Meter reach = Meter.Create(0.65) + hScale * Fraction.Of(0.22); // [D]
            if (surfaceDist < reach)
            {
                Fraction amp = (Fraction.Of(0.68) + Fraction.Of(0.12) * hScale.Meters()).LimitTo(Fraction.Of(0.68), Fraction.Of(0.90)); // [D]
                winterWeak = amp * (Fraction.One - ModelMath.SmoothStep(Meter.Zero, reach, surfaceDist));
            }
        }

        Fraction springWeak = Fraction.Zero;
        if (melt > Fraction.Of(1e-6))
        {
            Meter springReach = Meter.Create(0.72); // [D]
            if (surfaceDist < springReach)
                springWeak = (isRockOrLog ? Fraction.Of(0.65) : Fraction.Of(0.80))
                    * melt * (Fraction.One - ModelMath.SmoothStep(Meter.Zero, springReach, surfaceDist));
        }

        Fraction combined = Fraction.One - (Fraction.One - winterWeak) * (Fraction.One - springWeak);
        return combined.Limit01();
    }

    /// <summary>
    /// Evaluates unconfined snow compressive strength, effective bulk density, boot sinkage, and
    /// Richmond, Potter, Looney &amp; Santee (2019, Applied Ergonomics 74:48–54) cubic snow terrain locomotion
    /// multiplier with a smooth thin-snow onset ramp across [0.02, 0.04] m [D].
    /// </summary>
    public static SnowSupportSample EvaluateSnowSupport(
        Meter snowDepthMeters,
        DensityKgPerM3 snowBulkDensityKgPerM3,
        Fraction emergentDriftMultFrac,
        Fraction obstacleWeaknessFrac,
        Fraction springMeltFrac,
        MassKg bodyMassKg,
        LoadKg externalLoadKg)
    {
        Meter depth = (snowDepthMeters.IsFinite() && snowDepthMeters > Meter.Zero) ? snowDepthMeters : Meter.Zero;
        DensityKgPerM3 baseDensity = snowBulkDensityKgPerM3.LimitTo(MinSnowBulkDensityKgPerM3, MaxSnowBulkDensityKgPerM3);
        Fraction driftMult = emergentDriftMultFrac.IsFinite() ? emergentDriftMultFrac.Max(Fraction.Zero) : Fraction.One;

        DensityKgPerM3 windSlabBonus = driftMult > Fraction.One
            ? WindSlabMaxDensityBonusKgPerM3 * ModelMath.SmoothStep(Fraction.One, Fraction.Of(1.65), driftMult)
            : DensityKgPerM3.Zero;
        DensityKgPerM3 effDensity = (baseDensity + windSlabBonus).LimitTo(MinSnowBulkDensityKgPerM3, MaxSnowBulkDensityKgPerM3);

        PressureKpa sigmaC = PressureKpa.Kpa(
            Fraction.Of(0.72) * (effDensity / ReferenceSnowDensity100KgPerM3).Pow(Fraction.Of(3.40)));

        Fraction obsWeak = obstacleWeaknessFrac.IsFinite() ? obstacleWeaknessFrac.Limit01() : Fraction.Zero;
        Fraction melt = springMeltFrac.IsFinite() ? springMeltFrac.Limit01() : Fraction.Zero;
        Fraction ambientMeltWeak = Fraction.Of(0.82) * melt; // [D]
        Fraction weakFrac = (Fraction.One - (Fraction.One - obsWeak) * (Fraction.One - ambientMeltWeak)).Limit01();
        PressureKpa sigmaEff = PressureKpa.Max(
            MinEffectiveStrengthKpa,
            sigmaC * (Fraction.One - Fraction.Of(0.90) * weakFrac)); // [D]

        if (depth <= MinSnowLocomotionDepthMeters)
        {
            return new SnowSupportSample(
                SnowDepthMeters: depth,
                BulkDensityKgPerM3: effDensity,
                CompressiveStrengthKpa: sigmaEff,
                BootSinkageMeters: Meter.Zero,
                SnowTerrainMultiplier: TerrainMultiplier.One,
                WeakZoneFrac: weakFrac);
        }

        MassKg bodyKg = bodyMassKg.IsFinite() ? MassKg.Max(MinBodyMassKg, bodyMassKg) : DefaultBodyMassKg;
        LoadKg loadKg = externalLoadKg.IsFinite() ? LoadKg.Max(LoadKg.Zero, externalLoadKg) : LoadKg.Zero;
        MassKg totalMassKg = bodyKg + loadKg;

        PressureKpa bootPressure = PressureKpa.Kpa(
            (totalMassKg.Kg() * AccelerationMps2.StandardGravity.Mps2())
            / (HikingBootSoleAreaM2.SquareMeters() * Fraction.Of(1000.0)));
        Fraction stressRatio = bootPressure / sigmaEff;

        Meter maxSinkage = Meter.Min(depth, MaxHipSinkageMeters);
        Meter crustIndent = Meter.Min(
            maxSinkage,
            Meter.Create(0.01) + Meter.Create(0.03) * (stressRatio / Fraction.Of(0.40)).Min(Fraction.One));
        Fraction collapseFrac = ModelMath.SmoothStep(Fraction.Of(0.40), Fraction.Of(1.65), stressRatio); // [D]
        Meter rawSinkage = (crustIndent + (maxSinkage - crustIndent) * collapseFrac).LimitTo(Meter.Zero, maxSinkage);

        // Smooth thin-snow onset ramp across [0.02, 0.04] m eliminates the 37-45% metabolic cliff at 0.02 m.
        Fraction onsetRamp = ModelMath.SmoothStep(MinSnowLocomotionDepthMeters, FullSnowLocomotionDepthMeters, depth);
        Meter sinkage = rawSinkage * onsetRamp;
        TerrainMultiplier fullMult = ComputeSnowTerrainMultiplier(rawSinkage);
        TerrainMultiplier terrainMult = TerrainMultiplier.Factor(
            ModelMath.Lerp(Fraction.One, fullMult.Factor(), onsetRamp));

        return new SnowSupportSample(
            SnowDepthMeters: depth,
            BulkDensityKgPerM3: effDensity,
            CompressiveStrengthKpa: sigmaEff,
            BootSinkageMeters: sinkage,
            SnowTerrainMultiplier: terrainMult,
            WeakZoneFrac: weakFrac);
    }

    /// <summary>
    /// Computes the Richmond, Potter, Looney &amp; Santee (2019, Applied Ergonomics 74:48–54) cubic snow
    /// locomotion terrain coefficient <c>eta(z_cm) = 1.2604 + 0.1072 z_cm + 0.0001 z_cm^2 + 0.0005 z_cm^3</c>
    /// (building on Pandolf, Haisman &amp; Goldman 1976) from boot sinkage <paramref name="bootSinkageMeters"/>.
    /// </summary>
    public static TerrainMultiplier ComputeSnowTerrainMultiplier(Meter bootSinkageMeters)
    {
        Fraction zCm = bootSinkageMeters.IsFinite()
            ? (bootSinkageMeters.Meters() * Fraction.Of(100.0)).LimitTo(Fraction.Zero, MaxHipSinkageMeters.Meters() * Fraction.Of(100.0))
            : Fraction.Zero;
        Fraction eta = Fraction.Of(1.2604)
            + Fraction.Of(0.1072) * zCm
            + Fraction.Of(0.0001) * zCm * zCm
            + Fraction.Of(0.0005) * zCm * zCm * zCm;
        return TerrainMultiplier.Factor(eta);
    }

    /// <summary>
    /// Computes the kinematic step-cycle leg-extraction and stride-shortening ceiling speed in snow
    /// (Pandolf et al. 1976; Richmond et al. 2019) from boot sinkage and bulk snow density.
    /// </summary>
    public static SpeedMps ComputeSnowKinematicMaxSpeedMps(
        Meter bootSinkageMeters,
        DensityKgPerM3 snowDensityKgPerM3)
    {
        if (!bootSinkageMeters.IsFinite() || bootSinkageMeters <= MinKinematicSinkageMeters)
            return FirmCrustMaxSpeedMps;

        Meter zM = (bootSinkageMeters - MinKinematicSinkageMeters).LimitTo(Meter.Zero, MaxHipSinkageMeters);
        Fraction z = zM.Meters();
        Fraction rhoScale = Fraction.Of(0.80)
            + Fraction.Of(0.20) * (snowDensityKgPerM3 / ReferenceSnowDensity350KgPerM3).LimitTo(Fraction.Of(0.25), Fraction.Of(1.70)); // [D]
        SpeedMps maxSpeed = FirmCrustMaxSpeedMps / (Fraction.One + Fraction.Of(14.5) * z * rhoScale + Fraction.Of(22.0) * z * z * rhoScale); // [D]
        return maxSpeed.LimitTo(DeepPostholeCrawlFloorMps, FirmCrustMaxSpeedMps);
    }

    /// <summary>
    /// Pure physical SWE-to-snow-depth converter incorporating cliff shedding, canopy tree-well/drip-berm
    /// modulation, topographic/obstacle drift multiplier, bulk snow density, and optional open-water repose.
    /// Pass <see cref="UnifiedWatershedConstants.SnowDensityKgPerM3"/> (310 kg/m^3) for visual snow displacement
    /// parity with terrain clipmap shaders, or Sturm seasonal bulk density for physical snowpack depth.
    /// </summary>
    public static Meter ComputeSnowDepthFromFactorsMeters(
        Meter sweMeters,
        DensityKgPerM3 bulkDensityKgPerM3,
        Fraction bareNormalYFrac,
        Meter? distToOpenWaterMeters,
        Fraction treeWellDeficitFrac,
        Fraction dripBermGainFrac,
        Fraction emergentDriftMultFrac)
    {
        Fraction cliffOk = ModelMath.SmoothStep(Fraction.Of(0.52), Fraction.Of(0.78), bareNormalYFrac);
        if (cliffOk <= Fraction.Of(0.001) || !sweMeters.IsFinite() || sweMeters <= Meter.Zero)
            return Meter.Zero;

        DensityKgPerM3 safeDensity = bulkDensityKgPerM3.LimitTo(MinSnowBulkDensityKgPerM3, MaxSnowBulkDensityKgPerM3);
        Fraction treeWellFactor = Fraction.Max(
            Fraction.Of(0.08),
            Fraction.One - treeWellDeficitFrac + dripBermGainFrac);
        Fraction depthPerSwe = UnifiedWatershedConstants.WaterDensityKgPerM3 / safeDensity;
        Fraction driftScale = emergentDriftMultFrac.IsFinite()
            ? Fraction.Max(Fraction.Zero, emergentDriftMultFrac)
            : Fraction.One;
        Meter dFull = Meter.Meters(
            Fraction.Max(Fraction.Zero, sweMeters.Meters() * driftScale * treeWellFactor * depthPerSwe)
            * cliffOk);

        if (!distToOpenWaterMeters.HasValue || !distToOpenWaterMeters.Value.IsFinite())
            return dFull;

        return ComputeCreekReposeSnowDepthMeters(dFull, distToOpenWaterMeters.Value);
    }

    /// <summary>
    /// Derives canonical centered obstacle bounds and sign-normalized <see cref="FeatureObstacleBounds.ObsYawRadians"/>
    /// from a <see cref="WorldFeature"/> (shared by micro-shelter wind, obstacle snow drift, sub-snow weakening,
    /// and 3D terrain snow meshing). Preserves <see cref="WorldFeature.XMeters"/>/<see cref="WorldFeature.ZMeters"/>
    /// as the butt-end origin for <see cref="FeatureKind.DeadfallLog"/>.
    /// </summary>
    public static bool TryGetFeatureObstacleBounds(WorldFeature? feature, out FeatureObstacleBounds bounds)
    {
        if (feature is null)
        {
            bounds = default;
            return false;
        }

        Fraction scale = Fraction.Max(Fraction.Of(0.25), feature.ScaleFrac);
        Meter exposedH = feature.ExposedHeightMeters > Meter.Zero
            ? feature.ExposedHeightMeters
            : feature.HeightMeters;
        Meter rockR = WorldCellStore.RockFootprintRadiusMeters(feature);

        switch (feature.Kind)
        {
            case FeatureKind.Boulder:
            {
                if (feature.ExposedHeightMeters < MinBoulderExposedHeightMeters)
                {
                    bounds = default;
                    return false;
                }

                Meter radius = rockR > Meter.Zero ? rockR : feature.RadiusMeters;
                bounds = new FeatureObstacleBounds(
                    CenterXMeters: feature.XMeters,
                    CenterZMeters: feature.ZMeters,
                    ObsYawRadians: AngleRad.Zero,
                    HalfLengthMeters: radius,
                    HalfWidthMeters: radius,
                    ExposedHeightMeters: feature.ExposedHeightMeters,
                    PorosityFrac: Fraction.Zero,
                    AlbedoFrac: Fraction.Of(0.22),
                    WeaknessCheckRadiusMeters: radius + Meter.Create(1.8),
                    IsRockOrLog: true);
                return true;
            }
            case FeatureKind.RockOverhang:
            {
                Meter targetH = Meter.Max(Meter.Create(2.0), exposedH);
                Meter shiftDist = Meter.Create(0.35) * scale + targetH * Fraction.Of(0.12);
                AngleRad yaw = feature.YawRadians;
                Meter obsX = feature.XMeters - shiftDist * yaw.Sin();
                Meter obsZ = feature.ZMeters - shiftDist * yaw.Cos();
                Meter obsW = Meter.Max(Meter.Create(1.8), rockR * Fraction.Of(1.3));
                Meter obsL = Meter.Max(Meter.Create(2.4), rockR * Fraction.Of(1.8));
                Meter obsH = targetH * Fraction.Of(0.92);
                bounds = new FeatureObstacleBounds(
                    CenterXMeters: obsX,
                    CenterZMeters: obsZ,
                    ObsYawRadians: yaw,
                    HalfLengthMeters: obsL * HalfFrac,
                    HalfWidthMeters: obsW * HalfFrac,
                    ExposedHeightMeters: obsH,
                    PorosityFrac: Fraction.Zero,
                    AlbedoFrac: Fraction.Of(0.20),
                    WeaknessCheckRadiusMeters: rockR + Meter.Create(2.5),
                    IsRockOrLog: true);
                return true;
            }
            case FeatureKind.DeadfallLog:
            {
                Meter logDiam = feature.RadiusMeters > Meter.Zero
                    ? (feature.RadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(0.30), Meter.Create(0.75))
                    : Meter.Meters((Fraction.Of(0.45) + Fraction.Of(0.16) * scale).LimitTo(Fraction.Of(0.45), Fraction.Of(0.75)));
                // Preserve full Rockies fallen trunk lengths (6-22 m) without artificial upper clamps.
                Meter logLen = feature.LengthMeters > Meter.Zero
                    ? Meter.Max(Meter.Create(2.0), feature.LengthMeters)
                    : Meter.Max(Meter.Create(3.0), Meter.Create(3.6) * scale);
                // WorldFeature stores the butt-end (stump) origin with FallYaw along (+cos, +sin);
                // obstacle frame length axis is (+cos(ObsYaw), -sin(ObsYaw)), so ObsYaw = -FallYaw.
                AngleRad fallYaw = feature.YawRadians;
                Meter halfLen = logLen * HalfFrac;
                Meter midX = feature.XMeters + halfLen * fallYaw.Cos();
                Meter midZ = feature.ZMeters + halfLen * fallYaw.Sin();
                bounds = new FeatureObstacleBounds(
                    CenterXMeters: midX,
                    CenterZMeters: midZ,
                    ObsYawRadians: -fallYaw,
                    HalfLengthMeters: halfLen,
                    HalfWidthMeters: logDiam * HalfFrac,
                    ExposedHeightMeters: logDiam,
                    PorosityFrac: Fraction.Zero,
                    AlbedoFrac: Fraction.Of(0.18),
                    WeaknessCheckRadiusMeters: halfLen + Meter.Create(1.6),
                    IsRockOrLog: true);
                return true;
            }
            case FeatureKind.BrushPatch:
            {
                Meter brushDiam = Meter.Meters((Fraction.Of(1.6) + Fraction.Of(0.9) * scale).LimitTo(Fraction.Of(1.4), Fraction.Of(3.6)));
                Meter brushH = (Meter.Max(Meter.Create(0.25), exposedH) * Fraction.Of(0.75))
                    .LimitTo(Meter.Create(0.55), Meter.Create(1.45));
                bounds = new FeatureObstacleBounds(
                    CenterXMeters: feature.XMeters,
                    CenterZMeters: feature.ZMeters,
                    ObsYawRadians: AngleRad.Zero,
                    HalfLengthMeters: brushDiam * HalfFrac,
                    HalfWidthMeters: brushDiam * HalfFrac,
                    ExposedHeightMeters: brushH,
                    PorosityFrac: Fraction.Of(0.45),
                    AlbedoFrac: Fraction.Of(0.17),
                    WeaknessCheckRadiusMeters: Meter.Create(3.2),
                    IsRockOrLog: false);
                return true;
            }
            default:
                bounds = default;
                return false;
        }
    }

    /// <summary>Derives canonical centered obstacle bounds for an ecohydrology fallen log.</summary>
    public static FeatureObstacleBounds GetEcoFallenLogObstacleBounds(in EcoFallenLog log)
    {
        Meter logDiam = (log.RadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(0.30), Meter.Create(0.75));
        Meter logLen = Meter.Max(Meter.Create(2.0), log.LengthMeters);
        Meter halfLen = logLen * HalfFrac;
        Meter midX = log.XMeters + halfLen * log.FallYawRadians.Cos();
        Meter midZ = log.ZMeters + halfLen * log.FallYawRadians.Sin();
        return new FeatureObstacleBounds(
            CenterXMeters: midX,
            CenterZMeters: midZ,
            ObsYawRadians: -log.FallYawRadians,
            HalfLengthMeters: halfLen,
            HalfWidthMeters: logDiam * HalfFrac,
            ExposedHeightMeters: logDiam,
            PorosityFrac: Fraction.Zero,
            AlbedoFrac: Fraction.Of(0.18),
            WeaknessCheckRadiusMeters: halfLen + Meter.Create(1.6),
            IsRockOrLog: true);
    }

    /// <summary>Derives canonical centered obstacle bounds for an ecohydrology shrub patch.</summary>
    public static FeatureObstacleBounds GetEcoShrubObstacleBounds(in EcoShrubPatch shrub)
    {
        Meter diam = (shrub.CrownRadiusMeters * Fraction.Of(2.0)).LimitTo(Meter.Create(1.4), Meter.Create(3.6));
        Meter obsH = (shrub.HeightMeters * Fraction.Of(0.75)).LimitTo(Meter.Create(0.55), Meter.Create(1.45));
        return new FeatureObstacleBounds(
            CenterXMeters: shrub.XMeters,
            CenterZMeters: shrub.ZMeters,
            ObsYawRadians: AngleRad.Zero,
            HalfLengthMeters: diam * HalfFrac,
            HalfWidthMeters: diam * HalfFrac,
            ExposedHeightMeters: obsH,
            PorosityFrac: Fraction.Of(0.45),
            AlbedoFrac: Fraction.Of(0.17),
            WeaknessCheckRadiusMeters: Meter.Create(3.2),
            IsRockOrLog: false);
    }

    private static Fraction EvaluateSolidObstacleMultiplier(
        Meter along,
        Meter cross,
        Meter absCross,
        Meter wEff,
        Meter dEff,
        Meter hClamped,
        Fraction hNorm,
        Fraction lowHeightScale,
        Fraction exposure)
    {
        Meter scourMin = -hClamped * Fraction.Of(1.10) - dEff * HalfFrac;
        Meter scourMax = dEff * Fraction.Of(0.35);
        Meter scourHalfW = wEff * HalfFrac + hClamped * Fraction.Of(0.55);
        Meter scourPeakAlong = -dEff * HalfFrac - hClamped * Fraction.Of(0.22);
        Fraction maxScourAmp = (Fraction.Of(0.45) + Fraction.Of(0.20) * hNorm) * exposure * lowHeightScale;
        Fraction scourDrop = EvaluateObstacleScourDrop(
            along, absCross, scourMin, scourMax, scourPeakAlong,
            wEff * Fraction.Of(0.30), scourHalfW, maxScourAmp);

        Meter leeStart = dEff * Fraction.Of(0.25);
        Meter leeEnd = Meter.Min(MaxObstacleWakeReachMeters, dEff * HalfFrac + hClamped * Fraction.Of(6.0));
        Meter minPeak = Meter.Min((leeStart + leeEnd) * HalfFrac, leeStart + hClamped * Fraction.Of(0.15));
        Meter maxPeak = Meter.Max(minPeak, leeEnd - hClamped * Fraction.Of(0.25));
        Meter leePeakAlong = (dEff * Fraction.Of(0.35) + hClamped * Fraction.Of(1.25)).LimitTo(minPeak, maxPeak);
        Fraction maxLeeGain = (Fraction.Of(0.35) + Fraction.Of(0.50) * hNorm) * exposure * lowHeightScale;
        Fraction leeGain = EvaluateObstacleLeeDriftGain(
            along, cross, wEff, hClamped, leeStart, leeEnd, leePeakAlong,
            Fraction.Of(1.35), Fraction.Of(0.45), Fraction.Of(0.25), maxLeeGain);

        return (Fraction.One - scourDrop + leeGain).LimitTo(Fraction.Of(0.25), Fraction.Of(2.0));
    }

    private static Fraction EvaluatePorousObstacleMultiplier(
        Meter along,
        Meter cross,
        Meter absCross,
        Meter wEff,
        Meter dEff,
        Meter hClamped,
        Fraction hNorm,
        Fraction lowHeightScale,
        Fraction exposure,
        Fraction porosity)
    {
        Fraction porosityEff = porosity <= Fraction.Of(0.65)
            ? Fraction.One
            : (Fraction.One - (porosity - Fraction.Of(0.65)) / Fraction.Of(0.35)).Limit01();
        if (porosityEff <= Fraction.Of(1e-4))
            return Fraction.One;

        Meter scourMin = -dEff * HalfFrac - hClamped * Fraction.Of(0.60);
        Meter scourHalfW = wEff * HalfFrac + hClamped * Fraction.Of(0.30);
        Meter scourPeak = -dEff * HalfFrac - hClamped * Fraction.Of(0.15);
        Fraction maxScourAmp = Fraction.Of(0.06) * exposure * porosityEff * lowHeightScale;
        Fraction scourDrop = EvaluateObstacleScourDrop(
            along, absCross, scourMin, Meter.Zero, scourPeak,
            wEff * Fraction.Of(0.25), scourHalfW, maxScourAmp);

        Meter driftStart = -dEff * Fraction.Of(0.35);
        Meter driftEnd = Meter.Min(
            MaxObstacleWakeReachMeters,
            Meter.Max(hClamped * Fraction.Of(4.5), dEff * Fraction.Of(0.35) + hClamped * Fraction.Of(4.0)));
        Meter driftPeak = (dEff * Fraction.Of(0.20) + hClamped).LimitTo(
            driftStart + hClamped * Fraction.Of(0.15),
            driftEnd - hClamped * Fraction.Of(0.25));
        Fraction maxGain = (Fraction.Of(0.25) + Fraction.Of(0.30) * hNorm) * exposure * porosityEff * lowHeightScale;
        Fraction driftGain = EvaluateObstacleLeeDriftGain(
            along, cross, wEff, hClamped, driftStart, driftEnd, driftPeak,
            Fraction.Of(1.25), Fraction.Of(0.38), Fraction.Of(0.20), maxGain);

        return (Fraction.One - scourDrop + driftGain).LimitTo(Fraction.Of(0.85), Fraction.Of(1.75));
    }

    private static Fraction EvaluateObstacleScourDrop(
        Meter along,
        Meter absCross,
        Meter scourMin,
        Meter scourMax,
        Meter scourPeakAlong,
        Meter latInnerW,
        Meter scourHalfW,
        Fraction maxScourAmp)
    {
        if (along <= scourMin || along >= scourMax || absCross >= scourHalfW)
            return Fraction.Zero;

        Fraction axialScour = along <= scourPeakAlong
            ? ModelMath.SmoothStep(scourMin, scourPeakAlong, along)
            : Fraction.One - ModelMath.SmoothStep(scourPeakAlong, scourMax, along);
        Fraction latScour = Fraction.One - ModelMath.SmoothStep(latInnerW, scourHalfW, absCross);
        return maxScourAmp * axialScour * latScour;
    }

    private static Fraction EvaluateObstacleLeeDriftGain(
        Meter along,
        Meter cross,
        Meter wEff,
        Meter hClamped,
        Meter leeStart,
        Meter leeEnd,
        Meter leePeakAlong,
        Fraction decayExp,
        Fraction latGrowthWeight,
        Fraction latAlongSlope,
        Fraction maxLeeGain)
    {
        if (along <= leeStart || along >= leeEnd)
            return Fraction.Zero;

        Fraction axialLee;
        if (along <= leePeakAlong)
        {
            axialLee = ModelMath.SmoothStep(leeStart, leePeakAlong, along);
        }
        else
        {
            Fraction tDecay = (along - leePeakAlong) / (leeEnd - leePeakAlong);
            axialLee = (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, Fraction.One, tDecay)).Pow(decayExp);
        }

        Meter sigmaLat = Meter.Max(
            Meter.Create(0.15),
            wEff * HalfFrac
                + hClamped * latGrowthWeight * (Fraction.One + latAlongSlope * (Meter.Max(Meter.Zero, along) / Meter.Max(Meter.Create(0.25), hClamped))));
        Fraction latRatio = cross / sigmaLat;
        Fraction latLee = (-HalfFrac * latRatio * latRatio).Exp();
        return maxLeeGain * axialLee * latLee;
    }
}
