namespace MikeSurvival.Model;

/// <summary>Overall physiological threat level derived from vitals.</summary>
public enum VitalStatus
{
    Normal,
    Strained,
    Critical,
    Collapsed,
}

/// <summary>
/// Two-state body fluid and exchangeable sodium model: total body water, plasma
/// [Na+] (Edelman scaling), gastric water absorption cap, obligatory + diuresis
/// renal output, sweat electrolyte loss, plasma-volume shrinkage, and dehydration
/// performance / sweat penalties.
/// </summary>
internal sealed class HydrationState
{
    /// <summary>[V] Baseline total body water for 80 kg adult male (~60% body mass;
    /// Watson et al. 1980, Sawka 2005): 48.0 L.</summary>
    public static readonly VolumeL BaselineWaterL = VolumeL.L(48.0);
    /// <summary>[V] Normal plasma sodium concentration: 140.0 mmol/L.</summary>
    public static readonly ConcentrationMmolL BaselineSodiumMmolL = ConcentrationMmolL.MmolL(140.0);
    /// <summary>[V] Effective osmotic exchangeable sodium pool (48.0 L x 140 mmol/L = 6,720 mmol).</summary>
    public static readonly Fraction BaselineSodiumMmol = Fraction.Of(6720.0);
    /// <summary>[V] Mid-band sweat sodium concentration: 40 mmol/L (35-50 mmol/L; Baker 2017).</summary>
    public static readonly ConcentrationMmolL SweatSodiumMmolL = ConcentrationMmolL.MmolL(40.0);
    /// <summary>[V] Molar mass of sodium: 23.0 mg/mmol (43.48 mmol per gram Na).</summary>
    public static readonly Fraction MmolPerGramSodium = Fraction.Of(1000.0 / 23.0);
    /// <summary>[V] Peak intestinal water absorption rate: 1.0 L/h (0.8-1.2 L/h; Sawka 2007).</summary>
    public static readonly Fraction MaxGutWaterAbsorptionLPerHour = Fraction.Of(1.0);
    /// <summary>[D] Physical stomach fluid capacity before refusing another drink: 1.2 L.</summary>
    public static readonly VolumeL MaxGutWaterL = VolumeL.L(1.2);

    /// <summary>[V] Obligatory minimum urine flow (~0.5 L/day = 0.021 L/h; Sawka 2005).</summary>
    public static readonly Fraction ObligatoryUrineLPerHour = Fraction.Of(0.021);
    /// <summary>[V] Euhydrated baseline urine flow (~1.3 L/day = 0.055 L/h).</summary>
    public static readonly Fraction NormalUrineLPerHour = Fraction.Of(0.055);
    /// <summary>[V] Maximum free-water diuresis rate (~0.6 L/h when overhydrated).</summary>
    public static readonly Fraction MaxDiuresisLPerHour = Fraction.Of(0.60);

    // --- persisted state
    public VolumeL TotalBodyWaterL { get; internal set; } = BaselineWaterL;
    public Fraction TotalSodiumMmol { get; internal set; } = BaselineSodiumMmol;
    public VolumeL GutWaterL { get; internal set; } = VolumeL.Zero;
    public Fraction GutSodiumMmol { get; internal set; } = Fraction.Zero;
    /// <summary>[V] Pre-absorptive oropharyngeal/gastric thirst relief in [0, 1]
    /// (Figaro &amp; Mack 1997, Am J Physiol 272:R1740-R1746, PMID 9176371); rises on
    /// drinking and decays with tau = 1.25 h as plasma osmolality re-asserts thirst.</summary>
    public Fraction ThirstReliefFrac { get; internal set; } = Fraction.Zero;

    /// <summary>Plasma [Na+] in mmol/L (Edelman ratio: osmotic sodium / TBW).</summary>
    public ConcentrationMmolL PlasmaSodiumMmolL
    {
        get
        {
            Fraction Water = TotalBodyWaterL.Litres().Max(Fraction.Of(10.0));
            return ConcentrationMmolL.MmolL(TotalSodiumMmol / Water);
        }
    }

    /// <summary>Water deficit as a percent of 80 kg reference body mass (&gt;= 0).</summary>
    public Fraction DehydrationPct
    {
        get
        {
            Fraction DeficitL = (BaselineWaterL.Litres() - TotalBodyWaterL.Litres())
                .Max(Fraction.Zero);
            return Fraction.Of(100.0) * DeficitL / Energy.MassKg.Kg();
        }
    }

    /// <summary>Plasma volume relative to baseline (~2.5x fractional TBW loss;
    /// Costill &amp; Fink 1974).</summary>
    public Fraction PlasmaVolumeFrac
    {
        get
        {
            Fraction RelTbwLoss = (BaselineWaterL.Litres() - TotalBodyWaterL.Litres())
                / BaselineWaterL.Litres();
            return (Fraction.One - Fraction.Of(2.5) * RelTbwLoss)
                .LimitTo(Fraction.Of(0.65), Fraction.Of(1.10));
        }
    }

    /// <summary>Aerobic capacity multiplier from dehydration (&gt; 2% mass loss drops
    /// sustainable aerobic power ~4% per % lost; Cheuvront &amp; Kenefick 2014),
    /// hyponatremia (&lt; 134 mmol/L), and hypernatremia (&gt; 148 mmol/L).</summary>
    public Fraction HydrationPerformanceMultiplier()
    {
        double Tbw = TotalBodyWaterL.Litres().ToDisplayDouble();
        double DehyPct = System.Math.Max(0.0, 48.0 - Tbw) * 100.0 / 80.0;
        double DehyScale = DehyPct > 2.0
            ? System.Math.Clamp(1.0 - 0.04 * (DehyPct - 2.0), 0.55, 1.0)
            : 1.0;

        double Na = TotalSodiumMmol.ToDisplayDouble() / System.Math.Max(10.0, Tbw);
        double NaScale = Na < 134.0
            ? System.Math.Clamp(1.0 - 0.045 * (134.0 - Na), 0.45, 1.0)
            : Na > 148.0
                ? System.Math.Clamp(1.0 - 0.035 * (Na - 148.0), 0.45, 1.0)
                : 1.0;

        return Fraction.Of(System.Math.Min(DehyScale, NaScale));
    }

    /// <summary>Sweat rate suppression from hypohydration (&gt; 3% loss; Sawka).</summary>
    public Fraction SweatSuppressionMultiplier()
    {
        double DehyPct = System.Math.Max(0.0, 48.0 - TotalBodyWaterL.Litres().ToDisplayDouble())
            * 100.0 / 80.0;
        return DehyPct > 3.0
            ? Fraction.Of(System.Math.Clamp(1.0 - 0.11 * (DehyPct - 3.0), 0.45, 1.0))
            : Fraction.One;
    }

    /// <summary>Attempts to ingest fluid and dissolved sodium into the stomach.</summary>
    public bool TryDrink(VolumeL WaterL, MassKg SodiumMassKg, out string RefusalReason)
    {
        if (WaterL <= VolumeL.Zero && SodiumMassKg <= MassKg.Zero)
        {
            RefusalReason = "";
            return true;
        }
        if (WaterL > VolumeL.Zero && GutWaterL + WaterL > MaxGutWaterL)
        {
            RefusalReason = "stomach is too full to drink more right now";
            return false;
        }
        if (WaterL > VolumeL.Zero)
        {
            GutWaterL += WaterL;
            ThirstReliefFrac = (ThirstReliefFrac + WaterL.Litres() / Fraction.Of(0.5))
                .LimitTo(Fraction.Zero, Fraction.One);
        }
        if (SodiumMassKg > MassKg.Zero)
            GutSodiumMmol += SodiumMassKg.Kg() * Fraction.Of(1000.0) * MmolPerGramSodium;
        RefusalReason = "";
        return true;
    }

    /// <summary>Integrates gut water/sodium absorption, sweat/respiratory/insensible/renal
    /// losses, and metabolic water production over one tick (substepped at &lt;= 5 min
    /// for multi-hour step-size stability).</summary>
    public void Step(
        VolumeL SweatLossL,
        VolumeL RespiratoryWaterLossL,
        VolumeL InsensibleWaterLossL,
        VolumeL MetabolicWaterL,
        bool AmbientHydration,
        WorldHours ElapsedWorldHours)
    {
        double TotalHours = ElapsedWorldHours.Hours().ToDisplayDouble();
        if (TotalHours <= 0.0) return;

        double BaseWater = BaselineWaterL.Litres().ToDisplayDouble();
        double BaseNa = BaselineSodiumMmol.ToDisplayDouble();

        if (AmbientHydration)
        {
            double TbwA = TotalBodyWaterL.Litres().ToDisplayDouble();
            double NaA = TotalSodiumMmol.ToDisplayDouble();
            double WaterErr = BaseWater - TbwA;
            double NaErr = BaseNa - NaA;
            if (System.Math.Abs(WaterErr) > 1e-9 || System.Math.Abs(NaErr) > 1e-6)
            {
                double Relax = 1.0 - System.Math.Exp(-TotalHours * 2.0);
                TotalBodyWaterL = VolumeL.L(TbwA + WaterErr * Relax);
                TotalSodiumMmol = Fraction.Of(NaA + NaErr * Relax);
            }
            // Still clear gut fluid/sodium and thirst relief smoothly even in ambient mode.
            double GutWA = GutWaterL.Litres().ToDisplayDouble();
            if (GutWA > 0.0)
                GutWaterL = VolumeL.L(System.Math.Max(0.0, GutWA - MaxGutWaterAbsorptionLPerHour.ToDisplayDouble() * TotalHours));
            double GutNaA = GutSodiumMmol.ToDisplayDouble();
            if (GutNaA > 0.0)
                GutSodiumMmol = Fraction.Of(System.Math.Max(0.0, GutNaA - 180.0 * TotalHours));
            double RelA = ThirstReliefFrac.ToDisplayDouble();
            if (RelA > 1e-6)
                ThirstReliefFrac = Fraction.Of(RelA * System.Math.Exp(-TotalHours / 1.25));
            return;
        }

        const double MaxStepHours = 5.0 / 60.0;
        int Substeps = TotalHours > MaxStepHours
            ? System.Math.Min(288, (int)System.Math.Ceiling(TotalHours / MaxStepHours))
            : 1;
        double Hours = TotalHours / Substeps;
        double SweatSub = SweatLossL.Litres().ToDisplayDouble() / Substeps;
        double RespSub = RespiratoryWaterLossL.Litres().ToDisplayDouble() / Substeps;
        double InsensSub = InsensibleWaterLossL.Litres().ToDisplayDouble() / Substeps;
        double MetSub = MetabolicWaterL.Litres().ToDisplayDouble() / Substeps;

        double Tbw = TotalBodyWaterL.Litres().ToDisplayDouble();
        double NaTotal = TotalSodiumMmol.ToDisplayDouble();
        double GutW = GutWaterL.Litres().ToDisplayDouble();
        double GutNa = GutSodiumMmol.ToDisplayDouble();
        double SweatNaConc = SweatSodiumMmolL.MmolPerL().ToDisplayDouble();
        double NormalUrine = NormalUrineLPerHour.ToDisplayDouble();
        double ObligatoryUrine = ObligatoryUrineLPerHour.ToDisplayDouble();
        double MaxDiuresis = MaxDiuresisLPerHour.ToDisplayDouble();
        double MaxAbsLPerH = MaxGutWaterAbsorptionLPerHour.ToDisplayDouble();
        double RefMassKg = Energy.MassKg.Kg().ToDisplayDouble();

        for (int s = 0; s < Substeps; s++)
        {
            // 1. Gastric water & sodium absorption: water absorbs up to 1.0 L/h;
            // dry salty meals also absorb sodium directly (~180 mmol/h) without stalling.
            double AbsorbedW = 0.0;
            double AbsorbedNa = 0.0;
            if (GutW > 0.0)
            {
                AbsorbedW = System.Math.Min(GutW, MaxAbsLPerH * Hours);
                double Share = AbsorbedW / GutW;
                AbsorbedNa = System.Math.Min(GutNa * Share, 180.0 * Hours);
                GutW = System.Math.Max(0.0, GutW - AbsorbedW);
                GutNa = System.Math.Max(0.0, GutNa - AbsorbedNa);
            }
            else if (GutNa > 0.0)
            {
                AbsorbedNa = System.Math.Min(GutNa, 180.0 * Hours);
                GutNa = System.Math.Max(0.0, GutNa - AbsorbedNa);
            }

            // 2. Renal output: baroreceptor hypovolemic AVP overrides osmotic diuresis when
            // dehydrated (volume conservation takes priority; Hew-Butler et al. 2015).
            double SweatNa = SweatNaConc * SweatSub;
            double NaMmolL = NaTotal / System.Math.Max(10.0, Tbw);
            double ExcessW = Tbw - BaseWater;
            double DehyPct = System.Math.Max(0.0, BaseWater - Tbw) * 100.0 / RefMassKg;
            double DehyFrac = System.Math.Clamp(DehyPct / 3.0, 0.0, 1.0);
            double BaseUrineRate = NormalUrine - (NormalUrine - ObligatoryUrine) * DehyFrac;

            // Free-water diuresis only runs when volume is adequate (fades to 0 by -1.2 L deficit).
            double VolumeGate = System.Math.Clamp((ExcessW + 1.2) / 1.2, 0.0, 1.0);
            double OverDrive = (System.Math.Max(0.0, ExcessW) * 0.45
                + System.Math.Max(0.0, 137.0 - NaMmolL) * 0.05) * VolumeGate;
            double UrineRate = System.Math.Clamp(BaseUrineRate + OverDrive, ObligatoryUrine, MaxDiuresis);
            double UrineL = UrineRate * Hours;
            // Aldosterone sodium conservation drops urine [Na+] down to ~2 mmol/L when hyponatremic.
            double UrineNaConc = System.Math.Clamp(60.0 + 12.0 * (NaMmolL - 140.0), 2.0, 180.0);
            double UrineNa = UrineNaConc * UrineL;

            Tbw = System.Math.Clamp(Tbw + AbsorbedW + MetSub - SweatSub - RespSub - InsensSub - UrineL, 34.0, 56.0);
            NaTotal = System.Math.Clamp(NaTotal + AbsorbedNa - SweatNa - UrineNa, 4000.0, 9500.0);
        }

        TotalBodyWaterL = VolumeL.L(Tbw);
        TotalSodiumMmol = Fraction.Of(NaTotal);
        GutWaterL = VolumeL.L(GutW);
        GutSodiumMmol = Fraction.Of(GutNa);

        double Relief = ThirstReliefFrac.ToDisplayDouble();
        if (Relief > 1e-6)
        {
            double NextRelief = Relief * System.Math.Exp(-TotalHours / 1.25);
            ThirstReliefFrac = NextRelief < 1e-4 ? Fraction.Zero : Fraction.Of(NextRelief);
        }
    }

    /// <summary>Plain-English thirst / hydration / sodium readout, or null when fine.</summary>
    public string? HydrationFeltWord()
    {
        double Na = PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble();
        double Dehy = DehydrationPct.ToDisplayDouble();
        bool RecentlyDrank = ThirstReliefFrac.ToDisplayDouble() > 0.35
            || GutWaterL.Litres().ToDisplayDouble() > 0.15;

        if (Dehy >= 8.0)
            return "severely dehydrated — dizzy, close to collapse";
        if (Na <= 126.0)
            return "severe low sodium — confused, nauseous";
        if (Na >= 158.0)
            return "severe high sodium — intensely parched, dizzy";
        if (Na <= 132.0)
            return "low sodium — queasy, foggy";
        if (Na >= 150.0)
            return "high sodium — intensely thirsty";
        if (Dehy >= 4.5)
            return "badly dehydrated — parched";
        if (Dehy >= 2.6)
            return RecentlyDrank
                ? "dehydrated — thirst easing"
                : "dehydrated — strong thirst";
        if (Dehy >= 1.5 || Na >= 144.0)
            return RecentlyDrank
                ? "thirst easing"
                : "thirsty";
        return null;
    }

    public void CopyFrom(HydrationState Other)
    {
        TotalBodyWaterL = Other.TotalBodyWaterL;
        TotalSodiumMmol = Other.TotalSodiumMmol;
        GutWaterL = Other.GutWaterL;
        GutSodiumMmol = Other.GutSodiumMmol;
        ThirstReliefFrac = Other.ThirstReliefFrac;
    }
}

/// <summary>
/// Aerobic &amp; cardiovascular readouts: heart rate (with onset/recovery kinetics,
/// thermal drift, and dehydration/plasma-volume drift), biphasic breathing rate
/// across the ventilatory threshold, and tunnel vision near the intensity ceiling.
/// </summary>
internal sealed class CardioState
{
    /// <summary>[D] Resting awake heart rate: 60 bpm.</summary>
    public static readonly RateBpm RestingHrBpm = RateBpm.Bpm(60.0);
    /// <summary>[V] Sleeping resting heart rate (~8 bpm nocturnal vagal drop): 52 bpm.</summary>
    public static readonly RateBpm SleepHrBpm = RateBpm.Bpm(52.0);
    /// <summary>[V] Max heart rate (~30 yr adult; Tanaka 2001: 208 - 0.7*26): 190 bpm.</summary>
    public static readonly RateBpm MaxHrBpm = RateBpm.Bpm(190.0);
    /// <summary>[V] Resting awake breathing rate (breaths/min): 14 (normal 12-16).</summary>
    public static readonly RateBpm RestBreathingBpm = RateBpm.Bpm(14.0);
    /// <summary>[V] Peak exercise breathing rate (breaths/min): 56.</summary>
    public static readonly RateBpm MaxBreathingBpm = RateBpm.Bpm(56.0);
    /// <summary>[V] Ventilatory threshold as a fraction of effective VO2max: 0.65.</summary>
    public static readonly Fraction VentilatoryThresholdFrac = Fraction.Of(0.65);

    /// <summary>[V] Bi-exponential heart rate and breathing recovery kinetics
    /// for a baseline healthy adult (Imai et al. 1994 PMID 7930286, Cole et al.
    /// 1999, Pierpont &amp; Voth 2004, Peçanha et al. 2014 PMID 24494748, Short
    /// &amp; Sedlock 1997, Whipp &amp; Ward 1990, Nicolò et al. 2017/2020): fast HR
    /// rise (30 s) and vagal/early-sympathetic recovery (85 s) over a slow
    /// sympathetic/EPOC elevation (up to +52 bpm, rise 45 s, fall 420 s) coupled
    /// to anaerobic reserve debt; breathing follows Phase II ventilatory kinetics
    /// (50 s rise, 65 s fall) over an EPOC + W' oxygen-debt tail.</summary>
    public static readonly WorldSeconds HrRiseTauSec = WorldSeconds.Seconds(30.0);
    public static readonly WorldSeconds HrFallTauSec = WorldSeconds.Seconds(85.0);
    public static readonly WorldSeconds SympatheticRiseTauSec = WorldSeconds.Seconds(45.0);
    public static readonly WorldSeconds SympatheticFallTauSec = WorldSeconds.Seconds(420.0);
    public static readonly RateBpm MaxSympatheticTailBpm = RateBpm.Bpm(52.0);
    public static readonly WorldSeconds BreathRiseTauSec = WorldSeconds.Seconds(50.0);
    public static readonly WorldSeconds BreathFallTauSec = WorldSeconds.Seconds(65.0);
    /// <summary>[D] Tunnel vision smoothing time constant (seconds): 25 s.</summary>
    public static readonly WorldSeconds VisionTauSec = WorldSeconds.Seconds(25.0);

    // --- persisted state
    public RateBpm HeartRateBpm { get; internal set; } = RestingHrBpm;
    /// <summary>Slow sympathetic / catecholamine / EPOC heart-rate elevation (bpm)
    /// that builds during sustained exertion and withdraws slowly post-exercise.</summary>
    public RateBpm SympatheticHrBpm { get; internal set; } = RateBpm.Zero;
    public RateBpm BreathingRateBpm { get; internal set; } = RestBreathingBpm;
    /// <summary>Tunnel vision severity in [0, 1] (0 clear, 1 graying out).</summary>
    public Fraction TunnelVisionFrac { get; internal set; } = Fraction.Zero;

    /// <summary>Integrates heart rate, breathing rate, and tunnel vision using
    /// &lt;= 5 s internal substeps so coupled bi-exponential recovery stays
    /// step-size invariant across 0.25 s and 60 s ticks.</summary>
    public void Step(
        PowerW TotalMetabolicWatts,
        PowerW BasalAwakeWatts,
        PowerW FreshVo2maxWatts,
        bool Sleeping,
        TempC CoreTempC,
        Fraction DehydrationPct,
        ConcentrationMmolL PlasmaSodiumMmolL,
        ReserveTankPct LegsTankPct,
        ReserveTankPct LegsTankCeilingPct,
        WorldHours WalkedHoursSinceSleep,
        WorldHours ElapsedWorldHours,
        TempC? SkinTempC = null)
    {
        double TotalSec = ElapsedWorldHours.Hours().ToDisplayDouble() * 3600.0;
        if (TotalSec <= 0.0) return;

        double BasalW = BasalAwakeWatts.W().ToDisplayDouble();
        double CoreC = CoreTempC.Celsius().ToDisplayDouble();
        double SkinC = (SkinTempC ?? ThermalState.NeutralSkinTempC).Celsius().ToDisplayDouble();
        double Dehy = DehydrationPct.ToDisplayDouble();
        double WalkedH = WalkedHoursSinceSleep.Hours().ToDisplayDouble();
        double NaMmolL = PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble();

        // Base aerobic intensity against fresh (lean-scaled) VO2max so heat and
        // dehydration drift enter once via ThermalDrift + DehyDrift without
        // double-counting or a discontinuity at 35.5 °C.
        double SpanW = System.Math.Max(200.0, FreshVo2maxWatts.W().ToDisplayDouble() - BasalW);
        double Intensity = System.Math.Clamp(
            (TotalMetabolicWatts.W().ToDisplayDouble() - BasalW) / SpanW, 0.0, 1.15);

        double RestHr = RestingHrBpm.PerMin().ToDisplayDouble();
        double MaxHr = MaxHrBpm.PerMin().ToDisplayDouble();
        double LegsPct = LegsTankPct.Percent().ToDisplayDouble();
        double LegsCeil = System.Math.Max(20.0, LegsTankCeilingPct.Percent().ToDisplayDouble());
        // Acute W' oxygen debt is deficit below the tank's current ceiling (0 once refilled!).
        double LegsDebtFrac = System.Math.Clamp((LegsCeil - LegsPct) / LegsCeil, 0.0, 1.0);

        double SympDrive = System.Math.Max(
            System.Math.Clamp((Intensity - 0.18) / 0.78, 0.0, 1.0),
            0.70 * LegsDebtFrac);
        double TargetSymp = MaxSympatheticTailBpm.PerMin().ToDisplayDouble() * SympDrive;
        double BaseHr = Sleeping ? SleepHrBpm.PerMin().ToDisplayDouble() : RestHr;
        double ThermalDrift = 9.5 * System.Math.Max(0.0, CoreC - 37.0);
        double DehyDrift = 6.0 * Dehy;
        double DayDrift = 0.5 * System.Math.Min(12.0, WalkedH);
        double ColdSlow = 10.0 * System.Math.Max(0.0, 34.5 - CoreC);
        // Acute peripheral cold-stress sympathetic activation (Tipton 1989 / Castellani & Young 2016),
        // fading out as hypothermic bradycardia dominates below 34.5 °C core.
        double ColdCoreGate = System.Math.Clamp((CoreC - 33.5) / 1.5, 0.0, 1.0);
        double ColdSkinDrop = System.Math.Max(0.0, 30.5 - SkinC);
        double ColdSympHr = Sleeping ? 0.0 : System.Math.Min(15.0, 1.5 * ColdSkinDrop) * ColdCoreGate;
        double ColdSympBreath = Sleeping ? 0.0 : System.Math.Min(4.0, 0.35 * ColdSkinDrop) * ColdCoreGate;

        double BaseBreath = Sleeping ? 12.0 : RestBreathingBpm.PerMin().ToDisplayDouble();
        double Vt = VentilatoryThresholdFrac.ToDisplayDouble();
        double MaxBreath = MaxBreathingBpm.PerMin().ToDisplayDouble();
        double AerobicIntensity = System.Math.Min(Intensity, 1.0);
        double EffortBreath = AerobicIntensity <= Vt
            ? BaseBreath + (30.0 - BaseBreath) * (AerobicIntensity / Vt)
            : 30.0 + (MaxBreath - 30.0) * ((AerobicIntensity - Vt) / (1.0 - Vt));
        double BreathThermal = 3.0 * System.Math.Max(0.0, CoreC - 38.0)
            - 4.0 * System.Math.Max(0.0, 33.5 - CoreC);

        // Exertional tunnel vision only develops near anaerobic exhaustion (LegsPct < 35%)
        // at peak intensity — never 30 seconds into fresh exertion.
        double HighEffort = System.Math.Clamp((Intensity - 0.88) / 0.22, 0.0, 1.0);
        double ExhaustionDrive = System.Math.Clamp((35.0 - LegsPct) / 30.0, 0.0, 1.0);
        double HeatVision = System.Math.Clamp((CoreC - 39.0) / 1.5, 0.0, 1.0);
        double DehyVision = System.Math.Clamp((Dehy - 5.0) / 5.0, 0.0, 1.0);
        double NaVision = System.Math.Max(
            System.Math.Clamp((132.0 - NaMmolL) / 8.0, 0.0, 1.0),
            System.Math.Clamp((NaMmolL - 150.0) / 12.0, 0.0, 1.0));
        double VisionTarget = System.Math.Clamp(
            System.Math.Max(
                System.Math.Max(0.75 * HighEffort * ExhaustionDrive, 0.75 * HeatVision),
                System.Math.Max(0.55 * DehyVision, 0.65 * NaVision)),
            0.0, 1.0);

        int Substeps = TotalSec > 5.0 ? System.Math.Min(120, (int)System.Math.Ceiling(TotalSec / 5.0)) : 1;
        double DtSec = TotalSec / Substeps;
        double SympRiseTau = SympatheticRiseTauSec.Seconds().ToDisplayDouble();
        double SympFallTau = SympatheticFallTauSec.Seconds().ToDisplayDouble();
        double HrRiseTau = HrRiseTauSec.Seconds().ToDisplayDouble();
        double HrFallTau = HrFallTauSec.Seconds().ToDisplayDouble();
        double BrRiseTau = BreathRiseTauSec.Seconds().ToDisplayDouble();
        double BrFallTau = BreathFallTauSec.Seconds().ToDisplayDouble();
        double VisTau = VisionTauSec.Seconds().ToDisplayDouble();

        double CurSymp = SympatheticHrBpm.PerMin().ToDisplayDouble();
        double CurHr = HeartRateBpm.PerMin().ToDisplayDouble();
        double CurBreath = BreathingRateBpm.PerMin().ToDisplayDouble();
        double CurVis = TunnelVisionFrac.ToDisplayDouble();

        for (int s = 0; s < Substeps; s++)
        {
            CurSymp = RelaxD(CurSymp, TargetSymp, DtSec, TargetSymp > CurSymp ? SympRiseTau : SympFallTau);
            double EffortHr = System.Math.Max((MaxHr - RestHr) * Intensity, CurSymp);
            double TargetHr = System.Math.Clamp(
                BaseHr + EffortHr + ThermalDrift + DehyDrift + DayDrift + ColdSympHr - ColdSlow, 30.0, MaxHr);
            CurHr = RelaxD(CurHr, TargetHr, DtSec, TargetHr > CurHr ? HrRiseTau : HrFallTau);

            double EpocBreath = System.Math.Max(0.24 * CurSymp, 10.0 * LegsDebtFrac);
            double BreathTarget = System.Math.Clamp(
                System.Math.Max(EffortBreath, BaseBreath + EpocBreath) + BreathThermal + ColdSympBreath, 8.0, 58.0);
            CurBreath = RelaxD(CurBreath, BreathTarget, DtSec, BreathTarget > CurBreath ? BrRiseTau : BrFallTau);

            CurVis = RelaxD(CurVis, VisionTarget, DtSec, VisTau);
        }

        SympatheticHrBpm = RateBpm.Bpm(CurSymp);
        HeartRateBpm = RateBpm.Bpm(CurHr);
        BreathingRateBpm = RateBpm.Bpm(CurBreath);
        TunnelVisionFrac = Fraction.Of(CurVis);
    }

    private static double RelaxD(double Current, double Target, double DtSec, double TauSec)
    {
        if (System.Math.Abs(Target - Current) < 1e-7) return Target;
        return Current + (Target - Current) * (1.0 - System.Math.Exp(-DtSec / TauSec));
    }

    /// <summary>Plain-English cardiovascular / breathing readout when elevated, or null at ease.</summary>
    public string? CardioFeltWord()
    {
        if (TunnelVisionFrac >= Fraction.Of(0.45))
            return HeartRateBpm >= RateBpm.Bpm(150.0)
                ? "tunnel vision — pulse hammering"
                : "tunnel vision — lightheaded";
        if (HeartRateBpm >= RateBpm.Bpm(172.0))
            return "heart hammering";
        if (HeartRateBpm >= RateBpm.Bpm(148.0))
            return "pulse racing";
        if (HeartRateBpm >= RateBpm.Bpm(122.0))
            return "heart working hard";
        return null;
    }

    public void CopyFrom(CardioState Other)
    {
        HeartRateBpm = Other.HeartRateBpm;
        SympatheticHrBpm = Other.SympatheticHrBpm;
        BreathingRateBpm = Other.BreathingRateBpm;
        TunnelVisionFrac = Other.TunnelVisionFrac;
    }
}
