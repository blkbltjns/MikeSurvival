namespace MikeSurvival.Model;

/// <summary>
/// The body's behavior and projections, run over one field: the
/// <see cref="BodyState"/> the body owns.
///
/// <see cref="BodyState"/> is the state and the persistence — the three
/// muscle groups, the glycogen store, the damage, the aggregates, the clone
/// and the save. This class is what the body does: <see cref="TakeStep"/> is
/// the tick's cross-group orchestration, <see cref="Jump"/> is the body's
/// one impulse act, and the calculated projections (the heaviest one-hand
/// carry the arms can still hold, the cross-group coupling and the usable
/// reserve it cuts, the groups as <see cref="IMuscleGroup"/>) read the state
/// at the moment of asking and store nothing. The felt views are the bench's
/// render functions over the primitives, so no felt report lives here.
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

    // --- the groups, read at the moment of display

    public IMuscleGroup Legs => _state.Legs;
    public IMuscleGroup Arms => _state.Arms;
    public IMuscleGroup Trunk => _state.Trunk;

    /// <summary>The three groups, for iteration.</summary>
    public System.Collections.Generic.IReadOnlyList<IMuscleGroup> Groups => _state.Groups;

    // --- the calculated projections

    /// <summary>The heaviest one-hand carry the arms can still hold: the
    /// reference carry costs 45% of fresh max at 20 kg, so the mass scales with
    /// what the arms have left.</summary>
    public LoadKg HeaviestOneHandCarry => Energy.HeaviestOneHandCarryKg(_state);

    /// <summary>How much this group's usable reserve is cut by the others being
    /// drained: 38% for the first, scaled by the drained group's mass, half
    /// again for each further drained group, capped at 60%. The group's own
    /// drain does not penalise itself.</summary>
    public CapacityFrac CouplingPenaltyFrac(GroupKind Group)
        => _state.CouplingPenaltyFrac(Group);

    /// <summary>What the group's tank can actually be used for right now: the
    /// tank less the coupling penalty. The tank itself is not touched.</summary>
    public ReservePct UsableReservePct(GroupKind Group)
        => _state.UsableReservePct(Group);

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
            if (_state.GlycogenStorePct.Value <= Energy.BonkFloorPct.Value)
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
                        Energy.WattsAtReserve(_state, CapGroup.Kind,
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
                    SpeedMps CarryMps = Energy.CarryPaceCapMps(_state, Inp.LoadKg,
                        Inp.GradePct, _state.EimdPct, TerrainFrac,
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

            CriticalPowerNowWatts = Energy.CriticalPowerWatts(_state,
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
                double GroupLineWatts = Energy.GroupLineWattsNow(_state, Group.Kind,
                    Inp.TodHours ?? TodHours.Hours(11.0)).Value;
                // Bonked: no tank drains further.
                double SurplusWatts = _state.GlycogenStorePct.Value <= Energy.BonkFloorPct.Value
                    ? 0.0
                    : GroupWatts - GroupLineWatts;
                if (SurplusWatts <= 0.0) continue;
                Group.ApplyReserveDrain(PowerW.FromRaw(SurplusWatts),
                    ElapsedWorldHours);
                DrainedBy[(int)Group.Kind] = true;
            }

            // Glycogen burn: watts -> kcal/min -> carbohydrate
            // g/min (crossover at fraction of VO2max) -> muscle-glycogen
            // share -> percent of store. Oxidation caps at VO2max; demand
            // above it is reserve drain, never a faster burn.
            double BurnWatts = EffortWatts.Value;
            if (BurnWatts > Energy.Vo2maxWatts.Value) BurnWatts = Energy.Vo2maxWatts.Value;
            double KcalMin = BurnWatts * 60.0 / 4184.0;
            double IntensityFrac = EffortWatts.Value / Energy.Vo2maxWatts.Value;
            double ChoG = KcalMin
                * Energy.PiecewiseLinear(Energy.CrossoverFrac, IntensityFrac)
                / Energy.ChoKcalPerG;
            double MuscleChoG = ChoG
                * Energy.PiecewiseLinear(Energy.MuscleShareFrac, IntensityFrac);
            _state.GlycogenStorePct = GlycogenPct.FromRaw(_state.GlycogenStorePct.Value
                - MuscleChoG / Energy.GlycogenStoreG
                * 100.0 * ElapsedWorldHours.Value * 60.0);
            if (_state.GlycogenStorePct.Value < 0) _state.GlycogenStorePct = GlycogenPct.Pct(0.0);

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

        // Glycogen refuel: sleep rate asleep, food rate awake at rest — and
        // only at rest. Working muscle takes blood glucose for itself; the
        // store resynthesizes when the body stops, not while it moves.
        // Scales with fuel availability and saturates toward full.
        if (Inp.Sleeping || !MovingInput)
        {
            double RefillPctPerHour = Inp.Sleeping
                ? Energy.SleepGlycogenPctPerHour : Energy.AwakeGlycogenPctPerHour;
            _state.GlycogenStorePct = GlycogenPct.FromRaw(_state.GlycogenStorePct.Value
                + RefillPctPerHour * FuelFrac.Value
                * (1.0 - _state.GlycogenStorePct.Value / 100.0) * ElapsedWorldHours.Value);
            if (_state.GlycogenStorePct.Value > 100.0) _state.GlycogenStorePct = GlycogenPct.Pct(100.0);
        }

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
            ReservePct CeilingNowPct = Energy.CeilingPctFor(_state, Group.Kind);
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
            CeilingPct = Energy.CeilingPctFor(_state, GroupKind.Legs),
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
            || _state.GlycogenStorePct.Value <= Energy.BonkFloorPct.Value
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
