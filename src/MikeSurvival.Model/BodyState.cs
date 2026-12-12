namespace MikeSurvival.Model;

/// <summary>The body's state, persisted per character and integrating on the
/// world clock. Holds the three muscle groups, the shared fuel store
/// (<see cref="GlycogenStore"/>), the damage, the whole-body aggregates and
/// the coupling penalty; the clone and the save restore exactly at load.
/// The tick's cross-group orchestration runs on <see cref="Body"/>, which
/// steps one BodyState; the projections (the per-group refill caps,
/// critical power, the groups' lines, the usable reserve, act refusal, the
/// capability report) and the cross-group solves (the watt split, the pace
/// and effort answers, the fuel gate) read the state at the moment of
/// asking and store nothing.
///
/// Every read and write on the state is internal, reachable by the
/// instrument tier through InternalsVisibleTo. The shell's public API is
/// <see cref="Body"/>. The persisted dictionary and its restore stay
/// public: a save is data, and the shell owns saving.</summary>
public sealed class BodyState
{
    private const int GroupCount = 3;

    /// <summary>The body's groups, each first-class: it owns its per-group
    /// state and the intra-group transitions over it.</summary>
    internal MuscleGroup Legs { get; }
    internal MuscleGroup Arms { get; }
    internal MuscleGroup Back { get; }

    /// <summary>The shared fuel store. It owns the store percent and the
    /// burn and refuel transitions; the body calls them in the tick's
    /// fixed order.</summary>
    internal GlycogenStore Glycogen { get; } = new();

    /// <summary>Macro-aware stomach digestion, liver glycogen, fat, and lean mass.</summary>
    internal NutritionStore Nutrition { get; } = new();

    /// <summary>Current clothing insulation, wind/water resistance, and wetness.</summary>
    public ClothingState Clothing { get; } = new();

    /// <summary>Two-node core and skin thermoregulation state.</summary>
    internal ThermalState Thermal { get; } = new();

    /// <summary>Total body water, exchangeable sodium, and gut fluid state.</summary>
    internal HydrationState Hydration { get; } = new();

    /// <summary>Heart rate, breathing rate, and tunnel vision state.</summary>
    internal CardioState Cardio { get; } = new();

    /// <summary>The three groups, for iteration.</summary>
    internal System.Collections.Generic.IReadOnlyList<MuscleGroup> Groups { get; }

    public BodyState()
    {
        Legs = new MuscleGroup(GroupKind.Legs);
        Arms = new MuscleGroup(GroupKind.Arms);
        Back = new MuscleGroup(GroupKind.Back);
        Groups = new System.Collections.ObjectModel.ReadOnlyCollection<MuscleGroup>(
            new[] { Legs, Arms, Back });
    }

    /// <summary>The group object a group kind names.</summary>
    internal MuscleGroup GroupFor(GroupKind Group) => Group switch
    {
        GroupKind.Arms => Arms,
        GroupKind.Back => Back,
        _ => Legs,
    };

    private static readonly GroupKind[] UpperBodyGroups =
    {
        GroupKind.Arms,
        GroupKind.Back,
    };

    /// <summary>The three groups, for iteration. Enum.GetValues has no
    /// generic overload on the netstandard2.1 surface, so this list is
    /// hard-coded.</summary>
    public static readonly GroupKind[] AllGroups =
    {
        GroupKind.Legs,
        GroupKind.Arms,
        GroupKind.Back,
    };

    // --- per-group reads and construct-time writes, through the groups

    internal ReserveTankPct ReservePctOf(GroupKind Group) => GroupFor(Group).ReservePct;
    internal void SetReservePct(GroupKind Group, ReserveTankPct ValuePct)
        => GroupFor(Group).ReservePct = ValuePct;
    internal ReserveTankPct ReserveRefillFastPctOf(GroupKind Group)
        => GroupFor(Group).RefillFastPct;
    internal void SetReserveRefillFastPct(GroupKind Group, ReserveTankPct ValuePct)
        => GroupFor(Group).RefillFastPct = ValuePct;
    internal ReserveTankPct ReserveRefillSlowPctOf(GroupKind Group)
        => GroupFor(Group).RefillSlowPct;
    internal void SetReserveRefillSlowPct(GroupKind Group, ReserveTankPct ValuePct)
        => GroupFor(Group).RefillSlowPct = ValuePct;

    internal ReserveTankPct ReserveLegsPct
    {
        get => Legs.ReservePct;
        set => Legs.ReservePct = value;
    }
    internal ReserveTankPct ReserveArmsPct
    {
        get => Arms.ReservePct;
        set => Arms.ReservePct = value;
    }
    internal ReserveTankPct ReserveBackPct
    {
        get => Back.ReservePct;
        set => Back.ReservePct = value;
    }

    internal ReserveTankPct ReserveRefillFastLegsPct
    {
        get => Legs.RefillFastPct;
        set => Legs.RefillFastPct = value;
    }
    internal ReserveTankPct ReserveRefillSlowLegsPct
    {
        get => Legs.RefillSlowPct;
        set => Legs.RefillSlowPct = value;
    }
    internal ReserveTankPct ReserveRefillFastArmsPct
    {
        get => Arms.RefillFastPct;
        set => Arms.RefillFastPct = value;
    }
    internal ReserveTankPct ReserveRefillSlowArmsPct
    {
        get => Arms.RefillSlowPct;
        set => Arms.RefillSlowPct = value;
    }
    internal ReserveTankPct ReserveRefillFastBackPct
    {
        get => Back.RefillFastPct;
        set => Back.RefillFastPct = value;
    }
    internal ReserveTankPct ReserveRefillSlowBackPct
    {
        get => Back.RefillSlowPct;
        set => Back.RefillSlowPct = value;
    }

    /// <summary>The three tanks as one figure: their mean. Writing it sets all
    /// three, which is what a caller that thinks in one reserve wants.</summary>
    internal ReserveTankPct ReservePct
    {
        get
        {
            Fraction SumPct = Legs.ReservePct.Percent() + Arms.ReservePct.Percent()
                + Back.ReservePct.Percent();
            return ReserveTankPct.Pct(SumPct / Fraction.Of(GroupCount));
        }
        set
        {
            for (int i = 0; i < GroupCount; i++) Groups[i].ReservePct = value;
        }
    }

    // --- per-group exhaustion

    /// <summary>Exhaustion is computed off each group's tank — see
    /// <see cref="MuscleGroup.Exhausted"/>. There is no flag to set.</summary>
    internal bool ExhaustedOf(GroupKind Group) => GroupFor(Group).Exhausted;

    internal bool Exhausted
    {
        get => Legs.Exhausted || Arms.Exhausted || Back.Exhausted;
    }

    // --- strength, per group: three recovery pools each

    /// <summary>The deficit in one pool, in points.</summary>
    internal PctPoints StrengthPoolPctOf(GroupKind Group, StrengthPool Pool)
        => GroupFor(Group).StrengthPoolPct(Pool);

    internal void SetStrengthPoolPct(GroupKind Group, StrengthPool Pool,
        PctPoints ValuePct)
        => GroupFor(Group).WriteStrengthPoolPct(Pool, ValuePct);

    /// <summary>What the group can do right now: fresh max less the sum of its
    /// three pools.</summary>
    internal StrengthPct StrengthPctOf(GroupKind Group)
        => GroupFor(Group).StrengthPct;

    /// <summary>Puts the group at a given strength by writing the whole deficit
    /// into the mid pool, leaving the other two alone. Used to construct a
    /// state, not to integrate one.</summary>
    internal void StrengthPctOf(GroupKind Group, StrengthPct ValuePct)
        => GroupFor(Group).SetStrengthPct(ValuePct);

    internal StrengthPct StrengthLevelLegsPct
    {
        get => Legs.StrengthPct;
        set => Legs.SetStrengthPct(value);
    }
    internal StrengthPct StrengthLevelArmsPct
    {
        get => Arms.StrengthPct;
        set => Arms.SetStrengthPct(value);
    }
    internal StrengthPct StrengthLevelBackPct
    {
        get => Back.StrengthPct;
        set => Back.SetStrengthPct(value);
    }

    // --- cross-group coupling

    internal bool CouplingArmedOf(GroupKind Group) => GroupFor(Group).CouplingArmed;
    internal WorldMinutes CouplingTimerMinOf(GroupKind Group)
        => GroupFor(Group).CouplingTimerMin;

    /// <summary>How much this group's usable reserve is cut by the others
    /// being drained: largest active penalty first, half again for each further
    /// drained group (enum-order independent), capped at 60%.</summary>
    internal CapacityFraction CouplingPenaltyFraction(GroupKind Group)
    {
        Fraction first = Fraction.Zero;
        Fraction second = Fraction.Zero;
        Fraction basePen = Energy.CouplingPenaltyFraction.Fraction();
        foreach (GroupKind Other in BodyState.AllGroups)
        {
            if (Other == Group) continue;
            bool Active = GroupFor(Other).IsCouplingDrained
                || (GroupFor(Other).CouplingArmed
                    && GroupFor(Other).CouplingTimerMin > WorldMinutes.Zero);
            if (!Active) continue;
            Fraction pen = basePen * Energy.CouplingMassFrac[Other];
            if (pen >= first) { second = first; first = pen; }
            else if (pen > second) { second = pen; }
        }
        Fraction total = first + Energy.CouplingAdditionalFrac * second;
        Fraction maxPen = Energy.CouplingPenaltyMaxFrac.Fraction();
        return CapacityFraction.Fraction(total.Min(maxPen));
    }
    /// <summary>Sets a group's coupling: whether its penalty is armed, and
    /// how much of the 15-minute countdown is left.</summary>
    internal void SetCoupling(GroupKind Group, bool Armed, WorldMinutes RemainingMin)
        => GroupFor(Group).SetCoupling(Armed, RemainingMin);

    /// <summary>What the group's tank can actually be used for right now: the
    /// tank less the coupling penalty. The tank itself is not touched.</summary>
    internal ReserveTankPct UsableReservePct(GroupKind Group)
    {
        Fraction CouplingDiscountFrac = Fraction.One
            - CouplingPenaltyFraction(Group).Fraction();
        return ReserveTankPct.Pct(GroupFor(Group).ReservePct.Percent()
            * CouplingDiscountFrac);
    }

    // --- the body's cross-group solves

    /// <summary>An act's metabolic watts split across the three groups by its
    /// activity type. The shares always add back to the whole effort.</summary>
    internal static PowerW[] SplitWatts(PowerW WattsTotal, ActClass ActClass)
    {
        var (LegsFrac, ArmsFrac, BackFrac) = Energy.AllocationFrac[ActClass];
        return new[]
        {
            PowerW.W(WattsTotal.W() * LegsFrac),
            PowerW.W(WattsTotal.W() * ArmsFrac),
            PowerW.W(WattsTotal.W() * BackFrac),
        };
    }

    /// <summary>Watts the whole body can move at before the given group's
    /// own sustainable limit is reached, for an act of the named class: the
    /// group's share of the effort is compared against its line.</summary>
    internal static PowerW WattsAtGroupLimit(GroupKind Group, PowerW TargetWatts,
        ActClass ActClassUsed = ActClass.Locomotion)
    {
        var (LegsFrac, ArmsFrac, BackFrac) = Energy.AllocationFrac[ActClassUsed];
        Fraction ShareFrac = Group switch
        {
            GroupKind.Legs => LegsFrac,
            GroupKind.Arms => ArmsFrac,
            _ => BackFrac,
        };
        return PowerW.W(TargetWatts.W() / ShareFrac);
    }

    /// <summary>Smoothly blends metabolic watt allocation from pure Locomotion (85/5/10)
    /// to full HandCarry (55/20/25) across HandCarryKg in [0, 5 kg], eliminating any
    /// discontinuous sprint or Back-exhaustion jump at 1e-6 kg.</summary>
    internal static (Fraction LegsFrac, Fraction ArmsFrac, Fraction BackFrac)
        HandCarryAllocationFrac(LoadKg HandCarryKg)
    {
        Fraction T = (HandCarryKg.Kg() / Fraction.Of(5.0)).Limit01();
        var Loc = Energy.AllocationFrac[ActClass.Locomotion];
        var Carry = Energy.AllocationFrac[ActClass.HandCarry];
        return (
            Loc.Legs + (Carry.Legs - Loc.Legs) * T,
            Loc.Arms + (Carry.Arms - Loc.Arms) * T,
            Loc.Back + (Carry.Back - Loc.Back) * T);
    }

    internal static PowerW[] SplitWatts(PowerW WattsTotal, ActClass ActClass, LoadKg HandCarryKg)
    {
        if (ActClass != ActClass.HandCarry || HandCarryKg >= LoadKg.From(Kilogram.Create(5.0)))
            return SplitWatts(WattsTotal, ActClass);
        var (L, A, B) = HandCarryAllocationFrac(HandCarryKg);
        return new[]
        {
            PowerW.W(WattsTotal.W() * L),
            PowerW.W(WattsTotal.W() * A),
            PowerW.W(WattsTotal.W() * B),
        };
    }

    internal static PowerW WattsAtGroupLimit(GroupKind Group, PowerW TargetWatts,
        ActClass ActClassUsed, LoadKg HandCarryKg)
    {
        if (ActClassUsed != ActClass.HandCarry || HandCarryKg >= LoadKg.From(Kilogram.Create(5.0)))
            return WattsAtGroupLimit(Group, TargetWatts, ActClassUsed);
        var (L, A, B) = HandCarryAllocationFrac(HandCarryKg);
        Fraction ShareFrac = Group switch
        {
            GroupKind.Legs => L,
            GroupKind.Arms => A,
            _ => B,
        };
        return PowerW.W(TargetWatts.W() / ShareFrac);
    }

    /// <summary>Fastest speed whose used watts stay at or under the
    /// critical power target, solved against the named group's line through
    /// the named act class's allocation, by bisection.</summary>
    internal static SpeedMps SustainablePaceMps(MassKg BodyMassKg, LoadKg LoadKg, GradePct GradePct,
        EimdPct EimdPct, TerrainMultiplier TerrainFrac, PowerW LimitWatts,
        GroupKind Group = GroupKind.Legs,
        ActClass ActClassUsed = ActClass.Locomotion)
    {
        PowerW WattsAtLine = WattsAtGroupLimit(Group, LimitWatts, ActClassUsed);
        return PaceForWholeBodyWatts(BodyMassKg, LoadKg, GradePct, EimdPct, TerrainFrac, WattsAtLine);
    }

    internal static SpeedMps SustainablePaceMps(LoadKg LoadKg, GradePct GradePct,
        EimdPct EimdPct, TerrainMultiplier TerrainFrac, PowerW LimitWatts,
        GroupKind Group = GroupKind.Legs,
        ActClass ActClassUsed = ActClass.Locomotion)
        => SustainablePaceMps(Energy.MassKg, LoadKg, GradePct, EimdPct, TerrainFrac,
            LimitWatts, Group, ActClassUsed);

    internal static SpeedMps PaceForWholeBodyWatts(MassKg BodyMassKg, LoadKg LoadKg,
        GradePct GradePct, EimdPct EimdPct, TerrainMultiplier TerrainFrac, PowerW WholeBodyLimitWatts,
        bool TerrainIncludesLoadSinkage = false)
    {
        SpeedMps HighMps = SpeedMps.Mps(Fraction.Of(6.0));
        if (Gait.UsedWatts(BodyMassKg, LoadKg, HighMps, GradePct, EimdPct, TerrainFrac, TerrainIncludesLoadSinkage) <= WholeBodyLimitWatts)
            return HighMps;
        SpeedMps LowMps = SpeedMps.Zero;
        for (int i = 0; i < 58; i++)
        {
            SpeedMps MidMps = SpeedMps.Mps((LowMps.Mps() + HighMps.Mps()) / Fraction.Of(2.0));
            if (Gait.UsedWatts(BodyMassKg, LoadKg, MidMps, GradePct, EimdPct, TerrainFrac, TerrainIncludesLoadSinkage) <= WholeBodyLimitWatts)
                LowMps = MidMps;
            else
                HighMps = MidMps;
        }
        return LowMps;
    }

    internal static (TerrainMultiplier TerrainFrac, SpeedMps MaxMps) LookupSurface(string SurfaceName)
        => Energy.Surfaces.TryGetValue(SurfaceName, out var Surface)
            ? Surface
            : (TerrainMultiplier.Fraction(Fraction.One), SpeedMps.Mps(Fraction.Of(6.0)));

    internal Fraction StrengthPaceScale()
    {
        if (StrengthLevelLegsPct >= Energy.StrengthPaceTaperStartPct)
            return Fraction.One;
        Fraction Deficit = (Energy.StrengthPaceTaperStartPct.Percent()
            - StrengthLevelLegsPct.Percent())
            / Energy.StrengthPaceTaperStartPct.Percent();
        return (Fraction.One
            - Fraction.Of(0.55) * Deficit.Pow(Fraction.Of(1.4)))
            .LimitTo(Fraction.Of(0.45), Fraction.One);
    }

    /// <summary>The metabolic rate IS the effort: locomotion reads the
    /// two-curve model, ladder climbing the published ladder rate, and no
    /// displacement the rest floor.</summary>
    internal static PowerW EffortWatts(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, TerrainMultiplier TerrainFrac, EimdPct EimdPct,
        SpeedMps SpeedVerticalMps = default)
    {
        if (SpeedVerticalMps > SpeedMps.Mps(Fraction.Of(0.05)))
        {
            PowerW LadderWatts = Gait.LadderWatts(MassKg, LoadKg, SpeedVerticalMps);
            return LadderWatts < Energy.RestWatts ? Energy.RestWatts : LadderWatts;
        }
        if (SpeedMps <= SpeedMps.Mps(Fraction.Of(1e-6)))
            return Energy.RestWatts;
        PowerW UsedWatts = Gait.CostWatts(MassKg, LoadKg, SpeedMps, GradePct,
            Fraction.One, EimdPct, TerrainFrac);
        return UsedWatts < Energy.RestWatts ? Energy.RestWatts : UsedWatts;
    }

    /// <summary>The metabolic effort an act drains, from the inputs that
    /// drive it: the two-curve locomotion model for anything moved on foot,
    /// the published ladder rate for a climb, and the combat intensity for
    /// a fight.</summary>
    internal static PowerW EffortWattsFor(ActKind Act, SimInputs Inp, BodyState State)
    {
        if (Act == ActKind.LadderClimb || Inp.SpeedVerticalMps > SpeedMps.Mps(Fraction.Of(0.05)))
            return Gait.LadderWatts(State.BodyMassKg, Inp.LoadKg, Inp.SpeedVerticalMps);
        if (Act == ActKind.Fight || Inp.Combat)
            return State.EffectiveVo2maxWatts * Energy.CombatIntensityFrac;
        (TerrainMultiplier TerrainFrac, SpeedMps MaxMps) = LookupSurface(Inp.SurfaceName);
        SpeedMps SpeedNowMps = Inp.SpeedMps;
        if (SpeedNowMps > MaxMps) SpeedNowMps = MaxMps;
        PowerW Watts = Gait.CostWatts(State.BodyMassKg, Inp.LoadKg, SpeedNowMps,
            Inp.GradePct, Fraction.One, State.EimdPct, TerrainFrac);
        if (Inp.HandCarryKg > LoadKg.Zero)
            Watts = Watts + Gait.HandGripWatts(Inp.HandCarryKg);
        return Watts < Energy.RestWatts ? Energy.RestWatts : Watts;
    }

    /// <summary>Food availability scales the refuel continuously: zero at
    /// or below the starvation floor, rising linearly to full at full
    /// availability. [D] The measured resynthesis rates are fed-state band
    /// rates and need eaten carbohydrate, so partial feeding scales the
    /// band down proportionally.</summary>
    internal static RateScaleFraction FuelFactor(FoodFraction FoodFraction)
        => FoodFraction > Energy.FuelMinFraction
            ? RateScaleFraction.Fraction((FoodFraction.Fraction() - Energy.FuelMinFraction.Fraction())
                / (Fraction.One - Energy.FuelMinFraction.Fraction()))
            : RateScaleFraction.Zero;

    // --- the projections, read at the moment of asking; the instrument
    // tier's reads, internal to the assembly — the shell asks Body instead.

    /// <summary>Whether all bearing groups for a named act can meet its reference
    /// force demand (consistent with <see cref="Body"/> initiation refusals,
    /// including cold-hands dexterity on one-hand carries).</summary>
    internal bool CanPerformAct(ActKind Act)
    {
        return Act switch
        {
            ActKind.OneHandCarry => CanPerformRawDemandPct(
                GroupKind.Arms, Demand.RawPercentFor(ActKind.OneHandCarry, GroupKind.Arms),
                Thermal.ColdGripMultiplier()),
            ActKind.LoadedMarch => CanPerformRawDemandPct(
                    GroupKind.Legs, Demand.RawPercentFor(ActKind.LoadedMarch, GroupKind.Legs))
                && CanPerformRawDemandPct(
                    GroupKind.Back, Demand.RawPercentFor(ActKind.LoadedMarch, GroupKind.Back)),
            ActKind.LadderClimb => CanPerformRawDemandPct(
                    GroupKind.Arms, Demand.RawPercentFor(ActKind.LadderClimb, GroupKind.Arms),
                    Thermal.ColdGripMultiplier())
                && CanPerformRawDemandPct(
                    GroupKind.Legs, Demand.RawPercentFor(ActKind.LadderClimb, GroupKind.Legs)),
            ActKind.FarmersCarry => CanPerformRawDemandPct(
                    GroupKind.Arms, Demand.RawPercentFor(ActKind.FarmersCarry, GroupKind.Arms),
                    Thermal.ColdGripMultiplier())
                && CanPerformRawDemandPct(
                    GroupKind.Back, Demand.RawPercentFor(ActKind.FarmersCarry, GroupKind.Back)),
            ActKind.Fight => CanPerformRawDemandPct(
                    GroupKind.Arms, Demand.RawPercentFor(ActKind.Fight, GroupKind.Arms))
                && CanPerformRawDemandPct(
                    GroupKind.Legs, Demand.RawPercentFor(ActKind.Fight, GroupKind.Legs))
                && CanPerformRawDemandPct(
                    GroupKind.Back, Demand.RawPercentFor(ActKind.Fight, GroupKind.Back)),
            ActKind.PullCart => CanPerformRawDemandPct(
                    GroupKind.Arms, Demand.RawPercentFor(ActKind.PullCart, GroupKind.Arms),
                    Thermal.ColdGripMultiplier()),
            _ => CanPerformRawDemandPct(
                Demand.CarryingGroupOf(Act),
                Demand.RawPercentFor(Act, Demand.CarryingGroupOf(Act))),
        };
    }

    /// <summary>Whether a group can meet an unclamped force demand percent (may
    /// exceed 100% for impossible loads, never throwing), scaled by optional
    /// effective strength factor (e.g., cold-hands dexterity).</summary>
    internal bool CanPerformRawDemandPct(GroupKind Group, Fraction RawDemandPct,
        Fraction? StrengthScale = null, bool BypassFloor = false)
    {
        if (!BypassFloor && RawDemandPct <= Energy.StrengthFloorPct.Percent()) return true;
        Fraction Scale = StrengthScale ?? Fraction.One;
        return RawDemandPct <= StrengthPctOf(Group).Percent() * Scale;
    }

    /// <summary>The refusal read for the diary: an act is refused for force when
    /// it is above the floor and the acting group cannot pay it.</summary>
    internal bool IsRefusedForForce(ActKind Act)
        => !CanPerformAct(Act);

    /// <summary>The heaviest one-hand carry the arms can still hold: exact inverse
    /// of <see cref="Demand.RawPercentFor"/> for <see cref="ActKind.OneHandCarry"/>
    /// against effective arm strength (StrengthPct * ColdGripMultiplier), guaranteeing
    /// zero discrepancy between CapabilityReport, CanPerformAct, and Perform refusal.</summary>
    internal LoadKg HeaviestOneHandCarryKg
    {
        get
        {
            Fraction EffPct = StrengthPctOf(GroupKind.Arms).Percent()
                * Thermal.ColdGripMultiplier();
            if (EffPct <= Fraction.Zero) return LoadKg.Zero;
            Fraction Ref20Pct = Demand.PercentFor(DemandKind.OneHandCarry20Kg, GroupKind.Arms)
                .Percent();
            Fraction MaxKg = Energy.FreshOneHandCarryMaxKg.Kg();
            Fraction CarryKg = EffPct <= Ref20Pct
                ? Fraction.Of(20.0) * (EffPct / Ref20Pct)
                : Fraction.Of(20.0) + (MaxKg - Fraction.Of(20.0))
                    * ((EffPct - Ref20Pct) / (Fraction.Of(100.0) - Ref20Pct));
            return LoadKg.Kg(CarryKg.Max(Fraction.Zero));
        }
    }

    /// <summary>The one-line capability report the diary carries: the heaviest
    /// thing the body can still carry, which named acts its strength refuses,
    /// and the body-part lines for the arms and the back when either carries
    /// a component at its worst band. The carry figure and the refusals are
    /// readings of strength; the part lines read the group's own felt
    /// components — so a part the shared fuel refill cap holds down is named
    /// too. The legs' own line is the Legs column's subject and is not
    /// repeated here.</summary>
    internal string CapabilityReport()
    {
        var Parts = new System.Collections.Generic.List<string>();
        Parts.Add($"you can still carry "
            + $"{HeaviestOneHandCarryKg.Kg():0} kg in one hand");

        var Refused = new System.Collections.Generic.List<string>();
        foreach (var (Act, Name) in Energy.ReportedActs)
        {
            if (IsRefusedForForce(Act)) Refused.Add(Name);
        }
        Parts.Add(Refused.Count == 0
            ? "you can still do everything on the list"
            : "not strong enough yet: " + string.Join(", ", Refused));

        foreach (GroupKind Group in UpperBodyGroups)
        {
            if (AtWorstBand(Group)) Parts.Add(CappedFeltLineOf(Group));
        }
        return string.Join("; ", Parts);
    }

    /// <summary>Renders a group's felt line with breath intensity capped against
    /// actual lagged respiratory rate so early seconds of exertion never report
    /// "gasping" or "starved of air" while breathing is still ramping up.</summary>
    internal string CappedFeltLineOf(GroupKind Group)
    {
        FeltAnswer Raw = DescribeCappedFeltOf(Group);
        MuscleGroup Grp = GroupFor(Group);
        return FeltProse.Line(Raw, FeltPartOf(Group),
            FeltProse.SeedOf(Grp.AboveLimitDrainWatts,
                Grp.ReservePct, Grp.StrengthPct,
                Group == GroupKind.Legs ? EimdPct : EimdPct.Zero));
    }

    /// <summary>Whether the group's capped felt read has a component sitting in
    /// its table's worst band.</summary>
    private bool AtWorstBand(GroupKind Group)
    {
        FeltAnswer Felt = DescribeCappedFeltOf(Group);
        return WorstOf(Felt.Breath, MuscleGroup.BreathBands.Length - 1)
            || WorstOf(Felt.Muscle, MuscleGroup.MuscleBands.Length - 1)
            || WorstOf(Felt.Sore, MuscleGroup.SoreBands.Length - 1);

        static bool WorstOf(FeltComponent Component, int LastBand)
            => Component.Word is not null && Component.Band == LastBand;
    }

    private FeltAnswer DescribeCappedFeltOf(GroupKind Group)
    {
        FeltAnswer Raw = DescribeFeltOf(Group);
        RateBpm BreathBpm = Cardio.BreathingRateBpm;
        int MaxBreathBand = BreathBpm < RateBpm.Bpm(36.0) ? 1
            : BreathBpm < RateBpm.Bpm(45.0) ? 2
            : BreathBpm < RateBpm.Bpm(51.0) ? 3
            : 4;
        if (Raw.Breath.Band > MaxBreathBand)
        {
            BreathBand Capped = MuscleGroup.BreathBands[MaxBreathBand];
            Raw = Raw with { Breath = new FeltComponent(Capped.Word, MaxBreathBand) };
        }
        return Raw;
    }

    /// <summary>The group's felt read, structured: its components —
    /// breath from the group's tank, muscle from its strength, soreness
    /// from the body's damage for the legs and zero for the arms and back
    /// (which have no damage condition), and, for the legs, the reserve
    /// band off the fuel store and the day band off the walked hours since
    /// sleep. The arms and back pass a full store and no walked hours, so
    /// their reserve and day components stay silent.</summary>
    internal FeltAnswer DescribeFeltOf(GroupKind Group)
    {
        if (Group != GroupKind.Legs)
            return GroupFor(Group).DescribeFelt(EimdPct.Zero, Fraction.One,
                Fraction.Zero);
        return Legs.DescribeFelt(EimdPct,
            GlycogenStorePct.Percent() / Fraction.Of(100.0),
            WalkedHoursSinceSleep.Hours());
    }

    /// <summary>The group's above-limit drain record: the group's share of
    /// the last tick's effort above its own line, in watts, positive
    /// part.</summary>
    internal PowerW AboveLimitDrainWattsOf(GroupKind Group)
        => GroupFor(Group).AboveLimitDrainWatts;

    private static FeltPart FeltPartOf(GroupKind Group) => Group switch
    {
        GroupKind.Arms => FeltPart.Grip,
        GroupKind.Back => FeltPart.Back,
        _ => FeltPart.Legs,
    };

    /// <summary>How full one group's tank can be: the fuel store's own
    /// percent, carried one-for-one into tank percent, with the legs'
    /// damage multiplier cutting the legs' ceiling. The W′ anchors were
    /// calibrated from exhaustion measurements of fully-fueled systems, so
    /// full fuel is the state the tank's own full was measured at, and the
    /// mapping scales down one-for-one as the store depletes. The mapping's
    /// shape is a design choice [D]; depleted fuel capping the refill is
    /// its real consequence, not a separate limit. Arms and back do not
    /// carry the damage multiplier — the damage is a legs condition.</summary>
    internal ReserveTankPct CeilingPct(GroupKind Group)
    {
        Fraction DamageMultiplierFrac = Group == GroupKind.Legs
            ? Fraction.One - Fraction.Of(0.5) * EimdPct.Fraction()
            : Fraction.One;
        Fraction CeilingNowPct = GlycogenStorePct.Percent()
            * DamageMultiplierFrac;
        if (CeilingNowPct > Fraction.Of(100.0))
            CeilingNowPct = Fraction.Of(100.0);
        if (CeilingNowPct < Energy.OutOfFuelFloorPct.Percent())
            CeilingNowPct = Energy.OutOfFuelFloorPct.Percent();
        return ReserveTankPct.Pct(CeilingNowPct);
    }

    /// <summary>[V] Elevation threshold (m ASL) above which acute hypobaric hypoxia reduces
    /// VO2max and critical power (~6.5% per 1,000 m; Fulco et al. 1998; Wehrlin &amp; Hallén 2006).</summary>
    internal static readonly Meter HypoxiaThresholdAslMeters = Meter.Create(1500.0);
    /// <summary>[V] Fractional aerobic capacity loss per 1,000 m above 1,500 m ASL: 0.065.</summary>
    internal static readonly Fraction HypoxiaLossPerKm = Fraction.Of(0.065);

    /// <summary>Most recent ambient elevation above sea level (defaults to sea level 0 m).</summary>
    internal Meter LastElevationAslMeters { get; set; } = Meter.Zero;

    /// <summary>Most recent ambient barometric station pressure (defaults to 101.325 kPa).</summary>
    internal PressureKpa LastStationPressureKpa { get; set; } = EnvironmentState.StandardSeaLevelPressureKpa;

    /// <summary>Acute hypobaric hypoxia multiplier on VO2max and critical power
    /// (1.0 at or below 1,500 m ASL; ~0.94 at 2,400 m; ~0.82 at 4,200 m).</summary>
    internal static Fraction HypoxiaAerobicMultiplierFor(Meter ElevationAslMeters)
    {
        if (ElevationAslMeters <= HypoxiaThresholdAslMeters)
            return Fraction.One;
        Fraction ExcessKm = (ElevationAslMeters.Meters() - HypoxiaThresholdAslMeters.Meters())
            / Fraction.Of(1000.0);
        return (Fraction.One - HypoxiaLossPerKm * ExcessKm)
            .LimitTo(Fraction.Of(0.45), Fraction.One);
    }

    internal Fraction HypoxiaAerobicMultiplier()
        => HypoxiaAerobicMultiplierFor(LastElevationAslMeters);

    private Fraction VitalPerformanceMultiplier()
        => Thermal.ThermalPerformanceMultiplier()
            * Hydration.HydrationPerformanceMultiplier();

    private Fraction GlycogenCpMultiplier()
    {
        Fraction GlycogenDeficitFrac = Fraction.One
            - GlycogenStorePct.Percent() / Fraction.Of(100.0);
        return Fraction.One
            - Energy.CpChoLossFrac
            * GlycogenDeficitFrac
            * GlycogenDeficitFrac;
    }

    private Fraction LeanAerobicScale()
        => (Nutrition.LeanMassKg / NutritionStore.BaselineLeanMassKg)
            .LimitTo(Fraction.Of(0.50), Fraction.Of(1.15));

    /// <summary>Fresh aerobic ceiling scaled to current lean muscle mass
    /// (prevents starving bodies from gaining power-to-weight).</summary>
    internal PowerW FreshVo2maxWatts => Energy.Vo2maxWatts * LeanAerobicScale();

    /// <summary>Effective aerobic ceiling (VO2max watts) modulated by lean mass,
    /// thermal strain, hydration, and acute high-altitude hypobaric hypoxia.</summary>
    internal PowerW EffectiveVo2maxWatts =>
        FreshVo2maxWatts * VitalPerformanceMultiplier() * HypoxiaAerobicMultiplier();

    /// <summary>Effective critical power in watts for the whole body: the
    /// fresh anchor modulated by lean mass, glycogen (quadratic, endpoint -15% [V]),
    /// muscle damage (-0.4 per point of eimd [D]), thermal strain [V],
    /// hydration [V], high-altitude hypoxia [V], and the circadian rhythm [D].</summary>
    internal PowerW CriticalPowerWatts(HourOfDay HourOfDay)
    {
        Fraction EimdFrac = Fraction.One
            - Fraction.Of(0.4) * EimdPct.Percent() / Fraction.Of(100.0);
        return PowerW.W(Energy.CriticalPowerFreshWatts.W() * LeanAerobicScale()
            * GlycogenCpMultiplier() * EimdFrac * VitalPerformanceMultiplier()
            * HypoxiaAerobicMultiplier() * BodyRhythm.Factor(HourOfDay));
    }

    /// <summary>The line one group drains against right now: its base rate
    /// (0.85 * whole-body CP for Legs so locomotion reaches CP at exact 70% VO2max),
    /// modulated by lean mass, glycogen, vitals, high-altitude hypoxia, circadian rhythm, and group strength.</summary>
    internal PowerW GroupLimitWattsNow(GroupKind Group,
        HourOfDay HourOfDay)
    {
        PowerW BaseWatts = Group == GroupKind.Legs
            ? PowerW.W(CriticalPowerWatts(HourOfDay).W()
                * Energy.AllocationFrac[ActClass.Locomotion].Legs)
            : Energy.GroupLimitWatts[Group]
                * LeanAerobicScale()
                * BodyRhythm.Factor(HourOfDay)
                * VitalPerformanceMultiplier()
                * HypoxiaAerobicMultiplier()
                * GlycogenCpMultiplier();
        return PowerW.W(BaseWatts.W() * StrengthPctOf(Group).Percent()
            / Energy.StrengthFreshPct.Percent());
    }

    /// <summary>Unified out-of-fuel / bonk predicate: muscle glycogen at or
    /// below the 20% floor, or exhausted liver (&lt;= 5 g) with low muscle
    /// glycogen (&lt; 30%, per design/energy-system-design.md).</summary>
    internal bool IsOutOfFuel =>
        Glycogen.OutOfFuel
        || (Nutrition.LiverGlycogenMassG <= MassG.G(5.0)
            && GlycogenStorePct < GlycogenPct.Pct(30.0));

    /// <summary>Recomputes dynamic body mass from fat, lean tissue, total body
    /// water delta, glycogen + bound water delta (1 g glycogen + 3 g bound H2O = 4x;
    /// HydrationState TBW does not track glycogen-bound water), and gut fluid +
    /// exact dry stomach macro mass.</summary>
    internal void RecomputeDynamicMass()
    {
        Fraction WaterDeltaKg = Hydration.TotalBodyWaterL.Litres()
            - HydrationState.BaselineWaterL.Litres();
        Fraction MuscleGlycDeltaG = (GlycogenStorePct.Fraction() - Fraction.One)
            * Energy.GlycogenStoreMassG.Grams();
        Fraction LiverGlycDeltaG = Nutrition.LiverGlycogenMassG.Grams()
            - NutritionStore.LiverGlycogenMaxMassG.Grams();
        Fraction GlycMassDeltaKg = (MuscleGlycDeltaG + LiverGlycDeltaG)
            * Fraction.Of(4.0) / Fraction.Of(1000.0);
        Fraction StomachDryMassKg = Nutrition.StomachCarbKcal.Kcal() / Fraction.Of(4000.0)
            + Nutrition.StomachFatKcal.Kcal() / Fraction.Of(9000.0)
            + Nutrition.StomachProteinKcal.Kcal() / Fraction.Of(4000.0);
        Fraction GutMassKg = Hydration.GutWaterL.Litres() + StomachDryMassKg;
        Fraction TotalKg = (Nutrition.FatMassKg.Kg() + Nutrition.LeanMassKg.Kg()
            + WaterDeltaKg + GlycMassDeltaKg + GutMassKg).Max(Fraction.Of(40.0));
        BodyMassKg = MassKg.From(Kilogram.Kg(TotalKg));
    }

    /// <summary>Evaluates clinical threat status and plain-English warning.</summary>
    internal (VitalStatus Status, string Warning) EvaluateVitals()
    {
        TempC Core = Thermal.CoreTempC;
        Fraction Dehy = Hydration.DehydrationPct;
        ConcentrationMmolL Na = Hydration.PlasmaSodiumMmolL;
        MassKg Lean = Nutrition.LeanMassKg;

        if (Core <= ThermalState.SevereHypothermiaC)
            return (VitalStatus.Collapsed, "severe hypothermia — core temperature critically low");
        if (Core >= ThermalState.HeatStrokeC)
            return (VitalStatus.Collapsed, "heatstroke — core temperature dangerously high");
        if (Dehy >= Fraction.Of(10.0))
            return (VitalStatus.Collapsed, "severe dehydration collapse");
        if (Na <= ConcentrationMmolL.MmolL(124.0))
            return (VitalStatus.Collapsed, "severe hyponatremia — dangerously low blood sodium");
        if (Na >= ConcentrationMmolL.MmolL(162.0))
            return (VitalStatus.Collapsed, "severe hypernatremia — dangerously high blood sodium");
        if (Lean <= MassKg.From(Kilogram.Create(46.0)))
            return (VitalStatus.Collapsed, "starvation collapse — critical lean tissue loss");

        if (Core <= ThermalState.ModerateHypothermiaC)
            return (VitalStatus.Critical, "moderate hypothermia");
        if (Core >= TempC.C(39.4))
            return (VitalStatus.Critical, "severe heat strain");
        if (Dehy >= Fraction.Of(6.0))
            return (VitalStatus.Critical, "severe dehydration");
        if (Na <= ConcentrationMmolL.MmolL(129.0))
            return (VitalStatus.Critical, "hyponatremia");
        if (Na >= ConcentrationMmolL.MmolL(155.0))
            return (VitalStatus.Critical, "hypernatremia");
        if (Lean <= MassKg.From(Kilogram.Create(50.0)))
            return (VitalStatus.Critical, "severe starvation — major muscle wasting");

        if (Core <= ThermalState.MildHypothermiaC)
            return (VitalStatus.Strained, "mild hypothermia");
        if (Core >= TempC.C(38.5))
            return (VitalStatus.Strained, "heat strain");
        if (Dehy >= Fraction.Of(3.0))
            return (VitalStatus.Strained, "dehydrated");
        if (Na <= ConcentrationMmolL.MmolL(134.0))
            return (VitalStatus.Strained, "low blood sodium");
        if (Na >= ConcentrationMmolL.MmolL(148.0))
            return (VitalStatus.Strained, "high blood sodium");
        if (Lean <= MassKg.From(Kilogram.Create(56.0)))
            return (VitalStatus.Strained, "malnourished — losing muscle mass");

        return (VitalStatus.Normal, "");
    }

    /// <summary>The rate a group can still be asked for, given what its
    /// tank has in it: retained for diagnostics.</summary>
    internal PowerW WattsAtReserve(GroupKind Group,
        HourOfDay HourOfDay)
        => PowerW.W(GroupLimitWattsNow(Group, HourOfDay).W()
            * UsableReservePct(Group).Percent() / Fraction.Of(100.0));

    /// <summary>Fastest sustainable pace during a one-hand carry: solved against
    /// each bearing group's sustainable critical-power line minus isometric hand-grip
    /// watts so total EffortWatts stays strictly at or below each group's CP.</summary>
    internal SpeedMps CarryPaceCapMps(LoadKg LoadKg,
        GradePct GradePct, TerrainMultiplier TerrainFrac, HourOfDay HourOfDay,
        LoadKg HandCarryKg = default, bool TerrainIncludesLoadSinkage = false)
    {
        LoadKg GripKg = HandCarryKg > LoadKg.Zero ? HandCarryKg : LoadKg;
        PowerW GripW = Gait.HandGripWatts(GripKg);
        PowerW LegsWholeW = (WattsAtGroupLimit(GroupKind.Legs, GroupLimitWattsNow(GroupKind.Legs, HourOfDay), ActClass.HandCarry, GripKg) - GripW);
        PowerW ArmsWholeW = (WattsAtGroupLimit(GroupKind.Arms, GroupLimitWattsNow(GroupKind.Arms, HourOfDay), ActClass.HandCarry, GripKg) - GripW);
        PowerW BackWholeW = (WattsAtGroupLimit(GroupKind.Back, GroupLimitWattsNow(GroupKind.Back, HourOfDay), ActClass.HandCarry, GripKg) - GripW);

        PowerW MinWholeW = LegsWholeW < ArmsWholeW ? LegsWholeW : ArmsWholeW;
        if (BackWholeW < MinWholeW) MinWholeW = BackWholeW;
        SpeedMps CapMps = MinWholeW > PowerW.Zero
            ? PaceForWholeBodyWatts(BodyMassKg, LoadKg, GradePct, EimdPct, TerrainFrac, MinWholeW, TerrainIncludesLoadSinkage)
            : SpeedMps.Zero;
        Fraction StrengthScale = StrengthPaceScale();
        if (StrengthScale < Fraction.One)
            CapMps = CapMps * StrengthScale;
        return CapMps;
    }

    // --- persistence and copying

    public BodyState Clone()
    {
        var Copy = new BodyState();
        Copy.Legs.CopyFrom(Legs);
        Copy.Arms.CopyFrom(Arms);
        Copy.Back.CopyFrom(Back);
        Copy.BodyMassKg = BodyMassKg;
        Copy.LastElevationAslMeters = LastElevationAslMeters;
        Copy.LastStationPressureKpa = LastStationPressureKpa;
        Copy.GlycogenStorePct = GlycogenStorePct;
        Copy.EimdPct = EimdPct;
        Copy.WalkedHoursSinceSleep = WalkedHoursSinceSleep;
        Copy.Nutrition.CopyFrom(Nutrition);
        Copy.Clothing.CopyFrom(Clothing);
        Copy.Thermal.CopyFrom(Thermal);
        Copy.Hydration.CopyFrom(Hydration);
        Copy.Cardio.CopyFrom(Cardio);
        return Copy;
    }

    /// <summary>Current body mass (defaults to the 80 kg reference). Dynamic
    /// state so dehydration and multi-day mass loss scale locomotion and
    /// metabolism without mutating static constants.</summary>
    internal MassKg BodyMassKg { get; set; } = Energy.MassKg;

    /// <summary>The fuel store's percent, read and written through the
    /// store object; persistence keeps the same key.</summary>
    internal GlycogenPct GlycogenStorePct
    {
        get => Glycogen.StorePct;
        set => Glycogen.StorePct = value;
    }
    internal EimdPct EimdPct { get; set; } = EimdPct.Zero;

    /// <summary>The walked hours since the last sleep: the day's own miles
    /// clock, zeroed by sleep and read by the legs' day-band felt.</summary>
    internal WorldHours WalkedHoursSinceSleep { get; set; } = WorldHours.Zero;

    /// <summary>The meals eaten and not yet digested, in kilocalories on board.
    /// Backed by the macro-aware stomach compartments in <see cref="Nutrition"/>.</summary>
    internal EnergyKcal FoodOnBoardKcal
    {
        get => Nutrition.FoodOnBoardKcal;
        set => Nutrition.SetFoodOnBoardMixed(value);
    }

    /// <summary>Current save schema version for backward-compatible restores.</summary>
    public const int CurrentSaveVersion = 2;

    /// <summary>World-frozen persistence: the exact state values. A percent
    /// is stored as its own figure and read back through its own
    /// factory.</summary>
    public System.Collections.Generic.Dictionary<string, object> ToDictionary()
    {
        var Saved = new System.Collections.Generic.Dictionary<string, object>
        {
            ["SaveVersion"] = CurrentSaveVersion,
            ["BodyMassKg"] = BodyMassKg.Kg(),
            ["GlycogenStorePct"] = GlycogenStorePct.Percent(),
            ["EimdPct"] = EimdPct.Percent(),
            ["WalkedHoursSinceSleep"] = WalkedHoursSinceSleep.Hours(),
            ["FoodOnBoardKcal"] = FoodOnBoardKcal.Kcal(),
            ["StomachCarbKcal"] = Nutrition.StomachCarbKcal.Kcal(),
            ["StomachFatKcal"] = Nutrition.StomachFatKcal.Kcal(),
            ["StomachProteinKcal"] = Nutrition.StomachProteinKcal.Kcal(),
            ["LiverGlycogenG"] = Nutrition.LiverGlycogenMassG.Grams(),
            ["FatMassKg"] = Nutrition.FatMassKg.Kg(),
            ["LeanMassKg"] = Nutrition.LeanMassKg.Kg(),
            ["CumulativeIntakeKcal"] = Nutrition.CumulativeIntakeKcal.Kcal(),
            ["CumulativeBurnKcal"] = Nutrition.CumulativeBurnKcal.Kcal(),
            ["HoursSinceMeal"] = Nutrition.HoursSinceMeal.Hours(),
            ["ClothingDryClo"] = Clothing.DryInsulation.InsulationClo(),
            ["ClothingWindproofFrac"] = Clothing.WindproofFrac,
            ["ClothingWaterproofFrac"] = Clothing.WaterproofFrac,
            ["ClothingWetnessFrac"] = Clothing.WetnessFrac,
            ["CoreTempC"] = Thermal.CoreTempC.Celsius(),
            ["SkinTempC"] = Thermal.SkinTempC.Celsius(),
            ["ThermalShellAlphaFrac"] = Thermal.ShellAlphaFrac,
            ["MuscleHeatBufferJ"] = Thermal.MuscleHeatBufferJ.J(),
            ["TotalBodyWaterL"] = Hydration.TotalBodyWaterL.Litres(),
            ["TotalSodiumMmol"] = Hydration.TotalSodium.Millimoles(),
            ["GutWaterL"] = Hydration.GutWaterL.Litres(),
            ["GutSodiumMmol"] = Hydration.GutSodium.Millimoles(),
            ["ThirstReliefFrac"] = Hydration.ThirstReliefFrac,
            ["HeartRateBpm"] = Cardio.HeartRateBpm.PerMin(),
            ["SympatheticHrBpm"] = Cardio.SympatheticHrBpm.PerMin(),
            ["BreathingRateBpm"] = Cardio.BreathingRateBpm.PerMin(),
            ["TunnelVisionFrac"] = Cardio.TunnelVisionFrac,
            ["LastElevationAslMeters"] = LastElevationAslMeters.Meters(),
            ["LastStationPressureKpa"] = LastStationPressureKpa.Kpa(),
        };
        foreach (MuscleGroup Group in Groups)
        {
            Saved["Reserve" + Group.Kind + "Pct"] = Group.ReservePct.Percent();
            Saved["ReserveRefillFast" + Group.Kind + "Pct"] =
                Group.RefillFastPct.Percent();
            Saved["ReserveRefillSlow" + Group.Kind + "Pct"] =
                Group.RefillSlowPct.Percent();
            Saved["StrengthLevel" + Group.Kind + "Pct"] = Group.StrengthPct.Percent();
            Saved["CouplingArmed" + Group.Kind] = Group.CouplingArmed;
            Saved["CouplingTimer" + Group.Kind + "Min"] =
                Group.CouplingTimerMin.Minutes();
            foreach (StrengthPool Pool in MuscleGroup.AllPools)
                Saved["StrengthDeficit" + Group.Kind + Pool + "Pct"] =
                    Group.StrengthPoolPct(Pool).Points();
        }
        return Saved;
    }

    /// <summary>Restore exactly what was saved — nothing recovers. Older saves
    /// missing newer optional fields fall back to their fresh defaults.</summary>
    public static BodyState FromDictionary(
        System.Collections.Generic.Dictionary<string, object> Saved)
    {
        var Restored = new BodyState
        {
            BodyMassKg = Saved.TryGetValue("BodyMassKg", out object MassSaved)
                ? MassKg.From(Kilogram.Kg(FractionOf(MassSaved)))
                : Energy.MassKg,
            GlycogenStorePct = GlycogenPct.Pct(FractionOf(Saved["GlycogenStorePct"])),
            EimdPct = EimdPct.Pct(FractionOf(Saved["EimdPct"])),
            WalkedHoursSinceSleep = Saved.TryGetValue("WalkedHoursSinceSleep",
                out object WalkedSaved)
                ? WorldHours.Hours(FractionOf(WalkedSaved))
                : WorldHours.Zero,
        };

        int SaveVersion = Saved.TryGetValue("SaveVersion", out object VersionSaved)
            ? System.Convert.ToInt32(VersionSaved) : 0;

        if (SaveVersion >= 2
            && Saved.TryGetValue("StomachCarbKcal", out object CarbSaved)
            && Saved.TryGetValue("StomachFatKcal", out object FatSaved)
            && Saved.TryGetValue("StomachProteinKcal", out object ProtSaved))
        {
            Restored.Nutrition.StomachCarbKcal = EnergyKcal.Kcal(FractionOf(CarbSaved));
            Restored.Nutrition.StomachFatKcal = EnergyKcal.Kcal(FractionOf(FatSaved));
            Restored.Nutrition.StomachProteinKcal = EnergyKcal.Kcal(FractionOf(ProtSaved));
        }
        else if (Saved.TryGetValue("FoodOnBoardKcal", out object FoodSaved))
        {
            Restored.FoodOnBoardKcal = EnergyKcal.Kcal(FractionOf(FoodSaved));
        }

        if (Saved.TryGetValue("LiverGlycogenG", out object LiverSaved))
            Restored.Nutrition.LiverGlycogenMassG = MassG.FromArithmetic(FractionOf(LiverSaved));
        if (Saved.TryGetValue("FatMassKg", out object FatMassSaved))
            Restored.Nutrition.FatMassKg = MassKg.From(Kilogram.Kg(FractionOf(FatMassSaved)));
        if (Saved.TryGetValue("LeanMassKg", out object LeanMassSaved))
            Restored.Nutrition.LeanMassKg = MassKg.From(Kilogram.Kg(FractionOf(LeanMassSaved)));
        if (Saved.TryGetValue("CumulativeIntakeKcal", out object InSaved))
            Restored.Nutrition.CumulativeIntakeKcal = EnergyKcal.Kcal(FractionOf(InSaved));
        if (Saved.TryGetValue("CumulativeBurnKcal", out object BurnSaved))
            Restored.Nutrition.CumulativeBurnKcal = EnergyKcal.Kcal(FractionOf(BurnSaved));
        if (Saved.TryGetValue("HoursSinceMeal", out object MealHoursSaved))
            Restored.Nutrition.HoursSinceMeal = WorldHours.Hours(FractionOf(MealHoursSaved));

        if (Saved.TryGetValue("ClothingDryClo", out object CloSaved))
            Restored.Clothing.DryInsulation = ThermalInsulationClo.Clo(FractionOf(CloSaved));
        if (Saved.TryGetValue("ClothingWindproofFrac", out object WindSaved))
            Restored.Clothing.WindproofFrac = FractionOf(WindSaved);
        if (Saved.TryGetValue("ClothingWaterproofFrac", out object RainSaved))
            Restored.Clothing.WaterproofFrac = FractionOf(RainSaved);
        if (Saved.TryGetValue("ClothingWetnessFrac", out object WetSaved))
            Restored.Clothing.WetnessFrac = FractionOf(WetSaved);

        if (Saved.TryGetValue("CoreTempC", out object CoreSaved))
            Restored.Thermal.CoreTempC = TempC.C(FractionOf(CoreSaved));
        if (Saved.TryGetValue("SkinTempC", out object SkinSaved))
            Restored.Thermal.SkinTempC = TempC.C(FractionOf(SkinSaved));
        if (Saved.TryGetValue("ThermalShellAlphaFrac", out object AlphaSaved))
            Restored.Thermal.ShellAlphaFrac = FractionOf(AlphaSaved);
        if (Saved.TryGetValue("MuscleHeatBufferJ", out object MuscleQSaved))
            Restored.Thermal.MuscleHeatBufferJ = EnergyJ.J(FractionOf(MuscleQSaved));
        Restored.Thermal.RestoreShiveringTelemetry(Restored.IsOutOfFuel, null);

        if (Saved.TryGetValue("TotalBodyWaterL", out object WaterSaved))
            Restored.Hydration.TotalBodyWaterL = VolumeL.L(FractionOf(WaterSaved));
        if (Saved.TryGetValue("TotalSodiumMmol", out object NaSaved))
            Restored.Hydration.TotalSodium = SoluteMmol.FromArithmetic(FractionOf(NaSaved));
        if (Saved.TryGetValue("GutWaterL", out object GutWSaved))
            Restored.Hydration.GutWaterL = VolumeL.L(FractionOf(GutWSaved));
        if (Saved.TryGetValue("GutSodiumMmol", out object GutNaSaved))
            Restored.Hydration.GutSodium = SoluteMmol.FromArithmetic(FractionOf(GutNaSaved));
        if (Saved.TryGetValue("ThirstReliefFrac", out object ReliefSaved))
            Restored.Hydration.ThirstReliefFrac = FractionOf(ReliefSaved);

        if (Saved.TryGetValue("HeartRateBpm", out object HrSaved))
            Restored.Cardio.HeartRateBpm = RateBpm.Bpm(FractionOf(HrSaved));
        if (Saved.TryGetValue("SympatheticHrBpm", out object SympHrSaved))
            Restored.Cardio.SympatheticHrBpm = RateBpm.Bpm(FractionOf(SympHrSaved));
        if (Saved.TryGetValue("BreathingRateBpm", out object BrSaved))
            Restored.Cardio.BreathingRateBpm = RateBpm.Bpm(FractionOf(BrSaved));
        if (Saved.TryGetValue("TunnelVisionFrac", out object TvSaved))
            Restored.Cardio.TunnelVisionFrac = FractionOf(TvSaved);
        if (Saved.TryGetValue("LastElevationAslMeters", out object ElevSaved))
            Restored.LastElevationAslMeters = Meter.Meters(FractionOf(ElevSaved));
        if (Saved.TryGetValue("LastStationPressureKpa", out object PressSaved))
            Restored.LastStationPressureKpa = PressureKpa.Kpa(FractionOf(PressSaved));

        foreach (MuscleGroup Group in Restored.Groups)
        {
            Group.ReservePct = ReserveTankPct.Pct(
                FractionOf(Saved["Reserve" + Group.Kind + "Pct"]));
            Group.RefillFastPct = ReserveTankPct.Pct(
                FractionOf(Saved["ReserveRefillFast" + Group.Kind + "Pct"]));
            Group.RefillSlowPct = ReserveTankPct.Pct(
                FractionOf(Saved["ReserveRefillSlow" + Group.Kind + "Pct"]));
            foreach (StrengthPool Pool in MuscleGroup.AllPools)
                Group.WriteStrengthPoolPct(Pool, PctPoints.Points(
                    FractionOf(Saved["StrengthDeficit" + Group.Kind + Pool + "Pct"])));
            Group.SetCoupling(
                System.Convert.ToBoolean(Saved["CouplingArmed" + Group.Kind]),
                WorldMinutes.Minutes(FractionOf(
                    Saved["CouplingTimer" + Group.Kind + "Min"])));
        }
        return Restored;
    }

    /// <summary>The figure a saved numeric entry holds: a typed Fraction
    /// from a save the typed model wrote, or the same number as a plain
    /// value from an older save.</summary>
    private static Fraction FractionOf(object Saved) => Saved is Fraction Typed
        ? Typed
        : Fraction.Of(System.Convert.ToDouble(Saved));
}
