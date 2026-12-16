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

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("MikeSurvival.Model.Tests")]

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Production standalone Vulkan GPU compute engine (Silk.NET.Vulkan + Shaderc) for continuous 2 m
/// Stage B Holocene landscape evolution over natural ridgeline-bounded sub-basins.
/// Implements <see cref="IStageBSubBasinCompute"/> using <see cref="StageBPhysicsConstants"/>,
/// direct contiguous Stage A L2 (18 m) patch sampling, ping-pong Active-Tile Dirty-Bit Skipping,
/// and direct publication to the terrain page store.
/// </summary>
public sealed partial class GpuStageBCompute : IStageBSubBasinCompute, IDisposable
{
    internal const int FloatFields = 22;
    internal const int UintFields = 2;
    internal const int TileSize = 16;
    private const int JointTableStart = 136;

    // Float field indices matching stageb_basin_prepare.glsl & stageb_basin_step.glsl
    internal const int F_ZBED = 0;
    internal const int F_HREG = 1;
    internal const int F_ZSURF = 2;
    internal const int F_FRACTURE = 3;
    internal const int F_ERODF = 5;
    internal const int F_FRACW = 6;
    internal const int F_D50 = 7;
    internal const int F_Q = 8;
    internal const int F_SEDE = 12;
    internal const int F_STAGE = 13;
    internal const int F_GRADE = 15;
    internal const int F_MOBILITY = 18;
    // Cell flags matching stageb_basin_prepare.glsl & stageb_basin_step.glsl
    internal const uint FlagInBasin = 1u;
    internal const uint FlagActiveHalo = 2u;
    internal const uint FlagOutlet = 4u;
    internal const uint FlagPourThroat = 8u;
    internal const uint FlagBorderRing = 16u;

    // TileMeta flags matching shaders
    internal const uint TileHasHalo = 1u;
    internal const uint TileHasPfCell = 2u;
    internal const uint TileHasInBasin = 4u;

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
    private const int CfgDx = 12;
    private const int CfgCellArea = 13;
    private const int CfgInvResample = 14;
    private const int CfgPatchGi0x = 15;
    private const int CfgPatchGf0x = 16;
    private const int CfgPatchGi0z = 17;
    private const int CfgPatchGf0z = 18;
    private const int CfgRefOff = 20;
    private const int CfgRefHi = 21;
    private const int CfgMinElevRel = 22;
    private const int CfgNoiseBase = 64;
    private const int CfgGdxBase = 96;
    private const int CfgGdzBase = 112;

    private static readonly int[] Dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] Dz8 = { 0, 1, 1, 1, 0, -1, -1, -1 };
    private static readonly float[] GradDirX = BuildGradDirs(isSin: false);
    private static readonly float[] GradDirZ = BuildGradDirs(isSin: true);

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuStepParams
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
        public float WallRetreatMeters;
        public float RockSoilDensityRatio;
        public float MinBedRel;
        public float InvHillScSq;
        public float HillMaxAngle;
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
        public float HillDiff;
        public uint InBasinTileCount;
    }

    public readonly struct StageBInvariantResult
    {
        public bool Passed { get; init; }
        public bool PhysicalInvariantsPassed { get; init; }
        public double GpuSolveMs { get; init; }
        public int InBasinCellCount { get; init; }
        public double PourPointQ { get; init; }
        public double MaxBedErrorMeters { get; init; }
        public double MaxFluvialUndershootMeters { get; init; }
        public double MaxPitBeforeWeatheringMeters { get; init; }
        public double MaxParentMeanDeficitMeters { get; init; }
        public double MaxIncisionMeters { get; init; }
        public double MaxL3SeamErrorMeters { get; init; }
        public double AllocatedVramMb { get; init; }
        public string Summary { get; init; }
    }

    private readonly BlockingCollection<Action> _gpuQueue = new BlockingCollection<Action>();
    private readonly Thread _gpuThread;
    private readonly ManualResetEventSlim _initReady = new ManualResetEventSlim(false);
    private ExceptionDispatchInfo? _initError;
    private VulkanComputeDevice? _vk;
    private VulkanComputeDevice.GpuComputePipeline? _plPrep;
    private VulkanComputeDevice.GpuComputePipeline? _plStep;
    private VulkanComputeDevice.GpuComputePipeline? _plCreep;
    private int _disposed;

    public string DeviceName { get; private set; } = "";
    public string BackendName => $"Vulkan GPU ({DeviceName})";
    public readonly record struct BankExchangeDiagnostics(
        uint CoarsePairTransfers,
        uint CoarseInterfaceTransfers,
        uint EqualResolutionTransfers,
        uint MixedResolutionTransfers,
        float MaxVolumeErrorM3,
        float MaxParentErrorMeters);

    public BankExchangeDiagnostics LastBankExchange { get; private set; }
    /// <summary>Largest accumulated incision among the resolved outlet parents.</summary>
    public Meter LastOutletIncisionMeters { get; private set; }
    public DischargeM3PerSec LastGeologicOutflowM3PerSec { get; private set; }
    public Meter LastMaxFluvialUndershootMeters { get; private set; }
    public long LastAllocatedVramBytes { get; private set; }
    public double LastSolveWallMs { get; private set; }

    private readonly WatershedGpuBudget? _budget;

    public GpuStageBCompute() : this(null) { }

    public GpuStageBCompute(WatershedGpuBudget? budget)
    {
        _budget=budget;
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

        if (_initError != null)
        {
            try { _gpuThread.Join(TimeSpan.FromSeconds(2.0)); }
            catch (Exception joinEx) { Console.Error.WriteLine($"[GpuStageBCompute] Worker join after init error failed: {joinEx.Message}"); }
            _gpuQueue.Dispose();
            _initError.Throw();
        }
    }

    private void GpuWorkerLoop(string prepGlsl, string stepGlsl, string creepGlsl)
    {
        try
        {
            _vk = new VulkanComputeDevice(_budget);
            _vk.CheckComputeLimits(16, 16, 8192u, 11u);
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
        _vk.FreePipeline(_plCreep);
        _plPrep = _plStep = _plCreep = null;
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
                    // The consuming enumerator may retain this callback until
                    // another solve arrives. Drop the survey and packed fields.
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
        if (input is null) throw new ArgumentNullException(nameof(input));

        var totalSw = Stopwatch.StartNew();
        UnifiedSubBasinDescriptor basin = input.Basin;
        VoronoiRockiesTerrain voronoi = input.Voronoi;
        RockiesGeologyField geology = input.Geology;

        int w = basin.GridWidth;
        int h = basin.GridHeight;
        PreflightSurvey(input);
        var grid = new PackedGrid(input,input.BackgroundPending!=null);
        input=grid.ResolvedInput;
        basin=input.Basin;
        int n = grid.Count, tilesX = grid.TilesX, tilesY = grid.TilesY;
        double dx = StageBPhysicsConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double cellArea = StageBPhysicsConstants.CellAreaM2.SquareMeters().ToDisplayDouble();

        // One Stage A survey for the complete logical drainage.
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
        Parallel.For(0, patchN, new ParallelOptions { MaxDegreeOfParallelism=input.BackgroundPending!=null ? 2 : -1 }, j =>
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
        // Two signed structural transects span at most the grid diagonal.
        int jointRange = 2 + (int)Math.Ceiling((w + h) * dx / JointBlock.PanelMeters.Meters().ToDisplayDouble());
        uint[] prepCfg = new uint[JointTableStart + 2 * (2 * jointRange + 1)];
        PopulatePrepConfig(
            prepCfg, w, h, n, tilesX, patchW, patchH,
            ribOff, ribCnt, fltOff, fltCnt,
            voronoi.Seed, geology, dx, cellArea, resampleSpacing,
            gi0x, gf0x, gi0z, gf0z,
            baseM, refHi, voronoiDatum,
            padOriginX, padOriginZ, cell0X, cell0Z);

        GpuStepParams stepParams = BuildStepParams(w, h, n, tilesX, tilesY, baseM, voronoiDatum, geology.Seed);

        StageBSubBasinOutput result = null!;
        RunOnGpuThread(() =>
        {
            ThrowIfDisposed();
            bool background=input.BackgroundPending?.Invoke()==true;
            var workspace=background ? _budget : null;
            workspace?.OpenWorkspace();
            _vk!.Background=background;
            try { result = EvolveWatershed(input, grid, baseM, voronoiDatum, prepCfg, sg, segData, stepParams); }
            finally
            {
                _vk.Background=false;
                workspace?.CloseWorkspace();
            }
        });
        LastSolveWallMs = totalSw.Elapsed.TotalMilliseconds;
        return result;
    }

    public StageBInvariantResult VerifyGpuPhysicalInvariants(TerrainField terrain, UnifiedSubBasinDescriptor basin)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        if (basin is null) throw new ArgumentNullException(nameof(basin));

        var input = new StageBSubBasinInput(basin, terrain.VoronoiTerrain, terrain.Geology,
            terrain.ValleyDatumAslMeters);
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
        double maxBedError = 0;
        var diagnostics = gpuOut.BedDiagnostics ?? throw new InvalidOperationException("Missing Stage B erosion diagnostics.");
        double cutBelowReceiver = diagnostics.MaxFluvialUndershootMeters.Meters().ToDisplayDouble();
        double parentMeanDeficit = diagnostics.MaxParentMeanDeficitMeters.Meters().ToDisplayDouble();
        double unexplainedPit = diagnostics.MaxPitBeforeWeatheringMeters.Meters().ToDisplayDouble();
        double vramMb = LastAllocatedVramBytes / (1024.0 * 1024.0);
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
            double bed = gpuOut.BedrockElevLocalMeters[i].Meters().ToDisplayDouble();
            maxBedError = Math.Max(maxBedError, Math.Abs(z - (bed + reg)));
            double q = gpuOut.BankfullDischargeM3PerSec[i].CubicMetersPerSec().ToDisplayDouble();
            if (!double.IsFinite(q) || q <= 0.0) allFiniteAndValid = false;
            if (carve > maxIncision) maxIncision = carve;
        }

        // The diagnostic reuses this exact domain. Check every owned edge
        // through the L3 publication format independently of active residency.
        var pages = StageBL3Container.UnpackFromSubBasinOutput(gpuOut);
        var restored = StageBL3Container.ReconstructSubBasinOutput(basin,input.ValleyDatumAslMeters,
            gpuOut.PourPointBankfullOutflow,pages);
        double maxL3SeamErr = 0;
        const int side = UnifiedWatershedConstants.Cells2mPerL3;
        int edgeCount = 0;
        for (int i=0; i<n; ++i)
        {
            if (!mask[i]) continue;
            int x=i%w, z=i/w;
            if (x%side!=0 && x%side!=side-1 && z%side!=0 && z%side!=side-1) continue;
            if (!restored.InBasinMask[i]) allFiniteAndValid=false;
            maxL3SeamErr=Math.Max(maxL3SeamErr,(gpuOut.SurfaceElevLocalMeters[i]-
                restored.SurfaceElevLocalMeters[i]).Abs().Meters().ToDisplayDouble());
            ++edgeCount;
        }
        if (edgeCount==0) allFiniteAndValid=false;
        double qPour = gpuOut.PourPointBankfullOutflow.CubicMetersPerSec().ToDisplayDouble();
        bool incisionOk = maxIncision > 0.3;
        bool runoffOk = double.IsFinite(qPour) && qPour > 0.0;
        bool seamOk = maxL3SeamErr < 1e-4;
        bool vramOk = vramMb < 450.0;
        bool timeOk = gpuMs < 10_000.0;
        bool physical = allFiniteAndValid && inBasinCount > 0 && incisionOk && runoffOk && seamOk;

        physical &= maxBedError < 1e-6 && cutBelowReceiver <= 0.001 && unexplainedPit <= 0.001;
        bool passed = physical && vramOk && timeOk;
        string summary =
            $"StageB GPU closure and budgets {(passed ? "PASS" : "FAIL")} [{w}x{h}, {inBasinCount:N0} in-basin cells] " +
            $"solve={gpuMs:F1}ms({timeOk}) VRAM={vramMb:F1}MiB({vramOk}) finite={allFiniteAndValid} " +
            $"Q_pour={qPour:F3}m^3/s({runoffOk}) maxCarve={maxIncision:F3}m({incisionOk}) maxL3SeamErr={maxL3SeamErr:E2}m({seamOk}) " +
            $"bedError={maxBedError:E2}m fluvialUndershoot={cutBelowReceiver:E2}m unexplainedPit={unexplainedPit:E2}m parentMeanDeficit={parentMeanDeficit:E2}m refined={gpuOut.Columns.Patches.Count}";

        return new StageBInvariantResult
        {
            Passed = passed,
            PhysicalInvariantsPassed = physical,
            GpuSolveMs = gpuMs,
            InBasinCellCount = inBasinCount,
            PourPointQ = qPour,
            MaxBedErrorMeters = maxBedError,
            MaxFluvialUndershootMeters = cutBelowReceiver,
            MaxPitBeforeWeatheringMeters = unexplainedPit,
            MaxParentMeanDeficitMeters = parentMeanDeficit,
            MaxIncisionMeters = maxIncision,
            MaxL3SeamErrorMeters = maxL3SeamErr,
            AllocatedVramMb = vramMb,
            Summary = summary,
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
            // Minimize the largest magnitude used by the relative FP32 height field.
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

    internal static void PopulatePrepConfig(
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

        // Rotate the origin before reducing to FP32. Only local offsets are evaluated on the GPU.
        var strike = JointBlock.RegionalStrike(geology.Seed);
        double cos = strike.Cos().ToDisplayDouble(), sin = strike.Sin().ToDisplayDouble();
        double pitch = JointBlock.PanelMeters.Meters().ToDisplayDouble();
        double u = (cell0X * cos + cell0Z * sin) / pitch;
        double v = (cell0Z * cos - cell0X * sin) / pitch;
        int range = (cfg.Length - JointTableStart - 2) / 4;
        SetF(cfg, 128, cos);
        SetF(cfg, 129, sin);
        SetF(cfg, 130, u - Math.Floor(u));
        SetF(cfg, 131, v - Math.Floor(v));
        SetF(cfg, 132, pitch);
        SetI(cfg, 133, range);
        for (int k = -range; k <= range; k++)
        {
            int slot = JointTableStart + 2 * (k + range);
            SetF(cfg, slot, JointBlock.TransectGapMeters(geology.Seed, (long)Math.Floor(u) + k, true).Meters().ToDisplayDouble());
            SetF(cfg, slot+1, JointBlock.TransectGapMeters(geology.Seed, (long)Math.Floor(v) + k, false).Meters().ToDisplayDouble());
        }

        SetF(cfg, CfgDx, dx);
        SetF(cfg, CfgCellArea, cellArea);
        SetF(cfg, CfgInvResample, 1.0 / resampleSpacing);
        SetI(cfg, CfgPatchGi0x, gi0x);
        SetF(cfg, CfgPatchGf0x, gf0x);
        SetI(cfg, CfgPatchGi0z, gi0z);
        SetF(cfg, CfgPatchGf0z, gf0z);
        SetF(cfg, CfgRefOff, refHi - voronoiDatum - baseM);
        SetF(cfg, CfgRefHi, refHi);
        SetF(cfg, CfgMinElevRel, StageBPhysicsConstants.MinElevMeters.Meters().ToDisplayDouble() - baseM);
        PopulateMaterialConfig(cfg);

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

    internal static GpuStepParams BuildStepParams(int w, int h, int n, int tilesX, int tilesY,
        double baseM, double? valleyDatumAslMeters = null, int geologySeed = 0)
    {
        var strike = JointBlock.RegionalStrike(geologySeed);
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
            TilesY = (uint)tilesY,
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
            MinBedRel = (float)(StageBPhysicsConstants.MinBedrockElevMeters.Meters().ToDisplayDouble() - baseM),
            InvHillScSq = (float)(1.0 / StageBPhysicsConstants.HillsideCriticalSlopeScSqFrac.ToDisplayDouble()),
            HillMaxAngle = (float)(dx * StageBPhysicsConstants.HillsideReposeSlopeTanFrac.ToDisplayDouble()),
            InvRefRunoffScale = (float)(1.0 / StageBPhysicsConstants.FormativeRunoffRateMps.Mps().ToDisplayDouble()),
            InvAlluvHStar = (float)(1.0 / StageBPhysicsConstants.AlluvialShieldScaleHStarMeters.Meters().ToDisplayDouble()),
            ManningN = (float)StageBPhysicsConstants.ManningN.N().ToDisplayDouble(),
            RhoG = (float)(StageBPhysicsConstants.RhoWaterKgPerM3.KgPerM3().ToDisplayDouble()
                * StageBPhysicsConstants.GravityMps2Frac.ToDisplayDouble()),
            InvSubmergedRhoG = (float)(1.0 / StageBPhysicsConstants.SubmergedRhoGFrac.ToDisplayDouble()),
            CritShields = (float)critShields,
            SoilK = (float)StageBPhysicsConstants.SoilErodibilityKPerYear.PerYear().ToDisplayDouble(),
            OutletAxis = 255,
            OutletDistance = (float)dx,
            BaseQ = (float)(cellArea * StageBPhysicsConstants.FormativeRunoffRateMps.Mps().ToDisplayDouble()),
            RockK = (float)StageBPhysicsConstants.BedrockErodibilityKPerYear.PerYear().ToDisplayDouble(),
            BareProduction = (float)StageBPhysicsConstants.BareProductionPerStepMeters.Meters().ToDisplayDouble(),
            DepletionBase = (float)StageBPhysicsConstants.GraniticBaseCdfFrac.ToDisplayDouble(),
            DepletionFault = (float)StageBPhysicsConstants.GraniticFractureCdfBoostFrac.ToDisplayDouble(),
            Substrate = (float)StageBPhysicsConstants.SubstrateGrainDiameterMeters.Meters().ToDisplayDouble(),
            HillDiff = (float)(StageBPhysicsConstants.BaseHillslopeDiffusivityM2PerYr.M2PerYear().ToDisplayDouble()
                * StageBPhysicsConstants.HillSubstepYears.Years().ToDisplayDouble() / cellArea),
            DepRatioG = (float)StageBPhysicsConstants.SedimentDepositionRatioGFrac.ToDisplayDouble(),
            InBasinTileCount = (uint)(tilesX * tilesY),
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
                        ribs.Add(0.0f); // reserved in the shared geological segment layout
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
