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
    /// <summary>[V] Effective osmotic exchangeable sodium pool (48.0 L x 140 mmol/L = 6,720 mmol).</summary>
    public static readonly SoluteMmol BaselineSodiumMmol = SoluteMmol.Mmol(6720.0);
    /// <summary>[V] Mid-band sweat sodium concentration: 40 mmol/L (35-50 mmol/L; Baker 2017).</summary>
    public static readonly ConcentrationMmolL SweatSodiumMmolL = ConcentrationMmolL.MmolL(40.0);
    /// <summary>[V] Molar mass of sodium: 23.0 mg/mmol (43.48 mmol per gram Na).</summary>
    public static readonly Fraction MmolPerGramSodium = Fraction.Of(1000.0 / 23.0);
    /// <summary>[V] Peak intestinal water absorption rate: 1.0 L/h (0.8-1.2 L/h; Sawka 2007).</summary>
    public static readonly VolumeRateLPerHour MaxGutWaterAbsorptionLPerHour = VolumeRateLPerHour.LPerHour(1.0);
    /// <summary>[D] Physical stomach fluid capacity before refusing another drink: 1.2 L.</summary>
    public static readonly VolumeL MaxGutWaterL = VolumeL.L(1.2);

    /// <summary>[V] Obligatory minimum urine flow (~0.5 L/day = 0.021 L/h; Sawka 2005).</summary>
    public static readonly VolumeRateLPerHour ObligatoryUrineLPerHour = VolumeRateLPerHour.LPerHour(0.021);
    /// <summary>[V] Euhydrated baseline urine flow (~1.3 L/day = 0.055 L/h).</summary>
    public static readonly VolumeRateLPerHour NormalUrineLPerHour = VolumeRateLPerHour.LPerHour(0.055);
    /// <summary>[V] Maximum free-water diuresis rate (~0.6 L/h when overhydrated).</summary>
    public static readonly VolumeRateLPerHour MaxDiuresisLPerHour = VolumeRateLPerHour.LPerHour(0.60);

    // --- persisted state
    public VolumeL TotalBodyWaterL { get; internal set; } = BaselineWaterL;
    internal SoluteMmol TotalSodium { get; set; } = BaselineSodiumMmol;
    public Fraction TotalSodiumMmol
    {
        get => TotalSodium.Millimoles();
        internal set => TotalSodium = SoluteMmol.FromArithmetic(value);
    }
    public VolumeL GutWaterL { get; internal set; } = VolumeL.Zero;
    internal SoluteMmol GutSodium { get; set; } = SoluteMmol.Zero;
    public Fraction GutSodiumMmol
    {
        get => GutSodium.Millimoles();
        internal set => GutSodium = SoluteMmol.FromArithmetic(value);
    }
    /// <summary>[V] Pre-absorptive oropharyngeal/gastric thirst relief in [0, 1]
    /// (Figaro &amp; Mack 1997, Am J Physiol 272:R1740-R1746, PMID 9176371); rises on
    /// drinking and decays with tau = 1.25 h as plasma osmolality re-asserts thirst.</summary>
    public Fraction ThirstReliefFrac { get; internal set; } = Fraction.Zero;

    /// <summary>Plasma [Na+] in mmol/L (Edelman ratio: osmotic sodium / TBW).</summary>
    public ConcentrationMmolL PlasmaSodiumMmolL
        => TotalSodium / VolumeL.Max(TotalBodyWaterL, VolumeL.L(10.0));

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
        Fraction DehyPct = DehydrationPct;
        Fraction DehyScale = DehyPct > Fraction.Of(2.0)
            ? (Fraction.One - Fraction.Of(0.04) * (DehyPct - Fraction.Of(2.0)))
                .LimitTo(Fraction.Of(0.55), Fraction.One)
            : Fraction.One;

        ConcentrationMmolL Na = PlasmaSodiumMmolL;
        Fraction NaScale = Na < ConcentrationMmolL.MmolL(134.0)
            ? (Fraction.One - Fraction.Of(0.045) * (Fraction.Of(134.0) - Na.MmolPerL()))
                .LimitTo(Fraction.Of(0.45), Fraction.One)
            : Na > ConcentrationMmolL.MmolL(148.0)
                ? (Fraction.One - Fraction.Of(0.035) * (Na.MmolPerL() - Fraction.Of(148.0)))
                    .LimitTo(Fraction.Of(0.45), Fraction.One)
                : Fraction.One;

        return DehyScale.Min(NaScale);
    }

    /// <summary>Sweat rate suppression from hypohydration (&gt; 3% loss; Sawka).</summary>
    public Fraction SweatSuppressionMultiplier()
    {
        Fraction DehyPct = DehydrationPct;
        return DehyPct > Fraction.Of(3.0)
            ? (Fraction.One - Fraction.Of(0.11) * (DehyPct - Fraction.Of(3.0)))
                .LimitTo(Fraction.Of(0.45), Fraction.One)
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
                .Limit01();
        }
        if (SodiumMassKg > MassKg.Zero)
        {
            MassG SodiumG = MassG.From(SodiumMassKg);
            GutSodium += SoluteMmol.FromArithmetic(SodiumG.Grams() * MmolPerGramSodium);
        }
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
        if (ElapsedWorldHours <= WorldHours.Zero) return;

        if (AmbientHydration)
        {
            Fraction WaterErr = BaselineWaterL.Litres() - TotalBodyWaterL.Litres();
            Fraction NaErr = BaselineSodiumMmol.Millimoles() - TotalSodium.Millimoles();
            if (WaterErr.Abs() > Fraction.Zero || NaErr.Abs() > Fraction.Of(1e-6))
            {
                Fraction Relax = Fraction.One - (-(ElapsedWorldHours.Hours() * Fraction.Of(2.0))).Exp();
                TotalBodyWaterL = VolumeL.L(TotalBodyWaterL.Litres() + WaterErr * Relax);
                TotalSodium = SoluteMmol.FromArithmetic(TotalSodium.Millimoles() + NaErr * Relax);
            }
            // Still clear gut fluid/sodium and thirst relief smoothly even in ambient mode.
            if (GutWaterL > VolumeL.Zero)
                GutWaterL = VolumeL.Max(VolumeL.Zero,
                    GutWaterL - MaxGutWaterAbsorptionLPerHour * ElapsedWorldHours);
            if (GutSodium > SoluteMmol.Zero)
                GutSodium = SoluteMmol.FromArithmetic(
                    (GutSodium.Millimoles() - Fraction.Of(180.0) * ElapsedWorldHours.Hours())
                        .Max(Fraction.Zero));
            DecayThirstRelief(ElapsedWorldHours, SnapTinyToZero: false);
            return;
        }

        WorldHours MaxStepHours = WorldHours.Hours(Fraction.Of(5.0 / 60.0));
        int Substeps = ElapsedWorldHours > MaxStepHours
            ? ModelMath.CeilingSubsteps(ElapsedWorldHours / MaxStepHours, 288)
            : 1;
        Fraction InvSubsteps = Fraction.One / Fraction.Of(Substeps);
        WorldHours SubHours = ElapsedWorldHours * InvSubsteps;
        VolumeL SweatSub = SweatLossL * InvSubsteps;
        VolumeL RespSub = RespiratoryWaterLossL * InvSubsteps;
        VolumeL InsensSub = InsensibleWaterLossL * InvSubsteps;
        VolumeL MetSub = MetabolicWaterL * InvSubsteps;

        VolumeL Tbw = TotalBodyWaterL;
        SoluteMmol NaTotal = TotalSodium;
        VolumeL GutW = GutWaterL;
        SoluteMmol GutNa = GutSodium;
        Fraction RefMassKg = Energy.MassKg.Kg();
        SoluteMmol MaxSodiumAbsPerSub = SoluteMmol.FromArithmetic(Fraction.Of(180.0) * SubHours.Hours());
        VolumeL MinTbwForNa = VolumeL.L(10.0);

        for (int s = 0; s < Substeps; s++)
        {
            // 1. Gastric water & sodium absorption: water absorbs up to 1.0 L/h;
            // dry salty meals also absorb sodium directly (~180 mmol/h) without stalling.
            VolumeL AbsorbedW = VolumeL.Zero;
            SoluteMmol AbsorbedNa = SoluteMmol.Zero;
            if (GutW > VolumeL.Zero)
            {
                AbsorbedW = VolumeL.Min(GutW, MaxGutWaterAbsorptionLPerHour * SubHours);
                Fraction Share = AbsorbedW / GutW;
                AbsorbedNa = SoluteMmol.Min(GutNa * Share, MaxSodiumAbsPerSub);
                GutW = VolumeL.Max(VolumeL.Zero, GutW - AbsorbedW);
                GutNa = SoluteMmol.Max(SoluteMmol.Zero, GutNa - AbsorbedNa);
            }
            else if (GutNa > SoluteMmol.Zero)
            {
                AbsorbedNa = SoluteMmol.Min(GutNa, MaxSodiumAbsPerSub);
                GutNa = SoluteMmol.Max(SoluteMmol.Zero, GutNa - AbsorbedNa);
            }

            // 2. Renal output: baroreceptor hypovolemic AVP overrides osmotic diuresis when
            // dehydrated (volume conservation takes priority; Hew-Butler et al. 2015).
            SoluteMmol SweatNa = SoluteMmol.FromArithmetic(SweatSodiumMmolL * SweatSub);
            ConcentrationMmolL NaMmolL = NaTotal / VolumeL.Max(Tbw, MinTbwForNa);
            Fraction ExcessW = Tbw.Litres() - BaselineWaterL.Litres();
            Fraction DehyPct = (BaselineWaterL.Litres() - Tbw.Litres()).Max(Fraction.Zero)
                * Fraction.Of(100.0) / RefMassKg;
            Fraction DehyFrac = (DehyPct / Fraction.Of(3.0)).Limit01();
            VolumeRateLPerHour BaseUrineRate = NormalUrineLPerHour
                - (NormalUrineLPerHour - ObligatoryUrineLPerHour) * DehyFrac;

            // Free-water diuresis only runs when volume is adequate (fades to 0 by -1.2 L deficit).
            Fraction VolumeGate = ((ExcessW + Fraction.Of(1.2)) / Fraction.Of(1.2)).Limit01();
            Fraction OverDriveLPerH = (ExcessW.Max(Fraction.Zero) * Fraction.Of(0.45)
                + (Fraction.Of(137.0) - NaMmolL.MmolPerL()).Max(Fraction.Zero) * Fraction.Of(0.05))
                * VolumeGate;
            VolumeRateLPerHour UrineRate = VolumeRateLPerHour.LPerHour(
                (BaseUrineRate.LitresPerHour() + OverDriveLPerH)
                    .LimitTo(ObligatoryUrineLPerHour.LitresPerHour(), MaxDiuresisLPerHour.LitresPerHour()));
            VolumeL UrineL = UrineRate * SubHours;
            // Aldosterone sodium conservation drops urine [Na+] down to ~2 mmol/L when hyponatremic.
            ConcentrationMmolL UrineNaConc = ConcentrationMmolL.MmolL(
                (Fraction.Of(60.0) + Fraction.Of(12.0) * (NaMmolL.MmolPerL() - Fraction.Of(140.0)))
                    .LimitTo(Fraction.Of(2.0), Fraction.Of(180.0)));
            SoluteMmol UrineNa = SoluteMmol.FromArithmetic(UrineNaConc * UrineL);

            Tbw = VolumeL.L(
                (Tbw.Litres() + AbsorbedW.Litres() + MetSub.Litres()
                    - SweatSub.Litres() - RespSub.Litres() - InsensSub.Litres() - UrineL.Litres())
                .LimitTo(Fraction.Of(34.0), Fraction.Of(56.0)));
            NaTotal = SoluteMmol.Mmol(
                (NaTotal.Millimoles() + AbsorbedNa.Millimoles() - SweatNa.Millimoles() - UrineNa.Millimoles())
                .LimitTo(Fraction.Of(4000.0), Fraction.Of(9500.0)));
        }

        TotalBodyWaterL = Tbw;
        TotalSodium = NaTotal;
        GutWaterL = GutW;
        GutSodium = GutNa;

        DecayThirstRelief(ElapsedWorldHours, SnapTinyToZero: true);
    }

    private void DecayThirstRelief(WorldHours ElapsedWorldHours, bool SnapTinyToZero)
    {
        if (ThirstReliefFrac <= Fraction.Of(1e-6)) return;
        Fraction NextRelief = ThirstReliefFrac
            * (-(ElapsedWorldHours.Hours() / Fraction.Of(1.25))).Exp();
        ThirstReliefFrac = SnapTinyToZero && NextRelief < Fraction.Of(1e-4)
            ? Fraction.Zero
            : NextRelief;
    }

    /// <summary>Plain-English thirst / hydration / sodium readout, or null when fine.</summary>
    public string? HydrationFeltWord()
    {
        ConcentrationMmolL Na = PlasmaSodiumMmolL;
        Fraction Dehy = DehydrationPct;
        bool RecentlyDrank = ThirstReliefFrac > Fraction.Of(0.35)
            || GutWaterL > VolumeL.L(0.15);

        if (Dehy >= Fraction.Of(8.0))
            return "severely dehydrated — dizzy, close to collapse";
        if (Na <= ConcentrationMmolL.MmolL(126.0))
            return "severe low sodium — confused, nauseous";
        if (Na >= ConcentrationMmolL.MmolL(158.0))
            return "severe high sodium — intensely parched, dizzy";
        if (Na <= ConcentrationMmolL.MmolL(132.0))
            return "low sodium — queasy, foggy";
        if (Na >= ConcentrationMmolL.MmolL(150.0))
            return "high sodium — intensely thirsty";
        if (Dehy >= Fraction.Of(4.5))
            return "badly dehydrated — parched";
        if (Dehy >= Fraction.Of(2.6))
            return RecentlyDrank
                ? "dehydrated — thirst easing"
                : "dehydrated — strong thirst";
        if (Dehy >= Fraction.Of(1.5) || Na >= ConcentrationMmolL.MmolL(144.0))
            return RecentlyDrank
                ? "thirst easing"
                : "thirsty";
        return null;
    }

    public void CopyFrom(HydrationState Other)
    {
        TotalBodyWaterL = Other.TotalBodyWaterL;
        TotalSodium = Other.TotalSodium;
        GutWaterL = Other.GutWaterL;
        GutSodium = Other.GutSodium;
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
    /// <summary>[V] Barometric pressure threshold (~1,500 m ASL) below which acute
    /// hypoxic ventilatory drive elevates breathing rate (kPa): 84.5.</summary>
    public static readonly PressureKpa HypoxicVentDriveThresholdKpa = PressureKpa.Kpa(84.5);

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
        TempC? SkinTempC = null,
        Meter? ElevationAslMeters = null,
        PressureKpa? StationPressureKpa = null)
    {
        WorldSeconds TotalSec = ElapsedWorldHours.ToWorldSeconds();
        if (TotalSec <= WorldSeconds.Zero) return;

        TempC SkinC = SkinTempC ?? ThermalState.NeutralSkinTempC;
        Meter ElevAsl = ElevationAslMeters ?? Meter.Zero;
        PressureKpa StationP = StationPressureKpa
            ?? (ElevAsl == Meter.Zero
                ? EnvironmentState.StandardSeaLevelPressureKpa
                : EnvironmentState.StandardBarometricPressureAtAsl(ElevAsl));
        Fraction HypoxiaScale = BodyState.HypoxiaAerobicMultiplierFor(ElevAsl);
        PowerW AltitudeVo2maxWatts = FreshVo2maxWatts * HypoxiaScale;

        // Base aerobic intensity against altitude-adjusted fresh (lean-scaled) VO2max so heat and
        // dehydration drift enter once via ThermalDrift + DehyDrift without double-counting.
        PowerW SpanW = PowerW.Max(PowerW.W(Fraction.Of(200.0)), AltitudeVo2maxWatts - BasalAwakeWatts);
        Fraction Intensity = ((TotalMetabolicWatts - BasalAwakeWatts) / SpanW)
            .LimitTo(Fraction.Zero, Fraction.Of(1.15));

        Fraction LegsPct = LegsTankPct.Percent();
        Fraction LegsCeil = LegsTankCeilingPct.Percent().Max(Fraction.Of(20.0));
        // Acute W' oxygen debt is deficit below the tank's current ceiling (0 once refilled!).
        Fraction LegsDebtFrac = ((LegsCeil - LegsPct) / LegsCeil).Limit01();

        Fraction SympDrive = (((Intensity - Fraction.Of(0.18)) / Fraction.Of(0.78)).Limit01())
            .Max(Fraction.Of(0.70) * LegsDebtFrac);
        RateBpm TargetSymp = MaxSympatheticTailBpm * SympDrive;
        RateBpm BaseHr = Sleeping ? SleepHrBpm : RestingHrBpm;
        Fraction ThermalDrift = Fraction.Of(8.5) * (CoreTempC - TempC.C(37.0)).Max(Fraction.Zero);
        Fraction DehyDrift = Fraction.Of(5.5) * DehydrationPct;
        Fraction DayDrift = Fraction.Of(0.5) * WalkedHoursSinceSleep.Hours().Min(Fraction.Of(12.0));
        Fraction ColdSlow = Fraction.Of(10.0) * (TempC.C(34.5) - CoreTempC).Max(Fraction.Zero);
        // Acute peripheral cold-stress sympathetic activation (Tipton 1989 / Castellani & Young 2016),
        // fading out as hypothermic bradycardia dominates below 34.5 °C core.
        Fraction ColdCoreGate = ((CoreTempC - TempC.C(33.5)) / Fraction.Of(1.5)).Limit01();
        Fraction ColdSkinDrop = (TempC.C(30.5) - SkinC).Max(Fraction.Zero);
        Fraction ColdSympHr = Sleeping
            ? Fraction.Zero
            : (Fraction.Of(1.5) * ColdSkinDrop).Min(Fraction.Of(15.0)) * ColdCoreGate;
        Fraction ColdSympBreath = Sleeping
            ? Fraction.Zero
            : (Fraction.Of(0.35) * ColdSkinDrop).Min(Fraction.Of(4.0)) * ColdCoreGate;

        // Acute hypoxic ventilatory drive (HVD) above 1,500 m ASL (StationPressureKpa < 84.5 kPa;
        // Schoene et al. 1984 / West 2012): ~+9% at 2,400 m up to ~+25% at 4,200 m.
        Fraction HypoxicVentDriveScale = (ElevAsl > BodyState.HypoxiaThresholdAslMeters || StationP < HypoxicVentDriveThresholdKpa)
            ? Fraction.One + Fraction.Of(0.85)
                * ((HypoxicVentDriveThresholdKpa.Kpa() - StationP.Kpa()) / HypoxicVentDriveThresholdKpa.Kpa())
                    .Limit01()
            : Fraction.One;

        Fraction BaseBreath = Sleeping ? Fraction.Of(12.0) : RestBreathingBpm.PerMin();
        Fraction Vt = VentilatoryThresholdFrac;
        Fraction MaxBreath = MaxBreathingBpm.PerMin();
        Fraction AerobicIntensity = Intensity.Min(Fraction.One);
        Fraction EffortBreath = AerobicIntensity <= Vt
            ? BaseBreath + (Fraction.Of(30.0) - BaseBreath) * (AerobicIntensity / Vt)
            : Fraction.Of(30.0) + (MaxBreath - Fraction.Of(30.0))
                * ((AerobicIntensity - Vt) / (Fraction.One - Vt));
        Fraction BreathThermal = Fraction.Of(3.0) * (CoreTempC - TempC.C(38.0)).Max(Fraction.Zero)
            - Fraction.Of(4.0) * (TempC.C(33.5) - CoreTempC).Max(Fraction.Zero);

        // Exertional tunnel vision only develops near anaerobic exhaustion (LegsPct < 35%)
        // at peak intensity — never 30 seconds into fresh exertion.
        Fraction HighEffort = ((Intensity - Fraction.Of(0.88)) / Fraction.Of(0.22)).Limit01();
        Fraction ExhaustionDrive = ((Fraction.Of(35.0) - LegsPct) / Fraction.Of(30.0)).Limit01();
        Fraction HeatVision = ((CoreTempC - TempC.C(39.0)) / Fraction.Of(1.5)).Limit01();
        Fraction DehyVision = ((DehydrationPct - Fraction.Of(5.0)) / Fraction.Of(5.0)).Limit01();
        Fraction NaMmolL = PlasmaSodiumMmolL.MmolPerL();
        Fraction NaVision = (((Fraction.Of(132.0) - NaMmolL) / Fraction.Of(8.0)).Limit01())
            .Max(((NaMmolL - Fraction.Of(150.0)) / Fraction.Of(12.0)).Limit01());
        Fraction VisionTarget = (Fraction.Of(0.75) * HighEffort * ExhaustionDrive)
            .Max(Fraction.Of(0.75) * HeatVision)
            .Max((Fraction.Of(0.55) * DehyVision).Max(Fraction.Of(0.65) * NaVision))
            .Limit01();

        WorldSeconds MaxSubSec = WorldSeconds.Seconds(5.0);
        int Substeps = TotalSec > MaxSubSec
            ? ModelMath.CeilingSubsteps(TotalSec / MaxSubSec, 120)
            : 1;
        WorldSeconds DtSec = WorldSeconds.Seconds(TotalSec.Seconds() / Fraction.Of(Substeps));

        RateBpm CurSymp = SympatheticHrBpm;
        RateBpm CurHr = HeartRateBpm;
        RateBpm CurBreath = BreathingRateBpm;
        Fraction CurVis = TunnelVisionFrac;
        Fraction HrSpanBpm = (MaxHrBpm - RestingHrBpm).PerMin();

        for (int s = 0; s < Substeps; s++)
        {
            CurSymp = RelaxBpm(CurSymp, TargetSymp, DtSec,
                TargetSymp > CurSymp ? SympatheticRiseTauSec : SympatheticFallTauSec);
            Fraction EffortHr = (HrSpanBpm * Intensity).Max(CurSymp.PerMin());
            RateBpm TargetHr = RateBpm.Bpm(
                (BaseHr.PerMin() + EffortHr + ThermalDrift + DehyDrift + DayDrift + ColdSympHr - ColdSlow)
                    .LimitTo(Fraction.Of(30.0), MaxHrBpm.PerMin()));
            CurHr = RelaxBpm(CurHr, TargetHr, DtSec,
                TargetHr > CurHr ? HrRiseTauSec : HrFallTauSec);

            Fraction EpocBreath = (Fraction.Of(0.24) * CurSymp.PerMin())
                .Max(Fraction.Of(10.0) * LegsDebtFrac);
            RateBpm BreathTarget = RateBpm.Bpm(
                ((EffortBreath.Max(BaseBreath + EpocBreath) + BreathThermal + ColdSympBreath) * HypoxicVentDriveScale)
                    .LimitTo(Fraction.Of(8.0), Fraction.Of(62.0)));
            CurBreath = RelaxBpm(CurBreath, BreathTarget, DtSec,
                BreathTarget > CurBreath ? BreathRiseTauSec : BreathFallTauSec);

            CurVis = RelaxFrac(CurVis, VisionTarget, DtSec, VisionTauSec);
        }

        SympatheticHrBpm = CurSymp;
        HeartRateBpm = CurHr;
        BreathingRateBpm = CurBreath;
        TunnelVisionFrac = CurVis;
    }

    private static RateBpm RelaxBpm(RateBpm Current, RateBpm Target, WorldSeconds DtSec, WorldSeconds TauSec)
        => RateBpm.Bpm(RelaxFrac(Current.PerMin(), Target.PerMin(), DtSec, TauSec));

    private static Fraction RelaxFrac(Fraction Current, Fraction Target, WorldSeconds DtSec, WorldSeconds TauSec)
    {
        Fraction Diff = Target - Current;
        if (Diff.Abs() < Fraction.Of(1e-7)) return Target;
        return Current + Diff * (Fraction.One - (-(DtSec / TauSec)).Exp());
    }

    /// <summary>Plain-English cardiovascular / breathing readout when elevated, or null at ease.</summary>
    public string? CardioFeltWord()
    {
        if (TunnelVisionFrac >= Fraction.Of(0.45))
            return HeartRateBpm >= RateBpm.Bpm(150.0)
                ? "tunnel vision — pulse hammering"
                : "tunnel vision — lightheaded";

        string? hrCue = HeartRateBpm >= RateBpm.Bpm(172.0) ? "heart hammering"
            : HeartRateBpm >= RateBpm.Bpm(148.0) ? "pulse racing"
            : HeartRateBpm >= RateBpm.Bpm(122.0) ? "heart working hard"
            : null;

        string? breathCue = BreathingRateBpm >= RateBpm.Bpm(42.0) ? "gasping"
            : BreathingRateBpm >= RateBpm.Bpm(30.0) ? "breathing hard"
            : BreathingRateBpm >= RateBpm.Bpm(24.0) ? "breathing deeper"
            : null;

        if (hrCue is not null && breathCue is not null)
            return $"{hrCue}, {breathCue}";
        return hrCue ?? breathCue;
    }

    public void CopyFrom(CardioState Other)
    {
        HeartRateBpm = Other.HeartRateBpm;
        SympatheticHrBpm = Other.SympatheticHrBpm;
        BreathingRateBpm = Other.BreathingRateBpm;
        TunnelVisionFrac = Other.TunnelVisionFrac;
    }
}
