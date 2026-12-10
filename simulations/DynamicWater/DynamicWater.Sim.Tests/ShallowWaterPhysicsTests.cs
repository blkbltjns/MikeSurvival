using System;
using System.Collections.Generic;
using System.Diagnostics;
using Xunit;

namespace DynamicWater.Sim.Tests;

public sealed class ShallowWaterPhysicsTests
{
    private static void StepSeconds(SparseShallowWaterSim sim, double totalSeconds, double stepDt = 0.05)
    {
        int steps = (int)Math.Ceiling(totalSeconds / stepDt);
        for (int i = 0; i < steps; i++)
            sim.Step(stepDt);
    }

    [Fact]
    public void ClosedBasin_ConservesExactWaterVolume()
    {
        var sim = new SparseShallowWaterSim(
            TestValleyTerrain.SampleElevationMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = false,
            EnableSleep = false
        };

        // Drop a large volume in the upper-mid valley spanning block boundaries and let it slosh & spread.
        sim.AddWaterVolume(centerXMeters: 16.0, centerZMeters: TestValleyTerrain.ChannelCenterZ(16.0), radiusMeters: 3.5, depthMeters: 0.45);
        double initialVolumeM3 = sim.ComputeTotalVolumeM3();
        Assert.True(initialVolumeM3 > 10.0);

        StepSeconds(sim, 12.0);

        double finalVolumeM3 = sim.ComputeTotalVolumeM3();
        double relError = Math.Abs(finalVolumeM3 - initialVolumeM3) / initialVolumeM3;
        Assert.True(relError < 1e-4, $"Closed basin relative volume error {relError:E3} exceeded 1e-4 (init={initialVolumeM3:F4}, final={finalVolumeM3:F4})");
    }

    [Fact]
    public void SteadyCreek_ConservesInflowOutflowBalance()
    {
        var sim = new SparseShallowWaterSim(
            TestValleyTerrain.SampleElevationMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            EnableSleep = false
        };

        const double inflowQ = 0.55;
        sim.SetInflows(TestValleyTerrain.DefaultInflow(inflowQ));

        // Run until creek reaches steady state across the entire 64 m valley.
        StepSeconds(sim, 75.0);

        double expectedVolumeM3 = sim.TotalInflowVolumeM3 - sim.TotalOutflowVolumeM3;
        double actualVolumeM3 = sim.ComputeTotalVolumeM3();
        double massBalanceErr = Math.Abs(actualVolumeM3 - expectedVolumeM3) / Math.Max(1.0, sim.TotalInflowVolumeM3);
        Assert.True(massBalanceErr < 5e-4, $"Open creek global mass error {massBalanceErr:E3} (actual={actualVolumeM3:F4}, expected={expectedVolumeM3:F4})");

        // At steady state, outflow discharge matches inflow discharge closely.
        double dischargeErr = Math.Abs(sim.LastOutflowM3PerSec - inflowQ) / inflowQ;
        Assert.True(dischargeErr < 0.05, $"Steady outflow {sim.LastOutflowM3PerSec:F4} m3/s did not match inflow {inflowQ:F4} m3/s");
    }

    [Fact]
    public void LakeAtRest_OverSteepTerrainAndEdgeBlockedLog_RemainsExactRest()
    {
        // Steep uneven terrain with bowl + ridge + edge-blocked log across the lake.
        static double SteepUnevenTerrain(double x, double z)
        {
            double dx = (x - 16.0) / 14.0;
            double dz = (z - 16.0) / 14.0;
            double bowl = 2.6 * (dx * dx + dz * dz);
            double ridge = 0.65 * Math.Exp(-Math.Pow((x - 16.0) / 2.2, 2.0)) * (0.5 + 0.5 * Math.Cos(z * 0.45));
            double rough = 0.12 * Math.Sin(x * 1.1) * Math.Cos(z * 0.9);
            return 1.0 + bowl + ridge + rough;
        }

        var sim = new SparseShallowWaterSim(
            SteepUnevenTerrain,
            cellSizeMeters: 0.25,
            blockCells: 64,
            minDomainXMeters: 0.0,
            maxDomainXMeters: 32.0,
            minDomainZMeters: 0.0,
            maxDomainZMeters: 32.0)
        {
            OpenOutflowMaxX = false,
            EnableSleep = false
        };

        // Add an edge-blocked log crossing multiple cells across the lake, plus another with under-gap.
        sim.AddLog(16.0, 8.0, 16.0, 24.0, radiusMeters: 0.28, underGapFrac: 0.0);
        sim.AddLog(10.0, 14.0, 22.0, 18.0, radiusMeters: 0.22, underGapFrac: 0.25);

        sim.FillToSurfaceElevation(0.0, 0.0, 32.0, 32.0, surfaceElevMeters: 2.35);
        double initialVol = sim.ComputeTotalVolumeM3();
        Assert.True(initialVol > 50.0);

        StepSeconds(sim, 3.0);

        Assert.True(sim.LastStats.MaxSpeedMps < 1e-10, $"Lake-at-rest spurious velocity {sim.LastStats.MaxSpeedMps:E3} m/s exceeded 1e-10");
        double finalVol = sim.ComputeTotalVolumeM3();
        Assert.True(Math.Abs(finalVol - initialVol) < 1e-8);
    }

    [Fact]
    public void FastRiverVsSlowRiver_SameDepth_HigherMomentumFillsDepressionFaster()
    {
        // Two channels with identical geometry & target water depth (~0.32 m) passing an identical
        // side depression at (14, 13.5). Both channels are warmed to steady state with the side berm closed,
        // verified to have matching depth at the intake while fast speed >> slow speed, and then the identical
        // side notch is breached simultaneously.
        static SparseShallowWaterSim BuildChannelSim(double slopeX, double dischargeQ, double injectSpeedMps)
        {
            double Terrain(double x, double z)
            {
                double baseSlope = slopeX * (32.0 - x);
                // Main channel along z = 7.0 (half-width ~1.4 m).
                double distChan = Math.Abs(z - 7.0);
                double mainChan = distChan < 1.4 ? 0.0 : Math.Min(1.2, (distChan - 1.4) * 0.95);

                // Side depression centered at (15.5, 13.0), deep enough (-1.65 m) to lie well below channel water surface once breached.
                double dxDep = (x - 15.5) / 2.8;
                double dzDep = (z - 13.0) / 2.2;
                double dep = -1.65 * Math.Exp(-(dxDep * dxDep + dzDep * dzDep));

                double upWall = x < 0.75 ? 1.5 : 0.0;
                return 2.0 + baseSlope + mainChan + dep + upWall;
            }

            var sim = new SparseShallowWaterSim(
                Terrain,
                cellSizeMeters: 0.25,
                blockCells: 64,
                minDomainXMeters: 0.0,
                maxDomainXMeters: 32.0,
                minDomainZMeters: 0.0,
                maxDomainZMeters: 20.0)
            {
                OpenOutflowMaxX = true,
                EnableSleep = false
            };
            sim.SetInflows(new InflowSource(1.5, 7.0, 1.15, dischargeQ, injectSpeedMps));
            return sim;
        }

        // Manning calibration: n = 0.042, h ~ 0.30 m, W ~ 2.4 m.
        // Slow: u = 0.8 m/s -> S = (0.042 * 0.8 / 0.30^(2/3))^2 = 0.0056, Q = 2.4 * 0.30 * 0.8 = 0.58
        // Fast: u = 2.4 m/s -> S = 9 * 0.0056 = 0.0504, Q = 3 * 0.58 = 1.74
        var slowSim = BuildChannelSim(slopeX: 0.0056, dischargeQ: 0.58, injectSpeedMps: 0.80);
        var fastSim = BuildChannelSim(slopeX: 0.0504, dischargeQ: 1.74, injectSpeedMps: 2.40);

        // Warm up both rivers until steady flow reaches downstream of x = 14.
        StepSeconds(slowSim, 35.0);
        StepSeconds(fastSim, 35.0);

        DynamicWaterSample slowChan = slowSim.SampleAt(12.0, 7.0);
        DynamicWaterSample fastChan = fastSim.SampleAt(12.0, 7.0);
        Assert.True(fastChan.SpeedMps > slowChan.SpeedMps * 1.8,
            $"Expected fast river speed ({fastChan.SpeedMps:F2} m/s) >> slow river speed ({slowChan.SpeedMps:F2} m/s)");
        Assert.True(Math.Abs(fastChan.WaterDepthMeters - slowChan.WaterDepthMeters) < 0.05,
            $"Expected matched depths: fast={fastChan.WaterDepthMeters:F3} m, slow={slowChan.WaterDepthMeters:F3} m");

        // Confirm side depression starts dry in both.
        Assert.False(slowSim.SampleAt(15.5, 13.0).IsWet);
        Assert.False(fastSim.SampleAt(15.5, 13.0).IsWet);

        // Open an identical angled diversion cut from (13.0, 8.2) to (15.5, 12.6) in both sims.
        const int cuts = 12;
        for (int i = 0; i <= cuts; i++)
        {
            double f = i / (double)cuts;
            double cx = 13.0 + 2.5 * f;
            double cz = 8.2 + 4.4 * f;
            slowSim.ModifyBed(cx, cz, radiusMeters: 1.25, deltaMeters: -1.30);
            fastSim.ModifyBed(cx, cz, radiusMeters: 1.25, deltaMeters: -1.30);
        }

        StepSeconds(slowSim, 8.0);
        StepSeconds(fastSim, 8.0);

        DynamicWaterSample slowDep = slowSim.SampleAt(15.5, 13.0);
        DynamicWaterSample fastDep = fastSim.SampleAt(15.5, 13.0);
        Assert.True(fastDep.WaterDepthMeters > slowDep.WaterDepthMeters + 0.05,
            $"Expected fast river to fill side depression faster/deeper: fast={fastDep.WaterDepthMeters:F3} m, slow={slowDep.WaterDepthMeters:F3} m");
    }

    [Fact]
    public void SubmergedBoulderPourOver_ProducesSupercriticalFlowTroughJumpAndTurbulenceEmitters()
    {
        var sim = new SparseShallowWaterSim(
            TestValleyTerrain.SampleElevationMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            EnableSleep = false
        };
        sim.SetInflows(TestValleyTerrain.DefaultInflow(0.65));

        double boulderZ = TestValleyTerrain.ChannelCenterZ(20.0);
        // Submerged pour-over dome (~0.24 m tall so creek water rises and pours over the crest).
        sim.AddBoulder(20.0, boulderZ, radiusMeters: 0.90, heightMeters: 0.24);

        StepSeconds(sim, 18.0);

        // Verify pour-over over the boulder crest, supercritical acceleration on the lee side,
        // downstream trough below tailwater, hydraulic jump recovery, and turbulence emitters.
        DynamicWaterSample crest = sim.SampleAt(20.0, boulderZ);
        DynamicWaterSample leeSlope = sim.SampleAt(20.75, boulderZ);
        DynamicWaterSample tailPool = sim.SampleAt(23.5, boulderZ);

        Assert.True(crest.IsWet && crest.WaterDepthMeters > 0.04, $"Expected water pouring over boulder crest, got depth={crest.WaterDepthMeters:F4}");

        double maxLeeFroude = 0.0;
        double minTroughDepth = double.MaxValue;
        double maxTurb = 0.0;
        for (double x = 20.0; x <= 23.0; x += 0.25)
        {
            DynamicWaterSample s = sim.SampleAt(x, TestValleyTerrain.ChannelCenterZ(x));
            if (s.FroudeNumber > maxLeeFroude) maxLeeFroude = s.FroudeNumber;
            if (s.WaterDepthMeters < minTroughDepth) minTroughDepth = s.WaterDepthMeters;
            if (s.TurbulenceFrac > maxTurb) maxTurb = s.TurbulenceFrac;
        }

        Assert.True(maxLeeFroude > 1.05, $"Expected supercritical acceleration (Fr > 1.05) over pour-over boulder, got max Fr={maxLeeFroude:F2} (lee Fr={leeSlope.FroudeNumber:F2})");
        Assert.True(minTroughDepth < tailPool.WaterDepthMeters, $"Expected downstream trough ({minTroughDepth:F3} m) shallower than hydraulic-jump tailwater ({tailPool.WaterDepthMeters:F3} m)");
        Assert.True(maxTurb > 0.25, $"Expected strong turbulence spike around boulder pour-over, got {maxTurb:F2}");

        var emitters = new List<TurbulenceEmitter>();
        sim.CollectTurbulenceEmitters(emitters, minIntensityFrac: 0.18f);
        Assert.NotEmpty(emitters);
        Assert.Contains(emitters, e => e.WorldXMeters >= 19.0f && e.WorldXMeters <= 24.0f && e.VelYMps > 0.4f);
    }

    [Fact]
    public void DroppedLog_BacksUpWaterDivertsAroundEnds_AndUnderGapLeaksProportionally()
    {
        var simTight = new SparseShallowWaterSim(
            TestValleyTerrain.SampleElevationMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            EnableSleep = false
        };
        simTight.SetInflows(TestValleyTerrain.DefaultInflow(0.55));
        StepSeconds(simTight, 16.0);

        double logX = 30.0;
        double logZ = TestValleyTerrain.ChannelCenterZ(logX);
        double baselineUpDepth = simTight.SampleAt(logX - 1.0, logZ).WaterDepthMeters;

        // Place a tight log blocking the core creek thalweg (radius 0.34, span ±1.05 m) so water backs up and diverts around both ends.
        simTight.AddLog(logX, logZ - 1.05, logX, logZ + 1.05, radiusMeters: 0.34, underGapFrac: 0.0);
        StepSeconds(simTight, 12.0);

        double backedUpDepth = simTight.SampleAt(logX - 0.75, logZ).WaterDepthMeters;
        double rightBehindLog = simTight.SampleAt(logX + 0.5, logZ).WaterDepthMeters;
        DynamicWaterSample endNorth = simTight.SampleAt(logX, logZ - 1.65);
        DynamicWaterSample endSouth = simTight.SampleAt(logX, logZ + 1.65);

        Assert.True(backedUpDepth > baselineUpDepth + 0.08,
            $"Tight log should back up upstream depth: baseline={baselineUpDepth:F3}, backedUp={backedUpDepth:F3}");
        Assert.True(rightBehindLog < backedUpDepth * 0.75,
            $"Tight log should shelter cell right downstream: up={backedUpDepth:F3}, down={rightBehindLog:F3}");
        Assert.True(endNorth.IsWet || endSouth.IsWet,
            $"Flow should spill around log ends: northDepth={endNorth.WaterDepthMeters:F3}, southDepth={endSouth.WaterDepthMeters:F3}");

        // Now compare against a leaky log (underGapFrac = 0.35) in the exact same position.
        var simLeaky = new SparseShallowWaterSim(
            TestValleyTerrain.SampleElevationMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            EnableSleep = false
        };
        simLeaky.SetInflows(TestValleyTerrain.DefaultInflow(0.55));
        StepSeconds(simLeaky, 16.0);
        simLeaky.AddLog(logX, logZ - 1.05, logX, logZ + 1.05, radiusMeters: 0.34, underGapFrac: 0.35);
        StepSeconds(simLeaky, 12.0);

        double leakyUpDepth = simLeaky.SampleAt(logX - 0.75, logZ).WaterDepthMeters;
        DynamicWaterSample tightSampleBehind = simTight.SampleAt(logX + 0.35, logZ);
        DynamicWaterSample leakySampleBehind = simLeaky.SampleAt(logX + 0.35, logZ);
        double tightThroughFlux = tightSampleBehind.WaterDepthMeters * tightSampleBehind.VelXMps;
        double leakyThroughFlux = leakySampleBehind.WaterDepthMeters * leakySampleBehind.VelXMps;
        Assert.True(leakyUpDepth < backedUpDepth - 0.02,
            $"Leaky log should back up less water than tight log: tight={backedUpDepth:F3}, leaky={leakyUpDepth:F3}");
        Assert.True(leakyThroughFlux > tightThroughFlux + 0.02,
            $"Leaky log should pass more downstream discharge through the log gap: tightQx={tightThroughFlux:F4}, leakyQx={leakyThroughFlux:F4}");
    }

    [Fact]
    public void DugTrench_DivertsMainCreekIntoDrySideHollow()
    {
        var sim = new SparseShallowWaterSim(
            TestValleyTerrain.SampleElevationMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            EnableSleep = false
        };
        sim.SetInflows(TestValleyTerrain.DefaultInflow(0.60));
        StepSeconds(sim, 16.0);

        // Confirm side hollow at (35, 14.5) starts completely dry.
        Assert.False(sim.SampleAt(35.0, 14.5).IsWet, "Side hollow should start dry before trenching.");

        // Dig a trench cutting through the gravel bar between the main creek around x=28..30 and the side hollow at (35, 14.5).
        double zStart = TestValleyTerrain.ChannelCenterZ(29.0);
        double xEnd = 34.5;
        double zEnd = 15.0;
        const int cuts = 16;
        for (int i = 0; i <= cuts; i++)
        {
            double f = i / (double)cuts;
            double x = 29.0 + (xEnd - 29.0) * f;
            double z = zStart + (zEnd - zStart) * f;
            sim.ModifyBed(x, z, radiusMeters: 1.25, deltaMeters: -0.75);
        }

        StepSeconds(sim, 18.0);

        DynamicWaterSample hollowSample = sim.SampleAt(35.0, 14.5);
        Assert.True(hollowSample.IsWet && hollowSample.WaterDepthMeters > 0.05,
            $"Dug trench should divert creek water into side hollow (35, 14.5); got depth={hollowSample.WaterDepthMeters:F4} m");
    }

    [Fact]
    public void SparseBlocks_AllocateOnWetFrontAndSleepWakeAtEquilibrium()
    {
        static double BoundedBowl(double x, double z)
        {
            double dx = (x - 16.0) / 10.0;
            double dz = (z - 16.0) / 10.0;
            return 1.0 + 1.8 * (dx * dx + dz * dz);
        }

        var sim = new SparseShallowWaterSim(
            BoundedBowl,
            cellSizeMeters: 0.25,
            blockCells: 64,
            minDomainXMeters: 0.0,
            maxDomainXMeters: 32.0,
            minDomainZMeters: 0.0,
            maxDomainZMeters: 32.0)
        {
            OpenOutflowMaxX = false,
            EnableSleep = true
        };

        // Start water centered at the 4-block corner (16, 16) inside block (0, 0) near (15.5, 15.5).
        sim.AddWaterVolume(centerXMeters: 15.2, centerZMeters: 15.2, radiusMeters: 2.0, depthMeters: 0.35);
        int initialBlocks = sim.LastStats.AllocatedBlocks;

        StepSeconds(sim, 1.5);
        Assert.True(sim.LastStats.AllocatedBlocks > initialBlocks || sim.LastStats.AllocatedBlocks == 4,
            $"Wet front should allocate adjacent blocks automatically (init={initialBlocks}, now={sim.LastStats.AllocatedBlocks}).");

        // Let the closed pond settle to equilibrium across all 4 blocks so all blocks go to sleep.
        StepSeconds(sim, 150.0);
        Assert.True(sim.LastStats.AwakeBlocks == 0,
            $"Expected settled multi-block pond to sleep completely (AwakeBlocks=0), got {sim.LastStats.AwakeBlocks}, maxSpeed={sim.LastStats.MaxSpeedMps:E3}, wetCells={sim.LastStats.WetCellCount}");

        // Disturbing the bed inside the pond must wake the touched block and propagate wake waves.
        sim.ModifyBed(15.5, 15.5, radiusMeters: 1.2, deltaMeters: -0.25);
        sim.Step(0.05);
        Assert.True(sim.LastStats.AwakeBlocks > 0, "Bed modification must wake sleeping blocks.");
    }

    [Fact]
    public void Performance_ActiveTestValley_UnderFiveMsPerTick()
    {
        var sim = new SparseShallowWaterSim(
            TestValleyTerrain.SampleElevationMeters,
            cellSizeMeters: 0.25,
            blockCells: 64)
        {
            OpenOutflowMaxX = true,
            EnableSleep = false
        };
        sim.SetInflows(TestValleyTerrain.DefaultInflow(0.55));
        sim.AddBoulder(20.0, TestValleyTerrain.ChannelCenterZ(20.0), radiusMeters: 0.90, heightMeters: 0.24);

        // Warm up steady flowing creek across all active valley blocks.
        StepSeconds(sim, 15.0);

        const int measuredTicks = 40;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < measuredTicks; i++)
            sim.Step(1.0 / 60.0);
        sw.Stop();

        double avgMsPerTick = sw.Elapsed.TotalMilliseconds / measuredTicks;
        Assert.True(avgMsPerTick < 5.0,
            $"Expected < 5.0 ms/tick at 60 Hz step in active valley, got {avgMsPerTick:F2} ms/tick (blocks={sim.LastStats.AllocatedBlocks}, wetCells={sim.LastStats.WetCellCount})");
    }
}
