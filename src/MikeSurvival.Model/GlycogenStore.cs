namespace MikeSurvival.Model;

/// <summary>The body's shared fuel store: one whole-body stock of working-
/// muscle glycogen, liver and bloodstream making fuel a single supply. It
/// owns the store percent, the burn at effort, the gated refuel at rest, and
/// the out-of-fuel read at or below the out-of-fuel floor. The store is
/// whole-body, not per muscle group. Internal to the model assembly; read
/// outside only through the body's own answers. The cited constants the
/// transitions read sit on the Energy surface.</summary>
internal sealed class GlycogenStore
{
    /// <summary>The store, as a percent of its full 200 g.</summary>
    public GlycogenPct StorePct { get; internal set; } = GlycogenPct.Pct(100.0);

    /// <summary>Whether the store sits at or below the out-of-fuel floor:
    /// the whole-body state that shuffles the pace and stops the tanks
    /// draining further.</summary>
    public bool OutOfFuel => StorePct <= Energy.OutOfFuelFloorPct;

    /// <summary>Limited piecewise-linear lookup over (x0, y0, x1, y1, ...).</summary>
    internal static Fraction Interpolate(double[] Table, Fraction X)
    {
        Fraction x0 = Fraction.Of(Table[0]), y0 = Fraction.Of(Table[1]);
        Fraction xn = Fraction.Of(Table[Table.Length - 2]), yn = Fraction.Of(Table[Table.Length - 1]);
        if (X <= x0) return y0;
        if (X >= xn) return yn;
        for (int i = 0; i <= Table.Length - 4; i += 2)
        {
            Fraction a = Fraction.Of(Table[i]), ya = Fraction.Of(Table[i + 1]);
            Fraction b = Fraction.Of(Table[i + 2]), yb = Fraction.Of(Table[i + 3]);
            if (X <= b) return ya + (yb - ya) * (X - a) / (b - a);
        }
        return yn;
    }

    private static (MassRateGPerMin BaseMuscleRateGPerMin, MassRateGPerMin BasePlasmaRateGPerMin)
        ComputeBaseChoRatesPerMin(PowerW EffortWatts, PowerW Vo2maxWatts)
    {
        PowerW EffW = PowerW.Max(PowerW.Zero, EffortWatts);
        if (EffW <= PowerW.Zero)
            return (MassRateGPerMin.Zero, MassRateGPerMin.Zero);

        PowerW Vo2W = Vo2maxWatts <= PowerW.Zero
            ? Energy.Vo2maxWatts
            : PowerW.Max(PowerW.W(Fraction.Of(200.0)), Vo2maxWatts);
        PowerW AerobicW = PowerW.Min(EffW, Vo2W);
        PowerW AnaerobicW = PowerW.Max(PowerW.Zero, EffW - Vo2W);

        Fraction IntensityFrac = EffW / Vo2W;
        Fraction ChoKcalPerG = Fraction.Of(Energy.ChoKcalPerG);
        Fraction AerobicKcalMin = AerobicW.W() * Fraction.Of(60.0) / Fraction.Of(4184.0);
        Fraction AerobicChoGPerMin = AerobicKcalMin
            * Interpolate(Energy.CrossoverFrac, IntensityFrac)
            / ChoKcalPerG;
        Fraction BaseMuscleShare = Interpolate(Energy.MuscleShareFrac, IntensityFrac);
        MassRateGPerMin BasePlasmaRateGPerMin = MassRateGPerMin.GPerMin(
            AerobicChoGPerMin * (Fraction.One - BaseMuscleShare));
        // Supra-VO2max bursts draw anaerobic glycolysis from muscle glycogen, never fat.
        Fraction AnaerobicMuscleGPerMin = (AnaerobicW.W() * Fraction.Of(60.0) / Fraction.Of(4184.0))
            / ChoKcalPerG;
        MassRateGPerMin BaseMuscleRateGPerMin = MassRateGPerMin.GPerMin(
            AerobicChoGPerMin * BaseMuscleShare + AnaerobicMuscleGPerMin);
        return (BaseMuscleRateGPerMin, BasePlasmaRateGPerMin);
    }

    /// <summary>One tick's burn using reference VO2max.</summary>
    public GlycogenBurnResult Burn(PowerW EffortWatts, WorldHours ElapsedWorldHours)
        => Burn(EffortWatts, Energy.Vo2maxWatts, ElapsedWorldHours, MassG.Zero);

    /// <summary>Compatibility overload accepting exogenous carbohydrate grams as a plain figure.</summary>
    public GlycogenBurnResultLegacy Burn(PowerW EffortWatts, PowerW Vo2maxWatts,
        WorldHours ElapsedWorldHours, Fraction ExogenousCarbG)
    {
        GlycogenBurnResult Result = Burn(EffortWatts, Vo2maxWatts, ElapsedWorldHours,
            MassG.FromArithmetic(ExogenousCarbG));
        return new GlycogenBurnResultLegacy(
            Result.RawPlasmaDemandG.Grams(),
            Result.ExoForPlasmaG.Grams(),
            Result.ExogenousCarbUsedG.Grams(),
            Result.MuscleBurnedKcal.Kcal());
    }

    /// <summary>One tick's burn scaled to <paramref name="Vo2maxWatts"/>,
    /// integrating analytically across the 20% taper toward the 5% structural
    /// floor (step-size invariant, shifting tapered muscle CHO to lipid rather
    /// than dumping onto the liver). Concurrent absorbed exogenous carbohydrate
    /// covers plasma glucose first and spares up to 20% of muscle glycogen burn
    /// (Coyle et al. 1986).</summary>
    public GlycogenBurnResult Burn(PowerW EffortWatts, PowerW Vo2maxWatts,
        WorldHours ElapsedWorldHours, MassG ExogenousCarbG)
    {
        WorldMinutes ElapsedMin = WorldMinutes.From(ElapsedWorldHours);
        if (ElapsedMin <= WorldMinutes.Zero)
            return new GlycogenBurnResult(MassG.Zero, MassG.Zero, MassG.Zero, EnergyKcal.Zero);

        var (BaseMuscleRateGPerMin, BasePlasmaRateGPerMin) =
            ComputeBaseChoRatesPerMin(EffortWatts, Vo2maxWatts);
        MassG RawPlasmaG = BasePlasmaRateGPerMin * ElapsedMin;
        MassG ExoG = MassG.Max(MassG.Zero, ExogenousCarbG);
        MassG ExoForPlasmaG = MassG.Min(ExoG, RawPlasmaG);
        MassG ExoLeftAfterPlasmaG = MassG.FromArithmetic(
            (ExoG.Grams() - ExoForPlasmaG.Grams()).Max(Fraction.Zero));

        Fraction StoreCapacityG = Fraction.Of(Energy.GlycogenStoreG);
        Fraction CurPct = StorePct.Percent();
        Fraction BaseMuscleRatePctPerMin = BaseMuscleRateGPerMin.GramsPerMin()
            / StoreCapacityG * Fraction.Of(100.0);
        MassRateGPerMin ExoLeftRateGPerMin = MassRateGPerMin.GPerMin(
            ExoLeftAfterPlasmaG.Grams() / ElapsedMin.Minutes());

        // Integrate across linear and <20% exponential taper; whenever the trajectory
        // starts below or crosses below 20% mid-tick with partial exogenous sparing over
        // >1 min, substep at <=1 min so late-tick surplus CHO never smears backwards.
        bool CrossesOrInTaper = CurPct <= Fraction.Of(20.0)
            || IntegrateMuscleBurnPct(CurPct, BaseMuscleRatePctPerMin, ElapsedMin) < Fraction.Of(20.0);
        int Substeps = (CrossesOrInTaper && ExoLeftAfterPlasmaG > MassG.Zero
            && ElapsedMin > WorldMinutes.Minutes(Fraction.One))
            ? CeilingSubsteps(ElapsedMin.Minutes(), 180)
            : 1;
        WorldMinutes SubMin = WorldMinutes.Minutes(ElapsedMin.Minutes() / Fraction.Of(Substeps));
        MassG SubExoLeftG = ExoLeftRateGPerMin * SubMin;
        Fraction Pct = CurPct;
        MassG TotalSparedG = MassG.Zero;

        for (int s = 0; s < Substeps; s++)
        {
            Fraction SpareFactor = Fraction.One;
            if (SubExoLeftG > MassG.Zero && BaseMuscleRatePctPerMin > Fraction.Zero
                && Pct > Fraction.Of(5.0))
            {
                Fraction AtMinSG = ((Pct - IntegrateMuscleBurnPct(
                        Pct, BaseMuscleRatePctPerMin * Fraction.Of(0.80), SubMin))
                    / Fraction.Of(100.0) * StoreCapacityG).Max(Fraction.Zero);
                if (Fraction.Of(0.25) * AtMinSG <= SubExoLeftG.Grams())
                {
                    SpareFactor = Fraction.Of(0.80);
                }
                else
                {
                    Fraction Lo = Fraction.Of(0.80), Hi = Fraction.One;
                    for (int i = 0; i < 20; i++)
                    {
                        Fraction Mid = Fraction.Of(0.5) * (Lo + Hi);
                        Fraction BurnMidG = ((Pct - IntegrateMuscleBurnPct(
                                Pct, BaseMuscleRatePctPerMin * Mid, SubMin))
                            / Fraction.Of(100.0) * StoreCapacityG).Max(Fraction.Zero);
                        Fraction SparedMidG = ((Fraction.One - Mid) / Mid) * BurnMidG;
                        if (SparedMidG > SubExoLeftG.Grams()) Lo = Mid;
                        else Hi = Mid;
                    }
                    SpareFactor = Hi;
                }
            }

            Fraction NextPct = IntegrateMuscleBurnPct(Pct, BaseMuscleRatePctPerMin * SpareFactor, SubMin);
            MassG SubActualMuscleG = MassG.FromArithmetic(
                ((Pct - NextPct) / Fraction.Of(100.0) * StoreCapacityG).Max(Fraction.Zero));
            if (SpareFactor < Fraction.One)
            {
                MassG SparedThisSubG = MassG.FromArithmetic(
                    ((Fraction.One - SpareFactor) / SpareFactor) * SubActualMuscleG.Grams());
                TotalSparedG += MassG.Min(SubExoLeftG, SparedThisSubG);
            }
            Pct = NextPct;
        }

        StorePct = GlycogenPct.FromArithmetic(Pct.Max(Fraction.Zero));
        EnergyKcal MuscleBurnedKcal = EnergyKcal.Kcal(
            ((CurPct - Pct) / Fraction.Of(100.0) * StoreCapacityG * Fraction.Of(Energy.ChoKcalPerG))
                .Max(Fraction.Zero));
        MassG ExogenousUsedG = ExoForPlasmaG + TotalSparedG;
        return new GlycogenBurnResult(
            RawPlasmaG,
            ExoForPlasmaG,
            ExogenousUsedG,
            MuscleBurnedKcal);
    }

    /// <summary>Exact analytical integration of muscle glycogen burn: linear down
    /// to 20%, then exponential taper dP/dt = -r * (P - 5) / 15 toward the 5%
    /// structural floor so large steps never overshoot 5%.</summary>
    private static Fraction IntegrateMuscleBurnPct(Fraction startPct, Fraction ratePctPerMin,
        WorldMinutes minutes)
    {
        if (ratePctPerMin <= Fraction.Zero || minutes <= WorldMinutes.Zero || startPct <= Fraction.Of(5.0))
            return startPct;

        Fraction pct = startPct;
        Fraction remMin = minutes.Minutes();
        if (pct > Fraction.Of(20.0))
        {
            Fraction minTo20 = (pct - Fraction.Of(20.0)) / ratePctPerMin;
            if (remMin <= minTo20)
                return pct - ratePctPerMin * remMin;
            pct = Fraction.Of(20.0);
            remMin -= minTo20;
        }
        // Exponential decay toward 5% structural floor: d(P - 5)/dt = -(rate/15)*(P - 5).
        return Fraction.Of(5.0)
            + (pct - Fraction.Of(5.0)) * (-(ratePctPerMin / Fraction.Of(15.0)) * remMin).Exp();
    }

    private static int CeilingSubsteps(Fraction ratio, int maxSubsteps)
    {
        if (ratio <= Fraction.One) return 1;
        if (ratio >= Fraction.Of(maxSubsteps)) return maxSubsteps;
        int lo = 1, hi = maxSubsteps;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (Fraction.Of(mid) < ratio) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>The store's burn rate in percent per world hour.</summary>
    internal PctPerHour BurnPerHour(PowerW EffortWatts)
        => BurnPerHour(EffortWatts, Energy.Vo2maxWatts);

    internal PctPerHour BurnPerHour(PowerW EffortWatts, PowerW Vo2maxWatts)
    {
        var (BaseMuscleRateGPerMin, _) = ComputeBaseChoRatesPerMin(EffortWatts, Vo2maxWatts);
        Fraction Pct = StorePct.Percent();
        Fraction Taper = Pct < Fraction.Of(20.0)
            ? ((Pct - Fraction.Of(5.0)) / Fraction.Of(15.0)).Limit01()
            : Fraction.One;
        return PctPerHour.PerHour(BaseMuscleRateGPerMin.GramsPerMin() * Taper
            / Fraction.Of(Energy.GlycogenStoreG) * Fraction.Of(100.0) * Fraction.Of(60.0));
    }

    /// <summary>One tick's refuel: the sleep rate asleep, the fed rate awake
    /// at rest, and only at rest. Scales with fuel availability and saturates
    /// toward full.</summary>
    public void Refuel(bool Sleeping, bool AtRest, RateScaleFraction FuelFrac,
        WorldHours ElapsedWorldHours)
    {
        if (!Sleeping && !AtRest) return;
        PctPerHour RefillPctPerHour = Sleeping
            ? PctPerHour.PerHour(Fraction.Of(Energy.SleepGlycogenPctPerHour))
            : PctPerHour.PerHour(Fraction.Of(Energy.AwakeGlycogenPctPerHour));
        Fraction RatePerHour = RefillPctPerHour.PerHour() * FuelFrac.Fraction()
            / Fraction.Of(100.0);
        Fraction DeficitPct = Fraction.Of(100.0) - StorePct.Percent();
        Fraction NewDeficitPct = DeficitPct
            * (-(RatePerHour * ElapsedWorldHours.Hours())).Exp();
        StorePct = GlycogenPct.FromArithmetic(Fraction.Of(100.0) - NewDeficitPct);
        if (StorePct > GlycogenPct.Pct(100.0)) StorePct = GlycogenPct.Pct(100.0);
    }

    /// <summary>Refuels muscle glycogen from absorbed dietary carbohydrate over
    /// <paramref name="CarbWindowHours"/> (5.5%/h awake, 7.0%/h sleep; Ivy 1988 /
    /// Blom 1987), dietary protein gluconeogenesis (up to 75% ceiling on zero-carb
    /// diets; Bisschop 2000 / Volek 2016), and slow fasted Cori/GNG recovery (~0.7%/h
    /// up to 35% to escape bonk lock; Casey et al. 2000).</summary>
    public (EnergyKcal FeedRefillKcal, EnergyKcal PostRefillKcal, EnergyKcal CarbFundedKcal, MassG ProtGngUsedG)
        RefuelFromAvailableCarbs(bool Sleeping, bool AtRest, EnergyKcal AvailableCarbKcal,
            bool FastedCoriAllowed, WorldHours CarbWindowHours, WorldHours TotalRestHours,
            EnergyKcal AbsorbedProteinKcal = default)
    {
        if (!Sleeping && !AtRest)
            return (EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero, MassG.Zero);
        if (TotalRestHours <= WorldHours.Zero)
            return (EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero, MassG.Zero);

        Fraction CurPct = StorePct.Percent();
        if (CurPct >= Fraction.Of(100.0))
            return (EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero, MassG.Zero);

        Fraction StoreCapacityG = Fraction.Of(Energy.GlycogenStoreG);
        Fraction ChoKcalPerG = Fraction.Of(Energy.ChoKcalPerG);
        EnergyKcal FullKcal = EnergyKcal.Kcal(StoreCapacityG * ChoKcalPerG);
        PctPerHour RatePctPerH = Sleeping
            ? PctPerHour.PerHour(Fraction.Of(Energy.SleepGlycogenPctPerHour))
            : PctPerHour.PerHour(Fraction.Of(5.5));

        // First: dietary carbohydrate-driven synthesis strictly over the active absorption window.
        WorldHours CarbH = WorldHours.Hours(
            CarbWindowHours.Hours().LimitTo(Fraction.Zero, TotalRestHours.Hours()));
        Fraction DeficitPct = Fraction.Of(100.0) - CurPct;
        Fraction MaxSynthWindowPct = CarbH > WorldHours.Zero
            ? DeficitPct * (Fraction.One - (-(RatePctPerH.PerHour() / Fraction.Of(100.0)) * CarbH.Hours()).Exp())
            : Fraction.Zero;
        Fraction CarbGainPct = Fraction.Zero;
        if (CarbH > WorldHours.Zero && AvailableCarbKcal > EnergyKcal.Zero)
        {
            Fraction AvailPct = (AvailableCarbKcal / FullKcal) * Fraction.Of(100.0);
            CarbGainPct = MaxSynthWindowPct.Min(AvailPct);
        }

        Fraction AfterCarbPct = (CurPct + CarbGainPct).Min(Fraction.Of(100.0));

        // Second: dietary protein gluconeogenesis (zero-carb meat/fish diets) restores
        // depleted muscle glycogen up to 75% at ~1.5%/h without stacking above maximal
        // glycogen synthase rate, reporting exact glucose grams used so liver GNG never
        // double-counts the same amino acids.
        Fraction ProtGngGainPct = Fraction.Zero;
        Fraction ZeroCarbProteinCeilingPct = Fraction.Of(75.0);
        EnergyKcal ProtKcal = AbsorbedProteinKcal > EnergyKcal.Zero ? AbsorbedProteinKcal : EnergyKcal.Zero;
        Fraction RemSynthRoomPct = (MaxSynthWindowPct - CarbGainPct).Max(Fraction.Zero);
        if (CarbH > WorldHours.Zero && ProtKcal > EnergyKcal.Zero
            && RemSynthRoomPct > Fraction.Zero && AfterCarbPct < ZeroCarbProteinCeilingPct)
        {
            EnergyKcal ProtGngMaxKcal = EnergyKcal.Kcal(
                (ProtKcal.Kcal() / Fraction.Of(4.0)) * Fraction.Of(0.35) * ChoKcalPerG);
            Fraction ProtAvailPct = (ProtGngMaxKcal / FullKcal) * Fraction.Of(100.0);
            Fraction RemToProtCeil = ZeroCarbProteinCeilingPct - AfterCarbPct;
            Fraction MaxProtRatePct = RemToProtCeil
                * (Fraction.One - (-(Fraction.Of(1.5) / Fraction.Of(100.0)) * CarbH.Hours()).Exp());
            ProtGngGainPct = RemSynthRoomPct.Min(MaxProtRatePct.Min(ProtAvailPct));
        }
        Fraction AfterProtPct = (AfterCarbPct + ProtGngGainPct).Min(Fraction.Of(100.0));

        // Third: slow fasted Cori/gluconeogenic recovery (~0.7%/h up to 35% ceiling;
        // Casey et al. 2000) during any un-saturated portion of the rest period so bonked
        // fasted survivors escape permanent lockout without trace carbs blocking it.
        Fraction FastedFeedGainPct = Fraction.Zero;
        Fraction FastedPostGainPct = Fraction.Zero;
        Fraction FastedCoriCeilingPct = Fraction.Of(35.0);
        if (FastedCoriAllowed && AfterProtPct < FastedCoriCeilingPct)
        {
            if (CarbH > WorldHours.Zero)
            {
                Fraction CoriFeedCap = (FastedCoriCeilingPct - CurPct)
                    * (Fraction.One - (-Fraction.Of(0.0467) * CarbH.Hours()).Exp());
                FastedFeedGainPct = (FastedCoriCeilingPct - AfterProtPct)
                    .Min(CoriFeedCap - (CarbGainPct + ProtGngGainPct))
                    .Max(Fraction.Zero);
            }
            WorldHours PostH = WorldHours.Hours((TotalRestHours.Hours() - CarbH.Hours()).Max(Fraction.Zero));
            Fraction StartPostPct = AfterProtPct + FastedFeedGainPct;
            if (PostH > WorldHours.Zero && StartPostPct < FastedCoriCeilingPct)
            {
                Fraction RemToCeiling = FastedCoriCeilingPct - StartPostPct;
                FastedPostGainPct = RemToCeiling
                    * (Fraction.One - (-Fraction.Of(0.0467) * PostH.Hours()).Exp());
            }
        }

        Fraction FeedGainPct = CarbGainPct + ProtGngGainPct + FastedFeedGainPct;
        Fraction PostGainPct = FastedPostGainPct;
        Fraction NextPct = (CurPct + FeedGainPct + PostGainPct).Min(Fraction.Of(100.0));
        StorePct = GlycogenPct.FromArithmetic(NextPct);
        EnergyKcal FeedKcal = FullKcal * (FeedGainPct / Fraction.Of(100.0));
        EnergyKcal PostKcal = FullKcal * (PostGainPct / Fraction.Of(100.0));
        EnergyKcal CarbKcal = FullKcal * (CarbGainPct / Fraction.Of(100.0));
        MassG ProtGngG = MassG.FromArithmetic(ProtGngGainPct / Fraction.Of(100.0) * StoreCapacityG);
        return (FeedKcal, PostKcal, CarbKcal, ProtGngG);
    }
}

internal readonly record struct GlycogenBurnResult(
    MassG RawPlasmaDemandG,
    MassG ExoForPlasmaG,
    MassG ExogenousCarbUsedG,
    EnergyKcal MuscleBurnedKcal)
{
    public MassG HepaticPlasmaDemandG =>
        MassG.FromArithmetic((RawPlasmaDemandG.Grams() - ExoForPlasmaG.Grams()).Max(Fraction.Zero));
}

internal readonly record struct GlycogenBurnResultLegacy(
    Fraction RawPlasmaDemandG,
    Fraction ExoForPlasmaG,
    Fraction ExogenousCarbUsedG,
    Fraction MuscleBurnedKcal)
{
    public Fraction HepaticPlasmaDemandG => (RawPlasmaDemandG - ExoForPlasmaG).Max(Fraction.Zero);
}
