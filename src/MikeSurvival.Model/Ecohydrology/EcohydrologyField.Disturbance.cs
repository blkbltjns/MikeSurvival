using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace MikeSurvival.Model;

public sealed partial class EcohydrologyField
{
    public const int MaxSticksPerCell = 128;
    public static readonly Meter StickSnowBurialDepthMeters = Meter.Create(0.08);
    public static readonly Fraction DeadwoodPruneDecayFrac = Fraction.Of(0.80);
    public static readonly Fraction GreenWoodInitialMoistureFrac = Fraction.Of(0.58);
    public static readonly Fraction SeasonedSnagMoistureFrac = Fraction.Of(0.20);
    public static readonly CurrentKiloAmps LightningExplosiveCurrentKiloAmps = CurrentKiloAmps.KiloAmps(32.0); // Cambial steam-flash shattering threshold [D]
    public static readonly WorldSeconds LightningBlockDuration = WorldSeconds.Seconds(1800.0); // 30-min canonical convective storm block [D]

    private const int LightningBlocksPerDay = 48;
    private const int MaxStrikesPerBlock = 6;
    private static readonly Fraction CellAreaKm2 = WorldGrid.L3AreaM2.SquareMeters() / Fraction.Of(1_000_000.0);

    internal static readonly Meter WindthrowRefDbhMeters = Meter.Create(0.30);
    internal static readonly Meter WindthrowRefHeightMeters = Meter.Create(18.0);
    internal static readonly AreaM2 WindthrowRefLeafAreaM2 = AreaM2.SquareMeters(160.0);
    internal static readonly SpeedMps WindthrowRefSpeedMps = SpeedMps.Mps(Fraction.Of(32.0));
    internal static readonly SpeedMps WindthrowMinSpeedMps = SpeedMps.Mps(Fraction.Of(6.0));
    internal static readonly Meter LiveWindthrowMinHeightMeters = Meter.Create(6.0);
    internal static readonly Meter AnchorRefRegolithMeters = Meter.Create(0.80);
    internal static readonly Meter MinLogDbhMeters = Meter.Create(0.27);
    internal static readonly Meter MinSnagDbhMeters = Meter.Create(0.22);

    private static readonly SpeedMps SnagMinCritSpeedMps = SpeedMps.Mps(Fraction.Of(4.0));
    private static readonly Meter LogDecayRefDiameterMeters = Meter.Create(0.35);
    private static readonly WorldYears LogMinTauYears = WorldYears.Years(12.0);
    private static readonly WorldYears LogFallbackRefTauYears = WorldYears.Years(34.0);
    private static readonly Fraction LogRotStageSilverThreshold = Fraction.Of(0.25);
    private static readonly Fraction LogRotStageNurseThreshold = Fraction.Of(0.65);
    private static readonly Meter StickRainSatDepthMeters = Meter.Create(0.012);
    private static readonly Meter StickRefRadiusMeters = Meter.Create(0.025);
    private static readonly Meter StickMinRadiusMeters = Meter.Create(0.015);
    private static readonly DensityKgPerM3 WoodDryDensityKgPerM3 = DensityKgPerM3.KgPerM3(420.0);
    private static readonly Fraction SnagIsotropicDispersionFrac = Fraction.Of(0.85);
    private static readonly Fraction WindthrowIsotropicSlopeFrac = Fraction.Of(0.25);
    private static readonly AngleRad WindthrowTurbulenceScatterRad = AngleRad.Degrees(70.0);
    private static readonly AngleRad SnagWindScatterRad = AngleRad.Degrees(55.0);
    private static readonly TempC LightningMinAirTempC = TempC.C(2.0);
    private static readonly TempC StormMinAirTempC = TempC.C(8.0);
    private static readonly TempC ConvectiveBuoyancyRefTempC = TempC.C(6.0);
    private static readonly PrecipRateMmPerHour RainIntensityRefRateMmPerHour = PrecipRateMmPerHour.MmPerHour(4.0);
    private static readonly SpeedMps StickShedWindThresholdMps = SpeedMps.Mps(Fraction.Of(8.0));
    private static readonly SpeedMps StickShedWindScaleMps = SpeedMps.Mps(Fraction.Of(6.0));
    private static readonly Meter LightningElevRefMeters = Meter.Create(2600.0);
    private static readonly Meter LightningElevScaleMeters = Meter.Create(1000.0);
    private static readonly SpeedMps LightningWindRefMps = SpeedMps.Mps(Fraction.Of(3.0));
    private static readonly SpeedMps LightningWindScaleMps = SpeedMps.Mps(Fraction.Of(7.0));
    private static readonly CurrentKiloAmps FlashIntensityRefCurrentKiloAmps = CurrentKiloAmps.KiloAmps(80.0);

    private static int CompareLightningStrikeStamps(EcoLightningStrikeStamp a, EcoLightningStrikeStamp b)
    {
        int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
            ? 0
            : (a.WorldTime < b.WorldTime ? -1 : 1);
        return cmp != 0 ? cmp : a.StrikeHash.CompareTo(b.StrikeHash);
    }

    private static readonly IComparer<EcoLightningStrikeStamp> StrikeStampComparer =
        Comparer<EcoLightningStrikeStamp>.Create(CompareLightningStrikeStamps);

    private static readonly IComparer<EcoLightningStrikeEvent> StrikeEventComparer = Comparer<EcoLightningStrikeEvent>.Create(
        static (a, b) =>
        {
            int cmp = a.WorldTime == b.WorldTime ? 0 : (a.WorldTime < b.WorldTime ? -1 : 1);
            if (cmp != 0) return cmp;
            int cmpZ = a.SubZ.CompareTo(b.SubZ);
            if (cmpZ != 0) return cmpZ;
            int cmpX = a.SubX.CompareTo(b.SubX);
            return cmpX != 0 ? cmpX : a.StrikeId.CompareTo(b.StrikeId);
        });

    // -------------------------------------------------------------------------
    // Shared 1:1 Historical Spin-Up <-> Live Play Deadwood, Snag & Stick Laws
    // -------------------------------------------------------------------------

    /// <summary>Returns true when ground snow depth buries fallen sticks (&gt; 0.08 m).</summary>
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
    /// Deterministic per-snag maximum standing lifetime scaled modestly for thick heartwood trunks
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

    /// <summary>Deterministic weathered broken-top height multiplier in [0.55, 0.86) for newly formed standing snags.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ComputeSnagBrokenTopHeightFrac(ulong stableId)
    {
        Fraction uBreak = EcoDeterministicHash.Slice16ToFraction(EcoDeterministicHash.FastMix(stableId ^ 0x5A670901UL), 16);
        return Fraction.Of(0.55) + Fraction.Of(0.31) * uBreak;
    }

    /// <summary>
    /// Shared Gardiner (2000) critical overturning wind speed for a live standing tree, floored at
    /// <see cref="WindthrowMinSpeedMps"/> (6 m/s) consistently across 300-year spin-up and live storms.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static SpeedMps ComputeLiveTreeCriticalWindSpeedMps(
        Meter dbhMeters,
        Meter heightMeters,
        AreaM2 leafAreaM2,
        Fraction rootAnchorageFactor)
    {
        Fraction dRatio = dbhMeters / WindthrowRefDbhMeters;
        Fraction hRatio = heightMeters / WindthrowRefHeightMeters;
        Fraction aRatio = Fraction.Max(Fraction.Of(0.05), leafAreaM2 / WindthrowRefLeafAreaM2);
        Fraction uCritRatioSq = (rootAnchorageFactor * dRatio * dRatio * dRatio) / (hRatio * aRatio);
        return SpeedMps.Max(WindthrowMinSpeedMps, WindthrowRefSpeedMps * uCritRatioSq.Sqrt());
    }

    /// <summary>
    /// Shared Harmon et al. (1986) / Kueppers et al. (2004) / Alban &amp; Pastor (1993) guild- and diameter-scaled
    /// pure exponential log decay (<c>tau = max(12, tau_ref,g * (D / 0.35 m)) yr</c>), exact across arbitrary step sizes.
    /// Returns <c>false</c> when Class V collapse (<c>DecayFrac &gt;= 0.80</c>) is reached and the log should be pruned.
    /// </summary>
    public static bool TryAdvanceLogDecay(ref EcoFallenLog log, WorldYears dtYears, out bool rotStageChanged)
    {
        if (dtYears <= WorldYears.Zero)
        {
            rotStageChanged = false;
            return log.DecayFrac < DeadwoodPruneDecayFrac;
        }

        WorldYears refTau = EcoGuildCatalog.Specs[(int)log.Guild].LogDecayRefTauYears;
        if (refTau <= WorldYears.Zero)
            refTau = LogFallbackRefTauYears;
        WorldYears tauYears = WorldYears.Max(
            LogMinTauYears,
            refTau * ((log.RadiusMeters * Fraction.Of(2.0)) / LogDecayRefDiameterMeters));
        Fraction decayStep = Fraction.One - (-(dtYears / tauYears)).Exp();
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
        return true;
    }

    /// <summary>
    /// Multi-year diameter- and site-saturation-aware log seasoning executed during 300-year forest spin-up
    /// so freshly fallen greenwood logs relax smoothly toward local equilibrium moisture.
    /// </summary>
    internal static void SeasonLogForSpinupStep(ref EcoFallenLog log, WorldYears dtYears, Fraction soilSaturationFrac)
    {
        if (dtYears <= WorldYears.Zero)
            return;

        Fraction eqMoisture = (Fraction.Of(0.18) + Fraction.Of(0.24) * soilSaturationFrac.Limit01())
            .LimitTo(Fraction.Of(0.14), Fraction.Of(0.45));
        Fraction radiusRatio = log.RadiusMeters / Meter.Create(0.15);
        Fraction radiusScaleSq = (radiusRatio * radiusRatio).LimitTo(Fraction.Of(0.25), Fraction.Of(4.0));
        WorldYears seasonTauYears = WorldYears.Years(Fraction.Of(0.45) * radiusScaleSq);
        Fraction seasonStep = Fraction.One - (-(dtYears / seasonTauYears)).Exp();
        Fraction curMoisture = log.WoodMoistureFrac <= Fraction.Zero ? eqMoisture : log.WoodMoistureFrac;
        log.WoodMoistureFrac = (curMoisture + (eqMoisture - curMoisture) * seasonStep).LimitTo(Fraction.Of(0.08), Fraction.Of(0.90));
        RebalanceLogFuelFromMoisture(ref log);
    }

    /// <summary>
    /// Seasons/dries or wets an <see cref="EcoFallenLog"/> via diameter-scaled Fosberg (1970) /
    /// Nelson (2000) 1000-h coarse-woody-debris moisture dynamics, conserving total remaining wood
    /// mass while shifting damp greenwood into dry burnable fuel over dry months.
    /// </summary>
    public static void UpdateLogMoisture(
        ref EcoFallenLog log,
        in EcoMetTick dailyMet,
        Fraction canopyTransmittanceFrac,
        Fraction subCanopyWindAttenuationFrac,
        Fraction soilSaturationFrac,
        Meter groundSweMeters)
    {
        Fraction dtDays = dailyMet.DurationSeconds / SecondsPerDay;
        if (dtDays <= Fraction.Zero)
            return;

        Fraction eqMoistureTarget = ComputeDeadFuelEquilibriumMoistureFrac(dailyMet.AirTempC, dailyMet.RelativeHumidityFrac);
        if (soilSaturationFrac > Fraction.Of(0.55))
        {
            Fraction wetExcess = ((soilSaturationFrac - Fraction.Of(0.55)) / Fraction.Of(0.45)).Limit01();
            eqMoistureTarget = eqMoistureTarget + Fraction.Of(0.22) * wetExcess;
        }
        if (groundSweMeters > SnowCoverThresholdMeters)
            eqMoistureTarget = Fraction.Max(eqMoistureTarget, Fraction.Of(0.42));

        // Fickian radial moisture diffusion lag scales quadratically with trunk diameter/radius (tau ~ D^2; ~42 d at R = 0.15 m)
        Fraction radiusRatio = log.RadiusMeters / Meter.Create(0.15);
        Fraction radiusScaleSq = (radiusRatio * radiusRatio).LimitTo(Fraction.Of(0.25), Fraction.Of(4.0));
        Fraction tauDays = Fraction.Of(42.0) * radiusScaleSq;

        Fraction solarWindBoost;
        if (dailyMet.AirTempC > FreezingTempC && groundSweMeters <= SnowCoverThresholdMeters)
        {
            IrradianceWPerM2 groundSolar = dailyMet.SolarOpenWPerM2 * canopyTransmittanceFrac;
            SpeedMps subCanopyWind = dailyMet.OpenWindSpeedMps * subCanopyWindAttenuationFrac;
            solarWindBoost = (Fraction.Of(0.75) + Fraction.Of(0.0022) * groundSolar.WPerM2() + Fraction.Of(0.12) * subCanopyWind.Mps())
                .LimitTo(Fraction.Of(0.5), Fraction.Of(2.2));
        }
        else
        {
            solarWindBoost = Fraction.Of(0.20);
        }

        // Rain wets outer shell slowly compared to fine sticks
        Fraction rainWet = (dailyMet.RainDepthMeters / Meter.Create(0.025)).Limit01() * Fraction.Of(0.05);
        Fraction curMoist = log.WoodMoistureFrac <= Fraction.Zero ? SeasonedSnagMoistureFrac : log.WoodMoistureFrac;
        Fraction wettedMoisture = Fraction.Min(Fraction.Of(0.90), curMoist + rainWet);
        Fraction nextMoisture = (eqMoistureTarget + (wettedMoisture - eqMoistureTarget) * (-(dtDays * solarWindBoost) / tauDays).Exp())
            .LimitTo(Fraction.Of(0.06), Fraction.Of(0.90));
        log.WoodMoistureFrac = nextMoisture;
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
    }

    /// <summary>
    /// Colorado Front Range annual cloud-to-ground lightning flash density (flashes / km^2 / yr)
    /// anchored to Lopez &amp; Holle (1986; 2-6 flashes/km^2/yr) scaled by elevation &amp; ridge exposure.
    /// </summary>
    public static FlashDensityPerKm2PerYear ComputeAnnualCloudToGroundFlashesPerKm2PerYear(in EcoSiteCondition site)
    {
        Fraction elevBoost = Fraction.One
            + Fraction.Of(0.35) * ((site.ElevationMeters - LightningElevRefMeters) / LightningElevScaleMeters)
                .LimitTo(Fraction.Zero, Fraction.Of(1.2));
        Fraction ridgeBoost = Fraction.One
            + Fraction.Of(0.45) * ((site.MeanWindSpeedMps - LightningWindRefMps) / LightningWindScaleMps)
                .Limit01();
        return FlashDensityPerKm2PerYear.PerKm2PerYear(
            (Fraction.Of(3.2) * elevBoost * ridgeBoost).LimitTo(Fraction.Of(2.0), Fraction.Of(6.5)));
    }

    /// <summary>
    /// Live convective cloud-to-ground flash rate (flashes / km^2 / s) anchored to Lopez &amp; Holle (1986) and
    /// Price &amp; Rind (1992) convective intensity scaling with precipitation rate, temperature, and ridge exposure.
    /// </summary>
    public static FlashDensityPerKm2PerSec ComputeLiveCloudToGroundFlashRatePerKm2PerSec(
        in EcoSiteCondition site,
        RockiesWeatherRegime weatherRegime,
        TempC airTempC,
        PrecipRateMmPerHour precipRate)
    {
        if (airTempC < LightningMinAirTempC)
            return FlashDensityPerKm2PerSec.Zero;

        Fraction regimeMult = weatherRegime switch
        {
            RockiesWeatherRegime.SummerMonsoonStorm => Fraction.One,
            RockiesWeatherRegime.SpringUpslopeStorm => Fraction.Of(0.18),
            _ => Fraction.Zero,
        };
        if (regimeMult <= Fraction.Zero)
            return FlashDensityPerKm2PerSec.Zero;

        Fraction topoScale = ComputeAnnualCloudToGroundFlashesPerKm2PerYear(in site).PerKm2PerYear() / Fraction.Of(3.2);
        // Price & Rind (1992) nonlinear convective intensity scaling with rainfall rate & buoyancy
        Fraction rainIntensityFactor = (Fraction.One + precipRate / RainIntensityRefRateMmPerHour).Pow(Fraction.Of(1.35));
        Fraction thermalFactor = Fraction.One + ((airTempC - ConvectiveBuoyancyRefTempC) / Fraction.Of(14.0)).Limit01();
        // Baseline 0.00018 flashes/km^2/s during active Front Range monsoon storm (~0.65-3.0 flashes/km^2/hr; Orville et al. 2002)
        return FlashDensityPerKm2PerSec.PerKm2PerSec(
            Fraction.Of(0.00018) * regimeMult * topoScale * rainIntensityFactor * thermalFactor);
    }

    /// <summary>
    /// Eriksson (1987) / IEC 62305-2 electrogeometric tree attractive collection weight proportional to
    /// <c>h^2 * C_d</c>, favoring tall emergent canopy trees and ridge-top trees over short saplings.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ComputeTreeAttractiveWeight(Meter heightMeters, Meter canopyMeanHeightMeters)
    {
        Meter h = Meter.Max(Meter.Create(0.5), heightMeters);
        Meter refH = Meter.Max(Meter.Create(4.0), canopyMeanHeightMeters);
        Fraction protrusion = Fraction.Max(Fraction.Zero, (h - refH) / refH);
        Fraction exposureCd = Fraction.One + Fraction.Of(0.85) * protrusion;
        Fraction hVal = h.Meters();
        return hVal * hVal * exposureCd;
    }

    /// <summary>
    /// Berger et al. (1975) / Rakov &amp; Uman (2003) log-normal first-return-stroke peak current (kA)
    /// delegated to <see cref="RockiesWeatherModel.SampleLightningPeakCurrentKiloAmps"/> for exact parity.
    /// </summary>
    public static CurrentKiloAmps SampleLightningPeakCurrentKiloAmps(ulong hash)
    {
        int seed = unchecked((int)(hash >> 32));
        int salt = unchecked((int)hash);
        return RockiesWeatherModel.SampleLightningPeakCurrentKiloAmps(seed, salt, isPositiveCg: false);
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
        AngleRad fallYawRadians)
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
            FallYawRadians = fallYawRadians,
            DryFuelKg = totalFuel,
            DampFuelKg = MassKg.Zero,
            DecayFrac = isLiveGreenWood ? Fraction.Of(0.02) : Fraction.Of(0.18),
            WoodMoistureFrac = initMoist,
            Guild = guild,
            Source = EcoFallenLogSource.LightningStrike,
            DamageFlags = 1,
        };
        RebalanceLogFuelFromMoisture(ref log);
        return log;
    }

    /// <summary>Constructs a freshly uprooted <see cref="EcoFallenLogSource.Windthrow"/> fallen log.</summary>
    internal static EcoFallenLog CreateWindthrowLog(
        ulong treeStableId,
        PlantGuild guild,
        Meter xMeters,
        Meter zMeters,
        Meter dbhMeters,
        Meter heightMeters,
        MassKg woodyBiomassKg,
        AngleRad fallYawRadians)
    {
        var log = new EcoFallenLog
        {
            StableId = EcoDeterministicHash.FastMix(treeStableId ^ 0xF00D0001UL),
            SourceTreeStableId = treeStableId,
            XMeters = xMeters,
            ZMeters = zMeters,
            LengthMeters = heightMeters * Fraction.Of(0.95),
            RadiusMeters = dbhMeters * Fraction.Of(0.5),
            FallYawRadians = fallYawRadians,
            DryFuelKg = woodyBiomassKg * Fraction.Of(0.80),
            DampFuelKg = MassKg.Zero,
            DecayFrac = Fraction.Of(0.01),
            WoodMoistureFrac = GreenWoodInitialMoistureFrac,
            Guild = guild,
            Source = EcoFallenLogSource.Windthrow,
            DamageFlags = 0,
        };
        RebalanceLogFuelFromMoisture(ref log);
        return log;
    }

    /// <summary>
    /// Applies a single deterministic convective cloud-to-ground lightning strike directly to <paramref name="cell"/>
    /// using Eriksson (1987) <c>h^2</c> tree targeting (or explicit <paramref name="targetTreeStableId"/>
    /// when present in <paramref name="cell"/>) and Berger et al. (1975) peak current cambial
    /// steam-flash damage (1:1 parity with 300-year historical forest spin-up).
    /// </summary>
    public static EcoLightningStrikeEvent ApplyLightningStrikeToCell(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        ulong strikeHash,
        CurrentKiloAmps? peakCurrentOverrideKiloAmps = null,
        ulong? targetTreeStableId = null)
    {
        if (cell is null) throw new ArgumentNullException(nameof(cell));
        if (cell.Trees is null || cell.FallenLogs is null || cell.Stumps is null || cell.Sticks is null)
            throw new InvalidOperationException("Cannot apply lightning strike to a compacted cell; materialize first.");

        CurrentKiloAmps peakCurrentKiloAmps = peakCurrentOverrideKiloAmps ?? SampleLightningPeakCurrentKiloAmps(strikeHash);
        Fraction flashIntensity = (peakCurrentKiloAmps / FlashIntensityRefCurrentKiloAmps).LimitTo(Fraction.Of(0.35), Fraction.One);
        ulong strikeId = EcoDeterministicHash.FastMix(strikeHash ^ 0x11647E7EUL);

        EcoTree[] trees = cell.Trees;
        if (trees.Length == 0)
        {
            Meter gx = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX) + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.Slice16ToFraction(strikeHash, 0);
            Meter gz = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ) + EcohydrologySubCellState.CellSizeMeters * EcoDeterministicHash.Slice16ToFraction(strikeHash, 16);
            return new EcoLightningStrikeEvent(
                strikeId, worldTime, cell.SubX, cell.SubZ, gx, gz, Meter.Zero,
                hitTreeStableId: 0, felledTree: false, scarredSnag: false, peakCurrentKiloAmps, flashIntensity);
        }

        int hitIdx = SelectLightningTargetTreeIndex(trees, strikeHash, targetTreeStableId);
        EcoTree hitTree = trees[hitIdx];
        Meter preStrikeHeightMeters = hitTree.HeightMeters;
        bool wasSnag = hitTree.IsSnag;
        bool explosiveShatter = wasSnag || peakCurrentKiloAmps >= LightningExplosiveCurrentKiloAmps;

        bool felledTree;
        bool scarredSnag;
        if (explosiveShatter)
        {
            ApplyExplosiveLightningShatter(cell, worldSeed, worldTime, strikeHash, hitIdx, in hitTree, wasSnag);
            felledTree = true;
            scarredSnag = false;
        }
        else
        {
            bool createdSnag = ApplyModerateLightningSnagScar(cell, worldSeed, worldTime, strikeHash, hitIdx, hitTree);
            felledTree = !createdSnag;
            scarredSnag = createdSnag;
        }

        cell.AppliedLightningStrikeHashes ??= new HashSet<ulong>();
        cell.AppliedLightningStrikeHashes.Add(strikeHash);
        cell.CellFeatureRevision++;
        RecomputeAggregates(cell);
        return new EcoLightningStrikeEvent(
            strikeId, worldTime, cell.SubX, cell.SubZ,
            hitTree.XMeters, hitTree.ZMeters, preStrikeHeightMeters,
            hitTree.StableId, felledTree: felledTree, scarredSnag: scarredSnag, peakCurrentKiloAmps, flashIntensity);
    }

    private static int SelectLightningTargetTreeIndex(EcoTree[] trees, ulong strikeHash, ulong? targetTreeStableId)
    {
        if (targetTreeStableId is ulong id && id != 0UL)
        {
            for (int i = 0; i < trees.Length; i++)
            {
                if (trees[i].StableId == id)
                    return i;
            }
        }

        Meter heightSum = Meter.Zero;
        for (int i = 0; i < trees.Length; i++)
            heightSum = heightSum + trees[i].HeightMeters;
        Meter canopyMeanHeightMeters = heightSum / Fraction.Of(trees.Length);

        Span<Fraction> weights = trees.Length <= 512 ? stackalloc Fraction[trees.Length] : new Fraction[trees.Length];
        Fraction totalWeight = Fraction.Zero;
        for (int i = 0; i < trees.Length; i++)
        {
            Fraction w = ComputeTreeAttractiveWeight(trees[i].HeightMeters, canopyMeanHeightMeters);
            weights[i] = w;
            totalWeight = totalWeight + w;
        }

        Fraction uPick = EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.FastMix(strikeHash ^ 0x11647002UL)) * totalWeight;
        Fraction accum = Fraction.Zero;
        for (int i = 0; i < trees.Length; i++)
        {
            accum = accum + weights[i];
            if (uPick <= accum)
                return i;
        }
        return trees.Length - 1;
    }

    private static void ApplyExplosiveLightningShatter(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        ulong strikeHash,
        int hitIdx,
        in EcoTree hitTree,
        bool wasSnag)
    {
        EcoTree[] trees = cell.Trees!;
        cell.Trees = RemoveAt(trees, hitIdx);
        if (cell.TreeDroughtStress is Fraction[] stress && stress.Length == trees.Length)
            cell.TreeDroughtStress = RemoveAt(stress, hitIdx);

        if (hitTree.DbhMeters < MinLogDbhMeters)
            return;

        EcoFallenLog fallen = CreateLightningFallLog(
            hitTree.StableId, hitTree.Guild, hitTree.XMeters, hitTree.ZMeters,
            hitTree.DbhMeters, hitTree.HeightMeters, hitTree.WoodyBiomassKg,
            isLiveGreenWood: !wasSnag, ComputeLightningFallYawRadians(hitTree.StableId, strikeHash));
        fallen.RecordFall(in hitTree, worldTime);

        EcoFallenLog[] existingLogs = cell.FallenLogs!;
        EcoFallenLog[] nextLogs = new EcoFallenLog[existingLogs.Length + 1];
        Array.Copy(existingLogs, nextLogs, existingLogs.Length);
        nextLogs[nextLogs.Length - 1] = fallen;
        Array.Sort(nextLogs, LogIdComparison);
        cell.FallenLogs = nextLogs;

        if (!wasSnag)
        {
            EcoStump[] existingStumps = cell.Stumps!;
            EcoStump[] nextStumps = new EcoStump[existingStumps.Length + 1];
            Array.Copy(existingStumps, nextStumps, existingStumps.Length);
            nextStumps[nextStumps.Length - 1] = new EcoStump
            {
                StableId = EcoDeterministicHash.Mix64(hitTree.StableId ^ 0x11647571UL),
                SourceTreeStableId = hitTree.StableId,
                FelledAtWorldTime = worldTime,
                XMeters = hitTree.XMeters,
                ZMeters = hitTree.ZMeters,
                DbhMeters = hitTree.DbhMeters,
                Guild = hitTree.Guild,
                Species = hitTree.Species,
                AgeAtDeathYears = hitTree.AgeYears,
                RootDecayByte = 0,
                StumpFlags = 1, // jagged lightning-split stump
            };
            Array.Sort(nextStumps, StumpIdComparison);
            cell.Stumps = nextStumps;
        }

        AppendClampedSlashSticksToCell(
            cell,
            worldSeed,
            in fallen,
            worldTime.Days().FloorToLong(),
            cell.SoilSaturationFrac,
            stickCountOverride: 6,
            initialMoistureOverride: wasSnag ? SeasonedSnagMoistureFrac : GreenWoodInitialMoistureFrac);
    }

    private static bool ApplyModerateLightningSnagScar(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        WorldTimeSeconds worldTime,
        ulong strikeHash,
        int hitIdx,
        EcoTree hitTree)
    {
        EcoTree[] trees = cell.Trees!;
        bool createdSnag = hitTree.DbhMeters >= MinSnagDbhMeters;
        if (createdSnag)
        {
            hitTree.StemAtDeath = EcoStemAtDeath.Capture(in hitTree, worldTime);
            hitTree.DeadnessAtDeathByte = EcoStemAtDeath.CrownLoss(in hitTree);
            hitTree.DeadnessFrac = Fraction.One;
            hitTree.LeafAreaM2 = AreaM2.Zero;
            hitTree.YearsSinceDeath = WorldYears.Zero;
            hitTree.HeightMeters = Meter.Max(Meter.Create(2.0), hitTree.HeightMeters * Fraction.Of(0.95));
            hitTree.CrownRadiusMeters = hitTree.CrownRadiusMeters * Fraction.Of(0.60);
            hitTree.WoodyBiomassKg = hitTree.WoodyBiomassKg * Fraction.Of(0.85);
            hitTree.LeanByte = (byte)Math.Min(255, hitTree.LeanByte + 20);
            hitTree.DamageFlags |= 1;
            trees[hitIdx] = hitTree;
            if (cell.TreeDroughtStress is Fraction[] stress && hitIdx < stress.Length)
                stress[hitIdx] = Fraction.One;
            cell.InvalidateFeatureArraySnapshot();

            if (cell.Sticks is not null && cell.Sticks.Length < MaxSticksPerCell)
            {
                EcoStick[] blastBuf = new EcoStick[3];
                int blastCount = 0;
                AppendRadialBlastSticks(
                    worldSeed, hitTree.StableId, hitTree.Guild,
                    hitTree.XMeters, hitTree.ZMeters, hitTree.CrownRadiusMeters,
                    strikeHash, worldTime.Days().FloorToLong(),
                    blastBuf, ref blastCount, blastBuf.Length);
                MergeClampedSticksIntoCell(cell, blastBuf, blastCount);
            }
            return true;
        }

        cell.Trees = RemoveAt(trees, hitIdx);
        if (cell.TreeDroughtStress is Fraction[] saplingStress && saplingStress.Length == trees.Length)
            cell.TreeDroughtStress = RemoveAt(saplingStress, hitIdx);
        return false;
    }

    /// <summary>
    /// Scatters 3 green branch/bark blast sticks radially around a standing lightning-scarred snag
    /// without fabricating a dummy fallen log (shared between live lightning and 300-year spin-up).
    /// </summary>
    internal static void AppendRadialBlastSticks(
        ulong worldSeed,
        ulong struckTreeStableId,
        PlantGuild guild,
        Meter treeXMeters,
        Meter treeZMeters,
        Meter crownRadiusMeters,
        ulong strikeHash,
        long periodKey,
        EcoStick[] targetBuffer,
        ref int stickCount,
        int maxCapacity)
    {
        Meter scatterMaxRadius = Meter.Max(Meter.Create(3.0), crownRadiusMeters * Fraction.Of(2.0));
        for (int s = 0; s < 3 && stickCount < maxCapacity; s++)
        {
            ulong h = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647B10UL, (long)(struckTreeStableId ^ strikeHash), periodKey, s, 0);
            AngleRad radialAngle = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(h, 0);
            Meter distMeters = Meter.Create(0.6) + (scatterMaxRadius - Meter.Create(0.6)) * EcoDeterministicHash.Slice16ToFraction(h, 16);
            Meter sx = treeXMeters + distMeters * radialAngle.Cos();
            Meter sz = treeZMeters + distMeters * radialAngle.Sin();
            AngleRad stickYaw = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(h, 32);
            Meter lengthMeters = Meter.Create(0.55) + Meter.Create(1.20) * EcoDeterministicHash.Slice16ToFraction(h, 48);
            ulong h2 = EcoDeterministicHash.FastMix(h ^ 0xA1B2C3D4UL);
            Meter radiusMeters = Meter.Create(0.018) + Meter.Create(0.034) * EcoDeterministicHash.Slice16ToFraction(h2, 0);

            targetBuffer[stickCount++] = CreateStickRecord(
                stableId: EcoDeterministicHash.FastMix(h2 ^ 0x571C9999UL),
                guild: guild,
                xMeters: sx,
                zMeters: sz,
                yawRadians: stickYaw,
                lengthMeters: lengthMeters,
                radiusMeters: radiusMeters,
                decayFrac: Fraction.Of(0.03),
                woodMoistureFrac: GreenWoodInitialMoistureFrac);
        }
    }

    private static readonly Comparison<EcoStick> StickFreshnessComparison = static (a, b) =>
    {
        int decayCmp = a.DecayFrac.CompareTo(b.DecayFrac);
        return decayCmp != 0 ? decayCmp : a.StableId.CompareTo(b.StableId);
    };

    internal static void AppendClampedSlashSticksToCell(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        in EcoFallenLog log,
        long periodKey,
        Fraction soilSaturationFrac,
        int stickCountOverride = 4,
        Fraction? initialMoistureOverride = null)
    {
        if (cell.Sticks is null)
            return;

        int cap = Math.Max(1, stickCountOverride);
        EcoStick[] slashBuf = new EcoStick[cap];
        int slashCount = 0;
        AppendImpactSlashSticks(
            worldSeed, in log, periodKey, soilSaturationFrac,
            slashBuf, ref slashCount, slashBuf.Length,
            stickCountOverride: cap,
            initialMoistureOverride: initialMoistureOverride);
        MergeClampedSticksIntoCell(cell, slashBuf, slashCount);
    }

    private static void MergeClampedSticksIntoCell(EcohydrologySubCellState cell, EcoStick[] incoming, int incomingCount)
    {
        if (cell.Sticks is null || incomingCount <= 0)
            return;

        MergeClampedSticksIntoCell(cell, cell.Sticks, cell.Sticks.Length, incoming, incomingCount);
    }

    private static bool MergeClampedSticksIntoCell(
        EcohydrologySubCellState cell,
        EcoStick[] existing,
        int existingCount,
        IReadOnlyList<EcoStick>? incoming,
        int incomingCount)
    {
        int totalCount = existingCount + incomingCount;
        if (totalCount == 0)
        {
            cell.Sticks = Array.Empty<EcoStick>();
            return false;
        }

        Meter cellMinX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubX);
        Meter cellMinZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, cell.SubZ);
        Meter cellMaxX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubX);
        Meter cellMaxZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, cell.SubZ);
        EcoStick[] combined = new EcoStick[totalCount];
        if (existingCount > 0) Array.Copy(existing, combined, existingCount);
        for (int k = 0; k < incomingCount; k++)
            combined[existingCount + k] = ClampStickToCell(incoming![k], cellMinX, cellMinZ, cellMaxX, cellMaxZ);

        bool trimmed = false;
        if (totalCount > MaxSticksPerCell)
        {
            // Cap per-cell fine woody debris deterministically by retaining the freshest
            // (lowest DecayFrac) sticks so fresh impact slash and shed branches replace
            // the most decayed sticks already approaching forest-floor duff.
            Array.Sort(combined, StickFreshnessComparison);
            EcoStick[] capped = new EcoStick[MaxSticksPerCell];
            Array.Copy(combined, capped, MaxSticksPerCell);
            combined = capped;
            trimmed = true;
        }

        if (combined.Length > 1)
            Array.Sort(combined, StickIdComparison);
        cell.Sticks = combined;
        return trimmed;
    }

    internal static T[] RemoveAt<T>(T[] source, int index)
    {
        if (source.Length <= 1)
            return Array.Empty<T>();
        T[] next = new T[source.Length - 1];
        if (index > 0) Array.Copy(source, 0, next, 0, index);
        if (index < source.Length - 1) Array.Copy(source, index + 1, next, index, source.Length - index - 1);
        return next;
    }

    /// <summary>
    /// Deterministically triggers a targeted cloud-to-ground lightning strike near
    /// (<paramref name="targetXMeters"/>, <paramref name="targetZMeters"/>), preferring standing trees with
    /// height &gt;= <paramref name="minPreferredHeightMeters"/> within <paramref name="preferredRadiusMeters"/>
    /// across the 3x3 54 m cell neighborhood, falling back to the nearest tree or an open-ground strike in the center cell.
    /// Records the strike stamp and bumps <see cref="GlobalCellFeatureRevision"/> when a tree is struck.
    /// </summary>
    public EcoLightningStrikeEvent TriggerLightningStrikeNear(
        Meter targetXMeters,
        Meter targetZMeters,
        WorldTimeSeconds worldTime,
        Meter preferredRadiusMeters,
        Meter minPreferredHeightMeters,
        CurrentKiloAmps? peakCurrentOverrideKiloAmps = null)
    {
        int centerSubX = WorldGrid.WorldToCoord(WorldGridLevel.L3, targetXMeters);
        int centerSubZ = WorldGrid.WorldToCoord(WorldGridLevel.L3, targetZMeters);

        EcohydrologySubCellState? bestCell = null;
        ulong bestTreeStableId = 0UL;
        Fraction bestTallDistSq = Fraction.Zero;

        EcohydrologySubCellState? bestAnyCell = null;
        ulong bestAnyTreeStableId = 0UL;
        Fraction bestAnyDistSq = Fraction.Zero;

        Fraction prefRadiusM = preferredRadiusMeters > Meter.Zero ? preferredRadiusMeters.Meters() : Fraction.Zero;
        Fraction prefRadiusSq = prefRadiusM * prefRadiusM;
        Meter minPrefH = Meter.Max(Meter.Zero, minPreferredHeightMeters);

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                EcohydrologySubCellState candCell = EnsureMaterialized(centerSubX + dx, centerSubZ + dz);
                lock (candCell)
                {
                    EcoTree[]? trees = candCell.Trees;
                    if (trees is null || trees.Length == 0)
                        continue;

                    for (int ti = 0; ti < trees.Length; ti++)
                    {
                        Fraction ddx = (trees[ti].XMeters - targetXMeters).Meters();
                        Fraction ddz = (trees[ti].ZMeters - targetZMeters).Meters();
                        Fraction dSq = ddx * ddx + ddz * ddz;
                        if (bestAnyCell is null || dSq < bestAnyDistSq)
                        {
                            bestAnyDistSq = dSq;
                            bestAnyCell = candCell;
                            bestAnyTreeStableId = trees[ti].StableId;
                        }
                        if (trees[ti].HeightMeters >= minPrefH && dSq <= prefRadiusSq
                            && (bestCell is null || dSq < bestTallDistSq))
                        {
                            bestTallDistSq = dSq;
                            bestCell = candCell;
                            bestTreeStableId = trees[ti].StableId;
                        }
                    }
                }
            }
        }

        int targetSubX = bestCell?.SubX ?? bestAnyCell?.SubX ?? centerSubX;
        int targetSubZ = bestCell?.SubZ ?? bestAnyCell?.SubZ ?? centerSubZ;
        ulong desiredTreeId = bestCell is not null ? bestTreeStableId : bestAnyTreeStableId;
        ulong? chosenTreeId = desiredTreeId != 0UL ? desiredTreeId : null;

        long baseSeq = Interlocked.Increment(ref _triggeredLightningSeq);
        long timeRound = worldTime.Seconds().RoundToLong();
        ulong strikeHash = EcoDeterministicHash.Hash5(
            _worldSeed ^ 0x42524944UL,
            targetSubX,
            targetSubZ,
            baseSeq,
            timeRound);

        EcoLightningStrikeEvent ev = WithMaterializedCellLock(targetSubX, targetSubZ, targetCell =>
        {
            EcoLightningStrikeEvent strikeEvent = ApplyLightningStrikeToCell(
                targetCell,
                _worldSeed,
                worldTime,
                strikeHash,
                peakCurrentOverrideKiloAmps,
                targetTreeStableId: chosenTreeId);

            if (strikeEvent.HitTreeStableId != 0UL)
            {
                if (worldTime > targetCell.LastUpdatedWorldTimeSeconds
                    && (!targetCell.ImmediateStampWatermark.HasValue || worldTime > targetCell.ImmediateStampWatermark.Value))
                {
                    targetCell.ImmediateStampWatermark = worldTime;
                }
                RecordLightningStrikeStamp(
                    targetSubX,
                    targetSubZ,
                    new EcoLightningStrikeStamp(worldTime, strikeHash, strikeEvent.PeakCurrentKiloAmps, strikeEvent.HitTreeStableId));
            }
            return strikeEvent;
        });

        if (ev.HitTreeStableId != 0UL)
            Interlocked.Increment(ref _globalCellFeatureRevision);

        return ev;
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
        // Spatially coherent convective storm-core overhead gate (~216 m x 216 m footprint; Orville et al. 2002 / Lopez & Holle 1986):
        // Front Range sites experience an active storm core overhead on ~14% of rainy summer monsoon days,
        // matching annual 2.0-6.5 flashes/km^2/yr climatology 1:1 with ComputeAnnualCloudToGroundFlashesPerKm2PerYear.
        ulong hCore = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647C02UL, subX >> 2, subZ >> 2, dayIndex, 0);
        bool stormCoreOverhead = EcoDeterministicHash.ToUnitFraction(hCore) < Fraction.Of(0.14);

        int doy = dailyMet.DayOfYear;
        if (doy < 155 || doy > 255
            || dailyMet.AirTempC < StormMinAirTempC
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

        // Deterministic Colorado Front Range afternoon convective window (13:00-17:00, 3 x 30-min blocks = 1.5 h)
        ulong hWin = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647C01UL, subX, subZ, dayIndex, 0);
        firstStormBlock = 26 + (int)(hWin % 6UL);
        const int StormBlocks = 3;
        lastStormBlock = firstStormBlock + StormBlocks - 1;

        Fraction stormHours = Fraction.Of(StormBlocks) * Fraction.Of(0.5);
        Fraction rainMm = dailyMet.RainDepthMeters.Meters() * Fraction.Of(1000.0);
        stormPrecipRate = PrecipRateMmPerHour.MmPerHour((rainMm / stormHours).LimitTo(Fraction.Of(1.5), Fraction.Of(45.0)));
        return ComputeLiveCloudToGroundFlashRatePerKm2PerSec(in site, weatherRegime, stormAirTempC, stormPrecipRate) > FlashDensityPerKm2PerSec.Zero;
    }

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

        FlashDensityPerKm2PerSec rateKm2Sec = ComputeLiveCloudToGroundFlashRatePerKm2PerSec(in site, weatherRegime, airTempC, precipRate);
        if (rateKm2Sec <= FlashDensityPerKm2PerSec.Zero)
            return 0;

        Fraction blockSec = LightningBlockDuration.Seconds();
        Fraction lambdaBlock = rateKm2Sec.PerKm2PerSec() * CellAreaKm2 * blockSec;
        if (lambdaBlock <= Fraction.Zero)
            return 0;

        WorldTimeSeconds blockStart = WorldTimeSeconds.FromDays(Fraction.Of(dayIndex))
            + WorldSeconds.Seconds(Fraction.Of(blockIndex) * blockSec);
        return AppendPoissonBlockStrikes(
            worldSeed, subX, subZ, dayIndex, blockIndex, blockStart, blockSec, lambdaBlock,
            positiveCgFrac: null, scheduleOut);
    }

    private static int AppendPoissonBlockStrikes(
        ulong worldSeed,
        int subX,
        int subZ,
        long dayIndex,
        int blockIndex,
        WorldTimeSeconds blockStart,
        Fraction blockSec,
        Fraction lambdaBlock,
        Fraction? positiveCgFrac,
        List<EcoLightningStrikeStamp> scheduleOut)
    {
        if (lambdaBlock <= Fraction.Zero)
            return 0;

        Fraction accumExp = Fraction.Zero;
        int added = 0;
        int weatherSeed = unchecked((int)worldSeed);
        Fraction posCg = positiveCgFrac.HasValue ? positiveCgFrac.Value.Limit01() : Fraction.Zero;
        Fraction maxOffsetSec = Fraction.Max(Fraction.One, blockSec - Fraction.One);

        for (int k = 0; k < MaxStrikesPerBlock; k++)
        {
            ulong hArr = EcoDeterministicHash.Hash5(worldSeed ^ 0x11647A11UL, subX, subZ, dayIndex, (blockIndex << 4) | k);
            Fraction uArr = Fraction.Max(Fraction.Of(1e-9), EcoDeterministicHash.ToUnitFraction(hArr));
            accumExp = accumExp - uArr.Log();
            if (accumExp >= lambdaBlock)
                break;

            ulong strikeHash = EcoDeterministicHash.FastMix(hArr ^ 0x11647B22UL);
            Fraction fracInBlock = EcoDeterministicHash.Slice16ToFraction(strikeHash, 32);
            int offsetSec = 1 + (fracInBlock * maxOffsetSec).FloorToInt();
            WorldTimeSeconds strikeTime = blockStart + WorldSeconds.Seconds(Fraction.Of(offsetSec));
            CurrentKiloAmps peakCurrentKiloAmps;
            if (positiveCgFrac.HasValue)
            {
                bool isPositiveCg = EcoDeterministicHash.ToUnitFraction(EcoDeterministicHash.FastMix(strikeHash ^ 0x50517C60UL)) < posCg;
                int salt = unchecked((int)(strikeHash ^ (strikeHash >> 32)));
                peakCurrentKiloAmps = RockiesWeatherModel.SampleLightningPeakCurrentKiloAmps(weatherSeed, salt, isPositiveCg);
            }
            else
            {
                peakCurrentKiloAmps = SampleLightningPeakCurrentKiloAmps(strikeHash);
            }
            scheduleOut.Add(new EcoLightningStrikeStamp(strikeTime, strikeHash, peakCurrentKiloAmps));
            added++;
        }

        return added;
    }

    private static int EvaluateConvectiveProviderStrikes(
        ulong worldSeed,
        int subX,
        int subZ,
        long dayIndex,
        int firstBlockInclusive,
        int lastBlockInclusive,
        EcoConvectiveLightningProvider convectiveProvider,
        List<EcoLightningStrikeStamp> scheduleOut)
    {
        int b0 = Math.Max(0, firstBlockInclusive);
        int b1 = Math.Min(LightningBlocksPerDay - 1, lastBlockInclusive);
        if (b1 < b0)
            return 0;

        Meter cellCenterX = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, subX);
        Meter cellCenterZ = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, subZ);
        Fraction blockSec = LightningBlockDuration.Seconds();
        WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(Fraction.Of(dayIndex));
        WorldSeconds halfBlock = WorldSeconds.Seconds(Fraction.Of(0.5) * blockSec);
        Fraction inv3600 = Fraction.One / Fraction.Of(3600.0);
        int startCount = scheduleOut.Count;

        for (int b = b0; b <= b1; b++)
        {
            WorldTimeSeconds blockStart = dayStart + WorldSeconds.Seconds(Fraction.Of(b) * blockSec);
            WorldTimeSeconds blockMid = blockStart + halfBlock;
            if (!convectiveProvider(cellCenterX, cellCenterZ, blockMid, out FlashDensityPerKm2PerHour flashDensityPerKm2PerHr, out Fraction posCgFrac))
                continue;
            if (flashDensityPerKm2PerHr <= FlashDensityPerKm2PerHour.Zero)
                continue;

            Fraction lambdaBlock = (flashDensityPerKm2PerHr.PerKm2PerHour() * inv3600) * CellAreaKm2 * blockSec;
            AppendPoissonBlockStrikes(
                worldSeed, subX, subZ, dayIndex, b, blockStart, blockSec, lambdaBlock,
                posCgFrac, scheduleOut);
        }

        int added = scheduleOut.Count - startCount;
        if (added > 1)
            scheduleOut.Sort(startCount, added, StrikeStampComparer);
        return added;
    }

    /// <summary>
    /// Evaluates the single canonical, strictly observer-independent per-cell, per-day convective cloud-to-ground
    /// lightning strike schedule for cell <c>(subX, subZ)</c> on <paramref name="dayIndex"/>
    /// driven by <paramref name="dailyMet"/>.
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
    /// Evaluates the canonical per-cell, per-day cloud-to-ground lightning strike schedule across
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
            scheduleOut.Sort(startCount, added, StrikeStampComparer);
        return added;
    }

    /// <summary>
    /// Deterministically polls the canonical per-cell, per-day convective cloud-to-ground lightning schedule in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// <c>(centerSubX, centerSubZ)</c> using the attached meteorological sampler (observer-independent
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
        EcoMetTickSampler activeSampler = Volatile.Read(ref _metSampler);
        EcoConvectiveLightningProvider? convectiveProvider = Volatile.Read(ref _convectiveLightningProvider);
        return PollLiveThunderstormStrikesCore(
            centerSubX, centerSubZ, cellRadius, windowStart, windowEnd, eventsOut,
            narrowToSubDayBlocks: convectiveProvider is not null,
            populateCellDaySchedule: (int sx, int sz, long dayIndex, WorldTimeSeconds dayStart, int firstBlock, int lastBlock, in EcoSiteCondition site, List<EcoLightningStrikeStamp> schedule) =>
            {
                if (convectiveProvider is not null)
                {
                    return EvaluateConvectiveProviderStrikes(
                        _worldSeed, sx, sz, dayIndex, firstBlock, lastBlock, convectiveProvider, schedule);
                }
                EcoMetTick dailyMet = SampleCanonicalDailyMet(activeSampler, _worldSeed, dayStart, in site, drySummerSpell);
                return EvaluateDeterministicCellDayStrikes(_worldSeed, sx, sz, dayIndex, in site, in dailyMet, schedule);
            });
    }

    /// <summary>
    /// Deterministically polls the canonical convective cloud-to-ground lightning schedule in
    /// <c>(windowStart, windowEnd]</c> across loaded cells within <paramref name="cellRadius"/> of
    /// <c>(centerSubX, centerSubZ)</c> for explicit weather forcing, mutating any struck cell
    /// immediately and emitting <see cref="EcoLightningStrikeEvent"/> records.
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
        return PollLiveThunderstormStrikesCore(
            centerSubX, centerSubZ, cellRadius, windowStart, windowEnd, eventsOut,
            narrowToSubDayBlocks: true,
            populateCellDaySchedule: (int sx, int sz, long dayIndex, WorldTimeSeconds _, int firstBlock, int lastBlock, in EcoSiteCondition site, List<EcoLightningStrikeStamp> schedule) =>
                EvaluateDeterministicCellDayStrikes(
                    _worldSeed, sx, sz, dayIndex, in site,
                    weatherRegime, airTempC, precipRate,
                    firstBlock, lastBlock, schedule));
    }

    private delegate int CellDaySchedulePopulator(
        int subX,
        int subZ,
        long dayIndex,
        WorldTimeSeconds dayStart,
        int firstBlock,
        int lastBlock,
        in EcoSiteCondition site,
        List<EcoLightningStrikeStamp> scheduleOut);

    private int PollLiveThunderstormStrikesCore(
        int centerSubX,
        int centerSubZ,
        int cellRadius,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        List<EcoLightningStrikeEvent> eventsOut,
        bool narrowToSubDayBlocks,
        CellDaySchedulePopulator populateCellDaySchedule)
    {
        if (eventsOut is null) throw new ArgumentNullException(nameof(eventsOut));
        if (windowEnd <= windowStart || cellRadius < 0)
            return 0;

        long firstDay = windowStart.Days().FloorToLong();
        long lastDay = windowEnd.Days().FloorToLong();
        if (windowEnd == WorldTimeSeconds.FromDays(Fraction.Of(lastDay)))
            lastDay--;
        if (lastDay < firstDay)
            return 0;

        Fraction blockSec = LightningBlockDuration.Seconds();
        List<EcoLightningStrikeStamp> schedule = _lightningScheduleScratch.Value!;
        int emitted = 0;

        for (long dayIndex = firstDay; dayIndex <= lastDay; dayIndex++)
        {
            WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(Fraction.Of(dayIndex));
            int firstBlock = 0;
            int lastBlock = LightningBlocksPerDay - 1;
            if (narrowToSubDayBlocks)
            {
                WorldTimeSeconds dayEnd = dayStart + SecondsPerDay;
                WorldTimeSeconds segStart = windowStart > dayStart ? windowStart : dayStart;
                WorldTimeSeconds segEnd = windowEnd < dayEnd ? windowEnd : dayEnd;
                if (segEnd <= segStart)
                    continue;
                firstBlock = Math.Clamp(((segStart - dayStart).Seconds() / blockSec).FloorToInt(), 0, LightningBlocksPerDay - 1);
                lastBlock = Math.Clamp((((segEnd - dayStart).Seconds() - Fraction.Of(1e-6)) / blockSec).FloorToInt(), 0, LightningBlocksPerDay - 1);
                if (lastBlock < firstBlock)
                    continue;
            }

            for (int dz = -cellRadius; dz <= cellRadius; dz++)
            {
                int sz = centerSubZ + dz;
                for (int dx = -cellRadius; dx <= cellRadius; dx++)
                {
                    int sx = centerSubX + dx;
                    if (!_cells.TryGetValue((sx, sz), out EcohydrologySubCellState? cell))
                        continue;

                    schedule.Clear();
                    bool anyTreeStruck = false;
                    lock (cell)
                    {
                        if (cell.IsCompacted
                            || !_cells.TryGetValue((sx, sz), out EcohydrologySubCellState? cur)
                            || !ReferenceEquals(cur, cell))
                        {
                            continue;
                        }

                        EcoSiteCondition site = cell.CoreSiteCondition;
                        if (populateCellDaySchedule(sx, sz, dayIndex, dayStart, firstBlock, lastBlock, in site, schedule) == 0)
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
                                cell, _worldSeed, st.WorldTime, st.StrikeHash, st.PeakCurrentKiloAmps);
                            if (ev.HitTreeStableId != 0)
                            {
                                if (st.WorldTime > cell.LastUpdatedWorldTimeSeconds
                                    && (!cell.ImmediateStampWatermark.HasValue || st.WorldTime > cell.ImmediateStampWatermark.Value))
                                {
                                    cell.ImmediateStampWatermark = st.WorldTime;
                                }
                                RecordLightningStrikeStamp(sx, sz, st);
                                anyTreeStruck = true;
                            }
                            eventsOut.Add(ev);
                            emitted++;
                        }
                    }

                    if (anyTreeStruck)
                        Interlocked.Increment(ref _globalCellFeatureRevision);
                }
            }
        }

        if (emitted > 1)
            eventsOut.Sort(eventsOut.Count - emitted, emitted, StrikeEventComparer);

        return emitted;
    }

    /// <summary>
    /// Shared Gardiner (2000) 1st-power H overturning threshold for a standing dead snag with
    /// progressive root-collar rot weakening (1:1 parity between 300-year spin-up and live windstorms).
    /// </summary>
    public static SpeedMps ComputeSnagCriticalWindSpeedMps(
        Meter dbhMeters,
        Meter heightMeters,
        PlantGuild guild,
        WorldYears yearsSinceDeath,
        WorldYears maxSnagLifeYears,
        Fraction rootAnchorageFrac)
    {
        ref readonly EcoGuildSpec sp = ref EcoGuildCatalog.Specs[(int)guild];
        Fraction dVal = Fraction.Max(Fraction.Of(0.05), dbhMeters.Meters());
        Fraction d075 = (dVal * dVal.Sqrt()).Sqrt();
        AreaM2 refLiveLeafArea = AreaM2.SquareMeters(sp.LeafAlpha * dVal * d075);
        Meter effHeight = Meter.Max(Meter.Create(1.4), heightMeters);
        AreaM2 stemDragArea = (dbhMeters * effHeight) * Fraction.Of(4.0);
        AreaM2 effDragArea = AreaM2.Max(AreaM2.SquareMeters(12.0), stemDragArea + refLiveLeafArea * Fraction.Of(0.22));

        WorldYears rotTauYears = WorldYears.Max(WorldYears.Years(3.0), maxSnagLifeYears * Fraction.Of(0.42));
        Fraction rotFactor = (-(yearsSinceDeath / rotTauYears)).Exp();
        Fraction sapwoodFactor = Fraction.Of(0.35) + Fraction.Of(0.65) * rotFactor;
        Fraction snagAnch = Fraction.Max(Fraction.Of(0.01), rootAnchorageFrac * rotFactor * sapwoodFactor);

        Fraction dRatio = dbhMeters / WindthrowRefDbhMeters;
        Fraction hRatio = effHeight / WindthrowRefHeightMeters;
        Fraction aRatio = Fraction.Max(Fraction.Of(0.05), effDragArea / WindthrowRefLeafAreaM2);
        Fraction uCritRatioSq = (snagAnch * dRatio * dRatio * dRatio) / (hRatio * aRatio);
        return SpeedMps.Max(SnagMinCritSpeedMps, WindthrowRefSpeedMps * uCritRatioSq.Sqrt());
    }

    /// <summary>
    /// Shared deterministic Gardiner (2000) snag-toppling test used in both 300-year spin-up and live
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
        Fraction rootAnchorageFrac,
        SpeedMps gustSpeedMps,
        WorldYears dtYears)
    {
        if (yearsSinceDeath >= maxSnagLifeYears)
            return true;

        SpeedMps uCrit = ComputeSnagCriticalWindSpeedMps(
            dbhMeters, heightMeters, guild, yearsSinceDeath, maxSnagLifeYears, rootAnchorageFrac);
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

    private static AngleRad ComputeBiasedFallYawRadians(
        ulong stableId,
        ulong eventSeed,
        ulong salt,
        Fraction isotropicFrac,
        AngleRad scatterRadians,
        AngleRad biasYawRadians)
    {
        ulong h = EcoDeterministicHash.FastMix(stableId ^ eventSeed ^ salt);
        Fraction uMode = EcoDeterministicHash.Low24ToFraction(h);
        if (uMode < isotropicFrac)
            return AngleRad.TwoPi * EcoDeterministicHash.Low24ToFraction(h >> 24);

        Fraction uSigned = EcoDeterministicHash.Low24ToFraction(h >> 24) * Fraction.Of(2.0) - Fraction.One;
        return biasYawRadians + scatterRadians * uSigned;
    }

    /// <summary>
    /// Computes deterministic fallen-log azimuth for windthrow:
    /// 75% wind-biased with realistic ±70° canopy-turbulence/terrain scatter and 25% isotropic slope/lean overturning [D].
    /// </summary>
    public static AngleRad ComputeWindthrowFallYawRadians(
        ulong treeStableId,
        ulong eventSeed,
        AngleRad windYawRadians)
        => ComputeBiasedFallYawRadians(
            treeStableId, eventSeed, 0x41AD7A01UL, WindthrowIsotropicSlopeFrac, WindthrowTurbulenceScatterRad, windYawRadians);

    /// <summary>
    /// Computes deterministic fallen-log azimuth for explosive lightning shatter:
    /// isotropic 360° dispersion driven by cambial blast and structural trunk lean [D].
    /// </summary>
    public static AngleRad ComputeLightningFallYawRadians(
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
    public static AngleRad ComputeSnagFallYawRadians(
        ulong snagStableId,
        ulong eventSeed,
        AngleRad prevailingWindYawRadians)
        => ComputeBiasedFallYawRadians(
            snagStableId, eventSeed, 0x5A6FA110UL, SnagIsotropicDispersionFrac, SnagWindScatterRad, prevailingWindYawRadians);

    /// <summary>Constructs a full-length bleached <see cref="EcoFallenLogSource.SnagFall"/> log from a toppled snag.</summary>
    public static EcoFallenLog CreateSnagFallLog(
        ulong snagStableId,
        PlantGuild guild,
        Meter xMeters,
        Meter zMeters,
        Meter dbhMeters,
        Meter heightMeters,
        MassKg woodyBiomassKg,
        AngleRad prevailingWindYawRadians,
        ulong eventSeed = 0UL)
    {
        var log = new EcoFallenLog
        {
            StableId = EcoDeterministicHash.FastMix(snagStableId ^ 0xF00D0002UL),
            SourceTreeStableId = snagStableId,
            XMeters = xMeters,
            ZMeters = zMeters,
            LengthMeters = heightMeters * Fraction.Of(0.92),
            RadiusMeters = dbhMeters * Fraction.Of(0.48),
            FallYawRadians = ComputeSnagFallYawRadians(snagStableId, eventSeed, prevailingWindYawRadians),
            DryFuelKg = woodyBiomassKg * Fraction.Of(0.80),
            DampFuelKg = MassKg.Zero,
            DecayFrac = Fraction.Of(40.0 / 255.0),
            WoodMoistureFrac = SeasonedSnagMoistureFrac,
            Guild = guild,
            Source = EcoFallenLogSource.SnagFall,
            DamageFlags = 0,
        };
        RebalanceLogFuelFromMoisture(ref log);
        return log;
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
        AreaM2 crossSec = (radiusMeters * radiusMeters) * AngleRad.Pi.Radians();
        VolumeM3 vol = crossSec * lengthMeters;
        Fraction soundFrac = Fraction.Max(Fraction.Of(0.15), Fraction.One - Fraction.Of(0.65) * decayFrac.Limit01());
        MassKg totalKg = MassKg.Max(
            MassKg.Kg(Fraction.Of(0.08)),
            (vol * WoodDryDensityKgPerM3) * soundFrac);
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
        AngleRad yawRadians,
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
            YawRadians = yawRadians,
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
    /// Shared Harmon et al. (1986) radius-scaled stick rot (<c>tau = 6-12 yr</c>) used in both
    /// 300-year spin-up and live daily stepping. Returns <c>false</c> when pruned at <c>DecayFrac &gt;= 0.80</c>.
    /// </summary>
    public static bool TryAdvanceStickDecay(ref EcoStick stick, WorldYears dtYears)
    {
        if (dtYears <= WorldYears.Zero)
            return stick.DecayFrac < DeadwoodPruneDecayFrac;

        Fraction radiusNorm = ((stick.RadiusMeters - StickMinRadiusMeters) / Meter.Create(0.040)).Limit01();
        WorldYears tauYears = WorldYears.Years(Fraction.Of(6.0) + Fraction.Of(6.0) * radiusNorm);
        Fraction decayStep = Fraction.One - (-(dtYears / tauYears)).Exp();
        Fraction oldDecay = stick.DecayFrac.Limit01();
        Fraction nextDecay = oldDecay + (Fraction.One - oldDecay) * decayStep;
        if (nextDecay >= DeadwoodPruneDecayFrac)
            return false;

        stick.DecayFrac = nextDecay;
        ComputeStickFuelMass(stick.LengthMeters, stick.RadiusMeters, stick.DecayFrac, stick.WoodMoistureFrac, out stick.DryFuelKg, out stick.DampFuelKg);
        return true;
    }

    /// <summary>USFS National Fire Danger Rating System dead-fuel equilibrium moisture content (Simard 1968; Fosberg 1970; Nelson 2000).</summary>
    public static Fraction ComputeDeadFuelEquilibriumMoistureFrac(TempC airTempC, Fraction relativeHumidityFrac)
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
    /// Nelson (2000) / Fosberg (1970) 1-10 h dead-fuel stick moisture dynamics driven by rainfall,
    /// ground snowpack, soil capillary wetness, relative humidity, solar irradiance, and sub-canopy wind.
    /// </summary>
    public static void UpdateStickMoisture(
        ref EcoStick stick,
        in EcoMetTick dailyMet,
        Fraction canopyTransmittanceFrac,
        Fraction subCanopyWindAttenuationFrac,
        Fraction soilSaturationFrac,
        Meter groundSweMeters)
    {
        Fraction dtDays = dailyMet.DurationSeconds / SecondsPerDay;
        if (dtDays <= Fraction.Zero)
            return;

        Fraction eqMoistureTarget = ComputeDeadFuelEquilibriumMoistureFrac(dailyMet.AirTempC, dailyMet.RelativeHumidityFrac);

        // Ground-contact capillary wicking from wet soil & snowpack burial
        if (soilSaturationFrac > Fraction.Of(0.55))
        {
            Fraction wetExcess = ((soilSaturationFrac - Fraction.Of(0.55)) / Fraction.Of(0.45)).Limit01();
            eqMoistureTarget = eqMoistureTarget + Fraction.Of(0.35) * wetExcess;
        }
        if (groundSweMeters > SnowCoverThresholdMeters)
            eqMoistureTarget = Fraction.Max(eqMoistureTarget, Fraction.Of(0.55));

        // Direct wetting from rainfall
        Fraction rainWet = (dailyMet.RainDepthMeters / StickRainSatDepthMeters).Limit01() * Fraction.Of(0.45);
        Fraction wettedMoisture = Fraction.Min(Fraction.Of(0.95), stick.WoodMoistureFrac + rainWet);

        // Radiative + aerodynamic drying rate (1-h thin twigs dry faster than 10-h thick branches)
        Fraction dryRatePerDay;
        if (dailyMet.AirTempC > FreezingTempC && groundSweMeters <= SnowCoverThresholdMeters)
        {
            IrradianceWPerM2 groundSolar = dailyMet.SolarOpenWPerM2 * canopyTransmittanceFrac;
            SpeedMps subCanopyWind = dailyMet.OpenWindSpeedMps * subCanopyWindAttenuationFrac;
            Fraction radiusScale = StickRefRadiusMeters / Meter.Max(StickMinRadiusMeters, stick.RadiusMeters);
            dryRatePerDay = ((Fraction.Of(0.55) + Fraction.Of(0.0035) * groundSolar.WPerM2() + Fraction.Of(0.18) * subCanopyWind.Mps()) * radiusScale)
                .LimitTo(Fraction.Of(0.15), Fraction.Of(3.2));
        }
        else
        {
            dryRatePerDay = Fraction.Of(0.08);
        }

        Fraction nextMoisture = (eqMoistureTarget + (wettedMoisture - eqMoistureTarget) * (-dryRatePerDay * dtDays).Exp())
            .LimitTo(Fraction.Of(0.03), Fraction.Of(0.95));
        stick.WoodMoistureFrac = nextMoisture;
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
        Fraction soilSaturationFrac,
        EcoStick[] targetBuffer,
        ref int stickCount,
        int maxCapacity,
        int stickCountOverride = 4,
        Fraction? initialMoistureOverride = null)
    {
        Fraction cosYaw = log.FallYawRadians.Cos();
        Fraction sinYaw = log.FallYawRadians.Sin();
        Fraction baseMoist = initialMoistureOverride
            ?? (Fraction.Of(0.16) + Fraction.Of(0.28) * soilSaturationFrac.Limit01()).LimitTo(Fraction.Of(0.10), Fraction.Of(0.55));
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
                yawRadians: yaw,
                lengthMeters: len,
                radiusMeters: rad,
                decayFrac: Fraction.Min(Fraction.Of(0.35), log.DecayFrac),
                woodMoistureFrac: baseMoist);
        }
    }

    /// <summary>
    /// Shared Poisson-thinning canopy/snag branch shedding law driven by wind gusts, heavy wet canopy snow
    /// load, and natural self-pruning (step-size invariant across 5-year spin-up and 1-day live steps).
    /// </summary>
    public static void AppendShedCanopySticks(
        ulong worldSeed,
        ulong parentStableId,
        long periodKey,
        bool isSnag,
        PlantGuild guild,
        Meter parentXMeters,
        Meter parentZMeters,
        Meter crownRadiusMeters,
        SpeedMps gustWindMps,
        AngleRad windYawRadians,
        Meter canopySnowSweMeters,
        Fraction soilSaturationFrac,
        WorldYears dtYears,
        EcoStick[] targetBuffer,
        ref int stickCount,
        int maxCapacity,
        Fraction? windStormDutyFrac = null,
        Fraction? snowLoadDutyFrac = null)
    {
        if (dtYears <= WorldYears.Zero || stickCount >= maxCapacity)
            return;

        Fraction guildRatePerYear = isSnag
            ? Fraction.Of(0.26)
            : (guild == PlantGuild.QuakingAspen ? Fraction.Of(0.07) : Fraction.Of(0.11));

        Fraction windDuty = (windStormDutyFrac ?? Fraction.One).Limit01();
        Fraction snowDuty = (snowLoadDutyFrac ?? Fraction.One).Limit01();

        Fraction windExcessBoost = Fraction.Zero;
        if (gustWindMps > StickShedWindThresholdMps)
        {
            Fraction excess = (gustWindMps - StickShedWindThresholdMps) / StickShedWindScaleMps;
            windExcessBoost = excess * excess;
        }
        Fraction windBoost = Fraction.One + windDuty * windExcessBoost;
        Fraction snowBoost = Fraction.One + snowDuty * Fraction.Of(40.0) * canopySnowSweMeters.Meters();
        Fraction expectedSticks = guildRatePerYear * windBoost * snowBoost * dtYears.Years();
        if (expectedSticks <= Fraction.Zero)
            return;

        const int MaxShedPerCall = 4;
        Fraction accumExp = Fraction.Zero;
        Fraction initDecay = isSnag ? Fraction.Of(0.20) : Fraction.Of(0.04);
        Fraction initMoist = (Fraction.Of(0.14) + Fraction.Of(0.30) * soilSaturationFrac.Limit01())
            .LimitTo(Fraction.Of(0.08), Fraction.Of(0.55));
        Meter minRadiusBase = Meter.Max(Meter.Create(0.6), crownRadiusMeters);

        for (int k = 0; k < MaxShedPerCall && stickCount < maxCapacity; k++)
        {
            ulong h0 = EcoDeterministicHash.Hash5(
                worldSeed ^ 0x571C0002UL, (long)parentStableId, periodKey, (isSnag ? 1L : 0L) | ((long)k << 1), 0L);
            Fraction uArr = Fraction.Max(Fraction.Of(1e-9), EcoDeterministicHash.Low24ToFraction(h0));
            accumExp = accumExp - uArr.Log();
            if (accumExp >= expectedSticks)
                break;

            ulong h1 = EcoDeterministicHash.FastMix(h0 ^ 0x77AA55CCUL);
            AngleRad theta = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(h0, 24);
            Meter radius = minRadiusBase * (Fraction.Of(0.35) + EcoDeterministicHash.Slice16ToFraction(h0, 40));
            Meter downwindDrift = Meter.Create(0.45) * EcoDeterministicHash.Slice16ToFraction(h1, 0);

            Meter sx = parentXMeters + radius * theta.Cos() + downwindDrift * windYawRadians.Cos();
            Meter sz = parentZMeters + radius * theta.Sin() + downwindDrift * windYawRadians.Sin();
            AngleRad yaw = AngleRad.TwoPi * EcoDeterministicHash.Slice16ToFraction(h1, 16);
            Meter len = Meter.Create(0.40) + Meter.Create(1.40) * EcoDeterministicHash.Slice16ToFraction(h1, 32);
            Meter rad = Meter.Create(0.015) + Meter.Create(0.040) * EcoDeterministicHash.Slice16ToFraction(h1, 48);

            targetBuffer[stickCount++] = CreateStickRecord(
                stableId: EcoDeterministicHash.FastMix(h1 ^ 0x571C7777UL),
                guild: guild,
                xMeters: sx,
                zMeters: sz,
                yawRadians: yaw,
                lengthMeters: len,
                radiusMeters: rad,
                decayFrac: initDecay,
                woodMoistureFrac: initMoist);
        }
    }
}
