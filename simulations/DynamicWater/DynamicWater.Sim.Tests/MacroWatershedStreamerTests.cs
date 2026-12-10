using System;
using Xunit;

namespace DynamicWater.Sim.Tests;

public sealed class MacroWatershedStreamerTests
{
    [Fact]
    public void Topography_ContainsDivideDetachedPeaksTarnsSeamBumpsAndLithology()
    {
        var topo = new MacroRangeTopography(seed: 20260418);

        // Verify central Continental Divide spine (~3,700 - 3,900 m ASL) in middle z, lower at ends.
        double midDivideElev = topo.SampleAtMeters(topo.GetDivideCenterXMeters(6000.0), 6000.0).RawBedElevMeters;
        double northEndDivideElev = topo.SampleAtMeters(topo.GetDivideCenterXMeters(250.0), 250.0).RawBedElevMeters;
        Assert.InRange(midDivideElev, 3680.0, 3930.0);
        Assert.True(midDivideElev > northEndDivideElev + 200.0,
            $"Expected middle divide ({midDivideElev:F1} m) higher than north pass ({northEndDivideElev:F1} m).");

        // Verify both detached peaks sit off the divide and rise higher than the main spine (~3,950+ m ASL).
        double eastPeakElev = topo.SampleAtMeters(topo.EastDetachedPeakXMeters, topo.EastDetachedPeakZMeters).RawBedElevMeters;
        double westPeakElev = topo.SampleAtMeters(topo.WestDetachedPeakXMeters, topo.WestDetachedPeakZMeters).RawBedElevMeters;
        Assert.InRange(eastPeakElev, 3980.0, 4150.0);
        Assert.InRange(westPeakElev, 3920.0, 4080.0);
        Assert.True(eastPeakElev > midDivideElev,
            $"East detached peak ({eastPeakElev:F1} m) should exceed main divide ({midDivideElev:F1} m).");
        Assert.True(westPeakElev > midDivideElev,
            $"West detached peak ({westPeakElev:F1} m) should exceed main divide ({midDivideElev:F1} m).");
        Assert.True(topo.EastDetachedPeakXMeters > topo.GetDivideCenterXMeters(topo.EastDetachedPeakZMeters) + 2000.0);
        Assert.True(topo.WestDetachedPeakXMeters < topo.GetDivideCenterXMeters(topo.WestDetachedPeakZMeters) - 2000.0);

        // Verify hard granite vs fractured fault rock contrast.
        double minStrength = double.MaxValue;
        double maxStrength = double.MinValue;
        for (int sz = 0; sz < topo.WorldSubCellsZ; sz += 4)
        {
            for (int sx = 0; sx < topo.WorldSubCellsX; sx += 4)
            {
                MacroSubCellTopography s = topo.SampleSubCell(sx, sz);
                minStrength = Math.Min(minStrength, s.RockTensileStrengthMpa);
                maxStrength = Math.Max(maxStrength, s.RockTensileStrengthMpa);
            }
        }
        Assert.True(maxStrength >= 12.5, $"Expected hard granite ribs >= 12.5 MPa, got {maxStrength:F2}");
        Assert.True(minStrength <= 3.5, $"Expected weak fault corridors <= 3.5 MPa, got {minStrength:F2}");
    }

    [Fact]
    public void DiscoverSingleDownstreamCell_MatchesFullMapGroundTruthDischargeExactly()
    {
        var streamer = new MacroWatershedStreamer(seed: 20260418);
        MacroGroundTruthResult groundTruth = streamer.SolveFullMapGroundTruth();

        // Pick an East downstream valley cell (13, 4) fed by the main divide AND the East detached peak (11, 4).
        int targetX = 13;
        int targetZ = 4;
        MacroStreamerStats stats = streamer.DiscoverCell(targetX, targetZ);

        double simQ = streamer.GetMacroCellMaxDischargeM3PerSec(targetX, targetZ);
        double truthQ = groundTruth.GetMacroCellMaxDischargeM3PerSec(targetX, targetZ);
        double relError = Math.Abs(simQ - truthQ) / Math.Max(1e-9, truthQ);

        Assert.True(truthQ > 1.0, $"Expected meaningful valley discharge at ({targetX},{targetZ}), got {truthQ:F4} m^3/s");
        Assert.True(relError < 1e-4, $"Expected exact match (< 0.01% error), got simQ={simQ:F6}, truthQ={truthQ:F6}, relError={relError:E3}");
        Assert.True(stats.HydrologyCarvedCells < stats.TotalMacroCells * 0.55,
            $"Expected massive cell savings (< 55% carved), got {stats.HydrologyCarvedCells}/{stats.TotalMacroCells}");
        Assert.Equal(stats.TotalMacroCells, stats.UndiscoveredCells + stats.TopographyModeledCells + stats.HydrologyCarvedCells);
    }

    [Fact]
    public void DetachedHigherPeak_IsDiscoveredAutomaticallyWithoutCentralSpineAssumption()
    {
        var streamer = new MacroWatershedStreamer(seed: 20260418);
        MacroGroundTruthResult groundTruth = streamer.SolveFullMapGroundTruth();

        // Downstream of the East detached peak (cell 11,4) -> cell (14, 4).
        MacroStreamerStats eastStats = streamer.DiscoverCell(14, 4);
        Assert.Equal(MacroCellState.HydrologyCarved, streamer.GetCellState(streamer.Topography.EastDetachedPeakCellX, streamer.Topography.EastDetachedPeakCellZ));
        Assert.True(eastStats.DetachedPeaksCapturedCount >= 1);

        double eastSimQ = streamer.GetMacroCellMaxDischargeM3PerSec(14, 4);
        double eastTruthQ = groundTruth.GetMacroCellMaxDischargeM3PerSec(14, 4);
        Assert.True(Math.Abs(eastSimQ - eastTruthQ) / eastTruthQ < 1e-4);

        // Fresh streamer: test West detached peak (cell 3,8) from downstream cell (1, 8).
        var westStreamer = new MacroWatershedStreamer(seed: 20260418);
        MacroStreamerStats westStats = westStreamer.DiscoverCell(1, 8);
        Assert.Equal(MacroCellState.HydrologyCarved, westStreamer.GetCellState(westStreamer.Topography.WestDetachedPeakCellX, westStreamer.Topography.WestDetachedPeakCellZ));
        Assert.Equal(1, westStats.DetachedPeaksCapturedCount);

        double westSimQ = westStreamer.GetMacroCellMaxDischargeM3PerSec(1, 8);
        double westTruthQ = groundTruth.GetMacroCellMaxDischargeM3PerSec(1, 8);
        Assert.True(Math.Abs(westSimQ - westTruthQ) / westTruthQ < 1e-4);
    }

    [Fact]
    public void FillAndSpillAlpineLake_UsesWaterSurfaceHeightAndRoutesAcrossCellBorder()
    {
        var streamer = new MacroWatershedStreamer(seed: 20260418);
        MacroGroundTruthResult groundTruth = streamer.SolveFullMapGroundTruth();

        // Discover downstream cell (12, 8) fed by the East Alpine Tarn at (9, 8) spilling across into (10, 8) -> (11, 8) -> (12, 8).
        MacroStreamerStats stats = streamer.DiscoverCell(12, 8);

        int tarnCenterSubX = (int)(streamer.Topography.EastTarnXMeters / MacroRangeTopography.SubCellSizeMeters);
        int tarnCenterSubZ = (int)(streamer.Topography.EastTarnZMeters / MacroRangeTopography.SubCellSizeMeters);

        Assert.True(streamer.IsSubCellCarved(tarnCenterSubX, tarnCenterSubZ),
            "Closed alpine tarn center should be carved via fill-and-spill spillway routing.");
        double lakeDepth = streamer.GetSubCellLakeDepthMeters(tarnCenterSubX, tarnCenterSubZ);
        double rawBed = streamer.GetSubCellRawBedElevMeters(tarnCenterSubX, tarnCenterSubZ);
        double lakeSurface = streamer.GetSubCellLakeSurfaceElevMeters(tarnCenterSubX, tarnCenterSubZ);
        double filledSurface = streamer.GetSubCellFilledSurfaceElevMeters(tarnCenterSubX, tarnCenterSubZ);

        Assert.True(lakeDepth > 5.0, $"Expected deep alpine tarn (> 5 m), got {lakeDepth:F2} m");
        Assert.True(lakeSurface > rawBed + 5.0);
        Assert.True(filledSurface >= lakeSurface);
        Assert.True(stats.ActiveLakeSpillwaysCount >= 1);

        double simQ = streamer.GetMacroCellMaxDischargeM3PerSec(12, 8);
        double truthQ = groundTruth.GetMacroCellMaxDischargeM3PerSec(12, 8);
        double relError = Math.Abs(simQ - truthQ) / Math.Max(1e-9, truthQ);
        Assert.True(relError < 1e-4, $"Expected exact lake spill Q match, simQ={simQ:F6}, truthQ={truthQ:F6}");
    }

    [Fact]
    public void IncrementalDownstreamWalk_ReusesAlreadyCarvedCellsAndExpandsOnlyNewTributaries()
    {
        var streamer = new MacroWatershedStreamer(seed: 20260418);
        MacroGroundTruthResult groundTruth = streamer.SolveFullMapGroundTruth();

        // Step 1: Discover upper valley cell (11, 8).
        MacroStreamerStats s1 = streamer.DiscoverCell(11, 8);
        double q1 = streamer.GetMacroCellMaxDischargeM3PerSec(11, 8);
        double t1 = groundTruth.GetMacroCellMaxDischargeM3PerSec(11, 8);
        Assert.True(Math.Abs(q1 - t1) / t1 < 1e-4, $"Step 1 Q mismatch at (11,8): simQ={q1:F6}, truthQ={t1:F6}");

        // Step 2: Walk one cell downstream to (12, 8).
        MacroStreamerStats s2 = streamer.DiscoverCell(12, 8);
        double q2 = streamer.GetMacroCellMaxDischargeM3PerSec(12, 8);
        double t2 = groundTruth.GetMacroCellMaxDischargeM3PerSec(12, 8);
        Assert.True(Math.Abs(q2 - t2) / t2 < 1e-4, $"Step 2 Q mismatch at (12,8): simQ={q2:F6}, truthQ={t2:F6}");
        Assert.True(s2.HydrologyCarvedCells >= s1.HydrologyCarvedCells);
        Assert.True(s2.LastDiscoveryReusedCarvedSubCells > 0,
            "Walking downstream should reuse already-carved upstream sub-cells without recomputing them.");
        Assert.True(s2.LastDiscoveryNewlyCarvedCells <= 16,
            $"Walking 1 cell downstream should only carve incremental downstream/tributary cells, got {s2.LastDiscoveryNewlyCarvedCells}.");
        Assert.True(s2.LastDiscoveryNewlyCarvedSubCells < s2.HydrologyCarvedCells * MacroRangeTopography.SubCellsPerMacroAxis * MacroRangeTopography.SubCellsPerMacroAxis);

        // Step 3: Walk another cell downstream to (13, 8).
        MacroStreamerStats s3 = streamer.DiscoverCell(13, 8);
        double q3 = streamer.GetMacroCellMaxDischargeM3PerSec(13, 8);
        double t3 = groundTruth.GetMacroCellMaxDischargeM3PerSec(13, 8);
        Assert.True(Math.Abs(q3 - t3) / t3 < 1e-4);
        Assert.True(s3.HydrologyCarvedCells >= s2.HydrologyCarvedCells);
        Assert.True(s3.LastDiscoveryReusedCarvedSubCells > 0);
        Assert.True(streamer.ComputeMaxRelativeDischargeErrorFrac(groundTruth) < 1e-4);
    }

    [Fact]
    public void SeamBumpPruning_DoesNotSprawlAcrossDividesIntoUnrelatedValleys()
    {
        var streamer = new MacroWatershedStreamer(seed: 20260418);

        // Discover an East-side valley cell (13, 5).
        MacroStreamerStats stats = streamer.DiscoverCell(13, 5);

        // Cells deep on the West side of the Continental Divide must remain completely Undiscovered!
        for (int cz = 0; cz < streamer.MacroCellsZ; cz++)
        {
            for (int cx = 0; cx <= 4; cx++)
            {
                Assert.Equal(MacroCellState.Undiscovered, streamer.GetCellState(cx, cz));
            }
        }

        // Unrelated East valleys (e.g. far North/South corners) should also stay Undiscovered.
        Assert.Equal(MacroCellState.Undiscovered, streamer.GetCellState(14, 0));
        Assert.Equal(MacroCellState.Undiscovered, streamer.GetCellState(14, 11));
        Assert.True(stats.UndiscoveredCells >= 100,
            $"Expected >= 100 Undiscovered cells skipped out of 192, got {stats.UndiscoveredCells}");
    }

    [Fact]
    public void FaultBands_CarveDeeperChannelsThanHardGraniteRibsUnderComparableFlow()
    {
        var streamer = new MacroWatershedStreamer(seed: 20260418);
        MacroGroundTruthResult truth = streamer.SolveFullMapGroundTruth();

        double maxFracturedIncisionMeters = 0.0;
        double maxGraniteIncisionMeters = 0.0;
        for (int sz = 0; sz < streamer.WorldSubCellsZ; sz++)
        {
            for (int sx = 0; sx < streamer.WorldSubCellsX; sx++)
            {
                int idx = sz * streamer.WorldSubCellsX + sx;
                double q = truth.DischargeM3PerSec[idx];
                if (q < 0.5) continue;

                MacroSubCellTopography topo = streamer.Topography.SampleSubCell(sx, sz);
                double incision = -truth.CarvedBedDeltaMeters[idx];
                if (topo.FractureWeaknessFrac > 0.60)
                    maxFracturedIncisionMeters = Math.Max(maxFracturedIncisionMeters, incision);
                else if (topo.RockTensileStrengthMpa > 12.0 && topo.FractureWeaknessFrac < 0.15)
                    maxGraniteIncisionMeters = Math.Max(maxGraniteIncisionMeters, incision);
            }
        }

        Assert.True(maxFracturedIncisionMeters > 0.5,
            $"Expected significant incision in fractured fault corridors, got {maxFracturedIncisionMeters:F3} m");
        Assert.True(maxFracturedIncisionMeters > maxGraniteIncisionMeters * 1.4,
            $"Expected fractured fault bands ({maxFracturedIncisionMeters:F2} m) to carve substantially deeper than hard granite ({maxGraniteIncisionMeters:F2} m).");
    }

    [Fact]
    public void MultiRegionClicks_AllMatchFullMapGroundTruthAndAchieveHighSkipRate()
    {
        var truthStreamer = new MacroWatershedStreamer(seed: 20260418);
        MacroGroundTruthResult truth = truthStreamer.SolveFullMapGroundTruth();

        (int cx, int cz)[] sampleTargets =
        {
            (13, 4), (14, 4), (12, 8), (14, 8), (11, 1),
            (2, 3), (1, 8), (3, 8), (5, 3), (9, 8)
        };

        foreach (var (cx, cz) in sampleTargets)
        {
            var s = new MacroWatershedStreamer(seed: 20260418);
            MacroStreamerStats st = s.DiscoverCell(cx, cz);
            double simQ = s.GetMacroCellMaxDischargeM3PerSec(cx, cz);
            double truthQ = truth.GetMacroCellMaxDischargeM3PerSec(cx, cz);
            double relErr = truthQ > 1e-6 ? Math.Abs(simQ - truthQ) / truthQ : Math.Abs(simQ - truthQ);
            Assert.True(relErr < 1e-4, $"Target ({cx},{cz}) Q mismatch: sim={simQ:F6}, truth={truthQ:F6}");
            Assert.True(st.UndiscoveredCells >= 90,
                $"Expected high skip rate at ({cx},{cz}), got Undiscovered={st.UndiscoveredCells}/192");
        }
    }
}
