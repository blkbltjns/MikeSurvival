using System;

namespace MikeSurvival.Model;

/// <summary>
/// Compacted distant-cell hydrology and far-ring tree-impostor summary retained when a 54 m forest
/// cell is outside the active render horizon. Raw organism arrays are released and re-materialized
/// bit-identically from <c>worldSeed</c> on approach (design/ecohydrology-design.md).
/// </summary>
public readonly struct EcoCompactedCellSummary : IEquatable<EcoCompactedCellSummary>
{
    public readonly EcoGuildSlots<LeafAreaIndex> GuildLai;
    public readonly EcoGuildSlots<Meter> GuildMeanHeightMeters;
    public readonly EcoGuildSlots<Fraction> GuildPhenology;
    public readonly Meter CanopyLiquidWaterMeters;
    public readonly Meter CanopySnowSweMeters;
    public readonly BiomassKgPerM2 GrassLiveBiomassKgPerM2;
    public readonly BiomassKgPerM2 GrassCuredBiomassKgPerM2;
    public readonly Fraction GrassCuringFrac;
    public readonly PressureKpa RootCohesionKpa;
    public readonly Meter EffectiveRootDepthMeters;
    public readonly DegreeDaysC GrowingDegreeDaysC;
    public readonly WorldSeconds TimeSinceRainSeconds;
    public readonly int CellFeatureRevision;
    public readonly WorldTimeSeconds LastUpdatedWorldTimeSeconds;

    public EcoCompactedCellSummary(
        EcoGuildSlots<LeafAreaIndex> guildLai,
        EcoGuildSlots<Meter> guildMeanHeightMeters,
        EcoGuildSlots<Fraction> guildPhenology,
        Meter canopyLiquidWaterMeters,
        Meter canopySnowSweMeters,
        BiomassKgPerM2 grassLiveBiomassKgPerM2,
        BiomassKgPerM2 grassCuredBiomassKgPerM2,
        Fraction grassCuringFrac,
        PressureKpa rootCohesionKpa,
        Meter effectiveRootDepthMeters,
        DegreeDaysC growingDegreeDaysC,
        WorldSeconds timeSinceRainSeconds,
        int cellFeatureRevision,
        WorldTimeSeconds lastUpdatedWorldTimeSeconds)
    {
        GuildLai = guildLai;
        GuildMeanHeightMeters = guildMeanHeightMeters;
        GuildPhenology = guildPhenology;
        CanopyLiquidWaterMeters = canopyLiquidWaterMeters;
        CanopySnowSweMeters = canopySnowSweMeters;
        GrassLiveBiomassKgPerM2 = grassLiveBiomassKgPerM2;
        GrassCuredBiomassKgPerM2 = grassCuredBiomassKgPerM2;
        GrassCuringFrac = grassCuringFrac;
        RootCohesionKpa = rootCohesionKpa;
        EffectiveRootDepthMeters = effectiveRootDepthMeters;
        GrowingDegreeDaysC = growingDegreeDaysC;
        TimeSinceRainSeconds = timeSinceRainSeconds;
        CellFeatureRevision = cellFeatureRevision;
        LastUpdatedWorldTimeSeconds = lastUpdatedWorldTimeSeconds;
    }

    public LeafAreaIndex ConiferLai => GuildLai[PlantGuild.SubalpineConifer] + GuildLai[PlantGuild.MontanePine];
    public LeafAreaIndex AspenLai => GuildLai[PlantGuild.QuakingAspen];
    public LeafAreaIndex GrassLai => GuildLai[PlantGuild.MeadowGrass];
    public Fraction PhenologyFrac =>
        GuildLai[PlantGuild.QuakingAspen] > LeafAreaIndex.Zero
            ? GuildPhenology[PlantGuild.QuakingAspen]
            : GuildPhenology[PlantGuild.RiparianShrub];
    public LeafAreaIndex TotalLiveLai =>
        GuildLai.G0 + GuildLai.G1 + GuildLai.G2 + GuildLai.G3 + GuildLai.G4 + GuildLai.G5;

    /// <summary>Bit-exact IEEE-754 equality across all summary fields.</summary>
    public bool Equals(EcoCompactedCellSummary other)
        => CellFeatureRevision == other.CellFeatureRevision && EqualsPhysical(other);

    /// <summary>Bit-exact equality across all physical summary fields, excluding monotonic <see cref="CellFeatureRevision"/>.</summary>
    internal bool EqualsPhysical(EcoCompactedCellSummary other)
    {
        for (int g = 0; g < (int)PlantGuild.Count; g++)
        {
            if (GuildLai[g].Index() != other.GuildLai[g].Index()
                || GuildMeanHeightMeters[g].Meters() != other.GuildMeanHeightMeters[g].Meters()
                || GuildPhenology[g] != other.GuildPhenology[g])
                return false;
        }

        return CanopyLiquidWaterMeters.Meters() == other.CanopyLiquidWaterMeters.Meters() &&
            CanopySnowSweMeters.Meters() == other.CanopySnowSweMeters.Meters() &&
            GrassLiveBiomassKgPerM2.KgPerM2() == other.GrassLiveBiomassKgPerM2.KgPerM2() &&
            GrassCuredBiomassKgPerM2.KgPerM2() == other.GrassCuredBiomassKgPerM2.KgPerM2() &&
            GrassCuringFrac == other.GrassCuringFrac &&
            RootCohesionKpa.Kpa() == other.RootCohesionKpa.Kpa() &&
            EffectiveRootDepthMeters.Meters() == other.EffectiveRootDepthMeters.Meters() &&
            GrowingDegreeDaysC.DegreeDays() == other.GrowingDegreeDaysC.DegreeDays() &&
            TimeSinceRainSeconds.Seconds() == other.TimeSinceRainSeconds.Seconds() &&
            LastUpdatedWorldTimeSeconds.Seconds() == other.LastUpdatedWorldTimeSeconds.Seconds();
    }

    public override bool Equals(object? obj) => obj is EcoCompactedCellSummary other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(CellFeatureRevision, LastUpdatedWorldTimeSeconds, RootCohesionKpa);
}

/// <summary>Immutable baseline snapshot frozen at water-year start immediately after 300-year forest spin-up.</summary>
public sealed class EcoSpinupBaseline
{
    public EcoTree[] Trees { get; }
    public EcoShrubPatch[] Shrubs { get; }
    public EcoFallenLog[] FallenLogs { get; }
    public EcoStick[] Sticks { get; }
    public EcoStump[] Stumps { get; }
    public BiomassKgPerM2 GrassLiveBiomassKgPerM2 { get; }
    public BiomassKgPerM2 GrassCuredBiomassKgPerM2 { get; }
    public Fraction GrassCuringFrac { get; }
    public Fraction InitialSoilSaturationFrac { get; }
    public Meter RegolithDepthMeters { get; }
    public WorldTimeSeconds WaterYearStartWorldTime { get; }
    public EcoSiteCondition CoreSiteCondition { get; }

    public EcoSpinupBaseline(
        EcoTree[] trees,
        EcoShrubPatch[] shrubs,
        EcoFallenLog[] fallenLogs,
        EcoStick[] sticks,
        EcoStump[] stumps,
        BiomassKgPerM2 grassLiveBiomassKgPerM2,
        BiomassKgPerM2 grassCuredBiomassKgPerM2,
        Fraction grassCuringFrac,
        Fraction initialSoilSaturationFrac,
        Meter regolithDepthMeters,
        WorldTimeSeconds waterYearStartWorldTime,
        EcoSiteCondition coreSiteCondition)
    {
        Trees = trees ?? throw new ArgumentNullException(nameof(trees));
        Shrubs = shrubs ?? throw new ArgumentNullException(nameof(shrubs));
        FallenLogs = fallenLogs ?? throw new ArgumentNullException(nameof(fallenLogs));
        Sticks = sticks ?? throw new ArgumentNullException(nameof(sticks));
        Stumps = stumps ?? throw new ArgumentNullException(nameof(stumps));
        GrassLiveBiomassKgPerM2 = grassLiveBiomassKgPerM2;
        GrassCuredBiomassKgPerM2 = grassCuredBiomassKgPerM2;
        GrassCuringFrac = grassCuringFrac;
        InitialSoilSaturationFrac = initialSoilSaturationFrac;
        RegolithDepthMeters = regolithDepthMeters;
        WaterYearStartWorldTime = waterYearStartWorldTime;
        CoreSiteCondition = coreSiteCondition;
    }
}

/// <summary>
/// Discovery-order-invariant site physical properties sampled deterministically at (worldXMeters, worldZMeters)
/// from topography, geology, and equilibrium wetness.
/// </summary>
public readonly struct EcoSiteCondition : IEquatable<EcoSiteCondition>
{
    private static readonly Fraction MinHorizonSkyOpenFrac = Fraction.Of(0.2);
    private static readonly SpeedMps MinWindFloorMps = SpeedMps.Mps(Fraction.Of(0.25));
    private static readonly AngleRad MaxValidSlopeRad = AngleRad.Degrees(Fraction.Of(89.0));
    private static readonly AngleRad DefaultPrevailingWindYawRad = AngleRad.Radians(Fraction.Of(0.25));

    public readonly Meter ElevationMeters;
    public readonly AngleRad SlopeRad;
    /// <summary>+1 = due North (-Z), -1 = due South (+Z), 0 = flat or East/West.</summary>
    public readonly Fraction AspectNorthCos;
    /// <summary>+1 = due East (+X), -1 = due West (-X), 0 = flat or North/South.</summary>
    public readonly Fraction AspectEastSin;
    /// <summary>Unobstructed sky-open fraction in [0.2, 1.0]; 1.0 = full open horizon, 0.2 = heavily shaded valley wall.</summary>
    public readonly Fraction HorizonSkyOpenFrac;
    public readonly Meter RegolithDepthMeters;
    public readonly Fraction EquilSoilSaturationFrac;
    public readonly SpeedMps MeanWindSpeedMps;
    public readonly SpeedMps GustWindSpeedMps;
    public readonly AngleRad PrevailingWindYawRad;
    public readonly bool IsFluvialChannel;
    public readonly Meter WaterTableDepthMeters;
    public readonly Meter WorldXMeters;
    public readonly Meter WorldZMeters;
    public readonly bool HasWorldCoords;

    public Fraction SlopeFrac => SlopeRad.Tan();

    public EcoSiteCondition(
        Meter elevationMeters,
        AngleRad slopeRad,
        Fraction aspectNorthCos,
        Fraction horizonSkyOpenFrac,
        Meter regolithDepthMeters,
        Fraction equilSoilSaturationFrac,
        SpeedMps meanWindSpeedMps,
        SpeedMps gustWindSpeedMps,
        AngleRad prevailingWindYawRad,
        bool isFluvialChannel = false,
        Meter worldXMeters = default,
        Meter worldZMeters = default,
        Fraction? aspectEastSin = null,
        bool hasWorldCoords = false)
    {
        ElevationMeters = elevationMeters;
        SlopeRad = slopeRad.LimitTo(AngleRad.Zero, MaxValidSlopeRad);
        AspectNorthCos = aspectNorthCos.LimitTo(-Fraction.One, Fraction.One);
        AspectEastSin = aspectEastSin.HasValue
            ? aspectEastSin.Value.LimitTo(-Fraction.One, Fraction.One)
            : (Fraction.One - AspectNorthCos * AspectNorthCos).Max(Fraction.Zero).Sqrt();
        HorizonSkyOpenFrac = horizonSkyOpenFrac.LimitTo(MinHorizonSkyOpenFrac, Fraction.One);
        RegolithDepthMeters = Meter.Max(Meter.Zero, regolithDepthMeters);
        EquilSoilSaturationFrac = equilSoilSaturationFrac.Limit01();
        MeanWindSpeedMps = SpeedMps.Max(MinWindFloorMps, meanWindSpeedMps);
        GustWindSpeedMps = SpeedMps.Max(MeanWindSpeedMps, gustWindSpeedMps);
        PrevailingWindYawRad = prevailingWindYawRad;
        IsFluvialChannel = isFluvialChannel;
        WorldXMeters = worldXMeters;
        WorldZMeters = worldZMeters;
        HasWorldCoords = hasWorldCoords || worldXMeters != Meter.Zero || worldZMeters != Meter.Zero;
        WaterTableDepthMeters = EcohydrologySubCellState.ComputeWaterTableDepthMeters(RegolithDepthMeters, EquilSoilSaturationFrac);
    }

    public static EcoSiteCondition FromSlopeDegrees(
        Meter elevationMeters,
        Fraction slopeDegrees,
        Fraction aspectNorthCos,
        Fraction horizonSkyOpenFrac,
        Meter regolithDepthMeters,
        Fraction equilSoilSaturationFrac,
        SpeedMps meanWindSpeedMps,
        SpeedMps gustWindSpeedMps,
        AngleRad? prevailingWindYawRad = null,
        bool isFluvialChannel = false,
        Fraction? aspectEastSin = null) =>
        new EcoSiteCondition(
            elevationMeters,
            AngleRad.Degrees(slopeDegrees),
            aspectNorthCos,
            horizonSkyOpenFrac,
            regolithDepthMeters,
            equilSoilSaturationFrac,
            meanWindSpeedMps,
            gustWindSpeedMps,
            prevailingWindYawRad ?? DefaultPrevailingWindYawRad,
            isFluvialChannel,
            aspectEastSin: aspectEastSin);

    public bool Equals(EcoSiteCondition other) =>
        ElevationMeters.Meters() == other.ElevationMeters.Meters() &&
        SlopeRad.Radians() == other.SlopeRad.Radians() &&
        AspectNorthCos == other.AspectNorthCos &&
        AspectEastSin == other.AspectEastSin &&
        HorizonSkyOpenFrac == other.HorizonSkyOpenFrac &&
        RegolithDepthMeters.Meters() == other.RegolithDepthMeters.Meters() &&
        EquilSoilSaturationFrac == other.EquilSoilSaturationFrac &&
        MeanWindSpeedMps.Mps() == other.MeanWindSpeedMps.Mps() &&
        GustWindSpeedMps.Mps() == other.GustWindSpeedMps.Mps() &&
        PrevailingWindYawRad.Radians() == other.PrevailingWindYawRad.Radians() &&
        IsFluvialChannel == other.IsFluvialChannel &&
        WaterTableDepthMeters.Meters() == other.WaterTableDepthMeters.Meters() &&
        WorldXMeters.Meters() == other.WorldXMeters.Meters() &&
        WorldZMeters.Meters() == other.WorldZMeters.Meters() &&
        HasWorldCoords == other.HasWorldCoords;

    public override bool Equals(object? obj) => obj is EcoSiteCondition other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(ElevationMeters, SlopeRad, AspectNorthCos, RegolithDepthMeters);
}

/// <summary>Meteorological forcing for a single canonical ecohydrology tick (daily or sub-daily).</summary>
public readonly struct EcoMetTick
{
    public readonly int DayOfYear;
    public readonly TempC AirTempC;
    public readonly TempC DailyMinTempC;
    public readonly IrradianceWPerM2 SolarOpenWPerM2;
    public readonly Fraction RelativeHumidityFrac;
    public readonly PressureKpa VpdKpa;
    public readonly PressureKpa BarometricPressureKpa;
    public readonly SpeedMps OpenWindSpeedMps;
    public readonly AngleRad? WindYawRadians;
    public readonly Meter RainDepthMeters;
    public readonly Meter SnowSweDepthMeters;
    public readonly WorldSeconds DurationSeconds;

    public EcoMetTick(
        int dayOfYear,
        TempC airTempC,
        TempC dailyMinTempC,
        IrradianceWPerM2 solarOpenWPerM2,
        Fraction relativeHumidityFrac,
        PressureKpa vpdKpa,
        PressureKpa barometricPressureKpa,
        SpeedMps openWindSpeedMps,
        Meter rainDepthMeters,
        Meter snowSweDepthMeters,
        WorldSeconds durationSeconds,
        AngleRad? windYawRadians = null)
    {
        DayOfYear = dayOfYear;
        AirTempC = airTempC;
        DailyMinTempC = dailyMinTempC;
        SolarOpenWPerM2 = solarOpenWPerM2;
        RelativeHumidityFrac = relativeHumidityFrac.Limit01();
        VpdKpa = vpdKpa;
        BarometricPressureKpa = barometricPressureKpa;
        OpenWindSpeedMps = openWindSpeedMps;
        WindYawRadians = windYawRadians;
        RainDepthMeters = Meter.Max(Meter.Zero, rainDepthMeters);
        SnowSweDepthMeters = Meter.Max(Meter.Zero, snowSweDepthMeters);
        DurationSeconds = durationSeconds;
    }

    /// <summary>Adapts a <see cref="RockiesWeatherSample"/> from <see cref="RockiesWeatherModel.SampleAt"/> into an ecohydrology tick.</summary>
    public static EcoMetTick FromWeatherSample(
        in RockiesWeatherSample sample,
        int dayOfYear,
        TempC dailyMinTempC,
        Meter elevationAslMeters,
        WorldSeconds durationSeconds)
    {
        Fraction hours = durationSeconds.ToHours().Hours();
        Fraction mmToMeters = Fraction.Of(0.001);
        Meter rainM = Meter.Meters((sample.RainRateMmPerHour.MmPerHour() * hours * mmToMeters).Max(Fraction.Zero));
        Meter snowSweM = Meter.Meters(((sample.SnowSweRateMmPerHour + sample.GraupelRateMmPerHour).MmPerHour() * hours * mmToMeters).Max(Fraction.Zero));
        Fraction rh = sample.RelativeHumidityFrac.Limit01();
        PressureKpa es = EcoClimatePhysics.SatVaporPressure(sample.AirTempC);
        PressureKpa vpd = es * (Fraction.One - rh);
        PressureKpa pressure = sample.StationPressureKpa > PressureKpa.Zero
            ? sample.StationPressureKpa
            : EcoClimatePhysics.BarometricPressure(elevationAslMeters);
        IrradianceWPerM2 solar = sample.SolarRadiationWPerM2;
        return new EcoMetTick(
            dayOfYear,
            sample.AirTempC,
            dailyMinTempC,
            solar,
            rh,
            vpd,
            pressure,
            sample.WindSpeedMps,
            rainM,
            snowSweM,
            durationSeconds,
            AngleRad.Atan2(sample.SurfaceWindDirZFrac, sample.SurfaceWindDirXFrac));
    }
}

/// <summary>
/// Delegate supplying deterministic meteorological forcing for an ecohydrology tick, allowing
/// <see cref="EcohydrologyField"/> to run on either <see cref="EcoClimatePhysics.SampleDeterministicTick"/>
/// or <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/>.
/// </summary>
public delegate EcoMetTick EcoMetTickSampler(
    ulong worldSeed,
    WorldTimeSeconds worldTime,
    WorldSeconds durationSeconds,
    in EcoSiteCondition site,
    bool drySummerSpell);

/// <summary>
/// Pure deterministic convective cloud-to-ground lightning flash-density and polarity provider evaluated at
/// <c>(worldXMeters, worldZMeters)</c> and <paramref name="worldTime"/>.
/// Returns <c>true</c> when convective storm cells are active.
/// </summary>
public delegate bool EcoConvectiveLightningProvider(
    Meter worldXMeters,
    Meter worldZMeters,
    WorldTimeSeconds worldTime,
    out FlashDensityPerKm2PerHour flashDensityPerKm2PerHour,
    out Fraction positiveCgFrac);

/// <summary>12-month climatological summary driving 300-year forest spin-up steps.</summary>
public readonly struct EcoAnnualClimateSummary
{
    public readonly TempC GrowingMeanTempC;
    public readonly DegreeDaysC AnnualGdd5;
    public readonly PressureKpa GrowingVpdKpa;
    public readonly Fraction KrummholzHeightFactor;

    public EcoAnnualClimateSummary(
        TempC growingMeanTempC,
        DegreeDaysC annualGdd5,
        PressureKpa growingVpdKpa,
        Fraction krummholzHeightFactor)
    {
        GrowingMeanTempC = growingMeanTempC;
        AnnualGdd5 = annualGdd5;
        GrowingVpdKpa = growingVpdKpa;
        KrummholzHeightFactor = krummholzHeightFactor.Limit01();
    }
}

/// <summary>Cumulative water-mass and radiative-energy audit over a coupled ecohydrology run.</summary>
public struct EcoWaterEnergyAudit
{
    private static readonly Fraction TinyWaterBudgetMeters = Fraction.Of(1e-9);

    public Meter PrecipTotalMeters;
    public Meter CanopyEvapMeters;
    public Meter CanopySublMeters;
    public Meter TranspTotalMeters;
    public Meter BareSoilEvapMeters;
    public Meter SnowSublMeters;
    public Meter RunoffOutMeters;
    public Meter DrainageOutMeters;
    public IrradianceWPerM2 MaxRadiativeBalanceErrWPerM2;
    public Meter PeakGroundSweMeters;
    public Meter PeakDailySpringMeltMeters;
    public Fraction SummerSoilSatDaysSum;
    public Fraction SummerDaysElapsed;
    public int SaplingsRecruited;
    public Meter InitialStorageMeters;
    public Meter FinalStorageMeters;

    public readonly Fraction MeanSummerSoilSatFrac =>
        SummerDaysElapsed > Fraction.Zero ? SummerSoilSatDaysSum / SummerDaysElapsed : Fraction.Zero;

    public readonly Fraction RelativeWaterMassError
    {
        get
        {
            Meter dStorage = FinalStorageMeters - InitialStorageMeters;
            Meter netFlux = PrecipTotalMeters
                - CanopyEvapMeters
                - CanopySublMeters
                - TranspTotalMeters
                - BareSoilEvapMeters
                - SnowSublMeters
                - RunoffOutMeters
                - DrainageOutMeters;
            Meter absError = (dStorage - netFlux).Abs();
            Meter totalBudget = PrecipTotalMeters + InitialStorageMeters;
            if (totalBudget.Meters() <= TinyWaterBudgetMeters)
                return absError.Meters() <= TinyWaterBudgetMeters ? Fraction.Zero : Fraction.One;
            return absError / totalBudget;
        }
    }
}

/// <summary>
/// Read-only 54 m forest cell feature and ecohydrology coupling view returned by
/// <see cref="EcohydrologyField.GetCellFeatures(int, int, bool)"/> for hydrology, dynamic water,
/// micro-shelter, snowpack physics, and 3D terrain streaming.
/// </summary>
public readonly struct EcoCellFeaturesView
{
    public readonly int SubX;
    public readonly int SubZ;
    public readonly int CellFeatureRevision;
    public readonly WorldTimeSeconds LastUpdatedWorldTimeSeconds;
    public readonly bool IsMaterialized;
    public readonly ReadOnlyMemory<EcoTree> Trees;
    public ReadOnlyMemory<EcoTree> BaselineTrees { get; }
    public readonly ReadOnlyMemory<EcoShrubPatch> Shrubs;
    public readonly ReadOnlyMemory<EcoFallenLog> FallenLogs;
    public readonly ReadOnlyMemory<EcoStick> Sticks;
    public readonly ReadOnlyMemory<EcoStump> Stumps;
    public readonly EcoGuildSlots<LeafAreaIndex> GuildLai;
    public readonly EcoGuildSlots<Fraction> GuildPhenology;
    public readonly LeafAreaIndex ConiferLai;
    public readonly LeafAreaIndex AspenLai;
    public readonly LeafAreaIndex GrassLai;
    public readonly LeafAreaIndex TotalLiveLai;
    public readonly LeafAreaIndex WoodyLiveLai;
    public readonly LeafAreaIndex ActiveTranspirationLai;
    public readonly Fraction PhenologyFrac;
    public readonly Fraction GrassCuringFrac;
    public readonly Fraction CanopyTransmittanceFrac;
    public readonly Fraction WoodyTransmittanceFrac;
    public readonly Fraction CanopyInterceptionFrac;
    public readonly Fraction SubCanopyWindAttenuationFrac;
    public readonly BiomassKgPerM2 GrassLiveBiomassKgPerM2;
    public readonly BiomassKgPerM2 GrassCuredBiomassKgPerM2;
    public readonly PressureKpa RootCohesionKpa;
    public readonly AngleRad EffectiveBankAngleRadians;
    public readonly Meter EffectiveRootDepthMeters;
    public readonly WorldSeconds TimeSinceRainSeconds;

    public EcoCellFeaturesView(
        int subX,
        int subZ,
        int cellFeatureRevision,
        WorldTimeSeconds lastUpdatedWorldTimeSeconds,
        bool isMaterialized,
        ReadOnlyMemory<EcoTree> trees,
        ReadOnlyMemory<EcoShrubPatch> shrubs,
        ReadOnlyMemory<EcoFallenLog> fallenLogs,
        ReadOnlyMemory<EcoStick> sticks,
        ReadOnlyMemory<EcoStump> stumps,
        EcoGuildSlots<LeafAreaIndex> guildLai,
        EcoGuildSlots<Fraction> guildPhenology,
        LeafAreaIndex coniferLai,
        LeafAreaIndex aspenLai,
        LeafAreaIndex grassLai,
        LeafAreaIndex totalLiveLai,
        LeafAreaIndex woodyLiveLai,
        LeafAreaIndex activeTranspirationLai,
        Fraction phenologyFrac,
        Fraction grassCuringFrac,
        Fraction canopyTransmittanceFrac,
        Fraction woodyTransmittanceFrac,
        Fraction canopyInterceptionFrac,
        Fraction subCanopyWindAttenuationFrac,
        BiomassKgPerM2 grassLiveBiomassKgPerM2,
        BiomassKgPerM2 grassCuredBiomassKgPerM2,
        PressureKpa rootCohesionKpa,
        AngleRad effectiveBankAngleRadians,
        Meter effectiveRootDepthMeters,
        WorldSeconds timeSinceRainSeconds,
        ReadOnlyMemory<EcoTree> baselineTrees = default)
    {
        SubX = subX;
        SubZ = subZ;
        CellFeatureRevision = cellFeatureRevision;
        LastUpdatedWorldTimeSeconds = lastUpdatedWorldTimeSeconds;
        IsMaterialized = isMaterialized;
        Trees = trees;
        BaselineTrees = baselineTrees;
        Shrubs = shrubs;
        FallenLogs = fallenLogs;
        Sticks = sticks;
        Stumps = stumps;
        GuildLai = guildLai;
        GuildPhenology = guildPhenology;
        ConiferLai = coniferLai;
        AspenLai = aspenLai;
        GrassLai = grassLai;
        TotalLiveLai = totalLiveLai;
        WoodyLiveLai = woodyLiveLai;
        ActiveTranspirationLai = activeTranspirationLai;
        PhenologyFrac = phenologyFrac;
        GrassCuringFrac = grassCuringFrac;
        CanopyTransmittanceFrac = canopyTransmittanceFrac;
        WoodyTransmittanceFrac = woodyTransmittanceFrac;
        CanopyInterceptionFrac = canopyInterceptionFrac;
        SubCanopyWindAttenuationFrac = subCanopyWindAttenuationFrac;
        GrassLiveBiomassKgPerM2 = grassLiveBiomassKgPerM2;
        GrassCuredBiomassKgPerM2 = grassCuredBiomassKgPerM2;
        RootCohesionKpa = rootCohesionKpa;
        EffectiveBankAngleRadians = effectiveBankAngleRadians;
        EffectiveRootDepthMeters = effectiveRootDepthMeters;
        TimeSinceRainSeconds = timeSinceRainSeconds;
    }
}

/// <summary>
/// Precomputed per-tick atmospheric thermodynamics shared across 54 m forest cells so the fast
/// canopy-hydrology hot path performs zero redundant per-cell transcendental evaluations.
/// </summary>
public readonly struct CanopyWeatherTickCache
{
    private static readonly Fraction AirSpecificHeatJPerKgC = Fraction.Of(1005.0);
    private static readonly Fraction DryAirGasConstantKpaM3PerKgK = Fraction.Of(0.28705);
    private static readonly Fraction KelvinOffset = Fraction.Of(273.15);
    private static readonly Fraction PsychrometricCoeffPerC = Fraction.Of(0.000665); // gamma = 0.000665 * P_kPa [kPa/C]
    private static readonly RatePerSec BaseSnowUnloadRatePerSec = RatePerSec.PerSec(6.42e-7); // Hedstrom & Pomeroy (1998) 0.678 weekly retention
    private static readonly Fraction NetRadiationShareFrac = Fraction.Of(0.65);
    private static readonly SpeedMps SnowUnloadWindThresholdMps = SpeedMps.Mps(Fraction.Of(6.0));
    private static readonly DensityKgPerM3 MinFreshSnowDensityKgPerM3 = DensityKgPerM3.KgPerM3(50.0);
    private static readonly DensityKgPerM3 MaxFreshSnowDensityKgPerM3 = DensityKgPerM3.KgPerM3(250.0);

    public readonly EcoMetTick Met;
    public readonly VaporPressureSlopeKpaPerC SatVaporPressureSlopeKpaPerC;
    public readonly VaporPressureSlopeKpaPerC PsychrometricConstKpaPerC;
    public readonly DensityKgPerM3 AirDensityKgPerM3;
    /// <summary>Precomputed rho_a * c_p * VPD [W m^-2 (m/s)^-1 * kPa/C equivalent] for Penman-Monteith.</summary>
    public readonly Fraction AerodynamicVpdTerm;
    public readonly Fraction FreshSnowDensityFactor;
    public readonly Fraction BaseSnowUnloadFrac;
    public readonly IrradianceWPerM2 TotalNetRadiationWPerM2;
    public readonly EcoGuildSlots<Fraction> GuildHumidityResponseFrac;
    public readonly EcoGuildSlots<Fraction> GuildTempResponseFrac;

    public CanopyWeatherTickCache(in EcoMetTick met)
    {
        Met = met;
        SatVaporPressureSlopeKpaPerC = EcoClimatePhysics.VaporPressureSlope(met.AirTempC);
        PsychrometricConstKpaPerC = VaporPressureSlopeKpaPerC.KpaPerC(PsychrometricCoeffPerC * met.BarometricPressureKpa.Kpa());
        AirDensityKgPerM3 = DensityKgPerM3.KgPerM3(met.BarometricPressureKpa.Kpa() / (DryAirGasConstantKpaM3PerKgK * (met.AirTempC.Celsius() + KelvinOffset)));
        AerodynamicVpdTerm = AirDensityKgPerM3.KgPerM3() * AirSpecificHeatJPerKgC * met.VpdKpa.Kpa();

        Fraction expArg = Fraction.Min(Fraction.Of(5.0), met.AirTempC.Celsius() / Fraction.Of(2.6));
        DensityKgPerM3 freshSnowDensity = DensityKgPerM3.KgPerM3(Fraction.Of(67.9) + Fraction.Of(51.3) * expArg.Exp())
            .LimitTo(MinFreshSnowDensityKgPerM3, MaxFreshSnowDensityKgPerM3);
        FreshSnowDensityFactor = Fraction.Of(0.27) + Fraction.Of(46.0) / freshSnowDensity.KgPerM3();

        Fraction windBoost = met.OpenWindSpeedMps > SnowUnloadWindThresholdMps
            ? Fraction.One + Fraction.Of(0.35) * (met.OpenWindSpeedMps - SnowUnloadWindThresholdMps).Mps()
            : Fraction.One;
        BaseSnowUnloadFrac = Fraction.One - (-(BaseSnowUnloadRatePerSec * met.DurationSeconds) * windBoost).Exp();
        TotalNetRadiationWPerM2 = met.SolarOpenWPerM2 * NetRadiationShareFrac;

        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;
        GuildHumidityResponseFrac = new EcoGuildSlots<Fraction>(
            (-(specs[0].VpdDecayPerKpa * met.VpdKpa)).Exp(),
            (-(specs[1].VpdDecayPerKpa * met.VpdKpa)).Exp(),
            (-(specs[2].VpdDecayPerKpa * met.VpdKpa)).Exp(),
            (-(specs[3].VpdDecayPerKpa * met.VpdKpa)).Exp(),
            (-(specs[4].VpdDecayPerKpa * met.VpdKpa)).Exp(),
            (-(specs[5].VpdDecayPerKpa * met.VpdKpa)).Exp());

        GuildTempResponseFrac = new EcoGuildSlots<Fraction>(
            EcoGuildCatalog.BetaThermal(in specs[0], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in specs[1], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in specs[2], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in specs[3], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in specs[4], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in specs[5], met.AirTempC));
    }
}
