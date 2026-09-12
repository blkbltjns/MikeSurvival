namespace MikeSurvival.Model;

/// <summary>Which group a group object is: the identity the demand tables,
/// the tank sizes and the persistence keys are written against.</summary>
public enum GroupKind
{
    Legs = 0,
    Arms = 1,
    Trunk = 2,
}

/// <summary>What one muscle group reads like from outside the body: its
/// internal state, typed, and the felt words its strength renders as. The
/// group's transitions are the body's to call; these reads are every
/// consumer's, taken at the moment of display.</summary>
public interface IMuscleGroup
{
    /// <summary>Which group this is.</summary>
    GroupKind Kind { get; }

    /// <summary>The group's reserve tank, as a percent of its own full.</summary>
    ReservePct ReservePct { get; }

    /// <summary>The fast-closing refill pool (τ ≈ 45 s).</summary>
    ReservePct RefillFastPct { get; }

    /// <summary>The slow-closing refill pool (τ ≈ 550 s).</summary>
    ReservePct RefillSlowPct { get; }

    /// <summary>The deficit in one strength pool, in points.</summary>
    DosePct StrengthPoolPct(StrengthPool Pool);

    /// <summary>What the group can do right now: fresh max less the sum of
    /// its three pools.</summary>
    StrengthPct StrengthPct { get; }

    /// <summary>Whether the group's tank is past the exhaustion threshold.</summary>
    bool Exhausted { get; }

    /// <summary>Whether the group's pace cap is being held past the
    /// exhaustion flag's release.</summary>
    bool PaceCapHeld { get; }

    /// <summary>Whether the group's drained-state coupling penalty is
    /// armed.</summary>
    bool CouplingArmed { get; }

    /// <summary>How much of the coupling countdown is left.</summary>
    WorldMinutes CouplingTimerMin { get; }

    /// <summary>Whether the group sits at a coupling trigger: its tank at
    /// the trigger level or its strength at the trigger strength.</summary>
    bool IsDrained { get; }

    /// <summary>The group's strength band from the strength-to-feel
    /// translation table.</summary>
    FeltBand Felt { get; }

    /// <summary>The body-part note for the group: its felt band, named with
    /// the part that owns it — the legs, the grip, or the back. This is a
    /// reading of strength, so it says nothing about reserve tiredness,
    /// which is a different state.</summary>
    string BodyNote { get; }
}

/// <summary>One band of the strength-to-feel translation table: the words
/// the diary renders for a group at or above <see cref="MinStrengthPct"/>
/// of fresh max and below the next band's floor. The legs' text is the
/// graded self-report's band; the grip and back texts are the body-part
/// notes' band.</summary>
public sealed record FeltBand(StrengthPct MinStrengthPct, string Legs,
    string Grip, string Back);

/// <summary>One muscle group of the body. Each group owns its own reserve
/// tank, its own refill pools, its own strength pools, its own exhaustion
/// and pace-cap flags and its own coupling countdown, and it owns the
/// intra-group transitions over that state: the exhaustion gate, the tank
/// drain and refill, the strength dose and its pool clearing, the coupling
/// arming and decay, and the felt derivation from its own strength. What
/// crosses between groups — the watt split, the demand routing, the
/// coupling penalty, the ceilings — is the body's, not the group's.
///
/// Formula bodies read state through .Value and keep their arithmetic
/// sequences verbatim, so results are bit-identical to the untyped form.</summary>
public sealed class MuscleGroup : IMuscleGroup
{
    private readonly DosePct[] _StrengthPoolPct = new DosePct[3];

    internal MuscleGroup(GroupKind Group)
    {
        Kind = Group;
        ReservePct = Energy.MaxCapacityFedPct;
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
    /// over. Refill is oxidative and independent of food and water at the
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

    // --- the felt derivation, read off the group's own strength

    /// <summary>The group's strength band: the one mapping every felt word
    /// in the diary comes from, read off the group's own strength.</summary>
    public FeltBand Felt => FeltBandOf(StrengthPct);

    /// <summary>The body-part note for the group: its felt band, named with
    /// the part that owns it. This is a reading of strength, so it says
    /// nothing about reserve tiredness, which is a different state.</summary>
    public string BodyNote => Kind switch
    {
        GroupKind.Arms => Felt.Grip,
        GroupKind.Trunk => Felt.Back,
        _ => Felt.Legs,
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
