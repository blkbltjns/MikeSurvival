using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Published Colorado Front Range guild ecophysiology parameters
/// (Peet 1981; Botkin et al. 1972; Pacala et al. 1996; Jenkins et al. 2003;
/// Kelliher et al. 1995; Hedstrom &amp; Pomeroy 1998; Wu et al. 1979).
/// </summary>
public readonly struct EcoGuildSpec
{
    public readonly PlantGuild Guild;
    public readonly bool IsTree;
    public readonly bool IsEvergreen;
    public readonly bool IsShadeTolerant;

    // Light & canopy
    public readonly Fraction ExtinctionK;
    public readonly LeafAreaIndex MaxLaiCap;
    public readonly Fraction WinterBranchRatio;
    public readonly Meter SnowLoadBarSMeters;

    // Thermal (Running & Coughlan 1988 asymmetric beta-bell + Korner 1998 GDD_5)
    public readonly TempC TMinC;
    public readonly TempC TOptC;
    public readonly TempC TMaxC;
    public readonly DegreeDaysC GddMin;
    public readonly DegreeDaysC GddOpt;

    // Soil moisture & hypoxia (Feddes 1978 / Naumburg 2005)
    public readonly Fraction SWp;
    public readonly Fraction SOpt;
    public readonly Fraction SAnox0;
    public readonly Fraction SAnox1;
    public readonly Meter MinSoilDepthMeters;
    public readonly Meter MaxRootDepthMeters;
    public readonly Fraction MaxSlopeFrac;

    // JABOWA / FORET allometry & growth
    public readonly Meter DMaxMeters;
    public readonly Meter HMaxMeters;
    public readonly GrowthRateMetersPerYear GrowthGMetersPerYear;
    public readonly WorldYears AgeMaxYears;
    public readonly Fraction CrownC;
    public readonly Fraction LeafAlpha;
    public readonly Fraction JenkinsB0;
    public readonly Fraction JenkinsB1;
    public readonly WorldYears SnagLifeMinYears;
    public readonly WorldYears SnagLifeMaxYears;
    public readonly WorldYears LogDecayRefTauYears;
    public readonly Fraction MinGerminationLightFrac;
    public readonly Fraction CrowdingGamma;
    /// <summary>Relative establishment weighting used during 300-year stand spin-up [D].</summary>
    public readonly Fraction RecruitmentPreferenceMultiplier;

    // Stomatal / Penman-Monteith (Jarvis 1976; Stewart 1988; Kelliher 1995)
    public readonly ConductanceMps GsMaxMps;
    public readonly IrradianceWPerM2 LightHalfI50WPerM2;
    public readonly InversePressurePerKpa VpdDecayPerKpa;

    // Root cohesion (Wu 1979; Pollen & Simon 2005)
    public readonly PressureKpa MaxRootCohesionKpa;
    public readonly LeafAreaIndex CohesionLaiHalf;

    public EcoGuildSpec(
        PlantGuild guild,
        bool isTree,
        bool isEvergreen,
        bool isShadeTolerant,
        Fraction extinctionK,
        LeafAreaIndex maxLaiCap,
        Fraction winterBranchRatio,
        Meter snowLoadBarSMeters,
        TempC tMinC,
        TempC tOptC,
        TempC tMaxC,
        DegreeDaysC gddMin,
        DegreeDaysC gddOpt,
        Fraction sWp,
        Fraction sOpt,
        Fraction sAnox0,
        Fraction sAnox1,
        Meter minSoilDepthMeters,
        Meter maxRootDepthMeters,
        Fraction maxSlopeFrac,
        Meter dMaxMeters,
        Meter hMaxMeters,
        GrowthRateMetersPerYear growthGMetersPerYear,
        WorldYears ageMaxYears,
        Fraction crownC,
        Fraction leafAlpha,
        Fraction jenkinsB0,
        Fraction jenkinsB1,
        WorldYears snagLifeMinYears,
        WorldYears snagLifeMaxYears,
        WorldYears logDecayRefTauYears,
        Fraction minGerminationLightFrac,
        Fraction crowdingGamma,
        Fraction recruitmentPreferenceMultiplier,
        ConductanceMps gsMaxMps,
        IrradianceWPerM2 lightHalfI50WPerM2,
        InversePressurePerKpa vpdDecayPerKpa,
        PressureKpa maxRootCohesionKpa,
        LeafAreaIndex cohesionLaiHalf)
    {
        Guild = guild;
        IsTree = isTree;
        IsEvergreen = isEvergreen;
        IsShadeTolerant = isShadeTolerant;
        ExtinctionK = extinctionK;
        MaxLaiCap = maxLaiCap;
        WinterBranchRatio = winterBranchRatio;
        SnowLoadBarSMeters = snowLoadBarSMeters;
        TMinC = tMinC;
        TOptC = tOptC;
        TMaxC = tMaxC;
        GddMin = gddMin;
        GddOpt = gddOpt;
        SWp = sWp;
        SOpt = sOpt;
        SAnox0 = sAnox0;
        SAnox1 = sAnox1;
        MinSoilDepthMeters = minSoilDepthMeters;
        MaxRootDepthMeters = maxRootDepthMeters;
        MaxSlopeFrac = maxSlopeFrac;
        DMaxMeters = dMaxMeters;
        HMaxMeters = hMaxMeters;
        GrowthGMetersPerYear = growthGMetersPerYear;
        AgeMaxYears = ageMaxYears;
        CrownC = crownC;
        LeafAlpha = leafAlpha;
        JenkinsB0 = jenkinsB0;
        JenkinsB1 = jenkinsB1;
        SnagLifeMinYears = snagLifeMinYears;
        SnagLifeMaxYears = snagLifeMaxYears;
        LogDecayRefTauYears = logDecayRefTauYears;
        MinGerminationLightFrac = minGerminationLightFrac;
        CrowdingGamma = crowdingGamma;
        RecruitmentPreferenceMultiplier = recruitmentPreferenceMultiplier;
        GsMaxMps = gsMaxMps;
        LightHalfI50WPerM2 = lightHalfI50WPerM2;
        VpdDecayPerKpa = vpdDecayPerKpa;
        MaxRootCohesionKpa = maxRootCohesionKpa;
        CohesionLaiHalf = cohesionLaiHalf;
    }
}

/// <summary>
/// Canonical Colorado Front Range guild table and pure ecophysiological response laws.
/// </summary>
public static class EcoGuildCatalog
{
    private static readonly Fraction ShadeTolerantMinLightFrac = Fraction.Of(0.05);
    private static readonly Fraction ShadeTolerantRate = Fraction.Of(-4.64);
    private static readonly Fraction ShadeIntolerantMinLightFrac = Fraction.Of(0.08);
    private static readonly Fraction ShadeIntolerantScale = Fraction.Of(2.24);
    private static readonly Fraction ShadeIntolerantRate = Fraction.Of(-1.136);
    private static readonly Meter OneCentimeter = Meter.Create(0.01);
    private static readonly Meter RiparianWaterTableEdge0Meters = Meter.Create(0.55);
    private static readonly Meter RiparianWaterTableEdge1Meters = Meter.Create(0.85);
    private static readonly Fraction RiparianWetEdge0Frac = Fraction.Of(0.48);
    private static readonly Fraction RiparianWetEdge1Frac = Fraction.Of(0.62);
    private static readonly Fraction RiparianHighWetEdge0Frac = Fraction.Of(0.60);
    private static readonly Fraction RiparianHighWetEdge1Frac = Fraction.Of(0.78);

    private static readonly EcoGuildSpec[] _specs = new EcoGuildSpec[]
    {
        // 0: SubalpineConifer (Engelmann spruce / subalpine fir)
        new EcoGuildSpec(
            PlantGuild.SubalpineConifer, isTree: true, isEvergreen: true, isShadeTolerant: true,
            extinctionK: Fraction.Of(0.48), maxLaiCap: LeafAreaIndex.Of(6.0), winterBranchRatio: Fraction.One, snowLoadBarSMeters: Meter.Create(0.0059),
            tMinC: TempC.C(-2.0), tOptC: TempC.C(11.5), tMaxC: TempC.C(21.0), gddMin: DegreeDaysC.DegreeDays(240.0), gddOpt: DegreeDaysC.DegreeDays(460.0),
            sWp: Fraction.Of(0.34), sOpt: Fraction.Of(0.56), sAnox0: Fraction.Of(0.74), sAnox1: Fraction.Of(0.87),
            minSoilDepthMeters: Meter.Create(0.28), maxRootDepthMeters: Meter.Create(1.10), maxSlopeFrac: Fraction.Of(0.72),
            dMaxMeters: Meter.Create(0.86), hMaxMeters: Meter.Create(27.5), growthGMetersPerYear: GrowthRateMetersPerYear.MetersPerYear(2.05), ageMaxYears: WorldYears.Years(380.0),
            crownC: Fraction.Of(3.3), leafAlpha: Fraction.Of(1450.0),
            jenkinsB0: Fraction.Of(-2.0773), jenkinsB1: Fraction.Of(2.3323),
            snagLifeMinYears: WorldYears.Years(10.0), snagLifeMaxYears: WorldYears.Years(22.0),
            logDecayRefTauYears: WorldYears.Years(42.0),
            minGerminationLightFrac: Fraction.Of(0.14), crowdingGamma: Fraction.Of(0.22),
            recruitmentPreferenceMultiplier: Fraction.Of(1.15),
            gsMaxMps: ConductanceMps.Mps(0.0045), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(100.0), vpdDecayPerKpa: InversePressurePerKpa.PerKpa(0.42),
            maxRootCohesionKpa: PressureKpa.Kpa(9.0), cohesionLaiHalf: LeafAreaIndex.Of(1.8)),

        // 1: MontanePine (lodgepole / ponderosa / limber pine)
        new EcoGuildSpec(
            PlantGuild.MontanePine, isTree: true, isEvergreen: true, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.45), maxLaiCap: LeafAreaIndex.Of(4.2), winterBranchRatio: Fraction.One, snowLoadBarSMeters: Meter.Create(0.0066),
            tMinC: TempC.C(0.0), tOptC: TempC.C(18.0), tMaxC: TempC.C(35.0), gddMin: DegreeDaysC.DegreeDays(340.0), gddOpt: DegreeDaysC.DegreeDays(680.0),
            sWp: Fraction.Of(0.18), sOpt: Fraction.Of(0.38), sAnox0: Fraction.Of(0.58), sAnox1: Fraction.Of(0.76),
            minSoilDepthMeters: Meter.Create(0.22), maxRootDepthMeters: Meter.Create(1.50), maxSlopeFrac: Fraction.Of(0.78),
            dMaxMeters: Meter.Create(0.74), hMaxMeters: Meter.Create(23.5), growthGMetersPerYear: GrowthRateMetersPerYear.MetersPerYear(1.85), ageMaxYears: WorldYears.Years(260.0),
            crownC: Fraction.Of(4.2), leafAlpha: Fraction.Of(780.0),
            jenkinsB0: Fraction.Of(-2.5356), jenkinsB1: Fraction.Of(2.4349),
            snagLifeMinYears: WorldYears.Years(9.0), snagLifeMaxYears: WorldYears.Years(19.0),
            logDecayRefTauYears: WorldYears.Years(34.0),
            minGerminationLightFrac: Fraction.Of(0.42), crowdingGamma: Fraction.Of(0.34),
            recruitmentPreferenceMultiplier: Fraction.One,
            gsMaxMps: ConductanceMps.Mps(0.0040), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(180.0), vpdDecayPerKpa: InversePressurePerKpa.PerKpa(0.38),
            maxRootCohesionKpa: PressureKpa.Kpa(7.5), cohesionLaiHalf: LeafAreaIndex.Of(1.6)),

        // 2: QuakingAspen (Populus tremuloides)
        new EcoGuildSpec(
            PlantGuild.QuakingAspen, isTree: true, isEvergreen: false, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.54), maxLaiCap: LeafAreaIndex.Of(4.5), winterBranchRatio: Fraction.Of(0.08), snowLoadBarSMeters: Meter.Create(0.0012),
            tMinC: TempC.C(2.0), tOptC: TempC.C(17.5), tMaxC: TempC.C(32.0), gddMin: DegreeDaysC.DegreeDays(350.0), gddOpt: DegreeDaysC.DegreeDays(680.0),
            sWp: Fraction.Of(0.36), sOpt: Fraction.Of(0.64), sAnox0: Fraction.Of(0.90), sAnox1: Fraction.Of(0.99),
            minSoilDepthMeters: Meter.Create(0.45), maxRootDepthMeters: Meter.Create(1.20), maxSlopeFrac: Fraction.Of(0.24),
            dMaxMeters: Meter.Create(0.46), hMaxMeters: Meter.Create(20.5), growthGMetersPerYear: GrowthRateMetersPerYear.MetersPerYear(2.40), ageMaxYears: WorldYears.Years(130.0),
            crownC: Fraction.Of(4.3), leafAlpha: Fraction.Of(1050.0),
            jenkinsB0: Fraction.Of(-2.2094), jenkinsB1: Fraction.Of(2.3867),
            snagLifeMinYears: WorldYears.Years(5.0), snagLifeMaxYears: WorldYears.Years(11.0),
            logDecayRefTauYears: WorldYears.Years(16.0),
            minGerminationLightFrac: Fraction.Of(0.36), crowdingGamma: Fraction.Of(0.24),
            recruitmentPreferenceMultiplier: Fraction.Of(1.35),
            gsMaxMps: ConductanceMps.Mps(0.0075), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(200.0), vpdDecayPerKpa: InversePressurePerKpa.PerKpa(0.48),
            maxRootCohesionKpa: PressureKpa.Kpa(9.0), cohesionLaiHalf: LeafAreaIndex.Of(1.1)),

        // 3: RiparianShrub (Salix planifolia / Alnus incana)
        new EcoGuildSpec(
            PlantGuild.RiparianShrub, isTree: false, isEvergreen: false, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.58), maxLaiCap: LeafAreaIndex.Of(3.8), winterBranchRatio: Fraction.Of(0.12), snowLoadBarSMeters: Meter.Create(0.0012),
            tMinC: TempC.C(1.0), tOptC: TempC.C(16.0), tMaxC: TempC.C(32.0), gddMin: DegreeDaysC.DegreeDays(220.0), gddOpt: DegreeDaysC.DegreeDays(520.0),
            sWp: Fraction.Of(0.48), sOpt: Fraction.Of(0.74), sAnox0: Fraction.Of(0.97), sAnox1: Fraction.One,
            minSoilDepthMeters: Meter.Create(0.20), maxRootDepthMeters: Meter.Create(0.95), maxSlopeFrac: Fraction.Of(0.45),
            dMaxMeters: Meter.Create(0.14), hMaxMeters: Meter.Create(3.6), growthGMetersPerYear: GrowthRateMetersPerYear.MetersPerYear(0.95), ageMaxYears: WorldYears.Years(75.0),
            crownC: Fraction.Of(6.8), leafAlpha: Fraction.Of(4.0),
            jenkinsB0: Fraction.Of(-2.2), jenkinsB1: Fraction.Of(2.2),
            snagLifeMinYears: WorldYears.Years(4.0), snagLifeMaxYears: WorldYears.Years(8.0),
            logDecayRefTauYears: WorldYears.Years(12.0),
            minGerminationLightFrac: Fraction.Of(0.22), crowdingGamma: Fraction.Of(0.10),
            recruitmentPreferenceMultiplier: Fraction.Of(1.45),
            gsMaxMps: ConductanceMps.Mps(0.0095), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(190.0), vpdDecayPerKpa: InversePressurePerKpa.PerKpa(0.35),
            maxRootCohesionKpa: PressureKpa.Kpa(16.0), cohesionLaiHalf: LeafAreaIndex.Of(0.65)),

        // 4: DryShrub (Artemisia tridentata / Ribes / Juniperus)
        new EcoGuildSpec(
            PlantGuild.DryShrub, isTree: false, isEvergreen: false, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.52), maxLaiCap: LeafAreaIndex.Of(2.2), winterBranchRatio: Fraction.Of(0.64), snowLoadBarSMeters: Meter.Create(0.0015),
            tMinC: TempC.C(1.0), tOptC: TempC.C(20.0), tMaxC: TempC.C(37.0), gddMin: DegreeDaysC.DegreeDays(300.0), gddOpt: DegreeDaysC.DegreeDays(700.0),
            sWp: Fraction.Of(0.16), sOpt: Fraction.Of(0.34), sAnox0: Fraction.Of(0.52), sAnox1: Fraction.Of(0.72),
            minSoilDepthMeters: Meter.Create(0.14), maxRootDepthMeters: Meter.Create(1.20), maxSlopeFrac: Fraction.Of(0.85),
            dMaxMeters: Meter.Create(0.10), hMaxMeters: Meter.Create(1.5), growthGMetersPerYear: GrowthRateMetersPerYear.MetersPerYear(0.75), ageMaxYears: WorldYears.Years(65.0),
            crownC: Fraction.Of(4.5), leafAlpha: Fraction.Of(2.4),
            jenkinsB0: Fraction.Of(-2.4), jenkinsB1: Fraction.Of(2.1),
            snagLifeMinYears: WorldYears.Years(3.0), snagLifeMaxYears: WorldYears.Years(6.0),
            logDecayRefTauYears: WorldYears.Years(14.0),
            minGerminationLightFrac: Fraction.Of(0.35), crowdingGamma: Fraction.Of(0.14),
            recruitmentPreferenceMultiplier: Fraction.One,
            gsMaxMps: ConductanceMps.Mps(0.0035), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(210.0), vpdDecayPerKpa: InversePressurePerKpa.PerKpa(0.55),
            maxRootCohesionKpa: PressureKpa.Kpa(5.0), cohesionLaiHalf: LeafAreaIndex.Of(0.7)),

        // 5: MeadowGrass (Festuca / Deschampsia / Kobresia / alpine wildflowers)
        new EcoGuildSpec(
            PlantGuild.MeadowGrass, isTree: false, isEvergreen: false, isShadeTolerant: false,
            extinctionK: Fraction.Of(0.62), maxLaiCap: LeafAreaIndex.Of(3.2), winterBranchRatio: Fraction.Of(0.08), snowLoadBarSMeters: Meter.Zero,
            tMinC: TempC.C(-1.0), tOptC: TempC.C(15.0), tMaxC: TempC.C(32.0), gddMin: DegreeDaysC.DegreeDays(30.0), gddOpt: DegreeDaysC.DegreeDays(420.0),
            sWp: Fraction.Of(0.22), sOpt: Fraction.Of(0.48), sAnox0: Fraction.Of(0.95), sAnox1: Fraction.One,
            minSoilDepthMeters: Meter.Create(0.08), maxRootDepthMeters: Meter.Create(0.35), maxSlopeFrac: Fraction.Of(0.58),
            dMaxMeters: Meter.Zero, hMaxMeters: Meter.Create(0.45), growthGMetersPerYear: GrowthRateMetersPerYear.Zero, ageMaxYears: WorldYears.Years(1.0),
            crownC: Fraction.Zero, leafAlpha: Fraction.Zero,
            jenkinsB0: Fraction.Zero, jenkinsB1: Fraction.Zero,
            snagLifeMinYears: WorldYears.Zero, snagLifeMaxYears: WorldYears.Zero,
            logDecayRefTauYears: WorldYears.Years(12.0),
            minGerminationLightFrac: Fraction.Of(0.15), crowdingGamma: Fraction.Zero,
            recruitmentPreferenceMultiplier: Fraction.One,
            gsMaxMps: ConductanceMps.Mps(0.0065), lightHalfI50WPerM2: IrradianceWPerM2.WPerM2(220.0), vpdDecayPerKpa: InversePressurePerKpa.PerKpa(0.50),
            maxRootCohesionKpa: PressureKpa.Kpa(3.5), cohesionLaiHalf: LeafAreaIndex.Of(1.2)),
    };

    /// <summary>Read-only span over the 6 canonical plant guild specifications indexed by <see cref="PlantGuild"/>.</summary>
    public static ReadOnlySpan<EcoGuildSpec> Specs => _specs;

    /// <summary>Asymmetric thermal response bell peaking uniquely at 1.0 at <see cref="EcoGuildSpec.TOptC"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction BetaThermal(in EcoGuildSpec s, TempC tempC)
    {
        if (tempC <= s.TMinC || tempC >= s.TMaxC)
            return Fraction.Zero;
        Fraction spanLow = s.TOptC - s.TMinC;
        Fraction spanHigh = s.TMaxC - s.TOptC;
        Fraction exponent = spanLow / spanHigh;
        Fraction upperTerm = (s.TMaxC - tempC) / spanHigh;
        Fraction lowerTerm = ((tempC - s.TMinC) / spanLow).Pow(exponent);
        return (upperTerm * lowerTerm).Limit01();
    }

    /// <summary>Feddes (1978) / Naumburg (2005) soil-moisture and root-zone hypoxia response in [0, 1].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction FeddesMoisture(in EcoGuildSpec s, Fraction soilSatFrac, Meter regolithDepthMeters, Meter waterTableDepthMeters)
    {
        Fraction fDry = ((soilSatFrac - s.SWp) / (s.SOpt - s.SWp)).Limit01()
            * (regolithDepthMeters / s.MinSoilDepthMeters).Limit01();
        Fraction fAnox = Fraction.One - ModelMath.SmoothStep(s.SAnox0, s.SAnox1, soilSatFrac);
        if (s.Guild == PlantGuild.RiparianShrub)
        {
            Fraction fWaterTable = Fraction.One - ModelMath.SmoothStep(
                RiparianWaterTableEdge0Meters.Meters(),
                RiparianWaterTableEdge1Meters.Meters(),
                waterTableDepthMeters.Meters());
            Fraction fWet = ModelMath.SmoothStep(RiparianWetEdge0Frac, RiparianWetEdge1Frac, soilSatFrac);
            Fraction fHigh = ModelMath.SmoothStep(RiparianHighWetEdge0Frac, RiparianHighWetEdge1Frac, soilSatFrac);
            return fDry * fAnox * Fraction.Max(fWaterTable * fWet, fHigh);
        }
        return fDry * fAnox;
    }

    /// <summary>Pacala et al. (1996) shade-tolerant vs shade-intolerant light response in [0, 1].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction LightResponse(in EcoGuildSpec s, Fraction availableLightFrac)
        => LightResponse(s.IsShadeTolerant, availableLightFrac);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Fraction LightResponse(bool isShadeTolerant, Fraction availableLightFrac)
    {
        if (isShadeTolerant)
        {
            if (availableLightFrac <= ShadeTolerantMinLightFrac) return Fraction.Zero;
            return (Fraction.One - (ShadeTolerantRate * (availableLightFrac - ShadeTolerantMinLightFrac)).Exp()).Limit01();
        }
        if (availableLightFrac <= ShadeIntolerantMinLightFrac) return Fraction.Zero;
        return (ShadeIntolerantScale * (Fraction.One - (ShadeIntolerantRate * (availableLightFrac - ShadeIntolerantMinLightFrac)).Exp())).Limit01();
    }

    /// <summary>Jenkins et al. (2003) national-scale above-ground dry woody biomass in kg.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MassKg ComputeJenkinsMassKg(in EcoGuildSpec s, Meter dbhMeters)
    {
        Fraction dCm = Fraction.Max(Fraction.One, dbhMeters / OneCentimeter);
        Fraction massVal = (s.JenkinsB0 + s.JenkinsB1 * dCm.Log()).Exp();
        return MassKg.Kg(massVal);
    }
}
