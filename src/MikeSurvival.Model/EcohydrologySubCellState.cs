using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Per-L3 (54 m) Unified Simulation Cell (2,916 m^2 / 0.2916 ha) ecohydrology and coupled water state
/// owned on Tier-1 L3 containers (design/ecohydrology-design.md §2).
/// Supports per-cell signed <see cref="LastUpdatedWorldTime"/> for disjoint watershed
/// sub-basins, distant-cell compaction (<see cref="CompactForDistantStorage"/>), and bit-exact
/// re-materialization from <c>worldSeed</c>.
/// </summary>
public sealed class EcohydrologySubCellState
{
    public const int GuildCount = (int)PlantGuild.Count;

    public static readonly Meter CellSizeMeters = WorldGrid.L3Meters;
    public static readonly AreaM2 CellAreaM2 = WorldGrid.L3AreaM2;
    public static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);

    // Sandy loam Rawls et al. (1983) soil pore properties (watershed-carving-design.md §2)
    public static readonly Fraction ThetaE = Fraction.Of(0.412);
    public static readonly Fraction ThetaFc = Fraction.Of(0.207);
    public static readonly Fraction ThetaWp = Fraction.Of(0.095);
    public static readonly Fraction SFc = ThetaFc / ThetaE; // ~0.502427
    public static readonly Fraction SWp = ThetaWp / ThetaE; // ~0.230583

    private static readonly Meter TinyRegolithMeters = Meter.Create(1e-6);

    public int SubX { get; set; }
    public int SubZ { get; set; }

    /// <summary>Signed world clock timestamp for this disjoint L3 (54 m) sub-cell watershed partition.</summary>
    public WorldTimeSeconds LastUpdatedWorldTime { get; set; } = WorldTimeSeconds.FromDays(-212.0);

    /// <summary>Monotonic per-cell feature revision incremented on tree birth/death/fall, phenology change, or player felling.</summary>
    public int CellFeatureRevision { get; set; }

    /// <summary>True when raw organism arrays have been released for a distant cell outside render range.</summary>
    public bool IsCompacted { get; private set; }

    // Canonical StableId-sorted individual organism arrays (null when compacted outside render horizon)
    public EcoTree[]? Trees { get; set; } = Array.Empty<EcoTree>();
    public EcoShrubPatch[]? Shrubs { get; set; } = Array.Empty<EcoShrubPatch>();
    public EcoFallenLog[]? FallenLogs { get; set; } = Array.Empty<EcoFallenLog>();
    public EcoStick[]? Sticks { get; set; } = Array.Empty<EcoStick>();
    public EcoStump[]? Stumps { get; set; } = Array.Empty<EcoStump>();

    /// <summary>Per-tree Feddes drought stress in [0, 1] aligned with <see cref="Trees"/> when coupled to exact 2 m soil moisture.</summary>
    public Fraction[]? TreeDroughtStress { get; set; }

    // Continuous herbaceous pool (MeadowGrass)
    public BiomassKgPerM2 GrassLiveBiomass { get; set; } = BiomassKgPerM2.Zero;
    public BiomassKgPerM2 GrassCuredBiomass { get; set; } = BiomassKgPerM2.Zero;
    public Fraction GrassCuringFrac { get; set; } = Fraction.Zero;

    // Exact aggregated per-guild readouts (single source of truth recomputed from owned individuals + grass)
    public LeafAreaIndex[] GuildLai { get; } = new LeafAreaIndex[GuildCount];
    public LeafAreaIndex[] GuildPeakLai { get; } = new LeafAreaIndex[GuildCount];
    public LeafAreaIndex[] GuildWinterLai { get; } = new LeafAreaIndex[GuildCount];
    public Meter[] GuildMeanHeight { get; } = new Meter[GuildCount];
    public StemsPerHectare[] GuildStemsPerHa { get; } = new StemsPerHectare[GuildCount];
    public Fraction[] GuildPhenology { get; } = new Fraction[GuildCount];
    public Fraction[] GuildDroughtStress { get; } = new Fraction[GuildCount];
    public BiomassKgPerM2[] GuildWoodyBiomass { get; } = new BiomassKgPerM2[GuildCount];

    // Precomputed aerodynamic conductance roughness factors & sunlit LAI_active caches
    public Fraction[] GuildGaCoeff { get; } = new Fraction[GuildCount];
    public LeafAreaIndex[] GuildLaiActive { get; } = new LeafAreaIndex[GuildCount];

    // Coupled canopy water, snowpack, subsurface soil water, and thermal/crusting clocks
    public Meter CanopyLiquidWaterMeters { get; set; } = Meter.Zero;
    public Meter CanopySnowSweMeters { get; set; } = Meter.Zero;
    public Meter GroundSweMeters { get; set; } = Meter.Zero;
    public Meter SubsurfaceWaterMeters { get; set; } = Meter.Zero;
    public Meter RegolithDepthMeters { get; set; } = Meter.Zero;
    public DegreeDaysC GrowingDegreeDays { get; set; } = DegreeDaysC.Zero;
    public DegreeDaysC ChillDays { get; set; } = DegreeDaysC.Zero;
    public WorldSeconds DaysSinceRain { get; set; } = WorldSeconds.Zero;

    // Derived hydrological & geotechnical readouts
    public LeafAreaIndex TotalLiveLai { get; set; } = LeafAreaIndex.Zero;
    public LeafAreaIndex WoodyLiveLai { get; set; } = LeafAreaIndex.Zero;
    public LeafAreaIndex TotalWoodyWinterLai { get; set; } = LeafAreaIndex.Zero;
    public Fraction CanopyTransmittance { get; set; } = Fraction.One;
    public Fraction WoodyTransmittance { get; set; } = Fraction.One;
    public Fraction SumKLai { get; set; } = Fraction.Zero;
    public PressureKpa RootCohesionKpa { get; set; } = PressureKpa.Zero;
    public AngleRad EffectiveBankAngleRad { get; set; } = AngleRad.Degrees(Fraction.Of(32.0));
    public Meter EffectiveRootDepthMeters { get; set; } = Meter.Zero;
    public Fraction CanopyWetGaCoeff { get; set; } = Fraction.Zero;
    public Meter SnowCapBaseImaxMeters { get; set; } = Meter.Zero;
    public Fraction SnowCpFactor { get; set; } = Fraction.Zero;
    public Fraction SubCanopyWindAttenFrac { get; set; } = Fraction.One;
    public int LastGaCoeffRevision { get; set; } = -1;

    /// <summary>Cached 4×4 micro-tile core-averaged site physical condition from Regime 1b spin-up.</summary>
    public EcoSiteCondition CoreSiteCondition { get; set; }

    /// <summary>Immutable baseline snapshot at <c>t_water_year_start</c> for backward day-jump replay.</summary>
    public EcoSpinupBaseline? Baseline { get; set; }

    /// <summary>Compacted summary retained when <see cref="IsCompacted"/> is true.</summary>
    public EcoCompactedCellSummary? CompactedSummary { get; private set; }
    /// <summary>Per-cell set of live lightning strike hashes already applied to this materialized instance (prevents duplicate replay in SyncMidnightFromWatershed).</summary>
    internal HashSet<ulong>? AppliedLightningStrikeHashes { get; set; }

    public Fraction SoilSaturationFrac =>
        RegolithDepthMeters > TinyRegolithMeters
            ? (SubsurfaceWaterMeters / (RegolithDepthMeters * ThetaE)).Limit01()
            : Fraction.Zero;

    public Meter WaterTableDepthMeters
    {
        get
        {
            Fraction s = SoilSaturationFrac;
            Fraction satAboveFc = ((s - SFc) / (Fraction.One - SFc)).Limit01();
            return RegolithDepthMeters * (Fraction.One - satAboveFc);
        }
    }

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
            guildMeanHeight: EcoGuildSlots<Meter>.FromArray(GuildMeanHeight),
            guildPhenology: EcoGuildSlots<Fraction>.FromArray(GuildPhenology),
            canopyLiquidWaterMeters: CanopyLiquidWaterMeters,
            canopySnowSweMeters: CanopySnowSweMeters,
            grassLiveBiomass: GrassLiveBiomass,
            grassCuredBiomass: GrassCuredBiomass,
            grassCuringFrac: GrassCuringFrac,
            rootCohesionKpa: RootCohesionKpa,
            effectiveRootDepthMeters: EffectiveRootDepthMeters,
            growingDegreeDays: GrowingDegreeDays,
            chillDays: ChillDays,
            daysSinceRain: DaysSinceRain,
            coniferStemsPerHa: GuildStemsPerHa[(int)PlantGuild.SubalpineConifer] + GuildStemsPerHa[(int)PlantGuild.MontanePine],
            aspenStemsPerHa: GuildStemsPerHa[(int)PlantGuild.QuakingAspen],
            cellFeatureRevision: CellFeatureRevision,
            lastUpdatedWorldTime: LastUpdatedWorldTime);
    }

    /// <summary>
    /// Compacts a distant cell outside the active render horizon by freezing its
    /// <see cref="EcoCompactedCellSummary"/> and releasing raw organism arrays and spin-up baseline.
    /// </summary>
    public void CompactForDistantStorage()
    {
        CompactedSummary = ToCompactedSummary();
        Trees = null;
        Shrubs = null;
        FallenLogs = null;
        Sticks = null;
        Stumps = null;
        TreeDroughtStress = null;
        Baseline = null;
        AppliedLightningStrikeHashes = null;
        IsCompacted = true;
    }

    internal void MarkMaterialized(
        EcoTree[] trees,
        EcoShrubPatch[] shrubs,
        EcoFallenLog[] fallenLogs,
        EcoStump[] stumps,
        EcoSpinupBaseline baseline,
        EcoStick[]? sticks = null)
    {
        Trees = trees;
        Shrubs = shrubs;
        FallenLogs = fallenLogs;
        Sticks = sticks ?? Array.Empty<EcoStick>();
        Stumps = stumps;
        TreeDroughtStress = null;
        Baseline = baseline;
        AppliedLightningStrikeHashes = null;
        CompactedSummary = null;
        IsCompacted = false;
    }

    /// <summary>Builds a read-only feature and ecohydrology coupling view for shell and hydrology consumers.</summary>
    public EcoCellFeaturesView CreateFeaturesView()
    {
        return new EcoCellFeaturesView(
            subX: SubX,
            subZ: SubZ,
            cellFeatureRevision: CellFeatureRevision,
            lastUpdatedWorldTime: LastUpdatedWorldTime,
            isMaterialized: !IsCompacted,
            trees: Trees is null ? ReadOnlyMemory<EcoTree>.Empty : new ReadOnlyMemory<EcoTree>(Trees),
            shrubs: Shrubs is null ? ReadOnlyMemory<EcoShrubPatch>.Empty : new ReadOnlyMemory<EcoShrubPatch>(Shrubs),
            fallenLogs: FallenLogs is null ? ReadOnlyMemory<EcoFallenLog>.Empty : new ReadOnlyMemory<EcoFallenLog>(FallenLogs),
            stumps: Stumps is null ? ReadOnlyMemory<EcoStump>.Empty : new ReadOnlyMemory<EcoStump>(Stumps),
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
            canopyTransmittance: CanopyTransmittance,
            woodyTransmittance: WoodyTransmittance,
            canopyInterceptionFrac: (Fraction.One - CanopyTransmittance).Limit01(),
            subCanopyWindAttenFrac: SubCanopyWindAttenFrac,
            grassLiveBiomass: GrassLiveBiomass,
            grassCuredBiomass: GrassCuredBiomass,
            rootCohesionKpa: RootCohesionKpa,
            effectiveBankAngleRad: EffectiveBankAngleRad,
            effectiveRootDepthMeters: EffectiveRootDepthMeters,
            daysSinceRain: DaysSinceRain,
            sticks: Sticks is null ? ReadOnlyMemory<EcoStick>.Empty : new ReadOnlyMemory<EcoStick>(Sticks));
    }

    /// <summary>Creates an exact deep clone of this cell state (for verification snapshots).</summary>
    public EcohydrologySubCellState DeepClone()
    {
        var dst = new EcohydrologySubCellState
        {
            SubX = SubX,
            SubZ = SubZ,
            LastUpdatedWorldTime = LastUpdatedWorldTime,
            CellFeatureRevision = CellFeatureRevision,
            IsCompacted = IsCompacted,
            CompactedSummary = CompactedSummary,
            Trees = Trees is null ? null : (EcoTree[])Trees.Clone(),
            Shrubs = Shrubs is null ? null : (EcoShrubPatch[])Shrubs.Clone(),
            FallenLogs = FallenLogs is null ? null : (EcoFallenLog[])FallenLogs.Clone(),
            Sticks = Sticks is null ? null : (EcoStick[])Sticks.Clone(),
            Stumps = Stumps is null ? null : (EcoStump[])Stumps.Clone(),
            TreeDroughtStress = TreeDroughtStress is null ? null : (Fraction[])TreeDroughtStress.Clone(),
            GrassLiveBiomass = GrassLiveBiomass,
            GrassCuredBiomass = GrassCuredBiomass,
            GrassCuringFrac = GrassCuringFrac,
            CanopyLiquidWaterMeters = CanopyLiquidWaterMeters,
            CanopySnowSweMeters = CanopySnowSweMeters,
            GroundSweMeters = GroundSweMeters,
            SubsurfaceWaterMeters = SubsurfaceWaterMeters,
            RegolithDepthMeters = RegolithDepthMeters,
            GrowingDegreeDays = GrowingDegreeDays,
            ChillDays = ChillDays,
            DaysSinceRain = DaysSinceRain,
            TotalLiveLai = TotalLiveLai,
            WoodyLiveLai = WoodyLiveLai,
            TotalWoodyWinterLai = TotalWoodyWinterLai,
            CanopyTransmittance = CanopyTransmittance,
            WoodyTransmittance = WoodyTransmittance,
            SumKLai = SumKLai,
            RootCohesionKpa = RootCohesionKpa,
            EffectiveBankAngleRad = EffectiveBankAngleRad,
            EffectiveRootDepthMeters = EffectiveRootDepthMeters,
            CanopyWetGaCoeff = CanopyWetGaCoeff,
            SnowCapBaseImaxMeters = SnowCapBaseImaxMeters,
            SnowCpFactor = SnowCpFactor,
            SubCanopyWindAttenFrac = SubCanopyWindAttenFrac,
            LastGaCoeffRevision = LastGaCoeffRevision,
            CoreSiteCondition = CoreSiteCondition,
            Baseline = Baseline,
            AppliedLightningStrikeHashes = AppliedLightningStrikeHashes is null
                ? null
                : new HashSet<ulong>(AppliedLightningStrikeHashes),
        };
        Array.Copy(GuildLai, dst.GuildLai, GuildCount);
        Array.Copy(GuildPeakLai, dst.GuildPeakLai, GuildCount);
        Array.Copy(GuildWinterLai, dst.GuildWinterLai, GuildCount);
        Array.Copy(GuildMeanHeight, dst.GuildMeanHeight, GuildCount);
        Array.Copy(GuildStemsPerHa, dst.GuildStemsPerHa, GuildCount);
        Array.Copy(GuildPhenology, dst.GuildPhenology, GuildCount);
        Array.Copy(GuildDroughtStress, dst.GuildDroughtStress, GuildCount);
        Array.Copy(GuildWoodyBiomass, dst.GuildWoodyBiomass, GuildCount);
        Array.Copy(GuildGaCoeff, dst.GuildGaCoeff, GuildCount);
        Array.Copy(GuildLaiActive, dst.GuildLaiActive, GuildCount);
        return dst;
    }

    /// <summary>Bit-exact IEEE-754 equality across all organisms and scalar states.</summary>
    public bool BitExactEquals(EcohydrologySubCellState other)
    {
        if (other is null) return false;
        if (SubX != other.SubX || SubZ != other.SubZ || IsCompacted != other.IsCompacted)
            return false;
        if (LastUpdatedWorldTime.Seconds() != other.LastUpdatedWorldTime.Seconds())
            return false;

        if (!ArraysEqual(Trees, other.Trees)
            || !ArraysEqual(Shrubs, other.Shrubs)
            || !ArraysEqual(FallenLogs, other.FallenLogs)
            || !ArraysEqual(Sticks, other.Sticks)
            || !ArraysEqual(Stumps, other.Stumps)
            || !ArraysEqual(TreeDroughtStress, other.TreeDroughtStress))
            return false;

        if (GrassLiveBiomass.KgPerM2() != other.GrassLiveBiomass.KgPerM2()
            || GrassCuredBiomass.KgPerM2() != other.GrassCuredBiomass.KgPerM2()
            || GrassCuringFrac != other.GrassCuringFrac
            || CanopyLiquidWaterMeters.Meters() != other.CanopyLiquidWaterMeters.Meters()
            || CanopySnowSweMeters.Meters() != other.CanopySnowSweMeters.Meters()
            || GroundSweMeters.Meters() != other.GroundSweMeters.Meters()
            || SubsurfaceWaterMeters.Meters() != other.SubsurfaceWaterMeters.Meters()
            || RegolithDepthMeters.Meters() != other.RegolithDepthMeters.Meters()
            || GrowingDegreeDays.DegreeDays() != other.GrowingDegreeDays.DegreeDays()
            || ChillDays.DegreeDays() != other.ChillDays.DegreeDays()
            || DaysSinceRain.Seconds() != other.DaysSinceRain.Seconds()
            || TotalLiveLai.Index() != other.TotalLiveLai.Index()
            || WoodyLiveLai.Index() != other.WoodyLiveLai.Index()
            || CanopyTransmittance != other.CanopyTransmittance
            || WoodyTransmittance != other.WoodyTransmittance
            || RootCohesionKpa.Kpa() != other.RootCohesionKpa.Kpa())
            return false;

        for (int g = 0; g < GuildCount; g++)
        {
            if (GuildLai[g].Index() != other.GuildLai[g].Index()
                || GuildPeakLai[g].Index() != other.GuildPeakLai[g].Index()
                || GuildPhenology[g] != other.GuildPhenology[g])
                return false;
        }
        return true;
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
