namespace MikeSurvival.Model;

/// <summary>
/// The body: the model's public API, the behavior run over one
/// <see cref="BodyState"/>.
///
/// <see cref="BodyState"/> is the state and the persistence, internal to
/// the model assembly and reachable outside only through the instrument
/// tier's InternalsVisibleTo. This class is what the shell sees: one
/// <see cref="Perform"/> overload per act, each lowering to the internal
/// tick core <see cref="TakeStep"/>, where each act's drain is composed.
/// <see cref="GetStatus"/> is the composite status read, assembled at the
/// moment of asking.
///
/// A refusal is an ordinary result value, not an exception: the initiation
/// force gate checks the demand the act drains against the carrying group's
/// usable strength. A refused attempt advances no world time and changes
/// no state.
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

    /// <summary>Standing at rest, awake or asleep. Drains nothing: the fuel
    /// store refuels and the pools clear.</summary>
    public PerformResult Perform(Stand Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>Eating a balanced mixed meal (50/30/20 carb/fat/protein): lands
    /// in the stomach and digests over the following hours. Advances no world time.</summary>
    public PerformResult Perform(Eat Act)
    {
        if (Act.FoodKcal <= EnergyKcal.Zero)
            return new PerformResult(Performed: true, "", SpeedMps.Zero, null);
        if (_state.FoodOnBoardKcal + Act.FoodKcal > NutritionStore.StomachCapacityKcal)
            return PerformResult.Refused("stomach is too full to eat more right now");
        _state.Nutrition.AddMixedMeal(Act.FoodKcal);
        _state.RecomputeDynamicMass();
        return new PerformResult(Performed: true, "", SpeedMps.Zero, null);
    }

    /// <summary>Eating a macro-specified meal with optional moisture and sodium.</summary>
    public PerformResult Perform(EatMeal Act)
    {
        EnergyKcal Carb = Act.CarbKcal > EnergyKcal.Zero ? Act.CarbKcal : EnergyKcal.Zero;
        EnergyKcal Fat = Act.FatKcal > EnergyKcal.Zero ? Act.FatKcal : EnergyKcal.Zero;
        EnergyKcal Prot = Act.ProteinKcal > EnergyKcal.Zero ? Act.ProteinKcal : EnergyKcal.Zero;
        VolumeL Water = Act.WaterL > VolumeL.Zero ? Act.WaterL : VolumeL.Zero;
        MassKg Sodium = Act.SodiumMassKg > MassKg.Zero ? Act.SodiumMassKg : MassKg.Zero;
        EnergyKcal Total = Carb + Fat + Prot;
        if (Total > EnergyKcal.Zero
            && _state.FoodOnBoardKcal + Total > NutritionStore.StomachCapacityKcal)
            return PerformResult.Refused("stomach is too full to eat more right now");
        if (Water > VolumeL.Zero
            && _state.Hydration.GutWaterL + Water > HydrationState.MaxGutWaterL)
            return PerformResult.Refused("stomach is too full to take in more fluid right now");

        _state.Nutrition.AddMacros(Carb, Fat, Prot);
        if (Water > VolumeL.Zero || Sodium > MassKg.Zero)
            _state.Hydration.TryDrink(Water, Sodium, out _);
        _state.RecomputeDynamicMass();
        return new PerformResult(Performed: true, "", SpeedMps.Zero, null);
    }

    /// <summary>Drinking water (optionally with dissolved sodium). Refused if
    /// the stomach fluid capacity would overflow. Advances no world time.</summary>
    public PerformResult Perform(Drink Act)
    {
        if (!_state.Hydration.TryDrink(Act.WaterL, Act.SodiumMassKg, out string Reason))
            return PerformResult.Refused(Reason);
        _state.RecomputeDynamicMass();
        return new PerformResult(Performed: true, "", SpeedMps.Zero, null);
    }

    /// <summary>Walking: the asked pace, the grade of the ground — the grade
    /// selects the level or steep-ground demand row the walk drains on the
    /// legs — and the pack on the back, whose mass prices the locomotion
    /// cost.</summary>
    public PerformResult Perform(Walk Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RefusalFor(Act) is { } Refusal ? Refusal
            : RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>The loaded march: a pack on the back and a pace asked for,
    /// drained as the loaded-march demand on the legs and the pack's
    /// loaded-carriage demand on the back.</summary>
    public PerformResult Perform(March Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RefusalFor(Act) is { } Refusal ? Refusal
            : RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>The one-hand carry: a mass in one hand. Moving, it is the
    /// walk on the legs plus the carry on the arms; standing, a sustained
    /// grip hold on the arms. A pace at or under zero is the standing
    /// hold.</summary>
    public PerformResult Perform(HandCarry Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RefusalFor(Act) is { } Refusal ? Refusal
            : RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>The ladder climb: vertical metres a second, and whatever mass
    /// the hands and back carry up it.</summary>
    public PerformResult Perform(Ladder Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RefusalFor(Act) is { } Refusal ? Refusal
            : RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>Sustained fighting.</summary>
    public PerformResult Perform(Fight Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
        => RefusalFor(Act) is { } Refusal ? Refusal
            : RunTick(BuildInputs(Act, Ctx), ElapsedWorldHours);

    /// <summary>The jump: an instantaneous supra-critical-power impulse on
    /// the legs' tank. It advances no world time. Refused when the legs are
    /// exhausted, the body is out of fuel, or the drop would take the legs'
    /// usable reserve past the exhaustion floor.</summary>
    public PerformResult Perform(Jump Act, SimContext Ctx,
        WorldHours ElapsedWorldHours)
    {
        if (_state.ExhaustedOf(GroupKind.Legs))
            return PerformResult.Refused("refused — the legs are exhausted");
        if (_state.IsOutOfFuel)
            return PerformResult.Refused("no — out of fuel");
        if (_state.UsableReservePct(GroupKind.Legs) - Energy.JumpDrainPct
            <= Energy.ExhaustionEntryPct)
            return PerformResult.Refused("no — the jump would leave your legs " +
                "too empty to keep going: it would take them past the " +
                $"{Energy.ExhaustionEntryPct.Percent():0}% empty mark");
        _state.ReserveLegsPct =
            _state.ReserveLegsPct - Energy.JumpDrainPct;
        if (_state.ReserveLegsPct < ReserveTankPct.Zero)
            _state.ReserveLegsPct = ReserveTankPct.Zero;
        _state.ReserveRefillFastLegsPct = ReserveTankPct.Zero;
        _state.ReserveRefillSlowLegsPct = ReserveTankPct.Zero;
        return new PerformResult(true, "", SpeedMps.Zero, null);
    }

    // --- the status

    /// <summary>The composite status read, assembled inside the body at the
    /// moment of asking: the felt lines with the acute now-states folded in,
    /// the out of fuel state, the exhaustion and held-pace-cap flags in plain words,
    /// the heaviest one-hand carry the arms can still hold, the capability line,
    /// and thermal, hydration, cardio, and vital-status readouts.</summary>
    public BodyStatus GetStatus()
    {
        var (Status, Warning) = _state.EvaluateVitals();
        return new BodyStatus(
            LegsFelt: LegsFeltLine(),
            ArmsFelt: _state.CappedFeltLineOf(GroupKind.Arms),
            BackFelt: _state.CappedFeltLineOf(GroupKind.Back),
            Hunger: HungerWord(),
            OutOfFuel: _state.IsOutOfFuel,
            Flags: FlagsLine(),
            HeaviestOneHandCarryKg: _state.HeaviestOneHandCarryKg,
            Capability: _state.CapabilityReport(),
            ThermalFelt: _state.Thermal.ThermalFeltWord(),
            HydrationFelt: _state.Hydration.HydrationFeltWord(),
            CardioFelt: _state.Cardio.CardioFeltWord(),
            VitalStatus: Status,
            VitalWarning: Warning);
    }

    /// <summary>The hunger's own word: driven by empty stomach, time since last
    /// meal, and liver/muscle glycogen depletion. Suppressed during acute thermal
    /// or peak cardiovascular stress where sympathetic drive overrides appetite.
    /// [D] Rendering bands.</summary>
    private string? HungerWord()
    {
        if (_state.FoodOnBoardKcal > EnergyKcal.Kcal(Fraction.Of(50.0))) return null;

        WorldHours FastHours = _state.Nutrition.HoursSinceMeal;
        GlycogenPct StorePct = _state.GlycogenStorePct;
        Fraction LiverPct = _state.Nutrition.LiverGlycogenPct;

        // Severe starvation/depletion still reads even under acute stress.
        if (StorePct <= GlycogenPct.Pct(25.0)
            || (LiverPct <= Fraction.Of(10.0) && FastHours >= WorldHours.Hours(24.0)))
            return "very hungry — weak and hollow";

        // Acute thermal or peak cardiovascular stress suppresses mild/moderate hunger.
        if (_state.Thermal.CoreTempC < TempC.C(35.5)
            || _state.Thermal.LastShiveringWatts > PowerW.W(Fraction.Of(100.0))
            || _state.Thermal.CoreTempC >= TempC.C(39.2)
            || _state.Cardio.HeartRateBpm >= RateBpm.Bpm(155.0))
            return null;

        if (LiverPct <= Fraction.Of(10.0) && FastHours >= WorldHours.Hours(12.0))
            return "gnawing hunger";
        if (FastHours >= WorldHours.Hours(6.0) || StorePct <= GlycogenPct.Pct(45.0))
            return "hungry";
        return null;
    }

    /// <summary>The legs' felt line: the legs' three felt components
    /// composed as the hiker's own words through the phrase bank,
    /// overridden by the acute now-states — out of fuel and exhaustion.</summary>
    private string LegsFeltLine()
    {
        if (_state.IsOutOfFuel)
        {
            MuscleGroup Legs = _state.Legs;
            return FeltProse.OutOfFuelLine(_state.Exhausted,
                FeltProse.SeedOf(Legs.AboveLimitDrainWatts,
                    Legs.ReservePct, Legs.StrengthPct, _state.EimdPct));
        }
        if (_state.ExhaustedOf(GroupKind.Legs))
            return "legs worn out — the pace is held to what they can hold";

        return _state.CappedFeltLineOf(GroupKind.Legs);
    }

    /// <summary>The exhaustion state, in plain words.</summary>
    private string FlagsLine()
    {
        var Parts = new System.Collections.Generic.List<string>();
        foreach (GroupKind Group in BodyState.AllGroups)
        {
            if (_state.ExhaustedOf(Group))
                Parts.Add($"{Group.ToString().ToLowerInvariant()} exhausted");
        }
        return Parts.Count == 0
            ? "none — no group exhausted"
            : System.String.Join("; ", Parts);
    }

    // --- the initiation force gate

    /// <summary>The refusal a walk faces at initiation: unclamped demand for its
    /// grade and pack mass against current MVC strength (rejecting impossible loads).</summary>
    private PerformResult? RefusalFor(Walk Act)
        => RefusalForLocomotion(ActKind.Walk, Act.GradePct, Act.PackKg);

    private PerformResult? RefusalFor(March Act)
        => RefusalForLocomotion(ActKind.LoadedMarch, Act.GradePct, Act.PackKg);

    private PerformResult? RefusalForLocomotion(ActKind Kind, GradePct GradePct, LoadKg PackKg)
        => RawStrengthGate(GroupKind.Legs,
            Demand.RawPercentFor(Kind, GroupKind.Legs, GradePct, PackKg), Kind)
        ?? RawStrengthGate(GroupKind.Back,
            Demand.RawPercentFor(Kind, GroupKind.Back, GradePct, PackKg), ActKind.PackCarry);

    private PerformResult? RefusalFor(HandCarry Act)
    {
        // Unified one-hand carry initiation gate shared across standing holds, walking
        // carries, and CanPerformAct(OneHandCarry): 20 kg = 45% MVC, 26 kg = 100% MVC,
        // without the 12% locomotion floor bypass so 0% arms refuses any > 0 kg load.
        if (Act.CarriedKg > LoadKg.Zero)
        {
            Fraction ColdGrip = _state.Thermal.ColdGripMultiplier();
            Fraction RawArmDemand = Demand.RawPercentFor(ActKind.OneHandCarry, GroupKind.Arms,
                Act.GradePct, Act.CarriedKg);
            if (!_state.CanPerformRawDemandPct(GroupKind.Arms, RawArmDemand, ColdGrip, BypassFloor: true))
                return PerformResult.Refused($"not strong enough yet: {NameOf(ActKind.OneHandCarry)}");
        }

        if (Act.AskedPaceMps > MovingEpsilonMps)
        {
            LoadKg TotalLoad = LoadKg.Kg(Act.CarriedKg.Kg() + Act.PackKg.Kg());
            PerformResult? LegRefusal = RawStrengthGate(GroupKind.Legs,
                Demand.RawPercentFor(ActKind.Walk, GroupKind.Legs, Act.GradePct, TotalLoad),
                ActKind.Walk);
            if (LegRefusal is not null) return LegRefusal;
        }
        if (Act.PackKg > LoadKg.Zero)
        {
            PerformResult? BackRefusal = RawStrengthGate(GroupKind.Back,
                Demand.RawPercentFor(ActKind.PackCarry, GroupKind.Back, Act.GradePct, Act.PackKg),
                ActKind.PackCarry);
            if (BackRefusal is not null) return BackRefusal;
        }
        return null;
    }

    private PerformResult? RefusalFor(Ladder Act)
        => RawStrengthGate(GroupKind.Arms,
            Demand.RawPercentFor(ActKind.LadderClimb, GroupKind.Arms, default, Act.LoadKg),
            ActKind.LadderClimb, _state.Thermal.ColdGripMultiplier())
        ?? RawStrengthGate(GroupKind.Legs,
            Demand.RawPercentFor(ActKind.LadderClimb, GroupKind.Legs, default, Act.LoadKg),
            ActKind.LadderClimb)
        ?? (Act.LoadKg > LoadKg.Zero
            ? RawStrengthGate(GroupKind.Back,
                Demand.RawPercentFor(ActKind.LadderClimb, GroupKind.Back, default, Act.LoadKg),
                ActKind.LadderClimb)
            : null);

    private PerformResult? RefusalFor(Fight Act)
        => RawStrengthGate(GroupKind.Arms, Demand.RawPercentFor(ActKind.Fight, GroupKind.Arms), ActKind.Fight)
        ?? RawStrengthGate(GroupKind.Legs, Demand.RawPercentFor(ActKind.Fight, GroupKind.Legs), ActKind.Fight)
        ?? RawStrengthGate(GroupKind.Back, Demand.RawPercentFor(ActKind.Fight, GroupKind.Back), ActKind.Fight);

    /// <summary>The gate itself: unclamped force demand against the group's
    /// effective MVC strength (never throwing on >100% loads or cold hands).</summary>
    private PerformResult? RawStrengthGate(GroupKind Group, Fraction RawDemandPct,
        ActKind Kind, Fraction? StrengthScale = null)
        => _state.CanPerformRawDemandPct(Group, RawDemandPct, StrengthScale) ? null
            : PerformResult.Refused($"not strong enough yet: {NameOf(Kind)}");

    /// <summary>The act's plain-words name, the demand table's own.</summary>
    private static string NameOf(ActKind Kind)
    {
        foreach (var (Candidate, Name) in Energy.ReportedActs)
            if (Candidate == Kind) return Name;
        return Kind.ToString().ToLowerInvariant();
    }

    /// <summary>The plain-words refusal reason per act: why the act would
    /// be refused at initiation, or the empty string when it is
    /// available.</summary>
    internal string RefusalReason(Walk Act)
        => RefusalFor(Act) is { } Refusal ? Refusal.RefusalReason : "";
    internal string RefusalReason(March Act)
        => RefusalFor(Act) is { } R ? R.RefusalReason : "";
    internal string RefusalReason(HandCarry Act)
        => RefusalFor(Act) is { } R ? R.RefusalReason : "";
    internal string RefusalReason(Stand Act) => "";
    internal string RefusalReason(Ladder Act)
        => RefusalFor(Act) is { } R ? R.RefusalReason : "";
    internal string RefusalReason(Fight Act)
        => RefusalFor(Act) is { } R ? R.RefusalReason : "";

    // --- the act lowering: the one place the actions name what they drain

    private static SimInputs FromContext(SimContext Ctx) => new()
    {
        SurfaceName = Ctx.SurfaceName,
        FoodFrac = Ctx.FoodFraction,
        AmbientHydration = Ctx.AmbientHydration,
        Environment = Ctx.Environment,
        Sleeping = Ctx.Sleeping,
        HourOfDay = Ctx.HourOfDay,
        OverrideTerrainMultiplier = Ctx.OverrideTerrainMultiplier,
        OverrideMaxSpeedMps = Ctx.OverrideMaxSpeedMps,
        DemandPerGroupPct = (DemandPct.Zero, DemandPct.Zero, DemandPct.Zero),
    };

    private static SimInputs BuildInputs(Stand Act, SimContext Ctx) => FromContext(Ctx);

    private static SimInputs BuildInputs(Walk Act, SimContext Ctx)
        => BuildLocomotionInputs(ActKind.Walk, Act.AskedPaceMps, Act.GradePct, Act.PackKg, Ctx);

    private static SimInputs BuildInputs(March Act, SimContext Ctx)
        => BuildLocomotionInputs(ActKind.LoadedMarch, Act.AskedPaceMps, Act.GradePct, Act.PackKg, Ctx);

    private static SimInputs BuildLocomotionInputs(ActKind Kind, SpeedMps AskedPaceMps,
        GradePct GradePct, LoadKg PackKg, SimContext Ctx)
    {
        SimInputs Inputs = FromContext(Ctx);
        Inputs.SpeedMps = AskedPaceMps;
        Inputs.GradePct = GradePct;
        Inputs.LoadKg = PackKg;
        bool Moving = AskedPaceMps > MovingEpsilonMps;
        Inputs.DemandPerGroupPct = (
            Moving ? Demand.Drain(Kind, GroupKind.Legs, GradePct, PackKg) : DemandPct.Zero,
            DemandPct.Zero,
            Moving || PackKg > LoadKg.Zero
                ? Demand.Drain(Kind, GroupKind.Back, GradePct, PackKg)
                : DemandPct.Zero);
        return Inputs;
    }

    private static SimInputs BuildInputs(HandCarry Act, SimContext Ctx)
    {
        SimInputs Inputs = FromContext(Ctx);
        Inputs.SpeedMps = Act.AskedPaceMps;
        Inputs.GradePct = Act.GradePct;
        LoadKg TotalLoad = LoadKg.Kg(Act.CarriedKg.Kg() + Act.PackKg.Kg());
        Inputs.LoadKg = TotalLoad;
        Inputs.HandCarryKg = Act.CarriedKg;
        bool MovingCarry = Act.AskedPaceMps > MovingEpsilonMps;
        Inputs.DemandPerGroupPct = (
            MovingCarry
                ? Demand.Drain(ActKind.Walk, GroupKind.Legs, Act.GradePct, TotalLoad)
                : DemandPct.Zero,
            // Standing motionless hold is a sustained isometric grip (full level);
            // moving carry models alternating hands / brief pauses via GaitCycleFrac.
            MovingCarry
                ? Demand.Drain(ActKind.OneHandCarry, GroupKind.Arms, Act.GradePct, Act.CarriedKg)
                : Demand.Of(ActKind.OneHandCarry, GroupKind.Arms, Act.GradePct, Act.CarriedKg),
            Act.PackKg > LoadKg.Zero
                ? Demand.Drain(ActKind.PackCarry, GroupKind.Back, Act.GradePct, Act.PackKg)
                : DemandPct.Zero);
        return Inputs;
    }

    private static SimInputs BuildInputs(Ladder Act, SimContext Ctx)
    {
        SimInputs Inputs = FromContext(Ctx);
        Inputs.SpeedVerticalMps = Act.VerticalMps;
        Inputs.LoadKg = Act.LoadKg;
        bool Climbing = Act.VerticalMps > ClimbingEpsilonMps;
        Inputs.DemandPerGroupPct = Climbing
            ? (Demand.Drain(ActKind.LadderClimb, GroupKind.Legs, default, Act.LoadKg),
               Demand.Drain(ActKind.LadderClimb, GroupKind.Arms, default, Act.LoadKg),
               Demand.Drain(ActKind.LadderClimb, GroupKind.Back, default, Act.LoadKg))
            : (DemandPct.Zero, DemandPct.Zero, DemandPct.Zero);
        return Inputs;
    }

    private static SimInputs BuildInputs(Fight Act, SimContext Ctx)
    {
        SimInputs Inputs = FromContext(Ctx);
        Inputs.Combat = true;
        Inputs.DemandPerGroupPct = (
            Demand.Drain(ActKind.Fight, GroupKind.Legs),
            Demand.Drain(ActKind.Fight, GroupKind.Arms),
            Demand.Drain(ActKind.Fight, GroupKind.Back));
        return Inputs;
    }

    private PerformResult RunTick(SimInputs Inputs, WorldHours ElapsedWorldHours)
    {
        Snapshot Snap = TakeStep(Inputs, ElapsedWorldHours);
        return new PerformResult(true, "", Snap.SpeedMps, Snap);
    }

    // --- the tick pipeline

    /// <summary>
    /// One tick. ElapsedWorldHours = world-clock hours elapsed this tick (from the
    /// world clock). Integrates subsystems in a fixed physiological order; all
    /// clocks are the world clock.
    /// </summary>
    internal Snapshot TakeStep(SimInputs Inputs,
        WorldHours ElapsedWorldHours)
    {
        _state.LastElevationAslMeters = Inputs.Environment.ElevationAslMeters;
        _state.LastStationPressureKpa = Inputs.Environment.StationPressureKpa;

        foreach (MuscleGroup Group in _state.Groups)
            Group.WriteAboveLimitDrainWatts(PowerW.Zero);

        bool MovingInput = !Inputs.Sleeping && (Inputs.SpeedMps > MovingEpsilonMps
            || Inputs.SpeedVerticalMps > ClimbingEpsilonMps || Inputs.Combat);
        bool OnLadder = !Inputs.Sleeping && Inputs.SpeedVerticalMps > ClimbingEpsilonMps;
        bool OnHandCarry = !Inputs.Sleeping && Inputs.HandCarryKg > CarryEpsilonKg;
        ActClass ActClassUsed = (!Inputs.Sleeping && Inputs.Combat) ? ActClass.Fight
            : OnHandCarry && !OnLadder
                ? ActClass.HandCarry : ActClass.Locomotion;

        HourOfDay Phase = Inputs.HourOfDay ?? HourOfDay.Hours(11.0);
        // Ambient-fed mode runs whenever FoodFrac exceeds the 5% starvation floor
        // (scaling continuously via BodyState.FuelFactor); real-food mode sets FoodFrac = 0.
        RateScaleFraction AmbientFuelScale = BodyState.FuelFactor(Inputs.FoodFrac);
        bool AmbientFed = AmbientFuelScale > RateScaleFraction.Zero;

        ReserveTankPct[] StartReservesPct =
            { _state.ReserveLegsPct, _state.ReserveArmsPct, _state.ReserveBackPct };
        var (CreditedSpeedMps, CreditedVerticalMps, EffortWatts, CriticalPowerNowWatts,
            DrainedBy, WattsPerGroup, RefilledInSplit) =
            StepMovementAndEnergyDrain(Inputs, ElapsedWorldHours,
                OnLadder, OnHandCarry, ActClassUsed);

        // Pre-absorb stomach macros BEFORE thermoregulation and glycogen burn so
        // TEF and exogenous carbs are exact for the tick.
        StomachAbsorption Absorbed = _state.Nutrition.AbsorbStomach(
            EffortWatts, _state.EffectiveVo2maxWatts, ElapsedWorldHours);
        EnergyKcal AbsorbedTotalKcal = Absorbed.CarbKcal + Absorbed.FatKcal + Absorbed.ProteinKcal;
        PowerW TefEstimateWatts = ElapsedWorldHours > WorldHours.Zero
            ? PowerW.W(AbsorbedTotalKcal.Kcal()
                * NutritionStore.ThermicEffectFrac
                * NutritionStore.JoulesPerKcal
                / ElapsedWorldHours.ToWorldSeconds().Seconds())
            : PowerW.Zero;

        // Run thermoregulation BEFORE glycogen/nutrition billing so every subsystem
        // (thermal, glycogen, nutrition, cardio) shares the exact substep-averaged
        // shivering power — guaranteeing first-law energy parity at any tick size.
        PowerW BasalNowWatts = _state.Nutrition.BasalWatts(Inputs.Sleeping);
        PowerW InitialShiveringWatts = _state.Thermal.ShiveringWattsNow(
            _state.IsOutOfFuel, Inputs.HourOfDay, EffortWatts, Inputs.Sleeping);
        PowerW PreThermalMetWatts = (EffortWatts > PowerW.Zero ? EffortWatts : BasalNowWatts)
            + InitialShiveringWatts + TefEstimateWatts;
        Fraction SignedExternalWorkW = SignedExternalMechanicalWatts(
            _state.BodyMassKg + Inputs.LoadKg, CreditedSpeedMps,
            Inputs.GradePct, CreditedVerticalMps);

        ThermalStepResult ThermalResult = _state.Thermal.Step(
            PreThermalMetWatts,
            SignedExternalWorkW,
            InitialShiveringWatts,
            EffortWatts,
            _state.IsOutOfFuel,
            _state.BodyMassKg,
            CreditedSpeedMps,
            Inputs.Sleeping,
            Inputs.Environment,
            _state.Clothing,
            _state.Hydration.SweatSuppressionMultiplier(),
            Inputs.HourOfDay,
            ElapsedWorldHours);

        PowerW ActualShiveringWatts = ThermalResult.ShiveringWatts;
        MassG ExogenousCarbG = MassG.FromArithmetic(
            Absorbed.CarbKcal.Kcal() / Fraction.Of(Energy.ChoKcalPerG));

        // Combined metabolic burn (activity + substep-averaged shivering), split at
        // stomach emptying EmptyH so exogenous CHO is never smeared past gut emptying.
        // For motionless standing carries (!MovingInput && OnHandCarry), bill only net
        // supra-basal grip/load watts so holding 0.1 kg has no 0 -> 120 W glycogen cliff.
        bool StandingOnlyCarry = !MovingInput && OnHandCarry;
        PowerW ActiveExerciseWatts = StandingOnlyCarry
            ? PowerW.W((EffortWatts.W() - BasalNowWatts.W()).Max(Fraction.Zero))
            : EffortWatts;
        PowerW ActiveBurnWatts = ActiveExerciseWatts + ActualShiveringWatts;
        MassG RawPlasmaFeedG = MassG.Zero;
        MassG RawPlasmaPostG = MassG.Zero;
        MassG ExoForPlasmaFeedG = MassG.Zero;
        MassG ExogenousCarbUsedG = MassG.Zero;
        EnergyKcal FeedBurnMuscleKcal = EnergyKcal.Zero;
        EnergyKcal PostBurnMuscleKcal = EnergyKcal.Zero;
        if (ActiveBurnWatts > PowerW.Zero && ElapsedWorldHours > WorldHours.Zero)
        {
            WorldHours EmptyH = WorldHours.Hours(
                Absorbed.AbsorbedDurationHours.Hours().LimitTo(Fraction.Zero, ElapsedWorldHours.Hours()));
            WorldHours PostH = WorldHours.Hours((ElapsedWorldHours.Hours() - EmptyH.Hours()).Max(Fraction.Zero));
            if (EmptyH > WorldHours.Zero)
            {
                GlycogenBurnResult FeedBurn = _state.Glycogen.Burn(ActiveBurnWatts,
                    _state.EffectiveVo2maxWatts, EmptyH, ExogenousCarbG);
                RawPlasmaFeedG = FeedBurn.RawPlasmaDemandG;
                ExoForPlasmaFeedG = FeedBurn.ExoForPlasmaG;
                ExogenousCarbUsedG = FeedBurn.ExogenousCarbUsedG;
                FeedBurnMuscleKcal = FeedBurn.MuscleBurnedKcal;
            }
            if (PostH > WorldHours.Zero)
            {
                GlycogenBurnResult PostBurn = _state.Glycogen.Burn(ActiveBurnWatts,
                    _state.EffectiveVo2maxWatts, PostH, MassG.Zero);
                RawPlasmaPostG = PostBurn.RawPlasmaDemandG;
                PostBurnMuscleKcal = PostBurn.MuscleBurnedKcal;
            }
        }

        StepMuscleDamage(Inputs, CreditedSpeedMps, ElapsedWorldHours,
            CreditedSpeedMps > MovingEpsilonMps && !Inputs.Sleeping);

        PowerW BaseMetabolicWatts = EffortWatts > PowerW.Zero
            ? EffortWatts + ActualShiveringWatts
            : BasalNowWatts + ActualShiveringWatts;

        bool AtRest = !MovingInput && !OnHandCarry;
        var (SlowRecoveryGate, NutritionResult) = StepDigestionAndRefuel(
            Inputs, Absorbed, ActiveExerciseWatts, EffortWatts, ActualShiveringWatts, ElapsedWorldHours,
            AtRest, StandingOnlyCarry, AmbientFed, AmbientFuelScale, BaseMetabolicWatts, ExogenousCarbUsedG,
            ExoForPlasmaFeedG, RawPlasmaFeedG, RawPlasmaPostG,
            FeedBurnMuscleKcal, PostBurnMuscleKcal);

        bool ActuallyWalking = !Inputs.Sleeping && CreditedSpeedMps > MovingEpsilonMps && !OnLadder && !Inputs.Combat;
        bool ActuallyActive = !Inputs.Sleeping && (ActuallyWalking || CreditedVerticalMps > SpeedMps.Zero || OnHandCarry || Inputs.Combat);
        // Zero movement leg/climb demand if sleeping or if movement was pace-capped to zero;
        // preserve explicit synthetic DemandPct probes when awake and MovingInput is false.
        bool AllowDemand = !Inputs.Sleeping && (!MovingInput || ActuallyActive);
        StepStrength(Inputs, EffortWatts, CreditedSpeedMps, ActClassUsed,
            ActuallyWalking, AllowDemand, OnHandCarry, SlowRecoveryGate, ElapsedWorldHours);

        ReserveTankPct[] ReservePerGroupPct = RefilledInSplit
            ? EaseReservesToCeiling(StartReservesPct, ElapsedWorldHours)
            : StepReserveRefill(Inputs.Sleeping, DrainedBy, WattsPerGroup, Phase, ElapsedWorldHours);

        // Run cross-limb coupling AFTER reserve refill/easing so post-rest ticks decay
        // coupling timers immediately (step-size invariant across 1 s, 60 s, and 600 s).
        foreach (MuscleGroup Group in _state.Groups)
            Group.StepCoupling(ElapsedWorldHours);

        PowerW ActualTotalMetW = BaseMetabolicWatts + NutritionResult.ThermicEffectWatts;

        _state.Hydration.Step(
            ThermalResult.SweatLossL,
            ThermalResult.RespiratoryWaterLossL,
            ThermalResult.InsensibleWaterLossL,
            NutritionResult.MetabolicWaterL,
            Inputs.AmbientHydration,
            ElapsedWorldHours);

        _state.RecomputeDynamicMass();

        _state.Cardio.Step(
            ActualTotalMetW,
            _state.Nutrition.BasalWatts(false),
            _state.FreshVo2maxWatts,
            Inputs.Sleeping,
            _state.Thermal.CoreTempC,
            _state.Hydration.DehydrationPct,
            _state.Hydration.PlasmaSodiumMmolL,
            _state.ReserveLegsPct,
            _state.CeilingPct(GroupKind.Legs),
            _state.WalkedHoursSinceSleep,
            ElapsedWorldHours,
            _state.Thermal.SkinTempC,
            Inputs.Environment.ElevationAslMeters,
            Inputs.Environment.StationPressureKpa);

        Fraction ReserveSumPct = ReservePerGroupPct[0].Percent()
            + ReservePerGroupPct[1].Percent()
            + ReservePerGroupPct[2].Percent();
        ReserveTankPct ReserveMeanPct =
            ReserveTankPct.Pct(ReserveSumPct / Fraction.Of(3.0));
        bool AnyDrained = DrainedBy[0] || DrainedBy[1] || DrainedBy[2];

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

    private static Fraction SignedExternalMechanicalWatts(MassKg TotalMassKg, SpeedMps SpeedMps,
        GradePct GradePct, SpeedMps VerticalMps)
    {
        Fraction vVert = VerticalMps.Mps();
        if (vVert <= Fraction.Zero && SpeedMps > SpeedMps.Zero)
        {
            Fraction gFrac = GradePct.Fraction();
            Fraction sinTheta = gFrac / (Fraction.One + gFrac * gFrac).Sqrt();
            vVert = SpeedMps.Mps() * sinTheta;
        }
        return TotalMassKg.Kg() * Fraction.Of(9.80665) * vVert;
    }

    private (SpeedMps CreditedSpeedMps, SpeedMps CreditedVerticalMps, PowerW EffortWatts,
        PowerW CriticalPowerNowWatts, bool[] DrainedBy, PowerW[] WattsPerGroup, bool RefilledInSplit)
        StepMovementAndEnergyDrain(SimInputs Inputs, WorldHours ElapsedWorldHours,
            bool OnLadder, bool OnHandCarry,
            ActClass ActClassUsed)
    {
        PowerW EffortWatts = PowerW.Zero;
        PowerW CriticalPowerNowWatts = PowerW.Zero;
        SpeedMps CreditedSpeedMps = SpeedMps.Zero;
        SpeedMps CreditedVerticalMps = SpeedMps.Zero;
        var DrainedBy = new bool[3];
        var ZeroGroups = new[] { PowerW.Zero, PowerW.Zero, PowerW.Zero };

        if (Inputs.Sleeping)
            return (CreditedSpeedMps, CreditedVerticalMps, EffortWatts, CriticalPowerNowWatts, DrainedBy, ZeroGroups, false);

        HourOfDay Phase = Inputs.HourOfDay ?? HourOfDay.Hours(11.0);
        bool StandingHandCarry = !(Inputs.SpeedMps > MovingEpsilonMps || OnLadder || Inputs.Combat);
        if (StandingHandCarry)
        {
            if (!OnHandCarry)
                return (CreditedSpeedMps, CreditedVerticalMps, EffortWatts, CriticalPowerNowWatts, DrainedBy, ZeroGroups, false);

            EffortWatts = Gait.StandingCarryWatts(_state.BodyMassKg, Inputs.LoadKg, Inputs.HandCarryKg);
            PowerW MinAwakeW = _state.Nutrition.BasalWatts(false);
            if (EffortWatts < MinAwakeW) EffortWatts = MinAwakeW;
            CriticalPowerNowWatts = _state.CriticalPowerWatts(Phase);
            PowerW[] StandGroups = BodyState.SplitWatts(EffortWatts, ActClass.HandCarry, Inputs.HandCarryKg);
            foreach (MuscleGroup Group in _state.Groups)
            {
                PowerW GroupWatts = StandGroups[(int)Group.Kind];
                PowerW GroupLineWatts = _state.GroupLimitWattsNow(Group.Kind, Phase);
                PowerW SurplusWatts = GroupWatts - GroupLineWatts;
                if (SurplusWatts <= PowerW.Zero) continue;
                Group.ApplyReserveDrain(SurplusWatts, ElapsedWorldHours);
                DrainedBy[(int)Group.Kind] = true;
            }
            return (CreditedSpeedMps, CreditedVerticalMps, EffortWatts, CriticalPowerNowWatts, DrainedBy, StandGroups, false);
        }

        (TerrainMultiplier TerrainFrac, SpeedMps MaxSpeedMps) =
            BodyState.LookupSurface(Inputs.SurfaceName);
        if (Inputs.OverrideTerrainMultiplier is { } OverrideTerrain)
            TerrainFrac = OverrideTerrain;

        CriticalPowerNowWatts = _state.CriticalPowerWatts(Phase);
        if (ElapsedWorldHours <= WorldHours.Zero || Inputs.Combat)
        {
            var (SingleSpeed, SingleVert, SingleEffort, SingleGroups) = ResolveMovementPhase(
                Inputs, TerrainFrac, MaxSpeedMps, Phase, OnLadder, OnHandCarry, ActClassUsed);
            foreach (MuscleGroup Group in _state.Groups)
            {
                PowerW SurplusWatts = SingleGroups[(int)Group.Kind] - _state.GroupLimitWattsNow(Group.Kind, Phase);
                if (SurplusWatts <= PowerW.Zero) continue;
                Group.ApplyReserveDrain(SurplusWatts, ElapsedWorldHours);
                DrainedBy[(int)Group.Kind] = true;
            }
            if (SingleSpeed > MovingEpsilonMps && !OnLadder && !Inputs.Combat)
                _state.WalkedHoursSinceSleep += ElapsedWorldHours;
            return (SingleSpeed, SingleVert, SingleEffort, CriticalPowerNowWatts, DrainedBy, SingleGroups, false);
        }

        // Split the movement step at any mid-tick W' exhaustion instant so direct
        // Body.Perform calls conserve W', refill non-draining groups cleanly in
        // post-exhaustion phases, and match 1 s vs 600 s ticks.
        Fraction TotalHours = ElapsedWorldHours.Hours();
        WorldHours RemHours = ElapsedWorldHours;
        Fraction WeightedSpeed = Fraction.Zero;
        Fraction WeightedVert = Fraction.Zero;
        Fraction WeightedEffort = Fraction.Zero;
        WorldHours WalkedSubHours = WorldHours.Zero;
        Fraction[] WeightedGroupW = new Fraction[3];
        Fraction[] WeightedSurplusW = new Fraction[3];
        int PhasesExecuted = 0;

        for (int PhaseIdx = 0; PhaseIdx < 8 && RemHours > WorldHours.Zero; PhaseIdx++)
        {
            PhasesExecuted++;
            var (PhaseSpeed, PhaseVert, PhaseEffort, PhaseGroups) = ResolveMovementPhase(
                Inputs, TerrainFrac, MaxSpeedMps, Phase, OnLadder, OnHandCarry, ActClassUsed);

            WorldHours SubHours = RemHours;
            bool SplitForExhaustion = false;
            if (PhaseIdx < 7)
            {
                foreach (MuscleGroup Group in _state.Groups)
                {
                    if (Group.Exhausted) continue;
                    PowerW SurplusW = PhaseGroups[(int)Group.Kind] - _state.GroupLimitWattsNow(Group.Kind, Phase);
                    if (SurplusW <= PowerW.Zero) continue;
                    PctPerHour RatePctPerH = Group.ReserveDrainPerHour(SurplusW);
                    ReserveTankPct Gap = Group.ReservePct - Energy.ExhaustionEntryPct;
                    if (RatePctPerH > PctPerHour.Zero && Gap > ReserveTankPct.Zero)
                    {
                        WorldHours ExhH = Gap / RatePctPerH;
                        if (ExhH < SubHours)
                        {
                            SubHours = ExhH;
                            SplitForExhaustion = true;
                        }
                    }
                }
            }

            Fraction DtH = SubHours.Hours();
            bool[] PhaseDrained = new bool[3];
            foreach (MuscleGroup Group in _state.Groups)
            {
                PowerW SurplusW = PhaseGroups[(int)Group.Kind] - _state.GroupLimitWattsNow(Group.Kind, Phase);
                if (SurplusW <= PowerW.Zero) continue;
                Group.ApplyReserveDrain(SurplusW, SubHours);
                // Prevent 1-ULP IEEE-754 undershoot from stalling exhaustion across extra iterations.
                if (SplitForExhaustion && !Group.Exhausted
                    && (Group.ReservePct.Percent() - Energy.ExhaustionEntryPct.Percent()) <= Fraction.Of(1e-7))
                    Group.ReservePct = Energy.ExhaustionEntryPct;
                DrainedBy[(int)Group.Kind] = true;
                PhaseDrained[(int)Group.Kind] = true;
                WeightedSurplusW[(int)Group.Kind] += SurplusW.W() * DtH;
            }
            // Refill non-draining groups within each sub-phase so secondary groups (e.g., Back)
            // recover properly after primary exhaustion instead of staying locked for the tick.
            StepReserveRefill(Inputs.Sleeping, PhaseDrained, PhaseGroups, Phase, SubHours);

            if (PhaseSpeed > MovingEpsilonMps && !OnLadder)
                WalkedSubHours += SubHours;
            WeightedSpeed += PhaseSpeed.Mps() * DtH;
            WeightedVert += PhaseVert.Mps() * DtH;
            WeightedEffort += PhaseEffort.W() * DtH;
            for (int g = 0; g < 3; g++)
                WeightedGroupW[g] += PhaseGroups[g].W() * DtH;
            RemHours = WorldHours.Hours((RemHours.Hours() - DtH).Max(Fraction.Zero));
        }

        foreach (MuscleGroup Group in _state.Groups)
            Group.WriteAboveLimitDrainWatts(PowerW.W(WeightedSurplusW[(int)Group.Kind] / TotalHours));

        CreditedSpeedMps = SpeedMps.Mps(WeightedSpeed / TotalHours);
        CreditedVerticalMps = SpeedMps.Mps(WeightedVert / TotalHours);
        EffortWatts = PowerW.W(WeightedEffort / TotalHours);
        PowerW[] WattsPerGroup =
        {
            PowerW.W(WeightedGroupW[0] / TotalHours),
            PowerW.W(WeightedGroupW[1] / TotalHours),
            PowerW.W(WeightedGroupW[2] / TotalHours),
        };

        if (WalkedSubHours > WorldHours.Zero && !OnLadder && !Inputs.Combat)
            _state.WalkedHoursSinceSleep += WalkedSubHours;

        return (CreditedSpeedMps, CreditedVerticalMps, EffortWatts, CriticalPowerNowWatts,
            DrainedBy, WattsPerGroup, PhasesExecuted > 0);
    }

    /// <summary>Read-only estimate of the capped pace and effort for a movement activity
    /// on the given stretch, used by World on stretch transitions to avoid uncapped
    /// position projection or rubber-banding.</summary>
    internal (SpeedMps CappedPaceMps, PowerW EffortWatts) EstimateLocomotion(
        SpeedMps AskedPaceMps, GradePct GradePct, LoadKg PackKg, LoadKg HandCarryKg,
        string SurfaceName, HourOfDay Phase,
        TerrainMultiplier? OverrideTerrainMultiplier = null,
        SpeedMps? OverrideMaxSpeedMps = null,
        EnvironmentState? Environment = null)
    {
        if (AskedPaceMps <= MovingEpsilonMps)
        {
            if (HandCarryKg <= CarryEpsilonKg)
                return (SpeedMps.Zero, PowerW.Zero);
            LoadKg TotalLoad = LoadKg.Kg(PackKg.Kg() + HandCarryKg.Kg());
            PowerW StandW = Gait.StandingCarryWatts(_state.BodyMassKg, TotalLoad, HandCarryKg);
            PowerW MinAwakeW = _state.Nutrition.BasalWatts(false);
            return (SpeedMps.Zero, StandW < MinAwakeW ? MinAwakeW : StandW);
        }
        (TerrainMultiplier TerrainFrac, SpeedMps MaxSpeedMps) =
            BodyState.LookupSurface(SurfaceName);
        if (OverrideTerrainMultiplier is { } OverrideTerrain)
            TerrainFrac = OverrideTerrain;
        bool OnHandCarry = HandCarryKg > CarryEpsilonKg;
        var Probe = new SimInputs
        {
            SpeedMps = AskedPaceMps,
            GradePct = GradePct,
            LoadKg = LoadKg.Kg(PackKg.Kg() + HandCarryKg.Kg()),
            HandCarryKg = HandCarryKg,
            SurfaceName = SurfaceName,
            HourOfDay = Phase,
            Environment = Environment ?? EnvironmentState.TemperateDefault,
            OverrideTerrainMultiplier = OverrideTerrainMultiplier,
            OverrideMaxSpeedMps = OverrideMaxSpeedMps,
        };
        Meter prevElev = _state.LastElevationAslMeters;
        PressureKpa prevPress = _state.LastStationPressureKpa;
        if (Environment is not null)
        {
            _state.LastElevationAslMeters = Environment.ElevationAslMeters;
            _state.LastStationPressureKpa = Environment.StationPressureKpa;
        }
        try
        {
            var (Pace, _, Effort, _) = ResolveMovementPhase(Probe, TerrainFrac, MaxSpeedMps,
                Phase, false, OnHandCarry, OnHandCarry ? ActClass.HandCarry : ActClass.Locomotion);
            return (Pace, Effort);
        }
        finally
        {
            if (Environment is not null)
            {
                _state.LastElevationAslMeters = prevElev;
                _state.LastStationPressureKpa = prevPress;
            }
        }
    }

    private (SpeedMps PaceMps, SpeedMps VertMps, PowerW EffortWatts, PowerW[] WattsPerGroup)
        ResolveMovementPhase(SimInputs Inputs, TerrainMultiplier TerrainFrac, SpeedMps MaxSpeedMps,
            HourOfDay Phase, bool OnLadder, bool OnHandCarry, ActClass ActClassUsed)
    {
        SpeedMps PaceMps = Inputs.SpeedMps;
        SpeedMps PaceVerticalMps = Inputs.SpeedVerticalMps;
        if (Inputs.OverrideMaxSpeedMps.HasValue)
        {
            SpeedMps overrideMaxMps = SpeedMps.Max(SpeedMps.Zero, Inputs.OverrideMaxSpeedMps.Value);
            if (MaxSpeedMps > overrideMaxMps)
                MaxSpeedMps = overrideMaxMps;
        }
        if (PaceMps > MaxSpeedMps) PaceMps = MaxSpeedMps;

        // Apply all continuous speed scalers BEFORE intersecting with power caps so
        // taking min(scaledPace, powerCaps) is always continuous, monotonic, and never
        // double-penalizes power-capped speed.
        if (_state.GlycogenStorePct < Energy.LowGlycogenTaperStartPct)
        {
            Fraction Span = Energy.LowGlycogenTaperStartPct.Percent()
                - Energy.OutOfFuelFloorPct.Percent();
            Fraction T = ((_state.GlycogenStorePct.Percent()
                - Energy.OutOfFuelFloorPct.Percent()) / Span).Limit01();
            Fraction Scale = Energy.OutOfFuelPaceFrac
                + (Fraction.One - Energy.OutOfFuelPaceFrac) * T;
            PaceMps = PaceMps * Scale;
            PaceVerticalMps = PaceVerticalMps * Scale;
        }
        Fraction StrengthScale = _state.StrengthPaceScale();
        if (StrengthScale < Fraction.One)
        {
            PaceMps = PaceMps * StrengthScale;
            PaceVerticalMps = PaceVerticalMps * StrengthScale;
        }
        Fraction VitalPaceScale = _state.Thermal.ThermalPerformanceMultiplier()
            * _state.Hydration.HydrationPerformanceMultiplier();
        if (VitalPaceScale < Fraction.One)
        {
            PaceMps = PaceMps * VitalPaceScale;
            PaceVerticalMps = PaceVerticalMps * VitalPaceScale;
        }

        // Smooth aerobic fuel-ceiling ramp across 35% -> 20% muscle glycogen and smoothly
        // across 40% -> 25% muscle glycogen when liver is depleted (10 g -> 5 g), eliminating
        // any step cliff at 30% or 20%.
        Fraction GlycPct = _state.GlycogenStorePct.Percent();
        Fraction LiverG = _state.Nutrition.LiverGlycogenMassG.Grams();
        Fraction MuscleFuelT = ((GlycPct - Fraction.Of(20.0)) / Fraction.Of(15.0)).Limit01();
        Fraction LiverWeight = ((Fraction.Of(40.0) - GlycPct) / Fraction.Of(15.0)).Limit01();
        Fraction RawLiverT = ((LiverG - Fraction.Of(5.0)) / Fraction.Of(5.0)).Limit01();
        Fraction LiverFuelT = Fraction.One - LiverWeight * (Fraction.One - RawLiverT);
        Fraction FuelT = MuscleFuelT.Min(LiverFuelT);
        PowerW PeakBurstW = _state.EffectiveVo2maxWatts * Fraction.Of(1.65);
        PowerW FuelCapW = FuelT < Fraction.One
            ? _state.EffectiveVo2maxWatts * (Fraction.Of(0.42) + Fraction.Of(1.65 - 0.42) * FuelT)
            : PeakBurstW;
        PowerW WholeBodyCapW = PowerW.Min(FuelCapW, PeakBurstW);

        bool TerrainIncludesLoadSinkage = Inputs.OverrideTerrainMultiplier.HasValue;
        if (!OnLadder && PaceMps > MovingEpsilonMps)
        {
            PowerW GripW = OnHandCarry ? Gait.HandGripWatts(Inputs.HandCarryKg) : PowerW.Zero;
            PowerW LocomotionBudgetW = WholeBodyCapW - GripW;
            SpeedMps CapMps = LocomotionBudgetW > PowerW.Zero
                ? BodyState.PaceForWholeBodyWatts(
                    _state.BodyMassKg, Inputs.LoadKg, Inputs.GradePct, _state.EimdPct,
                    TerrainFrac, LocomotionBudgetW, TerrainIncludesLoadSinkage)
                : SpeedMps.Zero;
            if (PaceMps > CapMps) PaceMps = CapMps;

            // Intersect sustainable CP cap across ALL exhausted groups (subtracting
            // HandGripWatts so total EffortWatts never overshoots CP on hand carries).
            ActClass MoveClass = OnHandCarry ? ActClass.HandCarry : ActClass.Locomotion;
            foreach (MuscleGroup Group in _state.Groups)
            {
                if (!Group.Exhausted) continue;
                PowerW GroupWholeBudgetW = BodyState.WattsAtGroupLimit(
                    Group.Kind, _state.GroupLimitWattsNow(Group.Kind, Phase), MoveClass, Inputs.HandCarryKg) - GripW;
                SpeedMps SustainableMps = GroupWholeBudgetW > PowerW.Zero
                    ? BodyState.PaceForWholeBodyWatts(
                        _state.BodyMassKg, Inputs.LoadKg, Inputs.GradePct, _state.EimdPct,
                        TerrainFrac, GroupWholeBudgetW, TerrainIncludesLoadSinkage)
                    : SpeedMps.Zero;
                if (PaceMps > SustainableMps) PaceMps = SustainableMps;
            }
            if (OnHandCarry)
            {
                // Blend carry pace cap smoothly across tiny hand loads [0, 3 kg] so holding
                // a 0.2 kg item does not abruptly clamp running speed to 2.07 m/s.
                SpeedMps RawCarryMps = _state.CarryPaceCapMps(Inputs.LoadKg,
                    Inputs.GradePct, TerrainFrac, Phase, Inputs.HandCarryKg, TerrainIncludesLoadSinkage);
                Fraction CarryBlend = (Inputs.HandCarryKg.Kg() / Fraction.Of(3.0)).Limit01();
                SpeedMps CarryMps = SpeedMps.Mps(
                    MaxSpeedMps.Mps() * (Fraction.One - CarryBlend)
                    + RawCarryMps.Mps() * CarryBlend);
                if (PaceMps > CarryMps) PaceMps = CarryMps;
            }
        }
        else if (OnLadder && PaceVerticalMps > SpeedMps.Zero)
        {
            PowerW LadderLimitW = WholeBodyCapW;
            foreach (MuscleGroup Group in _state.Groups)
            {
                if (!Group.Exhausted) continue;
                PowerW GroupWholeW = BodyState.WattsAtGroupLimit(
                    Group.Kind, _state.GroupLimitWattsNow(Group.Kind, Phase), ActClass.Locomotion);
                if (GroupWholeW < LadderLimitW) LadderLimitW = GroupWholeW;
            }
            PowerW StandW = PowerW.W(Fraction.Of(1.5) * _state.BodyMassKg.Kg());
            MassKg TotalKg = _state.BodyMassKg + Inputs.LoadKg;
            PowerW AvailClimbW = PowerW.Max(PowerW.Zero, LadderLimitW - StandW);
            Fraction MaxVertMps = (AvailClimbW.W() * Fraction.Of(0.22))
                / (TotalKg.Kg() * Fraction.Of(9.80665)).Max(Fraction.One);
            SpeedMps LadderCapMps = SpeedMps.Mps(MaxVertMps);
            if (PaceVerticalMps > LadderCapMps) PaceVerticalMps = LadderCapMps;
        }

        SpeedMps OutVert = SpeedMps.Zero;
        if (OnLadder)
        {
            OutVert = PaceVerticalMps;
            PaceMps = SpeedMps.Zero;
        }

        PowerW EffortW;
        if (Inputs.Combat)
            EffortW = _state.EffectiveVo2maxWatts * Energy.CombatIntensityFrac;
        else if (OnLadder)
            EffortW = Gait.LadderWatts(_state.BodyMassKg, Inputs.LoadKg, OutVert);
        else
        {
            EffortW = Gait.CostWatts(_state.BodyMassKg, Inputs.LoadKg,
                PaceMps, Inputs.GradePct, Fraction.One, _state.EimdPct, TerrainFrac,
                TerrainIncludesLoadSinkage: TerrainIncludesLoadSinkage);
            if (OnHandCarry)
                EffortW = EffortW + Gait.HandGripWatts(Inputs.HandCarryKg);
        }
        PowerW RestFloorW = _state.Nutrition.BasalWatts(false) < Energy.RestWatts
            ? _state.Nutrition.BasalWatts(false)
            : Energy.RestWatts;
        if (EffortW < RestFloorW)
            EffortW = RestFloorW;

        PowerW[] GroupW = BodyState.SplitWatts(EffortW, ActClassUsed, Inputs.HandCarryKg);
        return (PaceMps, OutVert, EffortW, GroupW);
    }

    private void StepMuscleDamage(SimInputs Inputs, SpeedMps PaceMps,
        WorldHours ElapsedWorldHours, bool ActiveMovement)
    {
        if (ElapsedWorldHours <= WorldHours.Zero) return;
        Fraction Decay = Fraction.One / Energy.EimdTauHours.Hours();
        Fraction Cur = _state.EimdPct.Percent();
        Fraction R0 = Fraction.Zero;
        if (ActiveMovement && Inputs.GradePct < GradePct.Pct(0.0))
        {
            Fraction LoadRatio = Inputs.LoadKg / _state.BodyMassKg;
            R0 = Energy.EccRateFrac * (Fraction.One + Fraction.Of(0.5) * LoadRatio)
                * PaceMps.Mps()
                * Inputs.GradePct.Abs().Percent();
        }
        // Exact analytical solution for dE/dt = R0*(1 - E/200) - Decay*E = R0 - (Decay + R0/200)*E.
        Fraction EffectiveDecay = Decay + R0 / Fraction.Of(200.0);
        Fraction Exp = (-(EffectiveDecay * ElapsedWorldHours.Hours())).Exp();
        Fraction Next = (Cur * Exp + (R0 / EffectiveDecay) * (Fraction.One - Exp))
            .LimitTo(Fraction.Zero, Fraction.Of(100.0));
        _state.EimdPct = EimdPct.Pct(Next);
    }

    private (RateScaleFraction SlowRecoveryGate, NutritionStepResult NutritionResult)
        StepDigestionAndRefuel(SimInputs Inputs, StomachAbsorption Absorbed, PowerW ActiveExerciseWatts,
            PowerW EffortWatts, PowerW ActualShiveringWatts, WorldHours ElapsedWorldHours,
            bool AtRest, bool StandingOnlyCarry, bool AmbientFed,
            RateScaleFraction AmbientFuelScale, PowerW BaseMetabolicWatts, MassG ExogenousCarbUsedG,
            MassG ExoForPlasmaFeedG, MassG RawPlasmaFeedG, MassG RawPlasmaPostG,
            EnergyKcal FeedBurnMuscleKcal, EnergyKcal PostBurnMuscleKcal)
    {
        if (Inputs.Sleeping)
        {
            Fraction RemainingHours = _state.WalkedHoursSinceSleep.Hours()
                - Fraction.Of(2.0) * ElapsedWorldHours.Hours();
            _state.WalkedHoursSinceSleep = RemainingHours > Fraction.Zero
                ? WorldHours.Hours(RemainingHours)
                : WorldHours.Zero;
        }

        EnergyKcal FeedRefillKcal = EnergyKcal.Zero;
        EnergyKcal PostRefillKcal = EnergyKcal.Zero;
        EnergyKcal CarbFundedMuscleRefillKcal = EnergyKcal.Zero;
        MassG MuscleProtGngUsedG = MassG.Zero;
        bool CanRefuelMuscle = (Inputs.Sleeping || AtRest)
            && ActualShiveringWatts < PowerW.W(Fraction.Of(30.0));

        if (AmbientFed)
        {
            if (CanRefuelMuscle)
            {
                GlycogenPct BeforeRefuel = _state.GlycogenStorePct;
                _state.Glycogen.Refuel(Inputs.Sleeping, AtRest,
                    AmbientFuelScale, ElapsedWorldHours);
                Fraction GainPct = (_state.GlycogenStorePct.Percent() - BeforeRefuel.Percent())
                    .Max(Fraction.Zero);
                CarbFundedMuscleRefillKcal = EnergyKcal.Kcal(
                    GainPct / Fraction.Of(100.0)
                    * Energy.GlycogenStoreMassG.Grams()
                    * Fraction.Of(Energy.ChoKcalPerG));
                FeedRefillKcal = CarbFundedMuscleRefillKcal;
            }
        }
        else if (CanRefuelMuscle)
        {
            // Real-food mode: dietary CHO refuels muscle glycogen over AbsorbedDurationHours,
            // dietary protein GNG restores up to 75%, and fasted Cori/GNG (~0.7%/h up to 35%;
            // Casey 2000) prevents permanent bonk lockout (step-size invariant, zero trace cliff).
            EnergyKcal RemAbsCarbKcal = EnergyKcal.Kcal(
                (Absorbed.CarbKcal.Kcal() - ExogenousCarbUsedG.Grams() * Fraction.Of(Energy.ChoKcalPerG))
                    .Max(Fraction.Zero));
            var (FeedK, PostK, CarbFundedKcal, ProtGngG) = _state.Glycogen.RefuelFromAvailableCarbs(
                Inputs.Sleeping, AtRest,
                RemAbsCarbKcal,
                FastedCoriAllowed: true,
                Absorbed.AbsorbedDurationHours,
                ElapsedWorldHours,
                Absorbed.ProteinKcal);
            FeedRefillKcal = FeedK;
            PostRefillKcal = PostK;
            CarbFundedMuscleRefillKcal = CarbFundedKcal;
            MuscleProtGngUsedG = ProtGngG;
        }

        EnergyKcal FeedMuscleNetKcal = FeedRefillKcal - FeedBurnMuscleKcal;
        EnergyKcal PostMuscleNetKcal = PostRefillKcal - PostBurnMuscleKcal;

        // Only moderate-to-hard exertion (> 35% VO2max) blocks net hepatic glycogen synthesis;
        // light walking (<= 35% VO2max) caps hepatic synthesis at 4.0 g/h vs 10.0 g/h at rest.
        bool ActivelyExercising = !AtRest && !Inputs.Sleeping
            && EffortWatts > _state.EffectiveVo2maxWatts * Fraction.Of(0.35);
        bool LightWalking = !AtRest && !Inputs.Sleeping && !ActivelyExercising;
        // When ActiveBurnWatts excludes basal brain glucose (resting shivering or net standing carry),
        // add basal brain glucose explicitly in the liver ODE.
        bool AddBasalBrainToPlasma = (ActiveExerciseWatts <= PowerW.Zero && ActualShiveringWatts > PowerW.Zero)
            || StandingOnlyCarry;
        NutritionStepResult NutritionResult = _state.Nutrition.StepBalance(
            Absorbed,
            BaseMetabolicWatts,
            FeedMuscleNetKcal,
            PostMuscleNetKcal,
            CarbFundedMuscleRefillKcal,
            ExogenousCarbUsedG,
            ExoForPlasmaFeedG,
            RawPlasmaFeedG,
            RawPlasmaPostG,
            MuscleProtGngUsedG,
            ActivelyExercising,
            AmbientFed,
            ElapsedWorldHours,
            AddBasalBrainToPlasma,
            LightWalking);

        // Continuous energy availability for structural slow-pool (42 h) repair:
        // never drops to 0.0 just because the stomach emptied overnight (floored at 0.35).
        EnergyKcal AbsTot = Absorbed.CarbKcal + Absorbed.ProteinKcal + Absorbed.FatKcal;
        Fraction SlowGate = AmbientFed
            ? Fraction.Of(0.35) + Fraction.Of(0.65) * AmbientFuelScale.Fraction()
            : (AbsTot > EnergyKcal.Zero || _state.Nutrition.FoodOnBoardKcal > EnergyKcal.Zero)
                ? Fraction.One
                : (Fraction.Of(0.35)
                    + Fraction.Of(0.50) * _state.GlycogenStorePct.Fraction()
                    + Fraction.Of(0.15) * (_state.Nutrition.LiverGlycogenPct / Fraction.Of(100.0)))
                    .LimitTo(Fraction.Of(0.35), Fraction.One);
        return (RateScaleFraction.Fraction(SlowGate), NutritionResult);
    }

    private void StepStrength(SimInputs Inputs, PowerW EffortWatts,
        SpeedMps CreditedSpeedMps, ActClass ActClassUsed, bool ActuallyWalking,
        bool AllowDemand, bool OnHandCarry,
        RateScaleFraction SlowRecoveryGate, WorldHours ElapsedWorldHours)
    {
        DemandPct DemandAskedPct = AllowDemand ? Inputs.DemandPct : DemandPct.Zero;
        PowerW[] WattsPerGroupNow = EffortWatts > PowerW.Zero
            ? BodyState.SplitWatts(EffortWatts, ActClassUsed, Inputs.HandCarryKg)
            : new PowerW[3];
        GroupKind CarryingGroup = ActClassUsed switch
        {
            ActClass.HandCarry => GroupKind.Arms,
            ActClass.Fight => GroupKind.Arms,
            _ => GroupKind.Legs,
        };
        // Smooth transition between standing isometric hold (0 m/s) and walking carry (>= 0.20 m/s)
        // using ACTUAL credited speed — eliminating sharp cliffs and phantom leg drain when capped.
        Fraction CarryMoveBlend = OnHandCarry
            ? (CreditedSpeedMps.Mps() / Fraction.Of(0.20)).Limit01()
            : Fraction.One;

        foreach (GroupKind Group in BodyState.AllGroups)
        {
            DemandPct GroupDemandPct;
            Fraction IsometricFrac = Fraction.Zero;
            if (OnHandCarry && Inputs.DemandPerGroupPct is { } CarryPerGroup)
            {
                if (Group == GroupKind.Legs)
                {
                    GroupDemandPct = DemandPct.Pct(CarryPerGroup.Legs.Percent() * CarryMoveBlend);
                }
                else if (Group == GroupKind.Arms)
                {
                    Fraction IsoArm = Demand.Of(ActKind.OneHandCarry, GroupKind.Arms, Inputs.GradePct, Inputs.HandCarryKg)
                        .Percent();
                    Fraction MoveArm = CarryPerGroup.Arms > DemandPct.Zero
                        ? CarryPerGroup.Arms.Percent()
                        : IsoArm * Fraction.Of(Energy.GaitCycleFrac);
                    GroupDemandPct = DemandPct.Pct(
                        IsoArm * (Fraction.One - CarryMoveBlend) + MoveArm * CarryMoveBlend);
                    IsometricFrac = Fraction.One - CarryMoveBlend;
                }
                else
                {
                    GroupDemandPct = CarryPerGroup.Back;
                }
            }
            else if (!AllowDemand)
            {
                // Sleeping zeroes all active demands; awake pace-capped-to-zero movement zeroes
                // leg/arm demand while preserving standing pack load on the back.
                GroupDemandPct = (!Inputs.Sleeping && Group == GroupKind.Back && Inputs.LoadKg > LoadKg.Zero
                    && Inputs.DemandPerGroupPct is { } CappedPerGroup)
                    ? CappedPerGroup.Back
                    : DemandPct.Zero;
            }
            else if (Inputs.DemandPerGroupPct is { } PerGroup)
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
            PctPerHour MinRatePerHour = (Group == GroupKind.Legs && ActuallyWalking)
                ? Energy.DayStrengthLossPctPerHour
                : PctPerHour.Zero;
            _state.GroupFor(Group).StepStrength(GroupDemandPct, ElapsedWorldHours,
                SlowRecoveryGate, MinRatePerHour, IsometricFrac);
        }
    }

    /// <summary>Eases every reserve tank down toward its post-burn ceiling (total drop
    /// capped at <= 0.1%/s across the tick so split movement phases never double-ease).</summary>
    private ReserveTankPct[] EaseReservesToCeiling(ReserveTankPct[] StartReservesPct,
        WorldHours ElapsedWorldHours)
    {
        var ReservePerGroupPct = new ReserveTankPct[3];
        Fraction MaxDrop = Fraction.Of(0.1) * ElapsedWorldHours.Hours() * Fraction.Of(3600.0);
        foreach (MuscleGroup Group in _state.Groups)
        {
            ReserveTankPct CeilingNowPct = _state.CeilingPct(Group.Kind);
            if (Group.ReservePct > CeilingNowPct)
            {
                Group.RefillFastPct = ReserveTankPct.Zero;
                Group.RefillSlowPct = ReserveTankPct.Zero;
                Fraction FloorPct = (StartReservesPct[(int)Group.Kind].Percent() - MaxDrop)
                    .Max(CeilingNowPct.Percent());
                if (Group.ReservePct.Percent() > FloorPct)
                    Group.ReservePct = ReserveTankPct.FromArithmetic(FloorPct);
            }
            ReservePerGroupPct[(int)Group.Kind] = Group.ReservePct;
        }
        return ReservePerGroupPct;
    }

    private ReserveTankPct[] StepReserveRefill(bool Sleeping, bool[] DrainedBy,
        PowerW[] WattsPerGroup, HourOfDay Phase, WorldHours ElapsedWorldHours)
    {
        var ReservePerGroupPct = new ReserveTankPct[3];
        foreach (MuscleGroup Group in _state.Groups)
        {
            ReserveTankPct CeilingNowPct = _state.CeilingPct(Group.Kind);
            PowerW LineW = PowerW.Max(PowerW.W(Fraction.One), _state.GroupLimitWattsNow(Group.Kind, Phase));
            PowerW UsedW = WattsPerGroup[(int)Group.Kind];
            // Sub-CP recovery margin (Skiba 2012) with 1e-6 deadband at CP so finite-precision
            // pace bisection never nudges ReservePct above 2.0000000005% to cause bang-bang chatter.
            Fraction RawMargin = (LineW - UsedW) / LineW;
            Fraction Margin = RawMargin <= Fraction.Of(1e-6) ? Fraction.Zero : RawMargin.Limit01();
            Group.StepReserve(CeilingNowPct, Sleeping,
                DrainedBy[(int)Group.Kind], Margin, ElapsedWorldHours);
            ReservePerGroupPct[(int)Group.Kind] = Group.ReservePct;
        }
        return ReservePerGroupPct;
    }

    /// <summary>Predicts how long until the body crosses its next internal
    /// threshold (out-of-fuel floor or any group's exhaustion floor) at the
    /// given effort and phase, so World does not duplicate body rate math.</summary>
    internal WorldSeconds NextThresholdInSeconds(SpeedMps PaceMps,
        PowerW EffortWatts, bool Carrying, HourOfDay Phase, LoadKg HandCarryKg = default)
    {
        WorldSeconds Smallest = WorldSeconds.Seconds(double.PositiveInfinity);
        WorldSeconds Margin = WorldSeconds.Seconds(1e-5);
        bool OutOfFuel = _state.IsOutOfFuel;
        if (!OutOfFuel && PaceMps > SpeedMps.Zero)
        {
            PctPerHour BurnRate = _state.Glycogen.BurnPerHour(EffortWatts, _state.EffectiveVo2maxWatts);
            if (BurnRate > PctPerHour.Zero)
            {
                GlycogenPct FloorPct = _state.Nutrition.LiverGlycogenMassG <= MassG.G(5.0)
                    ? GlycogenPct.Pct(30.0) : Energy.OutOfFuelFloorPct;
                GlycogenPct Gap = _state.GlycogenStorePct - FloorPct;
                if (Gap > GlycogenPct.Zero)
                    Smallest = WorldSeconds.Min(Smallest,
                        (Gap / BurnRate).ToWorldSeconds() + Margin);
            }
        }

        ActClass Class = Carrying ? ActClass.HandCarry : ActClass.Locomotion;
        PowerW[] Watts = Carrying && HandCarryKg > LoadKg.Zero
            ? BodyState.SplitWatts(EffortWatts, Class, HandCarryKg)
            : BodyState.SplitWatts(EffortWatts, Class);
        foreach (MuscleGroup Group in _state.Groups)
        {
            if (Group.Exhausted) continue;
            PowerW Line = _state.GroupLimitWattsNow(Group.Kind, Phase);
            PowerW Surplus = Watts[(int)Group.Kind] - Line;
            if (Surplus <= PowerW.Zero) continue;
            PctPerHour Rate = Group.ReserveDrainPerHour(Surplus);
            if (Rate <= PctPerHour.Zero) continue;
            ReserveTankPct Gap = Group.ReservePct - Energy.ExhaustionEntryPct;
            if (Gap <= ReserveTankPct.Zero) continue;
            Smallest = WorldSeconds.Min(Smallest,
                (Gap / Rate).ToWorldSeconds() + Margin);
        }
        return Smallest;
    }
}

/// <summary>What a Perform call produced: performed or refused. A
/// refused attempt carries the plain-words refusal reason; a performed
/// act carries the credited pace after the caps and the tick's own
/// read.</summary>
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
/// carry figure, the capability line, and thermal, hydration, cardio, and vital
/// status readouts.</summary>
public sealed record BodyStatus(
    string LegsFelt,
    string ArmsFelt,
    string BackFelt,
    string? Hunger,
    bool OutOfFuel,
    string Flags,
    LoadKg HeaviestOneHandCarryKg,
    string Capability,
    string? ThermalFelt = null,
    string? HydrationFelt = null,
    string? CardioFelt = null,
    VitalStatus VitalStatus = VitalStatus.Normal,
    string VitalWarning = "");

/// <summary>One tick's inputs to the energy system.</summary>
internal sealed class SimInputs
{
    public SpeedMps SpeedMps { get; set; } = SpeedMps.Zero;
    public GradePct GradePct { get; set; } = GradePct.Pct(0.0);
    public LoadKg LoadKg { get; set; } = LoadKg.Zero;
    public FoodFraction FoodFrac { get; set; } = FoodFraction.Full;
    public bool AmbientHydration { get; set; } = true;
    public EnvironmentState Environment { get; set; } = EnvironmentState.TemperateDefault;
    public TerrainMultiplier? OverrideTerrainMultiplier { get; set; } = null;
    public SpeedMps? OverrideMaxSpeedMps { get; set; } = null;
    public bool Sleeping { get; set; } = false;
    public bool Combat { get; set; } = false;
    public string SurfaceName { get; set; } = "grass";
    public SpeedMps SpeedVerticalMps { get; set; } = SpeedMps.Zero;
    /// <summary>The mass carried in one hand. Above zero it names the act:
    /// the movement is a hand carry, whose watts split by the hand-carry
    /// allocation and whose credited pace is capped by the carry's own
    /// solve. Zero means no hand load.</summary>
    public LoadKg HandCarryKg { get; set; } = LoadKg.Zero;
    /// <summary>The in-world hour (circadian phase). Null means the
    /// circadian-neutral hour, factor exactly 1.0.</summary>
    public HourOfDay? HourOfDay { get; set; } = null;
    /// <summary>The force demand of the act being performed, as a percent
    /// of fresh max. With <see cref="DemandPerGroupPct"/> unset, one figure
    /// is spread across the groups by their share of the watts; with it
    /// set, each group drains its own act's demand.</summary>
    public DemandPct DemandPct { get; set; } = DemandPct.Zero;

    /// <summary>Per-group force demands, for an act that drains more than one
    /// group at once. Null leaves <see cref="DemandPct"/> spread by watts.</summary>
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
