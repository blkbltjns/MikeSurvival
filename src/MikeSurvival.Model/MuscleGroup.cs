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
/// the limit, then words from 0.25, 1.5, 3 and 5 W. A null word is the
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
    public bool Exhausted { get; internal set; }
    public bool PaceCapHeld { get; internal set; }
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

    /// <summary>One pass of the exhaustion gate over the group: engaged at
    /// the entry threshold, released at the release threshold. Latching
    /// during effort also arms the group's held pace cap — sticky pacing,
    /// cleared the next tick the body is not moving.</summary>
    public void StepExhaustion(bool MovingInput)
    {
        ReserveTankPct TankPct = ReservePct;
        if (TankPct <= Energy.ExhaustionEntryPct)
        {
            if (MovingInput) PaceCapHeld = true;
            Exhausted = true;
        }
        else if (Exhausted
            && TankPct >= Energy.ExhaustionReleasePct)
            Exhausted = false;
    }

    /// <summary>The rate this group's surplus drains its tank at: the
    /// percent of the tank the surplus over its line spends in one world
    /// hour. <see cref="ApplyReserveDrain"/> is the same law applied over a
    /// tick.</summary>
    internal PctPerHour ReserveDrainPerHour(PowerW SurplusWatts)
        => PctPerHour.PerHour(Fraction.Of(100.0) * SurplusWatts.W()
            * Fraction.Of(3600.0) / Energy.TankJ[Kind].J());

    /// <summary>The group's own share of the effort drains its own tank: the
    /// surplus over its line drains the reserve. The tank cannot be drawn
    /// below its exhaustion floor by movement. A paying tank starts its
    /// refill pools over.</summary>
    public void ApplyReserveDrain(PowerW SurplusWatts,
        WorldHours ElapsedWorldHours)
    {
        AboveLimitDrainWatts = SurplusWatts;
        ReservePct = ReservePct - PctPoints.Points(Fraction.Of(100.0)
            * SurplusWatts.W() * ElapsedWorldHours.Hours()
            * Fraction.Of(3600.0) / Energy.TankJ[Kind].J());
        if (ReservePct < Energy.ExhaustionEntryPct)
            ReservePct = Energy.ExhaustionEntryPct;
        RefillFastPct = ReserveTankPct.Zero;
        RefillSlowPct = ReserveTankPct.Zero;
    }

    /// <summary>Each tank refills toward its own ceiling, or snaps to it in
    /// sleep. The deficit seeds the paired pools 30/70, the pools close on
    /// their taus, and the tank sits at the refill cap less what the pools
    /// still hold. While the group is paying for effort the pools start
    /// over. Refill is oxidative and independent of food at the model
    /// level: a starved character refills from empty at the fed rate.
    /// A falling ceiling eases the tank down, hard-floored at the refill
    /// cap, and the tank never goes negative.</summary>
    public void StepReserve(ReserveTankPct CeilingNowPct, bool Sleeping,
        bool Paying, WorldHours ElapsedWorldHours)
    {
        if (Sleeping)
        {
            // 20x sleep dilation makes phosphocreatine kinetics in real
            // seconds meaningless, so the tanks snap to their refill caps
            // on waking. [D]
            RefillFastPct = ReserveTankPct.Zero;
            RefillSlowPct = ReserveTankPct.Zero;
            ReservePct = CeilingNowPct;
        }
        else
        {
            Fraction DeficitPct = CeilingNowPct.Percent() - ReservePct.Percent();
            if (DeficitPct > Fraction.Zero && !Paying)
            {
                if (RefillFastPct == ReserveTankPct.Zero
                    && RefillSlowPct == ReserveTankPct.Zero)
                {
                    RefillFastPct = ReserveTankPct.FromArithmetic(
                        Fraction.Of(Energy.ReserveRefillFastShareFrac) * DeficitPct);
                    RefillSlowPct = ReserveTankPct.FromArithmetic(
                        Fraction.Of(Energy.ReserveRefillSlowShareFrac) * DeficitPct);
                }
                WorldSeconds ElapsedSec = ElapsedWorldHours.ToWorldSeconds();
                RefillFastPct = ReserveTankPct.FromArithmetic(RefillFastPct.Percent()
                    * (-(ElapsedSec
                        / Energy.ReserveRefillFastTauSec)).Exp());
                RefillSlowPct = ReserveTankPct.FromArithmetic(RefillSlowPct.Percent()
                    * (-(ElapsedSec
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
            / Fraction.Of(80.0)).Clamp01();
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
        ClampStrengthPools();
    }

    /// <summary>The law's own route: an hour of this demand, applied over
    /// the time it was actually held.</summary>
    public void ApplyStrengthLoss(PctPoints DeficitPct)
        => ApplyStrengthLoss(DeficitPct,
            DemandPct: Energy.StrengthDiscreteDemandPct);

    /// <summary>One pass of strength over a tick: the loss the current
    /// demand earns, then the pools clearing. Every demand is charged,
    /// however light; nothing is discarded. Both run on the world clock, so
    /// a dilated night of sleep clears the fast and mid pools the way the
    /// same stretch of world time awake would. Pool recovery scales with
    /// fuel availability. [D]</summary>
    public void StepStrength(DemandPct DemandPct, WorldHours ElapsedWorldHours,
        RateScaleFraction FuelFrac)
    {
        PctPoints LossPct = PctPoints.Points((StrengthLossPctPerHour(DemandPct)
            * ElapsedWorldHours).Points());
        ApplyStrengthLoss(LossPct, DemandPct);

        WorldSeconds ElapsedSec = ElapsedWorldHours.ToWorldSeconds();
        _StrengthPoolPct[(int)StrengthPool.Fast] = PctPoints.FromArithmetic(
            _StrengthPoolPct[(int)StrengthPool.Fast].Points()
            * (-(ElapsedSec * FuelFrac.Fraction()
                / Energy.StrengthFastTauSec)).Exp());
        _StrengthPoolPct[(int)StrengthPool.Middle] = PctPoints.FromArithmetic(
            _StrengthPoolPct[(int)StrengthPool.Middle].Points()
            * (-(ElapsedSec * FuelFrac.Fraction()
                / Energy.StrengthMidTauSec)).Exp());
        _StrengthPoolPct[(int)StrengthPool.Slow] = PctPoints.FromArithmetic(
            _StrengthPoolPct[(int)StrengthPool.Slow].Points()
            * (-(ElapsedSec * FuelFrac.Fraction()
                / Energy.StrengthSlowTauSec)).Exp());
        ClampStrengthPools();
    }

    /// <summary>The pools never go negative, and the total deficit never
    /// exceeds fresh max: strength never falls below zero.</summary>
    private void ClampStrengthPools()
    {
        foreach (StrengthPool Pool in new[]
        {
            StrengthPool.Fast, StrengthPool.Middle, StrengthPool.Slow,
        })
        {
            if (_StrengthPoolPct[(int)Pool] < PctPoints.Zero)
                _StrengthPoolPct[(int)Pool] = PctPoints.Zero;
        }
        // Read the total straight from the pools rather than through the
        // strength accessor, so the clamp cannot be defeated by anything the
        // accessor does.
        Fraction TotalDeficit = _StrengthPoolPct[(int)StrengthPool.Fast].Points()
            + _StrengthPoolPct[(int)StrengthPool.Middle].Points()
            + _StrengthPoolPct[(int)StrengthPool.Slow].Points();
        Fraction ExcessPct = TotalDeficit - Energy.StrengthFreshPct.Percent();
        if (ExcessPct <= Fraction.Zero) return;
        foreach (StrengthPool Pool in new[]
        {
            StrengthPool.Fast, StrengthPool.Middle, StrengthPool.Slow,
        })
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
        if (Demand < Energy.StrengthFloorPct.Percent())
            return PctPerHour.PerHour(Fraction.Of(Energy.StrengthLightSlopePctPerHour) * Demand);
        Fraction Ratio = (Demand - Energy.StrengthFloorPct.Percent())
            / (Fraction.Of(100.0) - Energy.StrengthFloorPct.Percent());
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
        Exhausted = Other.Exhausted;
        PaceCapHeld = Other.PaceCapHeld;
        CouplingArmed = Other.CouplingArmed;
        CouplingTimerMin = Other.CouplingTimerMin;
        AboveLimitDrainWatts = Other.AboveLimitDrainWatts;
    }

    // --- the felt derivation, three components off the group's own state

    /// <summary>The group's felt read, structured: the three components —
    /// breath off the group's tank, muscle off its strength, sore off the
    /// damage handed in — each through its own table. The damage is the
    /// body's, so the state hands the term in; the arms and back, which
    /// have no damage condition, read zero.</summary>
    public FeltAnswer DescribeFelt(EimdPct EimdDamagePct)
    {
        BreathBand Breath = BreathBandOf(AboveLimitDrainWatts);
        MuscleBand Muscle = MuscleBandOf(StrengthPct);
        SoreBand Sore = SoreBandOf(EimdDamagePct);
        return new FeltAnswer(
            Breath: new FeltComponent(Breath.Word,
                System.Array.IndexOf(BreathBands, Breath)),
            Muscle: new FeltComponent(Muscle.Word,
                System.Array.IndexOf(MuscleBands, Muscle)),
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
        new(PowerW.W(Fraction.Of(0.25)), "breathing hard"),
        new(PowerW.W(Fraction.Of(1.5)), "gasping — can't get enough air"),
        new(PowerW.W(Fraction.Of(3.0)), "breathless — can't fill the lungs"),
        new(PowerW.W(Fraction.Of(5.0)), "starved of air — every breath burns"),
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
}
