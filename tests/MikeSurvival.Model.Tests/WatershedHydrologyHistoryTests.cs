using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled system-invariant integration tests for the Tier-1 Unified Multi-Rate Watershed History Engine
/// (<see cref="WatershedHydrologyHistory"/>, <see cref="MacroCellHydrologyState"/>,
/// <see cref="BasinStageStorageState"/>, <see cref="OutflowHydrographRing"/>).
/// Verifies discovery-order &amp; semigroup invariance, ridge-divide disjointness, lazy async-frontier
/// ring pooling, machine-precision mass conservation, storm/vegetation/Darcy coupling, snowmelt flood
/// routing &amp; player log dams, backward time-jump reversibility, and strict MikeSurvival.Units compliance.
/// </summary>
public class WatershedHydrologyHistoryTests
{
    private const double SecondsPerHour = 3600.0;
    private const double SecondsPerDay = 86400.0;

    // ------------------------------------------------------------------------
    // INVARIANT 1A: Bit-Exact Discovery-Order, Semigroup & Lazy Ring Pooling
    // ------------------------------------------------------------------------
    [Theory]
    [InlineData(336, 365, true)]
    [InlineData(720, 730, false)]
    public void DiscoveryOrderAndSemigroupInvariance_IsBitExactAcrossPathsAndRingCapacities(
        int hourlyRingCap,
        int dailyRingCap,
        bool expectReplayFallbackOnPathA)
    {
        var engA = BuildFiveCellMountainWatershed(
            worldSeed: 42, day0Doy: 121f, requireFullPriorWaterYear: false,
            hourlyRingCap: hourlyRingCap, dailyRingCap: dailyRingCap);
        var engB = BuildFiveCellMountainWatershed(
            worldSeed: 42, day0Doy: 121f, requireFullPriorWaterYear: false,
            hourlyRingCap: hourlyRingCap, dailyRingCap: dailyRingCap);
        var engC = BuildFiveCellMountainWatershed(
            worldSeed: 42, day0Doy: 121f, requireFullPriorWaterYear: false,
            hourlyRingCap: hourlyRingCap, dailyRingCap: dailyRingCap);

        // Path A: Discover upstream headwaters Day 0 -> advance Day 10 (downstream asleep) -> discover outlet Day 14.
        engA.AdvanceUpstreamWatershedTo(engA.GetCell(0, 0), 0, WorldTimeSeconds.Zero);
        engA.AdvanceUpstreamWatershedTo(engA.GetCell(0, 1), 0, WorldTimeSeconds.Zero);
        Assert.Equal(2, engA.ActiveAsyncRingCount); // Both headwater exits lazily allocated because ValleyPond lags.

        engA.AdvanceUpstreamWatershedTo(engA.GetCell(0, 0), 0, WorldTimeSeconds.FromDays(10.0));
        engA.AdvanceUpstreamWatershedTo(engA.GetCell(0, 1), 0, WorldTimeSeconds.FromDays(10.0));
        Assert.Equal(2, engA.ActiveAsyncRingCount);

        engA.AdvanceUpstreamWatershedTo(engA.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(14.0));
        Assert.Equal(0, engA.ActiveAsyncRingCount); // All downstream receivers rejoined lockstep -> 0 active rings!
        Assert.True(engA.PooledRingCount >= 2);
        if (expectReplayFallbackOnPathA)
            Assert.True(engA.RingEvictionReplayCount >= 2, "336h ring must trigger deterministic epoch-guard replay when 24-day lag exceeds ring window.");
        else
            Assert.Equal(0, engA.RingEvictionReplayCount);

        // Path B: Discover downstream outlet directly at Day 14 in pure lockstep (0 B ring overhead!).
        engB.AdvanceUpstreamWatershedTo(engB.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(14.0));
        Assert.Equal(0, engB.ActiveAsyncRingCount);
        Assert.Equal(0, engB.PooledRingCount);
        Assert.Equal(0, engB.RingEvictionReplayCount);

        // Path C: All Day 0 -> all Day 7 -> hike upstream Day 10 (lazy rings allocate) -> return Day 14 (rings release).
        engC.AdvanceUpstreamWatershedTo(engC.GetCell(3, 0), 0, WorldTimeSeconds.Zero);
        engC.AdvanceUpstreamWatershedTo(engC.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(7.0));
        Assert.Equal(0, engC.ActiveAsyncRingCount);

        engC.AdvanceUpstreamWatershedTo(engC.GetCell(0, 0), 0, WorldTimeSeconds.FromDays(10.0));
        engC.AdvanceUpstreamWatershedTo(engC.GetCell(0, 1), 0, WorldTimeSeconds.FromDays(10.0));
        Assert.Equal(2, engC.ActiveAsyncRingCount);

        engC.AdvanceUpstreamWatershedTo(engC.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(14.0));
        Assert.Equal(0, engC.ActiveAsyncRingCount);
        Assert.Equal(0, engC.RingEvictionReplayCount);

        // Assert bit-exact identity across all 1,280 sub-cells, ponds, ice, and reaches.
        double maxDiffAB = ComputeMaxAbsoluteStateDiff(engA, engB);
        double maxDiffAC = ComputeMaxAbsoluteStateDiff(engA, engC);
        double maxDiffBC = ComputeMaxAbsoluteStateDiff(engB, engC);

        Assert.Equal(0.0, maxDiffAB);
        Assert.Equal(0.0, maxDiffAC);
        Assert.Equal(0.0, maxDiffBC);

        // Sanity check that realistic spring watershed flow actually emerged.
        Assert.True(engB.GetCell(3, 0).GetPartitionPrimaryExitDischarge(0) > DischargeM3PerSec.Zero);
        Assert.True(engB.GetCell(1, 0).Ponds[0].StageMeters > engB.GetCell(1, 0).Ponds[0].BedElevMeters);
    }

    // ------------------------------------------------------------------------
    // INVARIANT 1B: Ridge-Divide Disjointness Inside One 1,024 m Macro-Cell (#164)
    // ------------------------------------------------------------------------
    [Fact]
    public void RidgeStraddlingMacroCell_PartitionsDisjointWatershedsWithZeroCrossDivideCoupling()
    {
        var engWestFirst = BuildRidgeStraddlingWatershed(worldSeed: 77);
        var engEastFirst = BuildRidgeStraddlingWatershed(worldSeed: 77);

        // World sub-cell coordinates inside MacroCell(0,0) span [-8..+7] x [-8..+7]:
        // lx 0..7 (worldSubX -8..-1) -> Partition 0 (West watershed -> WestValley(-1,0))
        // lx 8..15 (worldSubX 0..+7) -> Partition 1 (East watershed -> EastValley(+1,0))
        int westValleySubX = WatershedHistoryConstants.MacroToSub0(-1) + 4;
        int eastValleySubX = WatershedHistoryConstants.MacroToSub0(1) + 12;

        // Advance ONLY the West watershed to Day 10.
        engWestFirst.AdvanceUpstreamWatershedTo(westValleySubX, 0, WorldTimeSeconds.FromDays(10.0));

        MacroCellHydrologyState ridgeCell = engWestFirst.GetCell(0, 0);
        for (int lz = 0; lz < MacroCellHydrologyState.SubAxis; lz++)
        {
            for (int lx = 0; lx < 8; lx++)
            {
                Assert.True(ridgeCell.IsSubCellInitializedAt(lx, lz));
                Assert.Equal(WorldTimeSeconds.FromDays(10.0), ridgeCell.GetSubCellLastUpdatedTime(lx, lz));
            }
            for (int lx = 8; lx < 16; lx++)
            {
                // Opposite side of the ridge divide inside the SAME 1,024 m macro-cell is 100% untouched!
                Assert.False(ridgeCell.IsSubCellInitializedAt(lx, lz));
                Assert.Equal(WorldTimeSeconds.Zero, ridgeCell.GetSubCellLastUpdatedTime(lx, lz));
                Assert.Equal(Meter.Zero, ridgeCell.SampleSnowSweMeters(lx, lz));
            }
        }
        Assert.False(engWestFirst.GetCell(1, 0).IsPartitionInitialized(0));

        // Now advance East to Day 14, then bring West up from Day 10 -> Day 14.
        engWestFirst.AdvanceUpstreamWatershedTo(eastValleySubX, 0, WorldTimeSeconds.FromDays(14.0));
        engWestFirst.AdvanceUpstreamWatershedTo(westValleySubX, 0, WorldTimeSeconds.FromDays(14.0));

        // On the comparison engine, discover East first at Day 5 -> Day 14, then West directly at Day 14.
        engEastFirst.AdvanceUpstreamWatershedTo(eastValleySubX, 0, WorldTimeSeconds.FromDays(5.0));
        engEastFirst.AdvanceUpstreamWatershedTo(eastValleySubX, 0, WorldTimeSeconds.FromDays(14.0));
        engEastFirst.AdvanceUpstreamWatershedTo(westValleySubX, 0, WorldTimeSeconds.FromDays(14.0));

        Assert.Equal(0.0, ComputeMaxAbsoluteStateDiff(engWestFirst, engEastFirst));
        Assert.Equal(0, engWestFirst.ActiveAsyncRingCount);
        Assert.Equal(0, engEastFirst.ActiveAsyncRingCount);
    }

    // ------------------------------------------------------------------------
    // INVARIANT 2: Exact Water Mass Conservation (Oct-1 WY + Prior WY + Lateral Darcy)
    // ------------------------------------------------------------------------
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullWaterYearAndSubsurfaceTransfer_ConservesWaterMassBelowOnePartPerMillion(bool requireFullPriorWaterYear)
    {
        var eng = BuildFiveCellMountainWatershed(
            worldSeed: 42, day0Doy: 121f,
            requireFullPriorWaterYear: requireFullPriorWaterYear,
            hourlyRingCap: 720, dailyRingCap: 730,
            enableSubsurfaceBorderTransfer: true);

        eng.AdvanceUpstreamWatershedTo(eng.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(14.0));
        WatershedMassBalanceReport report = eng.ComputeDomainMassBalance();

        Assert.True(report.TotalPrecip > VolumeM3.CubicMeters(100000.0), "Expected realistic Rocky Mountain water-year precipitation.");
        Assert.True(report.TotalCanopyEvapSublim > VolumeM3.Zero);
        Assert.True(report.TotalBareSoilEvap > VolumeM3.Zero);
        Assert.True(report.TotalTranspiration > VolumeM3.Zero);
        Assert.True(report.TotalPondEvap > VolumeM3.Zero);
        Assert.True(report.TotalDomainOutflow > VolumeM3.Zero);
        Assert.True(
            report.RelativeError < Fraction.Of(1e-6),
            $"Water mass balance relative error {report.RelativeError} exceeded 1e-6 (abs residual {report.AbsResidual}).");
    }

    // ------------------------------------------------------------------------
    // INVARIANT 3: Dry vs Saturated Soil Storm, Darcy Baseflow & Ecohydrology Hooks
    // ------------------------------------------------------------------------
    [Fact]
    public void DryVsSaturatedSoilStormAndVegetationCouplingHook_ProducePhysicalRunoffBaseflowAndEtContrast()
    {
        RunControlledStorm(
            initialSoilSat: Fraction.Of(0.15),
            vegProvider: (_, _, _, _) => SubCellVegetationCoupling.FromLai(LeafAreaIndex.Zero, LeafAreaIndex.Of(0.8)),
            out Fraction drySatBefore, out Fraction drySatAfter,
            out DischargeM3PerSec dryPeakQ, out DischargeM3PerSec dryPost24hQ,
            out _, out _, out _);

        RunControlledStorm(
            initialSoilSat: Fraction.Of(0.92),
            vegProvider: (_, _, _, _) => SubCellVegetationCoupling.FromLai(LeafAreaIndex.Zero, LeafAreaIndex.Of(0.8)),
            out _, out _,
            out DischargeM3PerSec wetPeakQ, out DischargeM3PerSec wetPost24hQ,
            out _, out _, out _);

        // Vegetation hook contrast (#140): Dense Spruce vs Cleared Bare Patch vs Crusted (DaysSinceRain=8) Bare Patch.
        RunControlledStorm(
            initialSoilSat: Fraction.Of(0.65),
            vegProvider: (_, _, _, _) => SubCellVegetationCoupling.FromLai(
                LeafAreaIndex.Of(4.5), LeafAreaIndex.Of(0.5), daysSinceRain: Fraction.Zero),
            out _, out _, out _, out _,
            out VolumeM3 forestBareE, out VolumeM3 forestTransp, out VolumeM3 forestCanE);

        RunControlledStorm(
            initialSoilSat: Fraction.Of(0.65),
            vegProvider: (_, _, _, _) => SubCellVegetationCoupling.FromLai(
                LeafAreaIndex.Zero, LeafAreaIndex.Zero, daysSinceRain: Fraction.Zero),
            out _, out _, out _, out _,
            out VolumeM3 clearBareE, out VolumeM3 clearTransp, out VolumeM3 clearCanE);

        RunControlledStorm(
            initialSoilSat: Fraction.Of(0.65),
            vegProvider: (_, _, _, _) => SubCellVegetationCoupling.FromLai(
                LeafAreaIndex.Zero, LeafAreaIndex.Zero, daysSinceRain: Fraction.Of(8.0)),
            out _, out _, out _, out _,
            out VolumeM3 crustedBareE, out _, out _);

        // Dry soil absorbs storm water into persisted SoilSaturationFrac.
        Assert.True(drySatAfter > drySatBefore + Fraction.Of(0.05),
            $"Dry soil should absorb rain (sat {drySatBefore} -> {drySatAfter}).");

        // Wet soil produces dramatic Dunne + Hortonian flood peak and elevated +24h Darcy baseflow.
        double peakRatio = wetPeakQ.CubicMetersPerSec().ToDisplayDouble()
                         / Math.Max(1e-6, dryPeakQ.CubicMetersPerSec().ToDisplayDouble());
        double baseflowRatio = wetPost24hQ.CubicMetersPerSec().ToDisplayDouble()
                             / Math.Max(1e-6, dryPost24hQ.CubicMetersPerSec().ToDisplayDouble());
        Assert.True(peakRatio > 5.0, $"Expected wet/dry peak runoff ratio > 5x, got {peakRatio:F2}x.");
        Assert.True(baseflowRatio > 3.0, $"Expected wet/dry +24h Darcy baseflow ratio > 3x, got {baseflowRatio:F2}x.");

        // Separated 3-component ET & Ritchie Stage-2 bare-soil attenuation.
        Assert.True(forestTransp > VolumeM3.CubicMeters(500.0));
        Assert.Equal(VolumeM3.Zero, clearTransp);
        Assert.True(forestCanE > VolumeM3.CubicMeters(500.0));
        Assert.Equal(VolumeM3.Zero, clearCanE);
        Assert.True(clearBareE > forestBareE * Fraction.Of(4.0));
        Assert.True(crustedBareE < clearBareE * Fraction.Of(0.5),
            $"Ritchie Stage-2 drying (DaysSinceRain=8) should reduce bare-soil evaporation ({crustedBareE} vs {clearBareE}).");
    }

    // ------------------------------------------------------------------------
    // INVARIANT 4: Snowmelt Flood Wave, Zero Negative MC Ringing, Pond Spill & Player Log Dam
    // ------------------------------------------------------------------------
    [Fact]
    public void SpringSnowmeltFlood_RoutesWithoutNegativeRinging_SpillsPondAndImpoundsPlayerLogDam()
    {
        WatershedWeatherSampler meltWeather = CreateHeavySnowWarmMeltSampler(worldSeed: 42, day0Doy: 91f);

        var engNat = BuildFiveCellMountainWatershed(
            worldSeed: 42, day0Doy: 91f, requireFullPriorWaterYear: false,
            hourlyRingCap: 720, dailyRingCap: 730,
            enablePlayerLogDam: false, pondLocalCatchmentOnly: true,
            customWeatherSampler: meltWeather);

        engNat.AdvanceUpstreamWatershedTo(engNat.GetCell(3, 0), 0, WorldTimeSeconds.Zero);
        Meter sweDay0 = engNat.GetCell(0, 0).GetMeanSweMeters();
        BasinStageStorageState alpinePond = engNat.GetCell(1, 0).Ponds[0];
        Meter pondStageDay0 = alpinePond.StageMeters;
        Meter pondSill = alpinePond.EffectiveSillElevMeters;
        Meter pondIceDay0 = alpinePond.IceThicknessMeters;
        DischargeM3PerSec canyonQDay0 = engNat.GetCell(2, 0).GetPartitionPrimaryExitDischarge(0);

        DischargeM3PerSec peakCanyonQ = canyonQDay0;
        DischargeM3PerSec peakPondSpillQ = DischargeM3PerSec.Zero;

        for (int h = 1; h <= 168; h++)
        {
            engNat.AdvanceUpstreamWatershedTo(engNat.GetCell(3, 0), 0, WorldTimeSeconds.FromHours(h));
            DischargeM3PerSec qCan = engNat.GetCell(2, 0).GetPartitionPrimaryExitDischarge(0);
            if (qCan > peakCanyonQ) peakCanyonQ = qCan;
            if (alpinePond.LastSpillQ > peakPondSpillQ) peakPondSpillQ = alpinePond.LastSpillQ;
        }

        Meter sweDay7 = engNat.GetCell(0, 0).GetMeanSweMeters();
        Meter pondStageDay7 = alpinePond.StageMeters;
        Meter pondIceDay7 = alpinePond.IceThicknessMeters;
        Fraction minWeight = engNat.GetCell(2, 0).GetPartitionMinMuskingumWeight(0);
        DischargeM3PerSec minQ = engNat.GetCell(2, 0).GetPartitionMinObservedDischarge(0);

        // Verify Todini (2007) Muskingum-Cunge stays strictly >= 0 and conserves volume on sharp pulse drop (3.0 -> 0.05 m^3/s).
        DischargeM3PerSec pulseQInst = DischargeM3PerSec.M3PerSec(3.0);
        VolumeM3 pulseStorageInit = VolumeM3.CubicMeters(1500.0);
        VolumeM3 pulseStorage = pulseStorageInit;
        VolumeM3 totalIn = VolumeM3.Zero;
        VolumeM3 totalOut = VolumeM3.Zero;
        for (int k = 0; k < 4; k++)
        {
            DischargeM3PerSec qIn = DischargeM3PerSec.M3PerSec(0.05);
            WatershedHydrologyPhysics.StepMuskingumCungeExact(
                Meter.Create(1120.0), ChannelSlope.Ratio(0.14),
                WatershedHistoryConstants.SecondsPerHour, isDailyQuasiSteady: false,
                qIn, DischargeM3PerSec.Zero,
                ref pulseQInst, ref pulseStorage,
                out DischargeM3PerSec qMean, out _, out Fraction stepMinW);
            Assert.True(stepMinW >= Fraction.Of(-1e-12));
            Assert.True(qMean >= DischargeM3PerSec.Zero);
            Assert.True(pulseQInst >= DischargeM3PerSec.Zero);
            totalIn += qIn * WatershedHistoryConstants.SecondsPerHour;
            totalOut += qMean * WatershedHistoryConstants.SecondsPerHour;
        }
        double pulseMassErr = Math.Abs((pulseStorage.CubicMeters().ToDisplayDouble() - pulseStorageInit.CubicMeters().ToDisplayDouble())
            - (totalIn.CubicMeters().ToDisplayDouble() - totalOut.CubicMeters().ToDisplayDouble()));
        Assert.True(pulseMassErr < 1e-9, $"Todini MC sharp-drop pulse storage residual {pulseMassErr:E3} m^3.");

        // Player +1.40 m log dam in lower meadow: rough-gap (0.08 m^2) vs mud-packed (0.002 m^2).
        var engDamRough = BuildFiveCellMountainWatershed(
            worldSeed: 42, day0Doy: 91f, requireFullPriorWaterYear: false,
            hourlyRingCap: 720, dailyRingCap: 730,
            enablePlayerLogDam: true, playerDamGapAreaM2: AreaM2.SquareMeters(0.08),
            pondLocalCatchmentOnly: true, customWeatherSampler: meltWeather);
        engDamRough.AdvanceUpstreamWatershedTo(engDamRough.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(7.0));
        VolumeM3 damRoughVol7 = engDamRough.GetCell(3, 0).Ponds[0].Volume;

        var engDamPacked = BuildFiveCellMountainWatershed(
            worldSeed: 42, day0Doy: 91f, requireFullPriorWaterYear: false,
            hourlyRingCap: 720, dailyRingCap: 730,
            enablePlayerLogDam: true, playerDamGapAreaM2: AreaM2.SquareMeters(0.002),
            pondLocalCatchmentOnly: true, customWeatherSampler: meltWeather);
        engDamPacked.AdvanceUpstreamWatershedTo(engDamPacked.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(7.0));
        BasinStageStorageState packedDam = engDamPacked.GetCell(3, 0).Ponds[0];
        WatershedMassBalanceReport damBalance = engDamPacked.ComputeDomainMassBalance();

        Assert.True(sweDay0 > Meter.Create(0.40), $"Expected winter alpine SWE > 0.40 m, got {sweDay0}.");
        Assert.True(sweDay7 < sweDay0 - Meter.Create(0.10), $"Expected > 0.10 m SWE melt by Day 7 ({sweDay0} -> {sweDay7}).");
        Assert.True(peakCanyonQ > canyonQDay0 * Fraction.Of(2.5), $"Expected melt flood wave > 2.5x Day-0 flow ({canyonQDay0} -> {peakCanyonQ}).");
        Assert.True(minWeight >= Fraction.Of(-1e-12), $"Negative Muskingum-Cunge weight observed: {minWeight}.");
        Assert.True(minQ >= DischargeM3PerSec.Zero);
        Assert.True(pondStageDay0 < pondSill, $"Pond should start below sill ({pondStageDay0} vs {pondSill}).");
        Assert.True(pondStageDay7 > pondSill, $"Pond should fill and spill off-screen by Day 7 ({pondStageDay7} vs {pondSill}).");
        Assert.True(peakPondSpillQ > DischargeM3PerSec.M3PerSec(0.05));
        Assert.True(pondIceDay0 > Meter.Create(0.15), $"Expected winter pond ice > 0.15 m, got {pondIceDay0}.");
        Assert.True(pondIceDay7 < pondIceDay0, $"Expected spring pond ice decay ({pondIceDay0} -> {pondIceDay7}).");
        Assert.True(packedDam.StageMeters > packedDam.EffectiveSillElevMeters, "Mud-packed +1.40 m player log dam should impound and overtop crest.");
        Assert.True(packedDam.Volume > damRoughVol7, $"Mud-packed dam ({packedDam.Volume}) should impound more volume than rough-gap dam ({damRoughVol7}).");
        Assert.True(damBalance.RelativeError < Fraction.Of(1e-6), $"Dam domain mass error {damBalance.RelativeError} exceeded 1e-6.");
    }

    // ------------------------------------------------------------------------
    // INVARIANT 5: Bit-Exact Backward Day-Jump Reversibility (Preserving Player Dam)
    // ------------------------------------------------------------------------
    [Fact]
    public void BackwardDayJump_RewindsBitExactlyAndPreservesPersistedPlayerLogDam()
    {
        var eng = BuildFiveCellMountainWatershed(
            worldSeed: 42, day0Doy: 121f, requireFullPriorWaterYear: false,
            hourlyRingCap: 336, dailyRingCap: 365,
            enablePlayerLogDam: true, playerDamGapAreaM2: AreaM2.SquareMeters(0.002));

        eng.AdvanceUpstreamWatershedTo(eng.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(7.0));
        double[] snapDay7 = CaptureFullStateVector(eng);

        // Advance forward to Day 14, then jump backward to Day 7.
        eng.AdvanceUpstreamWatershedTo(eng.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(14.0));
        eng.AdvanceUpstreamWatershedTo(eng.GetCell(3, 0), 0, WorldTimeSeconds.FromDays(7.0));
        double[] snapRewoundDay7 = CaptureFullStateVector(eng);

        Assert.Equal(snapDay7.Length, snapRewoundDay7.Length);
        double maxDiff = 0.0;
        for (int i = 0; i < snapDay7.Length; i++)
            maxDiff = Math.Max(maxDiff, Math.Abs(snapDay7[i] - snapRewoundDay7[i]));

        Assert.Equal(0.0, maxDiff);
        Assert.Equal(Meter.Create(1.40), eng.GetCell(3, 0).Ponds[0].PlayerSillDeltaMeters);
        Assert.Equal(AreaM2.SquareMeters(0.002), eng.GetCell(3, 0).Ponds[0].DamGapAreaM2);
    }

    // ------------------------------------------------------------------------
    // INVARIANT 5B: Direct Pond Spill + Subsurface Exit, Pure Hillslope Darcy Exit & Flat Bench Kahn Order
    // ------------------------------------------------------------------------
    [Fact]
    public void DirectPondExitWithSubsurfaceBorder_PureDarcyHillslope_AndFlatBenchOrder_ConserveMassAndPreserveSpill()
    {
        // Pure deterministic wet rainstorm forcing (12 mm/h for 24 h) so both pond spill & Darcy seepage fire.
        SpeedMps steadyRain = SpeedMps.Mps(Fraction.Of(12.0 * 0.001 / 3600.0));
        WatershedWeatherSampler wetSampler = (_, _, _, _, _, _, _) => new WatershedWeatherForcing(
            airTempC: TempC.C(10.0),
            relativeHumidityFrac: Fraction.Of(0.85),
            solarIrradianceWPerM2: IrradianceWPerM2.WPerM2(150.0),
            rainRateMps: steadyRain,
            snowSweRateMps: SpeedMps.Zero,
            windSpeedMps: SpeedMps.Mps(Fraction.Of(3.0)),
            cloudCoverFrac: Fraction.Of(0.85));

        var eng = new WatershedHydrologyHistory(
            wetSampler, day0DayOfYear: Fraction.Of(180.0),
            requireFullPriorWaterYear: false, subDailyStartDay: 0, subDailyStepHours: 1);

        // Cell (0,0): Pure hillslope partition exporting ONLY lateral Darcy subsurface flow (no reaches, no ponds),
        // with a flat equal-elevation bench where sub-cell idx=20 drains to idx=4 (ds < s) testing Kahn's sort!
        var hillCell = new MacroCellHydrologyState(0, 0, "PureDarcyHillslope")
        {
            InitialSoilSaturationFrac = Fraction.Of(0.85),
            InitialGroundwaterMeters = Meter.Zero,
        };
        for (int i = 0; i < MacroCellHydrologyState.SubCount; i++)
        {
            hillCell.BedElevMeters[i] = Meter.Create(3200.0); // Equal-elevation flat bench
            hillCell.SoilThicknessMeters[i] = Meter.Create(1.0);
            hillCell.FractureWeaknessFrac[i] = Fraction.Zero;
            hillCell.SubToPartitionId[i] = 0;
            hillCell.SubToReachId[i] = -1;
            hillCell.SubToPondIndex[i] = -1;
            hillCell.D8Slope[i] = ChannelSlope.Ratio(0.08);
            hillCell.D8DownstreamLocalIdx[i] = -1;
        }
        // Flat reverse-index D8 edge (s=20 -> ds=4) into subsurface border exit at s=4.
        hillCell.D8DownstreamLocalIdx[20] = 4;
        hillCell.IsSubsurfaceBorderExit[4] = true;
        // Every non-exit cell drains laterally to a reach on Cell (0,0)? Wait: to keep total closure on Cell(0,0)
        // for all 256 sub-cells, route remaining cells to a local pond on Cell (0,0) OR put a direct-exit pond on Cell (1,0)!
        // Better: make Cell(0,0) have a direct-exit pond (SpillTargetReachId = -1, ExitSubCellLocalIdx = 4) AND
        // IsSubsurfaceBorderExit[4] = true — testing BOTH Bug 1A (shared pond+subsurface slot, zero overwrite!)
        // AND Kahn's flat reverse-index D8 (20 -> 4)!
        hillCell.Ponds = new[]
        {
            new BasinStageStorageState(
                partitionId: 0,
                bedElevMeters: Meter.Create(3198.0),
                baseSillElevMeters: Meter.Create(3200.0),
                sillWidthMeters: Meter.Create(5.0),
                baseAreaM2: AreaM2.SquareMeters(10000.0),
                rimAreaM2: AreaM2.SquareMeters(12000.0),
                elevationAslMeters: Meter.Create(3200.0),
                spillTargetReachId: -1,
                exitSubCellLocalIdx: 4,
                initialVolume: VolumeM3.CubicMeters(22000.0)) // Right at sill -> spills immediately!
        };
        for (int i = 0; i < MacroCellHydrologyState.SubCount; i++)
            hillCell.SubToPondIndex[i] = 0;

        // Cell (1,0): Receives BOTH pond spill SurfaceQ AND lateral Darcy SubsurfaceDarcyQ from Cell(0,0) exit slot 4,
        // plus has a pure subsurface-only border exit partition (Partition 1, no reaches, no ponds -> testing Bug 1B!).
        var recvCell = new MacroCellHydrologyState(1, 0, "ReceiverAndPureSubsurface")
        {
            InitialSoilSaturationFrac = Fraction.Of(0.80),
            InitialGroundwaterMeters = Meter.Zero,
        };
        for (int i = 0; i < MacroCellHydrologyState.SubCount; i++)
        {
            int lx = i % 16;
            bool pureSubPart = lx >= 8;
            recvCell.BedElevMeters[i] = Meter.Create(3150.0);
            recvCell.SoilThicknessMeters[i] = Meter.Create(1.0);
            recvCell.FractureWeaknessFrac[i] = Fraction.Zero;
            recvCell.SubToPartitionId[i] = pureSubPart ? 1 : 0;
            recvCell.SubToReachId[i] = pureSubPart ? -1 : 0;
            recvCell.SubToPondIndex[i] = -1;
            recvCell.D8Slope[i] = ChannelSlope.Ratio(0.08);
            recvCell.D8DownstreamLocalIdx[i] = -1;
            if (pureSubPart)
                recvCell.IsSubsurfaceBorderExit[i] = true;
        }
        recvCell.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(600.0), ChannelSlope.Ratio(0.05),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 7)
        };

        eng.RegisterCell(hillCell);
        eng.RegisterCell(recvCell);
        eng.ConnectPartitions(new SubBasinPartitionLink(
            hillCell, 0, 4,
            recvCell, 0, targetReachId: 0, targetPondIndex: -1, targetReceiveSubLocalIdx: 0));

        hillCell.ResetPartitionVolatileToWaterYearAnchor(0, WorldTimeSeconds.Zero, eng.RingPool);
        recvCell.ResetPartitionVolatileToWaterYearAnchor(0, WorldTimeSeconds.Zero, eng.RingPool);
        recvCell.ResetPartitionVolatileToWaterYearAnchor(1, WorldTimeSeconds.Zero, eng.RingPool);

        // Step asynchronously first (hillCell ahead -> writes async ring), then catch recvCell up.
        eng.AdvanceUpstreamWatershedTo(hillCell, 0, WorldTimeSeconds.FromHours(12.0));
        Assert.Equal(1, eng.ActiveAsyncRingCount);
        Assert.True(hillCell.Ponds[0].LastSpillQ > DischargeM3PerSec.Zero, "Pond must spill across sill.");

        eng.AdvanceUpstreamWatershedTo(recvCell, 0, WorldTimeSeconds.FromHours(24.0));
        eng.AdvanceUpstreamWatershedTo(recvCell, 1, WorldTimeSeconds.FromHours(24.0));

        // Verify pond spill was NOT overwritten by subsurface Darcy exit on slot 4.
        Assert.True(recvCell.GetPartitionPrimaryExitDischarge(0) > hillCell.Ponds[0].LastSpillQ * Fraction.Of(0.5),
            $"Downstream receiver Q ({recvCell.GetPartitionPrimaryExitDischarge(0)}) must receive pond spill ({hillCell.Ponds[0].LastSpillQ}) without overwrite.");

        // Verify pure subsurface-only Partition 1 exported non-zero subsurface outflow (no silent drop).
        Assert.True(recvCell.GetPartitionLedger(1).TotalExitOutflow > VolumeM3.Zero,
            "Pure subsurface hillslope partition must record lateral Darcy exit outflow.");

        // Verify unified field-capacity water-table consistency: saturated soil (S > 0.502) has water table < hReg.
        Assert.True(hillCell.SampleWaterTableDepthMeters(4, 0) < hillCell.SoilThicknessMeters[4]);

        // Verify full domain mass conservation across pond spill + Darcy subsurface transfer + pure subsurface partition.
        WatershedMassBalanceReport fullReport = eng.ComputeDomainMassBalance();
        Assert.True(hillCell.GetPartitionLedger(0).TotalExitOutflow > VolumeM3.Zero);
        Assert.True(recvCell.GetPartitionLedger(0).TotalUpstreamInflow > VolumeM3.Zero);
        double transferDiff = Math.Abs(
            hillCell.GetPartitionLedger(0).TotalExitOutflow.CubicMeters().ToDisplayDouble()
            - recvCell.GetPartitionLedger(0).TotalUpstreamInflow.CubicMeters().ToDisplayDouble());
        Assert.True(transferDiff < 1e-9, $"Pond+subsurface exit transfer mismatch {transferDiff:E3} m^3.");
        Assert.True(fullReport.RelativeError < Fraction.Of(1e-6),
            $"Full domain mass balance error {fullReport.RelativeError} exceeded 1e-6.");
    }

    // ------------------------------------------------------------------------
    // INVARIANT 5C: Pre-SubDaily Non-Midnight Alignment, Immutable DOY Anchor,
    //               Decoupled ElevationAslMeters, Snow-on-Ice & Hoisted Frame Accuracy
    // ------------------------------------------------------------------------
    [Fact]
    public void PreSubDailyNonMidnightQuery_ImmutableWeatherAnchor_DecoupledAsl_AndHoistedSynopticFrame_MatchContract()
    {
        // 1. Immutable Day-0 DOY anchor: advancing RockiesWeatherModel before constructing WatershedHydrologyHistory
        //    must produce the exact same WaterYearStartDay and hoisted weather forcing as a fresh model!
        var freshModel = new RockiesWeatherModel(seed: 42, startDayOfYear: 121f, startHourOfDay: 7f);
        var advancedModel = new RockiesWeatherModel(seed: 42, startDayOfYear: 121f, startHourOfDay: 7f);
        advancedModel.Advance(Second.Create(17.35 * SecondsPerDay));

        var engFresh = new WatershedHydrologyHistory(freshModel);
        var engAdvanced = new WatershedHydrologyHistory(advancedModel);
        Assert.Equal(engFresh.WaterYearStartDay, engAdvanced.WaterYearStartDay);

        // 2. Hoisted WatershedSynopticInstant agrees with direct RockiesWeatherModel.SampleAt to < 1e-6 across
        //    negative pre-Day-0 times, elevations, and steep north/south slopes!
        Fraction startDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(advancedModel);
        WorldTimeSeconds[] probeTimes =
        {
            WorldTimeSeconds.FromDays(-150.0) + WorldSeconds.Seconds(13.5 * 3600.0),
            WorldTimeSeconds.FromDays(-5.0) + WorldSeconds.Seconds(15.0 * 3600.0),
            WorldTimeSeconds.FromDays(6.0) + WorldSeconds.Seconds(9.5 * 3600.0),
        };
        foreach (WorldTimeSeconds t in probeTimes)
        {
            WatershedSynopticInstant inst = WatershedSynopticInstant.BuildFromRockiesModel(advancedModel, startDays, t);
            Meter elev = Meter.Create(3625.0);
            Fraction nx = Fraction.Of(0.20), ny = Fraction.Of(0.90), nz = Fraction.Of(-0.38729833);

            WatershedWeatherForcing hoisted = inst.EvaluateAt(elev, nx, ny, nz);
            RockiesWeatherSample directSample = freshModel.SampleAt(Meter.Zero, Meter.Zero, elev, t, nx, ny, nz);
            WatershedWeatherForcing direct = WatershedWeatherForcing.FromRockiesSample(in directSample);

            Assert.True((hoisted.AirTempC - direct.AirTempC).Abs() < Fraction.Of(1e-6));
            Assert.True((hoisted.RelativeHumidityFrac - direct.RelativeHumidityFrac).Abs() < Fraction.Of(1e-6));
            Assert.True((hoisted.SolarIrradianceWPerM2.WPerM2() - direct.SolarIrradianceWPerM2.WPerM2()).Abs() < Fraction.Of(1e-4));
            Assert.True((hoisted.RainRateMps.Mps() - direct.RainRateMps.Mps()).Abs() < Fraction.Of(1e-9));
            Assert.True((hoisted.SnowSweRateMps.Mps() - direct.SnowSweRateMps.Mps()).Abs() < Fraction.Of(1e-9));
            Assert.True((hoisted.WindSpeedMps.Mps() - direct.WindSpeedMps.Mps()).Abs() < Fraction.Of(1e-6));
        }

        // 3. Pre-SubDailyStartTime non-midnight query (Day -30.5 < Day -14) snaps cleanly to midnight Day -31,
        //    and a repeat query is an exact no-op with 0 ring churn.
        var engPre = BuildFiveCellMountainWatershed(worldSeed: 42, day0Doy: 121f);
        WorldTimeSeconds nonMidnight = WorldTimeSeconds.FromDays(-30.5); // Floor -> Day -31
        engPre.AdvanceUpstreamWatershedTo(engPre.GetCell(0, 0), 0, nonMidnight);
        Assert.Equal(WorldTimeSeconds.FromDays(-31.0), engPre.GetCell(0, 0).GetPartitionLastUpdatedTime(0));
        double[] snapAfterFirst = CaptureFullStateVector(engPre);

        engPre.AdvanceUpstreamWatershedTo(engPre.GetCell(0, 0), 0, nonMidnight);
        double[] snapAfterRepeat = CaptureFullStateVector(engPre);
        Assert.Equal(snapAfterFirst, snapAfterRepeat);

        // 4. Decoupled ElevationAslMeters vs local terrain relief BedElevMeters (10..120 m relief at 3,600 m ASL)
        //    + snow-on-ice conservation on an alpine pond.
        var alpineModel = new RockiesWeatherModel(seed: 42, startDayOfYear: 91f, startHourOfDay: 0f);
        var engAsl = new WatershedHydrologyHistory(alpineModel, requireFullPriorWaterYear: false);
        var reliefCell = new MacroCellHydrologyState(0, 0, "LocalReliefAtHighAsl");
        PopulateGridCell(
            reliefCell, baseElevM: 10.0, slopeX: -0.08, slopeZ: 0.02,
            soilMinM: 0.40, soilMaxM: 0.90, fracWeak: 0.25,
            aspectNx: 0.08, aspectNy: 0.99, aspectNz: 0.02,
            overstoryLai: 1.5, understoryLai: 0.4,
            pondMask: null, reachAssign: (_, _) => 0, pondAssign: (_, _) => -1);
        for (int s = 0; s < MacroCellHydrologyState.SubCount; s++)
            reliefCell.ElevationAslMeters[s] = reliefCell.BedElevMeters[s] + Meter.Create(3550.0);
        reliefCell.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(1050.0), ChannelSlope.Ratio(0.08),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
        };
        engAsl.RegisterCell(reliefCell, openWorldBorderExitsByDefault: true);
        Assert.Equal(0, engAsl.ActiveAsyncRingCount);

        engAsl.AdvanceUpstreamWatershedTo(reliefCell, 0, WorldTimeSeconds.Zero);
        Assert.Equal(1, engAsl.ActiveAsyncRingCount); // openWorldBorderExitsByDefault keeps frontier ring hot!
        Assert.True(reliefCell.GetMeanSweMeters() > Meter.Create(0.25),
            $"High-ASL cell (3,560..3,670 m ASL) with local relief BedElev (10..120 m) must build real alpine winter SWE (got {reliefCell.GetMeanSweMeters()}).");
        Assert.True(engAsl.ComputeDomainMassBalance().RelativeError < Fraction.Of(1e-6));
    }

    // ------------------------------------------------------------------------
    // INVARIANT 6: Strict MikeSurvival.Units Compliance (0 ToDisplayDouble, 0 bare double/float)
    // ------------------------------------------------------------------------
    [Fact]
    public void WatershedHistoryModelFiles_HaveZeroToDisplayDoubleAndZeroBareFloatOrDouble()
    {
        string repoRoot = FindRepoRoot();
        string modelDir = Path.Combine(repoRoot, "src", "MikeSurvival.Model");
        string[] ownedModelFiles =
        {
            "WatershedHistoryTypes.cs",
            "OutflowHydrographRing.cs",
            "BasinStageStorageState.cs",
            "MacroCellHydrologyState.cs",
            "WatershedHydrologyHistory.cs",
        };

        foreach (string fileName in ownedModelFiles)
        {
            string fullPath = Path.Combine(modelDir, fileName);
            Assert.True(File.Exists(fullPath), $"Missing model file {fullPath}.");
            string source = File.ReadAllText(fullPath);
            Assert.DoesNotContain("ToDisplayDouble", source, StringComparison.Ordinal);
        }

        Type[] watershedTypes =
        {
            typeof(WatershedHistoryConstants),
            typeof(SubCellCoord),
            typeof(MacroCellCoord),
            typeof(SubCellVegetationCoupling),
            typeof(SubCellVegetationCouplingProvider),
            typeof(WatershedWeatherForcing),
            typeof(WatershedWeatherSampler),
            typeof(WatershedSynopticInstant),
            typeof(WatershedTickWeatherFrame),
            typeof(WatershedTickWeatherFrameBuilder),
            typeof(WatershedWeatherSamplers),
            typeof(MountainHydraulicsSample),
            typeof(ChannelReachState),
            typeof(SubBasinPartitionLink),
            typeof(WatershedMassLedger),
            typeof(WatershedMassBalanceReport),
            typeof(SubCellHydrologySnapshot),
            typeof(RingFluxSlot),
            typeof(OutflowHydrographRing),
            typeof(OutflowHydrographRingPool),
            typeof(BasinStageStorageState),
            typeof(MacroCellHydrologyState),
            typeof(WatershedHydrologyPhysics),
            typeof(WatershedHydrologyHistory),
        };

        const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var violations = new List<string>();
        foreach (Type type in watershedTypes)
        {
            foreach (FieldInfo f in type.GetFields(AllDeclared))
                if (ContainsFloatOrDouble(f.FieldType))
                    violations.Add($"{type.Name}.{f.Name} ({f.FieldType.Name})");

            foreach (PropertyInfo p in type.GetProperties(AllDeclared))
                if (ContainsFloatOrDouble(p.PropertyType))
                    violations.Add($"{type.Name}.{p.Name} ({p.PropertyType.Name})");

            foreach (MethodInfo m in type.GetMethods(AllDeclared))
            {
                if (m.IsSpecialName) continue;
                if (ContainsFloatOrDouble(m.ReturnType))
                    violations.Add($"{type.Name}.{m.Name} return ({m.ReturnType.Name})");
                foreach (ParameterInfo par in m.GetParameters())
                    if (ContainsFloatOrDouble(par.ParameterType))
                        violations.Add($"{type.Name}.{m.Name}({par.Name}: {par.ParameterType.Name})");
            }

            foreach (ConstructorInfo c in type.GetConstructors(AllDeclared))
            {
                foreach (ParameterInfo par in c.GetParameters())
                    if (ContainsFloatOrDouble(par.ParameterType))
                        violations.Add($"{type.Name}.ctor({par.Name}: {par.ParameterType.Name})");
            }
        }

        Assert.True(violations.Count == 0,
            "Bare float/double members found in watershed history types:\n" + string.Join("\n", violations));
    }

    // ------------------------------------------------------------------------
    // Coupled Test Fixtures & Helpers
    // ------------------------------------------------------------------------
    private static WatershedHydrologyHistory BuildFiveCellMountainWatershed(
        int worldSeed = 42,
        float day0Doy = 121f,
        bool requireFullPriorWaterYear = false,
        int hourlyRingCap = 336,
        int dailyRingCap = 365,
        bool enablePlayerLogDam = false,
        AreaM2? playerDamGapAreaM2 = null,
        bool pondLocalCatchmentOnly = false,
        bool enableSubsurfaceBorderTransfer = false,
        WatershedWeatherSampler? customWeatherSampler = null)
    {
        WatershedHydrologyHistory engine;
        if (customWeatherSampler is not null)
        {
            engine = new WatershedHydrologyHistory(
                customWeatherSampler,
                Fraction.Of(day0Doy),
                requireFullPriorWaterYear,
                WatershedHistoryConstants.DefaultSubDailyStartDay,
                subDailyStepHours: 1,
                hourlyRingCapacity: hourlyRingCap,
                dailyRingCapacity: dailyRingCap);
        }
        else
        {
            var weatherModel = new RockiesWeatherModel(
                seed: worldSeed,
                startDayOfYear: day0Doy,
                startHourOfDay: 0f);
            engine = new WatershedHydrologyHistory(
                weatherModel,
                requireFullPriorWaterYear,
                WatershedHistoryConstants.DefaultSubDailyStartDay,
                subDailyStepHours: 1,
                hourlyRingCapacity: hourlyRingCap,
                dailyRingCapacity: dailyRingCap);
        }

        var cellRidgeA = new MacroCellHydrologyState(0, 0, "Cell(0,0)_AlpineRidgeA");
        var cellRidgeB = new MacroCellHydrologyState(0, 1, "Cell(0,1)_NorthTributaryB");
        var cellValleyPond = new MacroCellHydrologyState(1, 0, "Cell(1,0)_ValleyPondConfluence");
        var cellCanyon = new MacroCellHydrologyState(2, 0, "Cell(2,0)_SteepCanyon");
        var cellMeadow = new MacroCellHydrologyState(3, 0, "Cell(3,0)_MeadowDamSite");

        // Cell (0,0): Alpine Ridge A (3650 -> 3420 m)
        PopulateGridCell(
            cellRidgeA, baseElevM: 3420.0, slopeX: -0.14, slopeZ: 0.04,
            soilMinM: 0.05, soilMaxM: 0.65, fracWeak: 0.35,
            aspectNx: 0.25, aspectNy: 0.94, aspectNz: 0.22,
            overstoryLai: 0.2, understoryLai: 0.4,
            pondMask: null,
            reachAssign: (_, _) => 0,
            pondAssign: (_, _) => -1);
        if (enableSubsurfaceBorderTransfer)
            cellRidgeA.IsSubsurfaceBorderExit[8 * 16 + 15] = true;
        cellRidgeA.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(1120.0), ChannelSlope.Ratio(0.14),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
        };

        // Cell (0,1): North-Facing Tributary Ridge B (3680 -> 3430 m)
        PopulateGridCell(
            cellRidgeB, baseElevM: 3430.0, slopeX: -0.13, slopeZ: 0.09,
            soilMinM: 0.20, soilMaxM: 0.95, fracWeak: 0.28,
            aspectNx: 0.12, aspectNy: 0.91, aspectNz: -0.39,
            overstoryLai: 1.8, understoryLai: 0.5,
            pondMask: null,
            reachAssign: (_, _) => 0,
            pondAssign: (_, _) => -1);
        cellRidgeB.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(1200.0), ChannelSlope.Ratio(0.15),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 0 * 16 + 15)
        };

        // Cell (1,0): Upper Valley + Closed-Basin Alpine Pond + Confluence (3420 -> 3240 m)
        bool[] pondMask = new bool[MacroCellHydrologyState.SubCount];
        for (int lz = 11; lz <= 13; lz++)
            for (int lx = 4; lx <= 6; lx++)
                pondMask[lz * 16 + lx] = true;

        PopulateGridCell(
            cellValleyPond, baseElevM: 3240.0, slopeX: -0.07, slopeZ: 0.03,
            soilMinM: 0.55, soilMaxM: 1.35, fracWeak: 0.22,
            aspectNx: 0.08, aspectNy: 0.99, aspectNz: 0.08,
            overstoryLai: 3.0, understoryLai: 0.8,
            pondMask: pondMask,
            reachAssign: (lx, lz) => lz >= 10 ? -1 : (lx < 8 ? 0 : 1),
            pondAssign: (_, lz) => lz >= 10 ? 0 : -1);

        cellValleyPond.Ponds = new[]
        {
            new BasinStageStorageState(
                partitionId: 0,
                bedElevMeters: Meter.Create(3315.0),
                baseSillElevMeters: Meter.Create(pondLocalCatchmentOnly ? 3317.25 : 3318.5),
                sillWidthMeters: Meter.Create(6.0),
                baseAreaM2: AreaM2.SquareMeters(18000.0),
                rimAreaM2: AreaM2.SquareMeters(38000.0),
                elevationAslMeters: Meter.Create(3317.0),
                spillTargetReachId: 1,
                initialVolume: VolumeM3.CubicMeters(pondLocalCatchmentOnly ? 24000.0 : 38000.0))
        };
        cellValleyPond.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(560.0), ChannelSlope.Ratio(0.065),
                downstreamReachId: 1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: -1),
            new ChannelReachState(1, partitionId: 0, Meter.Create(640.0), ChannelSlope.Ratio(0.055),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
        };

        // Cell (2,0): Steep Canyon Reach (3240 -> 3020 m, S = 0.14)
        PopulateGridCell(
            cellCanyon, baseElevM: 3020.0, slopeX: -0.14, slopeZ: 0.05,
            soilMinM: 0.25, soilMaxM: 0.80, fracWeak: 0.45,
            aspectNx: 0.14, aspectNy: 0.98, aspectNz: 0.10,
            overstoryLai: 2.4, understoryLai: 0.6,
            pondMask: null,
            reachAssign: (_, _) => 0,
            pondAssign: (_, _) => -1);
        cellCanyon.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(1120.0), ChannelSlope.Ratio(0.14),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
        };

        // Cell (3,0): Lower Subalpine Meadow + Optional Player Log Dam (3020 -> 2940 m)
        PopulateGridCell(
            cellMeadow, baseElevM: 2940.0, slopeX: -0.04, slopeZ: 0.02,
            soilMinM: 1.15, soilMaxM: 1.85, fracWeak: 0.18,
            aspectNx: 0.04, aspectNy: 0.998, aspectNz: 0.04,
            overstoryLai: 3.2, understoryLai: 1.2,
            pondMask: null,
            reachAssign: (lx, _) => (enablePlayerLogDam && lx < 8) ? 0 : (enablePlayerLogDam ? 1 : 0),
            pondAssign: (_, _) => -1);

        if (enablePlayerLogDam)
        {
            var dam = new BasinStageStorageState(
                partitionId: 0,
                bedElevMeters: Meter.Create(2975.0),
                baseSillElevMeters: Meter.Create(2975.0),
                sillWidthMeters: Meter.Create(8.0),
                baseAreaM2: AreaM2.SquareMeters(3500.0),
                rimAreaM2: AreaM2.SquareMeters(14000.0),
                elevationAslMeters: Meter.Create(2976.0),
                spillTargetReachId: 1,
                initialVolume: VolumeM3.Zero)
            {
                PlayerSillDeltaMeters = Meter.Create(1.40),
                DamGapAreaM2 = playerDamGapAreaM2 ?? AreaM2.SquareMeters(0.002),
                DamGapDischargeCoeff = Fraction.Of(0.60),
            };
            cellMeadow.Ponds = new[] { dam };
            cellMeadow.Reaches = new[]
            {
                new ChannelReachState(0, partitionId: 0, Meter.Create(520.0), ChannelSlope.Ratio(0.035),
                    downstreamReachId: -1, drainsToPond: true, pondIndex: 0, exitSubCellLocalIdx: -1),
                new ChannelReachState(1, partitionId: 0, Meter.Create(540.0), ChannelSlope.Ratio(0.032),
                    downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
            };
        }
        else
        {
            cellMeadow.Reaches = new[]
            {
                new ChannelReachState(0, partitionId: 0, Meter.Create(1060.0), ChannelSlope.Ratio(0.035),
                    downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
            };
        }

        engine.RegisterCell(cellRidgeA);
        engine.RegisterCell(cellRidgeB);
        engine.RegisterCell(cellValleyPond);
        engine.RegisterCell(cellCanyon);
        engine.RegisterCell(cellMeadow);

        engine.ConnectPartitions(new SubBasinPartitionLink(
            cellRidgeA, 0, 8 * 16 + 15,
            cellValleyPond, 0, targetReachId: 0, targetPondIndex: -1,
            targetReceiveSubLocalIdx: enableSubsurfaceBorderTransfer ? 8 * 16 + 0 : -1));
        engine.ConnectPartitions(new SubBasinPartitionLink(
            cellRidgeB, 0, 0 * 16 + 15,
            cellValleyPond, 0,
            targetReachId: pondLocalCatchmentOnly ? 1 : -1,
            targetPondIndex: pondLocalCatchmentOnly ? -1 : 0));
        engine.ConnectPartitions(new SubBasinPartitionLink(
            cellValleyPond, 0, 8 * 16 + 15,
            cellCanyon, 0, targetReachId: 0));
        engine.ConnectPartitions(new SubBasinPartitionLink(
            cellCanyon, 0, 8 * 16 + 15,
            cellMeadow, 0, targetReachId: 0));

        return engine;
    }

    private static WatershedHydrologyHistory BuildRidgeStraddlingWatershed(int worldSeed)
    {
        var weatherModel = new RockiesWeatherModel(seed: worldSeed, startDayOfYear: 121f, startHourOfDay: 0f);
        var engine = new WatershedHydrologyHistory(weatherModel, requireFullPriorWaterYear: false);

        var westValley = new MacroCellHydrologyState(-1, 0, "WestValley(-1,0)");
        var ridgeCell = new MacroCellHydrologyState(0, 0, "DivideRidge(0,0)");
        var eastValley = new MacroCellHydrologyState(1, 0, "EastValley(+1,0)");

        // Ridge cell: crest along lx = 7.5 (west half lx=0..7 drains west -> Partition 0; east half lx=8..15 drains east -> Partition 1).
        SubCellVegetationCoupling vegWest = SubCellVegetationCoupling.FromLai(LeafAreaIndex.Of(2.2), LeafAreaIndex.Of(0.5));
        SubCellVegetationCoupling vegEast = SubCellVegetationCoupling.FromLai(LeafAreaIndex.Of(1.1), LeafAreaIndex.Of(0.4));

        for (int lz = 0; lz < 16; lz++)
        {
            for (int lx = 0; lx < 16; lx++)
            {
                int idx = lz * 16 + lx;
                bool isWest = lx < 8;
                double distFromCrest = isWest ? (7.5 - lx) * 64.0 : (lx - 7.5) * 64.0;
                double elev = 3620.0 - 0.14 * distFromCrest + Math.Abs(lz - 7.5) * 64.0 * 0.03;

                ridgeCell.BedElevMeters[idx] = Meter.Create(elev);
                ridgeCell.SoilThicknessMeters[idx] = Meter.Create(0.45);
                ridgeCell.FractureWeaknessFrac[idx] = Fraction.Of(0.30);
                ridgeCell.NormalXFrac[idx] = Fraction.Of(isWest ? -0.14 : 0.14);
                ridgeCell.NormalYFrac[idx] = Fraction.Of(0.99);
                ridgeCell.NormalZFrac[idx] = Fraction.Zero;
                ridgeCell.SubToPartitionId[idx] = isWest ? 0 : 1;
                ridgeCell.SubToReachId[idx] = isWest ? 0 : 1;
                ridgeCell.SubToPondIndex[idx] = -1;
                ridgeCell.D8Slope[idx] = ChannelSlope.Ratio(0.14);
                ridgeCell.DefaultVegetation[idx] = isWest ? vegWest : vegEast;
                ridgeCell.D8DownstreamLocalIdx[idx] = (isWest && lx > 0) ? (lz * 16 + (lx - 1))
                    : (!isWest && lx < 15) ? (lz * 16 + (lx + 1))
                    : -1;
            }
        }

        ridgeCell.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(540.0), ChannelSlope.Ratio(0.14),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 0),
            new ChannelReachState(1, partitionId: 1, Meter.Create(540.0), ChannelSlope.Ratio(0.14),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
        };

        PopulateGridCell(westValley, 3260.0, slopeX: 0.09, slopeZ: 0.03,
            0.60, 1.30, 0.22, -0.09, 0.99, 0.04, 2.8, 0.7, null, (_, _) => 0, (_, _) => -1);
        westValley.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(1040.0), ChannelSlope.Ratio(0.09),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 0)
        };

        PopulateGridCell(eastValley, 3220.0, slopeX: -0.10, slopeZ: 0.03,
            0.55, 1.25, 0.25, 0.10, 0.99, 0.04, 1.9, 0.6, null, (_, _) => 0, (_, _) => -1);
        eastValley.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(1040.0), ChannelSlope.Ratio(0.10),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
        };

        engine.RegisterCell(westValley);
        engine.RegisterCell(ridgeCell);
        engine.RegisterCell(eastValley);

        engine.ConnectPartitions(new SubBasinPartitionLink(ridgeCell, 0, 8 * 16 + 0, westValley, 0, targetReachId: 0));
        engine.ConnectPartitions(new SubBasinPartitionLink(ridgeCell, 1, 8 * 16 + 15, eastValley, 0, targetReachId: 0));

        return engine;
    }

    private static void RunControlledStorm(
        Fraction initialSoilSat,
        SubCellVegetationCouplingProvider vegProvider,
        out Fraction satBefore,
        out Fraction satAfterStorm,
        out DischargeM3PerSec peakQ,
        out DischargeM3PerSec post24hQ,
        out VolumeM3 bareEvap,
        out VolumeM3 transp,
        out VolumeM3 canopyEvap)
    {
        WorldTimeSeconds stormStart = WorldTimeSeconds.FromHours(6.0);
        WorldTimeSeconds stormEnd = WorldTimeSeconds.FromHours(8.0);
        SpeedMps stormRainMps = SpeedMps.Mps(Fraction.Of(18.0 * 0.001 / 3600.0));

        WatershedWeatherSampler stormSampler = (_, _, elev, t, _, _, _) =>
        {
            bool inStorm = t >= stormStart && t < stormEnd;
            Fraction elevDiffKm = (elev.Meters() - Fraction.Of(3022.0)) * Fraction.Of(0.001);
            TempC temp = TempC.C((inStorm ? Fraction.Of(12.0) : Fraction.Of(15.0)) - Fraction.Of(6.0) * elevDiffKm);
            return new WatershedWeatherForcing(
                airTempC: temp,
                relativeHumidityFrac: inStorm ? Fraction.Of(0.88) : Fraction.Of(0.42),
                solarIrradianceWPerM2: IrradianceWPerM2.WPerM2(inStorm ? 120.0 : 420.0),
                rainRateMps: inStorm ? stormRainMps : SpeedMps.Zero,
                snowSweRateMps: SpeedMps.Zero,
                windSpeedMps: SpeedMps.Mps(Fraction.Of(inStorm ? 8.0 : 3.0)),
                cloudCoverFrac: inStorm ? Fraction.Of(0.90) : Fraction.Of(0.15));
        };

        var engine = new WatershedHydrologyHistory(
            stormSampler,
            day0DayOfYear: Fraction.Of(200.0),
            requireFullPriorWaterYear: false,
            subDailyStartDay: 0,
            subDailyStepHours: 1,
            vegetationProvider: vegProvider);

        var meadow = new MacroCellHydrologyState(0, 0, "ControlledStormMeadow")
        {
            InitialSoilSaturationFrac = initialSoilSat,
            InitialGroundwaterMeters = Meter.Create(0.025),
        };
        PopulateGridCell(
            meadow, baseElevM: 2940.0, slopeX: -0.045, slopeZ: 0.035,
            soilMinM: 0.70, soilMaxM: 1.40, fracWeak: 0.15,
            aspectNx: 0.0, aspectNy: 1.0, aspectNz: 0.0,
            overstoryLai: 0.0, understoryLai: 0.0,
            pondMask: null, reachAssign: (_, _) => 0, pondAssign: (_, _) => -1);
        meadow.Reaches = new[]
        {
            new ChannelReachState(0, partitionId: 0, Meter.Create(1050.0), ChannelSlope.Ratio(0.04),
                downstreamReachId: -1, drainsToPond: false, pondIndex: -1, exitSubCellLocalIdx: 8 * 16 + 15)
        };
        engine.RegisterCell(meadow);

        // Anchor directly at Day 0 00:00 so the 36-hour controlled storm begins from the exact initial saturation.
        meadow.ResetPartitionVolatileToWaterYearAnchor(0, WorldTimeSeconds.Zero, engine.RingPool);

        satBefore = Fraction.Zero;
        satAfterStorm = Fraction.Zero;
        peakQ = DischargeM3PerSec.Zero;
        post24hQ = DischargeM3PerSec.Zero;

        for (int h = 1; h <= 36; h++)
        {
            if (h == 7)
                satBefore = meadow.GetMeanSoilSaturationFrac();

            engine.AdvanceUpstreamWatershedTo(meadow, 0, WorldTimeSeconds.FromHours(h));
            DischargeM3PerSec q = meadow.GetPartitionPrimaryExitDischarge(0);
            if (h >= 7 && q > peakQ) peakQ = q;
            if (h == 9) satAfterStorm = meadow.GetMeanSoilSaturationFrac();
            if (h == 33) post24hQ = q;
        }

        WatershedMassLedger ledger = meadow.GetPartitionLedger(0);
        bareEvap = ledger.TotalBareSoilEvap;
        transp = ledger.TotalTranspiration;
        canopyEvap = ledger.TotalCanopyEvapSublim;
    }

    private static WatershedWeatherSampler CreateHeavySnowWarmMeltSampler(int worldSeed, float day0Doy)
    {
        var model = new RockiesWeatherModel(seed: worldSeed, startDayOfYear: day0Doy, startHourOfDay: 0f);
        SpeedMps minWinterSnowRate = SpeedMps.Mps(Fraction.Of(0.65 * 0.001 / 3600.0));

        return (x, z, elev, t, nx, ny, nz) =>
        {
            RockiesWeatherSample baseSample = model.SampleAt(x, z, elev, t, nx, ny, nz);
            WatershedWeatherForcing f = WatershedWeatherForcing.FromRockiesSample(in baseSample);
            double dayRel = t.ToWorldDays().ToDisplayDouble();

            if (dayRel >= -60.0 && dayRel < 0.0)
            {
                // Cold heavy-snow winter stretch (Day -60..Day 0).
                TempC colderT = f.AirTempC - Fraction.Of(4.0);
                SpeedMps heavySnow = SpeedMps.Max(f.SnowSweRateMps, minWinterSnowRate);
                return new WatershedWeatherForcing(
                    colderT,
                    Fraction.Max(f.RelativeHumidityFrac, Fraction.Of(0.80)),
                    f.SolarIrradianceWPerM2,
                    colderT.Celsius() > Fraction.Zero ? f.RainRateMps : SpeedMps.Zero,
                    colderT.Celsius() <= Fraction.Zero ? heavySnow : f.SnowSweRateMps,
                    f.WindSpeedMps,
                    f.CloudCoverFrac);
            }

            if (dayRel >= 0.0 && dayRel < 7.0)
            {
                // Clear, warm spring chinook melt week (Day 0..Day 7).
                TempC warmT = f.AirTempC + Fraction.Of(11.5);
                return new WatershedWeatherForcing(
                    warmT,
                    Fraction.Of(0.42),
                    f.SolarIrradianceWPerM2,
                    SpeedMps.Zero,
                    SpeedMps.Zero,
                    SpeedMps.Mps(Fraction.Of(4.2)),
                    Fraction.Of(0.08));
            }

            return f;
        };
    }

    private static void PopulateGridCell(
        MacroCellHydrologyState cell,
        double baseElevM,
        double slopeX,
        double slopeZ,
        double soilMinM,
        double soilMaxM,
        double fracWeak,
        double aspectNx,
        double aspectNy,
        double aspectNz,
        double overstoryLai,
        double understoryLai,
        bool[]? pondMask,
        Func<int, int, int> reachAssign,
        Func<int, int, int> pondAssign)
    {
        double nLen = Math.Sqrt(aspectNx * aspectNx + aspectNy * aspectNy + aspectNz * aspectNz);
        aspectNx /= nLen;
        aspectNy /= nLen;
        aspectNz /= nLen;

        SubCellVegetationCoupling veg = SubCellVegetationCoupling.FromLai(
            LeafAreaIndex.Of(overstoryLai), LeafAreaIndex.Of(understoryLai));
        SubCellVegetationCoupling bare = SubCellVegetationCoupling.Bare;

        for (int lz = 0; lz < MacroCellHydrologyState.SubAxis; lz++)
        {
            for (int lx = 0; lx < MacroCellHydrologyState.SubAxis; lx++)
            {
                int idx = lz * MacroCellHydrologyState.SubAxis + lx;
                double distFromValleyZ = Math.Abs(lz - 7.5) * 64.0;
                double xDist = slopeX < 0 ? (15 - lx) * 64.0 : lx * 64.0;
                double elev = baseElevM + xDist * Math.Abs(slopeX) + distFromValleyZ * slopeZ;
                cell.BedElevMeters[idx] = Meter.Create(elev);

                double valleyFrac = Math.Clamp(1.0 - distFromValleyZ / (8.0 * 64.0), 0.0, 1.0);
                cell.SoilThicknessMeters[idx] = Meter.Create(soilMinM + (soilMaxM - soilMinM) * valleyFrac);
                cell.FractureWeaknessFrac[idx] = Fraction.Of(fracWeak);
                cell.NormalXFrac[idx] = Fraction.Of(aspectNx);
                cell.NormalYFrac[idx] = Fraction.Of(aspectNy);
                cell.NormalZFrac[idx] = Fraction.Of(aspectNz);
                cell.IsPondSubCell[idx] = pondMask is not null && pondMask[idx];
                cell.SubToPartitionId[idx] = 0;
                cell.SubToReachId[idx] = cell.IsPondSubCell[idx] ? -1 : reachAssign(lx, lz);
                cell.SubToPondIndex[idx] = pondAssign(lx, lz);
                cell.DefaultVegetation[idx] = cell.IsPondSubCell[idx] ? bare : veg;
            }
        }

        int[] dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
        int[] dz8 = { 0, 1, 1, 1, 0, -1, -1, -1 };
        double[] dist8 =
        {
            64.0, 64.0 * Math.Sqrt(2.0),
            64.0, 64.0 * Math.Sqrt(2.0),
            64.0, 64.0 * Math.Sqrt(2.0),
            64.0, 64.0 * Math.Sqrt(2.0)
        };

        for (int lz = 0; lz < MacroCellHydrologyState.SubAxis; lz++)
        {
            for (int lx = 0; lx < MacroCellHydrologyState.SubAxis; lx++)
            {
                int idx = lz * MacroCellHydrologyState.SubAxis + lx;
                if (cell.IsPondSubCell[idx])
                {
                    cell.D8DownstreamLocalIdx[idx] = -1;
                    cell.D8Slope[idx] = ChannelSlope.Zero;
                    continue;
                }
                if (lz == 7 || lz == 8)
                {
                    cell.D8DownstreamLocalIdx[idx] = -1;
                    cell.D8Slope[idx] = ChannelSlope.Ratio(Math.Max(0.03, Math.Abs(slopeX)));
                    continue;
                }

                int bestNb = -1;
                double bestSlope = 0.0;
                for (int k = 0; k < 8; k++)
                {
                    int nx = lx + dx8[k];
                    int nz = lz + dz8[k];
                    if (nx < 0 || nx >= 16 || nz < 0 || nz >= 16) continue;
                    int nbIdx = nz * 16 + nx;
                    double s = (cell.BedElevMeters[idx].Meters().ToDisplayDouble()
                              - cell.BedElevMeters[nbIdx].Meters().ToDisplayDouble()) / dist8[k];
                    if (s > bestSlope) { bestSlope = s; bestNb = nbIdx; }
                }

                cell.D8DownstreamLocalIdx[idx] = bestNb;
                cell.D8Slope[idx] = ChannelSlope.Ratio(Math.Max(0.02, bestSlope));
            }
        }
    }

    private static double[] CaptureFullStateVector(WatershedHydrologyHistory engine)
    {
        var values = new List<double>();
        foreach (MacroCellHydrologyState cell in engine.AllCells)
        {
            for (int i = 0; i < MacroCellHydrologyState.SubCount; i++)
            {
                values.Add(cell.LastUpdatedWorldTime[i].Seconds().ToDisplayDouble());
                values.Add(cell.CanopyWaterMeters[i].Meters().ToDisplayDouble());
                values.Add(cell.SnowSweMeters[i].Meters().ToDisplayDouble());
                values.Add(cell.SoilWaterMeters[i].Meters().ToDisplayDouble());
                values.Add(cell.CumulativeInfiltrationMeters[i].Meters().ToDisplayDouble());
                values.Add(cell.GroundwaterMeters[i].Meters().ToDisplayDouble());
                values.Add(cell.SampleSoilSaturationFracByLocalIdx(i).ToDisplayDouble());
            }
            foreach (BasinStageStorageState pond in cell.Ponds)
            {
                values.Add(pond.Volume.CubicMeters().ToDisplayDouble());
                values.Add(pond.SnowOnIceVolume.CubicMeters().ToDisplayDouble());
                values.Add(pond.SnowOnIceSweMeters.Meters().ToDisplayDouble());
                values.Add(pond.StageMeters.Meters().ToDisplayDouble());
                values.Add(pond.IceThicknessMeters.Meters().ToDisplayDouble());
                values.Add(pond.LastSpillQ.CubicMetersPerSec().ToDisplayDouble());
            }
            foreach (ChannelReachState reach in cell.Reaches)
            {
                values.Add(reach.QOutInst.CubicMetersPerSec().ToDisplayDouble());
                values.Add(reach.ChannelStorage.CubicMeters().ToDisplayDouble());
                values.Add(reach.LastStepMeanQ.CubicMetersPerSec().ToDisplayDouble());
                values.Add(reach.LastStepMeanQs.CubicMetersPerSec().ToDisplayDouble());
            }
        }
        return values.ToArray();
    }

    private static double ComputeMaxAbsoluteStateDiff(WatershedHydrologyHistory a, WatershedHydrologyHistory b)
    {
        double[] va = CaptureFullStateVector(a);
        double[] vb = CaptureFullStateVector(b);
        Assert.Equal(va.Length, vb.Length);
        double maxDiff = 0.0;
        for (int i = 0; i < va.Length; i++)
            maxDiff = Math.Max(maxDiff, Math.Abs(va[i] - vb[i]));
        return maxDiff;
    }

    private static bool ContainsFloatOrDouble(Type type)
    {
        if (type == typeof(double) || type == typeof(float)) return true;
        if (type.IsArray) return ContainsFloatOrDouble(type.GetElementType()!);
        if (type.IsGenericType) return type.GetGenericArguments().Any(ContainsFloatOrDouble);
        return false;
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "MikeSurvival.slnx")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException($"Could not locate MikeSurvival.slnx above {AppContext.BaseDirectory}");
    }
}
