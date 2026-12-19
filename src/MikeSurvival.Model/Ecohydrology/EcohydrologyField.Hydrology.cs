using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

public sealed partial class EcohydrologyField
{
    private static readonly VolumetricLatentHeatJPerM3 VolumetricWaterLatentHeatJPerM3 = VolumetricLatentHeatJPerM3.JPerM3(2.45e9);
    private static readonly Fraction KappaVonKarman = Fraction.Of(0.41);
    private static readonly SnowMeltTempFactorMpsPerC DailyCanopyHockTempFactor = SnowMeltTempFactorMpsPerC.FromMmPerDayPerC(1.8);
    private static readonly SnowMeltRadFactorMpsPerCWm2 DailyCanopyHockRadFactor = SnowMeltRadFactorMpsPerCWm2.FromMmPerDayPerCWm2(0.028);
    private static readonly SnowMeltTempFactorMpsPerC SubDailyCanopyLongwaveMeltOffset = SnowMeltTempFactorMpsPerC.FromMmPerDayPerC(0.14);
    private static readonly SnowMeltTempFactorMpsPerC CanopySnowDripTempFactor = SnowMeltTempFactorMpsPerC.FromMmPerDayPerC(2.2);
    private static readonly SnowMeltRadFactorMpsPerCWm2 CanopySnowDripRadFactor = SnowMeltRadFactorMpsPerCWm2.FromMmPerDayPerCWm2(0.018);
    private static readonly Meter SnowCoverThresholdMeters = Meter.Create(0.02);
    private static readonly Meter TranspSnowThresholdMeters = Meter.Create(0.02);
    private static readonly Meter BareSoilMinRegolithMeters = Meter.Create(0.02);
    private static readonly Meter RainResetThresholdMeters = Meter.Create(0.001);
    private static readonly Meter TinyStorageMeters = Meter.Create(1e-6);
    private static readonly Meter UpperSoilEvapDepthMeters = Meter.Create(0.25);
    private static readonly SpeedMps FreeConvectionWindFloorMps = SpeedMps.Mps(Fraction.Of(0.25));
    private static readonly SpeedMps SublimationWindFloorMps = SpeedMps.Mps(Fraction.Of(0.30));
    private static readonly ConductanceMps MinStomatalConductanceMps = ConductanceMps.Mps(1e-7);
    private static readonly ConductanceMps ActiveConductanceFloorMps = ConductanceMps.Mps(1e-8);
    private static readonly IrradianceWPerM2 MinTranspSolarWPerM2 = IrradianceWPerM2.WPerM2(1.0);
    private static readonly PressureKpa MinVpdForEtKpa = PressureKpa.Kpa(0.01);
    private static readonly PressureKpa MaxRootCohesionKpa = PressureKpa.Kpa(20.0);
    private static readonly PressureKpa BankErodibilityRefKpa = PressureKpa.Kpa(4.0);
    private static readonly Fraction BankCriticalShearBonusFrac = Fraction.Of(0.0035); // 3.5 Pa / kPa -> 0.0035 kPa / kPa
    private static readonly PressureKpa BankOverburdenRefKpa = PressureKpa.Kpa(18.8); // rho_b * g * H_bank
    private static readonly Fraction TanBankMin = AngleRad.Degrees(Fraction.Of(32.0)).Tan();
    private static readonly Fraction TanBankMax = AngleRad.Degrees(Fraction.Of(52.0)).Tan();
    private static readonly Fraction TwoThirds = Fraction.Of(2.0) / Fraction.Of(3.0);
    private static readonly Fraction StumpSlashLitterLaiPerStump = Fraction.Of(0.03); // Residual felling slash litter equivalent per stump [D]

    // -------------------------------------------------------------------------
    // Pure Static Two-Way Ecohydrology Physics & Coupling Laws
    // -------------------------------------------------------------------------

    /// <summary>Recomputes exact cell-aggregated LAI, heights, stems/ha, transmittances, and Wu root cohesion from organisms.</summary>
    public static void RecomputeAggregates(EcohydrologySubCellState cell)
    {
        Span<AreaM2> guildLeafArea = stackalloc AreaM2[EcohydrologySubCellState.GuildCount];
        Span<Meter> guildHeightSum = stackalloc Meter[EcohydrologySubCellState.GuildCount];
        Span<int> liveCounts = stackalloc int[EcohydrologySubCellState.GuildCount];

        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            guildLeafArea[g] = AreaM2.Zero;
            guildHeightSum[g] = Meter.Zero;
            liveCounts[g] = 0;
            cell.GuildPeakLai[g] = LeafAreaIndex.Zero;
            cell.GuildMeanHeightMeters[g] = Meter.Zero;
            cell.GuildStemsPerHa[g] = StemsPerHectare.Zero;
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
                cell.GuildMeanHeightMeters[g] = guildHeightSum[g] / Fraction.Of(liveCounts[g]);
                cell.GuildStemsPerHa[g] = StemsPerHectare.FromCountInArea(liveCounts[g], EcohydrologySubCellState.CellAreaM2);
            }
        }

        RefreshScalarsFromPeaks(cell);
    }

    /// <summary>
    /// Refreshes phenology-weighted LAI, Beer-Lambert transmittances, sub-canopy wind attenuation,
    /// aerodynamic conductance roughness factors, snow interception capacity, and Wu root cohesion
    /// from per-guild peaks, grass biomass, and decaying stumps.
    /// </summary>
    public static void RefreshScalarsFromPeaks(EcohydrologySubCellState cell)
    {
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        // Continuous MeadowGrass pool
        LeafAreaIndex grassLiveLai = LeafAreaIndex.Min(
            specs[(int)PlantGuild.MeadowGrass].MaxLaiCap,
            cell.GrassLiveBiomassKgPerM2 * GrassSla);
        cell.GuildPeakLai[(int)PlantGuild.MeadowGrass] = grassLiveLai;
        cell.GuildMeanHeightMeters[(int)PlantGuild.MeadowGrass] = grassLiveLai > LeafAreaIndex.Of(0.01)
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
        Meter maxWoodyHeightMeters = Meter.Create(0.5);

        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec sp = ref specs[g];
            if (g < 5 && cell.GuildMeanHeightMeters[g] > maxWoodyHeightMeters)
                maxWoodyHeightMeters = cell.GuildMeanHeightMeters[g];

            LeafAreaIndex peak = LeafAreaIndex.Min(sp.MaxLaiCap, cell.GuildPeakLai[g]);
            cell.GuildPeakLai[g] = peak;
            LeafAreaIndex winterLai = peak * sp.WinterBranchRatio;
            if (g < 5)
            {
                woodyWinter = woodyWinter + winterLai;
                snowCapBase = snowCapBase + sp.SnowLoadBarSMeters * winterLai.Index();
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

            cell.GuildWindConductanceFactor[g] = ComputeAerodynamicConductanceFactor(
                Meter.Max(Meter.Create(0.25), cell.GuildMeanHeightMeters[g]));

            if (peak > TinyLai)
            {
                Fraction rootAreaSat = peak / (peak + sp.CohesionLaiHalf);
                rootCohesionVal = rootCohesionVal + sp.MaxRootCohesionKpa.Kpa() * rootAreaSat;
                Meter effectiveGuildRootDepth = Meter.Min(sp.MaxRootDepthMeters, cell.RegolithDepthMeters);
                rootDepthNum = rootDepthNum + effectiveGuildRootDepth.Meters() * peak.Index();
                rootDepthDen = rootDepthDen + peak.Index();
            }
        }

        cell.SumKLai = optDepth;
        cell.TotalWoodyWinterLai = woodyWinter;
        cell.SnowCapBaseImaxMeters = snowCapBase;
        cell.SnowCpFactor = woodyWinter > TinyLai
            ? Fraction.One - (Fraction.Of(-0.42) * woodyWinter.Index()).Exp()
            : Fraction.Zero;
        cell.SubCanopyWindAttenuationFrac = RockiesWindField.ComputeCanopyWindAttenuation(woodyLive);
        cell.CanopyWetWindConductanceFactor = ComputeAerodynamicConductanceFactor(
            woodyLive > LeafAreaIndex.Of(0.1) ? maxWoodyHeightMeters : Meter.Create(0.4));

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
        cell.CanopyTransmittanceFrac = (-optDepth).Exp();
        cell.WoodyTransmittanceFrac = (-woodyOptDepth).Exp();
        cell.RootCohesionKpa = PressureKpa.Kpa(rootCohesionVal).LimitTo(PressureKpa.Zero, MaxRootCohesionKpa);
        cell.EffectiveRootDepthMeters = rootDepthDen > Fraction.Of(1e-6)
            ? Meter.Meters(rootDepthNum / rootDepthDen)
            : Meter.Zero;

        Fraction tanEff = (TanBankMin + cell.RootCohesionKpa / BankOverburdenRefKpa).LimitTo(TanBankMin, TanBankMax);
        cell.EffectiveBankAngleRadians = AngleRad.Atan2(tanEff, Fraction.One);
    }

    /// <summary>Fluvial bank erodibility reduction factor K_s,eff / K_s = 1 / (1 + c_r / 4 kPa).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction ComputeBankErodibilityFactor(PressureKpa rootCohesionKpa) =>
        Fraction.One / (Fraction.One + rootCohesionKpa / BankErodibilityRefKpa);

    /// <summary>Added critical bank shear stress Delta tau_c = 0.0035 * c_r (3.5 Pa per kPa root cohesion).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureKpa ComputeBankCriticalShearBonusKpa(PressureKpa rootCohesionKpa) =>
        rootCohesionKpa * BankCriticalShearBonusFrac;

    /// <summary>Beer-Lambert shaded Hock (1999) sub-canopy snowmelt depth over <paramref name="dt"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter ComputeSubCanopyHockMeltDepthMeters(
        Meter groundSweMeters,
        TempC airTempC,
        IrradianceWPerM2 openSolarWPerM2,
        Fraction canopyTransmittanceFrac,
        WorldSeconds dt)
    {
        if (groundSweMeters.Meters() <= Fraction.Zero || airTempC <= FreezingTempC)
            return Meter.Zero;

        Fraction transmittanceFrac = canopyTransmittanceFrac.Limit01();
        IrradianceWPerM2 groundSolar = openSolarWPerM2 * transmittanceFrac;
        SnowMeltTempFactorMpsPerC meltFactor;
        if (dt >= SecondsPerDay)
        {
            Fraction longwaveFactor = Fraction.One + Fraction.Of(0.08) * (Fraction.One - transmittanceFrac);
            meltFactor = DailyCanopyHockTempFactor * longwaveFactor + DailyCanopyHockRadFactor * groundSolar;
        }
        else
        {
            SnowMeltTempFactorMpsPerC longwaveOffset = SubDailyCanopyLongwaveMeltOffset * (Fraction.One - transmittanceFrac);
            meltFactor = UnifiedWatershedConstants.HockTempFactorMpsPerC
                + longwaveOffset
                + UnifiedWatershedConstants.HockRadFactorMpsPerCWm2 * groundSolar;
        }

        TempDeltaC aboveFreezingC = TempDeltaC.DeltaC(airTempC - FreezingTempC);
        Meter potentialMelt = (meltFactor * aboveFreezingC) * dt;
        return Meter.Min(groundSweMeters, potentialMelt);
    }

    /// <summary>Convenience wrapper building <see cref="CanopyWeatherTickCache"/> and executing one fast canopy-hydrology step.</summary>
    public static void StepFastHydrology(
        EcohydrologySubCellState cell,
        in EcoSiteCondition site,
        in EcoMetTick met,
        ref EcoWaterEnergyAudit audit,
        bool groundwaterBuffered = false)
    {
        var weatherCache = new CanopyWeatherTickCache(in met);
        StepFastHydrologyFrame(cell, in site, in weatherCache, ref audit, groundwaterBuffered);
    }

    /// <summary>
    /// Advances fast canopy-hydrology and soil water balance by one canonical tick using a shared
    /// <see cref="CanopyWeatherTickCache"/>. Guarantees machine-precision water mass conservation and exact
    /// radiative energy closure (<c>sum(R_n,g) + R_n,soil == R_n,tot</c>).
    /// </summary>
    public static void StepFastHydrologyFrame(
        EcohydrologySubCellState cell,
        in EcoSiteCondition site,
        in CanopyWeatherTickCache weatherCache,
        ref EcoWaterEnergyAudit audit,
        bool groundwaterBuffered = false)
    {
        ref readonly EcoMetTick met = ref weatherCache.Met;
        WorldSeconds dt = met.DurationSeconds;
        if (dt.Seconds() <= Fraction.Zero)
            return;
        Fraction dtDays = dt / SecondsPerDay;
        Fraction transmittanceFrac = cell.CanopyTransmittanceFrac;
        LeafAreaIndex totalLai = cell.TotalLiveLai;

        audit.PrecipTotalMeters = audit.PrecipTotalMeters + met.RainDepthMeters + met.SnowSweDepthMeters;

        // 1. Rain interception (Rutter et al. 1971; Wigmosta et al. 1994), shedding excess when canopy capacity drops.
        Meter maxCanopyLiquidMeters = RainCapPerLaiMeters * totalLai.Index();
        Meter rainThru = met.RainDepthMeters;
        if (cell.CanopyLiquidWaterMeters.Meters() > Fraction.Zero)
        {
            if (maxCanopyLiquidMeters <= TinyStorageMeters)
            {
                rainThru = rainThru + cell.CanopyLiquidWaterMeters;
                cell.CanopyLiquidWaterMeters = Meter.Zero;
            }
            else if (cell.CanopyLiquidWaterMeters.Meters() > maxCanopyLiquidMeters.Meters())
            {
                Meter excessCanopyLiquid = cell.CanopyLiquidWaterMeters - maxCanopyLiquidMeters;
                rainThru = rainThru + excessCanopyLiquid;
                cell.CanopyLiquidWaterMeters = maxCanopyLiquidMeters;
            }
        }
        if (met.RainDepthMeters.Meters() > Fraction.Zero
            && maxCanopyLiquidMeters > TinyStorageMeters
            && maxCanopyLiquidMeters.Meters() > cell.CanopyLiquidWaterMeters.Meters())
        {
            Meter rainInt = Meter.Min(
                met.RainDepthMeters * (Fraction.One - transmittanceFrac),
                maxCanopyLiquidMeters - cell.CanopyLiquidWaterMeters);
            cell.CanopyLiquidWaterMeters = cell.CanopyLiquidWaterMeters + rainInt;
            rainThru = rainThru - rainInt;
        }

        // 2. Snow interception, sublimation & unloading (Hedstrom & Pomeroy 1998; Pomeroy 1998),
        //    shedding excess when canopy snow capacity drops.
        Meter maxCanopySnowMeters = cell.TotalWoodyWinterLai > TinyLai
            ? cell.SnowCapBaseImaxMeters * weatherCache.FreshSnowDensityFactor
            : Meter.Zero;
        Meter snowThru = met.SnowSweDepthMeters;
        if (cell.CanopySnowSweMeters.Meters() > Fraction.Zero)
        {
            if (maxCanopySnowMeters <= TinyStorageMeters)
            {
                snowThru = snowThru + cell.CanopySnowSweMeters;
                cell.CanopySnowSweMeters = Meter.Zero;
            }
            else if (cell.CanopySnowSweMeters.Meters() > maxCanopySnowMeters.Meters())
            {
                Meter excessCanopySnow = cell.CanopySnowSweMeters - maxCanopySnowMeters;
                snowThru = snowThru + excessCanopySnow;
                cell.CanopySnowSweMeters = maxCanopySnowMeters;
            }
        }
        if (met.SnowSweDepthMeters.Meters() > Fraction.Zero
            && maxCanopySnowMeters > TinyStorageMeters
            && maxCanopySnowMeters.Meters() > cell.CanopySnowSweMeters.Meters())
        {
            Fraction expCapture = Fraction.One - (-(met.SnowSweDepthMeters / maxCanopySnowMeters)).Exp();
            Meter potInt = (maxCanopySnowMeters - cell.CanopySnowSweMeters) * (cell.SnowCpFactor * expCapture);
            Meter snowInt = potInt.LimitTo(Meter.Zero, met.SnowSweDepthMeters);
            cell.CanopySnowSweMeters = cell.CanopySnowSweMeters + snowInt;
            snowThru = snowThru - snowInt;
        }

        if (cell.CanopySnowSweMeters.Meters() > Fraction.Zero)
        {
            Fraction exposure = maxCanopySnowMeters > TinyStorageMeters
                ? (cell.CanopySnowSweMeters / maxCanopySnowMeters).LimitTo(Fraction.Of(0.05), Fraction.One)
                : Fraction.One;
            SpeedMps sublWind = SpeedMps.Max(SublimationWindFloorMps, met.OpenWindSpeedMps);
            SpeedMps sublRate = SpeedMps.Mps(
                Fraction.Of(1.15e-8) * sublWind.Mps() * (Fraction.Of(0.35) + Fraction.Of(1.8) * met.VpdKpa.Kpa()) * exposure);
            Meter dSubl = Meter.Min(cell.CanopySnowSweMeters, sublRate * dt);
            cell.CanopySnowSweMeters = Meter.Max(Meter.Zero, cell.CanopySnowSweMeters - dSubl);
            audit.CanopySublMeters = audit.CanopySublMeters + dSubl;
        }

        if (cell.CanopySnowSweMeters.Meters() > Fraction.Zero)
        {
            if (met.AirTempC <= FreezingTempC)
            {
                Meter unloadM = Meter.Min(cell.CanopySnowSweMeters, cell.CanopySnowSweMeters * weatherCache.BaseSnowUnloadFrac);
                cell.CanopySnowSweMeters = Meter.Max(Meter.Zero, cell.CanopySnowSweMeters - unloadM);
                snowThru = snowThru + unloadM;
            }
            else
            {
                SnowMeltTempFactorMpsPerC dripFactor = CanopySnowDripTempFactor + CanopySnowDripRadFactor * met.SolarOpenWPerM2;
                Meter meltPot = (dripFactor * TempDeltaC.DeltaC(met.AirTempC - FreezingTempC)) * dt;
                Meter drip = Meter.Min(cell.CanopySnowSweMeters, meltPot);
                cell.CanopySnowSweMeters = Meter.Max(Meter.Zero, cell.CanopySnowSweMeters - drip);
                rainThru = rainThru + drip;
            }
        }

        // 3. Ground snowpack accumulation, sublimation & Beer-Lambert shaded Hock (1999) snowmelt
        cell.GroundSweMeters = cell.GroundSweMeters + snowThru;
        SpeedMps subCanopyWind = met.OpenWindSpeedMps * cell.SubCanopyWindAttenuationFrac;
        IrradianceWPerM2 groundSolar = met.SolarOpenWPerM2 * transmittanceFrac;

        if (cell.GroundSweMeters.Meters() > Fraction.Zero && met.AirTempC <= FreezingTempC)
        {
            SpeedMps groundSublRate = SpeedMps.Mps(Fraction.Of(2.4e-9) * subCanopyWind.Mps() * (Fraction.Of(0.2) + met.VpdKpa.Kpa()));
            Meter groundSubl = Meter.Min(cell.GroundSweMeters, groundSublRate * dt);
            cell.GroundSweMeters = Meter.Max(Meter.Zero, cell.GroundSweMeters - groundSubl);
            audit.SnowSublMeters = audit.SnowSublMeters + groundSubl;
        }

        Meter groundMelt = ComputeSubCanopyHockMeltDepthMeters(cell.GroundSweMeters, met.AirTempC, met.SolarOpenWPerM2, transmittanceFrac, dt);
        if (groundMelt.Meters() > Fraction.Zero)
        {
            cell.GroundSweMeters = Meter.Max(Meter.Zero, cell.GroundSweMeters - groundMelt);
            Meter meltRatePerDay = groundMelt * (SecondsPerDay / dt);
            if (meltRatePerDay > audit.PeakDailySpringMeltMeters)
                audit.PeakDailySpringMeltMeters = meltRatePerDay;
        }
        if (cell.GroundSweMeters > audit.PeakGroundSweMeters)
            audit.PeakGroundSweMeters = cell.GroundSweMeters;

        // 4. Liquid input to soil -> infiltration / saturation-excess runoff & Ritchie Stage-2 drying clock
        Meter maxSubsurfaceWaterMeters = cell.RegolithDepthMeters * EcohydrologySubCellState.SoilPorosityFrac;
        Meter liquidInput = rainThru + groundMelt;
        if (liquidInput > RainResetThresholdMeters)
            cell.TimeSinceRainSeconds = WorldSeconds.Zero;
        else
            cell.TimeSinceRainSeconds = WorldSeconds.Min(MaxDryCrustDuration, cell.TimeSinceRainSeconds + dt);

        if (liquidInput.Meters() > Fraction.Zero)
        {
            Meter room = Meter.Max(Meter.Zero, maxSubsurfaceWaterMeters - cell.SubsurfaceWaterMeters);
            Meter infil = Meter.Min(liquidInput, room);
            cell.SubsurfaceWaterMeters = cell.SubsurfaceWaterMeters + infil;
            audit.RunoffOutMeters = audit.RunoffOutMeters + (liquidInput - infil);
        }

        // 5. Exact radiative energy partition: sum(R_n,g) + R_n,soil == R_n,tot
        IrradianceWPerM2 rNetTot = weatherCache.TotalNetRadiationWPerM2;
        IrradianceWPerM2 rNetSoil = rNetTot * transmittanceFrac;
        IrradianceWPerM2 rNetCanopy = rNetTot * (Fraction.One - transmittanceFrac);
        Fraction sumKLai = cell.SumKLai;
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;

        Span<IrradianceWPerM2> rNetGuild = stackalloc IrradianceWPerM2[EcohydrologySubCellState.GuildCount];
        if (rNetTot.WPerM2() > Fraction.Zero && sumKLai > Fraction.Of(1e-12))
        {
            Fraction rNetSumCheck = rNetSoil.WPerM2();
            for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
            {
                Fraction share = (specs[g].ExtinctionK * cell.GuildLai[g].Index()) / sumKLai;
                IrradianceWPerM2 rng = rNetCanopy * share;
                rNetGuild[g] = rng;
                rNetSumCheck = rNetSumCheck + rng.WPerM2();
            }
            IrradianceWPerM2 radErr = IrradianceWPerM2.WPerM2((rNetSumCheck - rNetTot.WPerM2()).Abs());
            if (radErr.WPerM2() > audit.MaxRadiativeBalanceErrWPerM2.WPerM2())
                audit.MaxRadiativeBalanceErrWPerM2 = radErr;
        }

        // 6. Wet-canopy evaporation & Dry-canopy Jarvis-Stewart / Penman-Monteith transpiration
        Meter minSubsurfaceWaterMeters = maxSubsurfaceWaterMeters * EcohydrologySubCellState.WiltingPointSatFrac;
        if (met.AirTempC > FreezingTempC && (rNetTot > IrradianceWPerM2.Zero || met.VpdKpa > MinVpdForEtKpa))
        {
            VaporPressureSlopeKpaPerC delta = weatherCache.SatVaporPressureSlopeKpaPerC;
            VaporPressureSlopeKpaPerC gamma = weatherCache.PsychrometricConstKpaPerC;
            VaporPressureSlopeKpaPerC deltaPlusGamma = delta + gamma;

            Fraction wetFrac = Fraction.Zero;
            Fraction wetTimeFrac = Fraction.Zero;
            if (cell.CanopyLiquidWaterMeters.Meters() > Fraction.Zero && maxCanopyLiquidMeters > TinyStorageMeters)
            {
                Fraction storageRatio = (cell.CanopyLiquidWaterMeters / maxCanopyLiquidMeters).Limit01();
                wetFrac = storageRatio.Pow(TwoThirds);
                ConductanceMps wetAeroCond = ConductanceMps.Mps(
                    cell.CanopyWetWindConductanceFactor * SpeedMps.Max(FreeConvectionWindFloorMps, met.OpenWindSpeedMps).Mps());
                Fraction wetNumerator = delta.KpaPerC() * rNetCanopy.WPerM2() + weatherCache.AerodynamicVpdTerm * wetAeroCond.Mps();
                IrradianceWPerM2 wetFluxWPerM2 = IrradianceWPerM2.WPerM2(
                    Fraction.Max(Fraction.Zero, wetFrac * (wetNumerator / deltaPlusGamma.KpaPerC())));
                Meter wetEvapPot = (wetFluxWPerM2 / VolumetricWaterLatentHeatJPerM3) * dt;
                Meter wetEvapM = Meter.Min(cell.CanopyLiquidWaterMeters, wetEvapPot);
                wetTimeFrac = wetEvapPot.Meters() > Fraction.Zero
                    ? (wetEvapM.Meters() / wetEvapPot.Meters()).Limit01()
                    : Fraction.Zero;
                cell.CanopyLiquidWaterMeters = Meter.Max(Meter.Zero, cell.CanopyLiquidWaterMeters - wetEvapM);
                audit.CanopyEvapMeters = audit.CanopyEvapMeters + wetEvapM;
            }

            Fraction snowCanopyFrac = (cell.CanopySnowSweMeters.Meters() > Fraction.Zero && maxCanopySnowMeters > TinyStorageMeters)
                ? (cell.CanopySnowSweMeters / maxCanopySnowMeters).Limit01()
                : Fraction.Zero;
            Fraction dryFrac = (Fraction.One - wetFrac * wetTimeFrac) * (Fraction.One - snowCanopyFrac);
            Fraction soilSatFrac = cell.SoilSaturationFrac;
            Meter waterTableDepthMeters = cell.WaterTableDepthMeters;
            Meter sumTranspPot = Meter.Zero;

            if (dryFrac > Fraction.Of(1e-4)
                && cell.GroundSweMeters < TranspSnowThresholdMeters
                && met.SolarOpenWPerM2 > MinTranspSolarWPerM2)
            {
                SpeedMps openWindClamped = SpeedMps.Max(FreeConvectionWindFloorMps, met.OpenWindSpeedMps);
                SpeedMps subWindClamped = SpeedMps.Max(FreeConvectionWindFloorMps, subCanopyWind);
                Fraction aeroVpdTerm = weatherCache.AerodynamicVpdTerm;

                for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
                {
                    LeafAreaIndex lai = cell.GuildLai[g];
                    if (lai <= TinyLai) continue;

                    Fraction tempResp = weatherCache.GuildTempResponseFrac[g];
                    if (tempResp <= Fraction.Zero) continue;

                    ref readonly EcoGuildSpec sp = ref specs[g];
                    Fraction moistResp = EcoGuildCatalog.FeddesMoisture(in sp, soilSatFrac, cell.RegolithDepthMeters, waterTableDepthMeters);
                    if (moistResp <= Fraction.Zero) continue;

                    IrradianceWPerM2 incidentSolar = g < 3
                        ? met.SolarOpenWPerM2
                        : (g < 5 ? met.SolarOpenWPerM2 * Fraction.Max(Fraction.Of(0.25), cell.WoodyTransmittanceFrac) : groundSolar);
                    Fraction lightResp = incidentSolar / (incidentSolar + sp.LightHalfI50WPerM2);

                    ConductanceMps stomatalConductanceMps = sp.GsMaxMps
                        * (cell.GuildLaiActive[g].Index() * lightResp * weatherCache.GuildHumidityResponseFrac[g] * tempResp * moistResp);
                    if (stomatalConductanceMps <= ActiveConductanceFloorMps) continue;

                    SpeedMps windForGuild = g < 3 ? openWindClamped : subWindClamped;
                    ConductanceMps aeroConductanceMps = ConductanceMps.Mps(cell.GuildWindConductanceFactor[g] * windForGuild.Mps());
                    VaporPressureSlopeKpaPerC pmDenom = delta
                        + gamma * (Fraction.One + aeroConductanceMps / ConductanceMps.Max(stomatalConductanceMps, MinStomatalConductanceMps));
                    Fraction pmNumerator = delta.KpaPerC() * rNetGuild[g].WPerM2() + aeroVpdTerm * aeroConductanceMps.Mps();
                    IrradianceWPerM2 etFluxWPerM2 = IrradianceWPerM2.WPerM2(
                        Fraction.Max(Fraction.Zero, dryFrac * (pmNumerator / pmDenom.KpaPerC())));
                    Meter etMeters = (etFluxWPerM2 / VolumetricWaterLatentHeatJPerM3) * dt;

                    Meter effectiveRootDepth = Meter.Min(sp.MaxRootDepthMeters, cell.RegolithDepthMeters);
                    Meter availRootWater = effectiveRootDepth
                        * (EcohydrologySubCellState.SoilPorosityFrac * Fraction.Max(Fraction.Zero, soilSatFrac - sp.SWp));
                    sumTranspPot = sumTranspPot + Meter.Min(etMeters, availRootWater);
                }
            }

            Meter totalExtractable = Meter.Max(Meter.Zero, cell.SubsurfaceWaterMeters - minSubsurfaceWaterMeters);
            if (sumTranspPot.Meters() > Fraction.Zero && totalExtractable.Meters() > Fraction.Zero)
            {
                Meter actualTransp = Meter.Min(sumTranspPot, totalExtractable);
                cell.SubsurfaceWaterMeters = Meter.Max(Meter.Zero, cell.SubsurfaceWaterMeters - actualTransp);
                audit.TranspTotalMeters = audit.TranspTotalMeters + actualTransp;
            }

            // 7. Separated sub-canopy bare-soil evaporation with Ritchie (1972) Stage-2 surface crusting
            if (cell.RegolithDepthMeters > BareSoilMinRegolithMeters
                && cell.GroundSweMeters < SnowCoverThresholdMeters
                && rNetSoil > IrradianceWPerM2.Zero)
            {
                Fraction soilSatNow = cell.SoilSaturationFrac;
                Fraction soilMoistFactor = ((soilSatNow - EcohydrologySubCellState.WiltingPointSatFrac)
                    / (EcohydrologySubCellState.FieldCapacitySatFrac - EcohydrologySubCellState.WiltingPointSatFrac)).Limit01();
                Fraction dryDays = cell.TimeSinceRainSeconds / SecondsPerDay;
                Fraction stage2CrustFactor = Fraction.One / (Fraction.One + dryDays * Fraction.Of(1.4)).Sqrt();
                int stumpCount = cell.Stumps is null ? 0 : cell.Stumps.Length;
                Fraction litterLai = Fraction.Min(
                    Fraction.One,
                    (cell.GrassCuredBiomassKgPerM2 * GrassSla).Index() * Fraction.Of(0.5)
                    + Fraction.Of(0.15) * cell.WoodyLiveLai.Index()
                    + StumpSlashLitterLaiPerStump * Fraction.Of(stumpCount));
                IrradianceWPerM2 soilEvapFluxWPerM2 = rNetSoil
                    * (Fraction.Of(1.26) * (delta / deltaPlusGamma) * soilMoistFactor * stage2CrustFactor * (Fraction.One - Fraction.Of(0.5) * litterLai));
                SpeedMps soilEvapRateMps = soilEvapFluxWPerM2 / VolumetricWaterLatentHeatJPerM3;
                Meter upperAvail = Meter.Min(UpperSoilEvapDepthMeters, cell.RegolithDepthMeters)
                    * (EcohydrologySubCellState.SoilPorosityFrac * Fraction.Max(Fraction.Zero, soilSatNow - EcohydrologySubCellState.WiltingPointSatFrac));
                Meter availSub = Meter.Max(Meter.Zero, cell.SubsurfaceWaterMeters - minSubsurfaceWaterMeters);
                Meter soilEvapMeters = Meter.Min(soilEvapRateMps * dt, Meter.Min(upperAvail, availSub));
                cell.SubsurfaceWaterMeters = Meter.Max(Meter.Zero, cell.SubsurfaceWaterMeters - soilEvapMeters);
                audit.BareSoilEvapMeters = audit.BareSoilEvapMeters + soilEvapMeters;
            }
        }

        // 8. Gravity / Dupuit-Forchheimer lateral drainage above field capacity (or groundwater-buffered riparian seepage)
        Meter fieldCapWaterMeters = maxSubsurfaceWaterMeters * EcohydrologySubCellState.FieldCapacitySatFrac;
        if (!groundwaterBuffered && cell.SubsurfaceWaterMeters.Meters() > fieldCapWaterMeters.Meters())
        {
            Meter drainable = cell.SubsurfaceWaterMeters - fieldCapWaterMeters;
            Fraction kDt = (Fraction.Of(0.045) + Fraction.Of(0.18) * site.SlopeFrac) * dtDays;
            Fraction drainFrac = Fraction.One - (-kDt).Exp();
            Meter drain = Meter.Min(drainable, drainable * drainFrac);
            cell.SubsurfaceWaterMeters = Meter.Max(Meter.Zero, cell.SubsurfaceWaterMeters - drain);
            audit.DrainageOutMeters = audit.DrainageOutMeters + drain;
        }
        else if (groundwaterBuffered)
        {
            Meter targetMeters = maxSubsurfaceWaterMeters * site.EquilSoilSaturationFrac;
            Meter diff = targetMeters - cell.SubsurfaceWaterMeters;
            Meter inflow = diff * (Fraction.One - (Fraction.Of(-0.35) * dtDays).Exp());
            cell.SubsurfaceWaterMeters = cell.SubsurfaceWaterMeters + inflow;
            audit.DrainageOutMeters = audit.DrainageOutMeters - inflow;
        }

        if (met.DayOfYear >= 166 && met.DayOfYear <= 243)
        {
            audit.SummerSoilSatDaysSum = audit.SummerSoilSatDaysSum + cell.SoilSaturationFrac * dtDays;
            audit.SummerDaysElapsed = audit.SummerDaysElapsed + dtDays;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction ComputeAerodynamicConductanceFactor(Meter canopyHeightMeters)
    {
        Meter zeroPlaneMeters = canopyHeightMeters * Fraction.Of(0.67);
        Meter momentumRoughnessMeters = canopyHeightMeters * Fraction.Of(0.123);
        Meter vaporRoughnessMeters = momentumRoughnessMeters * Fraction.Of(0.1);
        Meter referenceHeightMeters = canopyHeightMeters + Meter.Create(2.0);
        Fraction lnMomentum = Fraction.Max(Fraction.Of(1.2), (referenceHeightMeters - zeroPlaneMeters) / momentumRoughnessMeters).Log();
        Fraction lnVapor = Fraction.Max(Fraction.Of(1.2), (referenceHeightMeters - zeroPlaneMeters) / vaporRoughnessMeters).Log();
        return (KappaVonKarman * KappaVonKarman) / (lnMomentum * lnVapor);
    }
}
