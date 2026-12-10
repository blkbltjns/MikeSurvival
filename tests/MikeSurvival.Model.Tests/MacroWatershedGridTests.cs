using System;

namespace MikeSurvival.Model.Tests;

public sealed class MacroWatershedGridTests
{
    /// <summary>
    /// Synthetic 16 km x 12 km Rockies mountain range test topography (configurable world offset so it
    /// verifies both [0..16 km] x [0..12 km] and negative-to-positive signed coordinates):
    /// curved Continental Divide, two detached higher horn peaks, closed fill-and-spill alpine tarns,
    /// and noisy 1 km macro-cell seam bumps.
    /// </summary>
    private sealed class SyntheticRockiesRange
    {
        private readonly double _originXMeters;
        private readonly double _originZMeters;
        private readonly double _widthMeters = 16000.0;
        private readonly double _lengthMeters = 12000.0;
        private readonly double _phaseA;
        private readonly double _phaseB;
        private readonly double _phaseC;

        public double EastDetachedPeakXMeters => _originXMeters + 11400.0;
        public double EastDetachedPeakZMeters => _originZMeters + 3350.0;
        public double WestDetachedPeakXMeters => _originXMeters + 3600.0;
        public double WestDetachedPeakZMeters => _originZMeters + 7250.0;
        public double EastTarnXMeters => _originXMeters + 9420.0;
        public double EastTarnZMeters => _originZMeters + 8450.0;

        public SyntheticRockiesRange(int seed = 20260418, double originXMeters = 0.0, double originZMeters = 0.0)
        {
            _originXMeters = originXMeters;
            _originZMeters = originZMeters;
            _phaseA = HashUnit(seed, 11) * Math.PI * 2.0;
            _phaseB = HashUnit(seed, 23) * Math.PI * 2.0;
            _phaseC = HashUnit(seed, 37) * Math.PI * 2.0;
        }

        public Meter SampleRawElevMeters(Meter xMeters, Meter zMeters)
        {
            double x = Math.Clamp(xMeters.Meters().ToDisplayDouble() - _originXMeters, 0.0, _widthMeters);
            double z = Math.Clamp(zMeters.Meters().ToDisplayDouble() - _originZMeters, 0.0, _lengthMeters);

            double v = Math.Clamp(z / _lengthMeters, 0.0, 1.0);
            double divideX = 8000.0
                + 720.0 * Math.Sin(2.0 * Math.PI * v + _phaseA * 0.35)
                + 260.0 * Math.Cos(4.0 * Math.PI * v + _phaseB * 0.25);

            double dxDiv = x - divideX;
            double absDxDiv = Math.Abs(dxDiv);

            double endTaper = 0.60 + 0.40 * Math.Sin(Math.PI * v);
            double spineModulation = 65.0 * Math.Sin(z * 0.00125 + _phaseC) + 32.0 * Math.Cos(z * 0.0029 + _phaseA);
            double spineAmp = 1140.0 * endTaper + spineModulation;
            double baseElevMeters = 2620.0 + spineAmp * Math.Exp(-(dxDiv * dxDiv) / (2.0 * 3000.0 * 3000.0));

            double outwardFrac = Math.Clamp((absDxDiv - 300.0) / 7700.0, 0.0, 1.0);
            baseElevMeters -= 440.0 * Math.Pow(outwardFrac, 0.85);

            double valleyT = Math.Clamp((absDxDiv - 300.0) / 2200.0, 0.0, 1.0);
            double valleyCarveWeight = valleyT * valleyT * (3.0 - 2.0 * valleyT);
            if (dxDiv >= 0.0)
            {
                double northValley = 240.0 * Math.Exp(-((z - 4500.0) * (z - 4500.0)) / (2.0 * 950.0 * 950.0));
                double southValley = 225.0 * Math.Exp(-((z - 8450.0) * (z - 8450.0)) / (2.0 * 1000.0 * 1000.0));
                double northEdgeValley = 130.0 * Math.Exp(-((z - 1200.0) * (z - 1200.0)) / (2.0 * 800.0 * 800.0));
                baseElevMeters -= valleyCarveWeight * (northValley + southValley + northEdgeValley);
            }
            else
            {
                double northWestValley = 215.0 * Math.Exp(-((z - 3550.0) * (z - 3550.0)) / (2.0 * 1000.0 * 1000.0));
                double southWestValley = 240.0 * Math.Exp(-((z - 8500.0) * (z - 8500.0)) / (2.0 * 950.0 * 950.0));
                double southEdgeValley = 125.0 * Math.Exp(-((z - 10800.0) * (z - 10800.0)) / (2.0 * 800.0 * 800.0));
                baseElevMeters -= valleyCarveWeight * (northWestValley + southWestValley + southEdgeValley);
            }

            baseElevMeters += 14.0 * Math.Sin(x * 0.0019 + _phaseA) * Math.Cos(z * 0.0021 + _phaseB);
            baseElevMeters += 7.0 * Math.Cos(x * 0.0043 - z * 0.0039 + _phaseC);

            double dEastPeakSq = DistSq(x, z, 11400.0, 3350.0);
            double eastSaddleMoat = 155.0 * Math.Exp(-DistSq(x, z, 9850.0, 3350.0) / (2.0 * 600.0 * 600.0));
            double eastPeakBoost = 920.0 * Math.Exp(-dEastPeakSq / (2.0 * 540.0 * 540.0))
                                 + 295.0 * Math.Exp(-dEastPeakSq / (2.0 * 240.0 * 240.0));
            baseElevMeters += eastPeakBoost - eastSaddleMoat;

            double dWestPeakSq = DistSq(x, z, 3600.0, 7250.0);
            double westSaddleMoat = 150.0 * Math.Exp(-DistSq(x, z, 5550.0, 7250.0) / (2.0 * 600.0 * 600.0));
            double westPeakBoost = 950.0 * Math.Exp(-dWestPeakSq / (2.0 * 540.0 * 540.0))
                                 + 285.0 * Math.Exp(-dWestPeakSq / (2.0 * 240.0 * 240.0));
            baseElevMeters += westPeakBoost - westSaddleMoat;

            baseElevMeters += EvaluateAlpineTarnDeltaMeters(x, z, 9420.0, 8450.0, spillSignX: 1.0);
            baseElevMeters += EvaluateAlpineTarnDeltaMeters(x, z, 5580.0, 3550.0, spillSignX: -1.0);

            // Deliberate noisy terrain bumps along 1 km macro-cell seams.
            double distSeamX = Math.Abs(x - Math.Round(x / 1000.0) * 1000.0);
            double distSeamZ = Math.Abs(z - Math.Round(z / 1000.0) * 1000.0);
            double seamMask = Math.Max(
                Math.Exp(-(distSeamX * distSeamX) / (72.0 * 72.0)),
                Math.Exp(-(distSeamZ * distSeamZ) / (72.0 * 72.0)));
            double seamNoise = 0.62 * Math.Sin(x * 0.047 + z * 0.039 + _phaseA)
                             + 0.38 * Math.Cos(x * 0.079 - z * 0.067 + _phaseB);
            baseElevMeters += 14.5 * seamMask * seamNoise;

            return Meter.Create(baseElevMeters);
        }

        private static double EvaluateAlpineTarnDeltaMeters(double x, double z, double cx, double cz, double spillSignX)
        {
            double dx = (x - cx) * spillSignX;
            double dz = z - cz;
            double rSq = dx * dx + dz * dz;

            double basinScoop = -75.0 * Math.Exp(-rSq / (2.0 * 190.0 * 190.0));
            double flankWall = 115.0 * Math.Exp(-((Math.Abs(dz) - 340.0) * (Math.Abs(dz) - 340.0)) / (2.0 * 130.0 * 130.0))
                             * Math.Exp(-(dx * dx) / (2.0 * 380.0 * 380.0));
            double backWall = dx < -120.0
                ? 95.0 * Math.Exp(-((dx + 310.0) * (dx + 310.0)) / (2.0 * 150.0 * 150.0)) * Math.Exp(-(dz * dz) / (2.0 * 340.0 * 340.0))
                : 0.0;
            double moraineRidge = 110.0 * Math.Exp(-((dx - 310.0) * (dx - 310.0)) / (2.0 * 105.0 * 105.0))
                                * Math.Exp(-(dz * dz) / (2.0 * 360.0 * 360.0));
            double spillwayNotch = -30.0 * Math.Exp(-((dx - 310.0) * (dx - 310.0)) / (2.0 * 105.0 * 105.0))
                                 * Math.Exp(-(dz * dz) / (2.0 * 75.0 * 75.0));

            return basinScoop + flankWall + backWall + moraineRidge + spillwayNotch;
        }

        private static double DistSq(double x0, double z0, double x1, double z1)
        {
            double dx = x0 - x1;
            double dz = z0 - z1;
            return dx * dx + dz * dz;
        }

        private static double HashUnit(int seed, int salt)
        {
            unchecked
            {
                uint x = (uint)(seed * 747796405) ^ (uint)(salt * 2891336453u) ^ 0x9E3779B9u;
                x = ((x >> 16) ^ x) * 0x45d9f3bu;
                x = ((x >> 16) ^ x) * 0x45d9f3bu;
                x = (x >> 16) ^ x;
                return (x & 0x00FFFFFFu) / 16777216.0;
            }
        }
    }

    [Fact]
    public void DiscoverDownstreamCell_MatchesFullBoxGroundTruthWithin1e4_WithDetachedPeaksAndTarns()
    {
        var range = new SyntheticRockiesRange(seed: 20260418);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: range.SampleRawElevMeters);
        var bounds = new MacroGridBounds(0, 0, 15, 11);
        var grid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);
        MacroGroundTruthResult truth = grid.SolveBoundedGroundTruth();

        // Discover East valley cell (13, 4) fed by main divide AND East detached peak (11, 3).
        MacroWatershedStats stats = grid.DiscoverCell(13, 4);
        double simQ = grid.GetMacroCellMaxDischarge(13, 4).CubicMetersPerSec().ToDisplayDouble();
        double truthQ = truth.GetMacroCellMaxDischarge(13, 4).CubicMetersPerSec().ToDisplayDouble();
        double relError = Math.Abs(simQ - truthQ) / Math.Max(1e-9, truthQ);

        Assert.True(truthQ > 1.0, $"Expected meaningful valley discharge at (13,4), got {truthQ:F4} m^3/s");
        Assert.True(relError < 1e-4, $"Expected exact match (< 1e-4), got simQ={simQ:F6}, truthQ={truthQ:F6}, relError={relError:E3}");
        Assert.True(stats.HydrologyCarvedCells < bounds.TotalCells * 0.55);

        // Detached East peak (11, 3) captured automatically without central spine assumption.
        Assert.Equal(MacroCellState.HydrologyCarved, grid.GetCellState(11, 3));

        // Discover downstream of West detached peak (cell 1, 8) -> captures West peak (3, 7).
        var westGrid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);
        westGrid.DiscoverCell(1, 8);
        Assert.Equal(MacroCellState.HydrologyCarved, westGrid.GetCellState(3, 7));
        double westRel = Math.Abs(
            westGrid.GetMacroCellMaxDischarge(1, 8).CubicMetersPerSec().ToDisplayDouble() -
            truth.GetMacroCellMaxDischarge(1, 8).CubicMetersPerSec().ToDisplayDouble())
            / truth.GetMacroCellMaxDischarge(1, 8).CubicMetersPerSec().ToDisplayDouble();
        Assert.True(westRel < 1e-4);

        // Discover downstream of East alpine tarn (12, 8) -> fill-and-spill tarn at (9, 8) routes cleanly across seam.
        var tarnGrid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);
        tarnGrid.DiscoverCell(12, 8);
        int tarnSubX = (int)(range.EastTarnXMeters / MacroWatershedGrid.SubCellSizeMeters.Meters().ToDisplayDouble());
        int tarnSubZ = (int)(range.EastTarnZMeters / MacroWatershedGrid.SubCellSizeMeters.Meters().ToDisplayDouble());
        Assert.True(tarnGrid.IsSubCellCarved(tarnSubX, tarnSubZ));
        Assert.True(tarnGrid.GetSubCellLakeDepthMeters(tarnSubX, tarnSubZ) > Meter.Create(5.0));
        Assert.True(tarnGrid.ComputeMaxRelativeDischargeErrorFrac(truth).ToDisplayDouble() < 1e-4);
    }

    [Fact]
    public void SeamBumpPruning_LeavesUnrelatedFarSideValleysUndiscovered_AndReusesCarvedCells()
    {
        var range = new SyntheticRockiesRange(seed: 20260418);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: range.SampleRawElevMeters);
        var bounds = new MacroGridBounds(0, 0, 15, 11);
        var grid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);
        MacroGroundTruthResult truth = grid.SolveBoundedGroundTruth();

        MacroWatershedStats s0 = grid.DiscoverCell(13, 5);

        // West side across the Continental Divide must remain completely Undiscovered.
        for (int cz = 0; cz <= 11; cz++)
        {
            for (int cx = 0; cx <= 4; cx++)
                Assert.Equal(MacroCellState.Undiscovered, grid.GetCellState(cx, cz));
        }

        // Far East corners must also remain Undiscovered.
        Assert.Equal(MacroCellState.Undiscovered, grid.GetCellState(14, 0));
        Assert.Equal(MacroCellState.Undiscovered, grid.GetCellState(14, 11));
        Assert.True(bounds.TotalCells - s0.LoadedMacroCells >= 90,
            $"Expected >= 90 undiscovered cells out of 192, got {bounds.TotalCells - s0.LoadedMacroCells}");

        // Incremental downstream walk reuses carved upstream sub-cells.
        var walkGrid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);
        MacroWatershedStats w1 = walkGrid.DiscoverCell(11, 8);
        MacroWatershedStats w2 = walkGrid.DiscoverCell(12, 8);
        Assert.True(w2.HydrologyCarvedCells >= w1.HydrologyCarvedCells);
        Assert.True(w2.LastDiscoveryReusedCarvedSubCells > 0);
        Assert.True(w2.LastDiscoveryNewlyCarvedCells <= 16);
        Assert.True(walkGrid.ComputeMaxRelativeDischargeErrorFrac(truth).ToDisplayDouble() < 1e-4);
    }

    [Fact]
    public void SignedNegativeAndPositiveCoordinates_MatchGroundTruthAndWorkUnbounded()
    {
        // Shift the entire 16 km x 12 km range to [-8000, +8000] x [-6000, +6000] so cells span [-8..+7] x [-6..+5].
        var shiftedRange = new SyntheticRockiesRange(seed: 20260418, originXMeters: -8000.0, originZMeters: -6000.0);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: shiftedRange.SampleRawElevMeters);
        var bounds = new MacroGridBounds(-8, -6, 7, 5);
        var grid = new MacroWatershedGrid(shiftedRange.SampleRawElevMeters, geology, bounds);
        MacroGroundTruthResult truth = grid.SolveBoundedGroundTruth();

        // Target shifted East valley cell (5, -2) [corresponds to (13, 4)] and shifted West valley cell (-7, 2) [corresponds to (1, 8)].
        grid.DiscoverCell(5, -2);
        grid.DiscoverCell(-7, 2);

        Assert.True(grid.ComputeMaxRelativeDischargeErrorFrac(truth).ToDisplayDouble() < 1e-4);
        Assert.Equal(MacroCellState.Undiscovered, grid.GetCellState(6, -6));

        // Unbounded infinite-world mode with TerrainField across negative and positive coordinates.
        var terrain = new TerrainField(20260412);
        var infiniteGeo = new RockiesGeologyField(20260412, terrain.RawElevationAt);
        var infiniteGrid = new MacroWatershedGrid(terrain.RawElevationAt, infiniteGeo);

        Meter probeX = Meter.Create(-1240.0);
        Meter probeZ = Meter.Create(-480.0);
        MacroWatershedStats infStats = infiniteGrid.DiscoverAtWorld(probeX, probeZ);
        Assert.True(infStats.HydrologyCarvedCells >= 1);

        DischargeM3PerSec qSample = infiniteGrid.SampleMacroDischarge(probeX, probeZ);
        Meter deltaSample = infiniteGrid.SampleCarvedBedDeltaMeters(probeX, probeZ);
        Assert.True(qSample > DischargeM3PerSec.Zero);
        Assert.True(deltaSample <= Meter.Zero);
    }

    [Fact]
    public void FastscapeGeologicCarveout_IncisesValleysMoreInFracturedFaultsThanHardGraniteRibs()
    {
        // 1) Verify multi-thousand-year Fastscape valley carveout on SyntheticRockiesRange:
        //    ~0 m on ridge crests, substantial incision in downstream trunk valleys, and monotonic downhill drainage.
        var range = new SyntheticRockiesRange(seed: 20260418);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: range.SampleRawElevMeters);
        var bounds = new MacroGridBounds(0, 0, 15, 11);
        var grid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);

        MacroWatershedStats stats = grid.DiscoverCell(13, 4);
        Assert.Equal(10_000f, stats.GeologicCarveYearsApplied);

        double maxRidgeIncisionMeters = 0.0;
        double ridgeSumMeters = 0.0;
        int ridgeCount = 0;
        double maxTrunkIncisionMeters = 0.0;
        double trunkSumMeters = 0.0;
        int trunkCount = 0;

        int minSubX = bounds.MinCellX * MacroWatershedGrid.SubCellsPerMacroAxis;
        int maxSubX = (bounds.MaxCellX + 1) * MacroWatershedGrid.SubCellsPerMacroAxis - 1;
        int minSubZ = bounds.MinCellZ * MacroWatershedGrid.SubCellsPerMacroAxis;
        int maxSubZ = (bounds.MaxCellZ + 1) * MacroWatershedGrid.SubCellsPerMacroAxis - 1;

        for (int sz = minSubZ; sz <= maxSubZ; sz++)
        {
            for (int sx = minSubX; sx <= maxSubX; sx++)
            {
                if (!grid.IsSubCellCarved(sx, sz))
                    continue;

                double incision = -grid.GetSubCellCarvedBedDeltaMeters(sx, sz).Meters().ToDisplayDouble();
                Assert.True(incision >= 0.0 && incision <= 45.0001,
                    $"Expected bounded non-negative incision at ({sx},{sz}), got {incision:F3} m.");

                double q = grid.GetSubCellDischarge(sx, sz).CubicMetersPerSec().ToDisplayDouble();
                double lakeDepth = grid.GetSubCellLakeDepthMeters(sx, sz).Meters().ToDisplayDouble();
                if (lakeDepth > 0.05)
                    continue;

                if (q <= 0.001)
                {
                    if (incision > maxRidgeIncisionMeters) maxRidgeIncisionMeters = incision;
                    ridgeSumMeters += incision;
                    ridgeCount++;
                }
                else if (q >= 1.0)
                {
                    if (incision > maxTrunkIncisionMeters) maxTrunkIncisionMeters = incision;
                    trunkSumMeters += incision;
                    trunkCount++;
                }

                // Monotonic downhill drainage check: every carved interior non-lake channel sub-cell
                // has a loaded 8-neighbor at equal or lower carved bed elevation (no spurious pits).
                if (sx > minSubX && sx < maxSubX && sz > minSubZ && sz < maxSubZ && q >= 0.10)
                {
                    double curCarvedZ = grid.GetSubCellRawBedElevMeters(sx, sz).Meters().ToDisplayDouble() - incision;
                    double minNeighborZ = double.PositiveInfinity;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0) continue;
                            int nx = sx + dx;
                            int nz = sz + dz;
                            double nRaw = grid.GetSubCellRawBedElevMeters(nx, nz).Meters().ToDisplayDouble();
                            if (nRaw <= 0.0) continue;
                            double nDelta = grid.GetSubCellCarvedBedDeltaMeters(nx, nz).Meters().ToDisplayDouble();
                            double nCarvedZ = nRaw + nDelta;
                            if (nCarvedZ < minNeighborZ) minNeighborZ = nCarvedZ;
                        }
                    }

                    Assert.True(minNeighborZ <= curCarvedZ + 0.05,
                        $"Expected monotonic downhill drainage at ({sx},{sz}): curCarvedZ={curCarvedZ:F3}, minNeighborZ={minNeighborZ:F3}");
                }
            }
        }

        Assert.True(ridgeCount > 10 && trunkCount > 10);
        double ridgeMean = ridgeSumMeters / ridgeCount;
        double trunkMean = trunkSumMeters / trunkCount;
        Assert.True(ridgeMean < 1.5, $"Expected near-zero ridge crest incision, got mean {ridgeMean:F3} m (max {maxRidgeIncisionMeters:F3} m).");
        Assert.True(maxTrunkIncisionMeters >= 8.0, $"Expected deep trunk valley incision >= 8 m, got {maxTrunkIncisionMeters:F3} m.");
        Assert.True(trunkMean > ridgeMean + 4.0, $"Expected trunk mean incision ({trunkMean:F3} m) >> ridge mean ({ridgeMean:F3} m).");

        // 2) Controlled parallel-valley lithology test using RockiesGeologyField:
        //    8 geometrically identical inclined V-valleys differ ONLY in RockiesGeologyField lithology;
        //    valleys with softer fractured fault zones must incise strictly deeper than hard granite-dominated valleys.
        static Meter SampleParallelVValleys(Meter xMeters, Meter zMeters)
        {
            double x = Math.Clamp(xMeters.Meters().ToDisplayDouble(), 0.0, 5000.0);
            double z = Math.Clamp(zMeters.Meters().ToDisplayDouble(), 0.0, 8000.0);
            int valleyIdx = Math.Clamp((int)Math.Floor(z / 1000.0), 0, 7);
            double valleyCenterZ = (valleyIdx + 0.5) * 1000.0;
            double distFromThalweg = Math.Abs(z - valleyCenterZ);
            double elev = 3500.0 - 0.12 * x + 0.35 * distFromThalweg;
            return Meter.Create(elev);
        }

        var valleyGeo = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: SampleParallelVValleys);
        var valleyBounds = new MacroGridBounds(0, 0, 4, 7);
        var valleyGrid = new MacroWatershedGrid(SampleParallelVValleys, valleyGeo, valleyBounds);

        double bestSoftMeanIncision = -1.0;
        double bestSoftMeanErod = -1.0;
        double hardestMeanIncision = double.PositiveInfinity;
        double hardestMeanErod = double.PositiveInfinity;

        for (int vz = 0; vz < 8; vz++)
        {
            valleyGrid.DiscoverCell(3, vz);
            double sumIncision = 0.0;
            double sumErod = 0.0;
            int count = 0;

            int subZ = vz * MacroWatershedGrid.SubCellsPerMacroAxis + 8;
            for (int sx = 16; sx <= 60; sx++)
            {
                if (!valleyGrid.IsSubCellCarved(sx, subZ))
                    continue;
                double inc = -valleyGrid.GetSubCellCarvedBedDeltaMeters(sx, subZ).Meters().ToDisplayDouble();
                Meter xm = Meter.Create((sx + 0.5) * 62.5);
                Meter zm = Meter.Create((subZ + 0.5) * 62.5);
                double erod = valleyGeo.SampleAt(xm, zm).BedrockErodibilityFactor;
                sumIncision += inc;
                sumErod += erod;
                count++;
            }

            Assert.True(count >= 30);
            double meanInc = sumIncision / count;
            double meanErod = sumErod / count;
            if (meanErod > bestSoftMeanErod)
            {
                bestSoftMeanErod = meanErod;
                bestSoftMeanIncision = meanInc;
            }
            if (meanErod < hardestMeanErod)
            {
                hardestMeanErod = meanErod;
                hardestMeanIncision = meanInc;
            }
        }

        Assert.True(bestSoftMeanErod > hardestMeanErod * 1.15,
            $"Expected RockiesGeologyField contrast across parallel valleys: softErod={bestSoftMeanErod:F3}, hardErod={hardestMeanErod:F3}");
        Assert.True(bestSoftMeanIncision > hardestMeanIncision,
            $"Expected more fractured/erodible valley ({bestSoftMeanIncision:F3} m) to incise deeper than harder granite valley ({hardestMeanIncision:F3} m).");
    }

    [Fact]
    public void BilinearCarvedDelta_IsSmoothAcrossSubcellBoundaries()
    {
        var range = new SyntheticRockiesRange(seed: 20260418);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: range.SampleRawElevMeters);
        var bounds = new MacroGridBounds(0, 0, 15, 11);
        var grid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);

        grid.DiscoverCell(13, 4);

        double subSize = MacroWatershedGrid.SubCellSizeMeters.Meters().ToDisplayDouble();
        int targetSx = -1;
        int targetSz = -1;
        double leftDelta = 0.0;
        double rightDelta = 0.0;

        int baseSx = 13 * MacroWatershedGrid.SubCellsPerMacroAxis;
        int baseSz = 4 * MacroWatershedGrid.SubCellsPerMacroAxis;
        for (int lz = 1; lz < MacroWatershedGrid.SubCellsPerMacroAxis - 1 && targetSx < 0; lz++)
        {
            for (int lx = 1; lx < MacroWatershedGrid.SubCellsPerMacroAxis - 2; lx++)
            {
                int sx = baseSx + lx;
                int sz = baseSz + lz;
                if (!grid.IsSubCellCarved(sx, sz) || !grid.IsSubCellCarved(sx + 1, sz))
                    continue;
                double d0 = grid.GetSubCellCarvedBedDeltaMeters(sx, sz).Meters().ToDisplayDouble();
                double d1 = grid.GetSubCellCarvedBedDeltaMeters(sx + 1, sz).Meters().ToDisplayDouble();
                if (Math.Min(d0, d1) < -1.0 && Math.Abs(d1 - d0) > 0.25)
                {
                    targetSx = sx;
                    targetSz = sz;
                    leftDelta = d0;
                    rightDelta = d1;
                    break;
                }
            }
        }

        Assert.True(targetSx >= 0, "Expected an interior carved sub-cell pair with distinct incision deltas.");

        double zCenter = (targetSz + 0.5) * subSize;
        double xStart = (targetSx + 0.5) * subSize;
        double expectedStepDelta = ((rightDelta - leftDelta) / subSize) * 0.5;
        double prev = grid.SampleCarvedBedDeltaMeters(Meter.Create(xStart), Meter.Create(zCenter)).Meters().ToDisplayDouble();
        Assert.Equal(leftDelta, prev, precision: 4);

        for (int step = 1; step <= 125; step++)
        {
            double x = xStart + step * 0.5;
            double cur = grid.SampleCarvedBedDeltaMeters(Meter.Create(x), Meter.Create(zCenter)).Meters().ToDisplayDouble();
            Assert.True(cur <= 0.0);
            Assert.True(Math.Abs((cur - prev) - expectedStepDelta) < 1e-3,
                $"Expected smooth linear transition across sub-cell boundary at x={x:F2}: step={cur - prev:F5}, expected={expectedStepDelta:F5}");
            prev = cur;
        }
        Assert.Equal(rightDelta, prev, precision: 4);

        // Also verify smooth falloff to 0 m against an uncarved TopographyOnly neighbor edge without promoting it to HydrologyCarved.
        int edgeSx = baseSx + MacroWatershedGrid.SubCellsPerMacroAxis - 1;
        int edgeSz = -1;
        double edgeCenterDelta = 0.0;
        for (int lz = 1; lz < MacroWatershedGrid.SubCellsPerMacroAxis - 1; lz++)
        {
            int sz = baseSz + lz;
            if (!grid.IsSubCellCarved(edgeSx, sz))
                continue;
            double d = grid.GetSubCellCarvedBedDeltaMeters(edgeSx, sz).Meters().ToDisplayDouble();
            if (d < -0.5)
            {
                edgeSz = sz;
                edgeCenterDelta = d;
                break;
            }
        }

        Assert.True(edgeSz >= 0, "Expected a carved outlet sub-cell along east border of (13,4).");
        Assert.Equal(MacroCellState.TopographyOnly, grid.GetCellState(14, 4));
        Assert.False(grid.IsSubCellCarved(edgeSx + 1, edgeSz));

        double edgeZ = (edgeSz + 0.5) * subSize;
        double edgeX0 = (edgeSx + 0.5) * subSize;
        double prevEdge = grid.SampleCarvedBedDeltaMeters(Meter.Create(edgeX0), Meter.Create(edgeZ)).Meters().ToDisplayDouble();
        Assert.Equal(edgeCenterDelta, prevEdge, precision: 4);

        // Walk toward the macro-cell east border (staying strictly inside cell 13 so cell 14 stays uncarved TopographyOnly).
        for (double dx = 0.5; dx < 31.0; dx += 0.5)
        {
            double cur = grid.SampleCarvedBedDeltaMeters(Meter.Create(edgeX0 + dx), Meter.Create(edgeZ)).Meters().ToDisplayDouble();
            Assert.True(cur <= 0.0 && cur >= prevEdge - 1e-5,
                $"Expected monotonic smooth taper toward 0 m at uncarved border: prev={prevEdge:F4}, cur={cur:F4}");
            prevEdge = cur;
        }
        Assert.Equal(MacroCellState.TopographyOnly, grid.GetCellState(14, 4));
        Assert.False(grid.IsSubCellCarved(edgeSx + 1, edgeSz));
    }

    [Fact]
    public void ProgressiveDiscovery_MatchesAtomicFastscapeCarveAndFillsMapSnapshot()
    {
        var range = new SyntheticRockiesRange(seed: 20260418);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: range.SampleRawElevMeters);
        var bounds = new MacroGridBounds(0, 0, 15, 11);

        var atomicGrid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);
        atomicGrid.DiscoverCell(13, 4);

        var progGrid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);
        progGrid.BeginProgressiveDiscoveryCell(13, 4);
        Assert.True(progGrid.IsProgressiveCarveActive);
        Assert.Equal(0, progGrid.ProgressiveCarveStepIndex);
        Assert.Equal(20, progGrid.ProgressiveCarveTotalSteps);

        for (int step = 1; step <= 20; step++)
        {
            bool done = progGrid.StepProgressiveCarve(1);
            Assert.Equal(step == 20, done);
            Assert.Equal(step, progGrid.ProgressiveCarveStepIndex);
        }
        Assert.False(progGrid.IsProgressiveCarveActive);

        for (int cz = 0; cz < 12; cz++)
        {
            for (int cx = 0; cx < 16; cx++)
            {
                Assert.Equal(atomicGrid.GetCellState(cx, cz), progGrid.GetCellState(cx, cz));
                if (atomicGrid.GetCellState(cx, cz) != MacroCellState.HydrologyCarved)
                    continue;
                for (int lz = 0; lz < 16; lz++)
                {
                    int sz = cz * 16 + lz;
                    for (int lx = 0; lx < 16; lx++)
                    {
                        int sx = cx * 16 + lx;
                        Assert.Equal(
                            atomicGrid.GetSubCellCarvedBedDeltaMeters(sx, sz).Meters().ToDisplayDouble(),
                            progGrid.GetSubCellCarvedBedDeltaMeters(sx, sz).Meters().ToDisplayDouble(),
                            precision: 6);
                    }
                }
            }
        }

        const int cellsX = 5;
        const int cellsZ = 5;
        var states = new byte[cellsX * cellsZ];
        var elev = new float[cellsX * 16 * cellsZ * 16];
        var carved = new float[cellsX * 16 * cellsZ * 16];
        var discharge = new float[cellsX * 16 * cellsZ * 16];
        var lakeDepth = new float[cellsX * 16 * cellsZ * 16];

        progGrid.FillMapSnapshot(10, 2, cellsX, cellsZ, states, elev, carved, discharge, lakeDepth);
        Assert.Equal((byte)MacroCellState.HydrologyCarved, states[(4 - 2) * cellsX + (13 - 10)]);
        Assert.Contains(discharge, q => q > 1.0f);
        Assert.Contains(carved, c => c < -1.0f);
    }

    [Fact]
    public void ReadOnlySampling_DoesNotAutoDiscoverCellsOrShortCircuitProgressiveCarve()
    {
        var range = new SyntheticRockiesRange(seed: 20260418);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: range.SampleRawElevMeters);
        var bounds = new MacroGridBounds(0, 0, 15, 11);
        var grid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);

        // Sampling undiscovered cell (2, 2) must remain pure read-only.
        Meter sampleDelta = grid.SampleCarvedBedDeltaMeters(Meter.Create(2500.0), Meter.Create(2500.0));
        DischargeM3PerSec sampleQ = grid.SampleMacroDischarge(Meter.Create(2500.0), Meter.Create(2500.0));
        Meter sampleLakeDepth = grid.SampleLakeDepthMeters(Meter.Create(2500.0), Meter.Create(2500.0));
        Assert.Equal(Meter.Zero, sampleDelta);
        Assert.Equal(DischargeM3PerSec.Zero, sampleQ);
        Assert.Equal(Meter.Zero, sampleLakeDepth);
        Assert.Equal(MacroCellState.Undiscovered, grid.GetCellState(2, 2));
        Assert.Equal(0, grid.CarveRevision);

        // Sampling during progressive carve must not complete or mutate progressive state.
        grid.BeginProgressiveDiscoveryCell(13, 4);
        Assert.True(grid.IsProgressiveCarveActive);
        int rev0 = grid.CarveRevision;
        _ = grid.SampleCarvedBedDeltaMeters(Meter.Create(13_500.0), Meter.Create(4_500.0));
        _ = grid.SampleLakeSurfaceElevMeters(Meter.Create(13_500.0), Meter.Create(4_500.0));
        Assert.True(grid.IsProgressiveCarveActive);
        Assert.Equal(0, grid.ProgressiveCarveStepIndex);
        Assert.Equal(rev0, grid.CarveRevision);

        grid.StepProgressiveCarve(1);
        Assert.True(grid.CarveRevision > rev0);
    }

    [Fact]
    public void PartialCellLockoutIsPrevented_AndDiscoverAtWorldCovers32mBorderNeighbors()
    {
        var range = new SyntheticRockiesRange(seed: 20260418);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: range.SampleRawElevMeters);
        var bounds = new MacroGridBounds(0, 0, 15, 11);
        var grid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);

        // Discover downstream cell (13, 4); find an upstream cell that is partially carved (HydrologyCarved but not all 256 sub-cells).
        grid.DiscoverCell(13, 4);
        (int partialCx, int partialCz) = (-1, -1);
        for (int cz = 0; cz < 12 && partialCx < 0; cz++)
        {
            for (int cx = 0; cx < 16; cx++)
            {
                if (grid.GetCellState(cx, cz) == MacroCellState.HydrologyCarved && !grid.AreAllSubCellsCarved(cx, cz))
                {
                    partialCx = cx;
                    partialCz = cz;
                    break;
                }
            }
        }
        Assert.True(partialCx >= 0, "Expected at least one partially carved upstream macro-cell.");

        int revBefore = grid.CarveRevision;
        grid.DiscoverCell(partialCx, partialCz);
        Assert.True(grid.AreAllSubCellsCarved(partialCx, partialCz));
        Assert.True(grid.CarveRevision > revBefore);

        // DiscoverAtWorld within 32 m of the (5, 4) -> (6, 4) border must carve both sides.
        var borderGrid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);
        borderGrid.DiscoverAtWorld(Meter.Create(5990.0), Meter.Create(4500.0));
        Assert.True(borderGrid.AreAllSubCellsCarved(5, 4));
        Assert.True(borderGrid.AreAllSubCellsCarved(6, 4));
    }

    [Fact]
    public async System.Threading.Tasks.Task ConcurrentSamplingDuringDiscoveryAndStepping_IsThreadSafe()
    {
        var range = new SyntheticRockiesRange(seed: 20260418);
        var geology = new RockiesGeologyField(seed: 20260412, sampleElevationMeters: range.SampleRawElevMeters);
        var bounds = new MacroGridBounds(0, 0, 15, 11);
        var grid = new MacroWatershedGrid(range.SampleRawElevMeters, geology, bounds);

        grid.BeginProgressiveDiscoveryCell(13, 4);
        using var stop = new System.Threading.CancellationTokenSource();
        var readerTask = System.Threading.Tasks.Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                Meter d = grid.SampleCarvedBedDeltaMeters(Meter.Create(13_500.0), Meter.Create(4_500.0));
                DischargeM3PerSec q = grid.SampleMacroDischarge(Meter.Create(13_500.0), Meter.Create(4_500.0));
                Assert.True(double.IsFinite(d.Meters().ToDisplayDouble()));
                Assert.True(q >= DischargeM3PerSec.Zero);
            }
        });

        for (int i = 0; i < 20; i++)
            grid.StepProgressiveCarve(1);
        grid.DiscoverAtWorld(Meter.Create(1_500.0), Meter.Create(8_500.0));

        stop.Cancel();
        await readerTask;
    }

    [Fact]
    public void EnsureFastscapeBuffersResize_DoesNotCorruptActiveNodesOnWideDendriticBasin()
    {
        // Construct a comb of 30 1-subcell-wide incised ditches draining into an E-W trunk into cell (0, 6).
        // With steep N-S ramp (10 m/subcell) and 2 m ditch depth, ridge columns drain straight south
        // into the next cell rather than sideways into the ditch (10/62.5 > 12/(62.5*sqrt(2))).
        // That yields ~1530 active nodes (initial cap = 4096) and ~2880 distinct boundary neighbors
        // (totalNodes > 4096), forcing EnsureFastscapeBuffers to resize mid-boundary-discovery.
        const double subSize = 62.5;
        var bounds = new MacroGridBounds(0, 0, 7, 7);

        Meter SampleCombElevMeters(Meter xM, Meter zM)
        {
            int sx = (int)Math.Floor(xM.Meters().ToDisplayDouble() / subSize);
            int sz = (int)Math.Floor(zM.Meters().ToDisplayDouble() / subSize);

            if (sz == 96 && sx >= 0 && sx <= 92)
                return Meter.Create(30.0 + 0.1 * sx);
            if (sz >= 97)
                return Meter.Create(45.0 - 10.0 * (sz - 97));

            double baseRamp = 1000.0 - 10.0 * sz;
            if (sz >= 48 && sz <= 95 && sx >= 3 && sx <= 90 && (sx % 3) == 0)
                return Meter.Create(baseRamp - 2.0);

            return Meter.Create(baseRamp);
        }

        var truthGrid = new MacroWatershedGrid(SampleCombElevMeters, geology: null, bounds: bounds);
        MacroGroundTruthResult truth = truthGrid.SolveBoundedGroundTruth();

        var grid = new MacroWatershedGrid(SampleCombElevMeters, geology: null, bounds: bounds);
        MacroWatershedStats stats = grid.DiscoverCell(0, 6);

        Assert.True(stats.LastDiscoveryNewlyCarvedSubCells > 1000,
            $"Expected >1000 active sub-cells to force boundary growth past 4096, got {stats.LastDiscoveryNewlyCarvedSubCells}.");

        // Every carved sub-cell in the comb ditches and trunk must have valid finite incision matching ground truth.
        int verifiedDitchCells = 0;
        for (int k = 1; k <= 30; k++)
        {
            int sx = 3 * k;
            for (int sz = 48; sz <= 95; sz++)
            {
                Assert.True(grid.IsSubCellCarved(sx, sz), $"Expected ditch cell ({sx}, {sz}) to be carved.");
                double simDelta = grid.GetSubCellCarvedBedDeltaMeters(sx, sz).Meters().ToDisplayDouble();
                double refDelta = truth.GetSubCellCarvedBedDeltaMeters(sx, sz).Meters().ToDisplayDouble();
                Assert.True(double.IsFinite(simDelta) && simDelta <= 0.0);
                Assert.InRange(Math.Abs(simDelta - refDelta), 0.0, 0.50);
                verifiedDitchCells++;
            }
            Assert.True(grid.GetSubCellCarvedBedDeltaMeters(sx, 95).Meters().ToDisplayDouble() < -0.5,
                $"Expected ditch outlet ({sx}, 95) to have >0.5 m fluvial incision.");
        }
        Assert.Equal(30 * 48, verifiedDitchCells);
        Assert.True(grid.GetSubCellCarvedBedDeltaMeters(15, 96).Meters().ToDisplayDouble() < -0.1,
            "Expected trunk sub-cell (15, 96) to show non-zero fluvial incision after buffer resize.");
    }
}
