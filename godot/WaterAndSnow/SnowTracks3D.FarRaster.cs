using System;
using System.Collections.Generic;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public sealed partial class SnowTracks3D
{
    private void RebuildFarDeformationGrid(Func<double, double, double>? sampleElevationMeters)
    {
        Array.Clear(_farGrid, 0, _farGrid.Length);

        double originXMeters = _farOriginWorldXMeters;
        double originZMeters = _farOriginWorldZMeters;

        SortStampIndicesByTime(_farScratchStamps, ref _farOrderIndices);
        int farCount = _farScratchStamps.Count;
        if (farCount == 0)
            return;

        ClassifyAndLinkStamps(_farScratchStamps, _farOrderIndices, farCount, sampleElevationMeters, linkFluffySameFoot: false);

        // FAR PASS 1: Cohesive / Dense Postholes — aligned with Near cohesive tuning scales for seamless 10 m handoff.
        float cohLenScale = MathF.Max(0.4f, Tuning.CohesiveLengthScale);
        float cohWidScale = MathF.Max(0.4f, Tuning.CohesiveWidthScale);
        float cohDragScale = MathF.Max(0.0f, Tuning.CohesiveDragScale);
        float cohRimScale = MathF.Max(0.0f, Tuning.CohesiveRimHeightScale);

        for (int i = 0; i < farCount; i++)
        {
            StampMeta meta = _workMeta[i];
            if (meta.Regime != TrackRegime.Cohesive)
                continue;
            float depthMeters = meta.DepthMeters;
            float rimMeters = meta.RimMeters;
            if (depthMeters <= 0.002f && rimMeters <= 0.001f)
                continue;

            SnowTrackStamp stamp = _farScratchStamps[_farOrderIndices[i]];
            float denseCleanT = meta.DenseCleanT;
            float depthExpandT = GodotMath.SmoothStep01(0.08f, 0.58f, depthMeters);
            float stampLenMeters = Math.Clamp((float)stamp.LengthMeters.Meters().ToDisplayDouble(), 0.24f, 0.45f);
            float stampWidMeters = Math.Clamp((float)stamp.WidthMeters.Meters().ToDisplayDouble(), 0.12f, 0.30f);
            float lengthMeters = Math.Clamp(stampLenMeters * GodotMath.Lerp(1.06f, 1.32f, depthExpandT) * cohLenScale, 0.14f, 0.90f);
            float widthMeters = Math.Clamp(stampWidMeters * GodotMath.Lerp(1.15f, 1.45f, depthExpandT) * GodotMath.Lerp(1.0f, 0.90f, denseCleanT) * cohWidScale, 0.10f, 0.65f);
            float sharpness = meta.Sharpness;
            float posthole = meta.Posthole;

            float yaw = (float)stamp.YawRadians.Radians().ToDisplayDouble();
            float sinY = MathF.Sin(yaw);
            float cosY = MathF.Cos(yaw);
            float fwdX = -sinY;
            float fwdZ = -cosY;
            float rightX = cosY;
            float rightZ = -sinY;

            float relX = (float)(meta.WorldXMeters - originXMeters);
            float relZ = (float)(meta.WorldZMeters - originZMeters);
            float uphillShiftMeters = 0.055f * GodotMath.SmoothStep01(0.18f, 0.45f, meta.SlopeMag);

            float halfL = lengthMeters * 0.5f;
            float halfW = widthMeters * 0.5f;
            float farHalfL = MathF.Max(halfL * 1.12f, 0.20f);
            float farHalfW = MathF.Max(halfW * 1.24f, 0.14f);
            float invFarHalfL = 1.0f / farHalfL;
            float invFarHalfW = 1.0f / farHalfW;

            bool hasDragCut = cohDragScale > 0.001f && (posthole > 0.12f || depthMeters > 0.06f);
            float deepDragT = GodotMath.SmoothStep01(0.06f, 0.65f, depthMeters);
            float exitScale = (posthole > 0.15f || depthMeters > 0.10f) ? GodotMath.SmoothStep01(0.10f, 0.45f, depthMeters) : 0.0f;
            float baseDragLen = GodotMath.Lerp(0.16f, 0.40f, deepDragT) * GodotMath.Lerp(1.0f, 0.82f, denseCleanT);
            float dragLenMeters = hasDragCut ? baseDragLen * Tuning.DragLenScale * cohDragScale : 0.0f;
            float baseDragFrac = GodotMath.Lerp(0.14f, 0.22f, deepDragT) * GodotMath.Lerp(1.0f, 0.78f, denseCleanT);
            float dragDepthFrac = MathF.Min(Tuning.DragDepthScale <= 1.0f ? 0.75f : 0.85f, baseDragFrac * Tuning.DragDepthScale * cohDragScale);
            float dragStartFwdMeters = 0.48f * farHalfL;
            float dragEndFwdMeters = hasDragCut
                ? MathF.Max(dragStartFwdMeters, MathF.Max(farHalfL * 1.45f * Tuning.DragLenScale * cohDragScale, dragLenMeters))
                : 0.0f;

            const float farOuterNorm = 1.48f;
            float extL = hasDragCut
                ? MathF.Max(farHalfL * farOuterNorm, dragEndFwdMeters + farHalfW * 0.8f) + uphillShiftMeters + FarStepMeters
                : farHalfL * farOuterNorm + uphillShiftMeters + FarStepMeters;
            float extW = farHalfW * farOuterNorm + uphillShiftMeters + FarStepMeters;
            float halfBoxX = MathF.Abs(fwdX) * extL + MathF.Abs(rightX) * extW;
            float halfBoxZ = MathF.Abs(fwdZ) * extL + MathF.Abs(rightZ) * extW;

            if (!TryComputeGridBounds(
                (int)MathF.Floor((relX - halfBoxX) * FarInvStepMeters),
                (int)MathF.Ceiling((relX + halfBoxX) * FarInvStepMeters),
                (int)MathF.Floor((relZ - halfBoxZ) * FarInvStepMeters),
                (int)MathF.Ceiling((relZ + halfBoxZ) * FarInvStepMeters),
                FarTextureSize,
                out int minX, out int maxX, out int minZ, out int maxZ))
            {
                continue;
            }

            const float wallInner = 0.38f;
            const float pitOuter = 1.08f;

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                float dz = (gz + 0.5f) * FarStepMeters - relZ;
                int row = gz * FarTextureSize;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    float dx = (gx + 0.5f) * FarStepMeters - relX;
                    float dxBench = dx + meta.DownX * uphillShiftMeters;
                    float dzBench = dz + meta.DownZ * uphillShiftMeters;
                    float uFwd = dxBench * fwdX + dzBench * fwdZ;
                    float uRight = dxBench * rightX + dzBench * rightZ;

                    float ny = uFwd * invFarHalfL;
                    float nx = uRight * invFarHalfW;
                    float r = MathF.Sqrt(nx * nx + ny * ny);

                    float benchCutMeters = MathF.Max(0.0f, depthMeters + meta.GxSlope * dx + meta.GzSlope * dz);
                    float pitProfile = r < farOuterNorm ? (1.0f - GodotMath.SmoothStep01(wallInner, pitOuter, r)) : 0.0f;
                    float rimProfile = r < farOuterNorm
                        ? GodotMath.SmoothStep01(0.88f, 1.14f, r) * (1.0f - GodotMath.SmoothStep01(1.14f, farOuterNorm, r))
                        : 0.0f;

                    float exitProfile = 0.0f;
                    if (hasDragCut && uFwd > dragStartFwdMeters && uFwd < dragEndFwdMeters)
                    {
                        float dragT = Math.Clamp((uFwd - dragStartFwdMeters) / MathF.Max(0.05f, dragEndFwdMeters - dragStartFwdMeters), 0.0f, 1.0f);
                        float dragHalfW = GodotMath.Lerp(0.92f, 0.68f, dragT) - 0.06f * denseCleanT;
                        float dragAbsNx = MathF.Abs(nx) / MathF.Max(0.32f, dragHalfW);
                        if (dragAbsNx < 1.60f)
                        {
                            float exitSteep = (1.0f - GodotMath.SmoothStep01(0.0f, 0.38f, dragT)) * exitScale;
                            float dragChannel = dragDepthFrac * (1.0f - GodotMath.SmoothStep01(0.45f, 1.0f, dragT)) * GodotMath.SmoothStep01(0.06f, 0.16f, depthMeters);
                            float dragCross = 1.0f - GodotMath.SmoothStep01(0.40f, 1.08f, dragAbsNx);
                            exitProfile = MathF.Max(exitSteep, dragChannel) * dragCross;
                        }
                    }

                    float combinedPit = MathF.Max(pitProfile, exitProfile);
                    if (combinedPit <= 0.0005f && rimProfile <= 0.0005f)
                        continue;

                    rimProfile *= 1.0f - GodotMath.SmoothStep01(0.05f, 0.24f, exitProfile);
                    float indentMeters = MathF.Min(1.10f, benchCutMeters * combinedPit);
                    float lipMeters = MathF.Min(0.16f, rimMeters * rimProfile * 0.76f * cohRimScale);
                    if (indentMeters <= 0.0005f && lipMeters <= 0.0005f)
                        continue;

                    MergeTrackTexel(
                        _farGrid, row + gx, indentMeters, lipMeters,
                        sharpness * MathF.Max(combinedPit, rimProfile),
                        posthole * combinedPit,
                        smoothMaxK: 0.045f, maxDepthMeters: 1.10f,
                        pitSuppressLoMeters: 0.004f, pitSuppressHiMeters: 0.025f, pitSuppressStrength: 0.92f);
                }
            }
        }

        // Same-foot connecting shin/boot drag capsule for deep cohesive stamps (>= 0.16 m) in Cascade 1.
        if (cohDragScale > 0.001f)
        {
            for (int ia = 0; ia < farCount; ia++)
            {
                if (_workMeta[ia].Regime != TrackRegime.Cohesive)
                    continue;
                int ib = _workSameFootNextLink[ia];
                if (ib < 0 || _workMeta[ib].Regime != TrackRegime.Cohesive)
                    continue;

                StampMeta metaA = _workMeta[ia];
                StampMeta metaB = _workMeta[ib];
                float avgDepth = 0.5f * (metaA.DepthMeters + metaB.DepthMeters);
                if (avgDepth < 0.16f)
                    continue;

                float relAX = (float)(metaA.WorldXMeters - originXMeters);
                float relAZ = (float)(metaA.WorldZMeters - originZMeters);
                float relBX = (float)(metaB.WorldXMeters - originXMeters);
                float relBZ = (float)(metaB.WorldZMeters - originZMeters);
                float segDx = relBX - relAX;
                float segDz = relBZ - relAZ;
                float segLen = MathF.Sqrt(segDx * segDx + segDz * segDz);
                if (segLen <= 0.35f || segLen >= 2.35f)
                    continue;

                const float capRadius = 0.13f;
                const float invCapRadius = 1.0f / capRadius;
                float outerMargin = capRadius * 1.65f + FarStepMeters;
                if (!TryComputeGridBounds(
                    (int)MathF.Floor((MathF.Min(relAX, relBX) - outerMargin) * FarInvStepMeters),
                    (int)MathF.Ceiling((MathF.Max(relAX, relBX) + outerMargin) * FarInvStepMeters),
                    (int)MathF.Floor((MathF.Min(relAZ, relBZ) - outerMargin) * FarInvStepMeters),
                    (int)MathF.Ceiling((MathF.Max(relAZ, relBZ) + outerMargin) * FarInvStepMeters),
                    FarTextureSize,
                    out int minX, out int maxX, out int minZ, out int maxZ))
                {
                    continue;
                }

                float segDirX = segDx / segLen;
                float segDirZ = segDz / segLen;
                float capDepth = avgDepth * GodotMath.Lerp(0.16f, 0.24f, GodotMath.SmoothStep01(0.16f, 0.60f, avgDepth)) * cohDragScale;
                float avgSharpness = 0.5f * (metaA.Sharpness + metaB.Sharpness);
                float avgPosthole = 0.5f * (metaA.Posthole + metaB.Posthole);

                for (int gz = minZ; gz <= maxZ; gz++)
                {
                    float relPz = (gz + 0.5f) * FarStepMeters;
                    int row = gz * FarTextureSize;
                    for (int gx = minX; gx <= maxX; gx++)
                    {
                        float relPx = (gx + 0.5f) * FarStepMeters;
                        float px = relPx - relAX;
                        float pz = relPz - relAZ;
                        float alongMeters = px * segDirX + pz * segDirZ;
                        float tSeg = Math.Clamp(alongMeters / segLen, 0.0f, 1.0f);
                        float offX = relPx - (relAX + segDx * tSeg);
                        float offZ = relPz - (relAZ + segDz * tSeg);

                        float rNorm = MathF.Sqrt(offX * offX + offZ * offZ) * invCapRadius;
                        if (rNorm > 1.55f)
                            continue;
                        float pitProfile = rNorm < 1.15f ? (1.0f - GodotMath.SmoothStep01(0.34f, 1.15f, rNorm)) : 0.0f;
                        float indentMeters = capDepth * pitProfile;
                        if (indentMeters <= 0.0005f)
                            continue;

                        MergeTrackTexel(
                            _farGrid, row + gx, indentMeters, 0.0f,
                            avgSharpness * pitProfile * 0.65f,
                            avgPosthole * pitProfile,
                            smoothMaxK: 0.045f, maxDepthMeters: 1.10f,
                            pitSuppressLoMeters: 0.004f, pitSuppressHiMeters: 0.025f, pitSuppressStrength: 0.94f);
                    }
                }
            }
        }

        // FAR PASS 2: Fluffy Powder Continuous Smoothed 0.25 m Spline Trough
        DirtyRect farFluffyDirty = DirtyRect.CreateEmpty(FarTextureSize);
        Array.Clear(_workVisited, 0, farCount);
        for (int start = 0; start < farCount; start++)
        {
            if (_workVisited[start] || _workMeta[start].Regime != TrackRegime.Fluffy || _workPrevLink[start] >= 0)
                continue;
            RasterizeFarFluffySplineChain(start, originXMeters, originZMeters, ref farFluffyDirty);
        }
        if (farFluffyDirty.HasDirty)
            BlurGridRG(_farGrid, FarTextureSize, farFluffyDirty.MinX, farFluffyDirty.MinZ, farFluffyDirty.MaxX, farFluffyDirty.MaxZ, 0.50f, 0.25f, 0.0f, passes: 1);

        // FAR PASS 3: Steep Side-Slope Continuous Smoothed 0.25 m Spline Traverse Bench
        DirtyRect farSlopeDirty = DirtyRect.CreateEmpty(FarTextureSize);
        var farCtx = new CascadeRasterContext(
            _farGrid, regimeMask: null, FarTextureSize, FarStepMeters,
            originXMeters, originZMeters, _farScratchStamps, _farOrderIndices, detailedNearMode: false);
        Array.Clear(_workVisited, 0, farCount);
        for (int start = 0; start < farCount; start++)
        {
            if (_workVisited[start] || _workMeta[start].Regime != TrackRegime.SideSlopeBench || _workPrevLink[start] >= 0)
                continue;
            RasterizeSideSlopeSplineChain(in farCtx, start, sampleElevationMeters, ref farSlopeDirty);
        }
    }

    private void RasterizeFarFluffySplineChain(int startIdx, double originXMeters, double originZMeters, ref DirtyRect dirty)
    {
        const float FarSampleSpacingMeters = 0.25f;
        CollectAndSmoothChain(startIdx, xySmoothPasses: 8, depthSmoothPasses: 4);
        float stanceHalfW = EstimateChainStanceHalfWidthMeters();
        BuildDenseCatmullRomSamples(_farScratchStamps, _farOrderIndices, originXMeters, originZMeters, sampleElevationMeters: null, sampleSlopePerPoint: false, FarSampleSpacingMeters);
        int mCount = _splineSamples.Count;
        if (mCount == 0)
            return;

        // Match the full two-leg powder trench half-width cleanly across the Cascade 0 -> Cascade 1 handoff.
        float bowlRadius = Math.Clamp(Tuning.FluffyRadiusM * Tuning.FluffyWidthScale, 0.22f, 0.60f);
        float capRadius = stanceHalfW * 0.92f + bowlRadius;
        float invCapRadius = 1.0f / capRadius;
        float wallInner = Math.Clamp(Tuning.FluffyWallInner, 0.16f, 0.72f);
        const float pitOuter = 1.32f;
        float fluffyWarpAmp = MathF.Max(0.0f, Tuning.FluffyEdgeWarpM);
        float fluffyBermWScale = MathF.Max(0.25f, Tuning.FluffyBermWidthScale);
        float fluffyBermHeightMeters = MathF.Max(0.0f, Tuning.FluffyBermHeightM);

        float maxShoulderWidthMeters = Math.Clamp(0.66f * fluffyBermWScale * 1.25f, 0.42f, 1.65f);
        float shoulderStartMeters = stanceHalfW + bowlRadius * 0.85f;
        float maxReachMeters = MathF.Max(capRadius * pitOuter, shoulderStartMeters + maxShoulderWidthMeters) + fluffyWarpAmp * 1.35f + FarStepMeters;
        float maxReachSq = maxReachMeters * maxReachMeters;

        int tileGridDim = FarTextureSize / TileSize;
        BinSplineCoarseSpans(maxReachMeters, FarTextureSize, FarStepMeters);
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
            int gx1 = Math.Min(FarTextureSize - 1, gx0 + TileSize - 1);
            int gz1 = Math.Min(FarTextureSize - 1, gz0 + TileSize - 1);

            for (int gz = gz0; gz <= gz1; gz++)
            {
                float relPz = (gz + 0.5f) * FarStepMeters;
                double worldTexelZ = originZMeters + (gz + 0.5) * FarStepMeters;
                int row = gz * FarTextureSize;

                for (int gx = gx0; gx <= gx1; gx++)
                {
                    float relPx = (gx + 0.5f) * FarStepMeters;
                    if (!FindClosestOnSpline(relPx, relPz, spans, maxReachSq, out int segIdx, out float segT, out float distSq, out float offX, out float offZ, out float endDistMeters))
                        continue;

                    double worldTexelX = originXMeters + (gx + 0.5) * FarStepMeters;
                    float dist = MathF.Sqrt(distSq);

                    float nEdge = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 3.8, 1.9, 0.95, 0.58f, 0.30f, 0.12f, 0.0);
                    float nAsym = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 3.4, 1.7, 0.85, 0.58f, 0.30f, 0.12f, 17.3);
                    float warpedDist = MathF.Max(0.0f, dist + fluffyWarpAmp * nEdge);
                    float rNorm = warpedDist * invCapRadius;

                    SplineSample sa = _splineSamples[segIdx];
                    SplineSample sb = segIdx + 1 < mCount ? _splineSamples[segIdx + 1] : sa;
                    float interpDepth = GodotMath.Lerp(sa.DepthMeters, sb.DepthMeters, segT);
                    float interpSharp = GodotMath.Lerp(sa.Sharpness, sb.Sharpness, segT);
                    float interpPost = GodotMath.Lerp(sa.Posthole, sb.Posthole, segT);
                    float baseDepth = Math.Clamp(interpDepth * 0.94f, 0.08f, 0.85f);

                    float pitProfile = 0.0f;
                    float indentMeters = 0.0f;
                    if (rNorm < pitOuter)
                    {
                        float uT = 1.0f - GodotMath.SmoothStep01(wallInner, pitOuter, rNorm);
                        pitProfile = MathF.Pow(uT, 0.85f);
                        float baseIndentMeters = baseDepth * (1.0f + 0.09f * nAsym) * pitProfile;
                        float bowlDeltaMeters = 0.0f;
                        if (rNorm < 1.15f)
                        {
                            float rightX = GodotMath.Lerp(sa.RightX, sb.RightX, segT);
                            float rightZ = GodotMath.Lerp(sa.RightZ, sb.RightZ, segT);
                            float latNorm = (offX * rightX + offZ * rightZ) * invCapRadius;
                            float bowlFbm = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.55, 0.78, 0.42, 0.58f, 0.32f, 0.10f, 59.3);
                            float sideBiasFbm = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 1.55, 0.78, 0.42, 0.62f, 0.30f, 0.08f, 103.7);
                            float sideRel = (latNorm - sideBiasFbm * 0.52f) / 0.46f;
                            float sideBowl = MathF.Exp(-sideRel * sideRel);
                            float bowlEnv = (1.0f - GodotMath.SmoothStep01(0.42f, 1.15f, rNorm)) * GodotMath.SmoothStep01(0.0f, 0.25f, pitProfile);
                            float interiorCore = 1.0f - GodotMath.SmoothStep01(0.18f, 0.88f, rNorm);
                            float depthScale = Math.Clamp(baseDepth / 0.52f, 0.65f, 1.25f);
                            bowlDeltaMeters = (0.11f * bowlFbm + 0.045f * (sideBowl - 0.36f) * (0.65f + 0.35f * bowlFbm)) * bowlEnv * depthScale
                                            + 0.035f * interiorCore * GodotMath.SmoothStep01(-0.20f, 0.65f, bowlFbm) * depthScale;
                        }
                        indentMeters = Math.Clamp(baseIndentMeters + bowlDeltaMeters, 0.0f, 0.95f);
                    }

                    float rimProfile = 0.0f;
                    float lipMeters = 0.0f;
                    if (fluffyBermHeightMeters > 0.0005f && warpedDist > shoulderStartMeters && pitProfile < 0.42f)
                    {
                        float nPillow = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 3.6, 1.8, 0.90, 0.58f, 0.30f, 0.12f, 41.7);
                        float nPillowW = SampleMultiScaleFbm(worldTexelX, worldTexelZ, 3.2, 1.6, 0.80, 0.60f, 0.28f, 0.12f, 73.1);
                        float shoulderWidthMeters = Math.Clamp(0.68f * fluffyBermWScale * (1.0f + 0.22f * nPillowW), 0.45f, 1.65f);
                        float shoulderEndMeters = shoulderStartMeters + shoulderWidthMeters;
                        if (warpedDist < shoulderEndMeters)
                        {
                            float shoulderPeakMeters = shoulderStartMeters + shoulderWidthMeters * 0.42f;
                            float rise = GodotMath.SmoothStep01(shoulderStartMeters, shoulderPeakMeters, warpedDist);
                            float fall = 1.0f - GodotMath.SmoothStep01(shoulderPeakMeters, shoulderEndMeters, warpedDist);
                            float troughSuppress = 1.0f - GodotMath.SmoothStep01(0.06f, 0.38f, pitProfile);
                            float endCapFade = 1.0f - GodotMath.SmoothStep01(0.18f, 0.68f, endDistMeters);
                            float pillowHeightMod = 0.72f + 0.42f * (nPillow * 0.5f + 0.5f) + 0.12f * (nPillow * nPillow);
                            rimProfile = rise * fall * troughSuppress * endCapFade;
                            float bankTargetMeters = fluffyBermHeightMeters * 0.98f * Math.Clamp(baseDepth / 0.50f, 0.65f, 1.20f);
                            lipMeters = MathF.Min(0.22f, bankTargetMeters * rimProfile * pillowHeightMod);
                        }
                    }

                    if (indentMeters <= 0.0005f && lipMeters <= 0.0005f)
                        continue;

                    float edgeFactor = MathF.Max(pitProfile, rimProfile);
                    MergeTrackTexel(
                        _farGrid, row + gx, indentMeters, lipMeters,
                        interpSharp * GodotMath.SmoothStep01(0.01f, 0.12f, edgeFactor) * 0.20f,
                        interpPost * pitProfile,
                        smoothMaxK: 0.0f, maxDepthMeters: 0.95f,
                        pitSuppressLoMeters: 0.05f, pitSuppressHiMeters: 0.20f, pitSuppressStrength: 0.96f);
                    dirty.IncludePoint(gx, gz);
                }
            }
        }
    }
}
