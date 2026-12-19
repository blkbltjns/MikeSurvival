using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Whole-body working-muscle glycogen store (200 g = 800 kcal). Owns
/// the store percentage, burn transitions, and gated refuel transitions.
/// Internal to <c>MikeSurvival.Model</c>; read outside through
/// <see cref="Body"/>.</summary>
internal sealed class GlycogenStore
{
    /// <summary>Working-muscle glycogen store as a percent of its full 200 g.</summary>
    public GlycogenPct StorePct { get; internal set; } = GlycogenPct.Pct(100.0);

    /// <summary>Whether working-muscle glycogen sits at or below the 20%
    /// muscle floor. For whole-body out-of-fuel status (including liver
    /// glycogen depletion), check <see cref="BodyState.IsOutOfFuel"/>.</summary>
    public bool IsAtMuscleFloor => StorePct <= Energy.OutOfFuelFloorPct;

    /// <summary>Clamped piecewise-linear interpolation over an ordered table of
    /// (intensity, share) knots.</summary>
    internal static Fraction Interpolate(
        IReadOnlyList<(Fraction IntensityFrac, Fraction ShareFrac)> table,
        Fraction x)
    {
        var (x0, y0) = table[0];
        var (xn, yn) = table[table.Count - 1];
        if (x <= x0) return y0;
        if (x >= xn) return yn;
        for (int i = 0; i < table.Count - 1; i++)
        {
            var (a, ya) = table[i];
            var (b, yb) = table[i + 1];
            if (x <= b)
                return b == a ? ya : ya + (yb - ya) * (x - a) / (b - a);
        }
        return yn;
    }

    private static (MassRateGPerMin BaseMuscleRateGPerMin, MassRateGPerMin BasePlasmaRateGPerMin)
        ComputeBaseCarbRatesPerMin(PowerW effortWatts, PowerW vo2maxWatts)
    {
        PowerW effW = PowerW.Max(PowerW.Zero, effortWatts);
        if (effW <= PowerW.Zero)
            return (MassRateGPerMin.Zero, MassRateGPerMin.Zero);

        PowerW vo2W = vo2maxWatts <= PowerW.Zero
            ? Energy.Vo2maxWatts
            : PowerW.Max(PowerW.W(200.0), vo2maxWatts);
        PowerW aerobicW = PowerW.Min(effW, vo2W);
        PowerW anaerobicW = PowerW.Max(PowerW.Zero, effW - vo2W);

        Fraction intensityFrac = effW / vo2W;
        Fraction carbKcalPerG = Energy.CarbKcalPerG;
        WorldSeconds oneMinute = WorldSeconds.Seconds(60.0);
        Fraction aerobicKcalPerMin = (aerobicW * oneMinute).ToKcal().Kcal();
        Fraction aerobicCarbGPerMin = aerobicKcalPerMin
            * Interpolate(Energy.CrossoverFrac, intensityFrac)
            / carbKcalPerG;
        Fraction baseMuscleShare = Interpolate(Energy.MuscleShareFrac, intensityFrac);
        MassRateGPerMin basePlasmaRateGPerMin = MassRateGPerMin.GPerMin(
            aerobicCarbGPerMin * (Fraction.One - baseMuscleShare));
        // Supra-VO2max bursts draw anaerobic glycolysis from muscle glycogen, never fat.
        Fraction anaerobicMuscleGPerMin = (anaerobicW * oneMinute).ToKcal().Kcal() / carbKcalPerG;
        MassRateGPerMin baseMuscleRateGPerMin = MassRateGPerMin.GPerMin(
            aerobicCarbGPerMin * baseMuscleShare + anaerobicMuscleGPerMin);
        return (baseMuscleRateGPerMin, basePlasmaRateGPerMin);
    }

    /// <summary>One tick's carbohydrate burn scaled to <paramref name="vo2maxWatts"/>,
    /// integrating analytically across the 20% taper toward the 5% structural
    /// floor (step-size invariant, shifting tapered muscle carbohydrate to lipid
    /// rather than dumping onto the liver). Concurrent absorbed exogenous
    /// carbohydrate covers blood glucose first and spares up to 20% of muscle
    /// glycogen burn (Coyle et al. 1986).</summary>
    public GlycogenBurnResult Burn(PowerW effortWatts, PowerW vo2maxWatts,
        WorldHours elapsedWorldHours, MassG exogenousCarbG)
    {
        WorldMinutes elapsedMin = WorldMinutes.From(elapsedWorldHours);
        if (elapsedMin <= WorldMinutes.Zero)
            return new GlycogenBurnResult(MassG.Zero, MassG.Zero, MassG.Zero, EnergyKcal.Zero);

        var (baseMuscleRateGPerMin, basePlasmaRateGPerMin) =
            ComputeBaseCarbRatesPerMin(effortWatts, vo2maxWatts);
        MassG rawPlasmaG = basePlasmaRateGPerMin * elapsedMin;
        MassG exoG = MassG.Max(MassG.Zero, exogenousCarbG);
        MassG exoForPlasmaG = MassG.Min(exoG, rawPlasmaG);
        MassG exoLeftAfterPlasmaG = MassG.FromClamped(exoG.Grams() - exoForPlasmaG.Grams());

        Fraction storeCapacityG = Energy.GlycogenStoreMassG.Grams();
        Fraction curPct = StorePct.Percent();
        Fraction floorPct = Energy.OutOfFuelFloorPct.Percent();
        Fraction structuralFloorPct = Energy.GlycogenStructuralFloorPct.Percent();
        Fraction baseMuscleRatePctPerMin = baseMuscleRateGPerMin.GramsPerMin()
            / storeCapacityG * Fraction.Of(100.0);
        MassRateGPerMin exoLeftRateGPerMin = MassRateGPerMin.GPerMin(
            exoLeftAfterPlasmaG.Grams() / elapsedMin.Minutes());

        bool crossesOrInTaper = curPct <= floorPct
            || IntegrateMuscleBurnPct(curPct, baseMuscleRatePctPerMin, elapsedMin) < floorPct;
        int substeps = (crossesOrInTaper && exoLeftAfterPlasmaG > MassG.Zero
            && elapsedMin > WorldMinutes.Minutes(1.0))
            ? ModelMath.CeilingSubsteps(elapsedMin.Minutes(), 180)
            : 1;
        WorldMinutes subMin = WorldMinutes.Minutes(elapsedMin.Minutes() / Fraction.Of(substeps));
        MassG subExoLeftG = exoLeftRateGPerMin * subMin;
        Fraction pct = curPct;
        MassG totalSparedG = MassG.Zero;

        for (int s = 0; s < substeps; s++)
        {
            Fraction spareFactor = Fraction.One;
            if (subExoLeftG > MassG.Zero && baseMuscleRatePctPerMin > Fraction.Zero
                && pct > structuralFloorPct)
            {
                Fraction atMinSpareG = ((pct - IntegrateMuscleBurnPct(
                        pct, baseMuscleRatePctPerMin * Fraction.Of(0.80), subMin))
                    / Fraction.Of(100.0) * storeCapacityG).Max(Fraction.Zero);
                if (Fraction.Of(0.25) * atMinSpareG <= subExoLeftG.Grams())
                {
                    spareFactor = Fraction.Of(0.80);
                }
                else
                {
                    Fraction lo = Fraction.Of(0.80);
                    Fraction hi = Fraction.One;
                    for (int i = 0; i < 20; i++)
                    {
                        Fraction mid = Fraction.Of(0.5) * (lo + hi);
                        Fraction burnMidG = ((pct - IntegrateMuscleBurnPct(
                                pct, baseMuscleRatePctPerMin * mid, subMin))
                            / Fraction.Of(100.0) * storeCapacityG).Max(Fraction.Zero);
                        Fraction sparedMidG = ((Fraction.One - mid) / mid) * burnMidG;
                        if (sparedMidG > subExoLeftG.Grams()) lo = mid;
                        else hi = mid;
                    }
                    spareFactor = hi;
                }
            }

            Fraction nextPct = IntegrateMuscleBurnPct(pct, baseMuscleRatePctPerMin * spareFactor, subMin);
            MassG subActualMuscleG = MassG.FromClamped(
                (pct - nextPct) / Fraction.Of(100.0) * storeCapacityG);
            if (spareFactor < Fraction.One)
            {
                MassG sparedThisSubG = MassG.FromClamped(
                    ((Fraction.One - spareFactor) / spareFactor) * subActualMuscleG.Grams());
                totalSparedG += MassG.Min(subExoLeftG, sparedThisSubG);
            }
            pct = nextPct;
        }

        StorePct = GlycogenPct.Pct(pct.LimitTo(Fraction.Zero, Fraction.Of(100.0)));
        EnergyKcal muscleBurnedKcal = EnergyKcal.Kcal(
            ((curPct - pct) / Fraction.Of(100.0) * storeCapacityG * Energy.CarbKcalPerG)
                .Max(Fraction.Zero));
        MassG exogenousUsedG = exoForPlasmaG + totalSparedG;
        return new GlycogenBurnResult(
            rawPlasmaG,
            exoForPlasmaG,
            exogenousUsedG,
            muscleBurnedKcal);
    }

    /// <summary>Exact analytical integration of muscle glycogen burn: linear
    /// down to 20%, then exponential taper toward the 5% structural floor.</summary>
    private static Fraction IntegrateMuscleBurnPct(Fraction startPct, Fraction ratePctPerMin,
        WorldMinutes minutes)
    {
        Fraction structuralFloor = Energy.GlycogenStructuralFloorPct.Percent();
        Fraction taperStart = Energy.OutOfFuelFloorPct.Percent();
        Fraction taperSpan = Energy.GlycogenTaperSpanPct.Points();

        if (ratePctPerMin <= Fraction.Zero || minutes <= WorldMinutes.Zero || startPct <= structuralFloor)
            return startPct;

        Fraction pct = startPct;
        Fraction remMin = minutes.Minutes();
        if (pct > taperStart)
        {
            Fraction minToFloor = (pct - taperStart) / ratePctPerMin;
            if (remMin <= minToFloor)
                return pct - ratePctPerMin * remMin;
            pct = taperStart;
            remMin -= minToFloor;
        }
        return structuralFloor
            + (pct - structuralFloor) * (-(ratePctPerMin / taperSpan) * remMin).Exp();
    }

    /// <summary>Current muscle glycogen burn rate in percent per world hour.</summary>
    internal PctPerHour BurnPerHour(PowerW effortWatts, PowerW vo2maxWatts)
    {
        var (baseMuscleRateGPerMin, _) = ComputeBaseCarbRatesPerMin(effortWatts, vo2maxWatts);
        Fraction pct = StorePct.Percent();
        Fraction taperStart = Energy.OutOfFuelFloorPct.Percent();
        Fraction structuralFloor = Energy.GlycogenStructuralFloorPct.Percent();
        Fraction taper = pct < taperStart
            ? ((pct - structuralFloor) / Energy.GlycogenTaperSpanPct.Points()).Limit01()
            : Fraction.One;
        return PctPerHour.PerHour(baseMuscleRateGPerMin.GramsPerMin() * taper
            / Energy.GlycogenStoreMassG.Grams() * Fraction.Of(100.0) * Fraction.Of(60.0));
    }

    /// <summary>Ambient-fed refuel at rest or asleep, scaling with ambient food
    /// supply and saturating smoothly toward 100%.</summary>
    public void Refuel(bool sleeping, bool atRest, RateScaleFraction fuelFrac,
        WorldHours elapsedWorldHours)
    {
        if ((!sleeping && !atRest) || elapsedWorldHours <= WorldHours.Zero)
            return;

        PctPerHour refillPctPerHour = sleeping
            ? Energy.SleepGlycogenPctPerHour
            : Energy.AwakeGlycogenPctPerHour;
        Fraction ratePerHour = refillPctPerHour.PerHour() * fuelFrac.Fraction() / Fraction.Of(100.0);
        Fraction deficitPct = Fraction.Of(100.0) - StorePct.Percent();
        Fraction newDeficitPct = deficitPct * (-(ratePerHour * elapsedWorldHours.Hours())).Exp();
        StorePct = GlycogenPct.Pct((Fraction.Of(100.0) - newDeficitPct).LimitTo(Fraction.Zero, Fraction.Of(100.0)));
    }

    /// <summary>Real-food muscle glycogen refuel from absorbed dietary
    /// carbohydrate over <paramref name="carbWindowHours"/> (5.5 %/h awake,
    /// 7.0 %/h sleep; Ivy 1988 / Blom 1987), dietary protein-to-glucose
    /// conversion up to the 75% ceiling across the 55-point span from 20%
    /// (~1.5 %/h initial rate; Bisschop 2000 / Volek 2016), and slow fasted
    /// Cori recovery (~0.7 %/h up to 35%; Casey et al. 2000).</summary>
    public (EnergyKcal FeedRefillKcal, EnergyKcal PostRefillKcal, EnergyKcal CarbFundedKcal, MassG ProteinToGlucoseUsedG)
        RefuelFromAvailableCarbs(bool sleeping, bool atRest, EnergyKcal availableCarbKcal,
            bool fastedCoriAllowed, WorldHours carbWindowHours, WorldHours totalRestHours,
            EnergyKcal absorbedProteinKcal = default)
    {
        if ((!sleeping && !atRest) || totalRestHours <= WorldHours.Zero)
            return (EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero, MassG.Zero);

        Fraction curPct = StorePct.Percent();
        if (curPct >= Fraction.Of(100.0))
            return (EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero, MassG.Zero);

        Fraction storeCapacityG = Energy.GlycogenStoreMassG.Grams();
        Fraction carbKcalPerG = Energy.CarbKcalPerG;
        EnergyKcal fullKcal = EnergyKcal.Kcal(storeCapacityG * carbKcalPerG);
        PctPerHour ratePctPerH = sleeping
            ? Energy.SleepGlycogenPctPerHour
            : Energy.AwakeFedGlycogenSynthPctPerHour;

        // 1. Dietary carbohydrate-driven synthesis strictly over the active absorption window.
        WorldHours carbH = WorldHours.Hours(
            carbWindowHours.Hours().LimitTo(Fraction.Zero, totalRestHours.Hours()));
        Fraction deficitPct = Fraction.Of(100.0) - curPct;
        Fraction maxSynthWindowPct = carbH > WorldHours.Zero
            ? deficitPct * (Fraction.One - (-(ratePctPerH.PerHour() / Fraction.Of(100.0)) * carbH.Hours()).Exp())
            : Fraction.Zero;
        Fraction carbGainPct = Fraction.Zero;
        if (carbH > WorldHours.Zero && availableCarbKcal > EnergyKcal.Zero)
        {
            Fraction availPct = (availableCarbKcal / fullKcal) * Fraction.Of(100.0);
            carbGainPct = maxSynthWindowPct.Min(availPct);
        }

        Fraction afterCarbPct = (curPct + carbGainPct).Min(Fraction.Of(100.0));

        // 2. Dietary protein-to-glucose conversion (gluconeogenesis) up to 75% ceiling
        // across the 55-point span from the 20% floor (~1.5%/h initial rate), reporting
        // exact glucose grams used so liver gluconeogenesis never double-counts amino acids.
        Fraction proteinToGlucoseGainPct = Fraction.Zero;
        Fraction zeroCarbCeilingPct = Energy.ZeroCarbProteinGlycogenCeilingPct.Percent();
        EnergyKcal protKcal = absorbedProteinKcal > EnergyKcal.Zero ? absorbedProteinKcal : EnergyKcal.Zero;
        Fraction remSynthRoomPct = (maxSynthWindowPct - carbGainPct).Max(Fraction.Zero);
        if (carbH > WorldHours.Zero && protKcal > EnergyKcal.Zero
            && remSynthRoomPct > Fraction.Zero && afterCarbPct < zeroCarbCeilingPct)
        {
            EnergyKcal proteinToGlucoseMaxKcal = EnergyKcal.Kcal(
                (protKcal.Kcal() / Fraction.Of(4.0)) * Fraction.Of(0.35) * carbKcalPerG);
            Fraction protAvailPct = (proteinToGlucoseMaxKcal / fullKcal) * Fraction.Of(100.0);
            Fraction remToProtCeil = zeroCarbCeilingPct - afterCarbPct;
            Fraction protDecayPerH = Energy.ZeroCarbProteinGlycogenRatePctPerHour.PerHour()
                / Energy.ZeroCarbProteinGlycogenSpanPct.Points();
            Fraction maxProtRatePct = remToProtCeil
                * (Fraction.One - (-(protDecayPerH * carbH.Hours())).Exp());
            proteinToGlucoseGainPct = remSynthRoomPct.Min(maxProtRatePct.Min(protAvailPct));
        }
        Fraction afterProtPct = (afterCarbPct + proteinToGlucoseGainPct).Min(Fraction.Of(100.0));

        // 3. Slow fasted Cori recovery (~0.7%/h up to 35% ceiling; Casey et al. 2000).
        Fraction fastedFeedGainPct = Fraction.Zero;
        Fraction fastedPostGainPct = Fraction.Zero;
        Fraction fastedCoriCeilingPct = Energy.FastedCoriCeilingPct.Percent();
        Fraction fastedCoriDecayPerH = Energy.FastedCoriDecayPerHour;
        if (fastedCoriAllowed && afterProtPct < fastedCoriCeilingPct)
        {
            if (carbH > WorldHours.Zero)
            {
                Fraction coriFeedCap = (fastedCoriCeilingPct - curPct)
                    * (Fraction.One - (-(fastedCoriDecayPerH * carbH.Hours())).Exp());
                fastedFeedGainPct = (fastedCoriCeilingPct - afterProtPct)
                    .Min(coriFeedCap - (carbGainPct + proteinToGlucoseGainPct))
                    .Max(Fraction.Zero);
            }
            WorldHours postH = WorldHours.Hours((totalRestHours.Hours() - carbH.Hours()).Max(Fraction.Zero));
            Fraction startPostPct = afterProtPct + fastedFeedGainPct;
            if (postH > WorldHours.Zero && startPostPct < fastedCoriCeilingPct)
            {
                Fraction remToCeiling = fastedCoriCeilingPct - startPostPct;
                fastedPostGainPct = remToCeiling
                    * (Fraction.One - (-(fastedCoriDecayPerH * postH.Hours())).Exp());
            }
        }

        Fraction feedGainPct = carbGainPct + proteinToGlucoseGainPct + fastedFeedGainPct;
        Fraction postGainPct = fastedPostGainPct;
        Fraction nextPct = (curPct + feedGainPct + postGainPct).LimitTo(Fraction.Zero, Fraction.Of(100.0));
        StorePct = GlycogenPct.Pct(nextPct);

        EnergyKcal feedKcal = fullKcal * (feedGainPct / Fraction.Of(100.0));
        EnergyKcal postKcal = fullKcal * (postGainPct / Fraction.Of(100.0));
        EnergyKcal carbKcal = fullKcal * (carbGainPct / Fraction.Of(100.0));
        MassG proteinToGlucoseUsedG = MassG.FromClamped(
            proteinToGlucoseGainPct / Fraction.Of(100.0) * storeCapacityG);
        return (feedKcal, postKcal, carbKcal, proteinToGlucoseUsedG);
    }
}

internal readonly record struct GlycogenBurnResult(
    MassG RawPlasmaDemandG,
    MassG ExogenousForPlasmaG,
    MassG ExogenousCarbUsedG,
    EnergyKcal MuscleBurnedKcal)
{
    public MassG HepaticPlasmaDemandG =>
        MassG.FromClamped(RawPlasmaDemandG.Grams() - ExogenousForPlasmaG.Grams());
}
