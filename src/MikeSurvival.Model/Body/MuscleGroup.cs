namespace MikeSurvival.Model;

/// <summary>Muscle group identity used across demand tables, anaerobic reserve
/// capacities, and persistence keys.</summary>
public enum GroupKind
{
    Legs = 0,
    Arms = 1,
    Back = 2,
}

/// <summary>Neuromuscular strength recovery pools (fast 9 min, middle 45 min,
/// slow 42 h).</summary>
public enum StrengthPool
{
    Fast = 0,
    Middle = 1,
    Slow = 2,
}

/// <summary>One muscle group of the body. Owns its anaerobic reserve, biphasic
/// refill pools, three strength-deficit pools, coupling countdown, and
/// intra-group transitions. Internal to <c>MikeSurvival.Model</c>; callers
/// interact through <see cref="Body"/>.</summary>
internal sealed class MuscleGroup
{
    internal static readonly StrengthPool[] AllPools =
    {
        StrengthPool.Fast,
        StrengthPool.Middle,
        StrengthPool.Slow,
    };

    private readonly PctPoints[] _strengthPoolPct = new PctPoints[3];

    internal MuscleGroup(GroupKind group)
    {
        Kind = group;
        ReservePct = ReserveTankPct.Pct(100.0);
    }

    public GroupKind Kind { get; }

    // --- typed state
    public ReserveTankPct ReservePct { get; internal set; }
    public ReserveTankPct RefillFastPct { get; internal set; }
    public ReserveTankPct RefillSlowPct { get; internal set; }

    /// <summary>Exhaustion read directly from the reserve: engaged while at or
    /// below <see cref="Energy.ExhaustionEntryPct"/>, cleared as soon as it
    /// rises above.</summary>
    public bool Exhausted => ReservePct <= Energy.ExhaustionEntryPct;

    public bool CouplingArmed { get; internal set; }
    public WorldMinutes CouplingTimerMin { get; internal set; }

    /// <summary>The strength deficit in one recovery pool, in percentage points.</summary>
    public PctPoints StrengthPoolPct(StrengthPool pool)
        => _strengthPoolPct[(int)pool];

    /// <summary>Writes one strength recovery pool's deficit (used during state
    /// construction and save restoration).</summary>
    internal void WriteStrengthPoolPct(StrengthPool pool, PctPoints valuePct)
        => _strengthPoolPct[(int)pool] = valuePct;

    /// <summary>Current strength as a percent of fresh MVC (100% minus the
    /// sum of the three deficit pools).</summary>
    public StrengthPct StrengthPct
        => StrengthPct.FromFinite(Energy.StrengthFreshPct.Percent()
            - _strengthPoolPct[(int)StrengthPool.Fast].Points()
            - _strengthPoolPct[(int)StrengthPool.Middle].Points()
            - _strengthPoolPct[(int)StrengthPool.Slow].Points());

    public bool IsCouplingDrained =>
        ReservePct <= Energy.CouplingTriggerTankPct
        || StrengthPct <= Energy.CouplingTriggerStrengthPct;

    /// <summary>Above-limit power drain recorded on the last tick (positive
    /// part; zero at rest and in sleep, not persisted).</summary>
    public PowerW AboveLimitDrainWatts { get; internal set; }

    internal void WriteAboveLimitDrainWatts(PowerW drainWatts)
        => AboveLimitDrainWatts = drainWatts;

    // --- intra-group transitions

    /// <summary>Hourly reserve drain rate (%/h) caused by power above this
    /// group's sustainable limit.</summary>
    internal PctPerHour ReserveDrainPerHour(PowerW surplusWatts)
    {
        EnergyJ hourlyDrainJ = surplusWatts * WorldHours.Hours(1.0);
        return PctPerHour.PerHour(Fraction.Of(100.0) * (hourlyDrainJ / Energy.TankJ[Kind]));
    }

    /// <summary>Drains this group's anaerobic reserve from power above its
    /// sustainable limit (clamped at the exhaustion floor) and resets the
    /// biphasic refill pools. A non-positive step leaves state unchanged.</summary>
    public void ApplyReserveDrain(PowerW surplusWatts, WorldHours elapsedWorldHours)
    {
        if (elapsedWorldHours <= WorldHours.Zero)
            return;

        AboveLimitDrainWatts = surplusWatts;
        EnergyJ drainJ = surplusWatts * elapsedWorldHours;
        ReservePct = ReservePct - PctPoints.Points(
            Fraction.Of(100.0) * (drainJ / Energy.TankJ[Kind]));
        if (ReservePct < Energy.ExhaustionEntryPct)
            ReservePct = Energy.ExhaustionEntryPct;
        RefillFastPct = ReserveTankPct.Zero;
        RefillSlowPct = ReserveTankPct.Zero;
    }

    /// <summary>Refills the anaerobic reserve toward <paramref name="ceilingNowPct"/>
    /// with sub-CP recovery margin scaling (Skiba et al. 2012) and Ferguson
    /// (2010) 30/70 biphasic reconstitution. Rising ceilings deposit newly
    /// opened deficit into the 30/70 refill pools so <see cref="ReservePct"/>
    /// never jumps upward instantaneously.</summary>
    public void StepReserve(ReserveTankPct ceilingNowPct, bool sleeping,
        bool paying, Fraction recoveryMarginFrac, WorldHours elapsedWorldHours,
        bool easeExcessToCeiling = true)
    {
        if (elapsedWorldHours <= WorldHours.Zero)
            return;

        bool restingOrSleeping = sleeping || !paying;
        Fraction deficitPct = ceilingNowPct.Percent() - ReservePct.Percent();
        if (deficitPct > Fraction.Zero && restingOrSleeping)
        {
            Fraction marginScale = sleeping
                ? Fraction.One
                : recoveryMarginFrac.Limit01();
            if (marginScale <= Fraction.Zero)
                return;

            Fraction poolSumPct = RefillFastPct.Percent() + RefillSlowPct.Percent();
            if (RefillFastPct == ReserveTankPct.Zero && RefillSlowPct == ReserveTankPct.Zero)
            {
                RefillFastPct = ReserveTankPct.FromFinite(
                    Energy.ReserveRefillFastShareFrac * deficitPct);
                RefillSlowPct = ReserveTankPct.FromFinite(
                    Energy.ReserveRefillSlowShareFrac * deficitPct);
            }
            else if (poolSumPct > deficitPct)
            {
                // Ceiling fell while refilling: scale existing pools proportionally to
                // preserve the biphasic fast/slow ratio.
                Fraction scale = deficitPct / poolSumPct;
                RefillFastPct = ReserveTankPct.FromFinite(RefillFastPct.Percent() * scale);
                RefillSlowPct = ReserveTankPct.FromFinite(RefillSlowPct.Percent() * scale);
            }
            else if (poolSumPct < deficitPct)
            {
                // Ceiling rose while refilling (e.g. glycogen restoration): deposit the
                // newly opened deficit into the 30/70 pools so ReservePct stays continuous.
                Fraction addedDeficitPct = deficitPct - poolSumPct;
                RefillFastPct = ReserveTankPct.FromFinite(
                    RefillFastPct.Percent() + Energy.ReserveRefillFastShareFrac * addedDeficitPct);
                RefillSlowPct = ReserveTankPct.FromFinite(
                    RefillSlowPct.Percent() + Energy.ReserveRefillSlowShareFrac * addedDeficitPct);
            }

            WorldSeconds elapsedSec = elapsedWorldHours.ToWorldSeconds();
            RefillFastPct = ReserveTankPct.FromFinite(RefillFastPct.Percent()
                * (-(elapsedSec * marginScale / Energy.ReserveRefillFastTauSec)).Exp());
            RefillSlowPct = ReserveTankPct.FromFinite(RefillSlowPct.Percent()
                * (-(elapsedSec * marginScale / Energy.ReserveRefillSlowTauSec)).Exp());
            ReservePct = ReserveTankPct.FromFinite(ceilingNowPct.Percent()
                - RefillFastPct.Percent()
                - RefillSlowPct.Percent());
        }
        else
        {
            RefillFastPct = ReserveTankPct.Zero;
            RefillSlowPct = ReserveTankPct.Zero;
        }

        if (easeExcessToCeiling && ReservePct > ceilingNowPct)
        {
            // Easing down: reserve follows a falling ceiling at <= 0.1 %/s.
            ReservePct = ReserveTankPct.FromFinite(ReservePct.Percent()
                - Fraction.Of(0.1) * elapsedWorldHours.ToWorldSeconds().Seconds());
            if (ReservePct < ceilingNowPct)
                ReservePct = ceilingNowPct;
        }
        if (ReservePct < ReserveTankPct.Zero)
            ReservePct = ReserveTankPct.Zero;
    }

    /// <summary>Applies an instantaneous strength deficit split across slow,
    /// fast, and middle pools according to <paramref name="demandPct"/>.</summary>
    public void ApplyStrengthLoss(PctPoints deficitPct, DemandPct demandPct)
    {
        PctPoints priorSlow = _strengthPoolPct[(int)StrengthPool.Slow];
        var (fastShare, midShare, slowShare) = StrengthPoolShares(demandPct);

        _strengthPoolPct[(int)StrengthPool.Slow] = PctPoints.FromFinite(
            _strengthPoolPct[(int)StrengthPool.Slow].Points() + deficitPct.Points() * slowShare);
        _strengthPoolPct[(int)StrengthPool.Fast] = PctPoints.FromFinite(
            _strengthPoolPct[(int)StrengthPool.Fast].Points() + deficitPct.Points() * fastShare);
        _strengthPoolPct[(int)StrengthPool.Middle] = PctPoints.FromFinite(
            _strengthPoolPct[(int)StrengthPool.Middle].Points() + deficitPct.Points() * midShare);
        LimitStrengthPoolsPreservingPriorSlow(priorSlow);
    }

    /// <summary>Integrates neuromuscular strength fatigue and recovery over one
    /// tick via exact constant-rate exponential integration (step-size invariant).
    /// Acute fast/middle pools recover regardless of stomach contents; slow
    /// structural repair scales with <paramref name="fuelFrac"/>. Sustained
    /// isometric holds (<paramref name="isometricFrac"/>) amplify fatigue via
    /// vascular occlusion and route more deficit to acute pools.</summary>
    public void StepStrength(DemandPct demandPct, WorldHours elapsedWorldHours,
        RateScaleFraction fuelFrac, PctPerHour minRatePerHour = default,
        Fraction isometricFrac = default)
    {
        if (elapsedWorldHours <= WorldHours.Zero) return;

        Fraction iso = isometricFrac.Limit01();
        PctPerHour lawRate = StrengthLossPctPerHour(demandPct)
            * (Fraction.One + Fraction.Of(1.7) * iso);
        PctPerHour ratePerHour = lawRate >= minRatePerHour ? lawRate : minRatePerHour;
        var (fastShare, midShare, slowShare) = StrengthPoolShares(demandPct, iso);

        Fraction slowFuel = fuelFrac.Fraction().Limit01();
        WorldHours fastTauH = Energy.StrengthFastTauSec.ToHours();
        WorldHours midTauH = Energy.StrengthMidTauSec.ToHours();
        WorldHours slowTauH = Energy.StrengthSlowTauSec.ToHours();

        Fraction slowDecayPerH = slowFuel / slowTauH.Hours();
        PctPoints priorSlowDecayed = slowDecayPerH <= Fraction.Zero
            ? _strengthPoolPct[(int)StrengthPool.Slow]
            : PctPoints.FromFinite(_strengthPoolPct[(int)StrengthPool.Slow].Points()
                * (-(slowDecayPerH * elapsedWorldHours.Hours())).Exp());

        _strengthPoolPct[(int)StrengthPool.Fast] = IntegratePool(
            _strengthPoolPct[(int)StrengthPool.Fast],
            ratePerHour * fastShare, Fraction.One / fastTauH.Hours(), elapsedWorldHours);
        _strengthPoolPct[(int)StrengthPool.Middle] = IntegratePool(
            _strengthPoolPct[(int)StrengthPool.Middle],
            ratePerHour * midShare, Fraction.One / midTauH.Hours(), elapsedWorldHours);
        _strengthPoolPct[(int)StrengthPool.Slow] = IntegratePool(
            _strengthPoolPct[(int)StrengthPool.Slow],
            ratePerHour * slowShare, slowDecayPerH, elapsedWorldHours);
        LimitStrengthPoolsPreservingPriorSlow(priorSlowDecayed);
    }

    private static (Fraction FastShare, Fraction MidShare, Fraction SlowShare) StrengthPoolShares(
        DemandPct demandPct, Fraction isometricFrac = default)
    {
        Fraction t = ((demandPct.Percent() - Fraction.Of(20.0)) / Fraction.Of(80.0)).Limit01();
        Fraction dynamicSlowShare = Energy.StrengthSlowShareAtLightDemand.Fraction()
            + (Energy.StrengthSlowShareAtMaxDemand.Fraction()
                - Energy.StrengthSlowShareAtLightDemand.Fraction()) * t;
        Fraction slowShare = isometricFrac > Fraction.Zero
            ? dynamicSlowShare * (Fraction.One - isometricFrac) + Fraction.Of(0.15) * isometricFrac
            : dynamicSlowShare;
        Fraction fastShare = (Fraction.One - slowShare) * Fraction.Of(0.55);
        Fraction midShare = (Fraction.One - slowShare) * Fraction.Of(0.45);
        return (fastShare, midShare, slowShare);
    }

    private static PctPoints IntegratePool(PctPoints current, PctPerHour ratePerH,
        Fraction decayPerH, WorldHours hours)
    {
        if (decayPerH <= Fraction.Zero)
            return current + ratePerH * hours;
        Fraction exp = (-(decayPerH * hours.Hours())).Exp();
        return PctPoints.FromFinite(
            current.Points() * exp + (ratePerH.PerHour() / decayPerH) * (Fraction.One - exp));
    }

    private void ClampNegativeStrengthPools()
    {
        foreach (StrengthPool pool in AllPools)
        {
            if (_strengthPoolPct[(int)pool] < PctPoints.Zero)
                _strengthPoolPct[(int)pool] = PctPoints.Zero;
        }
    }

    private Fraction TotalStrengthDeficit()
        => _strengthPoolPct[(int)StrengthPool.Fast].Points()
            + _strengthPoolPct[(int)StrengthPool.Middle].Points()
            + _strengthPoolPct[(int)StrengthPool.Slow].Points();

    /// <summary>When combined fatigue exceeds 100%, trims excess from newly
    /// added Slow dose first (preserving pre-existing decayed Slow), then
    /// Middle, then Fast.</summary>
    private void LimitStrengthPoolsPreservingPriorSlow(PctPoints priorSlow)
    {
        ClampNegativeStrengthPools();
        Fraction excessPct = TotalStrengthDeficit() - Energy.StrengthFreshPct.Percent();
        if (excessPct <= Fraction.Zero) return;

        Fraction slowNow = _strengthPoolPct[(int)StrengthPool.Slow].Points();
        Fraction newSlowDose = (slowNow - priorSlow.Points().Max(Fraction.Zero)).Max(Fraction.Zero);
        Fraction trimSlow = excessPct.Min(newSlowDose);
        if (trimSlow > Fraction.Zero)
        {
            _strengthPoolPct[(int)StrengthPool.Slow] = PctPoints.FromFinite(slowNow - trimSlow);
            excessPct -= trimSlow;
        }

        if (excessPct > Fraction.Zero)
        {
            Fraction midNow = _strengthPoolPct[(int)StrengthPool.Middle].Points();
            Fraction trimMid = excessPct.Min(midNow);
            _strengthPoolPct[(int)StrengthPool.Middle] = PctPoints.FromFinite(midNow - trimMid);
            excessPct -= trimMid;
        }

        if (excessPct > Fraction.Zero)
        {
            Fraction fastNow = _strengthPoolPct[(int)StrengthPool.Fast].Points();
            Fraction trimFast = excessPct.Min(fastNow);
            _strengthPoolPct[(int)StrengthPool.Fast] = PctPoints.FromFinite(fastNow - trimFast);
            excessPct -= trimFast;
        }

        if (excessPct > Fraction.Zero)
        {
            Fraction slowRem = _strengthPoolPct[(int)StrengthPool.Slow].Points();
            Fraction trimRem = excessPct.Min(slowRem);
            _strengthPoolPct[(int)StrengthPool.Slow] = PctPoints.FromFinite(slowRem - trimRem);
        }
    }

    // --- strength loss laws

    /// <summary>Base strength-loss yield (pts/h): linear trickle below the 12%
    /// floor, superlinear power curve above it.</summary>
    internal static PctPerHour StrengthYieldPctPerHour(DemandPct demandPct)
    {
        Fraction demand = demandPct.Percent();
        if (demand <= Fraction.Zero) return PctPerHour.Zero;
        if (demand <= Energy.StrengthFloorPct.Percent())
            return PctPerHour.PerHour(Energy.StrengthLightSlopePctPerHour.PerHour() * demand);
        Fraction ratio = ((demand - Energy.StrengthFloorPct.Percent())
            / (Fraction.Of(100.0) - Energy.StrengthFloorPct.Percent())).Max(Fraction.Zero);
        return PctPerHour.PerHour(Energy.StrengthYieldFloorPctPerHour.PerHour()
            + Energy.StrengthYieldAtMaxPctPerHour.PerHour() * ratio.Pow(Energy.StrengthYieldExponent));
    }

    /// <summary>Accrual premium: 1 + 2.5 * (demand / 100)^2.</summary>
    internal static Fraction StrengthAccrualFactor(DemandPct demandPct)
        => Fraction.One + Energy.StrengthPremiumScale
            * demandPct.Fraction() * demandPct.Fraction();

    /// <summary>Total hourly strength-loss rate for a force demand, including
    /// accrual premium and near-maximal discrete multiplier.</summary>
    internal static PctPerHour StrengthLossPctPerHour(DemandPct demandPct)
    {
        PctPerHour yield = StrengthYieldPctPerHour(demandPct);
        Fraction factor = StrengthAccrualFactor(demandPct);
        Fraction discrete = demandPct >= Energy.StrengthDiscreteDemandPct
            ? Energy.StrengthDiscreteMultiplier : Fraction.One;
        return yield * factor * discrete;
    }

    /// <summary>Updates non-local coupling arming and countdown on the world clock.</summary>
    public void StepCoupling(WorldHours elapsedWorldHours)
    {
        if (IsCouplingDrained)
        {
            SetCoupling(true, Energy.CouplingDecayMin);
        }
        else if (CouplingArmed)
        {
            WorldMinutes remainingMin = CouplingTimerMin
                - WorldMinutes.From(elapsedWorldHours);
            SetCoupling(remainingMin > WorldMinutes.Zero,
                remainingMin > WorldMinutes.Zero ? remainingMin : WorldMinutes.Zero);
        }
    }

    public void SetCoupling(bool armed, WorldMinutes remainingMin)
    {
        CouplingArmed = armed;
        CouplingTimerMin = remainingMin;
    }

    /// <summary>Sets the group to a specific strength by zeroing the Fast and
    /// Slow recovery pools and writing the full deficit into the Middle pool.
    /// Used for state construction and legacy save fallback, not stepping.</summary>
    internal void SetStrengthPct(StrengthPct valuePct)
    {
        _strengthPoolPct[(int)StrengthPool.Fast] = PctPoints.Zero;
        _strengthPoolPct[(int)StrengthPool.Slow] = PctPoints.Zero;
        Fraction deficit = (Energy.StrengthFreshPct.Percent() - valuePct.Percent()).Max(Fraction.Zero);
        _strengthPoolPct[(int)StrengthPool.Middle] = PctPoints.Points(deficit);
    }

    internal void CopyFrom(MuscleGroup other)
    {
        ReservePct = other.ReservePct;
        RefillFastPct = other.RefillFastPct;
        RefillSlowPct = other.RefillSlowPct;
        for (int pool = 0; pool < 3; pool++)
            _strengthPoolPct[pool] = other._strengthPoolPct[pool];
        CouplingArmed = other.CouplingArmed;
        CouplingTimerMin = other.CouplingTimerMin;
        AboveLimitDrainWatts = other.AboveLimitDrainWatts;
    }

    /// <summary>Structured felt read for this group off its own state plus
    /// body-level downhill damage, muscle glycogen, and walked hours since sleep.</summary>
    public FeltAnswer DescribeFelt(
        MuscleDamagePct muscleDamagePct,
        GlycogenPct storePct,
        WorldHours walkedSinceSleepHours)
        => BodyFeltTables.DescribeFelt(
            AboveLimitDrainWatts, StrengthPct, muscleDamagePct, storePct, walkedSinceSleepHours);
}
