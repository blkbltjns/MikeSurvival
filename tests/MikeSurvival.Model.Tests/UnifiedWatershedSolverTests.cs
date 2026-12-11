using System;
using System.Collections.Generic;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled system-invariant test suite for <see cref="UnifiedWatershedSolver"/>:
/// 1. Strict two-world observer invariance (24 h live ticking + thunderstorm vs. catch-up -> 0.000000 diff).
/// 2. Dry-pond detention &amp; rim-overflow with &lt; 1e-5 mass conservation.
/// 3. Two-trees-same-macrocell 2 m spatial moisture contrast (dry rocky ledge &lt;= 0.35 vs. snowdrift/bank &gt;= 0.85).
/// 4. Headwater spring emergence via Darcy seepage strictly above S_fc (zero rain, zero ET, &lt; 1e-5 mass error).
/// 5. Player dug 2 m ditch diversion &amp; localized soil wetting via ApplyTerrainDelta2m.
/// 6. Full 365-day Oct-1 water-year mass conservation (&lt; 1e-5) &amp; BuildClimateSummary2m physical realism.
/// 7. Upstream-to-downstream SubBasinMouthHydrograph downhill junction handoff.
/// </summary>
public sealed class UnifiedWatershedSolverTests
{
    private static UnifiedSubBasinDescriptor CreateDescriptor(
        int width,
        int height,
        int pourX,
        int pourZ,
        double minElevM,
        double maxElevM,
        double pourElevM,
        long inBasinCount,
        UnifiedSubBasinId? id = null,
        UnifiedSubBasinId[]? upstreamIds = null,
        UnifiedUpstreamEntryCell[]? entryCells = null)
    {
        double areaM2 = inBasinCount * 4.0;
        return new UnifiedSubBasinDescriptor(
            id: id ?? UnifiedSubBasinId.FromPourPoint(pourX, pourZ),
            downstreamSubBasinId: UnifiedSubBasinId.None,
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: height,
            cellSizeMeters: UnifiedWatershedConstants.CellSizeMeters,
            drainageAreaM2: AreaM2.SquareMeters(areaM2),
            totalUpstreamDrainageAreaM2: AreaM2.SquareMeters(areaM2),
            inBasinCellCount: inBasinCount,
            pourPointCellX: pourX,
            pourPointCellZ: pourZ,
            minElevAslMeters: Meter.Create(minElevM),
            maxElevAslMeters: Meter.Create(maxElevM),
            pourPointElevAslMeters: Meter.Create(pourElevM),
            upstreamSubBasinIds: upstreamIds ?? Array.Empty<UnifiedSubBasinId>(),
            upstreamEntryCells: entryCells ?? Array.Empty<UnifiedUpstreamEntryCell>());
    }

    private static (Fraction Nx, Fraction Ny, Fraction Nz) ComputeNormal(double[,] elev, int x, int z, int w, int h)
    {
        int xL = Math.Max(0, x - 1);
        int xR = Math.Min(w - 1, x + 1);
        int zU = Math.Max(0, z - 1);
        int zD = Math.Min(h - 1, z + 1);
        double dzdx = xR > xL ? (elev[z, xR] - elev[z, xL]) / ((xR - xL) * 2.0) : 0.0;
        double dzdz = zD > zU ? (elev[zD, x] - elev[zU, x]) / ((zD - zU) * 2.0) : 0.0;
        double nx = -dzdx;
        double ny = 1.0;
        double nz = -dzdz;
        double inv = 1.0 / Math.Sqrt(nx * nx + ny * ny + nz * nz);
        return (Fraction.Of(nx * inv), Fraction.Of(ny * inv), Fraction.Of(nz * inv));
    }

    // =========================================================================
    // TEST 1: Strict Two-World Observer Invariance (24 h + Thunderstorm -> 0.0 diff)
    // =========================================================================
    [Fact]
    public void StrictTwoWorldObserverInvariance_24hLiveVsCatchUp_BitExactZeroDiff()
    {
        const int w = 48;
        const int h = 48;
        var elev = new double[h, w];
        var cells = new UnifiedCell2mStatic[w * h];
        var initDyn = new UnifiedCell2mDynamic[w * h];
        long inBasinCount = 0;

        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                double cx = (x - w * 0.5) * 2.0;
                double e = 2880.0 - z * 0.42 + Math.Abs(cx) * 0.16;
                // Natural midslope hollow/pond around (w/2, 22)
                double dxp = (x - w * 0.5) * 2.0;
                double dzp = (z - 22) * 2.0;
                double rp = Math.Sqrt(dxp * dxp + dzp * dzp);
                if (rp < 12.0)
                    e -= 1.2 * (1.0 - rp / 12.0);
                elev[z, x] = e;
            }
        }

        double thetaE = UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                bool inBasin = x >= 2 && x < w - 2 && z >= 2 && z < h - 2;
                if (inBasin) inBasinCount++;
                bool bareRock = x < 12 && z < 20;
                double reg = bareRock ? 0.0 : (0.90 - 0.35 * (z / (double)h));
                var (nx, ny, nz) = ComputeNormal(elev, x, z, w, h);

                cells[idx] = new UnifiedCell2mStatic(
                    elevAslMeters: Meter.Create(elev[z, x]),
                    regolithDepthMeters: Meter.Create(reg),
                    normalX: nx, normalY: ny, normalZ: nz,
                    canopyShadeFrac: Fraction.Of(bareRock ? 0.0 : 0.40),
                    canopySnowPassFrac: Fraction.Of(bareRock ? 1.0 : 0.72),
                    windDriftMultFrac: Fraction.One,
                    treeLai: LeafAreaIndex.Of(bareRock ? 0.0 : 3.4),
                    rootDepthMeters: Meter.Create(bareRock ? 0.0 : 1.1),
                    inBasin: inBasin);

                double soilCap = reg * thetaE;
                bool inStream = Math.Abs(x - w / 2) <= 1 && z >= 12 && inBasin;
                initDyn[idx] = new UnifiedCell2mDynamic(
                    sweMeters: Meter.Create((z < 18 && inBasin) ? 0.28 : 0.0),
                    soilWaterMeters: Meter.Create(inBasin ? soilCap * (z < 24 ? 0.78 : 0.45) : 0.0),
                    surfaceDepthMeters: Meter.Create(inStream ? 0.14 : 0.0),
                    cumInfilMeters: Meter.Create(0.01),
                    qxM2PerSec: Fraction.Zero,
                    qzM2PerSec: Fraction.Zero,
                    canopyStoreMeters: Meter.Zero,
                    lossAccumMeters: Meter.Zero);
            }
        }

        var desc = CreateDescriptor(w, h, w / 2, h - 3, 2855.0, 2900.0, elev[h - 3, w / 2], inBasinCount);
        var staticGrid = new UnifiedBasinStaticGrid(desc, cells);
        WorldTimeSeconds t0 = WorldTimeSeconds.FromDays(15.0); // mid-May

        var worldLive = new UnifiedWatershedSolver(staticGrid, initialTime: t0);
        var worldCatchUp = new UnifiedWatershedSolver(staticGrid, initialTime: t0);
        worldLive.InitializeDynamicState(initDyn, t0);
        worldCatchUp.InitializeDynamicState(initDyn, t0);

        // Deterministic 24-hour forcing with diurnal sun + afternoon thunderstorm (hours 14.0..15.0, 28 mm/hr)
        UnifiedWatershedForcing ForcingAt(WorldTimeSeconds ts)
        {
            double elapsedHours = (ts - t0).Seconds().ToDisplayDouble() / 3600.0;
            bool inStorm = elapsedHours >= 14.0 && elapsedHours < 15.0;
            double precipMmHr = inStorm ? 28.0 : 0.0;
            double tempC = 7.0 + 7.5 * Math.Sin((elapsedHours - 6.0) * Math.PI / 12.0) - (inStorm ? 3.5 : 0.0);
            double sunElev = Math.Max(0.0, Math.Sin((elapsedHours - 6.0) * Math.PI / 12.0));
            double solarWm2 = sunElev * (inStorm ? 140.0 : 820.0);
            double vpdKpa = inStorm ? 0.18 : (0.45 + 0.95 * sunElev);
            UnifiedWatershedForcing.ComputeSolarUnitDirection40N(ts, 121, out Fraction sx, out Fraction sy, out Fraction sz);

            return UnifiedWatershedForcing.FromPrecipMmPerHour(
                PrecipRateMmPerHour.MmPerHour(precipMmHr),
                TempC.C(tempC),
                Meter.Create(2870.0),
                IrradianceWPerM2.WPerM2(solarWm2),
                sx, sy, sz,
                SpeedMps.Mps(Fraction.Of(inStorm ? 9.5 : 3.2)),
                PressureKpa.Kpa(vpdKpa));
        }

        // World A: live 1-minute ticking for 24 hours (1,440 ticks)
        const int totalMinutes = 1440;
        for (int m = 0; m < totalMinutes; m++)
        {
            worldLive.AdvanceCanonicalMinutes(1, ForcingAt, sweSubStepsPerMinute: 4);
            if ((m % 120) == 0)
            {
                // Periodic observer reads must never perturb simulation state
                _ = worldLive.GetCellDynamic(w / 2, 22);
                _ = worldLive.GetSoilSaturationFrac(w / 2, 22);
            }
        }

        // World B: unattended 24-hour catch-up in one call
        worldCatchUp.AdvanceCanonicalMinutes(totalMinutes, ForcingAt, sweSubStepsPerMinute: 4);

        Assert.Equal(worldLive.CurrentWorldTime, worldCatchUp.CurrentWorldTime);

        double maxDiff = 0.0;
        double maxSurf = 0.0;
        double totalSwe = 0.0;
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                UnifiedCell2mDynamic a = worldLive.GetCellDynamic(x, z);
                UnifiedCell2mDynamic b = worldCatchUp.GetCellDynamic(x, z);
                maxDiff = Math.Max(maxDiff, Math.Abs(a.SweMeters.Meters().ToDisplayDouble() - b.SweMeters.Meters().ToDisplayDouble()));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.SoilWaterMeters.Meters().ToDisplayDouble() - b.SoilWaterMeters.Meters().ToDisplayDouble()));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.SurfaceDepthMeters.Meters().ToDisplayDouble() - b.SurfaceDepthMeters.Meters().ToDisplayDouble()));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.CumInfilMeters.Meters().ToDisplayDouble() - b.CumInfilMeters.Meters().ToDisplayDouble()));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.QxM2PerSec.ToDisplayDouble() - b.QxM2PerSec.ToDisplayDouble()));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.QzM2PerSec.ToDisplayDouble() - b.QzM2PerSec.ToDisplayDouble()));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.CanopyStoreMeters.Meters().ToDisplayDouble() - b.CanopyStoreMeters.Meters().ToDisplayDouble()));
                maxDiff = Math.Max(maxDiff, Math.Abs(a.LossAccumMeters.Meters().ToDisplayDouble() - b.LossAccumMeters.Meters().ToDisplayDouble()));
                maxSurf = Math.Max(maxSurf, a.SurfaceDepthMeters.Meters().ToDisplayDouble());
                totalSwe += a.SweMeters.Meters().ToDisplayDouble();
            }
        }

        Assert.Equal(0.0, maxDiff);
        Assert.Equal(
            worldLive.CumulativeMouthOutflowM3.CubicMeters().ToDisplayDouble(),
            worldCatchUp.CumulativeMouthOutflowM3.CubicMeters().ToDisplayDouble());

        // Verify mouth hydrograph matches bit-for-bit across sampled hours
        for (int hr = 1; hr <= 24; hr++)
        {
            WorldTimeSeconds sampleTs = t0 + WorldSeconds.Seconds(hr * 3600.0);
            Assert.Equal(
                worldLive.MouthHydrograph.SampleOutflow(sampleTs),
                worldCatchUp.MouthHydrograph.SampleOutflow(sampleTs));
        }

        // Verify real physical activity + strict mass conservation
        UnifiedBasinMassAudit audit = worldLive.ComputeMassAudit();
        Assert.True(maxSurf > 0.05, $"Expected active pond/stream depth, got {maxSurf:F4} m.");
        Assert.True(worldLive.CumulativeMouthOutflowM3.CubicMeters().ToDisplayDouble() > 1.0,
            "Expected measurable pour-point discharge after 24 h + thunderstorm.");
        Assert.True(totalSwe > 0.0, "Expected residual high-elevation snowpack.");
        Assert.True(audit.RelativeMassErrorFrac.ToDisplayDouble() < 1e-5,
            $"Expected < 1e-5 mass error, got {audit.RelativeMassErrorFrac.ToDisplayDouble():E3}.");
    }

    // =========================================================================
    // TEST 2: Dry-Pond Detention & Rim-Overflow + < 1e-5 Mass Conservation
    // =========================================================================
    [Fact]
    public void DryPondDetentionAndRimOverflow_LightStormTrapped_HeavyStormSpillsWithMassClosure()
    {
        const int w = 96;
        const int h = 96;
        const double dx = 2.0;
        const double rimElev = 2720.0;
        const int pondCx = 48;
        const int pondCz = 40;
        const int lipZ = 50;
        const int outletZ = 82;

        var cells = new UnifiedCell2mStatic[w * h];
        long inBasinCount = 0;

        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                double dpx = (x - pondCx) * dx;
                double dpz = (z - pondCz) * dx;
                double rPond = Math.Sqrt(dpx * dpx + dpz * dpz);

                bool inUpper = x >= 24 && x <= 72 && z >= 16 && z <= lipZ;
                bool inChute = x >= pondCx - 2 && x <= pondCx + 2 && z > lipZ && z <= outletZ;
                bool inBasin = inUpper || inChute;
                if (!inBasin)
                {
                    cells[idx] = new UnifiedCell2mStatic(
                        Meter.Create(2800.0), Meter.Zero,
                        Fraction.Zero, Fraction.One, Fraction.Zero,
                        Fraction.Zero, Fraction.One, Fraction.One,
                        LeafAreaIndex.Zero, Meter.Zero, inBasin: false);
                    continue;
                }

                inBasinCount++;
                double elev;
                if (inUpper)
                {
                    // 2.5 m deep closed dry bowl (radius 20 m) draining solely over a narrow spill notch at z = lipZ
                    if (rPond < 20.0)
                    {
                        double t = 1.0 - rPond / 20.0;
                        elev = rimElev - 2.5 * t * t;
                    }
                    else
                    {
                        elev = rimElev + 0.14 * (rPond - 20.0);
                    }

                    if (z == lipZ && Math.Abs(x - pondCx) > 1)
                        elev = Math.Max(elev, rimElev + 4.0);
                    if (z == lipZ && Math.Abs(x - pondCx) <= 1)
                        elev = rimElev;
                }
                else
                {
                    double bankWall = Math.Abs(x - pondCx) * 1.1;
                    elev = (rimElev - 0.25) - (z - (lipZ + 1)) * 0.25 + bankWall;
                }

                // Pure bedrock (regolith = 0) -> 100% instant sheet runoff into the dry pond
                cells[idx] = new UnifiedCell2mStatic(
                    Meter.Create(elev), Meter.Zero,
                    Fraction.Zero, Fraction.One, Fraction.Zero,
                    Fraction.Zero, Fraction.One, Fraction.One,
                    LeafAreaIndex.Zero, Meter.Zero, inBasin: true);
            }
        }

        var desc = CreateDescriptor(w, h, pondCx, outletZ, 2710.0, 2735.0, 2712.0, inBasinCount);
        var physics = new UnifiedWatershedPhysicsParams(
            kSatVertMps: SpeedMps.Zero,
            kSatLatMps: SpeedMps.Zero,
            psiFMeters: Meter.Create(0.10),
            thetaE: UnifiedWatershedConstants.ThetaE,
            sFc: UnifiedWatershedConstants.SFc,
            sWp: Fraction.Of(0.14),
            lapseCPerM: Fraction.Of(0.0065),
            hockTempFactorMpsPerC: UnifiedWatershedPhysicsParams.Default.HockTempFactorMpsPerC,
            hockRadFactorMpsPerCWm2: UnifiedWatershedPhysicsParams.Default.HockRadFactorMpsPerCWm2,
            hoodSublimRateCoeff: UnifiedWatershedPhysicsParams.Default.HoodSublimRateCoeff,
            manningN: ManningRoughness.Of(Fraction.Of(0.040)),
            gravityMps2: UnifiedWatershedConstants.GravityMps2);

        var solver = new UnifiedWatershedSolver(new UnifiedBasinStaticGrid(desc, cells), physics);

        static UnifiedWatershedForcing StormForcing(double precipMmHr)
            => UnifiedWatershedForcing.FromPrecipMmPerHour(
                PrecipRateMmPerHour.MmPerHour(precipMmHr),
                TempC.C(14.0),
                Meter.Create(rimElev),
                IrradianceWPerM2.Zero,
                Fraction.Zero, Fraction.One, Fraction.Zero,
                SpeedMps.Zero,
                PressureKpa.Zero);

        // Phase A: Light shower (18 mm/hr for 10 min -> ~21 m^3 << pond detention volume ~520 m^3)
        solver.AdvanceCanonicalMinutes(10, _ => StormForcing(18.0), sweSubStepsPerMinute: 24);

        UnifiedBasinMassAudit auditA = solver.ComputeMassAudit();
        double pondDepthA = solver.GetCellDynamic(pondCx, pondCz).SurfaceDepthMeters.Meters().ToDisplayDouble();
        double pondWseA = solver.GetCellStatic(pondCx, pondCz).ElevAslMeters.Meters().ToDisplayDouble() + pondDepthA;
        UnifiedCell2mDynamic lipA = solver.GetCellDynamic(pondCx, lipZ);
        double lipDepthA = lipA.SurfaceDepthMeters.Meters().ToDisplayDouble();
        double lipFluxSouthA = lipA.QzM2PerSec.ToDisplayDouble();
        double outletVolA = solver.CumulativeMouthOutflowM3.CubicMeters().ToDisplayDouble();

        Assert.True(pondDepthA > 0.05, $"Expected pond to capture light storm, got depth={pondDepthA:F4} m.");
        Assert.True(pondWseA < rimElev - 0.5, $"Expected pond WSE ({pondWseA:F2}) well below rim ({rimElev:F2}).");
        Assert.True(lipDepthA < 0.005, $"Expected zero rim overflow during light storm, got lipDepth={lipDepthA:F5} m.");
        Assert.True(lipFluxSouthA <= 1e-4, $"Expected zero spill flux across pond rim, got qz={lipFluxSouthA:E3} m^2/s.");
        Assert.True(outletVolA < 2.0, $"Expected no pond spill at outlet (only direct chute rain), got {outletVolA:F3} m^3.");
        Assert.True(auditA.RelativeMassErrorFrac.ToDisplayDouble() < 1e-5,
            $"Phase A mass error too large: {auditA.RelativeMassErrorFrac.ToDisplayDouble():E3}.");

        // Phase B: Heavy cloudburst (720 mm/hr for 12 min + 5 min routing) -> MUST fill pond to rim & spill to outlet!
        solver.AdvanceCanonicalMinutes(12, _ => StormForcing(720.0), sweSubStepsPerMinute: 32);
        solver.AdvanceCanonicalMinutes(5, _ => StormForcing(0.0), sweSubStepsPerMinute: 48);

        UnifiedBasinMassAudit auditB = solver.ComputeMassAudit();
        double pondDepthB = solver.GetCellDynamic(pondCx, pondCz).SurfaceDepthMeters.Meters().ToDisplayDouble();
        double pondWseB = solver.GetCellStatic(pondCx, pondCz).ElevAslMeters.Meters().ToDisplayDouble() + pondDepthB;
        double lipDepthB = solver.GetCellDynamic(pondCx, lipZ).SurfaceDepthMeters.Meters().ToDisplayDouble();
        double outletVolB = solver.CumulativeMouthOutflowM3.CubicMeters().ToDisplayDouble();

        Assert.True(pondWseB >= rimElev - 0.02, $"Expected pond WSE ({pondWseB:F3}) to reach rim ({rimElev:F2}).");
        Assert.True(lipDepthB > 0.02, $"Expected active overflow across rim notch, got lipDepth={lipDepthB:F4} m.");
        Assert.True(outletVolB > 50.0, $"Expected substantial downstream outlet spill, got {outletVolB:F2} m^3.");
        Assert.True(auditB.RelativeMassErrorFrac.ToDisplayDouble() < 1e-5,
            $"Phase B mass error too large: {auditB.RelativeMassErrorFrac.ToDisplayDouble():E3}.");
    }

    // =========================================================================
    // TEST 3: Two-Trees-Same-Macrocell 2 m Spatial Moisture Contrast
    // =========================================================================
    [Fact]
    public void TwoTreesSameMacrocell_DryRockyLedgeVsSnowdriftBank_HighMoistureContrast()
    {
        // Both Tree A (x=10, z=16) and Tree B (x=19, z=16) sit 18 m (~60 ft) apart inside macrocell (0, 0) [0..31, 0..31]!
        const int w = 32;
        const int h = 32;
        const int treeAX = 10;
        const int treeAZ = 16;
        const int treeBX = 19;
        const int treeBZ = 16;

        Assert.Equal(treeAX / UnifiedWatershedConstants.Cells2mPerMacro64, treeBX / UnifiedWatershedConstants.Cells2mPerMacro64);
        Assert.Equal(treeAZ / UnifiedWatershedConstants.Cells2mPerMacro64, treeBZ / UnifiedWatershedConstants.Cells2mPerMacro64);

        var elev = new double[h, w];
        var cells = new UnifiedCell2mStatic[w * h];
        var initDyn = new UnifiedCell2mDynamic[w * h];
        long inBasinCount = 0;

        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                // West half (x <= 14): raised rocky shoulder (+3.5 m above east swale)
                // East half (x >= 16): gently sloping swale/stream bank around x = 19..21
                double ridgeBump = x <= 14 ? (3.5 - 0.05 * Math.Abs(x - treeAX)) : 0.0;
                double swaleDip = Math.Abs(x - (treeBX + 1)) <= 2 ? -0.35 * (1.0 - Math.Abs(x - (treeBX + 1)) / 3.0) : 0.0;
                elev[z, x] = 2900.0 - z * 0.20 + ridgeBump + swaleDip;
            }
        }

        double thetaE = UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                bool inBasin = x >= 1 && x < w - 1 && z >= 1 && z < h - 1;
                if (inBasin) inBasinCount++;
                var (nx, ny, nz) = ComputeNormal(elev, x, z, w, h);

                bool onRockyLedge = x <= 14;
                double reg = onRockyLedge ? 0.22 : 0.80;
                double shade = onRockyLedge ? 0.10 : 0.35;
                double lai = onRockyLedge ? 2.2 : 3.5;

                cells[idx] = new UnifiedCell2mStatic(
                    elevAslMeters: Meter.Create(elev[z, x]),
                    regolithDepthMeters: Meter.Create(reg),
                    normalX: nx, normalY: ny, normalZ: nz,
                    canopyShadeFrac: Fraction.Of(shade),
                    canopySnowPassFrac: Fraction.Of(0.80),
                    windDriftMultFrac: Fraction.One,
                    treeLai: LeafAreaIndex.Of(lai),
                    rootDepthMeters: Meter.Create(onRockyLedge ? 0.22 : 0.75),
                    inBasin: inBasin);

                // Snowdrift right upslope/beside Tree B (x = 18..21, z = 12..17) + shallow bankside rivulet
                bool inSnowdrift = inBasin && x >= treeBX - 1 && x <= treeBX + 2 && z >= treeBZ - 4 && z <= treeBZ + 1;
                bool inRivulet = inBasin && x == treeBX + 1 && z >= 10 && z <= 24;
                double cap = reg * thetaE;
                double initSat = onRockyLedge ? 0.28 : 0.72;

                initDyn[idx] = new UnifiedCell2mDynamic(
                    sweMeters: Meter.Create(inSnowdrift ? 0.38 : 0.0),
                    soilWaterMeters: Meter.Create(inBasin ? cap * initSat : 0.0),
                    surfaceDepthMeters: Meter.Create(inRivulet ? 0.12 : 0.0),
                    cumInfilMeters: Meter.Create(0.005),
                    qxM2PerSec: Fraction.Zero,
                    qzM2PerSec: Fraction.Zero,
                    canopyStoreMeters: Meter.Zero,
                    lossAccumMeters: Meter.Zero);
            }
        }

        var desc = CreateDescriptor(w, h, treeBX + 1, h - 2, 2893.0, 2905.0, elev[h - 2, treeBX + 1], inBasinCount);
        var solver = new UnifiedWatershedSolver(new UnifiedBasinStaticGrid(desc, cells));
        solver.InitializeDynamicState(initDyn);

        // 8 hours of warm, bright Colorado spring afternoon (zero rain)
        UnifiedWatershedForcing springAfternoon = new(
            precipRateMps: SpeedMps.Zero,
            tempRefC: TempC.C(14.5),
            refElevAslMeters: Meter.Create(2900.0),
            solarIrradianceWPerM2: IrradianceWPerM2.WPerM2(780.0),
            sunDirX: Fraction.Of(0.20),
            sunDirY: Fraction.Of(0.84),
            sunDirZ: Fraction.Of(0.50),
            windSpeedMps: SpeedMps.Mps(Fraction.Of(2.5)),
            vpdKpa: PressureKpa.Kpa(1.35));

        solver.AdvanceCanonicalMinutes(480, _ => springAfternoon, sweSubStepsPerMinute: 6);

        double satLedge = solver.GetSoilSaturationFrac(treeAX, treeAZ).ToDisplayDouble();
        double satSnowBank = solver.GetSoilSaturationFrac(treeBX, treeBZ).ToDisplayDouble();

        Assert.True(satLedge <= 0.35, $"Dry rocky ledge tree should stay dry (<= 0.35), got {satLedge:F3}.");
        Assert.True(satSnowBank >= 0.85, $"Snowdrift/bank tree 60 ft away should saturate (>= 0.85), got {satSnowBank:F3}.");
        Assert.True(satSnowBank - satLedge >= 0.50,
            $"Expected >= 0.50 moisture contrast inside one 64 m macrocell, got {satSnowBank - satLedge:F3}.");
    }

    // =========================================================================
    // TEST 4: Headwater Spring Emergence (Zero Rain, Zero ET, Strictly > S_fc)
    // =========================================================================
    [Fact]
    public void HeadwaterSpringEmergence_DarcySeepageStrictlyAboveSfc_ExfiltratesRealSpring()
    {
        const int w = 64;
        const int h = 64;
        var cells = new UnifiedCell2mStatic[w * h];
        var initDynBelowFc = new UnifiedCell2mDynamic[w * h];
        var initDynWet = new UnifiedCell2mDynamic[w * h];
        long inBasinCount = 0;

        double thetaE = UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                bool inBasin = x >= 2 && x < w - 2 && z >= 2 && z < h - 2;
                if (inBasin) inBasinCount++;
                double elev = 3000.0 - z * 0.45;
                // Thick upper soil (1.40 m) pinching down to thin 0.15 m soil at midslope bedrock lip (z >= 34)
                double reg = z < 28 ? 1.40 : (z < 36 ? 1.40 - 1.25 * ((z - 28) / 8.0) : 0.15);

                cells[idx] = new UnifiedCell2mStatic(
                    elevAslMeters: Meter.Create(elev),
                    regolithDepthMeters: Meter.Create(inBasin ? reg : 0.0),
                    normalX: Fraction.Zero, normalY: Fraction.Of(0.975), normalZ: Fraction.Of(0.22),
                    canopyShadeFrac: Fraction.Of(0.30),
                    canopySnowPassFrac: Fraction.One,
                    windDriftMultFrac: Fraction.One,
                    treeLai: LeafAreaIndex.Zero,
                    rootDepthMeters: Meter.Create(0.40),
                    inBasin: inBasin);

                double cap = reg * thetaE;
                initDynBelowFc[idx] = new UnifiedCell2mDynamic(
                    Meter.Zero, Meter.Create(inBasin ? cap * 0.45 : 0.0),
                    Meter.Zero, Meter.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);

                initDynWet[idx] = new UnifiedCell2mDynamic(
                    Meter.Zero, Meter.Create(inBasin ? cap * (z < 34 ? 0.96 : 0.92) : 0.0),
                    Meter.Zero, Meter.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);
            }
        }

        var desc = CreateDescriptor(w, h, w / 2, h - 3, 2970.0, 3000.0, 2972.0, inBasinCount);
        var physics = new UnifiedWatershedPhysicsParams(
            kSatVertMps: SpeedMps.Mps(Fraction.Of(1.0e-5)),
            kSatLatMps: SpeedMps.Mps(Fraction.Of(2.5e-3)), // high-conductivity macropore colluvium
            psiFMeters: Meter.Create(0.15),
            thetaE: UnifiedWatershedConstants.ThetaE,
            sFc: UnifiedWatershedConstants.SFc,
            sWp: Fraction.Of(0.14),
            lapseCPerM: Fraction.Of(0.0065),
            hockTempFactorMpsPerC: UnifiedWatershedPhysicsParams.Default.HockTempFactorMpsPerC,
            hockRadFactorMpsPerCWm2: UnifiedWatershedPhysicsParams.Default.HockRadFactorMpsPerCWm2,
            hoodSublimRateCoeff: UnifiedWatershedPhysicsParams.Default.HoodSublimRateCoeff,
            manningN: UnifiedWatershedConstants.ManningN,
            gravityMps2: UnifiedWatershedConstants.GravityMps2);

        // Zero rain, zero solar, zero VPD, 0 C -> zero ET, pure underground Darcy seepage!
        UnifiedWatershedForcing zeroRainZeroEt = new(
            SpeedMps.Zero, TempC.C(0.0), Meter.Create(3000.0),
            IrradianceWPerM2.Zero, Fraction.Zero, Fraction.One, Fraction.Zero,
            SpeedMps.Zero, PressureKpa.Zero);

        // Part A: Below field capacity (S = 0.45 < S_fc = 0.5024) -> ZERO Darcy seepage, ZERO spring!
        var drySolver = new UnifiedWatershedSolver(new UnifiedBasinStaticGrid(desc, cells), physics);
        drySolver.ClearOutletCells();
        drySolver.InitializeDynamicState(initDynBelowFc);
        drySolver.AdvanceCanonicalMinutes(60, _ => zeroRainZeroEt, sweSubStepsPerMinute: 0);

        double maxDryShift = 0.0;
        double maxDrySurf = 0.0;
        for (int z = 2; z < h - 2; z++)
        {
            for (int x = 2; x < w - 2; x++)
            {
                int idx = z * w + x;
                UnifiedCell2mDynamic d = drySolver.GetCellDynamic(x, z);
                maxDryShift = Math.Max(maxDryShift, Math.Abs(d.SoilWaterMeters.Meters().ToDisplayDouble() - initDynBelowFc[idx].SoilWaterMeters.Meters().ToDisplayDouble()));
                maxDrySurf = Math.Max(maxDrySurf, d.SurfaceDepthMeters.Meters().ToDisplayDouble());
            }
        }
        Assert.Equal(0.0, maxDryShift);
        Assert.Equal(0.0, maxDrySurf);

        // Part B: Wet above field capacity -> real headwater spring exfiltrates & flows downhill!
        var springSolver = new UnifiedWatershedSolver(new UnifiedBasinStaticGrid(desc, cells), physics);
        springSolver.InitializeDynamicState(initDynWet);
        springSolver.AdvanceCanonicalMinutes(180, _ => zeroRainZeroEt, sweSubStepsPerMinute: 4);

        int springCells = 0;
        double maxSpringDepth = 0.0;
        for (int z = 2; z < h - 2; z++)
        {
            for (int x = 2; x < w - 2; x++)
            {
                double hSurf = springSolver.GetCellDynamic(x, z).SurfaceDepthMeters.Meters().ToDisplayDouble();
                if (hSurf > 0.005)
                {
                    springCells++;
                    maxSpringDepth = Math.Max(maxSpringDepth, hSurf);
                }
            }
        }

        UnifiedBasinMassAudit audit = springSolver.ComputeMassAudit();
        Assert.True(springCells >= 50, $"Expected >= 50 active headwater spring cells, got {springCells}.");
        Assert.True(maxSpringDepth > 0.02, $"Expected flowing spring depth > 0.02 m, got {maxSpringDepth:F4} m.");
        Assert.True(audit.RelativeMassErrorFrac.ToDisplayDouble() < 1e-5,
            $"Expected < 1e-5 Darcy spring mass error, got {audit.RelativeMassErrorFrac.ToDisplayDouble():E3}.");
    }

    // =========================================================================
    // TEST 5: Player Dug 2 m Ditch Diversion & Localized Soil Wetting
    // =========================================================================
    [Fact]
    public void PlayerDugDitchDiversion_RedirectsRealCreekWaterAndWetsTrenchSoil()
    {
        const int w = 48;
        const int h = 48;
        const int creekX = 20;
        var cells = new UnifiedCell2mStatic[w * h];
        var initDyn = new UnifiedCell2mDynamic[w * h];
        long inBasinCount = 0;

        double thetaE = UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                bool inBasin = x >= 2 && x < w - 2 && z >= 2 && z < h - 2;
                if (inBasin) inBasinCount++;

                // Incised mountain creek channel along x = 20 (bed -0.80 m, bank +0.35 m -> 1.15 m bankfull depth), sloping south (+z)
                double baseElev = 2850.0 - z * 0.12;
                double distCreek = Math.Abs(x - creekX);
                double elev;
                if (distCreek == 0) elev = baseElev - 0.80;
                else if (distCreek == 1) elev = baseElev + 0.35; // natural bank levee
                else elev = baseElev + 0.20; // dry sandy-loam terrace to the east

                double reg = distCreek == 0 ? 0.15 : 0.70;
                cells[idx] = new UnifiedCell2mStatic(
                    elevAslMeters: Meter.Create(elev),
                    regolithDepthMeters: Meter.Create(reg),
                    normalX: Fraction.Zero, normalY: Fraction.One, normalZ: Fraction.Zero,
                    canopyShadeFrac: Fraction.Zero,
                    canopySnowPassFrac: Fraction.One,
                    windDriftMultFrac: Fraction.One,
                    treeLai: LeafAreaIndex.Zero,
                    rootDepthMeters: Meter.Create(0.30),
                    inBasin: inBasin);

                double cap = reg * thetaE;
                bool inChannel = inBasin && distCreek == 0;
                initDyn[idx] = new UnifiedCell2mDynamic(
                    sweMeters: Meter.Zero,
                    soilWaterMeters: Meter.Create(inBasin ? cap * (inChannel ? 1.0 : 0.25) : 0.0),
                    surfaceDepthMeters: Meter.Create(inChannel ? 0.35 : 0.0),
                    cumInfilMeters: Meter.Create(0.005),
                    qxM2PerSec: Fraction.Zero,
                    qzM2PerSec: Fraction.Zero,
                    canopyStoreMeters: Meter.Zero,
                    lossAccumMeters: Meter.Zero);
            }
        }

        UnifiedSubBasinId upstreamId = UnifiedSubBasinId.FromPourPoint(creekX, 0);
        var entryCells = new[] { new UnifiedUpstreamEntryCell(creekX, 3, upstreamId) };
        var desc = CreateDescriptor(
            w, h, creekX, h - 3, 2844.0, 2851.0, 2845.0, inBasinCount,
            upstreamIds: new[] { upstreamId },
            entryCells: entryCells);

        var upstreamHydro = new SubBasinMouthHydrograph(upstreamId, 240);
        WorldTimeSeconds t0 = WorldTimeSeconds.Zero;
        // Steady 0.18 m^3/s mountain creek staying well below natural bankfull levee
        for (int m = 0; m <= 90; m++)
            upstreamHydro.RecordOutflow(t0 + WorldSeconds.Seconds(m * 60.0), DischargeM3PerSec.M3PerSec(0.18));

        var upMap = new Dictionary<UnifiedSubBasinId, SubBasinMouthHydrograph> { [upstreamId] = upstreamHydro };

        // Faster vertical Ks so ditch wetting clearly registers within 20 minutes of diversion
        var physics = new UnifiedWatershedPhysicsParams(
            kSatVertMps: SpeedMps.Mps(Fraction.Of(4.5e-5)),
            kSatLatMps: UnifiedWatershedConstants.DarcyLateralK,
            psiFMeters: UnifiedWatershedConstants.PsiF,
            thetaE: UnifiedWatershedConstants.ThetaE,
            sFc: UnifiedWatershedConstants.SFc,
            sWp: Fraction.Of(0.14),
            lapseCPerM: Fraction.Of(0.0065),
            hockTempFactorMpsPerC: UnifiedWatershedPhysicsParams.Default.HockTempFactorMpsPerC,
            hockRadFactorMpsPerCWm2: UnifiedWatershedPhysicsParams.Default.HockRadFactorMpsPerCWm2,
            hoodSublimRateCoeff: UnifiedWatershedPhysicsParams.Default.HoodSublimRateCoeff,
            manningN: ManningRoughness.Of(Fraction.Of(0.045)),
            gravityMps2: UnifiedWatershedConstants.GravityMps2);

        UnifiedWatershedForcing dryMild = new(
            SpeedMps.Zero, TempC.C(4.0), Meter.Create(2850.0),
            IrradianceWPerM2.Zero, Fraction.Zero, Fraction.One, Fraction.Zero,
            SpeedMps.Zero, PressureKpa.Zero);

        var solver = new UnifiedWatershedSolver(new UnifiedBasinStaticGrid(desc, cells), physics, t0);
        solver.InitializeDynamicState(initDyn, t0);

        // Step 1: 15 minutes BEFORE digging -> terrace stays completely dry
        solver.AdvanceCanonicalMinutes(15, _ => dryMild, upMap, sweSubStepsPerMinute: 24);

        const int probeX = 25;
        const int probeZ = 24;
        const int controlX = 25;
        const int controlZ = 16; // dry un-dug terrace 16 m north of the ditch

        double beforeDepth = solver.GetCellDynamic(probeX, probeZ).SurfaceDepthMeters.Meters().ToDisplayDouble();
        double beforeSat = solver.GetSoilSaturationFrac(probeX, probeZ).ToDisplayDouble();
        Assert.True(beforeDepth < 0.001, $"Terrace should be dry before digging, got {beforeDepth:F5} m.");
        Assert.True(beforeSat <= 0.30, $"Terrace soil should remain dry before digging, got {beforeSat:F3}.");

        // Step 2: Player digs a continuous 2 m trench cutting through the +0.35 m bank down below creek WSE
        var trenchPath = new (int X, int Z, double DeltaM)[]
        {
            (21, 22, -1.20),
            (22, 22, -1.10),
            (22, 23, -1.15),
            (23, 23, -1.20),
            (24, 23, -1.25),
            (24, 24, -1.30),
            (25, 24, -1.35),
            (26, 24, -1.40),
            (27, 24, -1.45),
            (28, 24, -1.50),
        };
        foreach (var (tx, tz, deltaM) in trenchPath)
            solver.ApplyTerrainDelta2m(tx, tz, Meter.Create(deltaM));

        // Step 3: 20 minutes AFTER digging -> creek water diverts into trench & wets trench soil!
        solver.AdvanceCanonicalMinutes(20, _ => dryMild, upMap, sweSubStepsPerMinute: 24);

        double afterDepth = solver.GetCellDynamic(probeX, probeZ).SurfaceDepthMeters.Meters().ToDisplayDouble();
        double afterSat = solver.GetSoilSaturationFrac(probeX, probeZ).ToDisplayDouble();
        double controlDepth = solver.GetCellDynamic(controlX, controlZ).SurfaceDepthMeters.Meters().ToDisplayDouble();
        double controlSat = solver.GetSoilSaturationFrac(controlX, controlZ).ToDisplayDouble();

        UnifiedBasinMassAudit audit = solver.ComputeMassAudit();
        Assert.True(afterDepth > 0.02, $"Expected diverted creek water flowing in dug trench, got {afterDepth:F4} m.");
        Assert.True(afterSat >= 0.55, $"Expected dug trench soil to wet substantially (>= 0.55), got {afterSat:F3}.");
        Assert.True(controlDepth < 0.001, $"Un-dug control terrace must remain dry, got {controlDepth:F5} m.");
        Assert.True(controlSat <= 0.30, $"Un-dug control soil must remain dry, got {controlSat:F3}.");
        Assert.True(audit.RelativeMassErrorFrac.ToDisplayDouble() < 1e-5,
            $"Expected < 1e-5 mass error across ditch diversion + upstream inflow, got {audit.RelativeMassErrorFrac.ToDisplayDouble():E3}.");
    }

    // =========================================================================
    // TEST 6: Full 365-Day Oct-1 Water Year Mass Conservation & Climate Summary
    // =========================================================================
    [Fact]
    public void FullWaterYearMassConservation_RealRockiesWeather_Under1e5ErrorAndValidClimateSummary()
    {
        const int w = 32;
        const int h = 32;
        var elev = new double[h, w];
        var cells = new UnifiedCell2mStatic[w * h];
        var initDyn = new UnifiedCell2mDynamic[w * h];
        long inBasinCount = 0;

        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                // Alpine headwall (z=1: ~3250 m) sloping down into montane valley floor (z=30: ~2810 m)
                double cx = Math.Abs(x - w * 0.5) * 2.0;
                elev[z, x] = 3180.0 - z * 11.0 + cx * 1.8;
            }
        }

        double thetaE = UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                bool inBasin = x >= 1 && x < w - 1 && z >= 1 && z < h - 1;
                if (inBasin) inBasinCount++;
                var (nx, ny, nz) = ComputeNormal(elev, x, z, w, h);

                bool alpineRidge = z <= 6;
                double reg = alpineRidge ? 0.15 : 0.85;
                cells[idx] = new UnifiedCell2mStatic(
                    elevAslMeters: Meter.Create(elev[z, x]),
                    regolithDepthMeters: Meter.Create(reg),
                    normalX: nx, normalY: ny, normalZ: nz,
                    canopyShadeFrac: Fraction.Of(alpineRidge ? 0.05 : 0.45),
                    canopySnowPassFrac: Fraction.Of(alpineRidge ? 0.95 : 0.72),
                    windDriftMultFrac: Fraction.One, // 1.0 uniform so atmospheric precip = exact effective input
                    treeLai: LeafAreaIndex.Of(alpineRidge ? 0.2 : 3.2),
                    rootDepthMeters: Meter.Create(alpineRidge ? 0.15 : 0.80),
                    inBasin: inBasin);

                double cap = reg * thetaE;
                initDyn[idx] = new UnifiedCell2mDynamic(
                    sweMeters: Meter.Zero,
                    soilWaterMeters: Meter.Create(inBasin ? cap * 0.45 : 0.0),
                    surfaceDepthMeters: Meter.Zero,
                    cumInfilMeters: Meter.Create(0.01),
                    qxM2PerSec: Fraction.Zero,
                    qzM2PerSec: Fraction.Zero,
                    canopyStoreMeters: Meter.Zero,
                    lossAccumMeters: Meter.Zero);
            }
        }

        var desc = CreateDescriptor(w, h, w / 2, h - 2, 2850.0, 3230.0, elev[h - 2, w / 2], inBasinCount);
        var solver = new UnifiedWatershedSolver(new UnifiedBasinStaticGrid(desc, cells));
        var oct1Start = WorldTimeSeconds.FromDays(-212.0); // Oct 1 preceding May 1 Day 0
        solver.InitializeDynamicState(initDyn, oct1Start);

        var weather = new RockiesWeatherModel(seed: 20260412, startDayOfYear: 121);

        UnifiedCell2mClimateSummary[] summaries = solver.BuildClimateSummary2m(
            weather,
            waterYearStartTime: oct1Start,
            totalDays: 365,
            day0DayOfYear: 121,
            stepsPerActiveDay: 4,
            sweSubStepsPerActiveStep: 6);

        Assert.Equal(w * h, summaries.Length);

        UnifiedBasinMassAudit audit = solver.ComputeMassAudit();
        Assert.True(audit.CumulativeEffectiveInputVolumeM3.CubicMeters().ToDisplayDouble() > 500.0,
            $"Expected full water-year precipitation > 500 m^3, got {audit.CumulativeEffectiveInputVolumeM3.CubicMeters().ToDisplayDouble():F1}.");
        Assert.True(audit.CumulativeLossVolumeM3.CubicMeters().ToDisplayDouble() > 50.0,
            $"Expected substantial ET/sublimation/outflow over 365 d, got {audit.CumulativeLossVolumeM3.CubicMeters().ToDisplayDouble():F1}.");
        Assert.True(audit.RelativeMassErrorFrac.ToDisplayDouble() < 1e-5,
            $"Full water-year relative mass error must be < 1e-5, got {audit.RelativeMassErrorFrac.ToDisplayDouble():E3}.");

        // Verify physically realistic climate summary bounds across all in-basin cells
        double ridgeSnowFreeSum = 0.0;
        int ridgeCount = 0;
        double valleySnowFreeSum = 0.0;
        int valleyCount = 0;
        for (int z = 1; z < h - 1; z++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                UnifiedCell2mClimateSummary s = summaries[z * w + x];
                double growSat = s.MeanGrowingSeasonSoilSatFrac.ToDisplayDouble();
                double minSumSat = s.MinSummerSoilSatFrac.ToDisplayDouble();
                double snowFree = s.SnowFreeDaysFrac.ToDisplayDouble();
                double standing = s.StandingWaterFrac.ToDisplayDouble();

                Assert.InRange(growSat, 0.0, 1.0);
                Assert.InRange(minSumSat, 0.0, 1.0);
                Assert.InRange(snowFree, 0.0, 1.0);
                Assert.InRange(standing, 0.0, 1.0);
                Assert.True(minSumSat <= growSat + 0.05,
                    $"MinSummerSoilSat ({minSumSat:F3}) should not exceed MeanGrowingSeasonSoilSat ({growSat:F3}).");

                if (z <= 5) { ridgeSnowFreeSum += snowFree; ridgeCount++; }
                if (z >= 24) { valleySnowFreeSum += snowFree; valleyCount++; }
            }
        }

        double meanRidgeSnowFree = ridgeSnowFreeSum / ridgeCount;
        double meanValleySnowFree = valleySnowFreeSum / valleyCount;
        Assert.True(meanValleySnowFree > meanRidgeSnowFree,
            $"Lower valley ({meanValleySnowFree:F3}) should have more snow-free days than colder alpine ridge ({meanRidgeSnowFree:F3}).");
    }

    // =========================================================================
    // TEST 7: Upstream-to-Downstream SubBasinMouthHydrograph Downhill Handoff
    // =========================================================================
    [Fact]
    public void UpstreamToDownstreamMouthHydrographHandoff_TransfersExactOutflowDownhill()
    {
        const int w = 32;
        const int h = 32;
        var upCells = new UnifiedCell2mStatic[w * h];
        var downCells = new UnifiedCell2mStatic[w * h];
        long inBasin = 0;

        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                bool active = x >= 2 && x < w - 2 && z >= 2 && z < h - 2;
                if (active) inBasin++;
                double cx = Math.Abs(x - w / 2) * 0.45;
                double zUp = 2900.0 - z * 0.60 + cx;
                double zDown = 2880.0 - z * 0.60 + cx;

                upCells[idx] = new UnifiedCell2mStatic(
                    Meter.Create(zUp), Meter.Zero,
                    Fraction.Zero, Fraction.One, Fraction.Zero,
                    Fraction.Zero, Fraction.One, Fraction.One,
                    LeafAreaIndex.Zero, Meter.Zero, active);
                downCells[idx] = new UnifiedCell2mStatic(
                    Meter.Create(zDown), Meter.Zero,
                    Fraction.Zero, Fraction.One, Fraction.Zero,
                    Fraction.Zero, Fraction.One, Fraction.One,
                    LeafAreaIndex.Zero, Meter.Zero, active);
            }
        }

        UnifiedSubBasinId upId = UnifiedSubBasinId.FromPourPoint(10, 10);
        UnifiedSubBasinId downId = UnifiedSubBasinId.FromPourPoint(10, 11);

        var upDesc = CreateDescriptor(w, h, w / 2, h - 3, 2880.0, 2910.0, 2882.0, inBasin, id: upId);
        var downDesc = CreateDescriptor(
            w, h, w / 2, h - 3, 2860.0, 2890.0, 2862.0, inBasin,
            id: downId,
            upstreamIds: new[] { upId },
            entryCells: new[] { new UnifiedUpstreamEntryCell(w / 2, 3, upId) });

        var upSolver = new UnifiedWatershedSolver(new UnifiedBasinStaticGrid(upDesc, upCells));
        var downSolver = new UnifiedWatershedSolver(new UnifiedBasinStaticGrid(downDesc, downCells));

        UnifiedWatershedForcing rain = UnifiedWatershedForcing.FromPrecipMmPerHour(
            PrecipRateMmPerHour.MmPerHour(90.0),
            TempC.C(12.0), Meter.Create(2890.0),
            IrradianceWPerM2.Zero, Fraction.Zero, Fraction.One, Fraction.Zero,
            SpeedMps.Zero, PressureKpa.Zero);
        UnifiedWatershedForcing dry = UnifiedWatershedForcing.FromPrecipMmPerHour(
            PrecipRateMmPerHour.Zero,
            TempC.C(12.0), Meter.Create(2870.0),
            IrradianceWPerM2.Zero, Fraction.Zero, Fraction.One, Fraction.Zero,
            SpeedMps.Zero, PressureKpa.Zero);

        // Step 1: Advance upstream basin under storm -> records mouth hydrograph Q_out(t)
        upSolver.AdvanceCanonicalMinutes(20, _ => rain, sweSubStepsPerMinute: 24);
        double upMouthTotal = upSolver.CumulativeMouthOutflowM3.CubicMeters().ToDisplayDouble();
        Assert.True(upMouthTotal > 20.0, $"Expected upstream basin discharge > 20 m^3, got {upMouthTotal:F2}.");

        // Step 2: Advance downstream basin under ZERO local rain, receiving ONLY upstream Q_out(t)
        var hydroMap = new Dictionary<UnifiedSubBasinId, SubBasinMouthHydrograph> { [upId] = upSolver.MouthHydrograph };
        downSolver.AdvanceCanonicalMinutes(20, _ => dry, hydroMap, sweSubStepsPerMinute: 24);

        UnifiedBasinMassAudit downAudit = downSolver.ComputeMassAudit();
        double downInflow = downAudit.CumulativeUpstreamInflowVolumeM3.CubicMeters().ToDisplayDouble();
        double downMouthTotal = downSolver.CumulativeMouthOutflowM3.CubicMeters().ToDisplayDouble();

        Assert.True(downInflow > 15.0, $"Expected downstream entry to receive upstream hydrograph volume, got {downInflow:F2} m^3.");
        Assert.True(downMouthTotal > 5.0, $"Expected flood wave to propagate to downstream pour point, got {downMouthTotal:F2} m^3.");
        Assert.True(downAudit.RelativeMassErrorFrac.ToDisplayDouble() < 1e-5,
            $"Downstream basin mass error must be < 1e-5, got {downAudit.RelativeMassErrorFrac.ToDisplayDouble():E3}.");
    }
}
