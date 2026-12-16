using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>
/// Precomputed per-tick synoptic thermodynamics shared across all 81 L3 (54 m) sub-cells of an L5 (486 m)
/// macro-cell or lockstep watershed batch so the fast canopy-hydrology hot path performs zero
/// redundant per-cell <c>Exp</c>/<c>Log</c> calls (design/ecohydrology-design.md §4–§5).
/// </summary>
public readonly struct EcoTickMetFrame
{
    private static readonly Fraction CpAirJPerKgC = Fraction.Of(1005.0);
    private static readonly Fraction RdKpaM3PerKgK = Fraction.Of(0.28705);
    private static readonly Fraction KelvinOffset = Fraction.Of(273.15);
    private static readonly Fraction PsychroCoeff = Fraction.Of(0.000665); // gamma = 0.000665 * P_kPa [kPa/C]
    private static readonly Fraction BaseSnowUnloadPerSec = Fraction.Of(6.42e-7); // Hedstrom & Pomeroy (1998) 0.678 weekly retention
    private static readonly Fraction NetRadiationShare = Fraction.Of(0.65);
    private static readonly SpeedMps SnowUnloadWindThresholdMps = SpeedMps.Mps(Fraction.Of(6.0));

    public readonly EcoMetTick Met;
    public readonly VaporPressureSlopeKpaPerC Delta;
    public readonly VaporPressureSlopeKpaPerC Gamma;
    public readonly DensityKgPerM3 RhoAir;
    /// <summary>Precomputed rho_a * c_p * VPD [W m^-2 (m/s)^-1 * kPa/C equivalent] for Penman-Monteith.</summary>
    public readonly Fraction RhoCpVpd;
    public readonly Fraction SnowRhoFactor;
    public readonly Fraction UnloadFracBase;
    public readonly IrradianceWPerM2 RNetTot;
    public readonly EcoGuildSlots<Fraction> Fvpd;
    public readonly EcoGuildSlots<Fraction> Ft;

    public EcoTickMetFrame(in EcoMetTick met)
    {
        Met = met;
        Delta = EcoClimatePhysics.VaporPressureSlope(met.AirTempC);
        Gamma = VaporPressureSlopeKpaPerC.KpaPerC(PsychroCoeff * met.BarometricPressureKpa.Kpa());
        RhoAir = DensityKgPerM3.KgPerM3(met.BarometricPressureKpa.Kpa() / (RdKpaM3PerKgK * (met.AirTempC.Celsius() + KelvinOffset)));
        RhoCpVpd = RhoAir.KgPerM3() * CpAirJPerKgC * met.VpdKpa.Kpa();

        Fraction expArg = Fraction.Min(Fraction.Of(5.0), met.AirTempC.Celsius() / Fraction.Of(2.6));
        DensityKgPerM3 rhoNew = DensityKgPerM3.KgPerM3(
            (Fraction.Of(67.9) + Fraction.Of(51.3) * expArg.Exp()).LimitTo(Fraction.Of(50.0), Fraction.Of(250.0)));
        SnowRhoFactor = Fraction.Of(0.27) + Fraction.Of(46.0) / rhoNew.KgPerM3();

        Fraction windBoost = met.OpenWindSpeedMps > SnowUnloadWindThresholdMps
            ? Fraction.One + Fraction.Of(0.35) * (met.OpenWindSpeedMps - SnowUnloadWindThresholdMps).Mps()
            : Fraction.One;
        UnloadFracBase = Fraction.One - (-BaseSnowUnloadPerSec * windBoost * met.DurationSeconds.Seconds()).Exp();
        RNetTot = met.SolarOpenWPerM2 * NetRadiationShare;

        Fraction vpdKpa = met.VpdKpa.Kpa();
        Fvpd = new EcoGuildSlots<Fraction>(
            (-EcoGuildCatalog.Specs[0].VpdDecayKdPerKpa * vpdKpa).Exp(),
            (-EcoGuildCatalog.Specs[1].VpdDecayKdPerKpa * vpdKpa).Exp(),
            (-EcoGuildCatalog.Specs[2].VpdDecayKdPerKpa * vpdKpa).Exp(),
            (-EcoGuildCatalog.Specs[3].VpdDecayKdPerKpa * vpdKpa).Exp(),
            (-EcoGuildCatalog.Specs[4].VpdDecayKdPerKpa * vpdKpa).Exp(),
            (-EcoGuildCatalog.Specs[5].VpdDecayKdPerKpa * vpdKpa).Exp());

        Ft = new EcoGuildSlots<Fraction>(
            EcoGuildCatalog.BetaThermal(in EcoGuildCatalog.Specs[0], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in EcoGuildCatalog.Specs[1], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in EcoGuildCatalog.Specs[2], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in EcoGuildCatalog.Specs[3], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in EcoGuildCatalog.Specs[4], met.AirTempC),
            EcoGuildCatalog.BetaThermal(in EcoGuildCatalog.Specs[5], met.AirTempC));
    }
}

/// <summary>
/// Tier-1 L3 (54 m) Unified Cell ecohydrology field and two-way hydrology coupling engine
/// (design/ecohydrology-design.md §2–§5):
/// - Rutter (1971) canopy rain interception
/// - Hedstrom &amp; Pomeroy (1998) / Pomeroy et al. (1998) snow interception, sublimation &amp; unloading
/// - Beer-Lambert shading into Hock (1999) snowmelt and Cionco (1978) wind attenuation
/// - Exact radiative energy conservation: sum(R_n,g) + R_n,soil == R_n,tot
/// - Jarvis-Stewart / Penman-Monteith multi-guild transpiration directly into SoilSaturationFrac
/// - Ritchie (1972) Stage-2 crusted bare-soil evaporation
/// - Wu et al. (1979) / Pollen &amp; Simon (2005) riparian root cohesion &amp; bank stability
/// - Midnight slow-ecology step: GDD_5/ChillDays phenology, BIOME-BGC grass + curing, gap recruitment
/// - Distant-cell compaction, bit-exact deterministic re-materialization, and backward day-jump replay
/// </summary>
public sealed class EcohydrologyField
{
    private static readonly Fraction RhoWaterTimesLambdaV = Fraction.Of(1000.0) * Fraction.Of(2.45e6); // 2.45e9 J/m^3
    private static readonly Fraction InvRhoWaterLambdaV = Fraction.One / RhoWaterTimesLambdaV;
    private static readonly Fraction KappaVonKarman = Fraction.Of(0.41);
    private static readonly SpecificLeafAreaM2PerKg GrassSla = SpecificLeafAreaM2PerKg.M2PerKg(14.5); // Running & Coughlan (1988)
    private static readonly Meter RainCapPerLaiMeters = Meter.Create(2.0e-4); // 0.2 mm / LAI (Rutter 1971)
    private static readonly WorldSeconds SecondsPerDay = WorldSeconds.Seconds(86400.0);
    private static readonly WorldSeconds MaxDryCrustDuration = WorldSeconds.Seconds(60.0 * 86400.0);
    private static readonly TempC ZeroC = TempC.C(0.0);
    private static readonly TempC FiveC = TempC.C(5.0);
    private static readonly TempC FourC = TempC.C(4.0);
    private static readonly TempC TwoC = TempC.C(2.0);
    private static readonly TempC TenC = TempC.C(10.0);
    private static readonly TempC HardFrostC = TempC.C(-4.0);
    private static readonly TempC AutumnFrostC = TempC.C(-3.0);
    private static readonly Meter SnowCoverThresholdMeters = Meter.Create(0.02);
    private static readonly Meter TranspSnowThresholdMeters = Meter.Create(0.02);
    private static readonly Meter BareSoilMinRegolithMeters = Meter.Create(0.02);
    private static readonly Meter RainResetThresholdMeters = Meter.Create(0.001);
    private static readonly Meter TinyStorageMeters = Meter.Create(1e-6);
    private static readonly Meter UpperSoilEvapDepthMeters = Meter.Create(0.25);
    private static readonly SpeedMps FreeConvectionWindFloorMps = SpeedMps.Mps(Fraction.Of(0.25));
    private static readonly SpeedMps SublWindFloorMps = SpeedMps.Mps(Fraction.Of(0.30));
    private static readonly ConductanceMps MinStomatalConductanceMps = ConductanceMps.Mps(1e-7);
    private static readonly ConductanceMps ActiveConductanceFloorMps = ConductanceMps.Mps(1e-8);
    private static readonly IrradianceWPerM2 MinTranspSolarWPerM2 = IrradianceWPerM2.WPerM2(1.0);
    private static readonly PressureKpa MinVpdForEtKpa = PressureKpa.Kpa(0.01);
    private static readonly PressureKpa MaxRootCohesionKpa = PressureKpa.Kpa(20.0);
    private static readonly PressureKpa BankErodibilityRefKpa = PressureKpa.Kpa(4.0);
    private static readonly Fraction BankShearBonusPerKpa = Fraction.Of(0.0035); // 3.5 Pa / kPa -> 0.0035 kPa / kPa
    private static readonly PressureKpa BankOverburdenRefKpa = PressureKpa.Kpa(18.8); // rho_b * g * H_bank
    private static readonly Fraction TanBankMin = AngleRad.Degrees(Fraction.Of(32.0)).Tan();
    private static readonly Fraction TanBankMax = AngleRad.Degrees(Fraction.Of(52.0)).Tan();
    private static readonly Fraction TwoThirds = Fraction.Of(2.0) / Fraction.Of(3.0);
    private static readonly LeafAreaIndex TinyLai = LeafAreaIndex.Of(1e-4);
    private static readonly BiomassKgPerM2 MinGrassLiveBiomass = BiomassKgPerM2.KgPerM2(0.002);
    private static readonly BiomassKgPerM2 SpringGrassSeedBiomass = BiomassKgPerM2.KgPerM2(0.012);
    private static readonly BiomassKgPerM2 GrassCapBiomass = BiomassKgPerM2.KgPerM2(0.24);
    private static readonly BiomassKgPerM2 CureMinBiomass = BiomassKgPerM2.KgPerM2(0.001);
    public const int MaxSticksPerCell = 128;
    public static readonly Meter StickSnowBurialDepthMeters = Meter.Create(0.08);
    public static readonly Fraction DeadwoodPruneDecayFrac = Fraction.Of(0.80);
    public static readonly Fraction GreenWoodInitialMoistureFrac = Fraction.Of(0.58);
    public static readonly Fraction SeasonedSnagMoistureFrac = Fraction.Of(0.20);
    public static readonly Fraction LightningExplosiveCurrentKiloAmps = Fraction.Of(32.0); // Cambial steam-flash shattering threshold [D]
    public static readonly WorldSeconds LightningSlotDuration = WorldSeconds.Seconds(10.0); // Canonical 10-s reference polling cadence [D]
    public static readonly WorldSeconds LightningBlockDuration = WorldSeconds.Seconds(1800.0); // 30-min canonical convective storm block [D]
    private const int LightningBlocksPerDay = 48;
    private const int MaxStrikesPerBlock = 6;
    private static readonly Fraction CanonicalDailyMinDropC = Fraction.Of(4.0);
    private static readonly Fraction QuarterFrac = Fraction.Of(0.25);
    private static readonly WorldSeconds QuarterDaySeconds = WorldSeconds.Seconds(21600.0);
    private static readonly Fraction CellAreaKm2 = WorldGrid.L3AreaM2.SquareMeters() / Fraction.Of(1_000_000.0);

    private static readonly Meter LogDecayRefDiameterMeters = Meter.Create(0.35);
    private static readonly WorldYears LogMinTauYears = WorldYears.Years(12.0);
    private static readonly WorldYears LogFallbackRefTauYears = WorldYears.Years(34.0);
    private static readonly Fraction LogRotStageSilverThreshold = Fraction.Of(0.25);
    private static readonly Fraction LogRotStageNurseThreshold = Fraction.Of(0.65);
    private static readonly Meter WindthrowRefDbhMeters = Meter.Create(0.30);
    private static readonly Meter WindthrowRefHeightMeters = Meter.Create(18.0);
    private static readonly AreaM2 WindthrowRefLeafAreaM2 = AreaM2.SquareMeters(160.0);
    private static readonly SpeedMps WindthrowRefSpeedMps = SpeedMps.Mps(Fraction.Of(32.0));
    private static readonly SpeedMps WindthrowMinSpeedMps = SpeedMps.Mps(Fraction.Of(6.0));
    private static readonly SpeedMps SnagMinCritSpeedMps = SpeedMps.Mps(Fraction.Of(4.0));
    private static readonly Meter LiveWindthrowMinHeightMeters = Meter.Create(6.0);
    private static readonly Meter AnchorRefRegolithMeters = Meter.Create(0.80);
    private static readonly Meter MinLogDbhMeters = Meter.Create(0.27);
    private static readonly Meter MinSnagDbhMeters = Meter.Create(0.22);
    private static readonly Meter StickRainSatDepthMeters = Meter.Create(0.012);
    private static readonly Meter StickRefRadiusMeters = Meter.Create(0.025);
    private static readonly Meter StickMinRadiusMeters = Meter.Create(0.015);
    private static readonly Fraction WoodDryDensityKgPerM3 = Fraction.Of(420.0);

    private static readonly BiomassKgPerM2 TinyBiomass = BiomassKgPerM2.KgPerM2(1e-6);

    private readonly ulong _worldSeed;
    private readonly Func<Meter, Meter, EcoSiteCondition> _siteSampler;
    private readonly Func<Meter, Meter, Meter, bool>? _stemPlacementFilter;
    private WorldTimeSeconds _waterYearStartWorldTime;
    private readonly int _spinupSteps;
    private EcoMetTickSampler _metSampler;
    private Func<Meter, Meter, Fraction>? _local2mSoilSaturationProvider;
    private Func<Meter, Meter, UnifiedCell2mClimateSummary>? _climateSummary2mProvider;
    private readonly ConcurrentDictionary<(int SubX, int SubZ), EcohydrologySubCellState> _cells = new();
    private readonly Dictionary<(int SubX, int SubZ), List<PlayerFellingStamp>> _fellingStamps = new();
    private readonly Dictionary<(int SubX, int SubZ), List<PlayerStickPickupStamp>> _stickPickupStamps = new();
    private readonly Dictionary<(int SubX, int SubZ), List<EcoLightningStrikeStamp>> _lightningStrikeStamps = new();
    private readonly object _stampsLock = new();
    internal EcoWindClimate? WindClimate { get; set; }
    private readonly ThreadLocal<EcoSpinupWorkspace> _threadWorkspace;
    private readonly ThreadLocal<List<(int SubX, int SubZ)>> _batchSortScratch = new(() => new List<(int SubX, int SubZ)>(256));
    private readonly ThreadLocal<List<EcoLightningStrikeStamp>> _lightningScheduleScratch = new(() => new List<EcoLightningStrikeStamp>(8));
    private int _globalCellFeatureRevision;

    public ulong WorldSeed => _worldSeed;
    public WorldTimeSeconds WaterYearStartWorldTime => _waterYearStartWorldTime;
    public int GlobalCellFeatureRevision => Volatile.Read(ref _globalCellFeatureRevision);
    public Func<Meter, Meter, Fraction>? Local2mSoilSaturationProvider => _local2mSoilSaturationProvider;
    public Func<Meter, Meter, UnifiedCell2mClimateSummary>? ClimateSummary2mProvider => _climateSummary2mProvider;

    public EcohydrologyField(
        ulong worldSeed,
        Func<Meter, Meter, EcoSiteCondition> siteSampler,
        WorldTimeSeconds? waterYearStartWorldTime = null,
        int spinupSteps = EcohydrologySpinupEngine.DefaultSpinupSteps,
        EcoMetTickSampler? metSampler = null,
        Func<Meter, Meter, Meter, bool>? stemPlacementFilter = null,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider = null,
        Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateSummary2mProvider = null)
    {
        _worldSeed = worldSeed;
        _threadWorkspace = new(() => new EcoSpinupWorkspace { WindClimate = this.WindClimate });
        _siteSampler = siteSampler ?? throw new ArgumentNullException(nameof(siteSampler));
        _stemPlacementFilter = stemPlacementFilter;
        _local2mSoilSaturationProvider = local2mSoilSaturationProvider;
        _climateSummary2mProvider = climateSummary2mProvider;
        _waterYearStartWorldTime = waterYearStartWorldTime ?? EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime;
        _spinupSteps = spinupSteps > 0
            ? spinupSteps
            : throw new ArgumentOutOfRangeException(nameof(spinupSteps), "spin-up steps must be positive.");
        _metSampler = metSampler ?? EcoClimatePhysics.SampleDeterministicTick;
    }

    internal EcoBaselineWindow? HistoricalWindow { get; init; }

    public bool HasCell(int subX, int subZ) => _cells.ContainsKey((subX, subZ))
        || HistoricalWindow?.TrySummary(subX, subZ, out _) == true;

    public bool TryGetCell(int subX, int subZ, out EcohydrologySubCellState? cell)
    {
        if (_cells.TryGetValue((subX, subZ), out cell)) return true;
        if (HistoricalWindow?.TrySummary(subX, subZ, out _) != true) return false;
        cell = GetOrSpinUpCell(subX, subZ);
        return true;
    }

    /// <summary>Aligns water-year anchor and meteorological sampler with an attached <see cref="RockiesWeatherModel"/>.</summary>
    public void ReanchorWeather(WorldTimeSeconds waterYearStartWorldTime, EcoMetTickSampler? metSampler = null)
    {
        lock (_initializations)
        {
            bool changed = _waterYearStartWorldTime != waterYearStartWorldTime;
            _waterYearStartWorldTime = waterYearStartWorldTime;
            if (metSampler is not null)
                _metSampler = metSampler;
            if (changed) InvalidateHistoricalInputs();
        }
    }

    /// <summary>
    /// Registers an optional exact 2 m soil saturation provider so every individual <see cref="EcoTree"/>,
    /// <see cref="EcoFallenLog"/>, <see cref="EcoStick"/>, and herbaceous patch samples its exact 2 m
    /// world coordinate moisture rather than the shared L3 (54 m) container average.
    /// </summary>
    public void SetLocal2mSoilSaturationProvider(Func<Meter, Meter, Fraction>? provider)
        => _local2mSoilSaturationProvider = provider;

    /// <summary>
    /// Registers an optional 1-climate-year 2 m climate summary provider driving 300-year
    /// <see cref="EcohydrologySpinupEngine"/> site moisture, snow-free length, and standing-water exclusion.
    /// </summary>
    public void SetClimateSummary2mProvider(Func<Meter, Meter, UnifiedCell2mClimateSummary>? provider)
    {
        lock (_initializations)
        {
            _climateSummary2mProvider = provider;
            InvalidateHistoricalInputs();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SampleLocalSoilSat(
        Meter xMeters,
        Meter zMeters,
        Func<Meter, Meter, Fraction>? local2mProvider,
        Fraction fallbackCellSat)
        => local2mProvider is not null ? local2mProvider(xMeters, zMeters).Limit01() : fallbackCellSat;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Meter ComputeWaterTableDepth(Meter regolithMeters, Fraction soilSatFrac)
    {
        Fraction satAboveFc = ((soilSatFrac - EcohydrologySubCellState.SFc) / (Fraction.One - EcohydrologySubCellState.SFc)).Limit01();
        return regolithMeters * (Fraction.One - satAboveFc);
    }

    /// <summary>
    /// Evaluates exact instantaneous Feddes hydraulic drought stress in [0, 1] for an individual
    /// <see cref="EcoTree"/> using its exact 2 m soil saturation when <paramref name="local2mSoilSaturationProvider"/>
    /// is supplied (or falling back to the owning L3 (54 m) container saturation).
    /// </summary>
    public static Fraction EvaluateTreeDroughtStress(
        EcohydrologySubCellState cell,
        in EcoTree tree,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider = null)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));
        if (tree.IsDead) return Fraction.One;
        Fraction localSat = SampleLocalSoilSat(tree.XMeters, tree.ZMeters, local2mSoilSaturationProvider, cell.SoilSaturationFrac);
        Meter localZWt = ComputeWaterTableDepth(cell.RegolithDepthMeters, localSat);
        ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)tree.Guild];
        Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in sp, localSat, cell.RegolithDepthMeters, localZWt);
        return (Fraction.One - fTheta).Limit01();
    }

    /// <summary>
    /// Samples exact 2 m local herbaceous/grass soil moisture, Feddes drought stress, and effective
    /// local curing fraction at <c>(xMeters, zMeters)</c> within <paramref name="cell"/>.
    /// </summary>
    public Fraction SampleLocalGrassMoistureAndCuringFrac(
        EcohydrologySubCellState cell,
        Meter xMeters,
        Meter zMeters,
        out Fraction localSoilSatFrac,
        out Fraction localGrassDroughtStressFrac)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));
        localSoilSatFrac = SampleLocalSoilSat(xMeters, zMeters, _local2mSoilSaturationProvider, cell.SoilSaturationFrac);
        Meter localZWt = ComputeWaterTableDepth(cell.RegolithDepthMeters, localSoilSatFrac);
        ref readonly EcoGuildSpec grassSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.MeadowGrass];
        Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in grassSpec, localSoilSatFrac, cell.RegolithDepthMeters, localZWt);
        localGrassDroughtStressFrac = (Fraction.One - fTheta).Limit01();
        return Fraction.Max(cell.GrassCuringFrac, localGrassDroughtStressFrac * Fraction.Of(0.85)).Limit01();
    }

    /// <summary>
    /// Builds the canonical daily <see cref="EcoMetTick"/> from a 4-quarter averaged
    /// <see cref="WatershedWeatherForcing"/> so stay-present midnight stepping, late materialization,
    /// and compacted replay share identical thermodynamics and <c>DailyMinTempC = AirTempC - 4 °C</c>.
    /// </summary>
    public static EcoMetTick BuildDailyEcoMetTickFromForcing(
        in EcoSiteCondition site,
        in WatershedWeatherForcing forcing,
        int dayOfYear)
    {
        PressureKpa es = EcoClimatePhysics.SatVaporPressure(forcing.AirTempC);
        PressureKpa vpd = es * (Fraction.One - forcing.RelativeHumidityFrac.Limit01());
        PressureKpa pressure = EcoClimatePhysics.BarometricPressure(site.ElevationMeters);
        Meter rainM = forcing.RainRateMps * SecondsPerDay;
        Meter snowM = forcing.SnowSweRateMps * SecondsPerDay;
        return new EcoMetTick(
            dayOfYear: dayOfYear,
            airTempC: forcing.AirTempC,
            dailyMinTempC: forcing.AirTempC - CanonicalDailyMinDropC,
            solarOpenWPerM2: forcing.SolarIrradianceWPerM2,
            relativeHumidityFrac: forcing.RelativeHumidityFrac,
            vpdKpa: vpd,
            barometricPressureKpa: pressure,
            openWindSpeedMps: forcing.WindSpeedMps,
            rainDepthMeters: rainM,
            snowSweDepthMeters: snowM,
            durationSeconds: SecondsPerDay,
            windYawRad: forcing.WindYawRad);
    }

    /// <summary>
    /// Samples the canonical 4-quarter diurnal-average daily <see cref="EcoMetTick"/> for
    /// <paramref name="dayStart"/> so <see cref="ReplayToWorldTime"/> and
    /// <see cref="PollLiveThunderstormStrikes(int, int, int, WorldTimeSeconds, WorldTimeSeconds, List{EcoLightningStrikeEvent}, bool)"/>
    /// produce bit-identical daily forcing.
    /// </summary>
    public static EcoMetTick SampleCanonicalDailyMet(
        EcoMetTickSampler sampler,
        ulong worldSeed,
        WorldTimeSeconds dayStart,
        in EcoSiteCondition site,
        bool drySummerSpell = false)
    {
        if (sampler is null) throw new ArgumentNullException(nameof(sampler));

        // Default EcoClimatePhysics daily sampler is unified onto exact 4 diurnal quadrature quarters (3h, 9h, 15h, 21h).
        if (sampler == (EcoMetTickSampler)EcoClimatePhysics.SampleDeterministicTick)
        {
            EcoMetTick q0 = sampler(worldSeed, dayStart, QuarterDaySeconds, in site, drySummerSpell);
            EcoMetTick q1 = sampler(worldSeed, dayStart + QuarterDaySeconds, QuarterDaySeconds, in site, drySummerSpell);
            EcoMetTick q2 = sampler(worldSeed, dayStart + QuarterDaySeconds * Fraction.Of(2.0), QuarterDaySeconds, in site, drySummerSpell);
            EcoMetTick q3 = sampler(worldSeed, dayStart + QuarterDaySeconds * Fraction.Of(3.0), QuarterDaySeconds, in site, drySummerSpell);

            TempC meanT = TempC.C(QuarterFrac * (q0.AirTempC.Celsius() + q1.AirTempC.Celsius() + q2.AirTempC.Celsius() + q3.AirTempC.Celsius()));
            Fraction meanRh = (QuarterFrac * (q0.RelativeHumidityFrac + q1.RelativeHumidityFrac + q2.RelativeHumidityFrac + q3.RelativeHumidityFrac)).Limit01();
            IrradianceWPerM2 meanSol = IrradianceWPerM2.WPerM2(QuarterFrac * (q0.SolarOpenWPerM2.WPerM2() + q1.SolarOpenWPerM2.WPerM2() + q2.SolarOpenWPerM2.WPerM2() + q3.SolarOpenWPerM2.WPerM2()));
            SpeedMps meanWind = SpeedMps.Mps(QuarterFrac * (q0.OpenWindSpeedMps.Mps() + q1.OpenWindSpeedMps.Mps() + q2.OpenWindSpeedMps.Mps() + q3.OpenWindSpeedMps.Mps()));
            Meter totalRain = q0.RainDepthMeters + q1.RainDepthMeters + q2.RainDepthMeters + q3.RainDepthMeters;
            Meter totalSnow = q0.SnowSweDepthMeters + q1.SnowSweDepthMeters + q2.SnowSweDepthMeters + q3.SnowSweDepthMeters;
            PressureKpa es = EcoClimatePhysics.SatVaporPressure(meanT);
            PressureKpa vpd = es * (Fraction.One - meanRh);
            PressureKpa pressure = EcoClimatePhysics.BarometricPressure(site.ElevationMeters);

            return new EcoMetTick(
                dayOfYear: q0.DayOfYear,
                airTempC: meanT,
                dailyMinTempC: meanT - CanonicalDailyMinDropC,
                solarOpenWPerM2: meanSol,
                relativeHumidityFrac: meanRh,
                vpdKpa: vpd,
                barometricPressureKpa: pressure,
                openWindSpeedMps: meanWind,
                rainDepthMeters: totalRain,
                snowSweDepthMeters: totalSnow,
                durationSeconds: SecondsPerDay);
        }

        EcoMetTick sampled = sampler(worldSeed, dayStart, SecondsPerDay, in site, drySummerSpell);
        return new EcoMetTick(
            dayOfYear: sampled.DayOfYear,
            airTempC: sampled.AirTempC,
            dailyMinTempC: sampled.AirTempC - CanonicalDailyMinDropC,
            solarOpenWPerM2: sampled.SolarOpenWPerM2,
            relativeHumidityFrac: sampled.RelativeHumidityFrac,
            vpdKpa: sampled.VpdKpa,
            barometricPressureKpa: sampled.BarometricPressureKpa,
            openWindSpeedMps: sampled.OpenWindSpeedMps,
            rainDepthMeters: sampled.RainDepthMeters,
            snowSweDepthMeters: sampled.SnowSweDepthMeters,
            durationSeconds: sampled.DurationSeconds,
            windYawRad: sampled.WindYawRad);
    }

    /// <summary>
    /// Creates an <see cref="EcoMetTickSampler"/> adapter backed by <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/>
    /// at the specified world coordinates using the exact canonical 4-quarter diurnal quadrature
    /// (<c>+3h, +9h, +15h, +21h</c>) matching <see cref="WatershedTickWeatherFrame"/> on daily ticks.
    /// </summary>
    public static EcoMetTickSampler CreateRockiesWeatherSampler(
        RockiesWeatherModel weatherModel,
        Meter xMeters,
        Meter zMeters)
    {
        if (weatherModel is null) throw new ArgumentNullException(nameof(weatherModel));
        Fraction startTotalDays = WatershedWeatherSamplers.ComputeImmutableStartTotalDays(weatherModel);
        Fraction daysPerYear = Fraction.Of(365.0);
        Fraction half = Fraction.Of(0.5);
        Fraction onePointFive = Fraction.Of(1.5);
        Fraction twoPointFive = Fraction.Of(2.5);
        Fraction threePointFive = Fraction.Of(3.5);
        return (ulong _, WorldTimeSeconds worldTime, WorldSeconds dt, in EcoSiteCondition site, bool _) =>
        {
            Fraction absDays = startTotalDays + worldTime.ToWorldDays();
            long yearIdx = (absDays / daysPerYear).FloorToLong();
            Fraction daysInYear = absDays - Fraction.Of(yearIdx) * daysPerYear;
            int doy = Math.Clamp(daysInYear.FloorToInt() + 1, 1, 365);
            if (dt >= SecondsPerDay)
            {
                WorldSeconds qDt = dt * QuarterFrac;
                RockiesWeatherSample s0 = weatherModel.SampleAt(xMeters, zMeters, site.ElevationMeters, worldTime + qDt * half);
                RockiesWeatherSample s1 = weatherModel.SampleAt(xMeters, zMeters, site.ElevationMeters, worldTime + qDt * onePointFive);
                RockiesWeatherSample s2 = weatherModel.SampleAt(xMeters, zMeters, site.ElevationMeters, worldTime + qDt * twoPointFive);
                RockiesWeatherSample s3 = weatherModel.SampleAt(xMeters, zMeters, site.ElevationMeters, worldTime + qDt * threePointFive);

                WatershedWeatherForcing f0 = WatershedWeatherForcing.FromRockiesSample(in s0);
                WatershedWeatherForcing f1 = WatershedWeatherForcing.FromRockiesSample(in s1);
                WatershedWeatherForcing f2 = WatershedWeatherForcing.FromRockiesSample(in s2);
                WatershedWeatherForcing f3 = WatershedWeatherForcing.FromRockiesSample(in s3);

                var avgForcing = new WatershedWeatherForcing(
                    airTempC: TempC.C(QuarterFrac * (f0.AirTempC.Celsius() + f1.AirTempC.Celsius() + f2.AirTempC.Celsius() + f3.AirTempC.Celsius())),
                    relativeHumidityFrac: QuarterFrac * (f0.RelativeHumidityFrac + f1.RelativeHumidityFrac + f2.RelativeHumidityFrac + f3.RelativeHumidityFrac),
                    solarIrradianceWPerM2: IrradianceWPerM2.WPerM2(QuarterFrac * (f0.SolarIrradianceWPerM2.WPerM2() + f1.SolarIrradianceWPerM2.WPerM2() + f2.SolarIrradianceWPerM2.WPerM2() + f3.SolarIrradianceWPerM2.WPerM2())),
                    rainRateMps: SpeedMps.Mps(QuarterFrac * (f0.RainRateMps.Mps() + f1.RainRateMps.Mps() + f2.RainRateMps.Mps() + f3.RainRateMps.Mps())),
                    snowSweRateMps: SpeedMps.Mps(QuarterFrac * (f0.SnowSweRateMps.Mps() + f1.SnowSweRateMps.Mps() + f2.SnowSweRateMps.Mps() + f3.SnowSweRateMps.Mps())),
                    windSpeedMps: SpeedMps.Mps(QuarterFrac * (f0.WindSpeedMps.Mps() + f1.WindSpeedMps.Mps() + f2.WindSpeedMps.Mps() + f3.WindSpeedMps.Mps())),
                    cloudCoverFrac: QuarterFrac * (f0.CloudCoverFrac + f1.CloudCoverFrac + f2.CloudCoverFrac + f3.CloudCoverFrac));

                return BuildDailyEcoMetTickFromForcing(in site, in avgForcing, doy);
            }

            RockiesWeatherSample sample = weatherModel.SampleAt(xMeters, zMeters, site.ElevationMeters, worldTime + dt * half);
            return EcoMetTick.FromWeatherSample(
                in sample,
                dayOfYear: doy,
                dailyMinTempC: sample.AirTempC - CanonicalDailyMinDropC,
                elevationAslMeters: site.ElevationMeters,
                durationSeconds: dt);
        };
    }

    // Share the physical initialization across background and foreground work.
    // Lazy lets the first consumer start it, even if that is a foreground request.
    // Keep it indexed until publication so a delayed writer cannot start a second spin.
    private readonly Dictionary<(int X, int Z), Initialization> _initializations = new();

    internal sealed class Initialization
    {
        internal readonly Lazy<Prepared> Result;
        internal int Users;
        internal Initialization(Func<Prepared> load) => Result = new Lazy<Prepared>(load);
    }

    // Capture the frozen population and summary before the live cell can be edited.
    internal sealed class Prepared
    {
        internal readonly EcohydrologySubCellState Cell;
        internal readonly EcoSpinupBaseline Baseline;
        internal readonly EcoCompactedCellSummary Summary;
        internal Prepared(EcohydrologySubCellState cell)
        {
            Cell = cell;
            Baseline = cell.Baseline ?? throw new InvalidOperationException("Missing historical baseline.");
            Summary = cell.ToCompactedSummary();
        }
    }

    private void InvalidateHistoricalInputs()
    {
        _initializations.Clear();
        HistoricalWindow?.Invalidate();
    }

    internal Initialization? Acquire((int X, int Z) page, out EcohydrologySubCellState? live)
    {
        lock (_initializations)
        {
            if (_cells.TryGetValue(page, out live)) return null;
            if (!_initializations.TryGetValue(page, out var job))
            {
                job = new Initialization(() => new Prepared(HistoricalWindow?.Restore(page.X, page.Z)
                    ?? SpinBaseline(page.X, page.Z)));
                _initializations.Add(page, job);
            }
            job.Users++;
            return job;
        }
    }

    internal void Release((int X, int Z) page, Initialization job)
    {
        lock (_initializations)
            if (--job.Users == 0 && _initializations.TryGetValue(page, out var current) && current == job)
                _initializations.Remove(page);
    }

    /// <summary>Obtain the live cell, promoting the exact prepared page or its one in-flight initialization.</summary>
    public EcohydrologySubCellState GetOrSpinUpCell(int subX, int subZ)
    {
        var page = (subX, subZ);
        if (_cells.TryGetValue(page, out var hit)) return hit;
        while (true)
        {
            var job = Acquire(page, out var live);
            if (job == null) return live!;
            try
            {
                var result = job.Result.Value;
                lock (_initializations)
                    if (_initializations.TryGetValue(page, out var current) && current == job)
                        return _cells.GetOrAdd(page, result.Cell);
            }
            finally { Release(page, job); }
        }
    }

    private EcohydrologySubCellState SpinBaseline(int subX, int subZ)
    {
        var cell = EcohydrologySpinupEngine.SpinUpCell(
            _worldSeed, subX, subZ, _siteSampler, _threadWorkspace.Value, _spinupSteps, _waterYearStartWorldTime,
            _climateSummary2mProvider);
        ApplyStemPlacementFilter(cell);
        return cell;
    }

    /// <summary>Compacts a distant cell outside the render horizon to its summary struct.</summary>
    public bool CompactCell(int subX, int subZ)
    {
        if (!_cells.TryGetValue((subX, subZ), out EcohydrologySubCellState? cell))
            return false;
        lock (cell)
        {
            cell.CompactForDistantStorage();
        }
        return true;
    }

    /// <summary>
    /// Ensures a cell is materialized; if previously compacted outside render range, re-runs
    /// deterministic spin-up from <see cref="WorldSeed"/> and replays cleanly to its
    /// <see cref="EcohydrologySubCellState.LastUpdatedWorldTime"/> with persisted felling stamps.
    /// </summary>
    public EcohydrologySubCellState EnsureMaterialized(
        int subX,
        int subZ,
        bool drySummerSpell = false,
        bool groundwaterBuffered = false,
        EcoMetTickSampler? metSampler = null)
    {
        var key = (subX, subZ);
        while (true)
        {
            EcohydrologySubCellState cell = GetOrSpinUpCell(subX, subZ);
            WorldTimeSeconds targetTime;
            lock (cell)
            {
                if (!cell.IsCompacted)
                    return cell;
                targetTime = cell.LastUpdatedWorldTime;
            }

            WorldTimeSeconds wyStart = _waterYearStartWorldTime;
            EcoMetTickSampler activeSampler = metSampler ?? _metSampler;
            EcohydrologySubCellState rebuilt = EcohydrologySpinupEngine.SpinUpCell(
                _worldSeed, subX, subZ, _siteSampler, _threadWorkspace.Value, _spinupSteps, wyStart,
                _climateSummary2mProvider);
            ApplyStemPlacementFilter(rebuilt);

            if (targetTime > wyStart)
            {
                EcoSiteCondition coreSite = rebuilt.CoreSiteCondition;
                PlayerFellingStamp[] stamps = GetFellingStampsForCell(subX, subZ);
                PlayerStickPickupStamp[] stickStamps = GetStickPickupStampsForCell(subX, subZ);
                EcoLightningStrikeStamp[] lightningStamps = GetLightningStrikeStampsForCell(subX, subZ);
                ReplayToWorldTime(
                    rebuilt, _worldSeed, in coreSite, wyStart, targetTime,
                    stamps, drySummerSpell, groundwaterBuffered, activeSampler, stickStamps, lightningStamps,
                    _local2mSoilSaturationProvider, _stemPlacementFilter);
            }

            lock (cell)
            {
                if (cell.IsCompacted
                    && _cells.TryGetValue(key, out EcohydrologySubCellState? current)
                    && ReferenceEquals(current, cell))
                {
                    _cells[key] = rebuilt;
                    return rebuilt;
                }
            }

            if (_cells.TryGetValue(key, out EcohydrologySubCellState? winner) && !winner.IsCompacted)
                return winner;
        }
    }

    /// <summary>
    /// Returns the clean read-only cell feature and ecohydrology coupling view for
    /// <c>IUnified2mHydrologySource</c>, <c>DynamicWaterField</c>, <c>MicroShelterField</c>, and <c>TerrainStreamer3D</c>.
    /// </summary>
    public EcoCellFeaturesView GetCellFeatures(int subX, int subZ, bool materializeIfCompacted = true)
    {
        EcohydrologySubCellState cell = materializeIfCompacted
            ? EnsureMaterialized(subX, subZ)
            : GetOrSpinUpCell(subX, subZ);
        lock (cell)
        {
            return cell.CreateFeaturesView();
        }
    }

    /// <summary>
    /// Returns the compacted/live canopy summary for an already-instantiated L3 (54 m) cell without
    /// spinning up or re-materializing distant cells (O(1), zero allocations).
    /// </summary>
    public bool TryGetCellSummary(int subX, int subZ, out EcoCompactedCellSummary summary)
    {
        if (!_cells.TryGetValue((subX, subZ), out EcohydrologySubCellState? cell))
        {
            summary = default;
            return HistoricalWindow?.TrySummary(subX, subZ, out summary) == true;
        }
        lock (cell)
        {
            summary = cell.CompactedSummary ?? cell.ToCompactedSummary();
            return true;
        }
    }

    /// <summary>
    /// Adapter matching <see cref="SubCellVegetationCouplingProvider"/> so unified 2 m hydrology
    /// reads live LAI, transmittance, wind attenuation, canopy conductance, and <see cref="EcohydrologySubCellState.DaysSinceRain"/>
    /// without double-interception or split-brain soil water.
    /// </summary>
    public SubCellVegetationCoupling GetVegetationCoupling(
        int worldSubX,
        int worldSubZ,
        WorldTimeSeconds tickStartTime,
        Fraction soilSaturationFrac)
    {
        EcohydrologySubCellState cell = GetOrSpinUpCell(worldSubX, worldSubZ);
        lock (cell)
        {
            return CreateVegetationCoupling(cell, soilSaturationFrac);
        }
    }

    /// <summary>
    /// Builds a <see cref="SubCellVegetationCoupling"/> snapshot from a single Tier-1 L3 (54 m) ecohydrology cell
    /// so external 2 m hydrology remains the sole soil-water/SWE authority.
    /// </summary>
    public static SubCellVegetationCoupling CreateVegetationCoupling(
        EcohydrologySubCellState cell,
        Fraction? externalSoilSaturationFrac = null)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));

        LeafAreaIndex overstoryLai = cell.ConiferLai + cell.AspenLai;
        LeafAreaIndex understoryLai = cell.GuildLai[(int)PlantGuild.RiparianShrub]
            + cell.GuildLai[(int)PlantGuild.DryShrub]
            + cell.GrassLai;
        LeafAreaIndex activeLai = cell.ActiveTranspirationLai;

        Fraction sSat = (externalSoilSaturationFrac ?? cell.SoilSaturationFrac).Limit01();
        Fraction satAboveFc = ((sSat - EcohydrologySubCellState.SFc) / (Fraction.One - EcohydrologySubCellState.SFc)).Limit01();
        Meter zWt = cell.RegolithDepthMeters * (Fraction.One - satAboveFc);

        ConductanceMps canopyCond = ConductanceMps.Zero;
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            LeafAreaIndex laiAct = cell.GuildLaiActive[g];
            if (laiAct <= TinyLai) continue;
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
            Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in sp, sSat, cell.RegolithDepthMeters, zWt);
            if (fTheta <= Fraction.Zero) continue;
            canopyCond = canopyCond + sp.GsMaxMps * (laiAct.Index() * fTheta);
        }

        // Hedstrom-Pomeroy fresh snow factor at typical Rockies rho_new = 85 kg/m^3 -> 0.27 + 46/85 = 0.8112
        Fraction refSnowRhoFactor = Fraction.Of(0.8112);
        return new SubCellVegetationCoupling(
            overstoryLai: overstoryLai,
            understoryLai: understoryLai,
            activeTranspirationLai: activeLai,
            overstoryCoverFrac: (Fraction.One - cell.WoodyTransmittance).Limit01(),
            canopyInterceptionFrac: (Fraction.One - cell.CanopyTransmittance).Limit01(),
            canopyTransmittance: cell.CanopyTransmittance,
            groundWindMultiplier: cell.SubCanopyWindAttenFrac,
            bareGroundFrac: cell.CanopyTransmittance,
            rainInterceptionCapacityMeters: RainCapPerLaiMeters * cell.TotalLiveLai.Index(),
            snowInterceptionCapacityMeters: cell.SnowCapBaseImaxMeters * refSnowRhoFactor,
            canopyConductanceMps: canopyCond,
            daysSinceRain: cell.DaysSinceRain / SecondsPerDay);
    }

    /// <summary>
    /// Synchronizes external authoritative soil saturation, ground SWE, and dry-crust duration from
    /// unified 2 m hydrology into <paramref name="cell"/> prior to running
    /// <see cref="StepDailySlowEcology"/> so slow ecology responds to coupled watershed hydrology
    /// with zero split-brain water state.
    /// </summary>
    public static void SyncExternalHydrology(
        EcohydrologySubCellState cell,
        Fraction soilSaturationFrac,
        Meter groundSweMeters,
        WorldSeconds daysSinceRain)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));
        Fraction clampedSat = soilSaturationFrac.Limit01();
        cell.SubsurfaceWaterMeters = cell.RegolithDepthMeters * (EcohydrologySubCellState.ThetaE * clampedSat);
        cell.GroundSweMeters = Meter.Max(Meter.Zero, groundSweMeters);
        cell.DaysSinceRain = WorldSeconds.Min(MaxDryCrustDuration, daysSinceRain);
    }

    /// <summary>Persists a player tree felling stamp and mutates the materialized cell immediately.</summary>
    public bool ApplyPlayerFelling(int subX, int subZ, PlayerFellingStamp stamp)
    {
        EcohydrologySubCellState cell = EnsureMaterialized(subX, subZ);
        bool applied;
        lock (cell)
        {
            applied = ApplyPlayerFelling(cell, stamp);
        }
        if (applied)
        {
            var key = (subX, subZ);
            lock (_stampsLock)
            {
                if (!_fellingStamps.TryGetValue(key, out List<PlayerFellingStamp>? list))
                {
                    list = new List<PlayerFellingStamp>();
                    _fellingStamps[key] = list;
                }
                list.Add(stamp);
                list.Sort(static (a, b) =>
                {
                    int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
                        ? 0
                        : (a.WorldTime < b.WorldTime ? -1 : 1);
                    return cmp != 0 ? cmp : a.TreeStableId.CompareTo(b.TreeStableId);
                });
            }
            Interlocked.Increment(ref _globalCellFeatureRevision);
        }
        return applied;
    }

    /// <summary>Persists a player stick-pickup stamp and removes the <see cref="EcoStick"/> immediately.</summary>
    public bool ApplyPlayerStickPickup(int subX, int subZ, PlayerStickPickupStamp stamp)
    {
        EcohydrologySubCellState cell = EnsureMaterialized(subX, subZ);
        bool applied;
        lock (cell)
        {
            applied = ApplyPlayerStickPickup(cell, stamp);
        }
        if (applied)
        {
            var key = (subX, subZ);
            lock (_stampsLock)
            {
                if (!_stickPickupStamps.TryGetValue(key, out List<PlayerStickPickupStamp>? list))
                {
                    list = new List<PlayerStickPickupStamp>();
                    _stickPickupStamps[key] = list;
                }
                list.Add(stamp);
                list.Sort(static (a, b) =>
                {
                    int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
                        ? 0
                        : (a.WorldTime < b.WorldTime ? -1 : 1);
                    return cmp != 0 ? cmp : a.StickStableId.CompareTo(b.StickStableId);
                });
            }
            Interlocked.Increment(ref _globalCellFeatureRevision);
        }
        return applied;
    }

    /// <summary>
    /// Restores a single materialized cell back to its immutable baseline when the coupled
    /// hydrology timeline executes a backward calendar jump.
    /// </summary>
    public void ResetCellToBaselineIfPresent(int subX, int subZ)
    {
        if (!_cells.TryGetValue((subX, subZ), out EcohydrologySubCellState? cell))
            return;

        bool restored = false;
        lock (cell)
        {
            if (!cell.IsCompacted && cell.Baseline is not null)
            {
                RestoreToBaseline(cell);
                restored = true;
            }
        }
        if (restored)
            Interlocked.Increment(ref _globalCellFeatureRevision);
    }

    /// <summary>
    /// Restores all loaded cells back to their immutable Oct-1 <see cref="EcoSpinupBaseline"/>
    /// (and drops compacted entries so they re-materialize cleanly at the water-year start)
    /// when a backward season or calendar jump resets the coupled hydrology timeline.
    /// </summary>
    public void ResetLoadedCellsToOct1Baseline()
    {
        bool anyRestored = false;
        foreach (KeyValuePair<(int SubX, int SubZ), EcohydrologySubCellState> kvp in _cells)
        {
            EcohydrologySubCellState cell = kvp.Value;
            lock (cell)
            {
                if (!cell.IsCompacted && cell.Baseline is not null)
                {
                    RestoreToBaseline(cell);
                    anyRestored = true;
                }
                else if (cell.IsCompacted)
                {
                    ((ICollection<KeyValuePair<(int SubX, int SubZ), EcohydrologySubCellState>>)_cells).Remove(kvp);
                    anyRestored = true;
                }
            }
        }
        if (anyRestored)
            Interlocked.Increment(ref _globalCellFeatureRevision);
    }

    private void ApplyStemPlacementFilter(EcohydrologySubCellState cell)
    {
        Func<Meter, Meter, Meter, bool>? filter = _stemPlacementFilter;
        if (filter is null || cell.IsCompacted)
            return;

        bool changed = false;
        Meter treeClearance = Meter.Create(0.5);
        Meter shrubClearance = Meter.Create(0.5);

        EcoTree[]? trees = cell.Trees;
        if (trees is not null && trees.Length > 0)
        {
            Span<bool> keepMask = trees.Length <= 512 ? stackalloc bool[trees.Length] : new bool[trees.Length];
            int keep = 0;
            for (int i = 0; i < trees.Length; i++)
            {
                bool ok = filter(trees[i].XMeters, trees[i].ZMeters, treeClearance);
                keepMask[i] = ok;
                if (ok) keep++;
            }
            if (keep < trees.Length)
            {
                EcoTree[] filtered = keep == 0 ? Array.Empty<EcoTree>() : new EcoTree[keep];
                int w = 0;
                for (int i = 0; i < trees.Length; i++)
                {
                    if (keepMask[i])
                        filtered[w++] = trees[i];
                }
                cell.Trees = filtered;
                changed = true;
            }
        }

        EcoShrubPatch[]? shrubs = cell.Shrubs;
        if (shrubs is not null && shrubs.Length > 0)
        {
            Span<bool> keepMask = shrubs.Length <= 512 ? stackalloc bool[shrubs.Length] : new bool[shrubs.Length];
            int keep = 0;
            for (int i = 0; i < shrubs.Length; i++)
            {
                bool ok = filter(shrubs[i].XMeters, shrubs[i].ZMeters, shrubClearance);
                keepMask[i] = ok;
                if (ok) keep++;
            }
            if (keep < shrubs.Length)
            {
                EcoShrubPatch[] filtered = keep == 0 ? Array.Empty<EcoShrubPatch>() : new EcoShrubPatch[keep];
                int w = 0;
                for (int i = 0; i < shrubs.Length; i++)
                {
                    if (keepMask[i])
                        filtered[w++] = shrubs[i];
                }
                cell.Shrubs = filtered;
                changed = true;
            }
        }

        if (changed)
        {
            if (cell.Baseline is EcoSpinupBaseline b)
            {
                cell.Baseline = new EcoSpinupBaseline(
                    waterYearStartWorldTime: b.WaterYearStartWorldTime,
                    regolithDepthMeters: b.RegolithDepthMeters,
                    initialSoilSaturationFrac: b.InitialSoilSaturationFrac,
                    coreSiteCondition: b.CoreSiteCondition,
                    trees: cell.Trees is null ? Array.Empty<EcoTree>() : (EcoTree[])cell.Trees.Clone(),
                    shrubs: cell.Shrubs is null ? Array.Empty<EcoShrubPatch>() : (EcoShrubPatch[])cell.Shrubs.Clone(),
                    fallenLogs: b.FallenLogs,
                    grassLiveBiomass: b.GrassLiveBiomass,
                    grassCuredBiomass: b.GrassCuredBiomass,
                    grassCuringFrac: b.GrassCuringFrac,
                    sticks: b.Sticks,
                    stumps: b.Stumps);
            }
            RecomputeAggregates(cell);
        }
    }

    /// <summary>
    /// Jumps a cell forward or backward to <paramref name="targetWorldTime"/> deterministically
    /// (restoring <see cref="EcoSpinupBaseline"/> on backward jumps and re-applying persisted
    /// felling stamps at or before <paramref name="targetWorldTime"/>).
    /// </summary>
    public EcoWaterEnergyAudit JumpCellToWorldTime(
        int subX,
        int subZ,
        WorldTimeSeconds targetWorldTime,
        bool drySummerSpell = false,
        bool groundwaterBuffered = false,
        EcoMetTickSampler? metSampler = null)
    {
        EcoMetTickSampler sampler = metSampler ?? _metSampler;
        EcohydrologySubCellState cell = EnsureMaterialized(subX, subZ, drySummerSpell, groundwaterBuffered, sampler);
        EcoSiteCondition site = cell.CoreSiteCondition;
        PlayerFellingStamp[] stamps = GetFellingStampsForCell(subX, subZ);
        PlayerStickPickupStamp[] stickStamps = GetStickPickupStampsForCell(subX, subZ);
        EcoLightningStrikeStamp[] lightningStamps = GetLightningStrikeStampsForCell(subX, subZ);
        return ReplayToWorldTime(
            cell, _worldSeed, in site, _waterYearStartWorldTime, targetWorldTime,
            stamps, drySummerSpell, groundwaterBuffered, sampler, stickStamps, lightningStamps,
            _local2mSoilSaturationProvider, _stemPlacementFilter);
    }

    /// <summary>
    /// Advances a batch of Tier-1 L3 (54 m) sub-cells in lockstep across one canonical tick in strict
    /// canonical global <c>(SubZ, SubX)</c> order (zero dictionary iteration dependence, zero per-tick scratch allocation).
    /// </summary>
    public void StepLockstepBatch(
        IReadOnlyList<(int SubX, int SubZ)> subCells,
        WorldTimeSeconds tickEndWorldTime,
        in EcoTickMetFrame frame,
        bool isMidnight,
        ref EcoWaterEnergyAudit audit,
        bool groundwaterBuffered = false)
    {
        if (subCells is null || subCells.Count == 0)
            return;

        List<(int SubX, int SubZ)> ordered = _batchSortScratch.Value!;
        ordered.Clear();
        if (ordered.Capacity < subCells.Count)
            ordered.Capacity = subCells.Count;
        for (int i = 0; i < subCells.Count; i++)
            ordered.Add(subCells[i]);
        ordered.Sort(static (a, b) =>
        {
            int cmpZ = a.SubZ.CompareTo(b.SubZ);
            return cmpZ != 0 ? cmpZ : a.SubX.CompareTo(b.SubX);
        });

        long dayIdx = (tickEndWorldTime - frame.Met.DurationSeconds).ToWorldDays().FloorToLong();
        for (int i = 0; i < ordered.Count; i++)
        {
            (int sx, int sz) = ordered[i];
            EcohydrologySubCellState cell = GetOrSpinUpCell(sx, sz);
            EcoSiteCondition site = cell.CoreSiteCondition;
            StepFastHydrologyFrame(cell, in site, in frame, ref audit, groundwaterBuffered);
            if (isMidnight)
                StepDailySlowEcology(cell, _worldSeed, dayIdx, in site, in frame.Met, ref audit,
                    local2mSoilSaturationProvider: _local2mSoilSaturationProvider,
                    stemPlacementFilter: _stemPlacementFilter);
            cell.LastUpdatedWorldTime = tickEndWorldTime;
        }
    }

    private PlayerFellingStamp[] GetFellingStampsForCell(int subX, int subZ)
    {
        lock (_stampsLock)
        {
            return _fellingStamps.TryGetValue((subX, subZ), out List<PlayerFellingStamp>? list)
                ? list.ToArray()
                : Array.Empty<PlayerFellingStamp>();
        }
    }

    private PlayerStickPickupStamp[] GetStickPickupStampsForCell(int subX, int subZ)
    {
        lock (_stampsLock)
        {
            return _stickPickupStamps.TryGetValue((subX, subZ), out List<PlayerStickPickupStamp>? list)
                ? list.ToArray()
                : Array.Empty<PlayerStickPickupStamp>();
        }
    }

    private EcoLightningStrikeStamp[] GetLightningStrikeStampsForCell(int subX, int subZ)
    {
        lock (_stampsLock)
        {
            return _lightningStrikeStamps.TryGetValue((subX, subZ), out List<EcoLightningStrikeStamp>? list)
                ? list.ToArray()
                : Array.Empty<EcoLightningStrikeStamp>();
        }
    }

    private bool HasLightningStrikeStamp(int subX, int subZ, WorldTimeSeconds worldTime, ulong strikeHash)
    {
        lock (_stampsLock)
        {
            if (!_lightningStrikeStamps.TryGetValue((subX, subZ), out List<EcoLightningStrikeStamp>? list))
                return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].StrikeHash == strikeHash && list[i].WorldTime == worldTime)
                    return true;
            }
            return false;
        }
    }

    private void RecordLightningStrikeStamp(int subX, int subZ, EcoLightningStrikeStamp stamp)
    {
        lock (_stampsLock)
        {
            if (!_lightningStrikeStamps.TryGetValue((subX, subZ), out List<EcoLightningStrikeStamp>? list))
            {
                list = new List<EcoLightningStrikeStamp>(4);
                _lightningStrikeStamps[(subX, subZ)] = list;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].StrikeHash == stamp.StrikeHash && list[i].WorldTime == stamp.WorldTime)
                    return;
            }
            list.Add(stamp);
            list.Sort(static (a, b) =>
            {
                int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
                    ? 0
                    : (a.WorldTime < b.WorldTime ? -1 : 1);
                return cmp != 0 ? cmp : a.StrikeHash.CompareTo(b.StrikeHash);
            });
        }
    }

    // -------------------------------------------------------------------------
    // Shared 1:1 History <-> Live Play Deadwood, Snag Toppling & EcoStick Laws
    // -------------------------------------------------------------------------

    /// <summary>Returns true when ground snow depth buries fine woody debris (&gt; 0.08 m).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsStickBuriedBySnow(Meter snowDepthMeters) => snowDepthMeters > StickSnowBurialDepthMeters;

    /// <summary>Deterministic per-snag maximum standing lifetime derived strictly from Guild and StableId.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears ComputeSnagMaxLifeYears(PlantGuild guild, ulong stableId)
    {
        ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)guild];
        Fraction uLife = EcoDeterministicHash.Slice16ToFraction(EcoDeterministicHash.FastMix(stableId ^ 0x5A610001UL), 16);
        return sp.SnagLifeMinYears + (sp.SnagLifeMaxYears - sp.SnagLifeMinYears) * uLife;
    }

    /// <summary>
    /// Deterministic per-snag maximum standing lifetime scaled modestly for thick heartwood boles
    /// (<c>DBH &gt; 0.35 m</c>; Everett et al. 1999; Garber et al. 2005).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears ComputeSnagMaxLifeYears(PlantGuild guild, ulong stableId, Meter dbhMeters)
    {
        WorldYears baseLife = ComputeSnagMaxLifeYears(guild, stableId);
        if (dbhMeters <= LogDecayRefDiameterMeters)
            return baseLife;
        Fraction excess = ((dbhMeters - LogDecayRefDiameterMeters) / LogDecayRefDiameterMeters).Limit01();
        return baseLife * (Fraction.One + Fraction.Of(0.25) * excess);
    }

    /// <summary>Deterministic weathered broken-top height multiplier in [0.68, 0.86) for newly formed standing snags.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ComputeSnagBrokenTopHeightFrac(ulong stableId)
    {
        Fraction uBreak = EcoDeterministicHash.Slice16ToFraction(EcoDeterministicHash.FastMix(stableId ^ 0x5A670901UL), 16);
        return Fraction.Of(0.55) + Fraction.Of(0.31) * uBreak;
    }

    /// <summary>
    /// Shared Harmon et al. (1986) / Kueppers et al. (2004) / Alban &amp; Pastor (1993) guild- and diameter-scaled
    /// exponential log decay (<c>tau = max(12, tau_ref,g * (D / 0.35 m)) yr</c>) executed identically during
    /// 300 yr spin-up and live daily stepping. Returns <c>false</c> when Class V collapse (<c>DecayFrac &gt;= 0.80</c>)
    /// is reached and the log should be pruned into duff/humus.
    /// </summary>
    public static bool TryAdvanceLogDecay(ref EcoFallenLog log, WorldYears dtYears, out bool rotStageChanged)
    {
        Fraction dtYrVal = dtYears.Years();
        if (dtYrVal <= Fraction.Zero)
        {
            rotStageChanged = false;
            return log.DecayFrac < DeadwoodPruneDecayFrac;
        }

        WorldYears refTau = EcoGuildCatalog.Specs[(int)log.Guild].LogDecayRefTauYears;
        if (refTau <= WorldYears.Zero)
            refTau = LogFallbackRefTauYears;
        WorldYears tauYr = WorldYears.Max(
            LogMinTauYears,
            refTau * ((log.RadiusMeters * Fraction.Of(2.0)) / LogDecayRefDiameterMeters));
        Fraction decayStep = Fraction.One - (-dtYrVal / tauYr.Years()).Exp();
        Fraction oldDecay = log.DecayFrac.Limit01();
        Fraction nextDecay = oldDecay + (Fraction.One - oldDecay) * decayStep;
        if (nextDecay >= DeadwoodPruneDecayFrac)
        {
            rotStageChanged = true;
            return false;
        }

        int oldStage = oldDecay < LogRotStageSilverThreshold ? 0 : (oldDecay < LogRotStageNurseThreshold ? 1 : 2);
        int nextStage = nextDecay < LogRotStageSilverThreshold ? 0 : (nextDecay < LogRotStageNurseThreshold ? 1 : 2);
        rotStageChanged = oldStage != nextStage;

        log.DecayFrac = nextDecay;
        Fraction fuelRetain = Fraction.One - decayStep;
        log.DryFuelKg = log.DryFuelKg * fuelRetain;
        log.DampFuelKg = log.DampFuelKg * fuelRetain;

        // Multi-year spin-up steps also season green logs toward equilibrium moisture (~0.24)
        if (dtYrVal >= Fraction.Of(0.5))
        {
            Fraction eqMoist = Fraction.Of(0.24);
            Fraction seasonStep = Fraction.One - (-dtYrVal / Fraction.Of(0.8)).Exp();
            Fraction curM = log.WoodMoistureFrac <= Fraction.Zero ? eqMoist : log.WoodMoistureFrac;
            log.WoodMoistureFrac = (curM + (eqMoist - curM) * seasonStep).LimitTo(Fraction.Of(0.08), Fraction.Of(0.90));
            RebalanceLogFuelFromMoisture(ref log);
        }
        return true;
    }

    /// <summary>
    /// Seasons/dries or wets an <see cref="EcoFallenLog"/> via diameter-scaled Fosberg (1970) /
    /// Nelson (2000) 1000-h coarse-woody-debris moisture dynamics, conserving total remaining wood
    /// mass while shifting damp greenwood into dry burnable fuel over dry months.
    /// </summary>
    public static void UpdateLogMoisture(
        ref EcoFallenLog log,
        in EcoMetTick dailyMet,
        Fraction canopyTransmittance,
        Fraction subCanopyWindAtten,
        Fraction soilSatFrac,
        Meter groundSweMeters)
    {
        Fraction dtDays = dailyMet.DurationSeconds / SecondsPerDay;
        if (dtDays <= Fraction.Zero)
            return;

        Fraction emcTarget = ComputeDeadFuelEmc(dailyMet.AirTempC, dailyMet.RelativeHumidityFrac);
        if (soilSatFrac > Fraction.Of(0.55))
        {
            Fraction wetExcess = ((soilSatFrac - Fraction.Of(0.55)) / Fraction.Of(0.45)).Limit01();
            emcTarget = emcTarget + Fraction.Of(0.22) * wetExcess;
        }
        if (groundSweMeters > SnowCoverThresholdMeters)
            emcTarget = Fraction.Max(emcTarget, Fraction.Of(0.42));

        // Fickian radial moisture diffusion lag scales quadratically with trunk diameter/radius (tau ~ D^2; ~42 d at R = 0.15 m)
        Fraction rRatio = log.RadiusMeters / Meter.Create(0.15);
        Fraction rScaleSq = (rRatio * rRatio).LimitTo(Fraction.Of(0.25), Fraction.Of(4.0));
        Fraction tauDays = Fraction.Of(42.0) * rScaleSq;

        Fraction solarWindBoost = Fraction.One;
        if (dailyMet.AirTempC > ZeroC && groundSweMeters <= SnowCoverThresholdMeters)
        {
            IrradianceWPerM2 iGround = dailyMet.SolarOpenWPerM2 * canopyTransmittance;
            SpeedMps uSub = dailyMet.OpenWindSpeedMps * subCanopyWindAtten;
            solarWindBoost = (Fraction.Of(0.75) + Fraction.Of(0.0022) * iGround.WPerM2() + Fraction.Of(0.12) * uSub.Mps())
                .LimitTo(Fraction.Of(0.5), Fraction.Of(2.2));
        }
        else
        {
            solarWindBoost = Fraction.Of(0.20);
        }

        // Rain wets outer shell slowly compared to fine sticks
        Fraction rainWet = (dailyMet.RainDepthMeters / Meter.Create(0.025)).Limit01() * Fraction.Of(0.05);
        Fraction curMoist = log.WoodMoistureFrac <= Fraction.Zero ? SeasonedSnagMoistureFrac : log.WoodMoistureFrac;
        Fraction mWetted = Fraction.Min(Fraction.Of(0.90), curMoist + rainWet);
        Fraction mNext = (emcTarget + (mWetted - emcTarget) * (-(dtDays * solarWindBoost) / tauDays).Exp())
            .LimitTo(Fraction.Of(0.06), Fraction.Of(0.90));
        log.WoodMoistureFrac = mNext;
        RebalanceLogFuelFromMoisture(ref log);
    }

    internal static void RebalanceLogFuelFromMoisture(ref EcoFallenLog log)
    {
        MassKg totalKg = log.DryFuelKg + log.DampFuelKg;
        if (totalKg <= MassKg.Zero)
            return;
        Fraction dryShare = (Fraction.One - Fraction.Of(1.35) * log.WoodMoistureFrac.Limit01()).Limit01();
        log.DryFuelKg = totalKg * dryShare;
        log.DampFuelKg = MassKg.Max(MassKg.Zero, totalKg - log.DryFuelKg);
        int dampByte = (log.WoodMoistureFrac * Fraction.Of(255.0) + Fraction.Of(0.5)).FloorToInt();
        log.DampFracByte = (byte)Math.Clamp(dampByte, 0, 255);
    }

    /// <summary>
    /// Colorado Front Range annual cloud-to-ground lightning flash density (flashes / km^2 / yr)
    /// anchored to López &amp; Holle (1986; 2–6 flashes/km^2/yr) scaled by elevation &amp; ridge exposure.
    /// </summary>
    public static Fraction ComputeAnnualCgFlashesPerKm2(in EcoSiteCondition site)
    {
        Fraction elevBoost = Fraction.One
            + Fraction.Of(0.35) * ((site.ElevationMeters.Meters() - Fraction.Of(2600.0)) / Fraction.Of(1000.0))
                .LimitTo(Fraction.Zero, Fraction.Of(1.2));
        Fraction ridgeBoost = Fraction.One
            + Fraction.Of(0.45) * ((site.MeanWindSpeedMps.Mps() - Fraction.Of(3.0)) / Fraction.Of(7.0))
                .Limit01();
        return (Fraction.Of(3.2) * elevBoost * ridgeBoost).LimitTo(Fraction.Of(2.0), Fraction.Of(6.5));
    }

    /// <summary>
    /// Live convective CG flash rate (flashes / km^2 / s) anchored to López &amp; Holle (1986) and
    /// Price &amp; Rind (1992) convective intensity scaling with precipitation rate, temperature, and ridge exposure.
    /// </summary>
    public static Fraction ComputeLiveCgFlashRatePerKm2PerSec(
        in EcoSiteCondition site,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate)
    {
        if (airTempC < TwoC)
            return Fraction.Zero;

        Fraction regimeMult = weatherRegime switch
        {
            RockiesWeatherRegime.SummerMonsoonStorm => Fraction.One,
            RockiesWeatherRegime.SpringUpslopeStorm => Fraction.Of(0.18),
            _ => Fraction.Zero,
        };
        if (regimeMult <= Fraction.Zero)
            return Fraction.Zero;

        Fraction topoScale = ComputeAnnualCgFlashesPerKm2(in site) / Fraction.Of(3.2);
        // Price & Rind (1992) nonlinear convective intensity scaling with rainfall rate & buoyancy
        Fraction rainIntensityFactor = (Fraction.One + precipRate.MmPerHour() / Fraction.Of(4.0)).Pow(Fraction.Of(1.35));
        Fraction thermalFactor = Fraction.One + ((airTempC.Celsius() - Fraction.Of(6.0)) / Fraction.Of(14.0)).Limit01();
        // Baseline 0.00018 flashes/km^2/s during active Front Range monsoon storm (~0.65-3.0 flashes/km^2/hr; Orville et al. 2002)
        return Fraction.Of(0.00018) * regimeMult * topoScale * rainIntensityFactor * thermalFactor;
    }

    /// <summary>
    /// Eriksson (1987) / IEC 62305-2 electrogeometric tree attractive collection weight proportional to
    /// <c>h^2 * C_d</c>, favoring tall emergent canopy trees and ridge-top trees over short saplings.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ComputeTreeAttractiveWeight(Meter heightMeters, Meter canopyMeanHeightMeters)
    {
        Fraction h = Fraction.Max(Fraction.Of(0.5), heightMeters.Meters());
        Fraction refH = Fraction.Max(Fraction.Of(4.0), canopyMeanHeightMeters.Meters());
        Fraction protrusion = Fraction.Max(Fraction.Zero, (h - refH) / refH);
        Fraction exposureCd = Fraction.One + Fraction.Of(0.85) * protrusion;
        return h * h * exposureCd;
    }

    /// <summary>
    /// Berger et al. (1975) / Rakov &amp; Uman (2003) log-normal first-return-stroke peak current (kA;
    /// median 30 kA, sigma_ln = 0.62) sampled deterministically via Box-Muller from a 64-bit hash.
    /// </summary>
    public static Fraction SampleLightningPeakCurrentKiloAmps(ulong hash)
    {
        Fraction u1 = Fraction.Max(Fraction.Of(1e-6), EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hash ^ 0x1A2B3C4DUL)));
        Fraction u2 = EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hash ^ 0x5E6F7A8BUL));
        Fraction z = (Fraction.Of(-2.0) * u1.Log()).Sqrt() * (Fraction.Of(2.0) * Fraction.Pi * u2).Cos();
        return (Fraction.Of(30.0) * (Fraction.Of(0.62) * z).Exp()).LimitTo(Fraction.Of(6.0), Fraction.Of(180.0));
    }

    /// <summary>Constructs a charred <see cref="EcoFallenLogSource.LightningStrike"/> fallen log.</summary>
    public static EcoFallenLog CreateLightningFallLog(
        ulong treeStableId,
        PlantGuild guild,
        Meter xMeters,
        Meter zMeters,
        Meter dbhMeters,
        Meter heightMeters,
        MassKg woodyBiomassKg,
        bool isLiveGreenWood,
        AngleRad prevailingWindYawRad)
    {
        Fraction initMoist = isLiveGreenWood ? GreenWoodInitialMoistureFrac : SeasonedSnagMoistureFrac;
        MassKg totalFuel = woodyBiomassKg * (isLiveGreenWood ? Fraction.Of(0.82) : Fraction.Of(0.75));
        var log = new EcoFallenLog
        {
            StableId = EcoDeterministicHash.FastMix(treeStableId ^ 0x11647F01UL),
            SourceTreeStableId = treeStableId,
            XMeters = xMeters,
            ZMeters = zMeters,
            LengthMeters = heightMeters * Fraction.Of(0.88),
            RadiusMeters = dbhMeters * Fraction.Of(0.50),
            FallYawRad = prevailingWindYawRad,
            DryFuelKg = totalFuel,
            DampFuelKg = MassKg.Zero,
            DecayFrac = isLiveGreenWood ? Fraction.Of(0.02) : Fraction.Of(0.18),
            WoodMoistureFrac = initMoist,
            Guild = guild,
            DampFracByte = 0,
            Source = EcoFallenLogSource.LightningStrike,
            DamageFlags = 1,
        };
        RebalanceLogFuelFromMoisture(ref log);
        return log;
    }

    /// <summary>
    /// Applies a single deterministic convective CG lightning strike directly to <paramref name="cell"/>
    /// using Eriksson (1987) <c>h^2</c> tree targeting and Berger et al. (1975) peak current cambial
    /// steam-flash damage (1:1 parity with 300 yr spin-up).
    /// </summary>
    public static EcoLightningStrikeEvent ApplyLightningStrikeToCell(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        ulong strikeHash,
        in EcoSiteCondition site,
        Fraction? peakCurrentOverrideKiloAmps = null)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));
        if (cell.Trees is null || cell.FallenLogs is null || cell.Stumps is null || cell.Sticks is null)
            throw new InvalidOperationException("Cannot apply lightning strike to a compacted cell; materialize first.");

        Fraction peakKa = peakCurrentOverrideKiloAmps ?? SampleLightningPeakCurrentKiloAmps(strikeHash);
        Fraction flashIntensity = (peakKa / Fraction.Of(80.0)).LimitTo(Fraction.Of(0.35), Fraction.One);
        ulong strikeId = EcoDeterministicHash.FastMix(strikeHash ^ 0x11647E7EUL);

        EcoTree[] trees = cell.Trees;
        if (trees.Length == 0)
        {
            Meter gx = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX) + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.Slice16ToFraction(strikeHash, 0);
            Meter gz = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ) + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.Slice16ToFraction(strikeHash, 16);
            return new EcoLightningStrikeEvent(
                strikeId, worldTime, cell.SubX, cell.SubZ, gx, gz, Meter.Zero,
                hitTreeStableId: 0, felledTree: false, scarredSnag: false, peakKa, flashIntensity);
        }

        // Compute mean canopy height & Eriksson h^2 attractive weights
        Fraction hSum = Fraction.Zero;
        for (int i = 0; i < trees.Length; i++)
            hSum = hSum + trees[i].HeightMeters.Meters();
        Meter canopyMeanH = Meter.Meters(hSum / Fraction.Of(trees.Length));

        Fraction totalWeight = Fraction.Zero;
        for (int i = 0; i < trees.Length; i++)
            totalWeight = totalWeight + ComputeTreeAttractiveWeight(trees[i].HeightMeters, canopyMeanH);

        Fraction uPick = EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.FastMix(strikeHash ^ 0x11647002UL)) * totalWeight;
        int hitIdx = trees.Length - 1;
        Fraction accum = Fraction.Zero;
        for (int i = 0; i < trees.Length; i++)
        {
            accum = accum + ComputeTreeAttractiveWeight(trees[i].HeightMeters, canopyMeanH);
            if (uPick <= accum)
            {
                hitIdx = i;
                break;
            }
        }

        EcoTree hitTree = trees[hitIdx];
        long dayIdx = worldTime.ToWorldDays().FloorToLong();
        Meter cellMinX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX);
        Meter cellMinZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ);
        Meter cellMaxX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubX);
        Meter cellMaxZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubZ);
        Fraction sSat = cell.SoilSaturationFrac;

        bool wasSnag = hitTree.IsSnag;
        bool explosiveShatter = wasSnag || peakKa >= LightningExplosiveCurrentKiloAmps;

        if (explosiveShatter)
        {
            // Remove tree/snag and spawn charred LightningStrike log + jagged split stump + shattered slash sticks
            // gated by MinLogDbhMeters (0.27 m) for 1:1 parity with EcohydrologySpinupEngine.
            EcoTree[] nextTrees = trees.Length == 1 ? Array.Empty<EcoTree>() : new EcoTree[trees.Length - 1];
            if (hitIdx > 0) Array.Copy(trees, 0, nextTrees, 0, hitIdx);
            if (hitIdx < trees.Length - 1) Array.Copy(trees, hitIdx + 1, nextTrees, hitIdx, trees.Length - hitIdx - 1);
            cell.Trees = nextTrees;

            if (hitTree.DbhMeters >= MinLogDbhMeters)
            {
                EcoFallenLog fallen = CreateLightningFallLog(
                    hitTree.StableId, hitTree.Guild, hitTree.XMeters, hitTree.ZMeters,
                    hitTree.DbhMeters, hitTree.HeightMeters, hitTree.WoodyBiomassKg,
                    isLiveGreenWood: !wasSnag, ComputeLightningFallYawRad(hitTree.StableId, strikeHash));

                EcoFallenLog[] nextLogs = new EcoFallenLog[cell.FallenLogs.Length + 1];
                Array.Copy(cell.FallenLogs, nextLogs, cell.FallenLogs.Length);
                nextLogs[nextLogs.Length - 1] = fallen;
                Array.Sort(nextLogs, static (a, b) => a.StableId.CompareTo(b.StableId));
                cell.FallenLogs = nextLogs;

                if (!wasSnag)
                {
                    EcoStump[] nextStumps = new EcoStump[cell.Stumps.Length + 1];
                    Array.Copy(cell.Stumps, nextStumps, cell.Stumps.Length);
                    nextStumps[nextStumps.Length - 1] = new EcoStump
                    {
                        StableId = EcoDeterministicHash.Mix64(hitTree.StableId ^ 0x11647571UL),
                        SourceTreeStableId = hitTree.StableId,
                        FelledAtWorldTime = worldTime,
                        XMeters = hitTree.XMeters,
                        ZMeters = hitTree.ZMeters,
                        DbhMeters = hitTree.DbhMeters,
                        Guild = hitTree.Guild,
                        RootDecayByte = 0,
                        StumpFlags = 1, // jagged lightning-split stump
                    };
                    Array.Sort(nextStumps, static (a, b) => a.StableId.CompareTo(b.StableId));
                    cell.Stumps = nextStumps;
                }

                if (cell.Sticks.Length < MaxSticksPerCell)
                {
                    EcoStick[] slashBuf = new EcoStick[6];
                    int slashCount = 0;
                    AppendImpactSlashSticks(
                        worldSeed, in fallen, dayIdx, sSat, slashBuf, ref slashCount, slashBuf.Length,
                        stickCountOverride: 6,
                        initialMoistureOverride: wasSnag ? SeasonedSnagMoistureFrac : GreenWoodInitialMoistureFrac);
                    int addCount = Math.Min(slashCount, MaxSticksPerCell - cell.Sticks.Length);
                    if (addCount > 0)
                    {
                        EcoStick[] nextSticks = new EcoStick[cell.Sticks.Length + addCount];
                        Array.Copy(cell.Sticks, nextSticks, cell.Sticks.Length);
                        for (int k = 0; k < addCount; k++)
                            nextSticks[cell.Sticks.Length + k] = ClampStickToCell(slashBuf[k], cellMinX, cellMinZ, cellMaxX, cellMaxZ);
                        Array.Sort(nextSticks, static (a, b) => a.StableId.CompareTo(b.StableId));
                        cell.Sticks = nextSticks;
                    }
                }
            }

            cell.AppliedLightningStrikeHashes ??= new HashSet<ulong>();
            cell.AppliedLightningStrikeHashes.Add(strikeHash);
            cell.CellFeatureRevision++;
            RecomputeAggregates(cell);
            return new EcoLightningStrikeEvent(
                strikeId, worldTime, cell.SubX, cell.SubZ,
                hitTree.XMeters, hitTree.ZMeters, hitTree.HeightMeters,
                hitTree.StableId, felledTree: true, scarredSnag: false, peakKa, flashIntensity);
        }
        else
        {
            // Moderate return stroke kills live tree standing as a spiral-scarred lightning snag (0.85x biomass)
            // when DbhMeters >= MinSnagDbhMeters (0.22 m); smaller saplings are removed cleanly (1:1 parity with spin-up).
            bool createdSnag = hitTree.DbhMeters >= MinSnagDbhMeters;
            if (createdSnag)
            {
                hitTree.DeadnessByte = 255;
                hitTree.LeafAreaM2 = AreaM2.Zero;
                hitTree.YearsSinceDeath = WorldYears.Zero;
                hitTree.HeightMeters = Meter.Max(Meter.Create(2.0), hitTree.HeightMeters * Fraction.Of(0.95));
                hitTree.CrownRadiusMeters = hitTree.CrownRadiusMeters * Fraction.Of(0.60);
                hitTree.WoodyBiomassKg = hitTree.WoodyBiomassKg * Fraction.Of(0.85);
                hitTree.LeanByte = (byte)Math.Min(255, hitTree.LeanByte + 20);
                hitTree.DamageFlags |= 1;
                trees[hitIdx] = hitTree;
            }
            else
            {
                EcoTree[] nextTrees = trees.Length == 1 ? Array.Empty<EcoTree>() : new EcoTree[trees.Length - 1];
                if (hitIdx > 0) Array.Copy(trees, 0, nextTrees, 0, hitIdx);
                if (hitIdx < trees.Length - 1) Array.Copy(trees, hitIdx + 1, nextTrees, hitIdx, trees.Length - hitIdx - 1);
                cell.Trees = nextTrees;
            }

            if (createdSnag && cell.Sticks.Length < MaxSticksPerCell)
            {
                var dummyLog = new EcoFallenLog
                {
                    StableId = hitTree.StableId ^ 0x116475C4UL,
                    SourceTreeStableId = hitTree.StableId,
                    XMeters = hitTree.XMeters,
                    ZMeters = hitTree.ZMeters,
                    LengthMeters = Meter.Max(Meter.Create(3.0), hitTree.CrownRadiusMeters * Fraction.Of(2.0)),
                    RadiusMeters = hitTree.DbhMeters * Fraction.Of(0.5),
                    FallYawRad = site.PrevailingWindYawRad,
                    DecayFrac = Fraction.Of(0.03),
                    Guild = hitTree.Guild,
                };
                EcoStick[] blastBuf = new EcoStick[3];
                int blastCount = 0;
                AppendImpactSlashSticks(
                    worldSeed, in dummyLog, dayIdx, sSat, blastBuf, ref blastCount, blastBuf.Length,
                    stickCountOverride: 3, initialMoistureOverride: GreenWoodInitialMoistureFrac);
                int addCount = Math.Min(blastCount, MaxSticksPerCell - cell.Sticks.Length);
                if (addCount > 0)
                {
                    EcoStick[] nextSticks = new EcoStick[cell.Sticks.Length + addCount];
                    Array.Copy(cell.Sticks, nextSticks, cell.Sticks.Length);
                    for (int k = 0; k < addCount; k++)
                        nextSticks[cell.Sticks.Length + k] = ClampStickToCell(blastBuf[k], cellMinX, cellMinZ, cellMaxX, cellMaxZ);
                    Array.Sort(nextSticks, static (a, b) => a.StableId.CompareTo(b.StableId));
                    cell.Sticks = nextSticks;
                }
            }

            cell.AppliedLightningStrikeHashes ??= new HashSet<ulong>();
            cell.AppliedLightningStrikeHashes.Add(strikeHash);
            cell.CellFeatureRevision++;
            RecomputeAggregates(cell);
            return new EcoLightningStrikeEvent(
                strikeId, worldTime, cell.SubX, cell.SubZ,
                hitTree.XMeters, hitTree.ZMeters, hitTree.HeightMeters,
                hitTree.StableId, felledTree: !createdSnag, scarredSnag: createdSnag, peakKa, flashIntensity);
        }
    }

    /// <summary>
    /// Derives the canonical deterministic daily convective thunderstorm window and intensity
    /// for cell <c>(subX, subZ)</c> on <paramref name="dayIndex"/> from <paramref name="dailyMet"/>
    /// so live polling and midnight/catch-up ecology evaluate the exact same storm window and flash rate.
    /// </summary>
    public static bool TryDeriveDailyConvectiveStorm(
        ulong worldSeed,
        int subX,
        int subZ,
        long dayIndex,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        out RockiesWeatherRegime weatherRegime,
        out TempC stormAirTempC,
        out PrecipRateMmPerHour stormPrecipRate,
        out int firstStormBlock,
        out int lastStormBlock)
    {
        // Spatially coherent convective storm-core overhead gate (~216 m x 216 m footprint; Orville et al. 2002 / López & Holle 1986):
        // Front Range sites experience an active CG storm core overhead on ~14% of rainy summer monsoon days,
        // matching annual 2.0-6.5 CG flashes/km^2/yr climatology 1:1 with ComputeAnnualCgFlashesPerKm2.
        ulong hCore = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647C02UL, subX >> 2, subZ >> 2, dayIndex, 0);
        bool stormCoreOverhead = EcoDeterministicHash.ToUnitFraction(hCore) < Fraction.Of(0.14);

        int doy = dailyMet.DayOfYear;
        if (doy < 155 || doy > 255
            || dailyMet.AirTempC < TempC.C(8.0)
            || dailyMet.RainDepthMeters < Meter.Create(0.004)
            || !stormCoreOverhead)
        {
            weatherRegime = RockiesWeatherRegime.ClearHigh;
            stormAirTempC = dailyMet.AirTempC;
            stormPrecipRate = PrecipRateMmPerHour.Zero;
            firstStormBlock = 0;
            lastStormBlock = -1;
            return false;
        }

        weatherRegime = RockiesWeatherRegime.SummerMonsoonStorm;
        stormAirTempC = dailyMet.AirTempC;

        // Deterministic Colorado Front Range afternoon convective window (13:00–17:00, 3 x 30-min blocks = 1.5 h)
        ulong hWin = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647C01UL, subX, subZ, dayIndex, 0);
        firstStormBlock = 26 + (int)(hWin % 6UL);
        const int StormBlocks = 3;
        lastStormBlock = firstStormBlock + StormBlocks - 1;

        Fraction stormHours = Fraction.Of(StormBlocks) * Fraction.Of(0.5);
        Fraction rainMm = dailyMet.RainDepthMeters.Meters() * Fraction.Of(1000.0);
        stormPrecipRate = PrecipRateMmPerHour.MmPerHour((rainMm / stormHours).LimitTo(Fraction.Of(1.5), Fraction.Of(45.0)));
        return ComputeLiveCgFlashRatePerKm2PerSec(in site, weatherRegime, stormAirTempC, stormPrecipRate) > Fraction.Zero;
    }

    /// <summary>Convenience overload defaulting cell coordinates to <c>(0, 0)</c>.</summary>
    public static bool TryDeriveDailyConvectiveStorm(
        ulong worldSeed,
        long dayIndex,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        out RockiesWeatherRegime weatherRegime,
        out TempC stormAirTempC,
        out PrecipRateMmPerHour stormPrecipRate,
        out int firstStormBlock,
        out int lastStormBlock)
        => TryDeriveDailyConvectiveStorm(
            worldSeed, 0, 0, dayIndex, in site, in dailyMet,
            out weatherRegime, out stormAirTempC, out stormPrecipRate,
            out firstStormBlock, out lastStormBlock);

    /// <summary>
    /// Pure Poisson-thinning strike generator for one canonical 30-minute block
    /// <paramref name="blockIndex"/> (<c>0..47</c>) of cell <c>(subX, subZ)</c> on <paramref name="dayIndex"/>.
    /// Produces exact Poisson(<c>rateKm2Sec * cellAreaKm2 * 1800 s</c>) arrival timestamps in
    /// <c>(blockStart, blockEnd)</c> with 100% cadence invariance and observer independence.
    /// </summary>
    public static int EvaluateDeterministicBlockStrikes(
        ulong worldSeed,
        int subX,
        int subZ,
        long dayIndex,
        int blockIndex,
        in EcoSiteCondition site,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate,
        List<EcoLightningStrikeStamp> scheduleOut)
    {
        if (scheduleOut is null) throw new ArgumentNullException(nameof(scheduleOut));
        if ((uint)blockIndex >= LightningBlocksPerDay)
            return 0;

        Fraction rateKm2Sec = ComputeLiveCgFlashRatePerKm2PerSec(in site, weatherRegime, airTempC, precipRate);
        if (rateKm2Sec <= Fraction.Zero)
            return 0;

        Fraction blockSec = LightningBlockDuration.Seconds();
        Fraction lambdaBlock = rateKm2Sec * CellAreaKm2 * blockSec;
        if (lambdaBlock <= Fraction.Zero)
            return 0;

        WorldTimeSeconds blockStart = WorldTimeSeconds.FromDays(Fraction.Of(dayIndex))
            + WorldSeconds.Seconds(Fraction.Of(blockIndex) * blockSec);
        Fraction accumExp = Fraction.Zero;
        int added = 0;

        for (int k = 0; k < MaxStrikesPerBlock; k++)
        {
            ulong hArr = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647A11UL, subX, subZ, dayIndex, (blockIndex << 4) | k);
            Fraction uArr = Fraction.Max(Fraction.Of(1e-9), EcoDeterministicHash.ToUnitFraction(hArr));
            accumExp = accumExp - uArr.Log();
            if (accumExp >= lambdaBlock)
                break;

            ulong strikeHash = EcoDeterministicHash.FastMix(hArr ^ 0x11647B22UL);
            Fraction fracInBlock = EcoDeterministicHash.Slice16ToFraction(strikeHash, 32);
            int offsetSec = 1 + (fracInBlock * Fraction.Of(1799.0)).FloorToInt();
            WorldTimeSeconds strikeTime = blockStart + WorldSeconds.Seconds(Fraction.Of(offsetSec));
            Fraction peakKa = SampleLightningPeakCurrentKiloAmps(strikeHash);
            scheduleOut.Add(new EcoLightningStrikeStamp(strikeTime, strikeHash, peakKa));
            added++;
        }

        return added;
    }

    /// <summary>
    /// Evaluates the single canonical, strictly observer-independent per-cell, per-day convective CG
    /// lightning strike schedule for cell <c>(subX, subZ)</c> on <paramref name="dayIndex"/>
    /// driven by <paramref name="dailyMet"/>. Shared identically by live polling, midnight ecology,
    /// watershed catch-up, and backward-jump replay.
    /// </summary>
    public static int EvaluateDeterministicCellDayStrikes(
        ulong worldSeed,
        int subX,
        int subZ,
        long dayIndex,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        List<EcoLightningStrikeStamp> scheduleOut)
    {
        if (scheduleOut is null) throw new ArgumentNullException(nameof(scheduleOut));
        if (!TryDeriveDailyConvectiveStorm(
            worldSeed, subX, subZ, dayIndex, in site, in dailyMet,
            out RockiesWeatherRegime weatherRegime,
            out TempC stormAirTempC,
            out PrecipRateMmPerHour stormPrecipRate,
            out int firstBlock,
            out int lastBlock))
        {
            return 0;
        }

        return EvaluateDeterministicCellDayStrikes(
            worldSeed, subX, subZ, dayIndex, in site,
            weatherRegime, stormAirTempC, stormPrecipRate,
            firstBlock, lastBlock, scheduleOut);
    }

    /// <summary>
    /// Evaluates the canonical per-cell, per-day CG lightning strike schedule across
    /// <c>[firstBlockInclusive, lastBlockInclusive]</c> for explicit weather forcing, sorted
    /// strictly chronologically by <c>(WorldTime, StrikeHash)</c>.
    /// </summary>
    public static int EvaluateDeterministicCellDayStrikes(
        ulong worldSeed,
        int subX,
        int subZ,
        long dayIndex,
        in EcoSiteCondition site,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate,
        int firstBlockInclusive,
        int lastBlockInclusive,
        List<EcoLightningStrikeStamp> scheduleOut)
    {
        if (scheduleOut is null) throw new ArgumentNullException(nameof(scheduleOut));
        int b0 = Math.Max(0, firstBlockInclusive);
        int b1 = Math.Min(LightningBlocksPerDay - 1, lastBlockInclusive);
        if (b1 < b0)
            return 0;

        int startCount = scheduleOut.Count;
        for (int b = b0; b <= b1; b++)
        {
            EvaluateDeterministicBlockStrikes(
                worldSeed, subX, subZ, dayIndex, b, in site,
                weatherRegime, airTempC, precipRate, scheduleOut);
        }

        int added = scheduleOut.Count - startCount;
        if (added > 1)
        {
            scheduleOut.Sort(startCount, added, Comparer<EcoLightningStrikeStamp>.Create(static (a, b) =>
            {
                int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
                    ? 0
                    : (a.WorldTime < b.WorldTime ? -1 : 1);
                return cmp != 0 ? cmp : a.StrikeHash.CompareTo(b.StrikeHash);
            }));
        }
        return added;
    }

    /// <summary>
    /// Deterministically polls the canonical per-cell, per-day convective CG lightning schedule in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// <c>(centerSubX, centerSubZ)</c> using the attached meteorological sampler (100% observer-independent
    /// with <see cref="StepDailySlowEcology"/> and <see cref="ReplayToWorldTime"/>).
    /// </summary>
    public int PollLiveThunderstormStrikes(
        int centerSubX,
        int centerSubZ,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        List<EcoLightningStrikeEvent> eventsOut,
        bool drySummerSpell = false)
    {
        if (eventsOut is null) throw new ArgumentNullException(nameof(eventsOut));
        if (windowEnd <= windowStart || cellRadius < 0)
            return 0;

        long firstDay = windowStart.ToWorldDays().FloorToLong();
        long lastDay = windowEnd.ToWorldDays().FloorToLong();
        if (windowEnd == WorldTimeSeconds.FromDays(Fraction.Of(lastDay)))
            lastDay--;
        if (lastDay < firstDay)
            return 0;

        EcoMetTickSampler activeSampler = _metSampler;
        List<EcoLightningStrikeStamp> schedule = _lightningScheduleScratch.Value!;
        int emitted = 0;

        for (long dayIdx = firstDay; dayIdx <= lastDay; dayIdx++)
        {
            WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(Fraction.Of(dayIdx));
            for (int dz = -cellRadius; dz <= cellRadius; dz++)
            {
                int sz = centerSubZ + dz;
                for (int dx = -cellRadius; dx <= cellRadius; dx++)
                {
                    int sx = centerSubX + dx;
                    if (!_cells.TryGetValue((sx, sz), out EcohydrologySubCellState? cell))
                        continue;

                    schedule.Clear();
                    List<EcoLightningStrikeStamp>? treeStampsToRecord = null;
                    lock (cell)
                    {
                        if (cell.IsCompacted)
                            continue;

                        EcoSiteCondition site = cell.CoreSiteCondition;
                        EcoMetTick dailyMet = SampleCanonicalDailyMet(activeSampler, _worldSeed, dayStart, in site, drySummerSpell);
                        if (EvaluateDeterministicCellDayStrikes(_worldSeed, sx, sz, dayIdx, in site, in dailyMet, schedule) == 0)
                            continue;

                        for (int s = 0; s < schedule.Count; s++)
                        {
                            EcoLightningStrikeStamp st = schedule[s];
                            if (st.WorldTime <= windowStart || st.WorldTime > windowEnd)
                                continue;
                            if (cell.AppliedLightningStrikeHashes is not null && cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash))
                                continue;
                            if (HasLightningStrikeStamp(sx, sz, st.WorldTime, st.StrikeHash))
                                continue;

                            EcoLightningStrikeEvent ev = ApplyLightningStrikeToCell(
                                cell, _worldSeed, st.WorldTime, st.StrikeHash, in site, st.PeakCurrentKiloAmps);
                            if (ev.HitTreeStableId != 0)
                            {
                                treeStampsToRecord ??= new List<EcoLightningStrikeStamp>(2);
                                treeStampsToRecord.Add(st);
                            }
                            eventsOut.Add(ev);
                            emitted++;
                        }
                    }

                    if (treeStampsToRecord is not null)
                    {
                        for (int k = 0; k < treeStampsToRecord.Count; k++)
                            RecordLightningStrikeStamp(sx, sz, treeStampsToRecord[k]);
                        Interlocked.Increment(ref _globalCellFeatureRevision);
                    }
                }
            }
        }

        if (emitted > 1)
        {
            int startIdx = eventsOut.Count - emitted;
            eventsOut.Sort(startIdx, emitted, Comparer<EcoLightningStrikeEvent>.Create(static (a, b) =>
            {
                int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
                    ? 0
                    : (a.WorldTime < b.WorldTime ? -1 : 1);
                if (cmp != 0) return cmp;
                int cmpZ = a.SubZ.CompareTo(b.SubZ);
                if (cmpZ != 0) return cmpZ;
                int cmpX = a.SubX.CompareTo(b.SubX);
                return cmpX != 0 ? cmpX : a.StrikeId.CompareTo(b.StrikeId);
            }));
        }

        return emitted;
    }

    /// <summary>
    /// Deterministically polls the canonical convective CG lightning schedule in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// <c>(centerSubX, centerSubZ)</c> for explicit weather forcing, mutating any struck cell
    /// immediately (bumping <see cref="EcohydrologySubCellState.CellFeatureRevision"/>) and emitting
    /// <see cref="EcoLightningStrikeEvent"/> records for 3D bolt &amp; speed-of-sound thunder playback.
    /// </summary>
    public int PollLiveThunderstormStrikes(
        int centerSubX,
        int centerSubZ,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate,
        List<EcoLightningStrikeEvent> eventsOut)
    {
        if (eventsOut is null) throw new ArgumentNullException(nameof(eventsOut));
        if (windowEnd <= windowStart || cellRadius < 0)
            return 0;

        long firstDay = windowStart.ToWorldDays().FloorToLong();
        long lastDay = windowEnd.ToWorldDays().FloorToLong();
        if (windowEnd == WorldTimeSeconds.FromDays(Fraction.Of(lastDay)))
            lastDay--;
        if (lastDay < firstDay)
            return 0;

        Fraction blockSec = LightningBlockDuration.Seconds();
        List<EcoLightningStrikeStamp> schedule = _lightningScheduleScratch.Value!;
        int emitted = 0;

        for (long dayIdx = firstDay; dayIdx <= lastDay; dayIdx++)
        {
            WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(Fraction.Of(dayIdx));
            WorldTimeSeconds dayEnd = dayStart + SecondsPerDay;
            WorldTimeSeconds segStart = windowStart > dayStart ? windowStart : dayStart;
            WorldTimeSeconds segEnd = windowEnd < dayEnd ? windowEnd : dayEnd;
            if (segEnd <= segStart)
                continue;

            int firstBlock = Math.Clamp(((segStart - dayStart).Seconds() / blockSec).FloorToInt(), 0, LightningBlocksPerDay - 1);
            int lastBlock = Math.Clamp((((segEnd - dayStart).Seconds() - Fraction.Of(1e-6)) / blockSec).FloorToInt(), 0, LightningBlocksPerDay - 1);
            if (lastBlock < firstBlock)
                continue;

            for (int dz = -cellRadius; dz <= cellRadius; dz++)
            {
                int sz = centerSubZ + dz;
                for (int dx = -cellRadius; dx <= cellRadius; dx++)
                {
                    int sx = centerSubX + dx;
                    if (!_cells.TryGetValue((sx, sz), out EcohydrologySubCellState? cell))
                        continue;

                    schedule.Clear();
                    List<EcoLightningStrikeStamp>? treeStampsToRecord = null;
                    lock (cell)
                    {
                        if (cell.IsCompacted)
                            continue;

                        EcoSiteCondition site = cell.CoreSiteCondition;
                        if (EvaluateDeterministicCellDayStrikes(
                            _worldSeed, sx, sz, dayIdx, in site,
                            weatherRegime, airTempC, precipRate,
                            firstBlock, lastBlock, schedule) == 0)
                        {
                            continue;
                        }

                        for (int s = 0; s < schedule.Count; s++)
                        {
                            EcoLightningStrikeStamp st = schedule[s];
                            if (st.WorldTime <= windowStart || st.WorldTime > windowEnd)
                                continue;
                            if (cell.AppliedLightningStrikeHashes is not null && cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash))
                                continue;
                            if (HasLightningStrikeStamp(sx, sz, st.WorldTime, st.StrikeHash))
                                continue;

                            EcoLightningStrikeEvent ev = ApplyLightningStrikeToCell(
                                cell, _worldSeed, st.WorldTime, st.StrikeHash, in site, st.PeakCurrentKiloAmps);
                            if (ev.HitTreeStableId != 0)
                            {
                                treeStampsToRecord ??= new List<EcoLightningStrikeStamp>(2);
                                treeStampsToRecord.Add(st);
                            }
                            eventsOut.Add(ev);
                            emitted++;
                        }
                    }

                    if (treeStampsToRecord is not null)
                    {
                        for (int k = 0; k < treeStampsToRecord.Count; k++)
                            RecordLightningStrikeStamp(sx, sz, treeStampsToRecord[k]);
                        Interlocked.Increment(ref _globalCellFeatureRevision);
                    }
                }
            }
        }

        if (emitted > 1)
        {
            int startIdx = eventsOut.Count - emitted;
            eventsOut.Sort(startIdx, emitted, Comparer<EcoLightningStrikeEvent>.Create(static (a, b) =>
            {
                int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
                    ? 0
                    : (a.WorldTime < b.WorldTime ? -1 : 1);
                if (cmp != 0) return cmp;
                int cmpZ = a.SubZ.CompareTo(b.SubZ);
                if (cmpZ != 0) return cmpZ;
                int cmpX = a.SubX.CompareTo(b.SubX);
                return cmpX != 0 ? cmpX : a.StrikeId.CompareTo(b.StrikeId);
            }));
        }

        return emitted;
    }

    /// <summary>
    /// Shared Gardiner (2000) 1st-power H overturning threshold for a standing dead snag with
    /// progressive root-collar rot weakening (1:1 parity between 300 yr spin-up and live windstorms).
    /// </summary>
    public static SpeedMps ComputeSnagCriticalWindSpeed(
        Meter dbhMeters,
        Meter heightMeters,
        PlantGuild guild,
        WorldYears yearsSinceDeath,
        WorldYears maxSnagLifeYears,
        Fraction rootAnchorage)
    {
        ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)guild];
        Fraction dVal = Fraction.Max(Fraction.Of(0.05), dbhMeters.Meters());
        Fraction d075 = (dVal * dVal.Sqrt()).Sqrt();
        AreaM2 refLiveLeafArea = AreaM2.SquareMeters(sp.LeafAlpha * dVal * d075);
        Meter effHeight = Meter.Max(Meter.Create(1.4), heightMeters);
        AreaM2 stemDragArea = AreaM2.FromRect(dbhMeters, effHeight) * Fraction.Of(4.0);
        AreaM2 effDragArea = AreaM2.Max(AreaM2.SquareMeters(12.0), stemDragArea + refLiveLeafArea * Fraction.Of(0.22));

        Fraction rotTauYr = Fraction.Max(Fraction.Of(3.0), maxSnagLifeYears.Years() * Fraction.Of(0.42));
        Fraction rotFactor = (-yearsSinceDeath.Years() / rotTauYr).Exp();
        Fraction sapwoodFactor = Fraction.Of(0.35) + Fraction.Of(0.65) * rotFactor;
        Fraction snagAnch = Fraction.Max(Fraction.Of(0.01), rootAnchorage * rotFactor * sapwoodFactor);

        Fraction dRatio = dbhMeters / WindthrowRefDbhMeters;
        Fraction hRatio = effHeight / WindthrowRefHeightMeters;
        Fraction aRatio = Fraction.Max(Fraction.Of(0.05), effDragArea / WindthrowRefLeafAreaM2);
        Fraction uCritRatioSq = (snagAnch * dRatio * dRatio * dRatio) / (hRatio * aRatio);
        return SpeedMps.Max(SnagMinCritSpeedMps, WindthrowRefSpeedMps * uCritRatioSq.Sqrt());
    }

    /// <summary>
    /// Shared deterministic Gardiner (2000) snag-toppling test used in both 300 yr spin-up and live
    /// daily windstorm stepping.
    /// </summary>
    public static bool EvaluateSnagToppling(
        ulong worldSeed,
        ulong snagStableId,
        long periodKey,
        Meter dbhMeters,
        Meter heightMeters,
        PlantGuild guild,
        WorldYears yearsSinceDeath,
        WorldYears maxSnagLifeYears,
        Fraction rootAnchorage,
        SpeedMps gustSpeedMps,
        WorldYears dtYears)
    {
        if (yearsSinceDeath >= maxSnagLifeYears)
            return true;

        SpeedMps uCrit = ComputeSnagCriticalWindSpeed(
            dbhMeters, heightMeters, guild, yearsSinceDeath, maxSnagLifeYears, rootAnchorage);
        Fraction windRatio = gustSpeedMps / uCrit;
        if (windRatio <= Fraction.Of(0.78))
            return false;
        if (windRatio >= Fraction.Of(1.35))
            return true;

        Fraction exc = windRatio - Fraction.Of(0.78);
        // Continuous physical gust-exceedance hazard rate [yr^-1] integrated identically across 5-yr spin-up and 1-day live steps
        Fraction hazardPerYear = Fraction.Of(0.18) * exc * exc;
        Fraction pTopple = Fraction.One - (-hazardPerYear * Fraction.Max(Fraction.Zero, dtYears.Years())).Exp();
        ulong h = EcoDeterministicHash.FastMix(snagStableId ^ worldSeed ^ ((ulong)periodKey * 0x9E3779B97F4A7C15UL) ^ 0x5A6FA11UL);
        return EcoDeterministicHash.Low24ToFraction(h) < pTopple;
    }

    private static readonly Fraction SnagIsotropicDispersionFrac = Fraction.Of(0.85);
    private static readonly Fraction WindthrowIsotropicSlopeFrac = Fraction.Of(0.25);
    private static readonly AngleRad WindthrowTurbulenceScatterRad = AngleRad.Degrees(70.0);
    private static readonly AngleRad SnagWindScatterRad = AngleRad.Degrees(55.0);

    /// <summary>
    /// Computes deterministic fallen-log azimuth for windthrow:
    /// 75% wind-biased with realistic ±70° canopy-turbulence/terrain scatter and 25% isotropic slope/lean overturning [D].
    /// </summary>
    public static AngleRad ComputeWindthrowFallYawRad(
        ulong treeStableId,
        ulong eventSeed,
        AngleRad windYawRad)
    {
        ulong h = EcoDeterministicHash.FastMix(treeStableId ^ eventSeed ^ 0x41AD7A01UL);
        Fraction uMode = EcoDeterministicHash.Low24ToFraction(h);
        if (uMode < WindthrowIsotropicSlopeFrac)
        {
            Fraction uCircle = EcoDeterministicHash.Low24ToFraction(h >> 24);
            return AngleRad.TwoPi * uCircle;
        }

        Fraction uSigned = EcoDeterministicHash.Low24ToFraction(h >> 24) * Fraction.Of(2.0) - Fraction.One;
        return windYawRad + WindthrowTurbulenceScatterRad * uSigned;
    }

    /// <summary>
    /// Computes deterministic fallen-log azimuth for explosive lightning shatter:
    /// isotropic 360° dispersion driven by cambial blast and structural trunk lean [D].
    /// </summary>
    public static AngleRad ComputeLightningFallYawRad(
        ulong treeStableId,
        ulong eventSeed)
    {
        ulong h = EcoDeterministicHash.FastMix(treeStableId ^ eventSeed ^ 0x11647FA1UL);
        return AngleRad.TwoPi * EcoDeterministicHash.Low24ToFraction(h);
    }

    /// <summary>
    /// Computes deterministic fallen-log azimuth for rotted standing snag collapse:
    /// 85% isotropic 360° trunk-lean / gravity dispersion and 15% mild prevailing-wind bias [D].
    /// </summary>
    public static AngleRad ComputeSnagFallYawRad(
        ulong snagStableId,
        ulong eventSeed,
        AngleRad prevailingWindYawRad)
    {
        ulong h = EcoDeterministicHash.FastMix(snagStableId ^ eventSeed ^ 0x5A6FA110UL);
        Fraction uMode = EcoDeterministicHash.Low24ToFraction(h);
        if (uMode < SnagIsotropicDispersionFrac)
        {
            Fraction uCircle = EcoDeterministicHash.Low24ToFraction(h >> 24);
            return AngleRad.TwoPi * uCircle;
        }

        Fraction uSigned = EcoDeterministicHash.Low24ToFraction(h >> 24) * Fraction.Of(2.0) - Fraction.One;
        return prevailingWindYawRad + SnagWindScatterRad * uSigned;
    }

    /// <summary>Constructs a full-length bleached <see cref="EcoFallenLogSource.SnagFall"/> log from a toppled snag.</summary>
    public static EcoFallenLog CreateSnagFallLog(
        ulong snagStableId,
        PlantGuild guild,
        Meter xMeters,
        Meter zMeters,
        Meter dbhMeters,
        Meter heightMeters,
        MassKg woodyBiomassKg,
        AngleRad prevailingWindYawRad,
        ulong eventSeed = 0UL)
    {
        return new EcoFallenLog
        {
            StableId = EcoDeterministicHash.FastMix(snagStableId ^ 0xF00D0002UL),
            SourceTreeStableId = snagStableId,
            XMeters = xMeters,
            ZMeters = zMeters,
            LengthMeters = heightMeters * Fraction.Of(0.92),
            RadiusMeters = dbhMeters * Fraction.Of(0.48),
            FallYawRad = ComputeSnagFallYawRad(snagStableId, eventSeed, prevailingWindYawRad),
            DryFuelKg = woodyBiomassKg * Fraction.Of(0.65),
            DampFuelKg = woodyBiomassKg * Fraction.Of(0.15),
            DecayFrac = Fraction.Of(40.0 / 255.0),
            WoodMoistureFrac = SeasonedSnagMoistureFrac,
            Guild = guild,
            DampFracByte = 51,
            Source = EcoFallenLogSource.SnagFall,
            DamageFlags = 0,
        };
    }

    /// <summary>Computes dry and damp kindling fuel mass of a fallen stick from its geometry, decay, and moisture.</summary>
    public static void ComputeStickFuelMass(
        Meter lengthMeters,
        Meter radiusMeters,
        Fraction decayFrac,
        Fraction woodMoistureFrac,
        out MassKg dryFuelKg,
        out MassKg dampFuelKg)
    {
        AreaM2 crossSec = AreaM2.FromRect(radiusMeters, radiusMeters) * Fraction.Pi;
        VolumeM3 vol = crossSec * lengthMeters;
        Fraction soundFrac = Fraction.Max(Fraction.Of(0.15), Fraction.One - Fraction.Of(0.65) * decayFrac.Limit01());
        MassKg totalKg = MassKg.Max(
            MassKg.Kg(Fraction.Of(0.08)),
            MassKg.Kg(vol.CubicMeters() * WoodDryDensityKgPerM3 * soundFrac));
        Fraction dryShare = (Fraction.One - Fraction.Of(1.5) * woodMoistureFrac.Limit01()).Limit01();
        dryFuelKg = totalKg * dryShare;
        dampFuelKg = MassKg.Max(MassKg.Zero, totalKg - dryFuelKg);
    }

    /// <summary>Creates a canonical <see cref="EcoStick"/> with fuel masses derived from its dimensions, decay, and moisture.</summary>
    public static EcoStick CreateStickRecord(
        ulong stableId,
        PlantGuild guild,
        Meter xMeters,
        Meter zMeters,
        AngleRad yawRad,
        Meter lengthMeters,
        Meter radiusMeters,
        Fraction decayFrac,
        Fraction woodMoistureFrac)
    {
        Fraction clampedDecay = decayFrac.Limit01();
        Fraction clampedMoist = woodMoistureFrac.LimitTo(Fraction.Of(0.03), Fraction.Of(0.95));
        ComputeStickFuelMass(lengthMeters, radiusMeters, clampedDecay, clampedMoist, out MassKg dryKg, out MassKg dampKg);
        return new EcoStick
        {
            StableId = stableId,
            XMeters = xMeters,
            ZMeters = zMeters,
            YawRad = yawRad,
            LengthMeters = lengthMeters,
            RadiusMeters = radiusMeters,
            DecayFrac = clampedDecay,
            WoodMoistureFrac = clampedMoist,
            DryFuelKg = dryKg,
            DampFuelKg = dampKg,
            Guild = guild,
        };
    }

    /// <summary>
    /// Shared Harmon et al. (1986) radius-scaled stick rot (<c>tau = 6–12 yr</c>) used in both
    /// 300 yr spin-up and live daily stepping. Returns <c>false</c> when pruned at <c>DecayFrac &gt;= 0.80</c>.
    /// </summary>
    public static bool TryAdvanceStickDecay(ref EcoStick stick, WorldYears dtYears)
    {
        Fraction dtYrVal = dtYears.Years();
        if (dtYrVal <= Fraction.Zero)
            return stick.DecayFrac < DeadwoodPruneDecayFrac;

        Fraction rNorm = ((stick.RadiusMeters.Meters() - Fraction.Of(0.015)) / Fraction.Of(0.040)).Limit01();
        Fraction tauYr = Fraction.Of(6.0) + Fraction.Of(6.0) * rNorm;
        Fraction decayStep = Fraction.One - (-dtYrVal / tauYr).Exp();
        Fraction oldDecay = stick.DecayFrac.Limit01();
        Fraction nextDecay = oldDecay + (Fraction.One - oldDecay) * decayStep;
        if (nextDecay >= DeadwoodPruneDecayFrac)
            return false;

        stick.DecayFrac = nextDecay;
        ComputeStickFuelMass(stick.LengthMeters, stick.RadiusMeters, stick.DecayFrac, stick.WoodMoistureFrac, out stick.DryFuelKg, out stick.DampFuelKg);
        return true;
    }

    /// <summary>USFS NFDRS dead-fuel equilibrium moisture content (Simard 1968; Fosberg 1970; Nelson 2000).</summary>
    public static Fraction ComputeDeadFuelEmc(TempC airTempC, Fraction relativeHumidityFrac)
    {
        Fraction rhPct = relativeHumidityFrac.Limit01() * Fraction.Of(100.0);
        Fraction tempF = airTempC.Celsius() * Fraction.Of(1.8) + Fraction.Of(32.0);
        Fraction emcPct;
        if (rhPct < Fraction.Of(10.0))
        {
            emcPct = Fraction.Of(0.03229) + Fraction.Of(0.281073) * rhPct - Fraction.Of(0.000578) * rhPct * tempF;
        }
        else if (rhPct < Fraction.Of(50.0))
        {
            emcPct = Fraction.Of(2.22749) + Fraction.Of(0.160107) * rhPct - Fraction.Of(0.01478) * tempF;
        }
        else
        {
            emcPct = Fraction.Of(21.0606)
                + Fraction.Of(0.005565) * rhPct * rhPct
                - Fraction.Of(0.00035) * rhPct * tempF
                - Fraction.Of(0.483199) * rhPct;
        }
        return (emcPct / Fraction.Of(100.0)).LimitTo(Fraction.Of(0.03), Fraction.Of(0.35));
    }

    /// <summary>
    /// Nelson (2000) / Fosberg (1970) 1–10 h dead-fuel stick moisture dynamics driven by rainfall,
    /// ground snowpack, soil capillary wetness, relative humidity, solar irradiance, and sub-canopy wind.
    /// </summary>
    public static void UpdateStickMoisture(
        ref EcoStick stick,
        in EcoMetTick dailyMet,
        Fraction canopyTransmittance,
        Fraction subCanopyWindAtten,
        Fraction soilSatFrac,
        Meter groundSweMeters)
    {
        Fraction dtDays = dailyMet.DurationSeconds / SecondsPerDay;
        if (dtDays <= Fraction.Zero)
            return;

        Fraction emcTarget = ComputeDeadFuelEmc(dailyMet.AirTempC, dailyMet.RelativeHumidityFrac);

        // Ground-contact capillary wicking from wet soil & snowpack burial
        if (soilSatFrac > Fraction.Of(0.55))
        {
            Fraction wetExcess = ((soilSatFrac - Fraction.Of(0.55)) / Fraction.Of(0.45)).Limit01();
            emcTarget = emcTarget + Fraction.Of(0.35) * wetExcess;
        }
        if (groundSweMeters > SnowCoverThresholdMeters)
            emcTarget = Fraction.Max(emcTarget, Fraction.Of(0.55));

        // Direct wetting from rainfall
        Fraction rainWet = (dailyMet.RainDepthMeters / StickRainSatDepthMeters).Limit01() * Fraction.Of(0.45);
        Fraction mWetted = Fraction.Min(Fraction.Of(0.95), stick.WoodMoistureFrac + rainWet);

        // Radiative + aerodynamic drying rate (1-h thin twigs dry faster than 10-h thick branches)
        Fraction dryRatePerDay;
        if (dailyMet.AirTempC > ZeroC && groundSweMeters <= SnowCoverThresholdMeters)
        {
            IrradianceWPerM2 iGround = dailyMet.SolarOpenWPerM2 * canopyTransmittance;
            SpeedMps uSub = dailyMet.OpenWindSpeedMps * subCanopyWindAtten;
            Fraction rScale = StickRefRadiusMeters / Meter.Max(StickMinRadiusMeters, stick.RadiusMeters);
            dryRatePerDay = ((Fraction.Of(0.55) + Fraction.Of(0.0035) * iGround.WPerM2() + Fraction.Of(0.18) * uSub.Mps()) * rScale)
                .LimitTo(Fraction.Of(0.15), Fraction.Of(3.2));
        }
        else
        {
            dryRatePerDay = Fraction.Of(0.08);
        }

        Fraction mNext = (emcTarget + (mWetted - emcTarget) * (-dryRatePerDay * dtDays).Exp())
            .LimitTo(Fraction.Of(0.03), Fraction.Of(0.95));
        stick.WoodMoistureFrac = mNext;
        ComputeStickFuelMass(stick.LengthMeters, stick.RadiusMeters, stick.DecayFrac, stick.WoodMoistureFrac, out stick.DryFuelKg, out stick.DampFuelKg);
    }

    /// <summary>
    /// Deterministically appends broken-branch impact slash <see cref="EcoStick"/> entries along a
    /// freshly fallen trunk (shared across spin-up windthrow/snag-fall, live snag-fall, and player felling).
    /// </summary>
    public static void AppendImpactSlashSticks(
        ulong worldSeed,
        in EcoFallenLog log,
        long periodKey,
        Fraction soilSatFrac,
        EcoStick[] targetBuffer,
        ref int stickCount,
        int maxCapacity,
        int stickCountOverride = 4,
        Fraction? initialMoistureOverride = null)
    {
        Fraction cosYaw = log.FallYawRad.Cos();
        Fraction sinYaw = log.FallYawRad.Sin();
        Fraction baseMoist = initialMoistureOverride
            ?? (Fraction.Of(0.16) + Fraction.Of(0.28) * soilSatFrac.Limit01()).LimitTo(Fraction.Of(0.10), Fraction.Of(0.55));
        int slashCount = Math.Max(1, stickCountOverride);

        for (int s = 0; s < slashCount && stickCount < maxCapacity; s++)
        {
            ulong h = EcoDeterministicHash.Hash5(worldSeed ^ 0x571C0001UL, (long)log.StableId, periodKey, s, 0);
            Fraction along = Fraction.Of(0.20) + Fraction.Of(0.72) * EcoDeterministicHash.Slice16ToFraction(h, 0);
            Fraction lateral = (EcoDeterministicHash.Slice16ToFraction(h, 16) - Fraction.Of(0.5)) * Fraction.Of(2.4);
            Meter distAlong = log.LengthMeters * along;
            Meter latMeters = Meter.Meters(lateral);

            Meter sx = log.XMeters + distAlong * cosYaw - latMeters * sinYaw;
            Meter sz = log.ZMeters + distAlong * sinYaw + latMeters * cosYaw;
            AngleRad yaw = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(h, 32);
            Meter len = Meter.Create(0.55) + Meter.Create(1.20) * EcoDeterministicHash.Slice16ToFraction(h, 48);
            ulong h2 = EcoDeterministicHash.FastMix(h ^ 0xA1B2C3D4UL);
            Meter rad = Meter.Create(0.018) + Meter.Create(0.034) * EcoDeterministicHash.Slice16ToFraction(h2, 0);

            targetBuffer[stickCount++] = CreateStickRecord(
                stableId: EcoDeterministicHash.FastMix(h2 ^ 0x571C9999UL),
                guild: log.Guild,
                xMeters: sx,
                zMeters: sz,
                yawRad: yaw,
                lengthMeters: len,
                radiusMeters: rad,
                decayFrac: Fraction.Min(Fraction.Of(0.35), log.DecayFrac),
                woodMoistureFrac: baseMoist);
        }
    }

    /// <summary>
    /// Shared deterministic canopy/snag branch shedding law driven by wind gusts, heavy wet canopy snow
    /// load, and natural self-pruning (1:1 parity between spin-up and live daily/storm ticks).
    /// </summary>
    public static bool TryShedCanopyStick(
        ulong worldSeed,
        ulong parentStableId,
        long periodKey,
        bool isSnag,
        PlantGuild guild,
        Meter parentXMeters,
        Meter parentZMeters,
        Meter crownRadiusMeters,
        SpeedMps gustWindMps,
        AngleRad windYawRad,
        Meter canopySnowSweMeters,
        Fraction soilSatFrac,
        WorldYears dtYears,
        out EcoStick stick)
    {
        Fraction guildRatePerYear = isSnag
            ? Fraction.Of(0.26)
            : (guild == PlantGuild.QuakingAspen ? Fraction.Of(0.07) : Fraction.Of(0.11));

        SpeedMps gustThresh = SpeedMps.Mps(Fraction.Of(8.0));
        Fraction windBoost = Fraction.One;
        if (gustWindMps > gustThresh)
        {
            Fraction excess = (gustWindMps - gustThresh).Mps() / Fraction.Of(6.0);
            windBoost = Fraction.One + excess * excess;
        }
        Fraction snowBoost = Fraction.One + Fraction.Of(40.0) * canopySnowSweMeters.Meters();
        Fraction hazard = guildRatePerYear * windBoost * snowBoost * dtYears.Years();
        Fraction pShed = Fraction.One - (-hazard).Exp();

        ulong h0 = EcoDeterministicHash.Hash5(worldSeed ^ 0x571C0002UL, (long)parentStableId, periodKey, isSnag ? 1L : 0L, 0L);
        if (EcoDeterministicHash.Low24ToFraction(h0) >= pShed)
        {
            stick = default;
            return false;
        }

        ulong h1 = EcoDeterministicHash.FastMix(h0 ^ 0x77AA55CCUL);
        AngleRad theta = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(h0, 24);
        Meter radius = Meter.Max(Meter.Create(0.6), crownRadiusMeters)
            * (Fraction.Of(0.35) + Fraction.Of(1.0) * EcoDeterministicHash.Slice16ToFraction(h0, 40));
        Meter downwindDrift = Meter.Create(0.45) * EcoDeterministicHash.Slice16ToFraction(h1, 0);

        Meter sx = parentXMeters + radius * theta.Cos() + downwindDrift * windYawRad.Cos();
        Meter sz = parentZMeters + radius * theta.Sin() + downwindDrift * windYawRad.Sin();
        AngleRad yaw = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(h1, 16);
        Meter len = Meter.Create(0.40) + Meter.Create(1.40) * EcoDeterministicHash.Slice16ToFraction(h1, 32);
        Meter rad = Meter.Create(0.015) + Meter.Create(0.040) * EcoDeterministicHash.Slice16ToFraction(h1, 48);
        Fraction initDecay = isSnag ? Fraction.Of(0.20) : Fraction.Of(0.04);
        Fraction initMoist = (Fraction.Of(0.14) + Fraction.Of(0.30) * soilSatFrac.Limit01()).LimitTo(Fraction.Of(0.08), Fraction.Of(0.55));

        stick = CreateStickRecord(
            stableId: EcoDeterministicHash.FastMix(h1 ^ 0x571C7777UL),
            guild: guild,
            xMeters: sx,
            zMeters: sz,
            yawRad: yaw,
            lengthMeters: len,
            radiusMeters: rad,
            decayFrac: initDecay,
            woodMoistureFrac: initMoist);
        return true;
    }

    // -------------------------------------------------------------------------
    // Pure Static Two-Way Ecohydrology Physics & Coupling Laws
    // -------------------------------------------------------------------------

    /// <summary>Recomputes exact cell-aggregated LAI, heights, stems/ha, transmittances, and Wu root cohesion from organisms.</summary>
    public static void RecomputeAggregates(EcohydrologySubCellState cell)
    {
        Span<AreaM2> guildLeafArea = stackalloc AreaM2[EcohydrologySubCellState.GuildCount];
        Span<Meter> guildHeightSum = stackalloc Meter[EcohydrologySubCellState.GuildCount];
        Span<MassKg> guildWoodyMass = stackalloc MassKg[EcohydrologySubCellState.GuildCount];
        Span<int> liveCounts = stackalloc int[EcohydrologySubCellState.GuildCount];

        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            guildLeafArea[g] = AreaM2.Zero;
            guildHeightSum[g] = Meter.Zero;
            guildWoodyMass[g] = MassKg.Zero;
            liveCounts[g] = 0;
            cell.GuildPeakLai[g] = LeafAreaIndex.Zero;
            cell.GuildMeanHeight[g] = Meter.Zero;
            cell.GuildStemsPerHa[g] = StemsPerHectare.Zero;
            cell.GuildWoodyBiomass[g] = BiomassKgPerM2.Zero;
        }

        EcoTree[]? trees = cell.Trees;
        if (trees is not null)
        {
            for (int i = 0; i < trees.Length; i++)
            {
                ref readonly EcoTree t = ref trees[i];
                if (t.IsDead) continue;
                int g = (int)t.Guild;
                liveCounts[g]++;
                guildLeafArea[g] = guildLeafArea[g] + t.LeafAreaM2;
                guildHeightSum[g] = guildHeightSum[g] + t.HeightMeters;
                guildWoodyMass[g] = guildWoodyMass[g] + t.WoodyBiomassKg;
            }
        }

        EcoShrubPatch[]? shrubs = cell.Shrubs;
        if (shrubs is not null)
        {
            for (int i = 0; i < shrubs.Length; i++)
            {
                ref readonly EcoShrubPatch s = ref shrubs[i];
                if (s.IsDead) continue;
                int g = (int)s.Guild;
                liveCounts[g]++;
                guildLeafArea[g] = guildLeafArea[g] + s.LeafAreaM2;
                guildHeightSum[g] = guildHeightSum[g] + s.HeightMeters;
            }
        }

        for (int g = 0; g < 5; g++)
        {
            if (liveCounts[g] > 0)
            {
                cell.GuildPeakLai[g] = LeafAreaIndex.FromCanopyArea(guildLeafArea[g], EcohydrologySubCellState.CellAreaM2);
                cell.GuildMeanHeight[g] = guildHeightSum[g] / Fraction.Of(liveCounts[g]);
                cell.GuildStemsPerHa[g] = StemsPerHectare.FromCountInArea(liveCounts[g], EcohydrologySubCellState.CellAreaM2);
                cell.GuildWoodyBiomass[g] = BiomassKgPerM2.FromArealMass(guildWoodyMass[g], EcohydrologySubCellState.CellAreaM2);
            }
        }

        // Continuous MeadowGrass pool
        LeafAreaIndex grassLiveLai = LeafAreaIndex.Min(
            EcoGuildCatalog.Specs[(int)PlantGuild.MeadowGrass].MaxLaiCap,
            cell.GrassLiveBiomass * GrassSla);
        cell.GuildPeakLai[(int)PlantGuild.MeadowGrass] = grassLiveLai;
        cell.GuildMeanHeight[(int)PlantGuild.MeadowGrass] = grassLiveLai > LeafAreaIndex.Of(0.01)
            ? Meter.Min(Meter.Create(0.45), Meter.Create(0.12) + Meter.Create(0.14) * grassLiveLai.Index())
            : Meter.Zero;

        Fraction optDepth = Fraction.Zero;
        Fraction woodyOptDepth = Fraction.Zero;
        LeafAreaIndex totalLive = LeafAreaIndex.Zero;
        LeafAreaIndex woodyLive = LeafAreaIndex.Zero;
        LeafAreaIndex woodyWinter = LeafAreaIndex.Zero;
        Meter snowCapBase = Meter.Zero;
        Fraction rootCohesionVal = Fraction.Zero;
        Fraction rootDepthNum = Fraction.Zero;
        Fraction rootDepthDen = Fraction.Zero;
        Meter maxTreeH = Meter.Create(0.5);
        bool needGaCoeff = cell.LastGaCoeffRevision != cell.CellFeatureRevision;

        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
            if (g < 3 && cell.GuildMeanHeight[g] > maxTreeH)
                maxTreeH = cell.GuildMeanHeight[g];

            LeafAreaIndex peak = LeafAreaIndex.Min(sp.MaxLaiCap, cell.GuildPeakLai[g]);
            cell.GuildPeakLai[g] = peak;
            LeafAreaIndex wLai = peak * sp.WinterBranchRatio;
            cell.GuildWinterLai[g] = wLai;
            if (g < 5)
            {
                woodyWinter = woodyWinter + wLai;
                snowCapBase = snowCapBase + sp.SnowLoadBarSMeters * wLai.Index();
            }

            Fraction phen = g == (int)PlantGuild.MeadowGrass
                ? Fraction.One
                : (sp.IsEvergreen && sp.WinterBranchRatio >= Fraction.One
                    ? Fraction.One
                    : sp.WinterBranchRatio + (Fraction.One - sp.WinterBranchRatio) * cell.GuildPhenology[g].Limit01());
            LeafAreaIndex curLai = peak * phen;
            cell.GuildLai[g] = curLai;

            Fraction kLai = sp.ExtinctionK * curLai.Index();
            cell.GuildLaiActive[g] = curLai > TinyLai
                ? LeafAreaIndex.Of((Fraction.One - (-kLai).Exp()) / sp.ExtinctionK)
                : LeafAreaIndex.Zero;
            optDepth = optDepth + kLai;
            totalLive = totalLive + curLai;
            if (g < 5)
            {
                woodyLive = woodyLive + curLai;
                woodyOptDepth = woodyOptDepth + kLai;
            }

            if (needGaCoeff || g == (int)PlantGuild.MeadowGrass)
                cell.GuildGaCoeff[g] = ComputeGaCoeff(Meter.Max(Meter.Create(0.25), cell.GuildMeanHeight[g]));

            if (peak > TinyLai)
            {
                Fraction rarSat = peak / (peak + sp.CohesionLaiHalf);
                rootCohesionVal = rootCohesionVal + sp.MaxRootCohesionKpa.Kpa() * rarSat;
                Meter effR = Meter.Min(sp.MaxRootDepthMeters, cell.RegolithDepthMeters);
                rootDepthNum = rootDepthNum + effR.Meters() * peak.Index();
                rootDepthDen = rootDepthDen + peak.Index();
            }
        }

        cell.SumKLai = optDepth;
        cell.TotalWoodyWinterLai = woodyWinter;
        cell.SnowCapBaseImaxMeters = snowCapBase;
        cell.SnowCpFactor = woodyWinter > TinyLai
            ? Fraction.One - (Fraction.Of(-0.42) * woodyWinter.Index()).Exp()
            : Fraction.Zero;
        cell.SubCanopyWindAttenFrac = (Fraction.Of(-0.36) * woodyLive.Index()).Exp();
        if (needGaCoeff)
        {
            cell.CanopyWetGaCoeff = ComputeGaCoeff(woodyLive > LeafAreaIndex.Of(0.1) ? maxTreeH : Meter.Create(0.4));
            cell.LastGaCoeffRevision = cell.CellFeatureRevision;
        }

        // Decaying felled stumps retain residual root cohesion (4-yr exponential decay)
        EcoStump[]? stumps = cell.Stumps;
        if (stumps is not null)
        {
            Meter refDbh = Meter.Create(0.30);
            for (int i = 0; i < stumps.Length; i++)
            {
                ref readonly EcoStump st = ref stumps[i];
                Fraction intact = Fraction.One - st.RootDecayFrac;
                if (intact > Fraction.Of(0.01))
                    rootCohesionVal = rootCohesionVal + Fraction.Of(0.18) * intact * (st.DbhMeters / refDbh);
            }
        }

        cell.TotalLiveLai = totalLive;
        cell.WoodyLiveLai = woodyLive;
        cell.CanopyTransmittance = (-optDepth).Exp();
        cell.WoodyTransmittance = (-woodyOptDepth).Exp();
        cell.RootCohesionKpa = PressureKpa.Kpa(rootCohesionVal).LimitTo(PressureKpa.Zero, MaxRootCohesionKpa);
        cell.EffectiveRootDepthMeters = rootDepthDen > Fraction.Of(1e-6)
            ? Meter.Meters(rootDepthNum / rootDepthDen)
            : Meter.Zero;

        Fraction tanEff = (TanBankMin + cell.RootCohesionKpa / BankOverburdenRefKpa).LimitTo(TanBankMin, TanBankMax);
        cell.EffectiveBankAngleRad = AngleRad.Atan2(tanEff, Fraction.One);
    }

    /// <summary>Fluvial bank erodibility reduction factor K_s,eff / K_s = 1 / (1 + c_r / 4 kPa) (design/ecohydrology-design.md §3B.4).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ComputeBankErodibilityFactor(PressureKpa rootCohesionKpa) =>
        Fraction.One / (Fraction.One + rootCohesionKpa / BankErodibilityRefKpa);

    /// <summary>Added critical bank shear stress Delta tau_c = 0.0035 * c_r (3.5 Pa per kPa root cohesion).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureKpa ComputeBankCriticalShearBonusKpa(PressureKpa rootCohesionKpa) =>
        rootCohesionKpa * BankShearBonusPerKpa;

    /// <summary>Beer-Lambert shaded Hock (1999) sub-canopy snowmelt depth over <paramref name="dt"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter ComputeSubCanopyHockMeltDepth(
        Meter groundSweMeters,
        TempC airTempC,
        IrradianceWPerM2 openSolarWPerM2,
        Fraction canopyTransmittance,
        WorldSeconds dt)
    {
        if (groundSweMeters <= Meter.Zero || airTempC <= ZeroC)
            return Meter.Zero;

        IrradianceWPerM2 iGround = openSolarWPerM2 * canopyTransmittance;
        Fraction lwFactor = Fraction.One + Fraction.Of(0.08) * (Fraction.One - canopyTransmittance);
        Fraction meltMetersPerDay = (Fraction.Of(0.0018) * lwFactor + Fraction.Of(2.8e-5) * iGround.WPerM2()) * airTempC.Celsius();
        Meter potentialMelt = Meter.Meters(Fraction.Max(Fraction.Zero, meltMetersPerDay * (dt / SecondsPerDay)));
        return Meter.Min(groundSweMeters, potentialMelt);
    }

    /// <summary>Convenience wrapper building <see cref="EcoTickMetFrame"/> and executing one fast canopy-hydrology step.</summary>
    public static void StepFastHydrology(
        EcohydrologySubCellState cell,
        in EcoSiteCondition site,
        in EcoMetTick met,
        ref EcoWaterEnergyAudit audit,
        bool groundwaterBuffered = false)
    {
        var frame = new EcoTickMetFrame(in met);
        StepFastHydrologyFrame(cell, in site, in frame, ref audit, groundwaterBuffered);
    }

    /// <summary>
    /// Advances fast canopy-hydrology and soil water balance by one canonical tick using a shared
    /// <see cref="EcoTickMetFrame"/>. Guarantees machine-precision water mass conservation and exact
    /// radiative energy closure (<c>sum(R_n,g) + R_n,soil == R_n,tot</c>).
    /// </summary>
    public static void StepFastHydrologyFrame(
        EcohydrologySubCellState cell,
        in EcoSiteCondition site,
        in EcoTickMetFrame frame,
        ref EcoWaterEnergyAudit audit,
        bool groundwaterBuffered = false)
    {
        ref readonly EcoMetTick met = ref frame.Met;
        WorldSeconds dt = met.DurationSeconds;
        if (dt.Seconds() <= Fraction.Zero)
            return;
        Fraction dtDays = dt / SecondsPerDay;
        Fraction tau = cell.CanopyTransmittance;
        LeafAreaIndex totalLai = cell.TotalLiveLai;

        audit.PrecipTotalMeters = audit.PrecipTotalMeters + met.RainDepthMeters + met.SnowSweDepthMeters;

        // 1. Rain interception (Rutter et al. 1971; Wigmosta et al. 1994)
        Meter wLiqMax = RainCapPerLaiMeters * totalLai.Index();
        Meter rainInt = Meter.Zero;
        if (met.RainDepthMeters.Meters() > Fraction.Zero && wLiqMax.Meters() > cell.CanopyLiquidWaterMeters.Meters())
        {
            rainInt = Meter.Min(met.RainDepthMeters * (Fraction.One - tau), wLiqMax - cell.CanopyLiquidWaterMeters);
            cell.CanopyLiquidWaterMeters = cell.CanopyLiquidWaterMeters + rainInt;
        }
        Meter rainThru = met.RainDepthMeters - rainInt;

        // 2. Snow interception, sublimation & unloading (Hedstrom & Pomeroy 1998; Pomeroy 1998)
        Meter iMax = Meter.Zero;
        Meter snowInt = Meter.Zero;
        if (cell.TotalWoodyWinterLai > TinyLai && (met.SnowSweDepthMeters.Meters() > Fraction.Zero || cell.CanopySnowSweMeters.Meters() > Fraction.Zero))
        {
            iMax = cell.SnowCapBaseImaxMeters * frame.SnowRhoFactor;
            if (met.SnowSweDepthMeters.Meters() > Fraction.Zero && iMax.Meters() > cell.CanopySnowSweMeters.Meters() && iMax > TinyStorageMeters)
            {
                Fraction expCapture = Fraction.One - (-(met.SnowSweDepthMeters / iMax)).Exp();
                Meter potInt = (iMax - cell.CanopySnowSweMeters) * (cell.SnowCpFactor * expCapture);
                snowInt = potInt.LimitTo(Meter.Zero, met.SnowSweDepthMeters);
                cell.CanopySnowSweMeters = cell.CanopySnowSweMeters + snowInt;
            }
        }
        Meter snowThru = met.SnowSweDepthMeters - snowInt;

        if (cell.CanopySnowSweMeters.Meters() > Fraction.Zero)
        {
            Fraction exposure = iMax > TinyStorageMeters
                ? (cell.CanopySnowSweMeters / iMax).LimitTo(Fraction.Of(0.05), Fraction.One)
                : Fraction.One;
            SpeedMps windSubl = SpeedMps.Max(SublWindFloorMps, met.OpenWindSpeedMps);
            SpeedMps sublRate = SpeedMps.Mps(
                Fraction.Of(1.15e-8) * windSubl.Mps() * (Fraction.Of(0.35) + Fraction.Of(1.8) * met.VpdKpa.Kpa()) * exposure);
            Meter dSubl = Meter.Min(cell.CanopySnowSweMeters, sublRate * dt);
            cell.CanopySnowSweMeters = Meter.Max(Meter.Zero, cell.CanopySnowSweMeters - dSubl);
            audit.CanopySublMeters = audit.CanopySublMeters + dSubl;
        }

        if (cell.CanopySnowSweMeters.Meters() > Fraction.Zero)
        {
            if (met.AirTempC <= ZeroC)
            {
                Meter unloadM = cell.CanopySnowSweMeters * frame.UnloadFracBase;
                cell.CanopySnowSweMeters = Meter.Max(Meter.Zero, cell.CanopySnowSweMeters - unloadM);
                snowThru = snowThru + unloadM;
            }
            else
            {
                Fraction meltRateDay = (Fraction.Of(0.0022) + Fraction.Of(1.8e-5) * met.SolarOpenWPerM2.WPerM2()) * met.AirTempC.Celsius();
                Meter meltPot = Meter.Meters(Fraction.Max(Fraction.Zero, meltRateDay * dtDays));
                Meter drip = Meter.Min(cell.CanopySnowSweMeters, meltPot);
                cell.CanopySnowSweMeters = Meter.Max(Meter.Zero, cell.CanopySnowSweMeters - drip);
                rainThru = rainThru + drip;
            }
        }

        // 3. Ground snowpack accumulation, sublimation & Beer-Lambert shaded Hock (1999) snowmelt
        cell.GroundSweMeters = cell.GroundSweMeters + snowThru;
        SpeedMps uSub = met.OpenWindSpeedMps * cell.SubCanopyWindAttenFrac;
        IrradianceWPerM2 iGround = met.SolarOpenWPerM2 * tau;

        if (cell.GroundSweMeters > Meter.Zero && met.AirTempC <= ZeroC)
        {
            SpeedMps gSublRate = SpeedMps.Mps(Fraction.Of(2.4e-9) * uSub.Mps() * (Fraction.Of(0.2) + met.VpdKpa.Kpa()));
            Meter gSubl = Meter.Min(cell.GroundSweMeters, gSublRate * dt);
            cell.GroundSweMeters = Meter.Max(Meter.Zero, cell.GroundSweMeters - gSubl);
            audit.SnowSublMeters = audit.SnowSublMeters + gSubl;
        }

        Meter groundMelt = ComputeSubCanopyHockMeltDepth(cell.GroundSweMeters, met.AirTempC, met.SolarOpenWPerM2, tau, dt);
        if (groundMelt > Meter.Zero)
        {
            cell.GroundSweMeters = Meter.Max(Meter.Zero, cell.GroundSweMeters - groundMelt);
            Meter meltRatePerDay = groundMelt * (SecondsPerDay / dt);
            if (meltRatePerDay > audit.PeakSpringMeltRateMetersPerDay)
                audit.PeakSpringMeltRateMetersPerDay = meltRatePerDay;
        }
        if (cell.GroundSweMeters > audit.PeakGroundSweMeters)
            audit.PeakGroundSweMeters = cell.GroundSweMeters;

        // 4. Liquid input to soil -> infiltration / saturation-excess runoff & Ritchie Stage-2 drying clock
        Meter maxSubM = cell.RegolithDepthMeters * EcohydrologySubCellState.ThetaE;
        Meter liquidInput = rainThru + groundMelt;
        if (liquidInput > RainResetThresholdMeters)
            cell.DaysSinceRain = WorldSeconds.Zero;
        else
            cell.DaysSinceRain = WorldSeconds.Min(MaxDryCrustDuration, cell.DaysSinceRain + dt);

        if (liquidInput.Meters() > Fraction.Zero)
        {
            Meter room = Meter.Max(Meter.Zero, maxSubM - cell.SubsurfaceWaterMeters);
            Meter infil = Meter.Min(liquidInput, room);
            cell.SubsurfaceWaterMeters = cell.SubsurfaceWaterMeters + infil;
            audit.RunoffOutMeters = audit.RunoffOutMeters + (liquidInput - infil);
        }

        // 5. Exact Radiative Energy Partition: sum(R_n,g) + R_n,soil == R_n,tot
        IrradianceWPerM2 rNetTot = frame.RNetTot;
        IrradianceWPerM2 rNetSoil = rNetTot * tau;
        IrradianceWPerM2 rNetCanopy = rNetTot * (Fraction.One - tau);
        Fraction sumKLai = cell.SumKLai;

        Span<IrradianceWPerM2> rNetGuild = stackalloc IrradianceWPerM2[EcohydrologySubCellState.GuildCount];
        if (rNetTot.WPerM2() > Fraction.Zero && sumKLai > Fraction.Of(1e-12))
        {
            Fraction rNetSumCheck = rNetSoil.WPerM2();
            for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
            {
                Fraction share = (EcoGuildCatalog.Specs[g].ExtinctionK * cell.GuildLai[g].Index()) / sumKLai;
                IrradianceWPerM2 rng = rNetCanopy * share;
                rNetGuild[g] = rng;
                rNetSumCheck = rNetSumCheck + rng.WPerM2();
            }
            IrradianceWPerM2 radErr = IrradianceWPerM2.WPerM2((rNetSumCheck - rNetTot.WPerM2()).Abs());
            if (radErr.WPerM2() > audit.MaxRadiativeBalanceErrWPerM2.WPerM2())
                audit.MaxRadiativeBalanceErrWPerM2 = radErr;
        }

        // 6. Wet-canopy evaporation & Dry-canopy Jarvis-Stewart / Penman-Monteith transpiration
        Meter minSubM = maxSubM * EcohydrologySubCellState.SWp;
        if (met.AirTempC > ZeroC && (rNetTot > IrradianceWPerM2.Zero || met.VpdKpa > MinVpdForEtKpa))
        {
            VaporPressureSlopeKpaPerC delta = frame.Delta;
            VaporPressureSlopeKpaPerC gamma = frame.Gamma;
            VaporPressureSlopeKpaPerC deltaPlusGamma = delta + gamma;

            Fraction fWet = Fraction.Zero;
            if (cell.CanopyLiquidWaterMeters.Meters() > Fraction.Zero && wLiqMax > TinyStorageMeters)
            {
                Fraction r = (cell.CanopyLiquidWaterMeters / wLiqMax).Limit01();
                fWet = r.Pow(TwoThirds);
                ConductanceMps gaWet = ConductanceMps.Mps(cell.CanopyWetGaCoeff * SpeedMps.Max(FreeConvectionWindFloorMps, met.OpenWindSpeedMps).Mps());
                Fraction numWet = delta.KpaPerC() * rNetCanopy.WPerM2() + frame.RhoCpVpd * gaWet.Mps();
                SpeedMps eWetMps = SpeedMps.Mps(Fraction.Max(Fraction.Zero, (fWet * InvRhoWaterLambdaV) * (numWet / deltaPlusGamma.KpaPerC())));
                Meter eWetM = Meter.Min(cell.CanopyLiquidWaterMeters, eWetMps * dt);
                cell.CanopyLiquidWaterMeters = Meter.Max(Meter.Zero, cell.CanopyLiquidWaterMeters - eWetM);
                audit.CanopyEvapMeters = audit.CanopyEvapMeters + eWetM;
            }

            Fraction fSnowCanopy = (cell.CanopySnowSweMeters.Meters() > Fraction.Zero && iMax > TinyStorageMeters)
                ? (cell.CanopySnowSweMeters / iMax).Limit01()
                : Fraction.Zero;
            Fraction dryFrac = (Fraction.One - fWet) * (Fraction.One - fSnowCanopy);
            Fraction sSat = cell.SoilSaturationFrac;
            Meter zWt = cell.WaterTableDepthMeters;
            Meter sumTranspPot = Meter.Zero;

            if (dryFrac > Fraction.Of(1e-4) && cell.GroundSweMeters < TranspSnowThresholdMeters && met.SolarOpenWPerM2 > MinTranspSolarWPerM2)
            {
                SpeedMps openWindClamped = SpeedMps.Max(FreeConvectionWindFloorMps, met.OpenWindSpeedMps);
                SpeedMps subWindClamped = SpeedMps.Max(FreeConvectionWindFloorMps, uSub);
                Fraction rhoCpVpd = frame.RhoCpVpd;

                for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
                {
                    LeafAreaIndex lai = cell.GuildLai[g];
                    if (lai <= TinyLai) continue;

                    Fraction fT = frame.Ft[g];
                    if (fT <= Fraction.Zero) continue;

                    ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                    Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in sp, sSat, cell.RegolithDepthMeters, zWt);
                    cell.GuildDroughtStress[g] = (Fraction.One - fTheta).Limit01();
                    if (fTheta <= Fraction.Zero) continue;

                    IrradianceWPerM2 incI = g < 3
                        ? met.SolarOpenWPerM2
                        : (g < 5 ? met.SolarOpenWPerM2 * Fraction.Max(Fraction.Of(0.25), tau) : iGround);
                    Fraction fI = incI / (incI + sp.LightHalfI50WPerM2);

                    ConductanceMps gc = sp.GsMaxMps * (cell.GuildLaiActive[g].Index() * fI * frame.Fvpd[g] * fT * fTheta);
                    if (gc <= ActiveConductanceFloorMps) continue;

                    SpeedMps windForGuild = g < 3 ? openWindClamped : subWindClamped;
                    ConductanceMps ga = ConductanceMps.Mps(cell.GuildGaCoeff[g] * windForGuild.Mps());
                    VaporPressureSlopeKpaPerC pmDen = delta + gamma * (Fraction.One + ga / ConductanceMps.Max(gc, MinStomatalConductanceMps));
                    Fraction pmNum = delta.KpaPerC() * rNetGuild[g].WPerM2() + rhoCpVpd * ga.Mps();
                    SpeedMps etRate = SpeedMps.Mps(Fraction.Max(Fraction.Zero, dryFrac * InvRhoWaterLambdaV * (pmNum / pmDen.KpaPerC())));
                    Meter etM = etRate * dt;

                    Meter dRootEff = Meter.Min(sp.MaxRootDepthMeters, cell.RegolithDepthMeters);
                    Meter wAvail = dRootEff * (EcohydrologySubCellState.ThetaE * Fraction.Max(Fraction.Zero, sSat - sp.SWp));
                    sumTranspPot = sumTranspPot + Meter.Min(etM, wAvail);
                }
            }

            Meter totalExtractable = Meter.Max(Meter.Zero, cell.SubsurfaceWaterMeters - minSubM);
            if (sumTranspPot.Meters() > Fraction.Zero && totalExtractable.Meters() > Fraction.Zero)
            {
                Meter actualTransp = Meter.Min(sumTranspPot, totalExtractable);
                cell.SubsurfaceWaterMeters = cell.SubsurfaceWaterMeters - actualTransp;
                audit.TranspTotalMeters = audit.TranspTotalMeters + actualTransp;
            }

            // 7. Separated sub-canopy bare-soil evaporation with Ritchie (1972) Stage-2 surface crusting
            if (cell.RegolithDepthMeters > BareSoilMinRegolithMeters
                && cell.GroundSweMeters < SnowCoverThresholdMeters
                && rNetSoil > IrradianceWPerM2.Zero)
            {
                Fraction sNow = cell.SoilSaturationFrac;
                Fraction fSoilMoist = ((sNow - EcohydrologySubCellState.SWp)
                    / (EcohydrologySubCellState.SFc - EcohydrologySubCellState.SWp)).Limit01();
                Fraction dryDays = cell.DaysSinceRain / SecondsPerDay;
                Fraction fStage2 = Fraction.One / (Fraction.One + dryDays * Fraction.Of(1.4)).Sqrt();
                int stumpCount = cell.Stumps is null ? 0 : cell.Stumps.Length;
                Fraction litterLai = Fraction.Min(
                    Fraction.One,
                    (cell.GrassCuredBiomass * GrassSla).Index() * Fraction.Of(0.5)
                    + Fraction.Of(0.15) * cell.WoodyLiveLai.Index()
                    + Fraction.Of(0.03) * Fraction.Of(stumpCount));
                SpeedMps eSoilRate = SpeedMps.Mps(Fraction.Max(
                    Fraction.Zero,
                    InvRhoWaterLambdaV * Fraction.Of(1.26) * (delta / deltaPlusGamma) * rNetSoil.WPerM2()
                    * fSoilMoist * fStage2 * (Fraction.One - Fraction.Of(0.5) * litterLai)));
                Meter upperAvail = Meter.Min(UpperSoilEvapDepthMeters, cell.RegolithDepthMeters)
                    * (EcohydrologySubCellState.ThetaE * Fraction.Max(Fraction.Zero, sNow - EcohydrologySubCellState.SWp));
                Meter availSub = Meter.Max(Meter.Zero, cell.SubsurfaceWaterMeters - minSubM);
                Meter eSoilM = Meter.Min(eSoilRate * dt, Meter.Min(upperAvail, availSub));
                cell.SubsurfaceWaterMeters = cell.SubsurfaceWaterMeters - eSoilM;
                audit.BareSoilEvapMeters = audit.BareSoilEvapMeters + eSoilM;
            }
        }

        // 8. Gravity / Dupuit-Forchheimer lateral drainage above field capacity (or groundwater-buffered riparian seepage)
        Meter fcWaterM = maxSubM * EcohydrologySubCellState.SFc;
        if (!groundwaterBuffered && cell.SubsurfaceWaterMeters > fcWaterM)
        {
            Meter drainable = cell.SubsurfaceWaterMeters - fcWaterM;
            Fraction kDt = (Fraction.Of(0.045) + Fraction.Of(0.18) * site.SlopeFrac) * dtDays;
            Fraction drainFrac = kDt < Fraction.Of(0.05)
                ? kDt * (Fraction.One - Fraction.Of(0.5) * kDt)
                : Fraction.One - (-kDt).Exp();
            Meter drain = drainable * drainFrac;
            cell.SubsurfaceWaterMeters = cell.SubsurfaceWaterMeters - drain;
            audit.DrainageOutMeters = audit.DrainageOutMeters + drain;
        }
        else if (groundwaterBuffered)
        {
            Meter targetM = maxSubM * site.EquilSoilSaturationFrac;
            Meter diff = targetM - cell.SubsurfaceWaterMeters;
            Meter inflow = diff * (Fraction.One - (Fraction.Of(-0.35) * dtDays).Exp());
            cell.SubsurfaceWaterMeters = cell.SubsurfaceWaterMeters + inflow;
            audit.DrainageOutMeters = audit.DrainageOutMeters - inflow;
        }

        if (met.DayOfYear >= 166 && met.DayOfYear <= 243)
        {
            audit.SumSummerSoilSatFrac = audit.SumSummerSoilSatFrac + cell.SoilSaturationFrac;
            audit.SummerDaysCount++;
        }
    }

    /// <summary>
    /// Canonical midnight slow-ecology tick (<c>WorldTimeSeconds % 86400 == 0</c>):
    /// GDD_5 / ChillDays phenology, BIOME-BGC herbaceous growth &amp; drought curing, stump decay,
    /// weekly cohort DBH growth, and sunlit woody-gap sapling/sucker recruitment.
    /// </summary>
    public static void StepDailySlowEcology(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        long dayIdx,
        in EcoSiteCondition site,
        in EcoMetTick dailyMet,
        ref EcoWaterEnergyAudit audit,
        bool skipDailyLightningRoll = false,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider = null,
        Func<Meter, Meter, Meter, bool>? stemPlacementFilter = null)
    {
        int doy = dailyMet.DayOfYear;
        bool aggregatesDirty = false;

        // 1. Reset thermal accumulators on Jan 1 (DOY 1) and Oct 1 (DOY 274)
        if (doy == 1)
            cell.GrowingDegreeDays = DegreeDaysC.Zero;
        if (doy == 274)
            cell.ChillDays = DegreeDaysC.Zero;

        if (cell.GroundSweMeters < SnowCoverThresholdMeters && dailyMet.AirTempC > FiveC)
            cell.GrowingDegreeDays = cell.GrowingDegreeDays + DegreeDaysC.FromDailyExcess(dailyMet.AirTempC, FiveC, Fraction.One);
        if (dailyMet.AirTempC < FiveC)
            cell.ChillDays = cell.ChillDays + DegreeDaysC.FromDailyExcess(FiveC, dailyMet.AirTempC, Fraction.One);

        // Deciduous and semi-evergreen phenology (QuakingAspen, RiparianShrub, DryShrub)
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec spPhen = ref EcoGuildCatalog.Specs[g];
            if ((spPhen.IsEvergreen && spPhen.WinterBranchRatio >= Fraction.One) || g == (int)PlantGuild.MeadowGrass)
            {
                cell.GuildPhenology[g] = Fraction.One;
                continue;
            }

            Fraction phen = cell.GuildPhenology[g];
            if (doy < 235)
            {
                Fraction flushTarget = ((cell.GrowingDegreeDays.DegreeDays() - Fraction.Of(70.0)) / Fraction.Of(140.0)).Limit01();
                phen = Fraction.Max(phen, flushTarget);
                if (doy > 60 && phen > Fraction.Of(0.1) && dailyMet.DailyMinTempC < HardFrostC)
                    phen = Fraction.Max(Fraction.Zero, phen - Fraction.Of(0.12));
            }
            else
            {
                Fraction photoDrop = doy >= 245 ? Fraction.Of(0.022) : Fraction.Zero;
                Fraction frostDrop = dailyMet.DailyMinTempC < HardFrostC
                    ? Fraction.Of(0.14)
                    : (dailyMet.AirTempC < TwoC ? Fraction.Of(0.04) : Fraction.Zero);
                phen = Fraction.Max(Fraction.Zero, phen - (photoDrop + frostDrop));
            }
            cell.GuildPhenology[g] = phen;
        }

        // 2. Herbaceous BIOME-BGC carbon balance & summer drought curing (Running & Coughlan 1988)
        ref readonly EcoGuildSpec grassSpec = ref EcoGuildCatalog.Specs[(int)PlantGuild.MeadowGrass];
        Fraction sSat = cell.SoilSaturationFrac;
        Fraction sSatGrass = sSat;
        Meter zWtGrass = cell.WaterTableDepthMeters;
        if (local2mSoilSaturationProvider is not null)
        {
            // Sample a canonical 3x3 L2 (18 m) lattice across the 54 m L3 container from exact 2 m soil moisture
            Meter baseX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX);
            Meter baseZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ);
            Meter step18 = WorldGrid.L2Meters;
            Meter halfStep = WorldGrid.HalfSideMeters(WorldGridLevel.L2);
            Fraction satSum = Fraction.Zero;
            for (int gz = 0; gz < 3; gz++)
            {
                Meter sz = baseZ + step18 * Fraction.Of(gz) + halfStep;
                for (int gx = 0; gx < 3; gx++)
                {
                    Meter sx = baseX + step18 * Fraction.Of(gx) + halfStep;
                    satSum = satSum + local2mSoilSaturationProvider(sx, sz).Limit01();
                }
            }
            sSatGrass = satSum / Fraction.Of(9.0);
            zWtGrass = ComputeWaterTableDepth(cell.RegolithDepthMeters, sSatGrass);
        }
        Fraction fGrassT = EcoGuildCatalog.BetaThermal(in grassSpec, dailyMet.AirTempC);
        Fraction fGrassTheta = EcoGuildCatalog.FeddesMoisture(in grassSpec, sSatGrass, cell.RegolithDepthMeters, zWtGrass);
        Fraction grassDrought = (Fraction.One - fGrassTheta).Limit01();

        if (cell.GroundSweMeters < SnowCoverThresholdMeters && cell.GrowingDegreeDays >= DegreeDaysC.DegreeDays(15.0) && doy < 275)
        {
            if (cell.GrassLiveBiomass < SpringGrassSeedBiomass
                && site.SlopeFrac <= grassSpec.MaxSlopeFrac
                && cell.RegolithDepthMeters >= grassSpec.MinSoilDepthMeters
                && cell.CanopyTransmittance >= grassSpec.MinGermAl
                && fGrassT > Fraction.Of(0.15)
                && fGrassTheta > Fraction.Of(0.15))
                cell.GrassLiveBiomass = SpringGrassSeedBiomass;

            LeafAreaIndex grassLai = LeafAreaIndex.Min(grassSpec.MaxLaiCap, cell.GrassLiveBiomass * GrassSla);
            IrradianceWPerM2 iGround = dailyMet.SolarOpenWPerM2 * cell.CanopyTransmittance;
            Fraction aparMj = Fraction.Of(0.45) * iGround.WPerM2() * Fraction.Of(0.0864)
                * (Fraction.One - (-grassSpec.ExtinctionK * Fraction.Max(Fraction.Of(0.15), grassLai.Index())).Exp());
            BiomassRateKgPerM2PerDay gppRate = BiomassRateKgPerM2PerDay.KgPerM2PerDay(
                Fraction.Of(0.0022) * aparMj * fGrassT * fGrassTheta);
            Fraction q10 = Fraction.Of(2.0).Pow((dailyMet.AirTempC.Celsius() - Fraction.Of(15.0)) / Fraction.Of(10.0));
            BiomassRateKgPerM2PerDay respRate = BiomassRateKgPerM2PerDay.KgPerM2PerDay(
                Fraction.Of(0.006) * cell.GrassLiveBiomass.KgPerM2() * q10);

            Fraction growthEfficiency = Fraction.Of(0.75);
            if (gppRate >= respRate)
            {
                BiomassRateKgPerM2PerDay nppRate = (gppRate - respRate) * growthEfficiency;
                Fraction capFactor = (Fraction.One - cell.GrassLiveBiomass / GrassCapBiomass).Limit01();
                cell.GrassLiveBiomass = cell.GrassLiveBiomass + (nppRate * SecondsPerDay) * capFactor;
            }
            else
            {
                BiomassRateKgPerM2PerDay lossRate = (respRate - gppRate) * growthEfficiency;
                cell.GrassLiveBiomass = BiomassKgPerM2.Max(
                    MinGrassLiveBiomass,
                    cell.GrassLiveBiomass.SubtractClamped(lossRate * SecondsPerDay));
            }
        }

        // Drought curing & autumn frost senescence: live grass -> cured golden litter
        Fraction cureRate = Fraction.Zero;
        if (grassDrought > Fraction.Of(0.42) && dailyMet.AirTempC > TenC)
            cureRate = cureRate + Fraction.Of(0.065) * (grassDrought - Fraction.Of(0.42)) / Fraction.Of(0.58);
        if (doy >= 255 && dailyMet.DailyMinTempC < AutumnFrostC)
            cureRate = cureRate + Fraction.Of(0.08);
        else if (doy >= 270)
            cureRate = cureRate + Fraction.Of(0.025);

        if (cureRate > Fraction.Zero && cell.GrassLiveBiomass > CureMinBiomass)
        {
            BiomassKgPerM2 curedDelta = cell.GrassLiveBiomass * Fraction.Min(Fraction.Of(0.35), cureRate);
            cell.GrassLiveBiomass = cell.GrassLiveBiomass.SubtractClamped(curedDelta);
            cell.GrassCuredBiomass = cell.GrassCuredBiomass + curedDelta;
        }

        Fraction litterDecay = dailyMet.AirTempC > TwoC
            ? Fraction.Of(0.004) + Fraction.Of(0.022) * (sSatGrass / Fraction.Of(0.65)).Limit01()
            : Fraction.Of(0.0015);
        cell.GrassCuredBiomass = cell.GrassCuredBiomass * (Fraction.One - litterDecay);
        BiomassKgPerM2 totalGrass = cell.GrassLiveBiomass + cell.GrassCuredBiomass;
        cell.GrassCuringFrac = totalGrass > TinyBiomass
            ? (cell.GrassCuredBiomass / totalGrass).Limit01()
            : Fraction.Zero;

        // 3. Stump root decay (4-yr exponential), live Harmon log decay, Gardiner snag toppling, EcoStick FWD & weekly DBH growth
        Fraction dtYr = Fraction.One / Fraction.Of(365.0);
        WorldYears dtYears = WorldYears.Years(dtYr);
        bool deadwoodTopologyChanged = false;
        List<EcoStick>? newSticks = null;
        Meter cellMinX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX);
        Meter cellMinZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ);
        Meter cellMaxX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubX);
        Meter cellMaxZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubZ);

        EcoStump[]? stumps = cell.Stumps;
        if (stumps is not null && stumps.Length > 0)
        {
            Fraction stumpDecayStep = Fraction.One - (-dtYr / Fraction.Of(4.0)).Exp();
            Fraction inv255 = Fraction.One / Fraction.Of(255.0);
            for (int i = 0; i < stumps.Length; i++)
            {
                Fraction rd = Fraction.Of(stumps[i].RootDecayByte) * inv255;
                rd = rd + (Fraction.One - rd) * stumpDecayStep;
                int rdInt = (int)(rd * Fraction.Of(255.0)).RoundToLong();
                byte nextRd = (byte)Math.Clamp(rdInt, 0, 255);
                if (nextRd != stumps[i].RootDecayByte)
                {
                    stumps[i].RootDecayByte = nextRd;
                    aggregatesDirty = true;
                }
            }
        }

        // 3a-0. Unified observer-independent convective CG lightning schedule (López & Holle 1986; Eriksson 1987)
        // Executed BEFORE log/stick decay & snag toppling so live daytime strikes and midnight catch-up are bit-identical.
        if (!skipDailyLightningRoll
            && cell.Trees is not null && cell.Trees.Length > 0
            && TryDeriveDailyConvectiveStorm(
                worldSeed, cell.SubX, cell.SubZ, dayIdx, in site, in dailyMet,
                out RockiesWeatherRegime stormRegime,
                out TempC stormTempC,
                out PrecipRateMmPerHour stormPrecipRate,
                out int firstStormBlock,
                out int lastStormBlock))
        {
            var dayStrikes = new List<EcoLightningStrikeStamp>(4);
            if (EvaluateDeterministicCellDayStrikes(
                worldSeed, cell.SubX, cell.SubZ, dayIdx, in site,
                stormRegime, stormTempC, stormPrecipRate,
                firstStormBlock, lastStormBlock, dayStrikes) > 0)
            {
                for (int s = 0; s < dayStrikes.Count; s++)
                {
                    EcoLightningStrikeStamp st = dayStrikes[s];
                    if (cell.AppliedLightningStrikeHashes is not null && cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash))
                        continue;
                    ApplyLightningStrikeToCell(cell, worldSeed, st.WorldTime, st.StrikeHash, in site, st.PeakCurrentKiloAmps);
                }
            }
        }

        // 3a. Live Harmon (1986) fallen-log rot, Nelson/Fosberg greenwood seasoning & pruning (1:1 parity with spin-up)
        EcoFallenLog[]? logs = cell.FallenLogs;
        if (logs is not null && logs.Length > 0)
        {
            int writeLog = 0;
            bool logPruned = false;
            for (int i = 0; i < logs.Length; i++)
            {
                EcoFallenLog lg = logs[i];
                if (TryAdvanceLogDecay(ref lg, dtYears, out bool stageChanged))
                {
                    Fraction logSat = SampleLocalSoilSat(lg.XMeters, lg.ZMeters, local2mSoilSaturationProvider, sSat);
                    UpdateLogMoisture(ref lg, in dailyMet, cell.CanopyTransmittance, cell.SubCanopyWindAttenFrac, logSat, cell.GroundSweMeters);
                    logs[writeLog++] = lg;
                    if (stageChanged)
                        deadwoodTopologyChanged = true;
                }
                else
                {
                    logPruned = true;
                    deadwoodTopologyChanged = true;
                }
            }
            if (logPruned)
            {
                EcoFallenLog[] shrunk = writeLog == 0 ? Array.Empty<EcoFallenLog>() : new EcoFallenLog[writeLog];
                if (writeLog > 0) Array.Copy(logs, shrunk, writeLog);
                cell.FallenLogs = shrunk;
                logs = shrunk;
            }
        }

        // 3b. Live Gardiner (2000) windstorm uprooting (live trees >= 6.0 m -> Windthrow) and snag toppling (-> SnagFall)
        EcoTree[]? trees = cell.Trees;
        SpeedMps dailyPeakGust = SpeedMps.Max(dailyMet.OpenWindSpeedMps * Fraction.Of(1.45), site.MeanWindSpeedMps);
        if (trees is not null && trees.Length > 0)
        {
            Fraction baseRootAnch = (cell.RegolithDepthMeters / AnchorRefRegolithMeters).LimitTo(Fraction.Of(0.12), Fraction.Of(1.25));
            Fraction cellRootAnch = sSat > Fraction.Of(0.85)
                ? baseRootAnch * Fraction.Of(0.72)
                : baseRootAnch;

            List<EcoFallenLog>? newStormLogs = null;
            int liveWrite = 0;
            bool anyTreeFelledByWind = false;

            for (int i = 0; i < trees.Length; i++)
            {
                EcoTree t = trees[i];
                Fraction treeSat = SampleLocalSoilSat(t.XMeters, t.ZMeters, local2mSoilSaturationProvider, sSat);
                Fraction treeRootAnch = local2mSoilSaturationProvider is not null
                    ? (treeSat > Fraction.Of(0.85) ? baseRootAnch * Fraction.Of(0.72) : baseRootAnch)
                    : cellRootAnch;

                if (t.IsSnag)
                {
                    t.YearsSinceDeath = t.YearsSinceDeath + dtYears;
                    WorldYears maxSnagLife = ComputeSnagMaxLifeYears(t.Guild, t.StableId, t.DbhMeters);
                    if (EvaluateSnagToppling(
                        worldSeed, t.StableId, dayIdx,
                        t.DbhMeters, t.HeightMeters, t.Guild,
                        t.YearsSinceDeath, maxSnagLife,
                        treeRootAnch, dailyPeakGust, dtYears))
                    {
                        anyTreeFelledByWind = true;
                        deadwoodTopologyChanged = true;
                        aggregatesDirty = true;
                        if (t.DbhMeters >= MinLogDbhMeters)
                        {
                            EcoFallenLog fallen = CreateSnagFallLog(
                                t.StableId, t.Guild, t.XMeters, t.ZMeters,
                                t.DbhMeters, t.HeightMeters, t.WoodyBiomassKg,
                                dailyMet.WindYawRad ?? site.PrevailingWindYawRad,
                                worldSeed ^ (ulong)dayIdx);
                            newStormLogs ??= new List<EcoFallenLog>(2);
                            newStormLogs.Add(fallen);

                            EcoStick[] slashBuf = new EcoStick[4];
                            int slashCount = 0;
                            AppendImpactSlashSticks(worldSeed, in fallen, dayIdx, treeSat, slashBuf, ref slashCount, slashBuf.Length);
                            for (int s = 0; s < slashCount; s++)
                            {
                                EcoStick st = ClampStickToCell(slashBuf[s], cellMinX, cellMinZ, cellMaxX, cellMaxZ);
                                newSticks ??= new List<EcoStick>(8);
                                newSticks.Add(st);
                            }
                        }
                        continue;
                    }
                    trees[liveWrite++] = t;
                }
                else
                {
                    // Gardiner (2000) live-tree root-plate overturning windthrow (HeightMeters >= 6.0 m; uprooting leaves no stump)
                    bool windthrown = false;
                    if (!t.IsDead && t.HeightMeters >= LiveWindthrowMinHeightMeters)
                    {
                        Fraction dRatio = t.DbhMeters / WindthrowRefDbhMeters;
                        Fraction hRatio = t.HeightMeters / WindthrowRefHeightMeters;
                        Fraction aRatio = Fraction.Max(Fraction.Of(0.05), t.LeafAreaM2 / WindthrowRefLeafAreaM2);
                        Fraction uCritRatioSq = (treeRootAnch * dRatio * dRatio * dRatio) / (hRatio * aRatio);
                        SpeedMps uCrit = SpeedMps.Max(WindthrowMinSpeedMps, WindthrowRefSpeedMps * uCritRatioSq.Sqrt());
                        Fraction windRatio = dailyPeakGust / uCrit;
                        if (windRatio > Fraction.Of(0.78))
                        {
                            Fraction pWindthrow;
                            if (windRatio >= Fraction.Of(1.35))
                            {
                                pWindthrow = Fraction.One;
                            }
                            else
                            {
                                Fraction exc = windRatio - Fraction.Of(0.78);
                                Fraction hazardPerYear = Fraction.Of(0.12) * exc * exc;
                                pWindthrow = Fraction.One - (-hazardPerYear * dtYr).Exp();
                            }
                            ulong hWt = EcoDeterministicHash.Hash5(worldSeed ^ 0x41AD7400UL, (long)t.StableId, dayIdx, cell.SubX, cell.SubZ);
                            if (EcoDeterministicHash.Low24ToFraction(hWt) < pWindthrow)
                            {
                                windthrown = true;
                                anyTreeFelledByWind = true;
                                deadwoodTopologyChanged = true;
                                aggregatesDirty = true;
                                if (t.DbhMeters >= MinLogDbhMeters)
                                {
                                    var fallen = new EcoFallenLog
                                    {
                                        StableId = EcoDeterministicHash.FastMix(t.StableId ^ 0xF00D0001UL),
                                        SourceTreeStableId = t.StableId,
                                        XMeters = t.XMeters,
                                        ZMeters = t.ZMeters,
                                        LengthMeters = t.HeightMeters * Fraction.Of(0.95),
                                        RadiusMeters = t.DbhMeters * Fraction.Of(0.5),
                                        FallYawRad = ComputeWindthrowFallYawRad(
                                            t.StableId, hWt, dailyMet.WindYawRad ?? site.PrevailingWindYawRad),
                                        DryFuelKg = t.WoodyBiomassKg * Fraction.Of(0.80),
                                        DampFuelKg = MassKg.Zero,
                                        DecayFrac = Fraction.Of(0.01),
                                        WoodMoistureFrac = GreenWoodInitialMoistureFrac,
                                        Guild = t.Guild,
                                        DampFracByte = 0,
                                        Source = EcoFallenLogSource.Windthrow,
                                        DamageFlags = 0,
                                    };
                                    RebalanceLogFuelFromMoisture(ref fallen);
                                    newStormLogs ??= new List<EcoFallenLog>(2);
                                    newStormLogs.Add(fallen);

                                    EcoStick[] slashBuf = new EcoStick[4];
                                    int slashCount = 0;
                                    AppendImpactSlashSticks(worldSeed, in fallen, dayIdx, treeSat, slashBuf, ref slashCount, slashBuf.Length);
                                    for (int s = 0; s < slashCount; s++)
                                    {
                                        EcoStick st = ClampStickToCell(slashBuf[s], cellMinX, cellMinZ, cellMaxX, cellMaxZ);
                                        newSticks ??= new List<EcoStick>(8);
                                        newSticks.Add(st);
                                    }
                                }
                            }
                        }
                    }

                    if (!windthrown)
                        trees[liveWrite++] = t;
                }
            }

            if (anyTreeFelledByWind)
            {
                EcoTree[] nextTrees = liveWrite == 0 ? Array.Empty<EcoTree>() : new EcoTree[liveWrite];
                if (liveWrite > 0) Array.Copy(trees, nextTrees, liveWrite);
                cell.Trees = nextTrees;
                trees = nextTrees;

                if (newStormLogs is not null && newStormLogs.Count > 0)
                {
                    int existingCount = logs is null ? 0 : logs.Length;
                    EcoFallenLog[] mergedLogs = new EcoFallenLog[existingCount + newStormLogs.Count];
                    if (existingCount > 0) Array.Copy(logs!, mergedLogs, existingCount);
                    for (int k = 0; k < newStormLogs.Count; k++)
                        mergedLogs[existingCount + k] = newStormLogs[k];
                    Array.Sort(mergedLogs, static (a, b) => a.StableId.CompareTo(b.StableId));
                    cell.FallenLogs = mergedLogs;
                }
            }
        }

        // 3c. Fine woody debris (EcoStick): Harmon decay, Nelson/Fosberg moisture, and live canopy/snag shedding
        EcoStick[]? sticks = cell.Sticks;
        if (sticks is not null)
        {
            int writeStick = 0;
            bool stickPruned = false;
            for (int i = 0; i < sticks.Length; i++)
            {
                EcoStick st = sticks[i];
                if (TryAdvanceStickDecay(ref st, dtYears))
                {
                    Fraction stickSat = SampleLocalSoilSat(st.XMeters, st.ZMeters, local2mSoilSaturationProvider, sSat);
                    UpdateStickMoisture(ref st, in dailyMet, cell.CanopyTransmittance, cell.SubCanopyWindAttenFrac, stickSat, cell.GroundSweMeters);
                    sticks[writeStick++] = st;
                }
                else
                {
                    stickPruned = true;
                    deadwoodTopologyChanged = true;
                }
            }

            int currentStickTotal = writeStick + (newSticks is null ? 0 : newSticks.Count);
            if (trees is not null && trees.Length > 0 && currentStickTotal < MaxSticksPerCell)
            {
                for (int i = 0; i < trees.Length && currentStickTotal < MaxSticksPerCell; i++)
                {
                    ref readonly EcoTree t = ref trees[i];
                    if (!t.IsSnag && t.HeightMeters < Meter.Create(3.0)) continue;
                    Meter canopySweForTree = t.IsSnag ? Meter.Zero : cell.CanopySnowSweMeters;
                    Fraction treeSat = SampleLocalSoilSat(t.XMeters, t.ZMeters, local2mSoilSaturationProvider, sSat);
                    if (TryShedCanopyStick(
                        worldSeed, t.StableId, dayIdx, t.IsSnag, t.Guild,
                        t.XMeters, t.ZMeters, t.CrownRadiusMeters,
                        dailyPeakGust, dailyMet.WindYawRad ?? site.PrevailingWindYawRad,
                        canopySweForTree, treeSat, dtYears, out EcoStick shed))
                    {
                        Fraction shedSat = SampleLocalSoilSat(shed.XMeters, shed.ZMeters, local2mSoilSaturationProvider, sSat);
                        UpdateStickMoisture(ref shed, in dailyMet, cell.CanopyTransmittance, cell.SubCanopyWindAttenFrac, shedSat, cell.GroundSweMeters);
                        shed = ClampStickToCell(shed, cellMinX, cellMinZ, cellMaxX, cellMaxZ);
                        newSticks ??= new List<EcoStick>(4);
                        newSticks.Add(shed);
                        currentStickTotal++;
                        deadwoodTopologyChanged = true;
                    }
                }
            }

            if (stickPruned || (newSticks is not null && newSticks.Count > 0))
            {
                int addCount = newSticks is null ? 0 : Math.Min(newSticks.Count, Math.Max(0, MaxSticksPerCell - writeStick));
                int finalCount = writeStick + addCount;
                EcoStick[] nextSticks = finalCount == 0 ? Array.Empty<EcoStick>() : new EcoStick[finalCount];
                if (writeStick > 0) Array.Copy(sticks, nextSticks, writeStick);
                for (int k = 0; k < addCount; k++)
                    nextSticks[writeStick + k] = newSticks![k];
                if (nextSticks.Length > 1)
                    Array.Sort(nextSticks, static (a, b) => a.StableId.CompareTo(b.StableId));
                cell.Sticks = nextSticks;
            }
        }

        // 3d. Per-tree drought stress (2 m provider or cell saturation), live crown dieback, drought & age mortality
        if (trees is not null && trees.Length > 0)
        {
            if (cell.TreeDroughtStress is null || cell.TreeDroughtStress.Length != trees.Length)
                cell.TreeDroughtStress = new Fraction[trees.Length];

            bool growingDay = dailyMet.AirTempC > FourC && cell.GroundSweMeters < SnowCoverThresholdMeters;
            Fraction inv255 = Fraction.One / Fraction.Of(255.0);
            Fraction scale255 = Fraction.Of(255.0);
            Fraction stressDiebackThresh = Fraction.Of(0.78);
            Fraction stressDiebackSpan = Fraction.Of(0.22);
            Fraction stressRecoverThresh = Fraction.Of(0.45);
            Fraction maxDailyDieback = Fraction.Of(0.0040);
            Fraction dailyRecovery = Fraction.Of(0.015);
            Fraction droughtMortThresh = Fraction.Of(0.75);
            Fraction droughtMortDailyRate = Fraction.Of(0.0012);
            bool anyTreeDied = false;
            bool anySaplingPruned = false;

            for (int i = 0; i < trees.Length; i++)
            {
                ref EcoTree t = ref trees[i];
                if (t.IsDead)
                {
                    cell.TreeDroughtStress[i] = Fraction.One;
                    continue;
                }

                Fraction treeSat = SampleLocalSoilSat(t.XMeters, t.ZMeters, local2mSoilSaturationProvider, sSat);
                Meter treeZWt = ComputeWaterTableDepth(cell.RegolithDepthMeters, treeSat);
                ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)t.Guild];
                Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in sp, treeSat, cell.RegolithDepthMeters, treeZWt);
                Fraction drought = (Fraction.One - fTheta).Limit01();
                cell.TreeDroughtStress[i] = drought;

                bool treeDied = false;

                // Background age mortality hazard (4 / AgeMaxYears; Botkin et al. 1972)
                Fraction hAgePerYr = Fraction.Of(4.0) / sp.AgeMaxYears.Years();
                Fraction pAgeDay = Fraction.One - (-hAgePerYr * dtYr).Exp();
                ulong hAge = EcoDeterministicHash.Hash5(worldSeed ^ 0xA6E00001UL, (long)t.StableId, dayIdx, cell.SubX, cell.SubZ);
                if (EcoDeterministicHash.ToUnitFraction(hAge) < pAgeDay)
                    treeDied = true;

                if (!treeDied && growingDay)
                {
                    Fraction deadFrac = Fraction.Of(t.DeadnessByte) * inv255;
                    if (drought > stressDiebackThresh)
                    {
                        Fraction excess = ((drought - stressDiebackThresh) / stressDiebackSpan).Limit01();
                        deadFrac = Fraction.Min(Fraction.One, deadFrac + maxDailyDieback * excess);

                        bool hydraulicFailure = deadFrac >= Fraction.Of(0.995);
                        if (!hydraulicFailure && drought > droughtMortThresh)
                        {
                            Fraction mortProb = droughtMortDailyRate * ((drought - droughtMortThresh) / Fraction.Of(0.25)).Limit01();
                            ulong hMort = EcoDeterministicHash.Hash5(worldSeed ^ 0xD2006471UL, (long)t.StableId, dayIdx, cell.SubX, cell.SubZ);
                            if (EcoDeterministicHash.ToUnitFraction(hMort) < mortProb)
                                hydraulicFailure = true;
                        }

                        if (hydraulicFailure)
                        {
                            treeDied = true;
                        }
                        else
                        {
                            int db = (deadFrac * scale255 + Fraction.Of(0.5)).FloorToInt();
                            t.DeadnessByte = (byte)Math.Clamp(db, 1, 254);
                        }
                    }
                    else if (drought < stressRecoverThresh && t.DeadnessByte > 0)
                    {
                        deadFrac = Fraction.Max(Fraction.Zero, deadFrac - dailyRecovery);
                        int db = (deadFrac * scale255 + Fraction.Of(0.5)).FloorToInt();
                        t.DeadnessByte = (byte)Math.Clamp(db, 0, 254);
                    }
                }

                if (treeDied)
                {
                    t.DeadnessByte = 255;
                    t.LeafAreaM2 = AreaM2.Zero;
                    t.YearsSinceDeath = WorldYears.Zero;
                    cell.TreeDroughtStress[i] = Fraction.One;
                    if (t.DbhMeters >= MinSnagDbhMeters)
                    {
                        t.HeightMeters = Meter.Max(Meter.Create(2.0), t.HeightMeters * ComputeSnagBrokenTopHeightFrac(t.StableId));
                        t.CrownRadiusMeters = t.CrownRadiusMeters * Fraction.Of(0.65);
                        t.WoodyBiomassKg = t.WoodyBiomassKg * Fraction.Of(0.80);
                        t.LeanByte = (byte)Math.Min(255, t.LeanByte + 25);
                    }
                    else
                    {
                        anySaplingPruned = true;
                    }
                    anyTreeDied = true;
                    deadwoodTopologyChanged = true;
                    aggregatesDirty = true;
                }
            }

            if (anySaplingPruned)
            {
                int keep = 0;
                for (int i = 0; i < trees.Length; i++)
                {
                    if (!trees[i].IsDead || trees[i].DbhMeters >= MinSnagDbhMeters)
                        keep++;
                }
                EcoTree[] nextTrees = keep == 0 ? Array.Empty<EcoTree>() : new EcoTree[keep];
                Fraction[] nextStress = keep == 0 ? Array.Empty<Fraction>() : new Fraction[keep];
                int w = 0;
                for (int i = 0; i < trees.Length; i++)
                {
                    if (!trees[i].IsDead || trees[i].DbhMeters >= MinSnagDbhMeters)
                    {
                        nextTrees[w] = trees[i];
                        nextStress[w] = cell.TreeDroughtStress[i];
                        w++;
                    }
                }
                cell.Trees = nextTrees;
                cell.TreeDroughtStress = nextStress;
                trees = nextTrees;
            }

            if (anyTreeDied)
                aggregatesDirty = true;
        }

        if (deadwoodTopologyChanged)
            cell.CellFeatureRevision++;

        EcoAnnualClimateSummary? cachedAnnualClimate = null;
        if (trees is not null && dailyMet.AirTempC > FourC && cell.GroundSweMeters < SnowCoverThresholdMeters
            && (((dayIdx % 7L) + 7L) % 7L == 0L))
        {
            EcoAnnualClimateSummary annualCl = EcoClimatePhysics.ComputeAnnualSummary(in site);
            cachedAnnualClimate = annualCl;
            Fraction kf = annualCl.KrummholzHeightFactor;
            Fraction sqrtK = Fraction.Max(Fraction.Of(0.05), kf).Sqrt();
            Fraction crownScale = Fraction.Max(Fraction.Of(0.5), sqrtK);
            Fraction leafScale = Fraction.Max(Fraction.Of(0.35), kf);
            Meter breastH = Meter.Create(1.37);
            Meter minTreeH = Meter.Create(1.40);
            Meter minCrownR = Meter.Create(0.45);

            Span<Meter> siteHMax = stackalloc Meter[3];
            Span<Meter> siteDMax = stackalloc Meter[3];
            Span<Fraction> siteB2 = stackalloc Fraction[3];
            Span<Fraction> siteB3 = stackalloc Fraction[3];
            for (int g = 0; g < 3; g++)
            {
                ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                Meter hMax = Meter.Max(Meter.Create(1.8), sp.HMaxMeters * kf);
                Meter dMax = Meter.Max(Meter.Create(0.10), sp.DMaxMeters * sqrtK);
                siteHMax[g] = hMax;
                siteDMax[g] = dMax;
                siteB2[g] = Fraction.Of(2.0) * ((hMax - breastH) / dMax);
                siteB3[g] = (hMax - breastH).Meters() / (dMax.Meters() * dMax.Meters());
            }

            WorldYears stepYr = WorldYears.Years(Fraction.Of(7.0) / Fraction.Of(365.0));
            Fraction woodyTauGrow = Fraction.Max(Fraction.Of(0.35), cell.WoodyTransmittance);
            Meter zWt = cell.WaterTableDepthMeters;
            Fraction timeScale = woodyTauGrow * (stepYr.Years() * Fraction.Of(2.5));
            Span<Fraction> betaTGuild = stackalloc Fraction[3];
            Span<Fraction> fSiteGuild = stackalloc Fraction[3];
            for (int g = 0; g < 3; g++)
            {
                ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                betaTGuild[g] = EcoGuildCatalog.BetaThermal(in sp, dailyMet.AirTempC);
                fSiteGuild[g] = betaTGuild[g]
                    * EcoGuildCatalog.FeddesMoisture(in sp, sSat, cell.RegolithDepthMeters, zWt)
                    * timeScale;
            }

            bool anyTreeGrew = false;
            for (int i = 0; i < trees.Length; i++)
            {
                ref EcoTree t = ref trees[i];
                if (t.IsDead) continue;
                int g = (int)t.Guild;
                Fraction fSite;
                if (local2mSoilSaturationProvider is not null)
                {
                    Fraction treeSat = local2mSoilSaturationProvider(t.XMeters, t.ZMeters).Limit01();
                    Meter treeZWt = ComputeWaterTableDepth(cell.RegolithDepthMeters, treeSat);
                    ref readonly EcoGuildSpec spLocal = ref EcoGuildCatalog.Specs[g];
                    fSite = betaTGuild[g]
                        * EcoGuildCatalog.FeddesMoisture(in spLocal, treeSat, cell.RegolithDepthMeters, treeZWt)
                        * timeScale;
                }
                else
                {
                    fSite = fSiteGuild[g];
                }
                if (fSite > Fraction.Zero)
                {
                    ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                    Meter dMax = siteDMax[g];
                    Meter hMax = siteHMax[g];
                    Fraction b2 = siteB2[g];
                    Fraction b3 = siteB3[g];
                    Fraction dOld = t.DbhMeters.Meters();

                    // Preserve local alpine/krummholz height, crown, and leaf scaling so wind-dwarfed
                    // alpine stems never snap up to lowland allometry during live DBH increments.
                    Fraction expectedSpanOld = Fraction.Max(Fraction.Of(0.03), b2 * dOld - b3 * dOld * dOld);
                    Fraction actualSpanOld = Fraction.Max(Fraction.Of(0.03), (t.HeightMeters - breastH).Meters());
                    Fraction localHFactor = (actualSpanOld / expectedSpanOld).LimitTo(Fraction.Of(0.05), Fraction.One);
                    Fraction effHMaxVal = Fraction.Max(Fraction.Of(1.8), breastH.Meters() + (hMax - breastH).Meters() * localHFactor);

                    Fraction sizeRatio = ((dOld * t.HeightMeters.Meters()) / (dMax.Meters() * effHMaxVal))
                        .LimitTo(Fraction.Zero, Fraction.Of(0.995));
                    Fraction denom = Fraction.Max(
                        Fraction.One,
                        Fraction.Of(2.74) + Fraction.Of(3.0) * (b2 * localHFactor) * dOld - Fraction.Of(4.0) * (b3 * localHFactor) * dOld * dOld);
                    Fraction dD = (sp.GrowthGMetersPerYear * dOld * (Fraction.One - sizeRatio) / denom) * fSite;
                    if (dD > Fraction.Zero)
                    {
                        Meter dNewM = Meter.Min(dMax, Meter.Meters(dOld + dD));
                        Fraction dNew = dNewM.Meters();
                        Fraction rel = dNew / Fraction.Max(Fraction.Of(0.005), dOld);
                        t.DbhMeters = dNewM;
                        Fraction newSpan = (b2 * dNew - b3 * dNew * dNew) * localHFactor;
                        t.HeightMeters = Meter.Max(minTreeH, breastH + Meter.Meters(newSpan));
                        Fraction sqrtD = dNew.Sqrt();
                        Fraction d075 = (dNew * sqrtD).Sqrt();
                        t.CrownRadiusMeters = Meter.Max(minCrownR, Meter.Meters(sp.CrownC * sqrtD * crownScale));
                        t.LeafAreaM2 = AreaM2.SquareMeters(sp.LeafAlpha * dNew * d075 * leafScale);
                        t.WoodyBiomassKg = t.WoodyBiomassKg * (Fraction.One + sp.JenkinsB1 * (rel - Fraction.One));
                        anyTreeGrew = true;
                    }
                }
                t.AgeYears = t.AgeYears + stepYr;
            }
            if (anyTreeGrew)
                aggregatesDirty = true;
        }

        // 4. Growing-season guild-appropriate recruitment (SubalpineConifer, MontanePine, QuakingAspen,
        //    RiparianShrub, DryShrub) + clonal QuakingAspen root-suckering (1.25–1.90 m around felled aspen stumps)
        if (trees is not null
            && doy >= 155 && doy <= 220
            && cell.GroundSweMeters < SnowCoverThresholdMeters)
        {
            EcoAnnualClimateSummary annualCl = cachedAnnualClimate ?? EcoClimatePhysics.ComputeAnnualSummary(in site);
            Fraction kf = annualCl.KrummholzHeightFactor;
            Fraction sqrtK = Fraction.Max(Fraction.Of(0.05), kf).Sqrt();
            Fraction crownScale = Fraction.Max(Fraction.Of(0.5), sqrtK);
            Fraction leafScale = Fraction.Max(Fraction.Of(0.35), kf);
            Meter breastH = Meter.Create(1.37);
            Meter minTreeH = Meter.Create(1.40);
            Meter minCrownR = Meter.Create(0.45);
            Meter filterClearance = Meter.Create(0.5);
            Fraction minTreeSepSq = EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters()
                * EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters();
            Fraction minShrubSepSq = EcohydrologySpinupEngine.MinShrubSpacingMeters.Meters()
                * EcohydrologySpinupEngine.MinShrubSpacingMeters.Meters();
            Fraction gapLight = cell.WoodyTransmittance;
            EcoShrubPatch[]? shrubs = cell.Shrubs;

            // 4a. Clonal QuakingAspen root-suckering (1.25–1.90 m around recently felled aspen stumps; ecohydrology-design.md §3A.4)
            if (stumps is not null && stumps.Length > 0 && gapLight >= Fraction.Of(0.30))
            {
                ref readonly EcoGuildSpec aspenSp = ref EcoGuildCatalog.Specs[(int)PlantGuild.QuakingAspen];
                if (cell.RegolithDepthMeters >= aspenSp.MinSoilDepthMeters
                    && site.SlopeFrac <= aspenSp.MaxSlopeFrac
                    && annualCl.AnnualGdd5 >= aspenSp.GddMin
                    && kf > Fraction.Of(0.02))
                {
                    Fraction aspenBetaT = EcoGuildCatalog.BetaThermal(in aspenSp, dailyMet.AirTempC);
                    if (aspenBetaT > Fraction.Zero)
                    {
                        for (int si = 0; si < stumps.Length; si++)
                        {
                            ref readonly EcoStump st = ref stumps[si];
                            if (st.Guild != PlantGuild.QuakingAspen || st.RootDecayFrac >= Fraction.Of(0.85))
                                continue;

                            ulong hSuck = EcoDeterministicHash.Hash5(worldSeed ^ 0xA59E0001UL, (long)st.StableId, dayIdx, cell.SubX, cell.SubZ);
                            Fraction intactRoots = Fraction.One - st.RootDecayFrac;
                            Fraction pSucker = Fraction.Of(0.06) * intactRoots * ((gapLight - Fraction.Of(0.30)) / Fraction.Of(0.70)).Limit01();
                            if (EcoDeterministicHash.ToUnitFraction(hSuck) >= pSucker)
                                continue;

                            Meter radius = Meter.Create(1.25) + Meter.Create(0.65) * EcoDeterministicHash.Slice16ToFraction(hSuck, 16);
                            AngleRad theta = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(hSuck, 32);
                            Meter sx = st.XMeters + radius * theta.Cos();
                            Meter sz = st.ZMeters + radius * theta.Sin();
                            if (sx < cellMinX || sx >= cellMaxX || sz < cellMinZ || sz >= cellMaxZ)
                                continue;
                            if (stemPlacementFilter is not null && !stemPlacementFilter(sx, sz, filterClearance))
                                continue;
                            if (!IsLiveRecruitPositionClear(trees, shrubs, sx, sz, minTreeSepSq, minShrubSepSq, isShrub: false))
                                continue;

                            Fraction suckSat = SampleLocalSoilSat(sx, sz, local2mSoilSaturationProvider, sSat);
                            Meter suckZWt = ComputeWaterTableDepth(cell.RegolithDepthMeters, suckSat);
                            if (EcoGuildCatalog.FeddesMoisture(in aspenSp, suckSat, cell.RegolithDepthMeters, suckZWt) <= Fraction.Zero)
                                continue;

                            EcoTree sucker = BuildRecruitedSapling(
                                EcoDeterministicHash.Mix64(hSuck ^ 0xA59E9999UL),
                                PlantGuild.QuakingAspen, sx, sz, (byte)(hSuck & 0xFFUL),
                                kf, sqrtK, crownScale, leafScale, breastH, minTreeH, minCrownR);

                            EcoTree[] grown = new EcoTree[trees.Length + 1];
                            Array.Copy(trees, grown, trees.Length);
                            grown[grown.Length - 1] = sucker;
                            Array.Sort(grown, static (a, b) => a.StableId.CompareTo(b.StableId));
                            cell.Trees = grown;
                            trees = grown;
                            cell.CellFeatureRevision++;
                            audit.SaplingsRecruited++;
                            aggregatesDirty = true;
                            break;
                        }
                    }
                }
            }

            // 4b. Seed-based tree recruitment across viable guilds (SubalpineConifer, MontanePine, QuakingAspen)
            if (gapLight >= EcoGuildCatalog.Specs[(int)PlantGuild.SubalpineConifer].MinGermAl && kf > Fraction.Of(0.02))
            {
                ulong hRec = EcoDeterministicHash.Hash5(worldSeed ^ 0x5EED0001UL, cell.SubX, cell.SubZ, dayIdx, 1);
                Fraction uRec = EcoDeterministicHash.ToUnitFraction(hRec);
                Fraction lightFactor = gapLight >= Fraction.Of(0.35)
                    ? ((gapLight - Fraction.Of(0.35)) / Fraction.Of(0.65)).Limit01()
                    : Fraction.Of(0.18) * ((gapLight - Fraction.Of(0.14)) / Fraction.Of(0.21)).Limit01();
                Fraction pDayRecruit = Fraction.Of(0.14) * lightFactor * (sSat / Fraction.Of(0.45)).Limit01();
                if (uRec < pDayRecruit)
                {
                    Meter x = cellMinX + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x11UL));
                    Meter z = cellMinZ + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x22UL));

                    if ((stemPlacementFilter is null || stemPlacementFilter(x, z, filterClearance))
                        && IsLiveRecruitPositionClear(trees, shrubs, x, z, minTreeSepSq, minShrubSepSq, isShrub: false))
                    {
                        Fraction recSat = SampleLocalSoilSat(x, z, local2mSoilSaturationProvider, sSat);
                        Meter recZWt = ComputeWaterTableDepth(cell.RegolithDepthMeters, recSat);
                        Span<Fraction> wTree = stackalloc Fraction[3];
                        Fraction wSum = Fraction.Zero;
                        for (int g = 0; g < 3; g++)
                        {
                            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                            if (cell.RegolithDepthMeters < sp.MinSoilDepthMeters
                                || site.SlopeFrac > sp.MaxSlopeFrac
                                || annualCl.AnnualGdd5 < sp.GddMin
                                || gapLight < sp.MinGermAl)
                            {
                                wTree[g] = Fraction.Zero;
                                continue;
                            }
                            Fraction fT = EcoGuildCatalog.BetaThermal(in sp, dailyMet.AirTempC);
                            Fraction fTheta = EcoGuildCatalog.FeddesMoisture(in sp, recSat, cell.RegolithDepthMeters, recZWt);
                            Fraction fL = EcoGuildCatalog.LightResponse(in sp, gapLight);
                            Fraction wg = fT * fTheta * fL;
                            wTree[g] = wg;
                            wSum = wSum + wg;
                        }

                        if (wSum > Fraction.Zero)
                        {
                            Fraction uGuild = EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x33UL)) * wSum;
                            PlantGuild g = uGuild < wTree[0]
                                ? PlantGuild.SubalpineConifer
                                : (uGuild < wTree[0] + wTree[1] ? PlantGuild.MontanePine : PlantGuild.QuakingAspen);

                            EcoTree sapling = BuildRecruitedSapling(
                                EcoDeterministicHash.Mix64(hRec ^ 0x9999UL),
                                g, x, z, (byte)(hRec & 0xFFUL),
                                kf, sqrtK, crownScale, leafScale, breastH, minTreeH, minCrownR);

                            EcoTree[] grown = new EcoTree[trees.Length + 1];
                            Array.Copy(trees, grown, trees.Length);
                            grown[grown.Length - 1] = sapling;
                            Array.Sort(grown, static (a, b) => a.StableId.CompareTo(b.StableId));
                            cell.Trees = grown;
                            trees = grown;
                            cell.CellFeatureRevision++;
                            audit.SaplingsRecruited++;
                            aggregatesDirty = true;
                        }
                    }
                }
            }

            // 4c. Shrub recruitment (RiparianShrub, DryShrub) into cell.Shrubs
            if (shrubs is not null && gapLight >= EcoGuildCatalog.Specs[(int)PlantGuild.RiparianShrub].MinGermAl)
            {
                ulong hShrub = EcoDeterministicHash.Hash5(worldSeed ^ 0x542B0001UL, cell.SubX, cell.SubZ, dayIdx, 2);
                Fraction pShrubDay = Fraction.Of(0.05) * ((gapLight - Fraction.Of(0.20)) / Fraction.Of(0.80)).Limit01();
                if (EcoDeterministicHash.ToUnitFraction(hShrub) < pShrubDay)
                {
                    Meter sx = cellMinX + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hShrub ^ 0x11UL));
                    Meter sz = cellMinZ + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hShrub ^ 0x22UL));
                    if ((stemPlacementFilter is null || stemPlacementFilter(sx, sz, filterClearance))
                        && IsLiveRecruitPositionClear(trees, shrubs, sx, sz, minTreeSepSq, minShrubSepSq, isShrub: true))
                    {
                        Fraction shSat = SampleLocalSoilSat(sx, sz, local2mSoilSaturationProvider, sSat);
                        Meter shZWt = ComputeWaterTableDepth(cell.RegolithDepthMeters, shSat);
                        Fraction wRip = Fraction.Zero;
                        Fraction wDry = Fraction.Zero;
                        for (int g = 3; g <= 4; g++)
                        {
                            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                            if (cell.RegolithDepthMeters < sp.MinSoilDepthMeters
                                || site.SlopeFrac > sp.MaxSlopeFrac
                                || annualCl.AnnualGdd5 < sp.GddMin
                                || gapLight < sp.MinGermAl)
                                continue;
                            Fraction wg = EcoGuildCatalog.BetaThermal(in sp, dailyMet.AirTempC)
                                * EcoGuildCatalog.FeddesMoisture(in sp, shSat, cell.RegolithDepthMeters, shZWt)
                                * EcoGuildCatalog.LightResponse(in sp, gapLight);
                            if (g == 3) wRip = wg;
                            else wDry = wg;
                        }
                        Fraction wShSum = wRip + wDry;
                        if (wShSum > Fraction.Zero)
                        {
                            PlantGuild sg = (EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hShrub ^ 0x33UL)) * wShSum) < wRip
                                ? PlantGuild.RiparianShrub
                                : PlantGuild.DryShrub;
                            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)sg];
                            Meter initDbh = Meter.Create(0.018);
                            Fraction frac = (initDbh / sp.DMaxMeters).LimitTo(Fraction.Of(0.05), Fraction.One);
                            Fraction sqrtFrac = frac.Sqrt();
                            Fraction windScale = Fraction.Max(Fraction.Of(0.45), sqrtK);
                            Meter shH = (Meter.Create(0.35) + (sp.HMaxMeters - Meter.Create(0.35)) * sqrtFrac) * windScale;
                            Meter shRc = Meter.Max(minCrownR, Meter.Meters(sp.CrownC * initDbh.Meters().Sqrt()));
                            Fraction shCrownLai = sp.LeafAlpha * (Fraction.Of(0.45) + Fraction.Of(0.55) * sqrtFrac);
                            AreaM2 shLeafArea = AreaM2.FromRect(shRc, shRc) * (Fraction.Pi * shCrownLai);

                            var patch = new EcoShrubPatch
                            {
                                StableId = EcoDeterministicHash.Mix64(hShrub ^ 0x542B9999UL),
                                XMeters = sx,
                                ZMeters = sz,
                                CrownRadiusMeters = shRc,
                                HeightMeters = shH,
                                LeafAreaM2 = shLeafArea,
                                AgeYears = WorldYears.Years(1.0),
                                Guild = sg,
                                DeadnessByte = 0,
                            };
                            EcoShrubPatch[] nextShrubs = new EcoShrubPatch[shrubs.Length + 1];
                            Array.Copy(shrubs, nextShrubs, shrubs.Length);
                            nextShrubs[nextShrubs.Length - 1] = patch;
                            Array.Sort(nextShrubs, static (a, b) => a.StableId.CompareTo(b.StableId));
                            cell.Shrubs = nextShrubs;
                            cell.CellFeatureRevision++;
                            aggregatesDirty = true;
                        }
                    }
                }
            }
        }

        if (aggregatesDirty)
            RecomputeAggregates(cell);
        else
            RefreshScalarsFromPeaks(cell);
    }

    private static bool IsLiveRecruitPositionClear(
        EcoTree[] trees,
        EcoShrubPatch[]? shrubs,
        Meter x,
        Meter z,
        Fraction minTreeSepSq,
        Fraction minShrubSepSq,
        bool isShrub)
    {
        Fraction treeSepSq = isShrub ? minShrubSepSq : minTreeSepSq;
        for (int i = 0; i < trees.Length; i++)
        {
            Fraction dx = (x - trees[i].XMeters).Meters();
            Fraction dz = (z - trees[i].ZMeters).Meters();
            if (dx * dx + dz * dz < treeSepSq)
                return false;
        }
        if (shrubs is not null)
        {
            for (int i = 0; i < shrubs.Length; i++)
            {
                Fraction dx = (x - shrubs[i].XMeters).Meters();
                Fraction dz = (z - shrubs[i].ZMeters).Meters();
                if (dx * dx + dz * dz < minShrubSepSq)
                    return false;
            }
        }
        return true;
    }

    private static EcoTree BuildRecruitedSapling(
        ulong stableId,
        PlantGuild g,
        Meter x,
        Meter z,
        byte yawByte,
        Fraction kf,
        Fraction sqrtK,
        Fraction crownScale,
        Fraction leafScale,
        Meter breastH,
        Meter minTreeH,
        Meter minCrownR)
    {
        ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)g];
        Meter hMax = Meter.Max(Meter.Create(1.8), sp.HMaxMeters * kf);
        Meter dMax = Meter.Max(Meter.Create(0.10), sp.DMaxMeters * sqrtK);
        Fraction b2 = Fraction.Of(2.0) * ((hMax - breastH) / dMax);
        Fraction b3 = (hMax - breastH).Meters() / (dMax.Meters() * dMax.Meters());
        Meter dbh = Meter.Min(dMax, Meter.Create(0.018));
        Fraction dVal = dbh.Meters();
        Fraction sqrtD = dVal.Sqrt();
        Fraction d075 = (dVal * sqrtD).Sqrt();
        return new EcoTree
        {
            StableId = stableId,
            XMeters = x,
            ZMeters = z,
            DbhMeters = dbh,
            HeightMeters = Meter.Max(minTreeH, breastH + Meter.Meters(b2 * dVal - b3 * dVal * dVal)),
            CrownRadiusMeters = Meter.Max(minCrownR, Meter.Meters(sp.CrownC * sqrtD * crownScale)),
            LeafAreaM2 = AreaM2.SquareMeters(sp.LeafAlpha * dVal * d075 * leafScale),
            WoodyBiomassKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, dbh),
            AgeYears = WorldYears.Years(1.0),
            YearsSinceDeath = WorldYears.Zero,
            Guild = g,
            DeadnessByte = 0,
            LeanByte = 0,
            YawByte = yawByte,
        };
    }

    /// <summary>O(1) refresh of current phenology-weighted LAI, transmittances, and sub-canopy wind attenuation.</summary>
    public static void RefreshScalarsFromPeaks(EcohydrologySubCellState cell)
    {
        LeafAreaIndex grassLiveLai = LeafAreaIndex.Min(
            EcoGuildCatalog.Specs[(int)PlantGuild.MeadowGrass].MaxLaiCap,
            cell.GrassLiveBiomass * GrassSla);
        cell.GuildPeakLai[(int)PlantGuild.MeadowGrass] = grassLiveLai;
        cell.GuildMeanHeight[(int)PlantGuild.MeadowGrass] = grassLiveLai > LeafAreaIndex.Of(0.01)
            ? Meter.Min(Meter.Create(0.45), Meter.Create(0.12) + Meter.Create(0.14) * grassLiveLai.Index())
            : Meter.Zero;

        Fraction optDepth = Fraction.Zero;
        Fraction woodyOptDepth = Fraction.Zero;
        LeafAreaIndex totalLive = LeafAreaIndex.Zero;
        LeafAreaIndex woodyLive = LeafAreaIndex.Zero;

        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
            LeafAreaIndex peak = cell.GuildPeakLai[g];
            Fraction phen = g == (int)PlantGuild.MeadowGrass
                ? Fraction.One
                : (sp.IsEvergreen && sp.WinterBranchRatio >= Fraction.One
                    ? Fraction.One
                    : sp.WinterBranchRatio + (Fraction.One - sp.WinterBranchRatio) * cell.GuildPhenology[g].Limit01());
            LeafAreaIndex curLai = peak * phen;
            cell.GuildLai[g] = curLai;

            Fraction kLai = sp.ExtinctionK * curLai.Index();
            cell.GuildLaiActive[g] = curLai > TinyLai
                ? LeafAreaIndex.Of((Fraction.One - (-kLai).Exp()) / sp.ExtinctionK)
                : LeafAreaIndex.Zero;
            optDepth = optDepth + kLai;
            totalLive = totalLive + curLai;
            if (g < 5)
            {
                woodyLive = woodyLive + curLai;
                woodyOptDepth = woodyOptDepth + kLai;
            }
        }

        cell.SumKLai = optDepth;
        cell.TotalLiveLai = totalLive;
        cell.WoodyLiveLai = woodyLive;
        cell.CanopyTransmittance = (-optDepth).Exp();
        cell.WoodyTransmittance = (-woodyOptDepth).Exp();
        cell.SubCanopyWindAttenFrac = (Fraction.Of(-0.36) * woodyLive.Index()).Exp();
    }

    /// <summary>Player fells a live tree by <see cref="EcoTree.StableId"/>, inserting an <see cref="EcoStump"/> and <see cref="EcoFallenLog"/>.</summary>
    public static bool ApplyPlayerFelling(EcohydrologySubCellState cell, PlayerFellingStamp stamp)
    {
        if (cell.Trees is null || cell.Stumps is null || cell.FallenLogs is null)
            throw new InvalidOperationException("Cannot apply player felling to a compacted cell; materialize first.");

        EcoTree[] trees = cell.Trees;
        int idx = -1;
        for (int i = 0; i < trees.Length; i++)
        {
            if (trees[i].StableId == stamp.TreeStableId && !trees[i].IsDead)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return false;

        EcoTree t = trees[idx];
        EcoTree[] nextTrees = new EcoTree[trees.Length - 1];
        if (idx > 0) Array.Copy(trees, 0, nextTrees, 0, idx);
        if (idx < trees.Length - 1) Array.Copy(trees, idx + 1, nextTrees, idx, trees.Length - idx - 1);
        cell.Trees = nextTrees;

        EcoStump[] nextStumps = new EcoStump[cell.Stumps.Length + 1];
        Array.Copy(cell.Stumps, nextStumps, cell.Stumps.Length);
        nextStumps[nextStumps.Length - 1] = new EcoStump
        {
            StableId = EcoDeterministicHash.Mix64(t.StableId ^ 0x57000001UL),
            SourceTreeStableId = t.StableId,
            FelledAtWorldTime = stamp.WorldTime,
            XMeters = t.XMeters,
            ZMeters = t.ZMeters,
            DbhMeters = t.DbhMeters,
            Guild = t.Guild,
            RootDecayByte = 0,
        };
        Array.Sort(nextStumps, static (a, b) => a.StableId.CompareTo(b.StableId));
        cell.Stumps = nextStumps;

        EcoFallenLog[] nextLogs = new EcoFallenLog[cell.FallenLogs.Length + 1];
        Array.Copy(cell.FallenLogs, nextLogs, cell.FallenLogs.Length);
        var felledLog = new EcoFallenLog
        {
            StableId = EcoDeterministicHash.Mix64(t.StableId ^ 0x57000002UL),
            SourceTreeStableId = t.StableId,
            XMeters = t.XMeters,
            ZMeters = t.ZMeters,
            LengthMeters = t.HeightMeters * Fraction.Of(0.92),
            RadiusMeters = t.DbhMeters * Fraction.Of(0.5),
            FallYawRad = stamp.FallYawRad,
            DryFuelKg = t.WoodyBiomassKg * Fraction.Of(0.25),
            DampFuelKg = t.WoodyBiomassKg * Fraction.Of(0.65),
            DecayFrac = Fraction.Zero,
            WoodMoistureFrac = GreenWoodInitialMoistureFrac,
            Guild = t.Guild,
            DampFracByte = 150,
            Source = EcoFallenLogSource.PlayerFelled,
            DamageFlags = 0,
        };
        RebalanceLogFuelFromMoisture(ref felledLog);
        nextLogs[nextLogs.Length - 1] = felledLog;
        Array.Sort(nextLogs, static (a, b) => a.StableId.CompareTo(b.StableId));
        cell.FallenLogs = nextLogs;

        if (cell.Sticks is not null && cell.Sticks.Length < MaxSticksPerCell)
        {
            EcoStick[] slashBuf = new EcoStick[4];
            int slashCount = 0;
            AppendImpactSlashSticks(
                t.StableId, in felledLog, stamp.WorldTime.ToWorldDays().FloorToLong(), cell.SoilSaturationFrac,
                slashBuf, ref slashCount, slashBuf.Length);
            int addCount = Math.Min(slashCount, MaxSticksPerCell - cell.Sticks.Length);
            if (addCount > 0)
            {
                Meter cellMinX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX);
                Meter cellMinZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ);
                Meter cellMaxX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubX);
                Meter cellMaxZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubZ);
                EcoStick[] nextSticks = new EcoStick[cell.Sticks.Length + addCount];
                Array.Copy(cell.Sticks, nextSticks, cell.Sticks.Length);
                for (int k = 0; k < addCount; k++)
                    nextSticks[cell.Sticks.Length + k] = ClampStickToCell(slashBuf[k], cellMinX, cellMinZ, cellMaxX, cellMaxZ);
                Array.Sort(nextSticks, static (a, b) => a.StableId.CompareTo(b.StableId));
                cell.Sticks = nextSticks;
            }
        }

        cell.CellFeatureRevision++;
        RecomputeAggregates(cell);
        return true;
    }

    /// <summary>Player picks up a fallen stick by <see cref="EcoStick.StableId"/>, removing it and bumping <see cref="EcohydrologySubCellState.CellFeatureRevision"/>.</summary>
    public static bool ApplyPlayerStickPickup(EcohydrologySubCellState cell, PlayerStickPickupStamp stamp)
    {
        if (cell.Sticks is null)
            throw new InvalidOperationException("Cannot pick up stick from a compacted cell; materialize first.");

        EcoStick[] sticks = cell.Sticks;
        int idx = -1;
        for (int i = 0; i < sticks.Length; i++)
        {
            if (sticks[i].StableId == stamp.StickStableId)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return false;

        EcoStick[] nextSticks = sticks.Length == 1 ? Array.Empty<EcoStick>() : new EcoStick[sticks.Length - 1];
        if (idx > 0) Array.Copy(sticks, 0, nextSticks, 0, idx);
        if (idx < sticks.Length - 1) Array.Copy(sticks, idx + 1, nextSticks, idx, sticks.Length - idx - 1);
        cell.Sticks = nextSticks;
        cell.CellFeatureRevision++;
        return true;
    }

    /// <summary>Restores a cell cleanly to its immutable <see cref="EcoSpinupBaseline"/> at <c>t_water_year_start</c>.</summary>
    public static void RestoreToBaseline(EcohydrologySubCellState cell)
    {
        EcoSpinupBaseline b = cell.Baseline ?? throw new InvalidOperationException("EcoSpinupBaseline missing.");
        cell.MarkMaterialized(
            (EcoTree[])b.Trees.Clone(),
            (EcoShrubPatch[])b.Shrubs.Clone(),
            (EcoFallenLog[])b.FallenLogs.Clone(),
            (EcoStump[])b.Stumps.Clone(),
            b,
            (EcoStick[])b.Sticks.Clone());
        cell.GrassLiveBiomass = b.GrassLiveBiomass;
        cell.GrassCuredBiomass = b.GrassCuredBiomass;
        cell.GrassCuringFrac = b.GrassCuringFrac;
        cell.CanopyLiquidWaterMeters = Meter.Zero;
        cell.CanopySnowSweMeters = Meter.Zero;
        cell.GroundSweMeters = Meter.Zero;
        cell.RegolithDepthMeters = b.RegolithDepthMeters;
        cell.SubsurfaceWaterMeters = b.RegolithDepthMeters * (EcohydrologySubCellState.ThetaE * b.InitialSoilSaturationFrac);
        cell.CoreSiteCondition = b.CoreSiteCondition;
        cell.GrowingDegreeDays = DegreeDaysC.Zero;
        cell.ChillDays = DegreeDaysC.Zero;
        cell.DaysSinceRain = WorldSeconds.Zero;
        cell.LastUpdatedWorldTime = b.WaterYearStartWorldTime;
        cell.CellFeatureRevision = 1;
        cell.LastGaCoeffRevision = -1;
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
            cell.GuildPhenology[g] = (sp.IsEvergreen && sp.WinterBranchRatio >= Fraction.One)
                ? Fraction.One
                : Fraction.Of(0.25);
            cell.GuildDroughtStress[g] = Fraction.Zero;
        }
        RecomputeAggregates(cell);
    }

    /// <summary>
    /// Restores <paramref name="cell"/> to its <see cref="EcoSpinupBaseline"/> at <paramref name="waterYearStart"/>
    /// and replays daily steps forward to <paramref name="targetWorldTime"/>, applying all persisted
    /// <see cref="PlayerFellingStamp"/> and <see cref="PlayerStickPickupStamp"/> events with
    /// <c>WorldTime &lt;= targetWorldTime</c> on their canonical day.
    /// </summary>
    public static EcoWaterEnergyAudit ReplayToWorldTime(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        in EcoSiteCondition site,
        WorldTimeSeconds waterYearStart,
        WorldTimeSeconds targetWorldTime,
        IReadOnlyList<PlayerFellingStamp> fellingStamps,
        bool drySummerSpell = false,
        bool groundwaterBuffered = false,
        EcoMetTickSampler? metSampler = null,
        IReadOnlyList<PlayerStickPickupStamp>? stickPickupStamps = null,
        IReadOnlyList<EcoLightningStrikeStamp>? lightningStrikeStamps = null,
        Func<Meter, Meter, Fraction>? local2mSoilSaturationProvider = null,
        Func<Meter, Meter, Meter, bool>? stemPlacementFilter = null)
    {
        if (targetWorldTime < waterYearStart)
            throw new ArgumentOutOfRangeException(nameof(targetWorldTime), "target world time cannot precede water-year start.");

        EcoMetTickSampler sampler = metSampler ?? EcoClimatePhysics.SampleDeterministicTick;
        IReadOnlyList<PlayerStickPickupStamp> stickStamps = stickPickupStamps ?? Array.Empty<PlayerStickPickupStamp>();
        IReadOnlyList<EcoLightningStrikeStamp> lightningStamps = lightningStrikeStamps ?? Array.Empty<EcoLightningStrikeStamp>();

        RestoreToBaseline(cell);
        EcoWaterEnergyAudit audit = default;
        audit.InitialStorageMeters = cell.TotalWaterStorageMeters;

        WorldSeconds totalSpan = targetWorldTime - waterYearStart;
        int wholeDays = (totalSpan / SecondsPerDay).FloorToInt();

        List<EcoLightningStrikeStamp>? replayDayStrikes = null;
        for (int day = 0; day < wholeDays; day++)
        {
            WorldTimeSeconds dayStart = waterYearStart + SecondsPerDay * Fraction.Of(day);
            WorldTimeSeconds dayEnd = dayStart + SecondsPerDay;

            for (int f = 0; f < fellingStamps.Count; f++)
            {
                PlayerFellingStamp st = fellingStamps[f];
                if (st.WorldTime >= dayStart && st.WorldTime < dayEnd && st.WorldTime <= targetWorldTime)
                    ApplyPlayerFelling(cell, st);
            }
            for (int f = 0; f < stickStamps.Count; f++)
            {
                PlayerStickPickupStamp st = stickStamps[f];
                if (st.WorldTime >= dayStart && st.WorldTime < dayEnd && st.WorldTime <= targetWorldTime)
                    ApplyPlayerStickPickup(cell, st);
            }
            for (int f = 0; f < lightningStamps.Count; f++)
            {
                EcoLightningStrikeStamp st = lightningStamps[f];
                if (st.WorldTime >= dayStart && st.WorldTime < dayEnd && st.WorldTime <= targetWorldTime)
                {
                    if (cell.AppliedLightningStrikeHashes is null || !cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash))
                        ApplyLightningStrikeToCell(cell, worldSeed, st.WorldTime, st.StrikeHash, in site, st.PeakCurrentKiloAmps);
                }
            }

            EcoMetTick met = SampleCanonicalDailyMet(sampler, worldSeed, dayStart, in site, drySummerSpell);
            long dayIdx = dayStart.ToWorldDays().FloorToLong();

            // Apply the unified canonical day strike schedule BEFORE StepFastHydrology + StepDailySlowEcology so
            // live daytime lightning + midnight hydrology/ecology matches fast-forward catch-up bit-identically
            // (AppliedLightningStrikeHashes deduplicates any strike already applied from stamps).
            if (cell.Trees is not null && cell.Trees.Length > 0)
            {
                replayDayStrikes ??= new List<EcoLightningStrikeStamp>(4);
                replayDayStrikes.Clear();
                if (EvaluateDeterministicCellDayStrikes(worldSeed, cell.SubX, cell.SubZ, dayIdx, in site, in met, replayDayStrikes) > 0)
                {
                    for (int s = 0; s < replayDayStrikes.Count; s++)
                    {
                        EcoLightningStrikeStamp st = replayDayStrikes[s];
                        if (cell.AppliedLightningStrikeHashes is not null && cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash))
                            continue;
                        ApplyLightningStrikeToCell(cell, worldSeed, st.WorldTime, st.StrikeHash, in site, st.PeakCurrentKiloAmps);
                    }
                }
            }

            StepFastHydrology(cell, in site, in met, ref audit, groundwaterBuffered);
            // Multi-day replay must step against the cell's own day-by-day StepFastHydrology snowmelt/rainfall
            // soil saturation rather than overriding every historical day with a single frozen 2 m snapshot.
            _ = local2mSoilSaturationProvider;
            StepDailySlowEcology(cell, worldSeed, dayIdx, in site, in met, ref audit,
                skipDailyLightningRoll: false,
                local2mSoilSaturationProvider: null,
                stemPlacementFilter: stemPlacementFilter);
            cell.LastUpdatedWorldTime = dayEnd;
        }

        // Apply any sub-day remainder or exact midnight-boundary stamps at targetWorldTime
        WorldTimeSeconds afterWholeDays = waterYearStart + SecondsPerDay * Fraction.Of(wholeDays);
        if (targetWorldTime > afterWholeDays)
        {
            WorldSeconds remDt = targetWorldTime - afterWholeDays;
            for (int f = 0; f < fellingStamps.Count; f++)
            {
                PlayerFellingStamp st = fellingStamps[f];
                if (st.WorldTime >= afterWholeDays && st.WorldTime <= targetWorldTime)
                    ApplyPlayerFelling(cell, st);
            }
            for (int f = 0; f < stickStamps.Count; f++)
            {
                PlayerStickPickupStamp st = stickStamps[f];
                if (st.WorldTime >= afterWholeDays && st.WorldTime <= targetWorldTime)
                    ApplyPlayerStickPickup(cell, st);
            }
            WorldTimeSeconds partialDayEnd = afterWholeDays + SecondsPerDay;
            for (int f = 0; f < lightningStamps.Count; f++)
            {
                EcoLightningStrikeStamp st = lightningStamps[f];
                if (st.WorldTime >= afterWholeDays && st.WorldTime < partialDayEnd)
                {
                    if (st.WorldTime <= targetWorldTime
                        && (cell.AppliedLightningStrikeHashes is null || !cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash)))
                    {
                        ApplyLightningStrikeToCell(cell, worldSeed, st.WorldTime, st.StrikeHash, in site, st.PeakCurrentKiloAmps);
                    }
                }
            }

            if (cell.Trees is not null && cell.Trees.Length > 0)
            {
                long partialDayIdx = afterWholeDays.ToWorldDays().FloorToLong();
                EcoMetTick partialDayMet = SampleCanonicalDailyMet(sampler, worldSeed, afterWholeDays, in site, drySummerSpell);
                replayDayStrikes ??= new List<EcoLightningStrikeStamp>(4);
                replayDayStrikes.Clear();
                if (EvaluateDeterministicCellDayStrikes(worldSeed, cell.SubX, cell.SubZ, partialDayIdx, in site, in partialDayMet, replayDayStrikes) > 0)
                {
                    for (int s = 0; s < replayDayStrikes.Count; s++)
                    {
                        EcoLightningStrikeStamp st = replayDayStrikes[s];
                        if (st.WorldTime <= targetWorldTime
                            && (cell.AppliedLightningStrikeHashes is null || !cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash)))
                        {
                            ApplyLightningStrikeToCell(cell, worldSeed, st.WorldTime, st.StrikeHash, in site, st.PeakCurrentKiloAmps);
                        }
                    }
                }
            }

            EcoMetTick remMet = sampler(worldSeed, afterWholeDays, remDt, in site, drySummerSpell);
            StepFastHydrology(cell, in site, in remMet, ref audit, groundwaterBuffered);
            cell.LastUpdatedWorldTime = targetWorldTime;
        }
        else
        {
            for (int f = 0; f < fellingStamps.Count; f++)
            {
                PlayerFellingStamp st = fellingStamps[f];
                if (st.WorldTime == targetWorldTime)
                    ApplyPlayerFelling(cell, st);
            }
            for (int f = 0; f < stickStamps.Count; f++)
            {
                PlayerStickPickupStamp st = stickStamps[f];
                if (st.WorldTime == targetWorldTime)
                    ApplyPlayerStickPickup(cell, st);
            }
            for (int f = 0; f < lightningStamps.Count; f++)
            {
                EcoLightningStrikeStamp st = lightningStamps[f];
                if (st.WorldTime == targetWorldTime
                    && (cell.AppliedLightningStrikeHashes is null || !cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash)))
                {
                    ApplyLightningStrikeToCell(cell, worldSeed, st.WorldTime, st.StrikeHash, in site, st.PeakCurrentKiloAmps);
                }
            }
        }

        audit.FinalStorageMeters = cell.TotalWaterStorageMeters;
        return audit;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static EcoStick ClampStickToCell(EcoStick stick, Meter minX, Meter minZ, Meter maxX, Meter maxZ)
    {
        Meter eps = Meter.Create(0.05);
        stick.XMeters = stick.XMeters.LimitTo(minX + eps, maxX - eps);
        stick.ZMeters = stick.ZMeters.LimitTo(minZ + eps, maxZ - eps);
        return stick;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction ComputeGaCoeff(Meter hCanopyMeters)
    {
        Meter d = hCanopyMeters * Fraction.Of(0.67);
        Meter z0m = hCanopyMeters * Fraction.Of(0.123);
        Meter z0v = z0m * Fraction.Of(0.1);
        Meter zr = hCanopyMeters + Meter.Create(2.0);
        Fraction lnM = Fraction.Max(Fraction.Of(1.2), (zr - d) / z0m).Log();
        Fraction lnV = Fraction.Max(Fraction.Of(1.2), (zr - d) / z0v).Log();
        return (KappaVonKarman * KappaVonKarman) / (lnM * lnV);
    }
}
