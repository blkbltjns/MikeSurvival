using System;
using System.Collections.Concurrent;

namespace MikeSurvival.Model;

/// <summary>
/// Fast O(1) far-ring equilibrium canopy estimator for distant unvisited L3 (54 m) cells
/// (0.5–3.8 km billboard rings). Computes Peet (1981) guild LAI and thermally shifted seasonal
/// phenology/curing from a single center-point site stencil without triggering 300-year spin-up
/// or Stage B solves, bounded by an 8,192-entry cache.
/// </summary>
internal sealed class FarCanopyEstimator
{
    private const int MaxCacheEntries = 8192;

    private static readonly Fraction WoodyMeanHeightFraction = Fraction.Of(0.65);
    private static readonly Fraction MinPhenologyFrac = Fraction.Of(0.08);
    private static readonly Fraction MinKrummholzForTrees = Fraction.Of(0.02);
    private static readonly Fraction MinTreeSuitabilitySum = Fraction.Of(1e-4);
    private static readonly Fraction BaseTreeLai = Fraction.Of(0.6);
    private static readonly Fraction MaxTreeLaiRange = Fraction.Of(4.2);
    private static readonly Fraction BeerLambertExtinction = Fraction.Of(0.45);
    private static readonly Fraction RiparianShrubMaxPotentialLai = Fraction.Of(2.2);
    private static readonly Fraction DryShrubMaxPotentialLai = Fraction.Of(1.4);
    private static readonly Fraction MeadowGrassMaxPotentialLai = Fraction.Of(2.4);
    private static readonly Fraction GrassCuringLaiSuppression = Fraction.Of(0.85);

    // Montane/subalpine reference phenology DOY thresholds, shifted smoothly by AnnualGdd5
    // so cold alpine tundra (>3,500 m) does not green up under late-spring snowpack.
    private static readonly Fraction AlpineDelayMinGdd5 = Fraction.Of(220.0);
    private static readonly Fraction AlpineDelayMaxGdd5 = Fraction.Of(900.0);
    private static readonly Fraction AlpineSpringDelayDays = Fraction.Of(45.0);
    private static readonly Fraction AlpineAutumnAdvanceDays = Fraction.Of(22.0);
    private static readonly Fraction DeciduousLeafOutStartDoy = Fraction.Of(128.0);
    private static readonly Fraction DeciduousLeafOutFullDoy = Fraction.Of(168.0);
    private static readonly Fraction DeciduousLeafDropStartDoy = Fraction.Of(255.0);
    private static readonly Fraction DeciduousLeafDropEndDoy = Fraction.Of(296.0);
    private static readonly Fraction GrassGreenUpStartDoy = Fraction.Of(115.0);
    private static readonly Fraction GrassGreenUpFullDoy = Fraction.Of(165.0);
    private static readonly Fraction GrassAutumnCureStartDoy = Fraction.Of(215.0);
    private static readonly Fraction GrassAutumnCureEndDoy = Fraction.Of(282.0);
    private static readonly Fraction DormantGrassCuringFrac = Fraction.Of(0.90);
    private static readonly Fraction SpringGrassGreeningDrop = Fraction.Of(0.76);
    private static readonly Fraction AutumnGrassCuringRise = Fraction.Of(0.74);
    private static readonly Fraction MinGrassCuringFrac = Fraction.Of(0.10);
    private static readonly Fraction MaxGrassCuringFrac = Fraction.Of(0.95);

    private readonly TerrainField _owner;
    private readonly ConcurrentDictionary<(int SubX, int SubZ), EquilibriumCanopyProfile> _cache = new();
    private readonly object _clearLock = new();

    public FarCanopyEstimator(TerrainField owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
    }

    public EcoCompactedCellSummary SampleSummary(int subX, int subZ, bool useHorizonElevation)
    {
        EcohydrologyField? eco = _owner.TryGetEcohydrologyIfCreated();
        if (eco is not null && eco.TryGetCellSummary(subX, subZ, out EcoCompactedCellSummary liveSummary))
            return liveSummary;

        // A horizon estimate can precede Stage A coverage. Keep it out of the physical canopy cache.
        EquilibriumCanopyProfile profile = useHorizonElevation
            ? ComputeProfile(subX, subZ, useHorizonElevation: true)
            : GetOrComputeProfile(subX, subZ);
        Fraction dayOfYear = _owner.ComputeDayOfYearForAttachedWeather();
        EvaluateSeasonalGuildLais(
            in profile, dayOfYear,
            out Fraction subalpineConiferLai,
            out Fraction montanePineLai,
            out Fraction quakingAspenLai,
            out Fraction riparianShrubLai,
            out Fraction dryShrubLai,
            out Fraction meadowGrassLai,
            out Fraction deciduousPhenology,
            out Fraction grassCuringFrac);

        Fraction krummholzFactor = profile.KrummholzFactor;
        Fraction woodyHeightScale = krummholzFactor * WoodyMeanHeightFraction;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        var laiSlots = new EcoGuildSlots<LeafAreaIndex>(
            LeafAreaIndex.Of(subalpineConiferLai),
            LeafAreaIndex.Of(montanePineLai),
            LeafAreaIndex.Of(quakingAspenLai),
            LeafAreaIndex.Of(riparianShrubLai),
            LeafAreaIndex.Of(dryShrubLai),
            LeafAreaIndex.Of(meadowGrassLai));

        var heightSlots = new EcoGuildSlots<Meter>(
            HeightOrZero(subalpineConiferLai, specs[(int)PlantGuild.SubalpineConifer].HMaxMeters * woodyHeightScale),
            HeightOrZero(montanePineLai, specs[(int)PlantGuild.MontanePine].HMaxMeters * woodyHeightScale),
            HeightOrZero(quakingAspenLai, specs[(int)PlantGuild.QuakingAspen].HMaxMeters * woodyHeightScale),
            HeightOrZero(riparianShrubLai, specs[(int)PlantGuild.RiparianShrub].HMaxMeters * woodyHeightScale),
            HeightOrZero(dryShrubLai, specs[(int)PlantGuild.DryShrub].HMaxMeters * woodyHeightScale),
            HeightOrZero(meadowGrassLai, specs[(int)PlantGuild.MeadowGrass].HMaxMeters));

        var phenologySlots = new EcoGuildSlots<Fraction>(
            Fraction.One,
            Fraction.One,
            deciduousPhenology,
            deciduousPhenology,
            Fraction.One,
            (Fraction.One - grassCuringFrac).LimitTo(MinPhenologyFrac, Fraction.One));

        return new EcoCompactedCellSummary(
            guildLai: laiSlots,
            guildMeanHeightMeters: heightSlots,
            guildPhenology: phenologySlots,
            canopyLiquidWaterMeters: Meter.Zero,
            canopySnowSweMeters: Meter.Zero,
            grassLiveBiomassKgPerM2: BiomassKgPerM2.Zero,
            grassCuredBiomassKgPerM2: BiomassKgPerM2.Zero,
            grassCuringFrac: grassCuringFrac,
            rootCohesionKpa: PressureKpa.Zero,
            effectiveRootDepthMeters: Meter.Zero,
            growingDegreeDaysC: profile.AnnualGdd5,
            timeSinceRainSeconds: WorldSeconds.Zero,
            cellFeatureRevision: 0,
            lastUpdatedWorldTimeSeconds: WorldTimeSeconds.Zero);
    }

    private static Meter HeightOrZero(Fraction lai, Meter nominalHeightMeters)
        => lai > Fraction.Zero ? nominalHeightMeters : Meter.Zero;

    private EquilibriumCanopyProfile GetOrComputeProfile(int subX, int subZ)
    {
        var key = (subX, subZ);
        if (_cache.TryGetValue(key, out EquilibriumCanopyProfile cached))
            return cached;

        if (_cache.Count >= MaxCacheEntries)
        {
            lock (_clearLock)
            {
                if (_cache.Count >= MaxCacheEntries)
                    _cache.Clear();
            }
        }

        EquilibriumCanopyProfile computed = ComputeProfile(subX, subZ, useHorizonElevation: false);
        if (_cache.TryAdd(key, computed))
            return computed;

        return _cache.TryGetValue(key, out cached) ? cached : computed;
    }

    private EquilibriumCanopyProfile ComputeProfile(int subX, int subZ, bool useHorizonElevation)
    {
        Meter worldXMeters = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, subX);
        Meter worldZMeters = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, subZ);
        EcoSiteCondition site = _owner.SampleEcoSiteConditionsCore(
            worldXMeters,
            worldZMeters,
            useHorizonElevation: useHorizonElevation,
            includeUnified2mHydroperiod: false,
            includeWindDirection: false,
            out Fraction rockFade);

        bool hasSoilCover = rockFade < TerrainField.BedrockExposureFadeThreshold;
        EcoAnnualClimateSummary climate = EcoClimatePhysics.ComputeAnnualSummary(in site);
        Fraction krummholzFactor = climate.KrummholzHeightFactor;
        Fraction subalpineConiferBaseLai = Fraction.Zero;
        Fraction montanePineBaseLai = Fraction.Zero;
        Fraction quakingAspenBaseLai = Fraction.Zero;
        Fraction riparianShrubSuitability = Fraction.Zero;
        Fraction dryShrubSuitability = Fraction.Zero;
        Fraction meadowGrassSuitability = Fraction.Zero;

        if (hasSoilCover)
        {
            ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;
            Span<Fraction> suitability = stackalloc Fraction[EcohydrologySubCellState.GuildCount];
            for (int guild = 0; guild < specs.Length; guild++)
            {
                ref readonly EcoGuildSpec spec = ref specs[guild];
                if (site.RegolithDepthMeters < spec.MinSoilDepthMeters
                    || site.SlopeFrac > spec.MaxSlopeFrac
                    || climate.AnnualGdd5 < spec.GddMin
                    || (spec.IsTree && krummholzFactor <= MinKrummholzForTrees))
                {
                    suitability[guild] = Fraction.Zero;
                    continue;
                }

                Fraction gddFactor = ((climate.AnnualGdd5.DegreeDays() - spec.GddMin.DegreeDays())
                    / Fraction.Max(Fraction.One, (spec.GddOpt - spec.GddMin).DegreeDays())).Limit01();
                Fraction thermalFactor = EcoGuildCatalog.BetaThermal(in spec, climate.GrowingMeanTempC);
                Fraction moistureFactor = EcoGuildCatalog.FeddesMoisture(
                    in spec, site.EquilSoilSaturationFrac, site.RegolithDepthMeters, site.WaterTableDepthMeters);
                Fraction treeFactor = spec.IsTree ? krummholzFactor.Sqrt() : Fraction.One;
                suitability[guild] = (gddFactor * thermalFactor * moistureFactor * treeFactor).Limit01();
            }

            Fraction treeSuitabilitySum = suitability[(int)PlantGuild.SubalpineConifer]
                + suitability[(int)PlantGuild.MontanePine]
                + suitability[(int)PlantGuild.QuakingAspen];
            if (treeSuitabilitySum > MinTreeSuitabilitySum)
            {
                Fraction maxTreeSuitability = Fraction.Max(
                    suitability[(int)PlantGuild.SubalpineConifer],
                    Fraction.Max(suitability[(int)PlantGuild.MontanePine], suitability[(int)PlantGuild.QuakingAspen]));
                Fraction targetTreeLai = (BaseTreeLai + MaxTreeLaiRange * maxTreeSuitability) * krummholzFactor.Sqrt();
                Fraction inverseSum = Fraction.One / treeSuitabilitySum;
                subalpineConiferBaseLai = (targetTreeLai * suitability[(int)PlantGuild.SubalpineConifer] * inverseSum)
                    .Min(specs[(int)PlantGuild.SubalpineConifer].MaxLaiCap.Index());
                montanePineBaseLai = (targetTreeLai * suitability[(int)PlantGuild.MontanePine] * inverseSum)
                    .Min(specs[(int)PlantGuild.MontanePine].MaxLaiCap.Index());
                quakingAspenBaseLai = (targetTreeLai * suitability[(int)PlantGuild.QuakingAspen] * inverseSum)
                    .Min(specs[(int)PlantGuild.QuakingAspen].MaxLaiCap.Index());
            }

            riparianShrubSuitability = suitability[(int)PlantGuild.RiparianShrub];
            dryShrubSuitability = suitability[(int)PlantGuild.DryShrub];
            meadowGrassSuitability = suitability[(int)PlantGuild.MeadowGrass];
        }

        return new EquilibriumCanopyProfile(
            krummholzFactor,
            climate.AnnualGdd5,
            subalpineConiferBaseLai,
            montanePineBaseLai,
            quakingAspenBaseLai,
            riparianShrubSuitability,
            dryShrubSuitability,
            meadowGrassSuitability,
            hasSoilCover);
    }

    private static void EvaluateSeasonalGuildLais(
        in EquilibriumCanopyProfile profile,
        Fraction dayOfYear,
        out Fraction subalpineConiferLai,
        out Fraction montanePineLai,
        out Fraction quakingAspenLai,
        out Fraction riparianShrubLai,
        out Fraction dryShrubLai,
        out Fraction meadowGrassLai,
        out Fraction deciduousPhenology,
        out Fraction grassCuringFrac)
    {
        Fraction coldSeasonDelayFrac = Fraction.One
            - ModelMath.SmoothStep(AlpineDelayMinGdd5, AlpineDelayMaxGdd5, profile.AnnualGdd5.DegreeDays());
        Fraction springShiftDays = coldSeasonDelayFrac * AlpineSpringDelayDays;
        Fraction autumnAdvanceDays = coldSeasonDelayFrac * AlpineAutumnAdvanceDays;

        Fraction springLeaf = ModelMath.SmoothStep(
            DeciduousLeafOutStartDoy + springShiftDays,
            DeciduousLeafOutFullDoy + springShiftDays,
            dayOfYear);
        Fraction autumnDrop = Fraction.One - ModelMath.SmoothStep(
            DeciduousLeafDropStartDoy - autumnAdvanceDays,
            DeciduousLeafDropEndDoy - autumnAdvanceDays,
            dayOfYear);
        deciduousPhenology = (springLeaf * autumnDrop).LimitTo(MinPhenologyFrac, Fraction.One);

        Fraction springGreen = ModelMath.SmoothStep(
            GrassGreenUpStartDoy + springShiftDays,
            GrassGreenUpFullDoy + springShiftDays,
            dayOfYear);
        Fraction autumnCure = ModelMath.SmoothStep(
            GrassAutumnCureStartDoy - autumnAdvanceDays,
            GrassAutumnCureEndDoy - autumnAdvanceDays,
            dayOfYear);
        grassCuringFrac = (DormantGrassCuringFrac - SpringGrassGreeningDrop * springGreen + AutumnGrassCuringRise * autumnCure)
            .LimitTo(MinGrassCuringFrac, MaxGrassCuringFrac);

        if (!profile.HasSoilCover)
        {
            subalpineConiferLai = montanePineLai = quakingAspenLai = Fraction.Zero;
            riparianShrubLai = dryShrubLai = meadowGrassLai = Fraction.Zero;
            return;
        }

        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;
        subalpineConiferLai = profile.SubalpineConiferBaseLai;
        montanePineLai = profile.MontanePineBaseLai;
        quakingAspenLai = profile.QuakingAspenBaseLai * deciduousPhenology;

        Fraction canopyShade = (-(BeerLambertExtinction * (subalpineConiferLai + montanePineLai + quakingAspenLai))).Exp();
        riparianShrubLai = (profile.RiparianShrubSuitability * RiparianShrubMaxPotentialLai * canopyShade * deciduousPhenology)
            .Min(specs[(int)PlantGuild.RiparianShrub].MaxLaiCap.Index());
        dryShrubLai = (profile.DryShrubSuitability * DryShrubMaxPotentialLai * canopyShade)
            .Min(specs[(int)PlantGuild.DryShrub].MaxLaiCap.Index());
        meadowGrassLai = (profile.MeadowGrassSuitability * MeadowGrassMaxPotentialLai * canopyShade
            * (Fraction.One - grassCuringFrac * GrassCuringLaiSuppression))
            .Min(specs[(int)PlantGuild.MeadowGrass].MaxLaiCap.Index());
    }

    private readonly struct EquilibriumCanopyProfile
    {
        public readonly Fraction KrummholzFactor;
        public readonly DegreeDaysC AnnualGdd5;
        public readonly Fraction SubalpineConiferBaseLai;
        public readonly Fraction MontanePineBaseLai;
        public readonly Fraction QuakingAspenBaseLai;
        public readonly Fraction RiparianShrubSuitability;
        public readonly Fraction DryShrubSuitability;
        public readonly Fraction MeadowGrassSuitability;
        public readonly bool HasSoilCover;

        public EquilibriumCanopyProfile(
            Fraction krummholzFactor,
            DegreeDaysC annualGdd5,
            Fraction subalpineConiferBaseLai,
            Fraction montanePineBaseLai,
            Fraction quakingAspenBaseLai,
            Fraction riparianShrubSuitability,
            Fraction dryShrubSuitability,
            Fraction meadowGrassSuitability,
            bool hasSoilCover)
        {
            KrummholzFactor = krummholzFactor;
            AnnualGdd5 = annualGdd5;
            SubalpineConiferBaseLai = subalpineConiferBaseLai;
            MontanePineBaseLai = montanePineBaseLai;
            QuakingAspenBaseLai = quakingAspenBaseLai;
            RiparianShrubSuitability = riparianShrubSuitability;
            DryShrubSuitability = dryShrubSuitability;
            MeadowGrassSuitability = meadowGrassSuitability;
            HasSoilCover = hasSoilCover;
        }
    }
}
