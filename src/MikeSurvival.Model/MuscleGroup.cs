namespace MikeSurvival.Model;

/// <summary>Which group a group object is: the identity the demand tables,
/// the tank sizes and the persistence keys are written against.</summary>
public enum GroupKind
{
    Legs = 0,
    Arms = 1,
    Back = 2,
}

/// <summary>Strength's recovery pools. The fast pool clears in minutes, the mid
/// in the better part of an hour, the slow over days.</summary>
public enum StrengthPool
{
    Fast = 0,
    Middle = 1,
    Slow = 2,
}

/// <summary>One band of the breath component's table: the word an
/// above-limit drain rate at or above <see cref="MinDrainWatts"/> and below
/// the next band up's floor renders as. The input is the group's effort
/// above its own sustainable limit, in watts, positive part — zero at rest
/// and in sleep. The bands, a phrasing calibration [D]: silent at or under
/// 20 W, then words from 20, 80, 180 and 320 W. A null word is the
/// band the hiker does not remark on.</summary>
public sealed record BreathBand(PowerW MinDrainWatts, string? Word);

/// <summary>One band of the muscle component's table: the word the strength
/// renders as for a value at or above <see cref="MinPct"/> and below the
/// next band up's floor.</summary>
public sealed record MuscleBand(StrengthPct MinPct, string Word);

/// <summary>One band of the sore component's table: the word the damage
/// renders as for a value at or above <see cref="MinPct"/> and below the
/// next band up's floor. A null word is the band the hiker does not remark
/// on — damage under 3% is not felt as soreness.</summary>
public sealed record SoreBand(EimdPct MinPct, string? Word);

/// <summary>One component of a group's felt read: the word the component's
/// table gave the state, and the band it read — 0 the top band, each band
/// below worse. A null word is the component's unremarked band.</summary>
public sealed record FeltComponent(string? Word, int Band);

/// <summary>One reserve-band floor of the legs' fuel-store felt: the store
/// fraction the band starts at and its word, null for the unremarked top
/// band.</summary>
public sealed record ReserveBand(Fraction MinStoreFrac, string? Word);

/// <summary>One day-band floor of the legs' walked-hours felt: the walked
/// hours the band starts at and its word, null for the unremarked bottom
/// band.</summary>
public sealed record DayBand(Fraction MinHoursFrac, string? Word);

/// <summary>One group's felt read, structured: the breath, muscle and sore
/// components read off the group's own state through the component tables.
/// Data, not prose; <see cref="FeltProse"/> renders it as the hiker's
/// words.</summary>
public sealed record FeltAnswer(FeltComponent Breath, FeltComponent Muscle,
    FeltComponent Sore);

/// <summary>One muscle group of the body. Each group owns its reserve tank,
/// its refill pools, its strength pools, its exhaustion and pace-cap flags
/// and its coupling countdown, and the intra-group transitions over that
/// state: the exhaustion gate, the tank drain and refill, the strength dose
/// and its pool clearing, the coupling arming and decay, and the felt read.
/// What crosses between groups — the watt split, the demand routing, the
/// coupling penalty, the refill caps — is the body's. Internal to the model
/// assembly; the shell asks the body, never a group.</summary>
internal sealed class MuscleGroup
{
    internal static readonly StrengthPool[] AllPools =
    {
        StrengthPool.Fast,
        StrengthPool.Middle,
        StrengthPool.Slow,
    };

    private readonly PctPoints[] _StrengthPoolPct = new PctPoints[3];

    internal MuscleGroup(GroupKind Group)
    {
        Kind = Group;
        // A fresh body is fully fueled, and a fully-fueled body's tanks are
        // full — the same calibration logic the refill cap mapping runs on. [D]
        ReservePct = ReserveTankPct.Pct(100.0);
    }

    public GroupKind Kind { get; }

    // --- the state, read typed

    public ReserveTankPct ReservePct { get; internal set; }
    public ReserveTankPct RefillFastPct { get; internal set; }
    public ReserveTankPct RefillSlowPct { get; internal set; }

    /// <summary>Exhaustion, computed straight off the tank: engaged while
    /// the reserve sits at the exhaustion floor, gone the moment it climbs
    /// above it. No latch, no persistence — the tank is the state.</summary>
    public bool Exhausted => ReservePct <= Energy.ExhaustionEntryPct;

    public bool CouplingArmed { get; internal set; }
    public WorldMinutes CouplingTimerMin { get; internal set; }

    /// <summary>The deficit in one pool, in points.</summary>
    public PctPoints StrengthPoolPct(StrengthPool Pool)
        => _StrengthPoolPct[(int)Pool];

    /// <summary>Writes one pool's deficit, in points. A construct-time
    /// write; integration runs through the transitions.</summary>
    internal void WriteStrengthPoolPct(StrengthPool Pool, PctPoints ValuePct)
        => _StrengthPoolPct[(int)Pool] = ValuePct;

    /// <summary>What the group can do right now: fresh max less the sum of
    /// its three pools.</summary>
    public StrengthPct StrengthPct
        => StrengthPct.FromArithmetic(Energy.StrengthFreshPct.Percent()
            - _StrengthPoolPct[(int)StrengthPool.Fast].Points()
            - _StrengthPoolPct[(int)StrengthPool.Middle].Points()
            - _StrengthPoolPct[(int)StrengthPool.Slow].Points());

    public bool IsCouplingDrained =>
        ReservePct <= Energy.CouplingTriggerTankPct
        || StrengthPct <= Energy.CouplingTriggerStrengthPct;

    /// <summary>The above-limit drain the group's last tick left: its share
    /// of the effort above its own sustainable limit, in watts, positive
    /// part. The body's tick zeroes it and the tank's drain writes it, so
    /// it reads zero at rest and in sleep. A now-state of the last tick:
    /// not persisted, and a restored body reads silent until its next
    /// tick.</summary>
    public PowerW AboveLimitDrainWatts { get; internal set; }

    /// <summary>Writes the above-limit drain record. The body's tick zeroes
    /// it before the drain runs; the tank's own drain writes its surplus.</summary>
    internal void WriteAboveLimitDrainWatts(PowerW DrainWatts)
        => AboveLimitDrainWatts = DrainWatts;

    // --- the intra-group transitions

    /// <summary>The rate this group's surplus drains its tank at: the
    /// percent of the tank the surplus over its line spends in one world
    /// hour. <see cref="ApplyReserveDrain"/> is the same law applied over a
    /// tick.</summary>
    internal PctPerHour ReserveDrainPerHour(PowerW SurplusWatts)
    {
        EnergyJ HourlyDrainJ = SurplusWatts * WorldHours.Hours(1.0).ToWorldSeconds();
        return PctPerHour.PerHour(Fraction.Of(100.0)
            * (HourlyDrainJ / Energy.TankJ[Kind]));
    }

    /// <summary>The group's own share of the effort drains its own tank: the
    /// surplus over its line drains the reserve. The tank cannot be drawn
    /// below its exhaustion floor by movement. A paying tank starts its
    /// refill pools over.</summary>
    public void ApplyReserveDrain(PowerW SurplusWatts,
        WorldHours ElapsedWorldHours)
    {
        AboveLimitDrainWatts = SurplusWatts;
        EnergyJ DrainJ = SurplusWatts * ElapsedWorldHours.ToWorldSeconds();
        ReservePct = ReservePct - PctPoints.Points(Fraction.Of(100.0)
            * (DrainJ / Energy.TankJ[Kind]));
        if (ReservePct < Energy.ExhaustionEntryPct)
            ReservePct = Energy.ExhaustionEntryPct;
        RefillFastPct = ReserveTankPct.Zero;
        RefillSlowPct = ReserveTankPct.Zero;
    }

    /// <summary>Each tank refills toward its own ceiling. Refill rate scales
    /// with sub-CP recovery margin (Skiba et al. 2012 direction: full resting
    /// speed when idle/asleep, slowing toward zero as effort approaches CP).</summary>
    public void StepReserve(ReserveTankPct CeilingNowPct, bool Sleeping,
        bool Paying, WorldHours ElapsedWorldHours)
        => StepReserve(CeilingNowPct, Sleeping, Paying, Fraction.One, ElapsedWorldHours);

    public void StepReserve(ReserveTankPct CeilingNowPct, bool Sleeping,
        bool Paying, Fraction RecoveryMarginFrac, WorldHours ElapsedWorldHours)
    {
        bool RestingOrSleeping = Sleeping || !Paying;
        Fraction DeficitPct = CeilingNowPct.Percent() - ReservePct.Percent();
        if (DeficitPct > Fraction.Zero && RestingOrSleeping)
        {
            Fraction MarginScale = Sleeping
                ? Fraction.One
                : RecoveryMarginFrac.LimitTo(Fraction.Zero, Fraction.One);
            if (MarginScale <= Fraction.Zero)
                return;

            Fraction PoolSumPct = RefillFastPct.Percent() + RefillSlowPct.Percent();
            if (RefillFastPct == ReserveTankPct.Zero && RefillSlowPct == ReserveTankPct.Zero)
            {
                RefillFastPct = ReserveTankPct.FromArithmetic(
                    Fraction.Of(Energy.ReserveRefillFastShareFrac) * DeficitPct);
                RefillSlowPct = ReserveTankPct.FromArithmetic(
                    Fraction.Of(Energy.ReserveRefillSlowShareFrac) * DeficitPct);
            }
            else if (PoolSumPct > DeficitPct)
            {
                // Ceiling fell while refilling (e.g. glycogen burn during sub-CP walking):
                // scale existing pools proportionally to preserve the fast/slow biphasic ratio.
                Fraction Scale = DeficitPct / PoolSumPct;
                RefillFastPct = ReserveTankPct.FromArithmetic(RefillFastPct.Percent() * Scale);
                RefillSlowPct = ReserveTankPct.FromArithmetic(RefillSlowPct.Percent() * Scale);
            }
            WorldSeconds ElapsedSec = ElapsedWorldHours.ToWorldSeconds();
            RefillFastPct = ReserveTankPct.FromArithmetic(RefillFastPct.Percent()
                * (-(ElapsedSec * MarginScale
                    / Energy.ReserveRefillFastTauSec)).Exp());
            RefillSlowPct = ReserveTankPct.FromArithmetic(RefillSlowPct.Percent()
                * (-(ElapsedSec * MarginScale
                    / Energy.ReserveRefillSlowTauSec)).Exp());
            ReservePct = ReserveTankPct.FromArithmetic(CeilingNowPct.Percent()
                - RefillFastPct.Percent()
                - RefillSlowPct.Percent());
        }
        else
        {
            RefillFastPct = ReserveTankPct.Zero;
            RefillSlowPct = ReserveTankPct.Zero;
        }

        if (ReservePct > CeilingNowPct)
        {
            // Easing down: the tank follows a falling ceiling (<= 0.1 %/s).
            ReservePct = ReserveTankPct.FromArithmetic(ReservePct.Percent()
                - Fraction.Of(0.1) * ElapsedWorldHours.Hours() * Fraction.Of(3600.0));
            if (ReservePct < CeilingNowPct)
                ReservePct = CeilingNowPct;
        }
        if (ReservePct < ReserveTankPct.Zero)
            ReservePct = ReserveTankPct.Zero;
    }

    /// <summary>Buys a deficit outright. The pools take it in the split the
    /// published recovery courses earn: a structural share interpolated
    /// between the Blacker and Khassetarash anchors
    /// (StrengthSlowShareAtLightDemand / StrengthSlowShareAtMaxDemand),
    /// fast and mid splitting the remainder 55/45.</summary>
    public void ApplyStrengthLoss(PctPoints DeficitPct, DemandPct DemandPct)
    {
        Fraction T = ((DemandPct.Percent() - Fraction.Of(20.0))
            / Fraction.Of(80.0)).Limit01();
        Fraction SlowShare = Energy.StrengthSlowShareAtLightDemand.Fraction()
            + (Energy.StrengthSlowShareAtMaxDemand.Fraction()
                - Energy.StrengthSlowShareAtLightDemand.Fraction()) * T;
        Fraction FastShare = (Fraction.One - SlowShare) * Fraction.Of(0.55);
        Fraction MidShare = (Fraction.One - SlowShare) * Fraction.Of(0.45);

        _StrengthPoolPct[(int)StrengthPool.Slow] = PctPoints.FromArithmetic(
            _StrengthPoolPct[(int)StrengthPool.Slow].Points()
            + DeficitPct.Points() * SlowShare);
        _StrengthPoolPct[(int)StrengthPool.Fast] = PctPoints.FromArithmetic(
            _StrengthPoolPct[(int)StrengthPool.Fast].Points()
            + DeficitPct.Points() * FastShare);
        _StrengthPoolPct[(int)StrengthPool.Middle] = PctPoints.FromArithmetic(
            _StrengthPoolPct[(int)StrengthPool.Middle].Points()
            + DeficitPct.Points() * MidShare);
        LimitStrengthPools();
    }

    /// <summary>The law's own route: an hour of this demand, applied over
    /// the time it was actually held.</summary>
    public void ApplyStrengthLoss(PctPoints DeficitPct)
        => ApplyStrengthLoss(DeficitPct,
            DemandPct: Energy.StrengthDiscreteDemandPct);

    /// <summary>One pass of strength over a tick using exact constant-rate
    /// exponential integration (step-size invariant across 0.25 s to 1 h).
    /// Acute neuromuscular recovery (fast 9 min and mid 45 min pools) runs
    /// continuously regardless of stomach contents; structural slow-pool
    /// (42 h) repair scales with <paramref name="FuelFrac"/>. Sustained static
    /// isometric holds (<paramref name="IsometricFrac"/> in [0, 1]) experience
    /// vascular-occlusion fatigue matching Rohmert endurance (~4.8 min at 45% MVC)
    /// and route predominantly to the fast/mid metabolic pools (SlowShare -> 0.15).</summary>
    public void StepStrength(DemandPct DemandPct, WorldHours ElapsedWorldHours,
        RateScaleFraction FuelFrac, PctPerHour MinRatePerHour = default,
        Fraction IsometricFrac = default)
    {
        double Hours = ElapsedWorldHours.Hours().ToDisplayDouble();
        if (Hours <= 0.0) return;

        double Iso = System.Math.Clamp(IsometricFrac.ToDisplayDouble(), 0.0, 1.0);
        double LawRate = StrengthLossPctPerHour(DemandPct).PerHour().ToDisplayDouble()
            * (1.0 + 1.7 * Iso);
        double FloorRate = MinRatePerHour.PerHour().ToDisplayDouble();
        double RatePerHour = System.Math.Max(LawRate, FloorRate);
        double T = System.Math.Clamp((DemandPct.Percent().ToDisplayDouble() - 20.0) / 80.0, 0.0, 1.0);
        double DynamicSlowShare = Energy.StrengthSlowShareAtLightDemand.Fraction().ToDisplayDouble()
            + (Energy.StrengthSlowShareAtMaxDemand.Fraction().ToDisplayDouble()
                - Energy.StrengthSlowShareAtLightDemand.Fraction().ToDisplayDouble()) * T;
        double SlowShare = DynamicSlowShare * (1.0 - Iso) + 0.15 * Iso;
        double FastShare = (1.0 - SlowShare) * 0.55;
        double MidShare = (1.0 - SlowShare) * 0.45;

        double SlowFuel = System.Math.Clamp(FuelFrac.Fraction().ToDisplayDouble(), 0.0, 1.0);
        double FastTauH = Energy.StrengthFastTauSec.Seconds().ToDisplayDouble() / 3600.0;
        double MidTauH = Energy.StrengthMidTauSec.Seconds().ToDisplayDouble() / 3600.0;
        double SlowTauH = Energy.StrengthSlowTauSec.Seconds().ToDisplayDouble() / 3600.0;

        _StrengthPoolPct[(int)StrengthPool.Fast] = PctPoints.FromArithmetic(Fraction.Of(
            IntegratePool(_StrengthPoolPct[(int)StrengthPool.Fast].Points().ToDisplayDouble(),
                RatePerHour * FastShare, 1.0 / FastTauH, Hours)));
        _StrengthPoolPct[(int)StrengthPool.Middle] = PctPoints.FromArithmetic(Fraction.Of(
            IntegratePool(_StrengthPoolPct[(int)StrengthPool.Middle].Points().ToDisplayDouble(),
                RatePerHour * MidShare, 1.0 / MidTauH, Hours)));
        _StrengthPoolPct[(int)StrengthPool.Slow] = PctPoints.FromArithmetic(Fraction.Of(
            IntegratePool(_StrengthPoolPct[(int)StrengthPool.Slow].Points().ToDisplayDouble(),
                RatePerHour * SlowShare, SlowFuel / SlowTauH, Hours)));
        LimitStrengthPools();
    }

    private static double IntegratePool(double current, double ratePerH, double decayPerH, double hours)
    {
        if (decayPerH <= 1e-12)
            return current + ratePerH * hours;
        double exp = System.Math.Exp(-decayPerH * hours);
        return current * exp + (ratePerH / decayPerH) * (1.0 - exp);
    }

    /// <summary>The pools never go negative, and the total deficit never
    /// exceeds fresh max: strength never falls below zero.</summary>
    private void LimitStrengthPools()
    {
        foreach (StrengthPool Pool in AllPools)
        {
            if (_StrengthPoolPct[(int)Pool] < PctPoints.Zero)
                _StrengthPoolPct[(int)Pool] = PctPoints.Zero;
        }
        // Read the total straight from the pools rather than through the
        // strength accessor, so the limit cannot be defeated by anything the
        // accessor does.
        Fraction TotalDeficit = _StrengthPoolPct[(int)StrengthPool.Fast].Points()
            + _StrengthPoolPct[(int)StrengthPool.Middle].Points()
            + _StrengthPoolPct[(int)StrengthPool.Slow].Points();
        Fraction ExcessPct = TotalDeficit - Energy.StrengthFreshPct.Percent();
        if (ExcessPct <= Fraction.Zero) return;
        foreach (StrengthPool Pool in AllPools)
        {
            Fraction Removed = ExcessPct.Min(
                _StrengthPoolPct[(int)Pool].Points());
            _StrengthPoolPct[(int)Pool] = PctPoints.FromArithmetic(
                _StrengthPoolPct[(int)Pool].Points() - Removed);
            ExcessPct = ExcessPct - Removed;
        }
    }

    // --- the group's own laws: the loss the demand earns and the endurance rule

    /// <summary>The slow yield of the loss law, in points an hour: at and
    /// above the floor, the superlinear curve 1200 x ((demand - 12)/88)^2.12;
    /// below it, a straight-line rate from the floor down. Light work is
    /// cheap, never free.</summary>
    internal static PctPerHour StrengthYieldPctPerHour(DemandPct DemandPct)
    {
        Fraction Demand = DemandPct.Percent();
        if (Demand <= Fraction.Zero) return PctPerHour.Zero;
        if (Demand <= Energy.StrengthFloorPct.Percent())
            return PctPerHour.PerHour(Fraction.Of(Energy.StrengthLightSlopePctPerHour) * Demand);
        Fraction Ratio = ((Demand - Energy.StrengthFloorPct.Percent())
            / (Fraction.Of(100.0) - Energy.StrengthFloorPct.Percent())).Max(Fraction.Zero);
        // The small rate at the floor keeps the join with the straight line below
        // it from stepping backwards, and is far too small to matter above it.
        return PctPerHour.PerHour(Fraction.Of(Energy.StrengthYieldFloorPctPerHour)
            + Fraction.Of(Energy.StrengthYieldAtMaxPctPerHour) * Ratio.Pow(Fraction.Of(Energy.StrengthYieldExponent)));
    }

    /// <summary>The accrual premium: 1 + 2.5 x (demand/100)^2.</summary>
    internal static Fraction StrengthAccrualFactor(DemandPct DemandPct)
        => Fraction.One + Fraction.Of(Energy.StrengthPremiumScale)
            * DemandPct.Fraction() * DemandPct.Fraction();

    /// <summary>The loss an hour of this demand costs, premium included.
    /// A function of the demand alone: the group that earns it applies
    /// it.</summary>
    internal static PctPerHour StrengthLossPctPerHour(DemandPct DemandPct)
    {
        PctPerHour Yield = StrengthYieldPctPerHour(DemandPct);
        Fraction Factor = StrengthAccrualFactor(DemandPct);
        Fraction Discrete = DemandPct >= Energy.StrengthDiscreteDemandPct
            ? Fraction.Of(Energy.StrengthDiscreteMultiplier) : Fraction.One;
        return Yield * Factor * Discrete;
    }

    /// <summary>Seconds a held target lasts, from the endurance rule. The
    /// demand is a percent of current capacity. Below the floor the rule does
    /// not run and the hold has no limit.</summary>
    internal static WorldSeconds EnduranceSec(RelativeDemandPct DemandPctOfCapacity)
    {
        Fraction X = DemandPctOfCapacity.Fraction();
        if (X <= Energy.EnduranceFloorFraction.Fraction()) return WorldSeconds.Seconds(double.PositiveInfinity);
        return WorldSeconds.Seconds(Energy.EnduranceScaleSec.Seconds() * (
            Fraction.Of(Energy.EnduranceSpan) / (X - Energy.EnduranceFloorFraction.Fraction()))
            .Pow(Fraction.Of(Energy.EnduranceExponent)));
    }

    /// <summary>The same rule read against what the group can do now: a demand
    /// of 50 on a group at half strength is a maximal hold.</summary>
    internal static WorldSeconds EnduranceSecFor(BodyState State, GroupKind Group,
        DemandPct DemandPct)
    {
        StrengthPct CurrentPct = State.StrengthPctOf(Group);
        if (CurrentPct <= StrengthPct.Pct(0.0)) return WorldSeconds.Seconds(0.0);
        return EnduranceSec(DemandPct.RelativeTo(CurrentPct));
    }

    /// <summary>The group's own coupling bookkeeping: a group at its trigger
    /// level arms its penalty with a fresh fifteen-minute countdown, and an
    /// armed group's countdown runs down on the world clock.</summary>
    public void StepCoupling(WorldHours ElapsedWorldHours)
    {
        if (IsCouplingDrained)
        {
            SetCoupling(true, Energy.CouplingDecayMin);
        }
        else if (CouplingArmed)
        {
            WorldMinutes RemainingMin = CouplingTimerMin
                - WorldMinutes.From(ElapsedWorldHours);
            SetCoupling(RemainingMin > WorldMinutes.Zero,
                RemainingMin > WorldMinutes.Zero
                    ? RemainingMin : WorldMinutes.Zero);
        }
    }

    /// <summary>Sets the group's coupling: whether its penalty is armed, and
    /// how much of the 15-minute countdown is left.</summary>
    public void SetCoupling(bool Armed, WorldMinutes RemainingMin)
    {
        CouplingArmed = Armed;
        CouplingTimerMin = RemainingMin;
    }

    /// <summary>Puts the group at a given strength by writing the whole deficit
    /// into the mid pool, leaving the other two alone. Used to construct a
    /// state, not to integrate one.</summary>
    internal void SetStrengthPct(StrengthPct ValuePct)
    {
        _StrengthPoolPct[(int)StrengthPool.Fast] = PctPoints.Zero;
        _StrengthPoolPct[(int)StrengthPool.Slow] = PctPoints.Zero;
        _StrengthPoolPct[(int)StrengthPool.Middle] =
            PctPoints.FromArithmetic(Energy.StrengthFreshPct.Percent() - ValuePct.Percent());
        if (_StrengthPoolPct[(int)StrengthPool.Middle] < PctPoints.Zero)
            _StrengthPoolPct[(int)StrengthPool.Middle] = PctPoints.Zero;
    }

    /// <summary>Copies another group's state over this one, value for
    /// value. The above-limit drain record rides along; it is not
    /// persisted.</summary>
    internal void CopyFrom(MuscleGroup Other)
    {
        ReservePct = Other.ReservePct;
        RefillFastPct = Other.RefillFastPct;
        RefillSlowPct = Other.RefillSlowPct;
        for (int Pool = 0; Pool < 3; Pool++)
            _StrengthPoolPct[Pool] = Other._StrengthPoolPct[Pool];
        CouplingArmed = Other.CouplingArmed;
        CouplingTimerMin = Other.CouplingTimerMin;
        AboveLimitDrainWatts = Other.AboveLimitDrainWatts;
    }

    // --- the felt derivation, three components off the group's own state

    /// <summary>The legs' felt read, structured: its components — breath
    /// off the group's tank, muscle off its strength, sore off the damage
    /// handed in — each through its own table, plus the legs' reserve band
    /// off the fuel store's fraction and the day band off the walked hours
    /// since sleep. The felt word the answer's muscle component carries is
    /// the worst of the three legs' word sources: the strength table, the
    /// reserve table, the day table. The damage is the body's, so the
    /// state hands the term in; the arms and back, which have no damage
    /// condition and no reserve or day voice, read zero, a full store,
    /// and no walked hours.</summary>
    public FeltAnswer DescribeFelt(EimdPct EimdDamagePct, Fraction BodyStoreFrac,
        Fraction DayMilesHours)
    {
        BreathBand Breath = BreathBandOf(AboveLimitDrainWatts);
        MuscleBand Muscle = MuscleBandOf(StrengthPct);
        SoreBand Sore = SoreBandOf(EimdDamagePct);
        ReserveBand Reserve = ReserveBandOf(BodyStoreFrac);
        DayBand Day = DayBandOf(DayMilesHours);
        string? Word = Muscle.Word;
        int Band = System.Array.IndexOf(MuscleBands, Muscle);
        if (Reserve.Word != null && System.Array.IndexOf(ReserveBands, Reserve) > Band)
        {
            Word = Reserve.Word;
            Band = System.Array.IndexOf(ReserveBands, Reserve);
        }
        int DaySeverity = DayBands.Length - 1
            - System.Array.IndexOf(DayBands, Day);
        if (Day.Word != null && DaySeverity > Band)
        {
            Word = Day.Word;
            Band = DaySeverity;
        }
        return new FeltAnswer(
            Breath: new FeltComponent(Breath.Word,
                System.Array.IndexOf(BreathBands, Breath)),
            Muscle: new FeltComponent(Word, Band),
            // The sore table reads worst-band-first, so its lookup index
            // runs the other way from the wind's and muscle's; the band
            // the answer carries is the severity — 0 the mildest band.
            Sore: new FeltComponent(Sore.Word,
                SoreBands.Length - 1
                    - System.Array.IndexOf(SoreBands, Sore)));
    }

    /// <summary>The breath component's table — the above-limit drain rate
    /// to the breath's words, in watts, positive part. A value reads its
    /// band as [floor, next floor). The bands are a phrasing calibration
    /// [D]; UI copy, not model constants — no literature is involved. See
    /// <see cref="BreathBand"/>.</summary>
    public static readonly BreathBand[] BreathBands =
    {
        new(PowerW.W(Fraction.Zero), null),
        new(PowerW.W(Fraction.Of(20.0)), "breathing hard"),
        new(PowerW.W(Fraction.Of(80.0)), "gasping — can't get enough air"),
        new(PowerW.W(Fraction.Of(180.0)), "breathless — can't fill the lungs"),
        new(PowerW.W(Fraction.Of(320.0)), "starved of air — every breath burns"),
    };

    /// <summary>The muscle component's table — the strength's percent to
    /// the legs' words. A value reads its band as [floor, next floor). The
    /// thresholds are rendering choices [D]; where a band's word names the
    /// legs, the part records speak their own part's word at the same
    /// threshold (<see cref="FeltPart"/>) — the thresholds are shared.</summary>
    public static readonly MuscleBand[] MuscleBands =
    {
        new(StrengthPct.Pct(93.0), "strong"),
        new(StrengthPct.Pct(75.0), "heavy"),
        new(StrengthPct.Pct(60.0), "legs like lead"),
        new(StrengthPct.Pct(0.0), "spent — nothing left in them"),
    };

    /// <summary>The sore component's table — the damage's percent to the
    /// ache's words. A value reads its band as [floor, next floor). The
    /// thresholds are rendering choices [D]. The legs read the body's EIMD;
    /// the arms and back have no damage condition and read zero.</summary>
    public static readonly SoreBand[] SoreBands =
    {
        new(EimdPct.Pct(15.0), "wrecked — everything aches"),
        new(EimdPct.Pct(8.0), "sore — aching with every step"),
        new(EimdPct.Pct(3.0), "a dull ache"),
        new(EimdPct.Pct(0.0), null),
    };

    /// <summary>The legs' reserve component's table — the fuel store's
    /// fraction of full to the tank's own words, spoken when the store's
    /// emptiness outweighs the strength's. A value reads its band as
    /// [floor, next floor). The thresholds are rendering choices [D].</summary>
    public static readonly ReserveBand[] ReserveBands =
    {
        new(Fraction.Of(0.7), null),
        new(Fraction.Of(0.4), "the legs are tired — running low"),
        new(Fraction.Of(0.2), "the legs are heavy and worn"),
        new(Fraction.Of(0.0), "the legs are running on nothing"),
    };

    /// <summary>The legs' day component's table — the walked hours since
    /// sleep to the miles' own words, spoken when the day's length
    /// outweighs what the strength and reserve tables say. A value reads
    /// its band as [floor, next floor). The thresholds are rendering
    /// choices [D].</summary>
    public static readonly DayBand[] DayBands =
    {
        new(Fraction.Of(10.0), "the legs are worn through — too many miles"),
        new(Fraction.Of(8.0), "the legs are heavy from the day's miles"),
        new(Fraction.Of(6.0), "the legs are feeling the miles"),
        new(Fraction.Of(0.0), null),
    };

    /// <summary>The band an above-limit drain rate renders as: the highest
    /// band floor the rate meets. A rate at or under the limit reads the
    /// unremarked floor-0 band.</summary>
    public static BreathBand BreathBandOf(PowerW DrainWatts)
    {
        BreathBand Match = BreathBands[0];
        foreach (BreathBand Band in BreathBands)
            if (DrainWatts >= Band.MinDrainWatts) Match = Band;
        return Match;
    }

    /// <summary>The band a strength value renders as: the first band whose
    /// floor the value meets.</summary>
    public static MuscleBand MuscleBandOf(StrengthPct StrengthPct)
    {
        foreach (MuscleBand Band in MuscleBands)
            if (StrengthPct >= Band.MinPct) return Band;
        return MuscleBands[^1];
    }

    /// <summary>The band a damage value renders as: the first band whose
    /// floor the value meets.</summary>
    public static SoreBand SoreBandOf(EimdPct EimdDamagePct)
    {
        foreach (SoreBand Band in SoreBands)
            if (EimdDamagePct >= Band.MinPct) return Band;
        return SoreBands[^1];
    }

    /// <summary>The reserve band a store fraction renders as: the highest
    /// band floor the fraction meets. A store at or above the top floor
    /// reads the unremarked band.</summary>
    public static ReserveBand ReserveBandOf(Fraction BodyStoreFrac)
    {
        foreach (ReserveBand Band in ReserveBands)
            if (BodyStoreFrac >= Band.MinStoreFrac) return Band;
        return ReserveBands[^1];
    }

    /// <summary>The day band a walked-hours value renders as: the highest
    /// band floor the hours meet. Hours under the first floor read the
    /// unremarked band.</summary>
    public static DayBand DayBandOf(Fraction DayMilesHours)
    {
        foreach (DayBand Band in DayBands)
            if (DayMilesHours >= Band.MinHoursFrac) return Band;
        return DayBands[^1];
    }
}
