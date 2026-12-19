namespace MikeSurvival.Model;

public sealed partial class TerrainField
{
    private static readonly Fraction CompassNorthEastMinDeg = Fraction.Of(22.5);
    private static readonly Fraction CompassEastMinDeg = Fraction.Of(67.5);
    private static readonly Fraction CompassSouthEastMinDeg = Fraction.Of(112.5);
    private static readonly Fraction CompassSouthMinDeg = Fraction.Of(157.5);
    private static readonly Fraction CompassSouthWestMinDeg = Fraction.Of(202.5);
    private static readonly Fraction CompassWestMinDeg = Fraction.Of(247.5);
    private static readonly Fraction CompassNorthWestMinDeg = Fraction.Of(292.5);
    private static readonly Fraction CompassNorthWrapMinDeg = Fraction.Of(337.5);
    private static readonly Fraction QuinticFadeC5 = Fraction.Of(6.0);
    private static readonly Fraction QuinticFadeC4 = Fraction.Of(15.0);
    private static readonly Fraction QuinticFadeC3 = Fraction.Of(10.0);
    private static readonly Meter WentworthGravelMinMeters = Meter.Create(0.002);
    private static readonly Meter MudFineGrainRegolithMinMeters = Meter.Create(0.15); // [D] unconsolidated fine-floor sediment cover
    private static readonly Meter MudWetlandRegolithMinMeters = Meter.Create(0.35);   // [D] deep fine-matrix saturated wetland/floodplain soil
    private static readonly SpeedMps MudMaxCurrentSpeedMps = SpeedMps.Mps(0.15);      // Hjulstrom/Shields fine-silt settling limit [D]
    private static readonly Meter MudMaxBedCarveMeters = Meter.Create(0.10);          // [D] unincised floodplain/wetland margin (excludes scoured channels)
    private static readonly Fraction MudMaxSlopeFrac = Fraction.Of(0.12);             // [D] gentle valley/wetland gradient (<= 12%)

    /// <summary>
    /// True when (X, Z) lies on the backcountry trail corridor derived from raw Stage A geology
    /// (never triggers Stage B solves or reflects live bed edits), even where wet banks override SurfaceAt to gravel.
    /// </summary>
    public bool IsTrailAt(Meter xMeters, Meter zMeters)
    {
        Meter rawElevationMeters = RawElevationAt(xMeters, zMeters);
        Meter effectiveAslMeters = Geology.SampleEffectiveAslMeters(rawElevationMeters);
        if (effectiveAslMeters >= TrailMaxAslMeters)
            return false;

        Fraction trailWave = SampleTrailCorridorWave(xMeters, zMeters);
        if (trailWave >= TrailCorridorHalfBand)
            return false;

        (Fraction dhdx, Fraction dhdz) = SampleRawGradient(xMeters, zMeters, GradientCoarseStepMeters);
        Fraction slopePct = (dhdx * dhdx + dhdz * dhdz).Sqrt() * PercentScale;
        if (slopePct >= TrailMaxSlopePct)
            return false;

        (Fraction localDhDx, Fraction localDhDz) = SampleRawGradient(xMeters, zMeters, GradeSampleStepMeters);
        Fraction local1mSlopePct = (localDhDx * localDhDx + localDhDz * localDhDz).Sqrt() * PercentScale;
        if (local1mSlopePct >= TrailMaxLocalSlopePct)
            return false;

        (Fraction fineDhDx, Fraction fineDhDz) = SampleRawGradient(xMeters, zMeters, GradientFineStepMeters);
        Fraction fineSlopePct = (fineDhDx * fineDhDx + fineDhDz * fineDhDz).Sqrt() * PercentScale;
        return fineSlopePct < TrailMaxLocalSlopePct;
    }

    /// <summary>
    /// Deterministic geological road and backcountry trail corridor check using raw Stage A and
    /// static Stage B terrain only (never queries live hydrology or bed edits), preserving
    /// strict observer independence for obstacle exclusion.
    /// </summary>
    internal bool IsRoadOrTrailCorridorAt(Meter xMeters, Meter zMeters)
    {
        if (IsTrailAt(xMeters, zMeters))
            return true;

        Meter staticHeightMeters = StageBCoverage.SampleElevationLocalMeters(xMeters, zMeters);
        Meter effectiveAslMeters = Geology.SampleEffectiveAslMeters(staticHeightMeters);
        if (effectiveAslMeters >= TrailMaxAslMeters)
            return false;

        if (SampleTrailCorridorWave(xMeters, zMeters) >= TrailCorridorHalfBand)
            return false;

        (Fraction dhdx4, Fraction dhdz4) = SampleStageBStaticGradient(xMeters, zMeters, GradientCoarseStepMeters);
        if ((dhdx4 * dhdx4 + dhdz4 * dhdz4).Sqrt() * PercentScale >= TrailMaxSlopePct)
            return false;

        (Fraction dhdx1, Fraction dhdz1) = SampleStageBStaticGradient(xMeters, zMeters, GradeSampleStepMeters);
        if ((dhdx1 * dhdx1 + dhdz1 * dhdz1).Sqrt() * PercentScale >= TrailMaxLocalSlopePct)
            return false;

        (Fraction dhdxFine, Fraction dhdzFine) = SampleStageBStaticGradient(xMeters, zMeters, GradientFineStepMeters);
        return (dhdxFine * dhdxFine + dhdzFine * dhdzFine).Sqrt() * PercentScale < TrailMaxLocalSlopePct;
    }

    /// <summary>Ground surface name at (X, Z), keyed to the body's terrain table:
    /// grass, dirt, rock, snow, gravel, road, sand, or mud.</summary>
    public string SurfaceAt(Meter xMeters, Meter zMeters)
    {
        SampleEffectiveSiteState(xMeters, zMeters, out Meter heightMeters, out WaterSample water);
        return ClassifyAtSampled(xMeters, zMeters, heightMeters, in water, needOneMeterSlope: false, out _);
    }

    /// <summary>Single-pass site evaluation returning carved elevation, water sample,
    /// surface classification, and 1 m ground steepness without re-evaluating raw height
    /// or hydrology redundantly.</summary>
    internal void SampleSite(
        Meter xMeters,
        Meter zMeters,
        out Meter elevationMeters,
        out GradePct steepnessPct,
        out WaterSample water,
        out string surface)
    {
        SampleEffectiveSiteState(xMeters, zMeters, out elevationMeters, out water);
        surface = ClassifyAtSampled(xMeters, zMeters, elevationMeters, in water, needOneMeterSlope: true, out Fraction oneMeterSlopePct);
        if (oneMeterSlopePct < Fraction.Zero)
        {
            (Fraction dhdx, Fraction dhdz) = SampleGradient(xMeters, zMeters, GradeSampleStepMeters);
            oneMeterSlopePct = (dhdx * dhdx + dhdz * dhdz).Sqrt() * PercentScale;
        }
        steepnessPct = GradePct.Percent(oneMeterSlopePct.LimitTo(Fraction.Zero, MaxReportedGradePct));
    }

    private void SampleEffectiveSiteState(
        Meter xMeters,
        Meter zMeters,
        out Meter heightMeters,
        out WaterSample water)
    {
        SampleWatershedCell(xMeters, zMeters, out heightMeters, out WaterSample staticWater);
        water = DynamicWater.ResolveNaturalPointWater(xMeters, zMeters, heightMeters, in staticWater);
    }

    private string ClassifyAtSampled(
        Meter xMeters,
        Meter zMeters,
        Meter heightMeters,
        in WaterSample water,
        bool needOneMeterSlope,
        out Fraction oneMeterSlopePct)
    {
        oneMeterSlopePct = Fraction.Of(-1.0);
        if (water.IsSubmerged || water.WetnessFrac >= SaturatedBankWetnessFrac)
            return ClassifySaturatedGround(xMeters, zMeters, in water);

        (Fraction dhdx, Fraction dhdz) = SampleGradient(xMeters, zMeters, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * PercentScale;
        Fraction northFacing = slope > MinSlopeForAspect ? dhdz / slope : Fraction.Zero;
        Meter effectiveAslMeters = Geology.SampleEffectiveAslMeters(heightMeters);

        bool onTrailCandidate = IsTrailBandCandidate(xMeters, zMeters, effectiveAslMeters, slopePct);
        bool needFineSlope = onTrailCandidate
            || (slopePct < SnowMaxSlopePct && effectiveAslMeters >= MinPossibleSnowLineAslMeters)
            || slopePct >= FracturedFaceCoarseSlopePct;

        Fraction localSlopePct = slopePct;
        if (needFineSlope)
        {
            (Fraction localDhDx, Fraction localDhDz) = SampleGradient(xMeters, zMeters, GradientFineStepMeters);
            localSlopePct = (localDhDx * localDhDx + localDhDz * localDhDz).Sqrt() * PercentScale;
        }
        if (needOneMeterSlope || onTrailCandidate)
        {
            (Fraction step1DhDx, Fraction step1DhDz) = SampleGradient(xMeters, zMeters, GradeSampleStepMeters);
            oneMeterSlopePct = (step1DhDx * step1DhDx + step1DhDz * step1DhDz).Sqrt() * PercentScale;
        }
        Fraction effective1mSlopePct = oneMeterSlopePct >= Fraction.Zero ? oneMeterSlopePct : slopePct;
        return ClassifySurface(
            xMeters, zMeters, effectiveAslMeters,
            slopePct, localSlopePct, effective1mSlopePct, northFacing,
            allowRoad: true, precomputedTrailCandidate: onTrailCandidate);
    }

    /// <summary>Signed ground grade facing a horizontal travel vector (dirX, dirZ):
    /// positive climbing, negative descending.</summary>
    public GradePct GradeAlong(Meter xMeters, Meter zMeters, Fraction dirX, Fraction dirZ)
    {
        Fraction length = (dirX * dirX + dirZ * dirZ).Sqrt();
        if (length < TinyVectorLength)
            return GradePct.Pct(0.0);

        Meter stepX = GradeSampleStepMeters * (dirX / length);
        Meter stepZ = GradeSampleStepMeters * (dirZ / length);
        Meter aheadMeters = SampleHeight(xMeters + stepX, zMeters + stepZ);
        Meter behindMeters = SampleHeight(xMeters - stepX, zMeters - stepZ);
        Fraction gradePct = ((aheadMeters - behindMeters) / (GradeSampleStepMeters * TwoFrac) * PercentScale)
            .LimitTo(-MaxReportedGradePct, MaxReportedGradePct);
        return GradePct.Percent(gradePct);
    }

    /// <summary>Steepest local slope magnitude at (X, Z), always non-negative.</summary>
    public GradePct SteepnessPctAt(Meter xMeters, Meter zMeters)
    {
        (Fraction dhdx, Fraction dhdz) = SampleGradient(xMeters, zMeters, GradeSampleStepMeters);
        Fraction slopePct = ((dhdx * dhdx + dhdz * dhdz).Sqrt() * PercentScale)
            .LimitTo(Fraction.Zero, MaxReportedGradePct);
        return GradePct.Percent(slopePct);
    }

    /// <summary>Local terrain partial derivatives (dY/dX, dY/dZ) for normals and posture.</summary>
    public (Fraction DhDx, Fraction DhDz) GradientAt(Meter xMeters, Meter zMeters)
        => SampleGradient(xMeters, zMeters, GradeSampleStepMeters);

    /// <summary>Plain-English compass aspect of the slope at (X, Z) ("north-facing", "level", etc.).</summary>
    public string AspectAt(Meter xMeters, Meter zMeters)
    {
        (Fraction dhdx, Fraction dhdz) = SampleGradient(xMeters, zMeters, GradeSampleStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        if (slope < MinSlopeForCompassAspect)
            return "level";

        // Downhill direction is (-dhdx, -dhdz); -Z is North (0 deg), +X is East (+90 deg).
        Fraction degrees = AngleRad.Atan2(-dhdx, dhdz).Wrap0To2Pi().Degrees();
        if (degrees < CompassNorthEastMinDeg || degrees >= CompassNorthWrapMinDeg) return "north-facing";
        if (degrees < CompassEastMinDeg) return "northeast-facing";
        if (degrees < CompassSouthEastMinDeg) return "east-facing";
        if (degrees < CompassSouthMinDeg) return "southeast-facing";
        if (degrees < CompassSouthWestMinDeg) return "south-facing";
        if (degrees < CompassWestMinDeg) return "southwest-facing";
        if (degrees < CompassNorthWestMinDeg) return "west-facing";
        return "northwest-facing";
    }

    private (Fraction DhDx, Fraction DhDz) SampleGradient(Meter xMeters, Meter zMeters, Meter stepMeters)
    {
        Meter hx1 = SampleHeight(xMeters + stepMeters, zMeters);
        Meter hx0 = SampleHeight(xMeters - stepMeters, zMeters);
        Meter hz1 = SampleHeight(xMeters, zMeters + stepMeters);
        Meter hz0 = SampleHeight(xMeters, zMeters - stepMeters);
        Meter twoStep = stepMeters * TwoFrac;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private (Fraction DhDx, Fraction DhDz) SampleRawGradient(Meter xMeters, Meter zMeters, Meter stepMeters)
    {
        Meter hx1 = SampleRawHeight(xMeters + stepMeters, zMeters);
        Meter hx0 = SampleRawHeight(xMeters - stepMeters, zMeters);
        Meter hz1 = SampleRawHeight(xMeters, zMeters + stepMeters);
        Meter hz0 = SampleRawHeight(xMeters, zMeters - stepMeters);
        Meter twoStep = stepMeters * TwoFrac;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private (Fraction DhDx, Fraction DhDz) SampleStageBStaticGradient(Meter xMeters, Meter zMeters, Meter stepMeters)
    {
        Meter hx1 = StageBCoverage.SampleElevationLocalMeters(xMeters + stepMeters, zMeters);
        Meter hx0 = StageBCoverage.SampleElevationLocalMeters(xMeters - stepMeters, zMeters);
        Meter hz1 = StageBCoverage.SampleElevationLocalMeters(xMeters, zMeters + stepMeters);
        Meter hz0 = StageBCoverage.SampleElevationLocalMeters(xMeters, zMeters - stepMeters);
        Meter twoStep = stepMeters * TwoFrac;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private Meter SampleStaticHeight(Meter xMeters, Meter zMeters)
        => StageBCoverage.SampleElevationLocalMeters(xMeters, zMeters) + NaturalBedChange(xMeters, zMeters);

    private Meter SampleHeight(Meter xMeters, Meter zMeters)
    {
        Meter heightMeters = SampleStaticHeight(xMeters, zMeters);
        if (DynamicWater.HasBedEdits)
            heightMeters = ClampLocalElevation(heightMeters + DynamicWater.SampleBedDeltaMeters(xMeters, zMeters));
        return heightMeters;
    }

    private Meter SampleRawHeight(Meter xMeters, Meter zMeters)
        => ClampLocalElevation(VoronoiTerrain.SampleLocalElevationMeters(xMeters, zMeters));

    private string ClassifySurface(
        Meter xMeters,
        Meter zMeters,
        Meter effectiveAslMeters,
        Fraction slopePct,
        Fraction localSlopePct,
        Fraction oneMeterSlopePct,
        Fraction northFacing,
        bool allowRoad,
        bool? precomputedTrailCandidate)
    {
        // Winding valley-contour backcountry trail (narrow packed granite-grit footpath, never cutting across steep banks or stream beds).
        // Callers passing allowRoad: true have already ruled out submerged or saturated banks.
        if (allowRoad)
        {
            bool onTrailCandidate = precomputedTrailCandidate
                ?? IsTrailBandCandidate(xMeters, zMeters, effectiveAslMeters, slopePct);
            if (onTrailCandidate
                && localSlopePct < TrailMaxLocalSlopePct
                && oneMeterSlopePct < TrailMaxLocalSlopePct)
                return "road";
        }

        // Aspect-aware alpine snowline: shaded north-facing slopes hold snow lower than sunny south faces,
        // restricted to high alpine bowls and concave gullies so steep granite spires remain exposed rock.
        if (IsSnowLineSurface(xMeters, zMeters, effectiveAslMeters, northFacing, slopePct, localSlopePct))
            return "snow";

        // Bedrock is exposed only where hillslope soil retention fails (regolith fade >= 0.85, ~tan 38 deg) or on
        // fractured faces steep at both the 4 m and 1.5 m scale. Elevation never forces rock.
        if (IsBedrockExposed(slopePct, localSlopePct))
            return "rock";

        // Talus / scree: frost-shattered debris at the angle of repose, present only above timberline.
        if (slopePct >= ComputeTalusOnsetSlopePct(effectiveAslMeters))
            return "gravel";

        // Vegetated ground: forest-floor / meadow / tundra turf with patchy bare soil. Bare patches grow with slope
        // (raveling, litter-free mineral soil) and with fellfield wind exposure above timberline.
        Fraction moisture = Fbm2(
            xMeters.Meters() * MoistureNoiseFreqPerMeter,
            zMeters.Meters() * MoistureNoiseFreqPerMeter,
            _seedMoisture);
        Fraction steepBare = ModelMath.SmoothStep(DirtPatchSteepLowSlopePct, DirtPatchSteepHighSlopePct, slopePct);
        Fraction fellfield = ModelMath.SmoothStep(
            TimberlineAslMeters, TimberlineAslMeters + FellfieldBlendAboveTimberlineMeters, effectiveAslMeters);
        Fraction dirtThreshold = DirtPatchBaseMoisture + DirtPatchSteepBonus * steepBare + DirtPatchFellfieldBonus * fellfield;
        if (moisture < dirtThreshold)
            return "dirt";

        return "grass";
    }

    private Fraction SampleTrailCorridorWave(Meter xMeters, Meter zMeters)
        => (Fbm2(
                xMeters.Meters() * TrailNoiseFreqPerMeter + TrailNoiseOffsetX,
                zMeters.Meters() * TrailNoiseFreqPerMeter - TrailNoiseOffsetZ,
                _seedTrail) - HalfFrac).Abs();

    private bool IsTrailBandCandidate(Meter xMeters, Meter zMeters, Meter effectiveAslMeters, Fraction slopePct)
        => effectiveAslMeters < TrailMaxAslMeters
            && slopePct < TrailMaxSlopePct
            && SampleTrailCorridorWave(xMeters, zMeters) < TrailCorridorHalfBand;

    private bool IsSnowLineSurface(
        Meter xMeters,
        Meter zMeters,
        Meter effectiveAslMeters,
        Fraction northFacing,
        Fraction slopePct,
        Fraction localSlopePct)
    {
        if (slopePct >= SnowMaxSlopePct || localSlopePct >= SnowMaxLocalSlopePct)
            return false;
        Fraction noiseSigned = ValueNoise(
            xMeters.Meters() * SnowLineNoiseFreqPerMeter,
            zMeters.Meters() * SnowLineNoiseFreqPerMeter,
            _seedMoisture + 19) - HalfFrac;
        Meter snowLineAsl = SnowLineBaseAslMeters
            - SnowLineNorthDropAslMeters * northFacing
            + SnowLineNoiseAmpMeters * noiseSigned;
        return effectiveAslMeters >= snowLineAsl;
    }

    // Wentworth gravel threshold plus physical fine-sediment and quiescent wetland mud classification.
    // Stage B clamps bedload median grain diameter at MinD50Meters (1 mm) and tracks a single coarse
    // bedload moment, so fine-floor deposits (<= 1 mm) and quiescent, unincised, gentle-slope saturated
    // floodplain/wetland soils with deep regolith classify as "mud", while active washed channels stay
    // "rock", "gravel", or "sand".
    private string ClassifySaturatedGround(
        Meter xMeters,
        Meter zMeters,
        in WaterSample water,
        Fraction? precomputedCoarseSlopeFrac = null)
    {
        if (!StageBCoverage.TrySampleSolvedAt(xMeters, zMeters, includeGeology: true, out LocalFluvialSample sample))
            return "dirt";
        Meter dynamicBedDelta = DynamicWater.HasBedEdits
            ? DynamicWater.SampleBedDeltaMeters(xMeters, zMeters)
            : Meter.Zero;
        Meter remainingRegolithMeters = sample.RegolithDepthMeters + NaturalBedChange(xMeters, zMeters) + dynamicBedDelta;
        if (remainingRegolithMeters <= Meter.Zero)
            return "rock";

        if (sample.BaseGrainD50Meters <= StageBPhysicsConstants.MinD50Meters
            && remainingRegolithMeters >= MudFineGrainRegolithMinMeters)
            return "mud";

        if (water.CurrentSpeedMps <= MudMaxCurrentSpeedMps
            && water.BedCarveMeters <= MudMaxBedCarveMeters
            && remainingRegolithMeters >= MudWetlandRegolithMinMeters)
        {
            Fraction coarseSlopeFrac;
            if (precomputedCoarseSlopeFrac.HasValue)
            {
                coarseSlopeFrac = precomputedCoarseSlopeFrac.Value;
            }
            else
            {
                (Fraction dhdx, Fraction dhdz) = SampleGradient(xMeters, zMeters, GradientCoarseStepMeters);
                coarseSlopeFrac = (dhdx * dhdx + dhdz * dhdz).Sqrt();
            }

            if (coarseSlopeFrac <= MudMaxSlopeFrac)
                return "mud";
        }

        return sample.BaseGrainD50Meters >= WentworthGravelMinMeters ? "gravel" : "sand";
    }

    /// <summary>
    /// Hillslope soil-retention fade shared by regolith depth, ecohydrology site conditions, and surface
    /// classification: 0 on stable ground, 1 where soil cannot be retained (Roering et al. 1999; Carson &amp; Kirkby 1972).
    /// </summary>
    private static Fraction ComputeHillslopeRockFade(Fraction slopeFrac)
        => ModelMath.SmoothStep(HillslopeRetentionSlopeLowFrac, HillslopeRetentionSlopeHighFrac, slopeFrac);

    private static bool IsBedrockExposed(Fraction slopePct, Fraction localSlopePct)
        => ComputeHillslopeRockFade(slopePct / PercentScale) >= BedrockExposureFadeThreshold
           || (slopePct >= FracturedFaceCoarseSlopePct && localSlopePct >= FracturedFaceLocalSlopePct);

    /// <summary>Scree angle-of-repose onset slope (%): never below the rock threshold below timberline, easing to ~30 deg above it.</summary>
    private static Fraction ComputeTalusOnsetSlopePct(Meter effectiveAslMeters)
        => ModelMath.Lerp(
            SubTimberlineTalusOnsetSlopePct, AlpineTalusOnsetSlopePct,
            ModelMath.SmoothStep(
                TimberlineAslMeters - TalusBlendBelowTimberlineMeters,
                TimberlineAslMeters + TalusBlendAboveTimberlineMeters,
                effectiveAslMeters));

    private static Fraction Fbm2(Fraction x, Fraction z, int seed)
        => ValueNoise(x, z, seed) * FbmWeightPrimary
         + ValueNoise(x * FbmOctaveScale, z * FbmOctaveScale, seed + 37) * FbmWeightSecondary;

    private static Fraction ValueNoise(Fraction x, Fraction z, int seed)
    {
        int x0 = x.FloorToInt();
        int z0 = z.FloorToInt();
        Fraction fx = x - Fraction.Of(x0);
        Fraction fz = z - Fraction.Of(z0);
        Fraction u = Fade(fx);
        Fraction v = Fade(fz);

        Fraction v00 = ModelMath.Hash01(x0, z0, seed);
        Fraction v10 = ModelMath.Hash01(x0 + 1, z0, seed);
        Fraction v01 = ModelMath.Hash01(x0, z0 + 1, seed);
        Fraction v11 = ModelMath.Hash01(x0 + 1, z0 + 1, seed);

        Fraction a = v00 + (v10 - v00) * u;
        Fraction b = v01 + (v11 - v01) * u;
        return a + (b - a) * v;
    }

    private static Fraction Fade(Fraction t)
        => t * t * t * (t * (t * QuinticFadeC5 - QuinticFadeC4) + QuinticFadeC3);

    private static int MixSeed(int seed, int salt)
    {
        unchecked
        {
            int h = seed ^ (salt * 374761393);
            h = (h ^ (h >> 13)) * 1274126177;
            return h ^ (h >> 16);
        }
    }
}
