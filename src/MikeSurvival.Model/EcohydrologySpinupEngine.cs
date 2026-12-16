using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>Observer-independent reference-year wind loading for stand spin-up.</summary>
internal sealed class EcoWindClimate
{
    private readonly Lazy<RockiesWeatherModel> _weather;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int X,int Z), Rose> _roses = new();

    internal EcoWindClimate(int seed) => _weather = new(() => new RockiesWeatherModel(seed));

    internal Rose At(Meter xMeters, Meter zMeters)
    {
        var key = (WorldGrid.WorldToCoord(WorldGridLevel.L6, xMeters), WorldGrid.WorldToCoord(WorldGridLevel.L6, zMeters));
        return _roses.TryGetValue(key, out var rose) ? rose : _roses.GetOrAdd(key, Build);
    }

    private Rose Build((int X,int Z) key) => new(_weather.Value,
        WorldGrid.CoordCenterMeters(WorldGridLevel.L6, key.X), WorldGrid.CoordCenterMeters(WorldGridLevel.L6, key.Z));

    internal sealed class Rose
    {
        private const int Days = 365;
        private readonly AngleRad[] _directionRad = new AngleRad[Days];
        private readonly Fraction[] _cumulativeLoadFrac = new Fraction[Days];
        internal readonly AngleRad PrevailingYawRad;

        internal Rose(RockiesWeatherModel weather, Meter xMeters, Meter zMeters)
        {
            Fraction total = Fraction.Zero, x = Fraction.Zero, z = Fraction.Zero;
            for (int day = 0; day < Days; ++day)
            {
                var time = WorldTimeSeconds.FromDays(Fraction.Of(day - Days) + Fraction.Of(day % 4) * Fraction.Of(0.25));
                weather.SampleSynopticWindVectorAt(xMeters, zMeters, weather.BaseElevAslMeters, time,
                    out var speedMps, out var dx, out var dz);
                Fraction relativeLoad = speedMps.Mps() * speedMps.Mps();
                x += relativeLoad * dx;
                z += relativeLoad * dz;
                total += relativeLoad;
                _directionRad[day] = AngleRad.Atan2(dz, dx);
                _cumulativeLoadFrac[day] = total;
            }
            PrevailingYawRad = AngleRad.Atan2(z, x);
        }

        internal AngleRad FallYawRad(ulong eventKey)
        {
            Fraction draw = EcoDeterministicHash.Low24ToFraction(EcoDeterministicHash.FastMix(eventKey)) * _cumulativeLoadFrac[Days - 1];
            int lo = 0, hi = Days - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (draw < _cumulativeLoadFrac[mid]) hi = mid;
                else lo = mid + 1;
            }
            return _directionRad[lo];
        }
    }
}

/// <summary>
/// Pre-allocated per-thread workspace for zero-GC-allocation 300 yr (60 Ã— 5 yr)
/// JABOWA/FORET/SORTIE-ND individual-based spin-up over a 90 m Ã— 90 m overlap-apron window.
/// All physical arrays compose strictly through <see cref="MikeSurvival.Model"/> unit structs.
/// </summary>
public sealed class EcoSpinupWorkspace
{
    internal EcoWindClimate? WindClimate;
    internal AngleRad FallYawRad(int tileIdx, ulong eventKey)
    {
        ref readonly var site = ref TileSite[tileIdx];
        return WindClimate?.At(site.WorldXMeters, site.WorldZMeters).FallYawRad(eventKey) ?? site.PrevailingWindYawRad;
    }

    public const int MaxLiveTrees = 512;
    public const int MaxLiveShrubs = 384;
    public const int MaxTotalLive = MaxLiveTrees + MaxLiveShrubs;
    public const int MaxSnags = 256;
    public const int MaxLogs = 256;
    public const int MaxSticks = 512;
    public const int MaxStumps = 64;

    // Padded 3.0 m 40Â°N sun-sheared Beer-Lambert canopy grid over 90 m x 90 m window (34 x 38, zero inner bounds checks)
    public const int SunPad = 2;
    public const int SunActiveW = 30;                     // 30 * 3.0 m = 90 m
    public const int SunActiveH = 34;                     // 90 m + 12 m Z-shadow pad = 102 m (34 * 3.0 m)
    public const int SunStride = SunActiveW + 2 * SunPad; // 34
    public const int SunRows = SunActiveH + 2 * SunPad;   // 38
    public static readonly Meter SunGridCellMeters = Meter.Create(3.0);
    public static readonly Meter SunGridZPadMeters = Meter.Create(12.0); // accommodates 0.42 * 28 m = 11.76 m shadow

    // Padded L1 (6.0 m) Hegyi/Reineke crowding grid (15 x 15 active = 90 m + 1-cell zero border = 17 x 17)
    public const int CrowdActive = 15;
    public const int CrowdStride = 17;
    public static readonly Meter CrowdCellMeters = WorldGrid.L1Meters;

    // 3.0 m exact Euclidean trunk-spacing occupancy grid (30 x 30 = 900 buckets covering 90 m x 90 m)
    public const int SpaceDim = 30;
    public const int SpaceBuckets = SpaceDim * SpaceDim;
    public static readonly Meter SpaceCellMeters = Meter.Create(3.0);

    // 5 x 5 L2 (18 m) micro-tile overlap-apron window (3 x 3 core = 54 m + 18 m apron per side = 90 m)
    public const int WindowMicroTileAxis = 5;
    public const int WindowMicroTileCount = WindowMicroTileAxis * WindowMicroTileAxis; // 25

    // 32 height-order counting-sort bins (0..31 m -> O(N) tallest-to-shortest)
    public const int HeightBins = 32;

    internal struct LiveStem
    {
        public ulong StableId;
        public Meter XMeters;
        public Meter ZMeters;
        public Meter DbhMeters;
        public Meter HeightMeters;
        public Meter CrownRadiusMeters;
        public AreaM2 LeafAreaM2;
        public Fraction CrownLai;
        public WorldYears AgeYears;
        public Fraction LocalClimateSat;
        public Meter LocalRegolithMeters;
        public PlantGuild Guild;
        public byte LeanByte;
        public byte YawByte;
        public byte TileIdx;
        public byte DamageFlags;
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
        public PlantGuild Guild;
        public byte LeanByte;
        public byte YawByte;
        public byte TileIdx;
        public byte DamageFlags;
    }

    internal readonly LiveStem[] Trees = new LiveStem[MaxLiveTrees];
    internal readonly LiveStem[] Shrubs = new LiveStem[MaxLiveShrubs];
    internal readonly SnagEntry[] Snags = new SnagEntry[MaxSnags];
    internal readonly EcoFallenLog[] Logs = new EcoFallenLog[MaxLogs];
    internal readonly EcoStick[] Sticks = new EcoStick[MaxSticks];
    internal readonly EcoStump[] Stumps = new EcoStump[MaxStumps];

    // O(N) spatial competition fields
    internal readonly Fraction[] SunLaiGrid = new Fraction[SunStride * SunRows];
    internal readonly Meter[] CrowdTreeDbh = new Meter[CrowdStride * CrowdStride];
    internal readonly Meter[] CrowdAllDbh = new Meter[CrowdStride * CrowdStride];

    // Exact 3 m trunk-spacing linked-list buckets
    internal readonly int[] SpaceHead = new int[SpaceBuckets];
    internal readonly int[] SpaceNext = new int[MaxTotalLive + 128];
    internal readonly Meter[] SpaceX = new Meter[MaxTotalLive + 128];
    internal readonly Meter[] SpaceZ = new Meter[MaxTotalLive + 128];
    internal readonly byte[] SpaceIsShrub = new byte[MaxTotalLive + 128];

    // Height-descending counting sort scratch
    internal readonly int[] HBinCount = new int[HeightBins];
    internal readonly int[] HBinCursor = new int[HeightBins];
    internal readonly int[] SortedStemRef = new int[MaxTotalLive];

    // Per-stem shading outputs
    internal readonly Fraction[] TreeLaiAbove = new Fraction[MaxLiveTrees];
    internal readonly Fraction[] ShrubLaiAbove = new Fraction[MaxLiveShrubs];

    // Precomputed 5x5 L2 (18 m) micro-tile static site/climate cache
    internal readonly EcoSiteCondition[] TileSite = new EcoSiteCondition[WindowMicroTileCount];
    internal readonly Fraction[] TileEquilSat = new Fraction[WindowMicroTileCount];
    internal readonly Meter[] TileRegolith = new Meter[WindowMicroTileCount];
    internal readonly Meter[] TileWaterTable = new Meter[WindowMicroTileCount];
    internal readonly Fraction[] TileGustThreshSq = new Fraction[WindowMicroTileCount];
    internal readonly SpeedMps[] TileGustWind = new SpeedMps[WindowMicroTileCount];
    internal readonly Fraction[] TileVpdDemandScale = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] TileBetaT = new Fraction[WindowMicroTileCount * 6];
    internal readonly Fraction[] TileGermBase = new Fraction[WindowMicroTileCount * 5];
    internal readonly Meter[] TileHMax = new Meter[WindowMicroTileCount * 3];
    internal readonly Meter[] TileDMax = new Meter[WindowMicroTileCount * 3];
    internal readonly Fraction[] TileInvDMaxHMax = new Fraction[WindowMicroTileCount * 3];
    internal readonly Fraction[] TileB2 = new Fraction[WindowMicroTileCount * 3];
    internal readonly Fraction[] TileB3 = new Fraction[WindowMicroTileCount * 3];
    internal readonly Fraction[] TileKrummholz = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] TileSqrtKrummholz = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] TileCrownScale = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] TileLeafScale = new Fraction[WindowMicroTileCount];

    // Per-step precomputed (tile, guild) tables
    internal readonly AreaM2[] TileWoodyLeafArea = new AreaM2[WindowMicroTileCount];
    internal readonly Fraction[] StepTileLaiDrawdown = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] StepGrowSite = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] StepGermWeight = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] StepSurvFast = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] StepSurvSlow = new Fraction[WindowMicroTileCount * 5];
    internal readonly Fraction[] StepRootAnch = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] StepTileMaxTreeP = new Fraction[WindowMicroTileCount];
    internal readonly Fraction[] StepTileMaxShrubP = new Fraction[WindowMicroTileCount];
    internal readonly byte[] TileViableGuildMask = new byte[WindowMicroTileCount];
    internal readonly byte[] TreeHBin = new byte[MaxLiveTrees];
    internal readonly byte[] ShrubHBin = new byte[MaxLiveShrubs];
}

/// <summary>
/// Pure deterministic, <see cref="System.Threading.Tasks.Parallel.For"/>-safe Regime 1b
/// individual-based forest gap spin-up engine (300 yr = 60 Ã— 5 yr; JABOWA/FORET/SORTIE-ND)
/// operating over a 90 m Ã— 90 m overlap-apron window (L3 = 54 m core + L2 = 18 m apron on all 4 sides)
/// with exact O(N) 40Â°N sun-sheared canopy shading, L1 (6 m) 3Ã—3 Hegyi crowding, 0.90 m Euclidean
/// trunk spacing, Gardiner (2000) 1st-power H windthrow, Harmon (1986) diameter-scaled log decay,
/// and core-only <see cref="EcoTree.StableId"/>-sorted commit (design/ecohydrology-design.md Â§2â€“Â§4).
/// </summary>
public static class EcohydrologySpinupEngine
{
    public static readonly Meter CoreSizeMeters = WorldGrid.L3Meters;                                 // 54 m
    public static readonly Meter ApronSizeMeters = WorldGrid.L2Meters;                                // 18 m
    public static readonly Meter WindowSizeMeters = CoreSizeMeters + ApronSizeMeters * Fraction.Of(2.0); // 90 m
    public static readonly AreaM2 WindowAreaM2 = AreaM2.FromRect(WindowSizeMeters, WindowSizeMeters); // 8,100 m^2
    public static readonly Meter MicroTileSizeMeters = WorldGrid.L2Meters;                            // 18 m
    public static readonly AreaM2 MicroTileAreaM2 = WorldGrid.L2AreaM2;                               // 324 m^2
    public static readonly Fraction NorthShadowSlope = Fraction.Of(0.42); // cot(67Â°) at 40Â°N midday sun
    public static readonly Meter MinTreeSpacingMeters = Meter.Create(0.90);
    public static readonly Meter MinShrubSpacingMeters = Meter.Create(0.65);
    public const int DefaultSpinupSteps = 60; // 60 x 5 yr = 300 yr canonical
    public static readonly WorldTimeSeconds DefaultWaterYearStartWorldTime = WorldTimeSeconds.FromDays(-212.0);

    private static readonly Meter BreastHeightMeters = Meter.Create(1.37);
    private static readonly Meter MinTreeHeightMeters = Meter.Create(1.40);
    private static readonly Meter MinCrownRadiusMeters = Meter.Create(0.45);
    private static readonly Meter WindthrowMinHeightMeters = Meter.Create(5.0);
    private static readonly Meter WindthrowRefDbhMeters = Meter.Create(0.30);
    private static readonly Meter WindthrowRefHeightMeters = Meter.Create(18.0);
    private static readonly AreaM2 WindthrowRefLeafAreaM2 = AreaM2.SquareMeters(160.0);
    private static readonly SpeedMps WindthrowRefSpeedMps = SpeedMps.Mps(Fraction.Of(32.0));
    private static readonly SpeedMps WindthrowMinSpeedMps = SpeedMps.Mps(Fraction.Of(6.0));
    private static readonly Meter MinLogDbhMeters = Meter.Create(0.27);
    private static readonly Meter MinSnagDbhMeters = Meter.Create(0.22);
    private static readonly Meter AnchorRefRegolithMeters = Meter.Create(0.80);
    private static readonly Meter SlowGrowthThresholdMetersPerYear = Meter.Create(0.0005);
    private static readonly Meter ShrubSlowGrowthThresholdMetersPerYear = Meter.Create(0.00015);
    private static readonly Fraction MinTreeSpacingSq = MinTreeSpacingMeters.Meters() * MinTreeSpacingMeters.Meters();
    private static readonly Fraction MinShrubSpacingSq = MinShrubSpacingMeters.Meters() * MinShrubSpacingMeters.Meters();
    private static readonly Fraction CanopyExtinctionRef = Fraction.Of(-0.48);
    private static readonly Fraction ShadeTolMinAl = Fraction.Of(0.05);
    private static readonly Fraction ShadeTolRate = Fraction.Of(-4.64);
    private static readonly Fraction ShadeIntolMinAl = Fraction.Of(0.08);
    private static readonly Fraction ShadeIntolScale = Fraction.Of(2.24);
    private static readonly Fraction ShadeIntolRate = Fraction.Of(-1.136);
    private static readonly Fraction Three = Fraction.Of(3.0);
    private static readonly Fraction Two = Fraction.Of(2.0);
    private static readonly Fraction Half = Fraction.Of(0.5);
    internal static bool ExcludesTerrestrialStems(in UnifiedCell2mClimateSummary history)
        => history.HasObservation && history.StandingWaterFrac > StandingWaterExcludeThresh;

    private static readonly Fraction StandingWaterExcludeThresh = Fraction.Of(0.25);
    private static readonly Fraction MinWoodySnowFreeFrac = Fraction.Of(0.10);
    private static readonly Fraction FullWoodySnowFreeFrac = Fraction.Of(0.30);
    private static readonly Fraction GrowSatWeight = Fraction.Of(0.65);
    private static readonly Fraction MinSummerSatWeight = Fraction.Of(0.35);
    private static readonly Meter QuadrantSampleOffsetMeters = Meter.Create(4.5);

    private static readonly Fraction[] G_GrowthG = new Fraction[5];
    private static readonly Fraction[] G_CrowdingGamma = new Fraction[5];
    private static readonly Fraction[] G_CrownC = new Fraction[5];
    private static readonly Fraction[] G_LeafAlpha = new Fraction[5];
    private static readonly Fraction[] G_CrownLaiCoeff = new Fraction[5];
    private static readonly Meter[] G_DMax = new Meter[5];
    private static readonly Meter[] G_HMax = new Meter[5];
    private static readonly Fraction[] G_HAgePerYear = new Fraction[5];
    private static readonly Fraction[] G_MinGermAl = new Fraction[5];
    private static readonly bool[] G_IsShadeTol = new bool[5];

    static EcohydrologySpinupEngine()
    {
        for (int g = 0; g < 5; g++)
        {
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
            G_GrowthG[g] = sp.GrowthGMetersPerYear;
            G_CrowdingGamma[g] = sp.CrowdingGamma;
            G_CrownC[g] = sp.CrownC;
            G_LeafAlpha[g] = sp.LeafAlpha;
            G_CrownLaiCoeff[g] = sp.LeafAlpha / (Fraction.Pi * sp.CrownC * sp.CrownC);
            G_DMax[g] = sp.DMaxMeters;
            G_HMax[g] = sp.HMaxMeters;
            G_HAgePerYear[g] = Fraction.Of(4.0) / sp.AgeMaxYears.Years();
            G_MinGermAl[g] = sp.MinGermAl;
            G_IsShadeTol[g] = sp.IsShadeTolerant;
        }
    }

    /// <summary>
    /// Executes a 300 yr individual-based spin-up for Tier-1 L3 (54 m) sub-cell <c>(subX, subZ)</c>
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
        if (spinupSteps <= 0) throw new ArgumentOutOfRangeException(nameof(spinupSteps), "spin-up steps must be positive.");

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
                baseSurvFast[g] = (-G_HAgePerYear[g] * stepYrVal).Exp();
                baseSurvSlow[g] = (-(G_HAgePerYear[g] + hSlow) * stepYrVal).Exp();
            }

            for (int step = 0; step < spinupSteps; step++)
            {
                int year = (Fraction.Of(step) * stepYrVal).FloorToInt();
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
    private static Meter ComputeWaterTableFromSat(Meter regolithMeters, Fraction soilSatFrac)
    {
        Fraction satAboveFc = ((soilSatFrac - EcohydrologySubCellState.SFc) / (Fraction.One - EcohydrologySubCellState.SFc)).Limit01();
        return regolithMeters * (Fraction.One - satAboveFc);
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
        Fraction aspectSum = Fraction.Zero;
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
        Fraction windGateDenom = Fraction.Of(0.78) * WindthrowRefSpeedMps.Mps();
        Fraction minKrummSqrt = Fraction.Of(0.05);

        for (int tz = 0; tz < EcoSpinupWorkspace.WindowMicroTileAxis; tz++)
        {
            for (int tx = 0; tx < EcoSpinupWorkspace.WindowMicroTileAxis; tx++)
            {
                int idx = tz * EcoSpinupWorkspace.WindowMicroTileAxis + tx;
                Meter cx = WorldGrid.CoordCenterMeters(WorldGridLevel.L2, tileX0 + tx);
                Meter cz = WorldGrid.CoordCenterMeters(WorldGridLevel.L2, tileZ0 + tz);
                EcoSiteCondition sc = siteSampler(cx, cz);
                bool tileAllSubmerged = false;
                Fraction tileSnowFreeSeasonFactor = Fraction.One;

                if (climateSummary2mProvider is not null)
                {
                    // Sample 5 points across the 18 m micro-tile so dry ledges and wet hollows inside one tile are both represented
                    UnifiedCell2mClimateSummary c0 = climateSummary2mProvider(cx, cz);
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
                    Fraction maxSnowFree = Fraction.Max(c0.SnowFreeDaysFrac,
                        Fraction.Max(Fraction.Max(c1.SnowFreeDaysFrac, c2.SnowFreeDaysFrac),
                            Fraction.Max(c3.SnowFreeDaysFrac, c4.SnowFreeDaysFrac)));
                    tileAllSubmerged = c0.StandingWaterFrac > StandingWaterExcludeThresh
                        && c1.StandingWaterFrac > StandingWaterExcludeThresh
                        && c2.StandingWaterFrac > StandingWaterExcludeThresh
                        && c3.StandingWaterFrac > StandingWaterExcludeThresh
                        && c4.StandingWaterFrac > StandingWaterExcludeThresh;
                    if (c0.HasObservation && c1.HasObservation && c2.HasObservation && c3.HasObservation && c4.HasObservation)
                        tileSnowFreeSeasonFactor = (maxSnowFree / FullWoodySnowFreeFrac).Limit01();

                    sc = new EcoSiteCondition(
                        elevationMeters: sc.ElevationMeters,
                        slopeRad: sc.SlopeRad,
                        aspectNorthCos: sc.AspectNorthCos,
                        horizonShadeFrac: sc.HorizonShadeFrac,
                        regolithDepthMeters: sc.RegolithDepthMeters,
                        equilSoilSaturationFrac: meanSat,
                        meanWindSpeedMps: sc.MeanWindSpeedMps,
                        gustWindSpeedMps: sc.GustWindSpeedMps,
                        prevailingWindYawRad: sc.PrevailingWindYawRad,
                        isFluvialChannel: sc.IsFluvialChannel || tileAllSubmerged,
                        worldXMeters: sc.WorldXMeters,
                        worldZMeters: sc.WorldZMeters);
                }

                EcoAnnualClimateSummary cl = EcoClimatePhysics.ComputeAnnualSummary(in sc);
                DegreeDaysC effAnnualGdd5 = climateSummary2mProvider is not null
                    ? DegreeDaysC.DegreeDays(cl.AnnualGdd5.DegreeDays() * Fraction.Max(Fraction.Of(0.20), tileSnowFreeSeasonFactor))
                    : cl.AnnualGdd5;

                ws.TileSite[idx] = sc;
                ws.TileEquilSat[idx] = sc.EquilSoilSaturationFrac;
                ws.TileRegolith[idx] = sc.RegolithDepthMeters;
                ws.TileWaterTable[idx] = sc.WaterTableDepthMeters;
                ws.TileGustWind[idx] = sc.GustWindSpeedMps;
                Fraction gNorm = sc.GustWindSpeedMps.Mps() / windGateDenom;
                ws.TileGustThreshSq[idx] = gNorm * gNorm;

                Fraction latBuf = sc.EquilSoilSaturationFrac > Fraction.Of(0.72) ? Fraction.Of(0.15) : Fraction.One;
                ws.TileVpdDemandScale[idx] = Fraction.Of(0.028) * Fraction.Max(Fraction.Of(0.4), cl.GrowingVpdKpa.Kpa()) * latBuf;

                Fraction kf = cl.KrummholzHeightFactor;
                Fraction sqrtK = Fraction.Max(minKrummSqrt, kf).Sqrt();
                ws.TileKrummholz[idx] = kf;
                ws.TileSqrtKrummholz[idx] = sqrtK;
                ws.TileCrownScale[idx] = Fraction.Max(Half, sqrtK);
                ws.TileLeafScale[idx] = Fraction.Max(Fraction.Of(0.35), kf);

                for (int g = 0; g < 6; g++)
                    ws.TileBetaT[idx * 6 + g] = EcoGuildCatalog.BetaThermal(in EcoGuildCatalog.Specs[g], cl.GrowingMeanTempC);

                for (int g = 0; g < 3; g++)
                {
                    ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                    Meter hMax = Meter.Max(Meter.Create(1.8), sp.HMaxMeters * kf);
                    Meter dMax = Meter.Max(Meter.Create(0.10), sp.DMaxMeters * sqrtK);
                    ws.TileHMax[idx * 3 + g] = hMax;
                    ws.TileDMax[idx * 3 + g] = dMax;
                    ws.TileInvDMaxHMax[idx * 3 + g] = Fraction.One / (dMax.Meters() * hMax.Meters());
                    ws.TileB2[idx * 3 + g] = Two * ((hMax - BreastHeightMeters) / dMax);
                    ws.TileB3[idx * 3 + g] = (hMax - BreastHeightMeters).Meters() / (dMax.Meters() * dMax.Meters());
                }

                byte gMask = 0;
                for (int g = 0; g < 5; g++)
                {
                    ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                    Fraction gb = Fraction.Zero;
                    // Local soil, slope and flood history are tested at the
                    // candidate when 2 m fields are bound, never at tile center.
                    bool candidateSite = climateSummary2mProvider is not null ||
                        (!sc.IsFluvialChannel && sc.RegolithDepthMeters >= sp.MinSoilDepthMeters
                            && sc.SlopeFrac <= sp.MaxSlopeFrac);
                    if (candidateSite
                        && effAnnualGdd5 >= sp.GddMin
                        && (!sp.IsTree || kf > Fraction.Of(0.02)))
                    {
                        Fraction fGdd = ((effAnnualGdd5.DegreeDays() - sp.GddMin.DegreeDays())
                            / (sp.GddOpt.DegreeDays() - sp.GddMin.DegreeDays())).LimitTo(Fraction.Of(0.15), Fraction.One);
                        Fraction bonus = sp.IsShadeTolerant
                            ? Fraction.Of(1.15)
                            : (g == 2 ? Fraction.Of(1.35) : (g == 3 ? Fraction.Of(1.45) : Fraction.One));
                        gb = ws.TileBetaT[idx * 6 + g] * fGdd * bonus;
                        if (gb > Fraction.Zero)
                        {
                            anyWoodyViable = true;
                            gMask |= (byte)(1 << g);
                        }
                    }
                    ws.TileGermBase[idx * 5 + g] = gb;
                }
                ws.TileViableGuildMask[idx] = gMask;

                if (tx >= 1 && tx <= 3 && tz >= 1 && tz <= 3)
                {
                    elevSum = elevSum + sc.ElevationMeters.Meters();
                    slopeRadSum = slopeRadSum + sc.SlopeRad.Radians();
                    aspectSum = aspectSum + sc.AspectNorthCos;
                    horizonSum = horizonSum + sc.HorizonShadeFrac;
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
            aspectNorthCos: aspectSum * invNine,
            horizonShadeFrac: horizonSum * invNine,
            regolithDepthMeters: Meter.Meters(regSum * invNine),
            equilSoilSaturationFrac: satSum * invNine,
            meanWindSpeedMps: SpeedMps.Mps(windMeanSum * invNine),
            gustWindSpeedMps: SpeedMps.Mps(windGustSum * invNine),
            prevailingWindYawRad: AngleRad.Atan2(windSinSum, windCosSum),
            isFluvialChannel: coreChannelCount == 9,
            worldXMeters: WorldGrid.CoordCenterMeters(WorldGridLevel.L2, tileX0 + 2),
            worldZMeters: WorldGrid.CoordCenterMeters(WorldGridLevel.L2, tileZ0 + 2));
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
        BuildSpatialFieldsAndSunShade(ws, winX0, winZ0, treeCount, shrubCount, out int spaceCount);
        UpdateStepTileTables(ws, stepYears, baseSurvFast, baseSurvSlow, hasClimate2m);

        int preGermTreeCount = treeCount;
        int preGermShrubCount = shrubCount;
        RunGermination(ws, worldSeed, year, tileX0, tileZ0, winX0, winZ0, siteSampler, climateSummary2mProvider, ref spaceCount, ref treeCount, ref shrubCount);
        RunTreeGrowthAndMortality(ws, worldSeed, year, stepYears, winX0, winZ0, preGermTreeCount, trackSticks, hasClimate2m, baseSurvFast, baseSurvSlow, ref treeCount, ref snagCount, ref logCount, ref stickCount);
        RunTileLightningStrikes(ws, worldSeed, year, stepYears, wyStart, tileX0, tileZ0, trackSticks, trackRecentStumps, ref treeCount, ref snagCount, ref logCount, ref stickCount, ref stumpCount);
        RunShrubAndDeadwood(ws, worldSeed, year, stepYears, winX0, winZ0, preGermShrubCount, trackSticks, treeCount, hasClimate2m, baseSurvFast, baseSurvSlow, ref shrubCount, ref snagCount, ref logCount, ref stickCount);
    }

    private static void BuildSpatialFieldsAndSunShade(
        EcoSpinupWorkspace ws,
        Meter winX0,
        Meter winZ0,
        int treeCount,
        int shrubCount,
        out int spaceCount)
    {
        Fraction[] sunGrid = ws.SunLaiGrid;
        Meter[] crowdT = ws.CrowdTreeDbh;
        Meter[] crowdAll = ws.CrowdAllDbh;
        AreaM2[] tileLeafArea = ws.TileWoodyLeafArea;
        int[] spHead = ws.SpaceHead;
        int[] spNext = ws.SpaceNext;
        Meter[] spX = ws.SpaceX;
        Meter[] spZ = ws.SpaceZ;
        byte[] spSh = ws.SpaceIsShrub;
        int[] hBinCount = ws.HBinCount;

        Array.Clear(sunGrid, 0, sunGrid.Length);
        Array.Clear(crowdT, 0, crowdT.Length);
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
            crowdT[cIdx] = crowdT[cIdx] + t.DbhMeters;
            if (hasShrubs) crowdAll[cIdx] = crowdAll[cIdx] + t.DbhMeters;

            int sb = SpaceBucketOf(rx, rz);
            spX[spaceCount] = t.XMeters;
            spZ[spaceCount] = t.ZMeters;
            spSh[spaceCount] = 0;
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
            spSh[spaceCount] = 1;
            spNext[spaceCount] = spHead[sb];
            spHead[sb] = spaceCount++;

            int hb = HeightBinOf(s.HeightMeters);
            shrubHBin[i] = (byte)hb;
            hBinCount[hb]++;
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
            for (int i = 0; i < shrubCount; i++)
                sorted[hCursor[shrubHBin[i]]++] = -(i + 1);

            Fraction[] treeLai = ws.TreeLaiAbove;
            Fraction[] shrubLai = ws.ShrubLaiAbove;
            for (int k = 0; k < totalLive; k++)
            {
                int sref = sorted[k];
                if (sref >= 0)
                {
                    ref readonly EcoSpinupWorkspace.LiveStem t = ref trees[sref];
                    Meter sx = t.XMeters - winX0;
                    Meter szSun = (t.ZMeters - winZ0) - t.HeightMeters * NorthShadowSlope + EcoSpinupWorkspace.SunGridZPadMeters;
                    treeLai[sref] = SampleSunGrid(sunGrid, sx, szSun);
                    SplatCrownToSunGrid(sunGrid, sx, szSun, t.CrownRadiusMeters, t.CrownLai);
                }
                else
                {
                    int si = -(sref + 1);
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
        Fraction minAnch = Fraction.Of(0.12);
        Fraction maxAnch = Fraction.Of(1.25);
        Fraction satHighThresh = Fraction.Of(0.85);
        Fraction satWetAnchScale = Fraction.Of(0.72);
        Fraction droughtThresh = Fraction.Of(0.70);
        Fraction droughtInvSpan = Fraction.One / Fraction.Of(0.30);
        Fraction droughtHazardCoeff = Fraction.Of(0.14);
        Fraction shrubDryThresh = Fraction.Of(0.12);
        Fraction shrubDryMul = (Fraction.Of(-0.15) * stepYrVal).Exp();
        LeafAreaIndex maxLocalTileLai = LeafAreaIndex.Of(8.0);

        for (int idx = 0; idx < EcoSpinupWorkspace.WindowMicroTileCount; idx++)
        {
            // Strictly local per-micro-tile woody LAI ensures shared 36 m overlap tiles compute
            // identical sSatEff across heterogeneous terrain seams (forest next to cliff/meadow/channel).
            LeafAreaIndex localTileLai = LeafAreaIndex.Min(
                maxLocalTileLai,
                LeafAreaIndex.FromCanopyArea(ws.TileWoodyLeafArea[idx], MicroTileAreaM2));
            Fraction laiDrawdown = ws.TileVpdDemandScale[idx] * localTileLai.Index();
            ws.StepTileLaiDrawdown[idx] = laiDrawdown;
            Fraction sSatEff = (ws.TileEquilSat[idx] - laiDrawdown)
                .LimitTo(minSat, maxSat);
            Meter hReg = ws.TileRegolith[idx];
            Meter zWt = ws.TileWaterTable[idx];

            Fraction rAnch = (hReg / AnchorRefRegolithMeters).LimitTo(minAnch, maxAnch);
            ws.StepRootAnch[idx] = sSatEff > satHighThresh ? rAnch * satWetAnchScale : rAnch;

            int b5 = idx * 5;
            int b6 = idx * 6;
            Fraction sumTreeGw = Fraction.Zero;
            Fraction sumShrubGw = Fraction.Zero;

            byte mask = ws.TileViableGuildMask[idx];
            for (int g = 0; g < 5; g++)
            {
                if ((mask & (1 << g)) == 0)
                {
                    ws.StepGrowSite[b5 + g] = Fraction.Zero;
                    ws.StepGermWeight[b5 + g] = Fraction.Zero;
                    continue;
                }

                Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in EcoGuildCatalog.Specs[g], sSatEff, hReg, zWt);
                ws.StepGrowSite[b5 + g] = ws.TileBetaT[b6 + g] * fTheta;
                Fraction gw = ws.TileGermBase[b5 + g] * fTheta;
                ws.StepGermWeight[b5 + g] = gw;
                if (g < 3) sumTreeGw = sumTreeGw + gw;
                else sumShrubGw = sumShrubGw + gw;

                Fraction drought = Fraction.One - fTheta;
                if (g < 3)
                {
                    if (drought <= droughtThresh)
                    {
                        ws.StepSurvFast[b5 + g] = baseSurvFast[g];
                        ws.StepSurvSlow[b5 + g] = baseSurvSlow[g];
                    }
                    else
                    {
                        Fraction hD = droughtHazardCoeff * (drought - droughtThresh) * droughtInvSpan;
                        Fraction dMul = (-hD * stepYrVal).Exp();
                        ws.StepSurvFast[b5 + g] = baseSurvFast[g] * dMul;
                        ws.StepSurvSlow[b5 + g] = baseSurvSlow[g] * dMul;
                    }
                }
                else
                {
                    if (fTheta >= shrubDryThresh)
                    {
                        ws.StepSurvFast[b5 + g] = baseSurvFast[g];
                        ws.StepSurvSlow[b5 + g] = baseSurvSlow[g];
                    }
                    else
                    {
                        ws.StepSurvFast[b5 + g] = baseSurvFast[g] * shrubDryMul;
                        ws.StepSurvSlow[b5 + g] = baseSurvSlow[g] * shrubDryMul;
                    }
                }
            }

            Fraction germMin = Fraction.Of(0.025);
            if (hasClimate2m)
            {
                // Exact 2 m moisture gating occurs per candidate (wx, wz) in RunGermination so wet hollows
                // and dry rocky ledges inside the same 18 m micro-tile never mask each other out.
                Fraction maxBaseTree = ws.TileGermBase[b5 + 0] + ws.TileGermBase[b5 + 1] + ws.TileGermBase[b5 + 2];
                Fraction maxBaseShrub = ws.TileGermBase[b5 + 3] + ws.TileGermBase[b5 + 4];
                ws.StepTileMaxTreeP[idx] = maxBaseTree > germMin
                    ? Fraction.Min(Fraction.Of(0.60), Fraction.Of(0.42) * maxBaseTree)
                    : Fraction.Zero;
                ws.StepTileMaxShrubP[idx] = maxBaseShrub > germMin
                    ? Fraction.Min(Fraction.Of(0.75), Fraction.Of(0.62) * maxBaseShrub)
                    : Fraction.Zero;
            }
            else
            {
                ws.StepTileMaxTreeP[idx] = sumTreeGw > germMin
                    ? Fraction.Min(Fraction.Of(0.60), Fraction.Of(0.42) * sumTreeGw)
                    : Fraction.Zero;
                ws.StepTileMaxShrubP[idx] = sumShrubGw > germMin
                    ? Fraction.Min(Fraction.Of(0.75), Fraction.Of(0.62) * sumShrubGw)
                    : Fraction.Zero;
            }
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
        Fraction[] sunGrid = ws.SunLaiGrid;
        int[] spHead = ws.SpaceHead;
        int[] spNext = ws.SpaceNext;
        Meter[] spX = ws.SpaceX;
        Meter[] spZ = ws.SpaceZ;
        byte[] spSh = ws.SpaceIsShrub;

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

                Fraction maxTreeP = ws.StepTileMaxTreeP[tileIdx];
                if (maxTreeP > Fraction.Zero)
                {
                    Fraction gw0 = ws.StepGermWeight[b5 + 0];
                    Fraction gw1 = ws.StepGermWeight[b5 + 1];
                    Fraction gw2 = ws.StepGermWeight[b5 + 2];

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

                        Fraction laiGround = SampleSunGrid(sunGrid, rx, rz - saplingShadowOffset + EcoSpinupWorkspace.SunGridZPadMeters);
                        Fraction availLight = (CanopyExtinctionRef * laiGround).Exp();

                        Fraction localGw0 = gw0;
                        Fraction localGw1 = gw1;
                        Fraction localGw2 = gw2;
                        Fraction localSat = Fraction.Zero;
                        Meter localRegolith = ws.TileRegolith[tileIdx];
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
                            Fraction effSat = (localSat - ws.StepTileLaiDrawdown[tileIdx]).LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                            localRegolith = localSite.RegolithDepthMeters;
                            Meter zWt = ComputeWaterTableFromSat(localRegolith, effSat);
                            localGw0 = (localRegolith >= EcoGuildCatalog.Specs[0].MinSoilDepthMeters && localSite.SlopeFrac <= EcoGuildCatalog.Specs[0].MaxSlopeFrac)
                                ? ws.TileGermBase[b5 + 0] * EcoGuildCatalog.FeddesMoisture(in EcoGuildCatalog.Specs[0], effSat, localRegolith, zWt) * snowScale
                                : Fraction.Zero;
                            localGw1 = (localRegolith >= EcoGuildCatalog.Specs[1].MinSoilDepthMeters && localSite.SlopeFrac <= EcoGuildCatalog.Specs[1].MaxSlopeFrac)
                                ? ws.TileGermBase[b5 + 1] * EcoGuildCatalog.FeddesMoisture(in EcoGuildCatalog.Specs[1], effSat, localRegolith, zWt) * snowScale
                                : Fraction.Zero;
                            localGw2 = (localRegolith >= EcoGuildCatalog.Specs[2].MinSoilDepthMeters && localSite.SlopeFrac <= EcoGuildCatalog.Specs[2].MaxSlopeFrac)
                                ? ws.TileGermBase[b5 + 2] * EcoGuildCatalog.FeddesMoisture(in EcoGuildCatalog.Specs[2], effSat, localRegolith, zWt) * snowScale
                                : Fraction.Zero;
                        }

                        Fraction w0 = (localGw0 > Fraction.Zero && availLight >= G_MinGermAl[0]) ? localGw0 * LightRespTol(availLight) : Fraction.Zero;
                        Fraction w1 = (localGw1 > Fraction.Zero && availLight >= G_MinGermAl[1]) ? localGw1 * LightRespIntol(availLight) : Fraction.Zero;
                        Fraction w2 = (localGw2 > Fraction.Zero && availLight >= G_MinGermAl[2]) ? localGw2 * LightRespIntol(availLight) : Fraction.Zero;
                        Fraction wSum = w0 + w1 + w2;
                        if (wSum <= germFloor) continue;

                        Fraction pEst = Fraction.Min(Fraction.Of(0.60), Fraction.Of(0.42) * wSum);
                        if (uEst >= pEst) continue;

                        if (!IsTrunkClear(spHead, spNext, spX, spZ, spSh, wx, wz, rx, rz, MinTreeSpacingSq, checkTreeOnly: true))
                            continue;

                        ulong h1 = EcoDeterministicHash.FastMix(h0 ^ 0xA5A55A5AA5A55A5AUL);
                        Fraction uSp = EcoDeterministicHash.Low24ToFraction(h1) * wSum;
                        PlantGuild g = uSp < w0
                            ? PlantGuild.SubalpineConifer
                            : (uSp < w0 + w1 ? PlantGuild.MontanePine : PlantGuild.QuakingAspen);

                        Meter dbh = Meter.Create(0.022) + Meter.Create(0.008) * EcoDeterministicHash.Slice16ToFraction(h1, 24);
                        ref EcoSpinupWorkspace.LiveStem nt = ref ws.Trees[treeCount];
                        nt.StableId = h1;
                        nt.XMeters = wx;
                        nt.ZMeters = wz;
                        nt.DbhMeters = dbh;
                        nt.Guild = g;
                        nt.AgeYears = WorldYears.Years(3.0);
                        nt.LocalClimateSat = localSat;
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
                            spSh[spaceCount] = 0;
                            spNext[spaceCount] = spHead[sb];
                            spHead[sb] = spaceCount++;
                        }
                        treeCount++;
                    }
                }

                Fraction maxShrubP = ws.StepTileMaxShrubP[tileIdx];
                if (maxShrubP > Fraction.Zero && shrubCount < EcoSpinupWorkspace.MaxLiveShrubs)
                {
                    ulong h0 = EcoDeterministicHash.FastMix(unchecked(tileSeed + 10UL * 0x517CC1B727220A95UL));
                    Fraction uEst = EcoDeterministicHash.Low24ToFraction(h0);
                    if (uEst < maxShrubP)
                    {
                        Fraction gw3 = ws.StepGermWeight[b5 + 3];
                        Fraction gw4 = ws.StepGermWeight[b5 + 4];
                        Fraction rxTile = EcoDeterministicHash.Slice16ToFraction(h0, 24);
                        Fraction rzTile = EcoDeterministicHash.Slice16ToFraction(h0, 40);
                        Meter wx = WorldGrid.CoordMinMeters(WorldGridLevel.L2, mx) + MicroTileSizeMeters * rxTile;
                        Meter wz = WorldGrid.CoordMinMeters(WorldGridLevel.L2, mz) + MicroTileSizeMeters * rzTile;
                        Meter rx = wx - winX0;
                        Meter rz = wz - winZ0;

                        Fraction laiGround = SampleSunGrid(sunGrid, rx, rz - shrubShadowOffset + EcoSpinupWorkspace.SunGridZPadMeters);
                        Fraction availLight = (CanopyExtinctionRef * laiGround).Exp();

                        Fraction localGw3 = gw3;
                        Fraction localGw4 = gw4;
                        Fraction localShrubSat = Fraction.Zero;
                        Meter localShrubRegolith = ws.TileRegolith[tileIdx];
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
                                Fraction effSat = (localShrubSat - ws.StepTileLaiDrawdown[tileIdx]).LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                                localShrubRegolith = localSite.RegolithDepthMeters;
                                Meter zWt = ComputeWaterTableFromSat(localShrubRegolith, effSat);
                                localGw3 = (localShrubRegolith >= EcoGuildCatalog.Specs[3].MinSoilDepthMeters && localSite.SlopeFrac <= EcoGuildCatalog.Specs[3].MaxSlopeFrac)
                                    ? ws.TileGermBase[b5 + 3] * EcoGuildCatalog.FeddesMoisture(in EcoGuildCatalog.Specs[3], effSat, localShrubRegolith, zWt) * snowScale
                                    : Fraction.Zero;
                                localGw4 = (!localSite.IsFluvialChannel && localShrubRegolith >= EcoGuildCatalog.Specs[4].MinSoilDepthMeters && localSite.SlopeFrac <= EcoGuildCatalog.Specs[4].MaxSlopeFrac)
                                    ? ws.TileGermBase[b5 + 4] * EcoGuildCatalog.FeddesMoisture(in EcoGuildCatalog.Specs[4], effSat, localShrubRegolith, zWt) * snowScale
                                    : Fraction.Zero;
                            }
                        }

                        Fraction w3 = (!shrubBlocked && localGw3 > Fraction.Zero && availLight >= G_MinGermAl[3]) ? localGw3 * LightRespIntol(availLight) : Fraction.Zero;
                        Fraction w4 = (!shrubBlocked && localGw4 > Fraction.Zero && availLight >= G_MinGermAl[4]) ? localGw4 * LightRespIntol(availLight) : Fraction.Zero;
                        Fraction wSum = w3 + w4;
                        Fraction pEst = Fraction.Min(Fraction.Of(0.75), Fraction.Of(0.62) * wSum);
                        if (wSum > germFloor && uEst < pEst
                            && IsTrunkClear(spHead, spNext, spX, spZ, spSh, wx, wz, rx, rz, MinShrubSpacingSq, checkTreeOnly: false))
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
                            ns.LocalClimateSat = localShrubSat;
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
                                spSh[spaceCount] = 1;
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
        Fraction[] treeLai = ws.TreeLaiAbove;
        Meter[] crowdT = ws.CrowdTreeDbh;
        Fraction[] stepGrow = ws.StepGrowSite;
        Fraction[] stepSurvFast = ws.StepSurvFast;
        Fraction[] stepSurvSlow = ws.StepSurvSlow;
        Fraction[] stepRootAnch = ws.StepRootAnch;
        Meter[] tileDMax = ws.TileDMax;
        Fraction[] tileB2 = ws.TileB2;
        Fraction[] tileB3 = ws.TileB3;
        Fraction[] tileInvDH = ws.TileInvDMaxHMax;
        Fraction[] tileGustSq = ws.TileGustThreshSq;
        SpeedMps[] tileGust = ws.TileGustWind;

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

            Fraction availLight = (CanopyExtinctionRef * treeLai[i]).Exp();
            Fraction fL = G_IsShadeTol[g] ? LightRespTol(availLight) : LightRespIntol(availLight);
            Fraction fSite;
            Fraction stemSurvFast;
            Fraction stemSurvSlow;
            if (hasClimate2m)
            {
                Meter hReg = t.LocalRegolithMeters;
                Fraction sSatEff = (t.LocalClimateSat - ws.StepTileLaiDrawdown[tileIdx]).LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                Meter zWt = ComputeWaterTableFromSat(hReg, sSatEff);
                Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in EcoGuildCatalog.Specs[g], sSatEff, hReg, zWt);
                fSite = ws.TileBetaT[tileIdx * 6 + g] * fTheta;
                Fraction drought = Fraction.One - fTheta;
                Fraction droughtThresh = Fraction.Of(0.70);
                if (drought <= droughtThresh)
                {
                    stemSurvFast = baseSurvFast[g];
                    stemSurvSlow = baseSurvSlow[g];
                }
                else
                {
                    Fraction hD = Fraction.Of(0.14) * (drought - droughtThresh) / Fraction.Of(0.30);
                    Fraction dMul = (-hD * stepYrVal).Exp();
                    stemSurvFast = baseSurvFast[g] * dMul;
                    stemSurvSlow = baseSurvSlow[g] * dMul;
                }
            }
            else
            {
                fSite = stepGrow[tileIdx * 5 + g];
                stemSurvFast = stepSurvFast[tileIdx * 5 + g];
                stemSurvSlow = stepSurvSlow[tileIdx * 5 + g];
            }
            Fraction hegyiCi = SampleHegyiPadded(crowdT, t.XMeters - winX0, t.ZMeters - winZ0, t.DbhMeters);
            Fraction fCrowd = (-G_CrowdingGamma[g] * hegyiCi).Exp();

            int tg = tileIdx * 3 + g;
            Meter dMaxEff = tileDMax[tg];
            Fraction b2 = tileB2[tg];
            Fraction b3 = tileB3[tg];
            Fraction dVal = t.DbhMeters.Meters();
            Fraction sizeRatio = Fraction.Min(maxSizeRatio, (dVal * t.HeightMeters.Meters()) * tileInvDH[tg]);
            Fraction denom = Fraction.Max(Fraction.One, denomBase + Three * b2 * dVal - four * b3 * dVal * dVal);
            Meter dDPerYr = Meter.Meters(Fraction.Max(
                Fraction.Zero,
                (G_GrowthG[g] * dVal * (Fraction.One - sizeRatio) / denom) * fL * fSite * fCrowd));

            t.DbhMeters = Meter.Min(dMaxEff, t.DbhMeters + dDPerYr * stepYrVal);
            t.AgeYears = t.AgeYears + stepYears;
            UpdateTreeAllometry(ws, ref t);

            ulong hMort = EcoDeterministicHash.FastMix(t.StableId ^ yearKey);
            Fraction uStand = EcoDeterministicHash.Low24ToFraction(hMort);

            // Gardiner (2000) 1st-power H root-plate overturning windthrow check (squared gate skips Sqrt)
            if (t.HeightMeters > WindthrowMinHeightMeters)
            {
                Fraction dRatio = t.DbhMeters / WindthrowRefDbhMeters;
                Fraction hRatio = t.HeightMeters / WindthrowRefHeightMeters;
                Fraction aRatio = Fraction.Max(Fraction.Of(0.05), t.LeafAreaM2 / WindthrowRefLeafAreaM2);
                Fraction uCritRatioSq = (stepRootAnch[tileIdx] * dRatio * dRatio * dRatio) / (hRatio * aRatio);
                if (uCritRatioSq < tileGustSq[tileIdx])
                {
                    SpeedMps uCrit = SpeedMps.Max(WindthrowMinSpeedMps, WindthrowRefSpeedMps * uCritRatioSq.Sqrt());
                    Fraction windRatio = tileGust[tileIdx] / uCrit;
                    Fraction exc = windRatio - Fraction.Of(0.78);
                    Fraction pWindthrow = Fraction.Min(Fraction.Of(0.35), Fraction.Of(0.12) * exc * exc);
                    Fraction uMort = EcoDeterministicHash.Low24ToFraction(hMort >> 24);
                    if (uMort < pWindthrow)
                    {
                        if (logCount < EcoSpinupWorkspace.MaxLogs && t.DbhMeters >= MinLogDbhMeters)
                        {
                            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                            MassKg woodyKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, t.DbhMeters);
                            var fallen = new EcoFallenLog
                            {
                                StableId = EcoDeterministicHash.FastMix(t.StableId ^ 0xF00D0001UL),
                                SourceTreeStableId = t.StableId,
                                XMeters = t.XMeters,
                                ZMeters = t.ZMeters,
                                LengthMeters = t.HeightMeters * Fraction.Of(0.95),
                                RadiusMeters = t.DbhMeters * Half,
                                FallYawRad = EcohydrologyField.ComputeWindthrowFallYawRad(t.StableId, hMort, ws.FallYawRad(tileIdx, hMort)),
                                DryFuelKg = woodyKg * Fraction.Of(0.80),
                                DampFuelKg = MassKg.Zero,
                                DecayFrac = Fraction.Of(15.0 / 255.0),
                                WoodMoistureFrac = EcohydrologyField.GreenWoodInitialMoistureFrac,
                                Guild = t.Guild,
                                DampFracByte = 0,
                                Source = EcoFallenLogSource.Windthrow,
                                DamageFlags = 0,
                            };
                            EcohydrologyField.RebalanceLogFuelFromMoisture(ref fallen);
                            ws.Logs[logCount++] = fallen;

                            if (trackSticks)
                            {
                                EcohydrologyField.AppendImpactSlashSticks(
                                    worldSeed, in fallen, year, ws.TileEquilSat[tileIdx],
                                    ws.Sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks);
                            }
                        }
                        continue;
                    }
                }
            }

            bool isSuppressed = (fL * fCrowd) < Fraction.Of(0.40) && t.DbhMeters < dMaxEff * Fraction.Of(0.60);
            Fraction pSurvive = isSuppressed && dDPerYr < SlowGrowthThresholdMetersPerYear
                ? stemSurvSlow
                : stemSurvFast;
            if (uStand > pSurvive)
            {
                if (snagCount < EcoSpinupWorkspace.MaxSnags && t.DbhMeters >= MinSnagDbhMeters)
                {
                    ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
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
                        MaxSnagLifeYears = snagLife,
                        Guild = t.Guild,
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
    /// Shared per-18 m-micro-tile convective CG lightning strike pass during 300 yr spin-up
    /// (LÃ³pez &amp; Holle 1986; Eriksson 1987 / IEC 62305 h^2 electrogeometric attraction; Berger et al. 1975).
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

        for (int tz = 0; tz < EcoSpinupWorkspace.WindowMicroTileAxis; tz++)
        {
            int mz = tileZ0 + tz;
            for (int tx = 0; tx < EcoSpinupWorkspace.WindowMicroTileAxis; tx++)
            {
                int mx = tileX0 + tx;
                int tileIdx = tz * EcoSpinupWorkspace.WindowMicroTileAxis + tx;
                Fraction annualFlashesKm2 = EcohydrologyField.ComputeAnnualCgFlashesPerKm2(in ws.TileSite[tileIdx]);
                Fraction lambda = annualFlashesKm2 * microTileAreaKm2 * stepYrVal;
                Fraction pStrike = Fraction.One - (-lambda).Exp();

                ulong hStrike = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647001UL, mx, mz, year, 0);
                if (EcoDeterministicHash.Low24ToFraction(hStrike) >= pStrike)
                    continue;

                // Compute mean canopy height on this micro-tile and Eriksson h^2 attractive weights
                Fraction hSum = Fraction.Zero;
                int hCount = 0;
                for (int i = 0; i < treeCount; i++)
                {
                    if (trees[i].TileIdx == tileIdx)
                    {
                        hSum = hSum + trees[i].HeightMeters.Meters();
                        hCount++;
                    }
                }
                for (int i = 0; i < snagCount; i++)
                {
                    if (snags[i].TileIdx == tileIdx)
                    {
                        hSum = hSum + snags[i].HeightMeters.Meters();
                        hCount++;
                    }
                }
                if (hCount == 0)
                    continue;

                Meter canopyMeanH = Meter.Meters(hSum / Fraction.Of(hCount));
                Fraction totalWeight = Fraction.Zero;
                for (int i = 0; i < treeCount; i++)
                {
                    if (trees[i].TileIdx == tileIdx)
                        totalWeight = totalWeight + EcohydrologyField.ComputeTreeAttractiveWeight(trees[i].HeightMeters, canopyMeanH);
                }
                for (int i = 0; i < snagCount; i++)
                {
                    if (snags[i].TileIdx == tileIdx)
                        totalWeight = totalWeight + EcohydrologyField.ComputeTreeAttractiveWeight(snags[i].HeightMeters, canopyMeanH);
                }
                if (totalWeight <= Fraction.Zero)
                    continue;

                ulong hPick = EcoDeterministicHash.FastMix(hStrike ^ 0x11647002UL);
                Fraction uPick = EcoDeterministicHash.ToUnitFraction(hPick) * totalWeight;
                Fraction peakKa = EcohydrologyField.SampleLightningPeakCurrentKiloAmps(hPick);
                bool explosiveShatter = peakKa >= EcohydrologyField.LightningExplosiveCurrentKiloAmps;

                Fraction accum = Fraction.Zero;
                bool matched = false;
                for (int i = 0; i < treeCount; i++)
                {
                    if (trees[i].TileIdx != tileIdx) continue;
                    accum = accum + EcohydrologyField.ComputeTreeAttractiveWeight(trees[i].HeightMeters, canopyMeanH);
                    if (uPick <= accum)
                    {
                        EcoSpinupWorkspace.LiveStem t = trees[i];
                        // Remove struck live tree (order preserved via shift)
                        for (int k = i + 1; k < treeCount; k++)
                            trees[k - 1] = trees[k];
                        treeCount--;

                        ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)t.Guild];
                        MassKg woodyKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, t.DbhMeters);

                        if (explosiveShatter)
                        {
                            if (logCount < EcoSpinupWorkspace.MaxLogs && t.DbhMeters >= MinLogDbhMeters)
                            {
                                EcoFallenLog fallen = EcohydrologyField.CreateLightningFallLog(
                                    t.StableId, t.Guild, t.XMeters, t.ZMeters,
                                    t.DbhMeters, t.HeightMeters, woodyKg,
                                    isLiveGreenWood: true, EcohydrologyField.ComputeLightningFallYawRad(t.StableId, hPick));
                                ws.Logs[logCount++] = fallen;
                                if (trackRecentStumps && stumpCount < EcoSpinupWorkspace.MaxStumps)
                                {
                                    Fraction ageYr = Fraction.Max(Fraction.Of(0.5), Fraction.Of(300 - year));
                                    WorldSeconds ageSec = WorldSeconds.Seconds(ageYr * Fraction.Of(365.0 * 86400.0));
                                    Fraction rootDecay = (Fraction.One - (-ageYr / Fraction.Of(4.0)).Exp()).Limit01();
                                    int rdByte = (rootDecay * Fraction.Of(255.0) + Half).FloorToInt();
                                    ws.Stumps[stumpCount++] = new EcoStump
                                    {
                                        StableId = EcoDeterministicHash.Mix64(t.StableId ^ 0x11647571UL),
                                        SourceTreeStableId = t.StableId,
                                        FelledAtWorldTime = wyStart - ageSec,
                                        XMeters = t.XMeters,
                                        ZMeters = t.ZMeters,
                                        DbhMeters = t.DbhMeters,
                                        Guild = t.Guild,
                                        RootDecayByte = (byte)Math.Clamp(rdByte, 0, 255),
                                        StumpFlags = 1, // jagged lightning-split stump
                                    };
                                }
                                if (trackSticks)
                                {
                                    EcohydrologyField.AppendImpactSlashSticks(
                                        worldSeed, in fallen, year, ws.TileEquilSat[tileIdx],
                                        ws.Sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks,
                                        stickCountOverride: 6, initialMoistureOverride: EcohydrologyField.GreenWoodInitialMoistureFrac);
                                }
                            }
                        }
                        else if (snagCount < EcoSpinupWorkspace.MaxSnags && t.DbhMeters >= MinSnagDbhMeters)
                        {
                            ws.Snags[snagCount++] = new EcoSpinupWorkspace.SnagEntry
                            {
                                StableId = t.StableId,
                                XMeters = t.XMeters,
                                ZMeters = t.ZMeters,
                                DbhMeters = t.DbhMeters,
                                HeightMeters = t.HeightMeters * Fraction.Of(0.95),
                                CrownRadiusMeters = t.CrownRadiusMeters * Fraction.Of(0.60),
                                WoodyBiomassKg = woodyKg * Fraction.Of(0.85),
                                AgeYears = t.AgeYears,
                                YearsSinceDeath = WorldYears.Zero,
                                MaxSnagLifeYears = EcohydrologyField.ComputeSnagMaxLifeYears(t.Guild, t.StableId, t.DbhMeters),
                                Guild = t.Guild,
                                LeanByte = (byte)Math.Min(255, t.LeanByte + 20),
                                YawByte = t.YawByte,
                                TileIdx = t.TileIdx,
                                DamageFlags = 1,
                            };
                        }
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    for (int i = 0; i < snagCount; i++)
                    {
                        if (snags[i].TileIdx != tileIdx) continue;
                        accum = accum + EcohydrologyField.ComputeTreeAttractiveWeight(snags[i].HeightMeters, canopyMeanH);
                        if (uPick <= accum)
                        {
                            EcoSpinupWorkspace.SnagEntry sn = snags[i];
                            for (int k = i + 1; k < snagCount; k++)
                                snags[k - 1] = snags[k];
                            snagCount--;

                            if (logCount < EcoSpinupWorkspace.MaxLogs && sn.DbhMeters >= MinLogDbhMeters)
                            {
                                EcoFallenLog fallen = EcohydrologyField.CreateLightningFallLog(
                                    sn.StableId, sn.Guild, sn.XMeters, sn.ZMeters,
                                    sn.DbhMeters, sn.HeightMeters, sn.WoodyBiomassKg,
                                    isLiveGreenWood: false, EcohydrologyField.ComputeLightningFallYawRad(sn.StableId, hPick));
                                ws.Logs[logCount++] = fallen;
                                if (trackSticks)
                                {
                                    EcohydrologyField.AppendImpactSlashSticks(
                                        worldSeed, in fallen, year, ws.TileEquilSat[tileIdx],
                                        ws.Sticks, ref stickCount, EcoSpinupWorkspace.MaxSticks,
                                        stickCountOverride: 6, initialMoistureOverride: EcohydrologyField.SeasonedSnagMoistureFrac);
                                }
                            }
                            break;
                        }
                    }
                }
            }
        }
    }

    private static void RunShrubAndDeadwood(
        EcoSpinupWorkspace ws,
        ulong worldSeed,
        int year,
        WorldYears stepYears,
        Meter winX0,
        Meter winZ0,
        int preGermShrubCount,
        bool trackSticks,
        int liveTreeCount,
        bool hasClimate2m,
        ReadOnlySpan<Fraction> baseSurvFast,
        ReadOnlySpan<Fraction> baseSurvSlow,
        ref int shrubCount,
        ref int snagCount,
        ref int logCount,
        ref int stickCount)
    {
        EcoSpinupWorkspace.LiveStem[] shrubs = ws.Shrubs;
        Fraction[] shrubLai = ws.ShrubLaiAbove;
        Meter[] crowdAll = ws.CrowdAllDbh;
        Fraction stepYrVal = stepYears.Years();
        ulong stepKey = EcoDeterministicHash.FastMix(worldSeed ^ 0xBEEF0002UL ^ ((ulong)(uint)year * 0x9E3779B97F4A7C15UL));

        int writeShrub = 0;
        for (int i = 0; i < preGermShrubCount; i++)
        {
            ref EcoSpinupWorkspace.LiveStem s = ref shrubs[i];
            int g = (int)s.Guild;
            int tileIdx = s.TileIdx;

            Fraction availLight = (CanopyExtinctionRef * shrubLai[i]).Exp();
            Fraction fL = LightRespIntol(availLight);
            Fraction fSite;
            Fraction shrubSurvFast;
            Fraction shrubSurvSlow;
            if (hasClimate2m)
            {
                Meter hReg = s.LocalRegolithMeters;
                Fraction sSatEff = (s.LocalClimateSat - ws.StepTileLaiDrawdown[tileIdx]).LimitTo(Fraction.Of(0.05), Fraction.Of(0.99));
                Meter zWt = ComputeWaterTableFromSat(hReg, sSatEff);
                Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in EcoGuildCatalog.Specs[g], sSatEff, hReg, zWt);
                fSite = ws.TileBetaT[tileIdx * 6 + g] * fTheta;
                if (fTheta >= Fraction.Of(0.12))
                {
                    shrubSurvFast = baseSurvFast[g];
                    shrubSurvSlow = baseSurvSlow[g];
                }
                else
                {
                    Fraction dryMul = (Fraction.Of(-0.15) * stepYrVal).Exp();
                    shrubSurvFast = baseSurvFast[g] * dryMul;
                    shrubSurvSlow = baseSurvSlow[g] * dryMul;
                }
            }
            else
            {
                fSite = ws.StepGrowSite[tileIdx * 5 + g];
                shrubSurvFast = ws.StepSurvFast[tileIdx * 5 + g];
                shrubSurvSlow = ws.StepSurvSlow[tileIdx * 5 + g];
            }
            Fraction hegyiCi = SampleHegyiPadded(crowdAll, s.XMeters - winX0, s.ZMeters - winZ0, s.DbhMeters);
            Fraction fCrowd = (-G_CrowdingGamma[g] * hegyiCi).Exp();

            Meter dGrow = Meter.Meters(Fraction.Max(
                Fraction.Zero,
                Fraction.Of(0.015) * (Fraction.One - s.DbhMeters / G_DMax[g]) * fL * fSite * fCrowd));
            s.DbhMeters = Meter.Min(G_DMax[g], s.DbhMeters + dGrow * stepYrVal);
            s.AgeYears = s.AgeYears + stepYears;
            UpdateShrubAllometry(ws, ref s);

            Fraction pSurv = dGrow < ShrubSlowGrowthThresholdMetersPerYear
                ? shrubSurvSlow
                : shrubSurvFast;
            Fraction u = EcoDeterministicHash.Low24ToFraction(EcoDeterministicHash.FastMix(s.StableId ^ stepKey));
            if (u <= pSurv)
                shrubs[writeShrub++] = s;
        }
        for (int i = preGermShrubCount; i < shrubCount; i++)
            shrubs[writeShrub++] = shrubs[i];
        shrubCount = writeShrub;

        // Shared Gardiner (2000) rot-weakened snag toppling (1:1 parity with live windstorms)
        EcoSpinupWorkspace.SnagEntry[] snags = ws.Snags;
        EcoFallenLog[] logs = ws.Logs;
        int writeSnag = 0;
        for (int i = 0; i < snagCount; i++)
        {
            ref EcoSpinupWorkspace.SnagEntry sn = ref snags[i];
            sn.YearsSinceDeath = sn.YearsSinceDeath + stepYears;
            int tileIdx = sn.TileIdx;
            bool toppled = EcohydrologyField.EvaluateSnagToppling(
                worldSeed, sn.StableId, year,
                sn.DbhMeters, sn.HeightMeters, sn.Guild,
                sn.YearsSinceDeath, sn.MaxSnagLifeYears,
                ws.StepRootAnch[tileIdx], ws.TileGustWind[tileIdx], stepYears);
            if (toppled)
            {
                if (logCount < EcoSpinupWorkspace.MaxLogs && sn.DbhMeters >= MinLogDbhMeters)
                {
                    EcoFallenLog fallen = EcohydrologyField.CreateSnagFallLog(
                        sn.StableId, sn.Guild, sn.XMeters, sn.ZMeters,
                        sn.DbhMeters, sn.HeightMeters, sn.WoodyBiomassKg,
                        ws.FallYawRad(tileIdx, sn.StableId ^ stepKey),
                        eventSeed: stepKey); // ComputeSnagFallYawRad mixes in the tree ID.
                    logs[logCount++] = fallen;

                    if (trackSticks)
                    {
                        EcohydrologyField.AppendImpactSlashSticks(
                            worldSeed, in fallen, year, ws.TileEquilSat[tileIdx],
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

        // Shared Harmon et al. (1986) diameter-scaled log decay (1:1 parity with live daily stepping)
        int writeLog = 0;
        for (int i = 0; i < logCount; i++)
        {
            ref EcoFallenLog lg = ref logs[i];
            if (EcohydrologyField.TryAdvanceLogDecay(ref lg, stepYears, out _))
                logs[writeLog++] = lg;
        }
        logCount = writeLog;

        // Fine woody debris (EcoStick) equilibrium shedding & Harmon decay over final 30 yr window
        if (trackSticks)
        {
            EcoStick[] sticks = ws.Sticks;
            int writeStick = 0;
            for (int i = 0; i < stickCount; i++)
            {
                ref EcoStick st = ref sticks[i];
                if (EcohydrologyField.TryAdvanceStickDecay(ref st, stepYears))
                    sticks[writeStick++] = st;
            }
            stickCount = writeStick;

            // Canopy & snag branch shedding (driven by gusts, winter snow load, & self-pruning)
            EcoSpinupWorkspace.LiveStem[] trees = ws.Trees;
            for (int i = 0; i < liveTreeCount && stickCount < EcoSpinupWorkspace.MaxSticks; i++)
            {
                ref readonly EcoSpinupWorkspace.LiveStem t = ref trees[i];
                if (t.HeightMeters < Meter.Create(3.0)) continue;
                int tileIdx = t.TileIdx;
                Meter typicalWinterCanopySwe = t.Guild == PlantGuild.QuakingAspen ? Meter.Create(0.002) : Meter.Create(0.015);
                if (EcohydrologyField.TryShedCanopyStick(
                    worldSeed, t.StableId, year, isSnag: false, t.Guild,
                    t.XMeters, t.ZMeters, t.CrownRadiusMeters,
                    ws.TileGustWind[tileIdx], ws.TileSite[tileIdx].PrevailingWindYawRad,
                    typicalWinterCanopySwe, ws.TileEquilSat[tileIdx], stepYears, out EcoStick shed))
                {
                    sticks[stickCount++] = shed;
                }
            }

            for (int i = 0; i < snagCount && stickCount < EcoSpinupWorkspace.MaxSticks; i++)
            {
                ref readonly EcoSpinupWorkspace.SnagEntry sn = ref snags[i];
                int tileIdx = sn.TileIdx;
                if (EcohydrologyField.TryShedCanopyStick(
                    worldSeed, sn.StableId, year, isSnag: true, sn.Guild,
                    sn.XMeters, sn.ZMeters, sn.CrownRadiusMeters,
                    ws.TileGustWind[tileIdx], ws.TileSite[tileIdx].PrevailingWindYawRad,
                    Meter.Zero, ws.TileEquilSat[tileIdx], stepYears, out EcoStick shed))
                {
                    sticks[stickCount++] = shed;
                }
            }
        }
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
        int coreTrees = 0;
        for (int i = 0; i < treeCount; i++)
        {
            ref readonly EcoSpinupWorkspace.LiveStem t = ref ws.Trees[i];
            if (InCore(t.XMeters, t.ZMeters, cx0, cz0, cx1, cz1)
                && PassesSeamTrunkTieBreak(ws, treeCount, snagCount, t.StableId, t.XMeters, t.ZMeters, cx0, cz0, cx1, cz1))
            {
                coreTrees++;
            }
        }
        int coreSnags = 0;
        for (int i = 0; i < snagCount; i++)
        {
            ref readonly EcoSpinupWorkspace.SnagEntry sn = ref ws.Snags[i];
            if (InCore(sn.XMeters, sn.ZMeters, cx0, cz0, cx1, cz1)
                && PassesSeamTrunkTieBreak(ws, treeCount, snagCount, sn.StableId, sn.XMeters, sn.ZMeters, cx0, cz0, cx1, cz1))
            {
                coreSnags++;
            }
        }

        EcoTree[] committedTrees = new EcoTree[coreTrees + coreSnags];
        int outIdx = 0;
        for (int i = 0; i < treeCount; i++)
        {
            ref readonly EcoSpinupWorkspace.LiveStem t = ref ws.Trees[i];
            if (!InCore(t.XMeters, t.ZMeters, cx0, cz0, cx1, cz1)
                || !PassesSeamTrunkTieBreak(ws, treeCount, snagCount, t.StableId, t.XMeters, t.ZMeters, cx0, cz0, cx1, cz1))
                continue;
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)t.Guild];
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
                Guild = t.Guild,
                DeadnessByte = 0,
                LeanByte = t.LeanByte,
                YawByte = t.YawByte,
            };
        }
        for (int i = 0; i < snagCount; i++)
        {
            ref readonly EcoSpinupWorkspace.SnagEntry sn = ref ws.Snags[i];
            if (!InCore(sn.XMeters, sn.ZMeters, cx0, cz0, cx1, cz1)
                || !PassesSeamTrunkTieBreak(ws, treeCount, snagCount, sn.StableId, sn.XMeters, sn.ZMeters, cx0, cz0, cx1, cz1))
                continue;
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
                Guild = sn.Guild,
                DeadnessByte = 255,
                LeanByte = sn.LeanByte,
                YawByte = sn.YawByte,
                DamageFlags = sn.DamageFlags,
            };
        }
        Array.Sort(committedTrees, static (a, b) => a.StableId.CompareTo(b.StableId));

        int coreShrubs = 0;
        for (int i = 0; i < shrubCount; i++)
            if (InCore(ws.Shrubs[i].XMeters, ws.Shrubs[i].ZMeters, cx0, cz0, cx1, cz1)) coreShrubs++;
        EcoShrubPatch[] committedShrubs = new EcoShrubPatch[coreShrubs];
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
        Array.Sort(committedShrubs, static (a, b) => a.StableId.CompareTo(b.StableId));

        int coreLogs = 0;
        for (int i = 0; i < logCount; i++)
            if (InCore(ws.Logs[i].XMeters, ws.Logs[i].ZMeters, cx0, cz0, cx1, cz1)) coreLogs++;
        EcoFallenLog[] committedLogs = new EcoFallenLog[coreLogs];
        outIdx = 0;
        for (int i = 0; i < logCount; i++)
        {
            if (!InCore(ws.Logs[i].XMeters, ws.Logs[i].ZMeters, cx0, cz0, cx1, cz1)) continue;
            committedLogs[outIdx++] = ws.Logs[i];
        }
        Array.Sort(committedLogs, static (a, b) => a.StableId.CompareTo(b.StableId));

        int coreSticks = 0;
        for (int i = 0; i < stickCount; i++)
            if (InCore(ws.Sticks[i].XMeters, ws.Sticks[i].ZMeters, cx0, cz0, cx1, cz1)) coreSticks++;
        EcoStick[] committedSticks = coreSticks == 0 ? Array.Empty<EcoStick>() : new EcoStick[coreSticks];
        outIdx = 0;
        for (int i = 0; i < stickCount; i++)
        {
            if (!InCore(ws.Sticks[i].XMeters, ws.Sticks[i].ZMeters, cx0, cz0, cx1, cz1)) continue;
            committedSticks[outIdx++] = ws.Sticks[i];
        }
        if (committedSticks.Length > 1)
            Array.Sort(committedSticks, static (a, b) => a.StableId.CompareTo(b.StableId));
        if (committedSticks.Length > EcohydrologyField.MaxSticksPerCell)
        {
            EcoStick[] trimmed = new EcoStick[EcohydrologyField.MaxSticksPerCell];
            Array.Copy(committedSticks, trimmed, EcohydrologyField.MaxSticksPerCell);
            committedSticks = trimmed;
        }

        int coreStumps = 0;
        for (int i = 0; i < stumpCount; i++)
            if (InCore(ws.Stumps[i].XMeters, ws.Stumps[i].ZMeters, cx0, cz0, cx1, cz1)) coreStumps++;
        EcoStump[] committedStumps = coreStumps == 0 ? Array.Empty<EcoStump>() : new EcoStump[coreStumps];
        outIdx = 0;
        for (int i = 0; i < stumpCount; i++)
        {
            if (!InCore(ws.Stumps[i].XMeters, ws.Stumps[i].ZMeters, cx0, cz0, cx1, cz1)) continue;
            committedStumps[outIdx++] = ws.Stumps[i];
        }
        if (committedStumps.Length > 1)
            Array.Sort(committedStumps, static (a, b) => a.StableId.CompareTo(b.StableId));

        var cell = new EcohydrologySubCellState
        {
            SubX = subX,
            SubZ = subZ,
            LastUpdatedWorldTime = wyStart,
            CellFeatureRevision = 1,
            Trees = committedTrees,
            Shrubs = committedShrubs,
            FallenLogs = committedLogs,
            Sticks = committedSticks,
            Stumps = committedStumps,
            RegolithDepthMeters = coreMeanRegolith,
            SubsurfaceWaterMeters = coreMeanRegolith * (EcohydrologySubCellState.ThetaE * coreMeanSat),
            CoreSiteCondition = coreSite,
        };

        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
            cell.GuildPhenology[g] = Fraction.One;

        EcohydrologyField.RecomputeAggregates(cell);
        Fraction woodyTau = cell.WoodyTransmittance;
        ref readonly EcoGuildSpec grassSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.MeadowGrass];
        Fraction fGrassSoil = (coreMeanRegolith / grassSpec.MinSoilDepthMeters).Limit01()
            * (coreMeanSlope < grassSpec.MaxSlopeFrac ? Fraction.One : Fraction.Of(0.2));
        Fraction fGrassGdd = ((coreMeanGdd.DegreeDays() - Fraction.Of(80.0)) / Fraction.Of(280.0)).Limit01();
        Fraction fGrassSat = EcoGuildCatalog.FeddesMoisture(in grassSpec, coreMeanSat, coreMeanRegolith, cell.WaterTableDepthMeters);
        Fraction fGrassLight = ((woodyTau - Fraction.Of(0.14)) / Fraction.Of(0.72)).Limit01();
        BiomassKgPerM2 eqGrassTotal = BiomassKgPerM2.KgPerM2(
            Fraction.Of(0.24) * fGrassLight * fGrassSoil
            * Fraction.Max(Fraction.Of(0.18), fGrassGdd)
            * Fraction.Max(Fraction.Of(0.25), fGrassSat));

        cell.GrassLiveBiomass = eqGrassTotal * Fraction.Of(0.30);
        cell.GrassCuredBiomass = eqGrassTotal * Fraction.Of(0.70);
        cell.GrassCuringFrac = eqGrassTotal > BiomassKgPerM2.KgPerM2(1e-6) ? Fraction.Of(0.70) : Fraction.Zero;

        // Match Oct-1 water-year start deciduous/semi-evergreen phenology state identically with RestoreToBaseline
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
            cell.GuildPhenology[g] = (sp.IsEvergreen && sp.WinterBranchRatio >= Fraction.One)
                ? Fraction.One
                : Fraction.Of(0.25);
        }

        EcohydrologyField.RecomputeAggregates(cell);

        cell.Baseline = new EcoSpinupBaseline(
            trees: (EcoTree[])committedTrees.Clone(),
            shrubs: (EcoShrubPatch[])committedShrubs.Clone(),
            fallenLogs: (EcoFallenLog[])committedLogs.Clone(),
            grassLiveBiomass: cell.GrassLiveBiomass,
            grassCuredBiomass: cell.GrassCuredBiomass,
            grassCuringFrac: cell.GrassCuringFrac,
            initialSoilSaturationFrac: coreMeanSat,
            regolithDepthMeters: coreMeanRegolith,
            waterYearStartWorldTime: wyStart,
            coreSiteCondition: coreSite,
            sticks: (EcoStick[])committedSticks.Clone(),
            stumps: (EcoStump[])committedStumps.Clone());

        return cell;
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
    private static Fraction SampleSunGrid(Fraction[] grid, Meter sx, Meter szSun)
    {
        int gx = (sx / EcoSpinupWorkspace.SunGridCellMeters).FloorToInt() + EcoSpinupWorkspace.SunPad;
        int gz = (szSun / EcoSpinupWorkspace.SunGridCellMeters).FloorToInt() + EcoSpinupWorkspace.SunPad;
        if ((uint)gx >= EcoSpinupWorkspace.SunStride || (uint)gz >= EcoSpinupWorkspace.SunRows)
            return Fraction.Zero;
        return grid[gz * EcoSpinupWorkspace.SunStride + gx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SplatCrownToSunGrid(Fraction[] grid, Meter sx, Meter szSun, Meter crownR, Fraction crownLai)
    {
        if (crownR < Meter.Create(0.60)) return;
        int cx = (sx / EcoSpinupWorkspace.SunGridCellMeters).FloorToInt() + EcoSpinupWorkspace.SunPad;
        int cz = (szSun / EcoSpinupWorkspace.SunGridCellMeters).FloorToInt() + EcoSpinupWorkspace.SunPad;
        if ((uint)(cx - 1) >= EcoSpinupWorkspace.SunStride - 2 || (uint)(cz - 1) >= EcoSpinupWorkspace.SunRows - 2)
            return;

        int row = cz * EcoSpinupWorkspace.SunStride + cx;
        if (crownR <= Meter.Create(1.50))
        {
            Fraction r = crownR.Meters();
            Fraction fill = Fraction.Min(Fraction.One, (Fraction.Pi * r * r) / Fraction.Of(9.0));
            grid[row] = grid[row] + crownLai * fill;
        }
        else
        {
            Fraction cWeight = crownLai * Fraction.Of(0.88);
            Fraction edgeWeight = crownLai * Fraction.Min(Fraction.Of(0.45), (crownR.Meters() - Fraction.Of(1.3)) * Fraction.Of(0.25));
            grid[row] = grid[row] + cWeight;
            grid[row - 1] = grid[row - 1] + edgeWeight;
            grid[row + 1] = grid[row + 1] + edgeWeight;
            grid[row - EcoSpinupWorkspace.SunStride] = grid[row - EcoSpinupWorkspace.SunStride] + edgeWeight;
            grid[row + EcoSpinupWorkspace.SunStride] = grid[row + EcoSpinupWorkspace.SunStride] + edgeWeight;
        }
    }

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
    /// Deterministic symmetric StableId trunk-overlap tie-breaker (&lt; 0.90 m) across L3 seams:
    /// any core stem within 0.90 m of an L3 border yields to an overlapping stem (in core or 18 m apron)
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
            ulong otherId = trees[i].StableId;
            if (otherId == selfStableId || otherId >= selfStableId)
                continue;
            Fraction dx = (x - trees[i].XMeters).Meters();
            Fraction dz = (z - trees[i].ZMeters).Meters();
            if (dx * dx + dz * dz < MinTreeSpacingSq)
                return false;
        }

        EcoSpinupWorkspace.SnagEntry[] snags = ws.Snags;
        for (int i = 0; i < snagCount; i++)
        {
            ulong otherId = snags[i].StableId;
            if (otherId == selfStableId || otherId >= selfStableId)
                continue;
            Fraction dx = (x - snags[i].XMeters).Meters();
            Fraction dz = (z - snags[i].ZMeters).Meters();
            if (dx * dx + dz * dz < MinTreeSpacingSq)
                return false;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool InCore(Meter x, Meter z, Meter x0, Meter z0, Meter x1, Meter z1) =>
        x.Meters() >= x0.Meters() && x.Meters() < x1.Meters()
        && z.Meters() >= z0.Meters() && z.Meters() < z1.Meters();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction LightRespTol(Fraction al)
    {
        if (al <= ShadeTolMinAl) return Fraction.Zero;
        return Fraction.Min(Fraction.One, Fraction.One - (ShadeTolRate * (al - ShadeTolMinAl)).Exp());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction LightRespIntol(Fraction al)
    {
        if (al <= ShadeIntolMinAl) return Fraction.Zero;
        return Fraction.Min(Fraction.One, ShadeIntolScale * (Fraction.One - (ShadeIntolRate * (al - ShadeIntolMinAl)).Exp()));
    }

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
        Meter rc = Meter.Meters(G_CrownC[g] * sqrtD * ws.TileCrownScale[tileIdx]);
        t.CrownRadiusMeters = Meter.Max(MinCrownRadiusMeters, rc);
        t.LeafAreaM2 = AreaM2.SquareMeters(G_LeafAlpha[g] * dVal * d075 * ws.TileLeafScale[tileIdx]);
        t.CrownLai = G_CrownLaiCoeff[g] * d075;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateShrubAllometry(EcoSpinupWorkspace ws, ref EcoSpinupWorkspace.LiveStem s)
    {
        int g = (int)s.Guild;
        Fraction frac = (s.DbhMeters / G_DMax[g]).LimitTo(Fraction.Of(0.05), Fraction.One);
        Fraction sqrtFrac = frac.Sqrt();
        Fraction windScale = Fraction.Max(Fraction.Of(0.45), ws.TileSqrtKrummholz[s.TileIdx]);
        Meter minShrubH = Meter.Create(0.35);
        s.HeightMeters = (minShrubH + (G_HMax[g] - minShrubH) * sqrtFrac) * windScale;

        Meter rc = Meter.Meters(G_CrownC[g] * s.DbhMeters.Meters().Sqrt());
        s.CrownRadiusMeters = Meter.Max(MinCrownRadiusMeters, rc);
        s.CrownLai = G_LeafAlpha[g] * (Fraction.Of(0.45) + Fraction.Of(0.55) * sqrtFrac);
        s.LeafAreaM2 = AreaM2.FromRect(s.CrownRadiusMeters, s.CrownRadiusMeters) * (Fraction.Pi * s.CrownLai);
    }
}
