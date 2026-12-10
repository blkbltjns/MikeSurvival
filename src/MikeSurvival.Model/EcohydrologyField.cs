using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>
/// Precomputed per-tick synoptic thermodynamics shared across all 256 sub-cells of a 1,024 m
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
/// Tier-1 64 m Unified Cell ecohydrology field and two-way hydrology coupling engine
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
    private static readonly Meter TranspSnowThresholdMeters = Meter.Create(0.05);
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
    private static readonly BiomassKgPerM2 TinyBiomass = BiomassKgPerM2.KgPerM2(1e-6);

    private readonly ulong _worldSeed;
    private readonly Func<Meter, Meter, EcoSiteCondition> _siteSampler;
    private readonly Func<Meter, Meter, Meter, bool>? _stemPlacementFilter;
    private WorldTimeSeconds _waterYearStartWorldTime;
    private readonly int _spinupSteps;
    private EcoMetTickSampler _metSampler;
    private readonly ConcurrentDictionary<(int SubX, int SubZ), EcohydrologySubCellState> _cells = new();
    private readonly Dictionary<(int SubX, int SubZ), List<PlayerFellingStamp>> _fellingStamps = new();
    private readonly object _stampsLock = new();
    private readonly ThreadLocal<EcoSpinupWorkspace> _threadWorkspace = new(() => new EcoSpinupWorkspace());
    private readonly ThreadLocal<List<(int SubX, int SubZ)>> _batchSortScratch = new(() => new List<(int SubX, int SubZ)>(256));
    private int _globalCellFeatureRevision;

    public ulong WorldSeed => _worldSeed;
    public WorldTimeSeconds WaterYearStartWorldTime => _waterYearStartWorldTime;
    public int GlobalCellFeatureRevision => Volatile.Read(ref _globalCellFeatureRevision);

    public EcohydrologyField(
        ulong worldSeed,
        Func<Meter, Meter, EcoSiteCondition> siteSampler,
        WorldTimeSeconds? waterYearStartWorldTime = null,
        int spinupSteps = EcohydrologySpinupEngine.DefaultSpinupSteps,
        EcoMetTickSampler? metSampler = null,
        Func<Meter, Meter, Meter, bool>? stemPlacementFilter = null)
    {
        _worldSeed = worldSeed;
        _siteSampler = siteSampler ?? throw new ArgumentNullException(nameof(siteSampler));
        _stemPlacementFilter = stemPlacementFilter;
        _waterYearStartWorldTime = waterYearStartWorldTime ?? EcohydrologySpinupEngine.DefaultWaterYearStartWorldTime;
        _spinupSteps = spinupSteps > 0
            ? spinupSteps
            : throw new ArgumentOutOfRangeException(nameof(spinupSteps), "spin-up steps must be positive.");
        _metSampler = metSampler ?? EcoClimatePhysics.SampleDeterministicTick;
    }

    public bool HasCell(int subX, int subZ) => _cells.ContainsKey((subX, subZ));

    public bool TryGetCell(int subX, int subZ, out EcohydrologySubCellState? cell)
        => _cells.TryGetValue((subX, subZ), out cell);

    /// <summary>Aligns water-year anchor and meteorological sampler with an attached <see cref="RockiesWeatherModel"/>.</summary>
    public void ReanchorWeather(WorldTimeSeconds waterYearStartWorldTime, EcoMetTickSampler? metSampler = null)
    {
        _waterYearStartWorldTime = waterYearStartWorldTime;
        if (metSampler is not null)
            _metSampler = metSampler;
    }

    /// <summary>
    /// Creates an <see cref="EcoMetTickSampler"/> adapter backed by <see cref="RockiesWeatherModel.SampleAt(Meter, Meter, Meter, WorldTimeSeconds)"/>
    /// at the specified world coordinates (Phase-D weather coupling).
    /// </summary>
    public static EcoMetTickSampler CreateRockiesWeatherSampler(
        RockiesWeatherModel weatherModel,
        Meter xMeters,
        Meter zMeters)
    {
        if (weatherModel is null) throw new ArgumentNullException(nameof(weatherModel));
        Fraction diurnalMinDrop = Fraction.Of(4.0);
        return (ulong _, WorldTimeSeconds worldTime, WorldSeconds dt, in EcoSiteCondition site, bool _) =>
        {
            long dayIdx = worldTime.ToWorldDays().FloorToLong();
            int doy = (int)(((120L + dayIdx) % 365L + 365L) % 365L) + 1;
            RockiesWeatherSample sample = weatherModel.SampleAt(xMeters, zMeters, site.ElevationMeters, worldTime);
            return EcoMetTick.FromWeatherSample(
                in sample,
                dayOfYear: doy,
                dailyMinTempC: sample.AirTempC - diurnalMinDrop,
                elevationAslMeters: site.ElevationMeters,
                durationSeconds: dt);
        };
    }

    /// <summary>Gets an existing Tier-1 64 m cell or runs deterministic 300 yr spin-up lazily (thread-safe).</summary>
    public EcohydrologySubCellState GetOrSpinUpCell(int subX, int subZ)
    {
        return _cells.GetOrAdd((subX, subZ), key =>
        {
            EcohydrologySubCellState spun = EcohydrologySpinupEngine.SpinUpCell(
                _worldSeed, key.SubX, key.SubZ, _siteSampler, _threadWorkspace.Value, _spinupSteps, _waterYearStartWorldTime);
            ApplyStemPlacementFilter(spun);
            return spun;
        });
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
            _worldSeed, subX, subZ, _siteSampler, _threadWorkspace.Value, _spinupSteps, wyStart);
        ApplyStemPlacementFilter(rebuilt);

        if (targetTime > wyStart)
        {
            EcoSiteCondition coreSite = rebuilt.CoreSiteCondition;
            PlayerFellingStamp[] stamps = GetFellingStampsForCell(subX, subZ);
            ReplayToWorldTime(
                rebuilt, _worldSeed, in coreSite, wyStart, targetTime,
                stamps, drySummerSpell, groundwaterBuffered, activeSampler);
        }

        _cells[(subX, subZ)] = rebuilt;
        return rebuilt;
    }

    /// <summary>
    /// Returns the clean read-only cell feature and ecohydrology coupling view for
    /// <c>WatershedHydrologyHistory</c>, <c>DynamicWaterField</c>, <c>MicroShelterField</c>, and <c>TerrainStreamer3D</c>.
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
    /// Returns the compacted/live canopy summary for an already-instantiated 64 m cell without
    /// spinning up or re-materializing distant cells (O(1), zero allocations).
    /// </summary>
    public bool TryGetCellSummary(int subX, int subZ, out EcoCompactedCellSummary summary)
    {
        if (!_cells.TryGetValue((subX, subZ), out EcohydrologySubCellState? cell))
        {
            summary = default;
            return false;
        }
        lock (cell)
        {
            summary = cell.CompactedSummary ?? cell.ToCompactedSummary();
            return true;
        }
    }

    /// <summary>
    /// Adapter matching <see cref="SubCellVegetationCouplingProvider"/> so <see cref="WatershedHydrologyHistory"/>
    /// reads live LAI, transmittance, wind attenuation, canopy conductance, and <see cref="EcohydrologySubCellState.DaysSinceRain"/>
    /// without double-interception or split-brain soil water (Phase-D coupling seam).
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
    /// Builds a <see cref="SubCellVegetationCoupling"/> snapshot from a single Tier-1 64 m ecohydrology cell
    /// so <see cref="WatershedHydrologyHistory"/> remains the sole soil-water/SWE authority in Phase D.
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
            Fraction phen = g == (int)PlantGuild.MeadowGrass
                ? Fraction.One
                : (sp.IsEvergreen ? Fraction.One : cell.GuildPhenology[g].Limit01());
            canopyCond = canopyCond + sp.GsMaxMps * (laiAct.Index() * fTheta * phen);
        }

        // Hedstrom-Pomeroy fresh snow factor at typical Rockies rho_new = 85 kg/m^3 -> 0.27 + 46/85 = 0.8112
        Fraction refSnowRhoFactor = Fraction.Of(0.8112);
        return new SubCellVegetationCoupling(
            overstoryLai: overstoryLai,
            understoryLai: understoryLai,
            activeTranspirationLai: activeLai,
            overstoryCoverFrac: (Fraction.One - cell.WoodyTransmittance).Limit01(),
            canopyInterceptionFrac: (Fraction.One - cell.CanopyTransmittance).Limit01(),
            canopyTransmittance: cell.WoodyTransmittance,
            groundWindMultiplier: cell.SubCanopyWindAttenFrac,
            bareGroundFrac: cell.CanopyTransmittance,
            rainInterceptionCapacityMeters: RainCapPerLaiMeters * cell.TotalLiveLai.Index(),
            snowInterceptionCapacityMeters: cell.SnowCapBaseImaxMeters * refSnowRhoFactor,
            canopyConductanceMps: canopyCond,
            daysSinceRain: cell.DaysSinceRain / SecondsPerDay);
    }

    /// <summary>
    /// Synchronizes external authoritative soil saturation, ground SWE, and dry-crust duration from
    /// <see cref="WatershedHydrologyHistory"/> into <paramref name="cell"/> prior to running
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

    /// <summary>
    /// Restores a single materialized cell back to its immutable baseline when the coupled
    /// <see cref="WatershedHydrologyHistory"/> executes a backward calendar jump.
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
    /// Advances slow ecology (phenology, grass curing, stump decay, weekly cohort growth, gap
    /// recruitment, and persisted player felling stamps) at a canonical midnight tick using the
    /// authoritative soil saturation, ground SWE, and dry-crust duration from
    /// <see cref="WatershedHydrologyHistory"/> — zero double-ET and zero split-brain soil moisture.
    /// </summary>
    public void SyncMidnightFromWatershed(
        int subX,
        int subZ,
        WorldTimeSeconds midnightWorldTime,
        Fraction soilSaturationFrac,
        Meter groundSweMeters,
        WorldSeconds daysSinceRain,
        in WatershedWeatherForcing forcing,
        int dayOfYear)
    {
        if (!_cells.TryGetValue((subX, subZ), out EcohydrologySubCellState? cell))
            return;

        PlayerFellingStamp[] stamps = GetFellingStampsForCell(subX, subZ);
        bool revChanged = false;
        lock (cell)
        {
            if (cell.IsCompacted)
                return;

            SyncExternalHydrology(cell, soilSaturationFrac, groundSweMeters, daysSinceRain);

            WorldTimeSeconds dayStart = midnightWorldTime - SecondsPerDay;
            int prevRev = cell.CellFeatureRevision;
            for (int f = 0; f < stamps.Length; f++)
            {
                PlayerFellingStamp st = stamps[f];
                if (st.WorldTime >= dayStart && st.WorldTime <= midnightWorldTime)
                    ApplyPlayerFelling(cell, st);
            }

            EcoSiteCondition site = cell.CoreSiteCondition;
            PressureKpa es = EcoClimatePhysics.SatVaporPressure(forcing.AirTempC);
            PressureKpa vpd = es * (Fraction.One - forcing.RelativeHumidityFrac.Limit01());
            PressureKpa pressure = EcoClimatePhysics.BarometricPressure(site.ElevationMeters);
            Meter rainM = forcing.RainRateMps * SecondsPerDay;
            Meter snowM = forcing.SnowSweRateMps * SecondsPerDay;
            var dailyMet = new EcoMetTick(
                dayOfYear: dayOfYear,
                airTempC: forcing.AirTempC,
                dailyMinTempC: forcing.AirTempC - Fraction.Of(4.0),
                solarOpenWPerM2: forcing.SolarIrradianceWPerM2,
                relativeHumidityFrac: forcing.RelativeHumidityFrac,
                vpdKpa: vpd,
                barometricPressureKpa: pressure,
                openWindSpeedMps: forcing.WindSpeedMps,
                rainDepthMeters: rainM,
                snowSweDepthMeters: snowM,
                durationSeconds: SecondsPerDay);

            EcoWaterEnergyAudit audit = default;
            long dayIdx = dayStart.ToWorldDays().FloorToLong();
            StepDailySlowEcology(cell, _worldSeed, dayIdx, in site, in dailyMet, ref audit);
            cell.LastUpdatedWorldTime = midnightWorldTime;
            revChanged = cell.CellFeatureRevision != prevRev;
        }

        if (revChanged)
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
                    grassCuringFrac: b.GrassCuringFrac);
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
        return ReplayToWorldTime(
            cell, _worldSeed, in site, _waterYearStartWorldTime, targetWorldTime,
            stamps, drySummerSpell, groundwaterBuffered, sampler);
    }

    /// <summary>
    /// Advances a batch of Tier-1 64 m sub-cells in lockstep across one canonical tick in strict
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
                StepDailySlowEcology(cell, _worldSeed, dayIdx, in site, in frame.Met, ref audit);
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
                : (sp.IsEvergreen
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
                    Fraction phen = g == (int)PlantGuild.MeadowGrass
                        ? Fraction.One
                        : (sp.IsEvergreen ? Fraction.One : cell.GuildPhenology[g].Limit01());

                    ConductanceMps gc = sp.GsMaxMps * (cell.GuildLaiActive[g].Index() * fI * frame.Fvpd[g] * fT * fTheta * phen);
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
            if (cell.GroundSweMeters < SnowCoverThresholdMeters && rNetSoil > IrradianceWPerM2.Zero)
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
        ref EcoWaterEnergyAudit audit)
    {
        int doy = dailyMet.DayOfYear;

        // 1. Reset thermal accumulators on Jan 1 (DOY 1) and Oct 1 (DOY 274)
        if (doy == 1)
            cell.GrowingDegreeDays = DegreeDaysC.Zero;
        if (doy == 274)
            cell.ChillDays = DegreeDaysC.Zero;

        if (cell.GroundSweMeters < SnowCoverThresholdMeters && dailyMet.AirTempC > FiveC)
            cell.GrowingDegreeDays = cell.GrowingDegreeDays + DegreeDaysC.FromDailyExcess(dailyMet.AirTempC, FiveC, Fraction.One);
        if (dailyMet.AirTempC < FiveC)
            cell.ChillDays = cell.ChillDays + DegreeDaysC.FromDailyExcess(FiveC, dailyMet.AirTempC, Fraction.One);

        // Deciduous phenology (QuakingAspen, RiparianShrub)
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            if (EcoGuildCatalog.Specs[g].IsEvergreen || g == (int)PlantGuild.MeadowGrass)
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
        Fraction fGrassT = EcoGuildCatalog.BetaThermal(in grassSpec, dailyMet.AirTempC);
        Fraction fGrassTheta = EcoGuildCatalog.FeddesMoisture(in grassSpec, sSat, cell.RegolithDepthMeters, cell.WaterTableDepthMeters);
        Fraction grassDrought = (Fraction.One - fGrassTheta).Limit01();

        if (cell.GroundSweMeters < SnowCoverThresholdMeters && cell.GrowingDegreeDays >= DegreeDaysC.DegreeDays(15.0) && doy < 275)
        {
            if (cell.GrassLiveBiomass < SpringGrassSeedBiomass && fGrassT > Fraction.Of(0.15) && fGrassTheta > Fraction.Of(0.15))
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
            ? Fraction.Of(0.004) + Fraction.Of(0.022) * (sSat / Fraction.Of(0.65)).Limit01()
            : Fraction.Of(0.0015);
        cell.GrassCuredBiomass = cell.GrassCuredBiomass * (Fraction.One - litterDecay);
        BiomassKgPerM2 totalGrass = cell.GrassLiveBiomass + cell.GrassCuredBiomass;
        cell.GrassCuringFrac = totalGrass > TinyBiomass
            ? (cell.GrassCuredBiomass / totalGrass).Limit01()
            : Fraction.Zero;

        // 3. Stump root decay (4-yr exponential) & weekly cohort DBH growth
        Fraction dtYr = Fraction.One / Fraction.Of(365.0);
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
                stumps[i].RootDecayByte = (byte)Math.Clamp(rdInt, 0, 255);
            }
        }

        EcoTree[]? trees = cell.Trees;
        if (trees is not null && dailyMet.AirTempC > FourC && cell.GroundSweMeters < SnowCoverThresholdMeters
            && (((dayIdx % 7L) + 7L) % 7L == 0L))
        {
            WorldYears stepYr = WorldYears.Years(Fraction.Of(7.0) / Fraction.Of(365.0));
            Fraction woodyTauGrow = Fraction.Max(Fraction.Of(0.35), cell.WoodyTransmittance);
            Meter zWt = cell.WaterTableDepthMeters;
            Span<Fraction> fSiteGuild = stackalloc Fraction[3];
            for (int g = 0; g < 3; g++)
            {
                ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                fSiteGuild[g] = EcoGuildCatalog.BetaThermal(in sp, dailyMet.AirTempC)
                    * EcoGuildCatalog.FeddesMoisture(in sp, sSat, cell.RegolithDepthMeters, zWt)
                    * woodyTauGrow * (stepYr.Years() * Fraction.Of(2.5));
            }

            Span<Fraction> deltaLeafAreaM2 = stackalloc Fraction[3];
            Meter breastH = Meter.Create(1.37);
            for (int i = 0; i < trees.Length; i++)
            {
                ref EcoTree t = ref trees[i];
                if (t.IsDead) continue;
                int g = (int)t.Guild;
                Fraction fSite = fSiteGuild[g];
                if (fSite > Fraction.Zero)
                {
                    ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[g];
                    Fraction b2 = sp.B2;
                    Fraction b3 = sp.B3;
                    Fraction dOld = t.DbhMeters.Meters();
                    Fraction sizeRatio = ((dOld * t.HeightMeters.Meters()) / (sp.DMaxMeters.Meters() * sp.HMaxMeters.Meters()))
                        .LimitTo(Fraction.Zero, Fraction.Of(0.995));
                    Fraction denom = Fraction.Max(
                        Fraction.One,
                        Fraction.Of(2.74) + Fraction.Of(3.0) * b2 * dOld - Fraction.Of(4.0) * b3 * dOld * dOld);
                    Fraction dD = (sp.GrowthGMetersPerYear * dOld * (Fraction.One - sizeRatio) / denom) * fSite;
                    if (dD > Fraction.Zero)
                    {
                        Meter dNewM = Meter.Min(sp.DMaxMeters, Meter.Meters(dOld + dD));
                        Fraction dNew = dNewM.Meters();
                        Fraction rel = dNew / Fraction.Max(Fraction.Of(0.005), dOld);
                        AreaM2 oldLa = t.LeafAreaM2;
                        t.DbhMeters = dNewM;
                        t.HeightMeters = breastH + Meter.Meters(b2 * dNew - b3 * dNew * dNew);
                        Fraction sqrtD = dNew.Sqrt();
                        t.CrownRadiusMeters = Meter.Meters(sp.CrownC * sqrtD);
                        AreaM2 newLa = AreaM2.SquareMeters(sp.LeafAlpha * dNew * (dNew * sqrtD).Sqrt());
                        t.LeafAreaM2 = newLa;
                        deltaLeafAreaM2[g] = deltaLeafAreaM2[g] + (newLa.SquareMeters() - oldLa.SquareMeters());
                        t.WoodyBiomassKg = t.WoodyBiomassKg * (Fraction.One + sp.JenkinsB1 * (rel - Fraction.One));
                    }
                }
                t.AgeYears = t.AgeYears + stepYr;
            }
            for (int g = 0; g < 3; g++)
            {
                if (deltaLeafAreaM2[g] > Fraction.Zero)
                {
                    LeafAreaIndex deltaLai = LeafAreaIndex.FromCanopyArea(
                        AreaM2.SquareMeters(deltaLeafAreaM2[g]), EcohydrologySubCellState.CellAreaM2);
                    cell.GuildPeakLai[g] = LeafAreaIndex.Min(EcoGuildCatalog.Specs[g].MaxLaiCap, cell.GuildPeakLai[g] + deltaLai);
                }
            }
        }

        // 4. Growing-season sunlit gap recruitment gated strictly by WoodyTransmittance >= 0.35
        if (trees is not null
            && doy >= 155 && doy <= 220
            && cell.GroundSweMeters < SnowCoverThresholdMeters
            && cell.WoodyTransmittance >= Fraction.Of(0.35)
            && site.RegolithDepthMeters >= Meter.Create(0.25))
        {
            ulong hRec = EcoDeterministicHash.Hash5(worldSeed ^ 0x5EED0001UL, cell.SubX, cell.SubZ, dayIdx, 1);
            Fraction uRec = EcoDeterministicHash.ToUnitFraction(hRec);
            Fraction gapLight = cell.WoodyTransmittance;
            Fraction pDayRecruit = Fraction.Of(0.14)
                * ((gapLight - Fraction.Of(0.35)) / Fraction.Of(0.65)).Limit01()
                * (sSat / Fraction.Of(0.45)).Limit01();
            if (uRec < pDayRecruit)
            {
                Meter x = EcohydrologySubCellState.CellSizeMeters * (Fraction.Of(cell.SubX) + EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x11UL)));
                Meter z = EcohydrologySubCellState.CellSizeMeters * (Fraction.Of(cell.SubZ) + EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x22UL)));

                // Enforce minimum 0.90 m Euclidean trunk separation against existing cell stems
                Fraction minSepSq = EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters()
                    * EcohydrologySpinupEngine.MinTreeSpacingMeters.Meters();
                bool trunkClear = true;
                for (int i = 0; i < trees.Length; i++)
                {
                    Fraction dx = (x - trees[i].XMeters).Meters();
                    Fraction dz = (z - trees[i].ZMeters).Meters();
                    if (dx * dx + dz * dz < minSepSq)
                    {
                        trunkClear = false;
                        break;
                    }
                }

                if (trunkClear)
                {
                    PlantGuild g = (sSat >= Fraction.Of(0.48)
                        && site.SlopeFrac < Fraction.Of(0.35)
                        && EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.Mix64(hRec ^ 0x33UL)) < Fraction.Of(0.55))
                        ? PlantGuild.QuakingAspen
                        : PlantGuild.MontanePine;

                    ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)g];
                    Meter dbh = Meter.Create(0.018);
                    Fraction dVal = dbh.Meters();
                    Fraction sqrtD = dVal.Sqrt();
                    var sapling = new EcoTree
                    {
                        StableId = EcoDeterministicHash.Mix64(hRec ^ 0x9999UL),
                        XMeters = x,
                        ZMeters = z,
                        DbhMeters = dbh,
                        HeightMeters = Meter.Create(1.37) + Meter.Meters(sp.B2 * dVal - sp.B3 * dVal * dVal),
                        CrownRadiusMeters = Meter.Meters(sp.CrownC * sqrtD),
                        LeafAreaM2 = AreaM2.SquareMeters(sp.LeafAlpha * dVal * (dVal * sqrtD).Sqrt()),
                        WoodyBiomassKg = EcoGuildCatalog.ComputeJenkinsMassKg(in sp, dbh),
                        AgeYears = WorldYears.Years(1.0),
                        YearsSinceDeath = WorldYears.Zero,
                        Guild = g,
                        DeadnessByte = 0,
                        LeanByte = 0,
                        YawByte = (byte)(hRec & 0xFFUL),
                    };

                    EcoTree[] grown = new EcoTree[trees.Length + 1];
                    Array.Copy(trees, grown, trees.Length);
                    grown[grown.Length - 1] = sapling;
                    Array.Sort(grown, static (a, b) => a.StableId.CompareTo(b.StableId));
                    cell.Trees = grown;
                    cell.CellFeatureRevision++;
                    audit.SaplingsRecruited++;
                    RecomputeAggregates(cell);
                    return;
                }
            }
        }

        RefreshScalarsFromPeaks(cell);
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
                : (sp.IsEvergreen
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
        nextLogs[nextLogs.Length - 1] = new EcoFallenLog
        {
            StableId = EcoDeterministicHash.Mix64(t.StableId ^ 0x57000002UL),
            XMeters = t.XMeters,
            ZMeters = t.ZMeters,
            LengthMeters = t.HeightMeters * Fraction.Of(0.85),
            RadiusMeters = t.DbhMeters * Fraction.Of(0.5),
            FallYawRad = stamp.FallYawRad,
            DryFuelKg = t.WoodyBiomassKg * Fraction.Of(0.55),
            DampFuelKg = t.WoodyBiomassKg * Fraction.Of(0.35),
            Guild = t.Guild,
            DecayByte = 0,
            DampFracByte = 150,
            Source = EcoFallenLogSource.PlayerFelled,
        };
        Array.Sort(nextLogs, static (a, b) => a.StableId.CompareTo(b.StableId));
        cell.FallenLogs = nextLogs;

        cell.CellFeatureRevision++;
        RecomputeAggregates(cell);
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
            Array.Empty<EcoStump>(),
            b);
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
            cell.GuildPhenology[g] = EcoGuildCatalog.Specs[g].IsEvergreen ? Fraction.One : Fraction.Of(0.25);
            cell.GuildDroughtStress[g] = Fraction.Zero;
        }
        RecomputeAggregates(cell);
    }

    /// <summary>
    /// Restores <paramref name="cell"/> to its <see cref="EcoSpinupBaseline"/> at <paramref name="waterYearStart"/>
    /// and replays daily steps forward to <paramref name="targetWorldTime"/>, applying all persisted
    /// <see cref="PlayerFellingStamp"/> events with <c>WorldTime &lt;= targetWorldTime</c> on their canonical day.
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
        EcoMetTickSampler? metSampler = null)
    {
        if (targetWorldTime < waterYearStart)
            throw new ArgumentOutOfRangeException(nameof(targetWorldTime), "target world time cannot precede water-year start.");

        EcoMetTickSampler sampler = metSampler ?? EcoClimatePhysics.SampleDeterministicTick;

        RestoreToBaseline(cell);
        EcoWaterEnergyAudit audit = default;
        audit.InitialStorageMeters = cell.TotalWaterStorageMeters;

        WorldSeconds totalSpan = targetWorldTime - waterYearStart;
        int wholeDays = (totalSpan / SecondsPerDay).FloorToInt();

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

            EcoMetTick met = sampler(worldSeed, dayStart, SecondsPerDay, in site, drySummerSpell);
            long dayIdx = dayStart.ToWorldDays().FloorToLong();
            StepFastHydrology(cell, in site, in met, ref audit, groundwaterBuffered);
            StepDailySlowEcology(cell, worldSeed, dayIdx, in site, in met, ref audit);
            cell.LastUpdatedWorldTime = dayEnd;
        }

        // Apply any sub-day remainder or exact midnight-boundary felling stamps at targetWorldTime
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
        }

        audit.FinalStorageMeters = cell.TotalWaterStorageMeters;
        return audit;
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
