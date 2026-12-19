using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Per-L3 (54 m) unified simulation cell (2,916 m^2 / 0.2916 ha) ecohydrology and coupled water state
/// owned on Tier-1 L3 containers (design/ecohydrology-design.md).
/// Supports per-cell signed <see cref="LastUpdatedWorldTimeSeconds"/> for disjoint watershed
/// sub-basins, distant-cell compaction (<see cref="CompactForDistantStorage"/>), and bit-exact
/// re-materialization from <c>worldSeed</c>.
/// </summary>
public sealed class EcohydrologySubCellState
{
    public const int GuildCount = (int)PlantGuild.Count;

    public static readonly Meter CellSizeMeters = WorldGrid.L3Meters;
    public static readonly AreaM2 CellAreaM2 = WorldGrid.L3AreaM2;
    public static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);

    // Sandy loam Rawls et al. (1983) soil pore properties forwarded from UnifiedWatershedConstants.
    public static readonly Fraction SoilPorosityFrac = UnifiedWatershedConstants.ThetaEFrac;
    public static readonly Fraction FieldCapacitySatFrac = UnifiedWatershedConstants.SFcFrac;
    public static readonly Fraction WiltingPointSatFrac = UnifiedWatershedConstants.SWpFrac;

    private static readonly Meter TinyRegolithMeters = Meter.Create(1e-6);

    public int SubX { get; set; }
    public int SubZ { get; set; }

    /// <summary>Signed world clock timestamp for this disjoint L3 (54 m) sub-cell watershed partition.</summary>
    public WorldTimeSeconds LastUpdatedWorldTimeSeconds { get; set; } = EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime;

    /// <summary>
    /// Highest world timestamp of any player felling, stick-pickup, or lightning strike stamp applied ahead of
    /// <see cref="LastUpdatedWorldTimeSeconds"/> on this cell, preserved across compaction so
    /// re-materialization replays those immediate edits faithfully.
    /// </summary>
    internal WorldTimeSeconds? ImmediateStampWatermark { get; set; }

    private int _cellFeatureRevision;
    private EcoTree[]? _trees = Array.Empty<EcoTree>();
    private EcoShrubPatch[]? _shrubs = Array.Empty<EcoShrubPatch>();
    private EcoFallenLog[]? _fallenLogs = Array.Empty<EcoFallenLog>();
    private EcoStick[]? _sticks = Array.Empty<EcoStick>();
    private EcoStump[]? _stumps = Array.Empty<EcoStump>();
    private EcoSpinupBaseline? _baseline;
    private FeatureArraySnapshot? _featureArraySnapshot;

    private sealed class FeatureArraySnapshot
    {
        public readonly ReadOnlyMemory<EcoTree> Trees;
        public readonly ReadOnlyMemory<EcoTree> BaselineTrees;
        public readonly ReadOnlyMemory<EcoShrubPatch> Shrubs;
        public readonly ReadOnlyMemory<EcoFallenLog> FallenLogs;
        public readonly ReadOnlyMemory<EcoStick> Sticks;
        public readonly ReadOnlyMemory<EcoStump> Stumps;

        public FeatureArraySnapshot(
            EcoTree[]? trees,
            EcoTree[]? baselineTrees,
            EcoShrubPatch[]? shrubs,
            EcoFallenLog[]? fallenLogs,
            EcoStick[]? sticks,
            EcoStump[]? stumps)
        {
            Trees = trees is null || trees.Length == 0
                ? ReadOnlyMemory<EcoTree>.Empty
                : new ReadOnlyMemory<EcoTree>((EcoTree[])trees.Clone());
            BaselineTrees = baselineTrees is null || baselineTrees.Length == 0
                ? ReadOnlyMemory<EcoTree>.Empty
                : ReferenceEquals(baselineTrees, trees)
                    ? Trees
                    : new ReadOnlyMemory<EcoTree>((EcoTree[])baselineTrees.Clone());
            Shrubs = shrubs is null || shrubs.Length == 0
                ? ReadOnlyMemory<EcoShrubPatch>.Empty
                : new ReadOnlyMemory<EcoShrubPatch>((EcoShrubPatch[])shrubs.Clone());
            FallenLogs = fallenLogs is null || fallenLogs.Length == 0
                ? ReadOnlyMemory<EcoFallenLog>.Empty
                : new ReadOnlyMemory<EcoFallenLog>((EcoFallenLog[])fallenLogs.Clone());
            Sticks = sticks is null || sticks.Length == 0
                ? ReadOnlyMemory<EcoStick>.Empty
                : new ReadOnlyMemory<EcoStick>((EcoStick[])sticks.Clone());
            Stumps = stumps is null || stumps.Length == 0
                ? ReadOnlyMemory<EcoStump>.Empty
                : new ReadOnlyMemory<EcoStump>((EcoStump[])stumps.Clone());
        }
    }

    /// <summary>Invalidates cached immutable organism array snapshots after in-place or array-reference mutations (callers must hold <c>lock (cell)</c>).</summary>
    internal void InvalidateFeatureArraySnapshot()
        => _featureArraySnapshot = null;

    /// <summary>
    /// Monotonic per-cell structural feature revision incremented when visible cell geometry or inventory
    /// changes (tree/shrub recruitment, tree death, windthrow/snag fall, deadwood decay/pruning/shedding,
    /// player felling, stick pickup, tree-hitting lightning strikes, or baseline restore). Does not
    /// increment on routine phenology, moisture, or growth ticks.
    /// </summary>
    public int CellFeatureRevision
    {
        get => _cellFeatureRevision;
        set
        {
            _cellFeatureRevision = value;
            InvalidateFeatureArraySnapshot();
        }
    }

    /// <summary>True when raw organism arrays have been released for a distant cell outside render range.</summary>
    public bool IsCompacted { get; private set; }

    // Canonical StableId-sorted individual organism arrays (null when compacted outside render horizon)
    public EcoTree[]? Trees
    {
        get => _trees;
        set
        {
            _trees = value;
            InvalidateFeatureArraySnapshot();
        }
    }

    public EcoShrubPatch[]? Shrubs
    {
        get => _shrubs;
        set
        {
            _shrubs = value;
            InvalidateFeatureArraySnapshot();
        }
    }

    public EcoFallenLog[]? FallenLogs
    {
        get => _fallenLogs;
        set
        {
            _fallenLogs = value;
            InvalidateFeatureArraySnapshot();
        }
    }

    public EcoStick[]? Sticks
    {
        get => _sticks;
        set
        {
            _sticks = value;
            InvalidateFeatureArraySnapshot();
        }
    }

    public EcoStump[]? Stumps
    {
        get => _stumps;
        set
        {
            _stumps = value;
            InvalidateFeatureArraySnapshot();
        }
    }

    /// <summary>Per-tree Feddes drought stress in [0, 1] aligned with <see cref="Trees"/> when coupled to exact 2 m soil moisture.</summary>
    public Fraction[]? TreeDroughtStress { get; set; }

    // Continuous herbaceous pool (MeadowGrass)
    public BiomassKgPerM2 GrassLiveBiomassKgPerM2 { get; set; } = BiomassKgPerM2.Zero;
    public BiomassKgPerM2 GrassCuredBiomassKgPerM2 { get; set; } = BiomassKgPerM2.Zero;
    public Fraction GrassCuringFrac { get; set; } = Fraction.Zero;

    // Exact aggregated per-guild readouts (single source of truth recomputed from owned individuals + grass)
    public LeafAreaIndex[] GuildLai { get; } = new LeafAreaIndex[GuildCount];
    public LeafAreaIndex[] GuildPeakLai { get; } = new LeafAreaIndex[GuildCount];
    public Meter[] GuildMeanHeightMeters { get; } = new Meter[GuildCount];
    public StemsPerHectare[] GuildStemsPerHa { get; } = new StemsPerHectare[GuildCount];
    public Fraction[] GuildPhenology { get; } = new Fraction[GuildCount];

    // Precomputed aerodynamic conductance roughness factors & sunlit active LAI caches
    public Fraction[] GuildWindConductanceFactor { get; } = new Fraction[GuildCount];
    public LeafAreaIndex[] GuildLaiActive { get; } = new LeafAreaIndex[GuildCount];

    // Coupled canopy water, snowpack, subsurface soil water, and thermal/drying clocks
    public Meter CanopyLiquidWaterMeters { get; set; } = Meter.Zero;
    public Meter CanopySnowSweMeters { get; set; } = Meter.Zero;
    public Meter GroundSweMeters { get; set; } = Meter.Zero;
    public Meter SubsurfaceWaterMeters { get; set; } = Meter.Zero;
    public Meter RegolithDepthMeters { get; set; } = Meter.Zero;
    public DegreeDaysC GrowingDegreeDaysC { get; set; } = DegreeDaysC.Zero;
    public WorldSeconds TimeSinceRainSeconds { get; set; } = WorldSeconds.Zero;

    // Derived hydrological & geotechnical readouts
    public LeafAreaIndex TotalLiveLai { get; set; } = LeafAreaIndex.Zero;
    public LeafAreaIndex WoodyLiveLai { get; set; } = LeafAreaIndex.Zero;
    public LeafAreaIndex TotalWoodyWinterLai { get; set; } = LeafAreaIndex.Zero;
    public Fraction CanopyTransmittanceFrac { get; set; } = Fraction.One;
    public Fraction WoodyTransmittanceFrac { get; set; } = Fraction.One;
    public Fraction SumKLai { get; set; } = Fraction.Zero;
    public PressureKpa RootCohesionKpa { get; set; } = PressureKpa.Zero;
    public AngleRad EffectiveBankAngleRadians { get; set; } = AngleRad.Degrees(Fraction.Of(32.0));
    public Meter EffectiveRootDepthMeters { get; set; } = Meter.Zero;
    public Fraction CanopyWetWindConductanceFactor { get; set; } = Fraction.Zero;
    public Meter SnowCapBaseImaxMeters { get; set; } = Meter.Zero;
    public Fraction SnowCpFactor { get; set; } = Fraction.Zero;
    public Fraction SubCanopyWindAttenuationFrac { get; set; } = Fraction.One;

    /// <summary>Cached 3×3 micro-tile core-averaged site physical condition from 300-year forest spin-up.</summary>
    public EcoSiteCondition CoreSiteCondition { get; set; }

    /// <summary>Immutable baseline snapshot at water-year start for backward day-jump replay.</summary>
    public EcoSpinupBaseline? Baseline
    {
        get => _baseline;
        set
        {
            _baseline = value;
            InvalidateFeatureArraySnapshot();
        }
    }

    /// <summary>Compacted summary retained when <see cref="IsCompacted"/> is true.</summary>
    public EcoCompactedCellSummary? CompactedSummary { get; private set; }

    /// <summary>Per-cell set of live lightning strike hashes already applied to this materialized instance.</summary>
    internal HashSet<ulong>? AppliedLightningStrikeHashes { get; set; }

    public Fraction SoilSaturationFrac =>
        RegolithDepthMeters > TinyRegolithMeters
            ? (SubsurfaceWaterMeters / (RegolithDepthMeters * SoilPorosityFrac)).Limit01()
            : Fraction.Zero;

    /// <summary>Computes perched water-table depth below ground surface from regolith depth and soil saturation.</summary>
    internal static Meter ComputeWaterTableDepthMeters(Meter regolithDepthMeters, Fraction soilSaturationFrac)
    {
        Fraction satAboveFc = ((soilSaturationFrac - FieldCapacitySatFrac) / (Fraction.One - FieldCapacitySatFrac)).Limit01();
        return regolithDepthMeters * (Fraction.One - satAboveFc);
    }

    public Meter WaterTableDepthMeters => ComputeWaterTableDepthMeters(RegolithDepthMeters, SoilSaturationFrac);

    public LeafAreaIndex ConiferLai =>
        GuildLai[(int)PlantGuild.SubalpineConifer] + GuildLai[(int)PlantGuild.MontanePine];

    public LeafAreaIndex AspenLai => GuildLai[(int)PlantGuild.QuakingAspen];

    public LeafAreaIndex GrassLai => GuildLai[(int)PlantGuild.MeadowGrass];

    /// <summary>Representative deciduous canopy phenology fraction (QuakingAspen, or RiparianShrub if no aspen).</summary>
    public Fraction PhenologyFrac =>
        GuildPeakLai[(int)PlantGuild.QuakingAspen] > LeafAreaIndex.Zero
            ? GuildPhenology[(int)PlantGuild.QuakingAspen]
            : GuildPhenology[(int)PlantGuild.RiparianShrub];

    public LeafAreaIndex ActiveTranspirationLai =>
        GuildLaiActive[0] + GuildLaiActive[1] + GuildLaiActive[2]
        + GuildLaiActive[3] + GuildLaiActive[4] + GuildLaiActive[5];

    public Meter TotalWaterStorageMeters =>
        CanopyLiquidWaterMeters + CanopySnowSweMeters + GroundSweMeters + SubsurfaceWaterMeters;

    public EcoCompactedCellSummary ToCompactedSummary()
    {
        return new EcoCompactedCellSummary(
            guildLai: EcoGuildSlots<LeafAreaIndex>.FromArray(GuildLai),
            guildMeanHeightMeters: EcoGuildSlots<Meter>.FromArray(GuildMeanHeightMeters),
            guildPhenology: EcoGuildSlots<Fraction>.FromArray(GuildPhenology),
            canopyLiquidWaterMeters: CanopyLiquidWaterMeters,
            canopySnowSweMeters: CanopySnowSweMeters,
            grassLiveBiomassKgPerM2: GrassLiveBiomassKgPerM2,
            grassCuredBiomassKgPerM2: GrassCuredBiomassKgPerM2,
            grassCuringFrac: GrassCuringFrac,
            rootCohesionKpa: RootCohesionKpa,
            effectiveRootDepthMeters: EffectiveRootDepthMeters,
            growingDegreeDaysC: GrowingDegreeDaysC,
            timeSinceRainSeconds: TimeSinceRainSeconds,
            cellFeatureRevision: CellFeatureRevision,
            lastUpdatedWorldTimeSeconds: LastUpdatedWorldTimeSeconds);
    }

    /// <summary>
    /// Compacts a distant cell outside the active render horizon by freezing its
    /// <see cref="EcoCompactedCellSummary"/> and releasing raw organism arrays and spin-up baseline.
    /// Callers must hold <c>lock (cell)</c>.
    /// </summary>
    public void CompactForDistantStorage()
    {
        CompactedSummary = ToCompactedSummary();
        _trees = null;
        _shrubs = null;
        _fallenLogs = null;
        _sticks = null;
        _stumps = null;
        TreeDroughtStress = null;
        Baseline = null;
        AppliedLightningStrikeHashes = null;
        IsCompacted = true;
        InvalidateFeatureArraySnapshot();
    }

    internal void MarkMaterialized(
        EcoTree[] trees,
        EcoShrubPatch[] shrubs,
        EcoFallenLog[] fallenLogs,
        EcoStick[] sticks,
        EcoStump[] stumps,
        EcoSpinupBaseline baseline)
    {
        _trees = trees;
        _shrubs = shrubs;
        _fallenLogs = fallenLogs;
        _sticks = sticks;
        _stumps = stumps;
        TreeDroughtStress = null;
        Baseline = baseline;
        AppliedLightningStrikeHashes = null;
        CompactedSummary = null;
        IsCompacted = false;
        InvalidateFeatureArraySnapshot();
    }

    /// <summary>
    /// Builds a read-only feature and ecohydrology coupling view using cached immutable organism arrays
    /// and live scalar state. Callers must hold <c>lock (cell)</c> whenever concurrent mutation is possible.
    /// </summary>
    public EcoCellFeaturesView CreateFeaturesView()
    {
        FeatureArraySnapshot? snap = _featureArraySnapshot;
        if (snap is null)
        {
            EcoTree[]? baselineTrees = _baseline?.Trees ?? (IsCompacted ? null : _trees);
            snap = new FeatureArraySnapshot(_trees, baselineTrees, _shrubs, _fallenLogs, _sticks, _stumps);
            _featureArraySnapshot = snap;
        }

        return new EcoCellFeaturesView(
            subX: SubX,
            subZ: SubZ,
            cellFeatureRevision: CellFeatureRevision,
            lastUpdatedWorldTimeSeconds: LastUpdatedWorldTimeSeconds,
            isMaterialized: !IsCompacted,
            trees: snap.Trees,
            shrubs: snap.Shrubs,
            fallenLogs: snap.FallenLogs,
            sticks: snap.Sticks,
            stumps: snap.Stumps,
            guildLai: EcoGuildSlots<LeafAreaIndex>.FromArray(GuildLai),
            guildPhenology: EcoGuildSlots<Fraction>.FromArray(GuildPhenology),
            coniferLai: ConiferLai,
            aspenLai: AspenLai,
            grassLai: GrassLai,
            totalLiveLai: TotalLiveLai,
            woodyLiveLai: WoodyLiveLai,
            activeTranspirationLai: ActiveTranspirationLai,
            phenologyFrac: PhenologyFrac,
            grassCuringFrac: GrassCuringFrac,
            canopyTransmittanceFrac: CanopyTransmittanceFrac,
            woodyTransmittanceFrac: WoodyTransmittanceFrac,
            canopyInterceptionFrac: (Fraction.One - CanopyTransmittanceFrac).Limit01(),
            subCanopyWindAttenuationFrac: SubCanopyWindAttenuationFrac,
            grassLiveBiomassKgPerM2: GrassLiveBiomassKgPerM2,
            grassCuredBiomassKgPerM2: GrassCuredBiomassKgPerM2,
            rootCohesionKpa: RootCohesionKpa,
            effectiveBankAngleRadians: EffectiveBankAngleRadians,
            effectiveRootDepthMeters: EffectiveRootDepthMeters,
            timeSinceRainSeconds: TimeSinceRainSeconds,
            baselineTrees: snap.BaselineTrees);
    }

    /// <summary>Creates an exact deep clone of this cell state (for verification snapshots).</summary>
    public EcohydrologySubCellState DeepClone()
    {
        var dst = new EcohydrologySubCellState
        {
            SubX = SubX,
            SubZ = SubZ,
            LastUpdatedWorldTimeSeconds = LastUpdatedWorldTimeSeconds,
            ImmediateStampWatermark = ImmediateStampWatermark,
            CellFeatureRevision = CellFeatureRevision,
            IsCompacted = IsCompacted,
            CompactedSummary = CompactedSummary,
            _trees = _trees is null ? null : (EcoTree[])_trees.Clone(),
            _shrubs = _shrubs is null ? null : (EcoShrubPatch[])_shrubs.Clone(),
            _fallenLogs = _fallenLogs is null ? null : (EcoFallenLog[])_fallenLogs.Clone(),
            _sticks = _sticks is null ? null : (EcoStick[])_sticks.Clone(),
            _stumps = _stumps is null ? null : (EcoStump[])_stumps.Clone(),
            TreeDroughtStress = TreeDroughtStress is null ? null : (Fraction[])TreeDroughtStress.Clone(),
            GrassLiveBiomassKgPerM2 = GrassLiveBiomassKgPerM2,
            GrassCuredBiomassKgPerM2 = GrassCuredBiomassKgPerM2,
            GrassCuringFrac = GrassCuringFrac,
            CanopyLiquidWaterMeters = CanopyLiquidWaterMeters,
            CanopySnowSweMeters = CanopySnowSweMeters,
            GroundSweMeters = GroundSweMeters,
            SubsurfaceWaterMeters = SubsurfaceWaterMeters,
            RegolithDepthMeters = RegolithDepthMeters,
            GrowingDegreeDaysC = GrowingDegreeDaysC,
            TimeSinceRainSeconds = TimeSinceRainSeconds,
            TotalLiveLai = TotalLiveLai,
            WoodyLiveLai = WoodyLiveLai,
            TotalWoodyWinterLai = TotalWoodyWinterLai,
            CanopyTransmittanceFrac = CanopyTransmittanceFrac,
            WoodyTransmittanceFrac = WoodyTransmittanceFrac,
            SumKLai = SumKLai,
            RootCohesionKpa = RootCohesionKpa,
            EffectiveBankAngleRadians = EffectiveBankAngleRadians,
            EffectiveRootDepthMeters = EffectiveRootDepthMeters,
            CanopyWetWindConductanceFactor = CanopyWetWindConductanceFactor,
            SnowCapBaseImaxMeters = SnowCapBaseImaxMeters,
            SnowCpFactor = SnowCpFactor,
            SubCanopyWindAttenuationFrac = SubCanopyWindAttenuationFrac,
            CoreSiteCondition = CoreSiteCondition,
            Baseline = Baseline,
            AppliedLightningStrikeHashes = AppliedLightningStrikeHashes is null
                ? null
                : new HashSet<ulong>(AppliedLightningStrikeHashes),
        };
        Array.Copy(GuildLai, dst.GuildLai, GuildCount);
        Array.Copy(GuildPeakLai, dst.GuildPeakLai, GuildCount);
        Array.Copy(GuildMeanHeightMeters, dst.GuildMeanHeightMeters, GuildCount);
        Array.Copy(GuildStemsPerHa, dst.GuildStemsPerHa, GuildCount);
        Array.Copy(GuildPhenology, dst.GuildPhenology, GuildCount);
        Array.Copy(GuildWindConductanceFactor, dst.GuildWindConductanceFactor, GuildCount);
        Array.Copy(GuildLaiActive, dst.GuildLaiActive, GuildCount);
        return dst;
    }

    /// <summary>
    /// Bit-exact IEEE-754 equality across all organisms, site conditions, and physical scalar/guild states,
    /// explicitly excluding monotonic render-invalidation <see cref="CellFeatureRevision"/>.
    /// </summary>
    public bool BitExactEquals(EcohydrologySubCellState other)
    {
        if (other is null) return false;
        if (SubX != other.SubX || SubZ != other.SubZ || IsCompacted != other.IsCompacted)
            return false;
        if (LastUpdatedWorldTimeSeconds.Seconds() != other.LastUpdatedWorldTimeSeconds.Seconds())
            return false;

        if (!ArraysEqual(Trees, other.Trees)
            || !ArraysEqual(Shrubs, other.Shrubs)
            || !ArraysEqual(FallenLogs, other.FallenLogs)
            || !ArraysEqual(Sticks, other.Sticks)
            || !ArraysEqual(Stumps, other.Stumps)
            || !ArraysEqual(TreeDroughtStress, other.TreeDroughtStress))
            return false;

        if (GrassLiveBiomassKgPerM2.KgPerM2() != other.GrassLiveBiomassKgPerM2.KgPerM2()
            || GrassCuredBiomassKgPerM2.KgPerM2() != other.GrassCuredBiomassKgPerM2.KgPerM2()
            || GrassCuringFrac != other.GrassCuringFrac
            || CanopyLiquidWaterMeters.Meters() != other.CanopyLiquidWaterMeters.Meters()
            || CanopySnowSweMeters.Meters() != other.CanopySnowSweMeters.Meters()
            || GroundSweMeters.Meters() != other.GroundSweMeters.Meters()
            || SubsurfaceWaterMeters.Meters() != other.SubsurfaceWaterMeters.Meters()
            || RegolithDepthMeters.Meters() != other.RegolithDepthMeters.Meters()
            || GrowingDegreeDaysC.DegreeDays() != other.GrowingDegreeDaysC.DegreeDays()
            || TimeSinceRainSeconds.Seconds() != other.TimeSinceRainSeconds.Seconds()
            || TotalLiveLai.Index() != other.TotalLiveLai.Index()
            || WoodyLiveLai.Index() != other.WoodyLiveLai.Index()
            || TotalWoodyWinterLai.Index() != other.TotalWoodyWinterLai.Index()
            || CanopyTransmittanceFrac != other.CanopyTransmittanceFrac
            || WoodyTransmittanceFrac != other.WoodyTransmittanceFrac
            || SumKLai != other.SumKLai
            || RootCohesionKpa.Kpa() != other.RootCohesionKpa.Kpa()
            || EffectiveBankAngleRadians.Radians() != other.EffectiveBankAngleRadians.Radians()
            || EffectiveRootDepthMeters.Meters() != other.EffectiveRootDepthMeters.Meters()
            || CanopyWetWindConductanceFactor != other.CanopyWetWindConductanceFactor
            || SnowCapBaseImaxMeters.Meters() != other.SnowCapBaseImaxMeters.Meters()
            || SnowCpFactor != other.SnowCpFactor
            || SubCanopyWindAttenuationFrac != other.SubCanopyWindAttenuationFrac)
            return false;

        if (!CoreSiteCondition.Equals(other.CoreSiteCondition))
            return false;

        if (CompactedSummary.HasValue != other.CompactedSummary.HasValue)
            return false;
        if (CompactedSummary.HasValue && !CompactedSummary.Value.EqualsPhysical(other.CompactedSummary!.Value))
            return false;

        if (!HashSetsEqual(AppliedLightningStrikeHashes, other.AppliedLightningStrikeHashes))
            return false;

        for (int g = 0; g < GuildCount; g++)
        {
            if (GuildLai[g].Index() != other.GuildLai[g].Index()
                || GuildPeakLai[g].Index() != other.GuildPeakLai[g].Index()
                || GuildMeanHeightMeters[g].Meters() != other.GuildMeanHeightMeters[g].Meters()
                || GuildStemsPerHa[g].PerHectare() != other.GuildStemsPerHa[g].PerHectare()
                || GuildPhenology[g] != other.GuildPhenology[g]
                || GuildWindConductanceFactor[g] != other.GuildWindConductanceFactor[g]
                || GuildLaiActive[g].Index() != other.GuildLaiActive[g].Index())
                return false;
        }
        return true;
    }

    private static bool HashSetsEqual(HashSet<ulong>? a, HashSet<ulong>? b)
    {
        int countA = a?.Count ?? 0;
        int countB = b?.Count ?? 0;
        if (countA != countB) return false;
        if (countA == 0) return true;
        return a!.SetEquals(b!);
    }

    private static bool ArraysEqual<T>(T[]? a, T[]? b) where T : struct, IEquatable<T>
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (!a[i].Equals(b[i]))
                return false;
        }
        return true;
    }
}
