#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Standalone CLI verification runners for <c>--verify-gpu-stageb</c> and <c>--verify-gpu-watershed</c>.
/// Accesses zero <see cref="Main"/> instance state and writes temporary verification caches into
/// an isolated temp directory cleaned up in <c>finally</c>.
/// </summary>
internal static class GpuCliVerifier
{
    public static int RunVerifyGpuStageB()
    {
        try
        {
            using var gpuStageB = new GpuStageBCompute();
            GD.Print($"[VERIFY-GPU-STAGEB] Device: {gpuStageB.DeviceName} ({gpuStageB.BackendName})");
            var sw = Stopwatch.StartNew();
            using var terrain = new TerrainField(seed: 20260412);
            double tFieldMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            UnifiedWatershedPartitionResult partition = UnifiedWatershedPartition.PartitionAroundSpawn(terrain);
            // Fixed 4.942620 km^2 headwater used by the real Vulkan resource test.
            UnifiedSubBasinDescriptor target = partition.WatershedAtOutlet(-6, 30);
            double partMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-STAGEB] TerrainField={tFieldMs:F0}ms Partition={partMs:F0}ms Target={target.Id} ({target.GridWidth}x{target.GridHeight})");

            GpuStageBCompute.StageBInvariantResult res = gpuStageB.VerifyGpuPhysicalInvariants(terrain, target);
            GD.Print($"[VERIFY-GPU-STAGEB] {res.Summary}");
            GD.Print($"[VERIFY-GPU-STAGEB] GPU={res.GpuSolveMs:F1}ms Cells={res.InBasinCellCount:N0} PourQ={res.PourPointDischargeM3PerSec:F3} MaxCarve={res.MaxIncisionMeters:F3}m VRAM={res.AllocatedVramMiB:F1}MB");
            GD.Print(res.Passed ? "[VERIFY-GPU-STAGEB] PASS" : "[VERIFY-GPU-STAGEB] FAIL");
            return res.Passed ? 0 : 1;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[VERIFY-GPU-STAGEB] FAIL: {ex}");
            return 1;
        }
    }

    public static int RunVerifyGpuWatershed()
    {
        string tempCacheDir = Path.Combine(Path.GetTempPath(), $"mikesurvival_verify_ws_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempCacheDir);
        string cachePath = Path.Combine(tempCacheDir, "gpu_watershed_v1.bin");
        try
        {
            using var gpuStageB = new GpuStageBCompute();
            using var gpu = new GpuWatershedCompute();
            GD.Print($"[VERIFY-GPU-WATERSHED] Device: {gpu.DeviceName}");
            GpuWatershedCompute.GpuInvariantResult inv = gpu.VerifyGpuMassConservation();
            GD.Print($"[VERIFY-GPU-WATERSHED] {inv.Summary}");
            if (!inv.Passed)
                return 1;

            var sw = Stopwatch.StartNew();
            using var terrain = new TerrainField(seed: 20260412);
            terrain.AttachStageBCompute(gpuStageB);
            var weather = new RockiesWeatherModel(seed: 20260412);
            weather.Reset(Fraction.Of(121.0), HourOfDay.Hours(8.0));
            double tFieldMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            UnifiedWatershedPartitionResult partition = terrain.StageBCoverage.GetCanonicalSurvey(0, 0);
            UnifiedSubBasinDescriptor target = partition.WatershedAt(0, 0);
            double partMs = sw.Elapsed.TotalMilliseconds;
            double areaSqMi = target.DrainageAreaM2.SquareMeters().ToDisplayDouble() / 2589988.110336;
            GD.Print($"[VERIFY-GPU-WATERSHED] TerrainField={tFieldMs:F0}ms Partition={partMs:F0}ms Target={target.Id} ({target.GridWidth}x{target.GridHeight}, {areaSqMi:F2} sq mi)");

            sw.Restart();
            UnifiedBasinStaticGrid staticGrid = UnifiedWatershedPartition.BuildRoutingGrid(terrain, target);
            double buildMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-WATERSHED] BuildRoutingGrid={buildMs:F0}ms");

            sw.Restart();
            gpu.LoadSubBasin(staticGrid);
            double loadMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-WATERSHED] LoadSubBasin={loadMs:F0}ms VRAM={gpu.AllocatedVramBytes / (1024.0 * 1024.0):F1}MB");

            sw.Restart();
            gpu.RunWinterSpinupGpu(weather, startDayOfYear: 274, targetDayOfYear: 121, targetHourOfDay: 8.0);
            double spinMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-WATERSHED] RunWinterSpinupGpu={spinMs:F0}ms");

            // Warm 1st tick then time steady-state 1minTick + publication + clipPack (SimTime 0 = May 1 08:00 AM).
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            sw.Restart();
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60.0));
            double tick1MinMs = sw.Elapsed.TotalMilliseconds;
            uint wetTiles = gpu.ReadActiveTileCount();
            string prof = gpu.ProfileOneCanonicalMinute(weather, WorldTimeSeconds.Seconds(120.0));
            GD.Print($"[VERIFY-GPU-WATERSHED] Breakdown: {prof}");

            sw.Restart();
            gpu.PublishResidentHydrology();
            double publicationMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            using var cliClipUploader = new GodotClipmapUploader();
            ImageTexture clipTex = cliClipUploader.PackAndUpload(gpu, 0.0, 0.0, 0.5f, out Vector2 clipOrigin, out float clipSpan);
            double clipMs = sw.Elapsed.TotalMilliseconds;
            GD.Print($"[VERIFY-GPU-WATERSHED] 1minTick={tick1MinMs:F2}ms (wetTiles={wetTiles}/{gpu.TotalTileCount}) publication={publicationMs:F3}ms clipPack={clipMs:F2}ms");
            double gpuMs = loadMs + spinMs + tick1MinMs + publicationMs + clipMs;

            terrain.AttachUnified2mHydrology(gpu);
            bool sampled = terrain.TrySampleUnified2mSurfaceWater(Meter.Zero, Meter.Zero, out Meter surfD, out SpeedMps spd, out _, out _);
            bool sweOk = terrain.TrySampleWatershedSnowSweMeters(Meter.Zero, Meter.Zero, out Meter sweM);
            Fraction sat = terrain.SampleAuthoritative2mSoilSaturationFrac(Meter.Zero, Meter.Zero);
            terrain.AttachUnified2mHydrology(null);

            bool cacheOk = VerifyDiskCacheRoundTrip(gpu, terrain, weather, cachePath, sweM, surfD, out double cacheLoadMs);

            (double meltProbeX, double meltProbeZ, double meltProbeElevAslM, bool spawnInChannel) =
                SelectSeasonalMeltProbe(terrain, gpu, target, staticGrid, sampled, surfD);

            double mayProbeSweMeters = SampleMayProbeSwe(gpu, terrain, meltProbeX, meltProbeZ, sweM);

            bool julBareOk = VerifyJulySnowmelt(
                gpu, terrain, weather, meltProbeX, meltProbeZ, meltProbeElevAslM, mayProbeSweMeters);

            bool multiClipOk = gpu.VerifyMultiSubBasinRidgelineClipmap(
                out int compBasins, out int westWetTexels, out int eastWetTexels);
            GD.Print($"[VERIFY-GPU-WATERSHED] MultiSubBasinRidgelineClipmap: ok={multiClipOk} compositedBasins={compBasins} westWet={westWetTexels} eastWet={eastWetTexels}");

            double surfMeters = surfD.Meters().ToDisplayDouble();
            bool drySpawnOk = !spawnInChannel && surfMeters < 0.05;
            bool spinBudgetOk = spinMs < 6000.0;
            bool tickBudgetOk = tick1MinMs < 4.0;
            bool publicationOk = publicationMs < 2.0;

            bool ok = inv.Passed && sampled && sweOk && multiClipOk
                && clipTex != null && clipTex.GetWidth() == GpuWatershedCompute.ClipmapSizePx
                && drySpawnOk && spinBudgetOk && tickBudgetOk && publicationOk && cacheOk && julBareOk;
            GD.Print($"[VERIFY-GPU-WATERSHED] SubBasin={target.Id} ({target.GridWidth}x{target.GridHeight}, VRAM={gpu.AllocatedVramBytes / (1024.0 * 1024.0):F1}MB) staticBuild={buildMs:F1}ms gpuSpinup+Clip={gpuMs:F1}ms spawn(swe={sweM.Meters().ToDisplayDouble():F3}m, sat={sat.ToDisplayDouble():F2}, surf={surfMeters:F4}m, spd={spd.Mps().ToDisplayDouble():F2}m/s) clip={clipOrigin}/{clipSpan}m");
            GD.Print($"[VERIFY-GPU-WATERSHED] Checks: massInv={inv.Passed} drySpawn(<0.05m)={drySpawnOk} spin(<6s)={spinBudgetOk} 1minTick(<4ms)={tickBudgetOk} publication(<2ms)={publicationOk} cache(<1.5s)={cacheOk} jul15Bare(<0.002m)={julBareOk} multiRidgelineClip={multiClipOk}");
            GD.Print(ok ? "[VERIFY-GPU-WATERSHED] PASS" : "[VERIFY-GPU-WATERSHED] FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[VERIFY-GPU-WATERSHED] FAIL: {ex}");
            return 1;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempCacheDir))
                    Directory.Delete(tempCacheDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of temp verification directory.
            }
        }
    }

    private static bool VerifyDiskCacheRoundTrip(
        GpuWatershedCompute gpu,
        TerrainField terrain,
        RockiesWeatherModel weather,
        string cachePath,
        Meter expectedSwe,
        Meter expectedSurfDepth,
        out double cacheLoadMs)
    {
        var sw = Stopwatch.StartNew();
        bool saved = gpu.SaveToDiskCache(cachePath, seed: 20260412, targetDayOfYear: 121, targetHourOfDay: 8.0, weatherOverride: weather.Override);
        double cacheSaveMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        UnifiedSubBasinDescriptor? cachedDesc = null;
        bool loadedCache = saved && gpu.TryLoadFromDiskCache(
            cachePath, seed: 20260412,
            targetDayOfYear: 121, Meter.Zero, Meter.Zero, out cachedDesc,
            clearOthers: true, targetHourOfDay: 8.0, weatherOverride: weather.Override);
        cacheLoadMs = sw.Elapsed.TotalMilliseconds;

        bool cacheMatch = false;
        if (loadedCache && cachedDesc != null)
        {
            gpu.PublishResidentHydrology();
            terrain.AttachUnified2mHydrology(gpu);
            bool cSweOk = terrain.TrySampleWatershedSnowSweMeters(Meter.Zero, Meter.Zero, out Meter cSweM);
            bool cSurfOk = terrain.TrySampleUnified2mSurfaceWater(Meter.Zero, Meter.Zero, out Meter cSurfD, out _, out _, out _);
            terrain.AttachUnified2mHydrology(null);
            cacheMatch = cSweOk && cSurfOk
                && Math.Abs(cSweM.Meters().ToDisplayDouble() - expectedSwe.Meters().ToDisplayDouble()) < 1e-4
                && Math.Abs(cSurfD.Meters().ToDisplayDouble() - expectedSurfDepth.Meters().ToDisplayDouble()) < 1e-4;
        }
        GD.Print($"[VERIFY-GPU-WATERSHED] DiskCache save={cacheSaveMs:F0}ms load={cacheLoadMs:F0}ms match={cacheMatch} path={cachePath}");
        return loadedCache && cacheMatch && cacheLoadMs < 1500.0;
    }

    private static (double ProbeXMeters, double ProbeZMeters, double ProbeElevAslMeters, bool SpawnInChannel)
        SelectSeasonalMeltProbe(
            TerrainField terrain,
            GpuWatershedCompute gpu,
            UnifiedSubBasinDescriptor target,
            UnifiedBasinStaticGrid staticGrid,
            bool sampled,
            Meter surfD)
    {
        double spawnElevAslM = terrain.ValleyDatumAslMeters.Meters().ToDisplayDouble()
            + terrain.ElevationAt(Meter.Zero, Meter.Zero).Meters().ToDisplayDouble();
        double meltProbeX = 0.0;
        double meltProbeZ = 0.0;
        double meltProbeElevAslM = spawnElevAslM;
        bool spawnInChannel = sampled && surfD > UnifiedWatershedConstants.SurfaceWetThresholdMeters;
        if (spawnElevAslM >= 3050.0 || spawnInChannel)
        {
            double bestElev = double.PositiveInfinity;
            int wGrid = target.GridWidth;
            int hGrid = target.GridHeight;
            for (int gz = 0; gz < hGrid; gz += 4)
            {
                int row = gz * wGrid;
                for (int gx = 0; gx < wGrid; gx += 4)
                {
                    int packed = staticGrid.Pack(row + gx);
                    if (packed < 0) continue;
                    UnifiedCell2mStatic c = staticGrid.GetCell(packed);
                    if (!c.InBasin) continue;
                    double eAsl = c.ElevAslMeters.Meters().ToDisplayDouble();
                    if (eAsl < bestElev)
                    {
                        Meter cxm = target.CellCenterWorldXMeters(gx);
                        Meter czm = target.CellCenterWorldZMeters(gz);
                        if (!gpu.TrySampleAt(cxm, czm, out _, out _, out Meter probeDepth, out _, out _, out _)
                            || probeDepth > UnifiedWatershedConstants.SurfaceWetThresholdMeters) continue;
                        bestElev = eAsl;
                        meltProbeX = cxm.Meters().ToDisplayDouble();
                        meltProbeZ = czm.Meters().ToDisplayDouble();
                        meltProbeElevAslM = eAsl;
                    }
                }
            }
        }
        return (meltProbeX, meltProbeZ, meltProbeElevAslM, spawnInChannel);
    }

    private static double SampleMayProbeSwe(
        GpuWatershedCompute gpu,
        TerrainField terrain,
        double meltProbeX,
        double meltProbeZ,
        Meter spawnSweM)
    {
        if (Math.Abs(meltProbeX) <= 1e-3 && Math.Abs(meltProbeZ) <= 1e-3)
            return spawnSweM.Meters().ToDisplayDouble();

        // Resident hydrology is already published from the cache round-trip verification above.
        terrain.AttachUnified2mHydrology(gpu);
        bool ok = terrain.TrySampleWatershedSnowSweMeters(Meter.Create(meltProbeX), Meter.Create(meltProbeZ), out Meter mayPSwe);
        terrain.AttachUnified2mHydrology(null);
        return ok ? mayPSwe.Meters().ToDisplayDouble() : spawnSweM.Meters().ToDisplayDouble();
    }

    private static bool VerifyJulySnowmelt(
        GpuWatershedCompute gpu,
        TerrainField terrain,
        RockiesWeatherModel weather,
        double meltProbeX,
        double meltProbeZ,
        double meltProbeElevAslM,
        double mayProbeSweMeters)
    {
        var sw = Stopwatch.StartNew();
        weather.Reset(Fraction.Of(196.0), HourOfDay.Hours(14.0));
        gpu.ResetDynamicStateToZero();
        gpu.RunWinterSpinupGpu(weather, startDayOfYear: 274, targetDayOfYear: 196, targetHourOfDay: 14.0);
        double julSpinMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        double julTick1MinMs = sw.Elapsed.TotalMilliseconds;
        uint julWetTiles = gpu.ReadActiveTileCount();
        gpu.PublishResidentHydrology();
        terrain.AttachUnified2mHydrology(gpu);
        bool julSweOk = terrain.TrySampleWatershedSnowSweMeters(Meter.Create(meltProbeX), Meter.Create(meltProbeZ), out Meter julSweM);
        bool julSurfOk = terrain.TrySampleUnified2mSurfaceWater(Meter.Create(meltProbeX), Meter.Create(meltProbeZ), out Meter julSurfD, out _, out _, out _);
        Fraction julSat = terrain.SampleAuthoritative2mSoilSaturationFrac(Meter.Create(meltProbeX), Meter.Create(meltProbeZ));
        terrain.AttachUnified2mHydrology(null);
        double julSweMeters = julSweM.Meters().ToDisplayDouble();
        double julSurfMeters = julSurfD.Meters().ToDisplayDouble();
        bool julBareOk = julSweOk && julSurfOk && julSurfMeters < 0.05
            && (meltProbeElevAslM < 3050.0
                ? julSweMeters < 0.002
                : (julSweMeters < 0.002 || julSweMeters < mayProbeSweMeters * 0.85));
        GD.Print($"[VERIFY-GPU-WATERSHED] Jul15(DOY196 14:00) respin={julSpinMs:F0}ms 1minTick={julTick1MinMs:F2}ms(wetTiles={julWetTiles}/{gpu.TotalTileCount}) probe({meltProbeX:F0},{meltProbeZ:F0} @{meltProbeElevAslM:F0}mASL maySwe={mayProbeSweMeters:F3}m julSwe={julSweMeters:F4}m sat={julSat.ToDisplayDouble():F2} surf={julSurfMeters:F4}m) bareOk={julBareOk}");
        return julBareOk;
    }
}
