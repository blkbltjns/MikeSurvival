using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Production standalone Vulkan GPU compute engine (Silk.NET.Vulkan + Shaderc) for continuous 2 m
/// Stage B Holocene landscape evolution over natural ridgeline-bounded sub-basins.
/// Implements <see cref="IStageBSubBasinCompute"/> using <see cref="StageBPhysicsConstants"/>,
/// direct contiguous Stage A L2 (18 m) patch sampling, ping-pong Active-Tile Dirty-Bit Skipping,
/// and shared <see cref="StageBSubBasinSolver.FinalizeFromSolvedFields"/>.
/// </summary>
public sealed class GpuStageBCompute : IStageBSubBasinCompute, IDisposable
{
    private const int FloatFields = 26;
    private const int UintFields = 3;
    private const int TileSize = 16;
    private const int PrepCfgUints = 128;

    // Float field indices matching stageb_basin_prepare.glsl & stageb_basin_step.glsl
    private const int F_ZBED = 0;
    private const int F_HREG = 1;
    private const int F_ZSURF = 2;
    private const int F_ZPM = 8;
    private const int F_BASEQ = 10;
    private const int F_D50 = 12;
    private const int F_ERODF = 13;
    private const int F_FRACW = 14;
    private const int F_Q = 16;
    private const int F_CHW = 24;
    private const int F_CHC = 25;

    // Cell flags matching stageb_basin_prepare.glsl & stageb_basin_step.glsl
    private const uint FlagInBasin = 1u;
    private const uint FlagActiveHalo = 2u;
    private const uint FlagOutlet = 4u;
    private const uint FlagPourThroat = 8u;
    private const uint FlagBorderRing = 16u;

    // TileMeta flags matching shaders
    private const uint TileHasHalo = 1u;
    private const uint TileHasPfCell = 2u;
    private const uint TileHasInBasin = 4u;

    // PrepCfg offsets matching stageb_basin_prepare.glsl
    private const int CfgW = 0;
    private const int CfgH = 1;
    private const int CfgTotal = 2;
    private const int CfgTilesX = 3;
    private const int CfgPatchW = 4;
    private const int CfgPatchH = 5;
    private const int CfgRibOff = 6;
    private const int CfgRibCnt = 7;
    private const int CfgFltOff = 8;
    private const int CfgFltCnt = 9;
    private const int CfgVoronoiSeed = 10;
    private const int CfgHasGeoDatum = 11;
    private const int CfgDx = 12;
    private const int CfgCellArea = 13;
    private const int CfgInvResample = 14;
    private const int CfgPatchGi0x = 15;
    private const int CfgPatchGf0x = 16;
    private const int CfgPatchGi0z = 17;
    private const int CfgPatchGf0z = 18;
    private const int CfgBaseM = 19;
    private const int CfgRefOff = 20;
    private const int CfgRefHi = 21;
    private const int CfgMinElevRel = 22;
    private const int CfgMinBedRel = 23;
    private const int CfgGeoDatum = 24;
    private const int CfgPa1 = 25;
    private const int CfgPb1 = 26;
    private const int CfgPc1 = 27;
    private const int CfgPh1 = 28;
    private const int CfgPh2 = 29;
    private const int CfgRibBedLift = 30;
    private const int CfgRibSoilDisplace = 31;
    private const int CfgMinRibReg = 32;
    private const int CfgFaultBedDip = 33;
    private const int CfgLithSlopeLow = 34;
    private const int CfgLithSlopeHigh = 35;
    private const int CfgBaseWeathStep = 36;
    private const int CfgMinLithWeath = 37;
    private const int CfgMaxLithWeath = 38;
    private const int CfgFracWeathBoost = 39;
    private const int CfgFrostLowAsl = 40;
    private const int CfgFrostPeakAsl = 41;
    private const int CfgFrostHighAsl = 42;
    private const int CfgFrostPeakBoost = 43;
    private const int CfgFrostNorthBias = 44;
    private const int CfgFrostHighTaper = 45;
    private const int CfgRockSoilDens = 46;
    private const int CfgGranBaseCdf = 47;
    private const int CfgGranFracCdf = 48;
    private const int CfgBaseHillDiff = 49;
    private const int CfgNorthDiffGain = 50;
    private const int CfgSolifDiffGain = 51;
    private const int CfgSolifLowAsl = 52;
    private const int CfgSolifHighAsl = 53;
    private const int CfgHillDtOverArea = 54;
    private const int CfgAlpineLowAsl = 55;
    private const int CfgAlpineHighAsl = 56;
    private const int CfgBaseRunoffMps = 57;
    private const int CfgAlpineRunoffMps = 58;
    private const int CfgBankfullScale = 59;
    private const int CfgBedrockErodK = 60;
    private const int CfgNoiseBase = 64;
    private const int CfgGdxBase = 96;
    private const int CfgGdzBase = 112;

    private static readonly int[] Dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] Dz8 = { 0, 1, 1, 1, 0, -1, -1, -1 };
    private static readonly float[] GradDirX = BuildGradDirs(isSin: false);
    private static readonly float[] GradDirZ = BuildGradDirs(isSin: true);

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuStepParams
    {
        public uint W;
        public uint H;
        public uint Total;
        public uint TilesX;
        public uint TilesY;
        public float Dx;
        public float InvDx;
        public float CellArea;
        public float DtYears;
        public float InvHStarWeath;
        public float MaxWeathCut;
        public float MinBedRel;
        public float InvHillScSq;
        public float HillMaxAngle;
        public float MaxHillRatio;
        public float MaxSlopeRatioSq;
        public float HillFluxCap;
        public float SlumpCap;
        public float CutbankMaxAngle;
        public float InciseRampTop;
        public float PfEps;
        public float MfdChannelGate;
        public float InvRefRunoffScale;
        public float HeyThorne;
        public float CoverCap;
        public float InvAlluvHStar;
        public float FineD50;
        public float ManningN;
        public float RhoG;
        public float InvSubmergedRhoG;
        public float CritShields;
        public float ShieldsRampTop;
        public float SoilK;
        public float BedRet;
        public float DepRatioG;
        public float MinSlopeGate;
        public float MinQGate;
        public float Gravity;
        public float D84;
        public float D84Cubed;
        public float RrCoeff;
        public float RrExpLow;
        public float RrTransQ;
        public float RrTransPow;
        public float RrTransExp;
        public float MinHydSlope;
        public uint ConvRadius;
    }

    public readonly struct StageBInvariantResult
    {
        public bool Passed { get; init; }
        public double GpuSolveMs { get; init; }
        public int InBasinCellCount { get; init; }
        public double PourPointQ { get; init; }
        public double MaxIncisionMeters { get; init; }
        public double MaxL3SeamErrorMeters { get; init; }
        public double AllocatedVramMb { get; init; }
        public string Summary { get; init; }
        public string ChannelReport { get; init; }
    }

    /// <summary>Median measured cross-section of the thalweg cells whose bankfull Q falls in a band (verifier telemetry).</summary>
    public readonly struct ChannelReachMeasurement
    {
        public int SectionCount { get; init; }
        public double MedianQM3PerSec { get; init; }
        public double MedianCarveMeters { get; init; }
        public double MedianBankHeightMeters { get; init; }
        public double MedianBank4Meters { get; init; }
        public double MedianTopWidthMeters { get; init; }
        public double MedianBankAngleDeg { get; init; }
        public double HeyThorneWidthMeters { get; init; }
        public double HydraulicCenterDepthMeters { get; init; }
        public double BankfullCellDepthMeters { get; init; }
        public double MedianWetWidthMeters { get; init; }
        public string ProfileText { get; init; }

        public override string ToString() =>
            $"n={SectionCount} Q={MedianQM3PerSec:F2} carve={MedianCarveMeters:F2}m bank4={MedianBank4Meters:F2}m bank8={MedianBankHeightMeters:F2}m " +
            $"topW={MedianTopWidthMeters:F1}m(HT {HeyThorneWidthMeters:F1}m) bankAngle={MedianBankAngleDeg:F0}deg " +
            $"wetW={MedianWetWidthMeters:F1}m hydH={HydraulicCenterDepthMeters:F2}m cellMeanD={BankfullCellDepthMeters:F2}m rise[{ProfileText}]";
    }

    private readonly BlockingCollection<Action> _gpuQueue = new BlockingCollection<Action>();
    private readonly Thread _gpuThread;
    private readonly ManualResetEventSlim _initReady = new ManualResetEventSlim(false);
    private ExceptionDispatchInfo? _initError;
    private VulkanComputeDevice? _vk;
    private VulkanComputeDevice.GpuComputePipeline? _plPrep;
    private VulkanComputeDevice.GpuComputePipeline? _plStep;
    private int _disposed;

    public string DeviceName { get; private set; } = "";
    public string BackendName => $"Vulkan GPU ({DeviceName})";
    public long LastAllocatedVramBytes { get; private set; }
    public double LastSolveWallMs { get; private set; }

    public GpuStageBCompute()
    {
        string prepGlsl = EmbeddedShaders.Load("stageb_basin_prepare.glsl");
        string stepGlsl = EmbeddedShaders.Load("stageb_basin_step.glsl");

        _gpuThread = new Thread(() => GpuWorkerLoop(prepGlsl, stepGlsl))
        {
            IsBackground = true,
            Name = "StageB-GPU",
        };
        _gpuThread.Start();
        _initReady.Wait();
        _initReady.Dispose();

        if (_initError != null)
        {
            try { _gpuThread.Join(TimeSpan.FromSeconds(2.0)); }
            catch (Exception joinEx) { Console.Error.WriteLine($"[GpuStageBCompute] Worker join after init error failed: {joinEx.Message}"); }
            _gpuQueue.Dispose();
            _initError.Throw();
        }
    }

    private void GpuWorkerLoop(string prepGlsl, string stepGlsl)
    {
        try
        {
            _vk = new VulkanComputeDevice();
            DeviceName = $"{_vk.VendorName} / {_vk.DeviceName}";
            _plPrep = _vk.CompileComputeShader(prepGlsl, storageBindingCount: 6, pushConstantBytes: 0u, debugName: "stageb_basin_prepare.glsl");
            _plStep = _vk.CompileComputeShader(stepGlsl, storageBindingCount: 7, pushConstantBytes: 16u, debugName: "stageb_basin_step.glsl");
        }
        catch (Exception ex)
        {
            _initError = ExceptionDispatchInfo.Capture(ex);
            CleanupVulkanOnWorkerThread();
            _initReady.Set();
            return;
        }

        _initReady.Set();

        try
        {
            foreach (Action work in _gpuQueue.GetConsumingEnumerable())
            {
                work();
            }
        }
        finally
        {
            CleanupVulkanOnWorkerThread();
        }
    }

    private void CleanupVulkanOnWorkerThread()
    {
        if (_vk == null) return;
        _vk.FreePipeline(_plPrep);
        _vk.FreePipeline(_plStep);
        _plPrep = _plStep = null;
        _vk.Dispose();
        _vk = null;
    }

    private void RunOnGpuThread(Action action)
    {
        ThrowIfDisposed();
        if (Thread.CurrentThread == _gpuThread)
        {
            action();
            return;
        }

        using var done = new ManualResetEventSlim(false);
        ExceptionDispatchInfo? captured = null;
        try
        {
            _gpuQueue.Add(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    done.Set();
                }
            });
        }
        catch (InvalidOperationException)
        {
            throw new ObjectDisposedException(nameof(GpuStageBCompute));
        }

        done.Wait();
        captured?.Throw();
    }

    public StageBSubBasinOutput SolveSubBasin(StageBSubBasinInput input)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));

        var totalSw = Stopwatch.StartNew();
        UnifiedSubBasinDescriptor basin = input.Basin;
        VoronoiRockiesTerrain voronoi = input.Voronoi;
        RockiesGeologyField geology = input.Geology;

        int w = basin.GridWidth;
        int h = basin.GridHeight;
        int n = w * h;
        int tilesX = (w + TileSize - 1) / TileSize;
        int tilesY = (h + TileSize - 1) / TileSize;
        int tileCount = tilesX * tilesY;
        double dx = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double cellArea = StageBPhysicsConstants.CellAreaM2.SquareMeters().ToDisplayDouble();

        // 1. Build in-basin, active-halo, border-ring masks & per-tile metadata on CPU (~1 ms)
        BuildBasinMasks(basin, w, h, tilesX, tilesY, out bool[] inBasinMask, out bool[] activeHaloMask, out uint[] cellFlags, out uint[] tileMeta);

        // 2. Export ONE continuous L2 (18 m) resample patch covering the sub-basin (+pad) directly from VoronoiRockiesTerrain
        double cell0X = basin.CellCenterWorldXMeters(0).Meters().ToDisplayDouble();
        double cell0Z = basin.CellCenterWorldZMeters(0).Meters().ToDisplayDouble();
        double padOriginX = cell0X - dx;
        double padOriginZ = cell0Z - dx;
        double spanX = (w + 1) * dx;
        double spanZ = (h + 1) * dx;

        VoronoiResamplePatchSnapshot patch = voronoi.ExportResamplePatch(
            Meter.Create(padOriginX), Meter.Create(padOriginX + spanX + TileSize * dx),
            Meter.Create(padOriginZ), Meter.Create(padOriginZ + spanZ + TileSize * dx));

        double voronoiDatum = voronoi.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        ComputeElevationBase(basin, voronoi, voronoiDatum, cell0X, cell0Z, w, h, dx, out double baseM, out double refHi);

        int patchW = patch.GridWidth;
        int patchH = patch.GridHeight;
        int patchN = patchW * patchH;
        double resampleSpacing = patch.GridSpacingMeters.Meters().ToDisplayDouble();
        double gox = patch.GridOriginXMeters.Meters().ToDisplayDouble();
        double goz = patch.GridOriginZMeters.Meters().ToDisplayDouble();
        double g0x = (padOriginX - gox) / resampleSpacing;
        double g0z = (padOriginZ - goz) / resampleSpacing;
        int gi0x = (int)Math.Floor(g0x);
        int gi0z = (int)Math.Floor(g0z);
        double gf0x = g0x - gi0x;
        double gf0z = g0z - gi0z;

        var sg = new float[4 * patchN];
        Fraction[] eArr = patch.ElevM;
        Fraction[] qArr = patch.DischargeM3s;
        Fraction[] tArr = patch.TarnDepthM;
        Parallel.For(0, patchN, j =>
        {
            double ev = eArr[j].ToDisplayDouble();
            float hi = (float)ev;
            sg[j] = hi;
            sg[patchN + j] = (float)(ev - hi);
            sg[2 * patchN + j] = (float)qArr[j].ToDisplayDouble();
            sg[3 * patchN + j] = (float)tArr[j].ToDisplayDouble();
        });

        // 3. Build deterministic geology ribs & faults in local coordinates relative to (cell0X, cell0Z)
        BuildGeologySegments(
            geology.Seed,
            cell0X - dx, cell0Z - dx,
            cell0X + w * dx, cell0Z + h * dx,
            cell0X, cell0Z,
            out float[] segData, out int ribOff, out int ribCnt, out int fltOff, out int fltCnt);

        // 4. Populate PrepCfg and GpuStepParams from StageBPhysicsConstants
        uint[] prepCfg = new uint[PrepCfgUints];
        PopulatePrepConfig(
            prepCfg, w, h, n, tilesX, patchW, patchH,
            ribOff, ribCnt, fltOff, fltCnt,
            voronoi.Seed, geology, dx, cellArea, resampleSpacing,
            gi0x, gf0x, gi0z, gf0z,
            baseM, refHi, voronoiDatum,
            padOriginX, padOriginZ, cell0X, cell0Z);

        GpuStepParams stepParams = BuildStepParams(w, h, n, tilesX, tilesY, baseM, StageBSubBasinSolver.ComputeChannelBedSearchRadiusCells(input));

        // 5. Execute GPU Prepare + exact boundary setup + 30-step continuous solver + readback
        //    strictly on the dedicated StageB-GPU thread (owning the local RenderingDevice).
        float[] outZBedRel = null!;
        float[] outHReg = null!;
        float[] outZSurfRel = null!;
        float[] outZPmRel = null!;
        float[] outD50 = null!;
        float[] outErodF = null!;
        float[] outFracW = null!;
        float[] outQ = null!;

        long fBytes = (long)FloatFields * n * 4L;
        long uBytes = (long)UintFields * n * 4L;
        long tileBytes = (long)tileCount * 4L;
        byte[] cfgBytes = ToBytes(prepCfg);
        byte[] secBytes = ToBytes(sg);
        byte[] segBytes = ToBytes(segData);
        byte[] stepParamBytes = StructToBytes(stepParams);
        byte[] tileMetaBytes = ToBytes(tileMeta);
        byte[] flagsBytes = ToBytes(cellFlags);

        RunOnGpuThread(() =>
        {
            ThrowIfDisposed();
            VulkanComputeDevice vk = _vk!;
            VulkanComputeDevice.GpuComputePipeline plPrep = _plPrep!;
            VulkanComputeDevice.GpuComputePipeline plStep = _plStep!;

            VulkanComputeDevice.GpuBuffer? bufF = null, bufU = null, bufS = null;
            VulkanComputeDevice.GpuBuffer? bufPrepCfg = null, bufSec = null, bufSeg = null;
            VulkanComputeDevice.GpuBuffer? bufStepParams = null, bufTileMeta = null, bufTileDirtyA = null, bufTileDirtyB = null;
            VulkanComputeDevice.GpuDescriptorSet? usPrep = null, usStep = null;

            try
            {
                bufF = vk.CreateStorageBuffer((ulong)fBytes);
                // Zero-initialize all 26 float fields (~0.4 ms via vkCmdFillBuffer) so halo/apron reads never observe uninitialized VRAM.
                vk.BufferClear(bufF, 0UL, (ulong)fBytes);
                bufU = vk.CreateStorageBuffer((ulong)uBytes);
                vk.BufferClear(bufU, 0UL, (ulong)uBytes);
                vk.BufferUpdate(bufU, 0UL, flagsBytes);
                bufS = vk.CreateStorageBuffer(64UL, new byte[64]);
                bufPrepCfg = vk.CreateStorageBuffer((ulong)cfgBytes.Length, cfgBytes);
                bufSec = vk.CreateStorageBuffer((ulong)secBytes.Length, secBytes);
                bufSeg = vk.CreateStorageBuffer((ulong)segBytes.Length, segBytes);
                bufStepParams = vk.CreateStorageBuffer((ulong)stepParamBytes.Length, stepParamBytes);
                bufTileMeta = vk.CreateStorageBuffer((ulong)tileMetaBytes.Length, tileMetaBytes);
                bufTileDirtyA = vk.CreateStorageBuffer((ulong)tileBytes);
                bufTileDirtyB = vk.CreateStorageBuffer((ulong)tileBytes);

                LastAllocatedVramBytes = fBytes + uBytes + 64L + cfgBytes.Length + secBytes.Length + segBytes.Length
                    + stepParamBytes.Length + tileBytes * 3L;

                usPrep = vk.CreateDescriptorSet(plPrep, bufF, bufU, bufPrepCfg, bufSec, bufSeg, bufTileMeta);
                usStep = vk.CreateDescriptorSet(plStep, bufF, bufU, bufS, bufStepParams, bufTileMeta, bufTileDirtyA, bufTileDirtyB);

                // 5a. Dispatch GPU Prepare
                {
                    vk.ComputeListBegin();
                    vk.BindPipeline(plPrep);
                    vk.BindDescriptorSet(usPrep);
                    vk.Dispatch((uint)tilesX, (uint)tilesY, 1u);
                    vk.ComputeListEnd();
                    vk.Submit();
                    vk.Sync();
                }

                // 5b. Bit-exact pour-point throat & upstream inflow boundary setup (< 0.3 ms partial-row transfer)
                ConfigureBoundaryConditionsLocked(input, w, h, n, inBasinMask, cellFlags, bufF, bufU);

                // 5c. 30-step coupled Holocene landscape evolution
                int batchDispatches = n > 2_000_000 ? 4 : 6; // even so ping always finishes on F_FILLED / F_PING_A
                int maxBatches = Math.Max(32, (Math.Max(w, h) * 3) / (batchDispatches * 16) + 8);
                byte[] zeroStat = new byte[8];
                uint[] statBuf = new uint[16];
                bool anyIncised = false;

                void RunIter(uint initPass, uint iterPass)
                {
                    for (int b = 0; b < maxBatches; b++)
                    {
                        vk.BufferUpdate(bufS, 0UL, zeroStat);
                        vk.ComputeListBegin();
                        vk.BindPipeline(plStep);
                        vk.BindDescriptorSet(usStep);
                        if (b == 0)
                        {
                            byte[] ipc = StepPushConstant(initPass, 0u, 0u);
                            vk.PushConstants(ipc);
                            vk.Dispatch((uint)tilesX, (uint)tilesY, 1u);
                            vk.ComputeListAddBarrier();
                        }
                        for (int d = 0; d < batchDispatches; d++)
                        {
                            if (d > 0) vk.ComputeListAddBarrier();
                            uint chk = (d == batchDispatches - 1) ? 1u : 0u;
                            byte[] pc = StepPushConstant(iterPass, (uint)(d & 1), chk);
                            vk.PushConstants(pc);
                            vk.Dispatch((uint)tilesX, (uint)tilesY, 1u);
                        }
                        vk.ComputeListEnd();
                        vk.Submit();
                        vk.Sync();

                        byte[] statBytes = vk.BufferGetData(bufS, 0UL, 8UL);
                        if (statBytes.Length < 8)
                            throw new InvalidOperationException($"Stage B GPU BufferGetData(bufS) returned {statBytes.Length} bytes (expected 8).");
                        Buffer.BlockCopy(statBytes, 0, statBuf, 0, 8);
                        if (statBuf[0] == 0u)
                            break;
                    }
                }

                for (int step = 0; step < StageBPhysicsConstants.ErosionSteps; step++)
                {
                    // Weathering (every 3 steps) + Roering creep (1 substep) + Cutbank relaxation (2 substeps if step > 0 & incised)
                    {
                        vk.ComputeListBegin();
                        vk.BindPipeline(plStep);
                        vk.BindDescriptorSet(usStep);
                        bool first = true;
                        void Emit(uint passId)
                        {
                            if (!first) vk.ComputeListAddBarrier();
                            first = false;
                            byte[] pc = StepPushConstant(passId, 0u, 0u);
                            vk.PushConstants(pc);
                            vk.Dispatch((uint)tilesX, (uint)tilesY, 1u);
                        }

                        if ((step % StageBPhysicsConstants.HillSubstepsPerWeatheringStep) == 0)
                            Emit(0u);
                        for (int hs = 0; hs < StageBPhysicsConstants.HillSubstepsPerSpaceStep; hs++)
                        {
                            Emit(1u);
                            Emit(2u);
                        }
                        if (step > 0 && anyIncised)
                        {
                            for (int hs = 0; hs < StageBPhysicsConstants.CutbankSubstepsPerSpaceStep; hs++)
                            {
                                Emit(3u);
                                Emit(4u);
                            }
                        }

                        vk.ComputeListEnd();
                        vk.Submit();
                        vk.Sync();
                    }

                    // Priority-Flood depression fill
                    RunIter(5u, 6u);

                    // MFD discharge routing
                    RunIter(7u, 8u);

                    // SPACE Shields gate & sediment routing
                    RunIter(9u, 10u);

                    // Implicit soil + bedrock incision / alluvial deposition + commit
                    RunIter(11u, 12u);
                    {
                        vk.ComputeListBegin();
                        vk.BindPipeline(plStep);
                        vk.BindDescriptorSet(usStep);
                        byte[] pc = StepPushConstant(13u, 0u, 0u);
                        vk.PushConstants(pc);
                        vk.Dispatch((uint)tilesX, (uint)tilesY, 1u);
                        vk.ComputeListAddBarrier();
                        byte[] pc14 = StepPushConstant(14u, 0u, 0u);
                        vk.PushConstants(pc14);
                        vk.Dispatch((uint)tilesX, (uint)tilesY, 1u);
                        vk.ComputeListEnd();
                        vk.Submit();
                        vk.Sync();
                    }

                    if (!anyIncised)
                    {
                        byte[] incBytes = vk.BufferGetData(bufS, 16UL, 4UL);
                        if (incBytes.Length < 4)
                            throw new InvalidOperationException($"Stage B GPU BufferGetData(bufS+16) returned {incBytes.Length} bytes (expected 4).");
                        Buffer.BlockCopy(incBytes, 0, statBuf, 16, 4);
                        anyIncised = statBuf[4] != 0u;
                    }
                }

                // 5d. Read back solved fields (coalescing contiguous field spans)
                uint fieldBytes = (uint)((long)n * 4L);
                outZBedRel = new float[n];
                outHReg = new float[n];
                outZSurfRel = new float[n];
                byte[] bedRegSurfBytes = vk.BufferGetData(bufF, (ulong)((long)F_ZBED * n * 4L), fieldBytes * 3UL);
                if (bedRegSurfBytes.Length < fieldBytes * 3L)
                    throw new InvalidOperationException($"Stage B GPU readback(bed/reg/surf) returned {bedRegSurfBytes.Length} bytes (expected {fieldBytes * 3L}).");
                Buffer.BlockCopy(bedRegSurfBytes, 0, outZBedRel, 0, (int)fieldBytes);
                Buffer.BlockCopy(bedRegSurfBytes, (int)fieldBytes, outHReg, 0, (int)fieldBytes);
                Buffer.BlockCopy(bedRegSurfBytes, (int)fieldBytes * 2, outZSurfRel, 0, (int)fieldBytes);

                outZPmRel = new float[n];
                byte[] pmBytes = vk.BufferGetData(bufF, (ulong)((long)F_ZPM * n * 4L), fieldBytes);
                if (pmBytes.Length < fieldBytes)
                    throw new InvalidOperationException($"Stage B GPU readback(zPm) returned {pmBytes.Length} bytes (expected {fieldBytes}).");
                Buffer.BlockCopy(pmBytes, 0, outZPmRel, 0, (int)fieldBytes);

                outD50 = new float[n];
                outErodF = new float[n];
                outFracW = new float[n];
                byte[] geoBytes = vk.BufferGetData(bufF, (ulong)((long)F_D50 * n * 4L), fieldBytes * 3UL);
                if (geoBytes.Length < fieldBytes * 3L)
                    throw new InvalidOperationException($"Stage B GPU readback(geo) returned {geoBytes.Length} bytes (expected {fieldBytes * 3L}).");
                Buffer.BlockCopy(geoBytes, 0, outD50, 0, (int)fieldBytes);
                Buffer.BlockCopy(geoBytes, (int)fieldBytes, outErodF, 0, (int)fieldBytes);
                Buffer.BlockCopy(geoBytes, (int)fieldBytes * 2, outFracW, 0, (int)fieldBytes);

                outQ = new float[n];
                byte[] qBytes = vk.BufferGetData(bufF, (ulong)((long)F_Q * n * 4L), fieldBytes);
                if (qBytes.Length < fieldBytes)
                    throw new InvalidOperationException($"Stage B GPU readback(Q) returned {qBytes.Length} bytes (expected {fieldBytes}).");
                Buffer.BlockCopy(qBytes, 0, outQ, 0, (int)fieldBytes);
            }
            finally
            {
                vk.FreeDescriptorSet(usPrep);
                vk.FreeDescriptorSet(usStep);
                vk.FreeBuffer(bufF);
                vk.FreeBuffer(bufU);
                vk.FreeBuffer(bufS);
                vk.FreeBuffer(bufPrepCfg);
                vk.FreeBuffer(bufSec);
                vk.FreeBuffer(bufSeg);
                vk.FreeBuffer(bufStepParams);
                vk.FreeBuffer(bufTileMeta);
                vk.FreeBuffer(bufTileDirtyA);
                vk.FreeBuffer(bufTileDirtyB);
            }
        });

        // 6. Convert active solved fields to typed MikeSurvival.Units arrays
        var surfaceLocal = new Meter[n];
        var regolithDepth = new Meter[n];
        var bedrockLocal = new Meter[n];
        var grainD50 = new Meter[n];
        var bedrockErod = new Fraction[n];
        var fractureWeak = new Fraction[n];
        var bankfullQ = new DischargeM3PerSec[n];
        var initialSurf = new Meter[n];

        Parallel.For(0, h, gz =>
        {
            int row = gz * w;
            for (int gx = 0; gx < w; gx++)
            {
                int i = row + gx;
                if (!activeHaloMask[i]) continue;

                Meter bed = Meter.Max(StageBPhysicsConstants.MinBedrockElevMeters, Meter.Create(outZBedRel[i] + baseM));
                Meter reg = Meter.Max(Meter.Zero, Meter.Create(outHReg[i]));
                Meter surf = Meter.Max(StageBPhysicsConstants.MinElevMeters, bed + reg);
                Meter zInit = Meter.Max(StageBPhysicsConstants.MinElevMeters, Meter.Create(outZPmRel[i] + baseM));

                bedrockLocal[i] = bed;
                regolithDepth[i] = reg;
                surfaceLocal[i] = surf;
                initialSurf[i] = zInit;
                grainD50[i] = Meter.Max(StageBPhysicsConstants.MinD50Meters, Meter.Create(outD50[i]));
                bedrockErod[i] = Fraction.Max(Fraction.Zero, Fraction.Of(outErodF[i]));
                fractureWeak[i] = Fraction.Of(outFracW[i]).Limit01();
                if (outQ[i] > 0.0f)
                    bankfullQ[i] = DischargeM3PerSec.M3PerSec(Fraction.Of(outQ[i]));
            }
        });

        // 7. Shared CPU/GPU open-channel hydraulics & L3-bucketed stream polyline finalization
        StageBSubBasinOutput output = StageBSubBasinSolver.FinalizeFromSolvedFields(
            input,
            surfaceLocal,
            regolithDepth,
            bedrockLocal,
            grainD50,
            bedrockErod,
            fractureWeak,
            bankfullQ,
            initialSurf,
            inBasinMask);

        LastSolveWallMs = totalSw.Elapsed.TotalMilliseconds;
        return output;
    }

    public StageBInvariantResult VerifyGpuPhysicalInvariants(TerrainField terrain, UnifiedSubBasinDescriptor basin)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        if (basin is null) throw new ArgumentNullException(nameof(basin));

        var input = new StageBSubBasinInput(basin, terrain.VoronoiTerrain, terrain.Geology, terrain.ValleyDatumAslMeters);

        // Exercise the real async ThreadPool -> StageB-GPU worker thread path (identical to live play).
        var sw = Stopwatch.StartNew();
        StageBSubBasinOutput gpuOut = Task.Run(() => SolveSubBasin(input)).GetAwaiter().GetResult();
        double gpuMs = sw.Elapsed.TotalMilliseconds;

        bool[] mask = gpuOut.InBasinMask;
        int w = basin.GridWidth;
        int h = basin.GridHeight;
        int n = mask.Length;
        int inBasinCount = 0;
        bool allFiniteAndValid = true;
        double maxIncision = 0.0;
        for (int i = 0; i < n; i++)
        {
            if (!mask[i]) continue;
            inBasinCount++;
            double z = gpuOut.SurfaceElevLocalMeters[i].Meters().ToDisplayDouble();
            double reg = gpuOut.RegolithDepthMeters[i].Meters().ToDisplayDouble();
            double carve = gpuOut.BedCarveMeters[i].Meters().ToDisplayDouble();
            if (!double.IsFinite(z) || !double.IsFinite(reg) || reg < 0.0 || !double.IsFinite(carve))
                allFiniteAndValid = false;
            if (carve > maxIncision) maxIncision = carve;
        }

        // Verify zero L3 seam steps across 54 m container boundaries when unpacked into StageBCoverageManager
        // (runs via ThreadPool -> StageB-GPU worker using the canonical L8 partition!).
        terrain.AttachStageBCompute(this);
        double maxL3SeamErr = 0.0;
        try
        {
            Meter probeX = basin.CellCenterWorldXMeters(basin.PourPointCellX);
            Meter probeZ = basin.CellCenterWorldZMeters(basin.PourPointCellZ);
            Task.Run(() => terrain.EnsureStageBActiveSubBasinAround(probeX, probeZ, includeUpstreamFeedersInL8: false))
                .GetAwaiter().GetResult();

            StageBCoverageManager stageB = terrain.LocalFluvialErosion.StageBCoverage;
            stageB.GetL8SubBasins(probeX, probeZ, out _, out UnifiedSubBasinDescriptor canonicalActive, out _, includeUpstreamFeedersInL8: false);
            if (!stageB.TryGetSolvedSubBasin(canonicalActive.Id, out StageBSubBasinOutput? reconstructed) || reconstructed is null)
            {
                allFiniteAndValid = false;
            }
            else
            {
                double dx = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();
                double originX = canonicalActive.OriginXMeters.Meters().ToDisplayDouble();
                double originZ = canonicalActive.OriginZMeters.Meters().ToDisplayDouble();
                int cw = canonicalActive.GridWidth;
                int ch = canonicalActive.GridHeight;
                bool[] cmask = reconstructed.InBasinMask;
                int checkedSeamCells = 0;

                // Sample both sides of internal 54 m L3 container borders inside canonicalActive:
                // bilinear SampleElevationLocalMeters at exact L0 cell centers must match unpacked cell values
                // to < 1e-4 m with zero seam step across L3 container boundaries!
                for (int gz = 1; gz < ch - 1; gz++)
                {
                    double cellZ = originZ + (gz + 0.5) * dx;
                    long gL0Z = WorldGrid.WorldToCoordLong(WorldGridLevel.L0, Meter.Create(cellZ));
                    int l3LocalZ = WorldGrid.LocalChildIndex(gL0Z, 3);
                    bool onZSeam = l3LocalZ == 0 || l3LocalZ == StageBL3Container.SideL0 - 1;
                    for (int gx = 1; gx < cw - 1; gx++)
                    {
                        int idx = gz * cw + gx;
                        if (!cmask[idx]) continue;
                        double cellX = originX + (gx + 0.5) * dx;
                        long gL0X = WorldGrid.WorldToCoordLong(WorldGridLevel.L0, Meter.Create(cellX));
                        int l3LocalX = WorldGrid.LocalChildIndex(gL0X, 3);
                        if (!onZSeam && l3LocalX != 0 && l3LocalX != StageBL3Container.SideL0 - 1)
                            continue;

                        if (stageB.TrySampleCarved2mCell(gL0X, gL0Z, out Meter cellM, out _))
                        {
                            Meter bilM = stageB.SampleElevationLocalMeters(Meter.Create(cellX), Meter.Create(cellZ));
                            double err = Math.Abs(bilM.Meters().ToDisplayDouble() - cellM.Meters().ToDisplayDouble());
                            if (err > maxL3SeamErr) maxL3SeamErr = err;
                            checkedSeamCells++;
                        }
                    }
                }
                if (checkedSeamCells == 0)
                    allFiniteAndValid = false;
            }
        }
        finally
        {
            terrain.AttachStageBCompute(null);
        }

        double qPour = gpuOut.PourPointBankfullOutflow.CubicMetersPerSec().ToDisplayDouble();
        double vramMb = LastAllocatedVramBytes / (1024.0 * 1024.0);
        bool incisionOk = maxIncision > 0.3;
        bool runoffOk = double.IsFinite(qPour) && qPour > 0.0;
        bool seamOk = maxL3SeamErr < 1e-4;
        bool vramOk = vramMb < 450.0;
        bool timeOk = gpuMs < 10_000.0;
        bool passed = allFiniteAndValid && inBasinCount > 0 && incisionOk && runoffOk && seamOk && vramOk && timeOk;

        ChannelReachMeasurement creek = MeasureChannelReach(gpuOut, 0.15, 0.5);
        ChannelReachMeasurement bf1 = MeasureChannelReach(gpuOut, 0.6, 1.8);
        ChannelReachMeasurement river = MeasureChannelReach(gpuOut, 3.0, 1.0e9);
        ChannelReachMeasurement pourReach = MeasureChannelReach(gpuOut, 0.0, 1.0e9, 150.0);

        // Bankfull-conveyance envelope (watershed-carving-design.md 4A): the carved bed and banks contain the bankfull
        // cell-mean depth, the water footprint is the hydraulic-geometry width plus one grid cell either side, and the
        // bank-top width is the hydraulic-geometry width plus at most two cells of bank run per side.
        double envCellM = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();
        bool EnvelopeOk(ChannelReachMeasurement m, bool required, out string why)
        {
            why = "";
            if (m.SectionCount == 0)
            {
                why = required ? "no thalweg sections in the class" : "";
                return !required;
            }
            var fails = new List<string>();
            if (!(m.MedianCarveMeters >= 0.95 * m.BankfullCellDepthMeters)) fails.Add($"carve {m.MedianCarveMeters:F2} < cell-mean bankfull depth {m.BankfullCellDepthMeters:F2}");
            if (!(m.MedianBank4Meters >= 0.95 * m.BankfullCellDepthMeters)) fails.Add($"bank4 {m.MedianBank4Meters:F2} < cell-mean bankfull depth {m.BankfullCellDepthMeters:F2}");
            if (!(m.MedianWetWidthMeters <= m.HeyThorneWidthMeters + 2.0 * envCellM)) fails.Add($"wet width {m.MedianWetWidthMeters:F1} > W_hg {m.HeyThorneWidthMeters:F1} + 2 dx");
            if (!(m.MedianTopWidthMeters <= m.HeyThorneWidthMeters + 4.0 * envCellM)) fails.Add($"top width {m.MedianTopWidthMeters:F1} > W_hg {m.HeyThorneWidthMeters:F1} + 4 dx");
            why = string.Join("; ", fails);
            return fails.Count == 0;
        }

        bool creekOk = EnvelopeOk(creek, false, out string creekWhy);
        bool bf1Ok = EnvelopeOk(bf1, true, out string bf1Why);
        bool riverOk = EnvelopeOk(river, false, out string riverWhy);
        bool pourOk = EnvelopeOk(pourReach, false, out string pourWhy);
        bool channelOk = creekOk && bf1Ok && riverOk && pourOk;
        passed &= channelOk;
        string channelReport =
            $"channel[creek 0.15-0.5] {creek} ({(creekOk ? "OK" : "FAIL: " + creekWhy)}) | " +
            $"channel[~1 m3/s] {bf1} ({(bf1Ok ? "OK" : "FAIL: " + bf1Why)}) | " +
            $"channel[river>=3] {river} ({(riverOk ? "OK" : "FAIL: " + riverWhy)}) | " +
            $"channel[pour-point reach r<=150m] {pourReach} ({(pourOk ? "OK" : "FAIL: " + pourWhy)})";

        string summary =
            $"StageB GPU invariants {(passed ? "PASS" : "FAIL")} [{w}x{h}, {inBasinCount:N0} in-basin cells] " +
            $"GPU={gpuMs:F1}ms(<10s={timeOk}) VRAM={vramMb:F1}MB(<450MB={vramOk}) " +
            $"Q_pour={qPour:F3}m^3/s({runoffOk}) maxCarve={maxIncision:F3}m(>0.3m={incisionOk}) maxL3SeamErr={maxL3SeamErr:E2}m({seamOk}) channelEnvelope={channelOk}";

        return new StageBInvariantResult
        {
            Passed = passed,
            GpuSolveMs = gpuMs,
            InBasinCellCount = inBasinCount,
            PourPointQ = qPour,
            MaxIncisionMeters = maxIncision,
            MaxL3SeamErrorMeters = maxL3SeamErr,
            AllocatedVramMb = vramMb,
            Summary = summary + "\n[VERIFY-GPU-STAGEB] " + channelReport,
            ChannelReport = channelReport,
        };
    }

    private static readonly double[] ProfileOffsets = { 1.0, 2.0, 3.0, 4.0, 6.0, 8.0 };

    /// <summary>
    /// Measures median thalweg cross-section geometry (carve depth below the Stage A tread, bank height, top width
    /// at 90% bank stage, 25-75% bank angle, wet width) over every thalweg cell whose bankfull Q lies in
    /// [<paramref name="qLoM3s"/>, <paramref name="qHiM3s"/>], sampling the final bilinear bed exactly as play does.
    /// </summary>
    public static ChannelReachMeasurement MeasureChannelReach(StageBSubBasinOutput o, double qLoM3s, double qHiM3s, double nearPourRadiusM = 0.0)
    {
        UnifiedSubBasinDescriptor b = o.Basin;
        int w = o.GridWidth;
        int h = o.GridHeight;
        double cell = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double originX = b.OriginXMeters.Meters().ToDisplayDouble();
        double originZ = b.OriginZMeters.Meters().ToDisplayDouble();
        const double tMax = 14.0;
        const double dt = 0.25;
        int ns = (int)Math.Round(2.0 * tMax / dt) + 1;
        var zp = new double[ns];
        var carves = new List<double>();
        var banks = new List<double>();
        var banks4 = new List<double>();
        var tops = new List<double>();
        var angles = new List<double>();
        var wets = new List<double>();
        var qs = new List<double>();
        var slopes = new List<double>();
        var profiles = new List<double>[ProfileOffsets.Length];
        var carveProfiles = new List<double>[ProfileOffsets.Length];
        for (int pj = 0; pj < profiles.Length; pj++) { profiles[pj] = new List<double>(); carveProfiles[pj] = new List<double>(); }

        for (int gz = 4; gz < h - 4; gz++)
        {
            for (int gx = 4; gx < w - 4; gx++)
            {
                int i = gz * w + gx;
                if (!o.InBasinMask[i] || !o.IsThalweg[i] || o.IsStandingPond[i]) continue;
                double q = o.BankfullDischargeM3PerSec[i].CubicMetersPerSec().ToDisplayDouble();
                if (q < qLoM3s || q > qHiM3s) continue;
                if (nearPourRadiusM > 0.0)
                {
                    double pdx = (gx - b.PourPointCellX) * cell, pdz = (gz - b.PourPointCellZ) * cell;
                    if (pdx * pdx + pdz * pdz > nearPourRadiusM * nearPourRadiusM) continue;
                }
                double fx = o.FlowDirX[i].ToDisplayDouble();
                double fz = o.FlowDirZ[i].ToDisplayDouble();
                double len = Math.Sqrt(fx * fx + fz * fz);
                if (len < 1e-6) continue;
                double nx = -fz / len, nz = fx / len;
                double cx = b.CellCenterWorldXMeters(gx).Meters().ToDisplayDouble();
                double cz = b.CellCenterWorldZMeters(gz).Meters().ToDisplayDouble();

                bool inside = true;
                int wetSamples = 0;
                for (int k = 0; k < ns; k++)
                {
                    double t = -tMax + k * dt;
                    double px = cx + nx * t, pz = cz + nz * t;
                    int ix = (int)Math.Floor((px - originX) / cell);
                    int iz = (int)Math.Floor((pz - originZ) / cell);
                    if (ix < 1 || iz < 1 || ix >= w - 1 || iz >= h - 1 || !o.InBasinMask[iz * w + ix]) { inside = false; break; }
                    zp[k] = o.SampleElevationLocalMeters(Meter.Create(px), Meter.Create(pz)).Meters().ToDisplayDouble();
                    if (o.WaterDepthMeters[iz * w + ix] > Meter.Zero) wetSamples++;
                }
                if (!inside) continue;

                int k0 = ns / 2;
                int kTh = k0;
                for (int k = k0 - 6; k <= k0 + 6; k++) if (zp[k] < zp[kTh]) kTh = k;
                double zth = zp[kTh];
                double zTopPlus = zp[Math.Min(ns - 1, k0 + (int)Math.Round(8.0 / dt))];
                double zTopMinus = zp[Math.Max(0, k0 - (int)Math.Round(8.0 / dt))];
                double bank8 = Math.Min(zTopPlus, zTopMinus) - zth;
                double bank4 = Math.Min(
                    zp[Math.Min(ns - 1, k0 + (int)Math.Round(4.0 / dt))],
                    zp[Math.Max(0, k0 - (int)Math.Round(4.0 / dt))]) - zth;
                double bank = bank4;
                double stage = zth + Math.Max(0.9 * bank, 0.05);
                for (int pj = 0; pj < ProfileOffsets.Length; pj++)
                {
                    int po = (int)Math.Round(ProfileOffsets[pj] / dt);
                    profiles[pj].Add(0.5 * (zp[Math.Min(ns - 1, k0 + po)] + zp[Math.Max(0, k0 - po)]) - zth);
                    double carveAt = 0.0;
                    for (int sgn = -1; sgn <= 1; sgn += 2)
                    {
                        int cix = (int)Math.Floor((cx + nx * sgn * ProfileOffsets[pj] - originX) / cell);
                        int ciz = (int)Math.Floor((cz + nz * sgn * ProfileOffsets[pj] - originZ) / cell);
                        carveAt += 0.5 * o.BedCarveMeters[ciz * w + cix].Meters().ToDisplayDouble();
                    }
                    carveProfiles[pj].Add(carveAt);
                }
                double tOutPlus = tMax, tOutMinus = tMax;
                for (int k = kTh; k < ns; k++) if (zp[k] > stage) { tOutPlus = (k - kTh) * dt; break; }
                for (int k = kTh; k >= 0; k--) if (zp[k] > stage) { tOutMinus = (kTh - k) * dt; break; }

                double a25 = zth + 0.25 * Math.Max(bank, 0.05), a75 = zth + 0.75 * Math.Max(bank, 0.05);
                double ang = 0.0;
                for (int side = -1; side <= 1; side += 2)
                {
                    double t25 = -1.0, t75 = -1.0;
                    for (int k = kTh; k >= 0 && k < ns; k += side)
                    {
                        if (t25 < 0.0 && zp[k] > a25) t25 = Math.Abs(k - kTh) * dt;
                        if (t75 < 0.0 && zp[k] > a75) { t75 = Math.Abs(k - kTh) * dt; break; }
                    }
                    if (t25 < 0.0 || t75 < 0.0) t75 = t25 = 0.0;
                    double run = Math.Max(dt, t75 - t25);
                    ang += Math.Atan2(0.5 * Math.Max(bank, 0.05), run) * 180.0 / Math.PI * 0.5;
                }

                carves.Add(o.BedCarveMeters[i].Meters().ToDisplayDouble());
                banks.Add(bank8);
                banks4.Add(bank4);
                tops.Add(tOutPlus + tOutMinus);
                angles.Add(ang);
                wets.Add(wetSamples * dt);
                qs.Add(q);
                slopes.Add(o.SlopeFrac[i].RiseOverRun().ToDisplayDouble());
            }
        }

        static double Median(List<double> v)
        {
            if (v.Count == 0) return double.NaN;
            v.Sort();
            return v[v.Count / 2];
        }

        double medQ = Median(qs);
        double medS = Median(slopes);
        double htW = double.NaN, hydH = double.NaN, cellD = double.NaN;
        if (qs.Count > 0)
        {
            HydrologyField.SolveOpenChannelHydraulics(
                DischargeM3PerSec.M3PerSec(Fraction.Of(medQ)), ChannelSlope.Ratio(Fraction.Of(medS)),
                out Meter widthM, out _, out Meter centerM, out _, out _, out _);
            htW = widthM.Meters().ToDisplayDouble();
            hydH = centerM.Meters().ToDisplayDouble();
            cellD = HydrologyField.CellMeanBankfullDepth(widthM, centerM, StageBPhysicsConstants.CellSizeMeters, Meter.Zero)
                .Meters().ToDisplayDouble();
        }

        return new ChannelReachMeasurement
        {
            SectionCount = qs.Count,
            MedianQM3PerSec = medQ,
            MedianCarveMeters = Median(carves),
            MedianBankHeightMeters = Median(banks),
            MedianBank4Meters = Median(banks4),
            MedianTopWidthMeters = Median(tops),
            MedianBankAngleDeg = Median(angles),
            HeyThorneWidthMeters = htW,
            HydraulicCenterDepthMeters = hydH,
            BankfullCellDepthMeters = cellD,
            MedianWetWidthMeters = Median(wets),
            ProfileText = string.Join(" ", ProfileOffsets.Select((o, j) => $"+{o:F0}m:{Median(profiles[j]):F2}"))
                + " carve[" + string.Join(" ", ProfileOffsets.Select((o, j) => $"+{o:F0}m:{Median(carveProfiles[j]):F2}")) + "]",
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _gpuQueue.CompleteAdding();
        if (Thread.CurrentThread != _gpuThread && _gpuThread.IsAlive)
            _gpuThread.Join(TimeSpan.FromSeconds(10.0));
        _gpuQueue.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(GpuStageBCompute));
    }

    private void ConfigureBoundaryConditionsLocked(
        StageBSubBasinInput input,
        int w,
        int h,
        int n,
        bool[] inBasinMask,
        uint[] cellFlags,
        VulkanComputeDevice.GpuBuffer bufF,
        VulkanComputeDevice.GpuBuffer bufU)
    {
        VulkanComputeDevice vk = _vk!;
        UnifiedSubBasinDescriptor basin = input.Basin;
        const int halfL3 = UnifiedWatershedConstants.Cells2mPerL3 / 2; // 13

        // Helper: read contiguous row slice [rowMin..rowMax] of F_ZSURF from VRAM
        float[] ReadZSurfRows(int rowMin, int rowMax)
        {
            int rowCount = rowMax - rowMin + 1;
            long cellOff = (long)F_ZSURF * n + (long)rowMin * w;
            ulong byteOff = (ulong)(cellOff * 4L);
            ulong byteLen = (ulong)((long)rowCount * w * 4L);
            var slice = new float[rowCount * w];
            Buffer.BlockCopy(vk.BufferGetData(bufF, byteOff, byteLen), 0, slice, 0, (int)byteLen);
            return slice;
        }

        // 1. Pour-point throat: lowest InBasin cell within +/-13 cells + +/-4 collar within +1.5 m
        int ppRowMin = Math.Max(0, basin.PourPointCellZ - halfL3 - 4);
        int ppRowMax = Math.Min(h - 1, basin.PourPointCellZ + halfL3 + 4);
        float[] ppZSlice = ReadZSurfRows(ppRowMin, ppRowMax);

        int sMinX = Math.Max(1, basin.PourPointCellX - halfL3);
        int sMaxX = Math.Min(w - 2, basin.PourPointCellX + halfL3);
        int sMinZ = Math.Max(1, basin.PourPointCellZ - halfL3);
        int sMaxZ = Math.Min(h - 2, basin.PourPointCellZ + halfL3);

        int bestIdx = -1;
        float bestZ = 1.0e12f;
        for (int gz = sMinZ; gz <= sMaxZ; gz++)
        {
            int row = gz * w;
            int sRow = (gz - ppRowMin) * w;
            for (int gx = sMinX; gx <= sMaxX; gx++)
            {
                int idx = row + gx;
                if (inBasinMask[idx])
                {
                    float z = ppZSlice[sRow + gx];
                    if (z < bestZ)
                    {
                        bestZ = z;
                        bestIdx = idx;
                    }
                }
            }
        }

        if (bestIdx < 0)
        {
            int clampedX = Math.Clamp(basin.PourPointCellX, 0, w - 1);
            int clampedZ = Math.Clamp(basin.PourPointCellZ, 0, h - 1);
            bestIdx = clampedZ * w + clampedX;
            bestZ = ppZSlice[(clampedZ - ppRowMin) * w + clampedX];
        }

        int bx = bestIdx % w;
        int bz = bestIdx / w;
        float maxCollarZ = bestZ + 1.5f;
        int throatCount = 0;
        int minTouchedRow = bz;
        int maxTouchedRow = bz;

        for (int dz = -4; dz <= 4; dz++)
        {
            int nz = bz + dz;
            if ((uint)nz >= (uint)h) continue;
            int row = nz * w;
            int sRow = (nz - ppRowMin) * w;
            for (int dx0 = -4; dx0 <= 4; dx0++)
            {
                int nx = bx + dx0;
                if ((uint)nx >= (uint)w) continue;
                int nb = row + nx;
                if (inBasinMask[nb] && ppZSlice[sRow + nx] <= maxCollarZ)
                {
                    cellFlags[nb] |= FlagOutlet | FlagPourThroat | FlagBorderRing;
                    throatCount++;
                    if (nz < minTouchedRow) minTouchedRow = nz;
                    if (nz > maxTouchedRow) maxTouchedRow = nz;
                }
            }
        }

        if (throatCount == 0)
            cellFlags[bestIdx] |= FlagOutlet | FlagPourThroat | FlagBorderRing;

        // Upload only the touched rows of U_FLAGS (typically <= 9 rows = ~50 KB)
        int flagRowCount = maxTouchedRow - minTouchedRow + 1;
        int flagCellStart = minTouchedRow * w;
        var flagPatch = new byte[flagRowCount * w * 4];
        Buffer.BlockCopy(cellFlags, flagCellStart * 4, flagPatch, 0, flagPatch.Length);
        vk.BufferUpdate(bufU, (ulong)(flagCellStart * 4), flagPatch);

        // 2. Upstream entry inflows: route each upstream sub-basin's bankfull outflow into the lowest interior thalweg cell
        UnifiedUpstreamEntryCell[] entries = basin.UpstreamEntryCells;
        if (entries.Length == 0) return;

        var inflowAdds = new Dictionary<int, double>(entries.Length);
        for (int e = 0; e < entries.Length; e++)
        {
            UnifiedUpstreamEntryCell entry = entries[e];
            DischargeM3PerSec upQ;
            if (input.UpstreamBankfullOutflows.TryGetValue(entry.UpstreamId, out DischargeM3PerSec measured)
                && measured > DischargeM3PerSec.Zero)
            {
                upQ = measured;
            }
            else
            {
                Meter exM = basin.CellCenterWorldXMeters(Math.Clamp(entry.CellX, 0, w - 1));
                Meter ezM = basin.CellCenterWorldZMeters(Math.Clamp(entry.CellZ, 0, h - 1));
                upQ = input.Voronoi.SampleMeanAnnualDischargeM3PerSec(exM, ezM) * StageBPhysicsConstants.BankfullFlowScaleFrac;
            }

            double upQVal = upQ.CubicMetersPerSec().ToDisplayDouble();
            if (upQVal <= 0.0) continue;

            int minX = Math.Max(1, entry.CellX - halfL3);
            int maxX = Math.Min(w - 2, entry.CellX + halfL3);
            int minZ = Math.Max(1, entry.CellZ - halfL3);
            int maxZ = Math.Min(h - 2, entry.CellZ + halfL3);
            if (minX > maxX || minZ > maxZ) continue;

            float[] eZSlice = ReadZSurfRows(minZ, maxZ);
            int bestInteriorIdx = -1;
            float bestInteriorZ = 1.0e12f;
            int bestFallbackIdx = -1;
            float bestFallbackZ = 1.0e12f;

            for (int gz = minZ; gz <= maxZ; gz++)
            {
                int row = gz * w;
                int sRow = (gz - minZ) * w;
                for (int gx = minX; gx <= maxX; gx++)
                {
                    int idx = row + gx;
                    if (!inBasinMask[idx] || (cellFlags[idx] & FlagOutlet) != 0u) continue;
                    float z = eZSlice[sRow + gx];
                    if (z < bestFallbackZ)
                    {
                        bestFallbackZ = z;
                        bestFallbackIdx = idx;
                    }
                    if (inBasinMask[idx - 1] && inBasinMask[idx + 1] && inBasinMask[idx - w] && inBasinMask[idx + w]
                        && z < bestInteriorZ)
                    {
                        bestInteriorZ = z;
                        bestInteriorIdx = idx;
                    }
                }
            }

            int chosen = bestInteriorIdx >= 0 ? bestInteriorIdx : bestFallbackIdx;
            if (chosen >= 0)
            {
                inflowAdds.TryGetValue(chosen, out double prev);
                inflowAdds[chosen] = prev + upQVal;
            }
        }

        var oneFloat = new float[1];
        var oneBytes = new byte[4];
        foreach (KeyValuePair<int, double> kv in inflowAdds)
        {
            ulong byteOff = (ulong)(((long)F_BASEQ * n + kv.Key) * 4L);
            Buffer.BlockCopy(vk.BufferGetData(bufF, byteOff, 4UL), 0, oneFloat, 0, 4);
            oneFloat[0] += (float)kv.Value;
            Buffer.BlockCopy(oneFloat, 0, oneBytes, 0, 4);
            vk.BufferUpdate(bufF, byteOff, oneBytes);
        }
    }

    private static void BuildBasinMasks(
        UnifiedSubBasinDescriptor basin,
        int w,
        int h,
        int tilesX,
        int tilesY,
        out bool[] inBasinMask,
        out bool[] activeHaloMask,
        out uint[] cellFlags,
        out uint[] tileMeta)
    {
        int n = w * h;
        inBasinMask = new bool[n];
        activeHaloMask = new bool[n];
        cellFlags = new uint[n];
        tileMeta = new uint[tilesX * tilesY];

        const int cellsPerL3 = UnifiedWatershedConstants.Cells2mPerL3;
        (long Ix, long Iz)[] interiorL3 = basin.InteriorL3Cells;

        if (interiorL3.Length > 0)
        {
            long originL3Ix = basin.OriginL3Ix;
            long originL3Iz = basin.OriginL3Iz;
            int maxL3CountX = w / cellsPerL3;
            int maxL3CountZ = h / cellsPerL3;
            var activeSet = new HashSet<(long Ix, long Iz)>(interiorL3.Length * 2);

            for (int i = 0; i < interiorL3.Length; i++)
            {
                (long ix, long iz) = interiorL3[i];
                activeSet.Add((ix, iz));
                for (int d = 0; d < 8; d++)
                {
                    long nx = ix + Dx8[d];
                    long nz = iz + Dz8[d];
                    if (nx >= originL3Ix && nx < originL3Ix + maxL3CountX &&
                        nz >= originL3Iz && nz < originL3Iz + maxL3CountZ)
                    {
                        activeSet.Add((nx, nz));
                    }
                }
            }

            bool[] inMaskLocal = inBasinMask;
            Parallel.For(0, interiorL3.Length, i =>
            {
                (long ix, long iz) = interiorL3[i];
                int bx = (int)((ix - originL3Ix) * cellsPerL3);
                int bz = (int)((iz - originL3Iz) * cellsPerL3);
                for (int lz = 0; lz < cellsPerL3; lz++)
                {
                    int row = (bz + lz) * w + bx;
                    for (int lx = 0; lx < cellsPerL3; lx++)
                        inMaskLocal[row + lx] = true;
                }
            });

            var activeL3Tiles = new (long Ix, long Iz)[activeSet.Count];
            activeSet.CopyTo(activeL3Tiles);
            bool[] haloMaskLocal = activeHaloMask;
            Parallel.For(0, activeL3Tiles.Length, ti =>
            {
                (long ix, long iz) = activeL3Tiles[ti];
                int bx = (int)((ix - originL3Ix) * cellsPerL3);
                int bz = (int)((iz - originL3Iz) * cellsPerL3);
                for (int lz = 0; lz < cellsPerL3; lz++)
                {
                    int row = (bz + lz) * w + bx;
                    for (int lx = 0; lx < cellsPerL3; lx++)
                        haloMaskLocal[row + lx] = true;
                }
            });
        }
        else
        {
            for (int gz = 0; gz < h; gz++)
            {
                int row = gz * w;
                for (int gx = 0; gx < w; gx++)
                {
                    activeHaloMask[row + gx] = true;
                    if (gx > 0 && gx < w - 1 && gz > 0 && gz < h - 1)
                        inBasinMask[row + gx] = true;
                }
            }
        }

        bool[] inM = inBasinMask;
        bool[] haloM = activeHaloMask;
        uint[] flagsArr = cellFlags;
        uint[] metaArr = tileMeta;

        Parallel.For(0, tilesY, ty =>
        {
            int zStart = ty * TileSize;
            int zEnd = Math.Min(h, zStart + TileSize);
            for (int tx = 0; tx < tilesX; tx++)
            {
                int xStart = tx * TileSize;
                int xEnd = Math.Min(w, xStart + TileSize);
                uint tBits = 0u;
                for (int gz = zStart; gz < zEnd; gz++)
                {
                    int row = gz * w;
                    for (int gx = xStart; gx < xEnd; gx++)
                    {
                        int i = row + gx;
                        bool inB = inM[i];
                        bool halo = haloM[i];
                        uint fl = 0u;
                        if (inB)
                        {
                            fl = FlagInBasin | FlagActiveHalo;
                            tBits |= TileHasHalo | TileHasPfCell | TileHasInBasin;
                        }
                        else
                        {
                            fl = FlagOutlet | (halo ? FlagActiveHalo : 0u);
                            if (halo)
                            {
                                tBits |= TileHasHalo;
                                if (HasInBasinNeighbor8(gx, gz, w, h, inM))
                                {
                                    fl |= FlagBorderRing;
                                    tBits |= TileHasPfCell;
                                }
                            }
                        }
                        flagsArr[i] = fl;
                    }
                }
                metaArr[ty * tilesX + tx] = tBits;
            }
        });
    }

    private static bool HasInBasinNeighbor8(int gx, int gz, int w, int h, bool[] inBasinMask)
    {
        for (int d = 0; d < 8; d++)
        {
            int nx = gx + Dx8[d];
            int nz = gz + Dz8[d];
            if ((uint)nx < (uint)w && (uint)nz < (uint)h && inBasinMask[nz * w + nx])
                return true;
        }
        return false;
    }

    private static void ComputeElevationBase(
        UnifiedSubBasinDescriptor basin,
        VoronoiRockiesTerrain voronoi,
        double voronoiDatum,
        double cell0X,
        double cell0Z,
        int w,
        int h,
        double dx,
        out double baseM,
        out double refHi)
    {
        double minAsl = basin.MinElevAslMeters.Meters().ToDisplayDouble();
        double maxAsl = basin.MaxElevAslMeters.Meters().ToDisplayDouble();
        if (maxAsl > minAsl)
        {
            // Center baseM at the midpoint of the basin's local relief so |z - baseM| <= relief/2,
            // keeping float32 ULP well below PriorityFloodEps (1e-4 m) even on 1,600 m alpine basins.
            double midLocal = 0.5 * ((minAsl - voronoiDatum) + (maxAsl - voronoiDatum));
            baseM = Math.Round(midLocal);
        }
        else
        {
            double lo = double.MaxValue, hi = double.MinValue;
            int sx = Math.Max(1, w / 8);
            int sz = Math.Max(1, h / 8);
            for (int gz = 0; gz < h; gz += sz)
            {
                Meter wz = Meter.Create(cell0Z + gz * dx);
                for (int gx = 0; gx < w; gx += sx)
                {
                    double e = voronoi.SampleLocalElevationMeters(Meter.Create(cell0X + gx * dx), wz).Meters().ToDisplayDouble();
                    if (e < lo) lo = e;
                    if (e > hi) hi = e;
                }
            }
            baseM = lo <= hi ? Math.Round(0.5 * (lo + hi)) : 0.0;
        }
        refHi = Math.Round(baseM + voronoiDatum);
    }

    private static void PopulatePrepConfig(
        uint[] cfg,
        int w, int h, int n, int tilesX, int patchW, int patchH,
        int ribOff, int ribCnt, int fltOff, int fltCnt,
        int voronoiSeed, RockiesGeologyField geology,
        double dx, double cellArea, double resampleSpacing,
        int gi0x, double gf0x, int gi0z, double gf0z,
        double baseM, double refHi, double voronoiDatum,
        double padOriginX, double padOriginZ, double cell0X, double cell0Z)
    {
        SetU(cfg, CfgW, (uint)w);
        SetU(cfg, CfgH, (uint)h);
        SetU(cfg, CfgTotal, (uint)n);
        SetU(cfg, CfgTilesX, (uint)tilesX);
        SetU(cfg, CfgPatchW, (uint)patchW);
        SetU(cfg, CfgPatchH, (uint)patchH);
        SetU(cfg, CfgRibOff, (uint)ribOff);
        SetU(cfg, CfgRibCnt, (uint)ribCnt);
        SetU(cfg, CfgFltOff, (uint)fltOff);
        SetU(cfg, CfgFltCnt, (uint)fltCnt);
        SetI(cfg, CfgVoronoiSeed, voronoiSeed);
        SetU(cfg, CfgHasGeoDatum, geology.ValleyDatumAslMeters.HasValue ? 1u : 0u);

        SetF(cfg, CfgDx, dx);
        SetF(cfg, CfgCellArea, cellArea);
        SetF(cfg, CfgInvResample, 1.0 / resampleSpacing);
        SetI(cfg, CfgPatchGi0x, gi0x);
        SetF(cfg, CfgPatchGf0x, gf0x);
        SetI(cfg, CfgPatchGi0z, gi0z);
        SetF(cfg, CfgPatchGf0z, gf0z);
        SetF(cfg, CfgBaseM, baseM);
        SetF(cfg, CfgRefOff, refHi - voronoiDatum - baseM);
        SetF(cfg, CfgRefHi, refHi);
        SetF(cfg, CfgMinElevRel, StageBPhysicsConstants.MinElevMeters.Meters().ToDisplayDouble() - baseM);
        SetF(cfg, CfgMinBedRel, StageBPhysicsConstants.MinBedrockElevMeters.Meters().ToDisplayDouble() - baseM);
        SetF(cfg, CfgGeoDatum, geology.ValleyDatumAslMeters?.Meters().ToDisplayDouble() ?? 0.0);

        double phaseA = HashUnit(geology.Seed, 101) * 2.0 * Math.PI;
        double phaseB = HashUnit(geology.Seed, 203) * 2.0 * Math.PI;
        double phaseC = HashUnit(geology.Seed, 307) * 2.0 * Math.PI;
        SetF(cfg, CfgPa1, Mod2Pi(0.018 * cell0X + phaseA));
        SetF(cfg, CfgPb1, Mod2Pi(0.016 * cell0Z + phaseB));
        SetF(cfg, CfgPc1, Mod2Pi(0.025 * cell0X + 0.021 * cell0Z + phaseC));
        SetF(cfg, CfgPh1, Mod2Pi(0.09 * cell0X + phaseB));
        SetF(cfg, CfgPh2, Mod2Pi(0.11 * cell0Z + phaseC));

        // Physics constants from StageBPhysicsConstants
        SetF(cfg, CfgRibBedLift, StageBPhysicsConstants.RibBedrockLiftFrac.ToDisplayDouble());
        SetF(cfg, CfgRibSoilDisplace, StageBPhysicsConstants.RibSoilDisplaceFrac.ToDisplayDouble());
        SetF(cfg, CfgMinRibReg, StageBPhysicsConstants.MinRibRegolithMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgFaultBedDip, StageBPhysicsConstants.FaultBedrockDipFrac.ToDisplayDouble());
        SetF(cfg, CfgLithSlopeLow, StageBPhysicsConstants.LithReliefSlopeLowFrac.ToDisplayDouble());
        SetF(cfg, CfgLithSlopeHigh, StageBPhysicsConstants.LithReliefSlopeHighFrac.ToDisplayDouble());
        SetF(cfg, CfgBaseWeathStep, StageBPhysicsConstants.SoilProdP0PerYearMeters.Meters().ToDisplayDouble()
            * StageBPhysicsConstants.WeatheringStepYears.Years().ToDisplayDouble());
        SetF(cfg, CfgMinLithWeath, StageBPhysicsConstants.MinLithWeathFactorFrac.ToDisplayDouble());
        SetF(cfg, CfgMaxLithWeath, StageBPhysicsConstants.MaxLithWeathFactorFrac.ToDisplayDouble());
        SetF(cfg, CfgFracWeathBoost, StageBPhysicsConstants.FractureWeathBoostFrac.ToDisplayDouble());
        SetF(cfg, CfgFrostLowAsl, StageBPhysicsConstants.FrostCrackLowAslMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgFrostPeakAsl, StageBPhysicsConstants.FrostCrackPeakAslMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgFrostHighAsl, StageBPhysicsConstants.FrostCrackHighAslMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgFrostPeakBoost, StageBPhysicsConstants.FrostCrackPeakBoostFrac.ToDisplayDouble());
        SetF(cfg, CfgFrostNorthBias, StageBPhysicsConstants.FrostCrackNorthBiasFrac.ToDisplayDouble());
        SetF(cfg, CfgFrostHighTaper, StageBPhysicsConstants.FrostCrackHighTaperFrac.ToDisplayDouble());
        SetF(cfg, CfgRockSoilDens, StageBPhysicsConstants.RockToSoilDensityRatioFrac.ToDisplayDouble());
        SetF(cfg, CfgGranBaseCdf, StageBPhysicsConstants.GraniticBaseCdfFrac.ToDisplayDouble());
        SetF(cfg, CfgGranFracCdf, StageBPhysicsConstants.GraniticFractureCdfBoostFrac.ToDisplayDouble());
        SetF(cfg, CfgBaseHillDiff, StageBPhysicsConstants.BaseHillslopeDiffusivityM2PerYr.M2PerYear().ToDisplayDouble());
        SetF(cfg, CfgNorthDiffGain, StageBPhysicsConstants.NorthAspectDiffusivityGainM2PerYr.M2PerYear().ToDisplayDouble());
        SetF(cfg, CfgSolifDiffGain, StageBPhysicsConstants.SolifluctionDiffusivityGainM2PerYr.M2PerYear().ToDisplayDouble());
        SetF(cfg, CfgSolifLowAsl, StageBPhysicsConstants.SolifluctionLowAslMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgSolifHighAsl, StageBPhysicsConstants.SolifluctionHighAslMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgHillDtOverArea, StageBPhysicsConstants.HillSubstepYears.Years().ToDisplayDouble() / cellArea);
        SetF(cfg, CfgAlpineLowAsl, StageBPhysicsConstants.AlpineElevLowAslMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgAlpineHighAsl, StageBPhysicsConstants.AlpineElevHighAslMeters.Meters().ToDisplayDouble());
        SetF(cfg, CfgBaseRunoffMps, StageBPhysicsConstants.BaseRunoffRateMps.Mps().ToDisplayDouble());
        SetF(cfg, CfgAlpineRunoffMps, StageBPhysicsConstants.AlpineRunoffRateMps.Mps().ToDisplayDouble());
        SetF(cfg, CfgBankfullScale, StageBPhysicsConstants.BankfullFlowScaleFrac.ToDisplayDouble());
        SetF(cfg, CfgBedrockErodK, StageBPhysicsConstants.BedrockErodibilityKPerYear.PerYear().ToDisplayDouble());

        // 5 ApplyMicroFacetsFast 64-bit lattice origins (OriginTectonic = 0)
        double mx0 = padOriginX * 0.0005 + 3.7;
        double mz0 = padOriginZ * 0.0005 - 8.1;
        var noiseCalls = new (double X, double Z)[]
        {
            (padOriginX * 0.0045 + 4.3, padOriginZ * 0.0045 - 7.2),
            (padOriginX * 0.022 - 1.9, padOriginZ * 0.022 + 5.3),
            (mx0, mz0),
            ((0.8 * mx0 - 0.6 * mz0) * 2.05, (0.6 * mx0 + 0.8 * mz0) * 2.05),
            (padOriginX * 0.0055 - 2.1, padOriginZ * 0.0055 + 6.4),
        };
        for (int k = 0; k < 5; k++)
        {
            int b = CfgNoiseBase + k * 6;
            long lx = (long)Math.Floor(noiseCalls[k].X);
            long lz = (long)Math.Floor(noiseCalls[k].Z);
            SetU(cfg, b, unchecked((uint)lx));
            SetU(cfg, b + 1, unchecked((uint)(lx >> 32)));
            SetF(cfg, b + 2, noiseCalls[k].X - lx);
            SetU(cfg, b + 3, unchecked((uint)lz));
            SetU(cfg, b + 4, unchecked((uint)(lz >> 32)));
            SetF(cfg, b + 5, noiseCalls[k].Z - lz);
        }

        for (int i = 0; i < 16; i++)
        {
            SetF(cfg, CfgGdxBase + i, GradDirX[i]);
            SetF(cfg, CfgGdzBase + i, GradDirZ[i]);
        }
    }

    private static GpuStepParams BuildStepParams(int w, int h, int n, int tilesX, int tilesY, double baseM, int channelBedSearchRadiusCells)
    {
        double dx = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double cellArea = StageBPhysicsConstants.CellAreaM2.SquareMeters().ToDisplayDouble();
        double dtYears = StageBPhysicsConstants.ErosionStepYears.Years().ToDisplayDouble();
        double critShields = StageBPhysicsConstants.CriticalShieldsTauStarFrac.ToDisplayDouble();
        double d84 = HydrologyField.RrD84.Meters().ToDisplayDouble();

        return new GpuStepParams
        {
            W = (uint)w,
            H = (uint)h,
            Total = (uint)n,
            TilesX = (uint)tilesX,
            TilesY = (uint)tilesY,
            Dx = (float)dx,
            InvDx = (float)(1.0 / dx),
            CellArea = (float)cellArea,
            DtYears = (float)dtYears,
            InvHStarWeath = (float)(1.0 / StageBPhysicsConstants.SoilProdDepthScaleHStarMeters.Meters().ToDisplayDouble()),
            MaxWeathCut = (float)StageBPhysicsConstants.MaxWeatheringBedCutPerStepMeters.Meters().ToDisplayDouble(),
            MinBedRel = (float)(StageBPhysicsConstants.MinBedrockElevMeters.Meters().ToDisplayDouble() - baseM),
            InvHillScSq = (float)(1.0 / StageBPhysicsConstants.HillsideCriticalSlopeScSqFrac.ToDisplayDouble()),
            HillMaxAngle = (float)(dx * StageBPhysicsConstants.HillsideReposeSlopeTanFrac.ToDisplayDouble()),
            MaxHillRatio = (float)StageBPhysicsConstants.MaxHillRatioFrac.ToDisplayDouble(),
            MaxSlopeRatioSq = (float)StageBPhysicsConstants.MaxSlopeRatioSqFrac.ToDisplayDouble(),
            HillFluxCap = (float)StageBPhysicsConstants.HillFluxCapFrac.ToDisplayDouble(),
            SlumpCap = (float)StageBPhysicsConstants.SlumpCapFrac.ToDisplayDouble(),
            CutbankMaxAngle = (float)(dx * StageBPhysicsConstants.ReposeSlopeTanFrac.ToDisplayDouble()),
            InciseRampTop = 0.25f,
            PfEps = (float)StageBPhysicsConstants.PriorityFloodEpsMeters.Meters().ToDisplayDouble(),
            MfdChannelGate = (float)StageBPhysicsConstants.MfdChannelQGate.CubicMetersPerSec().ToDisplayDouble(),
            InvRefRunoffScale = (float)(1.0 / StageBPhysicsConstants.RefRunoffScaleMps.Mps().ToDisplayDouble()),
            HeyThorne = (float)StageBPhysicsConstants.HeyThorneWidthCoeff.ToDisplayDouble(),
            CoverCap = (float)StageBPhysicsConstants.CoverCapMeters.Meters().ToDisplayDouble(),
            InvAlluvHStar = (float)(1.0 / StageBPhysicsConstants.AlluvialShieldScaleHStarMeters.Meters().ToDisplayDouble()),
            FineD50 = (float)StageBPhysicsConstants.AlluvialFineD50Meters.Meters().ToDisplayDouble(),
            ManningN = (float)StageBPhysicsConstants.ManningN.N().ToDisplayDouble(),
            RhoG = (float)(StageBPhysicsConstants.RhoWaterKgPerM3.KgPerM3().ToDisplayDouble()
                * StageBPhysicsConstants.GravityMps2Frac.ToDisplayDouble()),
            InvSubmergedRhoG = (float)(1.0 / StageBPhysicsConstants.SubmergedRhoGFrac.ToDisplayDouble()),
            CritShields = (float)critShields,
            ShieldsRampTop = (float)(critShields * StageBPhysicsConstants.ShieldsRampTopMultFrac.ToDisplayDouble()),
            SoilK = (float)StageBPhysicsConstants.SoilErodibilityKPerYear.PerYear().ToDisplayDouble(),
            BedRet = (float)StageBPhysicsConstants.BedrockRetainedFrac.ToDisplayDouble(),
            DepRatioG = (float)StageBPhysicsConstants.SedimentDepositionRatioGFrac.ToDisplayDouble(),
            MinSlopeGate = 1.0e-6f,
            MinQGate = 1.0e-6f,
            Gravity = (float)StageBPhysicsConstants.GravityMps2Frac.ToDisplayDouble(),
            D84 = (float)d84,
            D84Cubed = (float)(d84 * d84 * d84),
            RrCoeff = (float)HydrologyField.RrCoefficient.ToDisplayDouble(),
            RrExpLow = (float)HydrologyField.RrLowExponent.ToDisplayDouble(),
            RrTransQ = (float)HydrologyField.RrTransitionQStar.ToDisplayDouble(),
            RrTransPow = (float)HydrologyField.RrTransitionPower.ToDisplayDouble(),
            RrTransExp = (float)HydrologyField.RrTransitionExponent.ToDisplayDouble(),
            MinHydSlope = (float)StageBPhysicsConstants.MinHydSlope.RiseOverRun().ToDisplayDouble(),
            ConvRadius = (uint)channelBedSearchRadiusCells,
        };
    }

    // Mirrors RockiesGeologyField.CreateTileLithologyContext deterministically from geology.Seed
    private static void BuildGeologySegments(
        int seed,
        double minX, double minZ, double maxX, double maxZ,
        double refX, double refZ,
        out float[] segData, out int ribOff, out int ribCnt, out int fltOff, out int fltCnt)
    {
        const double cellSpan = 180.0;
        const double reachMult = 3.5;
        const double hostBaseMpa = 9.1;

        int minCx = (int)Math.Floor(minX / cellSpan) - 1;
        int maxCx = (int)Math.Floor(maxX / cellSpan) + 1;
        int minCz = (int)Math.Floor(minZ / cellSpan) - 1;
        int maxCz = (int)Math.Floor(maxZ / cellSpan) + 1;

        var ribs = new List<float>(256);
        var faults = new List<float>(256);

        for (int cz = minCz; cz <= maxCz; cz++)
        {
            double oz = cellSpan * cz;
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                double ox = cellSpan * cx;

                if (HashCellUnit(seed, cx, cz, 11) < 0.72)
                {
                    double ax = ox + cellSpan * HashCellUnit(seed, cx, cz, 12);
                    double az = oz + cellSpan * (0.05 + 0.25 * HashCellUnit(seed, cx, cz, 13));
                    double bx = ox + cellSpan * HashCellUnit(seed, cx, cz, 14);
                    double bz = oz + cellSpan * (0.70 + 0.25 * HashCellUnit(seed, cx, cz, 15));
                    double halfW = 10.0 + 6.0 * HashCellUnit(seed, cx, cz, 16);
                    double peakMpa = 12.8 + 2.0 * HashCellUnit(seed, cx, cz, 17);
                    double benchM = 0.45 + 0.35 * HashCellUnit(seed, cx, cz, 18);
                    double curveAmp = 8.0 * (HashCellUnit(seed, cx, cz, 19) - 0.5);
                    double curvePhase = Math.PI * HashCellUnit(seed, cx, cz, 20);
                    double pad = halfW * reachMult + Math.Abs(curveAmp);
                    double sMinX = Math.Min(ax, bx) - pad;
                    double sMaxX = Math.Max(ax, bx) + pad;
                    double sMinZ = Math.Min(az, bz) - pad;
                    double sMaxZ = Math.Max(az, bz) + pad;

                    if (sMaxX >= minX && sMinX <= maxX && sMaxZ >= minZ && sMinZ <= maxZ)
                    {
                        double abx = bx - ax, abz = bz - az;
                        double abLenSq = abx * abx + abz * abz;
                        double invAbLenSq = abLenSq > 1e-12 ? 1.0 / abLenSq : 0.0;
                        double invLen = abLenSq > 1e-12 ? 1.0 / Math.Sqrt(abLenSq) : 0.0;
                        ribs.Add((float)(ax - refX));
                        ribs.Add((float)(az - refZ));
                        ribs.Add((float)abx);
                        ribs.Add((float)abz);
                        ribs.Add((float)invAbLenSq);
                        ribs.Add((float)(-abz * invLen));
                        ribs.Add((float)(abx * invLen));
                        ribs.Add((float)(1.0 / halfW));
                        ribs.Add((float)(peakMpa - hostBaseMpa));
                        ribs.Add((float)benchM);
                        ribs.Add((float)curveAmp);
                        ribs.Add((float)curvePhase);
                        ribs.Add((float)(sMinX - refX));
                        ribs.Add((float)(sMaxX - refX));
                        ribs.Add((float)(sMinZ - refZ));
                        ribs.Add((float)(sMaxZ - refZ));
                    }
                }

                if (HashCellUnit(seed, cx, cz, 31) < 0.65)
                {
                    double ax = ox + cellSpan * (0.05 + 0.25 * HashCellUnit(seed, cx, cz, 32));
                    double az = oz + cellSpan * HashCellUnit(seed, cx, cz, 33);
                    double bx = ox + cellSpan * (0.70 + 0.25 * HashCellUnit(seed, cx, cz, 34));
                    double bz = oz + cellSpan * HashCellUnit(seed, cx, cz, 35);
                    double halfW = 8.5 + 5.5 * HashCellUnit(seed, cx, cz, 36);
                    double peakWeak = 0.87 + 0.08 * HashCellUnit(seed, cx, cz, 37);
                    double wanderAmp = 7.0 * (HashCellUnit(seed, cx, cz, 38) - 0.5);
                    double wanderPhase = 2.0 * Math.PI * HashCellUnit(seed, cx, cz, 39);
                    double pad = halfW * reachMult + Math.Abs(wanderAmp);
                    double sMinX = Math.Min(ax, bx) - pad;
                    double sMaxX = Math.Max(ax, bx) + pad;
                    double sMinZ = Math.Min(az, bz) - pad;
                    double sMaxZ = Math.Max(az, bz) + pad;

                    if (sMaxX >= minX && sMinX <= maxX && sMaxZ >= minZ && sMinZ <= maxZ)
                    {
                        double abx = bx - ax, abz = bz - az;
                        double abLenSq = abx * abx + abz * abz;
                        double invAbLenSq = abLenSq > 1e-12 ? 1.0 / abLenSq : 0.0;
                        double invLen = abLenSq > 1e-12 ? 1.0 / Math.Sqrt(abLenSq) : 0.0;
                        faults.Add((float)(ax - refX));
                        faults.Add((float)(az - refZ));
                        faults.Add((float)abx);
                        faults.Add((float)abz);
                        faults.Add((float)invAbLenSq);
                        faults.Add((float)(-abz * invLen));
                        faults.Add((float)(abx * invLen));
                        faults.Add((float)(1.0 / halfW));
                        faults.Add((float)peakWeak);
                        faults.Add((float)wanderAmp);
                        faults.Add((float)wanderPhase);
                        faults.Add(0.0f);
                        faults.Add((float)(sMinX - refX));
                        faults.Add((float)(sMaxX - refX));
                        faults.Add((float)(sMinZ - refZ));
                        faults.Add((float)(sMaxZ - refZ));
                    }
                }
            }
        }

        ribOff = 0;
        ribCnt = ribs.Count / 16;
        fltOff = ribs.Count;
        fltCnt = faults.Count / 16;
        int totalFloats = ribs.Count + faults.Count;
        if (totalFloats == 0)
        {
            segData = new float[4];
            return;
        }
        segData = new float[totalFloats];
        ribs.CopyTo(segData, 0);
        faults.CopyTo(segData, fltOff);
    }

    private static float[] BuildGradDirs(bool isSin)
    {
        var dirs = new float[16];
        double step = 2.0 * Math.PI / 16.0;
        for (int i = 0; i < 16; i++)
            dirs[i] = (float)(isSin ? Math.Sin(step * i) : Math.Cos(step * i));
        return dirs;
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

    private static double HashCellUnit(int seed, int cx, int cz, int salt)
    {
        unchecked
        {
            ulong z = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL
                    ^ (ulong)(uint)cx * 0xBF58476D1CE4E5B9UL
                    ^ (ulong)(uint)cz * 0x94D049BB133111EBUL
                    ^ (ulong)(uint)salt * 0xD1B54A32D192ED03UL;
            z ^= z >> 30;
            z *= 0xBF58476D1CE4E5B9UL;
            z ^= z >> 27;
            z *= 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53));
        }
    }

    private static double Mod2Pi(double a)
    {
        const double twoPi = 2.0 * Math.PI;
        a %= twoPi;
        return a < 0.0 ? a + twoPi : a;
    }

    private static void SetU(uint[] a, int k, uint v) => a[k] = v;
    private static void SetI(uint[] a, int k, int v) => a[k] = unchecked((uint)v);
    private static void SetF(uint[] a, int k, double v) => a[k] = BitConverter.SingleToUInt32Bits((float)v);

    private static byte[] StepPushConstant(uint passId, uint ping, uint checkChange)
    {
        var pc = new uint[4] { passId, ping, checkChange, 0u };
        return ToBytes(pc);
    }

    private static byte[] ToBytes<T>(T[] arr) where T : struct
    {
        int len = arr.Length * Marshal.SizeOf<T>();
        var bytes = new byte[len];
        Buffer.BlockCopy(arr, 0, bytes, 0, len);
        return bytes;
    }

    private static byte[] StructToBytes<T>(T value) where T : struct
    {
        int size = Marshal.SizeOf<T>();
        var bytes = new byte[size];
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(value, ptr, false);
            Marshal.Copy(ptr, bytes, 0, size);
            return bytes;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }
}
