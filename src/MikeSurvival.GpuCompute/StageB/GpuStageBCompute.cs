using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Standalone Vulkan GPU compute engine (Silk.NET.Vulkan + Shaderc) for continuous 2 m
/// Stage B Holocene landscape evolution over natural ridgeline-bounded sub-basins.
/// Implements <see cref="IStageBSubBasinCompute"/> using <see cref="StageBPhysicsConstants"/>,
/// direct contiguous Stage A L2 (18 m) patch sampling, active-tile skipping, and L3 page publication.
/// </summary>
public sealed partial class GpuStageBCompute : IStageBSubBasinCompute, IDisposable
{
    internal const int FloatFields = StageBLayout.FloatFields;
    internal const int UintFields = StageBLayout.UintFields;
    internal const int TileSize = StageBLayout.TileSize;

    // Persistent & transient float field indices (delegating to StageBLayout).
    internal const int F_ZBED = StageBLayout.FieldBedrockMeters;
    internal const int F_HREG = StageBLayout.FieldRegolithDepthMeters;
    internal const int F_ZSURF = StageBLayout.FieldSurfaceMeters;
    internal const int F_ERODF = StageBLayout.FieldBedrockErodibility;
    internal const int F_D50 = StageBLayout.FieldGrainD50Meters;
    internal const int F_Q = StageBLayout.FieldDischargeM3PerSec;
    internal const int F_SEDE = StageBLayout.FieldSedimentExportM3;
    internal const int F_STAGE = StageBLayout.FieldStageMeters;
    internal const int F_GRADE = StageBLayout.FieldSlopeGrade;
    internal const int F_MOBILITY = StageBLayout.FieldMobilityFrac;

    // Cell and tile-directory flags (delegating to StageBLayout).
    internal const uint FlagInBasin = StageBLayout.FlagInBasin;
    internal const uint FlagActiveHalo = StageBLayout.FlagActiveHalo;
    internal const uint FlagOutletCell = StageBLayout.FlagOutletCell;
    internal const uint TileHasHalo = StageBLayout.TileHasHalo;
    internal const uint TileHasInBasin = StageBLayout.TileHasInBasin;

    // Exact 37-scalar (148-byte) std430 layout mirrored in Shaders/stageb_common.glsl (StepParamsBuf).
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuStepParams
    {
        public uint W;
        public uint H;
        public uint Total;
        public uint TilesX;
        public uint TilesZ;
        public float Dx;
        public float InvDx;
        public float CellArea;
        public float DtYears;
        public float InvHStarWeath;
        public float WallRetreatMeters;
        public float RockSoilDensityRatio;
        public float MinBedRel;
        public float InvHillScSq;
        public float CellReposeRiseMeters;
        public float InvRefRunoffScale;
        public float InvAlluvHStar;
        public float ManningN;
        public float RhoG;
        public float InvSubmergedRhoG;
        public float CritShields;
        public float SoilK;
        public float DepRatioG;
        public float BaseAslMeters;
        public float StrikeCos;
        public float StrikeSin;
        public uint OutletAxis;
        public float OutletControl;
        public float OutletDistance;
        public float BaseQ;
        public float RockK;
        public float BareProduction;
        public float DepletionBase;
        public float DepletionFault;
        public float Substrate;
        public float CreepTimeRatio;
        public uint InBasinTileCount;
    }

    public readonly struct StageBInvariantResult
    {
        public bool Passed { get; init; }
        public bool PhysicalInvariantsPassed { get; init; }
        public double GpuSolveMs { get; init; }
        public int InBasinCellCount { get; init; }
        public double PourPointDischargeM3PerSec { get; init; }
        public double MaxBedErrorMeters { get; init; }
        public double MaxFluvialUndershootMeters { get; init; }
        public double MaxPitBeforeWeatheringMeters { get; init; }
        public double MaxParentMeanDeficitMeters { get; init; }
        public double MaxIncisionMeters { get; init; }
        public double MaxL3SeamErrorMeters { get; init; }
        public double AllocatedVramMiB { get; init; }
        public string Summary { get; init; }
    }

    public readonly record struct BankExchangeDiagnostics(
        uint CoarsePairTransfers,
        uint CoarseInterfaceTransfers,
        uint EqualResolutionTransfers,
        uint MixedResolutionTransfers,
        float MaxVolumeErrorM3,
        float MaxParentErrorMeters);

    private sealed record SolveDiagnostics(
        BankExchangeDiagnostics BankExchange,
        DischargeM3PerSec GeologicOutflowM3PerSec,
        Meter MaxFluvialUndershootMeters,
        long AllocatedVramBytes);

    private static readonly SolveDiagnostics EmptyDiagnostics = new(
        default,
        DischargeM3PerSec.Zero,
        Meter.Zero,
        0L);

    private readonly BlockingCollection<Action> _gpuQueue = new();
    private readonly Thread _gpuThread;
    private readonly ManualResetEventSlim _initReady = new(false);
    private readonly WatershedGpuBudget? _budget;
    private ExceptionDispatchInfo? _initError;
    private VulkanComputeDevice? _vk;
    private VulkanComputeDevice.GpuComputePipeline? _plPrep;
    private VulkanComputeDevice.GpuComputePipeline? _plStep;
    private VulkanComputeDevice.GpuComputePipeline? _plCreep;
    private SolveDiagnostics _lastDiagnostics = EmptyDiagnostics;
    private int _disposed;
    private int _queueDisposed;

    public string DeviceName { get; private set; } = "";
    public string BackendName => $"Vulkan GPU ({DeviceName})";

    public BankExchangeDiagnostics LastBankExchange => Volatile.Read(ref _lastDiagnostics).BankExchange;
    public DischargeM3PerSec LastGeologicOutflowM3PerSec => Volatile.Read(ref _lastDiagnostics).GeologicOutflowM3PerSec;
    public Meter LastMaxFluvialUndershootMeters => Volatile.Read(ref _lastDiagnostics).MaxFluvialUndershootMeters;
    public long LastAllocatedVramBytes => Volatile.Read(ref _lastDiagnostics).AllocatedVramBytes;

    public GpuStageBCompute() : this(null) { }

    public GpuStageBCompute(WatershedGpuBudget? budget)
    {
        _budget = budget;
        string prepGlsl = EmbeddedShaders.Load("stageb_basin_prepare.glsl");
        string stepGlsl = LoadStepShader();
        string creepGlsl = EmbeddedShaders.Load("stageb_creep.glsl");

        _gpuThread = new Thread(() => GpuWorkerLoop(prepGlsl, stepGlsl, creepGlsl))
        {
            IsBackground = true,
            Name = "StageB-GPU",
        };
        _gpuThread.Start();
        _initReady.Wait();
        _initReady.Dispose();

        if (_initError is not null)
        {
            try { _gpuThread.Join(TimeSpan.FromSeconds(2.0)); }
            catch (Exception joinEx)
            {
                Console.Error.WriteLine($"[GpuStageBCompute] Worker join after initialization error failed: {joinEx.Message}");
            }
            TryDisposeQueue();
            _initError.Throw();
        }
    }

    private void GpuWorkerLoop(string prepGlsl, string stepGlsl, string creepGlsl)
    {
        try
        {
            _vk = new VulkanComputeDevice(_budget);
            _vk.CheckComputeLimits(16u, 16u, 8192u, 11u);
            DeviceName = $"{_vk.VendorName} / {_vk.DeviceName}";
            _plPrep = _vk.CompileComputeShader(prepGlsl, storageBindingCount: 6, pushConstantBytes: 0u, debugName: "stageb_basin_prepare.glsl");
            _plStep = _vk.CompileComputeShader(stepGlsl, storageBindingCount: 11, pushConstantBytes: 16u, debugName: "stageb_basin_step.glsl");
            _plCreep = _vk.CompileComputeShader(creepGlsl, storageBindingCount: 11, pushConstantBytes: 16u, debugName: "stageb_creep.glsl");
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
                if (Volatile.Read(ref _disposed) != 0)
                    break;
                work();
            }
        }
        finally
        {
            CleanupVulkanOnWorkerThread();
            if (Volatile.Read(ref _disposed) != 0)
                TryDisposeQueue();
        }
    }

    private void CleanupVulkanOnWorkerThread()
    {
        if (_vk is null)
            return;
        try
        {
            _vk.FreePipeline(_plPrep);
            _vk.FreePipeline(_plStep);
            _vk.FreePipeline(_plCreep);
            _plPrep = _plStep = _plCreep = null;
        }
        finally
        {
            _vk.Dispose();
            _vk = null;
        }
    }

    private void TryDisposeQueue()
    {
        if (Interlocked.Exchange(ref _queueDisposed, 1) == 0)
            _gpuQueue.Dispose();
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
                    if (Volatile.Read(ref _disposed) != 0)
                        throw new ObjectDisposedException(nameof(GpuStageBCompute));
                    action();
                }
                catch (Exception ex)
                {
                    captured = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    // Drop closure references immediately so the enumerator never retains large buffers.
                    action = null!;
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
        if (!TrySolveSubBasin(input, out StageBSubBasinOutput? output) || output is null)
            throw new OperationCanceledException("Stage B sub-basin solve was cancelled.");
        return output;
    }

    public bool TrySolveSubBasin(StageBSubBasinInput input, out StageBSubBasinOutput? output)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        output = null;

        UnifiedSubBasinDescriptor basin = input.Basin;
        VoronoiRockiesTerrain voronoi = input.Voronoi;
        RockiesGeologyField geology = input.Geology;

        int width = basin.GridWidth;
        int height = basin.GridHeight;
        if (!CheckSurveyMemoryAdmission(input))
            return false;

        var grid = new PackedGrid(input, input.BackgroundMode is not null);
        input = grid.ResolvedInput;
        basin = input.Basin;
        if (input.BackgroundMode?.Invoke() == StageBBackgroundMode.Cancel || Volatile.Read(ref _disposed) != 0)
            return false;

        int packedCount = grid.Count;
        int tilesX = grid.TilesX;
        int tilesZ = grid.TilesZ;
        double dx = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();

        // Export one contiguous Stage A L2 (18 m) survey covering the full sub-basin.
        double cell0X = basin.CellCenterWorldXMeters(0).Meters().ToDisplayDouble();
        double cell0Z = basin.CellCenterWorldZMeters(0).Meters().ToDisplayDouble();
        double padOriginX = cell0X - dx;
        double padOriginZ = cell0Z - dx;
        double spanX = (width + 1) * dx;
        double spanZ = (height + 1) * dx;

        VoronoiResamplePatchSnapshot patch = voronoi.ExportResamplePatch(
            Meter.Create(padOriginX), Meter.Create(padOriginX + spanX + StageBLayout.TileSize * dx),
            Meter.Create(padOriginZ), Meter.Create(padOriginZ + spanZ + StageBLayout.TileSize * dx));

        double valleyDatumAslMeters = input.ValleyDatumAslMeters.Meters().ToDisplayDouble();
        ComputeElevationBase(
            basin,
            voronoi,
            valleyDatumAslMeters,
            cell0X,
            cell0Z,
            width,
            height,
            dx,
            out double baseElevLocalMeters,
            out double refHighAslMeters);

        int patchWidth = patch.GridWidth;
        int patchHeight = patch.GridHeight;
        int patchCount = checked(patchWidth * patchHeight);
        double resampleSpacing = patch.GridSpacingMeters.Meters().ToDisplayDouble();
        double patchOriginX = patch.GridOriginXMeters.Meters().ToDisplayDouble();
        double patchOriginZ = patch.GridOriginZMeters.Meters().ToDisplayDouble();
        double gridOriginX = (padOriginX - patchOriginX) / resampleSpacing;
        double gridOriginZ = (padOriginZ - patchOriginZ) / resampleSpacing;
        int patchFloorX = (int)Math.Floor(gridOriginX);
        int patchFloorZ = (int)Math.Floor(gridOriginZ);
        double patchFracX = gridOriginX - patchFloorX;
        double patchFracZ = gridOriginZ - patchFloorZ;

        var surveyGrid = new float[4 * patchCount];
        Meter[] elevArr = patch.ElevationAslMeters;
        DischargeM3PerSec[] dischargeArr = patch.DischargeM3PerSec;
        Meter[] tarnArr = patch.TarnDepthMeters;
        Parallel.For(0, patchCount, new ParallelOptions { MaxDegreeOfParallelism = input.BackgroundMode is not null ? 2 : -1 }, j =>
        {
            double elevationAsl = elevArr[j].Meters().ToDisplayDouble();
            float high = (float)elevationAsl;
            surveyGrid[j] = high;
            surveyGrid[patchCount + j] = (float)(elevationAsl - high);
            surveyGrid[2 * patchCount + j] = (float)dischargeArr[j].CubicMetersPerSec().ToDisplayDouble();
            surveyGrid[3 * patchCount + j] = (float)tarnArr[j].Meters().ToDisplayDouble();
        });

        PackLithologySegments(
            geology,
            cell0X - dx, cell0Z - dx,
            cell0X + width * dx, cell0Z + height * dx,
            cell0X, cell0Z,
            out float[] segmentData,
            out int ribOffset,
            out int ribCount,
            out int faultOffset,
            out int faultCount);

        // Two signed structural transects span at most the grid diagonal.
        int jointRange = 2 + (int)Math.Ceiling((width + height) * dx / JointBlock.PanelMeters.Meters().ToDisplayDouble());
        var prepConfig = new uint[StageBPrepConfigIndex.JointTableStart + 2 * (2 * jointRange + 1)];
        PopulatePrepConfig(
            prepConfig,
            width, height, packedCount, tilesX, patchWidth, patchHeight,
            ribOffset, ribCount, faultOffset, faultCount,
            voronoi.Seed, geology, dx, resampleSpacing,
            patchFloorX, patchFracX, patchFloorZ, patchFracZ,
            baseElevLocalMeters, refHighAslMeters, valleyDatumAslMeters,
            padOriginX, padOriginZ, cell0X, cell0Z);

        GpuStepParams stepParams = BuildStepParams(
            width, height, packedCount, tilesX, tilesZ,
            baseElevLocalMeters, valleyDatumAslMeters, geology.Seed);

        SolveReadbackPayload? readback = null;
        RunOnGpuThread(() =>
        {
            ThrowIfDisposed();
            readback = RunGpuEvolutionOnWorker(
                input,
                grid,
                baseElevLocalMeters,
                valleyDatumAslMeters,
                prepConfig,
                surveyGrid,
                segmentData,
                stepParams);
        });

        if (readback is null || Volatile.Read(ref _disposed) != 0)
            return false;

        // Run CPU bed inspection, rockfall finalization, and disk/memory publication off _gpuThread.
        StageBSubBasinOutput published = PublishWatershed(input, grid, baseElevLocalMeters, readback);
        Volatile.Write(
            ref _lastDiagnostics,
            new SolveDiagnostics(
                readback.BankExchange,
                readback.GeologicOutflowM3PerSec,
                readback.MaxFluvialUndershootMeters,
                readback.PeakAllocatedVramBytes));
        output = published;
        return true;
    }

    public StageBInvariantResult VerifyGpuPhysicalInvariants(TerrainField terrain, UnifiedSubBasinDescriptor basin)
        => StageBInvariantVerifier.Verify(this, terrain, basin);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _gpuQueue.CompleteAdding();
        if (Thread.CurrentThread != _gpuThread && _gpuThread.IsAlive)
            _gpuThread.Join(TimeSpan.FromSeconds(10.0));
        if (!_gpuThread.IsAlive)
            TryDisposeQueue();
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(GpuStageBCompute));
    }

    private static void ComputeElevationBase(
        UnifiedSubBasinDescriptor basin,
        VoronoiRockiesTerrain voronoi,
        double valleyDatumAslMeters,
        double cell0X,
        double cell0Z,
        int width,
        int height,
        double dx,
        out double baseElevLocalMeters,
        out double refHighAslMeters)
    {
        double minAsl = basin.MinElevAslMeters.Meters().ToDisplayDouble();
        double maxAsl = basin.MaxElevAslMeters.Meters().ToDisplayDouble();
        if (maxAsl > minAsl)
        {
            // Center the relative FP32 height field near zero to maximize mantissa precision.
            double midLocal = 0.5 * ((minAsl - valleyDatumAslMeters) + (maxAsl - valleyDatumAslMeters));
            baseElevLocalMeters = Math.Round(midLocal);
        }
        else
        {
            double datumShift = voronoi.ValleyDatumAslMeters.Meters().ToDisplayDouble() - valleyDatumAslMeters;
            double lo = double.MaxValue;
            double hi = double.MinValue;
            int stepX = Math.Max(1, width / 8);
            int stepZ = Math.Max(1, height / 8);
            for (int gz = 0; gz < height; gz += stepZ)
            {
                Meter wz = Meter.Create(cell0Z + gz * dx);
                for (int gx = 0; gx < width; gx += stepX)
                {
                    double elev = voronoi.SampleLocalElevationMeters(Meter.Create(cell0X + gx * dx), wz)
                        .Meters().ToDisplayDouble() + datumShift;
                    if (elev < lo) lo = elev;
                    if (elev > hi) hi = elev;
                }
            }
            baseElevLocalMeters = lo <= hi ? Math.Round(0.5 * (lo + hi)) : 0.0;
        }
        refHighAslMeters = Math.Round(baseElevLocalMeters + valleyDatumAslMeters);
    }

    internal static void PopulatePrepConfig(
        uint[] cfg,
        int w, int h, int n, int tilesX, int patchW, int patchH,
        int ribOff, int ribCnt, int fltOff, int fltCnt,
        int voronoiSeed, RockiesGeologyField geology,
        double dx, double resampleSpacing,
        int gi0x, double gf0x, int gi0z, double gf0z,
        double baseM, double refHi, double valleyDatumAslMeters,
        double padOriginX, double padOriginZ, double cell0X, double cell0Z)
    {
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.Width, (uint)w);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.Height, (uint)h);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.TotalPackedCells, (uint)n);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.TilesX, (uint)tilesX);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.PatchWidth, (uint)patchW);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.PatchHeight, (uint)patchH);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.RibOffset, (uint)ribOff);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.RibCount, (uint)ribCnt);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.FaultOffset, (uint)fltOff);
        StageBLayout.SetUInt(cfg, StageBPrepConfigIndex.FaultCount, (uint)fltCnt);
        StageBLayout.SetInt(cfg, StageBPrepConfigIndex.VoronoiSeed, voronoiSeed);

        // Rotate the world origin in double precision before reducing to FP32 local offsets on GPU.
        AngleRad strike = JointBlock.RegionalStrike(geology.Seed);
        double cos = strike.Cos().ToDisplayDouble();
        double sin = strike.Sin().ToDisplayDouble();
        double pitch = JointBlock.PanelMeters.Meters().ToDisplayDouble();
        double u = (cell0X * cos + cell0Z * sin) / pitch;
        double v = (cell0Z * cos - cell0X * sin) / pitch;
        int range = (cfg.Length - StageBPrepConfigIndex.JointTableStart - 2) / 4;
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.StrikeCos, cos);
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.StrikeSin, sin);
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.PanelOriginU, u - Math.Floor(u));
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.PanelOriginV, v - Math.Floor(v));
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.PanelPitchMeters, pitch);
        StageBLayout.SetInt(cfg, StageBPrepConfigIndex.JointTransectRange, range);
        for (int k = -range; k <= range; k++)
        {
            int slot = StageBPrepConfigIndex.JointTableStart + 2 * (k + range);
            StageBLayout.SetFloat(cfg, slot, JointBlock.TransectGapMeters(geology.Seed, (long)Math.Floor(u) + k, true).Meters().ToDisplayDouble());
            StageBLayout.SetFloat(cfg, slot + 1, JointBlock.TransectGapMeters(geology.Seed, (long)Math.Floor(v) + k, false).Meters().ToDisplayDouble());
        }

        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.CellSpacingMeters, dx);
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.InvResampleSpacing, 1.0 / resampleSpacing);
        StageBLayout.SetInt(cfg, StageBPrepConfigIndex.PatchOriginFloorX, gi0x);
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.PatchOriginFracX, gf0x);
        StageBLayout.SetInt(cfg, StageBPrepConfigIndex.PatchOriginFloorZ, gi0z);
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.PatchOriginFracZ, gf0z);
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.RefOffsetMeters, refHi - valleyDatumAslMeters - baseM);
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.RefHighMeters, refHi);
        // Sea-level (0 m ASL) floor relative to the sub-basin base elevation.
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.MinElevRelMeters, -valleyDatumAslMeters - baseM);
        StageBLayout.PopulateMaterialConfig(cfg);
        double twoPi = 2.0 * Math.PI;
        double phaseCRad = geology.BaseJointingPhaseRad.Radians().ToDisplayDouble();
        double rawBaseJointPhase = 0.025 * cell0X + 0.021 * cell0Z + phaseCRad;
        double baseJointPhaseOrigin = rawBaseJointPhase - twoPi * Math.Floor(rawBaseJointPhase / twoPi);
        StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.BaseJointPhaseRad, baseJointPhaseOrigin);

        // Five 64-bit lattice origins for micro-facet noise evaluation.
        double mx0 = padOriginX * 0.0005 + 3.7;
        double mz0 = padOriginZ * 0.0005 - 8.1;
        (double X, double Z)[] noiseOrigins =
        [
            (padOriginX * 0.0045 + 4.3, padOriginZ * 0.0045 - 7.2),
            (padOriginX * 0.022 - 1.9, padOriginZ * 0.022 + 5.3),
            (mx0, mz0),
            ((0.8 * mx0 - 0.6 * mz0) * 2.05, (0.6 * mx0 + 0.8 * mz0) * 2.05),
            (padOriginX * 0.0055 - 2.1, padOriginZ * 0.0055 + 6.4),
        ];
        for (int k = 0; k < noiseOrigins.Length; k++)
        {
            int b = StageBPrepConfigIndex.NoiseLatticeBase + k * 6;
            long lx = (long)Math.Floor(noiseOrigins[k].X);
            long lz = (long)Math.Floor(noiseOrigins[k].Z);
            StageBLayout.SetUInt(cfg, b, unchecked((uint)lx));
            StageBLayout.SetUInt(cfg, b + 1, unchecked((uint)(lx >> 32)));
            StageBLayout.SetFloat(cfg, b + 2, noiseOrigins[k].X - lx);
            StageBLayout.SetUInt(cfg, b + 3, unchecked((uint)lz));
            StageBLayout.SetUInt(cfg, b + 4, unchecked((uint)(lz >> 32)));
            StageBLayout.SetFloat(cfg, b + 5, noiseOrigins[k].Z - lz);
        }

        for (int i = 0; i < 16; i++)
        {
            StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.GradDirXBase + i, StageBLayout.GradDirX[i]);
            StageBLayout.SetFloat(cfg, StageBPrepConfigIndex.GradDirZBase + i, StageBLayout.GradDirZ[i]);
        }
    }

    internal static GpuStepParams BuildStepParams(
        int w, int h, int n, int tilesX, int tilesZ,
        double baseM, double? valleyDatumAslMeters = null, int geologySeed = 0)
    {
        AngleRad strike = JointBlock.RegionalStrike(geologySeed);
        double datum = valleyDatumAslMeters ?? VoronoiRockiesTerrain.DefaultValleyDatumAslMeters.Meters().ToDisplayDouble();
        double dx = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double cellArea = StageBPhysicsConstants.CellAreaM2.SquareMeters().ToDisplayDouble();
        double dtYears = StageBPhysicsConstants.ErosionStepYears.Years().ToDisplayDouble();
        double critShields = StageBPhysicsConstants.CriticalShieldsTauStarFrac.ToDisplayDouble();

        return new GpuStepParams
        {
            W = (uint)w,
            H = (uint)h,
            Total = (uint)n,
            TilesX = (uint)tilesX,
            TilesZ = (uint)tilesZ,
            Dx = (float)dx,
            InvDx = (float)(1.0 / dx),
            CellArea = (float)cellArea,
            DtYears = (float)dtYears,
            InvHStarWeath = (float)(1.0 / StageBPhysicsConstants.SoilProdDepthScaleHStarMeters.Meters().ToDisplayDouble()),
            RockSoilDensityRatio = (float)StageBPhysicsConstants.RockToSoilDensityRatioFrac.ToDisplayDouble(),
            WallRetreatMeters = (float)StageBPhysicsConstants.WallRetreatPerStepMeters.Meters().ToDisplayDouble(),
            BaseAslMeters = (float)(baseM + datum),
            StrikeCos = (float)strike.Cos().ToDisplayDouble(),
            StrikeSin = (float)strike.Sin().ToDisplayDouble(),
            MinBedRel = (float)(-datum - baseM),
            InvHillScSq = (float)(1.0 / StageBPhysicsConstants.HillsideCriticalSlopeScSqFrac.ToDisplayDouble()),
            CellReposeRiseMeters = (float)(dx * StageBPhysicsConstants.HillsideReposeSlopeTanFrac.ToDisplayDouble()),
            InvRefRunoffScale = (float)(1.0 / StageBPhysicsConstants.FormativeRunoffRateMps.Mps().ToDisplayDouble()),
            InvAlluvHStar = (float)(1.0 / StageBPhysicsConstants.AlluvialShieldScaleHStarMeters.Meters().ToDisplayDouble()),
            ManningN = (float)StageBPhysicsConstants.ManningN.N().ToDisplayDouble(),
            RhoG = (float)(StageBPhysicsConstants.RhoWaterKgPerM3.KgPerM3().ToDisplayDouble()
                * StageBPhysicsConstants.GravityMps2.Mps2().ToDisplayDouble()),
            InvSubmergedRhoG = (float)(1.0 / StageBPhysicsConstants.SubmergedRhoGNPerM3.NPerM3().ToDisplayDouble()),
            CritShields = (float)critShields,
            SoilK = (float)StageBPhysicsConstants.SoilErodibilityKPerYear.PerYear().ToDisplayDouble(),
            OutletAxis = 255u,
            OutletDistance = (float)dx,
            BaseQ = (float)(cellArea * StageBPhysicsConstants.FormativeRunoffRateMps.Mps().ToDisplayDouble()),
            RockK = (float)StageBPhysicsConstants.BedrockErodibilityKPerYear.PerYear().ToDisplayDouble(),
            BareProduction = (float)StageBPhysicsConstants.BareProductionPerStepMeters.Meters().ToDisplayDouble(),
            DepletionBase = (float)StageBPhysicsConstants.GraniticBaseCdfFrac.ToDisplayDouble(),
            DepletionFault = (float)StageBPhysicsConstants.GraniticFractureCdfBoostFrac.ToDisplayDouble(),
            Substrate = (float)StageBPhysicsConstants.SubstrateGrainDiameterMeters.Meters().ToDisplayDouble(),
            CreepTimeRatio = (float)(StageBPhysicsConstants.BaseHillslopeDiffusivityM2PerYr.M2PerYear().ToDisplayDouble()
                * StageBPhysicsConstants.HillSubstepYears.Years().ToDisplayDouble() / cellArea),
            DepRatioG = (float)StageBPhysicsConstants.SedimentDepositionRatioGFrac.ToDisplayDouble(),
            InBasinTileCount = (uint)(tilesX * tilesZ),
        };
    }

    // Packs single-source geology segments exported by RockiesGeologyField into the symmetrical
    // 16-float-per-segment GPU layout consumed by stageb_basin_prepare.glsl.
    private static void PackLithologySegments(
        RockiesGeologyField geology,
        double minX, double minZ, double maxX, double maxZ,
        double refX, double refZ,
        out float[] segData, out int ribOffset, out int ribCount, out int faultOffset, out int faultCount)
    {
        geology.ExportTileLithologySegments(
            Meter.Create(minX), Meter.Create(minZ), Meter.Create(maxX), Meter.Create(maxZ),
            out LithologyRibExport[] ribs, out LithologyFaultExport[] faults);

        ribOffset = 0;
        ribCount = ribs.Length;
        faultOffset = ribs.Length * StageBLayout.SegmentStrideFloats;
        faultCount = faults.Length;

        int totalFloats = (ribCount + faultCount) * StageBLayout.SegmentStrideFloats;
        if (totalFloats == 0)
        {
            segData = new float[4];
            return;
        }

        segData = new float[totalFloats];
        int dst = 0;
        for (int i = 0; i < ribs.Length; i++)
        {
            ref readonly LithologyRibExport rib = ref ribs[i];
            segData[dst++] = (float)(rib.AxMeters.Meters().ToDisplayDouble() - refX);
            segData[dst++] = (float)(rib.AzMeters.Meters().ToDisplayDouble() - refZ);
            segData[dst++] = (float)rib.AbxMeters.Meters().ToDisplayDouble();
            segData[dst++] = (float)rib.AbzMeters.Meters().ToDisplayDouble();
            segData[dst++] = (float)rib.InvAbLenSqPerM2.ToDisplayDouble();
            segData[dst++] = (float)rib.NormalXFrac.ToDisplayDouble();
            segData[dst++] = (float)rib.NormalZFrac.ToDisplayDouble();
            segData[dst++] = (float)(1.0 / rib.HalfWidthMeters.Meters().ToDisplayDouble());
            segData[dst++] = (float)rib.PeakBoostMpa.Mpa().ToDisplayDouble();
            segData[dst++] = (float)rib.CurveAmpMeters.Meters().ToDisplayDouble();
            segData[dst++] = (float)rib.CurvePhaseRad.Radians().ToDisplayDouble();
            segData[dst++] = 0.0f;
            segData[dst++] = (float)(rib.MinXMeters.Meters().ToDisplayDouble() - refX);
            segData[dst++] = (float)(rib.MaxXMeters.Meters().ToDisplayDouble() - refX);
            segData[dst++] = (float)(rib.MinZMeters.Meters().ToDisplayDouble() - refZ);
            segData[dst++] = (float)(rib.MaxZMeters.Meters().ToDisplayDouble() - refZ);
        }

        for (int i = 0; i < faults.Length; i++)
        {
            ref readonly LithologyFaultExport fault = ref faults[i];
            segData[dst++] = (float)(fault.AxMeters.Meters().ToDisplayDouble() - refX);
            segData[dst++] = (float)(fault.AzMeters.Meters().ToDisplayDouble() - refZ);
            segData[dst++] = (float)fault.AbxMeters.Meters().ToDisplayDouble();
            segData[dst++] = (float)fault.AbzMeters.Meters().ToDisplayDouble();
            segData[dst++] = (float)fault.InvAbLenSqPerM2.ToDisplayDouble();
            segData[dst++] = (float)fault.NormalXFrac.ToDisplayDouble();
            segData[dst++] = (float)fault.NormalZFrac.ToDisplayDouble();
            segData[dst++] = (float)(1.0 / fault.HalfWidthMeters.Meters().ToDisplayDouble());
            segData[dst++] = (float)fault.PeakWeakFrac.ToDisplayDouble();
            segData[dst++] = (float)fault.WanderAmpMeters.Meters().ToDisplayDouble();
            segData[dst++] = (float)fault.WanderPhaseRad.Radians().ToDisplayDouble();
            segData[dst++] = 0.0f;
            segData[dst++] = (float)(fault.MinXMeters.Meters().ToDisplayDouble() - refX);
            segData[dst++] = (float)(fault.MaxXMeters.Meters().ToDisplayDouble() - refX);
            segData[dst++] = (float)(fault.MinZMeters.Meters().ToDisplayDouble() - refZ);
            segData[dst++] = (float)(fault.MaxZMeters.Meters().ToDisplayDouble() - refZ);
        }
    }

    private static void PushStepConstants(VulkanComputeDevice vk, uint passId, uint ping, uint option)
    {
        Span<byte> bytes = stackalloc byte[16];
        Span<uint> words = MemoryMarshal.Cast<byte, uint>(bytes);
        words[0] = passId;
        words[1] = ping;
        words[2] = option;
        words[3] = 0u;
        vk.PushConstants(bytes);
    }
}
