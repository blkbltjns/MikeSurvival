using System;
using System.Collections.Generic;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public sealed partial class SnowTracks3D
{
    private void RebuildNearDeformationGrid(Func<double, double, double>? sampleElevationMeters)
    {
        Array.Clear(_nearGrid, 0, _nearGrid.Length);
        Array.Clear(_nearRegimeMask, 0, _nearRegimeMask.Length);

        double originXMeters = _nearOriginWorldXMeters;
        double originZMeters = _nearOriginWorldZMeters;

        SortStampIndicesByTime(_nearScratchStamps, ref _nearOrderIndices);
        int nearCount = _nearScratchStamps.Count;
        if (nearCount == 0)
            return;

        ClassifyAndLinkStamps(_nearScratchStamps, _nearOrderIndices, nearCount, sampleElevationMeters, linkFluffySameFoot: true);

        RasterizeNearCohesivePass(nearCount, originXMeters, originZMeters);
        RasterizeNearFluffyPass(nearCount, originXMeters, originZMeters);
        RasterizeNearSideSlopePass(nearCount, originXMeters, originZMeters, sampleElevationMeters);
    }

    private void RasterizeNearCohesivePass(int nearCount, double originXMeters, double originZMeters)
    {
        DirtyRect cohesiveDirty = DirtyRect.CreateEmpty(NearTextureSize);
        float cohLenScale = MathF.Max(0.4f, Tuning.CohesiveLengthScale);
        float cohWidScale = MathF.Max(0.4f, Tuning.CohesiveWidthScale);
        float cohDragScale = MathF.Max(0.0f, Tuning.CohesiveDragScale);
        float cohRimScale = MathF.Max(0.0f, Tuning.CohesiveRimHeightScale);
        float warpNormFactor = MathF.Max(0.0f, Tuning.WarpAmp) / DefaultWarpAmpMeters;

        for (int i = 0; i < nearCount; i++)
        {
            StampMeta meta = _workMeta[i];
            if (meta.Regime != TrackRegime.Cohesive)
                continue;
            float depthMeters = meta.DepthMeters;
            float rimMeters = meta.RimMeters;
            if (depthMeters <= 0.002f && rimMeters <= 0.001f)
                continue;

            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            float fluffyT = meta.FluffyT;
            float cohesiveClodT = meta.CohesiveClodT;
            float denseCleanT = meta.DenseCleanT;
            float relX = (float)(meta.WorldXMeters - originXMeters);
            float relZ = (float)(meta.WorldZMeters - originZMeters);

            float uphillShiftMeters = 0.055f * GodotMath.SmoothStep01(0.18f, 0.45f, meta.SlopeMag);
            float depthExpandT = GodotMath.SmoothStep01(0.08f, 0.58f, depthMeters);
            float stampLenMeters = Math.Clamp((float)stamp.LengthMeters.Meters().ToDisplayDouble(), 0.24f, 0.45f);
            float stampWidMeters = Math.Clamp((float)stamp.WidthMeters.Meters().ToDisplayDouble(), 0.12f, 0.30f);
            float lengthMeters = Math.Clamp(stampLenMeters * GodotMath.Lerp(1.06f, 1.32f, depthExpandT) * cohLenScale, 0.14f, 0.90f);
            float widthMeters = Math.Clamp(stampWidMeters * GodotMath.Lerp(1.15f, 1.45f, depthExpandT) * GodotMath.Lerp(1.0f, 0.90f, denseCleanT) * cohWidScale, 0.10f, 0.65f);
            float sharpness = meta.Sharpness;
            float posthole = meta.Posthole;

            float halfL = lengthMeters * 0.5f;
            float halfW = widthMeters * 0.5f;
            float invHalfL = 1.0f / halfL;
            float invHalfW = 1.0f / halfW;

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float sinY = MathF.Sin(yaw);
            float cosY = MathF.Cos(yaw);
            float fwdX = -sinY;
            float fwdZ = -cosY;
            float rightX = cosY;
            float rightZ = -sinY;
            float latSign = stamp.IsRightFoot ? 1.0f : -1.0f;

            float rimOuterNorm = 1.85f + 0.28f * posthole + 0.18f * (1.0f - sharpness);
            const float jagBound = 1.24f;
            bool hasDragCut = cohDragScale > 0.001f && (posthole > 0.12f || depthMeters > 0.06f);
            float deepDragT = GodotMath.SmoothStep01(0.06f, 0.65f, depthMeters);
            float exitScale = (posthole > 0.15f || depthMeters > 0.10f) ? GodotMath.SmoothStep01(0.10f, 0.45f, depthMeters) : 0.0f;
            float baseDragLen = GodotMath.Lerp(0.16f, 0.40f, deepDragT) * GodotMath.Lerp(1.0f, 0.82f, denseCleanT);
            float dragLenMeters = hasDragCut ? baseDragLen * Tuning.DragLenScale * cohDragScale : 0.0f;
            float baseDragFrac = GodotMath.Lerp(0.14f, 0.22f, deepDragT) * GodotMath.Lerp(1.0f, 0.78f, denseCleanT);
            float dragDepthFrac = MathF.Min(Tuning.DragDepthScale <= 1.0f ? 0.75f : 0.85f, baseDragFrac * Tuning.DragDepthScale * cohDragScale);
            float dragStartFwdMeters = 0.48f * halfL;
            float dragEndFwdMeters = hasDragCut
                ? MathF.Max(dragStartFwdMeters, MathF.Max(halfL * 1.45f * Tuning.DragLenScale * cohDragScale, dragLenMeters))
                : 0.0f;
            float maxNyFwd = hasDragCut
                ? MathF.Max(rimOuterNorm * jagBound, (dragEndFwdMeters + halfW * 0.8f) * invHalfL)
                : rimOuterNorm * jagBound;
            float extL = hasDragCut
                ? MathF.Max(halfL * rimOuterNorm * jagBound, dragEndFwdMeters + halfW * 0.8f) + uphillShiftMeters + NearStepMeters
                : halfL * rimOuterNorm * jagBound + uphillShiftMeters + NearStepMeters;
            float extW = halfW * (rimOuterNorm * jagBound + 0.65f * fluffyT) + uphillShiftMeters + NearStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            if (!TryComputeGridBounds(
                (int)MathF.Floor((relX - halfBoxX) * NearInvStepMeters),
                (int)MathF.Ceiling((relX + halfBoxX) * NearInvStepMeters),
                (int)MathF.Floor((relZ - halfBoxZ) * NearInvStepMeters),
                (int)MathF.Ceiling((relZ + halfBoxZ) * NearInvStepMeters),
                NearTextureSize,
                out int minX, out int maxX, out int minZ, out int maxZ))
            {
                continue;
            }

            cohesiveDirty.IncludeBounds(minX, minZ, maxX, maxZ);

            float deepPostholeT = GodotMath.SmoothStep01(0.20f, 0.55f, posthole);
            float cohWallScale = Math.Clamp(Tuning.CohesiveWallInner, 0.08f, 0.92f) / 0.62f;
            float wallInner = Math.Clamp(
                GodotMath.Lerp(GodotMath.Lerp(0.46f, 0.62f, sharpness), GodotMath.Lerp(0.58f, 0.64f, sharpness), deepPostholeT) * cohWallScale,
                0.08f, 0.94f);
            wallInner = GodotMath.Lerp(wallInner, MathF.Max(wallInner, Math.Clamp(0.68f * cohWallScale, 0.08f, 0.94f)), denseCleanT * 0.75f);

            float pitOuter = GodotMath.Lerp(1.08f + 0.12f * (1.0f - sharpness), 1.06f + 0.08f * (1.0f - sharpness), deepPostholeT);
            pitOuter = GodotMath.Lerp(pitOuter, 1.05f, denseCleanT * 0.75f);
            float minBevelNorm = (1.7f * NearStepMeters) / MathF.Max(0.06f, MathF.Min(halfL, halfW));
            wallInner = MathF.Min(wallInner, MathF.Max(0.04f, pitOuter - minBevelNorm));
            float rimPeak = 1.26f + 0.08f * posthole;
            float treadStrength = (1.0f - posthole) * sharpness;

            uint stampHashU = GodotMath.HashGridCoords2D((int)Math.Round(meta.WorldXMeters * 50.0), (int)Math.Round(meta.WorldZMeters * 50.0), 0x9E3779B9u);
            float h1 = GodotMath.HashUnit(stampHashU ^ 0x9E3779B9u) * MathF.Tau;
            float h2 = GodotMath.HashUnit(stampHashU ^ 0x85EBCA6Bu) * MathF.Tau;
            float h3 = GodotMath.HashUnit(stampHashU ^ 0xC2B2AE35u) * MathF.Tau;
            float collarPatchStrength = GodotMath.SmoothStep01(0.15f, 0.50f, posthole) * (1.0f - fluffyT * 0.92f);
            float dragSpillStrength = GodotMath.SmoothStep01(0.14f, 0.45f, depthMeters)
                * (cohesiveClodT + 0.20f * denseCleanT)
                * (1.0f - GodotMath.SmoothStep01(0.20f, 0.40f, fluffyT));
            float warpScale = MathF.Max(0.0f, Tuning.CohesiveEdgeNoise) * warpNormFactor * (0.35f + 0.65f * posthole);
            float rimSoftCapMeters = 0.128f * MathF.Max(1.0f, MathF.Min(1.28f, cohRimScale));

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * NearStepMeters - relZ;
                double worldTexelZ = originZMeters + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float dx = (gx + 0.5f) * NearStepMeters - relX;
                    double worldTexelX = originXMeters + (gx + 0.5) * NearStepMeters;

                    float dxBench = dx + meta.DownX * uphillShiftMeters;
                    float dzBench = dz + meta.DownZ * uphillShiftMeters;
                    float uFwd = dxBench * fwdX + dzBench * fwdZ;
                    float uRight = (dxBench * rightX + dzBench * rightZ) * latSign;

                    float ny = uFwd * invHalfL;
                    float nx = uRight * invHalfW;
                    float maxAbsNxBound = rimOuterNorm * jagBound;
                    if (ny < -maxAbsNxBound || ny > maxNyFwd || MathF.Abs(nx) > maxAbsNxBound)
                        continue;

                    float nWarpX = warpScale > 1e-4f ? GodotMath.SampleLayeredNoiseSigned(worldTexelX * 1.85, worldTexelZ * 1.85, 0x9E3779B9u, 3) : 0.0f;
                    float nWarpZ = warpScale > 1e-4f ? GodotMath.SampleLayeredNoiseSigned(worldTexelX * 1.85 + 19.3, worldTexelZ * 1.85 - 11.7, 0x9E3779B9u, 3) : 0.0f;
                    float nxW = nx + nWarpX * warpScale;
                    float nyW = ny + nWarpZ * warpScale;

                    float archD = (nyW + 0.14f) / 0.30f;
                    float archPinch = 0.16f * MathF.Exp(-archD * archD);
                    float heelNarrow = 0.14f * GodotMath.SmoothStep01(0.0f, -0.75f, nyW);
                    float soleHalfW = GodotMath.Lerp(1.0f - archPinch - heelNarrow, 1.0f, MathF.Max(posthole * 0.78f, fluffyT * 0.90f));

                    float shiftD = (nyW + 0.12f) / 0.32f;
                    float centerShift = (0.10f * MathF.Exp(-shiftD * shiftD) - 0.05f * GodotMath.SmoothStep01(0.15f, 0.75f, nyW))
                        * (1.0f - MathF.Max(posthole * 0.80f, fluffyT * 0.90f));

                    float ex = (nxW - centerShift) / MathF.Max(0.35f, soleHalfW);
                    float ny2 = nyW * nyW;
                    float rEllipse = MathF.Sqrt(ex * ex + ny2 * ny2 * 0.35f + ny2 * 0.65f);
                    float axBlunt = MathF.Abs(ex);
                    float ayBlunt = MathF.Abs(nyW);
                    float rBlunt = MathF.Pow(axBlunt * axBlunt * axBlunt + ayBlunt * ayBlunt * ayBlunt, 1.0f / 3.0f);
                    float r = GodotMath.Lerp(rEllipse, rBlunt, posthole * (1.0f - fluffyT) * 0.72f);

                    float angle = MathF.Atan2(nyW, nxW);
                    float smoothMask = 1.0f - 0.85f * fluffyT;
                    float mouthJag = MathF.Max(0.90f,
                        1.0f + posthole * smoothMask * (0.05f * MathF.Sin(2.0f * angle + h1) + 0.03f * MathF.Cos(3.0f * angle - h2)));
                    float rPit = r / mouthJag;

                    float slopeDeltaMeters = meta.GxSlope * dx + meta.GzSlope * dz;
                    float benchCutMeters = MathF.Max(0.0f, depthMeters + slopeDeltaMeters);

                    float pitProfile = 0.0f;
                    float rimProfile = 0.0f;
                    if (rPit < rimOuterNorm)
                    {
                        pitProfile = 1.0f - GodotMath.SmoothStep01(wallInner, pitOuter, rPit);
                        rimProfile = GodotMath.SmoothStep01(0.88f, rimPeak, rPit) * (1.0f - GodotMath.SmoothStep01(rimPeak, rimOuterNorm, rPit));
                    }

                    float exitProfile = 0.0f;
                    float dragLipMeters = 0.0f;
                    if (hasDragCut && uFwd > dragStartFwdMeters && uFwd < dragEndFwdMeters)
                    {
                        float dragT = Math.Clamp((uFwd - dragStartFwdMeters) / MathF.Max(0.05f, dragEndFwdMeters - dragStartFwdMeters), 0.0f, 1.0f);
                        float dragHalfW = GodotMath.Lerp(0.72f, 0.50f, dragT) - 0.06f * denseCleanT;
                        float dragMeander = 0.08f * MathF.Sin(dragT * 3.8f + h2) * dragT;
                        float dragAbsNx = MathF.Abs(nxW - centerShift - dragMeander) / MathF.Max(0.32f, dragHalfW);
                        if (dragAbsNx < 1.60f)
                        {
                            float exitSteep = (1.0f - GodotMath.SmoothStep01(0.0f, 0.38f, dragT)) * exitScale;
                            float dragChannel = dragDepthFrac * (1.0f - GodotMath.SmoothStep01(0.45f, 1.0f, dragT)) * GodotMath.SmoothStep01(0.06f, 0.16f, depthMeters);
                            float dragLong = MathF.Max(exitSteep, dragChannel);
                            float dragCross = 1.0f - GodotMath.SmoothStep01(0.40f, 1.08f, dragAbsNx);
                            exitProfile = dragLong * dragCross;

                            if (dragAbsNx > 0.80f && dragSpillStrength > 0.01f)
                            {
                                float dragEdgeRidge = GodotMath.SmoothStep01(0.80f, 1.08f, dragAbsNx) * (1.0f - GodotMath.SmoothStep01(1.08f, 1.54f, dragAbsNx));
                                float dragSpillNoise = 0.55f + 0.30f * MathF.Sin(dragT * 7.5f + h3) + 0.15f * MathF.Cos(dragT * 12.0f - h1);
                                float spillAmp = GodotMath.Lerp(0.45f, 0.65f, cohesiveClodT);
                                dragLipMeters = rimMeters * spillAmp * dragEdgeRidge * GodotMath.SmoothStep01(0.30f, 0.72f, dragSpillNoise)
                                    * dragSpillStrength * (1.0f - GodotMath.SmoothStep01(0.74f, 1.0f, dragT));
                            }
                        }
                    }

                    float combinedPit = MathF.Max(pitProfile, exitProfile);
                    if (combinedPit <= 0.0005f && rimProfile <= 0.0005f && dragLipMeters <= 0.0005f)
                        continue;

                    rimProfile *= 1.0f - GodotMath.SmoothStep01(0.05f, 0.24f, exitProfile);

                    float collarNoise = 0.56f
                        + 0.26f * MathF.Sin(2.0f * angle + h2)
                        + 0.16f * MathF.Cos(3.0f * angle - h1)
                        + 0.10f * MathF.Sin(5.0f * angle + h3);
                    float collarGap = GodotMath.Lerp(1.0f, 0.35f + 0.65f * GodotMath.SmoothStep01(0.24f, 0.82f, collarNoise), collarPatchStrength);
                    float fwdExitBoost = 1.0f + 0.32f * GodotMath.SmoothStep01(0.0f, 0.85f, nyW) * posthole;
                    float baseCollarScale = GodotMath.Lerp(0.85f, 1.18f, collarPatchStrength) * fwdExitBoost;
                    baseCollarScale = GodotMath.Lerp(baseCollarScale, 0.25f, denseCleanT * 0.65f);

                    float archBridge = 0.12f * MathF.Exp(-archD * archD);
                    float treadMod = 1.0f + treadStrength * (0.06f * GodotMath.SmoothStep01(0.15f, 0.55f, MathF.Abs(nyW)) - archBridge);
                    float indentMeters = MathF.Min(1.10f, benchCutMeters * MathF.Max(pitProfile * treadMod, exitProfile));

                    float cohesiveTargetRimMeters = MathF.Max(rimMeters * baseCollarScale, Math.Clamp(depthMeters * 0.19f, 0.072f, 0.125f) * collarPatchStrength);
                    float lipMeters = MathF.Min(rimSoftCapMeters, MathF.Max(cohesiveTargetRimMeters * rimProfile * collarGap, dragLipMeters * 1.35f) * cohRimScale);
                    if (indentMeters <= 0.0005f && lipMeters <= 0.0005f)
                        continue;

                    float edgeFactor = MathF.Max(combinedPit, rimProfile);
                    MergeTrackTexel(
                        _nearGrid, row + gx, indentMeters, lipMeters,
                        sharpness * GodotMath.SmoothStep01(0.01f, 0.12f, edgeFactor),
                        posthole * combinedPit,
                        smoothMaxK: 0.045f, maxDepthMeters: 1.10f,
                        pitSuppressLoMeters: 0.004f, pitSuppressHiMeters: 0.025f, pitSuppressStrength: 0.92f,
                        rimSoftCapMeters: rimSoftCapMeters,
                        regimeMask: _nearRegimeMask, regimeFlag: RegimeMaskCohesive);
                }
            }
        }

        // Same-foot shin/boot drag groove connecting deep cohesive postholes (>= 0.16 m).
        if (cohDragScale > 0.001f)
        {
            for (int ia = 0; ia < nearCount; ia++)
            {
                if (_workMeta[ia].Regime != TrackRegime.Cohesive)
                    continue;
                int bestIb = _workSameFootNextLink[ia];
                if (bestIb < 0 || _workMeta[bestIb].Regime != TrackRegime.Cohesive)
                    continue;

                StampMeta metaA = _workMeta[ia];
                StampMeta metaB = _workMeta[bestIb];
                float avgDepth = 0.5f * (metaA.DepthMeters + metaB.DepthMeters);
                if (avgDepth < 0.16f)
                    continue;

                double midX = 0.5 * (metaA.WorldXMeters + metaB.WorldXMeters);
                double midZ = 0.5 * (metaA.WorldZMeters + metaB.WorldZMeters);
                uint segHash = GodotMath.HashGridCoords2D((int)Math.Round(midX * 50.0), (int)Math.Round(midZ * 50.0), 0x9E3779B9u);
                float segStrength = GodotMath.SmoothStep01(0.18f, 0.72f, GodotMath.HashUnit(segHash ^ 0x517CC1B7u));
                if (segStrength <= 0.02f)
                    continue;

                float relAX = (float)(metaA.WorldXMeters - originXMeters);
                float relAZ = (float)(metaA.WorldZMeters - originZMeters);
                float relBX = (float)(metaB.WorldXMeters - originXMeters);
                float relBZ = (float)(metaB.WorldZMeters - originZMeters);
                float segDx = relBX - relAX;
                float segDz = relBZ - relAZ;
                float segLen = MathF.Sqrt(segDx * segDx + segDz * segDz);
                if (segLen <= 1e-4f)
                    continue;

                const float capRadius = 0.09f;
                const float invCapRadius = 1.0f / capRadius;
                float outerMargin = capRadius * 1.95f + NearStepMeters;
                if (!TryComputeGridBounds(
                    (int)MathF.Floor((MathF.Min(relAX, relBX) - outerMargin) * NearInvStepMeters),
                    (int)MathF.Ceiling((MathF.Max(relAX, relBX) + outerMargin) * NearInvStepMeters),
                    (int)MathF.Floor((MathF.Min(relAZ, relBZ) - outerMargin) * NearInvStepMeters),
                    (int)MathF.Ceiling((MathF.Max(relAZ, relBZ) + outerMargin) * NearInvStepMeters),
                    NearTextureSize,
                    out int minX, out int maxX, out int minZ, out int maxZ))
                {
                    continue;
                }

                cohesiveDirty.IncludeBounds(minX, minZ, maxX, maxZ);

                float avgRimMeters = 0.5f * (metaA.RimMeters + metaB.RimMeters);
                float avgSharpness = 0.5f * (metaA.Sharpness + metaB.Sharpness);
                float avgPosthole = 0.5f * (metaA.Posthole + metaB.Posthole);
                float segDirX = segDx / segLen;
                float segDirZ = segDz / segLen;
                float perpX = -segDirZ;
                float perpZ = segDirX;
                float capDepth = avgDepth * GodotMath.Lerp(0.14f, 0.22f, GodotMath.SmoothStep01(0.12f, 0.60f, avgDepth)) * cohDragScale;
                float segPhase = GodotMath.HashUnit(segHash) * MathF.Tau;

                for (int gz = minZ; gz <= maxZ; gz++)
                {
                    float relPz = (gz + 0.5f) * NearStepMeters;
                    double worldTexelZ = originZMeters + (gz + 0.5) * NearStepMeters;
                    int row = gz * NearTextureSize;
                    for (int gx = minX; gx <= maxX; gx++)
                    {
                        float relPx = (gx + 0.5f) * NearStepMeters;
                        double worldTexelX = originXMeters + (gx + 0.5) * NearStepMeters;

                        float px = relPx - relAX;
                        float pz = relPz - relAZ;
                        float alongMeters = px * segDirX + pz * segDirZ;
                        float tSeg = Math.Clamp(alongMeters / segLen, 0.0f, 1.0f);
                        float offX = relPx - (relAX + segDx * tSeg);
                        float offZ = relPz - (relAZ + segDz * tSeg);

                        float endFade = MathF.Sin(tSeg * MathF.PI);
                        float meanderMeters = 0.036f * MathF.Sin(tSeg * 4.7f + segPhase) * endFade;
                        float latDist = (offX * perpX + offZ * perpZ) - meanderMeters;
                        float alongOver = alongMeters < 0.0f ? -alongMeters : (alongMeters > segLen ? alongMeters - segLen : 0.0f);
                        float rNorm = MathF.Sqrt(latDist * latDist + alongOver * alongOver) * invCapRadius;
                        if (rNorm > 1.85f)
                            continue;

                        float nBreak = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 0.95, 0.42, 0.19, 0.55f, 0.30f, 0.15f, 53.1 + segPhase);
                        float grooveBreak = segStrength * GodotMath.SmoothStep01(-0.18f, 0.44f, nBreak) * (0.35f + 0.65f * endFade);
                        if (grooveBreak <= 0.02f)
                            continue;
                        float pitProfile = rNorm < 1.12f ? (1.0f - GodotMath.SmoothStep01(0.30f, 1.12f, rNorm)) : 0.0f;
                        float indentMeters = capDepth * grooveBreak * pitProfile;
                        float rimProfile = 0.0f;
                        float lipMeters = 0.0f;
                        if (rNorm > 0.90f && rNorm < 1.80f && pitProfile < 0.35f && cohRimScale > 0.001f)
                        {
                            float edgeLip = GodotMath.SmoothStep01(0.90f, 1.24f, rNorm) * (1.0f - GodotMath.SmoothStep01(1.24f, 1.80f, rNorm));
                            float spillMod = 0.55f + 0.45f * (float)Math.Cos(worldTexelX * 10.5 - worldTexelZ * 9.2 + segPhase);
                            rimProfile = edgeLip * spillMod;
                            lipMeters = MathF.Min(0.08f * MathF.Max(1.0f, cohRimScale), avgRimMeters * 0.52f * cohRimScale * rimProfile);
                        }
                        if (indentMeters <= 0.0005f && lipMeters <= 0.0005f)
                            continue;

                        float edgeFactor = MathF.Max(pitProfile, rimProfile);
                        MergeTrackTexel(
                            _nearGrid, row + gx, indentMeters, lipMeters,
                            avgSharpness * GodotMath.SmoothStep01(0.01f, 0.12f, edgeFactor) * 0.90f,
                            avgPosthole * pitProfile,
                            smoothMaxK: 0.045f, maxDepthMeters: 1.10f,
                            pitSuppressLoMeters: 0.004f, pitSuppressHiMeters: 0.025f, pitSuppressStrength: 0.94f,
                            regimeMask: _nearRegimeMask, regimeFlag: RegimeMaskCohesive);
                    }
                }
            }
        }

        if (cohesiveDirty.HasDirty)
        {
            ApplyCohesiveBridgePinchGuard(cohesiveDirty.MinX, cohesiveDirty.MinZ, cohesiveDirty.MaxX, cohesiveDirty.MaxZ);
            int cohPasses = Math.Clamp(Tuning.CohesiveBlurPasses, 0, 12);
            if (cohPasses > 0)
                BlurGridRG(_nearGrid, NearTextureSize, cohesiveDirty.MinX, cohesiveDirty.MinZ, cohesiveDirty.MaxX, cohesiveDirty.MaxZ, 0.68f, 0.16f, 0.0f, cohPasses);
        }
    }

    private void RasterizeNearFluffyPass(int nearCount, double originXMeters, double originZMeters)
    {
        DirtyRect fluffyDirty = DirtyRect.CreateEmpty(NearTextureSize);

        RasterizeFluffyTwoLegTrench(nearCount, originXMeters, originZMeters, ref fluffyDirty);

        Array.Clear(_workVisited, 0, nearCount);
        for (int start = 0; start < nearCount; start++)
        {
            if (_workVisited[start] || _workMeta[start].Regime != TrackRegime.Fluffy || _workPrevLink[start] >= 0)
                continue;
            RasterizeFluffyOuterPillows(start, originXMeters, originZMeters, ref fluffyDirty);
        }

        if (fluffyDirty.HasDirty)
        {
            ApplyFluffyInternalRidgeSlumpGuard(fluffyDirty.MinX, fluffyDirty.MinZ, fluffyDirty.MaxX, fluffyDirty.MaxZ);
            if (Tuning.FluffyPocketDepthM > 0.0005f)
                StampFluffyPreBlurAlcoves(nearCount, originXMeters, originZMeters, Tuning.FluffyPocketDepthM, ref fluffyDirty);
            int fluffyPasses = Math.Clamp(Tuning.FluffyBlurPasses, 0, 12);
            if (fluffyPasses > 0)
            {
                BlurGridRG(
                    _nearGrid, NearTextureSize, fluffyDirty.MinX, fluffyDirty.MinZ, fluffyDirty.MaxX, fluffyDirty.MaxZ,
                    0.375f, 0.25f, 0.0625f, fluffyPasses,
                    _nearRegimeMask, protectedMask: RegimeMaskCohesive);
            }
        }
    }

    private void RasterizeNearSideSlopePass(
        int nearCount,
        double originXMeters,
        double originZMeters,
        Func<double, double, double>? sampleElevationMeters)
    {
        DirtyRect slopeDirty = DirtyRect.CreateEmpty(NearTextureSize);
        var ctx = new CascadeRasterContext(
            _nearGrid, _nearRegimeMask, NearTextureSize, NearStepMeters,
            originXMeters, originZMeters, _nearScratchStamps, _nearOrderIndices, detailedNearMode: true);

        Array.Clear(_workVisited, 0, nearCount);
        for (int start = 0; start < nearCount; start++)
        {
            if (_workVisited[start] || _workMeta[start].Regime != TrackRegime.SideSlopeBench || _workPrevLink[start] >= 0)
                continue;
            RasterizeSideSlopeSplineChain(in ctx, start, sampleElevationMeters, ref slopeDirty);
        }

        if (slopeDirty.HasDirty)
        {
            byte protectCohesiveAndFluffy = RegimeMaskCohesive | RegimeMaskFluffy;
            int benchPasses = Math.Clamp(Tuning.BenchBlurPasses, 0, 12);
            if (benchPasses > 0)
            {
                BlurGridRG(
                    _nearGrid, NearTextureSize, slopeDirty.MinX, slopeDirty.MinZ, slopeDirty.MaxX, slopeDirty.MaxZ,
                    0.375f, 0.25f, 0.0625f, benchPasses,
                    _nearRegimeMask, protectedMask: protectCohesiveAndFluffy);
            }

            if (Tuning.BenchPocketDepthM > 0.0005f)
            {
                StampSideSlopeBootTreads(nearCount, originXMeters, originZMeters, ref slopeDirty);
                BlurGridRG(
                    _nearGrid, NearTextureSize, slopeDirty.MinX, slopeDirty.MinZ, slopeDirty.MaxX, slopeDirty.MaxZ,
                    0.72f, 0.14f, 0.0f, passes: 1,
                    _nearRegimeMask, protectedMask: protectCohesiveAndFluffy);
            }
        }
    }

    private void RasterizeFluffyTwoLegTrench(int nearCount, double originXMeters, double originZMeters, ref DirtyRect dirty)
    {
        float bowlRadiusBase = Math.Clamp(Tuning.FluffyRadiusM * Tuning.FluffyWidthScale, 0.22f, 0.60f);
        float wallInnerBowl = Math.Clamp(Tuning.FluffyWallInner, 0.16f, 0.72f);
        const float pitOuterBowl = 1.32f;
        float fluffyWarpAmp = MathF.Max(0.0f, Tuning.FluffyEdgeWarpM);

        // 2A. Asymmetric collapsing leg plunge bowls at each fluffy powder footstep.
        for (int i = 0; i < nearCount; i++)
        {
            StampMeta meta = _workMeta[i];
            if (meta.Regime != TrackRegime.Fluffy || meta.DepthMeters <= 0.02f)
                continue;

            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            float relX = (float)(meta.WorldXMeters - originXMeters);
            float relZ = (float)(meta.WorldZMeters - originZMeters);

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float fwdX = -MathF.Sin(yaw);
            float fwdZ = -MathF.Cos(yaw);
            float rightX = MathF.Cos(yaw);
            float rightZ = -MathF.Sin(yaw);

            uint h = GodotMath.HashGridCoords2D((int)Math.Round(meta.WorldXMeters * 50.0), (int)Math.Round(meta.WorldZMeters * 50.0), 0x9E3779B9u);
            float rW = bowlRadiusBase * GodotMath.Lerp(0.68f, 1.42f, GodotMath.HashUnit(h ^ 0x9E3779B9u));
            float rL = bowlRadiusBase * GodotMath.Lerp(0.95f, 1.55f, GodotMath.HashUnit(h ^ 0x85EBCA6Bu));
            float invRW = 1.0f / rW;
            float invRL = 1.0f / rL;
            float bowlDepthMeters = Math.Clamp(meta.DepthMeters * GodotMath.Lerp(0.76f, 1.24f, GodotMath.HashUnit(h ^ 0x517CC1B7u)), 0.08f, 0.95f);
            float sloughShiftMeters = (GodotMath.HashUnit(h ^ 0xC2B2AE35u) - 0.5f) * 0.24f;
            float asymSkew = (GodotMath.HashUnit(h ^ 0x3C6EF372u) - 0.5f) * 0.36f;

            float extL = rL * pitOuterBowl + fluffyWarpAmp * 1.45f + NearStepMeters;
            float extW = rW * pitOuterBowl * 1.22f + MathF.Abs(sloughShiftMeters) + fluffyWarpAmp * 1.45f + NearStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            if (!TryComputeGridBounds(
                (int)MathF.Floor((relX - halfBoxX) * NearInvStepMeters),
                (int)MathF.Ceiling((relX + halfBoxX) * NearInvStepMeters),
                (int)MathF.Floor((relZ - halfBoxZ) * NearInvStepMeters),
                (int)MathF.Ceiling((relZ + halfBoxZ) * NearInvStepMeters),
                NearTextureSize,
                out int minX, out int maxX, out int minZ, out int maxZ))
            {
                continue;
            }

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * NearStepMeters - relZ;
                double worldTexelZ = originZMeters + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float dx = (gx + 0.5f) * NearStepMeters - relX;
                    double worldTexelX = originXMeters + (gx + 0.5) * NearStepMeters;

                    float uFwd = dx * fwdX + dz * fwdZ;
                    float uRight = dx * rightX + dz * rightZ + sloughShiftMeters;
                    if (fluffyWarpAmp > 0.0001f)
                    {
                        float wX = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.4, 1.10, 0.52, 0.55f, 0.30f, 0.15f, 7.3);
                        float wZ = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.4, 1.10, 0.52, 0.55f, 0.30f, 0.15f, 31.9);
                        uRight += fluffyWarpAmp * 0.96f * wX;
                        uFwd += fluffyWarpAmp * 0.96f * wZ;
                    }

                    float sideScale = uRight >= 0.0f ? (1.0f + asymSkew) : (1.0f - asymSkew);
                    float nx = (uRight * invRW) / MathF.Max(0.65f, sideScale);
                    float ny = uFwd * invRL;
                    float rNorm = MathF.Sqrt(nx * nx + ny * ny);
                    if (rNorm >= pitOuterBowl)
                        continue;

                    float uT = 1.0f - GodotMath.SmoothStep01(wallInnerBowl, pitOuterBowl, rNorm);
                    float pitProfile = MathF.Pow(uT, 0.85f);
                    float depthMod = 1.0f + 0.14f * SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.2, 1.05, 0.48, 0.56f, 0.30f, 0.14f, 67.1);
                    float indentMeters = Math.Clamp(bowlDepthMeters * depthMod * pitProfile, 0.0f, 0.95f);
                    if (indentMeters <= 0.0005f)
                        continue;

                    int texIdx = row + gx;
                    int rgba = texIdx * 4;
                    float prevCavityMeters = _nearGrid[rgba];
                    float kSmooth = MathF.Min(0.085f, 2.0f * MathF.Min(prevCavityMeters, indentMeters));
                    _nearGrid[rgba] = kSmooth > 1e-5f
                        ? MathF.Min(0.95f, GodotMath.SmoothMax(prevCavityMeters, indentMeters, kSmooth))
                        : MathF.Max(prevCavityMeters, indentMeters);
                    float newSharp = meta.Sharpness * GodotMath.SmoothStep01(0.01f, 0.12f, pitProfile) * 0.16f;
                    if (newSharp > _nearGrid[rgba + 2]) _nearGrid[rgba + 2] = newSharp;
                    float newPosthole = meta.Posthole * pitProfile;
                    if (newPosthole > _nearGrid[rgba + 3]) _nearGrid[rgba + 3] = newPosthole;
                    _nearRegimeMask[texIdx] |= RegimeMaskFluffy;
                    dirty.IncludePoint(gx, gz);
                }
            }
        }

        // 2B. Connect each fluffy footstep forward to the next same-foot stamp with an irregular leg channel.
        float chanRadiusBase = Math.Clamp(bowlRadiusBase * 0.80f, 0.28f, 0.42f);
        float wallInnerChan = Math.Clamp(wallInnerBowl * 0.86f, 0.14f, 0.64f);
        const float pitOuterChan = 1.32f;

        for (int ia = 0; ia < nearCount; ia++)
        {
            StampMeta metaA = _workMeta[ia];
            if (metaA.Regime != TrackRegime.Fluffy || metaA.DepthMeters <= 0.04f)
                continue;
            int ib = _workSameFootNextLink[ia];
            if (ib < 0 || _workMeta[ib].Regime != TrackRegime.Fluffy)
                continue;

            StampMeta metaB = _workMeta[ib];
            float relAX = (float)(metaA.WorldXMeters - originXMeters);
            float relAZ = (float)(metaA.WorldZMeters - originZMeters);
            float relBX = (float)(metaB.WorldXMeters - originXMeters);
            float relBZ = (float)(metaB.WorldZMeters - originZMeters);
            float segDx = relBX - relAX;
            float segDz = relBZ - relAZ;
            float segLen = MathF.Sqrt(segDx * segDx + segDz * segDz);
            if (segLen <= 1e-4f)
                continue;

            float outerMargin = chanRadiusBase * 1.42f * pitOuterChan + fluffyWarpAmp * 1.45f + NearStepMeters;
            if (!TryComputeGridBounds(
                (int)MathF.Floor((MathF.Min(relAX, relBX) - outerMargin) * NearInvStepMeters),
                (int)MathF.Ceiling((MathF.Max(relAX, relBX) + outerMargin) * NearInvStepMeters),
                (int)MathF.Floor((MathF.Min(relAZ, relBZ) - outerMargin) * NearInvStepMeters),
                (int)MathF.Ceiling((MathF.Max(relAZ, relBZ) + outerMargin) * NearInvStepMeters),
                NearTextureSize,
                out int minX, out int maxX, out int minZ, out int maxZ))
            {
                continue;
            }

            float segDirX = segDx / segLen;
            float segDirZ = segDz / segLen;
            float perpX = -segDirZ;
            float perpZ = segDirX;
            float avgSharp = 0.5f * (metaA.Sharpness + metaB.Sharpness);
            float avgPost = 0.5f * (metaA.Posthole + metaB.Posthole);

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float relPz = (gz + 0.5f) * NearStepMeters;
                double worldTexelZ = originZMeters + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float relPx = (gx + 0.5f) * NearStepMeters;
                    double worldTexelX = originXMeters + (gx + 0.5) * NearStepMeters;

                    float px = relPx - relAX;
                    float pz = relPz - relAZ;
                    float alongMeters = px * segDirX + pz * segDirZ;
                    float tSeg = Math.Clamp(alongMeters / segLen, 0.0f, 1.0f);
                    float offX = relPx - (relAX + segDx * tSeg);
                    float offZ = relPz - (relAZ + segDz * tSeg);

                    float latDist = offX * perpX + offZ * perpZ;
                    float alongOver = alongMeters < 0.0f ? -alongMeters : (alongMeters > segLen ? alongMeters - segLen : 0.0f);

                    float nLatWarp = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.4, 1.10, 0.52, 0.56f, 0.30f, 0.14f, 19.4);
                    float nCollapse = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.6, 1.20, 0.55, 0.58f, 0.28f, 0.14f, 47.2);
                    float collapseT = GodotMath.SmoothStep01(-0.55f, 0.65f, nCollapse);

                    float warpedLat = latDist + fluffyWarpAmp * 1.02f * nLatWarp;
                    float dist = MathF.Sqrt(warpedLat * warpedLat + alongOver * alongOver);
                    float localChanRadius = chanRadiusBase * GodotMath.Lerp(0.74f, 1.38f, collapseT);
                    float rNorm = dist / localChanRadius;
                    if (rNorm >= pitOuterChan)
                        continue;

                    float nDepth = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 2.4, 1.15, 0.52, 0.54f, 0.32f, 0.14f, 83.7);
                    float uT = 1.0f - GodotMath.SmoothStep01(wallInnerChan, pitOuterChan, rNorm);
                    float pitProfile = MathF.Pow(uT, 0.86f);
                    float interpDepth = GodotMath.Lerp(metaA.DepthMeters, metaB.DepthMeters, tSeg);
                    float chanFrac = Math.Clamp(GodotMath.Lerp(0.48f, 0.90f, collapseT) + 0.08f * nDepth, 0.42f, 0.94f);
                    float indentMeters = Math.Clamp(interpDepth * chanFrac * pitProfile, 0.0f, 0.92f);
                    if (indentMeters <= 0.0005f)
                        continue;

                    int texIdx = row + gx;
                    int rgba = texIdx * 4;
                    float prevCavityMeters = _nearGrid[rgba];
                    float kSmooth = MathF.Min(0.080f, 2.0f * MathF.Min(prevCavityMeters, indentMeters));
                    _nearGrid[rgba] = kSmooth > 1e-5f
                        ? MathF.Min(0.95f, GodotMath.SmoothMax(prevCavityMeters, indentMeters, kSmooth))
                        : MathF.Max(prevCavityMeters, indentMeters);
                    float newSharp = avgSharp * GodotMath.SmoothStep01(0.01f, 0.12f, pitProfile) * 0.16f;
                    if (newSharp > _nearGrid[rgba + 2]) _nearGrid[rgba + 2] = newSharp;
                    float newPosthole = avgPost * pitProfile;
                    if (newPosthole > _nearGrid[rgba + 3]) _nearGrid[rgba + 3] = newPosthole;
                    _nearRegimeMask[texIdx] |= RegimeMaskFluffy;
                    dirty.IncludePoint(gx, gz);
                }
            }
        }
    }

    private void RasterizeFluffyOuterPillows(int startIdx, double originXMeters, double originZMeters, ref DirtyRect dirty)
    {
        float fluffyBermHeightMeters = MathF.Max(0.0f, Tuning.FluffyBermHeightM);
        if (fluffyBermHeightMeters <= 0.0005f)
            return;

        CollectAndSmoothChain(startIdx, xySmoothPasses: 8, depthSmoothPasses: 4);
        float stanceHalfW = EstimateChainStanceHalfWidthMeters();
        BuildDenseCatmullRomSamples(_nearScratchStamps, _nearOrderIndices, originXMeters, originZMeters, sampleElevationMeters: null, sampleSlopePerPoint: false);
        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        float bowlRadius = Math.Clamp(Tuning.FluffyRadiusM * Tuning.FluffyWidthScale, 0.22f, 0.60f);
        float fluffyWarpAmp = MathF.Max(0.0f, Tuning.FluffyEdgeWarpM);
        float fluffyBermWScale = MathF.Max(0.25f, Tuning.FluffyBermWidthScale);
        float shoulderStartMeters = stanceHalfW + bowlRadius * 0.80f;
        float maxShoulderWidthMeters = Math.Clamp(0.84f * fluffyBermWScale * 1.32f, 0.70f, 2.00f);
        float maxReachMeters = shoulderStartMeters + maxShoulderWidthMeters + fluffyWarpAmp * 1.45f + NearStepMeters;
        float maxReachSq = maxReachMeters * maxReachMeters;

        int tileGridDim = NearTextureSize / TileSize;
        BinSplineCoarseSpans(maxReachMeters, NearTextureSize, NearStepMeters);
        if (_activeTiles.Count == 0)
            return;

        for (int ti = 0; ti < _activeTiles.Count; ti++)
        {
            int tileIdx = _activeTiles[ti];
            List<int> spans = _tileCoarseSpans[tileIdx];
            int tx = tileIdx % tileGridDim;
            int tz = tileIdx / tileGridDim;
            int gx0 = tx * TileSize;
            int gz0 = tz * TileSize;
            int gx1 = Math.Min(NearTextureSize - 1, gx0 + TileSize - 1);
            int gz1 = Math.Min(NearTextureSize - 1, gz0 + TileSize - 1);

            for (int gz = gz0; gz <= gz1; gz++)
            {
                float relPz = (gz + 0.5f) * NearStepMeters;
                double worldTexelZ = originZMeters + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;

                for (int gx = gx0; gx <= gx1; gx++)
                {
                    int texIdx = row + gx;
                    int rgba = texIdx * 4;
                    float mergedCavityMeters = _nearGrid[rgba];
                    if (mergedCavityMeters >= 0.085f)
                        continue;

                    float relPx = (gx + 0.5f) * NearStepMeters;
                    if (!FindClosestOnSpline(relPx, relPz, spans, maxReachSq, out int segIdx, out float segT, out float distSq, out float offX, out float offZ, out float endDistMeters))
                        continue;

                    SplineSample sa = _splineSamples[segIdx];
                    SplineSample sb = segIdx + 1 < mCount ? _splineSamples[segIdx + 1] : sa;
                    float signedSide = offX * sa.RightX + offZ * sa.RightZ;
                    double sideShift = signedSide >= 0.0f ? 193.7 : 0.0;

                    double worldTexelX = originXMeters + (gx + 0.5) * NearStepMeters;
                    float dist = MathF.Sqrt(distSq);
                    float nEdge = SampleMultiScaleFbm(worldTexelX + sideShift, worldTexelZ - sideShift * 0.6, 2.8, 1.35, 0.65, 0.56f, 0.30f, 0.14f, 0.0);
                    float warpedDist = MathF.Max(0.0f, dist + fluffyWarpAmp * 1.12f * nEdge);
                    if (warpedDist <= shoulderStartMeters)
                        continue;

                    float nPillow = SampleMultiScaleFbm(worldTexelX + sideShift, worldTexelZ - sideShift * 0.7, 2.8, 1.30, 0.62, 0.58f, 0.28f, 0.14f, 41.7);
                    float nPillowW = SampleMultiScaleFbm(worldTexelX + sideShift * 0.5, worldTexelZ + sideShift * 0.4, 2.6, 1.25, 0.60, 0.58f, 0.28f, 0.14f, 73.1);
                    float shoulderWidthMeters = Math.Clamp(0.84f * fluffyBermWScale * (0.72f + 0.56f * (nPillowW * 0.5f + 0.5f)), 0.65f, 1.85f);
                    float shoulderEndMeters = shoulderStartMeters + shoulderWidthMeters;
                    if (warpedDist >= shoulderEndMeters)
                        continue;

                    float baseDepth = Math.Clamp(GodotMath.Lerp(sa.DepthMeters, sb.DepthMeters, segT), 0.08f, 0.85f);
                    float shoulderPeakMeters = shoulderStartMeters + shoulderWidthMeters * 0.34f;
                    float rise = GodotMath.SmoothStep01(shoulderStartMeters, shoulderPeakMeters, warpedDist);
                    float fall = 1.0f - GodotMath.SmoothStep01(shoulderPeakMeters, shoulderEndMeters, warpedDist);
                    float endCapFade = 1.0f - GodotMath.SmoothStep01(0.18f, 0.68f, endDistMeters);
                    float trenchSuppress = 1.0f - GodotMath.SmoothStep01(0.015f, 0.065f, mergedCavityMeters);
                    float pillowHeightMod = GodotMath.Lerp(0.15f, 1.40f, GodotMath.SmoothStep01(-0.55f, 0.65f, nPillow));
                    float bermTargetMeters = fluffyBermHeightMeters * 1.15f * Math.Clamp(baseDepth / 0.52f, 0.65f, 1.25f);
                    float lipMeters = MathF.Min(0.24f, bermTargetMeters * rise * fall * endCapFade * trenchSuppress * pillowHeightMod);
                    if (lipMeters <= 0.0005f)
                        continue;

                    if (lipMeters > _nearGrid[rgba + 1])
                        _nearGrid[rgba + 1] = lipMeters;
                    _nearRegimeMask[texIdx] |= RegimeMaskFluffy;
                    dirty.IncludePoint(gx, gz);
                }
            }
        }
    }

    private void StampFluffyPreBlurAlcoves(int nearCount, double originXMeters, double originZMeters, float pocketDepthMeters, ref DirtyRect dirty)
    {
        float warpAmp = MathF.Max(0.0f, Tuning.FluffyEdgeWarpM) * 0.45f;

        for (int i = 0; i < nearCount; i++)
        {
            StampMeta meta = _workMeta[i];
            if (meta.Regime != TrackRegime.Fluffy || meta.DepthMeters <= 0.05f)
                continue;

            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            double worldX = meta.WorldXMeters;
            double worldZ = meta.WorldZMeters;
            int p = _workPrevLink[i];
            int n = _workNextLink[i];
            if (p >= 0 && n >= 0)
            {
                double midX = 0.5 * (_workMeta[p].WorldXMeters + _workMeta[n].WorldXMeters);
                double midZ = 0.5 * (_workMeta[p].WorldZMeters + _workMeta[n].WorldZMeters);
                worldX = worldX * 0.72 + midX * 0.28;
                worldZ = worldZ * 0.72 + midZ * 0.28;
            }

            float relX = (float)(worldX - originXMeters);
            float relZ = (float)(worldZ - originZMeters);
            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float fwdX = -MathF.Sin(yaw);
            float fwdZ = -MathF.Cos(yaw);
            float rightX = MathF.Cos(yaw);
            float rightZ = -MathF.Sin(yaw);

            uint stampHash = GodotMath.HashGridCoords2D((int)Math.Round(meta.WorldXMeters * 50.0), (int)Math.Round(meta.WorldZMeters * 50.0), 0x9E3779B9u);
            float uDepth = GodotMath.HashUnit(stampHash ^ 0x517CC1B7u);
            float halfW = 0.30f * GodotMath.Lerp(0.86f, 1.16f, GodotMath.HashUnit(stampHash ^ 0x9E3779B9u));
            float halfL = 0.35f * GodotMath.Lerp(0.88f, 1.18f, GodotMath.HashUnit(stampHash ^ 0x85EBCA6Bu));
            float invHalfW = 1.0f / halfW;
            float invHalfL = 1.0f / halfL;
            float extraMeters = pocketDepthMeters * GodotMath.Lerp(0.68f, 1.28f, uDepth);

            float extL = halfL * 1.40f + warpAmp + NearStepMeters;
            float extW = halfW * 1.40f + warpAmp + NearStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            if (!TryComputeGridBounds(
                (int)MathF.Floor((relX - halfBoxX) * NearInvStepMeters),
                (int)MathF.Ceiling((relX + halfBoxX) * NearInvStepMeters),
                (int)MathF.Floor((relZ - halfBoxZ) * NearInvStepMeters),
                (int)MathF.Ceiling((relZ + halfBoxZ) * NearInvStepMeters),
                NearTextureSize,
                out int minX, out int maxX, out int minZ, out int maxZ))
            {
                continue;
            }

            dirty.IncludeBounds(minX, minZ, maxX, maxZ);
            float maxAlcoveDepthMeters = MathF.Min(0.95f, meta.DepthMeters * 1.22f);

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * NearStepMeters - relZ;
                double worldTexelZ = originZMeters + (gz + 0.5) * NearStepMeters;
                int row = gz * NearTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    int texIdx = row + gx;
                    if ((_nearRegimeMask[texIdx] & RegimeMaskCohesive) != 0)
                        continue;

                    float dx = (gx + 0.5f) * NearStepMeters - relX;
                    double worldTexelX = originXMeters + (gx + 0.5) * NearStepMeters;
                    float uFwd = dx * fwdX + dz * fwdZ;
                    float uRight = dx * rightX + dz * rightZ;
                    if (warpAmp > 0.0001f)
                    {
                        uRight += warpAmp * SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.4, 0.65, 0.32, 0.55f, 0.30f, 0.15f, 5.1);
                        uFwd += warpAmp * SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.4, 0.65, 0.32, 0.55f, 0.30f, 0.15f, 29.7);
                    }

                    float nx = uRight * invHalfW;
                    float ny = uFwd * invHalfL;
                    float r = MathF.Sqrt(nx * nx + ny * ny);
                    if (r >= 1.35f)
                        continue;

                    int rgba = texIdx * 4;
                    float prevCavityMeters = _nearGrid[rgba];
                    if (prevCavityMeters <= 0.03f)
                        continue;

                    float alcoveProfile = 1.0f - GodotMath.SmoothStep01(0.06f, 1.35f, r);
                    alcoveProfile *= MathF.Sqrt(alcoveProfile);
                    float floorMask = GodotMath.SmoothStep01(0.03f, 0.18f, prevCavityMeters);
                    float targetCavityMeters = MathF.Min(maxAlcoveDepthMeters, prevCavityMeters + extraMeters * alcoveProfile * floorMask);
                    if (targetCavityMeters > prevCavityMeters)
                    {
                        _nearGrid[rgba] = targetCavityMeters;
                        _nearGrid[rgba + 1] *= 1.0f - alcoveProfile * floorMask * 0.70f;
                    }
                }
            }
        }
    }

    private void StampSideSlopeBootTreads(int nearCount, double originXMeters, double originZMeters, ref DirtyRect dirty)
    {
        const float SoleHalfLengthMeters = 0.155f;
        const float ForefootHalfWidthMeters = 0.068f;
        float baseTreadDepthMeters = Math.Clamp(Tuning.BenchPocketDepthM, 0.0f, 0.16f);
        if (baseTreadDepthMeters <= 0.0005f)
            return;

        byte protectedMask = RegimeMaskCohesive | RegimeMaskFluffy;

        for (int i = 0; i < nearCount; i++)
        {
            StampMeta meta = _workMeta[i];
            if (meta.Regime != TrackRegime.SideSlopeBench || meta.DepthMeters <= 0.02f)
                continue;

            SnowTrackStamp stamp = _nearScratchStamps[_nearOrderIndices[i]];
            float fwdX, fwdZ;
            int p = _workPrevLink[i];
            int n = _workNextLink[i];
            if (p >= 0 && n >= 0)
            {
                float tx = (float)(_workMeta[n].WorldXMeters - _workMeta[p].WorldXMeters);
                float tz = (float)(_workMeta[n].WorldZMeters - _workMeta[p].WorldZMeters);
                float len = MathF.Sqrt(tx * tx + tz * tz);
                if (len > 1e-4f)
                {
                    fwdX = tx / len;
                    fwdZ = tz / len;
                }
                else
                {
                    float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
                    fwdX = -MathF.Sin(yaw);
                    fwdZ = -MathF.Cos(yaw);
                }
            }
            else
            {
                float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
                fwdX = -MathF.Sin(yaw);
                fwdZ = -MathF.Cos(yaw);
            }

            uint stampHash = GodotMath.HashGridCoords2D((int)Math.Round(meta.WorldXMeters * 50.0), (int)Math.Round(meta.WorldZMeters * 50.0), 0x9E3779B9u);
            float uDepth = GodotMath.HashUnit(stampHash ^ 0x517CC1B7u);
            float latSign = stamp.IsRightFoot ? 1.0f : -1.0f;
            float uLatShift = (GodotMath.HashUnit(stampHash ^ 0x9E3779B9u) - 0.5f) * 0.095f + latSign * 0.024f;
            float uYawJitter = (p >= 0 && n >= 0) ? (GodotMath.HashUnit(stampHash ^ 0x3C6EF372u) - 0.5f) * 0.45f : 0.0f;
            float cosJ = MathF.Cos(uYawJitter);
            float sinJ = MathF.Sin(uYawJitter);
            float jFwdX = fwdX * cosJ - fwdZ * sinJ;
            float jFwdZ = fwdX * sinJ + fwdZ * cosJ;
            fwdX = jFwdX;
            fwdZ = jFwdZ;
            float rightX = -fwdZ;
            float rightZ = fwdX;

            float relX = (float)(meta.WorldXMeters - originXMeters);
            float relZ = (float)(meta.WorldZMeters - originZMeters);
            float benchDepthMeters = Math.Clamp(meta.DepthMeters, 0.08f, 0.36f);
            float pHalfW = ForefootHalfWidthMeters * GodotMath.Lerp(0.94f, 1.08f, GodotMath.HashUnit(stampHash ^ 0x85EBCA6Bu));
            float pHalfL = SoleHalfLengthMeters * GodotMath.Lerp(0.94f, 1.06f, GodotMath.HashUnit(stampHash ^ 0xC2B2AE35u));
            float invPHalfW = 1.0f / pHalfW;
            float invPHalfL = 1.0f / pHalfL;
            float treadExtraMeters = baseTreadDepthMeters * GodotMath.Lerp(0.84f, 1.16f, uDepth) * meta.SteepnessT;

            float extL = pHalfL * 1.65f + NearStepMeters;
            float extW = pHalfW * 1.75f + NearStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            if (TryComputeGridBounds(
                (int)MathF.Floor((relX - halfBoxX) * NearInvStepMeters),
                (int)MathF.Ceiling((relX + halfBoxX) * NearInvStepMeters),
                (int)MathF.Floor((relZ - halfBoxZ) * NearInvStepMeters),
                (int)MathF.Ceiling((relZ + halfBoxZ) * NearInvStepMeters),
                NearTextureSize,
                out int minX, out int maxX, out int minZ, out int maxZ))
            {
                dirty.IncludeBounds(minX, minZ, maxX, maxZ);

                for (int gz = minZ; gz <= maxZ; gz++)
                {
                    float dz = (gz + 0.5f) * NearStepMeters - relZ;
                    double worldTexelZ = originZMeters + (gz + 0.5) * NearStepMeters;
                    int row = gz * NearTextureSize;
                    for (int gx = minX; gx <= maxX; gx++)
                    {
                        int texIdx = row + gx;
                        if ((_nearRegimeMask[texIdx] & protectedMask) != 0)
                            continue;

                        float dx = (gx + 0.5f) * NearStepMeters - relX;
                        float dotDown = dx * meta.DownX + dz * meta.DownZ;
                        float wallGuard = GodotMath.SmoothStep01(-0.21f, -0.07f, dotDown);
                        if (wallGuard <= 0.005f)
                            continue;

                        double worldTexelX = originXMeters + (gx + 0.5) * NearStepMeters;
                        float wobble = 0.017f * GodotMath.SampleLayeredNoiseSigned(worldTexelX * 5.2, worldTexelZ * 5.2, 0x9E3779B9u, 3);
                        float uFwd = dx * fwdX + dz * fwdZ + wobble * 0.65f;
                        float uRight = (dx * rightX + dz * rightZ + uLatShift + wobble) * latSign;
                        float nx = uRight * invPHalfW;
                        float ny = uFwd * invPHalfL;
                        if (MathF.Abs(ny) > 1.55f || MathF.Abs(nx) > 1.65f)
                            continue;

                        float archD = (ny + 0.12f) / 0.28f;
                        float archPinch = 0.30f * MathF.Exp(-archD * archD);
                        float heelTaper = 0.185f * GodotMath.SmoothStep01(-0.10f, -0.58f, ny);
                        float toeTaper = 0.14f * GodotMath.SmoothStep01(0.58f, 1.02f, ny);
                        float soleHalfWNorm = MathF.Max(0.45f, 1.0f - archPinch - heelTaper - toeTaper);

                        float shiftD = (ny + 0.12f) / 0.32f;
                        float centerShift = 0.08f * MathF.Exp(-shiftD * shiftD) - 0.04f * GodotMath.SmoothStep01(0.18f, 0.85f, ny);
                        float ex = (nx - centerShift) / soleHalfWNorm;
                        float ny2 = ny * ny;
                        float rSole = MathF.Sqrt(ex * ex + ny2 * (0.68f + 0.32f * ny2));
                        if (rSole >= 1.58f)
                            continue;

                        int rgba = texIdx * 4;
                        float prevCavityMeters = _nearGrid[rgba];
                        if (prevCavityMeters <= 0.020f)
                            continue;

                        float floorGuard = GodotMath.SmoothStep01(0.020f, 0.065f, prevCavityMeters);
                        float soleProfile = rSole < 1.06f ? (1.0f - GodotMath.SmoothStep01(0.66f, 1.04f, rSole)) : 0.0f;
                        if (soleProfile > 0.002f)
                        {
                            float lugRipple = 0.075f * MathF.Sin(ny * 16.0f) * (1.0f - GodotMath.SmoothStep01(0.72f, 0.96f, rSole));
                            float cupMod = 1.0f - 0.10f * MathF.Exp(-archD * archD) + 0.06f * GodotMath.SmoothStep01(0.20f, 0.65f, MathF.Abs(ny)) + lugRipple;
                            float slopeDeltaMeters = meta.GxSlope * dx + meta.GzSlope * dz;
                            float maxExitCutMeters = MathF.Max(0.0f, benchDepthMeters + 0.04f + treadExtraMeters * 1.12f + slopeDeltaMeters);
                            float treadWeight = soleProfile * wallGuard * floorGuard;
                            float targetCavityMeters = MathF.Min(maxExitCutMeters, prevCavityMeters + treadExtraMeters * cupMod * treadWeight);
                            if (targetCavityMeters > prevCavityMeters)
                            {
                                _nearGrid[rgba] = MathF.Min(0.74f, targetCavityMeters);
                                _nearGrid[rgba + 1] *= 1.0f - treadWeight * 0.78f;
                                float crispEdge = 0.90f * treadWeight;
                                if (crispEdge > _nearGrid[rgba + 2]) _nearGrid[rgba + 2] = crispEdge;
                            }
                        }

                        if (rSole > 0.90f && rSole < 1.58f && soleProfile < 0.28f)
                        {
                            float collarProf = GodotMath.SmoothStep01(0.90f, 1.15f, rSole) * (1.0f - GodotMath.SmoothStep01(1.15f, 1.58f, rSole));
                            float downFrontBias = MathF.Max(GodotMath.SmoothStep01(-0.02f, 0.10f, dotDown), GodotMath.SmoothStep01(0.10f, 0.85f, ny) * 0.85f);
                            float collarFbm = GodotMath.SampleLayeredNoiseSigned(worldTexelX * 6.5 + 13.1, worldTexelZ * 6.5 - 7.4, 0x9E3779B9u, 3);
                            float collarJag = 0.42f + 0.78f * GodotMath.SmoothStep01(-0.45f, 0.55f, collarFbm);
                            float collarMeters = 0.036f * collarProf * collarJag * (0.35f + 0.65f * downFrontBias) * wallGuard * floorGuard;
                            if (collarMeters > _nearGrid[rgba + 1]) _nearGrid[rgba + 1] = collarMeters;
                            float collarSharp = 0.88f * collarProf * wallGuard * floorGuard;
                            if (collarSharp > _nearGrid[rgba + 2]) _nearGrid[rgba + 2] = collarSharp;
                        }
                    }
                }
            }

            // Light trampled scuff connecting consecutive bench prints.
            if (n >= 0 && _workMeta[n].Regime == TrackRegime.SideSlopeBench)
            {
                StampMeta nextMeta = _workMeta[n];
                float relBX = (float)(nextMeta.WorldXMeters - originXMeters);
                float relBZ = (float)(nextMeta.WorldZMeters - originZMeters);
                float segDx = relBX - relX;
                float segDz = relBZ - relZ;
                float segLen = MathF.Sqrt(segDx * segDx + segDz * segDz);
                if (segLen > 0.05f && segLen < 1.25f)
                {
                    const float scuffHalfW = 0.135f;
                    float scuffMargin = scuffHalfW + NearStepMeters;
                    if (!TryComputeGridBounds(
                        (int)MathF.Floor((MathF.Min(relX, relBX) - scuffMargin) * NearInvStepMeters),
                        (int)MathF.Ceiling((MathF.Max(relX, relBX) + scuffMargin) * NearInvStepMeters),
                        (int)MathF.Floor((MathF.Min(relZ, relBZ) - scuffMargin) * NearInvStepMeters),
                        (int)MathF.Ceiling((MathF.Max(relZ, relBZ) + scuffMargin) * NearInvStepMeters),
                        NearTextureSize,
                        out int sMinX, out int sMaxX, out int sMinZ, out int sMaxZ))
                    {
                        continue;
                    }
                    dirty.IncludeBounds(sMinX, sMinZ, sMaxX, sMaxZ);

                    float segDirX = segDx / segLen;
                    float segDirZ = segDz / segLen;
                    float perpX = -segDirZ;
                    float perpZ = segDirX;

                    for (int gz = sMinZ; gz <= sMaxZ; gz++)
                    {
                        float relPz = (gz + 0.5f) * NearStepMeters;
                        double worldTexelZ = originZMeters + (gz + 0.5) * NearStepMeters;
                        int row = gz * NearTextureSize;
                        for (int gx = sMinX; gx <= sMaxX; gx++)
                        {
                            int texIdx = row + gx;
                            if ((_nearRegimeMask[texIdx] & protectedMask) != 0)
                                continue;

                            float relPx = (gx + 0.5f) * NearStepMeters;
                            float px = relPx - relX;
                            float pz = relPz - relZ;
                            float alongMeters = px * segDirX + pz * segDirZ;
                            if (alongMeters < -0.04f || alongMeters > segLen + 0.04f)
                                continue;
                            float tSeg = Math.Clamp(alongMeters / segLen, 0.0f, 1.0f);
                            float offX = relPx - (relX + segDx * tSeg);
                            float offZ = relPz - (relZ + segDz * tSeg);
                            float latDist = MathF.Abs(offX * perpX + offZ * perpZ);
                            if (latDist >= scuffHalfW)
                                continue;

                            float dotDownS = offX * meta.DownX + offZ * meta.DownZ;
                            float wallGuardS = GodotMath.SmoothStep01(-0.18f, -0.05f, dotDownS);
                            if (wallGuardS <= 0.005f)
                                continue;

                            int rgba = texIdx * 4;
                            float prevCavityMeters = _nearGrid[rgba];
                            if (prevCavityMeters <= 0.025f)
                                continue;

                            double worldTexelX = originXMeters + (gx + 0.5) * NearStepMeters;
                            float churn = GodotMath.SampleLayeredNoiseSigned(worldTexelX * 7.8 + 4.3, worldTexelZ * 7.8 - 9.1, 0x9E3779B9u, 3);
                            float acrossProf = 1.0f - GodotMath.SmoothStep01(0.35f, 1.0f, latDist / scuffHalfW);
                            float floorGuardS = GodotMath.SmoothStep01(0.025f, 0.070f, prevCavityMeters);
                            float scuffDepthMeters = GodotMath.Lerp(0.018f, 0.038f, churn * 0.5f + 0.5f) * acrossProf * wallGuardS * floorGuardS;
                            float slopeDeltaMeters = meta.GxSlope * offX + meta.GzSlope * offZ;
                            float maxBenchScuffMeters = MathF.Min(0.74f, MathF.Max(0.0f, benchDepthMeters + 0.04f + treadExtraMeters * 0.52f + slopeDeltaMeters));
                            float targetCavityMeters = MathF.Min(maxBenchScuffMeters, prevCavityMeters + scuffDepthMeters);
                            if (targetCavityMeters > prevCavityMeters)
                            {
                                _nearGrid[rgba] = targetCavityMeters;
                                _nearGrid[rgba + 1] *= 1.0f - acrossProf * wallGuardS * 0.35f;
                                float scuffSharp = 0.65f * acrossProf * wallGuardS * floorGuardS;
                                if (scuffSharp > _nearGrid[rgba + 2]) _nearGrid[rgba + 2] = scuffSharp;
                            }
                        }
                    }
                }
            }
        }
    }

    private void ApplyFluffyInternalRidgeSlumpGuard(int minX, int minZ, int maxX, int maxZ)
    {
        int x0 = Math.Clamp(minX, 0, NearTextureSize - 1);
        int x1 = Math.Clamp(maxX, 0, NearTextureSize - 1);
        int z0 = Math.Clamp(minZ, 0, NearTextureSize - 1);
        int z1 = Math.Clamp(maxZ, 0, NearTextureSize - 1);

        for (int gz = z0; gz <= z1; gz++)
        {
            int row = gz * NearTextureSize;
            for (int gx = x0; gx <= x1; gx++)
            {
                int texIdx = row + gx;
                int rgba = texIdx * 4;
                float outR = _nearGrid[rgba];
                float outG = _nearGrid[rgba + 1];

                if ((_nearRegimeMask[texIdx] & RegimeMaskFluffy) != 0 && (_nearRegimeMask[texIdx] & RegimeMaskCohesive) == 0)
                {
                    float maxOpp = SampleOppositePairMinDepth(_nearGrid, NearTextureSize, gx, gz, rNear: 6, rFar: 12, farWeight: 0.90f);
                    if (maxOpp > 0.14f && outR < maxOpp - 0.04f)
                    {
                        float slumpT = GodotMath.SmoothStep01(0.14f, 0.38f, maxOpp) * GodotMath.SmoothStep01(0.04f, 0.28f, maxOpp - outR);
                        float targetR = MathF.Max(outR, maxOpp * 0.80f);
                        outR = GodotMath.Lerp(outR, targetR, slumpT * 0.72f);
                        outG *= 1.0f - slumpT * 0.85f;
                    }
                }

                int sIdx = texIdx * 2;
                _blurScratch[sIdx] = outR;
                _blurScratch[sIdx + 1] = outG;
            }
        }

        for (int gz = z0; gz <= z1; gz++)
        {
            int row = gz * NearTextureSize;
            for (int gx = x0; gx <= x1; gx++)
            {
                int texIdx = row + gx;
                int sIdx = texIdx * 2;
                int rgba = texIdx * 4;
                _nearGrid[rgba] = _blurScratch[sIdx];
                _nearGrid[rgba + 1] = _blurScratch[sIdx + 1];
            }
        }
    }

    private void ApplyCohesiveBridgePinchGuard(int minX, int minZ, int maxX, int maxZ)
    {
        int x0 = Math.Clamp(minX, 0, NearTextureSize - 1);
        int x1 = Math.Clamp(maxX, 0, NearTextureSize - 1);
        int z0 = Math.Clamp(minZ, 0, NearTextureSize - 1);
        int z1 = Math.Clamp(maxZ, 0, NearTextureSize - 1);

        for (int gz = z0; gz <= z1; gz++)
        {
            int row = gz * NearTextureSize;
            for (int gx = x0; gx <= x1; gx++)
            {
                int rgba = (row + gx) * 4;
                float g = _nearGrid[rgba + 1];
                if (g <= 0.015f)
                    continue;

                float maxOpp = SampleOppositePairMinDepth(_nearGrid, NearTextureSize, gx, gz, rNear: 5, rFar: 9, farWeight: 0.85f);
                if (maxOpp > 0.035f)
                {
                    float pinchT = GodotMath.SmoothStep01(0.035f, 0.24f, maxOpp);
                    float damped = g * GodotMath.Lerp(1.0f, 0.30f, pinchT);
                    float capMeters = GodotMath.Lerp(0.145f, 0.042f, pinchT);
                    _nearGrid[rgba + 1] = MathF.Min(damped, capMeters);
                }
            }
        }
    }
}
