using System.Diagnostics;

namespace MikeSurvival.Model.Tests;

public sealed class SharedHydrologyTerrainFixture
{
    public TerrainField Field { get; } = new TerrainField(20260412);
}

public class HydrologyFieldTests : IClassFixture<SharedHydrologyTerrainFixture>
{
    private readonly SharedHydrologyTerrainFixture _fixture;
    public HydrologyFieldTests(SharedHydrologyTerrainFixture fixture) => _fixture = fixture;
    private TerrainField SharedField => _fixture.Field;

    [Fact]
    public void StreamsCarveRecessedBedsAndStayMonotonicDownhill()
    {
        TerrainField field = SharedField;
        int checkedStreams = 0;
        int monotonicDownhill = 0;

        for (int x = -1400; x <= 1400; x += 16)
        {
            for (int z = -1400; z <= 1400; z += 16)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                WaterSample w = field.WaterAt(xm, zm);
                if (w.Kind is not (WaterKind.Rill or WaterKind.Creek or WaterKind.River))
                    continue;

                double rawY = field.RawElevationAt(xm, zm).Meters().ToDisplayDouble();
                double carvedY = field.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                double waterY = w.WaterSurfaceMeters.Meters().ToDisplayDouble();
                double depth = w.WaterDepthMeters.Meters().ToDisplayDouble();

                Assert.True(depth > 0.0, "Submerged stream sample must have positive depth.");
                Assert.True(carvedY <= rawY + 0.50, "Submerged stream bed should not aggrade above raw terrain by more than 0.50 m.");
                Assert.True(carvedY <= waterY + 1e-4, "Submerged stream bed must sit at or below water surface.");
                Assert.True(Math.Abs((waterY - carvedY) - depth) < 0.05,
                    $"WaterSurface ({waterY:0.00}) - CarvedBed ({carvedY:0.00}) should match Depth ({depth:0.00}).");
                Assert.True(w.CurrentSpeedMps > SpeedMps.Zero, "Flowing stream must have positive current speed.");
                Assert.True(double.IsFinite(rawY));

                double fx = w.FlowDirX.ToDisplayDouble();
                double fz = w.FlowDirZ.ToDisplayDouble();
                double flen = Math.Sqrt(fx * fx + fz * fz);
                if (flen > 0.5)
                {
                    WaterSample ahead = field.WaterAt(Meter.Create(x + fx * 3.0), Meter.Create(z + fz * 3.0));
                    if (ahead.IsSubmerged)
                    {
                        checkedStreams++;
                        if (ahead.WaterSurfaceMeters.Meters().ToDisplayDouble() <= waterY + 0.15)
                            monotonicDownhill++;
                    }
                }
            }
        }

        Assert.True(checkedStreams > 5, $"Expected > 5 connected flowing stream samples, got {checkedStreams}.");
        Assert.True(monotonicDownhill >= checkedStreams * 0.90,
            $"Expected >= 90% downhill water surface continuity along FlowDir ({monotonicDownhill}/{checkedStreams}).");
    }

    [Fact]
    public void LakesAndTarnsSitLevelWithinTheirBasinAndStayAboveBed()
    {
        TerrainField field = SharedField;
        int basinSamples = 0;

        for (int x = -1400; x <= 1400; x += 24)
        {
            for (int z = -1400; z <= 1400; z += 24)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                WaterSample w = field.WaterAt(xm, zm);
                if (w.Kind is not (WaterKind.Tarn or WaterKind.Lake))
                    continue;

                basinSamples++;
                double bedY = field.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                double surfY = w.WaterSurfaceMeters.Meters().ToDisplayDouble();
                Assert.True(surfY > bedY, "Lake surface must sit strictly above submerged basin bed.");
                Assert.True(surfY - bedY <= 15.0,
                    $"Hanging water sheet at ({x},{z}): surface {surfY:0.1} m vs bed {bedY:0.1} m.");
                Assert.True(w.WetnessFrac == Fraction.One, "Submerged lake cell must report full wetness.");
            }
        }

        Assert.True(basinSamples > 0, "Expected at least one submerged lake/tarn sample in the 2.8 km window.");
    }

    [Fact]
    public void HydrologyIsDeterministicAndSolvesMacroTileQuickly()
    {
        var fieldA = new TerrainField(20260412);
        var fieldB = new TerrainField(20260412);

        // Warm JIT on tile (0, 0), then time a fresh 3 km × 3 km macro-tile solve at (1, 0).
        WaterSample sA = fieldA.WaterAt(Meter.Create(120.0), Meter.Create(-240.0));
        WaterSample sB = fieldB.WaterAt(Meter.Create(120.0), Meter.Create(-240.0));

        var sw = Stopwatch.StartNew();
        _ = fieldA.WaterAt(Meter.Create(3400.0), Meter.Create(200.0));
        sw.Stop();

        Assert.Equal(sA.Kind, sB.Kind);
        Assert.Equal(sA.WaterSurfaceMeters, sB.WaterSurfaceMeters);
        Assert.Equal(sA.WaterDepthMeters, sB.WaterDepthMeters);
        Assert.Equal(sA.DischargeM3PerSec, sB.DischargeM3PerSec);
        Assert.Equal(2, fieldA.Hydrology.CachedTileCount);
        Assert.True(sw.ElapsedMilliseconds < 1000,
            $"Single 3 km × 3 km hydrology + local erosion solve took {sw.ElapsedMilliseconds} ms (expected < 1000 ms).");
    }

    [Fact]
    public void ProceduralForestStandsNeverPlaceTreesInsideSubmergedWater()
    {
        TerrainField field = SharedField;
        var store = new WorldChunkStore();
        int checkedChunks = 0;

        for (int cx = -6; cx <= 6 && checkedChunks < 12; cx++)
        {
            for (int cz = -6; cz <= 6 && checkedChunks < 12; cz++)
            {
                var coord = new ChunkCoord(cx, cz);
                (Meter ox, Meter oz) = coord.CenterMeters();
                // Pick chunks that actually contain surface water.
                bool hasWater = false;
                for (int dx = -24; dx <= 24 && !hasWater; dx += 8)
                    for (int dz = -24; dz <= 24 && !hasWater; dz += 8)
                        if (field.WaterAt(Meter.Create(ox.Meters().ToDisplayDouble() + dx), Meter.Create(oz.Meters().ToDisplayDouble() + dz)).IsSubmerged)
                            hasWater = true;

                if (!hasWater) continue;
                checkedChunks++;
                ChunkState chunk = store.GetOrCreateProcedural(field, coord);
                foreach (WorldFeature f in chunk.Features)
                {
                    if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                    {
                        WaterSample w = field.WaterAt(f.XMeters, f.ZMeters);
                        Assert.False(w.IsSubmerged,
                            $"Tree {f.Id} spawned submerged in {w.Kind} (depth {w.WaterDepthMeters}).");
                    }
                }
            }
        }

        Assert.True(checkedChunks > 0, "Expected at least one procedural chunk containing hydrology water.");
    }

    [Fact]
    public void SteeperReachesFlowFasterAndRaiseFroudeNumberByManningContinuity()
    {
        TerrainField field = SharedField;
        var gentleSpeeds = new List<double>();
        var steepSpeeds = new List<double>();
        var gentleMatchedSpeeds = new List<double>();
        var steepMatchedSpeeds = new List<double>();
        var gentleFroude = new List<double>();
        var steepFroude = new List<double>();

        for (int x = -1200; x <= 1200; x += 12)
        {
            for (int z = -1200; z <= 1200; z += 12)
            {
                WaterSample w = field.WaterAt(Meter.Create(x), Meter.Create(z));
                if (w.Kind is not (WaterKind.Rill or WaterKind.Creek or WaterKind.River)) continue;
                double slope = w.SlopeFrac.RiseOverRun().ToDisplayDouble();
                double speed = w.CurrentSpeedMps.Mps().ToDisplayDouble();
                double fr = w.FroudeNumber.Number().ToDisplayDouble();
                double q = w.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();
                bool matchedOrder = q >= 0.02 && q <= 0.18;
                if (slope < 0.025)
                {
                    gentleSpeeds.Add(speed);
                    gentleFroude.Add(fr);
                    if (matchedOrder) gentleMatchedSpeeds.Add(speed);
                }
                else if (slope > 0.12)
                {
                    steepSpeeds.Add(speed);
                    steepFroude.Add(fr);
                    if (matchedOrder) steepMatchedSpeeds.Add(speed);
                }
            }
        }

        Assert.True(gentleSpeeds.Count > 5 && steepSpeeds.Count > 5,
            $"Expected both gentle ({gentleSpeeds.Count}) and steep ({steepSpeeds.Count}) stream reaches.");
        Assert.True(gentleMatchedSpeeds.Count > 5 && steepMatchedSpeeds.Count > 5,
            $"Expected matched-order gentle ({gentleMatchedSpeeds.Count}) and steep ({steepMatchedSpeeds.Count}) reaches.");
        double avgGentleV = 0, avgSteepV = 0, avgGentleFr = 0, avgSteepFr = 0, avgGentleMatchedV = 0, avgSteepMatchedV = 0;
        foreach (double v in gentleSpeeds) avgGentleV += v; avgGentleV /= gentleSpeeds.Count;
        foreach (double v in steepSpeeds) avgSteepV += v; avgSteepV /= steepSpeeds.Count;
        foreach (double f in gentleFroude) avgGentleFr += f; avgGentleFr /= gentleFroude.Count;
        foreach (double f in steepFroude) avgSteepFr += f; avgSteepFr /= steepFroude.Count;
        foreach (double v in gentleMatchedSpeeds) avgGentleMatchedV += v; avgGentleMatchedV /= gentleMatchedSpeeds.Count;
        foreach (double v in steepMatchedSpeeds) avgSteepMatchedV += v; avgSteepMatchedV /= steepMatchedSpeeds.Count;

        // Matched-order steep reaches rush >= 1.5x faster than gentle glides (Rickenmann & Recking 2011),
        // and unstratified steep pitches still outpace gentle trunk glides (Leopold & Maddock 1953).
        Assert.True(avgSteepV > avgGentleV,
            $"Steep pitches ({avgSteepV:0.00} m/s) should flow faster than gentle glides ({avgGentleV:0.00} m/s).");
        Assert.True(avgSteepMatchedV > avgGentleMatchedV * 1.5,
            $"Matched-order steep pitches ({avgSteepMatchedV:0.00} m/s) should rush >= 1.5x faster than gentle glides ({avgGentleMatchedV:0.00} m/s).");
        Assert.True(avgSteepFr > avgGentleFr * 1.6 && avgSteepFr > 0.70,
            $"Steep pitches should produce high-Froude whitewater turbulence (steep Fr={avgSteepFr:0.00} vs gentle Fr={avgGentleFr:0.00}).");
    }

    [Fact]
    public void ElevationAndWaterAreContinuousAcrossBucketBoundaries()
    {
        TerrainField field = SharedField;
        double maxJumpM = 0.0;
        string worstDesc = "";

        // Check x = -256 (z in [-180, -120]) and z = -128 (x in [-280, -220]) — exact 64 m bucket & chunk borders.
        for (double z = -180.0; z <= -120.0; z += 0.5)
        {
            double eL = field.ElevationAt(Meter.Create(-256.05), Meter.Create(z)).Meters().ToDisplayDouble();
            double eR = field.ElevationAt(Meter.Create(-255.95), Meter.Create(z)).Meters().ToDisplayDouble();
            double diff = Math.Abs(eR - eL);
            if (diff > maxJumpM)
            {
                maxJumpM = diff;
                WaterSample wL = field.WaterAt(Meter.Create(-256.05), Meter.Create(z));
                WaterSample wR = field.WaterAt(Meter.Create(-255.95), Meter.Create(z));
                worstDesc = $"x=-256 z={z:0.0}: eL={eL:0.000} (carve={wL.BedCarveMeters.Meters().ToDisplayDouble():0.000},sub={wL.IsSubmerged}) vs eR={eR:0.000} (carve={wR.BedCarveMeters.Meters().ToDisplayDouble():0.000},sub={wR.IsSubmerged})";
            }
        }
        for (double x = -280.0; x <= -220.0; x += 0.5)
        {
            double eU = field.ElevationAt(Meter.Create(x), Meter.Create(-128.05)).Meters().ToDisplayDouble();
            double eD = field.ElevationAt(Meter.Create(x), Meter.Create(-127.95)).Meters().ToDisplayDouble();
            double diff = Math.Abs(eD - eU);
            if (diff > maxJumpM)
            {
                maxJumpM = diff;
                WaterSample wU = field.WaterAt(Meter.Create(x), Meter.Create(-128.05));
                WaterSample wD = field.WaterAt(Meter.Create(x), Meter.Create(-127.95));
                worstDesc = $"z=-128 x={x:0.0}: eU={eU:0.000} (carve={wU.BedCarveMeters.Meters().ToDisplayDouble():0.000},sub={wU.IsSubmerged}) vs eD={eD:0.000} (carve={wD.BedCarveMeters.Meters().ToDisplayDouble():0.000},sub={wD.IsSubmerged})";
            }
        }

        Assert.True(maxJumpM < 0.25, $"Discontinuity across 64 m bucket border: {maxJumpM:0.000} m at {worstDesc}");
    }

    [Fact]
    public void OpenChannelHydraulicsGuardsInvalidUnitsAndConservesContinuityAcrossSlopes()
    {
        // Typed unit guards must reject NaN, infinity, and negative/non-positive invalid inputs.
        Assert.Throws<ArgumentOutOfRangeException>(() => Fraction.Of(-1.0).Sqrt());
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelSlope.Ratio(-0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelSlope.Ratio(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ManningRoughness.Of(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ManningRoughness.Of(-0.04));
        Assert.Throws<ArgumentOutOfRangeException>(() => FroudeNumber.From(SpeedMps.Zero, Meter.Create(-0.5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => FroudeNumber.From(SpeedMps.Zero, Meter.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(-1.0), Meter.Create(0.5), SpeedMps.Mps(Fraction.One)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(1.0), Meter.Create(-0.5), SpeedMps.Mps(Fraction.One)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(1.0), Meter.Create(0.5), SpeedMps.Mps(Fraction.Of(-0.5))));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(double.PositiveInfinity), Meter.Create(0.5), SpeedMps.Mps(Fraction.One)));

        double[] discharges = { 0.010, 0.015, 0.032, 0.08, 0.15, 0.35, 0.80, 2.5, 10.0, 25.0 };
        double[] slopes = { 0.0005, 0.002, 0.005, 0.02, 0.08, 0.25, 0.60 };

        foreach (double qVal in discharges)
        {
            DischargeM3PerSec q = DischargeM3PerSec.M3PerSec(qVal);
            SpeedMps prevSpeed = SpeedMps.Zero;
            FroudeNumber prevFroude = FroudeNumber.Zero;

            foreach (double sVal in slopes)
            {
                HydrologyField.SolveOpenChannelHydraulics(
                    q, ChannelSlope.Ratio(sVal),
                    out Meter width, out Meter meanDepth, out Meter centerDepth,
                    out SpeedMps speed, out ManningRoughness roughness, out FroudeNumber froude);

                DischargeM3PerSec qReconstructed = DischargeM3PerSec.FromContinuity(width, meanDepth, speed);
                double relErr = Math.Abs(qReconstructed.CubicMetersPerSec().ToDisplayDouble() - qVal) / qVal;
                double frVal = froude.Number().ToDisplayDouble();

                Assert.True(relErr < 0.001,
                    $"Continuity error {relErr:P4} at Q={qVal} m^3/s, S={sVal:P2} (W={width}, D={meanDepth}, V={speed}).");
                Assert.True(centerDepth == meanDepth * Fraction.Of(1.5));
                Assert.True(roughness > ManningRoughness.Of(0.008) && roughness < ManningRoughness.Of(0.35),
                    $"Manning roughness {roughness} out of range at Q={qVal}, S={sVal:P2}.");
                Assert.True(frVal > 0.0 && double.IsFinite(frVal));
                if (sVal <= 0.005)
                    Assert.True(frVal < 0.85, $"Gentle glide S={sVal:P2} should stay subcritical (got Fr={frVal:0.00}).");
                Assert.True(speed >= prevSpeed, $"Steeper slope S={sVal:P2} lowered speed ({speed} vs {prevSpeed}).");
                Assert.True(froude >= prevFroude, $"Steeper slope S={sVal:P2} lowered Froude ({froude} vs {prevFroude}).");

                prevSpeed = speed;
                prevFroude = froude;
            }
        }
    }

    [Fact]
    public void EmittedStreamsStaySubmergedWithoutUndergroundTunnels()
    {
        TerrainField field = SharedField;

        // Check known valley-floor audit coordinates explicitly.
        (double X, double Z)[] auditCoords =
        {
            (-285.0, -207.0),
            (-289.0, -217.0),
            (-406.0, -322.0),
            (-409.0, -322.0),
        };
        foreach ((double ax, double az) in auditCoords)
        {
            WaterSample w = field.WaterAt(Meter.Create(ax), Meter.Create(az));
            Assert.False(
                w.WetnessFrac > Fraction.Of(0.5) && !w.IsSubmerged && w.BedCarveMeters > Meter.Create(0.4),
                $"Dry carved wet trench at ({ax:0},{az:0}): carve={w.BedCarveMeters}, wet={w.WetnessFrac}, kind={w.Kind}.");
        }

        // Dense grid sweep across tile (0, 0): zero dry carved wet trenches.
        int dryCarvedWetCount = 0;
        for (int x = -1400; x <= 1400; x += 10)
        {
            for (int z = -1400; z <= 1400; z += 10)
            {
                WaterSample w = field.WaterAt(Meter.Create(x), Meter.Create(z));
                if (w.WetnessFrac > Fraction.Of(0.5) && !w.IsSubmerged && w.BedCarveMeters > Meter.Create(0.4))
                    dryCarvedWetCount++;
            }
        }
        Assert.Equal(0, dryCarvedWetCount);

        // Verify > 95% of all emitted stream centerline points in tile (0, 0) are submerged on surface water.
        IReadOnlyList<(Meter XMeters, Meter ZMeters)> centerlines = field.Hydrology.SampleSegmentCenterlinesInTile(0, 0);
        Assert.True(centerlines.Count > 200, $"Expected > 200 emitted stream centerline points, got {centerlines.Count}.");

        int submergedCount = 0;
        for (int i = 0; i < centerlines.Count; i++)
        {
            WaterSample w = field.WaterAt(centerlines[i].XMeters, centerlines[i].ZMeters);
            if (w.IsSubmerged)
                submergedCount++;
        }

        double submergedFrac = (double)submergedCount / centerlines.Count;
        Assert.True(submergedFrac > 0.95,
            $"Expected > 95% of emitted stream centerline points submerged, got {submergedCount}/{centerlines.Count} ({submergedFrac:P1}).");
    }

    [Fact]
    public void MacroTileSeamsHaveNoVanishingLakesOrWaterCliffs()
    {
        TerrainField field = SharedField;
        int vanishingDeepLakes = 0;
        double maxWaterCliff = 0.0;
        double maxCarveStep = 0.0;
        string worstCliff = "";
        string worstCarve = "";

        void CheckPair(double x1, double z1, double x2, double z2)
        {
            WaterSample w1 = field.WaterAt(Meter.Create(x1), Meter.Create(z1));
            WaterSample w2 = field.WaterAt(Meter.Create(x2), Meter.Create(z2));

            if (w1.IsSubmerged != w2.IsSubmerged)
            {
                WaterSample sub = w1.IsSubmerged ? w1 : w2;
                if (sub.Kind is WaterKind.Lake or WaterKind.Tarn
                    && sub.WaterDepthMeters.Meters().ToDisplayDouble() > 0.5)
                {
                    vanishingDeepLakes++;
                }
            }

            if (w1.IsSubmerged && w2.IsSubmerged)
            {
                double cliff = Math.Abs(
                    w1.WaterSurfaceMeters.Meters().ToDisplayDouble()
                    - w2.WaterSurfaceMeters.Meters().ToDisplayDouble());
                if (cliff > maxWaterCliff)
                {
                    maxWaterCliff = cliff;
                    worstCliff = $"({x1:0.00},{z1:0.00}) {w1.Kind}->{w2.Kind}";
                }
            }

            double c1 = w1.BedCarveMeters.Meters().ToDisplayDouble();
            double c2 = w2.BedCarveMeters.Meters().ToDisplayDouble();
            double cDiff = Math.Abs(c1 - c2);
            if (cDiff > maxCarveStep)
            {
                maxCarveStep = cDiff;
                worstCarve = $"({x1:0.00},{z1:0.00}) {c1:0.000}->{c2:0.000}";
            }
        }

        // Sweep all 4 borders of tile (0, 0): x = ±1536, z = ±1536.
        for (double s = -1534.0; s <= 1534.0; s += 4.0)
        {
            CheckPair(1535.98, s, 1536.02, s);
            CheckPair(-1536.02, s, -1535.98, s);
            CheckPair(s, 1535.98, s, 1536.02);
            CheckPair(s, -1536.02, s, -1535.98);
        }

        Assert.Equal(0, vanishingDeepLakes);
        Assert.True(maxWaterCliff < 0.5,
            $"Macro-tile seam water cliff {maxWaterCliff:0.000} m exceeded 0.5 m at {worstCliff}.");
        Assert.True(maxCarveStep < 0.25,
            $"Macro-tile seam carve step {maxCarveStep:0.000} m exceeded 0.25 m at {worstCarve}.");
    }

    [Fact]
    public void FullTileHasNoHangingAlpineTarnWalls()
    {
        TerrainField field = SharedField;
        int[] odx = { 2, -2, 0, 0 };
        int[] odz = { 0, 0, 2, -2 };
        (int Tx, int Tz)[] tiles = { (0, 0), (1, 0), (-1, 0) };

        foreach ((int tx, int tz) in tiles)
        {
            // Pre-build tile cleanly before parallel sweep.
            double cx = tx * 3072.0;
            double cz = tz * 3072.0;
            _ = field.WaterAt(Meter.Create(cx), Meter.Create(cz));

            int hangingWalls = 0;
            double maxHang = 0.0;
            double worstX = 0.0, worstZ = 0.0;
            object sync = new object();

            int startX = (int)cx - 1520;
            int endX = (int)cx + 1520;
            int startZ = (int)cz - 1520;
            int endZ = (int)cz + 1520;
            int stepsX = (endX - startX) / 4 + 1;

            System.Threading.Tasks.Parallel.For(0, stepsX, ix =>
            {
                int x = startX + ix * 4;
                int localWalls = 0;
                double localMax = 0.0;
                double localWx = 0.0, localWz = 0.0;

                for (int z = startZ; z <= endZ; z += 4)
                {
                    WaterSample w = field.WaterAt(Meter.Create(x), Meter.Create(z));
                    if (w.Kind is not (WaterKind.Tarn or WaterKind.Lake))
                        continue;
                    double wy = w.WaterSurfaceMeters.Meters().ToDisplayDouble();
                    for (int k = 0; k < 4; k++)
                    {
                        Meter nx = Meter.Create(x + odx[k]);
                        Meter nz = Meter.Create(z + odz[k]);
                        WaterSample wn = field.WaterAt(nx, nz);
                        if (!wn.IsSubmerged)
                        {
                            double dryY = field.ElevationAt(nx, nz).Meters().ToDisplayDouble();
                            double hang = wy - dryY;
                            if (hang > 0.5)
                            {
                                localWalls++;
                                if (hang > localMax)
                                {
                                    localMax = hang;
                                    localWx = x;
                                    localWz = z;
                                }
                            }
                        }
                    }
                }

                if (localWalls > 0)
                {
                    lock (sync)
                    {
                        hangingWalls += localWalls;
                        if (localMax > maxHang)
                        {
                            maxHang = localMax;
                            worstX = localWx;
                            worstZ = localWz;
                        }
                    }
                }
            });

            Assert.True(hangingWalls == 0,
                $"Found {hangingWalls} hanging lake/tarn wall samples > 0.5 m across tile ({tx},{tz}); worst {maxHang:0.00} m at ({worstX:0},{worstZ:0}).");
        }
    }

    [Fact]
    public void TileZeroHasRealRiversAndContinuousStreamTerminations()
    {
        TerrainField field = SharedField;

        void AssertTileContinuity(int tx, int tz)
        {
            double cx = tx * 3072.0;
            double cz = tz * 3072.0;
            var segs = new List<StreamReachSegment>();
            field.Hydrology.CollectStreamSegmentsInBounds(
                Meter.Create(cx - 1500.0), Meter.Create(cz - 1500.0),
                Meter.Create(cx + 1500.0), Meter.Create(cz + 1500.0),
                segs);

            Assert.True(segs.Count > 500, $"Expected rich stream network in tile ({tx},{tz}), got {segs.Count} segments.");

            var starts = new HashSet<(int, int)>();
            int riverSegs = 0;
            double maxSegQ = 0.0;
            for (int i = 0; i < segs.Count; i++)
            {
                StreamReachSegment s = segs[i];
                double qv = s.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble();
                if (qv > maxSegQ) maxSegQ = qv;
                if (s.Kind == WaterKind.River) riverSegs++;
                starts.Add((
                    (int)Math.Round(s.StartXMeters.Meters().ToDisplayDouble() * 4.0),
                    (int)Math.Round(s.StartZMeters.Meters().ToDisplayDouble() * 4.0)));
            }

            int totalTerms = 0;
            int dryTerms = 0;
            int borderDry = 0;
            int hasDownstreamWithin8 = 0;
            var drySamples = new List<string>(4);
            var chainLengths = new List<double>();
            for (int i = 0; i < segs.Count; i++)
            {
                StreamReachSegment s = segs[i];
                double ex = s.EndXMeters.Meters().ToDisplayDouble();
                double ez = s.EndZMeters.Meters().ToDisplayDouble();
                var eKey = ((int)Math.Round(ex * 4.0), (int)Math.Round(ez * 4.0));
                if (starts.Contains(eKey))
                    continue;

                totalTerms++;
                chainLengths.Add(s.EndChainDistMeters.Meters().ToDisplayDouble());
                if (Math.Abs(ex - cx) <= 1470.0 && Math.Abs(ez - cz) <= 1470.0)
                {
                    WaterSample wEnd = field.WaterAt(Meter.Create(ex), Meter.Create(ez));
                    if (wEnd.Kind is not (WaterKind.Lake or WaterKind.Tarn))
                    {
                        dryTerms++;
                        double modX = ((ex % 64.0) + 64.0) % 64.0;
                        double modZ = ((ez % 64.0) + 64.0) % 64.0;
                        if (modX <= 2.5 || modX >= 61.5 || modZ <= 2.5 || modZ >= 61.5) borderDry++;
                        double bestDownD2 = 8.5 * 8.5;
                        for (int k = 0; k < segs.Count; k++)
                        {
                            if (k == i) continue;
                            double kx = segs[k].StartXMeters.Meters().ToDisplayDouble();
                            double kz = segs[k].StartZMeters.Meters().ToDisplayDouble();
                            if (kx == s.StartXMeters.Meters().ToDisplayDouble() && kz == s.StartZMeters.Meters().ToDisplayDouble()) continue;
                            if (segs[k].StartWaterSurfaceMeters.Meters().ToDisplayDouble() > s.EndWaterSurfaceMeters.Meters().ToDisplayDouble() + 0.5) continue;
                            double d2 = (kx - ex) * (kx - ex) + (kz - ez) * (kz - ez);
                            if (d2 < bestDownD2) bestDownD2 = d2;
                        }
                        if (bestDownD2 < 8.5 * 8.5) hasDownstreamWithin8++;
                        if (drySamples.Count < 4)
                        {
                            double minCrossD2 = 1e9;
                            string crossDesc = "none";
                            for (int k = 0; k < segs.Count; k++)
                            {
                                if (k == i) continue;
                                double kx = segs[k].StartXMeters.Meters().ToDisplayDouble();
                                double kz = segs[k].StartZMeters.Meters().ToDisplayDouble();
                                double d2 = (kx - ex) * (kx - ex) + (kz - ez) * (kz - ez);
                                if (d2 < minCrossD2 && (kx != s.StartXMeters.Meters().ToDisplayDouble() || kz != s.StartZMeters.Meters().ToDisplayDouble()))
                                {
                                    minCrossD2 = d2;
                                    double wy0 = segs[k].StartWaterSurfaceMeters.Meters().ToDisplayDouble();
                                    double wyE = s.EndWaterSurfaceMeters.Meters().ToDisplayDouble();
                                    crossDesc = $"({kx:F1},{kz:F1}) d={Math.Sqrt(d2):F2} dWy={wy0 - wyE:F2}";
                                }
                            }
                            drySamples.Add($"({ex:F1},{ez:F1} q={s.DischargeM3PerSec:F3} near={crossDesc})");
                        }
                    }
                }
            }

            Assert.True(riverSegs > 0, $"Expected real WaterKind.River reaches in tile ({tx},{tz}), got {riverSegs} (maxQ={maxSegQ:0.000} m^3/s, totalSegs={segs.Count}).");
            Assert.True(totalTerms > 0, $"Expected stream terminations in tile ({tx},{tz}).");
            double dryFrac = (double)dryTerms / totalTerms;
            Assert.True(dryFrac < 0.05,
                $"Tile ({tx},{tz}) had {dryTerms}/{totalTerms} ({dryFrac:P1}) abrupt dry-land terminations (border={borderDry}, near8.5={hasDownstreamWithin8}). Samples: {string.Join("; ", drySamples)}");

            chainLengths.Sort();
            double medianChain = chainLengths[chainLengths.Count / 2];
            Assert.True(medianChain >= 120.0,
                $"Tile ({tx},{tz}) median stream chain length was {medianChain:0.0} m (expected >= 120 m).");
        }

        AssertTileContinuity(0, 0);
        AssertTileContinuity(1, 0);

        // Also verify WaterAt reports real WaterKind.River directly inside tile (0, 0).
        int riverSamples = 0;
        for (int x = -1400; x <= 1400; x += 12)
        {
            for (int z = -1400; z <= 1400; z += 12)
            {
                if (field.WaterAt(Meter.Create(x), Meter.Create(z)).Kind == WaterKind.River)
                    riverSamples++;
            }
        }
        Assert.True(riverSamples > 20, $"Expected > 20 WaterKind.River samples in tile (0,0), got {riverSamples}.");
    }

    [Fact]
    public void StreamsNeitherFloatAboveTerrainNorCarveDeepSlotChasms()
    {
        TerrainField field = SharedField;

        // Explicit audit coordinate check (real 3,000-yr Holocene incision).
        WaterSample spot = field.WaterAt(Meter.Create(867.0), Meter.Create(-36.0));
        Assert.True(spot.BedCarveMeters.Meters().ToDisplayDouble() <= 2.4,
            $"Audit coordinate (867,-36) carved {spot.BedCarveMeters} > 2.4 m.");

        double maxFloat = 0.0;
        double maxCarve = 0.0;
        int dryCarvedBelowWater = 0;
        double floatX = 0.0, floatZ = 0.0, carveX = 0.0, carveZ = 0.0;

        for (int x = -1200; x <= 1200; x += 6)
        {
            for (int z = -1200; z <= 1200; z += 6)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                WaterSample w = field.WaterAt(xm, zm);
                double ground = field.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                double carve = w.BedCarveMeters.Meters().ToDisplayDouble();
                if (carve > maxCarve)
                {
                    maxCarve = carve;
                    carveX = x;
                    carveZ = z;
                }

                if (w.Kind is WaterKind.Rill or WaterKind.Creek or WaterKind.River)
                {
                    double rawPlusMacro = (field.RawElevationAt(xm, zm) + field.SampleMacroCarveOffsetMeters(xm, zm)).Meters().ToDisplayDouble();
                    double fl = w.WaterSurfaceMeters.Meters().ToDisplayDouble() - rawPlusMacro;
                    if (fl > maxFloat)
                    {
                        maxFloat = fl;
                        floatX = x;
                        floatZ = z;
                    }
                }
                else if (carve > 0.35 && w.Kind == WaterKind.None)
                {
                    double wy = w.WaterSurfaceMeters.Meters().ToDisplayDouble();
                    if (wy > ground + 0.05)
                        dryCarvedBelowWater++;
                }
            }
        }

        Assert.True(maxFloat <= 0.35,
            $"Stream floated {maxFloat:0.00} m above eroded bed + depth at ({floatX:0},{floatZ:0}) (expected <= 0.35 m).");
        Assert.True(maxCarve <= 5.0,
            $"Stream bed carve reached {maxCarve:0.00} m at ({carveX:0},{carveZ:0}) (expected <= 5.0 m).");
        Assert.Equal(0, dryCarvedBelowWater);
    }

    [Fact]
    public void CollectStreamSegmentsAndFindNearestStreamWorkAccurately()
    {
        TerrainField field = SharedField;

        // 1. Collect across a 300 m × 300 m window straddling macro-tile seam x = +1536 (verifies cross-tile dedup).
        var seamSegs = new List<StreamReachSegment>();
        field.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(1386.0), Meter.Create(-400.0),
            Meter.Create(1686.0), Meter.Create(400.0),
            seamSegs);

        Assert.True(seamSegs.Count > 20, $"Expected stream segments straddling x=+1536, got {seamSegs.Count}.");

        var seenKeys = new HashSet<(int, int, int, int)>();
        var endChainByPos = new Dictionary<(int, int), double>();
        int continuousChainMatches = 0;

        for (int i = 0; i < seamSegs.Count; i++)
        {
            StreamReachSegment s = seamSegs[i];
            double sx = s.StartXMeters.Meters().ToDisplayDouble();
            double sz = s.StartZMeters.Meters().ToDisplayDouble();
            double ex = s.EndXMeters.Meters().ToDisplayDouble();
            double ez = s.EndZMeters.Meters().ToDisplayDouble();

            var key = ((int)Math.Round(sx * 4.0), (int)Math.Round(sz * 4.0),
                       (int)Math.Round(ex * 4.0), (int)Math.Round(ez * 4.0));
            Assert.True(seenKeys.Add(key), $"Duplicate stream segment returned across buckets/tiles: {key}.");

            Assert.True(s.Kind is WaterKind.Rill or WaterKind.Creek or WaterKind.River);
            Assert.True(s.StartWidthMeters > Meter.Zero && s.EndWidthMeters > Meter.Zero);
            Assert.True(s.StartMeanDepthMeters > Meter.Zero && s.EndMeanDepthMeters > Meter.Zero);
            Assert.True(s.EndChainDistMeters > s.StartChainDistMeters);
            Assert.True(s.CurrentSpeedMps > SpeedMps.Zero);
            Assert.True(s.DischargeM3PerSec > DischargeM3PerSec.Zero);
            Assert.True(s.StartWaterSurfaceMeters >= s.EndWaterSurfaceMeters,
                $"Sub-segment ran uphill: {s.StartWaterSurfaceMeters} -> {s.EndWaterSurfaceMeters}.");

            endChainByPos[((int)Math.Round(ex * 4.0), (int)Math.Round(ez * 4.0))] =
                s.EndChainDistMeters.Meters().ToDisplayDouble();
        }

        for (int i = 0; i < seamSegs.Count; i++)
        {
            StreamReachSegment s = seamSegs[i];
            var startKey = (
                (int)Math.Round(s.StartXMeters.Meters().ToDisplayDouble() * 4.0),
                (int)Math.Round(s.StartZMeters.Meters().ToDisplayDouble() * 4.0));
            if (endChainByPos.TryGetValue(startKey, out double prevEndChain)
                && Math.Abs(prevEndChain - s.StartChainDistMeters.Meters().ToDisplayDouble()) < 0.05)
            {
                continuousChainMatches++;
            }
        }
        Assert.True(continuousChainMatches > seamSegs.Count * 0.5,
            $"Expected continuous ChainDistMeters across connected sub-segments ({continuousChainMatches}/{seamSegs.Count}).");

        // 2. FindNearestStream must never miss a stream bank at 2.5 m perpendicular offset.
        int testedBanks = 0;
        for (int i = 0; i < seamSegs.Count && testedBanks < 25; i += Math.Max(1, seamSegs.Count / 25))
        {
            StreamReachSegment s = seamSegs[i];
            double sx = s.StartXMeters.Meters().ToDisplayDouble();
            double sz = s.StartZMeters.Meters().ToDisplayDouble();
            double ex = s.EndXMeters.Meters().ToDisplayDouble();
            double ez = s.EndZMeters.Meters().ToDisplayDouble();
            double dx = ex - sx;
            double dz = ez - sz;
            double len = Math.Sqrt(dx * dx + dz * dz);
            if (len < 1.0) continue;

            double mx = 0.5 * (sx + ex) + (-dz / len) * 2.5;
            double mz = 0.5 * (sz + ez) + (dx / len) * 2.5;
            NearestStreamSample nearest = field.Hydrology.FindNearestStream(
                Meter.Create(mx), Meter.Create(mz), Meter.Create(3.5));

            Assert.True(nearest.Found, $"FindNearestStream missed stream bank at 2.5 m offset ({mx:0.1},{mz:0.1}).");
            Assert.True(nearest.DistanceMeters <= Meter.Create(2.55),
                $"Expected distance <= 2.55 m from 2.5 m offset, got {nearest.DistanceMeters}.");
            Assert.True(nearest.DischargeM3PerSec > DischargeM3PerSec.Zero);
            Assert.True(nearest.CurrentSpeedMps > SpeedMps.Zero);
            Assert.True(nearest.ChannelWidthMeters > Meter.Zero);
            testedBanks++;
        }
        Assert.True(testedBanks >= 10);

        // 3. Far from any stream with a tiny radius returns Found = false.
        NearestStreamSample miss = field.Hydrology.FindNearestStream(
            Meter.Create(0.0), Meter.Create(0.0), Meter.Create(0.01));
        if (!field.WaterAt(Meter.Zero, Meter.Zero).IsSubmerged)
            Assert.False(miss.Found);
    }

    [Fact]
    public void AllStreamReachSegmentsHugTerrainFlowDownhillWithoutVerticalJumps()
    {
        TerrainField field = SharedField;
        (int Tx, int Tz)[] tiles = { (0, 0), (1, 0) };

        foreach ((int tx, int tz) in tiles)
        {
            double cx = tx * 3072.0;
            double cz = tz * 3072.0;
            var segs = new List<StreamReachSegment>();
            field.Hydrology.CollectStreamSegmentsInBounds(
                Meter.Create(cx - 1535.0), Meter.Create(cz - 1535.0),
                Meter.Create(cx + 1535.0), Meter.Create(cz + 1535.0),
                segs);

            Assert.True(segs.Count > 500, $"Expected > 500 segments in tile ({tx},{tz}), got {segs.Count}.");

            var startYByNode = new Dictionary<(int, int), List<double>>();
            int floatingCount = 0;
            double maxFloat = 0.0;
            double maxLen = 0.0;
            string worstDesc = "";

            for (int i = 0; i < segs.Count; i++)
            {
                StreamReachSegment s = segs[i];
                double ax = s.StartXMeters.Meters().ToDisplayDouble();
                double az = s.StartZMeters.Meters().ToDisplayDouble();
                double ay = s.StartWaterSurfaceMeters.Meters().ToDisplayDouble();
                double bx = s.EndXMeters.Meters().ToDisplayDouble();
                double bz = s.EndZMeters.Meters().ToDisplayDouble();
                double by = s.EndWaterSurfaceMeters.Meters().ToDisplayDouble();
                Assert.True(ay >= by - 1e-4, $"Uphill segment at ({ax:0.1},{az:0.1}): {ay:0.00} -> {by:0.00}.");

                var sKey = ((int)Math.Round(ax * 4.0), (int)Math.Round(az * 4.0));
                if (!startYByNode.TryGetValue(sKey, out List<double>? list))
                {
                    list = new List<double>(2);
                    startYByNode[sKey] = list;
                }
                list.Add(ay);

                double mx = 0.5 * (ax + bx);
                double mz = 0.5 * (az + bz);
                double my = 0.5 * (ay + by);

                double len = Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));
                if (len > maxLen) maxLen = len;

                WaterSample wa = field.WaterAt(Meter.Create(ax), Meter.Create(az));
                WaterSample wm = field.WaterAt(Meter.Create(mx), Meter.Create(mz));
                WaterSample wb = field.WaterAt(Meter.Create(bx), Meter.Create(bz));
                if (wa.Kind is WaterKind.Lake or WaterKind.Tarn
                    || wm.Kind is WaterKind.Lake or WaterKind.Tarn
                    || wb.Kind is WaterKind.Lake or WaterKind.Tarn)
                    continue;

                double fa = (ay - field.ElevationAt(Meter.Create(ax), Meter.Create(az)).Meters().ToDisplayDouble())
                    - wa.WaterDepthMeters.Meters().ToDisplayDouble();
                double fm = (my - field.ElevationAt(Meter.Create(mx), Meter.Create(mz)).Meters().ToDisplayDouble())
                    - wm.WaterDepthMeters.Meters().ToDisplayDouble();
                double fb = (by - field.ElevationAt(Meter.Create(bx), Meter.Create(bz)).Meters().ToDisplayDouble())
                    - wb.WaterDepthMeters.Meters().ToDisplayDouble();
                double f = Math.Max(fa, Math.Max(fm, fb));
                if (f > maxFloat)
                {
                    maxFloat = f;
                    worstDesc = $"({ax:0.1},{az:0.1})->({bx:0.1},{bz:0.1}) fa={fa:0.00} fm={fm:0.00} fb={fb:0.00}";
                }
                if (f > 0.35) floatingCount++;
            }

            double maxVertJump = 0.0;
            string worstJump = "";
            for (int i = 0; i < segs.Count; i++)
            {
                StreamReachSegment s = segs[i];
                double ex = s.EndXMeters.Meters().ToDisplayDouble();
                double ez = s.EndZMeters.Meters().ToDisplayDouble();
                if (Math.Abs(ex - cx) > 1500.0 || Math.Abs(ez - cz) > 1500.0) continue;
                double ey = s.EndWaterSurfaceMeters.Meters().ToDisplayDouble();
                var eKey = ((int)Math.Round(ex * 4.0), (int)Math.Round(ez * 4.0));
                if (!startYByNode.TryGetValue(eKey, out List<double>? nextYs)) continue;
                for (int k = 0; k < nextYs.Count; k++)
                {
                    double jump = Math.Abs(ey - nextYs[k]);
                    if (jump > maxVertJump)
                    {
                        maxVertJump = jump;
                        worstJump = $"({ex:0.1},{ez:0.1}) {ey:0.00} -> {nextYs[k]:0.00}";
                    }
                }
            }

            Assert.True(floatingCount == 0,
                $"Tile ({tx},{tz}) had {floatingCount} non-lake segments floating > 0.35 m (max={maxFloat:0.00} m at {worstDesc}).");
            Assert.True(maxLen <= 9.0,
                $"Tile ({tx},{tz}) had stream sub-segment length {maxLen:0.00} m > 9.0 m.");
            Assert.True(maxVertJump <= 0.15,
                $"Tile ({tx},{tz}) connected stream segments had a {maxVertJump:0.000} m vertical jump at {worstJump}.");
        }
    }

    [Fact]
    public void MacroTileSeamRibbonsHaveNoDuplicatesOrLargeSteps()
    {
        TerrainField field = SharedField;

        void AssertSeamClean(string label, double minX, double minZ, double maxX, double maxZ, double seamCoord, bool isXSeam)
        {
            var segs = new List<StreamReachSegment>();
            field.Hydrology.CollectStreamSegmentsInBounds(
                Meter.Create(minX), Meter.Create(minZ),
                Meter.Create(maxX), Meter.Create(maxZ),
                segs);

            Assert.True(segs.Count > 50, $"Expected > 50 segments straddling seam {label}, got {segs.Count}.");

            var seenUndirected = new HashSet<(long, long, long, long)>();
            int oppOverlap = 0;
            double maxSeamYStep = 0.0;
            double maxSeamWStep = 0.0;

            for (int i = 0; i < segs.Count; i++)
            {
                StreamReachSegment a = segs[i];
                double ax = a.StartXMeters.Meters().ToDisplayDouble();
                double az = a.StartZMeters.Meters().ToDisplayDouble();
                double bx = a.EndXMeters.Meters().ToDisplayDouble();
                double bz = a.EndZMeters.Meters().ToDisplayDouble();

                long qax = (long)Math.Round(ax * 2.0);
                long qaz = (long)Math.Round(az * 2.0);
                long qbx = (long)Math.Round(bx * 2.0);
                long qbz = (long)Math.Round(bz * 2.0);
                var uKey = (qax < qbx || (qax == qbx && qaz <= qbz))
                    ? (qax, qaz, qbx, qbz)
                    : (qbx, qbz, qax, qaz);
                Assert.True(seenUndirected.Add(uKey), $"Duplicate or reversed segment across seam {label}: {uKey}.");

                double amx = 0.5 * (ax + bx);
                double amz = 0.5 * (az + bz);
                bool aLowSide = (isXSeam ? amx : amz) < seamCoord;
                double adx = bx - ax;
                double adz = bz - az;
                double aLen = Math.Sqrt(adx * adx + adz * adz);

                for (int j = i + 1; j < segs.Count; j++)
                {
                    StreamReachSegment b = segs[j];
                    double oax = b.StartXMeters.Meters().ToDisplayDouble();
                    double oaz = b.StartZMeters.Meters().ToDisplayDouble();
                    double obx = b.EndXMeters.Meters().ToDisplayDouble();
                    double obz = b.EndZMeters.Meters().ToDisplayDouble();
                    double bmx = 0.5 * (oax + obx);
                    double bmz = 0.5 * (oaz + obz);
                    bool bLowSide = (isXSeam ? bmx : bmz) < seamCoord;

                    // Check cross-tile opposite-direction overlapping ribbons near the macro-tile seam.
                    if (aLowSide != bLowSide && (amx - bmx) * (amx - bmx) + (amz - bmz) * (amz - bmz) < 4.0)
                    {
                        double bdx = obx - oax;
                        double bdz = obz - oaz;
                        double bLen = Math.Sqrt(bdx * bdx + bdz * bdz);
                        if (aLen > 0.25 && bLen > 0.25 && (adx * bdx + adz * bdz) / (aLen * bLen) < -0.25)
                            oppOverlap++;
                    }
                }

                // Check Y and width continuity for every cross-tile seam crossing (A owned by one tile, B by the neighbor tile).
                double endBorderDist = Math.Abs((isXSeam ? bx : bz) - seamCoord);
                if (endBorderDist <= 12.0)
                {
                    double aEndY = a.EndWaterSurfaceMeters.Meters().ToDisplayDouble();
                    double aEndW = a.EndWidthMeters.Meters().ToDisplayDouble();
                    for (int j = 0; j < segs.Count; j++)
                    {
                        if (i == j) continue;
                        StreamReachSegment b = segs[j];
                        double sbx = b.StartXMeters.Meters().ToDisplayDouble();
                        double sbz = b.StartZMeters.Meters().ToDisplayDouble();
                        double bmx = 0.5 * (sbx + b.EndXMeters.Meters().ToDisplayDouble());
                        double bmz = 0.5 * (sbz + b.EndZMeters.Meters().ToDisplayDouble());
                        bool bLowSide = (isXSeam ? bmx : bmz) < seamCoord;
                        if (aLowSide != bLowSide && (bx - sbx) * (bx - sbx) + (bz - sbz) * (bz - sbz) < 0.25)
                        {
                            double dy = Math.Abs(aEndY - b.StartWaterSurfaceMeters.Meters().ToDisplayDouble());
                            double dw = Math.Abs(aEndW - b.StartWidthMeters.Meters().ToDisplayDouble());
                            if (dy > maxSeamYStep) maxSeamYStep = dy;
                            if (dw > maxSeamWStep) maxSeamWStep = dw;
                        }
                    }
                }
            }

            Assert.Equal(0, oppOverlap);
            Assert.True(maxSeamYStep <= 0.25, $"Seam {label} Y step {maxSeamYStep:0.000} m exceeded 0.25 m.");
            Assert.True(maxSeamWStep <= 0.25, $"Seam {label} width step {maxSeamWStep:0.000} m exceeded 0.25 m.");
        }

        AssertSeamClean("x=+1536", 1500.0, -1500.0, 1572.0, 1500.0, 1536.0, isXSeam: true);
        AssertSeamClean("z=+1536", -1500.0, 1500.0, 1500.0, 1572.0, 1536.0, isXSeam: false);
    }

    [Fact]
    public void StreamRibbonsDoNotOverlapLakeInteriors()
    {
        TerrainField field = SharedField;
        (int Tx, int Tz)[] tiles = { (0, 0), (1, 0) };

        foreach ((int tx, int tz) in tiles)
        {
            double cx = tx * 3072.0;
            double cz = tz * 3072.0;
            var segs = new List<StreamReachSegment>();
            field.Hydrology.CollectStreamSegmentsInBounds(
                Meter.Create(cx - 1535.0), Meter.Create(cz - 1535.0),
                Meter.Create(cx + 1535.0), Meter.Create(cz + 1535.0),
                segs);

            int bothInsideLake = 0;
            for (int i = 0; i < segs.Count; i++)
            {
                StreamReachSegment s = segs[i];
                WaterSample wa = field.WaterAt(s.StartXMeters, s.StartZMeters);
                WaterSample wb = field.WaterAt(s.EndXMeters, s.EndZMeters);
                if (wa.Kind is (WaterKind.Lake or WaterKind.Tarn)
                    && wb.Kind is (WaterKind.Lake or WaterKind.Tarn))
                {
                    bothInsideLake++;
                }
            }

            Assert.True(bothInsideLake == 0,
                $"Tile ({tx},{tz}) emitted {bothInsideLake} stream segments with both endpoints inside standing lakes.");
        }
    }

    [Fact]
    public void IsTrailAtMatchesDryRoadsAndPersistsAcrossWetStreamCrossings()
    {
        TerrainField field = SharedField;
        int dryRoadMatches = 0;
        int dryNonRoadChecks = 0;
        int wetTrailCrossings = 0;

        for (int x = -1400; x <= 1400; x += 6)
        {
            for (int z = -1400; z <= 1400; z += 6)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                bool isTrail = field.IsTrailAt(xm, zm);
                if (!isTrail && dryNonRoadChecks >= 200)
                    continue;

                WaterSample w = field.WaterAt(xm, zm);
                string surf = field.SurfaceAt(xm, zm);
                bool isWetOverride = w.IsSubmerged || w.WetnessFrac > Fraction.Of(0.32);

                if (isTrail)
                {
                    if (isWetOverride)
                    {
                        wetTrailCrossings++;
                        Assert.NotEqual("road", surf);
                    }
                    else if (!field.Hydrology.FindNearestStream(xm, zm, Meter.Create(10.0)).Found)
                    {
                        dryRoadMatches++;
                        Assert.Equal("road", surf);
                    }
                }
                else if (!isWetOverride && !field.Hydrology.FindNearestStream(xm, zm, Meter.Create(10.0)).Found)
                {
                    dryNonRoadChecks++;
                    Assert.NotEqual("road", surf);
                }
            }
        }

        Assert.True(dryRoadMatches > 20, $"Expected > 20 dry trail points matching SurfaceAt==\"road\", got {dryRoadMatches}.");
        Assert.True(dryNonRoadChecks >= 200);
        Assert.True(wetTrailCrossings > 0, "Expected at least one wet stream crossing where IsTrailAt stays true while SurfaceAt overrides to gravel/sand/mud.");
    }

    [Fact]
    public void RidgeAcrossStreamBedFillsAndSpillsOverLowestSaddleWithoutHairpinOrWall()
    {
        // Synthetic valley sloping smoothly east (+X) with a 4.5 m high ridge damming the valley at x = 0,
        // notched with a 2.2 m saddle centered at z = 0: water MUST fill behind the ridge into a level pond
        // and spill cleanly over the lowest saddle downhill to +X with zero uphill links or vertical water walls.
        var hydro = new HydrologyField((xm, zm) =>
        {
            double x = xm.Meters().ToDisplayDouble();
            double z = zm.Meters().ToDisplayDouble();
            double valleyCross = 0.0005 * z * z;                 // Gentle V/U valley walls along Z
            double valleySlope = 40.0 - 0.012 * x;               // Steady 1.2% downhill slope toward +X
            double ridgeProfile = Math.Exp(-(x * x) / (55.0 * 55.0));
            double saddleNotch = 1.0 - 0.52 * Math.Exp(-(z * z) / (45.0 * 45.0)); // Lowest notch at z = 0
            double ridge = 4.5 * ridgeProfile * saddleNotch;
            return Meter.Create(Math.Max(2.0, valleySlope + valleyCross + ridge));
        });

        // Upstream behind the ridge (-96, 0) must pool into a standing lake/tarn behind the saddle.
        WaterSample behindRidge = hydro.SampleAt(Meter.Create(-96.0), Meter.Zero);
        Assert.True(behindRidge.Kind is WaterKind.Lake or WaterKind.Tarn,
            $"Expected standing water pooled behind the blocking ridge at (-96,0), got {behindRidge.Kind} (depth={behindRidge.WaterDepthMeters}).");

        // Downstream of the ridge (+120, 0) must receive continuous downhill spillover flow (never hairpinning backwards).
        var downstreamSegs = new List<StreamReachSegment>();
        hydro.CollectStreamSegmentsInBounds(
            Meter.Create(-200.0), Meter.Create(-160.0),
            Meter.Create(320.0), Meter.Create(160.0),
            downstreamSegs);

        Assert.True(downstreamSegs.Count > 10, $"Expected active spillover stream segments across/below ridge, got {downstreamSegs.Count}.");

        int flowingEast = 0;
        foreach (StreamReachSegment s in downstreamSegs)
        {
            double ay = s.StartWaterSurfaceMeters.Meters().ToDisplayDouble();
            double by = s.EndWaterSurfaceMeters.Meters().ToDisplayDouble();
            Assert.True(ay >= by - 1e-4, $"Stream segment ran uphill: {ay:0.00} -> {by:0.00}.");
            if (s.StartXMeters > Meter.Create(24.0) && s.EndXMeters > s.StartXMeters)
                flowingEast++;
        }
        Assert.True(flowingEast > 5, $"Expected spillover stream continuing downhill to +X below the ridge saddle, got {flowingEast} eastward segments.");
    }

    [Fact]
    public void ConfluencesHoldUpstreamTributaryWidthsAndWidenDownstream()
    {
        TerrainField field = SharedField;
        var segs = new List<StreamReachSegment>();
        field.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(-1400.0), Meter.Create(-1400.0),
            Meter.Create(1400.0), Meter.Create(1400.0),
            segs);

        var incomingByNode = new Dictionary<(int, int), List<StreamReachSegment>>();
        var outgoingByNode = new Dictionary<(int, int), List<StreamReachSegment>>();
        foreach (StreamReachSegment s in segs)
        {
            var sk = ((int)Math.Round(s.StartXMeters.Meters().ToDisplayDouble() * 4.0),
                      (int)Math.Round(s.StartZMeters.Meters().ToDisplayDouble() * 4.0));
            var ek = ((int)Math.Round(s.EndXMeters.Meters().ToDisplayDouble() * 4.0),
                      (int)Math.Round(s.EndZMeters.Meters().ToDisplayDouble() * 4.0));
            if (!outgoingByNode.TryGetValue(sk, out var olist)) { olist = new List<StreamReachSegment>(2); outgoingByNode[sk] = olist; }
            olist.Add(s);
            if (!incomingByNode.TryGetValue(ek, out var ilist)) { ilist = new List<StreamReachSegment>(2); incomingByNode[ek] = ilist; }
            ilist.Add(s);
        }

        int confluencesFound = 0;
        int widenedDownstream = 0;
        foreach (var kv in incomingByNode)
        {
            if (kv.Value.Count < 2 || !outgoingByNode.TryGetValue(kv.Key, out var outs) || outs.Count == 0)
                continue;
            confluencesFound++;
            double maxInW = 0.0;
            foreach (var inc in kv.Value)
                maxInW = Math.Max(maxInW, inc.EndWidthMeters.Meters().ToDisplayDouble());
            if (outs[0].EndWidthMeters.Meters().ToDisplayDouble() > maxInW - 0.02)
                widenedDownstream++;
        }

        Assert.True(confluencesFound >= 5, $"Expected >= 5 stream confluences in tile (0,0), got {confluencesFound}.");
        Assert.True(widenedDownstream >= confluencesFound * 0.85,
            $"Expected >= 85% of confluences to widen downstream of the merge ({widenedDownstream}/{confluencesFound}).");
    }
}
