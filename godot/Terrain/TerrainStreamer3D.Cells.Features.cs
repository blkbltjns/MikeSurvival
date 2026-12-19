using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private const float SnagRingPitchM = 0.19680852f;
    private const float ConiferSaplingHeightM = 6.5f;

    private static float SnagCollarDepthM(float slope) => 0.30f + slope * 0.34f;

    private float SnagBoleRadiusAtBreastHeight(float heightM, float collarDepthM)
    {
        float nativeY = (1.37f + collarDepthM) * _assets.DeadSnag.NativeHeightM / (heightM + collarDepthM);
        return SnagRadiusAt(nativeY);
    }

    private static float SnagRadiusAt(float nativeY)
    {
        float index = Math.Clamp(nativeY / SnagRingPitchM, 0f, SnagBoleRadiiM.Length - 1f);
        int i = Math.Min((int)index, SnagBoleRadiiM.Length - 2);
        return Mathf.Lerp(SnagBoleRadiiM[i], SnagBoleRadiiM[i + 1], index - i);
    }

    private static float ColoradoBoleRadiusAtBreastHeight(float heightM, float collarDepthM)
    {
        // First measured ring at 0.511 m above the GLB origin, 0.457 m above
        // the model's lowest vertex to that origin. Ring pitch is 0.4802 m.
        float nativeY = (1.37f + collarDepthM) * ColoradoHeightM / (heightM + collarDepthM);
        float index = Math.Clamp((nativeY - 0.968f) / 0.4802f, 0f, ColoradoBoleRadiiM.Length - 1f);
        int i = Math.Min((int)index, ColoradoBoleRadiiM.Length - 2);
        return Mathf.Lerp(ColoradoBoleRadiiM[i], ColoradoBoleRadiiM[i + 1], index - i);
    }

    // A young tree can use the full mesh; keep the mature pine bark override off those stems too.
    private static WildernessAssets.MeshAsset ConiferBarkFor(
        WildernessAssets.MeshAsset stem, TreeSpecies species, float heightM, bool isSnag)
        => !isSnag && species == TreeSpecies.LodgepolePine && heightM < ConiferSaplingHeightM
            ? stem : stem.ForSpecies(species);

    private WildernessAssets.MeshAsset PickConiferTreeAsset(
        float elevAslM, float h, float dead, uint hash, PlantGuild? ecoGuild = null, bool useLod2Foliage = false)
    {
        if (dead >= 1.0f)
            return _assets.DeadSnag;
        if (h < ConiferSaplingHeightM && _assets.ConiferSapling != null && (hash & 1u) == 0u)
            return _assets.ConiferSapling;
        WildernessAssets.MeshAsset[] variants = (useLod2Foliage && _assets.ConiferTreeLod2Variants.Length == _assets.ConiferTreeVariants.Length)
            ? _assets.ConiferTreeLod2Variants
            : _assets.ConiferTreeVariants;
        if (variants.Length >= 3)
        {
            float specRoll = ((hash >> 2) & 0xFFu) / 255.0f;
            int variantIdx;
            // Variant 0 = pine, variant 1 = spruce/fir, variant 2 = shared crown form.
            if (ecoGuild == PlantGuild.SubalpineConifer)
                variantIdx = specRoll < 0.72f ? 1 : 2;
            else if (ecoGuild == PlantGuild.MontanePine)
                variantIdx = specRoll < 0.58f ? 0 : 2;
            else
                variantIdx = elevAslM < 3270.0f
                    ? (specRoll < 0.55f ? 1 : (specRoll < 0.92f ? 0 : 2))
                    : (specRoll < 0.50f ? 1 : (specRoll < 0.82f ? 0 : 2));
            return variants[variantIdx];
        }
        if (variants.Length >= 2)
        {
            float specRoll = ((hash >> 2) & 0xFFu) / 255.0f;
            if (ecoGuild == PlantGuild.SubalpineConifer)
                return variants[specRoll < 0.85f ? 1 : 0];
            if (ecoGuild == PlantGuild.MontanePine)
                return variants[specRoll < 0.85f ? 0 : 1];
            return variants[specRoll < 0.80f ? 0 : 1];
        }
        if (variants.Length == 1)
            return variants[0];
        return _assets.ConiferTree;
    }

    private WildernessAssets.MeshAsset PickDeciduousTreeAsset(uint hash, bool useLod2Foliage = false)
    {
        WildernessAssets.MeshAsset[] variants = (useLod2Foliage && _assets.DeciduousTreeLod2Variants.Length == _assets.DeciduousTreeVariants.Length)
            ? _assets.DeciduousTreeLod2Variants
            : _assets.DeciduousTreeVariants;
        if (variants.Length >= 2)
            return variants[AspenVariant(hash)];
        if (variants.Length == 1)
            return variants[0];
        return _assets.DeciduousTree ?? throw new InvalidOperationException("DeciduousTree not loaded.");
    }

    private WildernessAssets.MeshAsset ResolveRockOverhangAsset(uint hash, float heightM, out float targetH, out float scale)
    {
        WildernessAssets.MeshAsset faceAsset = (_assets.GraniteOutcropVariants != null && _assets.GraniteOutcropVariants.Length > 0 && (hash & 1u) == 0u)
            ? _assets.GraniteOutcropVariants[(int)((hash >> 1) % (uint)_assets.GraniteOutcropVariants.Length)]
            : _assets.Boulder01;
        targetH = MathF.Max(2.0f, heightM);
        scale = targetH / MathF.Max(0.05f, faceAsset.NativeHeightM);
        return faceAsset;
    }

    private float ComputeExactTreeTrunkOuterRadiusM(TerrainField terrain, CellCoord coord, WorldFeature f, float groundY)
    {
        float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
        float dead = (float)f.DeadnessFrac.ToDisplayDouble();
        uint hash = FeatureHash(coord, f);
        bool isConifer = f.Kind == FeatureKind.ConiferTree;
        if (f.IsSnag)
        {
            (Fraction dx, Fraction dz) = terrain.GradientAt(f.XMeters, f.ZMeters);
            float slope = MathF.Sqrt((float)(dx * dx + dz * dz).ToDisplayDouble());
            float stemScale = (float)f.RadiusMeters.Meters().ToDisplayDouble()
                / SnagBoleRadiusAtBreastHeight(h, SnagCollarDepthM(slope));
            return stemScale * _assets.DeadSnag.NativeTrunkBaseRadiusM;
        }
        WildernessAssets.MeshAsset asset = isConifer
            ? PickConiferTreeAsset(ToEffectiveAslM(terrain, groundY), h, dead, hash, f.EcoGuild)
            : PickDeciduousTreeAsset(hash);
        // Living fitted conifers calibrate trunk scale directly from f.RadiusMeters via ColoradoBoleRadiusAtBreastHeight.
        if (isConifer && !ReferenceEquals(asset, _assets.ConiferSapling) && f.RadiusMeters > Meter.Zero)
        {
            (Fraction dx, Fraction dz) = terrain.GradientAt(f.XMeters, f.ZMeters);
            float slope = MathF.Sqrt((float)(dx * dx + dz * dz).ToDisplayDouble());
            float collarDepth = WildernessAssets.ConiferCollarSinkM + slope * 0.28f;
            float stemScale = (float)f.RadiusMeters.Meters().ToDisplayDouble()
                / ColoradoBoleRadiusAtBreastHeight(h, collarDepth);
            return stemScale * asset.NativeTrunkBaseRadiusM;
        }
        float guildCrownSpread = isConifer
            ? (f.EcoGuild == PlantGuild.MontanePine ? 1.08f : 1.0f)
            : 1.0f;
        float radialJitter = isConifer
            ? (0.85f + (hash & 0xFFu) / 255.0f * 0.30f) * guildCrownSpread
            : 0.85f + ((hash >> 8) & 0xFFu) / 255.0f * 0.30f;
        float aboveGroundH = MathF.Max(0.2f, asset.NativeHeightM - asset.RootPlungeM);
        float scaleXZ = (h / aboveGroundH) * radialJitter;
        return scaleXZ * asset.NativeTrunkBaseRadiusM;
    }

    private float EstimateBorderTreeTrunkOuterRadiusM(in BorderTreeSample bt)
    {
        if (bt.IsSnag && bt.RadiusMeters > 0f)
        {
            float stemScale = bt.RadiusMeters / SnagBoleRadiusAtBreastHeight(bt.HeightM, SnagCollarDepthM(0.15f));
            return stemScale * _assets.DeadSnag.NativeTrunkBaseRadiusM;
        }
        if (bt.IsConifer && bt.RadiusMeters > 0f && bt.HeightM >= ConiferSaplingHeightM)
        {
            float maxBaseRatio = 0f;
            foreach (WildernessAssets.MeshAsset v in _assets.ConiferTreeVariants)
                if (v != null) maxBaseRatio = MathF.Max(maxBaseRatio, v.NativeTrunkBaseRadiusM);
            if (_assets.ConiferTree != null)
                maxBaseRatio = MathF.Max(maxBaseRatio, _assets.ConiferTree.NativeTrunkBaseRadiusM);
            float stemScale = bt.RadiusMeters / ColoradoBoleRadiusAtBreastHeight(bt.HeightM, WildernessAssets.ConiferCollarSinkM);
            return stemScale * maxBaseRatio;
        }

        float maxRatio = 0f;
        if (bt.IsConifer)
        {
            foreach (WildernessAssets.MeshAsset v in _assets.ConiferTreeVariants)
                if (v != null) maxRatio = MathF.Max(maxRatio, v.NativeTrunkBaseRadiusM / MathF.Max(0.2f, v.NativeHeightM - v.RootPlungeM));
            if (_assets.ConiferTree != null)
                maxRatio = MathF.Max(maxRatio, _assets.ConiferTree.NativeTrunkBaseRadiusM / MathF.Max(0.2f, _assets.ConiferTree.NativeHeightM - _assets.ConiferTree.RootPlungeM));
            if (bt.HeightM < ConiferSaplingHeightM && _assets.ConiferSapling != null)
                maxRatio = MathF.Max(maxRatio, _assets.ConiferSapling.NativeTrunkBaseRadiusM / MathF.Max(0.2f, _assets.ConiferSapling.NativeHeightM - _assets.ConiferSapling.RootPlungeM));
        }
        else
        {
            foreach (WildernessAssets.MeshAsset v in _assets.DeciduousTreeVariants)
                if (v != null) maxRatio = MathF.Max(maxRatio, v.NativeTrunkBaseRadiusM / MathF.Max(0.2f, v.NativeHeightM - v.RootPlungeM));
            if (_assets.DeciduousTree != null)
                maxRatio = MathF.Max(maxRatio, _assets.DeciduousTree.NativeTrunkBaseRadiusM / MathF.Max(0.2f, _assets.DeciduousTree.NativeHeightM - _assets.DeciduousTree.RootPlungeM));
        }
        return bt.HeightM * maxRatio * 1.15f;
    }

    private float EstimateFeatureRockRadiusM(WorldFeature f, float heightM)
    {
        uint hash = StableHash(f.Id);
        if (f.Kind == FeatureKind.Boulder)
            return (float)f.RadiusMeters.Meters().ToDisplayDouble();
        if (f.Kind == FeatureKind.RockOverhang)
        {
            WildernessAssets.MeshAsset faceAsset = ResolveRockOverhangAsset(hash, heightM, out float targetH, out float scale);
            float s = (float)f.ScaleFrac.ToDisplayDouble();
            float lean = (float)f.LeanFrac.ToDisplayDouble() * 0.55f;
            float totalTilt = Mathf.DegToRad(12f) + lean;
            float rx = scale * 1.08f * faceAsset.NativeMaxHorizRadiusM;
            float rz = scale * faceAsset.NativeMaxHorizRadiusM;
            float zShift = (-0.28f * targetH) * MathF.Sin(lean) + (-0.35f * s) * MathF.Cos(lean);
            float zExtent = rz * MathF.Abs(MathF.Cos(totalTilt)) + targetH * MathF.Abs(MathF.Sin(totalTilt)) + MathF.Abs(zShift);
            return MathF.Max(rx, zExtent);
        }
        return 0f;
    }

    private void AppendFeatureRockFootprints(
        WorldFeature[] featuresSnapshot,
        double minX,
        double minZ,
        List<(float X, float Z, float Radius)> rockFootprints,
        List<(float X, float Z, float Radius)>? treeFootprints = null,
        List<DeadfallCapsule2D>? deadfallCapsules = null)
    {
        foreach (WorldFeature f in featuresSnapshot)
        {
            if (f.Kind != FeatureKind.Boulder && f.Kind != FeatureKind.RockOverhang)
                continue;
            float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
            float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
            if (fx < -4.0f || fx > CellSpanF + 4.0f || fz < -4.0f || fz > CellSpanF + 4.0f)
                continue;
            float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
            if (f.Kind == FeatureKind.Boulder && fh < 0.20f)
                continue;
            float rockRadius = EstimateFeatureRockRadiusM(f, fh);
            if (!f.IsDepositedRock && IsOverlappingTreeFootprint(treeFootprints, fx, fz, rockRadius, 0.0f))
                continue;
            if (f.Kind == FeatureKind.Boulder && !f.IsDepositedRock
                && IsInsideDeadfallCapsule(deadfallCapsules, fx, fz, rockRadius + 0.15f))
            {
                continue;
            }
            rockFootprints.Add((fx, fz, rockRadius));
        }
    }

    private static bool IsOverlappingTreeFootprint(
        List<(float X, float Z, float Radius)>? treeFootprints,
        float lx, float lz, float rockRadiusM, float marginM = 0f)
    {
        if (treeFootprints == null || treeFootprints.Count == 0)
            return false;
        for (int i = 0; i < treeFootprints.Count; i++)
        {
            var tf = treeFootprints[i];
            float r = rockRadiusM + tf.Radius + marginM;
            float dx = lx - tf.X;
            float dz = lz - tf.Z;
            if (dx * dx + dz * dz < r * r)
                return true;
        }
        return false;
    }

    private readonly record struct DeadfallCapsule2D(float Ax, float Az, float Bx, float Bz, float RadiusM);

    private List<DeadfallCapsule2D> BuildDeadfallCapsules(
        WorldFeature[]? featuresSnapshot, double minX, double minZ, LogProfile? snagProfile)
    {
        var capsules = new List<DeadfallCapsule2D>(16);
        if (featuresSnapshot == null || featuresSnapshot.Length == 0)
            return capsules;

        // Collect permanent bedrock/deposited-rock footprints so logs culled at placement never create ghost capsules.
        var fixedRockFootprints = new List<(float X, float Z, float Radius)>(16);
        foreach (WorldFeature f in featuresSnapshot)
        {
            if (f.Kind != FeatureKind.RockOverhang && !(f.Kind == FeatureKind.Boulder && f.IsDepositedRock))
                continue;
            float rx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
            float rz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
            if (rx < -4.0f || rx > CellSpanF + 4.0f || rz < -4.0f || rz > CellSpanF + 4.0f)
                continue;
            float rh = (float)f.HeightMeters.Meters().ToDisplayDouble();
            if (f.Kind == FeatureKind.Boulder && rh < 0.20f)
                continue;
            fixedRockFootprints.Add((rx, rz, EstimateFeatureRockRadiusM(f, rh)));
        }

        foreach (WorldFeature f in featuresSnapshot)
        {
            if (f.Kind != FeatureKind.DeadfallLog)
                continue;
            float ax = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
            float az = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
            if (fixedRockFootprints.Count > 0 && IsInsideRockFootprint(fixedRockFootprints, ax, az, 1.0f, 0.35f, 0.25f))
                continue;
            float yaw = (float)f.YawRadians.Radians().ToDisplayDouble();
            float lenM = (float)f.LengthMeters.Meters().ToDisplayDouble();
            float radM = (float)f.RadiusMeters.Meters().ToDisplayDouble();
            float s = (float)f.ScaleFrac.ToDisplayDouble();
            float effectiveLen = lenM > 0f && radM > 0f && snagProfile != null
                ? snagProfile.Shape(lenM, radM, f.DecayByte).LengthM
                : (lenM > 0.5f ? Math.Clamp(lenM, 2.5f, 18.0f) : Math.Clamp(3.6f * s, 3.0f, 9.0f));
            float effectiveRad = radM > 0.05f ? Math.Clamp(radM, 0.12f, 0.90f) : 0.30f;
            float bx = ax + MathF.Cos(yaw) * effectiveLen;
            float bz = az + MathF.Sin(yaw) * effectiveLen;
            capsules.Add(new DeadfallCapsule2D(ax, az, bx, bz, effectiveRad));
        }
        return capsules;
    }

    private static bool IsInsideDeadfallCapsule(
        List<DeadfallCapsule2D>? capsules, float lx, float lz, float clearanceM)
    {
        if (capsules == null || capsules.Count == 0)
            return false;
        for (int i = 0; i < capsules.Count; i++)
        {
            DeadfallCapsule2D cap = capsules[i];
            if (SegmentDistance2D(lx, lz, cap.Ax, cap.Az, cap.Bx, cap.Bz) < cap.RadiusM + clearanceM)
                return true;
        }
        return false;
    }

    private static bool IsInsideRockFootprint(
        List<(float X, float Z, float Radius)>? rockFootprints,
        float lx, float lz,
        float radiusScale = 0.72f, float extraMarginM = 0.0f, float objectRadiusM = 0.0f)
    {
        if (rockFootprints == null)
            return false;
        for (int i = 0; i < rockFootprints.Count; i++)
        {
            var fp = rockFootprints[i];
            float r = fp.Radius * radiusScale + objectRadiusM + extraMarginM;
            if (r <= 0f) continue;
            float dx = lx - fp.X;
            float dz = lz - fp.Z;
            if (dx * dx + dz * dz < r * r)
                return true;
        }
        return false;
    }

    private static (double X, double Z) ComputeTrunkGroundExitXZ(
        WorldFeature tree, WildernessAssets.MeshAsset treeAsset, Basis treeBasis,
        float treeScaleXZ, float treeSinkY, bool stemCentered)
    {
        Vector3 baseOff = tree.IsSnag ? Vector3.Zero : treeBasis * new Vector3(
            stemCentered ? 0f : treeAsset.NativeTrunkBaseOffsetXZ.X * treeScaleXZ,
            -treeSinkY,
            stemCentered ? 0f : treeAsset.NativeTrunkBaseOffsetXZ.Y * treeScaleXZ);
        return (tree.XMeters.Meters().ToDisplayDouble() + baseOff.X,
                tree.ZMeters.Meters().ToDisplayDouble() + baseOff.Z);
    }

    private void PrepareCellFeatures(
        TerrainField terrain, CellCoord coord, int lodStepM,
        WorldFeature[]? featuresSnapshot, BorderTreeSample[]? borderTrees, PreparedCell prepared, double minX, double minZ)
    {
        var buckets = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>();
        var bucketColors = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>();
        var treeBuckets = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>();
        var treeColors = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>();
        var largeBoulderBuckets = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>();
        var largeBoulderColors = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>();
        var smallRockBuckets = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>();
        var smallRockColors = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>();
        var brushBuckets = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>();
        var nonShadowBuckets = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>();
        var stickBuckets = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>();
        var stickColors = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Color>>();
        var rootBuckets = new Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>>();
        var allRockFootprints = new List<(float X, float Z, float Radius)>(64);
        var treeFootprints = new List<(float X, float Z, float Radius)>(
            (featuresSnapshot?.Length ?? 0) + (borderTrees?.Length ?? 0));
        List<DeadfallCapsule2D> deadfallCapsules = BuildDeadfallCapsules(featuresSnapshot, minX, minZ, _snagProfile);

        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree))
                    continue;
                if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                    continue;
                float tx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float tz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                float th = (float)f.HeightMeters.Meters().ToDisplayDouble();
                if (f.Kind == FeatureKind.ConiferTree && !f.IsSnag && th < ConiferSaplingHeightM)
                {
                    float saplingClearanceM = Math.Clamp((float)f.RadiusMeters.Meters().ToDisplayDouble() + 0.45f, 0.45f, 0.85f);
                    if (IsInsideDeadfallCapsule(deadfallCapsules, tx, tz, saplingClearanceM))
                        continue;
                }
                float ty = SampleCellOrTerrainHeight(prepared.GridHeights, lodStepM, terrain, tx, tz, f.XMeters, f.ZMeters);
                treeFootprints.Add((tx, tz, ComputeExactTreeTrunkOuterRadiusM(terrain, coord, f, ty)));
            }
        }
        if (borderTrees != null)
        {
            for (int i = 0; i < borderTrees.Length; i++)
            {
                BorderTreeSample bt = borderTrees[i];
                treeFootprints.Add((bt.LocalX, bt.LocalZ, EstimateBorderTreeTrunkOuterRadiusM(in bt)));
            }
        }

        BatchSplitMode splitMode = lodStepM == 1 ? BatchSplitMode.SubCell2x2 : BatchSplitMode.WholeCell;
        bool distantLod = lodStepM >= 6;
        ShoreLookup? shoreLookup = ShoreLookup.From(prepared);
        float cellGrassCuring = terrain.HasEcohydrologyCell(coord.CellX, coord.CellZ)
            ? Math.Clamp((float)terrain.GetCellFeatures(coord.CellX, coord.CellZ, materializeIfCompacted: false).GrassCuringFrac.ToDisplayDouble(), 0.0f, 1.0f)
            : 0.25f;

        WaterSample[]? featureWaterSamples = prepared.GridWaterSamples;
        bool featureCellHasWater = prepared.CellHasAnyWater;
        if (lodStepM == 1)
        {
            PopulateNearCellGroundCover(
                terrain, coord, prepared.GridHeights, prepared.GridSurfaces,
                featuresSnapshot, borderTrees, minX, minZ,
                prepared.FeatureBuckets, out int grassCount, allRockFootprints,
                treeFootprints, deadfallCapsules, prepared.Custom1, shoreLookup,
                featureWaterSamples, featureCellHasWater,
                smallRockBuckets, smallRockColors, largeBoulderBuckets, largeBoulderColors);
            prepared.GrassTuftCount = grassCount;
        }
        else
        {
            prepared.GrassTuftCount = 0;
            if (featuresSnapshot != null)
                AppendFeatureRockFootprints(featuresSnapshot, minX, minZ, allRockFootprints, treeFootprints, deadfallCapsules);
        }

        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                if (lodStepM >= 2)
                {
                    bool allowLod2Log = lodStepM == 2
                        && f.Kind == FeatureKind.DeadfallLog
                        && f.LengthMeters.Meters().ToDisplayDouble() >= 5.5
                        && f.DecayByte < 135;
                    bool allowLod2Stump = lodStepM == 2 && f.Kind == FeatureKind.TreeStump;
                    if (!allowLod2Log && !allowLod2Stump
                        && f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree
                            or FeatureKind.Boulder or FeatureKind.RockOverhang))
                        continue;
                }

                float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
                // Keep saplings & subalpine krummholz visible at LOD6; only drop tiny < 2.2 m seedlings.
                if (distantLod && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree && h < 2.2f)
                    continue;
                if (distantLod && f.IsSnag && h < 10.5f) continue;
                if (lodStepM == 2 && f.IsSnag && h < 5.0f) continue;
                if (distantLod && f.Kind == FeatureKind.Boulder && h < 0.28f) continue;

                float lx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float lz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
                {
                    float featureRockRadius = EstimateFeatureRockRadiusM(f, h);
                    if (!f.IsDepositedRock && IsOverlappingTreeFootprint(treeFootprints, lx, lz, featureRockRadius, 0.0f))
                        continue;
                    if (f.Kind == FeatureKind.Boulder && !f.IsDepositedRock
                        && IsInsideDeadfallCapsule(deadfallCapsules, lx, lz, featureRockRadius + 0.15f))
                    {
                        continue;
                    }
                }
                if (!IsSiteClearForWoodyOrAspen(terrain, f.Kind, f.XMeters, f.ZMeters, f.EcoGuild))
                    continue;
                if (f.Kind is FeatureKind.TrailCairn or FeatureKind.AnimalSign or FeatureKind.RockOverhang
                    or FeatureKind.TreeStump or FeatureKind.FallenStick
                    && terrain.WaterAt(f.XMeters, f.ZMeters).IsSubmerged)
                    continue;

                float y = SampleCellOrTerrainHeight(prepared.GridHeights, lodStepM, terrain, lx, lz, f.XMeters, f.ZMeters);
                if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang or FeatureKind.BrushPatch
                    && shoreLookup != null && shoreLookup.TryHeight(lx, lz, out float anchorY))
                    y = anchorY;
                if (allRockFootprints.Count > 0
                    && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.DeadfallLog
                        or FeatureKind.BrushPatch or FeatureKind.TreeStump or FeatureKind.FallenStick)
                {
                    bool isTree = f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree;
                    float objR = isTree
                        ? ComputeExactTreeTrunkOuterRadiusM(terrain, coord, f, y)
                        : (f.Kind == FeatureKind.FallenStick ? 0.12f : 0.25f);
                    if (IsInsideRockFootprint(allRockFootprints, lx, lz, 1.0f, isTree ? 0.0f : 0.35f, objR))
                        continue;
                }
                if (f.Kind == FeatureKind.ConiferTree && !f.IsSnag && h < ConiferSaplingHeightM)
                {
                    float saplingClearanceM = Math.Clamp((float)f.RadiusMeters.Meters().ToDisplayDouble() + 0.45f, 0.45f, 0.85f);
                    if (IsInsideDeadfallCapsule(deadfallCapsules, lx, lz, saplingClearanceM))
                        continue;
                }
                if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree
                    or FeatureKind.TreeStump or FeatureKind.FallenStick
                    && shoreLookup != null && shoreLookup.TryHeight(lx, lz, out float rootY))
                    y = rootY;

                float s = (float)f.ScaleFrac.ToDisplayDouble();
                float dead = (float)f.DeadnessFrac.ToDisplayDouble();
                float yawRad = (float)f.YawRadians.Radians().ToDisplayDouble();
                uint hash = FeatureHash(coord, f);

                switch (f.Kind)
                {
                    case FeatureKind.DeciduousTree when f.IsSnag:
                    case FeatureKind.ConiferTree:
                    {
                        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                        float gx = (float)dhdx.ToDisplayDouble();
                        float gz = (float)dhdz.ToDisplayDouble();
                        float slope = MathF.Sqrt(gx * gx + gz * gz);
                        if (lodStepM > 1 && !f.IsSnag)
                            slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lx, lz));
                        float radialJitter = 0.85f + (hash & 0xFFu) / 255.0f * 0.30f;
                        bool isSnag = f.IsSnag;
                        float guildCrownSpread = f.EcoGuild == PlantGuild.MontanePine ? 1.08f : 1.0f;
                        float elevAsl = ToEffectiveAslM(terrain, y);
                        bool isKrummholz = h < KrummholzMaxHeightM && elevAsl >= 3350.0f;
                        float maxLeanRad = isSnag ? 0.22f : (isKrummholz ? KrummholzMaxLeanRad : (elevAsl >= 3350.0f ? 0.09f : 0.05f));
                        float leanRad = Math.Clamp((float)f.LeanFrac.ToDisplayDouble() * maxLeanRad, 0f, maxLeanRad);

                        WildernessAssets.MeshAsset treeAsset = PickConiferTreeAsset(elevAsl, h, isSnag ? 1.0f : dead, hash, f.EcoGuild, useLod2Foliage: lodStepM == 2);
                        bool fit = !ReferenceEquals(treeAsset, _assets.ConiferSapling);
                        float collarDepth = isSnag ? SnagCollarDepthM(slope) : WildernessAssets.ConiferCollarSinkM + slope * 0.28f;
                        float crownRadius = isSnag && f.CrownRadiusMeters > Meter.Zero
                            ? (float)f.CrownRadiusMeters.Meters().ToDisplayDouble() : h * 0.21f * s;
                        float crownScale = crownRadius / (isSnag ? treeAsset.NativeMaxHorizRadiusM : ColoradoCrownRadiusM);
                        float stemScale = fit
                            ? (float)f.RadiusMeters.Meters().ToDisplayDouble() / (isSnag
                                ? SnagBoleRadiusAtBreastHeight(h, collarDepth)
                                : ColoradoBoleRadiusAtBreastHeight(h, collarDepth))
                            : crownScale;
                        float packedRatio = fit && stemScale > 0f && crownScale > 0f
                            ? stemScale / (stemScale + crownScale) : 0.5f;

                        if (distantLod && !isSnag && _assets.NearConiferImpostorMesh != null)
                        {
                            float impSpan = fit ? ColoradoHeightM * crownScale : h * radialJitter * guildCrownSpread;
                            Basis impBasis = Basis.FromEuler(new Vector3(leanRad, yawRad, 0f))
                                * Basis.Identity.Scaled(new Vector3(impSpan, fit ? h + collarDepth : h, impSpan));
                            var impXform = new Transform3D(impBasis, new Vector3(lx, y - collarDepth, lz));
                            Color impColor = ComputeConiferImpostorTint(hash, cureFrac: cellGrassCuring);
                            int row = fit ? Math.Max(0, Array.IndexOf(_assets.ConiferTreeVariants, treeAsset)) : 3;
                            impColor.A = (row + packedRatio) * 0.25f;
                            AddCellBucket(treeBuckets, lx, lz, _assets.NearConiferImpostorMesh, null, impXform, BatchSplitMode.WholeCell,
                                colorBuckets: treeColors, instanceColor: impColor, hasInstanceColor: true);
                            break;
                        }

                        Basis treeBasis = Basis.FromEuler(new Vector3(leanRad, yawRad, 0f));
                        float aboveGroundH = MathF.Max(0.2f, treeAsset.NativeHeightM - treeAsset.RootPlungeM);
                        float scaleY = (fit ? h + collarDepth : h) / aboveGroundH;
                        float sinkY = -(treeAsset.RootPlungeM * scaleY) - (distantLod && !isSnag
                            ? (0.55f + slope * 0.75f) : collarDepth);
                        var treeXform = new Transform3D(treeBasis, new Vector3(lx, y, lz)
                            + (isSnag ? treeBasis.Y : Vector3.Up) * sinkY);
                        float scaleXZ = fit ? crownScale : scaleY * radialJitter * guildCrownSpread;
                        Color coniferTint = PackConiferTint(
                            isSnag, f.IsLightningScarred, f.Kind != FeatureKind.DeciduousTree && UsesAspenBark(f),
                            fit, packedRatio, lodStepM, out bool hasConiferTint);
                        if (fit)
                        {
                            // Undo horizontal AABB centering so asymmetric crowns stay anchored to their model site.
                            Vector3 rebase = treeAsset.Parts[0].LocalTransform.Origin;
                            treeXform.Origin -= treeBasis * new Vector3(rebase.X * scaleXZ, 0f, rebase.Z * scaleXZ);
                        }
                        var stemPose = treeXform * ScaledLocal(Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scaleY, scaleXZ));
                        bool needles = isSnag && lodStepM <= 2 && _pineRemnants.Add(
                            treeBuckets, treeColors, f, stemPose * treeAsset.Parts[0].LocalTransform, h, packedRatio);
                        WildernessAssets.MeshAsset renderedStem = ConiferBarkFor(needles ? _pineRemnants.Standing : treeAsset, f.Species, h, isSnag);
                        AddCellAssetToBuckets(treeBuckets, lx, lz, renderedStem, stemPose, splitMode,
                            colorBuckets: treeColors, instanceColor: coniferTint, hasInstanceColor: hasConiferTint);

                        if (lodStepM == 1)
                        {
                            AddTreeRootsIfMature(
                                rootBuckets, terrain, coord, prepared.GridHeights, f, treeAsset, treeBasis,
                                fit ? stemScale : scaleXZ, sinkY, treeAsset.RootBarkMaterial, y, h, hash,
                                lodStepM, gx, gz, slope,
                                allowNormalRoots: isSnag || slope > 0.14f || (hash % 10u) < 5u,
                                stemCentered: fit, lookup: shoreLookup);
                        }
                        break;
                    }
                    case FeatureKind.DeciduousTree:
                    {
                        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                        float gx = (float)dhdx.ToDisplayDouble();
                        float gz = (float)dhdz.ToDisplayDouble();
                        float slope = MathF.Sqrt(gx * gx + gz * gz);
                        if (lodStepM > 1)
                            slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lx, lz));
                        float radialJitter = 0.85f + ((hash >> 8) & 0xFFu) / 255.0f * 0.30f;

                        float maxLeanRad = ToEffectiveAslM(terrain, y) >= 3350.0f ? 0.09f : 0.05f;
                        float leanRad = Math.Clamp((float)f.LeanFrac.ToDisplayDouble() * maxLeanRad, 0f, maxLeanRad);
                        WildernessAssets.MeshAsset treeAsset = PickDeciduousTreeAsset(hash, useLod2Foliage: lodStepM == 2);
                        Basis treeBasis = Basis.FromEuler(new Vector3(leanRad, yawRad, 0f));
                        float aboveGroundH = MathF.Max(0.2f, treeAsset.NativeHeightM - treeAsset.RootPlungeM);
                        float scaleY = h / aboveGroundH;
                        float sinkY = -(treeAsset.RootPlungeM * scaleY) - (0.22f + slope * 0.28f);
                        var treeXform = new Transform3D(treeBasis, new Vector3(lx, y + sinkY, lz));
                        float scaleXZ = scaleY * radialJitter;
                        if (distantLod && _assets.NearDeciduousImpostorMesh != null)
                        {
                            Vector3 shift = treeAsset.Parts[0].LocalTransform.Origin;
                            Vector3 stem = treeXform * new Vector3(shift.X * scaleXZ, 0f, shift.Z * scaleXZ);
                            float span = treeAsset.NativeHeightM * scaleXZ;
                            Basis impBasis = treeBasis * Basis.Identity.Scaled(new Vector3(span, h, span));
                            AddCellBucket(treeBuckets, lx, lz, _assets.NearDeciduousImpostorMesh, null,
                                new Transform3D(impBasis, stem), BatchSplitMode.WholeCell,
                                colorBuckets: treeColors, instanceColor: AspenImpostorVariant(hash, f.IsLightningScarred), hasInstanceColor: true);
                            break;
                        }
                        bool hasAspenTint = f.IsLightningScarred;
                        Color aspenTint = hasAspenTint ? AspenLightningColor : Colors.White;
                        AddCellAssetToBuckets(treeBuckets, lx, lz, treeAsset.ForSpecies(f.Species),
                            treeXform * ScaledLocal(Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scaleY, scaleXZ)),
                            splitMode, colorBuckets: treeColors, instanceColor: aspenTint, hasInstanceColor: hasAspenTint);
                        if (lodStepM == 1)
                        {
                            AddTreeRootsIfMature(
                                rootBuckets, terrain, coord, prepared.GridHeights, f, treeAsset, treeBasis,
                                scaleXZ, sinkY, treeAsset.RootBarkMaterial, y, h, hash,
                                lodStepM, gx, gz, slope,
                                allowNormalRoots: slope > 0.14f || (hash % 10u) < 5u,
                                lookup: shoreLookup);
                        }
                        break;
                    }
                    case FeatureKind.DeadfallLog:
                    {
                        float lenM = (float)f.LengthMeters.Meters().ToDisplayDouble();
                        float radM = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                        if (!(lenM > 0f && radM > 0f)) break;
                        double wx = f.XMeters.Meters().ToDisplayDouble();
                        double wz = f.ZMeters.Meters().ToDisplayDouble();
                        float rx = MathF.Cos(yawRad), rz = MathF.Sin(yawRad);
                        EcoFallenLogSource cause = f.FallCause ?? EcoFallenLogSource.Windthrow;
                        bool isAspen = UsesAspenBark(f);
                        bool isCharred = f.IsCharred || cause == EcoFallenLogSource.LightningStrike;
                        byte decay = f.DecayByte;
                        float woodMoist = (float)f.WoodMoistureFrac.ToDisplayDouble();
                        LogProfile profile = _snagProfile;
                        LogProfile.LogShape shape = profile.Shape(lenM, radM, decay);
                        float effectiveLenM = shape.LengthM;
                        Transform3D placement = profile.Fit(prepared, terrain, minX, minZ, wx, wz, rx, rz, lenM, shape);
                        Vector3 dir = placement.Basis.Y.Normalized();
                        float renderedLogButtY = placement.Origin.Y;
                        Vector3 up = new Vector3(-rz, 0f, rx).Cross(dir);
                        float horizontal = MathF.Sqrt(dir.X * dir.X + dir.Z * dir.Z);

                        // Only portions whose vertical span intersects [bedY, waterSurface] interact with stream spray.
                        if (lodStepM == 1)
                        {
                            int count = (int)MathF.Ceiling(effectiveLenM / (float)DynamicWaterField.CellSizeMeters.Meters().ToDisplayDouble());
                            float step = effectiveLenM / count;
                            int start = -1;
                            double openSum = 0.0, radiusSum = 0.0;
                            for (int k = 0; k <= count; k++)
                            {
                                if (k < count)
                                {
                                    float d = (k + 0.5f) * step;
                                    float lower = profile.LowerEdge(d / effectiveLenM) * shape.VerticalScale;
                                    Meter xM = Meter.Create(wx + dir.X * d + up.X * lower);
                                    Meter zM = Meter.Create(wz + dir.Z * d + up.Z * lower);
                                    terrain.DynamicWater.TrySampleDynamic(xM, zM, out DynamicWaterSample sample);
                                    double depth = sample.WaterDepthMeters.Meters().ToDisplayDouble();
                                    double waterSurface = sample.WaterSurfaceMeters.Meters().ToDisplayDouble();
                                    double bedY = waterSurface - depth;
                                    float radius = SnagRadiusAt(profile.Asset.NativeHeightM * (d / effectiveLenM));
                                    double thickness = 2.0 * radius * shape.VerticalScale;
                                    double underside = renderedLogButtY + dir.Y * d + horizontal * lower;
                                    double overlapBottom = Math.Max(bedY, underside);
                                    double overlapTop = Math.Min(waterSurface, underside + thickness);
                                    double blockedHeight = overlapTop - overlapBottom;
                                    if (depth > 0.0 && blockedHeight > 0.0 && terrain.DynamicWater.SampleIceThicknessMeters(xM, zM) <= Meter.Zero)
                                    {
                                        if (start < 0) start = k;
                                        radiusSum += radius * shape.HorizontalScale;
                                        openSum += 1.0 - Math.Clamp(blockedHeight / depth, 0.0, 1.0);
                                        continue;
                                    }
                                }
                                if (start < 0) continue;
                                prepared.DynamicLogs.Add(new DynamicLogSpec(
                                    wx + dir.X * (start * step), wz + dir.Z * (start * step),
                                    wx + dir.X * (k * step), wz + dir.Z * (k * step),
                                    radiusSum / (k - start), openSum / (k - start)));
                                start = -1;
                                openSum = radiusSum = 0.0;
                            }
                        }

                        Color logState = FallenStemState(decay, woodMoist, isAspen, isCharred, cause);
                        AddCellAssetToBuckets(
                            buckets, lx, lz, profile.Asset.ForSpecies(f.Species), placement, splitMode,
                            colorBuckets: bucketColors, instanceColor: logState, hasInstanceColor: true);
                        if (lodStepM <= 2)
                            _pineRemnants.Add(buckets, bucketColors, f, placement * profile.Asset.Parts[0].LocalTransform, lenM, 0f);

                        if (cause == EcoFallenLogSource.Windthrow && decay < 115 && _assets.PineRoots != null)
                        {
                            float plateSpanM = Math.Clamp(radM * 5.8f, 1.25f, 2.35f);
                            float plateRadiusM = plateSpanM * 0.45f;
                            if (terrain.IsClearOfFluvialChannel(f.XMeters, f.ZMeters, Meter.Create(plateRadiusM))
                                && !IsOverlappingTreeFootprint(treeFootprints, lx, lz, plateRadiusM, 0.35f)
                                && !IsInsideRockFootprint(allRockFootprints, lx, lz, 1.0f, 0.25f, plateRadiusM))
                            {
                                float rootScale = plateSpanM / MathF.Max(0.25f, _assets.PineRoots.NativeSpanM);
                                Vector3 rootFace = -dir;
                                Vector3 rootRight = up.Cross(rootFace);
                                if (rootRight.LengthSquared() < 1e-6f)
                                    rootRight = Vector3.Right;
                                rootRight = rootRight.Normalized();
                                Vector3 rootUp = rootRight.Cross(rootFace).Normalized();
                                float spinA = (((hash >> 15) & 0xFFu) / 255.0f) * MathF.Tau;
                                Basis rootBasisA = new Basis(rootRight, rootFace, rootUp)
                                    * Basis.FromEuler(new Vector3(0f, spinA, 0f));

                                Color rootPlateTint = isCharred
                                    ? new Color(0.32f, 0.29f, 0.27f, 0.20f)
                                    : new Color(0.46f, 0.38f, 0.31f, 1.0f);
                                AddCellAssetToBuckets(
                                    buckets, lx, lz, _assets.PineRoots,
                                    new Transform3D(rootBasisA * Basis.Identity.Scaled(new Vector3(rootScale, rootScale * 1.75f, rootScale * 1.05f)),
                                        new Vector3(lx, renderedLogButtY, lz)),
                                    splitMode,
                                    colorBuckets: bucketColors, instanceColor: rootPlateTint, hasInstanceColor: true);
                            }
                        }
                        break;
                    }
                    case FeatureKind.TreeStump:
                    {
                        WildernessAssets.MeshAsset stumpAsset = _assets.StumpVariants.Length > 0
                            ? _assets.StumpVariants[(int)(hash % (uint)_assets.StumpVariants.Length)]
                            : _assets.TreeStump;
                        if (stumpAsset == null) break;

                        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                        float gx = (float)dhdx.ToDisplayDouble();
                        float gz = (float)dhdz.ToDisplayDouble();
                        float slope = MathF.Sqrt(gx * gx + gz * gz);

                        float targetH = h;
                        float radM = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                        if (!(targetH > 0f && radM > 0f)) break;
                        float scaleY = targetH / MathF.Max(0.18f, stumpAsset.NativeHeightM);
                        float scaleXZ = 2.6f * (2f * radM) / stumpAsset.NativeSpanM;
                        float splitTilt = f.IsLightningSplit ? (0.10f + ((hash >> 8) & 0x3Fu) / 63.0f * 0.09f) : 0.0f;
                        Basis stumpBasis = Basis.FromEuler(new Vector3(splitTilt, yawRad, splitTilt * 0.55f))
                            * Basis.Identity.Scaled(new Vector3(scaleXZ, scaleY, scaleXZ));
                        float stumpEmbed = 0.14f * targetH + slope * radM * 0.45f;

                        float decayT = f.DecayByte / 255.0f;
                        Color stumpTint;
                        if (f.IsLightningSplit || f.IsCharred)
                            stumpTint = new Color(0.45f, 0.41f, 0.38f, 0.20f);
                        else if (UsesAspenBark(f))
                            stumpTint = new Color(1.16f - decayT * 0.22f, 1.13f - decayT * 0.18f, 1.07f - decayT * 0.24f, 1.0f);
                        else
                            stumpTint = new Color(0.95f - decayT * 0.22f, 0.92f - decayT * 0.16f, 0.85f - decayT * 0.24f, 1.0f);

                        AddCellAssetToBuckets(
                            buckets, lx, lz, stumpAsset.ForSpecies(f.Species),
                            new Transform3D(stumpBasis, new Vector3(lx, y - stumpEmbed, lz)),
                            splitMode, colorBuckets: bucketColors, instanceColor: stumpTint, hasInstanceColor: true);
                        break;
                    }
                    case FeatureKind.FallenStick:
                    {
                        if (lodStepM != 1) break;
                        WildernessAssets.MeshAsset? stickAsset = _assets.DryBranchVariants.Length > 0
                            ? _assets.DryBranchVariants[(int)(hash % (uint)_assets.DryBranchVariants.Length)]
                            : _assets.DryBranches;
                        if (stickAsset == null) break;

                        float lenM = f.LengthMeters.Meters().ToDisplayDouble() > 0.1
                            ? Math.Clamp((float)f.LengthMeters.Meters().ToDisplayDouble(), 0.35f, 2.0f)
                            : Math.Clamp(0.95f * s, 0.40f, 1.80f);
                        float radM = f.RadiusMeters.Meters().ToDisplayDouble() > 0.005
                            ? Math.Clamp((float)f.RadiusMeters.Meters().ToDisplayDouble(), 0.012f, 0.065f)
                            : 0.028f;
                        double wx = f.XMeters.Meters().ToDisplayDouble();
                        double wz = f.ZMeters.Meters().ToDisplayDouble();
                        float rx = MathF.Cos(yawRad), rz = MathF.Sin(yawRad);
                        float halfL = lenM * 0.48f;
                        if (!IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx, lz, 0.45f, prepared.Custom1, featureWaterSamples)
                            || !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx - rx * halfL, lz - rz * halfL, 0.30f, prepared.Custom1, featureWaterSamples)
                            || !IsClearForHerbaceousGroundCover(terrain, minX, minZ, lx + rx * halfL, lz + rz * halfL, 0.30f, prepared.Custom1, featureWaterSamples))
                            break;

                        float yA = SampleShoreAwareGroundHeightMeters(prepared.GridHeights, lodStepM, terrain, minX, minZ, wx - rx * halfL, wz - rz * halfL, shoreLookup);
                        float yB = SampleShoreAwareGroundHeightMeters(prepared.GridHeights, lodStepM, terrain, minX, minZ, wx + rx * halfL, wz + rz * halfL, shoreLookup);
                        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                        Vector3 up = new Vector3(-(float)dhdx.ToDisplayDouble(), 1.0f, -(float)dhdz.ToDisplayDouble()).Normalized();
                        Vector3 chord = new Vector3(rx * 2.0f * halfL, yB - yA, rz * 2.0f * halfL);
                        Vector3 dir = chord.LengthSquared() > 1e-6f ? chord.Normalized() : new Vector3(rx, 0f, rz).Normalized();

                        Basis basis = AlignLongestAxisToSlope(stickAsset.NativeSizeM, dir, up, out float nativeLenM);
                        float scaleL = lenM / MathF.Max(0.15f, nativeLenM);
                        float nativeCross = MathF.Min(stickAsset.NativeSizeM.X, MathF.Min(stickAsset.NativeSizeM.Y, stickAsset.NativeSizeM.Z));
                        float scaleR = Math.Clamp((radM * 2.4f) / MathF.Max(0.03f, nativeCross), scaleL * 0.55f, scaleL * 1.55f);
                        Vector3 stickScale = ScaleAlongLongestAxis(stickAsset.NativeSizeM, scaleL, scaleR);

                        float endAvgY = 0.5f * (yA + yB);
                        float endLowY = MathF.Min(yA, yB);
                        float baseY = MathF.Min(y, endLowY * 0.35f + endAvgY * 0.65f);
                        float sinkY = Math.Clamp(radM * 0.95f + 0.018f, 0.025f, 0.065f);
                        Vector3 stickPos = new Vector3(lx, baseY, lz) - up * sinkY;

                        float moist = Math.Clamp((float)f.WoodMoistureFrac.ToDisplayDouble(), 0.0f, 1.0f);
                        float decayT = f.DecayByte / 255.0f;
                        float wetDark = Mathf.Lerp(1.02f, 0.58f, moist);
                        float r = wetDark * Mathf.Lerp(0.96f, 0.80f, decayT);
                        float g = wetDark * Mathf.Lerp(0.92f, 0.78f, decayT);
                        float b = wetDark * Mathf.Lerp(0.84f, 0.68f, decayT);
                        if (f.EcoGuild == PlantGuild.QuakingAspen) { r *= 1.10f; g *= 1.08f; b *= 1.04f; }
                        Color stickColor = PackDryBranchColor(r, g, b, f.IsCharred);

                        AddCellAssetToBuckets(
                            stickBuckets, lx, lz, stickAsset,
                            new Transform3D(basis * Basis.Identity.Scaled(stickScale), stickPos),
                            splitMode, colorBuckets: stickColors, instanceColor: stickColor, hasInstanceColor: true);
                        break;
                    }
                    case FeatureKind.Boulder:
                    {
                        WildernessAssets.MeshAsset[] variants = h < 0.55f && _assets.ScreeVariants.Length > 0
                            ? _assets.ScreeVariants : _assets.BoulderVariants;
                        WildernessAssets.MeshAsset rockAsset = variants.Length > 0 ? variants[(int)(hash % (uint)variants.Length)] : _assets.Boulder01;
                        float featureRockRadius = (float)f.RadiusMeters.Meters().ToDisplayDouble();
                        Vector3 scale = RockScale(rockAsset.NativeSizeM, 2f * featureRockRadius, h);
                        float burial = (float)f.BurialMeters.Meters().ToDisplayDouble();
                        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                        float gx = (float)dhdx.ToDisplayDouble();
                        float gz = (float)dhdz.ToDisplayDouble();
                        float slope = MathF.Sqrt(gx * gx + gz * gz);
                        if (lodStepM > 1)
                            slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lx, lz));
                        float slopeSink = ComputeMinRockSlopeSinkM(slope, 2f * featureRockRadius, 1.0f, featureRockRadius, 0.0f);
                        float maxSlopeSinkFrac = slope > 0.35f ? 0.32f : 0.22f;
                        float effectiveBurial = burial + MathF.Min(slopeSink, MathF.Max(0f, (h - burial) * maxSlopeSinkFrac));
                        var boulderXform = new Transform3D(
                            Basis.FromEuler(new Vector3((float)f.LeanFrac.ToDisplayDouble() * 0.55f, yawRad, 0f)),
                            new Vector3(lx, y, lz));
                        var rockTargetBuckets = h < 1.0f ? smallRockBuckets : largeBoulderBuckets;
                        var rockTargetColors = h < 1.0f ? smallRockColors : largeBoulderColors;
                        AddCellAssetToBuckets(rockTargetBuckets, lx, lz, rockAsset,
                            boulderXform * ScaledLocal(new Vector3(0f, -effectiveBurial, 0f), Vector3.Zero, scale), splitMode,
                            colorBuckets: rockTargetColors, instanceColor: new Color(effectiveBurial, 0f, 0f, 0.5f), hasInstanceColor: true);
                        break;
                    }
                    case FeatureKind.RockOverhang:
                    {
                        WildernessAssets.MeshAsset faceAsset = ResolveRockOverhangAsset(hash, h, out float targetH, out float scale);
                        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                        float gx = (float)dhdx.ToDisplayDouble();
                        float gz = (float)dhdz.ToDisplayDouble();
                        float slope = MathF.Sqrt(gx * gx + gz * gz);
                        if (lodStepM > 1)
                            slope = MathF.Max(slope, SampleCellGridTriangleSlope(prepared.GridHeights, lx, lz));
                        float scaleXZ = scale * 1.08f;
                        float targetSpan = scaleXZ * faceAsset.NativeSpanM;
                        const float upBlend = 0.35f;
                        float uphillShiftM = slope > 0.001f ? 0.35f * s : 0f;
                        float shiftX = slope > 0.001f ? (gx / slope) * uphillShiftM : 0f;
                        float shiftZ = slope > 0.001f ? (gz / slope) * uphillShiftM : 0f;
                        float slopeSink = MathF.Max(
                            MathF.Max(targetH, targetSpan * 0.55f) * slope * 0.65f,
                            ComputeMinRockSlopeSinkM(slope, targetSpan, scaleXZ, faceAsset.NativeMaxHorizRadiusM, upBlend, uphillShiftM));
                        float embedY = MathF.Min(targetH * 0.52f, slopeSink + targetH * 0.30f);
                        Vector3 slopeNormal = new Vector3(-gx, 1.0f, -gz).Normalized();
                        Vector3 rockUp = Vector3.Up.Lerp(slopeNormal, upBlend).Normalized();
                        Basis overhangBasis = BasisAlignedToNormal(rockUp, yawRad, Vector3.One)
                            * Basis.FromEuler(new Vector3(Mathf.DegToRad(12f), 0f, 0f));
                        var overhangXform = new Transform3D(overhangBasis, new Vector3(lx + shiftX, y - embedY, lz + shiftZ));
                        AddCellAssetToBuckets(largeBoulderBuckets, lx, lz, faceAsset,
                            overhangXform * ScaledLocal(Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scale, scale)), splitMode,
                            colorBuckets: largeBoulderColors, instanceColor: new Color(embedY, 0f, 0f, 0.5f), hasInstanceColor: true);
                        break;
                    }
                    case FeatureKind.BrushPatch:
                    {
                        bool isRiparian = f.EcoGuild == PlantGuild.RiparianShrub;
                        bool isDryShrub = f.EcoGuild == PlantGuild.DryShrub;
                        int count = (isRiparian ? 3 : 2) + (int)(hash & 1u);
                        int fastLen = _assets.FastShrubVariants.Length;
                        int ripOffset = _assets.ShrubVariants.Length > fastLen ? fastLen : 0;
                        int ripSpan = Math.Max(1, _assets.ShrubVariants.Length - ripOffset);
                        var brushRootXform = new Transform3D(
                            Basis.FromEuler(new Vector3((float)f.LeanFrac.ToDisplayDouble() * 0.55f, yawRad, 0f)),
                            new Vector3(lx, y, lz));

                        for (int i = 0; i < count; i++)
                        {
                            uint subHash = StableHash($"{f.Id}_{i}");
                            uint pick = (subHash >> 2) % 3u;
                            WildernessAssets.MeshAsset brushAsset;
                            float scaleX, scaleY;
                            bool isBranch = false;
                            if (isRiparian && _assets.ShrubVariants.Length > 0)
                            {
                                if (pick < 2u || _assets.UnderstoryVariants.Length == 0)
                                {
                                    int ripIdx = ripOffset + (int)((subHash >> 5) % (uint)ripSpan);
                                    brushAsset = _assets.ShrubVariants[ripIdx];
                                    float targetH = Math.Clamp(h * (0.72f + (subHash & 0x1Fu) / 31.0f * 0.36f), 0.52f, 1.85f);
                                    scaleY = targetH / MathF.Max(0.15f, brushAsset.NativeHeightM);
                                    scaleX = scaleY * (1.20f + (((subHash >> 10) & 0x1Fu) / 31.0f) * 0.28f);
                                }
                                else
                                {
                                    brushAsset = _assets.UnderstoryVariants[(int)((subHash >> 5) % (uint)_assets.UnderstoryVariants.Length)];
                                    float targetH = Math.Clamp(h * (0.26f + (subHash & 0x1Fu) / 31.0f * 0.16f), 0.18f, 0.42f);
                                    scaleY = MathF.Min(targetH / MathF.Max(0.03f, brushAsset.NativeHeightM), (targetH * 1.55f) / MathF.Max(0.06f, brushAsset.NativeSpanM));
                                    scaleX = scaleY;
                                }
                            }
                            else if (isDryShrub)
                            {
                                if (pick < 2u && fastLen > 0)
                                {
                                    brushAsset = _assets.FastShrubVariants[(int)((subHash >> 5) % (uint)fastLen)];
                                    float targetH = Math.Clamp(h * (0.50f + (subHash & 0x1Fu) / 31.0f * 0.26f), 0.32f, 0.85f);
                                    scaleY = targetH / MathF.Max(0.15f, brushAsset.NativeHeightM);
                                    scaleX = scaleY * (1.05f + (((subHash >> 10) & 0x1Fu) / 31.0f) * 0.22f);
                                }
                                else if (_assets.DryBranches != null)
                                {
                                    brushAsset = _assets.DryBranches;
                                    scaleX = scaleY = Math.Clamp(0.80f * s, 0.58f, 1.15f) / brushAsset.NativeSpanM;
                                    isBranch = true;
                                }
                                else continue;
                            }
                            else if (pick == 0u && _assets.ShrubVariants.Length > 0)
                            {
                                brushAsset = _assets.ShrubVariants[(int)((subHash >> 5) % (uint)_assets.ShrubVariants.Length)];
                                float targetH = Math.Clamp(h * (0.55f + (subHash & 0x1Fu) / 31.0f * 0.25f), 0.38f, 0.92f);
                                scaleY = targetH / MathF.Max(0.15f, brushAsset.NativeHeightM);
                                scaleX = scaleY * (1.15f + (((subHash >> 10) & 0x1Fu) / 31.0f) * 0.20f);
                            }
                            else if (pick == 1u && _assets.UnderstoryVariants.Length > 0)
                            {
                                brushAsset = _assets.UnderstoryVariants[(int)((subHash >> 5) % (uint)_assets.UnderstoryVariants.Length)];
                                float targetH = Math.Clamp(h * (0.20f + (subHash & 0x1Fu) / 31.0f * 0.15f), 0.14f, 0.32f);
                                scaleY = MathF.Min(targetH / MathF.Max(0.03f, brushAsset.NativeHeightM), (targetH * 1.45f) / MathF.Max(0.06f, brushAsset.NativeSpanM));
                                scaleX = scaleY;
                            }
                            else if (_assets.DryBranches != null)
                            {
                                brushAsset = _assets.DryBranches;
                                scaleX = scaleY = Math.Clamp(0.85f * s, 0.65f, 1.25f) / brushAsset.NativeSpanM;
                                isBranch = true;
                            }
                            else continue;

                            float ang = i * 2.15f + ((subHash >> 8) & 0xFFu) / 255.0f * 0.9f;
                            float radius = (0.35f + ((subHash >> 16) & 0xFu) / 15.0f * 0.45f) * Math.Clamp(s, 0.7f, 1.3f);
                            float instYaw = ((subHash >> 20) & 0xFFu) / 255.0f * MathF.Tau;
                            float yOff = isBranch ? -0.065f : -0.03f;
                            Transform3D subXform = brushRootXform * ScaledLocal(
                                new Vector3(MathF.Cos(ang) * radius, yOff, MathF.Sin(ang) * radius),
                                new Vector3(0f, instYaw, 0f),
                                new Vector3(scaleX, scaleY, scaleX));
                            float stemX = subXform.Origin.X;
                            float stemZ = subXform.Origin.Z;
                            if (!IsClearForHerbaceousGroundCover(
                                    terrain, minX, minZ, stemX, stemZ,
                                    isBranch ? brushAsset.NativeMaxHorizRadiusM * scaleX : (isRiparian ? 0.35f : 0.60f),
                                    prepared.Custom1, featureWaterSamples, allowRiparianBank: isRiparian))
                                continue;
                            float stemY = shoreLookup != null && shoreLookup.TryHeight(stemX, stemZ, out float bankY)
                                ? bankY
                                : SampleCellOrTerrainHeight(prepared.GridHeights, lodStepM, terrain,
                                    stemX, stemZ, Meter.Create(minX + stemX), Meter.Create(minZ + stemZ));
                            subXform.Origin = new Vector3(stemX, stemY + yOff, stemZ);
                            // Route by actual stem position so boundary stems bin into their true sub-cell quadrant.
                            AddCellAssetToBuckets(brushBuckets, stemX, stemZ, brushAsset, subXform, splitMode);
                        }
                        break;
                    }
                    case FeatureKind.TrailCairn:
                    {
                        var cairnRootXform = new Transform3D(
                            Basis.FromEuler(new Vector3((float)f.LeanFrac.ToDisplayDouble() * 0.55f, yawRad, 0f)),
                            new Vector3(lx, y, lz));
                        float yCursor = -0.03f * s;
                        for (int i = 0; i < 3; i++)
                        {
                            float stoneH = (0.34f - i * 0.08f) * s;
                            float scale = stoneH / _assets.Boulder01.NativeHeightM;
                            AddCellAssetToBuckets(nonShadowBuckets, lx, lz, _assets.Boulder01, cairnRootXform * ScaledLocal(
                                new Vector3(0f, yCursor, 0f),
                                new Vector3(0f, i * 1.35f, 0f),
                                new Vector3(scale * 1.15f, scale * 0.85f, scale * 1.05f)), splitMode);
                            yCursor += stoneH * 0.72f;
                        }
                        break;
                    }
                    case FeatureKind.AnimalSign:
                    {
                        if (lodStepM != 1) break;
                        float fwdX = MathF.Sin(yawRad);
                        float fwdZ = MathF.Cos(yawRad);
                        float sideX = fwdZ;
                        float sideZ = -fwdX;
                        for (int i = 0; i < 4; i++)
                        {
                            float lat = i % 2 == 0 ? -0.14f : 0.14f;
                            float along = i * 0.52f - 0.78f;
                            float tx = Math.Clamp(lx + fwdX * along + sideX * lat, 0.1f, CellSpanF - 0.1f);
                            float tz = Math.Clamp(lz + fwdZ * along + sideZ * lat, 0.1f, CellSpanF - 0.1f);
                            byte ts = SampleCachedSurface(prepared.GridSurfaces, tx, tz);
                            if (ts == SurfRock || ts == SurfSnow || ts == SurfRoad
                                || !terrain.IsClearOfFluvialChannel(Meter.Create(minX + tx), Meter.Create(minZ + tz), Meter.Create(0.35)))
                                continue;
                            float ty = shoreLookup != null && shoreLookup.TryHeight(tx, tz, out float shoreY)
                                ? shoreY
                                : SampleCachedHeight(prepared.GridHeights, tx, tz);
                            Vector3 tn = SampleCachedNormal(prepared.GridHeights, tx, tz);
                            Basis tBasis = BasisAlignedToNormal(tn, yawRad, Vector3.One);
                            AddCellBucket(nonShadowBuckets, tx, tz, _trackMesh, _trackMat,
                                new Transform3D(tBasis, new Vector3(tx, ty + 0.002f, tz)), splitMode);
                        }
                        break;
                    }
                }
            }
        }
        prepared.GridWaterSamples = null;

        bool castShadow = lodStepM == 1;
        float visibilityRangeEndM = lodStepM >= 6 ? 340.0f : lodStepM == 2 ? 240.0f : 0f;
        float visibilityRangeEndMarginM = lodStepM >= 6 ? 25.0f : 0f;
        float featureLodBias = lodStepM == 1 ? 1.0f : lodStepM == 2 ? 0.65f : 0.35f;
        float largeBoulderLodBias = lodStepM == 1 ? 0.80f : lodStepM == 2 ? 0.28f : 0.12f;
        float smallRockLodBias = lodStepM == 1 ? 0.55f : lodStepM == 2 ? 0.18f : 0.08f;

        AppendBuckets(prepared.FeatureBuckets, treeBuckets, castShadow: lodStepM <= 2,
            visibilityRangeEndM, visibilityRangeEndMarginM, featureLodBias, treeColors,
            BucketLodCategory.RealTree, projectedCaster: _assets.NearConiferImpostorMesh);
        AppendBuckets(prepared.FeatureBuckets, largeBoulderBuckets, castShadow: lodStepM <= 2,
            visibilityRangeEndM, visibilityRangeEndMarginM, largeBoulderLodBias, largeBoulderColors, BucketLodCategory.LargeBoulder);
        AppendBuckets(prepared.FeatureBuckets, smallRockBuckets, castShadow: lodStepM == 1,
            lodStepM == 1 ? 162.0f : visibilityRangeEndM, 12.0f, smallRockLodBias, smallRockColors, BucketLodCategory.SmallRock);
        AppendBuckets(prepared.FeatureBuckets, brushBuckets, castShadow: castShadow,
            lodStepM == 1 ? 162.0f : visibilityRangeEndM, 12.0f, 1.0f, lodCategory: BucketLodCategory.PlantAndGrass);
        AppendBuckets(prepared.FeatureBuckets, buckets, castShadow: castShadow,
            visibilityRangeEndM, visibilityRangeEndMarginM, featureLodBias, bucketColors);
        AppendBuckets(prepared.FeatureBuckets, nonShadowBuckets, castShadow: false,
            lodStepM == 1 ? 110.0f : visibilityRangeEndM, lodStepM == 1 ? 12.0f : visibilityRangeEndMarginM, featureLodBias);
        AppendBuckets(prepared.FeatureBuckets, stickBuckets, castShadow: castShadow,
            42.0f, 10.0f, 0.55f, stickColors);

        int cellRootCount = 0;
        foreach (List<Transform3D> list in rootBuckets.Values)
            cellRootCount += list.Count;
        AppendBuckets(prepared.FeatureBuckets, rootBuckets, castShadow: castShadow, 46.0f, 6.0f, 1.20f);
        prepared.ExposedRootCount = cellRootCount;
    }

    private void AddTreeRootsIfMature(
        Dictionary<(int Cell, Mesh Mesh, Material? Material), List<Transform3D>> buckets,
        TerrainField terrain, CellCoord coord, float[] gridHeights, WorldFeature tree,
        WildernessAssets.MeshAsset treeAsset, Basis treeBasis, float treeScaleXZ, float treeSinkY,
        Material? rootBarkMat, float y, float h, uint hash, int lodStepM,
        float gx = 0f, float gz = 0f, float slope = 0f, bool allowNormalRoots = true,
        bool stemCentered = false, ShoreLookup? lookup = null)
    {
        if (lodStepM != 1 || h < 3.2f)
            return;

        bool nearChannel = !terrain.IsClearOfFluvialChannel(tree.XMeters, tree.ZMeters, Meter.Create(2.6));
        if (!allowNormalRoots && slope <= 0.16f && !nearChannel)
            return;

        Mesh[]? roots = _assets.ExposedRootVariants;
        if (roots == null || roots.Length == 0)
            return;

        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        (double tx, double tz) = ComputeTrunkGroundExitXZ(tree, treeAsset, treeBasis, treeScaleXZ, treeSinkY, stemCentered);

        float downhillDropM = 0f;
        float downDirX = 0f;
        float downDirZ = 1f;
        if (slope > 0.04f)
        {
            float invS = 1.0f / slope;
            downDirX = -gx * invS;
            downDirZ = -gz * invS;
            float hDown = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, tx + downDirX * 1.5, tz + downDirZ * 1.5, lookup);
            downhillDropM = y - hDown;
        }
        if (nearChannel)
        {
            ReadOnlySpan<float> probeDx = stackalloc float[] { 1f, -1f, 0f, 0f };
            ReadOnlySpan<float> probeDz = stackalloc float[] { 0f, 0f, 1f, -1f };
            for (int k = 0; k < 4; k++)
            {
                float hProbe = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, tx + probeDx[k] * 1.8, tz + probeDz[k] * 1.8, lookup);
                float drop = y - hProbe;
                if (drop > downhillDropM)
                {
                    downhillDropM = drop;
                    downDirX = probeDx[k];
                    downDirZ = probeDz[k];
                }
            }
        }
        bool isSteepErodedBank = slope > 0.28f || downhillDropM > 0.42f || (slope > 0.16f && nearChannel);

        bool allowMatureRoots = allowNormalRoots && h >= Tuning.ConiferRootMinHeightM;
        bool allowBankRoots = isSteepErodedBank && h >= 3.2f;
        if (!allowMatureRoots && !allowBankRoots)
            return;

        bool isMedium = h < 8.5f;
        int rootCount = allowMatureRoots ? (isMedium ? 3 + (int)(hash % 2u) : 4 + (int)(hash % 2u)) : 0;
        int bankSpurCount = allowBankRoots ? 3 + (int)((hash >> 5) % 3u) : 0;
        int totalRoots = rootCount + bankSpurCount;
        int startVariant = (int)((hash >> 3) % (uint)roots.Length);
        float baseYaw = ((hash >> 10) & 0xFFu) / 255.0f * MathF.Tau;
        float downhillYaw = MathF.Atan2(downDirX, downDirZ);
        var rng = new SplitMix32(StableHash($"eroots_{tree.Id}"));

        for (int i = 0; i < totalRoots; i++)
        {
            bool isBankSpur = i >= rootCount;
            int idx = (startVariant + i) % roots.Length;
            float nativeLen = WildernessAssets.ExposedRootLengthsM[idx];
            float sXZ;
            float sY;
            if (isMedium)
            {
                float tMed = Mathf.Clamp((h - 4.0f) / 4.5f, 0.0f, 1.0f);
                sXZ = Mathf.Clamp(0.46f + 0.16f * tMed + rng.NextFloat01() * 0.04f, 0.46f, 0.66f);
                sY = sXZ * 0.48f;
            }
            else
            {
                float tMat = Mathf.Clamp((h - 8.5f) / 10.0f, 0.0f, 1.0f);
                sXZ = Mathf.Clamp(0.68f + 0.16f * tMat + rng.NextFloat01() * 0.08f, 0.68f, 0.92f);
                sY = sXZ * 0.50f;
            }
            if (isBankSpur)
            {
                float spurStretch = 1.15f + rng.NextFloat01() * 0.40f;
                sXZ *= spurStretch;
                sY *= 1.15f + rng.NextFloat01() * 0.15f;
            }
            sXZ *= Tuning.RootScaleMult;
            sY *= Tuning.RootScaleMult;
            float effLen = nativeLen * sXZ;

            float yaw = isBankSpur
                ? downhillYaw + (bankSpurCount > 1 ? ((float)(i - rootCount) / (bankSpurCount - 1) - 0.5f) : 0f) * 1.90f + (rng.NextFloat01() * 2.0f - 1.0f) * 0.22f
                : baseYaw + i * (MathF.Tau / Math.Max(1, rootCount)) + (rng.NextFloat01() * 2.0f - 1.0f) * 0.45f;
            float dx = MathF.Sin(yaw);
            float dz = MathF.Cos(yaw);

            float rStart = (-0.04f + rng.NextFloat01() * 0.08f) * sXZ;
            float collarFit = stemCentered && !tree.IsSnag ? treeScaleXZ / (h / ColoradoHeightM) : 1f;
            rStart *= collarFit;
            // Sculpted pine collar radius is 0.55-0.78 m before scaling; embed widest cross section inside it.
            bool pineCollar = tree.Kind == FeatureKind.ConiferTree && !tree.IsSnag;
            if (pineCollar)
            {
                float overlapM = MathF.Min(0.33f * treeScaleXZ, effLen * 0.25f);
                rStart += overlapM;
                effLen -= overlapM;
                sY *= 1.85f * collarFit;
            }
            if (effLen <= 0f) continue;

            double sx = tx + dx * rStart;
            double sz = tz + dz * rStart;
            double midX = sx + dx * (effLen * 0.45);
            double midZ = sz + dz * (effLen * 0.45);
            double tipX = sx + dx * (effLen * 0.90);
            double tipZ = sz + dz * (effLen * 0.90);

            float hStart = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, sx, sz, lookup);
            float hMid = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ, lookup);
            float hTip = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, tipX, tipZ, lookup);

            float mx0 = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, midX - 0.3, midZ, lookup);
            float mx1 = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, midX + 0.3, midZ, lookup);
            float mz0 = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ - 0.3, lookup);
            float mz1 = SampleShoreAwareGroundHeightMeters(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ + 0.3, lookup);

            float along = MathF.Min((hMid - hStart) / (effLen * 0.45f), (hTip - hStart) / (effLen * 0.90f));
            float across = ((mx1 - mx0) * dz - (mz1 - mz0) * dx) / 0.6f;
            float widthScale = pineCollar ? sXZ * 1.22f * collarFit : sXZ;
            var basis = new Basis(new Vector3(dz, across, -dx) * widthScale, Vector3.Up * sY,
                new Vector3(dx, along, dz) * (effLen / nativeLen));
            var origin = new Vector3((float)(sx - minX), hStart, (float)(sz - minZ));
            AddCellBucket(buckets, origin.X, origin.Z, roots[idx], rootBarkMat, new Transform3D(basis, origin));
        }
    }
}
