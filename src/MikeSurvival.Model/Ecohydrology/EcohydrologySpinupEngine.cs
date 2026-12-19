using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Pre-allocated per-thread workspace for zero-GC-allocation 300-year (60 × 5 yr)
/// JABOWA/FORET/SORTIE-ND individual-based spin-up over a 90 m × 90 m overlap-apron window.
/// All physical arrays compose strictly through unit structs.
/// </summary>
public sealed class EcoSpinupWorkspace
{
    internal EcoWindClimate? WindClimate;

    internal AngleRad FallYawRadians(int tileIdx, ulong eventKey)
        => WindClimate?.At(TileCenterXMeters[tileIdx], TileCenterZMeters[tileIdx]).FallYawRadians(eventKey)
           ?? TileSite[tileIdx].PrevailingWindYawRad;

    internal const int MaxLiveTrees = 512;
    internal const int MaxLiveShrubs = 384;
    internal const int MaxTotalLive = MaxLiveTrees + MaxLiveShrubs;
    internal const int MaxSnags = 256;
    internal const int MaxLogs = 256;
    internal const int MaxSticks = 512;
    internal const int MaxStumps = 64;

    // Padded 3.0 m 40°N sun-sheared Beer-Lambert canopy grid over 90 m x 90 m window (34 x 38, zero inner bounds checks)
    internal const int SunPad = 2;
    internal const int SunActiveW = 30;                     // 30 * 3.0 m = 90 m
    internal const int SunActiveH = 34;                     // 90 m + 12 m Z-shadow pad = 102 m (34 * 3.0 m)
    internal const int SunStride = SunActiveW + 2 * SunPad; // 34
    internal const int SunRows = SunActiveH + 2 * SunPad;   // 38
    internal static readonly Meter SunGridCellMeters = Meter.Create(3.0);
    internal static readonly Meter SunGridZPadMeters = Meter.Create(12.0); // accommodates 0.42 * 28 m = 11.76 m shadow

    // Padded 6.0 m Hegyi/Reineke crowding grid (15 x 15 active = 90 m + 1-cell zero border = 17 x 17)
    internal const int CrowdActive = 15;
    internal const int CrowdStride = 17;
    internal static readonly Meter CrowdCellMeters = WorldGrid.L1Meters;

    // 3.0 m exact Euclidean trunk-spacing occupancy grid (30 x 30 = 900 buckets covering 90 m x 90 m)
    internal const int SpaceDim = 30;
    internal const int SpaceBuckets = SpaceDim * SpaceDim;
    internal static readonly Meter SpaceCellMeters = Meter.Create(3.0);

    // 5 x 5 18 m micro-tile overlap-apron window (3 x 3 core = 54 m + 18 m apron per side = 90 m)
    internal const int WindowMicroTileAxis = 5;
    internal const int WindowMicroTileCount = WindowMicroTileAxis * WindowMicroTileAxis; // 25

    // 32 height-order counting-sort bins (0..31 m -> O(N) tallest-to-shortest)
    internal const int HeightBins = 32;

    internal struct LiveStem
    {
        public ulong StableId;
        public Meter XMeters;
        public Meter ZMeters;
        public Meter DbhMeters;
        public Meter HeightMeters;
        public Meter CrownRadiusMeters;
        public AreaM2 LeafAreaM2;
        public LeafAreaIndex CrownLai;
        public WorldYears AgeYears;
        public Fraction LocalClimateSaturationFrac;
        public Meter LocalRegolithMeters;
        public PlantGuild Guild;
        public byte LeanByte;
        public byte YawByte;
        public byte TileIdx;
        public TreeSpecies Species;
    }

    internal struct SnagEntry
    {
        public ulong StableId;
        public Meter XMeters;
        public Meter ZMeters;
        public Meter DbhMeters;
        public Meter HeightMeters;
        public Meter CrownRadiusMeters;
        public MassKg WoodyBiomassKg;
        public WorldYears AgeYears;
        public WorldYears YearsSinceDeath;
        public WorldYears MaxSnagLifeYears;
        public EcoStemAtDeath StemAtDeath;
        public Fraction LocalClimateSaturationFrac;
        public Meter LocalRegolithMeters;
        public PlantGuild Guild;
        public byte LeanByte;
        public byte YawByte;
        public byte TileIdx;
        public byte DamageFlags;
        public TreeSpecies Species;
    }

    internal readonly LiveStem[] Trees = new LiveStem[MaxLiveTrees];
    internal readonly LiveStem[] Shrubs = new LiveStem[MaxLiveShrubs];
    internal readonly SnagEntry[] Snags = new SnagEntry[MaxSnags];
    internal readonly EcoFallenLog[] Logs = new EcoFallenLog[MaxLogs];
    internal readonly EcoStick[] Sticks = new EcoStick[MaxSticks];
    internal readonly EcoStump[] Stumps = new EcoStump[MaxStumps];

    // O(N) spatial competition fields
    internal readonly LeafAreaIndex[] SunLaiGrid = new LeafAreaIndex[SunStride * SunRows];
    internal readonly Meter[] CrowdTreeDbhMeters = new Meter[CrowdStride * CrowdStride];
    internal readonly Meter[] CrowdAllDbhMeters = new Meter[CrowdStride * CrowdStride];

    internal WorldTimeSeconds DeadwoodStepStartWorldTimeSeconds;

    // Exact 3 m trunk-spacing linked-list buckets (sized for all live trees, shrubs, and standing snags)
    internal readonly int[] SpaceHead = new int[SpaceBuckets];
    internal readonly int[] SpaceNext = new int[MaxTotalLive + MaxSnags];
    internal readonly Meter[] SpaceXMeters = new Meter[MaxTotalLive + MaxSnags];
    internal readonly Meter[] SpaceZMeters = new Meter[MaxTotalLive + MaxSnags];
    internal readonly byte[] SpaceIsShrub = new byte[MaxTotalLive + MaxSnags];

    // Height-descending counting sort scratch
    // Positive entries (>= 0) encode tree indices [0..treeCount); negative entries encode shrub index si as -(si + 1).
    internal readonly int[] HBinCount = new int[HeightBins];
    internal readonly int[] HBinCursor = new int[HeightBins];
    internal readonly int[] SortedStemRef = new int[MaxTotalLive];

    // Per-stem overhead LAI shading outputs
    internal readonly LeafAreaIndex[] TreeLaiAbove = new LeafAreaIndex[MaxLiveTrees];
    internal readonly LeafAreaIndex[] ShrubLaiAbove = new LeafAreaIndex[MaxLiveShrubs];

    // Precomputed 5x5 18 m micro-tile static site/climate cache
    internal readonly EcoSiteCondition[] TileSite = new EcoSiteCondition[WindowMicroTileCount];
    internal readonly Meter[] TileCenterXMeters = new Meter[WindowMicroTileCount];
    internal readonly Meter[] TileCenterZMeters = new Meter[WindowMicroTileCount];
    internal readonly Fraction[] TileEquilibriumSoilSaturationFrac = new Fraction[WindowMicroTileCount];
    internal readonly Meter[] TileRegolithDepthMeters = new Meter[WindowMicroTileCount];
    internal readonly Meter[] TileWaterTableDepthMeters = new Meter[WindowMicroTileCount];
    internal readonly SpeedMps[] TileGustWindSpeedMps = new SpeedMps[WindowMicroTileCount];
    internal readonly Fraction[] TileVpdDrawdownPerLai = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] TileThermalResponseFrac = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] TileGerminationBaseWeight = new Fraction[WindowMicroTileCount * 5];
    internal readonly Meter[] TileMaxHeightMeters = new Meter[WindowMicroTileCount * 3];
    internal readonly Meter[] TileMaxDbhMeters = new Meter[WindowMicroTileCount * 3];
    internal readonly Fraction[] TileInvMaxDbhHeightPerM2 = new Fraction[WindowMicroTileCount * 3];
    internal readonly Fraction[] TileB2 = new Fraction[WindowMicroTileCount * 3];
    internal readonly Fraction[] TileB3 = new Fraction[WindowMicroTileCount * 3];
    internal readonly Fraction[] TileKrummholzFrac = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] TileSqrtKrummholzFrac = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] TileCrownScaleFrac = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] TileLeafScaleFrac = new Fraction[WindowMicroTileCount];

    // Per-step precomputed (tile, guild) tables
    internal readonly AreaM2[] TileWoodyLeafAreaM2 = new AreaM2[WindowMicroTileCount];
    internal readonly Fraction[] StepTileLaiDrawdownFrac = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] StepSiteGrowthFactor = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] StepGerminationWeight = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] StepFastSurvivalProb = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] StepSlowSurvivalProb = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] StepRootAnchorageFactor = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] StepTileMaxTreeEstabProb = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] StepTileMaxShrubEstabProb = new Fraction[WindowMicroTileCount];
    internal readonly byte[] TileViableGuildMask = new byte[WindowMicroTileCount];
    internal readonly byte[] TreeHBin = new byte[MaxLiveTrees];
    internal readonly byte[] ShrubHBin = new byte[MaxLiveShrubs];
}

/// <summary>
/// Pure deterministic, <see cref="System.Threading.Tasks.Parallel.For"/>-safe 300-year historical
/// individual-based forest gap spin-up engine (300 yr = 60 × 5 yr; JABOWA/FORET/SORTIE-ND)
/// operating over a 90 m × 90 m overlap-apron window (54 m core + 18 m apron on all 4 sides)
/// with exact O(N) 40°N sun-sheared canopy shading, 6 m 3×3 Hegyi crowding, 0.90 m Euclidean
/// trunk spacing, Gardiner (2000) 1st-power H windthrow, Harmon (1986) diameter-scaled log decay,
/// and core-only <see cref="EcoTree.StableId"/>-sorted commit (design/ecohydrology-design.md).
/// </summary>
public static class EcohydrologySpinupEngine
{
    public static readonly Meter CoreSizeMeters = WorldGrid.L3Meters;   // 54 m
    public static readonly Meter ApronSizeMeters = WorldGrid.L2Meters;  // 18 m
    public static readonly Meter MicroTileSizeMeters = WorldGrid.L2Meters; // 18 m
    public static readonly AreaM2 MicroTileAreaM2 = WorldGrid.L2AreaM2;    // 324 m^2
    public static readonly Fraction NorthShadowSlope = Fraction.Of(0.42);  // cot(67°) at 40°N midday sun
    public static readonly Meter MinTreeSpacingMeters = Meter.Create(0.90);
    public static readonly Meter MinShrubSpacingMeters = Meter.Create(0.65);
    public const int DefaultSpinupSteps = 60; // 60 x 5 yr = 300 yr canonical
    public const int MaxSpinupSteps = 300;
    public static readonly WorldTimeSeconds DefaultWaterYearStartWorldTime = WorldTimeSeconds.FromDays(-212.0);

    private static readonly Meter BreastHeightMeters = Meter.Create(1.37);
    private static readonly Meter MinTreeHeightMeters = Meter.Create(1.40);
    private static readonly Meter MinCrownRadiusMeters = Meter.Create(0.45);
    private static readonly GrowthRateMetersPerYear SlowGrowthThresholdMetersPerYear = GrowthRateMetersPerYear.MetersPerYear(0.0005);
    private static readonly GrowthRateMetersPerYear ShrubSlowGrowthThresholdMetersPerYear = GrowthRateMetersPerYear.MetersPerYear(0.00015);
    // Shrub radial stem increment rate [D] — intentionally distinct from JABOWA denominator-scaled tree GrowthGMetersPerYear.
    private static readonly GrowthRateMetersPerYear ShrubMaxRadialGrowthMetersPerYear = GrowthRateMetersPerYear.MetersPerYear(0.015);
    private static readonly Fraction MinTreeSpacingSq = MinTreeSpacingMeters.Meters() * MinTreeSpacingMeters.Meters();
    private static readonly Fraction MinShrubSpacingSq = MinShrubSpacingMeters.Meters() * MinShrubSpacingMeters.Meters();
    private static readonly Fraction CanopyExtinctionRef = Fraction.Of(-0.48);
    private static readonly Fraction SpinupWindStormDutyFrac = Fraction.Of(0.10);  // Fraction of 5-yr step experiencing gusty storm forcing [D]
    private static readonly Fraction SpinupWinterSnowDutyFrac = Fraction.Of(0.35); // Fraction of 5-yr step carrying winter canopy snow load [D]
    private static readonly Fraction Three = Fraction.Of(3.0);
    private static readonly Fraction Two = Fraction.Of(2.0);
    private static readonly Fraction Half = Fraction.Of(0.5);
    private static readonly SpeedMps WindthrowActiveGustFloorMps = EcohydrologyField.WindthrowMinSpeedMps * Fraction.Of(0.78);

    private static readonly Fraction StandingWaterExcludeThresh = Fraction.Of(0.25);
    private static readonly Fraction MinWoodySnowFreeFrac = Fraction.Of(0.10);
    private static readonly Fraction FullWoodySnowFreeFrac = Fraction.Of(0.30);
    private static readonly Fraction GrowSatWeight = Fraction.Of(0.65);
    private static readonly Fraction MinSummerSatWeight = Fraction.Of(0.35);
    private static readonly Meter QuadrantSampleOffsetMeters = Meter.Create(4.5);

    internal static bool ExcludesTerrestrialStems(in UnifiedCell2mClimateSummary history)
        => history.HasObservation && history.StandingWaterFrac > StandingWaterExcludeThresh;

    private static readonly GrowthRateMetersPerYear[] GuildTreeGrowthG = new GrowthRateMetersPerYear[3];
    private static readonly Fraction[] GuildTreeCrownLaiCoeff = new Fraction[3];
    private static readonly bool[] GuildTreeIsShadeTolerant = new bool[3];
    private static readonly Fraction[] GuildCrowdingGamma = new Fraction[5];
    private static readonly Fraction[] GuildCrownC = new Fraction[5];
    private static readonly Fraction[] GuildLeafAlpha = new Fraction[5];
    private static readonly Meter[] GuildDMax = new Meter[5];
    private static readonly Meter[] GuildHMax = new Meter[5];
    private static readonly Fraction[] GuildAgeHazardPerYear = new Fraction[5];
    private static readonly Fraction[] GuildMinGerminationLightFrac = new Fraction[5];

    private static readonly Comparison<EcoTree> TreeIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);
    private static readonly Comparison<EcoShrubPatch> ShrubIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);
    private static readonly Comparison<EcoFallenLog> LogIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);
    private static readonly Comparison<EcoStick> StickIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);
    private static readonly Comparison<EcoStump> StumpIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);

    static EcohydrologySpinupEngine()
    {
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;
        for (int g = 0; g < 5; g++)
        {
            ref readonly EcoGuildSpec sp = ref specs[g];
            if (g < 3)
            {
                GuildTreeGrowthG[g] = sp.GrowthGMetersPerYear;
                GuildTreeCrownLaiCoeff[g] = sp.LeafAlpha / (AngleRad.Pi.Radians() * sp.CrownC * sp.CrownC);
                GuildTreeIsShadeTolerant[g] = sp.IsShadeTolerant;
            }
            GuildCrowdingGamma[g] = sp.CrowdingGamma;
            GuildCrownC[g] = sp.CrownC;
            GuildLeafAlpha[g] = sp.LeafAlpha;
            GuildDMax[g] = sp.DMaxMeters;
            GuildHMax[g] = sp.HMaxMeters;
            GuildAgeHazardPerYear[g] = Fraction.Of(4.0) / sp.AgeMaxYears.Years();
            GuildMinGerminationLightFrac[g] = sp.MinGerminationLightFrac;
        }
    }

    /// <summary>
    /// Executes a 300-year historical forest spin-up for 54 m forest cell <c>(subX, subZ)</c>
    /// and returns a fully materialized, baseline-snapshotted <see cref="EcohydrologySubCellState"/>.
    /// Completely stateless and thread-safe when each worker supplies its own <paramref name="workspace"/>.
    /// </summary>
    public static EcohydrologySubCellState SpinUpCell(
        ulong worldSeed,
        int subX,
        int subZ,
        Func<Meter, Meter, EcoSiteCondition> siteSampler,
        EcoSpinupWorkspace? workspace = null,
        int spinupSteps = DefaultSpinupSteps,
        WorldTimeSeconds? waterYearStartWorldTime = null,
        Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateSummary2mProvider = null)
    {
        if (siteSampler is null) throw new ArgumentNullException(nameof(siteSampler));
        if (spinupSteps < 1 || spinupSteps > MaxSpinupSteps)
            throw new ArgumentOutOfRangeException(nameof(spinupSteps), "Spin-up steps must be between 1 and 300.");

        EcoSpinupWorkspace ws = workspace ?? new EcoSpinupWorkspace();
        WorldYears stepYears = WorldYears.Years(Fraction.Of(300.0) / Fraction.Of(spinupSteps));
        WorldTimeSeconds wyStart = waterYearStartWorldTime ?? DefaultWaterYearStartWorldTime;

        Meter coreX0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, subX);
        Meter coreZ0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, subZ);
        Meter coreX1 = coreX0 + CoreSizeMeters;
        Meter coreZ1 = coreZ0 + CoreSizeMeters;
        Meter winX0 = coreX0 - ApronSizeMeters;
        Meter winZ0 = coreZ0 - ApronSizeMeters;

        int tileX0 = WorldGrid.FirstChildCoord(subX) - 1;
        int tileZ0 = WorldGrid.FirstChildCoord(subZ) - 1;

        bool anyWoodyViable = InitSiteTiles(
            ws, tileX0, tileZ0, siteSampler, climateSummary2mProvider,
            out EcoSiteCondition coreSite, out DegreeDaysC coreMeanGdd);

        int treeCount = 0;
        int shrubCount = 0;
        int snagCount = 0;
        int logCount = 0;
        int stickCount = 0;
        int stumpCount = 0;

        if (anyWoodyViable)
        {
            Span<Fraction> baseSurvFast = stackalloc Fraction[5];
            Span<Fraction> baseSurvSlow = stackalloc Fraction[5];
            Fraction stepYrVal = stepYears.Years();
            for (int g = 0; g < 5; g++)
            {
                Fraction hSlow = g < 3 ? Fraction.Of(0.12) : Fraction.Of(0.08);
                baseSurvFast[g] = (-GuildAgeHazardPerYear[g] * stepYrVal).Exp();
                baseSurvSlow[g] = (-(GuildAgeHazardPerYear[g] + hSlow) * stepYrVal).Exp();
            }

            for (int step = 0; step < spinupSteps; step++)
            {
                int year = (Fraction.Of(step) * stepYrVal).FloorToInt();
                // Creation-step deadwood is timestamped at step start and skipped by this step's decay pass
                // (via preStepLogCount / preStepStickCount), so it ages only on subsequent steps without duplicate decay.
                ws.DeadwoodStepStartWorldTimeSeconds = wyStart - WorldSeconds.Seconds(365 * 86400)
                    * (Fraction.Of(spinupSteps - step) * stepYrVal);
                bool trackSticks = year >= 270; // final 30 yr reaches full 6-12 yr Harmon stick equilibrium
                bool trackRecentStumps = year >= 280; // final 20 yr retains visible jagged lightning-split stumps on Day 0
                StepCohort(
                    ws, worldSeed, year, stepYears, wyStart, tileX0, tileZ0, winX0, winZ0,
                    baseSurvFast, baseSurvSlow, trackSticks, trackRecentStumps, siteSampler, climateSummary2mProvider,
                    ref treeCount, ref shrubCount, ref snagCount, ref logCount, ref stickCount, ref stumpCount);
            }
        }

        return CommitCoreCell(
            ws, subX, subZ, coreX0, coreZ0, coreX1, coreZ1,
            treeCount, shrubCount, snagCount, logCount, stickCount, stumpCount,
            in coreSite, coreMeanGdd, wyStart);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction ComputeEffectiveClimateSat(in UnifiedCell2mClimateSummary summary, Fraction landSat)
        => !summary.HasObservation ? landSat : (summary.MeanGrowingSeasonSoilSatFrac * GrowSatWeight
            + summary.MinSummerSoilSatFrac * MinSummerSatWeight).Limit01();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction ComputeRootAnchorageFactor(Meter regolithDepthMeters, Fraction soilSaturationFrac)
    {
        Fraction rawAnchorage = (regolithDepthMeters / EcohydrologyField.AnchorRefRegolithMeters)
            .LimitTo(Fraction.Of(0.12), Fraction.Of(1.25));
        return soilSaturationFrac > Fraction.Of(0.85) ? rawAnchorage * Fraction.Of(0.72) : rawAnchorage;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction ComputeTreeDroughtSurvivalMultiplier(Fraction moistureResp, Fraction stepYrVal)
    {
        Fraction drought = Fraction.One - moistureResp;
        Fraction droughtThresh = Fraction.Of(0.70);
        if (drought <= droughtThresh)
            return Fraction.One;
        Fraction droughtHazard = Fraction.Of(0.14) * (drought - droughtThresh) / Fraction.Of(0.30);
        return (-droughtHazard * stepYrVal).Exp();
    }

    private static bool InitSiteTiles(
        EcoSpinupWorkspace ws,
        int tileX0,
        int tileZ0,
        Func<Meter, Meter, EcoSiteCondition> siteSampler,
        Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateSummary2mProvider,
        out EcoSiteCondition coreSite,
        out DegreeDaysC coreMeanGdd)
    {
        Fraction elevSum = Fraction.Zero;
        Fraction slopeRadSum = Fraction.Zero;
        Fraction aspectNorthSum = Fraction.Zero;
        Fraction aspectEastSum = Fraction.Zero;
        Fraction horizonSum = Fraction.Zero;
        Fraction regSum = Fraction.Zero;
        Fraction satSum = Fraction.Zero;
        Fraction windMeanSum = Fraction.Zero;
        Fraction windGustSum = Fraction.Zero;
        Fraction windSinSum = Fraction.Zero;
        Fraction windCosSum = Fraction.Zero;
        Fraction gddSum = Fraction.Zero;
        int coreChannelCount = 0;
        bool anyWoodyViable = false;

        Fraction invNine = Fraction.One / Fraction.Of(9.0);
        Fraction minKrummSqrt = Fraction.Of(0.05);
        bool hasClimate2m = climateSummary2mProvider is not null;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        for (int tz = 0; tz < EcoSpinupWorkspace.WindowMicroTileAxis; tz++)
        {
            for (int tx = 0; tx < EcoSpinupWorkspace.WindowMicroTileAxis; tx++)
            {
                int idx = tz * EcoSpinupWorkspace.WindowMicroTileAxis + tx;
                Meter cx = WorldGrid.CoordCenterMeters(WorldGridLevel.L2, tileX0 + tx);
                Meter cz = WorldGrid.CoordCenterMeters(WorldGridLevel.L2, tileZ0 + tz);
                ws.TileCenterXMeters[idx] = cx;
                ws.TileCenterZMeters[idx] = cz;

                EcoSiteCondition sc = siteSampler(cx, cz);
                if (hasClimate2m)
                {
                    // Sample 5 points across the 18 m micro-tile so dry ledges and wet hollows inside one tile are both represented
                    UnifiedCell2mClimateSummary c0 = climateSummary2mProvider!(cx, cz);
                    UnifiedCell2mClimateSummary c1 = climateSummary2mProvider(cx - QuadrantSampleOffsetMeters, cz - QuadrantSampleOffsetMeters);
                    UnifiedCell2mClimateSummary c2 = climateSummary2mProvider(cx + QuadrantSampleOffsetMeters, cz - QuadrantSampleOffsetMeters);
                    UnifiedCell2mClimateSummary c3 = climateSummary2mProvider(cx - QuadrantSampleOffsetMeters, cz + QuadrantSampleOffsetMeters);
                    UnifiedCell2mClimateSummary c4 = climateSummary2mProvider(cx + QuadrantSampleOffsetMeters, cz + QuadrantSampleOffsetMeters);

                    Fraction inv5 = Fraction.One / Fraction.Of(5.0);
                    Fraction meanSat = (ComputeEffectiveClimateSat(in c0, sc.EquilSoilSaturationFrac)
                        + ComputeEffectiveClimateSat(in c1, sc.EquilSoilSaturationFrac)
                        + ComputeEffectiveClimateSat(in c2, sc.EquilSoilSaturationFrac)
                        + ComputeEffectiveClimateSat(in c3, sc.EquilSoilSaturationFrac)
                        + ComputeEffectiveClimateSat(in c4, sc.EquilSoilSaturationFrac)) * inv5;
                    bool tileAllSubmerged = ExcludesTerrestrialStems(in c0)
                        && ExcludesTerrestrialStems(in c1)
                        && ExcludesTerrestrialStems(in c2)
                        && ExcludesTerrestrialStems(in c3)
                        && ExcludesTerrestrialStems(in c4);

                    sc = new EcoSiteCondition(
                        elevationMeters: sc.ElevationMeters,
                        slopeRad: sc.SlopeRad,
                        aspectNorthCos: sc.AspectNorthCos,
                        horizonSkyOpenFrac: sc.HorizonSkyOpenFrac,
                        regolithDepthMeters: sc.RegolithDepthMeters,
                        equilSoilSaturationFrac: meanSat,
                        meanWindSpeedMps: sc.MeanWindSpeedMps,
                        gustWindSpeedMps: sc.GustWindSpeedMps,
                        prevailingWindYawRad: sc.PrevailingWindYawRad,
                        isFluvialChannel: sc.IsFluvialChannel || tileAllSubmerged,
                        worldXMeters: sc.WorldXMeters,
                        worldZMeters: sc.WorldZMeters,
                        aspectEastSin: sc.AspectEastSin);
                }

                EcoAnnualClimateSummary cl = EcoClimatePhysics.ComputeAnnualSummary(in sc);
                // Keep tile GDD unpenalized when 2 m climate is bound; per-candidate snowScale applies cleanly once in RunGermination.
                DegreeDaysC effAnnualGdd5 = cl.AnnualGdd5;

                ws.TileSite[idx] = sc;
                ws.TileEquilibriumSoilSaturationFrac[idx] = sc.EquilSoilSaturationFrac;
                ws.TileRegolithDepthMeters[idx] = sc.RegolithDepthMeters;
                ws.TileWaterTableDepthMeters[idx] = sc.WaterTableDepthMeters;
                ws.TileGustWindSpeedMps[idx] = sc.GustWindSpeedMps;

                Fraction wetSoilDrawdownBufferFrac = sc.EquilSoilSaturationFrac > Fraction.Of(0.72) ? Fraction.Of(0.15) : Fraction.One;
                ws.TileVpdDrawdownPerLai[idx] = Fraction.Of(0.028) * Fraction.Max(Fraction.Of(0.4), cl.GrowingVpdKpa.Kpa()) * wetSoilDrawdownBufferFrac;

                Fraction kf = cl.KrummholzHeightFactor;
                Fraction sqrtK = Fraction.Max(minKrummSqrt, kf).Sqrt();
                ws.TileKrummholzFrac[idx] = kf;
                ws.TileSqrtKrummholzFrac[idx] = sqrtK;
                ws.TileCrownScaleFrac[idx] = Fraction.Max(Half, sqrtK);
                ws.TileLeafScaleFrac[idx] = Fraction.Max(Fraction.Of(0.35), kf);

                for (int g = 0; g < 5; g++)
                    ws.TileThermalResponseFrac[idx * 5 + g] = EcoGuildCatalog.BetaThermal(in specs[g], cl.GrowingMeanTempC);

                for (int g = 0; g < 3; g++)
                {
                    ref readonly EcoGuildSpec sp = ref specs[g];
                    Meter hMax = Meter.Max(Meter.Create(1.8), sp.HMaxMeters * kf);
                    Meter dMax = Meter.Max(Meter.Create(0.10), sp.DMaxMeters * sqrtK);
                    ws.TileMaxHeightMeters[idx * 3 + g] = hMax;
                    ws.TileMaxDbhMeters[idx * 3 + g] = dMax;
                    ws.TileInvMaxDbhHeightPerM2[idx * 3 + g] = Fraction.One / (dMax.Meters() * hMax.Meters());
                    ws.TileB2[idx * 3 + g] = Two * ((hMax - BreastHeightMeters) / dMax);
                    ws.TileB3[idx * 3 + g] = (hMax - BreastHeightMeters).Meters() / (dMax.Meters() * dMax.Meters());
                }

                byte gMask = 0;
                for (int g = 0; g < 5; g++)
                {
                    ref readonly EcoGuildSpec sp = ref specs[g];
                    Fraction gb = Fraction.Zero;
                    // Local soil, slope and flood history are tested per candidate when 2 m fields are bound.
                    bool candidateSite = hasClimate2m
                        || (!sc.IsFluvialChannel && sc.RegolithDepthMeters >= sp.MinSoilDepthMeters
                            && sc.SlopeFrac <= sp.MaxSlopeFrac);
                    if (candidateSite
                        && effAnnualGdd5 >= sp.GddMin
                        && (!sp.IsTree || kf > Fraction.Of(0.02)))
                    {
                        Fraction fGdd = ((effAnnualGdd5.DegreeDays() - sp.GddMin.DegreeDays())
                            / (sp.GddOpt.DegreeDays() - sp.GddMin.DegreeDays())).LimitTo(Fraction.Of(0.15), Fraction.One);
                        gb = ws.TileThermalResponseFrac[idx * 5 + g] * fGdd * sp.RecruitmentPreferenceMultiplier;
                        if (gb > Fraction.Zero)
                        {
                            anyWoodyViable = true;
                            gMask |= (byte)(1 << g);
                        }
                    }
                    ws.TileGerminationBaseWeight[idx * 5 + g] = gb;
                }
                ws.TileViableGuildMask[idx] = gMask;

                if (tx >= 1 && tx <= 3 && tz >= 1 && tz <= 3)
                {
                    elevSum = elevSum + sc.ElevationMeters.Meters();
                    slopeRadSum = slopeRadSum + sc.SlopeRad.Radians();
                    aspectNorthSum = aspectNorthSum + sc.AspectNorthCos;
                    aspectEastSum = aspectEastSum + sc.AspectEastSin;
                    horizonSum = horizonSum + sc.HorizonSkyOpenFrac;
                    regSum = regSum + sc.RegolithDepthMeters.Meters();
                    satSum = satSum + sc.EquilSoilSaturationFrac;
                    windMeanSum = windMeanSum + sc.MeanWindSpeedMps.Mps();
                    windGustSum = windGustSum + sc.GustWindSpeedMps.Mps();
                    windSinSum = windSinSum + sc.PrevailingWindYawRad.Sin();
                    windCosSum = windCosSum + sc.PrevailingWindYawRad.Cos();
                    gddSum = gddSum + cl.AnnualGdd5.DegreeDays();
                    if (sc.IsFluvialChannel) coreChannelCount++;
                }
            }
        }

        coreSite = new EcoSiteCondition(
            elevationMeters: Meter.Meters(elevSum * invNine),
            slopeRad: AngleRad.Radians(slopeRadSum * invNine),
            aspectNorthCos: aspectNorthSum * invNine,
            horizonSkyOpenFrac: horizonSum * invNine,
            regolithDepthMeters: Meter.Meters(regSum * invNine),
            equilSoilSaturationFrac: satSum * invNine,
            meanWindSpeedMps: SpeedMps.Mps(windMeanSum * invNine),
            gustWindSpeedMps: SpeedMps.Mps(windGustSum * invNine),
            prevailingWindYawRad: AngleRad.Atan2(windSinSum, windCosSum),
            isFluvialChannel: coreChannelCount == 9,
            worldXMeters: WorldGrid.CoordCenterMeters(WorldGridLevel.L2, tileX0 + 2),
            worldZMeters: WorldGrid.CoordCenterMeters(WorldGridLevel.L2, tileZ0 + 2),
            aspectEastSin: aspectEastSum * invNine);
        coreMeanGdd = DegreeDaysC.DegreeDays(gddSum * invNine);
        return anyWoodyViable;
    }

    private static void StepCohort(
        EcoSpinupWorkspace ws,
        ulong worldSeed,
        int year,
        WorldYears stepYears,
        WorldTimeSeconds wyStart,
        int tileX0,
        int tileZ0,
        Meter winX0,
        Meter winZ0,
        ReadOnlySpan<Fraction> baseSurvFast,
        ReadOnlySpan<Fraction> baseSurvSlow,
        bool trackSticks,
        bool trackRecentStumps,
        Func<Meter, Meter, EcoSiteCondition> siteSampler,
        Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateSummary2mProvider,
        ref int treeCount,
        ref int shrubCount,
        ref int snagCount,
        ref int logCount,
        ref int stickCount,
        ref int stumpCount)
    {
        bool hasClimate2m = climateSummary2mProvider is not null;
        BuildSpatialFieldsAndSunShade(ws, winX0, winZ0, treeCount, shrubCount, snagCount, out int spaceCount);
        UpdateStepTileTables(ws, stepYears, baseSurvFast, baseSurvSlow, hasClimate2m);

        int preGermTreeCount = treeCount;
        int preGermShrubCount = shrubCount;
        int preStepLogCount = logCount;
        int preStepStickCount = stickCount;
        RunGermination(ws, worldSeed, year, tileX0, tileZ0, winX0, winZ0, siteSampler, climateSummary2mProvider, ref spaceCount, ref treeCount, ref shrubCount);
        RunTreeGrowthAndMortality(ws, worldSeed, year, stepYears, winX0, winZ0, preGermTreeCount, trackSticks, hasClimate2m, baseSurvFast, baseSurvSlow, ref treeCount, ref snagCount, ref logCount, ref stickCount);
        RunTileLightningStrikes(ws, worldSeed, year, stepYears, wyStart, tileX0, tileZ0, trackSticks, trackRecentStumps, hasClimate2m, ref treeCount, ref snagCount, ref logCount, ref stickCount, ref stumpCount);

        ulong deadwoodStepKey = EcoDeterministicHash.FastMix(worldSeed ^ 0xBEEF0002UL ^ ((ulong)(uint)year * 0x9E3779B97F4A7C15UL));
        RunShrubGrowthAndMortality(ws, deadwoodStepKey, stepYears, winX0, winZ0, preGermShrubCount, hasClimate2m, baseSurvFast, baseSurvSlow, ref shrubCount);
        RunSnagToppling(ws, worldSeed, year, deadwoodStepKey, stepYears, trackSticks, hasClimate2m, ref snagCount, ref logCount, ref stickCount);
        RunLogDecay(ws, stepYears, preStepLogCount, ref logCount);
        if (trackSticks)
            RunStickDecayAndShedding(ws, worldSeed, year, stepYears, preStepStickCount, treeCount, snagCount, hasClimate2m, ref stickCount);
    }

    private static void BuildSpatialFieldsAndSunShade(
        EcoSpinupWorkspace ws,
        Meter winX0,
        Meter winZ0,
        int treeCount,
        int shrubCount,
        int snagCount,
        out int spaceCount)
    {
        LeafAreaIndex[] sunGrid = ws.SunLaiGrid;
        Meter[] crowdTree = ws.CrowdTreeDbhMeters;
        Meter[] crowdAll = ws.CrowdAllDbhMeters;
        AreaM2[] tileLeafArea = ws.TileWoodyLeafAreaM2;
        int[] spHead = ws.SpaceHead;
        int[] spNext = ws.SpaceNext;
        Meter[] spX = ws.SpaceXMeters;
        Meter[] spZ = ws.SpaceZMeters;
        byte[] spIsShrub = ws.SpaceIsShrub;
        int[] hBinCount = ws.HBinCount;

        Array.Clear(sunGrid, 0, sunGrid.Length);
        Array.Clear(crowdTree, 0, crowdTree.Length);
        if (shrubCount > 0) Array.Clear(crowdAll, 0, crowdAll.Length);
        Array.Clear(tileLeafArea, 0, tileLeafArea.Length);
        Array.Fill(spHead, -1);
        Array.Clear(hBinCount, 0, EcoSpinupWorkspace.HeightBins);

        spaceCount = 0;

        EcoSpinupWorkspace.LiveStem[] trees = ws.Trees;
        byte[] treeHBin = ws.TreeHBin;
        bool hasShrubs = shrubCount > 0;
        for (int i = 0; i < treeCount; i++)
        {
            ref readonly EcoSpinupWorkspace.LiveStem t = ref trees[i];
            tileLeafArea[t.TileIdx] = tileLeafArea[t.TileIdx] + t.LeafAreaM2;

            Meter rx = t.XMeters - winX0;
            Meter rz = t.ZMeters - winZ0;

            int cx = ClampCrowdIndex((rx / EcoSpinupWorkspace.CrowdCellMeters).FloorToInt() + 1);
            int cz = ClampCrowdIndex((rz / EcoSpinupWorkspace.CrowdCellMeters).FloorToInt() + 1);
            int cIdx = cz * EcoSpinupWorkspace.CrowdStride + cx;
            crowdTree[cIdx] = crowdTree[cIdx] + t.DbhMeters;
            if (hasShrubs) crowdAll[cIdx] = crowdAll[cIdx] + t.DbhMeters;

            int sb = SpaceBucketOf(rx, rz);
            spX[spaceCount] = t.XMeters;
            spZ[spaceCount] = t.ZMeters;
            spIsShrub[spaceCount] = 0;
            spNext[spaceCount] = spHead[sb];
            spHead[sb] = spaceCount++;

            int hb = HeightBinOf(t.HeightMeters);
            treeHBin[i] = (byte)hb;
            hBinCount[hb]++;
        }

        EcoSpinupWorkspace.LiveStem[] shrubs = ws.Shrubs;
        byte[] shrubHBin = ws.ShrubHBin;
        for (int i = 0; i < shrubCount; i++)
        {
            ref readonly EcoSpinupWorkspace.LiveStem s = ref shrubs[i];
            tileLeafArea[s.TileIdx] = tileLeafArea[s.TileIdx] + s.LeafAreaM2;

            Meter rx = s.XMeters - winX0;
            Meter rz = s.ZMeters - winZ0;

            int cx = ClampCrowdIndex((rx / EcoSpinupWorkspace.CrowdCellMeters).FloorToInt() + 1);
            int cz = ClampCrowdIndex((rz / EcoSpinupWorkspace.CrowdCellMeters).FloorToInt() + 1);
            int cIdx = cz * EcoSpinupWorkspace.CrowdStride + cx;
            crowdAll[cIdx] = crowdAll[cIdx] + s.DbhMeters;

            int sb = SpaceBucketOf(rx, rz);
            spX[spaceCount] = s.XMeters;
            spZ[spaceCount] = s.ZMeters;
            spIsShrub[spaceCount] = 1;
            spNext[spaceCount] = spHead[sb];
            spHead[sb] = spaceCount++;

            int hb = HeightBinOf(s.HeightMeters);
            shrubHBin[i] = (byte)hb;
            hBinCount[hb]++;
        }

        // Standing dead snags occupy physical trunk footprint (0.90 m minimum spacing) without casting live leaf shade.
        EcoSpinupWorkspace.SnagEntry[] snags = ws.Snags;
        for (int i = 0; i < snagCount; i++)
        {
            ref readonly EcoSpinupWorkspace.SnagEntry sn = ref snags[i];
            Meter rx = sn.XMeters - winX0;
            Meter rz = sn.ZMeters - winZ0;
            int sb = SpaceBucketOf(rx, rz);
            spX[spaceCount] = sn.XMeters;
            spZ[spaceCount] = sn.ZMeters;
            spIsShrub[spaceCount] = 0;
            spNext[spaceCount] = spHead[sb];
            spHead[sb] = spaceCount++;
        }

        int totalLive = treeCount + shrubCount;
        if (totalLive > 0)
        {
            int[] hCursor = ws.HBinCursor;
            int[] sorted = ws.SortedStemRef;
            int cursor = 0;
            for (int b = EcoSpinupWorkspace.HeightBins - 1; b >= 0; b--)
            {
                hCursor[b] = cursor;
                cursor += hBinCount[b];
            }
            for (int i = 0; i < treeCount; i++)
                sorted[hCursor[treeHBin[i]]++] = i;
            // Encode shrub index si as -(si + 1) so trees (>= 0) and shrubs (< 0) share one zero-alloc height-sorted array.
            for (int i = 0; i < shrubCount; i++)
                sorted[hCursor[shrubHBin[i]]++] = -(i + 1);

            LeafAreaIndex[] treeLai = ws.TreeLaiAbove;
            LeafAreaIndex[] shrubLai = ws.ShrubLaiAbove;
            for (int k = 0; k < totalLive; k++)
            {
                int stemRef = sorted[k];
                if (stemRef >= 0)
                {
                    ref readonly EcoSpinupWorkspace.LiveStem t = ref trees[stemRef];
                    Meter sx = t.XMeters - winX0;
                    Meter szSun = (t.ZMeters - winZ0) - t.HeightMeters * NorthShadowSlope + EcoSpinupWorkspace.SunGridZPadMeters;
                    treeLai[stemRef] = SampleSunGrid(sunGrid, sx, szSun);
                    SplatCrownToSunGrid(sunGrid, sx, szSun, t.CrownRadiusMeters, t.CrownLai);
                }
                else
                {
                    int si = -(stemRef + 1);
                    ref readonly EcoSpinupWorkspace.LiveStem s = ref shrubs[si];
                    Meter sx = s.XMeters - winX0;
                    Meter szSun = (s.ZMeters - winZ0) - s.HeightMeters * NorthShadowSlope + EcoSpinupWorkspace.SunGridZPadMeters;
                    shrubLai[si] = SampleSunGrid(sunGrid, sx, szSun);
                    SplatCrownToSunGrid(sunGrid, sx, szSun, s.CrownRadiusMeters, s.CrownLai);
                }
            }
        }
    }

    private static void UpdateStepTileTables(
        EcoSpinupWorkspace ws,
        WorldYears stepYears,
        ReadOnlySpan<Fraction> baseSurvFast,
        ReadOnlySpan<Fraction> baseSurvSlow,
        bool hasClimate2m)
    {
        Fraction stepYrVal = stepYears.Years();
        Fraction minSat = Fraction.Of(0.05);
        Fraction maxSat = Fraction.Of(0.99);
        Fraction shrubDryThresh = Fraction.Of(0.12);
        Fraction shrubDryMul = (Fraction.Of(-0.15) * stepYrVal).Exp();
        LeafAreaIndex maxLocalTileLai = LeafAreaIndex.Of(8.0);
        Fraction germMin = Fraction.Of(0.025);
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        for (int idx = 0; idx < EcoSpinupWorkspace.WindowMicroTileCount; idx++)
        {
            // Strictly local per-micro-tile woody LAI ensures shared overlap tiles compute identical
            // effective soil saturation across heterogeneous terrain seams.
            LeafAreaIndex localTileLai = LeafAreaIndex.Min(
                maxLocalTileLai,
                LeafAreaIndex.FromCanopyArea(ws.TileWoodyLeafAreaM2[idx], MicroTileAreaM2));
            Fraction laiDrawdown = ws.TileVpdDrawdownPerLai[idx] * localTileLai.Index();
            ws.StepTileLaiDrawdownFrac[idx] = laiDrawdown;
            Fraction effSoilSatFrac = (ws.TileEquilibriumSoilSaturationFrac[idx] - laiDrawdown).LimitTo(minSat, maxSat);
            Meter tileRegolith = ws.TileRegolithDepthMeters[idx];
            ws.StepRootAnchorageFactor[idx] = ComputeRootAnchorageFactor(tileRegolith, effSoilSatFrac);

            int b5 = idx * 5;
            if (hasClimate2m)
            {
                // Exact 2 m moisture gating runs per stem/candidate on the 2 m path, skipping tile-level Feddes/Exp tables.
                Fraction maxBaseTree = ws.TileGerminationBaseWeight[b5 + 0]
                    + ws.TileGerminationBaseWeight[b5 + 1]
                    + ws.TileGerminationBaseWeight[b5 + 2];
                Fraction maxBaseShrub = ws.TileGerminationBaseWeight[b5 + 3]
                    + ws.TileGerminationBaseWeight[b5 + 4];
                ws.StepTileMaxTreeEstabProb[idx] = maxBaseTree > germMin
                    ? Fraction.Min(Fraction.Of(0.60), Fraction.Of(0.42) * maxBaseTree)
                    : Fraction.Zero;
                ws.StepTileMaxShrubEstabProb[idx] = maxBaseShrub > germMin
                    ? Fraction.Min(Fraction.Of(0.75), Fraction.Of(0.62) * maxBaseShrub)
                    : Fraction.Zero;
                continue;
            }

            Meter tileWaterTable = ws.TileWaterTableDepthMeters[idx];
            Fraction sumTreeGw = Fraction.Zero;
            Fraction sumShrubGw = Fraction.Zero;
            byte mask = ws.TileViableGuildMask[idx];
            for (int g = 0; g < 5; g++)
            {
                if ((mask & (1 << g)) == 0)
                {
                    ws.StepSiteGrowthFactor[b5 + g] = Fraction.Zero;
                    ws.StepGerminationWeight[b5 + g] = Fraction.Zero;
                    continue;
                }

                Fraction moistureResp = EcoGuildCatalog.FeddesMoisture(in specs[g], effSoilSatFrac, tileRegolith, tileWaterTable);
                ws.StepSiteGrowthFactor[b5 + g] = ws.TileThermalResponseFrac[b5 + g] * moistureResp;
                Fraction gw = ws.TileGerminationBaseWeight[b5 + g] * moistureResp;
                ws.StepGerminationWeight[b5 + g] = gw;
                if (g < 3) sumTreeGw = sumTreeGw + gw;
                else sumShrubGw = sumShrubGw + gw;

                if (g < 3)
                {
                    Fraction droughtMul = ComputeTreeDroughtSurvivalMultiplier(moistureResp, stepYrVal);
                    ws.StepFastSurvivalProb[b5 + g] = baseSurvFast[g] * droughtMul;
                    ws.StepSlowSurvivalProb[b5 + g] = baseSurvSlow[g] * droughtMul;
                }
                else
                {
                    Fraction dryMul = moistureResp >= shrubDryThresh ? Fraction.One : shrubDryMul;
                    ws.StepFastSurvivalProb[b5 + g] = baseSurvFast[g] * dryMul;
                    ws.StepSlowSurvivalProb[b5 + g] = baseSurvSlow[g] * dryMul;
                }
            }

            ws.StepTileMaxTreeEstabProb[idx] = sumTreeGw > germMin
                ? Fraction.Min(Fraction.Of(0.60), Fraction.Of(0.42) * sumTreeGw)
                : Fraction.Zero;
            ws.StepTileMaxShrubEstabProb[idx] = sumShrubGw > germMin
                ? Fraction.Min(Fraction.Of(0.75), Fraction.Of(0.62) * sumShrubGw)
                : Fraction.Zero;
        }
    }

    private static void RunGermination(
        EcoSpinupWorkspace ws,
        ulong worldSeed,
        int year,
        int tileX0,
        int tileZ0,
        Meter winX0,
        Meter winZ0,
        Func<Meter, Meter, EcoSiteCondition> siteSampler,
        Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateSummary2mProvider,
        ref int spaceCount,
        ref int treeCount,
        ref int shrubCount)
    {
        LeafAreaIndex[] sunGrid = ws.SunLaiGrid;
        int[] spHead = ws.SpaceHead;
        int[] spNext = ws.SpaceNext;
        Meter[] spX = ws.SpaceXMeters;
        Meter[] spZ = ws.SpaceZMeters;
        byte[] spIsShrub = ws.SpaceIsShrub;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        Meter saplingShadowOffset = Meter.Create(0.5) * NorthShadowSlope;
        Meter shrubShadowOffset = Meter.Create(0.3) * NorthShadowSlope;
        Fraction germFloor = Fraction.Of(0.025);

        ulong yearSeed = EcoDeterministicHash.FastMix(worldSeed ^ ((ulong)(uint)year * 0x9E3779B97F4A7C15UL));

        for (int tz = 0; tz < EcoSpinupWorkspace.WindowMicroTileAxis; tz++)
        {
            int mz = tileZ0 + tz;
            ulong rowSeed = EcoDeterministicHash.FastMix(yearSeed ^ ((ulong)(long)mz * 0xBF58476D1CE4E5B9UL));
            for (int tx = 0; tx < EcoSpinupWorkspace.WindowMicroTileAxis; tx++)
            {
                int mx = tileX0 + tx;
                int tileIdx = tz * EcoSpinupWorkspace.WindowMicroTileAxis + tx;
                int b5 = tileIdx * 5;
                ulong tileSeed = EcoDeterministicHash.FastMix(rowSeed ^ ((ulong)(long)mx * 0x94D049BB133111EBUL));

                Fraction maxTreeP = ws.StepTileMaxTreeEstabProb[tileIdx];
                if (maxTreeP > Fraction.Zero)
                {
                    Fraction gw0 = ws.StepGerminationWeight[b5 + 0];
                    Fraction gw1 = ws.StepGerminationWeight[b5 + 1];
                    Fraction gw2 = ws.StepGerminationWeight[b5 + 2];

                    for (int slot = 0; slot < 2 && treeCount < EcoSpinupWorkspace.MaxLiveTrees; slot++)
                    {
                        ulong h0 = EcoDeterministicHash.FastMix(unchecked(tileSeed + (ulong)slot * 0x517CC1B727220A95UL));
                        Fraction uEst = EcoDeterministicHash.Low24ToFraction(h0);
                        if (uEst >= maxTreeP) continue;

                        Fraction rxTile = EcoDeterministicHash.Slice16ToFraction(h0, 24);
                        Fraction rzTile = EcoDeterministicHash.Slice16ToFraction(h0, 40);
                        Meter wx = WorldGrid.CoordMinMeters(WorldGridLevel.L2, mx) + MicroTileSizeMeters * rxTile;
                        Meter wz = WorldGrid.CoordMinMeters(WorldGridLevel.L2, mz) + MicroTileSizeMeters * rzTile;
                        Meter rx = wx - winX0;
                        Meter rz = wz - winZ0;

                        LeafAreaIndex laiGround = SampleSunGrid(sunGrid, rx, rz - saplingShadowOffset + EcoSpinupWorkspace.SunGridZPadMeters);
                        Fraction availLight = (CanopyExtinctionRef * laiGround.Index()).Exp();

                        Fraction localGw0 = gw0;
                        Fraction localGw1 = gw1;
                        Fraction localGw2 = gw2;
                        Fraction localSat = Fraction.Zero;
                        Meter localRegolith = ws.TileRegolithDepthMeters[tileIdx];
                        if (climateSummary2mProvider is not null)
                        {
                            UnifiedCell2mClimateSummary cs = climateSummary2mProvider(wx, wz);
                            if (ExcludesTerrestrialStems(in cs) || (cs.HasObservation && cs.SnowFreeDaysFrac < MinWoodySnowFreeFrac))
                                continue;
                            EcoSiteCondition localSite = siteSampler(wx, wz);
                            if (localSite.IsFluvialChannel)
                                continue;
                            Fraction snowScale = cs.HasObservation ? (cs.SnowFreeDaysFrac / FullWoodySnowFreeFrac).Limit01() : Fraction.One;
                            localSat = ComputeEffectiveClimateSat(in cs, localSite.EquilSoilSaturationFrac);
                            Fraction effSat = (localSat - ws.StepTileLaiDrawdownFrac[tileIdx]).LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                            localRegolith = localSite.RegolithDepthMeters;
                            Meter waterTableDepth = EcohydrologySubCellState.ComputeWaterTableDepthMeters(localRegolith, effSat);
                            localGw0 = (localRegolith >= specs[0].MinSoilDepthMeters && localSite.SlopeFrac <= specs[0].MaxSlopeFrac)
                                ? ws.TileGerminationBaseWeight[b5 + 0] * EcoGuildCatalog.FeddesMoisture(in specs[0], effSat, localRegolith, waterTableDepth) * snowScale
                                : Fraction.Zero;
                            localGw1 = (localRegolith >= specs[1].MinSoilDepthMeters && localSite.SlopeFrac <= specs[1].MaxSlopeFrac)
                                ? ws.TileGerminationBaseWeight[b5 + 1] * EcoGuildCatalog.FeddesMoisture(in specs[1], effSat, localRegolith, waterTableDepth) * snowScale
                                : Fraction.Zero;
                            localGw2 = (localRegolith >= specs[2].MinSoilDepthMeters && localSite.SlopeFrac <= specs[2].MaxSlopeFrac)
                                ? ws.TileGerminationBaseWeight[b5 + 2] * EcoGuildCatalog.FeddesMoisture(in specs[2], effSat, localRegolith, waterTableDepth) * snowScale
                                : Fraction.Zero;
                        }

                        Fraction w0 = (localGw0 > Fraction.Zero && availLight >= GuildMinGerminationLightFrac[0])
                            ? localGw0 * EcoGuildCatalog.LightResponse(isShadeTolerant: true, availLight)
                            : Fraction.Zero;
                        Fraction w1 = (localGw1 > Fraction.Zero && availLight >= GuildMinGerminationLightFrac[1])
                            ? localGw1 * EcoGuildCatalog.LightResponse(isShadeTolerant: false, availLight)
                            : Fraction.Zero;
                        Fraction w2 = (localGw2 > Fraction.Zero && availLight >= GuildMinGerminationLightFrac[2])
                            ? localGw2 * EcoGuildCatalog.LightResponse(isShadeTolerant: false, availLight)
                            : Fraction.Zero;
                        Fraction wSum = w0 + w1 + w2;
                        if (wSum <= germFloor) continue;

                        Fraction pEst = Fraction.Min(Fraction.Of(0.60), Fraction.Of(0.42) * wSum);
                        if (uEst >= pEst) continue;

                        if (!IsTrunkClear(spHead, spNext, spX, spZ, spIsShrub, wx, wz, rx, rz, MinTreeSpacingSq, checkTreeOnly: true))
                            continue;

                        ulong h1 = EcoDeterministicHash.FastMix(h0 ^ 0xA5A55A5AA5A55A5AUL);
                        Fraction uSp = EcoDeterministicHash.Low24ToFraction(h1) * wSum;
                        PlantGuild g = uSp < w0
                            ? PlantGuild.SubalpineConifer
                            : (uSp < w0 + w1 ? PlantGuild.MontanePine : PlantGuild.QuakingAspen);
                        Fraction withinGuildQuantile = g == PlantGuild.SubalpineConifer
                            ? (w0 > Fraction.Zero ? (uSp / w0).Limit01() : Fraction.Zero)
                            : (g == PlantGuild.MontanePine
                                ? (w1 > Fraction.Zero ? ((uSp - w0) / w1).Limit01() : Fraction.Zero)
                                : Fraction.Zero);

                        Meter dbh = Meter.Create(0.022) + Meter.Create(0.008) * EcoDeterministicHash.Slice16ToFraction(h1, 24);
                        ref EcoSpinupWorkspace.LiveStem nt = ref ws.Trees[treeCount];
                        nt.StableId = h1;
                        nt.XMeters = wx;
                        nt.ZMeters = wz;
                        nt.DbhMeters = dbh;
                        nt.Guild = g;
                        nt.Species = TreeRecruitment.Resolve(g, worldSeed, h1, wx, wz, in ws.TileSite[tileIdx], withinGuildQuantile);
                        nt.AgeYears = WorldYears.Years(3.0);
                        nt.LocalClimateSaturationFrac = localSat;
                        nt.LocalRegolithMeters = localRegolith;
                        nt.TileIdx = (byte)tileIdx;
                        nt.LeanByte = (byte)(((h1 >> 40) & 0xFFUL) * 45UL / 256UL);
                        nt.YawByte = (byte)(h1 >> 48);
                        UpdateTreeAllometry(ws, ref nt);

                        if (spaceCount < spNext.Length)
                        {
                            int sb = SpaceBucketOf(rx, rz);
                            spX[spaceCount] = wx;
                            spZ[spaceCount] = wz;
                            spIsShrub[spaceCount] = 0;
                            spNext[spaceCount] = spHead[sb];
                            spHead[sb] = spaceCount++;
                        }
                        treeCount++;
                    }
                }

                Fraction maxShrubP = ws.StepTileMaxShrubEstabProb[tileIdx];
                if (maxShrubP > Fraction.Zero && shrubCount < EcoSpinupWorkspace.MaxLiveShrubs)
                {
                    ulong h0 = EcoDeterministicHash.FastMix(unchecked(tileSeed + 10UL * 0x517CC1B727220A95UL));
                    Fraction uEst = EcoDeterministicHash.Low24ToFraction(h0);
                    if (uEst < maxShrubP)
                    {
                        Fraction gw3 = ws.StepGerminationWeight[b5 + 3];
                        Fraction gw4 = ws.StepGerminationWeight[b5 + 4];
                        Fraction rxTile = EcoDeterministicHash.Slice16ToFraction(h0, 24);
                        Fraction rzTile = EcoDeterministicHash.Slice16ToFraction(h0, 40);
                        Meter wx = WorldGrid.CoordMinMeters(WorldGridLevel.L2, mx) + MicroTileSizeMeters * rxTile;
                        Meter wz = WorldGrid.CoordMinMeters(WorldGridLevel.L2, mz) + MicroTileSizeMeters * rzTile;
                        Meter rx = wx - winX0;
                        Meter rz = wz - winZ0;

                        LeafAreaIndex laiGround = SampleSunGrid(sunGrid, rx, rz - shrubShadowOffset + EcoSpinupWorkspace.SunGridZPadMeters);
                        Fraction availLight = (CanopyExtinctionRef * laiGround.Index()).Exp();

                        Fraction localGw3 = gw3;
                        Fraction localGw4 = gw4;
                        Fraction localShrubSat = Fraction.Zero;
                        Meter localShrubRegolith = ws.TileRegolithDepthMeters[tileIdx];
                        bool shrubBlocked = false;
                        if (climateSummary2mProvider is not null)
                        {
                            UnifiedCell2mClimateSummary cs = climateSummary2mProvider(wx, wz);
                            if (ExcludesTerrestrialStems(in cs) || (cs.HasObservation && cs.SnowFreeDaysFrac < MinWoodySnowFreeFrac))
                            {
                                shrubBlocked = true;
                            }
                            else
                            {
                                EcoSiteCondition localSite = siteSampler(wx, wz);
                                Fraction snowScale = cs.HasObservation ? (cs.SnowFreeDaysFrac / FullWoodySnowFreeFrac).Limit01() : Fraction.One;
                                localShrubSat = ComputeEffectiveClimateSat(in cs, localSite.EquilSoilSaturationFrac);
                                Fraction effSat = (localShrubSat - ws.StepTileLaiDrawdownFrac[tileIdx]).LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                                localShrubRegolith = localSite.RegolithDepthMeters;
                                Meter waterTableDepth = EcohydrologySubCellState.ComputeWaterTableDepthMeters(localShrubRegolith, effSat);
                                bool riparianChannelOk = cs.HasObservation || !localSite.IsFluvialChannel;
                                localGw3 = (riparianChannelOk && localShrubRegolith >= specs[3].MinSoilDepthMeters && localSite.SlopeFrac <= specs[3].MaxSlopeFrac)
                                    ? ws.TileGerminationBaseWeight[b5 + 3] * EcoGuildCatalog.FeddesMoisture(in specs[3], effSat, localShrubRegolith, waterTableDepth) * snowScale
                                    : Fraction.Zero;
                                localGw4 = (!localSite.IsFluvialChannel && localShrubRegolith >= specs[4].MinSoilDepthMeters && localSite.SlopeFrac <= specs[4].MaxSlopeFrac)
                                    ? ws.TileGerminationBaseWeight[b5 + 4] * EcoGuildCatalog.FeddesMoisture(in specs[4], effSat, localShrubRegolith, waterTableDepth) * snowScale
                                    : Fraction.Zero;
                            }
                        }

                        Fraction lightIntol = EcoGuildCatalog.LightResponse(isShadeTolerant: false, availLight);
                        Fraction w3 = (!shrubBlocked && localGw3 > Fraction.Zero && availLight >= GuildMinGerminationLightFrac[3]) ? localGw3 * lightIntol : Fraction.Zero;
                        Fraction w4 = (!shrubBlocked && localGw4 > Fraction.Zero && availLight >= GuildMinGerminationLightFrac[4]) ? localGw4 * lightIntol : Fraction.Zero;
                        Fraction wSum = w3 + w4;
                        Fraction pEst = Fraction.Min(Fraction.Of(0.75), Fraction.Of(0.62) * wSum);
                        if (wSum > germFloor && uEst < pEst
                            && IsTrunkClear(spHead, spNext, spX, spZ, spIsShrub, wx, wz, rx, rz, MinShrubSpacingSq, checkTreeOnly: false))
                        {
                            ulong h1 = EcoDeterministicHash.FastMix(h0 ^ 0x5A5AA5A55A5AA5A5UL);
                            PlantGuild g = (EcoDeterministicHash.Low24ToFraction(h1) * wSum) < w3
                                ? PlantGuild.RiparianShrub
                                : PlantGuild.DryShrub;

                            ref EcoSpinupWorkspace.LiveStem ns = ref ws.Shrubs[shrubCount];
                            ns.StableId = h1;
                            ns.XMeters = wx;
                            ns.ZMeters = wz;
                            ns.DbhMeters = Meter.Create(0.018);
                            ns.Guild = g;
                            ns.AgeYears = WorldYears.Years(2.0);
                            ns.LocalClimateSaturationFrac = localShrubSat;
                            ns.LocalRegolithMeters = localShrubRegolith;
                            ns.TileIdx = (byte)tileIdx;
                            ns.LeanByte = 0;
                            ns.YawByte = (byte)(h1 >> 48);
                            UpdateShrubAllometry(ws, ref ns);

                            if (spaceCount < spNext.Length)
                            {
                                int sb = SpaceBucketOf(rx, rz);
                                spX[spaceCount] = wx;
                                spZ[spaceCount] = wz;
                                spIsShrub[spaceCount] = 1;
                                spNext[spaceCount] = spHead[sb];
                                spHead[sb] = spaceCount++;
                            }
                            shrubCount++;
                        }
                    }
                }
            }
        }
    }

    private static void RunTreeGrowthAndMortality(
        EcoSpinupWorkspace ws,
        ulong worldSeed,
        int year,
        WorldYears stepYears,
        Meter winX0,
        Meter winZ0,
        int preGermTreeCount,
        bool trackSticks,
        bool hasClimate2m,
        ReadOnlySpan<Fraction> baseSurvFast,
        ReadOnlySpan<Fraction> baseSurvSlow,
        ref int treeCount,
        ref int snagCount,
        ref int logCount,
        ref int stickCount)
    {
        EcoSpinupWorkspace.LiveStem[] trees = ws.Trees;
        LeafAreaIndex[] treeLai = ws.TreeLaiAbove;
        Meter[] crowdTree = ws.CrowdTreeDbhMeters;
        Fraction[] stepGrow = ws.StepSiteGrowthFactor;
        Fraction[] stepSurvFast = ws.StepFastSurvivalProb;
        Fraction[] stepSurvSlow = ws.StepSlowSurvivalProb;
        Fraction[] stepRootAnch = ws.StepRootAnchorageFactor;
        Meter[] tileDMax = ws.TileMaxDbhMeters;
        Fraction[] tileB2 = ws.TileB2;
        Fraction[] tileB3 = ws.TileB3;
        Fraction[] tileInvDH = ws.TileInvMaxDbhHeightPerM2;
        SpeedMps[] tileGust = ws.TileGustWindSpeedMps;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        Fraction stepYrVal = stepYears.Years();
        Fraction maxSizeRatio = Fraction.Of(0.995);
        Fraction denomBase = Fraction.Of(2.74);
        Fraction four = Fraction.Of(4.0);
        ulong yearKey = EcoDeterministicHash.FastMix(worldSeed ^ 0xDEAD0001UL ^ ((ulong)(uint)year * 0x9E3779B97F4A7C15UL));

        int writeTree = 0;
        for (int i = 0; i < preGermTreeCount; i++)
        {
            ref EcoSpinupWorkspace.LiveStem t = ref trees[i];
            int g = (int)t.Guild;
            int tileIdx = t.TileIdx;

            Fraction availLight = (CanopyExtinctionRef * treeLai[i].Index()).Exp();
            Fraction lightResp = EcoGuildCatalog.LightResponse(GuildTreeIsShadeTolerant[g], availLight);
            Fraction fSite;
            Fraction stemSurvFast;
            Fraction stemSurvSlow;
            Fraction localEffSat;
            if (hasClimate2m)
            {
                Meter localReg = t.LocalRegolithMeters;
                localEffSat = (t.LocalClimateSaturationFrac - ws.StepTileLaiDrawdownFrac[tileIdx]).LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                Meter waterTableDepth = EcohydrologySubCellState.ComputeWaterTableDepthMeters(localReg, localEffSat);
                Fraction moistureResp = EcoGuildCatalog.FeddesMoisture(in specs[g], localEffSat, localReg, waterTableDepth);
                fSite = ws.TileThermalResponseFrac[tileIdx * 5 + g] * moistureResp;
                Fraction droughtMul = ComputeTreeDroughtSurvivalMultiplier(moistureResp, stepYrVal);
                stemSurvFast = baseSurvFast[g] * droughtMul;
                stemSurvSlow = baseSurvSlow[g] * droughtMul;
            }
            else
            {
                localEffSat = ws.TileEquilibriumSoilSaturationFrac[tileIdx];
                fSite = stepGrow[tileIdx * 5 + g];
                stemSurvFast = stepSurvFast[tileIdx * 5 + g];
                stemSurvSlow = stepSurvSlow[tileIdx * 5 + g];
            }

            Fraction hegyiCi = SampleHegyiPadded(crowdTree, t.XMeters - winX0, t.ZMeters - winZ0, t.DbhMeters);
            Fraction crowdingResp = (-GuildCrowdingGamma[g] * hegyiCi).Exp();

            int tg = tileIdx * 3 + g;
            Meter dMaxEff = tileDMax[tg];
            Fraction b2 = tileB2[tg];
            Fraction b3 = tileB3[tg];
            Fraction dVal = t.DbhMeters.Meters();
            Fraction sizeRatio = Fraction.Min(maxSizeRatio, (dVal * t.HeightMeters.Meters()) * tileInvDH[tg]);
            Fraction denom = Fraction.Max(Fraction.One, denomBase + Three * b2 * dVal - four * b3 * dVal * dVal);
            GrowthRateMetersPerYear dbhGrowthRate = GuildTreeGrowthG[g]
                * Fraction.Max(Fraction.Zero, (dVal * (Fraction.One - sizeRatio) / denom) * lightResp * fSite * crowdingResp);

            t.DbhMeters = Meter.Min(dMaxEff, t.DbhMeters + dbhGrowthRate * stepYears);
            t.AgeYears = t.AgeYears + stepYears;
            UpdateTreeAllometry(ws, ref t);

            ulong hMort = EcoDeterministicHash.FastMix(t.StableId ^ yearKey);
            Fraction uStand = EcoDeterministicHash.Low24ToFraction(hMort);

            // Gardiner (2000) 1st-power H root-plate overturning windthrow check (uses shared critical wind helper & strict > 0.78 guard)
            if (t.HeightMeters >= EcohydrologyField.LiveWindthrowMinHeightMeters
                && tileGust[tileIdx] > WindthrowActiveGustFloorMps)
            {
                Fraction rootAnchorageFactor = hasClimate2m
                    ? ComputeRootAnchorageFactor(t.LocalRegolithMeters, localEffSat)
                    : stepRootAnch[tileIdx];
                SpeedMps uCrit = EcohydrologyField.ComputeLiveTreeCriticalWindSpeedMps(
                    t.DbhMeters, t.HeightMeters, t.LeafAreaM2, rootAnchorageFactor);
                Fraction windRatio = tileGust[tileIdx] / uCrit;
                if (windRatio > Fraction.Of(0.78))
                {
                    Fraction windExceedanceFrac = windRatio - Fraction.Of(0.78);
                    Fraction pWindthrow = Fraction.Min(
                        Fraction.Of(0.35),
                        Fraction.Of(0.12) * windExceedanceFrac * windExceedanceFrac * (stepYrVal / Fraction.Of(5.0)));
                    Fraction uMort = EcoDeterministicHash.Low24ToFraction(hMort >> 24);
                    if (uMort < pWindthrow)
                    {
                        if (logCount < EcoSpinupWorkspace.MaxLogs && t.DbhMeters >= EcohydrologyField.MinLogDbhMeters)
                        {
                            ref readonly EcoGuildSpec sp = ref specs[g];
                            MassKg woodyKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, t.DbhMeters);
                            AngleRad fallYawRadians = EcohydrologyField.ComputeWindthrowFallYawRadians(
                                t.StableId, hMort, ws.FallYawRadians(tileIdx, hMort));
                            EcoFallenLog fallen = EcohydrologyField.CreateWindthrowLog(
                                t.StableId, t.Guild, t.XMeters, t.ZMeters,
                                t.DbhMeters, t.HeightMeters, woodyKg, fallYawRadians);
                            fallen.Species = t.Species;
                            fallen.AgeAtDeathYears = t.AgeYears;
                            fallen.StemAtDeath = EcoStemAtDeath.Capture(in t, ws.DeadwoodStepStartWorldTimeSeconds);
                            fallen.FallWorldTimeSeconds = ws.DeadwoodStepStartWorldTimeSeconds;
                            ws.Logs[logCount++] = fallen;

                            if (trackSticks)
                            {
                                Fraction slashSat = hasClimate2m ? t.LocalClimateSaturationFrac : ws.TileEquilibriumSoilSaturationFrac[tileIdx];
                                EcohydrologyField.AppendImpactSlashSticks(
                                    worldSeed, in fallen, year, slashSat,
                                    ws.Sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks);
                            }
                        }
                        continue;
                    }
                }
            }

            bool isSuppressed = (lightResp * crowdingResp) < Fraction.Of(0.40) && t.DbhMeters < dMaxEff * Fraction.Of(0.60);
            Fraction pSurvive = isSuppressed && dbhGrowthRate < SlowGrowthThresholdMetersPerYear
                ? stemSurvSlow
                : stemSurvFast;
            if (uStand > pSurvive)
            {
                if (snagCount < EcoSpinupWorkspace.MaxSnags && t.DbhMeters >= EcohydrologyField.MinSnagDbhMeters)
                {
                    ref readonly EcoGuildSpec sp = ref specs[g];
                    WorldYears snagLife = EcohydrologyField.ComputeSnagMaxLifeYears(t.Guild, t.StableId, t.DbhMeters);
                    ws.Snags[snagCount++] = new EcoSpinupWorkspace.SnagEntry
                    {
                        StableId = t.StableId,
                        XMeters = t.XMeters,
                        ZMeters = t.ZMeters,
                        DbhMeters = t.DbhMeters,
                        HeightMeters = Meter.Max(Meter.Create(2.0), t.HeightMeters * EcohydrologyField.ComputeSnagBrokenTopHeightFrac(t.StableId)),
                        CrownRadiusMeters = t.CrownRadiusMeters * Fraction.Of(0.65),
                        WoodyBiomassKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, t.DbhMeters) * Fraction.Of(0.80),
                        AgeYears = t.AgeYears,
                        YearsSinceDeath = WorldYears.Zero,
                        StemAtDeath = EcoStemAtDeath.Capture(in t, ws.DeadwoodStepStartWorldTimeSeconds),
                        MaxSnagLifeYears = snagLife,
                        LocalClimateSaturationFrac = t.LocalClimateSaturationFrac,
                        LocalRegolithMeters = t.LocalRegolithMeters,
                        Guild = t.Guild,
                        Species = t.Species,
                        LeanByte = (byte)Math.Min(255, t.LeanByte + 25),
                        YawByte = t.YawByte,
                        TileIdx = t.TileIdx,
                        DamageFlags = 0,
                    };
                }
                continue;
            }

            if (writeTree != i) trees[writeTree] = t;
            writeTree++;
        }

        if (writeTree != preGermTreeCount)
        {
            for (int i = preGermTreeCount; i < treeCount; i++)
                trees[writeTree++] = trees[i];
        }
        else
        {
            writeTree = treeCount;
        }
        treeCount = writeTree;
    }

    /// <summary>
    /// Shared per-18 m micro-tile convective cloud-to-ground lightning strike pass during 300-year spin-up
    /// (Lopez &amp; Holle 1986; Eriksson 1987 / IEC 62305 h^2 electrogeometric attraction; Berger et al. 1975).
    /// Keyed strictly by global micro-tile (mx, mz, year) for exact cross-seam invariance.
    /// </summary>
    private static void RunTileLightningStrikes(
        EcoSpinupWorkspace ws,
        ulong worldSeed,
        int year,
        WorldYears stepYears,
        WorldTimeSeconds wyStart,
        int tileX0,
        int tileZ0,
        bool trackSticks,
        bool trackRecentStumps,
        bool hasClimate2m,
        ref int treeCount,
        ref int snagCount,
        ref int logCount,
        ref int stickCount,
        ref int stumpCount)
    {
        if (treeCount == 0 && snagCount == 0)
            return;

        Fraction microTileAreaKm2 = WorldGrid.L2AreaM2.SquareMeters() / Fraction.Of(1_000_000.0);
        Fraction stepYrVal = stepYears.Years();
        EcoSpinupWorkspace.LiveStem[] trees = ws.Trees;
        EcoSpinupWorkspace.SnagEntry[] snags = ws.Snags;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        Span<int> candIndices = stackalloc int[EcoSpinupWorkspace.MaxLiveTrees + EcoSpinupWorkspace.MaxSnags];
        Span<bool> candIsSnag = stackalloc bool[EcoSpinupWorkspace.MaxLiveTrees + EcoSpinupWorkspace.MaxSnags];
        Span<Fraction> candWeights = stackalloc Fraction[EcoSpinupWorkspace.MaxLiveTrees + EcoSpinupWorkspace.MaxSnags];

        for (int tz = 0; tz < EcoSpinupWorkspace.WindowMicroTileAxis; tz++)
        {
            int mz = tileZ0 + tz;
            for (int tx = 0; tx < EcoSpinupWorkspace.WindowMicroTileAxis; tx++)
            {
                int mx = tileX0 + tx;
                int tileIdx = tz * EcoSpinupWorkspace.WindowMicroTileAxis + tx;
                Fraction annualFlashesKm2 = EcohydrologyField.ComputeAnnualCloudToGroundFlashesPerKm2PerYear(in ws.TileSite[tileIdx]).PerKm2PerYear();
                Fraction lambda = annualFlashesKm2 * microTileAreaKm2 * stepYrVal;
                Fraction pStrike = Fraction.One - (-lambda).Exp();

                ulong hStrike = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647001UL, mx, mz, year, 0);
                if (EcoDeterministicHash.Low24ToFraction(hStrike) >= pStrike)
                    continue;

                // Gather candidates in this 18 m micro-tile and sum heights directly in Meter
                Meter heightSum = Meter.Zero;
                int candCount = 0;
                for (int i = 0; i < treeCount; i++)
                {
                    if (trees[i].TileIdx == tileIdx)
                    {
                        heightSum = heightSum + trees[i].HeightMeters;
                        candIndices[candCount] = i;
                        candIsSnag[candCount] = false;
                        candCount++;
                    }
                }
                for (int i = 0; i < snagCount; i++)
                {
                    if (snags[i].TileIdx == tileIdx)
                    {
                        heightSum = heightSum + snags[i].HeightMeters;
                        candIndices[candCount] = i;
                        candIsSnag[candCount] = true;
                        candCount++;
                    }
                }
                if (candCount == 0)
                    continue;

                Meter canopyMeanH = heightSum / Fraction.Of(candCount);
                Fraction totalWeight = Fraction.Zero;
                for (int c = 0; c < candCount; c++)
                {
                    Meter h = candIsSnag[c] ? snags[candIndices[c]].HeightMeters : trees[candIndices[c]].HeightMeters;
                    Fraction w = EcohydrologyField.ComputeTreeAttractiveWeight(h, canopyMeanH);
                    candWeights[c] = w;
                    totalWeight = totalWeight + w;
                }
                if (totalWeight <= Fraction.Zero)
                    continue;

                ulong hPick = EcoDeterministicHash.FastMix(hStrike ^ 0x11647002UL);
                Fraction uPick = EcoDeterministicHash.ToUnitFraction(hPick) * totalWeight;
                CurrentKiloAmps peakCurrentKiloAmps = EcohydrologyField.SampleLightningPeakCurrentKiloAmps(hPick);
                bool explosiveShatter = peakCurrentKiloAmps >= EcohydrologyField.LightningExplosiveCurrentKiloAmps;

                Fraction accum = Fraction.Zero;
                int chosenCand = candCount - 1;
                for (int c = 0; c < candCount; c++)
                {
                    accum = accum + candWeights[c];
                    if (uPick <= accum)
                    {
                        chosenCand = c;
                        break;
                    }
                }

                int chosenIdx = candIndices[chosenCand];
                if (!candIsSnag[chosenCand])
                {
                    EcoSpinupWorkspace.LiveStem t = trees[chosenIdx];
                    for (int k = chosenIdx + 1; k < treeCount; k++)
                        trees[k - 1] = trees[k];
                    treeCount--;

                    ref readonly EcoGuildSpec sp = ref specs[(int)t.Guild];
                    MassKg woodyKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, t.DbhMeters);

                    if (explosiveShatter)
                    {
                        if (logCount < EcoSpinupWorkspace.MaxLogs && t.DbhMeters >= EcohydrologyField.MinLogDbhMeters)
                        {
                            EcoFallenLog fallen = EcohydrologyField.CreateLightningFallLog(
                                t.StableId, t.Guild, t.XMeters, t.ZMeters,
                                t.DbhMeters, t.HeightMeters, woodyKg,
                                isLiveGreenWood: true, EcohydrologyField.ComputeLightningFallYawRadians(t.StableId, hPick));
                            fallen.Species = t.Species;
                            fallen.AgeAtDeathYears = t.AgeYears;
                            fallen.StemAtDeath = EcoStemAtDeath.Capture(in t, ws.DeadwoodStepStartWorldTimeSeconds);
                            fallen.FallWorldTimeSeconds = ws.DeadwoodStepStartWorldTimeSeconds;
                            ws.Logs[logCount++] = fallen;
                            if (trackRecentStumps && stumpCount < EcoSpinupWorkspace.MaxStumps)
                            {
                                WorldSeconds ageSec = wyStart - ws.DeadwoodStepStartWorldTimeSeconds;
                                Fraction ageYr = Fraction.Max(Fraction.Of(0.5), ageSec.Seconds() / Fraction.Of(365.0 * 86400.0));
                                Fraction rootDecay = (Fraction.One - (-ageYr / Fraction.Of(4.0)).Exp()).Limit01();
                                ws.Stumps[stumpCount++] = new EcoStump
                                {
                                    StableId = EcoDeterministicHash.Mix64(t.StableId ^ 0x11647571UL),
                                    SourceTreeStableId = t.StableId,
                                    FelledAtWorldTime = ws.DeadwoodStepStartWorldTimeSeconds,
                                    XMeters = t.XMeters,
                                    ZMeters = t.ZMeters,
                                    DbhMeters = t.DbhMeters,
                                    Guild = t.Guild,
                                    Species = t.Species,
                                    AgeAtDeathYears = t.AgeYears,
                                    RootDecayByte = EcoDeterministicHash.FractionToByte(rootDecay),
                                    StumpFlags = 1, // jagged lightning-split stump
                                };
                            }
                            if (trackSticks)
                            {
                                Fraction slashSat = hasClimate2m ? t.LocalClimateSaturationFrac : ws.TileEquilibriumSoilSaturationFrac[tileIdx];
                                EcohydrologyField.AppendImpactSlashSticks(
                                    worldSeed, in fallen, year, slashSat,
                                    ws.Sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks,
                                    stickCountOverride: 6, initialMoistureOverride: EcohydrologyField.GreenWoodInitialMoistureFrac);
                            }
                        }
                    }
                    else if (snagCount < EcoSpinupWorkspace.MaxSnags && t.DbhMeters >= EcohydrologyField.MinSnagDbhMeters)
                    {
                        Meter snagHeightMeters = Meter.Max(Meter.Create(2.0), t.HeightMeters * Fraction.Of(0.95));
                        Meter snagCrownMeters = t.CrownRadiusMeters * Fraction.Of(0.60);
                        ws.Snags[snagCount++] = new EcoSpinupWorkspace.SnagEntry
                        {
                            StableId = t.StableId,
                            XMeters = t.XMeters,
                            ZMeters = t.ZMeters,
                            DbhMeters = t.DbhMeters,
                            HeightMeters = snagHeightMeters,
                            CrownRadiusMeters = snagCrownMeters,
                            WoodyBiomassKg = woodyKg * Fraction.Of(0.85),
                            AgeYears = t.AgeYears,
                            YearsSinceDeath = WorldYears.Zero,
                            StemAtDeath = EcoStemAtDeath.Capture(in t, ws.DeadwoodStepStartWorldTimeSeconds),
                            MaxSnagLifeYears = EcohydrologyField.ComputeSnagMaxLifeYears(t.Guild, t.StableId, t.DbhMeters),
                            LocalClimateSaturationFrac = t.LocalClimateSaturationFrac,
                            LocalRegolithMeters = t.LocalRegolithMeters,
                            Guild = t.Guild,
                            Species = t.Species,
                            LeanByte = (byte)Math.Min(255, t.LeanByte + 20),
                            YawByte = t.YawByte,
                            TileIdx = t.TileIdx,
                            DamageFlags = 1,
                        };
                        if (trackSticks)
                        {
                            EcohydrologyField.AppendRadialBlastSticks(
                                worldSeed, t.StableId, t.Guild,
                                t.XMeters, t.ZMeters, snagCrownMeters,
                                hPick, year, ws.Sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks);
                        }
                    }
                }
                else
                {
                    EcoSpinupWorkspace.SnagEntry sn = snags[chosenIdx];
                    for (int k = chosenIdx + 1; k < snagCount; k++)
                        snags[k - 1] = snags[k];
                    snagCount--;

                    if (logCount < EcoSpinupWorkspace.MaxLogs && sn.DbhMeters >= EcohydrologyField.MinLogDbhMeters)
                    {
                        EcoFallenLog fallen = EcohydrologyField.CreateLightningFallLog(
                            sn.StableId, sn.Guild, sn.XMeters, sn.ZMeters,
                            sn.DbhMeters, sn.HeightMeters, sn.WoodyBiomassKg,
                            isLiveGreenWood: false, EcohydrologyField.ComputeLightningFallYawRadians(sn.StableId, hPick));
                        fallen.Species = sn.Species;
                        fallen.AgeAtDeathYears = sn.AgeYears;
                        fallen.StemAtDeath = sn.StemAtDeath;
                        fallen.FallWorldTimeSeconds = ws.DeadwoodStepStartWorldTimeSeconds;
                        ws.Logs[logCount++] = fallen;
                        if (trackSticks)
                        {
                            Fraction slashSat = hasClimate2m ? sn.LocalClimateSaturationFrac : ws.TileEquilibriumSoilSaturationFrac[tileIdx];
                            EcohydrologyField.AppendImpactSlashSticks(
                                worldSeed, in fallen, year, slashSat,
                                ws.Sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks,
                                stickCountOverride: 6, initialMoistureOverride: EcohydrologyField.SeasonedSnagMoistureFrac);
                        }
                    }
                }
            }
        }
    }

    private static void RunShrubGrowthAndMortality(
        EcoSpinupWorkspace ws,
        ulong stepKey,
        WorldYears stepYears,
        Meter winX0,
        Meter winZ0,
        int preGermShrubCount,
        bool hasClimate2m,
        ReadOnlySpan<Fraction> baseSurvFast,
        ReadOnlySpan<Fraction> baseSurvSlow,
        ref int shrubCount)
    {
        EcoSpinupWorkspace.LiveStem[] shrubs = ws.Shrubs;
        LeafAreaIndex[] shrubLai = ws.ShrubLaiAbove;
        Meter[] crowdAll = ws.CrowdAllDbhMeters;
        Fraction stepYrVal = stepYears.Years();
        Fraction shrubDryMul = (Fraction.Of(-0.15) * stepYrVal).Exp();
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        int writeShrub = 0;
        for (int i = 0; i < preGermShrubCount; i++)
        {
            ref EcoSpinupWorkspace.LiveStem s = ref shrubs[i];
            int g = (int)s.Guild;
            int tileIdx = s.TileIdx;

            Fraction availLight = (CanopyExtinctionRef * shrubLai[i].Index()).Exp();
            Fraction lightResp = EcoGuildCatalog.LightResponse(isShadeTolerant: false, availLight);
            Fraction fSite;
            Fraction shrubSurvFast;
            Fraction shrubSurvSlow;
            if (hasClimate2m)
            {
                Meter localReg = s.LocalRegolithMeters;
                Fraction effSat = (s.LocalClimateSaturationFrac - ws.StepTileLaiDrawdownFrac[tileIdx]).LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                Meter waterTableDepth = EcohydrologySubCellState.ComputeWaterTableDepthMeters(localReg, effSat);
                Fraction moistureResp = EcoGuildCatalog.FeddesMoisture(in specs[g], effSat, localReg, waterTableDepth);
                fSite = ws.TileThermalResponseFrac[tileIdx * 5 + g] * moistureResp;
                Fraction dryMul = moistureResp >= Fraction.Of(0.12) ? Fraction.One : shrubDryMul;
                shrubSurvFast = baseSurvFast[g] * dryMul;
                shrubSurvSlow = baseSurvSlow[g] * dryMul;
            }
            else
            {
                fSite = ws.StepSiteGrowthFactor[tileIdx * 5 + g];
                shrubSurvFast = ws.StepFastSurvivalProb[tileIdx * 5 + g];
                shrubSurvSlow = ws.StepSlowSurvivalProb[tileIdx * 5 + g];
            }

            Fraction hegyiCi = SampleHegyiPadded(crowdAll, s.XMeters - winX0, s.ZMeters - winZ0, s.DbhMeters);
            Fraction crowdingResp = (-GuildCrowdingGamma[g] * hegyiCi).Exp();

            GrowthRateMetersPerYear shrubGrowthRate = ShrubMaxRadialGrowthMetersPerYear
                * Fraction.Max(Fraction.Zero, (Fraction.One - s.DbhMeters / GuildDMax[g]) * lightResp * fSite * crowdingResp);
            s.DbhMeters = Meter.Min(GuildDMax[g], s.DbhMeters + shrubGrowthRate * stepYears);
            s.AgeYears = s.AgeYears + stepYears;
            UpdateShrubAllometry(ws, ref s);

            Fraction pSurv = shrubGrowthRate < ShrubSlowGrowthThresholdMetersPerYear
                ? shrubSurvSlow
                : shrubSurvFast;
            Fraction u = EcoDeterministicHash.Low24ToFraction(EcoDeterministicHash.FastMix(s.StableId ^ stepKey));
            if (u <= pSurv)
                shrubs[writeShrub++] = s;
        }
        for (int i = preGermShrubCount; i < shrubCount; i++)
            shrubs[writeShrub++] = shrubs[i];
        shrubCount = writeShrub;
    }

    private static void RunSnagToppling(
        EcoSpinupWorkspace ws,
        ulong worldSeed,
        int year,
        ulong stepKey,
        WorldYears stepYears,
        bool trackSticks,
        bool hasClimate2m,
        ref int snagCount,
        ref int logCount,
        ref int stickCount)
    {
        EcoSpinupWorkspace.SnagEntry[] snags = ws.Snags;
        EcoFallenLog[] logs = ws.Logs;
        int writeSnag = 0;
        for (int i = 0; i < snagCount; i++)
        {
            ref EcoSpinupWorkspace.SnagEntry sn = ref snags[i];
            sn.YearsSinceDeath = sn.YearsSinceDeath + stepYears;
            int tileIdx = sn.TileIdx;
            Fraction snagAnchorageFactor = ws.StepRootAnchorageFactor[tileIdx];
            if (hasClimate2m)
            {
                Fraction snagEffSat = (sn.LocalClimateSaturationFrac - ws.StepTileLaiDrawdownFrac[tileIdx])
                    .LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                snagAnchorageFactor = ComputeRootAnchorageFactor(sn.LocalRegolithMeters, snagEffSat);
            }

            bool toppled = EcohydrologyField.EvaluateSnagToppling(
                worldSeed, sn.StableId, year,
                sn.DbhMeters, sn.HeightMeters, sn.Guild,
                sn.YearsSinceDeath, sn.MaxSnagLifeYears,
                snagAnchorageFactor, ws.TileGustWindSpeedMps[tileIdx], stepYears);
            if (toppled)
            {
                if (logCount < EcoSpinupWorkspace.MaxLogs && sn.DbhMeters >= EcohydrologyField.MinLogDbhMeters)
                {
                    EcoFallenLog fallen = EcohydrologyField.CreateSnagFallLog(
                        sn.StableId, sn.Guild, sn.XMeters, sn.ZMeters,
                        sn.DbhMeters, sn.HeightMeters, sn.WoodyBiomassKg,
                        ws.FallYawRadians(tileIdx, sn.StableId ^ stepKey),
                        eventSeed: stepKey);
                    fallen.Species = sn.Species;
                    fallen.AgeAtDeathYears = sn.AgeYears;
                    fallen.StemAtDeath = sn.StemAtDeath;
                    fallen.FallWorldTimeSeconds = ws.DeadwoodStepStartWorldTimeSeconds;
                    logs[logCount++] = fallen;

                    if (trackSticks)
                    {
                        Fraction slashSat = hasClimate2m ? sn.LocalClimateSaturationFrac : ws.TileEquilibriumSoilSaturationFrac[tileIdx];
                        EcohydrologyField.AppendImpactSlashSticks(
                            worldSeed, in fallen, year, slashSat,
                            ws.Sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks);
                    }
                }
            }
            else
            {
                snags[writeSnag++] = sn;
            }
        }
        snagCount = writeSnag;
    }

    private static void RunLogDecay(
        EcoSpinupWorkspace ws,
        WorldYears stepYears,
        int preStepLogCount,
        ref int logCount)
    {
        // Shared Harmon et al. (1986) diameter-scaled log decay + multi-year spin-up seasoning.
        // Fresh logs created during this cohort step (i >= preStepLogCount) are not aged during their creation step.
        EcoFallenLog[] logs = ws.Logs;
        int existingDecayCount = Math.Min(preStepLogCount, logCount);
        int writeLog = 0;
        for (int i = 0; i < existingDecayCount; i++)
        {
            ref EcoFallenLog lg = ref logs[i];
            if (EcohydrologyField.TryAdvanceLogDecay(ref lg, stepYears, out _))
            {
                int tileIdx = TileIndexOfPosition(ws, lg.XMeters, lg.ZMeters);
                EcohydrologyField.SeasonLogForSpinupStep(ref lg, stepYears, ws.TileEquilibriumSoilSaturationFrac[tileIdx]);
                logs[writeLog++] = lg;
            }
        }
        for (int i = existingDecayCount; i < logCount; i++)
            logs[writeLog++] = logs[i];
        logCount = writeLog;
    }

    private static void RunStickDecayAndShedding(
        EcoSpinupWorkspace ws,
        ulong worldSeed,
        int year,
        WorldYears stepYears,
        int preStepStickCount,
        int liveTreeCount,
        int snagCount,
        bool hasClimate2m,
        ref int stickCount)
    {
        // Fallen sticks (EcoStick) equilibrium shedding & Harmon decay over final 30-year window.
        // Fresh creation-step impact slash and radial blast sticks (i >= preStepStickCount) skip this step's decay pass.
        EcoStick[] sticks = ws.Sticks;
        int existingDecayCount = Math.Min(preStepStickCount, stickCount);
        int writeStick = 0;
        for (int i = 0; i < existingDecayCount; i++)
        {
            ref EcoStick st = ref sticks[i];
            if (EcohydrologyField.TryAdvanceStickDecay(ref st, stepYears))
                sticks[writeStick++] = st;
        }
        for (int i = existingDecayCount; i < stickCount; i++)
            sticks[writeStick++] = sticks[i];
        stickCount = writeStick;

        // Poisson canopy & snag branch shedding weighted by seasonal wind-storm and winter snow-load duty cycles
        EcoSpinupWorkspace.LiveStem[] trees = ws.Trees;
        for (int i = 0; i < liveTreeCount && stickCount < EcoSpinupWorkspace.MaxSticks; i++)
        {
            ref readonly EcoSpinupWorkspace.LiveStem t = ref trees[i];
            if (t.HeightMeters < Meter.Create(3.0)) continue;
            int tileIdx = t.TileIdx;
            Meter typicalWinterCanopySwe = t.Guild == PlantGuild.QuakingAspen ? Meter.Create(0.002) : Meter.Create(0.015);
            Fraction stickSat = hasClimate2m ? t.LocalClimateSaturationFrac : ws.TileEquilibriumSoilSaturationFrac[tileIdx];
            EcohydrologyField.AppendShedCanopySticks(
                worldSeed, t.StableId, year, isSnag: false, t.Guild,
                t.XMeters, t.ZMeters, t.CrownRadiusMeters,
                ws.TileGustWindSpeedMps[tileIdx], ws.TileSite[tileIdx].PrevailingWindYawRad,
                typicalWinterCanopySwe, stickSat, stepYears,
                sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks,
                windStormDutyFrac: SpinupWindStormDutyFrac,
                snowLoadDutyFrac: SpinupWinterSnowDutyFrac);
        }

        EcoSpinupWorkspace.SnagEntry[] snags = ws.Snags;
        for (int i = 0; i < snagCount && stickCount < EcoSpinupWorkspace.MaxSticks; i++)
        {
            ref readonly EcoSpinupWorkspace.SnagEntry sn = ref snags[i];
            int tileIdx = sn.TileIdx;
            Fraction stickSat = hasClimate2m ? sn.LocalClimateSaturationFrac : ws.TileEquilibriumSoilSaturationFrac[tileIdx];
            EcohydrologyField.AppendShedCanopySticks(
                worldSeed, sn.StableId, year, isSnag: true, sn.Guild,
                sn.XMeters, sn.ZMeters, sn.CrownRadiusMeters,
                ws.TileGustWindSpeedMps[tileIdx], ws.TileSite[tileIdx].PrevailingWindYawRad,
                Meter.Zero, stickSat, stepYears,
                sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks,
                windStormDutyFrac: SpinupWindStormDutyFrac,
                snowLoadDutyFrac: Fraction.Zero);
        }
    }

    private static int TileIndexOfPosition(EcoSpinupWorkspace ws, Meter xMeters, Meter zMeters)
    {
        Meter originX = ws.TileCenterXMeters[0] - MicroTileSizeMeters * Half;
        Meter originZ = ws.TileCenterZMeters[0] - MicroTileSizeMeters * Half;
        int tx = Math.Clamp(((xMeters - originX) / MicroTileSizeMeters).FloorToInt(), 0, EcoSpinupWorkspace.WindowMicroTileAxis - 1);
        int tz = Math.Clamp(((zMeters - originZ) / MicroTileSizeMeters).FloorToInt(), 0, EcoSpinupWorkspace.WindowMicroTileAxis - 1);
        return tz * EcoSpinupWorkspace.WindowMicroTileAxis + tx;
    }

    private static EcohydrologySubCellState CommitCoreCell(
        EcoSpinupWorkspace ws,
        int subX,
        int subZ,
        Meter cx0,
        Meter cz0,
        Meter cx1,
        Meter cz1,
        int treeCount,
        int shrubCount,
        int snagCount,
        int logCount,
        int stickCount,
        int stumpCount,
        in EcoSiteCondition coreSite,
        DegreeDaysC coreMeanGdd,
        WorldTimeSeconds wyStart)
    {
        Meter coreMeanRegolith = coreSite.RegolithDepthMeters;
        Fraction coreMeanSat = coreSite.EquilSoilSaturationFrac;
        Fraction coreMeanSlope = coreSite.SlopeFrac;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        // Evaluate PassesSeamTrunkTieBreak once per near-seam stem using stackalloc keep masks.
        Span<bool> treeKeep = stackalloc bool[treeCount];
        int coreTrees = 0;
        for (int i = 0; i < treeCount; i++)
        {
            ref readonly EcoSpinupWorkspace.LiveStem t = ref ws.Trees[i];
            if (InCore(t.XMeters, t.ZMeters, cx0, cz0, cx1, cz1)
                && PassesSeamTrunkTieBreak(ws, treeCount, snagCount, t.StableId, t.XMeters, t.ZMeters, cx0, cz0, cx1, cz1))
            {
                treeKeep[i] = true;
                coreTrees++;
            }
        }

        Span<bool> snagKeep = stackalloc bool[snagCount];
        int coreSnags = 0;
        for (int i = 0; i < snagCount; i++)
        {
            ref readonly EcoSpinupWorkspace.SnagEntry sn = ref ws.Snags[i];
            if (InCore(sn.XMeters, sn.ZMeters, cx0, cz0, cx1, cz1)
                && PassesSeamTrunkTieBreak(ws, treeCount, snagCount, sn.StableId, sn.XMeters, sn.ZMeters, cx0, cz0, cx1, cz1))
            {
                snagKeep[i] = true;
                coreSnags++;
            }
        }

        EcoTree[] committedTrees = new EcoTree[coreTrees + coreSnags];
        int outIdx = 0;
        for (int i = 0; i < treeCount; i++)
        {
            if (!treeKeep[i]) continue;
            ref readonly EcoSpinupWorkspace.LiveStem t = ref ws.Trees[i];
            ref readonly EcoGuildSpec sp = ref specs[(int)t.Guild];
            committedTrees[outIdx++] = new EcoTree
            {
                StableId = t.StableId,
                XMeters = t.XMeters,
                ZMeters = t.ZMeters,
                DbhMeters = t.DbhMeters,
                HeightMeters = t.HeightMeters,
                CrownRadiusMeters = t.CrownRadiusMeters,
                LeafAreaM2 = t.LeafAreaM2,
                WoodyBiomassKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, t.DbhMeters),
                AgeYears = t.AgeYears,
                YearsSinceDeath = WorldYears.Zero,
                DeadnessFrac = Fraction.Zero,
                Guild = t.Guild,
                Species = t.Species,
                LeanByte = t.LeanByte,
                YawByte = t.YawByte,
            };
        }
        for (int i = 0; i < snagCount; i++)
        {
            if (!snagKeep[i]) continue;
            ref readonly EcoSpinupWorkspace.SnagEntry sn = ref ws.Snags[i];
            committedTrees[outIdx++] = new EcoTree
            {
                StableId = sn.StableId,
                XMeters = sn.XMeters,
                ZMeters = sn.ZMeters,
                DbhMeters = sn.DbhMeters,
                HeightMeters = sn.HeightMeters,
                CrownRadiusMeters = sn.CrownRadiusMeters,
                LeafAreaM2 = AreaM2.Zero,
                WoodyBiomassKg = sn.WoodyBiomassKg,
                AgeYears = sn.AgeYears,
                YearsSinceDeath = sn.YearsSinceDeath,
                StemAtDeath = sn.StemAtDeath,
                DeadnessFrac = Fraction.One,
                Guild = sn.Guild,
                Species = sn.Species,
                LeanByte = sn.LeanByte,
                YawByte = sn.YawByte,
                DamageFlags = sn.DamageFlags,
            };
        }
        if (committedTrees.Length > 1)
            Array.Sort(committedTrees, TreeIdComparison);

        int coreShrubs = 0;
        for (int i = 0; i < shrubCount; i++)
            if (InCore(ws.Shrubs[i].XMeters, ws.Shrubs[i].ZMeters, cx0, cz0, cx1, cz1)) coreShrubs++;
        EcoShrubPatch[] committedShrubs = coreShrubs == 0 ? Array.Empty<EcoShrubPatch>() : new EcoShrubPatch[coreShrubs];
        outIdx = 0;
        for (int i = 0; i < shrubCount; i++)
        {
            ref readonly EcoSpinupWorkspace.LiveStem s = ref ws.Shrubs[i];
            if (!InCore(s.XMeters, s.ZMeters, cx0, cz0, cx1, cz1)) continue;
            committedShrubs[outIdx++] = new EcoShrubPatch
            {
                StableId = s.StableId,
                XMeters = s.XMeters,
                ZMeters = s.ZMeters,
                CrownRadiusMeters = s.CrownRadiusMeters,
                HeightMeters = s.HeightMeters,
                LeafAreaM2 = s.LeafAreaM2,
                AgeYears = s.AgeYears,
                Guild = s.Guild,
                DeadnessByte = 0,
            };
        }
        if (committedShrubs.Length > 1)
            Array.Sort(committedShrubs, ShrubIdComparison);

        EcoFallenLog[] committedLogs = FilterCoreAndSort(
            ws.Logs, logCount, static l => (l.XMeters, l.ZMeters), cx0, cz0, cx1, cz1, LogIdComparison);
        EcoStick[] committedSticks = FilterCoreAndSort(
            ws.Sticks, stickCount, static s => (s.XMeters, s.ZMeters), cx0, cz0, cx1, cz1, StickIdComparison);
        if (committedSticks.Length > EcohydrologyField.MaxSticksPerCell)
        {
            EcoStick[] trimmed = new EcoStick[EcohydrologyField.MaxSticksPerCell];
            Array.Copy(committedSticks, trimmed, EcohydrologyField.MaxSticksPerCell);
            committedSticks = trimmed;
        }
        EcoStump[] committedStumps = FilterCoreAndSort(
            ws.Stumps, stumpCount, static s => (s.XMeters, s.ZMeters), cx0, cz0, cx1, cz1, StumpIdComparison);

        var cell = new EcohydrologySubCellState
        {
            SubX = subX,
            SubZ = subZ,
            LastUpdatedWorldTimeSeconds = wyStart,
            CellFeatureRevision = 1,
            Trees = committedTrees,
            Shrubs = committedShrubs,
            FallenLogs = committedLogs,
            Sticks = committedSticks,
            Stumps = committedStumps,
            RegolithDepthMeters = coreMeanRegolith,
            SubsurfaceWaterMeters = coreMeanRegolith * (EcohydrologySubCellState.SoilPorosityFrac * coreMeanSat),
            CoreSiteCondition = coreSite,
        };

        // Pass 1 (peak-summer phenology = 1.0): measure full-canopy WoodyTransmittanceFrac to compute herbaceous equilibrium biomass.
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
            cell.GuildPhenology[g] = Fraction.One;

        EcohydrologyField.RecomputeAggregates(cell);
        Fraction woodyTau = cell.WoodyTransmittanceFrac;
        ref readonly EcoGuildSpec grassSpec = ref specs[(int)PlantGuild.MeadowGrass];
        Fraction fGrassSoil = coreMeanSlope <= grassSpec.MaxSlopeFrac
            ? (coreMeanRegolith / grassSpec.MinSoilDepthMeters).Limit01()
            : Fraction.Zero;
        Fraction fGrassGdd = ((coreMeanGdd.DegreeDays() - grassSpec.GddMin.DegreeDays())
            / (grassSpec.GddOpt.DegreeDays() - grassSpec.GddMin.DegreeDays())).Limit01();
        Fraction fGrassSat = EcoGuildCatalog.FeddesMoisture(in grassSpec, coreMeanSat, coreMeanRegolith, cell.WaterTableDepthMeters);
        Fraction fGrassLight = ((woodyTau - Fraction.Of(0.14)) / Fraction.Of(0.72)).Limit01();
        BiomassKgPerM2 eqGrassTotal = BiomassKgPerM2.KgPerM2(
            Fraction.Of(0.24) * fGrassLight * fGrassSoil * fGrassGdd * fGrassSat);

        cell.GrassLiveBiomassKgPerM2 = eqGrassTotal * Fraction.Of(0.30);
        cell.GrassCuredBiomassKgPerM2 = eqGrassTotal * Fraction.Of(0.70);
        cell.GrassCuringFrac = eqGrassTotal > BiomassKgPerM2.KgPerM2(1e-6) ? Fraction.Of(0.70) : Fraction.Zero;

        // Pass 2 (water-year start phenology): match RestoreToBaseline identically (MeadowGrass = 1.0, deciduous = 0.25)
        // and recompute all aggregated canopy/transmittance/cohesion readouts for the starting season.
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec sp = ref specs[g];
            cell.GuildPhenology[g] = (g == (int)PlantGuild.MeadowGrass || (sp.IsEvergreen && sp.WinterBranchRatio >= Fraction.One))
                ? Fraction.One
                : Fraction.Of(0.25);
        }

        EcohydrologyField.RecomputeAggregates(cell);

        cell.Baseline = new EcoSpinupBaseline(
            trees: (EcoTree[])committedTrees.Clone(),
            shrubs: (EcoShrubPatch[])committedShrubs.Clone(),
            fallenLogs: (EcoFallenLog[])committedLogs.Clone(),
            sticks: (EcoStick[])committedSticks.Clone(),
            stumps: (EcoStump[])committedStumps.Clone(),
            grassLiveBiomassKgPerM2: cell.GrassLiveBiomassKgPerM2,
            grassCuredBiomassKgPerM2: cell.GrassCuredBiomassKgPerM2,
            grassCuringFrac: cell.GrassCuringFrac,
            initialSoilSaturationFrac: coreMeanSat,
            regolithDepthMeters: coreMeanRegolith,
            waterYearStartWorldTime: wyStart,
            coreSiteCondition: coreSite);

        return cell;
    }

    private static T[] FilterCoreAndSort<T>(
        T[] source,
        int count,
        Func<T, (Meter XMeters, Meter ZMeters)> getPosition,
        Meter cx0,
        Meter cz0,
        Meter cx1,
        Meter cz1,
        Comparison<T> comparison)
    {
        int coreCount = 0;
        for (int i = 0; i < count; i++)
        {
            (Meter x, Meter z) = getPosition(source[i]);
            if (InCore(x, z, cx0, cz0, cx1, cz1))
                coreCount++;
        }
        if (coreCount == 0)
            return Array.Empty<T>();

        T[] result = new T[coreCount];
        int outIdx = 0;
        for (int i = 0; i < count; i++)
        {
            (Meter x, Meter z) = getPosition(source[i]);
            if (InCore(x, z, cx0, cz0, cx1, cz1))
                result[outIdx++] = source[i];
        }
        if (result.Length > 1)
            Array.Sort(result, comparison);
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ClampCrowdIndex(int c) =>
        (uint)(c - 1) >= EcoSpinupWorkspace.CrowdActive
            ? (c < 1 ? 1 : EcoSpinupWorkspace.CrowdActive)
            : c;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HeightBinOf(Meter h)
    {
        int b = h.Meters().FloorToInt();
        return (uint)b < EcoSpinupWorkspace.HeightBins ? b : (b < 0 ? 0 : EcoSpinupWorkspace.HeightBins - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SpaceBucketOf(Meter rx, Meter rz)
    {
        int bx = (rx / EcoSpinupWorkspace.SpaceCellMeters).FloorToInt();
        if ((uint)bx >= EcoSpinupWorkspace.SpaceDim) bx = bx < 0 ? 0 : EcoSpinupWorkspace.SpaceDim - 1;
        int bz = (rz / EcoSpinupWorkspace.SpaceCellMeters).FloorToInt();
        if ((uint)bz >= EcoSpinupWorkspace.SpaceDim) bz = bz < 0 ? 0 : EcoSpinupWorkspace.SpaceDim - 1;
        return bz * EcoSpinupWorkspace.SpaceDim + bx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static LeafAreaIndex SampleSunGrid(LeafAreaIndex[] grid, Meter sx, Meter szSun)
    {
        int gx = (sx / EcoSpinupWorkspace.SunGridCellMeters).FloorToInt() + EcoSpinupWorkspace.SunPad;
        int gz = (szSun / EcoSpinupWorkspace.SunGridCellMeters).FloorToInt() + EcoSpinupWorkspace.SunPad;
        if ((uint)gx >= EcoSpinupWorkspace.SunStride || (uint)gz >= EcoSpinupWorkspace.SunRows)
            return LeafAreaIndex.Zero;
        return grid[gz * EcoSpinupWorkspace.SunStride + gx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SplatCrownToSunGrid(LeafAreaIndex[] grid, Meter sx, Meter szSun, Meter crownR, LeafAreaIndex crownLai)
    {
        if (crownR < Meter.Create(0.60)) return;
        int cx = (sx / EcoSpinupWorkspace.SunGridCellMeters).FloorToInt() + EcoSpinupWorkspace.SunPad;
        int cz = (szSun / EcoSpinupWorkspace.SunGridCellMeters).FloorToInt() + EcoSpinupWorkspace.SunPad;
        if ((uint)(cx - 1) >= EcoSpinupWorkspace.SunStride - 2 || (uint)(cz - 1) >= EcoSpinupWorkspace.SunRows - 2)
            return;

        // Continuous area-conserving crown projection onto 3 m x 3 m (9 m^2) grid cells:
        // center receives up to 1 full cell; excess crown area spills evenly across the 4 cardinal neighbors.
        int row = cz * EcoSpinupWorkspace.SunStride + cx;
        Fraction r = crownR.Meters();
        Fraction totalCells = (AngleRad.Pi.Radians() * r * r) / Fraction.Of(9.0);
        Fraction centerFill = Fraction.Min(Fraction.One, totalCells);
        grid[row] = grid[row] + crownLai * centerFill;
        if (totalCells > Fraction.One)
        {
            Fraction cardinalFill = Fraction.Min(Fraction.One, (totalCells - centerFill) * Fraction.Of(0.25));
            LeafAreaIndex edgeAdd = crownLai * cardinalFill;
            grid[row - 1] = grid[row - 1] + edgeAdd;
            grid[row + 1] = grid[row + 1] + edgeAdd;
            grid[row - EcoSpinupWorkspace.SunStride] = grid[row - EcoSpinupWorkspace.SunStride] + edgeAdd;
            grid[row + EcoSpinupWorkspace.SunStride] = grid[row + EcoSpinupWorkspace.SunStride] + edgeAdd;
        }
    }

    // 3x3 6 m Hegyi distance-inverse crowding kernel: center ~ 1/(3.5 m), cardinal ~ 1/(8.0 m), diagonal ~ 1/(15.4 m).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SampleHegyiPadded(Meter[] dbhGrid, Meter rx, Meter rz, Meter selfDbh)
    {
        int cx = ClampCrowdIndex((rx / EcoSpinupWorkspace.CrowdCellMeters).FloorToInt() + 1);
        int cz = ClampCrowdIndex((rz / EcoSpinupWorkspace.CrowdCellMeters).FloorToInt() + 1);

        int c = cz * EcoSpinupWorkspace.CrowdStride + cx;
        int up = c - EcoSpinupWorkspace.CrowdStride;
        int dn = c + EcoSpinupWorkspace.CrowdStride;

        Meter center = Meter.Max(Meter.Zero, dbhGrid[c] - selfDbh);
        Meter card = dbhGrid[c - 1] + dbhGrid[c + 1] + dbhGrid[up] + dbhGrid[dn];
        Meter diag = dbhGrid[up - 1] + dbhGrid[up + 1] + dbhGrid[dn - 1] + dbhGrid[dn + 1];
        Meter sum = center * Fraction.Of(0.28) + card * Fraction.Of(0.125) + diag * Fraction.Of(0.065);
        return sum / Meter.Max(Meter.Create(0.01), selfDbh);
    }

    private static bool IsTrunkClear(
        int[] head,
        int[] next,
        Meter[] xs,
        Meter[] zs,
        byte[] isShrub,
        Meter wx,
        Meter wz,
        Meter rx,
        Meter rz,
        Fraction minSepSq,
        bool checkTreeOnly)
    {
        Meter rad = checkTreeOnly ? MinTreeSpacingMeters : MinShrubSpacingMeters;
        int bx0 = Math.Max(0, ((rx - rad) / EcoSpinupWorkspace.SpaceCellMeters).FloorToInt());
        int bx1 = Math.Min(EcoSpinupWorkspace.SpaceDim - 1, ((rx + rad) / EcoSpinupWorkspace.SpaceCellMeters).FloorToInt());
        int bz0 = Math.Max(0, ((rz - rad) / EcoSpinupWorkspace.SpaceCellMeters).FloorToInt());
        int bz1 = Math.Min(EcoSpinupWorkspace.SpaceDim - 1, ((rz + rad) / EcoSpinupWorkspace.SpaceCellMeters).FloorToInt());

        for (int gz = bz0; gz <= bz1; gz++)
        {
            int row = gz * EcoSpinupWorkspace.SpaceDim;
            for (int gx = bx0; gx <= bx1; gx++)
            {
                int node = head[row + gx];
                while (node != -1)
                {
                    if (!checkTreeOnly || isShrub[node] == 0)
                    {
                        Fraction dx = (wx - xs[node]).Meters();
                        Fraction dz = (wz - zs[node]).Meters();
                        if (dx * dx + dz * dz < minSepSq)
                            return false;
                    }
                    node = next[node];
                }
            }
        }
        return true;
    }

    /// <summary>
    /// Deterministic symmetric StableId trunk-overlap tie-breaker (&lt; 0.90 m) across 54 m cell seams:
    /// any core stem within 0.90 m of a border yields to an overlapping stem (in core or 18 m apron)
    /// that carries a strictly lower <see cref="EcoTree.StableId"/>.
    /// </summary>
    private static bool PassesSeamTrunkTieBreak(
        EcoSpinupWorkspace ws,
        int treeCount,
        int snagCount,
        ulong selfStableId,
        Meter x,
        Meter z,
        Meter cx0,
        Meter cz0,
        Meter cx1,
        Meter cz1)
    {
        bool nearSeam = (x - cx0) < MinTreeSpacingMeters
            || (cx1 - x) < MinTreeSpacingMeters
            || (z - cz0) < MinTreeSpacingMeters
            || (cz1 - z) < MinTreeSpacingMeters;
        if (!nearSeam)
            return true;

        EcoSpinupWorkspace.LiveStem[] trees = ws.Trees;
        for (int i = 0; i < treeCount; i++)
        {
            if (trees[i].StableId >= selfStableId)
                continue;
            Fraction dx = (x - trees[i].XMeters).Meters();
            Fraction dz = (z - trees[i].ZMeters).Meters();
            if (dx * dx + dz * dz < MinTreeSpacingSq)
                return false;
        }

        EcoSpinupWorkspace.SnagEntry[] snags = ws.Snags;
        for (int i = 0; i < snagCount; i++)
        {
            if (snags[i].StableId >= selfStableId)
                continue;
            Fraction dx = (x - snags[i].XMeters).Meters();
            Fraction dz = (z - snags[i].ZMeters).Meters();
            if (dx * dx + dz * dz < MinTreeSpacingSq)
                return false;
        }

        return true;
    }

    // Exact IEEE-754 half-open [x0, x1) x [z0, z1) partition: MUST use raw .Meters() rather than rounded Meter.<
    // so a stem within 0.5 micrometre of a 54 m cell seam is owned by exactly one cell (never zero or two).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool InCore(Meter x, Meter z, Meter x0, Meter z0, Meter x1, Meter z1) =>
        x.Meters() >= x0.Meters() && x.Meters() < x1.Meters()
        && z.Meters() >= z0.Meters() && z.Meters() < z1.Meters();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateTreeAllometry(EcoSpinupWorkspace ws, ref EcoSpinupWorkspace.LiveStem t)
    {
        int g = (int)t.Guild;
        int tileIdx = t.TileIdx;
        int tg = tileIdx * 3 + g;
        Fraction dVal = t.DbhMeters.Meters();
        Meter h = BreastHeightMeters + Meter.Meters(ws.TileB2[tg] * dVal - ws.TileB3[tg] * dVal * dVal);
        t.HeightMeters = Meter.Max(MinTreeHeightMeters, h);

        Fraction sqrtD = dVal.Sqrt();
        Fraction d075 = (dVal * sqrtD).Sqrt();
        Meter rc = Meter.Meters(GuildCrownC[g] * sqrtD * ws.TileCrownScaleFrac[tileIdx]);
        t.CrownRadiusMeters = Meter.Max(MinCrownRadiusMeters, rc);
        t.LeafAreaM2 = AreaM2.SquareMeters(GuildLeafAlpha[g] * dVal * d075 * ws.TileLeafScaleFrac[tileIdx]);
        t.CrownLai = LeafAreaIndex.Of(GuildTreeCrownLaiCoeff[g] * d075);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateShrubAllometry(EcoSpinupWorkspace ws, ref EcoSpinupWorkspace.LiveStem s)
    {
        int g = (int)s.Guild;
        Fraction frac = (s.DbhMeters / GuildDMax[g]).LimitTo(Fraction.Of(0.05), Fraction.One);
        Fraction sqrtFrac = frac.Sqrt();
        Fraction windScale = Fraction.Max(Fraction.Of(0.45), ws.TileSqrtKrummholzFrac[s.TileIdx]);
        Meter minShrubH = Meter.Create(0.35);
        s.HeightMeters = (minShrubH + (GuildHMax[g] - minShrubH) * sqrtFrac) * windScale;

        Meter rc = Meter.Meters(GuildCrownC[g] * s.DbhMeters.Meters().Sqrt());
        s.CrownRadiusMeters = Meter.Max(MinCrownRadiusMeters, rc);
        s.CrownLai = LeafAreaIndex.Of(GuildLeafAlpha[g] * (Fraction.Of(0.45) + Fraction.Of(0.55) * sqrtFrac));
        s.LeafAreaM2 = (s.CrownRadiusMeters * s.CrownRadiusMeters) * (AngleRad.Pi.Radians() * s.CrownLai.Index());
    }
}
