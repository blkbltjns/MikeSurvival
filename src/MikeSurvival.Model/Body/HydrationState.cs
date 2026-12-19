namespace MikeSurvival.Model;

/// <summary>
/// Two-state body fluid and exchangeable sodium model: total body water, blood
/// plasma [Na+] (Edelman scaling), gastric water absorption cap, obligatory +
/// free-water renal output, sweat electrolyte loss, blood-volume shrinkage, and
/// dehydration performance / sweat penalties.
/// </summary>
internal sealed class HydrationState
{
    /// <summary>[V] Baseline total body water for 80 kg adult male (~60% body mass;
    /// Watson et al. 1980, Sawka 2005): 48.0 L.</summary>
    public static readonly VolumeL BaselineWaterL = VolumeL.L(48.0);
    /// <summary>[V] Effective osmotic exchangeable sodium pool (48.0 L x 140 mmol/L = 6,720 mmol).</summary>
    public static readonly SoluteMmol BaselineSodiumMmol = SoluteMmol.Mmol(6720.0);
    /// <summary>[V] Normal blood plasma sodium concentration (mmol/L): 140.</summary>
    public static readonly ConcentrationMmolL ReferencePlasmaSodiumMmolL = ConcentrationMmolL.MmolL(140.0);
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
    /// <summary>[V] Normally hydrated baseline urine flow (~1.3 L/day = 0.055 L/h).</summary>
    public static readonly VolumeRateLPerHour NormalUrineLPerHour = VolumeRateLPerHour.LPerHour(0.055);
    /// <summary>[V] Maximum free-water high-volume urine flow (~0.6 L/h when overhydrated).</summary>
    public static readonly VolumeRateLPerHour MaxDiuresisLPerHour = VolumeRateLPerHour.LPerHour(0.60);

    /// <summary>[V] Unified clinical dehydration thresholds (% body mass lost).</summary>
    public static readonly PctPoints StrainedDehydrationPct = PctPoints.Points(3.0);
    public static readonly PctPoints CriticalDehydrationPct = PctPoints.Points(6.0);
    public static readonly PctPoints CollapsedDehydrationPct = PctPoints.Points(10.0);

    /// <summary>[V] Unified clinical low blood sodium (hyponatremia) thresholds (mmol/L).</summary>
    public static readonly ConcentrationMmolL StrainedLowSodiumMmolL = ConcentrationMmolL.MmolL(134.0);
    public static readonly ConcentrationMmolL CriticalLowSodiumMmolL = ConcentrationMmolL.MmolL(129.0);
    public static readonly ConcentrationMmolL CollapsedLowSodiumMmolL = ConcentrationMmolL.MmolL(124.0);

    /// <summary>[V] Unified clinical high blood sodium (hypernatremia) thresholds (mmol/L).</summary>
    public static readonly ConcentrationMmolL StrainedHighSodiumMmolL = ConcentrationMmolL.MmolL(148.0);
    public static readonly ConcentrationMmolL CriticalHighSodiumMmolL = ConcentrationMmolL.MmolL(155.0);
    public static readonly ConcentrationMmolL CollapsedHighSodiumMmolL = ConcentrationMmolL.MmolL(162.0);

    // --- persisted state
    public VolumeL TotalBodyWaterL { get; internal set; } = BaselineWaterL;
    public SoluteMmol TotalSodiumMmol { get; internal set; } = BaselineSodiumMmol;
    public VolumeL GutWaterL { get; internal set; } = VolumeL.Zero;
    public SoluteMmol GutSodiumMmol { get; internal set; } = SoluteMmol.Zero;
    /// <summary>[V] Pre-absorptive mouth/throat and gastric thirst relief in [0, 1]
    /// (Figaro &amp; Mack 1997, Am J Physiol 272:R1740-R1746, PMID 9176371); rises on
    /// drinking and decays with tau = 1.25 h as plasma osmolality re-asserts thirst.</summary>
    public Fraction ThirstReliefFrac { get; internal set; } = Fraction.Zero;
    /// <summary>Reference lean tissue mass tracked alongside total body water so
    /// fat-free tissue loss releases intracellular water/cation without fake dehydration.</summary>
    public MassKg ReferenceLeanMassKg { get; internal set; } = NutritionStore.BaselineLeanMassKg;
    /// <summary>Reference adipose mass tracked alongside lean mass for dynamic body-mass
    /// dehydration scaling.</summary>
    public MassKg ReferenceFatMassKg { get; internal set; } = NutritionStore.BaselineFatMassKg;

    /// <summary>Synchronizes reference tissue masses after restoring a save without
    /// altering restored fluid or sodium pools.</summary>
    internal void SyncReferenceMass(MassKg leanMassKg, MassKg fatMassKg)
    {
        ReferenceLeanMassKg = MassKg.Max(MassKg.Zero, leanMassKg);
        ReferenceFatMassKg = MassKg.Max(MassKg.Zero, fatMassKg);
    }

    private static VolumeL NormalBodyWaterFor(MassKg leanMassKg)
    {
        MassKg safeLeanKg = MassKg.Max(leanMassKg, MassKg.Kg(20.0));
        return BaselineWaterL * (safeLeanKg / NutritionStore.BaselineLeanMassKg);
    }

    /// <summary>Dynamic normally hydrated (euhydrated) total body water scaled to current lean mass.</summary>
    public VolumeL NormalBodyWaterLiters => NormalBodyWaterFor(ReferenceLeanMassKg);

    /// <summary>Dynamic normally hydrated exchangeable sodium pool (140 mmol/L x NormalBodyWaterLiters).</summary>
    public SoluteMmol NormalSodiumMmol => ReferencePlasmaSodiumMmolL * NormalBodyWaterLiters;

    /// <summary>Blood plasma [Na+] in mmol/L (Edelman ratio: osmotic sodium / total body water).</summary>
    public ConcentrationMmolL PlasmaSodiumMmolL
        => TotalSodiumMmol / VolumeL.Max(TotalBodyWaterL, VolumeL.L(10.0));

    /// <summary>Water deficit below dynamic normally hydrated total body water as a percent
    /// of current reference body mass (&gt;= 0).</summary>
    public PctPoints DehydrationPct
    {
        get
        {
            Fraction deficitL = (NormalBodyWaterLiters.Liters() - TotalBodyWaterL.Liters())
                .Max(Fraction.Zero);
            Fraction refMassKg = (ReferenceLeanMassKg.Kg() + ReferenceFatMassKg.Kg())
                .Max(Fraction.Of(40.0));
            return PctPoints.Points(Fraction.Of(100.0) * deficitL / refMassKg);
        }
    }

    /// <summary>Blood plasma volume relative to dynamic normally hydrated baseline (~2.5x fractional
    /// total body water loss; Costill &amp; Fink 1974).</summary>
    public Fraction PlasmaVolumeFrac
    {
        get
        {
            Fraction normalWaterL = NormalBodyWaterLiters.Liters();
            Fraction relWaterLoss = (normalWaterL - TotalBodyWaterL.Liters()) / normalWaterL;
            return (Fraction.One - Fraction.Of(2.5) * relWaterLoss)
                .LimitTo(Fraction.Of(0.65), Fraction.Of(1.10));
        }
    }

    /// <summary>Aerobic capacity multiplier from dehydration (&gt; 2% mass loss drops
    /// sustainable aerobic power ~4% per % lost; Cheuvront &amp; Kenefick 2014),
    /// low blood sodium (&lt; 134 mmol/L), and high blood sodium (&gt; 148 mmol/L).</summary>
    public Fraction HydrationPerformanceMultiplier()
    {
        Fraction dehyPct = DehydrationPct.Points();
        Fraction dehyScale = dehyPct > Fraction.Of(2.0)
            ? (Fraction.One - Fraction.Of(0.04) * (dehyPct - Fraction.Of(2.0)))
                .LimitTo(Fraction.Of(0.55), Fraction.One)
            : Fraction.One;

        ConcentrationMmolL na = PlasmaSodiumMmolL;
        Fraction naScale = na < StrainedLowSodiumMmolL
            ? (Fraction.One - Fraction.Of(0.045) * (StrainedLowSodiumMmolL.MmolPerL() - na.MmolPerL()))
                .LimitTo(Fraction.Of(0.45), Fraction.One)
            : na > StrainedHighSodiumMmolL
                ? (Fraction.One - Fraction.Of(0.035) * (na.MmolPerL() - StrainedHighSodiumMmolL.MmolPerL()))
                    .LimitTo(Fraction.Of(0.45), Fraction.One)
                : Fraction.One;

        return dehyScale.Min(naScale);
    }

    /// <summary>Sweat rate suppression from dehydration (&gt; 3% loss; Sawka).</summary>
    public Fraction SweatSuppressionMultiplier()
    {
        PctPoints dehyPct = DehydrationPct;
        return dehyPct > StrainedDehydrationPct
            ? (Fraction.One - Fraction.Of(0.11) * (dehyPct - StrainedDehydrationPct).Points())
                .LimitTo(Fraction.Of(0.45), Fraction.One)
            : Fraction.One;
    }

    /// <summary>Attempts to ingest fluid and dissolved sodium into the stomach.</summary>
    public bool TryDrink(VolumeL waterL, MassKg sodiumMassKg, out string refusalReason)
    {
        if (waterL <= VolumeL.Zero && sodiumMassKg <= MassKg.Zero)
        {
            refusalReason = "";
            return true;
        }
        if (waterL > VolumeL.Zero && GutWaterL + waterL > MaxGutWaterL)
        {
            refusalReason = "stomach is too full to drink more right now";
            return false;
        }
        if (waterL > VolumeL.Zero)
        {
            GutWaterL += waterL;
            ThirstReliefFrac = (ThirstReliefFrac + waterL.Liters() / Fraction.Of(0.5))
                .Limit01();
        }
        if (sodiumMassKg > MassKg.Zero)
        {
            MassG sodiumG = MassG.From(sodiumMassKg);
            GutSodiumMmol += SoluteMmol.FromClamped(sodiumG.Grams() * MmolPerGramSodium);
        }
        refusalReason = "";
        return true;
    }

    /// <summary>Integrates stomach water/sodium absorption, sweat/respiratory/insensible/renal
    /// losses, and metabolic water production over one tick (substepped at &lt;= 5 min
    /// for multi-hour step-size stability).</summary>
    public void Step(
        VolumeL sweatLossL,
        VolumeL respiratoryWaterLossL,
        VolumeL insensibleWaterLossL,
        VolumeL metabolicWaterL,
        bool ambientHydration,
        WorldHours elapsedWorldHours,
        MassKg? currentLeanMassKg = null,
        MassKg? currentFatMassKg = null)
    {
        if (elapsedWorldHours <= WorldHours.Zero) return;

        MassKg targetLeanKg = MassKg.Max(MassKg.Zero, currentLeanMassKg ?? ReferenceLeanMassKg);
        MassKg targetFatKg = MassKg.Max(MassKg.Zero, currentFatMassKg ?? ReferenceFatMassKg);

        if (ambientHydration)
        {
            ReferenceLeanMassKg = targetLeanKg;
            ReferenceFatMassKg = targetFatKg;
            Fraction waterErr = NormalBodyWaterLiters.Liters() - TotalBodyWaterL.Liters();
            Fraction naErr = NormalSodiumMmol.Millimoles() - TotalSodiumMmol.Millimoles();
            if (waterErr.Abs() > Fraction.Zero || naErr.Abs() > Fraction.Of(1e-6))
            {
                Fraction relax = Fraction.One - (-(elapsedWorldHours.Hours() * Fraction.Of(2.0))).Exp();
                TotalBodyWaterL = VolumeL.L(TotalBodyWaterL.Liters() + waterErr * relax);
                TotalSodiumMmol = SoluteMmol.FromClamped(TotalSodiumMmol.Millimoles() + naErr * relax);
            }
            // Still clear stomach fluid/sodium and thirst relief smoothly even in ambient mode.
            if (GutWaterL > VolumeL.Zero)
                GutWaterL = VolumeL.Max(VolumeL.Zero,
                    GutWaterL - MaxGutWaterAbsorptionLPerHour * elapsedWorldHours);
            if (GutSodiumMmol > SoluteMmol.Zero)
                GutSodiumMmol = SoluteMmol.FromClamped(
                    GutSodiumMmol.Millimoles() - Fraction.Of(180.0) * elapsedWorldHours.Hours());
            DecayThirstRelief(elapsedWorldHours);
            return;
        }

        WorldHours maxStepHours = WorldHours.Hours(Fraction.Of(5.0 / 60.0));
        int substeps = elapsedWorldHours > maxStepHours
            ? ModelMath.CeilingSubsteps(elapsedWorldHours / maxStepHours, 288)
            : 1;
        Fraction invSubsteps = Fraction.One / Fraction.Of(substeps);
        WorldHours subHours = elapsedWorldHours * invSubsteps;
        VolumeL sweatSub = sweatLossL * invSubsteps;
        VolumeL respSub = respiratoryWaterLossL * invSubsteps;
        VolumeL insensSub = insensibleWaterLossL * invSubsteps;
        VolumeL metSub = metabolicWaterL * invSubsteps;

        VolumeL tbw = TotalBodyWaterL;
        SoluteMmol naTotal = TotalSodiumMmol;
        VolumeL gutW = GutWaterL;
        SoluteMmol gutNa = GutSodiumMmol;
        Fraction leanKg = ReferenceLeanMassKg.Kg();
        Fraction fatKg = ReferenceFatMassKg.Kg();
        Fraction stepDeltaLeanKg = (targetLeanKg.Kg() - leanKg) * invSubsteps;
        Fraction stepDeltaFatKg = (targetFatKg.Kg() - fatKg) * invSubsteps;
        SoluteMmol maxSodiumAbsPerSub = SoluteMmol.FromClamped(Fraction.Of(180.0) * subHours.Hours());
        VolumeL minTbwForNa = VolumeL.L(10.0);

        for (int s = 0; s < substeps; s++)
        {
            // Release or absorb tissue water (48/68 L/kg fat-free mass) and osmotic cation
            // isotonic with current plasma [Na+] evenly across substeps so blood [Na+] stays
            // invariant during lean-mass changes even when already hypo- or hypernatremic.
            ConcentrationMmolL currentNaMmolL = naTotal / VolumeL.Max(tbw, minTbwForNa);
            Fraction prevNormalWaterL = NormalBodyWaterFor(MassKg.Kg(leanKg)).Liters();
            leanKg += stepDeltaLeanKg;
            fatKg += stepDeltaFatKg;
            Fraction nextNormalWaterL = NormalBodyWaterFor(MassKg.Kg(leanKg)).Liters();
            Fraction stepDeltaWaterL = nextNormalWaterL - prevNormalWaterL;
            Fraction stepDeltaNaMmol = stepDeltaWaterL * currentNaMmolL.MmolPerL();
            Fraction normalScale = nextNormalWaterL / BaselineWaterL.Liters();
            Fraction waterMinL = Fraction.Of(34.0) * normalScale;
            Fraction waterMaxL = Fraction.Of(56.0) * normalScale;
            Fraction naMinMmol = Fraction.Of(4000.0) * normalScale;
            Fraction naMaxMmol = Fraction.Of(9500.0) * normalScale;

            tbw = VolumeL.L((tbw.Liters() + stepDeltaWaterL).LimitTo(waterMinL, waterMaxL));
            naTotal = SoluteMmol.FromClamped(
                (naTotal.Millimoles() + stepDeltaNaMmol).LimitTo(naMinMmol, naMaxMmol));

            // 1. Gastric water & sodium absorption: water absorbs up to 1.0 L/h;
            // dry salty meals also absorb sodium directly (~180 mmol/h) without stalling.
            VolumeL absorbedW = VolumeL.Zero;
            SoluteMmol absorbedNa = SoluteMmol.Zero;
            if (gutW > VolumeL.Zero)
            {
                absorbedW = VolumeL.Min(gutW, MaxGutWaterAbsorptionLPerHour * subHours);
                Fraction share = absorbedW / gutW;
                absorbedNa = SoluteMmol.Min(gutNa * share, maxSodiumAbsPerSub);
                gutW = VolumeL.Max(VolumeL.Zero, gutW - absorbedW);
                gutNa = SoluteMmol.Max(SoluteMmol.Zero, gutNa - absorbedNa);
            }
            else if (gutNa > SoluteMmol.Zero)
            {
                absorbedNa = SoluteMmol.Min(gutNa, maxSodiumAbsPerSub);
                gutNa = SoluteMmol.Max(SoluteMmol.Zero, gutNa - absorbedNa);
            }

            // 2. Renal output: low-volume antidiuretic hormone (AVP) overrides osmotic
            // water excretion when dehydrated (volume conservation takes priority; Hew-Butler et al. 2015).
            SoluteMmol sweatNa = SweatSodiumMmolL * sweatSub;
            ConcentrationMmolL naMmolL = naTotal / VolumeL.Max(tbw, minTbwForNa);
            Fraction subRefMassKg = (leanKg + fatKg).Max(Fraction.Of(40.0));
            Fraction excessW = tbw.Liters() - nextNormalWaterL;
            Fraction dehyPct = (nextNormalWaterL - tbw.Liters()).Max(Fraction.Zero)
                * Fraction.Of(100.0) / subRefMassKg;
            Fraction dehyFrac = (dehyPct / StrainedDehydrationPct.Points()).Limit01();
            VolumeRateLPerHour baseUrineRate = NormalUrineLPerHour
                - (NormalUrineLPerHour - ObligatoryUrineLPerHour) * dehyFrac;

            // Free-water excretion only runs when volume is adequate (fades to 0 by -0.025 * NormalWaterL deficit).
            Fraction gateScaleL = (Fraction.Of(0.025) * nextNormalWaterL).Max(Fraction.Of(0.25));
            Fraction volumeGate = ((excessW + gateScaleL) / gateScaleL).Limit01();
            Fraction overDriveLPerH = (excessW.Max(Fraction.Zero) * Fraction.Of(0.45)
                + (Fraction.Of(137.0) - naMmolL.MmolPerL()).Max(Fraction.Zero) * Fraction.Of(0.05))
                * volumeGate;
            VolumeRateLPerHour urineRate = VolumeRateLPerHour.LPerHour(
                (baseUrineRate.LitersPerHour() + overDriveLPerH)
                    .LimitTo(ObligatoryUrineLPerHour.LitersPerHour(), MaxDiuresisLPerHour.LitersPerHour()));
            VolumeL urineL = urineRate * subHours;
            // Aldosterone sodium conservation drops urine [Na+] down to ~2 mmol/L when blood sodium is low.
            ConcentrationMmolL urineNaConc = ConcentrationMmolL.MmolL(
                (Fraction.Of(60.0) + Fraction.Of(12.0) * (naMmolL.MmolPerL() - Fraction.Of(140.0)))
                    .LimitTo(Fraction.Of(2.0), Fraction.Of(180.0)));
            SoluteMmol urineNa = urineNaConc * urineL;

            tbw = VolumeL.L(
                (tbw.Liters() + absorbedW.Liters() + metSub.Liters()
                    - sweatSub.Liters() - respSub.Liters() - insensSub.Liters() - urineL.Liters())
                .LimitTo(waterMinL, waterMaxL));
            naTotal = SoluteMmol.Mmol(
                (naTotal.Millimoles() + absorbedNa.Millimoles() - sweatNa.Millimoles() - urineNa.Millimoles())
                .LimitTo(naMinMmol, naMaxMmol));
        }

        TotalBodyWaterL = tbw;
        TotalSodiumMmol = naTotal;
        GutWaterL = gutW;
        GutSodiumMmol = gutNa;
        ReferenceLeanMassKg = targetLeanKg;
        ReferenceFatMassKg = targetFatKg;

        DecayThirstRelief(elapsedWorldHours);
    }

    private void DecayThirstRelief(WorldHours elapsedWorldHours)
    {
        if (ThirstReliefFrac <= Fraction.Of(1e-6))
        {
            ThirstReliefFrac = Fraction.Zero;
            return;
        }
        Fraction nextRelief = ThirstReliefFrac
            * (-(elapsedWorldHours.Hours() / Fraction.Of(1.25))).Exp();
        ThirstReliefFrac = nextRelief < Fraction.Of(1e-4)
            ? Fraction.Zero
            : nextRelief;
    }

    /// <summary>Plain-English thirst / hydration / sodium readout ordered strictly by
    /// clinical severity (Collapsed -> Critical -> Strained -> mild), or null when fine.</summary>
    public string? HydrationFeltWord()
    {
        ConcentrationMmolL na = PlasmaSodiumMmolL;
        PctPoints dehy = DehydrationPct;
        bool recentlyDrank = ThirstReliefFrac > Fraction.Of(0.35)
            || GutWaterL > VolumeL.L(0.15);

        bool dehyCollapsed = dehy >= CollapsedDehydrationPct;
        bool lowNaCollapsed = na <= CollapsedLowSodiumMmolL;
        bool highNaCollapsed = na >= CollapsedHighSodiumMmolL;

        if (dehyCollapsed && lowNaCollapsed)
            return "severely dehydrated with dangerously low sodium — close to collapse";
        if (dehyCollapsed && highNaCollapsed)
            return "severely dehydrated with dangerously high sodium — close to collapse";
        if (lowNaCollapsed)
            return "dangerously low sodium — confused, close to collapse";
        if (highNaCollapsed)
            return "dangerously high sodium — intensely parched, close to collapse";
        if (dehyCollapsed)
            return "severely dehydrated — dizzy, close to collapse";

        bool dehyCritical = dehy >= CriticalDehydrationPct;
        bool lowNaCritical = na <= CriticalLowSodiumMmolL;
        bool highNaCritical = na >= CriticalHighSodiumMmolL;

        if (dehyCritical && lowNaCritical)
            return "severely dehydrated and low sodium — dizzy, nauseous";
        if (dehyCritical && highNaCritical)
            return "severely dehydrated and high sodium — intensely parched, dizzy";
        if (lowNaCritical)
            return "severe low sodium — confused, nauseous";
        if (highNaCritical)
            return "severe high sodium — intensely parched, dizzy";
        if (dehyCritical)
            return "severely dehydrated — dizzy, parched";

        if (na <= StrainedLowSodiumMmolL)
            return "low sodium — queasy, foggy";
        if (na >= StrainedHighSodiumMmolL)
            return "high sodium — intensely thirsty";
        if (dehy >= PctPoints.Points(4.5))
            return "badly dehydrated — parched";
        if (dehy >= StrainedDehydrationPct)
            return recentlyDrank
                ? "dehydrated — thirst easing"
                : "dehydrated — strong thirst";
        if (dehy >= PctPoints.Points(1.5) || na >= ConcentrationMmolL.MmolL(144.0))
            return recentlyDrank
                ? "thirst easing"
                : "thirsty";
        return null;
    }

    public void CopyFrom(HydrationState other)
    {
        TotalBodyWaterL = other.TotalBodyWaterL;
        TotalSodiumMmol = other.TotalSodiumMmol;
        GutWaterL = other.GutWaterL;
        GutSodiumMmol = other.GutSodiumMmol;
        ThirstReliefFrac = other.ThirstReliefFrac;
        ReferenceLeanMassKg = other.ReferenceLeanMassKg;
        ReferenceFatMassKg = other.ReferenceFatMassKg;
    }
}
