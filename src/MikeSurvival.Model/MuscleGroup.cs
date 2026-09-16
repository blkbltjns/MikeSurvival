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

/// <summary>One band of the wind component's table: the word a supra-line
/// drain rate at or above <see cref="MinDrainWatts"/> and below the next
/// band up's floor renders as. The wind keys on the drain rate — the
/// group's effort above its own sustainable line, in watts, positive part —
/// and not on the tank: breathlessness is the draw above the line, easing
/// toward silence at rest and sleep, where the drain is zero or negative.
/// The bands, a phrasing calibration [D]: silent at or under the line,
/// "breathing hard" from a 0.25 W draw (the steady loaded-march draw runs
/// 0.6-0.8 W), "gasping — can't get enough air" from 1.5 W (the climb's
/// early draw), "gassed — nothing left in the lungs" from 3 W, and
/// "empty — every breath burns" from 5 W (the draw that empties a full
/// legs tank inside the hour). A null word is the band the hiker does not
/// remark on.</summary>
public sealed record BreathBand(PowerW MinDrainWatts, string? Word);

/// <summary>One band of the muscle component's table: the word the strength
/// renders as for a value at or above <see cref="MinPct"/> and below the
/// next band up's floor.</summary>
public sealed record MuscleBand(StrengthPct MinPct, string Word);

/// <summary>One band of the sore component's table: the word the damage
/// renders as for a value at or above <see cref="MinPct"/> and below the
/// next band up's floor. A null word is the band the hiker does not remark
/// on — damage under 3% is not felt as soreness at all.</summary>
public sealed record SoreBand(EimdPct MinPct, string? Word);

/// <summary>One component of a group's felt read: the word the component's
/// table gave the state, and the band it read — 0 the top band, each band
/// below worse. A null word is the component's unremarked band.</summary>
public sealed record FeltComponent(string? Word, int Band);

/// <summary>One group's felt, structured: the wind, muscle and sore
/// components read off the group's own state through the component tables.
/// This is the felt read itself — data, not prose; the composition in
/// <see cref="FeltProse"/> renders it as the hiker's words.</summary>
public sealed record FeltAnswer(FeltComponent Breath, FeltComponent Muscle,
    FeltComponent Sore);

/// <summary>One muscle group of the body. Each group owns its own reserve
/// tank, its own refill pools, its own strength pools, its own exhaustion
/// and pace-cap flags and its own coupling countdown, and it owns the
/// intra-group transitions over that state: the exhaustion gate, the tank
/// drain and refill, the strength dose and its pool clearing, the coupling
/// arming and decay, and the felt read off its own state. What
/// crosses between groups — the watt split, the demand routing, the
/// coupling penalty, the ceilings — is the body's, not the group's.
///
/// The group is the body's machinery: internal to the model assembly, its
/// surface is what the tick's orchestration on <see cref="Body"/>, the
/// state's persistence, and the felt pins require — the shell never names
/// a group, it asks the body.
///
/// Formula bodies compose through the types' operators and named doors and
/// keep their arithmetic sequences verbatim, so results are bit-identical
/// to the untyped form.</summary>
internal sealed class MuscleGroup
{
    private readonly PctPoints[] _StrengthPoolPct = new PctPoints[3];

    internal MuscleGroup(GroupKind Group)
    {
        Kind = Group;
        // A fresh body is fully fueled, and a fully-fueled body's tanks are
        // full — the same calibration logic the ceiling mapping runs on. [D]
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

    /// <summary>The supra-line drain the group's last tick left: its share
    /// of the effort above its own sustainable line, in watts, positive
    /// part — the breathlessness channel's input. The body's tick zeroes it
    /// and the tank's drain writes it, so it reads zero at rest, in sleep,
    /// and wherever the effort sits at or under the line. A now-state of
    /// the last tick, not integrated state: it is not persisted, and a
    /// restored body reads silent until its next tick.</summary>
    public PowerW AboveLimitDrainWatts { get; internal set; }

    /// <summary>Writes the supra-line drain record. The body's tick zeroes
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

    /// <summary>The rate this group's surplus drains its tank at: the percent
    /// of the tank the surplus over its line spends in one world hour.
    /// An event inverts this; the drain below keeps its own arithmetic verbatim
    /// so the tick stays bit-identical, and the two agree to the last bit at
    /// one hour.</summary>
    internal PctPerHour ReserveDrainPerHour(PowerW SurplusWatts)
        => PctPerHour.PerHour(Fraction.Of(100.0) * SurplusWatts.W()
            * Fraction.Of(3600.0) / Energy.TankJ[Kind].J());

    /// <summary>The group's own share of the effort bills its own tank: the
    /// surplus over its line drains the reserve at 100·(effort − line)
    /// joules per second over the tank's joules. The tank cannot be drawn
    /// below its exhaustion floor by movement: past that point the pace cap
    /// has already taken over, so a surplus can no longer be run up. A
    /// paying tank starts its refill pools over.</summary>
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
    /// their taus, and the tank sits at the ceiling less what the pools
    /// still hold. While the group is paying for effort the pools start
    /// over. Refill is oxidative and independent of food at the
    /// model level: a starved character refills from empty at the fed rate —
    /// the starvation penalty falls on sprint work and glycogen instead.
    /// A falling ceiling eases the tank down at 0.1 % per world-clock
    /// second, hard-floored at the ceiling, and the tank never goes
    /// negative.</summary>
    public void StepReserve(ReserveTankPct CeilingNowPct, bool Sleeping,
        bool Paying, WorldHours ElapsedWorldHours)
    {
        if (Sleeping)
        {
            // Sleep is the fully-rested window: 20x dilation makes
            // phosphocreatine kinetics in real seconds meaningless, so the
            // tanks snap to their ceilings on waking. [D]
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
            // Easing down: the tank follows a falling ceiling
            // (<= 0.1 %/world-clock second; hard floor at the ceiling).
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
    /// (StrengthSlowShareAtLightDemand / StrengthSlowShareAtMaxDemand), fast
    /// and mid splitting the remainder 55/45 for the acute fatigue that rest
    /// and food clear.</summary>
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

    /// <summary>One pass of strength over a tick: the loss the current demand
    /// earns, then the pools clearing. Every demand is charged, however light;
    /// nothing is discarded. Both run on the world clock, like every other process in
    /// the body, so a dilated night of sleep clears the fast and mid pools the
    /// way the same stretch of world time awake would. Pool recovery scales
    /// with fuel availability: rebuilding muscle in a deep deficit runs slower
    /// — the same exponential rates, throttled by the body's fuel state. [D]</summary>
    public void StepStrength(DemandPct DemandPct, WorldHours ElapsedWorldHours,
        RefuelRateFraction FuelFrac)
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

    /// <summary>The slow yield of the loss law. At and above the floor it is the
    /// superlinear curve 1200 x ((demand - 12)/88)^2.12, which puts the march at
    /// demand 20 on about 7.7 points an hour and maximal effort on 1200. Below the
    /// floor that curve has nothing to say, because its own zero is at the floor,
    /// so the yield carries on down from the floor at a modest straight-line rate.
    /// Nothing is discarded anywhere: light work is cheap, never free, and a small
    /// cost always accumulates.
    ///
    /// An earlier version charged nothing at or below 12, which made four hours of
    /// marching with a pack cost the legs and the trunk nothing at all. The accrual
    /// premium is applied separately.</summary>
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
            + Fraction.Of(Energy.StrengthYieldAtMax) * Ratio.Pow(Fraction.Of(Energy.StrengthYieldExponent)));
    }

    /// <summary>The accrual premium: 1 + 2.5 x (demand/100)^2, which is 1.1 at
    /// the march and 3.5 at maximal effort.</summary>
    internal static Fraction StrengthAccrualFactor(DemandPct DemandPct)
        => Fraction.One + Fraction.Of(Energy.StrengthPremiumScale)
            * DemandPct.Fraction() * DemandPct.Fraction();

    /// <summary>The loss an hour of this demand costs, premium included. The
    /// design targets are stated in this figure: about 7.7 points an hour at
    /// the march (8.5 with the premium) and 1200 at maximal effort. Both
    /// targets are the model's, not measurements. A function of the demand
    /// alone: the group that earns it applies it.</summary>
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
    /// armed group's countdown runs down on the world clock. What the armed
    /// penalty does to the other groups is the body's computation.</summary>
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
    /// how much of the 15-min countdown is left.</summary>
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
    /// value — the body's clone is exact. The supra-line drain record is a
    /// now-state of the last tick and rides along; it is not persisted.</summary>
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
    /// the wind off the group's tank, the muscle off its strength, the sore
    /// off the damage handed in — each through its own table. The damage is
    /// the body's, so the state hands the term in; the arms and trunk have
    /// no damage condition, and their read hands zero. The composition that
    /// renders the answer as prose is <see cref="FeltProse"/>'s; this is
    /// the read the tests pin component by component.</summary>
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

    /// <summary>The wind component's table — the supra-line drain rate to
    /// the breath's words. The input is the group's effort above its own
    /// line, in watts, positive part; at rest, in sleep, and at or under
    /// the line the drain is zero or negative and the wind is silent. A
    /// value reads its band as [floor, next floor): 0.1 W is unremarked,
    /// 0.6 W breathing hard, 2 W gasping, 4 W gassed, 6 W empty. The bands
    /// are a phrasing calibration [D] — see <see cref="BreathBand"/>. UI
    /// copy, not model constants: no literature is involved. The words are
    /// the breath's own — sounds like feeling, not a gauge.</summary>
    public static readonly BreathBand[] BreathBands =
    {
        new(PowerW.W(Fraction.Zero), null),
        new(PowerW.W(Fraction.Of(0.25)), "breathing hard"),
        new(PowerW.W(Fraction.Of(1.5)), "gasping — can't get enough air"),
        new(PowerW.W(Fraction.Of(3.0)), "breathless — can't fill the lungs"),
        new(PowerW.W(Fraction.Of(5.0)), "starved of air — every breath burns"),
    };

    /// <summary>The muscle component's table — the strength's percent to
    /// the legs' words. A value reads its band as [floor, next floor):
    /// 95 strong, 80 heavy, 65 like lead, 30 empty. The thresholds are
    /// rendering choices [D]; where a band's word names the legs, the
    /// part notes speak their own part's word at the same threshold
    /// (<see cref="FeltPart"/>) — the thresholds are the design, shared.</summary>
    public static readonly MuscleBand[] MuscleBands =
    {
        new(StrengthPct.Pct(93.0), "strong"),
        new(StrengthPct.Pct(75.0), "heavy"),
        new(StrengthPct.Pct(60.0), "legs like lead"),
        new(StrengthPct.Pct(0.0), "spent — nothing left in them"),
    };

    /// <summary>The sore component's table — the damage's percent to the
    /// ache's words. A value reads its band as [floor, next floor): 1 is
    /// unremarked, 5 a dull ache, 10 sore, 20 wrecked. The thresholds are
    /// rendering choices [D]. The legs read the body's EIMD; the arms and
    /// trunk have no damage condition and read zero.</summary>
    public static readonly SoreBand[] SoreBands =
    {
        new(EimdPct.Pct(15.0), "wrecked — everything aches"),
        new(EimdPct.Pct(8.0), "sore — aching with every step"),
        new(EimdPct.Pct(3.0), "a dull ache"),
        new(EimdPct.Pct(0.0), null),
    };

    /// <summary>The band a supra-line drain rate renders as: the band whose
    /// floor the rate meets, reading the mildest band first and keeping the
    /// last match — the drain's floors run upward, so the highest floor the
    /// rate meets is its band. A rate at or under the line (zero or
    /// negative) reads the unremarked floor-0 band.</summary>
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
