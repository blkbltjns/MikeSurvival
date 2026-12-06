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

    private static (double BaseMuscleGPerMin, double BasePlasmaGPerMin)
        ComputeBaseChoRatesPerMin(PowerW EffortWatts, PowerW Vo2maxWatts)
    {
        double EffW = System.Math.Max(0.0, EffortWatts.W().ToDisplayDouble());
        if (EffW <= 0.0) return (0.0, 0.0);

        double Vo2W = Vo2maxWatts <= PowerW.Zero
            ? Energy.Vo2maxWatts.W().ToDisplayDouble()
            : System.Math.Max(200.0, Vo2maxWatts.W().ToDisplayDouble());
        double AerobicW = System.Math.Min(EffW, Vo2W);
        double AnaerobicW = System.Math.Max(0.0, EffW - Vo2W);

        Fraction IntensityFrac = Fraction.Of(EffW / Vo2W);
        double AerobicKcalMin = AerobicW * 60.0 / 4184.0;
        double AerobicChoGPerMin = AerobicKcalMin
            * Interpolate(Energy.CrossoverFrac, IntensityFrac).ToDisplayDouble()
            / Energy.ChoKcalPerG;
        double BaseMuscleShare = Interpolate(Energy.MuscleShareFrac, IntensityFrac).ToDisplayDouble();
        double BasePlasmaGPerMin = AerobicChoGPerMin * (1.0 - BaseMuscleShare);
        // Supra-VO2max bursts draw anaerobic glycolysis from muscle glycogen, never fat.
        double AnaerobicMuscleGPerMin = (AnaerobicW * 60.0 / 4184.0) / Energy.ChoKcalPerG;
        double BaseMuscleGPerMin = AerobicChoGPerMin * BaseMuscleShare + AnaerobicMuscleGPerMin;
        return (BaseMuscleGPerMin, BasePlasmaGPerMin);
    }

    /// <summary>One tick's burn using reference VO2max.</summary>
    public GlycogenBurnResult Burn(PowerW EffortWatts, WorldHours ElapsedWorldHours)
        => Burn(EffortWatts, Energy.Vo2maxWatts, ElapsedWorldHours, Fraction.Zero);

    /// <summary>One tick's burn scaled to <paramref name="Vo2maxWatts"/>,
    /// integrating analytically across the 20% taper toward the 5% structural
    /// floor (step-size invariant, shifting tapered muscle CHO to lipid rather
    /// than dumping onto the liver). Concurrent absorbed exogenous carbohydrate
    /// covers plasma glucose first and spares up to 20% of muscle glycogen burn
    /// (Coyle et al. 1986).</summary>
    public GlycogenBurnResult Burn(PowerW EffortWatts, PowerW Vo2maxWatts,
        WorldHours ElapsedWorldHours, Fraction ExogenousCarbG)
    {
        double ElapsedMin = ElapsedWorldHours.Hours().ToDisplayDouble() * 60.0;
        if (ElapsedMin <= 0.0)
            return new GlycogenBurnResult(Fraction.Zero, Fraction.Zero, Fraction.Zero, Fraction.Zero);

        var (BaseMuscleGPerMin, BasePlasmaGPerMin) = ComputeBaseChoRatesPerMin(EffortWatts, Vo2maxWatts);
        double RawPlasmaG = BasePlasmaGPerMin * ElapsedMin;
        double ExoG = System.Math.Max(0.0, ExogenousCarbG.ToDisplayDouble());
        double ExoForPlasmaG = System.Math.Min(ExoG, RawPlasmaG);
        double ExoLeftAfterPlasmaG = System.Math.Max(0.0, ExoG - ExoForPlasmaG);

        double CurPct = StorePct.Percent().ToDisplayDouble();
        double BaseMuscleRatePctPerMin = BaseMuscleGPerMin / Energy.GlycogenStoreG * 100.0;
        double ExoLeftRatePerMin = ExoLeftAfterPlasmaG / ElapsedMin;

        // Integrate across linear and <20% exponential taper; whenever the trajectory
        // starts below or crosses below 20% mid-tick with partial exogenous sparing over
        // >1 min, substep at <=1 min so late-tick surplus CHO never smears backwards.
        bool CrossesOrInTaper = CurPct <= 20.0
            || IntegrateMuscleBurnPct(CurPct, BaseMuscleRatePctPerMin, ElapsedMin) < 20.0;
        int Substeps = (CrossesOrInTaper && ExoLeftAfterPlasmaG > 1e-12 && ElapsedMin > 1.0)
            ? System.Math.Min(180, (int)System.Math.Ceiling(ElapsedMin))
            : 1;
        double SubMin = ElapsedMin / Substeps;
        double SubExoLeftG = ExoLeftRatePerMin * SubMin;
        double Pct = CurPct;
        double TotalSparedG = 0.0;

        for (int s = 0; s < Substeps; s++)
        {
            double SpareFactor = 1.0;
            if (SubExoLeftG > 1e-12 && BaseMuscleRatePctPerMin > 1e-12 && Pct > 5.0)
            {
                double AtMinS = System.Math.Max(0.0,
                    (Pct - IntegrateMuscleBurnPct(Pct, BaseMuscleRatePctPerMin * 0.80, SubMin))
                    / 100.0 * Energy.GlycogenStoreG);
                if (0.25 * AtMinS <= SubExoLeftG)
                {
                    SpareFactor = 0.80;
                }
                else
                {
                    double Lo = 0.80, Hi = 1.0;
                    for (int i = 0; i < 20; i++)
                    {
                        double Mid = 0.5 * (Lo + Hi);
                        double BurnMid = System.Math.Max(0.0,
                            (Pct - IntegrateMuscleBurnPct(Pct, BaseMuscleRatePctPerMin * Mid, SubMin))
                            / 100.0 * Energy.GlycogenStoreG);
                        double SparedMid = ((1.0 - Mid) / Mid) * BurnMid;
                        if (SparedMid > SubExoLeftG) Lo = Mid;
                        else Hi = Mid;
                    }
                    SpareFactor = Hi;
                }
            }

            double NextPct = IntegrateMuscleBurnPct(Pct, BaseMuscleRatePctPerMin * SpareFactor, SubMin);
            double SubActualMuscleG = System.Math.Max(0.0, (Pct - NextPct) / 100.0 * Energy.GlycogenStoreG);
            if (SpareFactor < 1.0)
                TotalSparedG += System.Math.Min(SubExoLeftG, ((1.0 - SpareFactor) / SpareFactor) * SubActualMuscleG);
            Pct = NextPct;
        }

        StorePct = GlycogenPct.FromArithmetic(Fraction.Of(System.Math.Max(0.0, Pct)));
        double MuscleBurnedKcal = System.Math.Max(0.0, (CurPct - Pct) / 100.0 * Energy.GlycogenStoreG * Energy.ChoKcalPerG);
        double ExogenousUsedG = ExoForPlasmaG + TotalSparedG;
        return new GlycogenBurnResult(
            Fraction.Of(RawPlasmaG),
            Fraction.Of(ExoForPlasmaG),
            Fraction.Of(ExogenousUsedG),
            Fraction.Of(MuscleBurnedKcal));
    }

    /// <summary>Exact analytical integration of muscle glycogen burn: linear down
    /// to 20%, then exponential taper dP/dt = -r * (P - 5) / 15 toward the 5%
    /// structural floor so large steps never overshoot 5%.</summary>
    private static double IntegrateMuscleBurnPct(double startPct, double ratePctPerMin, double minutes)
    {
        if (ratePctPerMin <= 0.0 || minutes <= 0.0 || startPct <= 5.0)
            return startPct;

        double pct = startPct;
        double remMin = minutes;
        if (pct > 20.0)
        {
            double minTo20 = (pct - 20.0) / ratePctPerMin;
            if (remMin <= minTo20)
                return pct - ratePctPerMin * remMin;
            pct = 20.0;
            remMin -= minTo20;
        }
        // Exponential decay toward 5% structural floor: d(P - 5)/dt = -(rate/15)*(P - 5).
        return 5.0 + (pct - 5.0) * System.Math.Exp(-(ratePctPerMin / 15.0) * remMin);
    }

    /// <summary>The store's burn rate in percent per world hour.</summary>
    internal PctPerHour BurnPerHour(PowerW EffortWatts)
        => BurnPerHour(EffortWatts, Energy.Vo2maxWatts);

    internal PctPerHour BurnPerHour(PowerW EffortWatts, PowerW Vo2maxWatts)
    {
        var (BaseMuscleGPerMin, _) = ComputeBaseChoRatesPerMin(EffortWatts, Vo2maxWatts);
        double Pct = StorePct.Percent().ToDisplayDouble();
        double Taper = Pct < 20.0 ? System.Math.Clamp((Pct - 5.0) / 15.0, 0.0, 1.0) : 1.0;
        return PctPerHour.PerHour(Fraction.Of(BaseMuscleGPerMin * Taper / Energy.GlycogenStoreG * 100.0 * 60.0));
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
    public (EnergyKcal FeedRefillKcal, EnergyKcal PostRefillKcal, EnergyKcal CarbFundedKcal, Fraction ProtGngUsedG)
        RefuelFromAvailableCarbs(bool Sleeping, bool AtRest, EnergyKcal AvailableCarbKcal,
            bool FastedCoriAllowed, WorldHours CarbWindowHours, WorldHours TotalRestHours,
            EnergyKcal AbsorbedProteinKcal = default)
    {
        if (!Sleeping && !AtRest)
            return (EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero, Fraction.Zero);
        double TotalH = TotalRestHours.Hours().ToDisplayDouble();
        if (TotalH <= 0.0)
            return (EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero, Fraction.Zero);

        double CurPct = StorePct.Percent().ToDisplayDouble();
        if (CurPct >= 100.0)
            return (EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero, Fraction.Zero);

        double FullKcal = Energy.GlycogenStoreG * Energy.ChoKcalPerG;
        double RatePctPerH = Sleeping ? Energy.SleepGlycogenPctPerHour : 5.5;

        // First: dietary carbohydrate-driven synthesis strictly over the active absorption window.
        double CarbH = System.Math.Clamp(CarbWindowHours.Hours().ToDisplayDouble(), 0.0, TotalH);
        double DeficitPct = 100.0 - CurPct;
        double MaxSynthWindowPct = CarbH > 1e-9
            ? DeficitPct * (1.0 - System.Math.Exp(-(RatePctPerH / 100.0) * CarbH))
            : 0.0;
        double CarbGainPct = 0.0;
        if (CarbH > 1e-9 && AvailableCarbKcal > EnergyKcal.Zero)
        {
            double AvailPct = AvailableCarbKcal.Kcal().ToDisplayDouble() / FullKcal * 100.0;
            CarbGainPct = System.Math.Min(MaxSynthWindowPct, AvailPct);
        }

        double AfterCarbPct = System.Math.Min(100.0, CurPct + CarbGainPct);

        // Second: dietary protein gluconeogenesis (zero-carb meat/fish diets) restores
        // depleted muscle glycogen up to 75% at ~1.5%/h without stacking above maximal
        // glycogen synthase rate, reporting exact glucose grams used so liver GNG never
        // double-counts the same amino acids.
        double ProtGngGainPct = 0.0;
        const double ZeroCarbProteinCeilingPct = 75.0;
        double ProtKcal = System.Math.Max(0.0, AbsorbedProteinKcal.Kcal().ToDisplayDouble());
        double RemSynthRoomPct = System.Math.Max(0.0, MaxSynthWindowPct - CarbGainPct);
        if (CarbH > 1e-9 && ProtKcal > 1e-9 && RemSynthRoomPct > 1e-9 && AfterCarbPct < ZeroCarbProteinCeilingPct)
        {
            double ProtGngMaxKcal = (ProtKcal / 4.0) * 0.35 * Energy.ChoKcalPerG;
            double ProtAvailPct = ProtGngMaxKcal / FullKcal * 100.0;
            double RemToProtCeil = ZeroCarbProteinCeilingPct - AfterCarbPct;
            double MaxProtRatePct = RemToProtCeil * (1.0 - System.Math.Exp(-(1.5 / 100.0) * CarbH));
            ProtGngGainPct = System.Math.Min(RemSynthRoomPct, System.Math.Min(MaxProtRatePct, ProtAvailPct));
        }
        double AfterProtPct = System.Math.Min(100.0, AfterCarbPct + ProtGngGainPct);

        // Third: slow fasted Cori/gluconeogenic recovery (~0.7%/h up to 35% ceiling;
        // Casey et al. 2000) during any un-saturated portion of the rest period so bonked
        // fasted survivors escape permanent lockout without trace carbs blocking it.
        double FastedFeedGainPct = 0.0;
        double FastedPostGainPct = 0.0;
        const double FastedCoriCeilingPct = 35.0;
        if (FastedCoriAllowed && AfterProtPct < FastedCoriCeilingPct)
        {
            if (CarbH > 1e-9)
            {
                double CoriFeedCap = (FastedCoriCeilingPct - CurPct) * (1.0 - System.Math.Exp(-0.0467 * CarbH));
                FastedFeedGainPct = System.Math.Max(0.0,
                    System.Math.Min(FastedCoriCeilingPct - AfterProtPct, CoriFeedCap - (CarbGainPct + ProtGngGainPct)));
            }
            double PostH = System.Math.Max(0.0, TotalH - CarbH);
            double StartPostPct = AfterProtPct + FastedFeedGainPct;
            if (PostH > 1e-9 && StartPostPct < FastedCoriCeilingPct)
            {
                double RemToCeiling = FastedCoriCeilingPct - StartPostPct;
                FastedPostGainPct = RemToCeiling * (1.0 - System.Math.Exp(-0.0467 * PostH));
            }
        }

        double FeedGainPct = CarbGainPct + ProtGngGainPct + FastedFeedGainPct;
        double PostGainPct = FastedPostGainPct;
        double NextPct = System.Math.Min(100.0, CurPct + FeedGainPct + PostGainPct);
        StorePct = GlycogenPct.FromArithmetic(Fraction.Of(NextPct));
        double FeedKcal = FeedGainPct / 100.0 * FullKcal;
        double PostKcal = PostGainPct / 100.0 * FullKcal;
        double CarbKcal = CarbGainPct / 100.0 * FullKcal;
        double ProtGngG = ProtGngGainPct / 100.0 * Energy.GlycogenStoreG;
        return (
            EnergyKcal.Kcal(Fraction.Of(FeedKcal)),
            EnergyKcal.Kcal(Fraction.Of(PostKcal)),
            EnergyKcal.Kcal(Fraction.Of(CarbKcal)),
            Fraction.Of(ProtGngG));
    }
}

internal readonly record struct GlycogenBurnResult(
    Fraction RawPlasmaDemandG,
    Fraction ExoForPlasmaG,
    Fraction ExogenousCarbUsedG,
    Fraction MuscleBurnedKcal)
{
    public Fraction HepaticPlasmaDemandG => (RawPlasmaDemandG - ExoForPlasmaG).Max(Fraction.Zero);
}
