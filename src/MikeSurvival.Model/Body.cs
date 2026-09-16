namespace MikeSurvival.Model;

/// <summary>
/// The body: the model's public API, and the behavior run over one
/// <see cref="BodyState"/>.
///
/// <see cref="BodyState"/> is the state and the persistence — the three
/// muscle groups, the glycogen store, the damage, the aggregates, the clone
/// and the save — internal machinery, reachable outside the model assembly
/// only through the instrument tier's InternalsVisibleTo. This class is what
/// the shell sees: one <see cref="Perform"/> overload per act the survivor
/// can attempt, each lowering to the internal tick core — <see cref="TakeStep"/>
/// over its <see cref="SimInputs"/> — where the bit-identical arithmetic
/// lives. The act's billing is composed here, once: the loaded march bills
/// the march row on the legs and the loaded carriage on the back; the moving
/// one-hand carry bills the walk row on the legs plus the carry row on the
/// arms, its watts split by the hand-carry allocation; the standing carry is
/// the sustained grip hold on the arms alone. <see cref="GetStatus"/> is the
/// composite status read, assembled at the moment of asking.
///
/// A refusal is an ordinary result value, not an exception: the initiation
/// force gate checks the demand the act bills — grade-aware, so a walk at
/// +15% grade consults the steep-ground row — against the carrying group's
/// usable strength, with the standing floor exemption. A refused attempt
/// advances no world time and changes no state.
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

    /// <summary>The smallest pace that counts as moving: zero with the
    /// floating-point dust of the world clock's arithmetic.</summary>
    private static readonly SpeedMps MovingEpsilonMps =
        SpeedMps.Mps(Fraction.Of(1e-6));

    /// <summary>The smallest vertical pace that counts as a climb.</summary>
    private static readonly SpeedMps ClimbingEpsilonMps =
        SpeedMps.Mps(Fraction.Of(0.05));

    /// <summary>The smallest hand load that names the carry act.</summary>
    private static readonly LoadKg CarryEpsilonKg =
        LoadKg.Kg(Fraction.Of(1e-6));

    // --- performing acts

    /// <summary>Standing — idle at rest, awake or asleep. Bills nothing: the
    /// fuel store refuels and the pools clear, and nothing else moves.</summary>
    public PerformResult Perform(Stand Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>Walking: the asked pace, the grade of the ground — the grade
    /// selects the level or steep-ground demand row the walk bills on the
    /// legs — and the pack on the back, whose mass prices the locomotion
    /// cost.</summary>
    public PerformResult Perform(Walk Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RefusalFor(Act) is { } Refusal ? Refusal
            : RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>The loaded march: a pack on the back and a pace asked for. The
    /// composite act — the loaded-march demand on the legs and the pack's
    /// loaded-carriage demand on the back, composed inside the act — and the
    /// pack's mass in the locomotion cost.</summary>
    public PerformResult Perform(March Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RefusalFor(Act) is { } Refusal ? Refusal
            : RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>The one-hand carry: a mass in one hand. Moving, it is the
    /// walk on the legs plus the carry on the arms, the watts split by the
    /// hand-carry allocation; standing, it is the sustained grip hold on the
    /// arms alone. A pace at or under zero is the standing hold.</summary>
    public PerformResult Perform(HandCarry Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RefusalFor(Act) is { } Refusal ? Refusal
            : RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>The ladder climb: vertical metres a second, and whatever mass
    /// the hands and back carry up it. Bills the ladder's metabolic rate; its
    /// force demand has no mapping.</summary>
    public PerformResult Perform(Ladder Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>Sustained fighting. Bills the combat metabolic rate; its
    /// force demand has no mapping.</summary>
    public PerformResult Perform(Fight Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>The jump: an instantaneous supra-critical-power impulse on
    /// the legs' tank. It advances no world time and changes nothing else;
    /// refused when the legs are exhausted, the body is out of fuel, or the
    /// drop would take the legs' usable reserve past the 2% floor — usable,
    /// so a drained partner can take the jump away while the legs' own tank
    /// still looks full enough.</summary>
    public PerformResult Perform(Jump Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
    {
        if (_state.ExhaustedOf(GroupKind.Legs))
            return PerformResult.Refused("refused — the legs are exhausted");
        if (_state.Glycogen.OutOfFuel)
            return PerformResult.Refused("no — out of fuel");
        if (_state.UsableReservePct(GroupKind.Legs) - Energy.JumpDrainPct
            <= Energy.ExhaustionEntryPct)
            return PerformResult.Refused("no — the jump would leave your legs " +
                "too empty to keep going: it would take them past the " +
                $"{Energy.ExhaustionEntryPct.Percent():0}% empty mark");
        _state.ReserveLegsPct =
            _state.ReserveLegsPct - Energy.JumpDrainPct;
        if (_state.ReserveLegsPct < ReserveTankPct.Zero)
            _state.ReserveLegsPct = ReserveTankPct.Pct(0.0);
        _state.ReserveRefillFastLegsPct = ReserveTankPct.Zero;
        _state.ReserveRefillSlowLegsPct = ReserveTankPct.Zero;
        return new PerformResult(true, "", SpeedMps.Zero, null);
    }

    // --- the status

    /// <summary>The composite status read, assembled inside the body at the
    /// moment of asking: the felt lines with the acute now-states folded in,
    /// the out of fuel state, the exhaustion and held-pace-cap flags in plain words,
    /// the heaviest one-hand carry the arms can still hold, and the
    /// capability line — what the body's strength still refuses.</summary>
    public BodyStatus GetStatus() => new BodyStatus(
        LegsFelt: LegsFeltLine(),
        ArmsFelt: _state.FeltLineOf(GroupKind.Arms),
        BackFelt: _state.FeltLineOf(GroupKind.Back),
        OutOfFuel: _state.Glycogen.OutOfFuel,
        Flags: FlagsLine(),
        HeaviestOneHandCarryKg: _state.HeaviestOneHandCarryKg,
        Capability: _state.CapabilityReport());

    /// <summary>The legs' graded self-report: the legs' three felt
    /// components — the wind off their tank, the muscle off their strength,
    /// the sore off the descent damage — composed as the hiker's own words
    /// through the phrase bank, overridden by the acute now-states — out
    /// of fuel, empty past the exhaustion threshold, a held pace cap. This
    /// is the diary's Legs column and the hiker's own answer about the
    /// legs.</summary>
    private string LegsFeltLine()
    {
        if (_state.Glycogen.OutOfFuel)
        {
            MuscleGroup Legs = _state.Legs;
            return FeltProse.SlowLine(_state.Exhausted,
                FeltProse.SeedOf(Legs.AboveLimitDrainWatts,
                    Legs.ReservePct, Legs.StrengthPct, _state.EimdPct));
        }
        if (_state.Exhausted)
            return "legs worn out — the pace is held to what they can hold";
        if (_state.Legs.PaceCapHeld)
            return "capped — the pace cap holds while the legs refill; " +
                   "it lifts when you stop";
        return _state.FeltLineOf(GroupKind.Legs);
    }

    /// <summary>The exhaustion and held-pace-cap flags, in plain words.</summary>
    private string FlagsLine()
    {
        var Parts = new System.Collections.Generic.List<string>();
        foreach (GroupKind Group in BodyState.AllGroups)
        {
            if (_state.ExhaustedOf(Group))
                Parts.Add($"{Group.ToString().ToLowerInvariant()} exhausted");
            if (_state.PaceCapHeldOf(Group))
                Parts.Add($"held pace cap on the " +
                    $"{Group.ToString().ToLowerInvariant()}");
        }
        return Parts.Count == 0
            ? "none — no group exhausted, no pace cap held"
            : System.String.Join("; ", Parts);
    }

    // --- the initiation force gate

    /// <summary>The refusal a walk faces at initiation: the demand its grade
    /// bills on the legs — above a 10% grade, the steep-ground row — against
    /// the legs' usable strength.</summary>
    private PerformResult? RefusalFor(Walk Act)
        => StrengthGate(GroupKind.Legs,
            Demand.Of(ActKind.Walk, GroupKind.Legs, Act.GradePct),
            ActKind.Walk);

    private PerformResult? RefusalFor(March Act)
        => StrengthGate(GroupKind.Legs,
            Demand.Of(ActKind.LoadedMarch, GroupKind.Legs),
            ActKind.LoadedMarch);

    /// <summary>The carry's gate, moving or standing: the grip hold's demand
    /// against the arms' usable strength.</summary>
    private PerformResult? RefusalFor(HandCarry Act)
        => StrengthGate(GroupKind.Arms,
            Demand.Of(ActKind.OneHandCarry, GroupKind.Arms),
            ActKind.OneHandCarry);

    /// <summary>The gate itself: the demand against the carrying group's
    /// usable strength, acts at or below the strength floor staying available
    /// at any strength.</summary>
    private PerformResult? StrengthGate(GroupKind Group, DemandPct DemandPct,
        ActKind Kind)
        => _state.CanPerformDemandPct(Group, DemandPct) ? null
            : PerformResult.Refused($"not strong enough yet: {NameOf(Kind)}");

    /// <summary>The act's plain-words name, the demand table's own.</summary>
    private static string NameOf(ActKind Kind)
    {
        foreach (var (Candidate, Name) in Energy.ReportedActs)
            if (Candidate == Kind) return Name;
        return Kind.ToString().ToLowerInvariant();
    }

    /// <summary>The plain-words refusal, over actions: the reason the act
    /// would be refused at initiation, or the empty string when it is
    /// available. The instrument tier's query — the harness and the diary
    /// name the refusal; the public surface answers with the whole result.</summary>
    internal string RefusalReason(Walk Act)
        => RefusalFor(Act) is { } Refusal ? Refusal.RefusalReason : "";
    internal string RefusalReason(March Act)
        => RefusalFor(Act) is { } R ? R.RefusalReason : "";
    internal string RefusalReason(HandCarry Act)
        => RefusalFor(Act) is { } R ? R.RefusalReason : "";
    internal string RefusalReason(Stand Act) => "";
    internal string RefusalReason(Ladder Act) => "";
    internal string RefusalReason(Fight Act) => "";

    // --- the act lowering: the one place the actions name what they bill

    private SimInputs BuildInputs(Stand Act, SimContext Ctx) => new()
    {
        SpeedMps = SpeedMps.Zero,
        Surface = Ctx.SurfaceName,
        EnergyFrac = Ctx.FoodFraction,
        Sleeping = Ctx.Sleeping,
        HourOfDay = Ctx.HourOfDay,
        DemandPerGroupPct = (DemandPct.Zero, DemandPct.Zero, DemandPct.Zero),
    };

    private SimInputs BuildInputs(Walk Act, SimContext Ctx) => new()
    {
        SpeedMps = Act.AskedPaceMps,
        GradePct = Act.GradePct,
        LoadKg = Act.PackKg,
        Surface = Ctx.SurfaceName,
        EnergyFrac = Ctx.FoodFraction,
        Sleeping = Ctx.Sleeping,
        HourOfDay = Ctx.HourOfDay,
        DemandPerGroupPct = (
            Demand.Billed(ActKind.Walk, GroupKind.Legs, Act.GradePct),
            DemandPct.Zero, DemandPct.Zero),
    };

    private SimInputs BuildInputs(March Act, SimContext Ctx) => new()
    {
        SpeedMps = Act.AskedPaceMps,
        GradePct = Act.GradePct,
        LoadKg = Act.PackKg,
        Surface = Ctx.SurfaceName,
        EnergyFrac = Ctx.FoodFraction,
        Sleeping = Ctx.Sleeping,
        HourOfDay = Ctx.HourOfDay,
        // The composite: the loaded march billed on the legs and the pack's
        // loaded carriage on the back, in one act.
        DemandPerGroupPct = (
            Demand.Billed(ActKind.LoadedMarch, GroupKind.Legs),
            DemandPct.Zero,
            Demand.Billed(ActKind.LoadedCarriage, GroupKind.Back)),
    };

    private SimInputs BuildInputs(HandCarry Act, SimContext Ctx) => new()
    {
        SpeedMps = Act.AskedPaceMps,
        GradePct = Act.GradePct,
        LoadKg = Act.CarriedKg,
        HandCarryKg = Act.CarriedKg,
        Surface = Ctx.SurfaceName,
        EnergyFrac = Ctx.FoodFraction,
        Sleeping = Ctx.Sleeping,
        HourOfDay = Ctx.HourOfDay,
        // Moving, the walk on the legs plus the carry on the arms, the watts
        // split by the hand-carry allocation; standing, the sustained grip
        // hold on the arms alone.
        DemandPerGroupPct = (
            Act.AskedPaceMps > MovingEpsilonMps
                ? Demand.Billed(ActKind.Walk, GroupKind.Legs,
                    Act.GradePct)
                : DemandPct.Zero,
            Demand.Billed(ActKind.OneHandCarry, GroupKind.Arms),
            DemandPct.Zero),
    };

    private SimInputs BuildInputs(Ladder Act, SimContext Ctx) => new()
    {
        SpeedMps = SpeedMps.Zero,
        SpeedVerticalMps = Act.VerticalMps,
        LoadKg = Act.LoadKg,
        Surface = Ctx.SurfaceName,
        EnergyFrac = Ctx.FoodFraction,
        Sleeping = Ctx.Sleeping,
        HourOfDay = Ctx.HourOfDay,
        DemandPerGroupPct = (DemandPct.Zero, DemandPct.Zero, DemandPct.Zero),
    };

    private SimInputs BuildInputs(Fight Act, SimContext Ctx) => new()
    {
        SpeedMps = SpeedMps.Zero,
        Combat = true,
        Surface = Ctx.SurfaceName,
        EnergyFrac = Ctx.FoodFraction,
        Sleeping = Ctx.Sleeping,
        HourOfDay = Ctx.HourOfDay,
        DemandPerGroupPct = (DemandPct.Zero, DemandPct.Zero, DemandPct.Zero),
    };

    private PerformResult RunTick(SimInputs Inp, WorldHours ElapsedWorldHours)
    {
        Snapshot Snap = TakeStep(Inp, ElapsedWorldHours);
        return new PerformResult(true, "", Snap.SpeedMps, Snap);
    }

    // --- the tick

    /// <summary>
    /// One tick. ElapsedWorldHours = world-clock hours elapsed this tick (from the
    /// world clock). Integrates in a fixed order; all clocks are
    /// the world clock. The effort's watts are split across the three groups
    /// by the act's class, and each group's tank pays only for its own share.
    /// </summary>
    internal Snapshot TakeStep(SimInputs Inp,
        WorldHours ElapsedWorldHours)
    {
        // The above-limit drain records start the tick at silence: a tick at
        // rest, in sleep, or under the limits leaves them there, and a group
        // whose tank pays for effort writes its own surplus over the zero.
        foreach (MuscleGroup Group in _state.Groups)
            Group.WriteAboveLimitDrainWatts(PowerW.Zero);

        // Exhaustion, maintained unconditionally: engaged at the entry
        // threshold, released at the release threshold, and surviving reload
        // because they re-derive from the persisted reserves. Latching during
        // effort also arms the group's held pace cap — sticky pacing, cleared
        // the next tick the body is not moving. The gate is each group's own
        // transition over its own tank.
        bool MovingInput = Inp.SpeedMps > MovingEpsilonMps
            || Inp.SpeedVerticalMps > ClimbingEpsilonMps || Inp.Combat;
        foreach (MuscleGroup Group in _state.Groups)
            Group.StepExhaustion(MovingInput);
        if (!MovingInput && !Inp.Sleeping) _state.ClearPaceCapHeld();

        RefuelRateFraction fuelFraction = BodyState.FuelFactor(Inp.EnergyFrac);
        DemandPct DemandAskedPct = Inp.DemandPct;
        PowerW EffortWatts = PowerW.Zero;
        PowerW CriticalPowerNowWatts = PowerW.Zero;
        SpeedMps CreditedSpeedMps = SpeedMps.Zero;
        bool OnLadder = Inp.SpeedVerticalMps > ClimbingEpsilonMps;
        // Unknown surface: neutral terrain factor (1.0), capped only by the
        // fallback 6.0 m/s surface cap — for a surface name with no index entry.
        (TerrainFraction TerrainFactor, SpeedMps MaxSpeedMps) =
            Energy.Surfaces.TryGetValue(Inp.Surface, out var Surface)
                ? Surface
                : (TerrainFraction.Fraction(Fraction.One),
                    SpeedMps.Mps(Fraction.Of(6.0)));

        var DrainedBy = new bool[3];
        bool OnHandCarry = Inp.HandCarryKg > CarryEpsilonKg;
        ActClass ActClassUsed = Inp.Combat ? ActClass.Fight
            : OnHandCarry && !OnLadder && Inp.SpeedMps > MovingEpsilonMps
                ? ActClass.HandCarry : ActClass.Locomotion;

        if (!Inp.Sleeping && (Inp.SpeedMps > MovingEpsilonMps || OnLadder
            || Inp.Combat))
        {
            // Pace caps: terrain speed cap; out of fuel shuffles; an exhausted group
            // — or one whose held cap the exhaustion latch armed — caps at the
            // fastest pace that group's own line supports.
            SpeedMps PaceMps = Inp.SpeedMps;
            SpeedMps PaceVerticalMps = Inp.SpeedVerticalMps;
            if (PaceMps > MaxSpeedMps) PaceMps = MaxSpeedMps;
            if (_state.Glycogen.OutOfFuel)
            {
                PaceMps = PaceMps * Energy.SlowFrac;
                PaceVerticalMps = PaceVerticalMps
                    * Energy.SlowFrac;
                    // a out of fuel climb is slower [D]
            }
            else if (!OnLadder && PaceMps > MovingEpsilonMps)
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
                    SpeedMps SustainableMps = BodyState.SustainablePaceMps(
                        Inp.LoadKg, Inp.GradePct, _state.EimdPct,
                        TerrainFactor,
                        _state.WattsAtReserve(CapGroup.Kind,
                            Inp.HourOfDay ?? HourOfDay.Hours(11.0)),
                        CapGroup.Kind,
                        OnHandCarry ? ActClass.HandCarry : ActClass.Locomotion);
                    if (PaceMps > SustainableMps) PaceMps = SustainableMps;
                }
                if (OnHandCarry)
                {
                    // The carry act's credited pace is the body's own
                    // sustainable pace for the act: the minimum over the
                    // bearing groups — the legs' walking share under load
                    // against their usable line, the arms' grip line, and the
                    // back's postural share. The solve runs every tick
                    // whether or not any group is latched — the carry has no
                    // prescribed pace to protect, so its pace follows the
                    // body's state down and back.
                    SpeedMps CarryMps = _state.CarryPaceCapMps(Inp.LoadKg,
                        Inp.GradePct,
                        TerrainFactor,
                        Inp.HourOfDay ?? HourOfDay.Hours(11.0));
                    if (PaceMps > CarryMps) PaceMps = CarryMps;
                }
            }
            if (PaceVerticalMps > ClimbingEpsilonMps)
                PaceMps = SpeedMps.Zero; // climbing: the horizontal gait is not used
            CreditedSpeedMps = PaceMps;

            if (Inp.Combat)
                EffortWatts = Energy.Vo2maxWatts
                    * Fraction.Of(Energy.CombatIntensityFrac);
            else if (OnLadder)
                EffortWatts = Gait.LadderW(Energy.MassKg, Inp.LoadKg);
            else
                EffortWatts = Gait.CostW(Energy.MassKg, Inp.LoadKg,
                    PaceMps, Inp.GradePct, Fraction.One, _state.EimdPct,
                    TerrainFactor);
            if (EffortWatts < Energy.RestWatts)
                EffortWatts = Energy.RestWatts;

            CriticalPowerNowWatts = _state.CriticalPowerWatts(
                Inp.HourOfDay ?? HourOfDay.Hours(11.0));
            PowerW[] WattsPerGroup = BodyState.SplitWatts(EffortWatts, ActClassUsed);

            // Each tank pays for its own group's share of the effort, against
            // that group's own line. Nothing is moved for a group whose share
            // is at or below its line. The surplus is the body's to compute —
            // the split, the line and the out of fuel are cross-group — and the drain
            // is the group's own transition over its own tank.
            foreach (MuscleGroup Group in _state.Groups)
            {
                PowerW GroupWatts = WattsPerGroup[(int)Group.Kind];
                PowerW GroupLineWatts = _state.GroupLimitWattsNow(Group.Kind,
                    Inp.HourOfDay ?? HourOfDay.Hours(11.0));
                // OutOfFuel: no tank drains further.
                PowerW SurplusWatts = _state.Glycogen.OutOfFuel
                    ? PowerW.Zero
                    : GroupWatts - GroupLineWatts;
                if (SurplusWatts <= PowerW.Zero) continue;
                Group.ApplyReserveDrain(SurplusWatts, ElapsedWorldHours);
                DrainedBy[(int)Group.Kind] = true;
            }

            // The fuel store pays its share: the burn at effort, capped at
            // VO2max oxidation.
            _state.Glycogen.Burn(EffortWatts, ElapsedWorldHours);

            // Muscle damage: downhill-only accrual, load term [D],
            // repeated-bout damp (prior damage reduces further damage).
            if (Inp.GradePct < Energy.EimdAccrualGradePct)
            {
                Fraction LoadRatioFrac = Inp.LoadKg.Kg() / Energy.MassKg.Kg();
                Fraction DamagedFrac = _state.EimdPct.Fraction();
                Fraction DeltaEimdPct = Fraction.Of(Energy.EccRateFrac)
                    * (Fraction.One
                        + Fraction.Of(0.5) * LoadRatioFrac)
                    * PaceMps.Mps()
                    * Inp.GradePct.Percent().Abs()
                    * ElapsedWorldHours.Hours()
                    * (Fraction.One - DamagedFrac / Fraction.Of(200.0));
                _state.EimdPct = _state.EimdPct + PctPoints.Points(DeltaEimdPct);
                if (_state.EimdPct > EimdPct.Pct(100.0))
                    _state.EimdPct = EimdPct.Pct(100.0);
            }
        }

        // The fuel store refuels on its own gate: sleep rate asleep, food
        // rate awake at rest, never while the body moves.
        _state.Glycogen.Refuel(Inp.Sleeping, !MovingInput, fuelFraction,
            ElapsedWorldHours);

        // Muscle damage decays on the world clock.
        _state.EimdPct = _state.EimdPct
            * (Fraction.Zero - ElapsedWorldHours.Hours()
                / Energy.EimdTauHours.Hours()).Exp();

        // Strength: the demand each group's share of the work puts on it, billed
        // through the loss law, then the pools clearing. This runs whether or not
        // the character is moving, because a demand can be billed for an act that
        // has no speed — standing under a load, for instance. With no watts to
        // split by, the demand lands on the class's leading group. Routing the
        // demand is the body's; the dose and the pool clearing are the group's.
        PowerW[] WattsPerGroupNow = EffortWatts > PowerW.Zero
            ? BodyState.SplitWatts(EffortWatts, ActClassUsed)
            : new PowerW[3];
        GroupKind CarryingGroup = ActClassUsed switch
        {
            ActClass.HandCarry => GroupKind.Arms,
            ActClass.Fight => GroupKind.Arms,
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
                    _ => PerGroup.Back,
                };
            }
            else if (DemandAskedPct <= DemandPct.Zero)
            {
                GroupDemandPct = DemandPct.Zero;
            }
            else if (EffortWatts > PowerW.Zero)
            {
                GroupDemandPct = DemandAskedPct
                    * (WattsPerGroupNow[(int)Group] / EffortWatts);
            }
            else
            {
                GroupDemandPct = Group == CarryingGroup ? DemandAskedPct : DemandPct.Zero;
            }
            _state.GroupFor(Group).StepStrength(GroupDemandPct, ElapsedWorldHours,
                fuelFraction);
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
        var ReservePerGroupPct = new ReserveTankPct[3];
        foreach (MuscleGroup Group in _state.Groups)
        {
            ReserveTankPct CeilingNowPct = _state.CeilingPct(Group.Kind);
            Group.StepReserve(CeilingNowPct, Inp.Sleeping,
                DrainedBy[(int)Group.Kind], ElapsedWorldHours);
            ReservePerGroupPct[(int)Group.Kind] = Group.ReservePct;
        }

        Fraction ReserveSumPct = ReservePerGroupPct[0].Percent()
            + ReservePerGroupPct[1].Percent()
            + ReservePerGroupPct[2].Percent();
        ReserveTankPct ReserveMeanPct =
            ReserveTankPct.Pct(ReserveSumPct / Fraction.Of(3.0));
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
    /// (legs, arms, back) that is exhausted or whose held pace cap is on — the
    /// exhaustion gate's latch and the sticky hold it arms count the same way —
    /// defaulting to the legs when none does.</summary>
    private static MuscleGroup PaceCapGroup(BodyState State)
        => State.Legs.Exhausted || State.Legs.PaceCapHeld ? State.Legs
            : State.Arms.Exhausted || State.Arms.PaceCapHeld ? State.Arms
            : State.Back.Exhausted || State.Back.PaceCapHeld ? State.Back
            : State.Legs;
}

/// <summary>What a Perform call produced. Performed or refused: a refused
/// attempt advances no world time and changes no state, and carries the
/// plain-words refusal reason; a performed act carries the credited pace —
/// the pace the caps left, the shell's answer for what the body supported —
/// and the tick's own read.</summary>
public sealed record PerformResult(
    bool Performed,
    string RefusalReason,
    SpeedMps CreditedPaceMps,
    Snapshot? Tick)
{
    internal static PerformResult Refused(string Reason)
        => new(false, Reason, SpeedMps.Zero, null);
}

/// <summary>The composite status read: the felt lines, the out of fuel state, the
/// exhaustion and held-pace-cap flags in plain words, the heaviest one-hand
/// carry figure, and the capability line.</summary>
public sealed record BodyStatus(
    string LegsFelt,
    string ArmsFelt,
    string BackFelt,
    bool OutOfFuel,
    string Flags,
    LoadKg HeaviestOneHandCarryKg,
    string Capability);

/// <summary>One tick's inputs to the energy system.</summary>
internal sealed class SimInputs
{
    public SpeedMps SpeedMps { get; set; } = SpeedMps.Zero;
    public GradePct GradePct { get; set; } = GradePct.Pct(0.0);
    public LoadKg LoadKg { get; set; } = LoadKg.Zero;
    public FoodFraction EnergyFrac { get; set; } = FoodFraction.Full;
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
    public HourOfDay? HourOfDay { get; set; } = null;
    /// <summary>The force demand of the act being performed, as a percent of
    /// fresh max. With <see cref="DemandPerGroupPct"/> unset, one figure is
    /// spread across the groups by their share of the watts. With it set, each
    /// group is billed its own act's demand — a march is 20 on the legs and 16
    /// on the back, because it is two acts at once.</summary>
    public DemandPct DemandPct { get; set; } = DemandPct.Zero;

    /// <summary>Per-group force demands, for an act that bills more than one
    /// group at once. Null bills <see cref="DemandPct"/> spread by watts.</summary>
    public (DemandPct Legs, DemandPct Arms, DemandPct Back)? DemandPerGroupPct
    { get; set; } = null;
}

/// <summary>What one tick produced, for inspection and recording.</summary>
public sealed class Snapshot
{
    /// <summary>The three tanks as one figure: their mean.</summary>
    public ReserveTankPct ReservePct { get; init; }
    public GlycogenPct GlycogenStorePct { get; init; }
    public EimdPct EimdPct { get; init; }
    public ReserveTankPct CeilingPct { get; init; }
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
    public ReserveTankPct[] ReservePerGroupPct { get; init; } = new ReserveTankPct[3];
}
