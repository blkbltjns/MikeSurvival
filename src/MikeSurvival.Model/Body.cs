namespace MikeSurvival.Model;

/// <summary>
/// The body: the model's public API, and the behavior run over one
/// <see cref="BodyState"/>.
///
/// <see cref="BodyState"/> is the state and the persistence — the three
/// muscle groups, the glycogen store, the damage, the aggregates, the clone
/// and the save — internal machinery, reachable outside the model assembly
/// only through the instrument tier's InternalsVisibleTo. This class is what
/// the shell sees: <see cref="TakeStep"/> is the tick's cross-group
/// orchestration, <see cref="Jump"/> is the body's one impulse act, and the
/// capability queries answer what the body can do and how it feels — the
/// can-do check as a bare bool, the felt words per group, the bonk, the
/// sustainable pace, and the heaviest one-hand carry. The plain-words
/// refusal reason is the instrument tier's separate query: the harness and
/// the diary name the refusal, the public surface answers yes or no.
///
/// Formula bodies read state through .Value and keep their arithmetic
/// sequences verbatim, so results are bit-identical to the untyped form.
/// </summary>
public sealed class Body
{
    private readonly BodyState _state;

    public Body() : this(new BodyState())
    {
    }

    /// <summary>Runs a body over existing state — a restored save, a test's
    /// constructed state, a session's body. The state stays the caller's; the
    /// body is the view that steps it.</summary>
    public Body(BodyState State)
    {
        _state = State;
    }

    /// <summary>The state this body runs and mutates.</summary>
    public BodyState State => _state;

    // --- the capability queries

    /// <summary>Whether the body can still perform an act: the group that
    /// carries it can still produce the force it demands. Acts at or below
    /// the strength floor stay available at any strength. The bare yes or no
    /// is the public answer; the plain-words refusal is the instrument
    /// tier's separate query.</summary>
    public bool CanPerform(ActKind Act) => _state.CanPerformAct(Act);

    /// <summary>The plain-words refusal: "refused for force: &lt;name&gt;"
    /// when the act's demand outruns the strength of the group that carries
    /// it, or the empty string when the act is available. The instrument
    /// tier's query — the harness and the diary name the refusal; the public
    /// surface answers yes or no.</summary>
    internal string RefusalReason(ActKind Act)
    {
        if (_state.CanPerformAct(Act)) return "";
        foreach (var (Candidate, Name) in Energy.ReportedActs)
            if (Candidate == Act) return $"refused for force: {Name}";
        return $"refused for force: {Act.ToString().ToLowerInvariant()}";
    }

    /// <summary>The heaviest one-hand carry the arms can still hold. The
    /// reference carry costs 45% of fresh max at 20 kg, so the mass scales
    /// with what the arms have left.</summary>
    public LoadKg HeaviestOneHandCarryKg => _state.HeaviestOneHandCarryKg;

    /// <summary>Whether the fuel store sits at or below the bonk floor: the
    /// whole-body out-of-fuel state that shuffles the pace and holds the
    /// tanks' surplus still.</summary>
    public bool Bonked => _state.Glycogen.Bonked;

    /// <summary>The fastest pace the legs still support for walking under the
    /// given load and ground: their share of the effort solved against their
    /// usable line, the figure the exhaustion cap and the march solve
    /// against. The damage rides along — the legs' line carries it.</summary>
    public SpeedMps SustainablePaceMps(LoadKg LoadKg, GradePct GradePct,
        TerrainFrac TerrainFrac, TodHours TodHours)
        => Energy.SpeedSustainableMps(LoadKg, GradePct, _state.EimdPct,
            TerrainFrac.Value, _state.WattsAtReserve(GroupKind.Legs, TodHours),
            GroupKind.Legs, ActClass.Locomotion);

    // --- the felt words

    /// <summary>The legs' graded self-report: the legs' three felt
    /// components — the wind off their tank, the muscle off their strength,
    /// the sore off the descent damage — composed as the hiker's own words
    /// through the phrase bank, overridden by the acute now-states — out
    /// of fuel, empty past the exhaustion threshold, a held pace cap. This
    /// is the diary's Legs column and the hiker's own answer about the
    /// legs.</summary>
    public string LegsFelt
    {
        get
        {
            if (_state.Glycogen.Bonked)
            {
                MuscleGroup Legs = _state.Legs;
                return FeltProse.ShuffleLine(_state.Exhausted,
                    FeltProse.SeedOf(Legs.SupraLineDrainWatts,
                        Legs.ReservePct, Legs.StrengthPct, _state.EimdPct));
            }
            if (_state.Exhausted)
                return "legs empty — pace capped at what they can hold";
            if (_state.Legs.PaceCapHeld)
                return "capped — the pace cap holds while the legs refill; " +
                       "it lifts when you stop";
            return _state.FeltLineOf(GroupKind.Legs);
        }
    }

    /// <summary>The arms' body-part line: the arms' three felt components —
    /// the wind off their tank, the muscle off their strength, soreness
    /// they cannot have — composed in the grip's own voice.</summary>
    public string ArmsFelt => _state.FeltLineOf(GroupKind.Arms);

    /// <summary>The trunk's body-part line: the trunk's three felt
    /// components — the wind off its tank, the muscle off its strength,
    /// soreness it cannot have — composed in the back's own voice.</summary>
    public string BackFelt => _state.FeltLineOf(GroupKind.Trunk);

    // --- the tick

    /// <summary>
    /// One tick. ElapsedWorldHours = world-clock hours elapsed this tick (from the
    /// world clock). Integrates in a fixed order; all clocks are
    /// the world clock. The effort's watts are split across the three groups
    /// by the act's class, and each group's tank pays only for its own share.
    /// </summary>
    public Snapshot TakeStep(SimInputs Inp,
        WorldHours ElapsedWorldHours)
    {
        // The supra-line drain records start the tick at silence: a tick at
        // rest, in sleep, or under the lines leaves them there, and a group
        // whose tank pays for effort writes its own surplus over the zero.
        foreach (MuscleGroup Group in _state.Groups)
            Group.WriteSupraLineDrainWatts(PowerW.Zero);

        // Exhaustion, maintained unconditionally: engaged at the entry
        // threshold, released at the release threshold, and surviving reload
        // because they re-derive from the persisted reserves. Latching during
        // effort also arms the group's held pace cap — sticky pacing, cleared
        // the next tick the body is not moving. The gate is each group's own
        // transition over its own tank.
        bool MovingInput = Inp.SpeedMps.Value > 1e-6
            || Inp.SpeedVerticalMps.Value > 0.05 || Inp.Combat;
        foreach (MuscleGroup Group in _state.Groups)
            Group.StepExhaustion(MovingInput);
        if (!MovingInput && !Inp.Sleeping) _state.ClearPaceCapHeld();

        RefuelScaleFrac FuelFrac = Energy.FuelFactor(Inp.EnergyFrac);
        DemandPct DemandAskedPct = Inp.DemandPct;
        PowerW EffortWatts = PowerW.Zero;
        PowerW CriticalPowerNowWatts = PowerW.Zero;
        SpeedMps CreditedSpeedMps = SpeedMps.Zero;
        bool OnLadder = Inp.SpeedVerticalMps.Value > 0.05;
        // Unknown surface: neutral terrain factor (1.0) and uncapped pace —
        // the fallback for a surface name the model has no index for.
        (double TerrainFrac, SpeedMps MaxSpeedMps) =
            Energy.Surfaces.TryGetValue(Inp.Surface, out var Surface)
                ? Surface : (1.0, SpeedMps.FromRaw(6.0));

        var DrainedBy = new bool[3];
        bool OnHandCarry = Inp.HandCarryKg.Value > 1e-6;
        ActClass ActClassUsed = Inp.Combat ? ActClass.Combat
            : OnHandCarry && !OnLadder && Inp.SpeedMps.Value > 1e-6
                ? ActClass.HandCarry : ActClass.Locomotion;

        if (!Inp.Sleeping && (Inp.SpeedMps.Value > 1e-6 || OnLadder || Inp.Combat))
        {
            // Pace caps: terrain speed cap; bonk shuffles; an exhausted group
            // — or one whose held cap the exhaustion latch armed — caps at the
            // fastest pace that group's own line supports.
            double PaceMps = Inp.SpeedMps.Value;
            double PaceVerticalMps = Inp.SpeedVerticalMps.Value;
            if (PaceMps > MaxSpeedMps.Value) PaceMps = MaxSpeedMps.Value;
            if (_state.Glycogen.Bonked)
            {
                PaceMps *= Energy.ShuffleFrac;
                PaceVerticalMps *= Energy.ShuffleFrac; // a bonked climb is slower [D]
            }
            else if (!OnLadder && PaceMps > 1e-6)
            {
                MuscleGroup CapGroup = PaceCapGroup(_state);
                if (CapGroup.Exhausted || CapGroup.PaceCapHeld)
                {
                    // Solved against what the drained group can still be asked
                    // for: its line cut by coupling, so a drained partner costs
                    // pace as well as the group's own emptiness. While the cap
                    // is held the solve runs on every tick, so the pace follows
                    // the falling line down instead of surging back with the
                    // refill. The group's share of the effort is the act's own:
                    // a hand carry splits 55/20/25, so a drained group caps the
                    // carry through its carry share, not its locomotion one.
                    SpeedMps SustainableMps = Energy.SpeedSustainableMps(
                        Inp.LoadKg, Inp.GradePct, _state.EimdPct, TerrainFrac,
                        _state.WattsAtReserve(CapGroup.Kind,
                            Inp.TodHours ?? TodHours.Hours(11.0)),
                        CapGroup.Kind,
                        OnHandCarry ? ActClass.HandCarry : ActClass.Locomotion);
                    if (PaceMps > SustainableMps.Value) PaceMps = SustainableMps.Value;
                }
                if (OnHandCarry)
                {
                    // The carry act's credited pace is the body's own
                    // sustainable pace for the act: the minimum over the
                    // bearing groups — the legs' walking share under load
                    // against their usable line, the arms' grip line, and the
                    // trunk's postural share. The solve runs every tick
                    // whether or not any group is latched — the carry has no
                    // prescribed pace to protect, so its pace follows the
                    // body's state down and back.
                    SpeedMps CarryMps = _state.CarryPaceCapMps(Inp.LoadKg,
                        Inp.GradePct, MikeSurvival.Model.TerrainFrac.Frac(TerrainFrac),
                        Inp.TodHours ?? TodHours.Hours(11.0));
                    if (PaceMps > CarryMps.Value) PaceMps = CarryMps.Value;
                }
            }
            if (PaceVerticalMps > 0.05)
                PaceMps = 0.0; // climbing: the horizontal gait is not used
            CreditedSpeedMps = SpeedMps.FromRaw(PaceMps);

            // Effort in watts.
            if (Inp.Combat)
                EffortWatts = PowerW.FromRaw(Energy.Vo2maxWatts.Value * Energy.CombatIntensityFrac);
            else if (OnLadder)
                EffortWatts = Energy.LadderW(Energy.MassKg, Inp.LoadKg);
            else
                EffortWatts = Energy.LocomotionWatts(Energy.MassKg, Inp.LoadKg,
                    SpeedMps.FromRaw(PaceMps), Inp.GradePct, 1.0, _state.EimdPct, TerrainFrac);
            if (EffortWatts.Value < Energy.RestWatts.Value)
                EffortWatts = Energy.RestWatts;

            CriticalPowerNowWatts = _state.CriticalPowerWatts(
                Inp.TodHours ?? TodHours.Hours(11.0));
            PowerW[] WattsPerGroup = Energy.WattsPerGroup(EffortWatts, ActClassUsed);

            // Each tank pays for its own group's share of the effort, against
            // that group's own line. Nothing is moved for a group whose share
            // is at or below its line. The surplus is the body's to compute —
            // the split, the line and the bonk are cross-group — and the drain
            // is the group's own transition over its own tank.
            foreach (MuscleGroup Group in _state.Groups)
            {
                double GroupWatts = WattsPerGroup[(int)Group.Kind].Value;
                double GroupLineWatts = _state.GroupLineWattsNow(Group.Kind,
                    Inp.TodHours ?? TodHours.Hours(11.0)).Value;
                // Bonked: no tank drains further.
                double SurplusWatts = _state.Glycogen.Bonked
                    ? 0.0
                    : GroupWatts - GroupLineWatts;
                if (SurplusWatts <= 0.0) continue;
                Group.ApplyReserveDrain(PowerW.FromRaw(SurplusWatts),
                    ElapsedWorldHours);
                DrainedBy[(int)Group.Kind] = true;
            }

            // The fuel store pays its share: the burn at effort, capped at
            // VO2max oxidation.
            _state.Glycogen.Burn(EffortWatts, ElapsedWorldHours);

            // Muscle damage: downhill-only accrual, load term [D],
            // repeated-bout damp (prior damage reduces further damage).
            if (Inp.GradePct.Value < Energy.EimdAccrualGradePct.Value)
            {
                double DeltaEimdPct = Energy.EccRateFrac
                    * (1.0 + 0.5 * Inp.LoadKg.Value / Energy.MassKg.Value)
                    * PaceMps * System.Math.Abs(Inp.GradePct.Value) * ElapsedWorldHours.Value
                    * (1.0 - _state.EimdPct.Value / 200.0);
                _state.EimdPct = EimdPct.FromRaw(_state.EimdPct.Value + DeltaEimdPct);
                if (_state.EimdPct.Value > 100.0) _state.EimdPct = EimdPct.Pct(100.0);
            }
        }

        // The fuel store refuels on its own gate: sleep rate asleep, food
        // rate awake at rest, never while the body moves.
        _state.Glycogen.Refuel(Inp.Sleeping, !MovingInput, FuelFrac,
            ElapsedWorldHours);

        // Muscle damage decays on the world clock.
        _state.EimdPct = EimdPct.FromRaw(_state.EimdPct.Value
            * System.Math.Exp(-ElapsedWorldHours.Value / Energy.EimdTauHours.Value));

        // Strength: the demand each group's share of the work puts on it, billed
        // through the loss law, then the pools clearing. This runs whether or not
        // the character is moving, because a demand can be billed for an act that
        // has no speed — standing under a load, for instance. With no watts to
        // split by, the demand lands on the class's leading group. Routing the
        // demand is the body's; the dose and the pool clearing are the group's.
        PowerW[] WattsPerGroupNow = EffortWatts.Value > 0.0
            ? Energy.WattsPerGroup(EffortWatts, ActClassUsed)
            : new PowerW[3];
        GroupKind LeadGroup = ActClassUsed switch
        {
            ActClass.HandCarry => GroupKind.Arms,
            ActClass.Combat => GroupKind.Arms,
            _ => GroupKind.Legs,
        };
        foreach (GroupKind Group in BodyState.AllGroups)
        {
            DemandPct GroupDemandPct;
            if (Inp.DemandPerGroupPct is { } PerGroup)
            {
                GroupDemandPct = Group switch
                {
                    GroupKind.Legs => PerGroup.Legs,
                    GroupKind.Arms => PerGroup.Arms,
                    _ => PerGroup.Trunk,
                };
            }
            else if (DemandAskedPct.Value <= 0.0)
            {
                GroupDemandPct = DemandPct.Zero;
            }
            else if (EffortWatts.Value > 0.0)
            {
                GroupDemandPct = MikeSurvival.Model.DemandPct.FromRaw(DemandAskedPct.Value
                    * WattsPerGroupNow[(int)Group].Value
                    / EffortWatts.Value);
            }
            else
            {
                GroupDemandPct = Group == LeadGroup ? DemandAskedPct : DemandPct.Zero;
            }
            _state.GroupFor(Group).StepStrength(GroupDemandPct, ElapsedWorldHours,
                FuelFrac);
        }

        // Coupling: a group at its trigger level penalises the others' usable
        // reserve for fifteen minutes, re-triggered by further drain. The
        // arming and the countdown are each group's own bookkeeping; the
        // penalty itself is the body's cross-group computation.
        foreach (MuscleGroup Group in _state.Groups)
            Group.StepCoupling(ElapsedWorldHours);

        // Each tank refills toward its own ceiling, or snaps to it in sleep.
        // The ceiling is the body's read — it hangs on the shared glycogen
        // store and the legs' damage — and the refill is the group's own.
        var ReservePerGroupPct = new ReservePct[3];
        foreach (MuscleGroup Group in _state.Groups)
        {
            ReservePct CeilingNowPct = _state.CeilingPct(Group.Kind);
            Group.StepReserve(CeilingNowPct, Inp.Sleeping,
                DrainedBy[(int)Group.Kind], ElapsedWorldHours);
            ReservePerGroupPct[(int)Group.Kind] = Group.ReservePct;
        }

        ReservePct ReserveMeanPct = ReservePct.FromRaw((ReservePerGroupPct[0].Value
            + ReservePerGroupPct[1].Value
            + ReservePerGroupPct[2].Value) / 3.0);
        bool AnyDrained = DrainedBy[0] || DrainedBy[1]
            || DrainedBy[2];

        return new Snapshot
        {
            ReservePct = ReserveMeanPct,
            GlycogenStorePct = _state.GlycogenStorePct,
            EimdPct = _state.EimdPct,
            CeilingPct = _state.CeilingPct(GroupKind.Legs),
            EffortWatts = EffortWatts,
            CriticalPowerWatts = CriticalPowerNowWatts,
            SpeedMps = CreditedSpeedMps,
            Drained = AnyDrained,
            DrainedByArray = DrainedBy,
            Exhausted = _state.Exhausted,
            ReservePerGroupPct = ReservePerGroupPct,
        };
    }

    /// <summary>The group whose state holds the pace this tick: the first group
    /// (legs, arms, trunk) that is exhausted or whose held pace cap is on — the
    /// exhaustion gate's latch and the sticky hold it arms count the same way —
    /// defaulting to the legs when none does.</summary>
    private static MuscleGroup PaceCapGroup(BodyState State)
        => State.Legs.Exhausted || State.Legs.PaceCapHeld ? State.Legs
            : State.Arms.Exhausted || State.Arms.PaceCapHeld ? State.Arms
            : State.Trunk.Exhausted || State.Trunk.PaceCapHeld ? State.Trunk
            : State.Legs;

    /// <summary>A jump is a supra-critical-power impulse on the legs'
    /// tank. Refused when the legs are exhausted, bonked, or when the drop
    /// would take the legs' usable reserve below the exhaustion threshold —
    /// usable, so a drained partner can take the jump away while the legs' own
    /// tank still looks full enough.</summary>
    public bool Jump()
    {
        if (_state.ExhaustedOf(GroupKind.Legs)
            || _state.Glycogen.Bonked
            || _state.UsableReservePct(GroupKind.Legs).Value - Energy.JumpDrainPct.Value
                <= Energy.ExhaustionEntryPct.Value)
            return false;
        _state.ReserveLegsPct = ReservePct.FromRaw(_state.ReserveLegsPct.Value - Energy.JumpDrainPct.Value);
        if (_state.ReserveLegsPct.Value < 0.0) _state.ReserveLegsPct = ReservePct.Pct(0.0);
        _state.ReserveRefillFastLegsPct = ReservePct.Zero;
        _state.ReserveRefillSlowLegsPct = ReservePct.Zero;
        return true;
    }
}

/// <summary>One tick's inputs to the energy system.</summary>
public sealed class SimInputs
{
    public SpeedMps SpeedMps { get; set; } = SpeedMps.Zero;
    public GradePct GradePct { get; set; } = GradePct.Pct(0.0);
    public LoadKg LoadKg { get; set; } = LoadKg.Zero;
    public EnergyFrac EnergyFrac { get; set; } = EnergyFrac.Full;
    public bool Sleeping { get; set; } = false;
    public bool Combat { get; set; } = false;
    public string Surface { get; set; } = "grass";
    public SpeedMps SpeedVerticalMps { get; set; } = SpeedMps.Zero;
    /// <summary>The mass, in kg, carried in one hand — the can the water run
    /// hauls. Above zero it names the act: the movement is a hand carry, whose
    /// watts split by the hand-carry allocation and whose credited pace is
    /// capped by the carry's own solve. Null-equivalent at 0: no hand load.</summary>
    public LoadKg HandCarryKg { get; set; } = LoadKg.Zero;
    /// <summary>The in-world hour (circadian phase). The harness stamps the
    /// world clock's hour after advancing; Null -> 11.0, the circadian-
    /// neutral hour (factor exactly 1.0, no bias on critical power).</summary>
    public TodHours? TodHours { get; set; } = null;
    /// <summary>The force demand of the act being performed, as a percent of
    /// fresh max. With <see cref="DemandPerGroupPct"/> unset, one figure is
    /// spread across the groups by their share of the watts. With it set, each
    /// group is billed its own act's demand — a march is 20 on the legs and 16
    /// on the trunk, because it is two acts at once.</summary>
    public DemandPct DemandPct { get; set; } = DemandPct.Zero;

    /// <summary>Per-group force demands, for an act that bills more than one
    /// group at once. Null bills <see cref="DemandPct"/> spread by watts.</summary>
    public (DemandPct Legs, DemandPct Arms, DemandPct Trunk)? DemandPerGroupPct
    { get; set; } = null;
}

/// <summary>What one tick produced, for inspection and recording.</summary>
public sealed class Snapshot
{
    /// <summary>The three tanks as one figure: their mean.</summary>
    public ReservePct ReservePct { get; init; }
    public GlycogenPct GlycogenStorePct { get; init; }
    public EimdPct EimdPct { get; init; }
    public ReservePct CeilingPct { get; init; }
    public PowerW EffortWatts { get; init; }
    public PowerW CriticalPowerWatts { get; init; }
    /// <summary>The effective speed after pace caps (m/s); 0 at rest.</summary>
    public SpeedMps SpeedMps { get; init; }
    /// <summary>Whether any tank was drawing on its reserve this tick.</summary>
    public bool Drained { get; init; }
    /// <summary>Per group: true where that group's tank paid for the effort,
    /// false where it did not.</summary>
    public bool[] DrainedByArray { get; init; } = new bool[3];
    /// <summary>The same figure, keyed by group.</summary>
    public System.Collections.Generic.Dictionary<GroupKind, bool> DrainedBy
    {
        get
        {
            var ByGroup = new System.Collections.Generic.Dictionary<GroupKind, bool>();
            foreach (GroupKind Group in BodyState.AllGroups)
                ByGroup[Group] = DrainedByArray[(int)Group];
            return ByGroup;
        }
    }
    public bool Exhausted { get; init; }
    public ReservePct[] ReservePerGroupPct { get; init; } = new ReservePct[3];
}
