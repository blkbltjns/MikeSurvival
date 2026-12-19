using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MikeSurvival.Model.Tests;

/// <summary>Cloud-base physics (LCL), convective cell exposure, cold-front plane
/// geometry, Chinook weighting, 40 deg N lunar ephemeris, and intra-day clock scrub tests.</summary>
public sealed class RockiesCloudAndAstronomyTests
{
    private static readonly Meter C1ElevMeters = RockiesWeatherModel.DefaultBaseElevAslMeters;

    /// <summary>Verifies Magnus-Tetens dewpoint (Lawrence 2005) and Espy lifting condensation level (LCL) cloud base.</summary>
    [Fact]
    public void CloudBasePhysics_DewpointAndCloudBaseHeightAreMonotonicAndRegimeCoupled()
    {
        // Magnus-Tetens dewpoint (Lawrence 2005) & Espy LCL cloud base monotonicity, bounds, and regime contrast.
        TempC satDew = RockiesWeatherModel.ComputeDewpointC(TempC.C(20.0), Fraction.One);
        Assert.InRange(satDew.Celsius().ToDisplayDouble(), 19.99, 20.01);
        Meter satCloudBase = RockiesWeatherModel.ComputeCloudBaseAslMeters(TempC.C(20.0), Fraction.One, C1ElevMeters);
        Assert.Equal((C1ElevMeters + Meter.Create(50.0)).Meters().ToDisplayDouble(), satCloudBase.Meters().ToDisplayDouble(), 6);

        TempC midDew = RockiesWeatherModel.ComputeDewpointC(TempC.C(20.0), Fraction.Of(0.50));
        Assert.InRange(midDew.Celsius().ToDisplayDouble(), 9.0, 9.5);
        Meter midCloudBase = RockiesWeatherModel.ComputeCloudBaseAslMeters(TempC.C(20.0), Fraction.Of(0.50), C1ElevMeters);
        Assert.InRange((midCloudBase - C1ElevMeters).Meters().ToDisplayDouble(), 1300.0, 1400.0);

        Meter dryCloudBase = RockiesWeatherModel.ComputeCloudBaseAslMeters(TempC.C(20.0), Fraction.Of(0.01), C1ElevMeters);
        Assert.Equal((C1ElevMeters + Meter.Create(5000.0)).Meters().ToDisplayDouble(), dryCloudBase.Meters().ToDisplayDouble(), 6);
        Assert.True(satCloudBase < midCloudBase && midCloudBase < dryCloudBase,
            "Expected LCL cloud base to rise monotonically as relative humidity falls.");

        var clear = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ClearWarm };
        var chinook = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ChinookWindstorm };
        var upslope = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(105.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.SpringUpslopeStorm };
        var monsoon = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(15.0))
            { Override = RockiesWeatherOverride.SummerMonsoonStorm };

        double clearAglMeters = (clear.SampleCloudBaseAslMeters(Meter.Zero, Meter.Zero, C1ElevMeters) - C1ElevMeters).Meters().ToDisplayDouble();
        double chinookAglMeters = (chinook.SampleCloudBaseAslMeters(Meter.Zero, Meter.Zero, C1ElevMeters) - C1ElevMeters).Meters().ToDisplayDouble();
        double upslopeAglMeters = (upslope.SampleCloudBaseAslMeters(Meter.Zero, Meter.Zero, C1ElevMeters) - C1ElevMeters).Meters().ToDisplayDouble();
        double monsoonCoreAglMeters = (monsoon.SampleCloudBaseAslMeters(Meter.Zero, Meter.Zero, C1ElevMeters, WorldTimeSeconds.Zero) - C1ElevMeters).Meters().ToDisplayDouble();

        Assert.True(upslopeAglMeters < 450.0 && monsoonCoreAglMeters < 550.0,
            $"Expected humid storm cloud bases low above terrain: upslope={upslopeAglMeters:F0} m, monsoon={monsoonCoreAglMeters:F0} m.");
        Assert.True(clearAglMeters > 1400.0 && chinookAglMeters > 2200.0,
            $"Expected dry ClearWarm/Chinook LCL cloud bases high: clear={clearAglMeters:F0} m, chinook={chinookAglMeters:F0} m.");
        Assert.True(upslopeAglMeters < clearAglMeters * 0.35 && monsoonCoreAglMeters < chinookAglMeters * 0.30);
    }

    [Fact]
    public void ActiveConvectiveCells_AreDistanceOrderedAlignedWithSampleAtAndThreadSafeAcrossAllWorkers()
    {
        var clear = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ClearWarm };
        var chinook = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ChinookWindstorm };
        var monsoon = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(15.0))
            { Override = RockiesWeatherOverride.SummerMonsoonStorm };

        var overrideCells = new ConvectiveCloudCellInfo[6];
        int overrideCount = monsoon.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, overrideCells);
        Assert.Equal(6, overrideCount);
        Assert.Equal(ConvectiveStage.Mature, overrideCells[0].Stage);
        Assert.InRange(overrideCells[0].CenterXMeters.Meters().ToDisplayDouble(), -1.0, 1.0);
        Assert.InRange(overrideCells[0].CenterZMeters.Meters().ToDisplayDouble(), -1.0, 1.0);
        Assert.Equal(2200.0, overrideCells[0].CoreRadiusMeters.Meters().ToDisplayDouble(), 4);
        Assert.Equal(36.0, overrideCells[0].PeakPrecipMmPerHour.MmPerHour().ToDisplayDouble(), 4);
        Assert.True(overrideCells[0].AnvilShiftXMeters > Meter.Create(500.0),
            $"Expected down-shear ENE anvil shift > 500 m, got dx={overrideCells[0].AnvilShiftXMeters}, dz={overrideCells[0].AnvilShiftZMeters}.");

        double prevDistMeters = -1.0;
        for (int i = 0; i < overrideCount; i++)
        {
            double cxMeters = overrideCells[i].CenterXMeters.Meters().ToDisplayDouble();
            double czMeters = overrideCells[i].CenterZMeters.Meters().ToDisplayDouble();
            double distMeters = Math.Sqrt(cxMeters * cxMeters + czMeters * czMeters);
            Assert.True(distMeters <= 35000.0 + 1e-6, $"Cell {i} exceeded 35 km search radius: {distMeters:F1} m.");
            Assert.True(distMeters >= prevDistMeters - 1e-6, $"Cells not sorted ascending by distance at index {i}: {distMeters:F1} < {prevDistMeters:F1}.");
            prevDistMeters = distMeters;
        }

        RockiesWeatherSample coreSample = monsoon.SampleAt(
            overrideCells[0].CenterXMeters, overrideCells[0].CenterZMeters, C1ElevMeters, WorldTimeSeconds.Zero);
        Assert.Equal(overrideCells[0].Stage, coreSample.ConvectiveStage);
        Assert.True(coreSample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble() >= 30.0,
            $"Expected SampleAt at cell[0] core to match heavy convective rain >= 30 mm/h, got {coreSample.PrecipRateMmPerHour}.");

        // Bit-exact determinism across all 8 parallel worker threads + zero cells in non-convective overrides.
        const int workerCount = 8;
        var workerCounts = new int[workerCount];
        var workerSnapshots = new ConvectiveCloudCellInfo[workerCount][];
        Parallel.For(0, workerCount, idx =>
        {
            var snapshot = new ConvectiveCloudCellInfo[6];
            workerCounts[idx] = monsoon.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, snapshot);
            workerSnapshots[idx] = snapshot;
        });
        for (int w = 0; w < workerCount; w++)
        {
            Assert.Equal(overrideCount, workerCounts[w]);
            for (int i = 0; i < overrideCount; i++)
            {
                Assert.Equal(overrideCells[i].CenterXMeters, workerSnapshots[w][i].CenterXMeters);
                Assert.Equal(overrideCells[i].CenterZMeters, workerSnapshots[w][i].CenterZMeters);
                Assert.Equal(overrideCells[i].AgeFrac, workerSnapshots[w][i].AgeFrac);
                Assert.Equal(overrideCells[i].Stage, workerSnapshots[w][i].Stage);
                Assert.Equal(overrideCells[i].PeakPrecipMmPerHour, workerSnapshots[w][i].PeakPrecipMmPerHour);
            }
        }
        Assert.Equal(0, clear.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, overrideCells));
        Assert.Equal(0, chinook.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, overrideCells));

        // Natural Auto summer monsoon cells align 1:1 with SampleAt at their mature core.
        var summerAuto = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(200.0), startHourOfDay: HourOfDay.Hours(14.5));
        bool foundNaturalMatureCell = false;
        var autoCells = new ConvectiveCloudCellInfo[6];
        for (int day = 0; day < 25 && !foundNaturalMatureCell; day++)
        {
            WorldTimeSeconds probeTime = WorldTimeSeconds.FromDays(day);
            int count = summerAuto.FillActiveConvectiveCells(Meter.Zero, Meter.Zero, probeTime, autoCells);
            for (int i = 0; i < count; i++)
            {
                if (autoCells[i].Stage == ConvectiveStage.Mature
                    && autoCells[i].AgeFrac > Fraction.Of(0.35)
                    && autoCells[i].AgeFrac < Fraction.Of(0.65))
                {
                    RockiesWeatherSample sample = summerAuto.SampleAt(
                        autoCells[i].CenterXMeters, autoCells[i].CenterZMeters, C1ElevMeters, probeTime);
                    Assert.Equal(ConvectiveStage.Mature, sample.ConvectiveStage);
                    Assert.True(sample.PrecipRateMmPerHour.MmPerHour().ToDisplayDouble() >= autoCells[i].PeakPrecipMmPerHour.MmPerHour().ToDisplayDouble() * 0.85,
                        $"Expected natural mature cell center precip ({sample.PrecipRateMmPerHour}) close to PeakPrecip ({autoCells[i].PeakPrecipMmPerHour}).");
                    foundNaturalMatureCell = true;
                    break;
                }
            }
        }
        Assert.True(foundNaturalMatureCell, "Expected at least one active natural summer monsoon Mature cell within 25 July/Aug afternoons.");
    }

    [Fact]
    public void ActiveColdFrontGeometry_ProgressesAtConstantSpeedAndSatisfiesAffinePlaneIdentity()
    {
        var clear = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ClearWarm };
        var frontModel = new RockiesWeatherModel(seed: 101, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(75.0), startHourOfDay: HourOfDay.Hours(6.0));
        Assert.True(frontModel.TryFindNextColdFrontPassageTime(
            WorldTimeSeconds.Zero, WorldSeconds.Seconds(30.0 * 86400.0), out WorldTimeSeconds passageTime));

        Assert.True(frontModel.TryGetActiveColdFrontGeometry(Meter.Zero, Meter.Zero, passageTime - WorldSeconds.Seconds(14400.0), out ColdFrontCloudGeometry preFront));
        Assert.True(frontModel.TryGetActiveColdFrontGeometry(Meter.Zero, Meter.Zero, passageTime, out ColdFrontCloudGeometry atFront));
        Assert.True(frontModel.TryGetActiveColdFrontGeometry(Meter.Zero, Meter.Zero, passageTime + WorldSeconds.Seconds(14400.0), out ColdFrontCloudGeometry postFront));

        double normalLen = Math.Sqrt(
            atFront.NormalXFrac.ToDisplayDouble() * atFront.NormalXFrac.ToDisplayDouble()
            + atFront.NormalZFrac.ToDisplayDouble() * atFront.NormalZFrac.ToDisplayDouble());
        Assert.InRange(normalLen, 0.9999, 1.0001);
        Assert.True(preFront.SignedDistMeters > Meter.Create(100000.0), $"Expected pre-frontal signed distance > 100 km ahead of front, got {preFront.SignedDistMeters}.");
        Assert.InRange(atFront.SignedDistMeters.Meters().ToDisplayDouble(), -1.0, 1.0);
        Assert.True(postFront.SignedDistMeters < Meter.Create(-100000.0), $"Expected post-frontal signed distance < -100 km behind front, got {postFront.SignedDistMeters}.");

        // Constant front speed check: d(SignedDist)/dt == -FrontSpeedMps.
        double observedSpeedMps = (preFront.SignedDistMeters - postFront.SignedDistMeters).Meters().ToDisplayDouble() / 28800.0;
        Assert.Equal(atFront.FrontSpeedMps.Mps().ToDisplayDouble(), observedSpeedMps, 4);
        Assert.InRange(atFront.FrontSpeedMps.Mps().ToDisplayDouble(), 10.0, 15.0);
        Assert.InRange(atFront.PreDurationSeconds.Seconds().ToDisplayDouble(), 9.0 * 3600.0, 16.0 * 3600.0);
        Assert.InRange(atFront.PostDurationSeconds.Seconds().ToDisplayDouble(), 9.0 * 3600.0, 14.0 * 3600.0);
        Assert.True(atFront.ActivityFrac > Fraction.Of(0.95));
        Assert.True(atFront.SquallPeakMmPerHour > PrecipRateMmPerHour.Zero);

        // Affine plane identity: stepping +5 km along front normal adds exactly +5 km to SignedDistMeters.
        Meter shiftedXMeters = Meter.Meters(atFront.NormalXFrac * Fraction.Of(5000.0));
        Meter shiftedZMeters = Meter.Meters(atFront.NormalZFrac * Fraction.Of(5000.0));
        Assert.True(frontModel.TryGetActiveColdFrontGeometry(shiftedXMeters, shiftedZMeters, passageTime, out ColdFrontCloudGeometry shiftedFront));
        Assert.InRange((shiftedFront.SignedDistMeters - atFront.SignedDistMeters).Meters().ToDisplayDouble(), 4999.0, 5001.0);
        Assert.False(clear.TryGetActiveColdFrontGeometry(Meter.Zero, Meter.Zero, WorldTimeSeconds.Zero, out _));
    }

    [Fact]
    public void ChinookWeight_MatchesOverrideCoolSeasonPeaksAndLiveAdvance()
    {
        var clear = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ClearWarm };
        var chinook = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(14.0))
            { Override = RockiesWeatherOverride.ChinookWindstorm };
        var summerAuto = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(200.0), startHourOfDay: HourOfDay.Hours(14.5));

        Assert.Equal(Fraction.One, chinook.CurrentChinookWeightFrac);
        Assert.Equal(Fraction.One, chinook.SampleChinookWeightAt(WorldTimeSeconds.Zero));
        Assert.Equal(Fraction.Zero, clear.CurrentChinookWeightFrac);
        Assert.Equal(Fraction.Zero, clear.SampleChinookWeightAt(WorldTimeSeconds.Zero));
        Assert.Equal(Fraction.Zero, summerAuto.SampleChinookWeightAt(WorldTimeSeconds.Zero));

        var winterAuto = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(15.0), startHourOfDay: HourOfDay.Hours(0.0));
        Fraction peakNaturalChinookFrac = Fraction.Zero;
        WorldTimeSeconds peakChinookTime = WorldTimeSeconds.Zero;
        for (int h = 0; h < 90 * 24; h += 2)
        {
            WorldTimeSeconds t = WorldTimeSeconds.FromHours(h);
            Fraction weightFrac = winterAuto.SampleChinookWeightAt(t);
            if (weightFrac > peakNaturalChinookFrac)
            {
                peakNaturalChinookFrac = weightFrac;
                peakChinookTime = t;
            }
        }
        Assert.True(peakNaturalChinookFrac > Fraction.Of(0.50),
            $"Expected natural cool-season Chinook event weight > 0.50 over 90 winter days, got {peakNaturalChinookFrac}.");

        // Live CurrentChinookWeightFrac matches stateless SampleChinookWeightAt at the exact same timestamp.
        var liveAtPeak = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(15.0), startHourOfDay: HourOfDay.Hours(0.0));
        liveAtPeak.Advance(Second.Seconds(peakChinookTime.Seconds()));
        Assert.Equal(peakNaturalChinookFrac.ToDisplayDouble(), liveAtPeak.CurrentChinookWeightFrac.ToDisplayDouble(), 6);
    }

    [Fact]
    public void LunarEphemeris40N_SynodicPeriodOppositionSurgeTransitDelayUnitVectorAndSiderealRate()
    {
        // 1. Track full/new moon extrema across 13 lunations (~385 days from 2026 Jan 1) to verify
        //    true ~29.53059-day synodic cycle, Krisciunas-Schaefer (1991) opposition surge (~10x quarter dimming),
        //    and unit-length MoonDir everywhere.
        const int totalHours = 385 * 24;
        var fullMoonHours = new List<int>();
        var newMoonHours = new List<int>();
        double[] illuminationFrac = new double[totalHours];
        LunarState[] states = new LunarState[totalHours];

        for (int h = 0; h < totalHours; h++)
        {
            LunarState state = RockiesWeatherModel.SampleLunarState(
                WorldTimeSeconds.FromHours(h), startDayOfYear: 1, startHourOfDay: HourOfDay.Hours(0.0), year: 2026);
            states[h] = state;
            illuminationFrac[h] = state.IlluminationFrac.ToDisplayDouble();

            double mx = state.MoonDirXFrac.ToDisplayDouble();
            double my = state.MoonDirYFrac.ToDisplayDouble();
            double mz = state.MoonDirZFrac.ToDisplayDouble();
            Assert.InRange(mx * mx + my * my + mz * mz, 0.99999999, 1.00000001);
            Assert.InRange(state.PhaseAngleRad.Radians().ToDisplayDouble(), 0.0, Math.PI + 1e-9);
            Assert.InRange(state.ElongationRad.Radians().ToDisplayDouble(), 0.0, 2.0 * Math.PI);
            Assert.InRange(state.LocalSiderealTimeRad.Radians().ToDisplayDouble(), 0.0, 2.0 * Math.PI);
        }

        for (int h = 1; h < totalHours - 1; h++)
        {
            if (illuminationFrac[h] > 0.99 && illuminationFrac[h] >= illuminationFrac[h - 1] && illuminationFrac[h] > illuminationFrac[h + 1])
                fullMoonHours.Add(h);
            if (illuminationFrac[h] < 0.01 && illuminationFrac[h] <= illuminationFrac[h - 1] && illuminationFrac[h] < illuminationFrac[h + 1])
                newMoonHours.Add(h);
        }

        Assert.True(fullMoonHours.Count >= 12, $"Expected >= 12 full moons in 385 days, found {fullMoonHours.Count}.");
        Assert.True(newMoonHours.Count >= 12, $"Expected >= 12 new moons in 385 days, found {newMoonHours.Count}.");

        for (int i = 1; i < fullMoonHours.Count; i++)
        {
            double synodicDays = (fullMoonHours[i] - fullMoonHours[i - 1]) / 24.0;
            Assert.InRange(synodicDays, 29.1, 29.95);
        }
        double meanSynodicDays = (fullMoonHours[^1] - fullMoonHours[0]) / (24.0 * (fullMoonHours.Count - 1));
        Assert.InRange(meanSynodicDays, 29.45, 29.62); // True synodic month = 29.53059 d

        // Full moon vs Quarter moon vs New moon Krisciunas-Schaefer (1991) opposition surge.
        LunarState fullState = states[fullMoonHours[0]];
        LunarState newState = states[newMoonHours[0]];
        Assert.True(fullState.IlluminationFrac.ToDisplayDouble() > 0.995);
        Assert.True(fullState.RelativeMoonlightFluxFrac.ToDisplayDouble() > 0.85,
            $"Expected full moon relative flux > 0.85, got {fullState.RelativeMoonlightFluxFrac}.");
        Assert.True(newState.IlluminationFrac.ToDisplayDouble() < 0.005);
        Assert.True(newState.RelativeMoonlightFluxFrac.ToDisplayDouble() < 0.001,
            $"Expected new moon relative flux < 0.001, got {newState.RelativeMoonlightFluxFrac}.");

        // Locate exact quarter moon (~50% illuminated, phase angle ~pi/2) between first full & next full moon.
        int quarterHour = -1;
        double bestQuarterError = double.MaxValue;
        for (int h = fullMoonHours[0]; h < fullMoonHours[1]; h++)
        {
            double err = Math.Abs(illuminationFrac[h] - 0.50);
            if (err < bestQuarterError)
            {
                bestQuarterError = err;
                quarterHour = h;
            }
        }
        LunarState quarterState = states[quarterHour];
        Assert.InRange(quarterState.IlluminationFrac.ToDisplayDouble(), 0.48, 0.52);
        Assert.InRange(quarterState.RelativeMoonlightFluxFrac.ToDisplayDouble(), 0.08, 0.12); // ~10x dimmer than full moon

        // 2. Daily upper meridian transit occurs ~50 min later per solar day; rises East (+X), transits South (+Z), sets West (-X).
        var transitHours = new List<double>();
        double searchStartHours = fullMoonHours[1] - 13.0;
        for (int day = 0; day < 10; day++)
        {
            double bestHour = searchStartHours;
            double bestDirY = double.MinValue;
            double scanStartHours = day == 0 ? searchStartHours : transitHours[day - 1] + 22.0;
            int totalMinutes = day == 0 ? 26 * 60 : 5 * 60;
            for (int m = 0; m <= totalMinutes; m++)
            {
                double h = scanStartHours + m / 60.0;
                LunarState s = RockiesWeatherModel.SampleLunarState(
                    WorldTimeSeconds.FromHours(h), 1, HourOfDay.Hours(0.0), 2026);
                double y = s.MoonDirYFrac.ToDisplayDouble();
                if (y > bestDirY)
                {
                    bestDirY = y;
                    bestHour = h;
                }
            }
            transitHours.Add(bestHour);
        }

        double totalDelayMinutes = 0.0;
        for (int i = 1; i < transitHours.Count; i++)
        {
            double delayMinutes = (transitHours[i] - transitHours[i - 1] - 24.0) * 60.0;
            Assert.InRange(delayMinutes, 38.0, 68.0);
            totalDelayMinutes += delayMinutes;
        }
        double meanDelayMinutes = totalDelayMinutes / (transitHours.Count - 1);
        Assert.InRange(meanDelayMinutes, 44.0, 58.0); // Mean lunar transit retardation ~50.4 min/day

        // Verify East-rising (+X), South-transiting (+Z, +Y), West-setting (-X) geometry around full moon transit.
        double fullTransitHours = transitHours[0];
        LunarState rising = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.FromHours(fullTransitHours - 5.5), 1, HourOfDay.Hours(0.0), 2026);
        LunarState transiting = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.FromHours(fullTransitHours), 1, HourOfDay.Hours(0.0), 2026);
        LunarState setting = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.FromHours(fullTransitHours + 5.5), 1, HourOfDay.Hours(0.0), 2026);
        Assert.True(rising.MoonDirXFrac.ToDisplayDouble() > 0.50, $"Expected Moon rising in East (+X), got {rising.MoonDirXFrac}.");
        Assert.True(transiting.MoonDirYFrac.ToDisplayDouble() > 0.35 && transiting.MoonDirZFrac.ToDisplayDouble() > 0.10,
            $"Expected Moon high in South (+Z) at 40N transit, got y={transiting.MoonDirYFrac}, z={transiting.MoonDirZFrac}.");
        Assert.True(setting.MoonDirXFrac.ToDisplayDouble() < -0.50, $"Expected Moon setting in West (-X), got {setting.MoonDirXFrac}.");

        // 3. Exact sidereal-day advance rate: 2*pi * (366.2422 / 365.2422) per mean solar day.
        LunarState siderealAtDay0 = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.Zero, 121, HourOfDay.Hours(0.0), 2026);
        LunarState siderealAtDay1 = RockiesWeatherModel.SampleLunarState(WorldTimeSeconds.FromDays(1.0), 121, HourOfDay.Hours(0.0), 2026);
        double deltaSiderealRad = siderealAtDay1.LocalSiderealTimeRad.Radians().ToDisplayDouble()
            - siderealAtDay0.LocalSiderealTimeRad.Radians().ToDisplayDouble();
        if (deltaSiderealRad < 0.0) deltaSiderealRad += 2.0 * Math.PI;
        double expectedSolarDaySiderealAdvanceRad = 2.0 * Math.PI * (366.2422 / 365.2422 - 1.0); // ~0.0172028 rad
        Assert.InRange(Math.Abs(deltaSiderealRad - expectedSolarDaySiderealAdvanceRad), 0.0, 1e-4);

        // 4. Live CurrentLunarState matches stateless SampleLunarStateAt & SampleLunarState bit-for-bit across Parallel.For.
        var weather = new RockiesWeatherModel(seed: 42, baseElevAslMeters: C1ElevMeters, startDayOfYear: Fraction.Of(205.0), startHourOfDay: HourOfDay.Hours(22.0));
        weather.Advance(Second.Create(18000.0)); // +5 hours
        LunarState expectedLive = RockiesWeatherModel.SampleLunarState(
            WorldTimeSeconds.Seconds(18000.0), startDayOfYear: 205, startHourOfDay: HourOfDay.Hours(22.0), year: 2026);
        LunarState statelessInstance = weather.SampleLunarStateAt(WorldTimeSeconds.Seconds(18000.0));
        Assert.Equal(expectedLive.MoonDirXFrac, weather.CurrentLunarState.MoonDirXFrac);
        Assert.Equal(expectedLive.MoonDirYFrac, weather.CurrentLunarState.MoonDirYFrac);
        Assert.Equal(expectedLive.MoonDirZFrac, weather.CurrentLunarState.MoonDirZFrac);
        Assert.Equal(expectedLive.PhaseAngleRad, weather.CurrentLunarState.PhaseAngleRad);
        Assert.Equal(expectedLive.IlluminationFrac, weather.CurrentLunarState.IlluminationFrac);
        Assert.Equal(expectedLive.RelativeMoonlightFluxFrac, weather.CurrentLunarState.RelativeMoonlightFluxFrac);
        Assert.Equal(expectedLive.LocalSiderealTimeRad, weather.CurrentLunarState.LocalSiderealTimeRad);
        Assert.Equal(expectedLive.LocalSiderealTimeRad, statelessInstance.LocalSiderealTimeRad);

        var parallelLunar = new LunarState[16];
        Parallel.For(0, 16, i =>
        {
            parallelLunar[i] = weather.SampleLunarStateAt(WorldTimeSeconds.FromDays(-120.0 + i * 17.3));
        });
        for (int i = 0; i < 16; i++)
        {
            LunarState seq = weather.SampleLunarStateAt(WorldTimeSeconds.FromDays(-120.0 + i * 17.3));
            Assert.Equal(seq.MoonDirXFrac, parallelLunar[i].MoonDirXFrac);
            Assert.Equal(seq.PhaseAngleRad, parallelLunar[i].PhaseAngleRad);
            Assert.Equal(seq.LocalSiderealTimeRad, parallelLunar[i].LocalSiderealTimeRad);
        }
    }

    [Fact]
    public void SetHourOfDayWithinCurrentDay_UpdatesSkyWithoutBumpingRevisionsOrDriftingSimTime()
    {
        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(205.0),
            startHourOfDay: HourOfDay.Hours(22.0));
        weather.Advance(Second.Create(18000.0)); // +5 hours -> DOY 206 03:00

        int resetRevBefore = weather.ResetRevision;
        int snowRevBefore = weather.SnowpackRevision;
        int dayOfYearBefore = (int)Math.Floor(weather.DayOfYear.ToDisplayDouble());
        Second simTimeBefore = weather.SimTimeSeconds;

        weather.SetHourOfDayWithinCurrentDay(HourOfDay.Hours(12.5));
        double noonSunDirY = weather.SunDirY.ToDisplayDouble();
        LunarState noonLunar = weather.CurrentLunarState;
        Assert.Equal(resetRevBefore, weather.ResetRevision);
        Assert.Equal(snowRevBefore, weather.SnowpackRevision);
        Assert.Equal(dayOfYearBefore, (int)Math.Floor(weather.DayOfYear.ToDisplayDouble()));
        Assert.Equal(simTimeBefore, weather.SimTimeSeconds);
        Assert.InRange(weather.HourOfDay.Hours().ToDisplayDouble(), 12.49, 12.51);
        Assert.True(noonSunDirY > 0.70, $"Expected high summer midday sun, got SunDirY={noonSunDirY}.");

        weather.SetHourOfDayWithinCurrentDay(HourOfDay.Hours(23.5));
        Assert.Equal(resetRevBefore, weather.ResetRevision);
        Assert.Equal(snowRevBefore, weather.SnowpackRevision);
        Assert.Equal(dayOfYearBefore, (int)Math.Floor(weather.DayOfYear.ToDisplayDouble()));
        Assert.Equal(simTimeBefore, weather.SimTimeSeconds);
        Assert.InRange(weather.HourOfDay.Hours().ToDisplayDouble(), 23.49, 23.51);
        Assert.True(weather.SunDirY < Fraction.Of(-0.25), $"Expected midnight sun below horizon, got SunDirY={weather.SunDirY}.");
        Assert.NotEqual(noonLunar.LocalSiderealTimeRad, weather.CurrentLunarState.LocalSiderealTimeRad);
    }
}
