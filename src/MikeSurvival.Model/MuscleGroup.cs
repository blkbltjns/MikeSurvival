namespace MikeSurvival.Model;

/// <summary>Which group a group object is: the identity the demand tables,
/// the tank sizes and the persistence keys are written against.</summary>
public enum GroupKind
{
    Legs = 0,
    Arms = 1,
    Trunk = 2,
}

/// <summary>Strength's recovery pools. The fast pool clears in minutes, the mid
/// in the better part of an hour, the slow over days.</summary>
public enum StrengthPool
{
    Fast = 0,
    Mid = 1,
    Slow = 2,
}

/// <summary>One band of the strength-to-feel translation table: the words
/// the diary renders for a value at or above <see cref="MinStrengthPct"/>
/// and below the next band's floor — the value fed is the group's binding
/// constraint, the lesser of its tank and its strength. The legs' text is the
/// graded self-report's band; the grip and back texts are the body-part
/// notes' band.</summary>
public sealed record FeltBand(StrengthPct MinStrengthPct, string Legs,
    string Grip, string Back);

/// <summary>One muscle group of the body. Each group owns its own reserve
/// tank, its own refill pools, its own strength pools, its own exhaustion
/// and pace-cap flags and its own coupling countdown, and it owns the
/// intra-group transitions over that state: the exhaustion gate, the tank
/// drain and refill, the strength dose and its pool clearing, the coupling
/// arming and decay, and the felt derivation from the group's binding
/// constraint. What
/// crosses between groups — the watt split, the demand routing, the
/// coupling penalty, the ceilings — is the body's, not the group's.
///
/// The group is the body's machinery: internal to the model assembly, its
/// surface is what the tick's orchestration on <see cref="Body"/>, the
/// state's persistence, and the felt pins require — the shell never names
/// a group, it asks the body.
///
/// Formula bodies read state through .Value and keep their arithmetic
/// sequences verbatim, so results are bit-identical to the untyped form.</summary>
internal sealed class MuscleGroup
{
    private readonly DosePct[] _StrengthPoolPct = new DosePct[3];

    internal MuscleGroup(GroupKind Group)
    {
        Kind = Group;
        // A fresh body is fully fueled, and a fully-fueled body's tanks are
        // full — the same calibration logic the ceiling mapping runs on. [D]
        ReservePct = ReservePct.Pct(100.0);
    }

    public GroupKind Kind { get; }

    // --- the state, read typed

    public ReservePct ReservePct { get; internal set; }
    public ReservePct RefillFastPct { get; internal set; }
    public ReservePct RefillSlowPct { get; internal set; }
    public bool Exhausted { get; internal set; }
    public bool PaceCapHeld { get; internal set; }
    public bool CouplingArmed { get; internal set; }
    public WorldMinutes CouplingTimerMin { get; internal set; }

    /// <summary>The deficit in one pool, in points.</summary>
    public DosePct StrengthPoolPct(StrengthPool Pool)
        => _StrengthPoolPct[(int)Pool];

    /// <summary>Writes one pool's deficit, in points. A construct-time
    /// write; integration runs through the transitions.</summary>
    internal void WriteStrengthPoolPct(StrengthPool Pool, DosePct ValuePct)
        => _StrengthPoolPct[(int)Pool] = ValuePct;

    /// <summary>What the group can do right now: fresh max less the sum of
    /// its three pools.</summary>
    public StrengthPct StrengthPct
        => StrengthPct.FromRaw(Energy.StrengthFreshPct.Value
            - _StrengthPoolPct[(int)StrengthPool.Fast].Value
            - _StrengthPoolPct[(int)StrengthPool.Mid].Value
            - _StrengthPoolPct[(int)StrengthPool.Slow].Value);

    public bool IsDrained =>
        ReservePct.Value <= Energy.CouplingTriggerTankPct.Value
        || StrengthPct.Value <= Energy.CouplingTriggerStrengthPct.Value;

    // --- the intra-group transitions

    /// <summary>One pass of the exhaustion gate over the group: engaged at
    /// the entry threshold, released at the release threshold. Latching
    /// during effort also arms the group's held pace cap — sticky pacing,
    /// cleared the next tick the body is not moving.</summary>
    public void StepExhaustion(bool MovingInput)
    {
        double TankPct = ReservePct.Value;
        if (TankPct <= Energy.ExhaustionEntryPct.Value)
        {
            if (MovingInput) PaceCapHeld = true;
            Exhausted = true;
        }
        else if (Exhausted
            && TankPct >= Energy.ExhaustionReleasePct.Value)
            Exhausted = false;
    }

    /// <summary>The group's own share of the effort bills its own tank: the
    /// surplus over its line drains the reserve at 100·(effort − line)
    /// joules per second over the tank's joules. The tank cannot be drawn
    /// below its exhaustion floor by movement: past that point the pace cap
    /// has already taken over, so a surplus can no longer be run up. A
    /// paying tank starts its refill pools over.</summary>
    public void ApplyReserveDrain(PowerW SurplusWatts,
        WorldHours ElapsedWorldHours)
    {
        ReservePct = ReservePct.FromRaw(ReservePct.Value
            - 100.0 * SurplusWatts.Value * ElapsedWorldHours.Value * 3600.0
            / Energy.TankJ[Kind].Value);
        if (ReservePct.Value < Energy.ExhaustionEntryPct.Value)
            ReservePct = Energy.ExhaustionEntryPct;
        RefillFastPct = ReservePct.Zero;
        RefillSlowPct = ReservePct.Zero;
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
    public void StepReserve(ReservePct CeilingNowPct, bool Sleeping,
        bool Paying, WorldHours ElapsedWorldHours)
    {
        if (Sleeping)
        {
            // Sleep is the fully-rested window: 20x dilation makes
            // phosphocreatine kinetics in real seconds meaningless, so the
            // tanks snap to their ceilings on waking. [D]
            RefillFastPct = ReservePct.Zero;
            RefillSlowPct = ReservePct.Zero;
            ReservePct = CeilingNowPct;
        }
        else
        {
            double DeficitPct = CeilingNowPct.Value - ReservePct.Value;
            if (DeficitPct > 0 && !Paying)
            {
                if (RefillFastPct.Value == 0.0
                    && RefillSlowPct.Value == 0.0)
                {
                    RefillFastPct = ReservePct.FromRaw(
                        Energy.ReserveRefillFastShareFrac * DeficitPct);
                    RefillSlowPct = ReservePct.FromRaw(
                        Energy.ReserveRefillSlowShareFrac * DeficitPct);
                }
                double ElapsedSec = ElapsedWorldHours.Value * 3600.0;
                RefillFastPct = ReservePct.FromRaw(RefillFastPct.Value
                    * System.Math.Exp(
                        -ElapsedSec / Energy.ReserveRefillFastTauSec.Value));
                RefillSlowPct = ReservePct.FromRaw(RefillSlowPct.Value
                    * System.Math.Exp(
                        -ElapsedSec / Energy.ReserveRefillSlowTauSec.Value));
                ReservePct = ReservePct.FromRaw(CeilingNowPct.Value
                    - RefillFastPct.Value
                    - RefillSlowPct.Value);
            }
            else
            {
                RefillFastPct = ReservePct.Zero;
                RefillSlowPct = ReservePct.Zero;
            }
        }

        if (ReservePct.Value > CeilingNowPct.Value)
        {
            // Easing down: the tank follows a falling ceiling
            // (<= 0.1 %/world-clock second; hard floor at the ceiling).
            ReservePct = ReservePct.FromRaw(ReservePct.Value
                - 0.1 * ElapsedWorldHours.Value * 3600.0);
            if (ReservePct.Value < CeilingNowPct.Value)
                ReservePct = CeilingNowPct;
        }
        if (ReservePct.Value < 0.0)
            ReservePct = ReservePct.Pct(0.0);
    }

    /// <summary>Buys a deficit outright. The pools take it in the split the
    /// published recovery courses earn: a structural share interpolated
    /// between the Blacker and Khassetarash anchors
    /// (StrengthSlowShareAtLightDemand / StrengthSlowShareAtMaxDemand), fast
    /// and mid splitting the remainder 55/45 for the acute fatigue that rest
    /// and food clear.</summary>
    public void ApplyStrengthDose(DosePct DeficitPct, DemandPct DemandPct)
    {
        double T = System.Math.Clamp((DemandPct.Value - 20.0) / 80.0, 0.0, 1.0);
        double SlowShare = Energy.StrengthSlowShareAtLightDemand.Value + T
            * (Energy.StrengthSlowShareAtMaxDemand.Value
                - Energy.StrengthSlowShareAtLightDemand.Value);
        double FastShare = 0.55 * (1.0 - SlowShare);
        double MidShare = 0.45 * (1.0 - SlowShare);

        _StrengthPoolPct[(int)StrengthPool.Slow] = DosePct.FromRaw(
            _StrengthPoolPct[(int)StrengthPool.Slow].Value
            + DeficitPct.Value * SlowShare);
        _StrengthPoolPct[(int)StrengthPool.Fast] = DosePct.FromRaw(
            _StrengthPoolPct[(int)StrengthPool.Fast].Value
            + DeficitPct.Value * FastShare);
        _StrengthPoolPct[(int)StrengthPool.Mid] = DosePct.FromRaw(
            _StrengthPoolPct[(int)StrengthPool.Mid].Value
            + DeficitPct.Value * MidShare);
        ClampStrengthPools();
    }

    /// <summary>The law's own route: an hour of this demand, applied over
    /// the time it was actually held.</summary>
    public void ApplyStrengthLoss(DosePct DeficitPct)
        => ApplyStrengthDose(DeficitPct,
            DemandPct: Energy.StrengthDiscreteDemandPct);

    /// <summary>One pass of strength over a tick: the loss the current demand
    /// earns, then the pools clearing. Every demand is charged, however light;
    /// nothing is discarded. Both run on the world clock, like every other process in
    /// the body, so a dilated night of sleep clears the fast and mid pools the
    /// way the same stretch of world time awake would. Pool recovery scales
    /// with fuel availability: rebuilding muscle in a deep deficit runs slower
    /// — the same exponential rates, throttled by the body's fuel state. [D]</summary>
    public void StepStrength(DemandPct DemandPct, WorldHours ElapsedWorldHours,
        RefuelScaleFrac FuelFrac)
    {
        double LossPct = Energy.StrengthLossPctPerHour(DemandPct)
            * ElapsedWorldHours.Value;
        ApplyStrengthDose(DosePct.FromRaw(LossPct), DemandPct);

        double ElapsedSec = ElapsedWorldHours.Value * 3600.0;
        _StrengthPoolPct[(int)StrengthPool.Fast] = DosePct.FromRaw(
            _StrengthPoolPct[(int)StrengthPool.Fast].Value
            * System.Math.Exp(-ElapsedSec * FuelFrac.Value
                / Energy.StrengthFastTauSec.Value));
        _StrengthPoolPct[(int)StrengthPool.Mid] = DosePct.FromRaw(
            _StrengthPoolPct[(int)StrengthPool.Mid].Value
            * System.Math.Exp(-ElapsedSec * FuelFrac.Value
                / Energy.StrengthMidTauSec.Value));
        _StrengthPoolPct[(int)StrengthPool.Slow] = DosePct.FromRaw(
            _StrengthPoolPct[(int)StrengthPool.Slow].Value
            * System.Math.Exp(-ElapsedSec * FuelFrac.Value
                / Energy.StrengthSlowTauSec.Value));
        ClampStrengthPools();
    }

    /// <summary>The pools never go negative, and the total deficit never
    /// exceeds fresh max: strength never falls below zero.</summary>
    private void ClampStrengthPools()
    {
        foreach (StrengthPool Pool in new[]
        {
            StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
        })
        {
            if (_StrengthPoolPct[(int)Pool].Value < 0.0)
                _StrengthPoolPct[(int)Pool] = DosePct.Zero;
        }
        // Read the total straight from the pools rather than through the
        // strength accessor, so the clamp cannot be defeated by anything the
        // accessor does.
        double TotalDeficit = _StrengthPoolPct[(int)StrengthPool.Fast].Value
            + _StrengthPoolPct[(int)StrengthPool.Mid].Value
            + _StrengthPoolPct[(int)StrengthPool.Slow].Value;
        double ExcessPct = TotalDeficit - Energy.StrengthFreshPct.Value;
        if (ExcessPct <= 0.0) return;
        foreach (StrengthPool Pool in new[]
        {
            StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
        })
        {
            double Removed = System.Math.Min(ExcessPct,
                _StrengthPoolPct[(int)Pool].Value);
            _StrengthPoolPct[(int)Pool] = DosePct.FromRaw(
                _StrengthPoolPct[(int)Pool].Value - Removed);
            ExcessPct -= Removed;
        }
    }

    /// <summary>The group's own coupling bookkeeping: a group at its trigger
    /// level arms its penalty with a fresh fifteen-minute countdown, and an
    /// armed group's countdown runs down on the world clock. What the armed
    /// penalty does to the other groups is the body's computation.</summary>
    public void StepCoupling(WorldHours ElapsedWorldHours)
    {
        if (IsDrained)
        {
            SetCoupling(true, Energy.CouplingDecayMin);
        }
        else if (CouplingArmed)
        {
            double RemainingMin = CouplingTimerMin.Value
                - ElapsedWorldHours.Value * 60.0;
            SetCoupling(RemainingMin > 0.0,
                WorldMinutes.FromRaw(RemainingMin > 0.0 ? RemainingMin : 0.0));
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
        _StrengthPoolPct[(int)StrengthPool.Fast] = DosePct.Zero;
        _StrengthPoolPct[(int)StrengthPool.Slow] = DosePct.Zero;
        _StrengthPoolPct[(int)StrengthPool.Mid] =
            DosePct.FromRaw(Energy.StrengthFreshPct.Value - ValuePct.Value);
        if (_StrengthPoolPct[(int)StrengthPool.Mid].Value < 0.0)
            _StrengthPoolPct[(int)StrengthPool.Mid] = DosePct.Zero;
    }

    /// <summary>Copies another group's state over this one, value for
    /// value — the body's clone is exact.</summary>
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
    }

    // --- the felt derivation, read off the binding constraint

    /// <summary>The group's felt band: the one mapping every felt word
    /// in the diary comes from, read off the group's binding constraint —
    /// the lesser of its tank and its strength. The body feels its limiting
    /// system: mid-effort the draining tank binds and the felt follows it
    /// down; after a deficit the fuel-limited ceiling the partial refuel
    /// left binds, and the felt sits on the tank while the strength is
    /// still higher. This is the whole read for the groups whose systems
    /// are these two; the legs carry a third — the descent damage — and
    /// their felt runs through <see cref="FeltOf"/>.</summary>
    public FeltBand Felt
    {
        get
        {
            double FeltPct = ReservePct.Value < StrengthPct.Value
                ? ReservePct.Value : StrengthPct.Value;
            return FeltBandOf(StrengthPct.FromRaw(FeltPct));
        }
    }

    /// <summary>The legs' felt band: the binding constraint across all
    /// three of the legs' systems — the tank, the strength, and the force
    /// the descent damage leaves (100 − EIMD). The body feels its limiting
    /// system, whatever it is. The damage is the body's, so the state
    /// hands the term in; the arms and trunk have no damage condition, and
    /// their note read never touches it.</summary>
    public FeltBand FeltOf(EimdPct EimdDamagePct)
    {
        double FeltPct = ReservePct.Value < StrengthPct.Value
            ? ReservePct.Value : StrengthPct.Value;
        double DamageForcePct = 100.0 - EimdDamagePct.Value;
        if (DamageForcePct < FeltPct) FeltPct = DamageForcePct;
        return FeltBandOf(StrengthPct.FromRaw(FeltPct));
    }

    /// <summary>The body-part note for the group: its felt band, named with
    /// the part that owns it. The band reads the binding constraint, so a
    /// part the shared fuel ceiling holds below its strength reads the
    /// tank's band. The legs' case reads their three systems through the
    /// damage term; the arms' and trunk's cases never touch it — they have
    /// no damage condition, and their constraint is the tank and the
    /// strength.</summary>
    public string BodyNoteOf(EimdPct EimdDamagePct) => Kind switch
    {
        GroupKind.Arms => Felt.Grip,
        GroupKind.Trunk => Felt.Back,
        _ => FeltOf(EimdDamagePct).Legs,
    };

    /// <summary>The strength-to-feel translation table — the one mapping every
    /// felt word in the diary comes from, day rows and sleep rows and
    /// self-reports alike. The bands are UI copy, not model constants: no
    /// literature is involved, and the thresholds are rendering choices. [D]
    /// They were recalibrated so the words track the number — the legs'
    /// self-report moved from fresh at 92+ / holding at 75+ / tired at 55+ /
    /// failing below 55 to fresh at 93+ / sore at 75+ / tired at 60+ /
    /// failing below 60, and the body-part notes moved from fine at 75+ /
    /// failing at 50+ / failing badly below 50 onto the same four bands —
    /// because a morning at 81.7% of leg strength rendered as "legs fine"
    /// while the number said the legs were a fifth gone. A strength value
    /// reads its band as [floor, next floor): 100→fresh, 93→fresh, 85→sore,
    /// 75→sore, 65→tired, 55→failing.</summary>
    public static readonly FeltBand[] FeltBands =
    {
        new(StrengthPct.Pct(93.0), "fresh — could run", "fresh grip", "fresh back"),
        new(StrengthPct.Pct(75.0), "sore — legs heavy", "sore grip", "sore back"),
        new(StrengthPct.Pct(60.0), "tired — legs heavy", "tired grip", "tired back"),
        new(StrengthPct.Pct(0.0), "failing — legs heavy and slow", "failing grip", "failing back"),
    };

    /// <summary>The band a strength value renders as: the first band whose
    /// floor the value meets.</summary>
    public static FeltBand FeltBandOf(StrengthPct StrengthPct)
    {
        foreach (FeltBand Band in FeltBands)
            if (StrengthPct >= Band.MinStrengthPct) return Band;
        return FeltBands[^1];
    }
}
