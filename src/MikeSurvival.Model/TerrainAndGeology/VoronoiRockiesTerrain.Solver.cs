using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

public sealed partial class VoronoiRockiesTerrain
{
    // --- Tectonics & Canonical-Domain Voronoi Landscape Evolution Solver ---

    private static readonly Comparer<Fraction> FractionComparer = Comparer<Fraction>.Create(CompareFractions);

    /// <summary>
    /// Pure O(1) Laramide Cordillera + differential crystalline granite 14er tectonics.
    /// Globally shift-invariant with zero origin anchoring or global mutable state.
    /// </summary>
    private static (Fraction UpliftMPerYear, Fraction ErodibilityMult, Meter InitElevAslMeters) SampleMountainBeltTectonics(
        Meter tectonicX,
        Meter tectonicZ,
        int seed,
        Meter valleyDatumAslMeters)
    {
        Fraction x = tectonicX.Meters();
        Fraction z = tectonicZ.Meters();
        int cordSeed = seed + 170;

        // 1. 128 km elongated curved 3.0:1 Laramide Cordillera
        Fraction mwx = x + GradNoise(x * Fraction.Of(0.000014) + Fraction.Of(4.1), z * Fraction.Of(0.000014) - Fraction.Of(2.7), cordSeed + 19) * Fraction.Of(18000.0)
                         + GradNoise(x * Fraction.Of(0.000038) - Fraction.Of(1.9), z * Fraction.Of(0.000038) + Fraction.Of(5.3), cordSeed + 23) * Fraction.Of(4800.0);
        Fraction mwz = z + GradNoise(x * Fraction.Of(0.000014) - Fraction.Of(5.2), z * Fraction.Of(0.000014) + Fraction.Of(4.4), cordSeed + 29) * Fraction.Of(18000.0)
                         + GradNoise(x * Fraction.Of(0.000038) + Fraction.Of(4.7), z * Fraction.Of(0.000038) - Fraction.Of(3.1), cordSeed + 31) * Fraction.Of(4800.0);

        Fraction across = mwx * TrendCos + mwz * TrendSin;
        Fraction along = -mwx * TrendSin + mwz * TrendCos;

        Fraction beltWave = FbmRotated(across * Fraction.Of(0.000028) + F0_45, along * Fraction.Of(0.0000095) - F0_25, 3, cordSeed + 47);
        Fraction alongPass = FbmRotated(across * Fraction.Of(0.000012) - Fraction.Of(2.3), along * Fraction.Of(0.000026) + Fraction.Of(3.1), 2, cordSeed + 61);
        Fraction beltSignal = beltWave + Fraction.Of(0.24) * alongPass + Fraction.Of(0.14);

        Fraction rangeBelt = ModelMath.SmoothStep(Fraction.Of(-0.22), Fraction.Of(0.26), beltSignal);
        Fraction passMod = Fraction.Of(0.64) + Fraction.Of(0.36) * ModelMath.SmoothStep(Fraction.Of(-0.35), F0_45, alongPass);

        // Undulating intermontane sagebrush parks (2,420 - 2,710 m ASL — Middle Park / South Park).
        // Bounded long-wavelength basin undulation [0, 120 m] stays shift-invariant at arbitrary world coordinates.
        Fraction rwx = x + GradNoise(x * Fraction.Of(0.000080) + Fraction.Of(2.4), z * Fraction.Of(0.000080) - Fraction.Of(5.1), cordSeed + 67) * Fraction.Of(5600.0);
        Fraction rwz = z + GradNoise(x * Fraction.Of(0.000080) - Fraction.Of(6.3), z * Fraction.Of(0.000080) + Fraction.Of(3.8), cordSeed + 71) * Fraction.Of(5600.0);
        Fraction basinUndulationM = Fraction.Of(120.0) * (F0_5 + F0_5 * FbmRotated(
            rwx * Fraction.Of(0.0000065) + Fraction.Of(1.7),
            rwz * Fraction.Of(0.0000065) - Fraction.Of(3.4),
            2, cordSeed + 79));
        Fraction valleyTrough = FbmRotated(rwx * Fraction.Of(0.000036) - Fraction.Of(4.1), rwz * Fraction.Of(0.000036) + Fraction.Of(2.6), 3, cordSeed + 73).Abs();
        Fraction gentleRoll = FbmRotated(rwx * Fraction.Of(0.00011) + Fraction.Of(2.8), rwz * Fraction.Of(0.00011) - Fraction.Of(5.3), 2, cordSeed + 89);
        Fraction basinElev = valleyDatumAslMeters.Meters() + Fraction.Of(5.0) + basinUndulationM
            + Fraction.Of(72.0) * ModelMath.SmoothStep(F0, F0_55, valleyTrough)
            + Fraction.Of(25.0) * (F0_5 + F0_5 * gentleRoll);

        // 2. Multi-ridged interior massifs + curved intersecting Precambrian shear troughs.
        // Note: GradNoiseD scales analytical gradients by Sqrt2, so gradSq scales by 2; slopeDamp is halved
        // (0.31 and 0.30) to keep the exact calibrated erosion damping profile.
        Fraction wx = x + GradNoise(x * Fraction.Of(0.000075) + Fraction.Of(4.3), z * Fraction.Of(0.000075) - Fraction.Of(5.7), seed + 141) * Fraction.Of(2700.0);
        Fraction wz = z + GradNoise(x * Fraction.Of(0.000075) - Fraction.Of(6.8), z * Fraction.Of(0.000075) + Fraction.Of(3.2), seed + 149) * Fraction.Of(2700.0);

        Fraction subMassif = F0_5 + F0_5 * FbmRotated(wx * Fraction.Of(0.000090) + Fraction.Of(1.8), wz * Fraction.Of(0.000090) - Fraction.Of(3.9), 3, seed + 241);
        Fraction ridges = ErodedRidgedMultifractal(
            wx * Fraction.Of(0.000136) + Fraction.Of(2.4),
            wz * Fraction.Of(0.000136) - Fraction.Of(7.1),
            octaves: 4, seed: seed + 293,
            lacunarity: Fraction.Of(2.08), gain: Fraction.Of(0.51), slopeDamp: Fraction.Of(0.31), ridgeSharpness: Fraction.Of(1.44));
        Fraction foothills = ErodedRidgedMultifractal(
            wx * Fraction.Of(0.00030) - Fraction.Of(4.1),
            wz * Fraction.Of(0.00030) + Fraction.Of(2.7),
            octaves: 3, seed: seed + 373,
            lacunarity: Fraction.Of(2.08), gain: Fraction.Of(0.48), slopeDamp: Fraction.Of(0.30), ridgeSharpness: Fraction.Of(1.30));

        Fraction f1 = GradNoise(wx * Fraction.Of(0.00020) + Fraction.Of(3.1), wz * Fraction.Of(0.00015) - Fraction.Of(5.2), seed + 331).Abs();
        Fraction f2 = GradNoise(wx * Fraction.Of(0.00017) - Fraction.Of(5.8), wz * Fraction.Of(0.00022) + Fraction.Of(2.4), seed + 359).Abs();
        Fraction faultWeak = Fraction.Max(F1 - ModelMath.SmoothStep(F0, Fraction.Of(0.16), f1), F1 - ModelMath.SmoothStep(F0, Fraction.Of(0.16), f2));

        // 3. Standout 14er granite horns strictly via differential crystalline erodibility (0.55x K, zero circular buoyancy domes)
        Fraction hardCore = F0_5 + F0_5 * FbmRotated(wx * Fraction.Of(0.000085) - Fraction.Of(5.1), wz * Fraction.Of(0.000085) + Fraction.Of(3.7), 3, seed + 521);
        Fraction interiorMassif = rangeBelt * passMod * (Fraction.Of(0.52) + Fraction.Of(0.28) * subMassif + Fraction.Of(0.34) * ridges);
        Fraction uplift = Fraction.Of(0.000032) + Fraction.Of(0.00108) * interiorMassif + Fraction.Of(0.000085) * foothills * (F0_35 + F0_65 * rangeBelt);
        Fraction erodMult = ModelMath.Lerp(Fraction.Of(1.14), F0_55, ModelMath.SmoothStep(F0_35, F0_80, ridges * (F0_55 + F0_45 * hardCore))) + F1_65 * faultWeak;

        Fraction micro = GradNoise(x * Fraction.Of(0.00052) - Fraction.Of(3.2), z * Fraction.Of(0.00052) + Fraction.Of(6.7), seed + 461) * Fraction.Of(13.0)
                       + GradNoise(x * Fraction.Of(0.0014) + Fraction.Of(7.4), z * Fraction.Of(0.0014) - Fraction.Of(2.1), seed + 467) * Fraction.Of(4.5);
        Fraction z0 = basinElev + Fraction.Of(275.0) * rangeBelt * (Fraction.Of(0.66) + Fraction.Of(0.34) * subMassif)
            + Fraction.Of(32.0) * foothills * rangeBelt - Fraction.Of(12.0) * faultWeak + micro;

        return (uplift, erodMult, Meter.Meters(z0));
    }

    private sealed class SolveWindow
    {
        public readonly long CommitMinIx, CommitMaxIx, CommitMinIz, CommitMaxIz;
        public readonly long WinMinIx, WinMaxIx, WinMinIz, WinMaxIz;
        public readonly int GridW, GridH, Count;
        public readonly Fraction SpacingFrac;

        // Exact IEEE-754 Fraction meter keys are retained inside Priority-Flood & solver scratch buffers
        // so deep-pit Priority-Flood tie epsilons (< 2e-6 m) never collapse under Meter Eps6 equality.
        public readonly Fraction[] NodeX;
        public readonly Fraction[] NodeZ;
        public readonly Fraction[] UpliftMPerYr;
        public readonly Fraction[] ErodMult;
        public readonly Fraction[] ElevM;
        public readonly Fraction[] SinuousGuide;
        public readonly bool[] IsFrozen;
        public readonly Fraction[] FrozenAreaM2;
        public readonly Fraction[] FrozenDischargeM3s;
        public readonly Fraction[] FrozenTarnDepthM;
        public readonly Fraction[] FrozenTarnSurfM;

        public int[] TriV0 = null!, TriV1 = null!, TriV2 = null!;
        public Fraction[] NodeAreaM2 = null!;
        public int[] NbrOffset = null!, NbrIdx = null!;
        public Fraction[] NbrDist = null!, NbrInvDistSq = null!;

        public readonly bool[] OutletMask;
        public readonly bool[] IsPerimeter;
        public readonly bool[] IsFrozenPerim;

        public readonly Fraction[] Filled;
        public readonly bool[] Visited;
        public readonly int[] PopOrder;
        public readonly int[] BreachParent;
        public readonly int[] Recv;
        public readonly Fraction[] RecvDist;
        public readonly Fraction[] AreaM2;
        public readonly Fraction[] WorkBuf;
        public readonly Fraction[] WorkBuf2;
        public readonly FastMinHeap Heap;

        public SolveWindow(long commitMinIx, long commitMaxIx, long commitMinIz, long commitMaxIz)
        {
            CommitMinIx = commitMinIx;
            CommitMaxIx = commitMaxIx;
            CommitMinIz = commitMinIz;
            CommitMaxIz = commitMaxIz;
            int padNodes = Math.Max(SolveApronNodes, FrozenCollarNodes); // 27 L3 nodes (1,458 m)
            WinMinIx = commitMinIx - padNodes;
            WinMaxIx = commitMaxIx + padNodes;
            WinMinIz = commitMinIz - padNodes;
            WinMaxIz = commitMaxIz + padNodes;
            GridW = (int)(WinMaxIx - WinMinIx + 1L);
            GridH = (int)(WinMaxIz - WinMinIz + 1L);
            Count = GridW * GridH;
            SpacingFrac = NodeSpacingMeters.Meters();

            NodeX = new Fraction[Count];
            NodeZ = new Fraction[Count];
            UpliftMPerYr = new Fraction[Count];
            ErodMult = new Fraction[Count];
            ElevM = new Fraction[Count];
            SinuousGuide = new Fraction[Count];
            IsFrozen = new bool[Count];
            FrozenAreaM2 = new Fraction[Count];
            FrozenDischargeM3s = new Fraction[Count];
            FrozenTarnDepthM = new Fraction[Count];
            FrozenTarnSurfM = new Fraction[Count];

            OutletMask = new bool[Count];
            IsPerimeter = new bool[Count];
            IsFrozenPerim = new bool[Count];

            Filled = new Fraction[Count];
            Visited = new bool[Count];
            PopOrder = new int[Count];
            BreachParent = new int[Count];
            Recv = new int[Count];
            RecvDist = new Fraction[Count];
            AreaM2 = new Fraction[Count];
            WorkBuf = new Fraction[Count];
            WorkBuf2 = new Fraction[Count];
            Heap = new FastMinHeap(Count);
        }
    }

    /// <summary>
    /// Solves one canonical domain [commitMinIx..commitMaxIx] x [commitMinIz..commitMaxIz] padded on all
    /// 4 sides by 27 L3 nodes (1,458 m = L6: capturing already-frozen terrain on frozen sides and a temporary
    /// open apron on unsolved outer sides), commits ONLY unfrozen nodes inside the commit box, and resamples
    /// newly completed L2 (18 m) C1 surface cells into sparse global pages.
    /// </summary>
    private void SolveAndCommitDomainOnConsumer(long commitMinIx, long commitMaxIx, long commitMinIz, long commitMaxIz)
    {
        var w = new SolveWindow(commitMinIx, commitMaxIx, commitMinIz, commitMaxIz);

        InitializeNodes(w);

        BuildDelaunayAdjacency(
            w.GridW, w.GridH, w.NodeX, w.NodeZ,
            out w.TriV0, out w.TriV1, out w.TriV2,
            out w.NodeAreaM2, out w.NbrOffset, out w.NbrIdx,
            out w.NbrDist, out w.NbrInvDistSq);

        MarkPerimeterOutlets(w);
        RunFluvialEvolution(w);

        // Continuous pre-glacial drainage (strictly preserving frozen node elevations).
        EnforceVoronoiDrainage(
            w,
            maxBreachSourceAsl: Meter.Create(3520.0),
            maxBreachPathAsl: Meter.Create(3560.0),
            maxSmoothAsl: Meter.Create(3340.0),
            smoothWeight: Fraction.Of(0.40));

        // Elevation-coupled parabolic glacial U-valleys (> 2,750 m ASL; lower canyons stay V-shaped)
        // + sparse spaced N/NE headwater cirque tarns behind preserved crystalline riegel sills.
        bool[] protectedTarnMask = ApplyVoronoiGlacialSculptingAndCirqueTarns(w, out IceQuarry[] iceHistory, out int finalPopCount);

        ComputeFinalHydrology(
            w, protectedTarnMask, finalPopCount,
            out Fraction[] gradX, out Fraction[] gradZ,
            out Fraction[] finalDrainArea, out Fraction[] dischargeM3s,
            out Fraction[] tarnDepthM, out Fraction[] tarnSurfaceAslM);

        bool[] nowFrozen = CommitFrozenL3Nodes(
            w, iceHistory, finalDrainArea, dischargeM3s, tarnDepthM, tarnSurfaceAslM);

        // Resample & commit every unfrozen L2 (18 m) sample whose full 6x6 L3 stencil (vertices + 1-ring)
        // is now 100% permanently frozen inside this window.
        long l2MinX = Math.Max((commitMinIx - 3L) * L2PerL3Axis, (w.WinMinIx + 2L) * L2PerL3Axis);
        long l2MaxX = Math.Min((commitMaxIx + 2L) * L2PerL3Axis + (L2PerL3Axis - 1L), (w.WinMaxIx - 3L) * L2PerL3Axis + (L2PerL3Axis - 1L));
        long l2MinZ = Math.Max((commitMinIz - 3L) * L2PerL3Axis, (w.WinMinIz + 2L) * L2PerL3Axis);
        long l2MaxZ = Math.Min((commitMaxIz + 2L) * L2PerL3Axis + (L2PerL3Axis - 1L), (w.WinMaxIz - 3L) * L2PerL3Axis + (L2PerL3Axis - 1L));

        var meshView = new VoronoiMeshView(
            w.GridW, w.GridH,
            w.NodeX, w.NodeZ, w.ElevM, gradX, gradZ,
            finalDrainArea, dischargeM3s, tarnDepthM, tarnSurfaceAslM,
            w.TriV0, w.TriV1, w.TriV2);

        ResampleWindowOntoL2Pages(
            w.WinMinIx, w.WinMinIz,
            l2MinX, l2MaxX, l2MinZ, l2MaxZ,
            nowFrozen, in meshView);
    }

    private void InitializeNodes(SolveWindow w)
    {
        // Load already-frozen L3 nodes (immutable) and initialize unfrozen nodes from global mountain-belt tectonics.
        // Snapshot touching L3 pages once on the consumer thread so Parallel.For reads lock-free.
        long minPgX = WorldGrid.FloorDiv(w.WinMinIx, L3PageSide);
        long maxPgX = WorldGrid.FloorDiv(w.WinMaxIx, L3PageSide);
        long minPgZ = WorldGrid.FloorDiv(w.WinMinIz, L3PageSide);
        long maxPgZ = WorldGrid.FloorDiv(w.WinMaxIz, L3PageSide);
        int pgW = (int)(maxPgX - minPgX + 1L);
        int pgH = (int)(maxPgZ - minPgZ + 1L);
        var pageLookup = new L3Page?[pgW * pgH];
        for (int pz = 0; pz < pgH; pz++)
        {
            long pgZ = minPgZ + pz;
            int pRow = pz * pgW;
            for (int px = 0; px < pgW; px++)
                _l3Pages.TryGetValue((minPgX + px, pgZ), out pageLookup[pRow + px]);
        }

        Parallel.For(0, w.GridH, iz =>
        {
            long wiz = w.WinMinIz + iz;
            long pgZ = WorldGrid.FloorDiv(wiz, L3PageSide);
            int lz = (int)(wiz - pgZ * L3PageSide);
            int pRowOff = (int)(pgZ - minPgZ) * pgW;
            int row = iz * w.GridW;

            for (int ix = 0; ix < w.GridW; ix++)
            {
                long wix = w.WinMinIx + ix;
                int i = row + ix;
                Fraction jx = (Hash01(wix, wiz, Seed + 17) - F0_5) * F0_76; // [-0.38, +0.38] node jitter
                Fraction jz = (Hash01(wix, wiz, Seed + 31) - F0_5) * F0_76;
                Fraction wx = (Fraction.Of(wix) + jx) * w.SpacingFrac;
                Fraction wz = (Fraction.Of(wiz) + jz) * w.SpacingFrac;
                w.NodeX[i] = wx;
                w.NodeZ[i] = wz;

                Fraction mx = wx + GradNoise(wx * Fraction.Of(0.00025) + Fraction.Of(4.1), wz * Fraction.Of(0.00025) - Fraction.Of(2.3), Seed + 511) * Fraction.Of(1600.0);
                Fraction mz = wz + GradNoise(wx * Fraction.Of(0.00025) - Fraction.Of(6.7), wz * Fraction.Of(0.00025) + Fraction.Of(5.2), Seed + 523) * Fraction.Of(1600.0);
                w.SinuousGuide[i] = FbmRotated(mx * Fraction.Of(0.00034) + Fraction.Of(1.3), mz * Fraction.Of(0.00034) - Fraction.Of(3.9), 3, Seed + 541);

                long pgX = WorldGrid.FloorDiv(wix, L3PageSide);
                L3Page? pg = pageLookup[pRowOff + (int)(pgX - minPgX)];
                if (pg != null)
                {
                    int lx = (int)(wix - pgX * L3PageSide);
                    int pIdx = lz * L3PageSide + lx;
                    if (pg.IsFrozen[pIdx])
                    {
                        w.IsFrozen[i] = true;
                        w.ElevM[i] = pg.ElevationAslMeters[pIdx].Meters();
                        w.FrozenAreaM2[i] = pg.DrainageAreaM2[pIdx].SquareMeters();
                        w.FrozenDischargeM3s[i] = pg.DischargeM3PerSec[pIdx].CubicMetersPerSec();
                        w.FrozenTarnDepthM[i] = pg.TarnDepthMeters[pIdx].Meters();
                        w.FrozenTarnSurfM[i] = pg.TarnSurfaceAslMeters[pIdx].Meters();
                        continue;
                    }
                }

                (Fraction u, Fraction kMult, Meter z0) = SampleMountainBeltTectonics(Meter.Meters(wx), Meter.Meters(wz), Seed, ValleyDatumAslMeters);
                w.UpliftMPerYr[i] = u;
                w.ErodMult[i] = kMult;
                w.ElevM[i] = z0.Meters();
            }
        });
    }

    private static void MarkPerimeterOutlets(SolveWindow w)
    {
        // - Open (unfrozen) outer edges: lowest 16% valley-mouth outlets (zero border ridges).
        // - Frozen outer edges (back of 27-node frozen collar): ALL frozen perimeter nodes are outlets
        //   so rivers draining from the new domain into frozen terrain exit smoothly without damming.
        int perimCount = 2 * w.GridW + 2 * (w.GridH - 2);
        var openPerimNodes = new int[perimCount];
        var openPerimZ0 = new Fraction[perimCount];
        int openPerimCount = 0;

        void RegisterPerim(int idx)
        {
            w.IsPerimeter[idx] = true;
            if (w.IsFrozen[idx])
            {
                w.OutletMask[idx] = true;
                w.IsFrozenPerim[idx] = true;
            }
            else
            {
                openPerimNodes[openPerimCount] = idx;
                openPerimZ0[openPerimCount] = w.ElevM[idx];
                openPerimCount++;
            }
        }

        for (int x = 0; x < w.GridW; x++)
        {
            RegisterPerim(x);
            RegisterPerim((w.GridH - 1) * w.GridW + x);
        }
        for (int z = 1; z < w.GridH - 1; z++)
        {
            RegisterPerim(z * w.GridW);
            RegisterPerim(z * w.GridW + (w.GridW - 1));
        }

        if (openPerimCount > 0)
        {
            Array.Sort(openPerimZ0, 0, openPerimCount, FractionComparer);
            int threshIdx = openPerimCount == 1 ? 0 : Math.Clamp((openPerimCount * 16) / 100, 1, openPerimCount - 1);
            Fraction valleyExitZThresh = openPerimZ0[threshIdx];
            for (int pi = 0; pi < openPerimCount; pi++)
            {
                int idx = openPerimNodes[pi];
                if (w.ElevM[idx] <= valleyExitZThresh)
                    w.OutletMask[idx] = true;
            }
        }
    }

    private void RunFluvialEvolution(SolveWindow w)
    {
        int n = w.Count;
        WorldYears dtYears = TotalFluvialYears / Fraction.Of(FluvialSteps);
        Fraction dtYrFrac = dtYears.Years();
        Fraction kDtBase = BaseStreamPowerKPerYear * dtYears;
        Fraction chanInitFrac = ChannelInitAreaM2.SquareMeters();
        Fraction riverTaperLo = chanInitFrac * Fraction.Of(2.5);
        Fraction riverTaperHi = chanInitFrac * Fraction.Of(16.0);
        Fraction montaneKappaDt = (MontaneSoilKappaM2PerYear * dtYears).SquareMeters();
        Fraction soilKappaDt = (SoilKappaM2PerYear * dtYears).SquareMeters();
        Fraction rockKappaDt = (RockKappaM2PerYear * dtYears).SquareMeters();
        Fraction valleyFloorM = ValleyDatumAslMeters.Meters() + Fraction.Of(5.0);

        // Implicit Braun & Willett Voronoi Stream-Power Incision + Roering Nonlinear Hillslope Creep.
        // Frozen nodes and pinned perimeter valley-mouth outlets never change elevation across all phases.
        for (int step = 0; step < FluvialSteps; step++)
        {
            Fraction upliftRamp = step < FluvialSteps - 2 ? F1 : F0_25;
            Fraction stepUpliftScale = dtYrFrac * upliftRamp;
            for (int i = 0; i < n; i++)
            {
                if (!w.OutletMask[i] && !w.IsFrozen[i])
                    w.ElevM[i] += w.UpliftMPerYr[i] * stepUpliftScale;
            }

            RunVoronoiPriorityFlood(w, w.OutletMask, out int popCount);

            Array.Fill(w.Recv, -1);
            Parallel.For(0, n, i =>
            {
                if ((w.Filled[i] - w.ElevM[i]) > Fraction.Of(0.025) && w.BreachParent[i] >= 0)
                {
                    int bp = w.BreachParent[i];
                    w.Recv[i] = bp;
                    Fraction dx = w.NodeX[bp] - w.NodeX[i], dz = w.NodeZ[bp] - w.NodeZ[i];
                    w.RecvDist[i] = (dx * dx + dz * dz).Sqrt();
                    return;
                }

                Fraction e0 = w.Filled[i];
                Fraction bestS = F0;
                int bestR = -1;
                Fraction bestD = w.SpacingFrac;
                int s0 = w.NbrOffset[i], s1 = w.NbrOffset[i + 1];
                for (int e = s0; e < s1; e++)
                {
                    int nb = w.NbrIdx[e];
                    Fraction drop = e0 - w.Filled[nb];
                    if (drop <= F0) continue;
                    Fraction d = w.NbrDist[e];
                    Fraction slp = drop / d;
                    if (slp > bestS) { bestS = slp; bestR = nb; bestD = d; }
                }
                if (bestR < 0 && w.BreachParent[i] >= 0)
                {
                    bestR = w.BreachParent[i];
                    Fraction dx = w.NodeX[bestR] - w.NodeX[i], dz = w.NodeZ[bestR] - w.NodeZ[i];
                    bestD = (dx * dx + dz * dz).Sqrt();
                }
                w.Recv[i] = bestR;
                w.RecvDist[i] = bestD;
            });

            Array.Copy(w.NodeAreaM2, w.AreaM2, n);
            for (int p = popCount - 1; p >= 0; p--)
            {
                int i = w.PopOrder[p];
                int r = w.Recv[i];
                if (r >= 0)
                {
                    // Seed real upstream frozen drainage area when frozen terrain drains inward into the collar or new domain.
                    if (w.IsFrozen[i] && ((w.IsFrozenPerim[i] && !w.IsPerimeter[r]) || !w.IsFrozen[r]))
                    {
                        if (w.FrozenAreaM2[i] > w.AreaM2[i])
                            w.AreaM2[i] = w.FrozenAreaM2[i];
                    }
                    w.AreaM2[r] += w.AreaM2[i];
                }
            }

            for (int p = 0; p < popCount; p++)
            {
                int i = w.PopOrder[p];
                if (w.OutletMask[i] || w.IsFrozen[i]) continue;
                int r = w.Recv[i];
                if (r < 0) continue;

                Fraction h = w.ElevM[i];
                Fraction alpineDissect = ModelMath.SmoothStep(Fraction.Of(3460.0), Fraction.Of(3740.0), h);
                Fraction aCritEff = ModelMath.Lerp(chanInitFrac, w.NodeAreaM2[i] * Fraction.Of(8.5), alpineDissect);
                Fraction a = w.AreaM2[i];
                Fraction initRamp = ModelMath.SmoothStep(aCritEff * F0_45, aCritEff * Fraction.Of(2.8), a);
                if (initRamp < F1e_4) continue;

                Fraction alluvialDamp = Fraction.Of(0.36) + Fraction.Of(0.64) * ModelMath.SmoothStep(Fraction.Of(2560.0), Fraction.Of(3140.0), h);
                Fraction c = kDtBase * w.ErodMult[i] * initRamp * alluvialDamp * a.Sqrt() / Fraction.Max(F1, w.RecvDist[i]);

                // Implicit Braun-Willett stream-power update. When a node starts inside a depression (h < zRec),
                // (h + c*zRec)/(1 + c) smoothly relaxes the pit toward its spill receiver instead of over-carving;
                // when h >= minDown, clamp zNew >= zRec + 1 mm to keep descending drainage strictly monotonic.
                Fraction zRec = w.ElevM[r];
                Fraction zNew = (h + c * zRec) / (F1 + c);
                Fraction minDown = zRec + F1e_3;
                if (zNew < minDown && h >= minDown) zNew = minDown;
                if (zNew < valleyFloorM) zNew = valleyFloorM;
                w.ElevM[i] = zNew;
            }

            Array.Copy(w.ElevM, w.WorkBuf, n);
            for (int iter = 0; iter < ImplicitDiffusionIters; iter++)
            {
                Array.Copy(w.ElevM, w.WorkBuf2, n);
                Parallel.For(0, n, i =>
                {
                    if (w.IsFrozen[i] || w.OutletMask[i]) return;
                    Fraction hC = w.WorkBuf2[i];
                    // Elevation-coupled diffusivity: strong montane colluvial creep (< 3,120 m ASL -> 22-38% forested
                    // valley walls) transitioning to low-diffusivity crystalline granite (> 3,220 m -> 50-100%+ crags).
                    Fraction montaneT = F1 - ModelMath.SmoothStep(Fraction.Of(2960.0), Fraction.Of(3160.0), hC);
                    Fraction alpineT = ModelMath.SmoothStep(Fraction.Of(3220.0), Fraction.Of(3460.0), hC);
                    Fraction riverProtect = F1 - Fraction.Of(0.85) * ModelMath.SmoothStep(riverTaperLo, riverTaperHi, w.AreaM2[i]);
                    Fraction kappaDt = ModelMath.Lerp(ModelMath.Lerp(soilKappaDt, rockKappaDt, alpineT), montaneKappaDt, montaneT) * riverProtect;
                    if (kappaDt < Fraction.Of(1e-6)) return;

                    int s0 = w.NbrOffset[i], s1 = w.NbrOffset[i + 1];
                    Fraction wSum = F0, hSum = F0, maxS2 = F0;
                    for (int e = s0; e < s1; e++)
                    {
                        int nb = w.NbrIdx[e];
                        Fraction invD2 = w.NbrInvDistSq[e];
                        Fraction hNb = w.WorkBuf2[nb];
                        Fraction dh = hNb - hC;
                        Fraction s2 = (dh * dh) * invD2;
                        if (s2 > maxS2) maxS2 = s2;
                        wSum += invD2;
                        hSum += hNb * invD2;
                    }
                    if (wSum <= F0) return;

                    Fraction soilNl = Fraction.Max(Fraction.Of(0.20), F1 - maxS2 / SoilCriticalSlopeSq);
                    Fraction nlDenom = ModelMath.Lerp(soilNl, F1, alpineT);
                    Fraction alphaW = (kappaDt / nlDenom) * wSum * F0_35;
                    if (alphaW > Fraction.Of(28.0)) alphaW = Fraction.Of(28.0);

                    Fraction zTarget = (w.WorkBuf[i] + alphaW * (hSum / wSum)) / (F1 + alphaW);
                    w.ElevM[i] = hC + F0_90 * (zTarget - hC);
                });
            }
        }
    }

    private static void ComputeNodeGradients(
        SolveWindow w,
        Fraction[] gradX,
        Fraction[] gradZ,
        int[]? steepestRecv = null)
    {
        int n = w.Count;
        if (steepestRecv != null)
            Array.Fill(steepestRecv, -1);

        Parallel.For(0, n, i =>
        {
            Fraction h0 = w.ElevM[i];
            Fraction gx = F0, gz = F0;
            Fraction e0 = steepestRecv != null ? w.Filled[i] : F0;
            Fraction bestS = F0;
            int bestR = -1;
            int s0 = w.NbrOffset[i], s1 = w.NbrOffset[i + 1];
            int nodeDeg = s1 - s0;
            for (int e = s0; e < s1; e++)
            {
                int nb = w.NbrIdx[e];
                if (steepestRecv != null)
                {
                    Fraction drop = e0 - w.Filled[nb];
                    if (drop > F0)
                    {
                        Fraction slp = drop / w.NbrDist[e];
                        if (slp > bestS) { bestS = slp; bestR = nb; }
                    }
                }
                Fraction invD2 = w.NbrInvDistSq[e];
                Fraction dh = w.ElevM[nb] - h0;
                gx += dh * (w.NodeX[nb] - w.NodeX[i]) * invD2;
                gz += dh * (w.NodeZ[nb] - w.NodeZ[i]) * invD2;
            }
            if (steepestRecv != null)
                steepestRecv[i] = bestR >= 0 ? bestR : w.BreachParent[i];
            if (nodeDeg > 0)
            {
                Fraction sc = F2 / Fraction.Of(nodeDeg);
                gradX[i] = gx * sc;
                gradZ[i] = gz * sc;
            }
            else
            {
                gradX[i] = F0;
                gradZ[i] = F0;
            }
        });
    }

    private static void ComputeFinalHydrology(
        SolveWindow w,
        bool[] protectedTarnMask,
        int finalPopCount,
        out Fraction[] gradX,
        out Fraction[] gradZ,
        out Fraction[] finalDrainArea,
        out Fraction[] dischargeM3s,
        out Fraction[] tarnDepthM,
        out Fraction[] tarnSurfaceAslM)
    {
        int n = w.Count;
        var riverRecv = new int[n];
        gradX = new Fraction[n];
        gradZ = new Fraction[n];
        ComputeNodeGradients(w, gradX, gradZ, riverRecv);

        finalDrainArea = new Fraction[n];
        dischargeM3s = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
            finalDrainArea[i] = w.NodeAreaM2[i];
            Fraction elevT = ((w.ElevM[i] - Fraction.Of(2650.0)) / Fraction.Of(1450.0)).Limit01();
            SpeedMps yieldMps = SpeedMps.Mps((Fraction.Of(0.018) + Fraction.Of(0.047) * elevT) * Fraction.Of(1e-6));
            dischargeM3s[i] = DischargeM3PerSec.FromRunoff(yieldMps, AreaM2.SquareMeters(w.NodeAreaM2[i])).CubicMetersPerSec();
        }

        for (int p = finalPopCount - 1; p >= 0; p--)
        {
            int i = w.PopOrder[p];
            int r = riverRecv[i];
            if (r >= 0)
            {
                if (w.IsFrozen[i] && ((w.IsFrozenPerim[i] && !w.IsPerimeter[r]) || !w.IsFrozen[r]))
                {
                    if (w.FrozenAreaM2[i] > finalDrainArea[i])
                        finalDrainArea[i] = w.FrozenAreaM2[i];
                    if (w.FrozenDischargeM3s[i] > dischargeM3s[i])
                        dischargeM3s[i] = w.FrozenDischargeM3s[i];
                }
                finalDrainArea[r] += finalDrainArea[i];
                dischargeM3s[r] += dischargeM3s[i];
            }
        }

        tarnDepthM = new Fraction[n];
        tarnSurfaceAslM = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
            if (w.IsFrozen[i])
            {
                // Preserve exact previously frozen hydrology/tarn attributes at frozen vertices for seamless triangle bridging.
                finalDrainArea[i] = w.FrozenAreaM2[i];
                dischargeM3s[i] = w.FrozenDischargeM3s[i];
                tarnDepthM[i] = w.FrozenTarnDepthM[i];
                tarnSurfaceAslM[i] = w.FrozenTarnSurfM[i];
                continue;
            }

            tarnSurfaceAslM[i] = w.ElevM[i];
            if (protectedTarnMask[i])
            {
                Fraction d = w.Filled[i] - w.ElevM[i];
                if (d > F0_65)
                {
                    tarnDepthM[i] = d;
                    tarnSurfaceAslM[i] = w.Filled[i];
                }
            }
        }
    }

    private bool[] CommitFrozenL3Nodes(
        SolveWindow w,
        IceQuarry[] iceHistory,
        Fraction[] finalDrainArea,
        Fraction[] dischargeM3s,
        Fraction[] tarnDepthM,
        Fraction[] tarnSurfaceAslM)
    {
        // Commit & freeze ONLY unfrozen L3 nodes inside [CommitMinIx..CommitMaxIx] x [CommitMinIz..CommitMaxIz].
        int localCommitMinX = (int)(w.CommitMinIx - w.WinMinIx);
        int localCommitMaxX = (int)(w.CommitMaxIx - w.WinMinIx);
        int localCommitMinZ = (int)(w.CommitMinIz - w.WinMinIz);
        int localCommitMaxZ = (int)(w.CommitMaxIz - w.WinMinIz);

        var nowFrozen = new bool[w.Count];
        Array.Copy(w.IsFrozen, nowFrozen, w.Count);

        int newlyFrozenCount = 0;
        for (int iz = localCommitMinZ; iz <= localCommitMaxZ; iz++)
        {
            long wiz = w.WinMinIz + iz;
            long pgZ = WorldGrid.FloorDiv(wiz, L3PageSide);
            int lz = (int)(wiz - pgZ * L3PageSide);
            int row = iz * w.GridW;

            long cachedPgX = long.MinValue;
            L3Page? page = null;

            for (int ix = localCommitMinX; ix <= localCommitMaxX; ix++)
            {
                int i = row + ix;
                if (w.IsFrozen[i]) continue;

                long wix = w.WinMinIx + ix;
                long pgX = WorldGrid.FloorDiv(wix, L3PageSide);
                if (pgX != cachedPgX)
                {
                    cachedPgX = pgX;
                    var key = (pgX, pgZ);
                    if (!_l3Pages.TryGetValue(key, out page))
                    {
                        page = new L3Page();
                        _l3Pages[key] = page;
                    }
                }

                int lx = (int)(wix - pgX * L3PageSide);
                int pIdx = lz * L3PageSide + lx;
                IceQuarry ice = iceHistory[i];
                if (ice.Present)
                    _iceHistory[(wix, wiz)] = ice;
                page!.ElevationAslMeters[pIdx] = Meter.Meters(w.ElevM[i]);
                page.DrainageAreaM2[pIdx] = AreaM2.SquareMeters(Fraction.Max(F0, finalDrainArea[i]));
                page.DischargeM3PerSec[pIdx] = DischargeM3PerSec.M3PerSec(Fraction.Max(F0, dischargeM3s[i]));
                page.TarnDepthMeters[pIdx] = Meter.Meters(Fraction.Max(F0, tarnDepthM[i]));
                page.TarnSurfaceAslMeters[pIdx] = Meter.Meters(tarnSurfaceAslM[i]);
                page.IsFrozen[pIdx] = true;
                page.FrozenCount++;

                nowFrozen[i] = true;
                newlyFrozenCount++;
            }
        }

        if (newlyFrozenCount > 0)
            Interlocked.Add(ref _frozenL3NodeCount, newlyFrozenCount);

        return nowFrozen;
    }

    private bool[] ApplyVoronoiGlacialSculptingAndCirqueTarns(
        SolveWindow w,
        out IceQuarry[] iceHistory,
        out int finalPopCount)
    {
        int n = w.Count;
        RunVoronoiPriorityFlood(w, outletMask: null, out int popCount);

        var gradX = new Fraction[n];
        var gradZ = new Fraction[n];
        ComputeNodeGradients(w, gradX, gradZ, w.Recv);

        var waterArea = new Fraction[n];
        Array.Copy(w.NodeAreaM2, waterArea, n);
        Fraction[] iceFlux = w.AreaM2;
        Array.Clear(iceFlux, 0, n);
        Fraction elaSouthF = ElaSouthAslMeters.Meters();
        Fraction elaNorthF = ElaNorthAslMeters.Meters();
        for (int i = 0; i < n; i++)
        {
            Fraction slp = (gradX[i] * gradX[i] + gradZ[i] * gradZ[i]).Sqrt();
            Fraction leeNE = slp > Fraction.Of(0.02)
                ? ((gradZ[i] * F0_80 - gradX[i] * F0_60) / slp).LimitTo(-F1, F1)
                : F0;
            Fraction ela = ModelMath.Lerp(elaSouthF, elaNorthF, F0_5 + F0_5 * leeNE);
            Fraction b = ((w.ElevM[i] - ela) * Fraction.Of(0.0028)).LimitTo(Fraction.Of(-1.45), Fraction.Of(1.85));
            iceFlux[i] = b * w.NodeAreaM2[i];
        }
        for (int p = popCount - 1; p >= 0; p--)
        {
            int i = w.PopOrder[p];
            int r = w.Recv[i];
            if (r >= 0)
            {
                // Seed frozen upstream drainage area across frozen collars so mainstem rivers entering from
                // already-solved neighbors are never misidentified as headwater cirque sites.
                if (w.IsFrozen[i] && ((w.IsFrozenPerim[i] && !w.IsPerimeter[r]) || !w.IsFrozen[r]))
                {
                    if (w.FrozenAreaM2[i] > waterArea[i])
                        waterArea[i] = w.FrozenAreaM2[i];
                }
                waterArea[r] += waterArea[i];
            }
            if (iceFlux[i] <= F0) { iceFlux[i] = F0; continue; }
            if (r >= 0) iceFlux[r] += iceFlux[i];
        }

        iceHistory = new IceQuarry[n];
        var iceAxis = new int[n];
        Array.Fill(iceAxis, -1);
        Fraction[] valleyCut = w.WorkBuf;
        Array.Clear(valleyCut, 0, n);

        CarveGlacialUValleys(w, iceFlux, valleyCut, iceAxis);
        RetreatGlacialHeadwalls(w, valleyCut, iceAxis, iceHistory);

        // Breach all non-cirque depressions before carving sparse spaced headwater cirque tarns.
        EnforceVoronoiDrainage(
            w,
            maxBreachSourceAsl: null,
            maxBreachPathAsl: null,
            maxSmoothAsl: null,
            smoothWeight: F0_35);

        // Recompute gradients on the post-glacial surface before scoring cirque candidates.
        ComputeNodeGradients(w, gradX, gradZ, steepestRecv: null);

        CarveCirqueTarns(w, waterArea, iceFlux, gradX, gradZ, iceHistory);

        // Final authoritative Priority-Flood (reused directly by ComputeFinalHydrology with zero duplicate pass).
        RunVoronoiPriorityFlood(w, outletMask: null, out finalPopCount);

        var protectedTarnMask = new bool[n];
        var seen = new bool[n];
        var q = new Queue<int>(64);
        for (int i = 0; i < n; i++)
        {
            if (seen[i] || w.IsFrozen[i] || w.ElevM[i] <= Fraction.Of(3435.0)
                || (w.Filled[i] - w.ElevM[i]) <= Fraction.Of(0.70)
                || waterArea[i] > Fraction.Of(1_500_000.0))
                continue;

            var comp = new List<int>(32);
            seen[i] = true;
            q.Enqueue(i);
            Fraction maxD = F0;
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                comp.Add(cur);
                Fraction d = w.Filled[cur] - w.ElevM[cur];
                if (d > maxD) maxD = d;
                int s0 = w.NbrOffset[cur], s1 = w.NbrOffset[cur + 1];
                for (int e = s0; e < s1; e++)
                {
                    int nb = w.NbrIdx[e];
                    if (!seen[nb] && !w.IsFrozen[nb] && w.ElevM[nb] > Fraction.Of(3435.0)
                        && (w.Filled[nb] - w.ElevM[nb]) > Fraction.Of(0.70)
                        && waterArea[nb] <= Fraction.Of(1_500_000.0))
                    {
                        seen[nb] = true;
                        q.Enqueue(nb);
                    }
                }
            }
            if (comp.Count >= 6 && maxD >= Fraction.Of(2.8))
            {
                for (int cIdx = 0; cIdx < comp.Count; cIdx++)
                    protectedTarnMask[comp[cIdx]] = true;
            }
        }

        return protectedTarnMask;
    }

    private static void CarveGlacialUValleys(
        SolveWindow w,
        Fraction[] iceFlux,
        Fraction[] valleyCut,
        int[] iceAxis)
    {
        // High-elevation (> 2,750 m / ~9,000 ft) monotonic parabolic glacial U-valleys ONLY.
        // Lower unglaciated canyons (< 2,750 m) receive zero U-widening and remain V-shaped.
        int n = w.Count;
        Fraction maxRadM = Fraction.Of(580.0);
        int maxRadNodes = Math.Clamp((maxRadM / w.SpacingFrac).CeilingToInt(), 2, 16);
        Fraction glacTermLo = (GlacialTerminusMinAslMeters - Meter.Create(50.0)).Meters();
        Fraction glacTermHi = (GlacialTerminusMinAslMeters + Meter.Create(210.0)).Meters();
        Fraction minIceFlux = Fraction.Of(3.8e5);
        Fraction fullIceFlux = Fraction.Of(3.2e6);
        Fraction minHalfWidth = w.SpacingFrac * F0_80;

        // Pre-pass identifies all active glacier axis nodes so row-major wall carving can never clobber
        // an upstream/downstream glacier axis node's self-link (symmetric for north- and south-flowing glaciers).
        var isGlacierAxis = new bool[n];
        var axisHalfWidth = new Fraction[n];
        var axisDepth = new Fraction[n];

        for (int iz = 1; iz < w.GridH - 1; iz++)
        {
            int row = iz * w.GridW;
            for (int ix = 1; ix < w.GridW - 1; ix++)
            {
                int i = row + ix;
                Fraction hVal = w.ElevM[i];
                if (hVal < glacTermLo) continue;

                Fraction qIce = iceFlux[i];
                if (qIce <= minIceFlux) continue;

                Fraction termGate = ModelMath.SmoothStep(glacTermLo, glacTermHi, hVal);
                Fraction iceRamp = ModelMath.SmoothStep(minIceFlux, fullIceFlux, qIce);
                Fraction ratio = qIce / minIceFlux;
                Fraction halfWidthM = (Fraction.Of(155.0) * ratio.Pow(Fraction.Of(0.36))).LimitTo(Fraction.Of(155.0), Fraction.Of(500.0)) * GlacialValleyWidthScale;
                Fraction depthM = (Fraction.Of(24.0) * ratio.Pow(Fraction.Of(0.32))).LimitTo(Fraction.Of(9.0), Fraction.Of(135.0)) * GlacialValleyDepthScale * iceRamp * termGate;
                if (depthM < F2 || halfWidthM < minHalfWidth) continue;

                isGlacierAxis[i] = true;
                axisHalfWidth[i] = halfWidthM;
                axisDepth[i] = depthM;
                iceAxis[i] = i;
            }
        }

        for (int iz = 1; iz < w.GridH - 1; iz++)
        {
            int row = iz * w.GridW;
            for (int ix = 1; ix < w.GridW - 1; ix++)
            {
                int i = row + ix;
                if (!isGlacierAxis[i]) continue;

                Fraction halfWidthM = axisHalfWidth[i];
                Fraction depthM = axisDepth[i];
                int rNodes = Math.Min(maxRadNodes, (halfWidthM / w.SpacingFrac).CeilingToInt() + 1);
                Fraction cx = w.NodeX[i], cz = w.NodeZ[i];
                Fraction floorZ = w.ElevM[i];

                for (int dz = -rNodes; dz <= rNodes; dz++)
                {
                    int nz = iz + dz;
                    if ((uint)nz >= (uint)w.GridH) continue;
                    int nRow = nz * w.GridW;
                    for (int dx = -rNodes; dx <= rNodes; dx++)
                    {
                        int nx = ix + dx;
                        if ((uint)nx >= (uint)w.GridW) continue;
                        int ni = nRow + nx;
                        if (w.IsFrozen[ni]) continue;

                        Fraction ddx = w.NodeX[ni] - cx, ddz = w.NodeZ[ni] - cz;
                        Fraction dist = (ddx * ddx + ddz * ddz).Sqrt();
                        if (dist >= halfWidthM) continue;

                        Fraction u = dist / halfWidthM;
                        Fraction uProfile = floorZ + depthM * u.Pow(Fraction.Of(2.05));
                        Fraction cut = w.ElevM[ni] - uProfile;
                        if (cut > F0)
                        {
                            Fraction wt = F1 - u * u;
                            Fraction effCut = cut * wt * wt * F0_60;
                            if (effCut > valleyCut[ni])
                            {
                                valleyCut[ni] = effCut;
                                if (!isGlacierAxis[ni])
                                    iceAxis[ni] = i;
                            }
                        }
                    }
                }
            }
        }
    }

    private void RetreatGlacialHeadwalls(
        SolveWindow w,
        Fraction[] valleyCut,
        int[] iceAxis,
        IceQuarry[] iceHistory)
    {
        // Simultaneous headwall retreat. Only an ice-cut free face (including already-frozen glacial troughs)
        // can daylight a joint. Remove one panel per glacial episode [D], converting horizontal retreat into
        // vertical loss by the local wall gradient.
        int n = w.Count;
        var wallCut = new Fraction[n];
        for (int i = 0; i < n; i++)
        {
            if (w.IsFrozen[i]) continue;
            for (int e = w.NbrOffset[i]; e < w.NbrOffset[i + 1]; e++)
            {
                int j = w.NbrIdx[e];
                if (w.ElevM[i] <= w.ElevM[j]) continue;

                Fraction cutJ;
                Fraction relief;
                int targetAxis;
                if (w.IsFrozen[j])
                {
                    long jx = w.WinMinIx + (j % w.GridW);
                    long jz = w.WinMinIz + (j / w.GridW);
                    if (!_iceHistory.TryGetValue((jx, jz), out IceQuarry frozenIce)
                        || frozenIce.CutVolumeM3 <= VolumeM3.Zero)
                        continue;
                    cutJ = frozenIce.CutVolumeM3.CubicMeters() / Fraction.Max(F1, w.NodeAreaM2[j]);
                    if (cutJ <= valleyCut[i]) continue;
                    // Frozen node elevation already includes cutJ; do not add cutJ a second time.
                    relief = w.ElevM[i] - w.ElevM[j] - valleyCut[i];
                    targetAxis = j;
                }
                else
                {
                    cutJ = valleyCut[j];
                    if (cutJ <= valleyCut[i]) continue;
                    relief = w.ElevM[i] - w.ElevM[j] + cutJ - valleyCut[i];
                    targetAxis = iceAxis[j];
                }

                Fraction unstable = relief - w.NbrDist[e] * Fraction.Of(0.70); // tan(35 degrees) [D]
                if (unstable <= wallCut[i]) continue;
                Meter gap = JointBlock.IceWallRetreatMeters(Seed, Meter.Meters(w.NodeX[i]), Meter.Meters(w.NodeZ[i]));
                Fraction retreat = Fraction.Min(gap.Meters(), cutJ - valleyCut[i]);
                Fraction cut = Fraction.Min(unstable, retreat * relief / w.NbrDist[e]);
                if (cut <= wallCut[i]) continue;
                wallCut[i] = cut;
                if (valleyCut[i] == F0) iceAxis[i] = targetAxis;
            }
        }

        Fraction valleyDatumF = ValleyDatumAslMeters.Meters();
        for (int i = 0; i < n; i++)
        {
            if (w.IsFrozen[i] || iceAxis[i] < 0) continue;
            Fraction before = w.ElevM[i];
            w.ElevM[i] = Fraction.Max(valleyDatumF, before - valleyCut[i] - wallCut[i]);
            int axis = iceAxis[i];
            long rx, rz;
            if (w.IsFrozen[axis])
            {
                rx = w.WinMinIx + (axis % w.GridW);
                rz = w.WinMinIz + (axis / w.GridW);
            }
            else
            {
                int r = w.Recv[axis];
                if (r < 0) r = i;
                rx = w.WinMinIx + (r % w.GridW);
                rz = w.WinMinIz + (r / w.GridW);
            }
            iceHistory[i] = new IceQuarry(
                AreaM2.SquareMeters(w.NodeAreaM2[i]) * Meter.Meters(before - w.ElevM[i]),
                rx, rz);
        }
    }

    private void CarveCirqueTarns(
        SolveWindow w,
        Fraction[] waterArea,
        Fraction[] iceFlux,
        Fraction[] gradX,
        Fraction[] gradZ,
        IceQuarry[] iceHistory)
    {
        // Sparse spaced N/NE headwater cirque tarns (Hooke 1991 rotational-sliding rock basin behind preserved crystalline riegel sill).
        Fraction cirqueCellM = Fraction.Of(2800.0);
        Fraction minFrozenTarnF = TarnSupportThresholdMeters.Meters();

        // Exclude any 2,800 m cirque cell that already contains a frozen tarn so domain boundaries never spawn duplicate tarns.
        var frozenTarnCells = new HashSet<(long Cx, long Cz)>();
        for (int i = 0; i < w.Count; i++)
        {
            if (!w.IsFrozen[i] || w.FrozenTarnDepthM[i] <= minFrozenTarnF) continue;
            long fcx = (w.NodeX[i] / cirqueCellM).FloorToLong();
            long fcz = (w.NodeZ[i] / cirqueCellM).FloorToLong();
            frozenTarnCells.Add((fcx, fcz));
        }

        var bestNodeByCell = new Dictionary<(long Cx, long Cz), (int NodeIdx, Fraction Score)>();
        for (int iz = 2; iz < w.GridH - 2; iz++)
        {
            int row = iz * w.GridW;
            for (int ix = 2; ix < w.GridW - 2; ix++)
            {
                int i = row + ix;
                if (w.IsFrozen[i]) continue;
                Fraction h = w.ElevM[i];
                if (h < Fraction.Of(3480.0) || h > Fraction.Of(3920.0)) continue;
                if (waterArea[i] < Fraction.Of(100_000.0) || waterArea[i] > Fraction.Of(1_500_000.0)) continue;
                Fraction qIce = iceFlux[i];
                if (qIce < Fraction.Of(6.0e4) || qIce > Fraction.Of(2.2e6)) continue;

                Fraction slp = (gradX[i] * gradX[i] + gradZ[i] * gradZ[i]).Sqrt();
                if (slp > Fraction.Of(0.48)) continue;

                int s0 = w.NbrOffset[i], s1 = w.NbrOffset[i + 1];
                Fraction nbAvg = F0;
                for (int e = s0; e < s1; e++) nbAvg += w.ElevM[w.NbrIdx[e]];
                nbAvg = s1 > s0 ? nbAvg / Fraction.Of(s1 - s0) : h;
                if (h > nbAvg + Fraction.Of(1.5)) continue;

                Fraction neScore = slp > Fraction.Of(0.02)
                    ? F0_5 + F0_5 * ((gradZ[i] * F0_80 - gradX[i] * F0_60) / slp)
                    : F0_65;
                if (neScore < Fraction.Of(0.52)) continue;

                long cx = (w.NodeX[i] / cirqueCellM).FloorToLong();
                long cz = (w.NodeZ[i] / cirqueCellM).FloorToLong();
                var key = (cx, cz);
                if (frozenTarnCells.Contains(key)) continue;
                if (Hash01(cx, cz, Seed + 811) > Fraction.Of(0.42)) continue;

                Fraction sc = neScore * F0_5
                            + (F1 - slp / Fraction.Of(0.48)) * F0_35
                            + ((nbAvg - h) / Fraction.Of(12.0)).Limit01() * Fraction.Of(0.15);
                if (!bestNodeByCell.TryGetValue(key, out var prev) || sc > prev.Score)
                    bestNodeByCell[key] = (i, sc);
            }
        }

        var cirqueKeys = new List<(long Cx, long Cz)>(bestNodeByCell.Keys);
        cirqueKeys.Sort(static (a, b) => a.Cz != b.Cz ? a.Cz.CompareTo(b.Cz) : a.Cx.CompareTo(b.Cx));

        Fraction quarryDepthBase = CirqueQuarryDepthMeters.Meters();
        for (int k = 0; k < cirqueKeys.Count; k++)
        {
            var key = cirqueKeys[k];
            int ci = bestNodeByCell[key].NodeIdx;
            int cix = ci % w.GridW, ciz = ci / w.GridW;
            Fraction wx = w.NodeX[ci], wz = w.NodeZ[ci], ch = w.ElevM[ci];
            Fraction gx = gradX[ci], gz = gradZ[ci];
            Fraction gLen = (gx * gx + gz * gz).Sqrt();
            Fraction ax = gLen > F1e_4 ? gx / gLen : Fraction.Of(0.7071);
            Fraction az = gLen > F1e_4 ? gz / gLen : Fraction.Of(0.7071);

            Fraction radAlongM = Fraction.Max(w.SpacingFrac * Fraction.Of(2.4), Fraction.Of(155.0) + Fraction.Of(65.0) * Hash01(key.Cx, key.Cz, Seed + 829));
            Fraction radCrossM = radAlongM * Fraction.Of(0.68);
            Fraction depth = quarryDepthBase * (F0_80 + Fraction.Of(0.40) * Hash01(key.Cx, key.Cz, Seed + 839));
            int rNodes = Math.Clamp((radAlongM * Fraction.Of(1.35) / w.SpacingFrac).CeilingToInt() + 1, 3, 10);

            Fraction sillH = ch;
            for (int dz = -rNodes; dz <= rNodes; dz++)
            {
                int nz = ciz + dz;
                if ((uint)nz >= (uint)w.GridH) continue;
                int nRow = nz * w.GridW;
                for (int dx = -rNodes; dx <= rNodes; dx++)
                {
                    int nx = cix + dx;
                    if ((uint)nx >= (uint)w.GridW) continue;
                    int ni = nRow + nx;
                    Fraction rx = w.NodeX[ni] - wx, rz = w.NodeZ[ni] - wz;
                    Fraction pA = (rx * ax + rz * az) / radAlongM;
                    Fraction pC = (-rx * az + rz * ax) / radCrossM;
                    Fraction u2 = pA * pA + pC * pC;
                    if (u2 >= F0_72 && u2 <= Fraction.Of(1.25) && w.ElevM[ni] < sillH)
                        sillH = w.ElevM[ni];
                }
            }
            Fraction lipH = Fraction.Max(Fraction.Of(3445.0), sillH + Fraction.Of(2.5));

            for (int dz = -rNodes; dz <= rNodes; dz++)
            {
                int nz = ciz + dz;
                if ((uint)nz >= (uint)w.GridH) continue;
                int nRow = nz * w.GridW;
                for (int dx = -rNodes; dx <= rNodes; dx++)
                {
                    int nx = cix + dx;
                    if ((uint)nx >= (uint)w.GridW) continue;
                    int ni = nRow + nx;
                    if (w.IsFrozen[ni] || w.ElevM[ni] < Fraction.Of(3440.0)) continue;

                    Fraction ntx = w.NodeX[ni];
                    Fraction ntz = w.NodeZ[ni];
                    Fraction rx = ntx - wx, rz = ntz - wz;
                    Fraction jx = rx + GradNoise(ntx * Fraction.Of(0.0042) + Fraction.Of(3.1), ntz * Fraction.Of(0.0042) - Fraction.Of(5.7), Seed + 853) * Fraction.Of(42.0);
                    Fraction jz = rz + GradNoise(ntx * Fraction.Of(0.0042) - Fraction.Of(6.4), ntz * Fraction.Of(0.0042) + Fraction.Of(2.9), Seed + 863) * Fraction.Of(42.0);
                    Fraction pAlong = (jx * ax + jz * az) / radAlongM;
                    Fraction pCross = (-jx * az + jz * ax) / radCrossM;
                    Fraction u2 = pAlong * pAlong + pCross * pCross;
                    if (u2 >= Fraction.Of(0.78)) continue;

                    // Overdeepen the rotational-sliding rock basin behind the natural crystalline riegel sill
                    // without synthetically raising rim terrain, and conserve excavated volume in iceHistory.
                    Fraction before = w.ElevM[ni];
                    Fraction wt = F1 - u2 / Fraction.Of(0.78);
                    Fraction targetFloor = lipH - depth * wt * wt.Sqrt();
                    Fraction valleyConform = F1 - ModelMath.SmoothStep(F10, Fraction.Of(48.0), Fraction.Max(F0, before - ch));
                    Fraction blended = ModelMath.Lerp(before, Fraction.Min(before, targetFloor), valleyConform);
                    Fraction after = Fraction.Max(Fraction.Of(3430.0), blended);
                    if (after < before)
                    {
                        w.ElevM[ni] = after;
                        VolumeM3 excavated = AreaM2.SquareMeters(w.NodeAreaM2[ni]) * Meter.Meters(before - after);
                        IceQuarry existing = iceHistory[ni];
                        if (existing.Present)
                        {
                            iceHistory[ni] = new IceQuarry(existing.CutVolumeM3 + excavated, existing.ReceiverX, existing.ReceiverZ);
                        }
                        else
                        {
                            int r = w.Recv[ni] >= 0 ? w.Recv[ni] : ni;
                            iceHistory[ni] = new IceQuarry(excavated, w.WinMinIx + (r % w.GridW), w.WinMinIz + (r / w.GridW));
                        }
                    }
                }
            }
        }
    }

    private static void EnforceVoronoiDrainage(
        SolveWindow w,
        Meter? maxBreachSourceAsl,
        Meter? maxBreachPathAsl,
        Meter? maxSmoothAsl,
        Fraction smoothWeight)
    {
        int n = w.Count;
        RunVoronoiPriorityFlood(w, outletMask: null, out int popCount);
        var touched = new bool[n];
        bool hasMaxSource = maxBreachSourceAsl.HasValue;
        Fraction maxSourceF = maxBreachSourceAsl?.Meters() ?? F0;
        bool hasMaxPath = maxBreachPathAsl.HasValue;
        Fraction maxPathF = maxBreachPathAsl?.Meters() ?? F0;
        bool hasMaxSmooth = maxSmoothAsl.HasValue;
        Fraction maxSmoothF = maxSmoothAsl?.Meters() ?? F0;

        for (int p = 0; p < popCount; p++)
        {
            int i = w.PopOrder[p];
            if (w.IsFrozen[i]) continue;
            int bp = w.BreachParent[i];
            if (bp < 0) continue;
            if ((!hasMaxSource || w.ElevM[i] < maxSourceF) && (w.Filled[i] - w.ElevM[i]) > Fraction.Of(0.03))
            {
                // Read-only reachability check: only carve if the breach path reaches terrain at or below
                // targetH without hitting an immutable frozen collar node or exceeding maxBreachPathAsl.
                int probe = bp;
                Fraction probeTarget = w.ElevM[i] - Fraction.Of(0.01);
                int probeSteps = 0;
                bool reachable = false;
                while (probe >= 0 && probeSteps++ < 4096)
                {
                    if (w.ElevM[probe] <= probeTarget)
                    {
                        reachable = true;
                        break;
                    }
                    if (w.IsFrozen[probe] || (hasMaxPath && w.ElevM[probe] >= maxPathF))
                        break;
                    probeTarget -= Fraction.Of(0.012);
                    probe = w.BreachParent[probe];
                }
                if (!reachable) continue;

                int cur = bp;
                Fraction targetH = w.ElevM[i] - Fraction.Of(0.01);
                int safety = 0;
                while (cur >= 0 && !w.IsFrozen[cur] && w.ElevM[cur] > targetH
                    && (!hasMaxPath || w.ElevM[cur] < maxPathF) && safety++ < 4096)
                {
                    w.ElevM[cur] = targetH;
                    touched[cur] = true;
                    targetH -= Fraction.Of(0.012);
                    cur = w.BreachParent[cur];
                }
            }
        }

        Fraction[] buf = w.WorkBuf2;
        for (int pass = 0; pass < 2; pass++)
        {
            Array.Copy(w.ElevM, buf, n);
            for (int i = 0; i < n; i++)
            {
                if (w.IsFrozen[i] || touched[i] || (hasMaxSmooth && buf[i] >= maxSmoothF)) continue;
                int s0 = w.NbrOffset[i], s1 = w.NbrOffset[i + 1];
                bool adjTouched = false;
                Fraction sum = F0;
                for (int e = s0; e < s1; e++)
                {
                    int nb = w.NbrIdx[e];
                    if (touched[nb]) adjTouched = true;
                    sum += buf[nb];
                }
                if (adjTouched && s1 > s0)
                {
                    Fraction avg = sum / Fraction.Of(s1 - s0);
                    if (avg < buf[i]) w.ElevM[i] = buf[i] + smoothWeight * (avg - buf[i]);
                }
            }
        }
    }

    private static void BuildDelaunayAdjacency(
        int gridW, int gridH, Fraction[] nodeX, Fraction[] nodeZ,
        out int[] triV0, out int[] triV1, out int[] triV2,
        out Fraction[] nodeAreaM2, out int[] nbrOffset, out int[] nbrIdx,
        out Fraction[] nbrDist, out Fraction[] nbrInvDistSq)
    {
        int n = gridW * gridH;
        int numQuads = (gridW - 1) * (gridH - 1);
        int numTris = numQuads * 2;
        triV0 = new int[numTris];
        triV1 = new int[numTris];
        triV2 = new int[numTris];
        nodeAreaM2 = new Fraction[n];
        var deg = new int[n];

        int tIdx = 0;
        for (int iz = 0; iz < gridH - 1; iz++)
        {
            int row0 = iz * gridW;
            int row1 = row0 + gridW;
            for (int ix = 0; ix < gridW - 1; ix++)
            {
                int a = row0 + ix;
                int b = a + 1;
                int c = row1 + ix + 1;
                int d = row1 + ix;

                bool useBD = ShouldFlipToBD(nodeX[a], nodeZ[a], nodeX[b], nodeZ[b], nodeX[c], nodeZ[c], nodeX[d], nodeZ[d]);
                if (!useBD)
                {
                    triV0[tIdx] = a; triV1[tIdx] = b; triV2[tIdx] = c; tIdx++;
                    triV0[tIdx] = a; triV1[tIdx] = c; triV2[tIdx] = d; tIdx++;

                    Fraction area1 = TriArea(nodeX[a], nodeZ[a], nodeX[b], nodeZ[b], nodeX[c], nodeZ[c]) * InvThree;
                    Fraction area2 = TriArea(nodeX[a], nodeZ[a], nodeX[c], nodeZ[c], nodeX[d], nodeZ[d]) * InvThree;
                    nodeAreaM2[a] += area1 + area2;
                    nodeAreaM2[b] += area1;
                    nodeAreaM2[c] += area1 + area2;
                    nodeAreaM2[d] += area2;
                    deg[a]++; deg[c]++;
                }
                else
                {
                    triV0[tIdx] = a; triV1[tIdx] = b; triV2[tIdx] = d; tIdx++;
                    triV0[tIdx] = b; triV1[tIdx] = c; triV2[tIdx] = d; tIdx++;

                    Fraction area1 = TriArea(nodeX[a], nodeZ[a], nodeX[b], nodeZ[b], nodeX[d], nodeZ[d]) * InvThree;
                    Fraction area2 = TriArea(nodeX[b], nodeZ[b], nodeX[c], nodeZ[c], nodeX[d], nodeZ[d]) * InvThree;
                    nodeAreaM2[a] += area1;
                    nodeAreaM2[b] += area1 + area2;
                    nodeAreaM2[c] += area2;
                    nodeAreaM2[d] += area1 + area2;
                    deg[b]++; deg[d]++;
                }

                deg[a]++; deg[b]++;
                deg[a]++; deg[d]++;
                if (ix == gridW - 2) { deg[b]++; deg[c]++; }
                if (iz == gridH - 2) { deg[d]++; deg[c]++; }
            }
        }

        nbrOffset = new int[n + 1];
        for (int i = 0; i < n; i++) nbrOffset[i + 1] = nbrOffset[i] + deg[i];
        int totalDirEdges = nbrOffset[n];
        nbrIdx = new int[totalDirEdges];
        nbrDist = new Fraction[totalDirEdges];
        nbrInvDistSq = new Fraction[totalDirEdges];
        var writePos = new int[n];
        Array.Copy(nbrOffset, writePos, n);

        int[] localNbrIdx = nbrIdx;
        Fraction[] localNbrDist = nbrDist;
        Fraction[] localNbrInvDistSq = nbrInvDistSq;

        void AddUndirectedEdge(int u, int v)
        {
            Fraction dx = nodeX[v] - nodeX[u];
            Fraction dz = nodeZ[v] - nodeZ[u];
            Fraction d2 = dx * dx + dz * dz;
            Fraction dist = d2.Sqrt();
            Fraction invD2 = F1 / Fraction.Max(F1, d2);
            int pu = writePos[u]++;
            localNbrIdx[pu] = v; localNbrDist[pu] = dist; localNbrInvDistSq[pu] = invD2;
            int pv = writePos[v]++;
            localNbrIdx[pv] = u; localNbrDist[pv] = dist; localNbrInvDistSq[pv] = invD2;
        }

        for (int iz = 0; iz < gridH - 1; iz++)
        {
            int row0 = iz * gridW;
            int row1 = row0 + gridW;
            for (int ix = 0; ix < gridW - 1; ix++)
            {
                int a = row0 + ix, b = a + 1, c = row1 + ix + 1, d = row1 + ix;
                AddUndirectedEdge(a, b);
                AddUndirectedEdge(a, d);
                if (ix == gridW - 2) AddUndirectedEdge(b, c);
                if (iz == gridH - 2) AddUndirectedEdge(d, c);

                int triBase = (iz * (gridW - 1) + ix) * 2;
                if (triV2[triBase] == c) AddUndirectedEdge(a, c);
                else AddUndirectedEdge(b, d);
            }
        }

        // Canonical neighbor sort by global (worldZ, worldX) for deterministic tie-breaking.
        for (int i = 0; i < n; i++)
        {
            int s = nbrOffset[i], e = nbrOffset[i + 1];
            for (int a = s + 1; a < e; a++)
            {
                int keyI = localNbrIdx[a]; Fraction keyD = localNbrDist[a]; Fraction keyInv = localNbrInvDistSq[a];
                Fraction keyZ = nodeZ[keyI], keyX = nodeX[keyI];
                int b = a - 1;
                while (b >= s && (nodeZ[localNbrIdx[b]] > keyZ || (nodeZ[localNbrIdx[b]] == keyZ && nodeX[localNbrIdx[b]] > keyX)))
                {
                    localNbrIdx[b + 1] = localNbrIdx[b];
                    localNbrDist[b + 1] = localNbrDist[b];
                    localNbrInvDistSq[b + 1] = localNbrInvDistSq[b];
                    b--;
                }
                localNbrIdx[b + 1] = keyI; localNbrDist[b + 1] = keyD; localNbrInvDistSq[b + 1] = keyInv;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long PackGlobalTie(long worldIx, long worldIz)
        => unchecked((worldIz << 32) | ((uint)(int)worldIx ^ 0x80000000U));

    private static void RunVoronoiPriorityFlood(SolveWindow w, bool[]? outletMask, out int popCount)
    {
        int n = w.Count;
        Array.Clear(w.Visited, 0, n);
        Array.Fill(w.BreachParent, -1);
        w.Heap.Clear();

        if (outletMask != null)
        {
            for (int i = 0; i < n; i++)
            {
                if (outletMask[i])
                    PushNode(i, w.WinMinIx + (i % w.GridW), w.WinMinIz + (i / w.GridW), w.ElevM, w.Filled, w.Visited, w.Heap);
            }
        }
        else
        {
            for (int x = 0; x < w.GridW; x++)
            {
                PushNode(x, w.WinMinIx + x, w.WinMinIz, w.ElevM, w.Filled, w.Visited, w.Heap);
                PushNode((w.GridH - 1) * w.GridW + x, w.WinMinIx + x, w.WinMinIz + (w.GridH - 1), w.ElevM, w.Filled, w.Visited, w.Heap);
            }
            for (int z = 1; z < w.GridH - 1; z++)
            {
                PushNode(z * w.GridW, w.WinMinIx, w.WinMinIz + z, w.ElevM, w.Filled, w.Visited, w.Heap);
                PushNode(z * w.GridW + (w.GridW - 1), w.WinMinIx + (w.GridW - 1), w.WinMinIz + z, w.ElevM, w.Filled, w.Visited, w.Heap);
            }
        }

        if (w.Heap.Count == 0)
        {
            int bestI = 0;
            for (int i = 1; i < n; i++) if (w.ElevM[i] < w.ElevM[bestI]) bestI = i;
            PushNode(bestI, w.WinMinIx + (bestI % w.GridW), w.WinMinIz + (bestI / w.GridW), w.ElevM, w.Filled, w.Visited, w.Heap);
        }

        popCount = 0;
        Fraction baseEps = Fraction.Of(1.6e-4) * (w.SpacingFrac / Fraction.Of(32.0));
        Fraction invSpacing = F1 / w.SpacingFrac;
        while (w.Heap.Count > 0)
        {
            int cur = w.Heap.Pop(out Fraction curE);
            w.PopOrder[popCount++] = cur;
            int s0 = w.NbrOffset[cur], s1 = w.NbrOffset[cur + 1];
            for (int e = s0; e < s1; e++)
            {
                int nb = w.NbrIdx[e];
                if (w.Visited[nb]) continue;
                w.Visited[nb] = true;
                w.BreachParent[nb] = cur;
                Fraction rawN = w.ElevM[nb];
                Fraction stepW = w.NbrDist[e] * invSpacing;
                Fraction depthBelow = Fraction.Max(F0, curE - rawN);
                Fraction thalwegBias = F1 / (F1 + F0_35 * depthBelow);
                Fraction sinBias = F0_72 + Fraction.Of(0.56) * (F0_5 + F0_5 * w.SinuousGuide[nb]);
                Fraction minFill = curE + baseEps * stepW * thalwegBias * sinBias;
                Fraction fillN = rawN < minFill ? minFill : rawN;
                w.Filled[nb] = fillN;
                w.Heap.Push(nb, fillN, PackGlobalTie(w.WinMinIx + (nb % w.GridW), w.WinMinIz + (nb / w.GridW)));
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PushNode(int i, long worldIx, long worldIz, Fraction[] raw, Fraction[] filled, bool[] visited, FastMinHeap heap)
    {
        if (visited[i]) return;
        visited[i] = true;
        filled[i] = raw[i];
        heap.Push(i, raw[i], PackGlobalTie(worldIx, worldIz));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ShouldFlipToBD(
        Fraction ax, Fraction az, Fraction bx, Fraction bz,
        Fraction cx, Fraction cz, Fraction dx, Fraction dz)
    {
        // Guard against non-convex jittered quads first: always select the interior diagonal so
        // both triangles have strictly positive orientation (never inverted/overlapping).
        Fraction cABC = (bx - ax) * (cz - az) - (bz - az) * (cx - ax);
        Fraction cCDA = (dx - cx) * (az - cz) - (dz - cz) * (ax - cx);
        if (cABC <= F0 || cCDA <= F0) return true;

        Fraction cDAB = (ax - dx) * (bz - dz) - (az - dz) * (bx - dx);
        Fraction cBCD = (cx - bx) * (dz - bz) - (cz - bz) * (dx - bx);
        if (cDAB <= F0 || cBCD <= F0) return false;

        Fraction bax = ax - bx, baz = az - bz, bcx = cx - bx, bcz = cz - bz;
        Fraction dcx = cx - dx, dcz = cz - dz, dax = ax - dx, daz = az - dz;
        Fraction dotB = bax * bcx + baz * bcz;
        Fraction crsB = (bax * bcz - baz * bcx).Abs();
        Fraction dotD = dcx * dax + dcz * daz;
        Fraction crsD = (dcx * daz - dcz * dax).Abs();
        return (dotB * crsD + dotD * crsB) < F0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction TriArea(
        Fraction ax, Fraction az, Fraction bx, Fraction bz, Fraction cx, Fraction cz)
        => F0_5 * ((bx - ax) * (cz - az) - (cx - ax) * (bz - az)).Abs();

    private static int CompareFractions(Fraction a, Fraction b)
        => a < b ? -1 : (a > b ? 1 : 0);

    private sealed class FastMinHeap
    {
        private readonly int[] _idx;
        private readonly Fraction[] _key;
        private readonly long[] _tie;
        public int Count { get; private set; }

        public FastMinHeap(int cap)
        {
            _idx = new int[cap + 1];
            _key = new Fraction[cap + 1];
            _tie = new long[cap + 1];
        }

        public void Clear() => Count = 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Less(Fraction kA, long tA, Fraction kB, long tB)
            => kA < kB || (kA == kB && tA < tB);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push(int idx, Fraction key, long tie)
        {
            int i = ++Count;
            while (i > 1)
            {
                int p = i >> 1;
                if (!Less(key, tie, _key[p], _tie[p])) break;
                _idx[i] = _idx[p];
                _key[i] = _key[p];
                _tie[i] = _tie[p];
                i = p;
            }
            _idx[i] = idx;
            _key[i] = key;
            _tie[i] = tie;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Pop(out Fraction key)
        {
            int topIdx = _idx[1];
            key = _key[1];
            int lastIdx = _idx[Count];
            Fraction lastKey = _key[Count];
            long lastTie = _tie[Count--];
            int i = 1;
            int half = Count >> 1;
            while (i <= half)
            {
                int c = i << 1;
                if (c < Count && Less(_key[c + 1], _tie[c + 1], _key[c], _tie[c])) c++;
                if (!Less(_key[c], _tie[c], lastKey, lastTie)) break;
                _idx[i] = _idx[c];
                _key[i] = _key[c];
                _tie[i] = _tie[c];
                i = c;
            }
            if (Count > 0)
            {
                _idx[i] = lastIdx;
                _key[i] = lastKey;
                _tie[i] = lastTie;
            }
            return topIdx;
        }
    }
}
