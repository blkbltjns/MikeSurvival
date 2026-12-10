using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Tier-1 temporal hydrological state container for a centered 1,024 m x 1,024 m macro-cell
/// ([-512, +512) origin, sub0 = cell * 16 - 8; 16 x 16 = 256 unified 64 m sub-cells).
/// Stores <see cref="LastUpdatedWorldTime"/> strictly per 64 m sub-cell and partitions sub-cells
/// into strictly disjoint D8 watershed sub-basins so two watersheds straddling a ridge crest
/// never overlap, double-advance, or couple across the divide.
/// </summary>
public sealed class MacroCellHydrologyState
{
    public const int SubAxis = WatershedHistoryConstants.SubCellsPerMacroAxis;
    public const int SubCount = WatershedHistoryConstants.SubCellsPerMacroCell;

    private static readonly Meter MinSoilThicknessMeters = Meter.Create(0.01);
    private static readonly Meter SnowGroundEtThresholdMeters = Meter.Create(0.02);
    private static readonly Fraction ScaleHeightMeters = Fraction.Of(8434.5);
    private static readonly Fraction SeaLevelPressureKpa = Fraction.Of(101.325);
    private static readonly Fraction PsychrometricCoeffPerC = Fraction.Of(0.000665);
    private static readonly Fraction DeepPercBaseMmPerDay = Fraction.Of(0.40); // Kahn et al. (2008)
    private static readonly Fraction TwoFrac = Fraction.Of(2.0);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction DefaultInitialSoilSatFrac = Fraction.Of(0.35);
    private static readonly Meter DefaultInitialGwMeters = Meter.Create(0.035);
    private static readonly Fraction SedimentFluxCoeff = Fraction.Of(1e-5);
    private static readonly Fraction CanopyWetEvapRadCoeff = Fraction.Of(0.68 * 0.0864);
    private static readonly Fraction SoilEtRadCoeff = Fraction.Of(0.65 * 0.0864);
    private static readonly Fraction PtAlphaOverLambda = Fraction.Of(1.26 / 2.45);
    private static readonly Fraction LatentHeatMjPerKg = Fraction.Of(2.45);
    private static readonly Fraction PenmanWindConst = Fraction.Of(6.43);
    private static readonly Fraction PenmanWindSlope = Fraction.Of(0.536);
    private static readonly Fraction CanopySublimMultiplier = Fraction.Of(1.4);
    private static readonly Fraction CanopySublimMaxMmPerDay = Fraction.Of(3.3);
    private static readonly Fraction BareEvapEfficiency = Fraction.Of(0.45);
    private static readonly Fraction RitchieStage2Coeff = Fraction.Of(1.4); // Aligned with EcohydrologyField Stage-2 crusting
    private static readonly Fraction TranspEfficiency = Fraction.Of(0.72);
    private static readonly Fraction InvDormancyTempC = Fraction.Of(1.0 / 6.0);
    private static readonly Fraction VpdSlopePerKpa = Fraction.Of(0.18);
    private static readonly Fraction MinVpdFactor = Fraction.Of(0.25);
    private static readonly Fraction WiltingPointOffset = Fraction.Of(0.10);
    private static readonly Fraction MinDryCanopyFactor = Fraction.Of(0.15);
    private static readonly Fraction TranspBeerK = Fraction.Of(0.50);
    private static readonly Fraction RefCanopyConductanceMps = Fraction.Of(0.006);
    private static readonly Fraction MaxConductanceScale = Fraction.Of(1.35);
    private static readonly Fraction MinConductanceScale = Fraction.Of(0.20);
    private static readonly Fraction TinyCumInfilMeters = Fraction.Of(1e-9);
    private static readonly Fraction TinyRainRateMps = Fraction.Of(1e-9);
    private static readonly Fraction TinyTimeTolSec = Fraction.Of(1e-6);
    private static readonly Fraction RainResetDepthMetersFrac = Fraction.Of(0.001);
    private static readonly Fraction StageDischargeDeltaThresholdM3s = Fraction.Of(0.002);
    private static readonly VolumeM3 ImpoundmentDrainedVolumeM3 = VolumeM3.CubicMeters(0.01);
    private static readonly WorldSeconds MaxDryCrustDuration = WorldSeconds.Seconds(60.0 * 86400.0);

    internal sealed class PartitionExitSlot
    {
        public readonly int PartitionId;
        public readonly int ExitSubLocalIdx;
        public readonly bool IsOpenWorldBorder;

        public RingFluxSlot LastStepFlux;
        public WorldTimeSeconds LastStepEndTime;
        public WorldSeconds LastStepDuration;
        public bool LastStepWasDaily;
        public bool HasLastStepFlux;
        public OutflowHydrographRing? AsyncRing;

        public PartitionExitSlot(int partitionId, int exitSubLocalIdx, bool isOpenWorldBorder)
        {
            PartitionId = partitionId;
            ExitSubLocalIdx = exitSubLocalIdx;
            IsOpenWorldBorder = isOpenWorldBorder;
            LastStepFlux = RingFluxSlot.Zero;
            LastStepEndTime = WorldTimeSeconds.Zero;
            LastStepDuration = WorldSeconds.Zero;
        }
    }

    public MacroCellCoord Coord { get; }
    public int CellX => Coord.CellX;
    public int CellZ => Coord.CellZ;
    public int Sub0WorldX => WatershedHistoryConstants.MacroToSub0(CellX);
    public int Sub0WorldZ => WatershedHistoryConstants.MacroToSub0(CellZ);
    public string Name { get; }

    // Static 64 m sub-cell topography, ASL elevation, geology, D8 topology, and default vegetation (spatial index lz * 16 + lx).
    public Meter[] BedElevMeters { get; } = new Meter[SubCount];
    /// <summary>
    /// True elevation above sea level (m ASL) for barometric pressure and weather forcing.
    /// Kept separate from local terrain relief <see cref="BedElevMeters"/>; falls back to
    /// <see cref="BedElevMeters"/> during <see cref="PrecomputePartitionsAndTopology"/> only if left unset (Zero).
    /// </summary>
    public Meter[] ElevationAslMeters { get; } = new Meter[SubCount];
    public Meter[] SoilThicknessMeters { get; } = new Meter[SubCount];
    public Fraction[] FractureWeaknessFrac { get; } = new Fraction[SubCount];
    public Fraction[] NormalXFrac { get; } = new Fraction[SubCount];
    public Fraction[] NormalYFrac { get; } = new Fraction[SubCount];
    public Fraction[] NormalZFrac { get; } = new Fraction[SubCount];
    public int[] D8DownstreamLocalIdx { get; } = new int[SubCount];
    public ChannelSlope[] D8Slope { get; } = new ChannelSlope[SubCount];
    public int[] SubToPartitionId { get; } = new int[SubCount];
    public int[] SubToReachId { get; } = new int[SubCount];
    public int[] SubToPondIndex { get; } = new int[SubCount];
    public bool[] IsPondSubCell { get; } = new bool[SubCount];
    public bool[] IsSubsurfaceBorderExit { get; } = new bool[SubCount];
    public SubCellVegetationCoupling[] DefaultVegetation { get; } = new SubCellVegetationCoupling[SubCount];

    // Precomputed static hydrological coefficients (spatial index lz * 16 + lx).
    public Meter[] SoilCapacityMeters { get; } = new Meter[SubCount];
    private readonly Meter[] _soilFieldCapMeters = new Meter[SubCount];
    private readonly Fraction[] _psychroGammaKpaPerC = new Fraction[SubCount];
    private readonly Fraction[] _deepPercRateMmPerDayAtSat = new Fraction[SubCount];
    private readonly Fraction[] _darcyBaseLambdaPerSec = new Fraction[SubCount];

    // Mutable per-64 m sub-cell temporal state (spatial index lz * 16 + lx).
    public WorldTimeSeconds[] LastUpdatedWorldTime { get; } = new WorldTimeSeconds[SubCount];
    public bool[] IsSubCellInitialized { get; } = new bool[SubCount];
    public Meter[] CanopyWaterMeters { get; } = new Meter[SubCount];
    public Meter[] SnowSweMeters { get; } = new Meter[SubCount];
    public Meter[] SoilWaterMeters { get; } = new Meter[SubCount];
    public Meter[] CumulativeInfiltrationMeters { get; } = new Meter[SubCount];
    public Meter[] GroundwaterMeters { get; } = new Meter[SubCount];
    public WorldSeconds[] DaysSinceRain { get; } = new WorldSeconds[SubCount];

    // Reaches, ponds, and partition-level structures.
    public ChannelReachState[] Reaches { get; set; } = Array.Empty<ChannelReachState>();
    public BasinStageStorageState[] Ponds { get; set; } = Array.Empty<BasinStageStorageState>();

    public Fraction InitialSoilSaturationFrac { get; set; } = DefaultInitialSoilSatFrac;
    public Meter InitialGroundwaterMeters { get; set; } = DefaultInitialGwMeters;

    public int PartitionCount { get; private set; }
    public int WaterStageRevision { get; private set; }

    // Per-partition metadata and topological execution lists.
    private int[][] _partitionTopoSubCells = Array.Empty<int[]>();
    private int[][] _partitionReachIndices = Array.Empty<int[]>();
    private int[][] _partitionPondIndices = Array.Empty<int[]>();
    private WorldTimeSeconds[] _partitionLastUpdated = Array.Empty<WorldTimeSeconds>();
    private bool[] _partitionInitialized = Array.Empty<bool>();
    private WatershedMassLedger[] _partitionLedgers = Array.Empty<WatershedMassLedger>();
    private Fraction[] _partitionMinMuskingumWeight = Array.Empty<Fraction>();
    private DischargeM3PerSec[] _partitionMinDischarge = Array.Empty<DischargeM3PerSec>();
    private bool[] _partitionHasObservedDischarge = Array.Empty<bool>();
    private int[] _partitionTotalMuskingumSubSteps = Array.Empty<int>();
    private List<SubBasinPartitionLink>[] _partitionIncomingLinks = Array.Empty<List<SubBasinPartitionLink>>();
    private List<SubBasinPartitionLink>[] _partitionOutgoingLinks = Array.Empty<List<SubBasinPartitionLink>>();
    private PartitionExitSlot[] _exitSlots = Array.Empty<PartitionExitSlot>();

    // Reusable per-step reach, pond, and exit-slot buffers (disjoint per macro-cell, single-partition step at a time).
    private DischargeM3PerSec[] _reachInflow = Array.Empty<DischargeM3PerSec>();
    private VolumeM3[] _reachLateralVol = Array.Empty<VolumeM3>();
    private DischargeM3PerSec[] _reachOutMean = Array.Empty<DischargeM3PerSec>();
    private SedimentFluxM3PerSec[] _reachOutMeanQs = Array.Empty<SedimentFluxM3PerSec>();
    private int[] _reachImpoundmentPondIdx = Array.Empty<int>();
    private VolumeM3[] _pondLocalRunoffVol = Array.Empty<VolumeM3>();
    private VolumeM3[] _pondLocalGwVol = Array.Empty<VolumeM3>();
    private DischargeM3PerSec[] _pondUpstreamInflow = Array.Empty<DischargeM3PerSec>();
    private Meter[] _pondSampleWorldX = Array.Empty<Meter>();
    private Meter[] _pondSampleWorldZ = Array.Empty<Meter>();
    private bool[] _pondIsPlayerImpoundment = Array.Empty<bool>();
    private DischargeM3PerSec[] _exitSlotSurfaceQ = Array.Empty<DischargeM3PerSec>();
    private VolumeM3[] _exitSlotSubsurfaceVol = Array.Empty<VolumeM3>();
    private SedimentFluxM3PerSec[] _exitSlotSedimentQs = Array.Empty<SedimentFluxM3PerSec>();

    private bool _isPrecomputed;

    public MacroCellHydrologyState(int cellX, int cellZ, string? name = null)
    {
        Coord = new MacroCellCoord(cellX, cellZ);
        Name = name ?? $"Macro({cellX},{cellZ})";

        for (int i = 0; i < SubCount; i++)
        {
            NormalYFrac[i] = Fraction.One;
            D8DownstreamLocalIdx[i] = -1;
            D8Slope[i] = ChannelSlope.Zero;
            SubToPartitionId[i] = 0;
            SubToReachId[i] = -1;
            SubToPondIndex[i] = -1;
            DefaultVegetation[i] = SubCellVegetationCoupling.Bare;
        }
    }

    public static int ToLocalIndex(int localSubX, int localSubZ)
    {
        if ((uint)localSubX >= SubAxis)
            throw new ArgumentOutOfRangeException(nameof(localSubX));
        if ((uint)localSubZ >= SubAxis)
            throw new ArgumentOutOfRangeException(nameof(localSubZ));
        return localSubZ * SubAxis + localSubX;
    }

    /// <summary>
    /// Validates disjoint D8 partitions, sorts every partition's 64 m sub-cells in canonical
    /// high-to-low topological order with global (worldSubZ, worldSubX) tie-breaking, and
    /// precomputes static physical coefficients. Must be called after populating terrain/topology.
    /// </summary>
    public void PrecomputePartitionsAndTopology(bool openWorldBorderExitsByDefault = false)
    {
        int maxPart = 0;
        for (int i = 0; i < SubCount; i++)
        {
            if (SubToPartitionId[i] < 0)
                throw new InvalidOperationException($"Sub-cell {i} in {Name} has negative PartitionId.");
            if (SubToPartitionId[i] > maxPart)
                maxPart = SubToPartitionId[i];
        }
        for (int r = 0; r < Reaches.Length; r++)
        {
            if (Reaches[r].PartitionId > maxPart)
                maxPart = Reaches[r].PartitionId;
        }
        for (int p = 0; p < Ponds.Length; p++)
        {
            if (Ponds[p].PartitionId > maxPart)
                maxPart = Ponds[p].PartitionId;
        }

        PartitionCount = maxPart + 1;

        // Precompute static per-sub-cell hydrological coefficients.
        for (int s = 0; s < SubCount; s++)
        {
            if (ElevationAslMeters[s].Meters() == Fraction.Zero && BedElevMeters[s].Meters() != Fraction.Zero)
                ElevationAslMeters[s] = BedElevMeters[s];

            Meter thick = SoilThicknessMeters[s];
            Meter cap = thick > MinSoilThicknessMeters
                ? thick * WatershedHydrologyPhysics.SoilEffectivePorosity
                : Meter.Zero;
            SoilCapacityMeters[s] = cap;
            _soilFieldCapMeters[s] = cap * WatershedHydrologyPhysics.SoilFieldCapacityFrac;

            Fraction pRatio = (-(ElevationAslMeters[s].Meters() / ScaleHeightMeters)).Exp();
            _psychroGammaKpaPerC[s] = PsychrometricCoeffPerC * SeaLevelPressureKpa * pRatio;
            _deepPercRateMmPerDayAtSat[s] = DeepPercBaseMmPerDay
                * (Fraction.One + TwoFrac * FractureWeaknessFrac[s].Limit01());

            Fraction slopeRatio = D8Slope[s].RiseOverRun();
            _darcyBaseLambdaPerSec[s] = (WatershedHydrologyPhysics.SoilKLatMps.Mps()
                / WatershedHydrologyPhysics.SoilEffectivePorosity)
                * (slopeRatio / WatershedHistoryConstants.SubCellSizeMeters.Meters());
        }

        // Partition sub-cells and sort each partition in exact Kahn topological order over intra-partition
        // D8DownstreamLocalIdx edges with canonical (BedElevMeters desc, localIdx asc) tie-breaking so
        // every upstream parent strictly precedes its downstream child even across flat equal-elevation benches.
        var partSubLists = new List<int>[PartitionCount];
        for (int p = 0; p < PartitionCount; p++)
            partSubLists[p] = new List<int>();

        for (int s = 0; s < SubCount; s++)
            partSubLists[SubToPartitionId[s]].Add(s);

        _partitionTopoSubCells = new int[PartitionCount][];
        for (int p = 0; p < PartitionCount; p++)
            _partitionTopoSubCells[p] = OrderSubCellsTopologically(p, partSubLists[p]);

        // Group reaches per partition in topological upstream -> downstream order.
        _partitionReachIndices = new int[PartitionCount][];
        for (int p = 0; p < PartitionCount; p++)
        {
            var rList = new List<int>();
            for (int r = 0; r < Reaches.Length; r++)
            {
                if (Reaches[r].PartitionId == p)
                    rList.Add(r);
            }
            _partitionReachIndices[p] = OrderReachesTopologically(rList);
        }

        // Group ponds per partition.
        _partitionPondIndices = new int[PartitionCount][];
        for (int p = 0; p < PartitionCount; p++)
        {
            var pondList = new List<int>();
            for (int pi = 0; pi < Ponds.Length; pi++)
            {
                if (Ponds[pi].PartitionId == p)
                    pondList.Add(pi);
            }
            _partitionPondIndices[p] = pondList.ToArray();
        }

        // Build deterministic exit slots sorted by (PartitionId, ExitSubLocalIdx) from reaches, ponds, and subsurface exits.
        var exitList = new List<PartitionExitSlot>();
        for (int r = 0; r < Reaches.Length; r++)
        {
            if (Reaches[r].ExitSubCellLocalIdx >= 0)
            {
                AddUniqueExitSlot(exitList, Reaches[r].PartitionId, Reaches[r].ExitSubCellLocalIdx, openWorldBorderExitsByDefault);
            }
        }
        for (int pi = 0; pi < Ponds.Length; pi++)
        {
            if (Ponds[pi].ExitSubCellLocalIdx >= 0 && Ponds[pi].SpillTargetReachId < 0)
            {
                AddUniqueExitSlot(exitList, Ponds[pi].PartitionId, Ponds[pi].ExitSubCellLocalIdx, openWorldBorderExitsByDefault);
            }
        }
        for (int s = 0; s < SubCount; s++)
        {
            if (IsSubsurfaceBorderExit[s])
            {
                AddUniqueExitSlot(exitList, SubToPartitionId[s], s, openWorldBorderExitsByDefault);
            }
        }
        exitList.Sort((a, b) =>
        {
            int cp = a.PartitionId.CompareTo(b.PartitionId);
            return cp != 0 ? cp : a.ExitSubLocalIdx.CompareTo(b.ExitSubLocalIdx);
        });
        _exitSlots = exitList.ToArray();

        _partitionLastUpdated = new WorldTimeSeconds[PartitionCount];
        _partitionInitialized = new bool[PartitionCount];
        _partitionLedgers = new WatershedMassLedger[PartitionCount];
        _partitionMinMuskingumWeight = new Fraction[PartitionCount];
        _partitionMinDischarge = new DischargeM3PerSec[PartitionCount];
        _partitionHasObservedDischarge = new bool[PartitionCount];
        _partitionTotalMuskingumSubSteps = new int[PartitionCount];
        _partitionIncomingLinks = new List<SubBasinPartitionLink>[PartitionCount];
        _partitionOutgoingLinks = new List<SubBasinPartitionLink>[PartitionCount];

        for (int p = 0; p < PartitionCount; p++)
        {
            _partitionMinMuskingumWeight[p] = Fraction.One;
            _partitionIncomingLinks[p] = new List<SubBasinPartitionLink>();
            _partitionOutgoingLinks[p] = new List<SubBasinPartitionLink>();
        }

        _reachInflow = new DischargeM3PerSec[Reaches.Length];
        _reachLateralVol = new VolumeM3[Reaches.Length];
        _reachOutMean = new DischargeM3PerSec[Reaches.Length];
        _reachOutMeanQs = new SedimentFluxM3PerSec[Reaches.Length];
        _reachImpoundmentPondIdx = new int[Reaches.Length];
        for (int r = 0; r < Reaches.Length; r++)
            _reachImpoundmentPondIdx[r] = -1;
        _pondLocalRunoffVol = new VolumeM3[Ponds.Length];
        _pondLocalGwVol = new VolumeM3[Ponds.Length];
        _pondUpstreamInflow = new DischargeM3PerSec[Ponds.Length];
        _pondSampleWorldX = new Meter[Ponds.Length];
        _pondSampleWorldZ = new Meter[Ponds.Length];
        _pondIsPlayerImpoundment = new bool[Ponds.Length];
        _exitSlotSurfaceQ = new DischargeM3PerSec[_exitSlots.Length];
        _exitSlotSubsurfaceVol = new VolumeM3[_exitSlots.Length];
        _exitSlotSedimentQs = new SedimentFluxM3PerSec[_exitSlots.Length];

        // Precompute each pond's canonical weather sample point (mean of its pond sub-cells, exit sub-cell, or macro center).
        for (int pi = 0; pi < Ponds.Length; pi++)
        {
            Fraction sumX = Fraction.Zero;
            Fraction sumZ = Fraction.Zero;
            int pondSubCount = 0;
            for (int s = 0; s < SubCount; s++)
            {
                if (IsPondSubCell[s] && SubToPondIndex[s] == pi)
                {
                    sumX = sumX + WatershedHistoryConstants.SubToWorldCenterMeters(Sub0WorldX + (s % SubAxis)).Meters();
                    sumZ = sumZ + WatershedHistoryConstants.SubToWorldCenterMeters(Sub0WorldZ + (s / SubAxis)).Meters();
                    pondSubCount++;
                }
            }

            if (pondSubCount > 0)
            {
                Fraction countFrac = Fraction.Of(pondSubCount);
                _pondSampleWorldX[pi] = Meter.Meters(sumX / countFrac);
                _pondSampleWorldZ[pi] = Meter.Meters(sumZ / countFrac);
            }
            else if (Ponds[pi].ExitSubCellLocalIdx >= 0 && Ponds[pi].ExitSubCellLocalIdx < SubCount)
            {
                int es = Ponds[pi].ExitSubCellLocalIdx;
                _pondSampleWorldX[pi] = WatershedHistoryConstants.SubToWorldCenterMeters(Sub0WorldX + (es % SubAxis));
                _pondSampleWorldZ[pi] = WatershedHistoryConstants.SubToWorldCenterMeters(Sub0WorldZ + (es / SubAxis));
            }
            else
            {
                _pondSampleWorldX[pi] = WatershedHistoryConstants.SubToWorldCenterMeters(Sub0WorldX + SubAxis / 2);
                _pondSampleWorldZ[pi] = WatershedHistoryConstants.SubToWorldCenterMeters(Sub0WorldZ + SubAxis / 2);
            }
        }

        _isPrecomputed = true;
    }

    /// <summary>First-class queryable soil saturation fraction [0, 1] for a 64 m sub-cell.</summary>
    public Fraction SampleSoilSaturationFrac(int localSubX, int localSubZ)
        => SampleSoilSaturationFracByLocalIdx(ToLocalIndex(localSubX, localSubZ));

    public Fraction SampleSoilSaturationFracByLocalIdx(int localIdx)
    {
        if (IsPondSubCell[localIdx])
            return Fraction.One;
        Meter cap = SoilCapacityMeters[localIdx];
        if (cap.Meters() <= Fraction.Zero)
            return Fraction.Zero;
        return (SoilWaterMeters[localIdx].Meters() / cap.Meters()).Limit01();
    }

    /// <summary>Water-table depth below ground z_wt (m) consistent with ecohydrology-design.md §3A.3.</summary>
    public Meter SampleWaterTableDepthMeters(int localSubX, int localSubZ)
        => SampleWaterTableDepthByLocalIdx(ToLocalIndex(localSubX, localSubZ));

    public Meter SampleWaterTableDepthByLocalIdx(int localIdx)
    {
        if (IsPondSubCell[localIdx])
            return Meter.Zero;
        Meter hReg = SoilThicknessMeters[localIdx];
        if (hReg.Meters() <= Fraction.Zero)
            return Meter.Zero;
        Fraction sat = SampleSoilSaturationFracByLocalIdx(localIdx);
        Fraction sFc = WatershedHydrologyPhysics.SoilFieldCapacityFrac;
        Fraction excess = ((sat - sFc) / (Fraction.One - sFc)).Limit01();
        return hReg * (Fraction.One - excess);
    }

    public Meter SampleSnowSweMeters(int localSubX, int localSubZ)
        => SnowSweMeters[ToLocalIndex(localSubX, localSubZ)];

    public WorldTimeSeconds GetSubCellLastUpdatedTime(int localSubX, int localSubZ)
        => LastUpdatedWorldTime[ToLocalIndex(localSubX, localSubZ)];

    public bool IsSubCellInitializedAt(int localSubX, int localSubZ)
        => IsSubCellInitialized[ToLocalIndex(localSubX, localSubZ)];

    public bool IsPartitionInitialized(int partitionId)
        => _isPrecomputed && (uint)partitionId < (uint)PartitionCount && _partitionInitialized[partitionId];

    public WorldTimeSeconds GetPartitionLastUpdatedTime(int partitionId)
        => _partitionLastUpdated[partitionId];

    public WatershedMassLedger GetPartitionLedger(int partitionId)
        => _partitionLedgers[partitionId];

    public Fraction GetPartitionMinMuskingumWeight(int partitionId)
        => _partitionMinMuskingumWeight[partitionId];

    public DischargeM3PerSec GetPartitionMinObservedDischarge(int partitionId)
        => _partitionHasObservedDischarge[partitionId] ? _partitionMinDischarge[partitionId] : DischargeM3PerSec.Zero;

    public int GetPartitionMuskingumSubSteps(int partitionId)
        => _partitionTotalMuskingumSubSteps[partitionId];

    public SubCellHydrologySnapshot GetSubCellSnapshot(int localSubX, int localSubZ)
    {
        int idx = ToLocalIndex(localSubX, localSubZ);
        int partId = SubToPartitionId[idx];
        int rId = SubToReachId[idx];
        int pondIdx = SubToPondIndex[idx];

        DischargeM3PerSec reachQ = (rId >= 0 && rId < Reaches.Length)
            ? Reaches[rId].LastStepMeanQ
            : GetPartitionPrimaryExitDischarge(partId);

        Meter pondStage = Meter.Zero;
        Meter pondIce = Meter.Zero;
        VolumeM3 pondVol = VolumeM3.Zero;
        if (pondIdx < 0 && _isPrecomputed && (uint)partId < (uint)PartitionCount && _partitionPondIndices[partId].Length > 0)
            pondIdx = _partitionPondIndices[partId][0];
        if (pondIdx >= 0 && pondIdx < Ponds.Length)
        {
            pondStage = Ponds[pondIdx].StageMeters;
            pondIce = Ponds[pondIdx].IceThicknessMeters;
            pondVol = Ponds[pondIdx].Volume;
            if (Ponds[pondIdx].LastSpillQ > reachQ)
                reachQ = Ponds[pondIdx].LastSpillQ;
        }

        return new SubCellHydrologySnapshot(
            coord: new SubCellCoord(Sub0WorldX + localSubX, Sub0WorldZ + localSubZ),
            partitionId: partId,
            isInitialized: IsSubCellInitialized[idx],
            lastUpdatedWorldTime: LastUpdatedWorldTime[idx],
            canopyWaterMeters: CanopyWaterMeters[idx],
            snowSweMeters: SnowSweMeters[idx],
            soilWaterMeters: SoilWaterMeters[idx],
            cumulativeInfiltrationMeters: CumulativeInfiltrationMeters[idx],
            groundwaterMeters: GroundwaterMeters[idx],
            soilSaturationFrac: SampleSoilSaturationFracByLocalIdx(idx),
            waterTableDepthMeters: SampleWaterTableDepthByLocalIdx(idx),
            reachDischargeM3PerSec: reachQ,
            pondStageMeters: pondStage,
            pondIceThicknessMeters: pondIce,
            pondVolumeM3: pondVol);
    }

    public Meter GetPartitionMeanSweMeters(int partitionId)
    {
        EnsurePrecomputed();
        int[] subs = _partitionTopoSubCells[partitionId];
        Fraction sumM = Fraction.Zero;
        int landCount = 0;
        for (int i = 0; i < subs.Length; i++)
        {
            int s = subs[i];
            if (IsPondSubCell[s]) continue;
            sumM = sumM + SnowSweMeters[s].Meters();
            landCount++;
        }
        return landCount > 0 ? Meter.Meters(sumM / Fraction.Of(landCount)) : Meter.Zero;
    }

    public Meter GetMeanSweMeters()
    {
        Fraction sumM = Fraction.Zero;
        int landCount = 0;
        for (int s = 0; s < SubCount; s++)
        {
            if (IsPondSubCell[s]) continue;
            sumM = sumM + SnowSweMeters[s].Meters();
            landCount++;
        }
        return landCount > 0 ? Meter.Meters(sumM / Fraction.Of(landCount)) : Meter.Zero;
    }

    public Fraction GetPartitionMeanSoilSaturationFrac(int partitionId)
    {
        EnsurePrecomputed();
        int[] subs = _partitionTopoSubCells[partitionId];
        Fraction sum = Fraction.Zero;
        int count = 0;
        for (int i = 0; i < subs.Length; i++)
        {
            int s = subs[i];
            if (IsPondSubCell[s] || SoilCapacityMeters[s].Meters() <= Fraction.Zero) continue;
            sum = sum + SampleSoilSaturationFracByLocalIdx(s);
            count++;
        }
        return count > 0 ? sum / Fraction.Of(count) : Fraction.Zero;
    }

    public Fraction GetMeanSoilSaturationFrac()
    {
        Fraction sum = Fraction.Zero;
        int count = 0;
        for (int s = 0; s < SubCount; s++)
        {
            if (IsPondSubCell[s] || SoilCapacityMeters[s].Meters() <= Fraction.Zero) continue;
            sum = sum + SampleSoilSaturationFracByLocalIdx(s);
            count++;
        }
        return count > 0 ? sum / Fraction.Of(count) : Fraction.Zero;
    }

    public VolumeM3 GetPartitionStoredWaterVolume(int partitionId)
    {
        EnsurePrecomputed();
        int[] subs = _partitionTopoSubCells[partitionId];
        Fraction depthSumM = Fraction.Zero;
        for (int i = 0; i < subs.Length; i++)
        {
            int s = subs[i];
            if (IsPondSubCell[s]) continue;
            depthSumM = depthSumM
                + CanopyWaterMeters[s].Meters()
                + SnowSweMeters[s].Meters()
                + SoilWaterMeters[s].Meters()
                + GroundwaterMeters[s].Meters();
        }

        VolumeM3 total = WatershedHistoryConstants.SubCellAreaM2 * Meter.Meters(depthSumM);

        int[] ponds = _partitionPondIndices[partitionId];
        for (int i = 0; i < ponds.Length; i++)
            total += Ponds[ponds[i]].TotalStoredVolume;

        int[] reaches = _partitionReachIndices[partitionId];
        for (int i = 0; i < reaches.Length; i++)
            total += Reaches[reaches[i]].ChannelStorage;

        return total;
    }

    public VolumeM3 GetTotalStoredWaterVolume()
    {
        EnsurePrecomputed();
        VolumeM3 sum = VolumeM3.Zero;
        for (int p = 0; p < PartitionCount; p++)
        {
            if (_partitionInitialized[p])
                sum += GetPartitionStoredWaterVolume(p);
        }
        return sum;
    }

    public int GetPartitionSubCellCount(int partitionId)
    {
        EnsurePrecomputed();
        return _partitionTopoSubCells[partitionId].Length;
    }

    internal int[] GetPartitionSubCellIndices(int partitionId)
    {
        EnsurePrecomputed();
        return _partitionTopoSubCells[partitionId];
    }

    public Meter GetPartitionPrimaryPondStageMeters(int partitionId)
    {
        EnsurePrecomputed();
        int[] ponds = _partitionPondIndices[partitionId];
        if (ponds.Length == 0)
            return Meter.Zero;
        return Ponds[ponds[0]].StageMeters;
    }

    public bool TryGetSubCellPondSpillQ(int localSubIdx, out DischargeM3PerSec spillQ)
    {
        EnsurePrecomputed();
        if ((uint)localSubIdx >= SubCount)
        {
            spillQ = DischargeM3PerSec.Zero;
            return false;
        }
        int pondIdx = SubToPondIndex[localSubIdx];
        if (pondIdx < 0)
        {
            int[] partPonds = _partitionPondIndices[SubToPartitionId[localSubIdx]];
            if (partPonds.Length > 0)
                pondIdx = partPonds[0];
        }
        if (pondIdx >= 0 && pondIdx < Ponds.Length)
        {
            spillQ = Ponds[pondIdx].LastSpillQ;
            return true;
        }
        spillQ = DischargeM3PerSec.Zero;
        return false;
    }

    /// <summary>
    /// Applies a player log/boulder dam sill height or trench cut delta to the partition owning
    /// <paramref name="localSubIdx"/>, dynamically attaching an inline player-impoundment
    /// <see cref="BasinStageStorageState"/> when damming a free-flowing stream reach so water backs
    /// up genuinely off-screen while the player is kilometers away.
    /// </summary>
    public bool ApplyPlayerHydraulicEdit(int localSubIdx, Meter sillDeltaMeters, AreaM2 damGapAreaM2)
    {
        EnsurePrecomputed();
        if ((uint)localSubIdx >= SubCount)
            return false;

        int partitionId = SubToPartitionId[localSubIdx];
        int pondIdx = SubToPondIndex[localSubIdx];
        if (pondIdx < 0)
        {
            int[] partPonds = _partitionPondIndices[partitionId];
            if (partPonds.Length > 0)
                pondIdx = partPonds[0];
        }

        if (pondIdx < 0)
        {
            if (sillDeltaMeters <= Meter.Zero)
                return false;

            int rId = SubToReachId[localSubIdx];
            int spillTargetReachId = (rId >= 0 && rId < Reaches.Length) ? Reaches[rId].DownstreamReachId : -1;
            int exitSub = spillTargetReachId >= 0
                ? -1
                : ((rId >= 0 && rId < Reaches.Length && Reaches[rId].ExitSubCellLocalIdx >= 0)
                    ? Reaches[rId].ExitSubCellLocalIdx
                    : localSubIdx);
            Meter bed = BedElevMeters[localSubIdx];
            Meter baseSill = bed + Meter.Create(0.05);
            var impoundment = new BasinStageStorageState(
                partitionId: partitionId,
                bedElevMeters: bed,
                baseSillElevMeters: baseSill,
                sillWidthMeters: Meter.Create(4.0),
                baseAreaM2: AreaM2.SquareMeters(384.0),
                rimAreaM2: AreaM2.SquareMeters(1536.0),
                elevationAslMeters: ElevationAslMeters[localSubIdx],
                spillTargetReachId: spillTargetReachId,
                exitSubCellLocalIdx: exitSub,
                initialVolume: VolumeM3.Zero);
            impoundment.PlayerSillDeltaMeters = sillDeltaMeters;
            impoundment.DamGapAreaM2 = AreaM2.Max(AreaM2.Zero, damGapAreaM2);

            int newIdx = Ponds.Length;
            var nextPonds = new BasinStageStorageState[newIdx + 1];
            Array.Copy(Ponds, nextPonds, newIdx);
            nextPonds[newIdx] = impoundment;
            Ponds = nextPonds;

            Array.Resize(ref _pondLocalRunoffVol, newIdx + 1);
            Array.Resize(ref _pondLocalGwVol, newIdx + 1);
            Array.Resize(ref _pondUpstreamInflow, newIdx + 1);
            Array.Resize(ref _pondSampleWorldX, newIdx + 1);
            Array.Resize(ref _pondSampleWorldZ, newIdx + 1);
            Array.Resize(ref _pondIsPlayerImpoundment, newIdx + 1);
            _pondSampleWorldX[newIdx] = WatershedHistoryConstants.SubToWorldCenterMeters(Sub0WorldX + (localSubIdx % SubAxis));
            _pondSampleWorldZ[newIdx] = WatershedHistoryConstants.SubToWorldCenterMeters(Sub0WorldZ + (localSubIdx / SubAxis));
            _pondIsPlayerImpoundment[newIdx] = true;

            int[] oldPartPonds = _partitionPondIndices[partitionId];
            int[] nextPartPonds = new int[oldPartPonds.Length + 1];
            Array.Copy(oldPartPonds, nextPartPonds, oldPartPonds.Length);
            nextPartPonds[oldPartPonds.Length] = newIdx;
            _partitionPondIndices[partitionId] = nextPartPonds;

            SubToPondIndex[localSubIdx] = newIdx;
            if (rId >= 0 && rId < _reachImpoundmentPondIdx.Length)
                _reachImpoundmentPondIdx[rId] = newIdx;

            WaterStageRevision++;
            return true;
        }

        BasinStageStorageState pond = Ponds[pondIdx];
        Meter minDelta = -(pond.BaseSillElevMeters - pond.BedElevMeters);
        Meter nextSillDelta = Meter.Max(minDelta, pond.PlayerSillDeltaMeters + sillDeltaMeters);
        AreaM2 nextGap = nextSillDelta <= Meter.Zero
            ? AreaM2.Zero
            : AreaM2.Max(AreaM2.Zero, pond.DamGapAreaM2 + damGapAreaM2);
        bool isSyntheticImpoundment = pondIdx < _pondIsPlayerImpoundment.Length && _pondIsPlayerImpoundment[pondIdx];

        // If a player removes a previously built synthetic dam, re-attach on positive sill or detach once drained.
        int localReachId = SubToReachId[localSubIdx];
        bool reattached = false;
        if (isSyntheticImpoundment && nextSillDelta > Meter.Zero
            && localReachId >= 0 && localReachId < _reachImpoundmentPondIdx.Length
            && _reachImpoundmentPondIdx[localReachId] < 0)
        {
            _reachImpoundmentPondIdx[localReachId] = pondIdx;
            reattached = true;
        }

        if (nextSillDelta == pond.PlayerSillDeltaMeters && nextGap == pond.DamGapAreaM2 && !reattached)
            return false;

        pond.PlayerSillDeltaMeters = nextSillDelta;
        pond.DamGapAreaM2 = nextGap;

        if (isSyntheticImpoundment && nextSillDelta <= Meter.Zero && pond.Volume <= ImpoundmentDrainedVolumeM3)
            DetachPlayerImpoundmentReach(pondIdx);

        WaterStageRevision++;
        return true;
    }

    /// <summary>True if the partition owning <paramref name="localSubIdx"/> currently has any pond or active impoundment.</summary>
    public bool HasPondInSubCellPartition(int localSubIdx)
    {
        EnsurePrecomputed();
        if ((uint)localSubIdx >= SubCount)
            return false;
        if (SubToPondIndex[localSubIdx] >= 0)
            return true;
        int partId = SubToPartitionId[localSubIdx];
        return _partitionPondIndices[partId].Length > 0;
    }

    /// <summary>
    /// Samples the pond stage elevation strictly owned by <paramref name="localSubIdx"/> (either a natural
    /// lake/tarn sub-cell or an active player impoundment on that sub-cell's reach), avoiding false stage
    /// bleed from a pond at a different elevation elsewhere in the partition.
    /// </summary>
    internal bool TryGetLocalPondStageMeters(int localSubIdx, out Meter stageMeters, out bool isPlayerImpoundment)
    {
        EnsurePrecomputed();
        if ((uint)localSubIdx >= SubCount)
        {
            stageMeters = Meter.Zero;
            isPlayerImpoundment = false;
            return false;
        }

        int pondIdx = SubToPondIndex[localSubIdx];
        if (pondIdx >= 0 && pondIdx < Ponds.Length)
        {
            stageMeters = Ponds[pondIdx].StageMeters;
            isPlayerImpoundment = pondIdx < _pondIsPlayerImpoundment.Length && _pondIsPlayerImpoundment[pondIdx];
            return true;
        }

        int reachId = SubToReachId[localSubIdx];
        if (reachId >= 0 && reachId < _reachImpoundmentPondIdx.Length)
        {
            int impIdx = _reachImpoundmentPondIdx[reachId];
            if (impIdx >= 0 && impIdx < Ponds.Length)
            {
                stageMeters = Ponds[impIdx].StageMeters;
                isPlayerImpoundment = true;
                return true;
            }
        }

        stageMeters = Meter.Zero;
        isPlayerImpoundment = false;
        return false;
    }

    /// <summary>
    /// Refreshes elevation, geology, slope, and default vegetation for a sub-cell whose partition has
    /// not yet been initialized (e.g. opposite side of a ridge-straddling macro-cell carved later).
    /// </summary>
    internal bool RefreshUninitializedSubCell(
        int localIdx,
        Meter bedElevMeters,
        Meter elevAslMeters,
        Meter soilThicknessMeters,
        Fraction fractureWeaknessFrac,
        ChannelSlope d8Slope,
        in SubCellVegetationCoupling defaultVeg)
    {
        EnsurePrecomputed();
        if ((uint)localIdx >= SubCount)
            return false;
        int partId = SubToPartitionId[localIdx];
        if (IsPartitionInitialized(partId))
            return false;

        BedElevMeters[localIdx] = bedElevMeters;
        ElevationAslMeters[localIdx] = elevAslMeters;
        SoilThicknessMeters[localIdx] = soilThicknessMeters;
        FractureWeaknessFrac[localIdx] = fractureWeaknessFrac;
        D8Slope[localIdx] = d8Slope;
        DefaultVegetation[localIdx] = defaultVeg;

        Meter cap = soilThicknessMeters > MinSoilThicknessMeters
            ? soilThicknessMeters * WatershedHydrologyPhysics.SoilEffectivePorosity
            : Meter.Zero;
        SoilCapacityMeters[localIdx] = cap;
        _soilFieldCapMeters[localIdx] = cap * WatershedHydrologyPhysics.SoilFieldCapacityFrac;

        Fraction pRatio = (-(elevAslMeters.Meters() / ScaleHeightMeters)).Exp();
        _psychroGammaKpaPerC[localIdx] = PsychrometricCoeffPerC * SeaLevelPressureKpa * pRatio;
        _deepPercRateMmPerDayAtSat[localIdx] = DeepPercBaseMmPerDay
            * (Fraction.One + TwoFrac * fractureWeaknessFrac.Limit01());
        _darcyBaseLambdaPerSec[localIdx] = (WatershedHydrologyPhysics.SoilKLatMps.Mps()
            / WatershedHydrologyPhysics.SoilEffectivePorosity)
            * (d8Slope.RiseOverRun() / WatershedHistoryConstants.SubCellSizeMeters.Meters());
        return true;
    }

    private void DetachPlayerImpoundmentReach(int pondIdx)
    {
        for (int r = 0; r < _reachImpoundmentPondIdx.Length; r++)
        {
            if (_reachImpoundmentPondIdx[r] == pondIdx)
                _reachImpoundmentPondIdx[r] = -1;
        }
    }

    public DischargeM3PerSec GetPartitionPrimaryExitDischarge(int partitionId)
    {
        EnsurePrecomputed();
        int[] reaches = _partitionReachIndices[partitionId];
        if (reaches.Length == 0)
            return DischargeM3PerSec.Zero;
        return Reaches[reaches[reaches.Length - 1]].LastStepMeanQ;
    }

    internal IReadOnlyList<SubBasinPartitionLink> GetPartitionIncomingLinks(int partitionId)
        => _partitionIncomingLinks[partitionId];

    internal IReadOnlyList<SubBasinPartitionLink> GetPartitionOutgoingLinks(int partitionId)
        => _partitionOutgoingLinks[partitionId];

    internal void RegisterIncomingLink(in SubBasinPartitionLink link)
    {
        EnsurePrecomputed();
        var list = _partitionIncomingLinks[link.TargetPartitionId];
        for (int i = 0; i < list.Count; i++)
        {
            if (CompareLinksCanonically(list[i], link) == 0)
                return;
        }
        list.Add(link);
        list.Sort(CompareLinksCanonically);
    }

    internal void RegisterOutgoingLink(in SubBasinPartitionLink link)
    {
        EnsurePrecomputed();
        var list = _partitionOutgoingLinks[link.SourcePartitionId];
        for (int i = 0; i < list.Count; i++)
        {
            if (CompareLinksCanonically(list[i], link) == 0)
                return;
        }
        list.Add(link);
        list.Sort(CompareLinksCanonically);
    }

    internal PartitionExitSlot? FindExitSlot(int partitionId, int exitSubLocalIdx)
    {
        for (int i = 0; i < _exitSlots.Length; i++)
        {
            if (_exitSlots[i].PartitionId == partitionId && _exitSlots[i].ExitSubLocalIdx == exitSubLocalIdx)
                return _exitSlots[i];
        }
        return null;
    }

    internal void EnsurePartitionAsyncRings(
        int partitionId,
        WorldTimeSeconds targetEndTime,
        HashSet<(MacroCellHydrologyState Cell, int PartitionId)> activeBatch,
        OutflowHydrographRingPool ringPool)
    {
        var outgoing = _partitionOutgoingLinks[partitionId];
        for (int i = 0; i < _exitSlots.Length; i++)
        {
            PartitionExitSlot slot = _exitSlots[i];
            if (slot.PartitionId != partitionId) continue;

            bool needsRing = false;
            int linkedReceiverCount = 0;
            for (int k = 0; k < outgoing.Count; k++)
            {
                SubBasinPartitionLink link = outgoing[k];
                if (link.SourceExitSubLocalIdx != slot.ExitSubLocalIdx) continue;
                linkedReceiverCount++;

                bool receiverInBatch = activeBatch.Contains((link.TargetCell, link.TargetPartitionId));
                if (!receiverInBatch)
                {
                    bool receiverCaughtUp = link.TargetCell.IsPartitionInitialized(link.TargetPartitionId)
                        && link.TargetCell.GetPartitionLastUpdatedTime(link.TargetPartitionId) >= targetEndTime;
                    if (!receiverCaughtUp)
                    {
                        needsRing = true;
                        break;
                    }
                }
            }

            if (linkedReceiverCount == 0 && slot.IsOpenWorldBorder)
                needsRing = true;

            if (needsRing && slot.AsyncRing is null)
                slot.AsyncRing = ringPool.Rent();
        }
    }

    internal void ReleaseCaughtUpRings(int partitionId, OutflowHydrographRingPool ringPool)
    {
        if (!_partitionInitialized[partitionId])
            return;

        WorldTimeSeconds srcTime = _partitionLastUpdated[partitionId];
        var outgoing = _partitionOutgoingLinks[partitionId];

        for (int i = 0; i < _exitSlots.Length; i++)
        {
            PartitionExitSlot slot = _exitSlots[i];
            if (slot.PartitionId != partitionId || slot.AsyncRing is null) continue;

            int linkedCount = 0;
            bool allCaughtUp = true;
            for (int k = 0; k < outgoing.Count; k++)
            {
                SubBasinPartitionLink link = outgoing[k];
                if (link.SourceExitSubLocalIdx != slot.ExitSubLocalIdx) continue;
                linkedCount++;

                if (!link.TargetCell.IsPartitionInitialized(link.TargetPartitionId)
                    || link.TargetCell.GetPartitionLastUpdatedTime(link.TargetPartitionId) < srcTime)
                {
                    allCaughtUp = false;
                    break;
                }
            }

            if ((linkedCount > 0 && allCaughtUp) || (linkedCount == 0 && !slot.IsOpenWorldBorder))
            {
                ringPool.Return(slot.AsyncRing);
                slot.AsyncRing = null;
            }
        }
    }

    /// <summary>
    /// Resets volatile hydrological state strictly on <paramref name="partitionId"/> back to
    /// <paramref name="waterYearStartTime"/> while preserving opposite-divide partitions and all
    /// persisted player dam/trench edits on <see cref="Ponds"/>.
    /// </summary>
    public void ResetPartitionVolatileToWaterYearAnchor(
        int partitionId,
        WorldTimeSeconds waterYearStartTime,
        OutflowHydrographRingPool? ringPool = null)
    {
        EnsurePrecomputed();

        int[] subs = _partitionTopoSubCells[partitionId];
        for (int i = 0; i < subs.Length; i++)
        {
            int s = subs[i];
            LastUpdatedWorldTime[s] = waterYearStartTime;
            IsSubCellInitialized[s] = true;
            CanopyWaterMeters[s] = Meter.Zero;
            SnowSweMeters[s] = Meter.Zero;
            CumulativeInfiltrationMeters[s] = Meter.Zero;
            DaysSinceRain[s] = WorldSeconds.Zero;

            if (IsPondSubCell[s])
            {
                SoilWaterMeters[s] = Meter.Zero;
                GroundwaterMeters[s] = Meter.Zero;
            }
            else
            {
                SoilWaterMeters[s] = SoilCapacityMeters[s] * InitialSoilSaturationFrac;
                GroundwaterMeters[s] = InitialGroundwaterMeters;
            }
        }

        int[] ponds = _partitionPondIndices[partitionId];
        for (int i = 0; i < ponds.Length; i++)
            Ponds[ponds[i]].ResetVolatile();

        int[] reaches = _partitionReachIndices[partitionId];
        for (int i = 0; i < reaches.Length; i++)
            Reaches[reaches[i]].ResetVolatile();

        for (int i = 0; i < _exitSlots.Length; i++)
        {
            PartitionExitSlot slot = _exitSlots[i];
            if (slot.PartitionId != partitionId) continue;
            slot.LastStepFlux = RingFluxSlot.Zero;
            slot.HasLastStepFlux = false;
            slot.LastStepWasDaily = false;
            slot.LastStepEndTime = waterYearStartTime;
            slot.LastStepDuration = WorldSeconds.Zero;
            if (slot.AsyncRing is not null)
            {
                if (ringPool is not null)
                {
                    ringPool.Return(slot.AsyncRing);
                    slot.AsyncRing = null;
                }
                else
                {
                    slot.AsyncRing.Reset();
                }
            }
        }

        _partitionInitialized[partitionId] = true;
        _partitionLastUpdated[partitionId] = waterYearStartTime;
        _partitionMinMuskingumWeight[partitionId] = Fraction.One;
        _partitionMinDischarge[partitionId] = DischargeM3PerSec.Zero;
        _partitionHasObservedDischarge[partitionId] = false;
        _partitionTotalMuskingumSubSteps[partitionId] = 0;

        _partitionLedgers[partitionId].Reset();
        _partitionLedgers[partitionId].InitialStorage = GetPartitionStoredWaterVolume(partitionId);
    }

    /// <summary>
    /// Advances strictly <paramref name="partitionId"/> across one canonical tick [tStart, tStart + dt]
    /// using pure deterministic weather, coupled vegetation, Green-Ampt infiltration, separated 3-component ET,
    /// Darcy lateral seepage, analytical-Newton basin V(h), and Todini (2007) Muskingum-Cunge routing.
    /// </summary>
    internal void StepPartitionCanonicalTick(
        int partitionId,
        WorldTimeSeconds tickStartTime,
        WorldSeconds dt,
        bool isDailyTick,
        long canonicalSlotIndex,
        int subDailySlotsPerDay,
        in WatershedTickWeatherFrame tickWeatherFrame,
        SubCellVegetationCouplingProvider? vegetationProvider)
    {
        EnsurePrecomputed();

        WorldTimeSeconds tickEndTime = tickStartTime + dt;
        Fraction dtSec = dt.Seconds();
        Fraction mmPerDayToMeters = (Fraction.Of(0.001) / WatershedHistoryConstants.SecondsPerDayFrac) * dtSec;
        Meter ksDtMeters = WatershedHydrologyPhysics.SoilKsMps * dt;
        Fraction wfDecayFrac = (-(dtSec / WatershedHydrologyPhysics.WettingFrontRedistTauSec.Seconds())).Exp();
        Fraction gwReleaseFrac = Fraction.One - (-(dtSec / WatershedHydrologyPhysics.GwBaseflowRecessionTauSec.Seconds())).Exp();

        int[] reaches = _partitionReachIndices[partitionId];
        for (int i = 0; i < reaches.Length; i++)
        {
            int r = reaches[i];
            _reachInflow[r] = DischargeM3PerSec.Zero;
            _reachLateralVol[r] = VolumeM3.Zero;
            _reachOutMean[r] = DischargeM3PerSec.Zero;
            _reachOutMeanQs[r] = SedimentFluxM3PerSec.Zero;
        }

        int[] ponds = _partitionPondIndices[partitionId];
        for (int i = 0; i < ponds.Length; i++)
        {
            int pi = ponds[i];
            _pondLocalRunoffVol[pi] = VolumeM3.Zero;
            _pondLocalGwVol[pi] = VolumeM3.Zero;
            _pondUpstreamInflow[pi] = DischargeM3PerSec.Zero;
        }

        for (int i = 0; i < _exitSlots.Length; i++)
        {
            if (_exitSlots[i].PartitionId == partitionId)
            {
                _exitSlotSurfaceQ[i] = DischargeM3PerSec.Zero;
                _exitSlotSubsurfaceVol[i] = VolumeM3.Zero;
                _exitSlotSedimentQs[i] = SedimentFluxM3PerSec.Zero;
            }
        }

        // 1. Read upstream inflows from incoming links in canonical order (direct lockstep OR async ring).
        var incoming = _partitionIncomingLinks[partitionId];
        VolumeM3 stepUpstreamInflowVol = VolumeM3.Zero;

        for (int u = 0; u < incoming.Count; u++)
        {
            SubBasinPartitionLink link = incoming[u];
            PartitionExitSlot srcSlot = link.SourceCell.FindExitSlot(link.SourcePartitionId, link.SourceExitSubLocalIdx)
                ?? throw new InvalidOperationException(
                    $"Missing exit slot (partition {link.SourcePartitionId}, sub {link.SourceExitSubLocalIdx}) on {link.SourceCell.Name}.");

            RingFluxSlot flux;
            if (srcSlot.HasLastStepFlux
                && srcSlot.LastStepWasDaily == isDailyTick
                && srcSlot.LastStepDuration == dt
                && (srcSlot.LastStepEndTime.Seconds() - tickEndTime.Seconds()).Abs() <= TinyTimeTolSec)
            {
                // Lockstep direct handoff (0 B ring overhead!).
                flux = srcSlot.LastStepFlux;
            }
            else if (srcSlot.AsyncRing is not null)
            {
                bool ok = isDailyTick
                    ? srcSlot.AsyncRing.TryReadDay(canonicalSlotIndex, out flux)
                    : srcSlot.AsyncRing.TryReadSubDaily(canonicalSlotIndex, out flux);
                if (!ok)
                {
                    throw new InvalidOperationException(
                        $"Missing upstream async ring slot {(isDailyTick ? "day" : "sub-daily")} {canonicalSlotIndex} from {link.SourceCell.Name} -> {Name}.");
                }
            }
            else
            {
                throw new InvalidOperationException(
                    $"Upstream partition ({link.SourceCell.Name}, p={link.SourcePartitionId}) is neither in lockstep nor backed by an async ring at slot {canonicalSlotIndex}.");
            }

            stepUpstreamInflowVol += (flux.SurfaceQ + flux.SubsurfaceDarcyQ) * dt;

            if (flux.SurfaceQ.CubicMetersPerSec() > Fraction.Zero)
            {
                if (link.IntoPondDirectly)
                    _pondUpstreamInflow[link.TargetPondIndex] += flux.SurfaceQ;
                else if (link.TargetReachId >= 0)
                    _reachInflow[link.TargetReachId] += flux.SurfaceQ;
            }

            // Lateral Darcy subsurface seepage entering a receiving 64 m sub-cell (or pond/reach if unmapped).
            if (flux.SubsurfaceDarcyQ.CubicMetersPerSec() > Fraction.Zero)
            {
                VolumeM3 subInVol = flux.SubsurfaceDarcyQ * dt;
                int recSub = link.TargetReceiveSubLocalIdx;
                if (recSub >= 0 && !IsPondSubCell[recSub] && SoilCapacityMeters[recSub].Meters() > Fraction.Zero)
                {
                    Meter subInDepth = subInVol / WatershedHistoryConstants.SubCellAreaM2;
                    Meter cap = SoilCapacityMeters[recSub];
                    Meter updated = SoilWaterMeters[recSub] + subInDepth;
                    if (updated.Meters() > cap.Meters())
                    {
                        Meter dunneExcess = Meter.Meters(updated.Meters() - cap.Meters());
                        SoilWaterMeters[recSub] = cap;
                        VolumeM3 dunneVol = WatershedHistoryConstants.SubCellAreaM2 * dunneExcess;
                        RouteSubCellWaterToSink(recSub, dunneVol, VolumeM3.Zero, dt);
                    }
                    else
                    {
                        SoilWaterMeters[recSub] = updated;
                    }
                }
                else if (link.IntoPondDirectly)
                {
                    _pondLocalGwVol[link.TargetPondIndex] += subInVol;
                }
                else if (link.TargetReachId >= 0)
                {
                    _reachLateralVol[link.TargetReachId] += subInVol;
                }
            }
        }

        // 2. Step all 64 m sub-cells in this partition in canonical topological (high-to-low) order.
        Fraction accPrecipDepthM = Fraction.Zero;
        Fraction accCanopyEvapDepthM = Fraction.Zero;
        Fraction accBareEvapDepthM = Fraction.Zero;
        Fraction accTranspDepthM = Fraction.Zero;
        Fraction accSnowSublimDepthM = Fraction.Zero;

        int[] topoSubs = _partitionTopoSubCells[partitionId];
        for (int idx = 0; idx < topoSubs.Length; idx++)
        {
            int s = topoSubs[idx];
            if (IsPondSubCell[s])
            {
                LastUpdatedWorldTime[s] = tickEndTime;
                IsSubCellInitialized[s] = true;
                continue;
            }

            int lx = s % SubAxis;
            int lz = s / SubAxis;
            int worldSubX = Sub0WorldX + lx;
            int worldSubZ = Sub0WorldZ + lz;
            Meter wx = WatershedHistoryConstants.SubToWorldCenterMeters(worldSubX);
            Meter wz = WatershedHistoryConstants.SubToWorldCenterMeters(worldSubZ);

            WatershedWeatherForcing w = tickWeatherFrame.EvaluateAt(
                wx, wz, ElevationAslMeters[s],
                NormalXFrac[s], NormalYFrac[s], NormalZFrac[s]);

            Fraction currentSat = SampleSoilSaturationFracByLocalIdx(s);
            SubCellVegetationCoupling veg = vegetationProvider is not null
                ? vegetationProvider(worldSubX, worldSubZ, tickStartTime, currentSat)
                : DefaultVegetation[s];

            Fraction airTC = w.AirTempC.Celsius();
            Fraction rh = w.RelativeHumidityFrac;
            Fraction oneMinusRh = Fraction.Max(Fraction.Zero, Fraction.One - rh);
            Fraction solarW = w.SolarIrradianceWPerM2.WPerM2();
            Fraction windMps = w.WindSpeedMps.Mps();

            Fraction rainFallM = w.RainRateMps.Mps() * dtSec;
            Fraction snowFallM = w.SnowSweRateMps.Mps() * dtSec;
            accPrecipDepthM = accPrecipDepthM + rainFallM + snowFallM;

            DaysSinceRain[s] = rainFallM >= RainResetDepthMetersFrac
                ? WorldSeconds.Zero
                : WorldSeconds.Min(MaxDryCrustDuration, DaysSinceRain[s] + dt);

            Fraction cwM = CanopyWaterMeters[s].Meters();
            Fraction sweM = SnowSweMeters[s].Meters();
            Fraction swM = SoilWaterMeters[s].Meters();
            Fraction soilCapM = SoilCapacityMeters[s].Meters();

            // 2a. Canopy rain & snow interception.
            Fraction vegCover = veg.CanopyInterceptionFrac;
            Fraction rainCapM = veg.RainInterceptionCapacityMeters.Meters();
            Fraction snowCapM = veg.SnowInterceptionCapacityMeters.Meters();
            if (vegCover > Fraction.Zero)
            {
                if (rainFallM > Fraction.Zero && rainCapM > Fraction.Zero)
                {
                    Fraction rem = rainCapM - cwM;
                    if (rem > Fraction.Zero)
                    {
                        Fraction intercepted = Fraction.Min(rainFallM * vegCover, rem);
                        cwM = cwM + intercepted;
                        rainFallM = rainFallM - intercepted;
                    }
                }

                if (snowFallM > Fraction.Zero && snowCapM > Fraction.Zero)
                {
                    Fraction maxCap = Fraction.Max(snowCapM, rainCapM);
                    Fraction rem = maxCap - cwM;
                    if (rem > Fraction.Zero)
                    {
                        Fraction intercepted = Fraction.Min(snowFallM * veg.OverstoryCoverFrac, rem);
                        cwM = cwM + intercepted;
                        snowFallM = snowFallM - intercepted;
                    }
                }
            }

            sweM = sweM + snowFallM;

            // Vapor pressure terms (only when canopy is wet, snow is present, or daytime soil ET active).
            bool noRain = w.RainRateMps.Mps() <= TinyRainRateMps;
            bool needVapor = (cwM > Fraction.Zero)
                || (sweM > Fraction.Zero && noRain)
                || (airTC > Fraction.Zero && solarW > Fraction.Zero && soilCapM > Fraction.Zero && swM > Fraction.Zero && sweM < SnowGroundEtThresholdMeters.Meters());

            Fraction esW = Fraction.Zero;
            Fraction deltaW = Fraction.Zero;
            Fraction esI = Fraction.Zero;
            if (needVapor)
            {
                PressureKpa esWaterKpa = WatershedHydrologyPhysics.ComputeSaturationVaporPressureWaterKpa(w.AirTempC);
                VaporPressureSlopeKpaPerC slopeKpaPerC = WatershedHydrologyPhysics.ComputeVaporPressureSlopeKpaPerC(w.AirTempC, esWaterKpa);
                esW = esWaterKpa.Kpa();
                deltaW = slopeKpaPerC.KpaPerC();
                esI = airTC <= Fraction.Zero
                    ? WatershedHydrologyPhysics.ComputeSaturationVaporPressureIceKpa(w.AirTempC).Kpa()
                    : esW;
            }

            // 2b. Canopy evaporation / sublimation & warm snow unloading.
            if (cwM > Fraction.Zero)
            {
                if (airTC > Fraction.Zero)
                {
                    Fraction gamma = _psychroGammaKpaPerC[s];
                    Fraction rnCan = CanopyWetEvapRadCoeff * solarW * vegCover;
                    Fraction eCanMmD = (deltaW * rnCan + gamma * PenmanWindConst * (Fraction.One + PenmanWindSlope * windMps) * (esW * oneMinusRh))
                                     / (LatentHeatMjPerKg * (deltaW + gamma));
                    Fraction eCanM = Fraction.Max(Fraction.Zero, eCanMmD) * mmPerDayToMeters;
                    Fraction ev = Fraction.Min(eCanM, cwM);
                    cwM = cwM - ev;
                    accCanopyEvapDepthM = accCanopyEvapDepthM + ev;

                    if (cwM > rainCapM)
                    {
                        rainFallM = rainFallM + (cwM - rainCapM);
                        cwM = rainCapM;
                    }
                }
                else if (noRain)
                {
                    Fraction vpdIce = esI - rh * esW;
                    if (vpdIce > Fraction.Zero)
                    {
                        Fraction subMmD = CanopySublimMultiplier
                            * WatershedHydrologyPhysics.SublimBaseMmPerDayKpa
                            * (Fraction.One + WatershedHydrologyPhysics.SublimWindCoeffPerMps * windMps)
                            * vpdIce;
                        if (subMmD > CanopySublimMaxMmPerDay)
                            subMmD = CanopySublimMaxMmPerDay;
                        Fraction subM = Fraction.Min(subMmD * mmPerDayToMeters, cwM);
                        cwM = cwM - subM;
                        accCanopyEvapDepthM = accCanopyEvapDepthM + subM;
                    }
                }
            }
            CanopyWaterMeters[s] = Meter.Meters(cwM);

            // 2c. Ground snowpack melt (Beer-Lambert shaded Hock) & Hood sublimation.
            Fraction meltM = Fraction.Zero;
            if (sweM > Fraction.Zero)
            {
                if (airTC > Fraction.Zero)
                {
                    Fraction groundSolarW = solarW * veg.CanopyTransmittance;
                    Fraction m = (WatershedHydrologyPhysics.DdfMmPerDayC
                        + WatershedHydrologyPhysics.ASnowMeltMmPerDayCWPerM2 * groundSolarW)
                        * airTC * mmPerDayToMeters;
                    meltM = Fraction.Min(Fraction.Max(Fraction.Zero, m), sweM);
                    sweM = sweM - meltM;
                }

                if (sweM > Fraction.Zero && noRain)
                {
                    Fraction vpdIce = esI - rh * esW;
                    if (vpdIce > Fraction.Zero)
                    {
                        Fraction groundWind = windMps * veg.GroundWindMultiplier;
                        Fraction subMmD = WatershedHydrologyPhysics.SublimBaseMmPerDayKpa
                            * (Fraction.One + WatershedHydrologyPhysics.SublimWindCoeffPerMps * groundWind)
                            * vpdIce;
                        if (subMmD > WatershedHydrologyPhysics.SublimMaxMmPerDay)
                            subMmD = WatershedHydrologyPhysics.SublimMaxMmPerDay;
                        Fraction subM = Fraction.Min(subMmD * mmPerDayToMeters, sweM);
                        sweM = sweM - subM;
                        accSnowSublimDepthM = accSnowSublimDepthM + subM;
                    }
                }
            }
            SnowSweMeters[s] = Meter.Meters(sweM);

            // 2d. Integrated Green-Ampt infiltration with exact Ks*dt short-circuit.
            Fraction supplyM = rainFallM + meltM;
            Fraction infilM = Fraction.Zero;
            if (soilCapM > Fraction.Zero)
            {
                Fraction ciM = CumulativeInfiltrationMeters[s].Meters();
                Fraction ksDtM = ksDtMeters.Meters();

                if (supplyM > Fraction.Zero)
                {
                    Fraction availPoreM = soilCapM - swM;
                    if (availPoreM > Fraction.Zero)
                    {
                        if (supplyM <= ksDtM)
                        {
                            infilM = Fraction.Min(supplyM, availPoreM);
                        }
                        else
                        {
                            Fraction sat = (swM / soilCapM).Limit01();
                            Fraction deltaTheta = Fraction.Max(
                                Fraction.Of(1e-4),
                                WatershedHydrologyPhysics.SoilEffectivePorosity * (Fraction.One - sat));
                            Meter psiDelta = WatershedHydrologyPhysics.SoilSuctionHeadMeters * deltaTheta;
                            Meter potInfil = WatershedHydrologyPhysics.SolveIntegratedGreenAmptStep(
                                Meter.Meters(ciM), psiDelta, ksDtMeters);
                            Fraction capLim = Fraction.Min(potInfil.Meters(), availPoreM);
                            infilM = Fraction.Min(supplyM, capLim);
                        }
                        swM = swM + infilM;
                        ciM = ciM + infilM;
                    }
                }

                if (supplyM < ksDtM && ciM > Fraction.Zero)
                {
                    ciM = ciM * wfDecayFrac;
                    if (ciM < TinyCumInfilMeters)
                        ciM = Fraction.Zero;
                }
                CumulativeInfiltrationMeters[s] = Meter.Meters(ciM);
            }
            Fraction surfRunoffM = Fraction.Max(Fraction.Zero, supplyM - infilM);

            // 2e. Separated Bare-Soil Evaporation + LAI-Driven Root-Zone Transpiration (#140).
            if (soilCapM > Fraction.Zero
                && swM > Fraction.Zero
                && sweM < SnowGroundEtThresholdMeters.Meters()
                && airTC > Fraction.Zero
                && solarW > Fraction.Zero)
            {
                Fraction sat = (swM / soilCapM).Limit01();
                Fraction gamma = _psychroGammaKpaPerC[s];
                Fraction ptRn = PtAlphaOverLambda * (deltaW / (deltaW + gamma)) * (SoilEtRadCoeff * solarW);

                Fraction bareFrac = veg.BareGroundFrac;
                if (bareFrac > Fraction.Zero)
                {
                    Fraction bareMoist = Fraction.Min(Fraction.One, sat * TwoFrac);
                    Fraction ritchieAtten = Fraction.One / (Fraction.One + RitchieStage2Coeff * veg.DaysSinceRain).Sqrt();
                    Fraction eBareM = ptRn * bareFrac * BareEvapEfficiency * bareMoist * ritchieAtten * mmPerDayToMeters;
                    Fraction eb = Fraction.Min(Fraction.Max(Fraction.Zero, eBareM), swM);
                    swM = swM - eb;
                    accBareEvapDepthM = accBareEvapDepthM + eb;
                }

                Fraction activeLai = veg.ActiveTranspirationLai.Index();
                if (activeLai > Fraction.Zero && swM > Fraction.Zero)
                {
                    Fraction activeCover = Fraction.One - (-(TranspBeerK * activeLai)).Exp();
                    if (vegCover > Fraction.Zero && activeCover > vegCover)
                        activeCover = vegCover;

                    Fraction dormancy = Fraction.Min(Fraction.One, airTC * InvDormancyTempC);
                    Fraction fVpd = Fraction.Max(MinVpdFactor, Fraction.One - VpdSlopePerKpa * (esW * oneMinusRh));
                    Fraction fSoil = ((sat - WiltingPointOffset) * TwoFrac).Limit01();

                    if (fSoil > Fraction.Zero && activeCover > Fraction.Zero)
                    {
                        Fraction dryCan = rainCapM > Fraction.Zero
                            ? (Fraction.One - cwM / rainCapM).LimitTo(MinDryCanopyFactor, Fraction.One)
                            : Fraction.One;

                        Fraction condScale = veg.CanopyConductanceMps.Mps() > Fraction.Zero
                            ? (veg.CanopyConductanceMps.Mps() / RefCanopyConductanceMps).LimitTo(MinConductanceScale, MaxConductanceScale)
                            : Fraction.One;

                        Fraction eTrM = ptRn * activeCover * TranspEfficiency * dormancy * fVpd * fSoil * dryCan * condScale * mmPerDayToMeters;
                        Fraction tr = Fraction.Min(Fraction.Max(Fraction.Zero, eTrM), swM);
                        swM = swM - tr;
                        accTranspDepthM = accTranspDepthM + tr;
                    }
                }
            }

            // 2f. Deep fractured-bedrock percolation -> crystalline GW storage & baseflow release.
            Fraction gwM = GroundwaterMeters[s].Meters();
            if (soilCapM > Fraction.Zero && swM > Fraction.Zero)
            {
                Fraction sat = (swM / soilCapM).Limit01();
                Fraction percM = Fraction.Min(_deepPercRateMmPerDayAtSat[s] * sat * mmPerDayToMeters, swM);
                swM = swM - percM;
                gwM = gwM + percM;
            }

            Fraction gwBaseM = gwM > Fraction.Zero ? gwM * gwReleaseFrac : Fraction.Zero;
            GroundwaterMeters[s] = Meter.Meters(Fraction.Max(Fraction.Zero, gwM - gwBaseM));

            // 2g. Dupuit-Forchheimer Darcy lateral drainage (Padé [2/2] for x <= 0.5).
            Fraction dunneReturnM = Fraction.Zero;
            if (soilCapM > Fraction.Zero)
            {
                Meter darcyOut = WatershedHydrologyPhysics.ComputeDarcyLateralOutflow(
                    Meter.Meters(swM),
                    SoilCapacityMeters[s],
                    _soilFieldCapMeters[s],
                    _darcyBaseLambdaPerSec[s],
                    dt);
                Fraction darcyOutM = darcyOut.Meters();
                if (darcyOutM > Fraction.Zero)
                {
                    swM = Fraction.Max(Fraction.Zero, swM - darcyOutM);
                    int ds = D8DownstreamLocalIdx[s];

                    if (IsSubsurfaceBorderExit[s])
                    {
                        int exitSlotIdx = FindExitSlotIndex(partitionId, s);
                        if (exitSlotIdx >= 0)
                            _exitSlotSubsurfaceVol[exitSlotIdx] += WatershedHistoryConstants.SubCellAreaM2 * darcyOut;
                        else
                            dunneReturnM = darcyOutM;
                    }
                    else if (ds >= 0
                        && SubToPartitionId[ds] == partitionId
                        && !IsPondSubCell[ds]
                        && SoilCapacityMeters[ds].Meters() > Fraction.Zero)
                    {
                        Fraction dsCapM = SoilCapacityMeters[ds].Meters();
                        Fraction dsNewM = SoilWaterMeters[ds].Meters() + darcyOutM;
                        if (dsNewM > dsCapM)
                        {
                            dunneReturnM = dsNewM - dsCapM;
                            SoilWaterMeters[ds] = SoilCapacityMeters[ds];
                        }
                        else
                        {
                            SoilWaterMeters[ds] = Meter.Meters(dsNewM);
                        }
                    }
                    else
                    {
                        dunneReturnM = darcyOutM;
                    }
                }
            }
            SoilWaterMeters[s] = Meter.Meters(swM);

            // 2h. Route local surface runoff, Dunne return flow, and GW baseflow into this partition's sink.
            VolumeM3 surfAndDunneVol = WatershedHistoryConstants.SubCellAreaM2 * Meter.Meters(surfRunoffM + dunneReturnM);
            VolumeM3 gwVol = WatershedHistoryConstants.SubCellAreaM2 * Meter.Meters(gwBaseM);
            RouteSubCellWaterToSink(s, surfAndDunneVol, gwVol, dt);

            LastUpdatedWorldTime[s] = tickEndTime;
            IsSubCellInitialized[s] = true;
        }

        bool stageChanged = false;

        // 3. Route reaches draining into ponds (natural or player-impounded) first.
        for (int i = 0; i < reaches.Length; i++)
        {
            int r = reaches[i];
            if (Reaches[r].DrainsToPond || _reachImpoundmentPondIdx[r] >= 0)
            {
                DischargeM3PerSec prevQ = Reaches[r].LastStepMeanQ;
                StepSingleReach(partitionId, r, dt, isDailyTick);
                if ((Reaches[r].LastStepMeanQ.CubicMetersPerSec() - prevQ.CubicMetersPerSec()).Abs() > StageDischargeDeltaThresholdM3s)
                    stageChanged = true;
            }
        }

        // 4. Step ponds in this partition via analytical-Newton V(h) + Ashton/Bilello ice & snow-on-ice.
        VolumeM3 stepPondPrecipVol = VolumeM3.Zero;
        VolumeM3 stepPondEvapVol = VolumeM3.Zero;
        VolumeM3 stepPondSnowSublimVol = VolumeM3.Zero;
        VolumeM3 stepPondSeepVol = VolumeM3.Zero;

        for (int i = 0; i < ponds.Length; i++)
        {
            int pi = ponds[i];
            BasinStageStorageState pond = Ponds[pi];
            Meter prevStage = pond.StageMeters;

            WatershedWeatherForcing wPond = tickWeatherFrame.EvaluateAt(
                _pondSampleWorldX[pi], _pondSampleWorldZ[pi], pond.ElevationAslMeters,
                Fraction.Zero, Fraction.One, Fraction.Zero);

            DischargeM3PerSec qInPond = _pondUpstreamInflow[pi] + (_pondLocalRunoffVol[pi] / dt);
            for (int ri = 0; ri < reaches.Length; ri++)
            {
                int r = reaches[ri];
                int targetPond = Reaches[r].DrainsToPond ? Reaches[r].PondIndex : _reachImpoundmentPondIdx[r];
                if (targetPond == pi)
                    qInPond += _reachOutMean[r];
            }
            DischargeM3PerSec qGwPond = _pondLocalGwVol[pi] / dt;

            pond.StepMassBalance(
                in wPond, dt, qInPond, qGwPond,
                out VolumeM3 directPrecip, out VolumeM3 evapV, out VolumeM3 pondSnowSublimV, out VolumeM3 seepV, out VolumeM3 spillV);

            stepPondPrecipVol += directPrecip;
            stepPondEvapVol += evapV;
            stepPondSnowSublimVol += pondSnowSublimV;
            stepPondSeepVol += seepV;

            if (pond.StageMeters != prevStage)
                stageChanged = true;

            if (pond.SpillTargetReachId >= 0)
            {
                _reachInflow[pond.SpillTargetReachId] += pond.LastSpillQ;
            }
            else if (pond.ExitSubCellLocalIdx >= 0)
            {
                int pondExitIdx = FindExitSlotIndex(partitionId, pond.ExitSubCellLocalIdx);
                if (pondExitIdx >= 0)
                    _exitSlotSurfaceQ[pondExitIdx] += pond.LastSpillQ;
            }

            if (pi < _pondIsPlayerImpoundment.Length && _pondIsPlayerImpoundment[pi]
                && pond.PlayerSillDeltaMeters <= Meter.Zero
                && pond.Volume <= ImpoundmentDrainedVolumeM3)
            {
                DetachPlayerImpoundmentReach(pi);
            }
        }

        // 5. Route remaining reaches in topological order (downstream of ponds & free-draining reaches).
        for (int i = 0; i < reaches.Length; i++)
        {
            int r = reaches[i];
            if (!Reaches[r].DrainsToPond && _reachImpoundmentPondIdx[r] < 0)
            {
                DischargeM3PerSec prevQ = Reaches[r].LastStepMeanQ;
                StepSingleReach(partitionId, r, dt, isDailyTick);
                if ((Reaches[r].LastStepMeanQ.CubicMetersPerSec() - prevQ.CubicMetersPerSec()).Abs() > StageDischargeDeltaThresholdM3s)
                    stageChanged = true;
            }
        }

        // 6. Accumulate reach exit fluxes and publish EVERY exit slot of this partition EXACTLY ONCE.
        for (int i = 0; i < reaches.Length; i++)
        {
            int r = reaches[i];
            if (_reachImpoundmentPondIdx[r] >= 0)
                continue;
            int exitSub = Reaches[r].ExitSubCellLocalIdx;
            if (exitSub < 0) continue;

            int exitSlotIdx = FindExitSlotIndex(partitionId, exitSub);
            if (exitSlotIdx >= 0)
            {
                _exitSlotSurfaceQ[exitSlotIdx] += _reachOutMean[r];
                _exitSlotSedimentQs[exitSlotIdx] += _reachOutMeanQs[r];
            }
        }

        for (int i = 0; i < _exitSlots.Length; i++)
        {
            if (_exitSlots[i].PartitionId != partitionId) continue;

            RecordPartitionExit(
                _exitSlots[i], tickEndTime, dt,
                isDailyTick, canonicalSlotIndex, subDailySlotsPerDay,
                _exitSlotSurfaceQ[i], _exitSlotSubsurfaceVol[i] / dt, _exitSlotSedimentQs[i],
                ref _partitionLedgers[partitionId]);
        }

        // 7. Update partition mass conservation ledger and clock.
        ref WatershedMassLedger ledger = ref _partitionLedgers[partitionId];
        ledger.TotalUpstreamInflow += stepUpstreamInflowVol;
        ledger.TotalPrecip += WatershedHistoryConstants.SubCellAreaM2 * Meter.Meters(accPrecipDepthM) + stepPondPrecipVol;
        ledger.TotalCanopyEvapSublim += WatershedHistoryConstants.SubCellAreaM2 * Meter.Meters(accCanopyEvapDepthM);
        ledger.TotalBareSoilEvap += WatershedHistoryConstants.SubCellAreaM2 * Meter.Meters(accBareEvapDepthM);
        ledger.TotalTranspiration += WatershedHistoryConstants.SubCellAreaM2 * Meter.Meters(accTranspDepthM);
        ledger.TotalPondEvap += stepPondEvapVol;
        ledger.TotalSnowSublim += WatershedHistoryConstants.SubCellAreaM2 * Meter.Meters(accSnowSublimDepthM) + stepPondSnowSublimVol;
        ledger.TotalBedSeepage += stepPondSeepVol;

        _partitionLastUpdated[partitionId] = tickEndTime;
        _partitionInitialized[partitionId] = true;
        if (stageChanged)
            WaterStageRevision++;
    }

    private void RouteSubCellWaterToSink(int localSubIdx, VolumeM3 surfAndDunneVol, VolumeM3 gwVol, WorldSeconds dt)
    {
        int rId = SubToReachId[localSubIdx];
        if (rId >= 0)
        {
            _reachLateralVol[rId] += surfAndDunneVol + gwVol;
            return;
        }

        int pondIdx = SubToPondIndex[localSubIdx];
        if (pondIdx >= 0)
        {
            _pondLocalRunoffVol[pondIdx] += surfAndDunneVol;
            _pondLocalGwVol[pondIdx] += gwVol;
            return;
        }

        if (IsSubsurfaceBorderExit[localSubIdx])
        {
            int exitSlotIdx = FindExitSlotIndex(SubToPartitionId[localSubIdx], localSubIdx);
            if (exitSlotIdx >= 0)
                _exitSlotSurfaceQ[exitSlotIdx] += (surfAndDunneVol + gwVol) / dt;
        }
    }

    private void StepSingleReach(int partitionId, int reachIdx, WorldSeconds dt, bool isDailyTick)
    {
        ChannelReachState reach = Reaches[reachIdx];
        DischargeM3PerSec qIn = _reachInflow[reachIdx];
        DischargeM3PerSec qLat = _reachLateralVol[reachIdx] / dt;

        DischargeM3PerSec qInst = reach.QOutInst;
        VolumeM3 storage = reach.ChannelStorage;

        WatershedHydrologyPhysics.StepMuskingumCungeExact(
            reach.LengthMeters,
            reach.BedSlope,
            dt,
            isDailyTick,
            qIn,
            qLat,
            ref qInst,
            ref storage,
            out DischargeM3PerSec qOutMean,
            out int subStepsUsed,
            out Fraction minWeight);

        reach.QOutInst = qInst;
        reach.ChannelStorage = storage;
        reach.LastStepMeanQ = qOutMean;
        reach.LastSubStepsUsed = subStepsUsed;
        reach.LastStepMinMuskingumWeight = minWeight;

        Fraction qMeanFrac = qOutMean.CubicMetersPerSec();
        SedimentFluxM3PerSec qsMean = SedimentFluxM3PerSec.M3PerSec(
            SedimentFluxCoeff * qMeanFrac * Fraction.Max(Fraction.Zero, qMeanFrac).Sqrt());
        reach.LastStepMeanQs = qsMean;

        _partitionTotalMuskingumSubSteps[partitionId] += subStepsUsed;
        if (minWeight < _partitionMinMuskingumWeight[partitionId])
            _partitionMinMuskingumWeight[partitionId] = minWeight;

        DischargeM3PerSec stepMinQ = DischargeM3PerSec.Min(qOutMean, qInst);
        if (!_partitionHasObservedDischarge[partitionId] || stepMinQ < _partitionMinDischarge[partitionId])
        {
            _partitionMinDischarge[partitionId] = stepMinQ;
            _partitionHasObservedDischarge[partitionId] = true;
        }

        _reachOutMean[reachIdx] = qOutMean;
        _reachOutMeanQs[reachIdx] = qsMean;

        if (reach.DownstreamReachId >= 0 && _reachImpoundmentPondIdx[reachIdx] < 0)
            _reachInflow[reach.DownstreamReachId] += qOutMean;
    }

    private int FindExitSlotIndex(int partitionId, int exitSubLocalIdx)
    {
        for (int i = 0; i < _exitSlots.Length; i++)
        {
            if (_exitSlots[i].PartitionId == partitionId && _exitSlots[i].ExitSubLocalIdx == exitSubLocalIdx)
                return i;
        }
        return -1;
    }

    private void RecordPartitionExit(
        PartitionExitSlot slot,
        WorldTimeSeconds tickEndTime,
        WorldSeconds dt,
        bool isDailyTick,
        long canonicalSlotIndex,
        int subDailySlotsPerDay,
        DischargeM3PerSec surfaceQ,
        DischargeM3PerSec subsurfaceDarcyQ,
        SedimentFluxM3PerSec sedimentQs,
        ref WatershedMassLedger ledger)
    {
        ledger.TotalExitOutflow += (surfaceQ + subsurfaceDarcyQ) * dt;

        var flux = new RingFluxSlot(surfaceQ, subsurfaceDarcyQ, sedimentQs);
        slot.LastStepFlux = flux;
        slot.LastStepEndTime = tickEndTime;
        slot.LastStepDuration = dt;
        slot.LastStepWasDaily = isDailyTick;
        slot.HasLastStepFlux = true;

        if (slot.AsyncRing is not null)
        {
            if (isDailyTick)
                slot.AsyncRing.WriteDay(canonicalSlotIndex, in flux);
            else
                slot.AsyncRing.WriteSubDaily(canonicalSlotIndex, subDailySlotsPerDay, in flux);
        }
    }

    private int[] OrderSubCellsTopologically(int partitionId, List<int> subIndices)
    {
        if (subIndices.Count <= 1)
            return subIndices.ToArray();

        int CompareSubPriority(int a, int b)
        {
            Fraction ea = BedElevMeters[a].Meters();
            Fraction eb = BedElevMeters[b].Meters();
            if (eb > ea) return 1;
            if (eb < ea) return -1;
            return a.CompareTo(b);
        }

        var inDeg = new int[SubCount];
        for (int i = 0; i < subIndices.Count; i++)
        {
            int s = subIndices[i];
            if (IsSubsurfaceBorderExit[s]) continue;
            int ds = D8DownstreamLocalIdx[s];
            if (ds >= 0 && ds < SubCount && ds != s && SubToPartitionId[ds] == partitionId)
                inDeg[ds]++;
        }

        var ready = new List<int>(subIndices.Count);
        for (int i = 0; i < subIndices.Count; i++)
        {
            int s = subIndices[i];
            if (inDeg[s] == 0)
                ready.Add(s);
        }

        var ordered = new List<int>(subIndices.Count);
        var emitted = new bool[SubCount];
        while (ready.Count > 0)
        {
            ready.Sort(CompareSubPriority);
            int cur = ready[0];
            ready.RemoveAt(0);
            ordered.Add(cur);
            emitted[cur] = true;

            if (IsSubsurfaceBorderExit[cur]) continue;
            int ds = D8DownstreamLocalIdx[cur];
            if (ds >= 0 && ds < SubCount && ds != cur && SubToPartitionId[ds] == partitionId)
            {
                inDeg[ds]--;
                if (inDeg[ds] == 0)
                    ready.Add(ds);
            }
        }

        // Deterministic fallback if a synthetic fixture contains a D8 cycle.
        if (ordered.Count < subIndices.Count)
        {
            var remaining = new List<int>();
            for (int i = 0; i < subIndices.Count; i++)
            {
                int s = subIndices[i];
                if (!emitted[s])
                    remaining.Add(s);
            }
            remaining.Sort(CompareSubPriority);
            ordered.AddRange(remaining);
        }

        return ordered.ToArray();
    }

    private int[] OrderReachesTopologically(List<int> reachIndices)
    {
        if (reachIndices.Count <= 1)
            return reachIndices.ToArray();

        reachIndices.Sort();
        var inDeg = new int[Reaches.Length];
        var inSet = new bool[Reaches.Length];
        for (int i = 0; i < reachIndices.Count; i++)
            inSet[reachIndices[i]] = true;

        for (int i = 0; i < reachIndices.Count; i++)
        {
            int ds = Reaches[reachIndices[i]].DownstreamReachId;
            if (ds >= 0 && ds < Reaches.Length && inSet[ds])
                inDeg[ds]++;
        }

        var ordered = new List<int>(reachIndices.Count);
        var ready = new List<int>();
        for (int i = 0; i < reachIndices.Count; i++)
        {
            int r = reachIndices[i];
            if (inDeg[r] == 0)
                ready.Add(r);
        }

        while (ready.Count > 0)
        {
            ready.Sort();
            int cur = ready[0];
            ready.RemoveAt(0);
            ordered.Add(cur);

            int ds = Reaches[cur].DownstreamReachId;
            if (ds >= 0 && ds < Reaches.Length && inSet[ds])
            {
                inDeg[ds]--;
                if (inDeg[ds] == 0)
                    ready.Add(ds);
            }
        }

        if (ordered.Count != reachIndices.Count)
            throw new InvalidOperationException($"Cycle detected in channel reaches of {Name}.");

        return ordered.ToArray();
    }

    private static void AddUniqueExitSlot(
        List<PartitionExitSlot> list,
        int partitionId,
        int exitSubLocalIdx,
        bool isOpenWorldBorder)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].PartitionId == partitionId && list[i].ExitSubLocalIdx == exitSubLocalIdx)
                return;
        }
        list.Add(new PartitionExitSlot(partitionId, exitSubLocalIdx, isOpenWorldBorder));
    }

    private static int CompareLinksCanonically(SubBasinPartitionLink a, SubBasinPartitionLink b)
    {
        int c = a.SourceCell.Coord.CompareTo(b.SourceCell.Coord);
        if (c != 0) return c;
        c = a.SourcePartitionId.CompareTo(b.SourcePartitionId);
        if (c != 0) return c;
        c = a.SourceExitSubLocalIdx.CompareTo(b.SourceExitSubLocalIdx);
        if (c != 0) return c;
        c = a.TargetCell.Coord.CompareTo(b.TargetCell.Coord);
        if (c != 0) return c;
        c = a.TargetPartitionId.CompareTo(b.TargetPartitionId);
        return c != 0 ? c : a.TargetReachId.CompareTo(b.TargetReachId);
    }

    private void EnsurePrecomputed()
    {
        if (!_isPrecomputed)
            PrecomputePartitionsAndTopology();
    }
}
