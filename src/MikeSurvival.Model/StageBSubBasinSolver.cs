using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Shared hydraulics, pond/tarn detection, distance-to-water EDT, and polyline finalizer for continuous 2 m
/// Stage B landscape evolution over natural ridgeline-bounded sub-basins solved on Vulkan GPU (<c>GpuStageBCompute</c>).
/// </summary>
public static class StageBSubBasinSolver
{
    private static readonly int[] Dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] Dz8 = { 0, 1, 1, 1, 0, -1, -1, -1 };

    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F0_20 = Fraction.Of(0.20);
    private static readonly Fraction F0_60 = Fraction.Of(0.60);
    private static readonly Fraction F1e_6 = Fraction.Of(1.0e-6);
    private static readonly Fraction FSqrt2 = Fraction.Of(1.4142135623730951);

    private static readonly Fraction[] MfdDistWeights =
    {
        F1, FSqrt2, F1, FSqrt2, F1, FSqrt2, F1, FSqrt2
    };

    private static readonly Meter M0_01 = Meter.Create(0.01);
    private static readonly Meter M0_02 = Meter.Create(0.02);
    private static readonly Meter M0_05 = Meter.Create(0.05);
    private static readonly Meter M0_10 = Meter.Create(0.10);
    private static readonly Meter M0_15 = Meter.Create(0.15);
    private static readonly Meter M0_20 = Meter.Create(0.20);
    private static readonly Meter M0_25 = Meter.Create(0.25);
    private static readonly Meter M0_30 = Meter.Create(0.30);
    private static readonly Meter M0_35 = Meter.Create(0.35);
    private static readonly Meter M0_50 = Meter.Create(0.50);
    private static readonly Meter M0_55 = Meter.Create(0.55);
    private static readonly Meter M0_75 = Meter.Create(0.75);
    private static readonly Meter M0_85 = Meter.Create(0.85);
    private static readonly Meter M1_5 = Meter.Create(1.5);
    private static readonly Meter M2_2 = Meter.Create(2.2);
    private static readonly Meter M2_5 = Meter.Create(2.5);
    private static readonly Meter M4_0 = Meter.Create(4.0);
    private static readonly Meter M6_0 = Meter.Create(6.0);
    private static readonly Meter M8_0 = Meter.Create(8.0);
    private static readonly Meter M9_5 = Meter.Create(9.5);
    private static readonly Meter M12_0 = Meter.Create(12.0);
    private static readonly Meter M14_0 = Meter.Create(14.0);
    private static readonly Meter M42_0 = Meter.Create(42.0);
    private static readonly Meter M100_0 = Meter.Create(100.0);

    private static readonly int[] SqDistToCellMm = BuildSqDistToCellMm();

    /// <summary>
    /// Scan radius (in cells) of the bankfull-conveyance bed pass: the half hydraulic-geometry width plus half a cell of
    /// the largest discharge any cell of this sub-basin can carry (all local bankfull runoff plus every upstream
    /// inflow), capped at <see cref="StageBPhysicsConstants.ChannelBedSearchRadiusCells"/>.
    /// </summary>
    public static int ComputeChannelBedSearchRadiusCells(StageBSubBasinInput input)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        DischargeM3PerSec qMax = input.Basin.TotalBankfullRunoffM3PerSec;
        foreach (KeyValuePair<UnifiedSubBasinId, DischargeM3PerSec> inflow in input.UpstreamBankfullOutflows)
            qMax += inflow.Value;
        Meter dx = StageBPhysicsConstants.CellSizeMeters;
        Fraction halfWidthM = StageBPhysicsConstants.HeyThorneWidthCoeff * qMax.CubicMetersPerSec().Sqrt() * F0_5;
        Fraction reachCells = (halfWidthM + dx.Meters() * F0_5) / dx.Meters();
        int radius = reachCells.FloorToInt() + 1;
        return Math.Clamp(radius, 1, StageBPhysicsConstants.ChannelBedSearchRadiusCells);
    }

    /// <summary>
    /// Shared finalization pipeline invoked by Vulkan GPU <c>GpuStageBCompute</c>.
    /// Runs one exact final D8 Priority-Flood + open-channel hydraulics pass on the solved 2 m surface,
    /// detects cirque tarns and enclosed ponds, computes multi-source EDT distance-to-water and hydrostatic
    /// gentle-river shoreline wetting, and extracts L3-bucketed <see cref="StreamReachSegment"/> polylines.
    /// </summary>
    public static StageBSubBasinOutput FinalizeFromSolvedFields(
        StageBSubBasinInput input,
        Meter[] surfaceElevLocalMeters,
        Meter[] regolithDepthMeters,
        Meter[] bedrockElevLocalMeters,
        Meter[] grainD50Meters,
        Fraction[] bedrockErodFactor,
        Fraction[] fractureWeakness,
        DischargeM3PerSec[] bankfullDischargeM3PerSec,
        Meter[] initialSurfaceLocalMeters,
        bool[] inBasinMask)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        if (surfaceElevLocalMeters is null) throw new ArgumentNullException(nameof(surfaceElevLocalMeters));
        if (regolithDepthMeters is null) throw new ArgumentNullException(nameof(regolithDepthMeters));
        if (bedrockElevLocalMeters is null) throw new ArgumentNullException(nameof(bedrockElevLocalMeters));
        if (grainD50Meters is null) throw new ArgumentNullException(nameof(grainD50Meters));
        if (bedrockErodFactor is null) throw new ArgumentNullException(nameof(bedrockErodFactor));
        if (fractureWeakness is null) throw new ArgumentNullException(nameof(fractureWeakness));
        if (bankfullDischargeM3PerSec is null) throw new ArgumentNullException(nameof(bankfullDischargeM3PerSec));
        if (initialSurfaceLocalMeters is null) throw new ArgumentNullException(nameof(initialSurfaceLocalMeters));
        if (inBasinMask is null) throw new ArgumentNullException(nameof(inBasinMask));

        UnifiedSubBasinDescriptor basin = input.Basin;
        VoronoiRockiesTerrain voronoi = input.Voronoi;
        int w = basin.GridWidth;
        int h = basin.GridHeight;
        int n = w * h;
        Meter dx = StageBPhysicsConstants.CellSizeMeters;
        AreaM2 cellArea = StageBPhysicsConstants.CellAreaM2;
        Meter valleyDatum = input.ValleyDatumAslMeters;

        // 1. Reconstruct pour-point throat & upstream inflows on final solved surface
        var isOutletBoundary = new bool[n];
        var isPourThroatCell = new bool[n];
        var outletFloor = new Meter[n];
        var inflowQ = new DischargeM3PerSec[n];

        for (int i = 0; i < n; i++)
        {
            if (!inBasinMask[i])
            {
                isOutletBoundary[i] = true;
                outletFloor[i] = surfaceElevLocalMeters[i];
            }
        }

        int[] pourThroatIndices = ConfigurePourPointThroat(
            w, h, basin.PourPointCellX, basin.PourPointCellZ,
            inBasinMask, surfaceElevLocalMeters, isOutletBoundary, isPourThroatCell, outletFloor);

        ConfigureUpstreamInflows(
            input, w, h, inBasinMask, isOutletBoundary, surfaceElevLocalMeters, inflowQ);

        // Compute local runoff & border ring
        var borderRingList = new List<int>(Math.Max(64, (w + h) * 4));
        var zSurfF = new Fraction[n];
        var outletFloorF = new Fraction[n];
        var qBankfullD8F = new Fraction[n];
        var rawCarveM = new Meter[n];
        SpeedMps runoffGainMps = StageBPhysicsConstants.AlpineRunoffRateMps - StageBPhysicsConstants.BaseRunoffRateMps;
        int inBasinCount = 0;

        for (int gz = 0; gz < h; gz++)
        {
            int row = gz * w;
            for (int gx = 0; gx < w; gx++)
            {
                int i = row + gx;
                zSurfF[i] = surfaceElevLocalMeters[i].Meters();
                outletFloorF[i] = outletFloor[i].Meters();
                if (inBasinMask[i])
                {
                    inBasinCount++;
                    rawCarveM[i] = Meter.Max(Meter.Zero, initialSurfaceLocalMeters[i] - surfaceElevLocalMeters[i]);
                    Meter effAsl = surfaceElevLocalMeters[i] + valleyDatum;
                    Fraction alpineT = ModelMath.SmoothStep(
                        StageBPhysicsConstants.AlpineElevLowAslMeters,
                        StageBPhysicsConstants.AlpineElevHighAslMeters,
                        effAsl);
                    SpeedMps rRate = StageBPhysicsConstants.BaseRunoffRateMps + runoffGainMps * alpineT;
                    DischargeM3PerSec locQ = DischargeM3PerSec.FromRunoff(rRate, cellArea) * StageBPhysicsConstants.BankfullFlowScaleFrac;
                    qBankfullD8F[i] = (locQ + inflowQ[i]).CubicMetersPerSec();
                    if (isOutletBoundary[i])
                        borderRingList.Add(i);
                }
                else if (HasInBasinNeighbor8(gx, gz, w, h, inBasinMask))
                {
                    borderRingList.Add(i);
                }
            }
        }
        int[] borderRingOutlets = borderRingList.ToArray();

        // 2. Final exact D8 Priority-Flood & accumulation on solved surface
        int pfCap = inBasinCount + borderRingOutlets.Length + 16;
        var filledF = new Fraction[n];
        var visited = new bool[n];
        var popOrder = new int[pfCap];
        var heap = new HeapNode[pfCap];
        Fraction pfEpsF = StageBPhysicsConstants.PriorityFloodEpsMeters.Meters();
        long worldGx0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L0, basin.OriginXMeters + dx * F0_5);
        long worldGz0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L0, basin.OriginZMeters + dx * F0_5);

        RunBasinPriorityFlood(
            w, h, worldGx0, worldGz0, pfEpsF,
            inBasinMask, isPourThroatCell, borderRingOutlets,
            zSurfF, outletFloorF,
            filledF, visited, popOrder, heap,
            out int popCount);

        Fraction dxF = dx.Meters();
        var dist8F = new Fraction[8];
        for (int d = 0; d < 8; d++)
            dist8F[d] = dxF * MfdDistWeights[d];

        var d8Rec = new int[n];
        Array.Fill(d8Rec, -1);
        var d8SlopeF = new Fraction[n];
        Fraction flatTolF = pfEpsF * Fraction.Of(4.0);
        Fraction flatDiffMinF = M0_01.Meters();

        for (int k = popCount - 1; k >= 0; k--)
        {
            int i = popOrder[k];
            if (isOutletBoundary[i]) continue;

            int cx = i % w;
            int cz = i / w;
            Fraction zc = filledF[i];
            bool onFlat = (zc - zSurfF[i]) > flatDiffMinF;
            Fraction bestSteepS = F0;
            int bSteepRec = -1;
            Fraction bestFlatS = F0;
            Fraction bestFlatBed = Fraction.Of(1.0e12);
            int bFlatRec = -1;

            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)w || (uint)nz >= (uint)h) continue;
                int nb = nz * w + nx;
                if (!visited[nb]) continue;
                Fraction drop = zc - filledF[nb];
                if (drop <= F0) continue;
                Fraction s = drop / dist8F[d];
                if (onFlat && drop <= flatTolF)
                {
                    Fraction nbBed = zSurfF[nb];
                    if (bFlatRec < 0 || nbBed < bestFlatBed || (nbBed == bestFlatBed && s > bestFlatS))
                    {
                        bestFlatBed = nbBed;
                        bestFlatS = s;
                        bFlatRec = nb;
                    }
                }
                else if (s > bestSteepS)
                {
                    bestSteepS = s;
                    bSteepRec = nb;
                }
            }

            int bRec = bSteepRec >= 0 ? bSteepRec : bFlatRec;
            d8Rec[i] = bRec;
            d8SlopeF[i] = bSteepRec >= 0 ? bestSteepS : bestFlatS;
            if (bRec >= 0)
                qBankfullD8F[bRec] += qBankfullD8F[i];
        }

        // Compute conserved PourPointBankfullOutflow across the pour-point throat + pour-point L3 border exits
        Fraction throatSumQ = F0;
        Fraction throatMaxQ = F0;
        for (int t = 0; t < pourThroatIndices.Length; t++)
        {
            int idx = pourThroatIndices[t];
            throatSumQ += qBankfullD8F[idx];
            Fraction bq = bankfullDischargeM3PerSec[idx].CubicMetersPerSec();
            if (bq > throatMaxQ) throatMaxQ = bq;
        }
        // Also capture any flow exiting the pour-point L3 cell directly into adjacent exterior boundary cells
        int ppL3MinX = Math.Max(0, basin.PourPointCellX - (UnifiedWatershedConstants.Cells2mPerL3 / 2) - 1);
        int ppL3MaxX = Math.Min(w - 1, basin.PourPointCellX + (UnifiedWatershedConstants.Cells2mPerL3 / 2) + 1);
        int ppL3MinZ = Math.Max(0, basin.PourPointCellZ - (UnifiedWatershedConstants.Cells2mPerL3 / 2) - 1);
        int ppL3MaxZ = Math.Min(h - 1, basin.PourPointCellZ + (UnifiedWatershedConstants.Cells2mPerL3 / 2) + 1);
        for (int gz = ppL3MinZ; gz <= ppL3MaxZ; gz++)
        {
            int row = gz * w;
            for (int gx = ppL3MinX; gx <= ppL3MaxX; gx++)
            {
                int idx = row + gx;
                if (isOutletBoundary[idx] && !isPourThroatCell[idx] && qBankfullD8F[idx] > F0)
                    throatSumQ += qBankfullD8F[idx];
            }
        }
        DischargeM3PerSec pourPointOutflow = DischargeM3PerSec.M3PerSec(Fraction.Max(throatSumQ, throatMaxQ));

        // Ensure BankfullDischargeM3PerSec carries positive discharge if caller passed empty/zero array
        for (int k = 0; k < popCount; k++)
        {
            int i = popOrder[k];
            if (inBasinMask[i] && bankfullDischargeM3PerSec[i] <= DischargeM3PerSec.Zero && qBankfullD8F[i] > F0)
                bankfullDischargeM3PerSec[i] = DischargeM3PerSec.M3PerSec(qBankfullD8F[i]);
        }

        // 3. Detect standing glacial cirque tarns (from Stage A Voronoi) and enclosed micro-basins
        var isStandingPond = new bool[n];
        var pondWaterY = new Meter[n];

        Parallel.For(0, h, gz =>
        {
            Meter wz = basin.CellCenterWorldZMeters(gz);
            int row = gz * w;
            for (int gx = 0; gx < w; gx++)
            {
                int i = row + gx;
                if (!inBasinMask[i]) continue;
                Meter wx = basin.CellCenterWorldXMeters(gx);
                if (voronoi.TrySampleCirqueTarnSurfaceAslMeters(wx, wz, out Meter tarnAsl, out _))
                {
                    Meter tarnLocal = tarnAsl - valleyDatum;
                    if (tarnLocal > surfaceElevLocalMeters[i] + M0_05)
                    {
                        isStandingPond[i] = true;
                        pondWaterY[i] = tarnLocal;
                    }
                }
            }
        });

        // 4. Trace connected thalwegs (qBaseD8 >= MinRillBaseQ = 0.022 m^3/s) & solve open-channel hydraulics
        Fraction invBf = F1 / StageBPhysicsConstants.BankfullFlowScaleFrac;
        Fraction minRillQF = StageBPhysicsConstants.MinRillBaseQM3PerSec.CubicMetersPerSec();

        var isThalweg = new bool[n];
        var thalwegInCount = new int[n];
        var thalwegQ = new DischargeM3PerSec[n];
        var thalwegWaterY = new Meter[n];
        var thalwegWidth = new Meter[n];
        var thalwegMeanDepth = new Meter[n];
        var thalwegCenterDepth = new Meter[n];
        var thalwegSpeed = new SpeedMps[n];
        var thalwegSlope = new ChannelSlope[n];
        var thalwegFroude = new FroudeNumber[n];
        var thalwegDirX = new Fraction[n];
        var thalwegDirZ = new Fraction[n];
        var chainDist = new Meter[n];
        var thalwegIndices = new List<int>(Math.Max(64, inBasinCount / 20));

        for (int k = popCount - 1; k >= 0; k--)
        {
            int i = popOrder[k];
            if (!inBasinMask[i]) continue;

            Fraction qBaseF = qBankfullD8F[i] * invBf;
            if (!isThalweg[i] && qBaseF < minRillQF) continue;

            int rec = d8Rec[i];
            // Defer headwater initiation past closed micro-pits (> 0.25 m below sill)
            if (!isThalweg[i] && !isStandingPond[i] && (filledF[i] - zSurfF[i]) > M0_25.Meters() && rec >= 0)
                continue;

            DischargeM3PerSec qb = DischargeM3PerSec.M3PerSec(Fraction.Max(minRillQF, qBaseF));
            isThalweg[i] = true;
            thalwegQ[i] = qb;
            thalwegIndices.Add(i);

            if (rec >= 0 && inBasinMask[rec])
            {
                isThalweg[rec] = true;
                thalwegInCount[rec]++;
            }

            ChannelSlope hydSlope = ChannelSlope.Max(StageBPhysicsConstants.MinHydSlope, ChannelSlope.Ratio(d8SlopeF[i]));
            HydrologyField.SolveOpenChannelHydraulics(
                qb, hydSlope,
                out Meter widthM, out Meter meanDepthM, out Meter centerDepthM,
                out SpeedMps speedMps, out _, out FroudeNumber froudeNum);

            Meter filledM = Meter.Meters(filledF[i]);
            // Provisional stage (replaced below by the continuity solve on the resolved cross-section).
            thalwegWaterY[i] = Meter.Max(surfaceElevLocalMeters[i] + centerDepthM, filledM + M0_02);
            thalwegWidth[i] = widthM;
            thalwegMeanDepth[i] = meanDepthM;
            thalwegCenterDepth[i] = centerDepthM;
            thalwegSpeed[i] = speedMps;
            thalwegSlope[i] = hydSlope;
            thalwegFroude[i] = froudeNum;

            if (rec >= 0)
            {
                int ix = i % w, iz = i / w;
                int rx = rec % w, rz = rec / w;
                Fraction ddx = Fraction.Of(rx - ix);
                Fraction ddz = Fraction.Of(rz - iz);
                Fraction dlen = (ddx * ddx + ddz * ddz).Sqrt();
                if (dlen > F1e_6)
                {
                    thalwegDirX[i] = ddx / dlen;
                    thalwegDirZ[i] = ddz / dlen;
                }
            }
            else if (thalwegInCount[i] > 0)
            {
                thalwegDirX[i] = F1;
                thalwegDirZ[i] = F0;
            }
        }

        // Water stage by continuity on the resolved cross-section (Q = V A): the stage whose wetted area on the actual
        // bilinear 2 m bed (the surface that play, DynamicWaterField and the watershed see) equals the hydraulic-geometry
        // section area W * D of the mean-annual discharge. A deeper-than-bankfull trench gets a lower stage, a shallow
        // reach a higher one; wetting of neighbors follows from eta > bed alone.
        Parallel.For(0, thalwegIndices.Count, t =>
        {
            int i = thalwegIndices[t];
            Meter areaStage = SolveCrossSectionStage(
                w, h, surfaceElevLocalMeters, i % w, i / w,
                thalwegDirX[i], thalwegDirZ[i], thalwegWidth[i], thalwegMeanDepth[i], thalwegCenterDepth[i]);
            thalwegWaterY[i] = Meter.Max(areaStage, Meter.Meters(filledF[i]) + M0_02);
        });

        // Monotonic WSE pass A (headwater -> outlet) + chain distance accumulation
        for (int k = popCount - 1; k >= 0; k--)
        {
            int i = popOrder[k];
            if (!isThalweg[i]) continue;
            if (isStandingPond[i] && thalwegWaterY[i] > pondWaterY[i])
                thalwegWaterY[i] = pondWaterY[i];
            int rec = d8Rec[i];
            if (rec >= 0 && isThalweg[rec])
            {
                if (thalwegWaterY[rec] > thalwegWaterY[i])
                    thalwegWaterY[rec] = Meter.Max(surfaceElevLocalMeters[rec] + M0_01, thalwegWaterY[i]);
                if (isStandingPond[rec] && thalwegWaterY[rec] > pondWaterY[rec])
                    thalwegWaterY[rec] = pondWaterY[rec];
                int ix = i % w, iz = i / w;
                int rx = rec % w, rz = rec / w;
                Fraction sx = Fraction.Of(rx - ix);
                Fraction sz = Fraction.Of(rz - iz);
                Meter segLen = dx * (sx * sx + sz * sz).Sqrt();
                if (chainDist[i] + segLen > chainDist[rec])
                    chainDist[rec] = chainDist[i] + segLen;
            }
        }

        // Monotonic WSE pass B (outlet -> headwater backwater floor)
        for (int k = 0; k < popCount; k++)
        {
            int i = popOrder[k];
            if (!isThalweg[i]) continue;
            int rec = d8Rec[i];
            if (rec >= 0 && isThalweg[rec] && thalwegWaterY[i] < thalwegWaterY[rec])
                thalwegWaterY[i] = thalwegWaterY[rec];
        }

        // Detect small enclosed eroded basins (> 0.35 m Priority-Flood ponding, < 2048 cells) along thalwegs
        DetectEnclosedLocalPonds(
            w, h, inBasinMask, isThalweg, surfaceElevLocalMeters, filledF, thalwegCenterDepth,
            isStandingPond, pondWaterY);

        // 5. Fast multi-source 2D EDT around thalweg cells (bounded to 16 m corridor -> touches only stream corridors!)
        var nearestThalwegIdx = new int[n];
        var distToThalwegM = new Meter[n];
        var corridorCells = new List<int>(Math.Max(256, thalwegIndices.Count * 12));
        ComputeBasinThalwegEdt(
            w, h, inBasinMask, isThalweg, thalwegIndices,
            thalwegWidth,
            nearestThalwegIdx, distToThalwegM, corridorCells);

        // 6. Populate continuous 2 m hydraulics arrays (single stage eta; wet iff eta > bed within the channel footprint)
        var outBaseQ = new DischargeM3PerSec[n];
        var outWaterY = new Meter[n];
        var outDepth = new Meter[n];
        var outHalfW = new Meter[n];
        var outDirX = new Fraction[n];
        var outDirZ = new Fraction[n];
        var outWet = new Fraction[n];
        var outCarve = new Meter[n];
        var outDistW = new Meter[n];
        var outSpeed = new SpeedMps[n];
        var outSlope = new ChannelSlope[n];
        var outFroude = new FroudeNumber[n];

        Parallel.For(0, n, i =>
        {
            outWaterY[i] = surfaceElevLocalMeters[i];
            outDistW[i] = M100_0;
        });

        Fraction wetCarveGate = Fraction.Of(0.05);
        // Cell footprint (half diagonal) bound: a cell can intersect the channel width only if its centre lies within
        // b + dx*sqrt(2)/2 of the axis cell centre.
        Meter cellHalfDiagM = dx * FSqrt2 * F0_5;

        Parallel.For(0, corridorCells.Count, ci =>
        {
            int c = corridorCells[ci];
            Meter zs = surfaceElevLocalMeters[c];
            int nt = nearestThalwegIdx[c];
            Meter dThalweg = distToThalwegM[c];
            Meter ntHalfW = nt >= 0 ? thalwegWidth[nt] * F0_5 : Meter.Zero;
            Meter dWater = nt >= 0 ? Meter.Max(Meter.Zero, dThalweg - ntHalfW) : M100_0;
            outDistW[c] = dWater;

            if (isStandingPond[c])
            {
                outBaseQ[c] = DischargeM3PerSec.Max(
                    StageBPhysicsConstants.MinRillBaseQM3PerSec,
                    isThalweg[c] ? thalwegQ[c] : (nt >= 0 ? thalwegQ[nt] : StageBPhysicsConstants.MinRillBaseQM3PerSec));
                outWaterY[c] = pondWaterY[c];
                outDepth[c] = Meter.Max(M0_01, pondWaterY[c] - zs);
                outHalfW[c] = M4_0;
                outWet[c] = F1;
                outDistW[c] = Meter.Zero;
                outCarve[c] = rawCarveM[c];
                return;
            }

            bool isTh = isThalweg[c];
            if (nt >= 0)
            {
                DischargeM3PerSec ntQ = isTh ? thalwegQ[c] : thalwegQ[nt];
                Meter candCellWy = isTh ? thalwegWaterY[c] : thalwegWaterY[nt];
                Meter rawD = candCellWy - zs;
                ChannelSlope ntSlope = isTh ? thalwegSlope[c] : thalwegSlope[nt];

                // One continuous stage eta: a cell is wet iff eta > bed and its footprint intersects the channel width.
                bool inChannelFootprint = dThalweg <= ntHalfW + cellHalfDiagM;
                if (isTh || (inChannelFootprint && rawD > Meter.Zero))
                {
                    outWaterY[c] = candCellWy;
                    outBaseQ[c] = ntQ;
                    outHalfW[c] = isTh ? thalwegWidth[c] * F0_5 : ntHalfW;
                    outDirX[c] = isTh ? thalwegDirX[c] : thalwegDirX[nt];
                    outDirZ[c] = isTh ? thalwegDirZ[c] : thalwegDirZ[nt];
                    outSpeed[c] = isTh ? thalwegSpeed[c] : thalwegSpeed[nt];
                    outSlope[c] = ntSlope;
                    outFroude[c] = isTh ? thalwegFroude[c] : thalwegFroude[nt];
                    outDepth[c] = Meter.Max(isTh ? M0_01 : Meter.Zero, rawD);
                    outWet[c] = F1;
                    outDistW[c] = Meter.Zero;
                }
                else if (dWater < M2_5)
                {
                    Meter dh = Meter.Max(Meter.Zero, zs - thalwegWaterY[nt]);
                    outWet[c] = ((F1 - ModelMath.SmoothStep(Meter.Zero, M0_85, dh))
                        * (F1 - ModelMath.SmoothStep(Meter.Zero, M2_5, dWater))
                        * StageBPhysicsConstants.MaxDryBankWetnessFrac).LimitTo(F0, StageBPhysicsConstants.MaxDryBankWetnessFrac);
                }

                Fraction corridorMask = F1 - ModelMath.SmoothStep(
                    Meter.Max(M4_0, ntHalfW + M2_5),
                    Meter.Max(M8_0, ntHalfW + M6_0),
                    dThalweg);
                if (thalwegQ[nt] >= StageBPhysicsConstants.CreekBaseQM3PerSec
                    && rawCarveM[c] >= M0_50 && dThalweg < M9_5 && zs <= thalwegWaterY[nt] + M0_55)
                {
                    Fraction benchMask = F1 - ModelMath.SmoothStep(M8_0, M9_5, dThalweg);
                    corridorMask = Fraction.Max(corridorMask, benchMask);
                }
                if (outWet[c] > wetCarveGate) corridorMask = F1;
                outCarve[c] = rawCarveM[c] * corridorMask;
            }
        });

        // Fill any standing cirque tarn cells outside stream corridors
        for (int i = 0; i < n; i++)
        {
            if (!isStandingPond[i] || outDepth[i] > Meter.Zero) continue;
            Meter d = Meter.Max(M0_01, pondWaterY[i] - surfaceElevLocalMeters[i]);
            outWaterY[i] = pondWaterY[i];
            outDepth[i] = d;
            outBaseQ[i] = StageBPhysicsConstants.MinRillBaseQM3PerSec;
            outHalfW[i] = M4_0;
            outWet[i] = F1;
            outDistW[i] = Meter.Zero;
        }

        // 8. Extract smoothed, collinear-merged StreamReachSegments and bucket by canonical L3 cell
        Dictionary<(long L3x, long L3z), StreamReachSegment[]> streamBuckets = ExtractStreamSegmentsBucketedByL3(
            basin, w, h, thalwegIndices, isThalweg, isStandingPond, d8Rec, thalwegInCount,
            thalwegQ, thalwegWaterY, thalwegWidth, thalwegMeanDepth, thalwegSpeed, thalwegFroude, chainDist);

        // 9. Record L3 cells with active fluvial discharge or mapped streams
        var activeL3Cells = new HashSet<(long L3x, long L3z)>(streamBuckets.Count + 16);
        foreach ((long L3x, long L3z) key in streamBuckets.Keys)
            activeL3Cells.Add(key);

        for (int ti = 0; ti < thalwegIndices.Count; ti++)
        {
            int idx = thalwegIndices[ti];
            Meter wx = basin.CellCenterWorldXMeters(idx % w);
            Meter wz = basin.CellCenterWorldZMeters(idx / w);
            activeL3Cells.Add((
                WorldGrid.WorldToCoordLong(WorldGridLevel.L3, wx),
                WorldGrid.WorldToCoordLong(WorldGridLevel.L3, wz)));
        }

        return new StageBSubBasinOutput(
            basin,
            valleyDatum,
            surfaceElevLocalMeters,
            regolithDepthMeters,
            bedrockElevLocalMeters,
            grainD50Meters,
            bedrockErodFactor,
            fractureWeakness,
            bankfullDischargeM3PerSec,
            inBasinMask,
            pourPointOutflow,
            outBaseQ,
            outWaterY,
            outDepth,
            outHalfW,
            outDirX,
            outDirZ,
            outWet,
            outCarve,
            outDistW,
            outSpeed,
            outSlope,
            outFroude,
            isStandingPond,
            isThalweg,
            streamBuckets,
            activeL3Cells);
    }

    /// <summary>
    /// Solves the water-surface elevation at a thalweg cell by continuity: the stage at which the wetted area of the
    /// resolved bilinear 2 m cross-section (taken perpendicular to the flow direction, contiguous around the thalweg)
    /// equals the hydraulic-geometry section area W * D of the discharge. Monotone bisection on stage; the search window
    /// is the channel half-width plus two cells, so a bed that cannot hold the area inside the window reports the
    /// window-limited stage rather than flooding beyond it.
    /// </summary>
    private static Meter SolveCrossSectionStage(
        int w,
        int h,
        Meter[] zSurf,
        int gx,
        int gz,
        Fraction dirX,
        Fraction dirZ,
        Meter widthMeters,
        Meter meanDepthMeters,
        Meter centerDepthMeters)
    {
        Fraction dxM = StageBPhysicsConstants.CellSizeMeters.Meters();
        Fraction invDx = F1 / dxM;
        Fraction len = (dirX * dirX + dirZ * dirZ).Sqrt();
        Fraction ux = len > F1e_6 ? dirX / len : F1;
        Fraction uz = len > F1e_6 ? dirZ / len : F0;
        Fraction nx = F0 - uz;   // lateral unit vector (cell space)
        Fraction nz = ux;

        Fraction target = widthMeters.Meters() * meanDepthMeters.Meters();
        Fraction halfWindow = widthMeters.Meters() * F0_5 + dxM * F2;
        Fraction dt = Fraction.Of(0.25);
        int k = (halfWindow / dt).FloorToInt() + 1;
        int ns = 2 * k + 1;

        var z = new Fraction[ns];
        Fraction zMin = Fraction.Of(1.0e12);
        int kMin = k;
        for (int s = 0; s < ns; s++)
        {
            Fraction t = dt * Fraction.Of(s - k);
            Fraction fx = Fraction.Of(gx) + nx * t * invDx;
            Fraction fz = Fraction.Of(gz) + nz * t * invDx;
            int x0 = Math.Clamp(fx.FloorToInt(), 0, w - 2);
            int z0 = Math.Clamp(fz.FloorToInt(), 0, h - 2);
            Fraction tx = (fx - Fraction.Of(x0)).Limit01();
            Fraction tz = (fz - Fraction.Of(z0)).Limit01();
            int i00 = z0 * w + x0;
            Fraction zz =
                zSurf[i00].Meters() * (F1 - tx) * (F1 - tz)
              + zSurf[i00 + 1].Meters() * tx * (F1 - tz)
              + zSurf[i00 + w].Meters() * (F1 - tx) * tz
              + zSurf[i00 + w + 1].Meters() * tx * tz;
            z[s] = zz;
            if (zz < zMin) { zMin = zz; kMin = s; }
        }

        Fraction AreaAt(Fraction stage)
        {
            Fraction area = F0;
            for (int s = kMin; s < ns && z[s] < stage; s++)
                area += (stage - z[s]) * dt;
            for (int s = kMin - 1; s >= 0 && z[s] < stage; s--)
                area += (stage - z[s]) * dt;
            return area;
        }

        Fraction lo = zMin;
        Fraction hi = zMin + centerDepthMeters.Meters() * F2 + Fraction.Of(0.05);
        for (int expand = 0; expand < 8 && AreaAt(hi) < target; expand++)
            hi = zMin + (hi - zMin) * F2;
        for (int iter = 0; iter < 32; iter++)
        {
            Fraction mid = (lo + hi) * F0_5;
            if (AreaAt(mid) < target) lo = mid; else hi = mid;
        }
        return Meter.Meters((lo + hi) * F0_5);
    }

    private static int[] ConfigurePourPointThroat(
        int w,
        int h,
        int pourCellX,
        int pourCellZ,
        bool[] inBasinMask,
        Meter[] zSurf,
        bool[] isOutletBoundary,
        bool[] isPourThroatCell,
        Meter[] outletFloor)
    {
        const int halfL3 = UnifiedWatershedConstants.Cells2mPerL3 / 2; // 13
        int sMinX = Math.Max(1, pourCellX - halfL3);
        int sMaxX = Math.Min(w - 2, pourCellX + halfL3);
        int sMinZ = Math.Max(1, pourCellZ - halfL3);
        int sMaxZ = Math.Min(h - 2, pourCellZ + halfL3);

        int bestIdx = -1;
        Meter bestZ = Meter.Create(1.0e12);
        for (int gz = sMinZ; gz <= sMaxZ; gz++)
        {
            int row = gz * w;
            for (int gx = sMinX; gx <= sMaxX; gx++)
            {
                int idx = row + gx;
                if (inBasinMask[idx] && zSurf[idx] < bestZ)
                {
                    bestZ = zSurf[idx];
                    bestIdx = idx;
                }
            }
        }

        if (bestIdx < 0)
        {
            int clampedX = Math.Clamp(pourCellX, 0, w - 1);
            int clampedZ = Math.Clamp(pourCellZ, 0, h - 1);
            bestIdx = clampedZ * w + clampedX;
            bestZ = zSurf[bestIdx];
        }

        int bx = bestIdx % w;
        int bz = bestIdx / w;
        Meter maxCollarZ = bestZ + M1_5;
        var throatList = new List<int>(32);

        for (int dz = -4; dz <= 4; dz++)
        {
            int nz = bz + dz;
            if ((uint)nz >= (uint)h) continue;
            int row = nz * w;
            for (int dx = -4; dx <= 4; dx++)
            {
                int nx = bx + dx;
                if ((uint)nx >= (uint)w) continue;
                int nb = row + nx;
                if (inBasinMask[nb] && zSurf[nb] <= maxCollarZ)
                {
                    isOutletBoundary[nb] = true;
                    isPourThroatCell[nb] = true;
                    outletFloor[nb] = zSurf[nb];
                    throatList.Add(nb);
                }
            }
        }

        if (throatList.Count == 0)
        {
            isOutletBoundary[bestIdx] = true;
            isPourThroatCell[bestIdx] = true;
            outletFloor[bestIdx] = zSurf[bestIdx];
            throatList.Add(bestIdx);
        }

        return throatList.ToArray();
    }

    private static void ConfigureUpstreamInflows(
        StageBSubBasinInput input,
        int w,
        int h,
        bool[] inBasinMask,
        bool[] isOutletBoundary,
        Meter[] zSurf,
        DischargeM3PerSec[] inflowQ)
    {
        UnifiedUpstreamEntryCell[] entries = input.Basin.UpstreamEntryCells;
        if (entries.Length == 0) return;

        const int searchRad = UnifiedWatershedConstants.Cells2mPerL3 / 2; // +/- 13 cells (+/- 26 m)
        for (int e = 0; e < entries.Length; e++)
        {
            UnifiedUpstreamEntryCell entry = entries[e];
            DischargeM3PerSec upQ;
            if (input.UpstreamBankfullOutflows.TryGetValue(entry.UpstreamId, out DischargeM3PerSec upstreamMeasured)
                && upstreamMeasured > DischargeM3PerSec.Zero)
            {
                upQ = upstreamMeasured;
            }
            else
            {
                Meter exM = input.Basin.CellCenterWorldXMeters(Math.Clamp(entry.CellX, 0, w - 1));
                Meter ezM = input.Basin.CellCenterWorldZMeters(Math.Clamp(entry.CellZ, 0, h - 1));
                upQ = input.Voronoi.SampleMeanAnnualDischargeM3PerSec(exM, ezM) * StageBPhysicsConstants.BankfullFlowScaleFrac;
            }

            if (upQ <= DischargeM3PerSec.Zero) continue;

            int minX = Math.Max(1, entry.CellX - searchRad);
            int maxX = Math.Min(w - 2, entry.CellX + searchRad);
            int minZ = Math.Max(1, entry.CellZ - searchRad);
            int maxZ = Math.Min(h - 2, entry.CellZ + searchRad);

            // Prefer interior InBasin cells not directly adjacent to an exterior outlet cell so water enters cleanly into the thalweg
            int bestInteriorIdx = -1;
            Meter bestInteriorZ = Meter.Create(1.0e12);
            int bestFallbackIdx = -1;
            Meter bestFallbackZ = Meter.Create(1.0e12);

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                int row = gz * w;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    int idx = row + gx;
                    if (!inBasinMask[idx] || isOutletBoundary[idx]) continue;
                    Meter z = zSurf[idx];
                    if (z < bestFallbackZ)
                    {
                        bestFallbackZ = z;
                        bestFallbackIdx = idx;
                    }
                    if (inBasinMask[idx - 1] && inBasinMask[idx + 1] && inBasinMask[idx - w] && inBasinMask[idx + w]
                        && z < bestInteriorZ)
                    {
                        bestInteriorZ = z;
                        bestInteriorIdx = idx;
                    }
                }
            }

            int chosen = bestInteriorIdx >= 0 ? bestInteriorIdx : bestFallbackIdx;
            if (chosen >= 0)
                inflowQ[chosen] += upQ;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasInBasinNeighbor8(int gx, int gz, int w, int h, bool[] inBasinMask)
    {
        for (int d = 0; d < 8; d++)
        {
            int nx = gx + Dx8[d];
            int nz = gz + Dz8[d];
            if ((uint)nx < (uint)w && (uint)nz < (uint)h && inBasinMask[nz * w + nx])
                return true;
        }
        return false;
    }

    private readonly struct HeapNode
    {
        public readonly Fraction Key;
        public readonly long Tie;
        public readonly int Idx;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public HeapNode(Fraction key, long tie, int idx)
        {
            Key = key;
            Tie = tie;
            Idx = idx;
        }
    }

    private static void RunBasinPriorityFlood(
        int w,
        int h,
        long worldGx0,
        long worldGz0,
        Fraction pfEpsF,
        bool[] inBasinMask,
        bool[] isPourThroatCell,
        int[] borderRingOutlets,
        Fraction[] zSurfF,
        Fraction[] outletFloorF,
        Fraction[] filledF,
        bool[] visited,
        int[] popOrder,
        HeapNode[] heap,
        out int popCount)
    {
        Array.Clear(visited, 0, visited.Length);
        int heapCount = 0;

        for (int b = 0; b < borderRingOutlets.Length; b++)
        {
            int i = borderRingOutlets[b];
            visited[i] = true;
            // Pour-point throat stays pinned to initial outletFloor; exterior ridgeline cells track live zSurfF
            Fraction fVal = isPourThroatCell[i]
                ? Fraction.Max(zSurfF[i], outletFloorF[i])
                : zSurfF[i];
            filledF[i] = fVal;
            int gx = i % w;
            int gz = i / w;
            long tie = ((worldGz0 + gz) << 32) | (uint)(worldGx0 + gx);
            HeapPush(heap, ref heapCount, new HeapNode(fVal, tie, i));
        }

        popCount = 0;
        while (heapCount > 0)
        {
            HeapNode curNode = HeapPop(heap, ref heapCount);
            int cur = curNode.Idx;
            Fraction curF = curNode.Key;
            popOrder[popCount++] = cur;
            int cx = cur % w;
            int cz = cur / w;
            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)w || (uint)nz >= (uint)h) continue;
                int nb = nz * w + nx;
                if (visited[nb] || !inBasinMask[nb]) continue;
                visited[nb] = true;
                Fraction minNext = curF + pfEpsF;
                Fraction zNb = zSurfF[nb];
                Fraction fn = zNb <= minNext ? minNext : zNb;
                filledF[nb] = fn;
                long tie = ((worldGz0 + nz) << 32) | (uint)(worldGx0 + nx);
                HeapPush(heap, ref heapCount, new HeapNode(fn, tie, nb));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void HeapPush(HeapNode[] heap, ref int count, HeapNode node)
    {
        int pos = count++;
        while (pos > 0)
        {
            int par = (pos - 1) >> 1;
            HeapNode pNode = heap[par];
            if (pNode.Key < node.Key || (pNode.Key == node.Key && pNode.Tie <= node.Tie)) break;
            heap[pos] = pNode;
            pos = par;
        }
        heap[pos] = node;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static HeapNode HeapPop(HeapNode[] heap, ref int count)
    {
        HeapNode top = heap[0];
        int last = --count;
        if (last <= 0) return top;
        HeapNode lastNode = heap[last];
        int pos = 0;
        while (true)
        {
            int left = (pos << 1) + 1;
            if (left >= count) break;
            int right = left + 1;
            int smallest = left;
            HeapNode sNode = heap[left];
            if (right < count)
            {
                HeapNode rNode = heap[right];
                if (rNode.Key < sNode.Key || (rNode.Key == sNode.Key && rNode.Tie < sNode.Tie))
                {
                    smallest = right;
                    sNode = rNode;
                }
            }
            if (sNode.Key > lastNode.Key || (sNode.Key == lastNode.Key && sNode.Tie >= lastNode.Tie)) break;
            heap[pos] = sNode;
            pos = smallest;
        }
        heap[pos] = lastNode;
        return top;
    }

    private static void DetectEnclosedLocalPonds(
        int w,
        int h,
        bool[] inBasinMask,
        bool[] isThalweg,
        Meter[] zSurf,
        Fraction[] filledF,
        Meter[] thalwegCenterDepth,
        bool[] isStandingPond,
        Meter[] pondWaterY)
    {
        int n = w * h;
        var checkedCell = new bool[n];
        var bfs = new Queue<int>(64);
        var members = new List<int>(64);
        Fraction minPondDiffF = M0_35.Meters();

        for (int i = 0; i < n; i++)
        {
            if (!isThalweg[i] || isStandingPond[i] || checkedCell[i]) continue;
            if ((filledF[i] - zSurf[i].Meters()) <= minPondDiffF) continue;

            Meter pondLevel = Meter.Meters(filledF[i]);
            checkedCell[i] = true;
            bfs.Clear();
            members.Clear();
            bfs.Enqueue(i);
            members.Add(i);
            bool enclosed = true;

            while (bfs.Count > 0)
            {
                int cur = bfs.Dequeue();
                int gx = cur % w;
                int gz = cur / w;
                for (int d = 0; d < 8; d++)
                {
                    int nx = gx + Dx8[d];
                    int nz = gz + Dz8[d];
                    if ((uint)nx >= (uint)w || (uint)nz >= (uint)h)
                    {
                        enclosed = false;
                        continue;
                    }
                    int nb = nz * w + nx;
                    if (!inBasinMask[nb])
                    {
                        if (zSurf[nb] < pondLevel - M0_10)
                            enclosed = false;
                        continue;
                    }
                    if (isStandingPond[nb])
                    {
                        if (pondWaterY[nb] < pondLevel - M0_10)
                            enclosed = false;
                        continue;
                    }
                    if (checkedCell[nb]) continue;
                    if (zSurf[nb] < pondLevel - M0_01)
                    {
                        checkedCell[nb] = true;
                        bfs.Enqueue(nb);
                        members.Add(nb);
                        if (members.Count >= 2048)
                            enclosed = false;
                    }
                }
            }

            if (!enclosed || members.Count >= 2048) continue;

            Meter maxPondDepth = Meter.Zero;
            Meter maxThCenterDepth = Meter.Zero;
            for (int m = 0; m < members.Count; m++)
            {
                int mc = members[m];
                Meter pd = pondLevel - zSurf[mc];
                if (pd > maxPondDepth) maxPondDepth = pd;
                if (isThalweg[mc] && thalwegCenterDepth[mc] > maxThCenterDepth)
                    maxThCenterDepth = thalwegCenterDepth[mc];
            }
            Meter minDepthFloor = members.Count < 144 ? M0_35 : Meter.Create(1.40);
            Meter deepBasinThreshold = Meter.Max(minDepthFloor, maxThCenterDepth * F2);
            if (maxPondDepth > deepBasinThreshold)
            {
                for (int m = 0; m < members.Count; m++)
                {
                    int mc = members[m];
                    if ((pondLevel - zSurf[mc]) >= M0_15)
                    {
                        isStandingPond[mc] = true;
                        pondWaterY[mc] = pondLevel;
                    }
                }
            }
        }
    }

    private static void ComputeBasinThalwegEdt(
        int w,
        int h,
        bool[] inBasinMask,
        bool[] isThalweg,
        List<int> thalwegIndices,
        Meter[] thalwegWidth,
        int[] nearestIdx,
        Meter[] distMeters,
        List<int> corridorCells)
    {
        int n = w * h;
        const int infMm = 1_000_000_000;
        // Corridor extent bounds the distance-to-water / bank-wetness / carve masks (<= 9.5 m); it never decides which
        // cells are wet (that is eta > bed inside the channel footprint, see FinalizeFromSolvedFields).
        const int maxCorridorEdgeMm = 16_000;
        int[] lut = SqDistToCellMm;
        int lutMaxSq = lut.Length - 1;
        Fraction halfWidthToMm = Fraction.Of(500.0);

        Array.Fill(nearestIdx, -1);
        var bestEdgeMm = new int[n];
        Array.Fill(bestEdgeMm, infMm);
        var bestDistMm = new int[n];
        Array.Fill(bestDistMm, -1);
        var inCorridor = new bool[n];
        var halfWMm = new int[n];
        var queue = new Queue<int>(Math.Max(64, thalwegIndices.Count * 2));

        for (int t = 0; t < thalwegIndices.Count; t++)
        {
            int c = thalwegIndices[t];
            int hwMm = (int)(thalwegWidth[c].Meters() * halfWidthToMm).RoundToLong();
            halfWMm[c] = hwMm;
            bestEdgeMm[c] = -hwMm;
            bestDistMm[c] = 0;
            nearestIdx[c] = c;
            inCorridor[c] = true;
            corridorCells.Add(c);
            queue.Enqueue(c);
        }

        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            int src = nearestIdx[cur];
            int sx = src % w;
            int sz = src / w;
            int srcHw = halfWMm[src];
            int cx = cur % w;
            int cz = cur / w;

            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)w || (uint)nz >= (uint)h) continue;
                int nb = nz * w + nx;
                if (!inBasinMask[nb] || isThalweg[nb]) continue;

                int dx0 = nx - sx;
                int dz0 = nz - sz;
                int d2 = dx0 * dx0 + dz0 * dz0;
                if (d2 > lutMaxSq) continue;
                int dThMm = lut[d2];
                int edgeMm = dThMm - srcHw;
                if (edgeMm > maxCorridorEdgeMm) continue;

                if (edgeMm < bestEdgeMm[nb])
                {
                    bestEdgeMm[nb] = edgeMm;
                    bestDistMm[nb] = dThMm;
                    nearestIdx[nb] = src;
                    if (!inCorridor[nb])
                    {
                        inCorridor[nb] = true;
                        corridorCells.Add(nb);
                    }
                    queue.Enqueue(nb);
                }
            }
        }

        Fraction mmToMeters = Fraction.Of(0.001);
        for (int ci = 0; ci < corridorCells.Count; ci++)
        {
            int c = corridorCells[ci];
            distMeters[c] = bestDistMm[c] >= 0 ? Meter.Meters(Fraction.Of(bestDistMm[c]) * mmToMeters) : M100_0;
        }
    }
    private static Dictionary<(long L3x, long L3z), StreamReachSegment[]> ExtractStreamSegmentsBucketedByL3(
        UnifiedSubBasinDescriptor basin,
        int w,
        int h,
        List<int> thalwegIndices,
        bool[] isThalweg,
        bool[] isStandingPond,
        int[] d8Rec,
        int[] thalwegInCount,
        DischargeM3PerSec[] thalwegQ,
        Meter[] thalwegWaterY,
        Meter[] thalwegWidth,
        Meter[] thalwegMeanDepth,
        SpeedMps[] thalwegSpeed,
        FroudeNumber[] thalwegFroude,
        Meter[] chainDist)
    {
        if (thalwegIndices.Count == 0)
            return new Dictionary<(long L3x, long L3z), StreamReachSegment[]>();

        int n = w * h;
        var uniquePrev = new int[n];
        Array.Fill(uniquePrev, -1);
        for (int t = 0; t < thalwegIndices.Count; t++)
        {
            int c = thalwegIndices[t];
            int rec = d8Rec[c];
            if (rec >= 0 && isThalweg[rec] && thalwegInCount[rec] == 1)
                uniquePrev[rec] = c;
        }

        // Smooth interior 1-in-1-out thalweg node positions slightly (<= 0.15 m shift) to remove 45 deg grid staircase
        var smoothX = new Dictionary<int, Meter>(thalwegIndices.Count);
        var smoothZ = new Dictionary<int, Meter>(thalwegIndices.Count);
        for (int t = 0; t < thalwegIndices.Count; t++)
        {
            int c = thalwegIndices[t];
            Meter cx = basin.CellCenterWorldXMeters(c % w);
            Meter cz = basin.CellCenterWorldZMeters(c / w);
            smoothX[c] = cx;
            smoothZ[c] = cz;
        }

        for (int t = 0; t < thalwegIndices.Count; t++)
        {
            int c = thalwegIndices[t];
            if (thalwegInCount[c] != 1) continue;
            int prev = uniquePrev[c];
            int next = d8Rec[c];
            if (prev < 0 || next < 0 || !isThalweg[next]) continue;

            Meter px = basin.CellCenterWorldXMeters(prev % w);
            Meter pz = basin.CellCenterWorldZMeters(prev / w);
            Meter cx = basin.CellCenterWorldXMeters(c % w);
            Meter cz = basin.CellCenterWorldZMeters(c / w);
            Meter nx = basin.CellCenterWorldXMeters(next % w);
            Meter nz = basin.CellCenterWorldZMeters(next / w);

            Fraction dxPN = (nx - px).Meters();
            Fraction dzPN = (nz - pz).Meters();
            Fraction spanLen = (dxPN * dxPN + dzPN * dzPN).Sqrt();
            Meter cornerDev = spanLen > F1e_6
                ? Meter.Meters(((cx - px).Meters() * dzPN - (cz - pz).Meters() * dxPN).Abs() / spanLen)
                : Meter.Zero;
            if (cornerDev <= M0_10)
            {
                Meter sx = px * F0_20 + cx * F0_60 + nx * F0_20;
                Meter sz = pz * F0_20 + cz * F0_60 + nz * F0_20;
                Fraction ox = (sx - cx).Meters();
                Fraction oz = (sz - cz).Meters();
                Meter mag = Meter.Meters((ox * ox + oz * oz).Sqrt());
                if (mag > M0_15)
                {
                    Fraction sc = M0_15 / mag;
                    sx = cx + Meter.Meters(ox * sc);
                    sz = cz + Meter.Meters(oz * sc);
                }
                smoothX[c] = sx;
                smoothZ[c] = sz;
            }
        }

        var bucketLists = new Dictionary<(long L3x, long L3z), List<StreamReachSegment>>(256);
        var emitted = new bool[n];
        var skipped = new List<int>(8);

        for (int t = 0; t < thalwegIndices.Count; t++)
        {
            int c = thalwegIndices[t];
            if (emitted[c]) continue;
            int rec0 = d8Rec[c];
            if (rec0 < 0 || !isThalweg[rec0]) continue;
            if (uniquePrev[c] >= 0 && thalwegInCount[c] == 1) continue;

            int cur = c;
            while (cur >= 0 && !emitted[cur])
            {
                int nxt = d8Rec[cur];
                if (nxt < 0 || !isThalweg[nxt]) break;

                int end = nxt;
                skipped.Clear();
                while (thalwegInCount[end] == 1 && !isStandingPond[end])
                {
                    int cand = d8Rec[end];
                    if (cand < 0 || !isThalweg[cand]) break;

                    Fraction cdx = (smoothX[cand] - smoothX[cur]).Meters();
                    Fraction cdz = (smoothZ[cand] - smoothZ[cur]).Meters();
                    Fraction clenSq = cdx * cdx + cdz * cdz;
                    Meter clen = Meter.Meters(clenSq.Sqrt());
                    if (clen > M8_0) break;

                    bool sagOk = true;
                    Fraction safeLen = Fraction.Max(F1e_6, clen.Meters());
                    Fraction safeLenSq = Fraction.Max(F1e_6, clenSq);
                    Fraction ux = cdx / safeLen;
                    Fraction uz = cdz / safeLen;
                    Meter dWy = thalwegWaterY[cand] - thalwegWaterY[cur];

                    for (int s = 0; s < skipped.Count; s++)
                    {
                        int sk = skipped[s];
                        Fraction vx = (smoothX[sk] - smoothX[cur]).Meters();
                        Fraction vz = (smoothZ[sk] - smoothZ[cur]).Meters();
                        if (Meter.Meters((vx * uz - vz * ux).Abs()) > M0_05) { sagOk = false; break; }
                        Fraction tSk = ((vx * cdx + vz * cdz) / safeLenSq).Limit01();
                        if ((thalwegWaterY[cur] + dWy * tSk - thalwegWaterY[sk]).Abs() > M0_15) { sagOk = false; break; }
                    }
                    if (sagOk)
                    {
                        Fraction vx = (smoothX[end] - smoothX[cur]).Meters();
                        Fraction vz = (smoothZ[end] - smoothZ[cur]).Meters();
                        if (Meter.Meters((vx * uz - vz * ux).Abs()) > M0_05)
                        {
                            sagOk = false;
                        }
                        else
                        {
                            Fraction tEnd = ((vx * cdx + vz * cdz) / safeLenSq).Limit01();
                            if ((thalwegWaterY[cur] + dWy * tEnd - thalwegWaterY[end]).Abs() > M0_15)
                                sagOk = false;
                        }
                    }
                    if (!sagOk) break;

                    skipped.Add(end);
                    end = cand;
                }

                emitted[cur] = true;
                for (int s = 0; s < skipped.Count; s++)
                    emitted[skipped[s]] = true;

                if (!(isStandingPond[cur] && isStandingPond[end]))
                {
                    Meter ax = smoothX[cur];
                    Meter az = smoothZ[cur];
                    Meter bx = smoothX[end];
                    Meter bz = smoothZ[end];
                    Fraction segDx = (bx - ax).Meters();
                    Fraction segDz = (bz - az).Meters();
                    Meter segLen = Meter.Meters((segDx * segDx + segDz * segDz).Sqrt());
                    if (segLen >= StageBPhysicsConstants.MinSegmentLengthMeters)
                    {
                        Meter ay = thalwegWaterY[cur];
                        Meter by = Meter.Min(ay, thalwegWaterY[end]);
                        DischargeM3PerSec midQ = (thalwegQ[cur] + thalwegQ[end]) * F0_5;
                        ChannelSlope segSlope = ChannelSlope.Max(
                            StageBPhysicsConstants.MinHydSlope,
                            ChannelSlope.Ratio(Meter.Max(Meter.Zero, ay - by) / segLen));
                        SpeedMps segSpeed = (thalwegSpeed[cur] + thalwegSpeed[end]) * F0_5;
                        FroudeNumber segFroude = FroudeNumber.Of((thalwegFroude[cur].Number() + thalwegFroude[end].Number()) * F0_5);
                        var seg = new StreamReachSegment(
                            ClassifyStreamKind(midQ),
                            ax, az, ay,
                            Meter.Max(StageBPhysicsConstants.MinChannelWidthMeters, thalwegWidth[cur]),
                            Meter.Max(StageBPhysicsConstants.MinMeanDepthMeters, thalwegMeanDepth[cur]),
                            bx, bz, by,
                            Meter.Max(StageBPhysicsConstants.MinChannelWidthMeters, thalwegWidth[end]),
                            Meter.Max(StageBPhysicsConstants.MinMeanDepthMeters, thalwegMeanDepth[end]),
                            chainDist[cur],
                            chainDist[cur] + segLen,
                            segSpeed,
                            midQ,
                            segSlope,
                            segFroude);

                        Meter segPad = Meter.Max(seg.StartWidthMeters, seg.EndWidthMeters) * F0_5 + Meter.Create(1.0);
                        long bTx0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, Meter.Min(ax, bx) - segPad);
                        long bTx1 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, Meter.Max(ax, bx) + segPad);
                        long bTz0 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, Meter.Min(az, bz) - segPad);
                        long bTz1 = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, Meter.Max(az, bz) + segPad);
                        for (long btz = bTz0; btz <= bTz1; btz++)
                        {
                            for (long btx = bTx0; btx <= bTx1; btx++)
                            {
                                var key = (btx, btz);
                                if (!bucketLists.TryGetValue(key, out List<StreamReachSegment>? bList))
                                    bucketLists[key] = bList = new List<StreamReachSegment>(16);
                                bList.Add(seg);
                            }
                        }
                    }
                }

                cur = end;
            }
        }

        var buckets = new Dictionary<(long L3x, long L3z), StreamReachSegment[]>(bucketLists.Count);
        foreach (KeyValuePair<(long L3x, long L3z), List<StreamReachSegment>> kv in bucketLists)
            buckets[kv.Key] = kv.Value.ToArray();
        return buckets;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static WaterKind ClassifyStreamKind(DischargeM3PerSec qBase)
        => qBase >= StageBPhysicsConstants.RiverBaseQM3PerSec
            ? WaterKind.River
            : (qBase >= StageBPhysicsConstants.CreekBaseQM3PerSec ? WaterKind.Creek : WaterKind.Rill);

    private static int[] BuildSqDistToCellMm()
    {
        const int maxSq = 2500; // up to 50 cells (100 m)
        var lut = new int[maxSq + 1];
        Fraction f2000 = Fraction.Of(2000.0);
        for (int d2 = 0; d2 <= maxSq; d2++)
            lut[d2] = (int)(Fraction.Of(d2).Sqrt() * f2000).RoundToLong();
        return lut;
    }
}
