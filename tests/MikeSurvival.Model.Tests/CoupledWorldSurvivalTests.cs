using System;
using System.Collections.Generic;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled end-to-end world/weather/shelter/watershed/ice system-invariant tests
/// initializing real interacting subsystems and asserting physical end-state thresholds.
/// </summary>
public sealed class CoupledWorldSurvivalTests
{
    private static (double X, double Z, WaterSample Sample) FindActiveCreekSite(
        TerrainField field,
        double minSpeedMps = 0.35)
    {
        IReadOnlyList<(Meter XMeters, Meter ZMeters)> centers = TestTerrainCache.SampleOriginBasinStreamCenterlines(field);
        double bestX = 0.0;
        double bestZ = 0.0;
        WaterSample bestSample = default;
        double bestSpeed = -1.0;

        foreach ((Meter xm, Meter zm) in centers)
        {
            WaterSample ws = field.Hydrology.SampleAt(xm, zm);
            double spd = ws.CurrentSpeedMps.Mps().ToDisplayDouble();
            if (ws.Kind is WaterKind.Creek or WaterKind.River
                && ws.WaterDepthMeters.Meters().ToDisplayDouble() >= 0.08
                && spd >= minSpeedMps
                && spd > bestSpeed)
            {
                bestSpeed = spd;
                bestX = xm.Meters().ToDisplayDouble();
                bestZ = zm.Meters().ToDisplayDouble();
                bestSample = ws;
            }
        }

        if (bestSpeed < 0.0)
            throw new InvalidOperationException($"Expected an active creek centerline in the origin sub-basin with speed >= {minSpeedMps} m/s.");

        return (bestX, bestZ, bestSample);
    }

    private static (double X, double Z, WaterSample Sample) FindNaturalTarnOrLakeSite(TerrainField field)
    {
        double bestLakeX = 0.0, bestLakeZ = 0.0;
        WaterSample bestLake = default;
        bool foundLake = false;

        for (int x = -12000; x <= 12000; x += 96)
        {
            for (int z = -12000; z <= 12000; z += 96)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                if (!field.VoronoiTerrain.SampleAt(xm, zm).HasCirqueTarn)
                    continue;
                if (!field.Hydrology.TrySampleStandingLakeAt(
                        xm, zm, field.RawElevationAt(xm, zm), Meter.Zero, out WaterSample lakeWs, out _))
                    continue;
                if (lakeWs.Kind is not (WaterKind.Tarn or WaterKind.Lake))
                    continue;
                if (lakeWs.WaterDepthMeters.Meters().ToDisplayDouble() < 0.25)
                    continue;

                if (lakeWs.Kind == WaterKind.Tarn)
                    return (x, z, lakeWs);

                if (!foundLake || lakeWs.WaterDepthMeters > bestLake.WaterDepthMeters)
                {
                    foundLake = true;
                    bestLakeX = x;
                    bestLakeZ = z;
                    bestLake = lakeWs;
                }
            }
        }

        if (!foundLake)
            throw new InvalidOperationException("Expected at least one natural cirque tarn or lake in [-12000, 12000]^2.");

        return (bestLakeX, bestLakeZ, bestLake);
    }

    private static (double X, double Z) FindOpenBlizzardCorridorStart(
        TerrainField field,
        RockiesWeatherModel weather,
        double lengthMeters)
    {
        DensityKgPerM3 snowDensity = DensityKgPerM3.KgPerM3(220.0);
        MassKg bodyMass = Energy.MassKg;
        LoadKg packLoad = LoadKg.From(Kilogram.Create(15.0));

        static double RawSteepnessPct(TerrainField f, Meter xm, Meter zm)
        {
            double h0 = f.RawElevationAt(xm, zm).Meters().ToDisplayDouble();
            double hx = f.RawElevationAt(xm + Meter.Create(1.0), zm).Meters().ToDisplayDouble();
            double hz = f.RawElevationAt(xm, zm + Meter.Create(1.0)).Meters().ToDisplayDouble();
            double dx = hx - h0;
            double dz = hz - h0;
            return Math.Sqrt(dx * dx + dz * dz) * 100.0;
        }

        (bool Ok, double WindMps, double SinkM) ScorePoint(double x, double z, bool checkRealTerrain)
        {
            Meter xm = Meter.Create(x);
            Meter zm = Meter.Create(z);
            double elev = (checkRealTerrain ? field.ElevationAt(xm, zm) : field.RawElevationAt(xm, zm)).Meters().ToDisplayDouble();
            double steep = checkRealTerrain
                ? field.SteepnessPctAt(xm, zm).Percent().ToDisplayDouble()
                : RawSteepnessPct(field, xm, zm);
            Meter elevAslCheck = field.Geology.SampleEffectiveAslMeters(Meter.Create(elev));
            if (elevAslCheck < Meter.Create(2800.0) || steep > 34.0) return (false, 0.0, 0.0);
            if (checkRealTerrain && field.WaterAt(xm, zm).IsSubmerged) return (false, 0.0, 0.0);
            if (!checkRealTerrain && field.Hydrology.TrySampleStandingLakeAt(xm, zm, Meter.Create(elev), Meter.Zero, out _, out _))
                return (false, 0.0, 0.0);

            LocalWindSample wind = checkRealTerrain
                ? RockiesWindField.SampleAt(field, weather, xm, zm, Fraction.Zero)
                : RockiesWindField.SampleAt(field.RawElevationAt, weather, xm, zm, Fraction.Zero);
            double windMps = wind.SpeedMps.Mps().ToDisplayDouble();
            if (windMps < 13.5) return (false, 0.0, 0.0);

            Meter elevAsl = field.Geology.SampleEffectiveAslMeters(Meter.Create(elev));
            Fraction nx = Fraction.Zero;
            Fraction ny = Fraction.One;
            Fraction nz = Fraction.Zero;
            if (checkRealTerrain)
            {
                (Fraction dhdx, Fraction dhdz) = field.GradientAt(xm, zm);
                double dnx = -dhdx.ToDisplayDouble();
                double dnz = -dhdz.ToDisplayDouble();
                double invLen = 1.0 / Math.Sqrt(dnx * dnx + 1.0 + dnz * dnz);
                nx = Fraction.Of(dnx * invLen);
                ny = Fraction.Of(invLen);
                nz = Fraction.Of(dnz * invLen);
            }
            Meter snowDepth = MicroShelterField.ComputeSnowDepthFromSweMeters(
                weather, elevAsl, nx, ny, nz, Fraction.Zero);
            DensityKgPerM3 bulkDensity = DensityKgPerM3.KgPerM3(
                weather.ComputeSnowBulkDensityKgPerM3(snowDepth, weather.DayOfYear, weather.SampleAirTempC(elevAsl)));
            double sinkM = SnowpackPhysics.EvaluateSnowSupport(
                snowDepth, bulkDensity, wind.SnowDriftMultiplierFrac, Fraction.Zero, Fraction.Zero, bodyMass, packLoad)
                .BootSinkageMeters.Meters().ToDisplayDouble();
            return (sinkM >= 0.09, windMps, sinkM);
        }

        (bool Ok, double Penalty, string Info) EvaluateCellsCorridor(double x0, double z0)
        {
            var probeWorld = new TerrainWorld(
                field,
                new BodyState(),
                new TerrainWorldState
                {
                    HourOfDay = HourOfDay.Hours(11.0),
                    PositionXMeters = Meter.Create(x0),
                    PositionZMeters = Meter.Create(z0),
                },
                new WorldClock(HourOfDay.Hours(11.0)),
                WorldSeconds.Seconds(2.0))
            {
                UseDynamicWeather = true,
            };
            probeWorld.Weather.Reset(startDayOfYear: weather.DayOfYear, startHourOfDay: HourOfDay.Hours(11.0));
            probeWorld.Weather.Override = RockiesWeatherOverride.AlpineBlizzard;
            probeWorld.Body.State.Clothing.DryInsulationClo = Fraction.Of(1.1);

            int minCx = CellCoord.FromWorld(Meter.Create(x0 - 32.0), Meter.Create(z0)).CellX;
            int maxCx = CellCoord.FromWorld(Meter.Create(x0 + 250.0), Meter.Create(z0)).CellX;
            int baseCz = CellCoord.FromWorld(Meter.Create(x0), Meter.Create(z0)).CellZ;
            for (int cx = minCx; cx <= maxCx; cx++)
                probeWorld.Cells.GetOrCreateProcedural(field, new CellCoord(cx, baseCz));

            int exposedSamples = 0;
            int startExposed = 0;
            double maxActualWindMps = 0.0;
            double maxActualSinkM = 0.0;
            double minActualSinkM = double.MaxValue;
            double startSinkSum = 0.0;
            double endSinkSum = 0.0;
            int halfCount = 0;
            int totalSamples = 0;
            for (double x = x0; x <= x0 + 160.0; x += 20.0)
            {
                probeWorld.State.PositionXMeters = Meter.Create(x);
                probeWorld.State.PositionZMeters = Meter.Create(z0);
                probeWorld.SyncDynamicEnvironment();

                double blowFrac = probeWorld.CurrentPrecipitation.BlowingSnowIntensityFrac.ToDisplayDouble();
                double visM = probeWorld.CurrentPrecipitation.VisibilityMeters.Meters().ToDisplayDouble();
                double wMps = probeWorld.CurrentLocalWind.SpeedMps.Mps().ToDisplayDouble();
                if (wMps > maxActualWindMps) maxActualWindMps = wMps;
                if (blowFrac > 0.52 && visM < 290.0)
                {
                    exposedSamples++;
                    if (totalSamples < 2)
                        startExposed++;
                }

                double actualSink = probeWorld.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
                maxActualSinkM = Math.Max(maxActualSinkM, actualSink);
                minActualSinkM = Math.Min(minActualSinkM, actualSink);
                if (totalSamples < 4)
                {
                    startSinkSum += actualSink;
                    halfCount++;
                }
                else
                {
                    endSinkSum += actualSink;
                }
                totalSamples++;
            }
            double avgStartSink = startSinkSum / Math.Max(1, halfCount);
            double avgEndSink = endSinkSum / Math.Max(1, totalSamples - halfCount);
            bool ok = startExposed >= 1 && exposedSamples >= 4 && maxActualWindMps <= 22.0 && minActualSinkM >= 0.085 && avgStartSink >= 0.22 && avgStartSink <= 0.42;
            double penalty = Math.Max(0.0, maxActualSinkM - 0.38) * 20.0
                + Math.Max(0.0, avgStartSink - 0.30) * 10.0
                + Math.Max(0.0, avgEndSink - avgStartSink) * 15.0
                + Math.Abs((avgStartSink + avgEndSink) * 0.5 - 0.26) * 4.0
                + Math.Max(0.0, maxActualWindMps - 18.0) * 2.0;
            string info = $"({x0:F0},{z0:F0}) exp={exposedSamples}/9(s={startExposed}) wind={maxActualWindMps:F1} sink=[{minActualSinkM:F3},{maxActualSinkM:F3}] s0={avgStartSink:F3} s1={avgEndSink:F3}";
            return (ok, penalty, info);
        }

        var candidates = new List<(double X, double Z, double Score)>();
        for (int z = -4800; z <= 4800; z += 96)
        {
            for (int x0 = -4800; x0 <= 4500; x0 += 96)
            {
                double hStart = field.RawElevationAt(Meter.Create(x0), Meter.Create(z)).Meters().ToDisplayDouble();
                double hEnd = field.RawElevationAt(Meter.Create(x0 + 480.0), Meter.Create(z)).Meters().ToDisplayDouble();
                // Colorado Front Range timberline / subalpine meadow band (3,300-3,580 m ASL): exposed blizzard wind
                // (15-22 m/s) strong enough for whiteout blowing snow without 33 m/s summit-gale track erasure,
                // over a full 480 m corridor so the entire 20-minute outbound + return stays off steep cliff walls.
                if (hStart < 900.0 || hStart > 1180.0 || hEnd < hStart - 25.0 || hEnd > hStart + 45.0)
                    continue;

                bool clear = true;
                int hits = 0;
                double elevSum = 0.0;
                double sinkSum = 0.0;
                double maxSteep = 0.0;
                for (double x = x0; x <= x0 + 480.0; x += 40.0)
                {
                    Meter xm = Meter.Create(x);
                    Meter zm = Meter.Create(z);
                    double hHere = field.RawElevationAt(xm, zm).Meters().ToDisplayDouble();
                    double st = RawSteepnessPct(field, xm, zm);
                    if (st > 20.0 || hHere < hStart - 25.0 || hHere > hStart + 45.0)
                    {
                        clear = false;
                        break;
                    }
                    maxSteep = Math.Max(maxSteep, st);
                    (bool ok, _, double sM) = ScorePoint(x, z, checkRealTerrain: false);
                    if (!ok)
                    {
                        clear = false;
                        break;
                    }
                    hits++;
                    elevSum += hHere;
                    sinkSum += sM;
                }

                if (clear && hits >= 5)
                {
                    double avgElev = elevSum / hits;
                    double avgSink = sinkSum / hits;
                    candidates.Add((x0, z, Math.Abs(avgSink - 0.20) * 100.0 + maxSteep * 1.5 - avgElev * 0.02));
                }
            }
        }

        candidates.Sort((a, b) => a.Score.CompareTo(b.Score));
        int realFail = 0;
        int expFail = 0;
        double bestPenalty = double.MaxValue;
        (double X, double Z)? bestCoord = null;
        var diagNotes = new List<string>();
        for (int i = 0; i < Math.Min(candidates.Count, 48); i++)
        {
            (double cx, double cz, _) = candidates[i];
            if (!(ScorePoint(cx, cz, checkRealTerrain: true).Ok
                && ScorePoint(cx + 80.0, cz, checkRealTerrain: true).Ok
                && ScorePoint(cx + 160.0, cz, checkRealTerrain: true).Ok))
            {
                realFail++;
                continue;
            }
            (bool ok, double penalty, string info) = EvaluateCellsCorridor(cx, cz);
            if (diagNotes.Count < 4)
                diagNotes.Add(info);
            if (!ok)
            {
                expFail++;
                continue;
            }
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestCoord = (cx, cz);
                if (penalty <= 2.5)
                    return (cx, cz);
            }
        }

        if (bestCoord.HasValue)
            return bestCoord.Value;

        throw new InvalidOperationException($"Failed to locate open alpine blizzard corridor (candidates={candidates.Count}, realFail={realFail}, expFail={expFail}, samples=[{string.Join("; ", diagNotes)}]).");
    }

    [Fact]
    public void WinterBlizzardOutAndBackWalk_DeepSnowSlowsOutboundAndBrokenTrailRelievesReturn()
    {
        var terrain = TestTerrainCache.CreateFastStageA(42);
        Fraction winterBlizzardDoy = Fraction.Of(340.0); // Early-December Rockies alpine blizzard (walkable deep powder)
        var probeWeather = new RockiesWeatherModel(42, startDayOfYear: winterBlizzardDoy, startHourOfDay: HourOfDay.Hours(11.0))
        {
            Override = RockiesWeatherOverride.AlpineBlizzard,
        };
        (double startX, double startZ) = FindOpenBlizzardCorridorStart(terrain, probeWeather, 300.0);

        var world = new TerrainWorld(
            terrain,
            new BodyState(),
            new TerrainWorldState
            {
                HourOfDay = HourOfDay.Hours(11.0),
                PositionXMeters = Meter.Create(startX),
                PositionZMeters = Meter.Create(startZ),
            },
            new WorldClock(HourOfDay.Hours(11.0)),
            WorldSeconds.Seconds(2.0))
        {
            UseDynamicWeather = true,
        };

        // Populate real procedural cells along the 500 m east-west corridor.
        int minCx = CellCoord.FromWorld(Meter.Create(startX - 32.0), Meter.Create(startZ)).CellX;
        int maxCx = CellCoord.FromWorld(Meter.Create(startX + 520.0), Meter.Create(startZ)).CellX;
        int baseCz = CellCoord.FromWorld(Meter.Create(startX), Meter.Create(startZ)).CellZ;
        for (int cx = minCx; cx <= maxCx; cx++)
            world.Cells.GetOrCreateProcedural(terrain, new CellCoord(cx, baseCz));

        world.Weather.Reset(startDayOfYear: winterBlizzardDoy, startHourOfDay: HourOfDay.Hours(11.0));
        world.Weather.Override = RockiesWeatherOverride.AlpineBlizzard;
        world.Body.State.Clothing.DryInsulationClo = Fraction.Of(1.1);
        world.SyncDynamicEnvironment();

        double initialSkinC = world.Body.State.Thermal.SkinTempC.Celsius().ToDisplayDouble();
        double initialGlycogenPct = world.Body.State.Glycogen.StorePct.Percent().ToDisplayDouble();
        double initialLegsPct = world.Body.State.ReserveLegsPct.Percent().ToDisplayDouble();
        double initialBackPct = world.Body.State.ReserveBackPct.Percent().ToDisplayDouble();

        SpeedMps askedPace = SpeedMps.Mps(Fraction.Of(0.75));
        LoadKg packLoad = LoadKg.From(Kilogram.Create(15.0));

        // Walk outbound (+X) for 20 minutes breaking virgin snow.
        world.SetMovement(askedPace, Fraction.One, Fraction.Zero, LoadKg.Zero, packLoad);
        double maxBootSinkageM = world.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
        double minBootSinkageM = maxBootSinkageM;
        double maxBlowingSnowFrac = world.CurrentPrecipitation.BlowingSnowIntensityFrac.ToDisplayDouble();
        double minVisibilityM = world.CurrentPrecipitation.VisibilityMeters.Meters().ToDisplayDouble();
        int maxActiveTracksSeen = 0;
        int slowedMinutes = 0;

        const int outboundMinutes = 20;
        for (int m = 0; m < outboundMinutes; m++)
        {
            world.Advance(Second.Create(60.0));
            double sinkageM = world.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
            double blowingFrac = world.CurrentPrecipitation.BlowingSnowIntensityFrac.ToDisplayDouble();
            double visM = world.CurrentPrecipitation.VisibilityMeters.Meters().ToDisplayDouble();
            double creditedMps = world.CreditedSpeedMps.Mps().ToDisplayDouble();

            Assert.True(double.IsFinite(sinkageM) && double.IsFinite(blowingFrac) && double.IsFinite(visM) && double.IsFinite(creditedMps));
            if (creditedMps < askedPace.Mps().ToDisplayDouble())
                slowedMinutes++;

            maxBootSinkageM = Math.Max(maxBootSinkageM, sinkageM);
            minBootSinkageM = Math.Min(minBootSinkageM, sinkageM);
            maxBlowingSnowFrac = Math.Max(maxBlowingSnowFrac, blowingFrac);
            minVisibilityM = Math.Min(minVisibilityM, visM);
            maxActiveTracksSeen = Math.Max(maxActiveTracksSeen, world.SnowTracks.ActiveTrackCount);
        }

        double outboundDistM = world.State.OdometerMeters.Meters().ToDisplayDouble();
        double outboundMeanSpeedMps = outboundDistM / (outboundMinutes * 60.0);
        int tracksAtTurnaround = world.SnowTracks.ActiveTrackCount;

        Assert.True(outboundMeanSpeedMps < askedPace.Mps().ToDisplayDouble() && slowedMinutes >= outboundMinutes / 2,
            $"Expected deep snow to slow outbound pace ({outboundMeanSpeedMps:F3} m/s < {askedPace.Mps().ToDisplayDouble():F3} m/s, slowed {slowedMinutes}/{outboundMinutes} min).");

        Assert.True(maxBootSinkageM > 0.08, $"Expected deep snow boot sinkage > 0.08 m, got {maxBootSinkageM:F3} m.");
        Assert.True(maxBlowingSnowFrac > 0.5, $"Expected blizzard blowing snow intensity > 0.5, got {maxBlowingSnowFrac:F3}.");
        Assert.True(minVisibilityM < 300.0, $"Expected blizzard visibility < 300 m, got {minVisibilityM:F1} m.");
        Assert.True(tracksAtTurnaround > 50,
            $"Expected > 50 stamped footprints on outbound leg, got {tracksAtTurnaround} (peak={maxActiveTracksSeen}, dist={outboundDistM:F1} m, sink=[{minBootSinkageM:F3}, {maxBootSinkageM:F3}] m, start=({startX:F0},{startZ:F0}), wind={world.CurrentLocalWind.SpeedMps}).");

        // Reverse (-X) back along the exact outbound footprint trail for 20 minutes.
        double turnaroundX = world.State.PositionXMeters.Meters().ToDisplayDouble();
        double turnaroundSinkM = world.CurrentSnowSupport.BootSinkageMeters.Meters().ToDisplayDouble();
        double turnaroundGradePct = terrain.GradeAlong(world.State.PositionXMeters, world.State.PositionZMeters, Fraction.Of(-1.0), Fraction.Zero).Percent().ToDisplayDouble();
        double turnaroundLegsPct = world.Body.State.ReserveLegsPct.Percent().ToDisplayDouble();
        double turnaroundBackPct = world.Body.State.ReserveBackPct.Percent().ToDisplayDouble();

        world.SetMovement(askedPace, Fraction.Of(-1.0), Fraction.Zero, LoadKg.Zero, packLoad);
        const int returnMinutes = 20;
        for (int m = 0; m < returnMinutes; m++)
        {
            world.Advance(Second.Create(60.0));
            double creditedMps = world.CreditedSpeedMps.Mps().ToDisplayDouble();
            Assert.True(double.IsFinite(creditedMps) && creditedMps >= 0.0 && creditedMps <= askedPace.Mps().ToDisplayDouble() + 1e-6);
        }

        double totalDistM = world.State.OdometerMeters.Meters().ToDisplayDouble();
        double returnDistM = totalDistM - outboundDistM;
        double returnMeanSpeedMps = returnDistM / (returnMinutes * 60.0);

        Assert.True(returnDistM > outboundDistM && returnMeanSpeedMps > outboundMeanSpeedMps,
            $"Expected broken-trail return ({returnDistM:F1} m, {returnMeanSpeedMps:F3} m/s) to exceed virgin outbound snow ({outboundDistM:F1} m, {outboundMeanSpeedMps:F3} m/s). " +
            $"start=({startX:F0},{startZ:F0}) turnX={turnaroundX:F1} turnSink={turnaroundSinkM:F3} turnGrade={turnaroundGradePct:F1}% " +
            $"turnLegs={turnaroundLegsPct:F1}% turnBack={turnaroundBackPct:F1}% tracksOut={tracksAtTurnaround} tracksEnd={world.SnowTracks.ActiveTrackCount} " +
            $"endCore={world.Body.State.Thermal.CoreTempC} endGlyc={world.Body.State.Glycogen.StorePct} refusal='{world.RefusalReason}'.");

        double endSkinC = world.Body.State.Thermal.SkinTempC.Celsius().ToDisplayDouble();
        double endCoreC = world.Body.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double endGlycogenPct = world.Body.State.Glycogen.StorePct.Percent().ToDisplayDouble();
        double endLegsPct = world.Body.State.ReserveLegsPct.Percent().ToDisplayDouble();
        double endBackPct = world.Body.State.ReserveBackPct.Percent().ToDisplayDouble();

        Assert.True(double.IsFinite(endSkinC) && double.IsFinite(endCoreC) && double.IsFinite(endGlycogenPct));
        Assert.True(endSkinC < initialSkinC - 1.0, $"Expected skin temperature to drop in blizzard ({initialSkinC:F2} -> {endSkinC:F2} C).");
        Assert.True(endGlycogenPct < initialGlycogenPct, $"Expected glycogen burn during 40 min blizzard walk ({initialGlycogenPct:F2} -> {endGlycogenPct:F2}%).");
        Assert.True(endLegsPct < initialLegsPct, $"Expected leg reserve drain ({initialLegsPct:F2} -> {endLegsPct:F2}%).");
        Assert.True(endBackPct < initialBackPct, $"Expected back reserve drain under 15 kg pack ({initialBackPct:F2} -> {endBackPct:F2}%).");
        Assert.InRange(endCoreC, 34.0, 39.5);
    }

    [Fact]
    public void MicroShelterVsExposedRidge_ThreeHourBlizzardPreservesCoreTempAndSavesGlycogen()
    {
        var terrain = TestTerrainCache.CreateFastStageA(42);
        var weather = new RockiesWeatherModel(42, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(11.0));
        weather.Override = RockiesWeatherOverride.AlpineBlizzard;

        // Locate a genuine exposed ridge crest (ShelterIndexSxRad < -0.05) and a sheltered lee site.
        Meter ridgeX = Meter.Zero, ridgeZ = Meter.Zero;
        AngleRad bestNegSx = AngleRad.Zero;
        Meter shelterX = Meter.Zero, shelterZ = Meter.Zero;
        AngleRad bestPosSx = AngleRad.Zero;

        for (int z = -3600; z <= 3600; z += 180)
        {
            for (int x = -3600; x <= 3600; x += 180)
            {
                Meter mx = Meter.Create(x);
                Meter mz = Meter.Create(z);
                if (terrain.Hydrology.TrySampleStandingLakeAt(
                        mx, mz, terrain.RawElevationAt(mx, mz), Meter.Zero, out _, out _))
                    continue;

                LocalWindSample ws = RockiesWindField.SampleAt(terrain.RawElevationAt, weather, mx, mz, Fraction.Zero);
                if (ws.ShelterIndexSxRad < bestNegSx)
                {
                    bestNegSx = ws.ShelterIndexSxRad;
                    ridgeX = mx;
                    ridgeZ = mz;
                }
                if (ws.ShelterIndexSxRad > bestPosSx)
                {
                    bestPosSx = ws.ShelterIndexSxRad;
                    shelterX = mx;
                    shelterZ = mz;
                }
            }
        }

        bestNegSx = RockiesWindField.SampleAt(terrain, weather, ridgeX, ridgeZ, Fraction.Zero).ShelterIndexSxRad;
        Assert.False(terrain.WaterAt(ridgeX, ridgeZ).IsSubmerged);
        Assert.False(terrain.WaterAt(shelterX, shelterZ).IsSubmerged);

        Assert.True(bestNegSx < AngleRad.Radians(-0.05), $"Expected exposed ridge crest with Sx < -0.05 rad, got {bestNegSx}.");

        var ridgeCells = new WorldCellStore();
        ridgeCells.GetOrCreateProcedural(terrain, CellCoord.FromWorld(ridgeX, ridgeZ));

        var shelterCells = new WorldCellStore();
        CellCoord shelterCoord = CellCoord.FromWorld(shelterX, shelterZ);
        CellState shelterCell = shelterCells.GetOrCreateProcedural(terrain, shelterCoord);

        // Place dense living conifers, a granite boulder, and a fallen log directly upwind of the sheltered site.
        LocalWindSample shelterAmbient = RockiesWindField.SampleAt(terrain, weather, shelterX, shelterZ, Fraction.Of(0.85));
        double awx = shelterAmbient.WindXMps.Mps().ToDisplayDouble();
        double awz = shelterAmbient.WindZMps.Mps().ToDisplayDouble();
        double awLen = Math.Max(1e-6, Math.Sqrt(awx * awx + awz * awz));
        double ux = awx / awLen;
        double uz = awz / awLen;
        double px = -uz;
        double pz = ux;

        double sx = shelterX.Meters().ToDisplayDouble();
        double sz = shelterZ.Meters().ToDisplayDouble();
        float logYaw = (float)Math.Atan2(-px, -pz);

        shelterCell.Features.Add(new WorldFeature
        {
            Id = "shelter-boulder",
            Kind = FeatureKind.Boulder,
            XMeters = Meter.Create(sx - ux * 2.1),
            ZMeters = Meter.Create(sz - uz * 2.1),
            HeightMeters = Meter.Create(2.4),
            ScaleFrac = Fraction.Of(1.5),
        });
        shelterCell.Features.Add(new WorldFeature
        {
            Id = "shelter-log",
            Kind = FeatureKind.DeadfallLog,
            XMeters = Meter.Create(sx - ux * 1.1),
            ZMeters = Meter.Create(sz - uz * 1.1),
            HeightMeters = Meter.Create(0.85),
            ScaleFrac = Fraction.Of(1.4),
            YawRadians = Fraction.Of(logYaw),
        });
        for (int i = -2; i <= 2; i++)
        {
            shelterCell.Features.Add(new WorldFeature
            {
                Id = $"shelter-conifer-{i}",
                Kind = FeatureKind.ConiferTree,
                XMeters = Meter.Create(sx - ux * 5.0 + px * (i * 2.2)),
                ZMeters = Meter.Create(sz - uz * 5.0 + pz * (i * 2.2)),
                HeightMeters = Meter.Create(14.0),
                ScaleFrac = Fraction.Of(1.1),
                DeadnessFrac = Fraction.Zero,
            });
        }
        shelterCells.Commit(shelterCell);

        var ridgeBody = new Body();
        ridgeBody.State.Clothing.DryInsulationClo = Fraction.Of(1.2);
        var shelterBody = new Body();
        shelterBody.State.Clothing.DryInsulationClo = Fraction.Of(1.2);

        double startGlycogenRidge = ridgeBody.State.Glycogen.StorePct.Percent().ToDisplayDouble();
        double startGlycogenShelter = shelterBody.State.Glycogen.StorePct.Percent().ToDisplayDouble();

        var obstacleScratch = new List<MicroObstacle>(64);
        Meter crouchHeight = Meter.Create(0.65);

        static (MicroShelterSample Micro, EnvironmentState Env) SampleSite(
            TerrainField t,
            RockiesWeatherModel w,
            WorldCellStore cells,
            Meter x,
            Meter z,
            Meter bodyH,
            Fraction canopyShade,
            List<MicroObstacle> scratch)
        {
            t.SampleSite(x, z, out Meter localElev, out _, out _, out _);
            Meter elevAsl = t.Geology.SampleEffectiveAslMeters(localElev);
            (Fraction dhdx, Fraction dhdz) = t.GradientAt(x, z);
            double nx = -dhdx.ToDisplayDouble();
            double ny = 1.0;
            double nz = -dhdz.ToDisplayDouble();
            double invLen = 1.0 / Math.Sqrt(nx * nx + ny * ny + nz * nz);
            Fraction snx = Fraction.Of(nx * invLen), sny = Fraction.Of(ny * invLen), snz = Fraction.Of(nz * invLen);

            LocalWindSample localWind = RockiesWindField.SampleAt(t, w, x, z, canopyShade);
            MicroShelterField.CollectWorldObstacles(t, cells, w, x, z, Meter.Create(28.0), scratch);
            Meter snowDepth = MicroShelterField.ComputeSnowDepthFromSweMeters(w, elevAsl, snx, sny, snz, canopyShade);
            MicroShelterSample micro = MicroShelterField.Evaluate(
                x, localElev + snowDepth, z, bodyH, localWind,
                w.SunDirX, w.SunDirY, w.SunDirZ, scratch, skipTreeCanopyWind: true);

            w.SampleSlopeSolarComponents(snx, sny, snz, elevAsl, out Fraction directW, out Fraction diffuseW, out Fraction globalW);
            Fraction solar = directW * micro.DirectSunTransmitFrac
                + diffuseW * micro.SkyViewFactorFrac
                + globalW * micro.ReflectedSolarGainFrac;
            EnvironmentState baseEnv = w.SampleEnvironmentAt(elevAsl, snx, sny, snz);
            EnvironmentState env = baseEnv with
            {
                WindSpeedMps = micro.EffectiveConvectiveWindMps,
                SolarRadiationWPerM2 = solar,
            };
            return (micro, env);
        }

        double ridgeConvWindSum = 0.0;
        double shelterConvWindSum = 0.0;
        const int steps = 180; // 3 world hours at 1 min steps
        Second stepSec = Second.Create(60.0);
        WorldHours stepHours = WorldHours.Hours(1.0 / 60.0);

        for (int i = 0; i < steps; i++)
        {
            (MicroShelterSample rMicro, EnvironmentState rEnv) = SampleSite(
                terrain, weather, ridgeCells, ridgeX, ridgeZ, crouchHeight, Fraction.Zero, obstacleScratch);
            (MicroShelterSample sMicro, EnvironmentState sEnv) = SampleSite(
                terrain, weather, shelterCells, shelterX, shelterZ, crouchHeight, Fraction.Of(0.85), obstacleScratch);

            ridgeConvWindSum += rMicro.EffectiveConvectiveWindMps.Mps().ToDisplayDouble();
            shelterConvWindSum += sMicro.EffectiveConvectiveWindMps.Mps().ToDisplayDouble();

            var hour = HourOfDay.Hours(weather.HourOfDay.Hours().ToDisplayDouble());
            ridgeBody.Perform(new Stand(), new SimContext { Environment = rEnv, SurfaceName = "snow", HourOfDay = hour }, stepHours);
            shelterBody.Perform(new Stand(), new SimContext { Environment = sEnv, SurfaceName = "snow", HourOfDay = hour }, stepHours);

            weather.Advance(stepSec);
        }

        double ridgeMeanConvWind = ridgeConvWindSum / steps;
        double shelterMeanConvWind = shelterConvWindSum / steps;
        double ridgeDryLossW = ridgeBody.State.Thermal.LastDryHeatLossWatts.W().ToDisplayDouble();
        double shelterDryLossW = shelterBody.State.Thermal.LastDryHeatLossWatts.W().ToDisplayDouble();
        double ridgeShiverW = ridgeBody.State.Thermal.LastShiveringWatts.W().ToDisplayDouble();
        double shelterShiverW = shelterBody.State.Thermal.LastShiveringWatts.W().ToDisplayDouble();
        double ridgeCoreC = ridgeBody.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double shelterCoreC = shelterBody.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double ridgeSkinC = ridgeBody.State.Thermal.SkinTempC.Celsius().ToDisplayDouble();
        double shelterSkinC = shelterBody.State.Thermal.SkinTempC.Celsius().ToDisplayDouble();
        double ridgeGlycogenBurnPct = startGlycogenRidge - ridgeBody.State.Glycogen.StorePct.Percent().ToDisplayDouble();
        double shelterGlycogenBurnPct = startGlycogenShelter - shelterBody.State.Glycogen.StorePct.Percent().ToDisplayDouble();

        Assert.True(shelterMeanConvWind < ridgeMeanConvWind * 0.5,
            $"Expected sheltered effective convective wind ({shelterMeanConvWind:F2} m/s) << exposed ridge ({ridgeMeanConvWind:F2} m/s).");
        Assert.True(shelterDryLossW < ridgeDryLossW,
            $"Expected sheltered dry heat loss ({shelterDryLossW:F1} W) < exposed ridge ({ridgeDryLossW:F1} W).");
        Assert.True(shelterShiverW < ridgeShiverW,
            $"Expected sheltered shivering ({shelterShiverW:F1} W) < exposed ridge ({ridgeShiverW:F1} W).");
        Assert.True(shelterCoreC > ridgeCoreC,
            $"Expected sheltered core temp ({shelterCoreC:F2} C) > exposed ridge ({ridgeCoreC:F2} C).");
        Assert.True(shelterSkinC > ridgeSkinC,
            $"Expected sheltered skin temp ({shelterSkinC:F2} C) > exposed ridge ({ridgeSkinC:F2} C).");
        Assert.True(shelterGlycogenBurnPct < ridgeGlycogenBurnPct,
            $"Expected sheltered glycogen burn ({shelterGlycogenBurnPct:F2}%) < exposed ridge ({ridgeGlycogenBurnPct:F2}%).");
    }

    [Fact]
    public void WatershedSnowmelt_RaisesCreekStageAndScoursWithoutRunawayVelocity()
    {
        TerrainField springField = TestTerrainCache.CreateWithCachedStageB(20260412);
        TerrainField winterField = TestTerrainCache.CreateWithCachedStageB(20260412);
        (double cx, double cz, _) = FindActiveCreekSite(springField);
        Meter mx = Meter.Create(cx);
        Meter mz = Meter.Create(cz);

        var springWeather = new RockiesWeatherModel(seed: 20260412, startDayOfYear: Fraction.Of(100.0), startHourOfDay: HourOfDay.Hours(13.0));
        springWeather.Override = RockiesWeatherOverride.ClearWarm;
        var winterWeather = new RockiesWeatherModel(seed: 20260412, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(2.0));
        winterWeather.Override = RockiesWeatherOverride.FreezingNight;

        Meter elevAsl = springField.Geology.SampleEffectiveAslMeters(springField.ElevationAt(mx, mz));
        springField.DynamicWater.SeasonalFlowScaleFrac = springWeather.SampleRunoffMultiplierFrac(elevAsl);
        springField.DynamicWater.UpdateFocus(mx, mz, Meter.Create(40.0), Meter.Create(72.0));
        springField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(cx - 24.0), Meter.Create(cz - 24.0),
            Meter.Create(cx + 24.0), Meter.Create(cz + 24.0),
            wake: true);
        springField.DynamicWater.AttachWeather(springWeather);
        springField.DynamicWater.LiveWatershedSourcesEnabled = true;
        springField.DynamicWater.LiveDirtCarvingEnabled = true;

        winterField.DynamicWater.SeasonalFlowScaleFrac = winterWeather.SampleRunoffMultiplierFrac(elevAsl);
        winterField.DynamicWater.UpdateFocus(mx, mz, Meter.Create(40.0), Meter.Create(72.0));
        winterField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(cx - 24.0), Meter.Create(cz - 24.0),
            Meter.Create(cx + 24.0), Meter.Create(cz + 24.0),
            wake: true);
        winterField.DynamicWater.AttachWeather(winterWeather);
        winterField.DynamicWater.LiveWatershedSourcesEnabled = true;
        winterField.DynamicWater.LiveDirtCarvingEnabled = true;

        Meter sweProbeRadius = Meter.Create(20.0);
        double springSwe0 = springField.DynamicWater.ComputeSnowSweVolumeInCircleM3(mx, mz, sweProbeRadius).ToDisplayDouble();
        Assert.True(springSwe0 > 0.01, $"Expected spring snowpack SWE > 0.01 m^3 on DOY 135, got {springSwe0:F4}.");

        for (int i = 0; i < 160; i++)
        {
            springWeather.Advance(Second.Create(0.15), TempC.C(6.0));
            winterWeather.Advance(Second.Create(0.15));
            springField.DynamicWater.Step(Second.Create(0.15));
            winterField.DynamicWater.Step(Second.Create(0.15));
        }

        double springSwe1 = springField.DynamicWater.ComputeSnowSweVolumeInCircleM3(mx, mz, sweProbeRadius).ToDisplayDouble();
        DynamicWaterStats springStats = springField.DynamicWater.GetStats();
        DynamicWaterStats winterStats = winterField.DynamicWater.GetStats();
        double springVol = springStats.TotalVolumeM3.ToDisplayDouble();
        double winterVol = winterStats.TotalVolumeM3.ToDisplayDouble();
        double springDepth = springField.WaterAt(mx, mz).WaterDepthMeters.Meters().ToDisplayDouble();
        double winterDepth = winterField.WaterAt(mx, mz).WaterDepthMeters.Meters().ToDisplayDouble();
        double springMaxSpd = springStats.MaxSpeedMps.Mps().ToDisplayDouble();
        double winterMaxSpd = winterStats.MaxSpeedMps.Mps().ToDisplayDouble();

        Assert.True(springSwe1 < springSwe0,
            $"Expected spring snowpack SWE to deplete ({springSwe0:F4} -> {springSwe1:F4} m^3).");
        Assert.True(springVol > winterVol && springDepth > winterDepth,
            $"Expected spring melt creek volume/stage ({springVol:F2} m^3, {springDepth:F3} m) > winter freezing night ({winterVol:F2} m^3, {winterDepth:F3} m).");
        Assert.True(double.IsFinite(springVol) && springVol >= 0.0 && double.IsFinite(winterVol) && winterVol >= 0.0);
        Assert.True(double.IsFinite(springMaxSpd) && springMaxSpd <= 12.01,
            $"Expected spring velocity <= 12 m/s, got {springMaxSpd:F2} m/s.");
        Assert.True(double.IsFinite(winterMaxSpd) && winterMaxSpd <= 12.01,
            $"Expected winter velocity <= 12 m/s, got {winterMaxSpd:F2} m/s.");
    }

    [Fact]
    public void SeasonalIceFreezeThaw_CalmTarnGrowsThickerIceThanFastCreekAndThawsInSpring()
    {
        var tarnField = TestTerrainCache.CreateFastStageA(20260412);
        var creekField = TestTerrainCache.CreateWithCachedStageB(20260412);

        (double creekX, double creekZ, _) = FindActiveCreekSite(creekField, minSpeedMps: 0.55);

        // Excavate and fill a calm mountain tarn basin on dry ground so we compare standing water vs fast creek
        // at identical Rockies winter/spring meteorological forcing.
        Meter tmX = Meter.Create(100.0);
        Meter tmZ = Meter.Create(100.0);
        Meter cmX = Meter.Create(creekX);
        Meter cmZ = Meter.Create(creekZ);

        var tarnWeather = new RockiesWeatherModel(seed: 20260412, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(2.0));
        tarnWeather.Override = RockiesWeatherOverride.FreezingNight;
        var creekWeather = new RockiesWeatherModel(seed: 20260412, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(2.0));
        creekWeather.Override = RockiesWeatherOverride.FreezingNight;

        tarnField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(88.0), Meter.Create(88.0), Meter.Create(112.0), Meter.Create(112.0), wake: true);
        tarnField.DynamicWater.ModifyBed(tmX, tmZ, Meter.Create(7.5), Meter.Create(-2.5));
        double tarnBed = tarnField.ElevationAt(tmX, tmZ).Meters().ToDisplayDouble();
        tarnField.DynamicWater.FillToSurfaceElevation(
            Meter.Create(93.0), Meter.Create(93.0), Meter.Create(107.0), Meter.Create(107.0),
            Meter.Create(tarnBed + 1.10));
        tarnField.DynamicWater.AttachWeather(tarnWeather);
        tarnField.DynamicWater.LiveWatershedSourcesEnabled = true;

        creekField.DynamicWater.UpdateFocus(cmX, cmZ, Meter.Create(32.0), WorldGrid.L3Meters);
        creekField.DynamicWater.AttachWeather(creekWeather);
        creekField.DynamicWater.LiveWatershedSourcesEnabled = true;

        for (int i = 0; i < 300; i++)
        {
            tarnField.DynamicWater.Step(Second.Create(0.15));
            creekField.DynamicWater.Step(Second.Create(0.15));
        }

        double tarnIceWinterM = tarnField.DynamicWater.SampleIceThicknessMeters(tmX, tmZ).Meters().ToDisplayDouble();
        double creekIceWinterM = creekField.DynamicWater.SampleIceThicknessMeters(cmX, cmZ).Meters().ToDisplayDouble();

        Assert.True(tarnIceWinterM > 0.05 && tarnIceWinterM > creekIceWinterM,
            $"Expected calm natural tarn/lake ice ({tarnIceWinterM:F4} m) > fast creek ice ({creekIceWinterM:F4} m).");

        // Advance tarn weather into warm sunny spring midday (DOY 140) and step thaw.
        tarnWeather.Override = RockiesWeatherOverride.ClearWarm;
        tarnWeather.Advance(Second.Create(120.0 * 86400.0 + 11.0 * 3600.0), TempC.C(6.0));
        for (int i = 0; i < 400; i++)
            tarnField.DynamicWater.Step(Second.Create(0.15));

        double tarnIceSpringM = tarnField.DynamicWater.SampleIceThicknessMeters(tmX, tmZ).Meters().ToDisplayDouble();
        Assert.True(tarnIceSpringM < tarnIceWinterM,
            $"Expected spring thaw to reduce tarn ice ({tarnIceWinterM:F4} -> {tarnIceSpringM:F4} m).");

        DynamicWaterStats tarnStats = tarnField.DynamicWater.GetStats();
        DynamicWaterStats creekStats = creekField.DynamicWater.GetStats();
        Assert.True(double.IsFinite(tarnStats.MaxSpeedMps.Mps().ToDisplayDouble()) && tarnStats.MaxSpeedMps.Mps().ToDisplayDouble() <= 12.01);
        Assert.True(double.IsFinite(creekStats.MaxSpeedMps.Mps().ToDisplayDouble()) && creekStats.MaxSpeedMps.Mps().ToDisplayDouble() <= 12.01);
        Assert.True(double.IsFinite(tarnStats.MaxFroudeNumber.Number().ToDisplayDouble()) && double.IsFinite(creekStats.MaxFroudeNumber.Number().ToDisplayDouble()));
        Assert.True(tarnField.WaterAt(tmX, tmZ).WaterDepthMeters >= Meter.Zero);
        Assert.True(creekField.WaterAt(cmX, cmZ).WaterDepthMeters >= Meter.Zero);
    }
}
