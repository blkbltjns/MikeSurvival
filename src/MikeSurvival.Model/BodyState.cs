namespace MikeSurvival.Model;

/// <summary>The body's state, persisted per character and integrating on the
/// world clock. Holds the three muscle groups — each owning its own tank, its
/// own refill pools, its own strength pools and its own flags — the shared
/// fuel store (<see cref="GlycogenStore"/>, its own subsystem object) and the
/// damage, the whole-body aggregates, the coupling
/// penalty and the usable reserve it cuts, the clone, and the save. Restores
/// exactly at load (world-frozen persistence). The tick's cross-group
/// orchestration runs on <see cref="Body"/>,
/// which steps one BodyState; the projections (the per-group ceilings,
/// critical power, the groups' lines, the usable reserve, act refusal, the
/// capability report) and the cross-group solves (the watt split, the pace
/// and effort answers, the fuel gate) read the state at the moment of
/// asking and store nothing.
///
/// The state is the model's machinery: every read and write on it is
/// internal, reachable by the instrument tier through InternalsVisibleTo.
/// The shell's public API is <see cref="Body"/> — the shell asks the body
/// what it can do and how it feels; it never reads a tank. The persisted
/// dictionary and its restore stay public: a save is data, and the shell
/// owns saving.</summary>
public sealed class BodyState
{
    private const int GroupCount = 3;

    /// <summary>The body's groups, each first-class: it owns its per-group
    /// state and the intra-group transitions over it.</summary>
    internal MuscleGroup Legs { get; }
    internal MuscleGroup Arms { get; }
    internal MuscleGroup Back { get; }

    /// <summary>The shared fuel store: its own subsystem object, whole-body
    /// by nature. It owns the store percent and the burn and refuel
    /// transitions; the body calls them in the tick's fixed order.</summary>
    internal GlycogenStore Glycogen { get; } = new();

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

    /// <summary>The three groups, for iteration. Enum.GetValues has no
    /// generic overload on the netstandard2.1 surface.</summary>
    public static readonly GroupKind[] AllGroups =
    {
        GroupKind.Legs,
        GroupKind.Arms,
        GroupKind.Back,
    };

    // --- per-group reads and construct-time writes, through the groups

    internal ReserveTankPct ReservePctOf(GroupKind Group) => GroupFor(Group).ReservePct;
    internal void ReservePctOf(GroupKind Group, ReserveTankPct ValuePct)
        => GroupFor(Group).ReservePct = ValuePct;
    internal ReserveTankPct ReserveRefillFastPctOf(GroupKind Group)
        => GroupFor(Group).RefillFastPct;
    internal void ReserveRefillFastPctOf(GroupKind Group, ReserveTankPct ValuePct)
        => GroupFor(Group).RefillFastPct = ValuePct;
    internal ReserveTankPct ReserveRefillSlowPctOf(GroupKind Group)
        => GroupFor(Group).RefillSlowPct;
    internal void ReserveRefillSlowPctOf(GroupKind Group, ReserveTankPct ValuePct)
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

    internal bool ExhaustedOf(GroupKind Group) => GroupFor(Group).Exhausted;
    internal void SetExhausted(GroupKind Group, bool Value)
        => GroupFor(Group).Exhausted = Value;

    internal bool ExhaustedLegs
    {
        get => Legs.Exhausted;
        set => Legs.Exhausted = value;
    }
    internal bool ExhaustedArms
    {
        get => Arms.Exhausted;
        set => Arms.Exhausted = value;
    }
    internal bool ExhaustedBack
    {
        get => Back.Exhausted;
        set => Back.Exhausted = value;
    }
    internal bool Exhausted
    {
        get => Legs.Exhausted || Arms.Exhausted || Back.Exhausted;
        set
        {
            for (int i = 0; i < GroupCount; i++) Groups[i].Exhausted = value;
        }
    }

    // --- the held pace cap

    /// <summary>Whether the group's pace cap is being held past the exhaustion
    /// flag's release — sticky pacing: once the gate latches during effort, the
    /// cap stays on until the body next stops moving, so a fatiguing march
    /// settles at the capped pace instead of surging back with the refill.</summary>
    internal bool PaceCapHeldOf(GroupKind Group) => GroupFor(Group).PaceCapHeld;

    /// <summary>Clears every group's held pace cap. The body's rest does that;
    /// a caller that stops the effort does too.</summary>
    internal void ClearPaceCapHeld()
    {
        foreach (MuscleGroup Group in Groups) Group.PaceCapHeld = false;
    }

    /// <summary>Sets every tank to the same figure. One value for three tanks,
    /// for callers that think in a single reserve.</summary>
    internal void SetReserveAllPct(ReserveTankPct ValuePct)
    {
        foreach (MuscleGroup Group in Groups) Group.ReservePct = ValuePct;
    }
    // --- strength, per group: three recovery pools each

    /// <summary>The deficit in one pool, in points.</summary>
    internal PctPoints StrengthPoolPctOf(GroupKind Group, StrengthPool Pool)
        => GroupFor(Group).StrengthPoolPct(Pool);

    /// <summary>The deficit in one pool, in points.</summary>
    internal void StrengthPoolPctOf(GroupKind Group, StrengthPool Pool,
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

    internal bool IsDrainedSource(GroupKind Group) => GroupFor(Group).IsCouplingDrained;

    /// <summary>How much this group's usable reserve is cut by the others being
    /// drained: 38% for the first, scaled by the drained group's mass, half
    /// again for each further drained group, capped at 60%. The group's own
    /// drain does not penalise itself.</summary>
    internal CapacityFraction CouplingPenaltyFraction(GroupKind Group)
    {
        Fraction penaltyFraction = Fraction.Zero;
        bool First = true;
        foreach (GroupKind Other in BodyState.AllGroups)
        {
            if (Other == Group) continue;
            bool Active = GroupFor(Other).IsCouplingDrained
                || (GroupFor(Other).CouplingArmed
                    && GroupFor(Other).CouplingTimerMin > WorldMinutes.Zero);
            if (!Active) continue;
            Fraction thisPenaltyFraction = Energy.CouplingPenaltyFraction.Fraction()
                * Fraction.Of(Energy.CouplingMassFrac[Other]);
            penaltyFraction += First ? thisPenaltyFraction
                : Fraction.Of(Energy.CouplingAdditionalFrac) * thisPenaltyFraction;
            First = false;
        }
        Fraction maxPenaltyFraction = Energy.CouplingPenaltyMaxFrac.Fraction();
        return CapacityFraction.Fraction(penaltyFraction > maxPenaltyFraction
            ? maxPenaltyFraction : penaltyFraction);
    }
    /// <summary>Sets a group's coupling: whether its penalty is armed, and how
    /// much of the 15-min countdown is left.</summary>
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
        var (LegsFrac, ArmsFrac, TrunkFrac) = Energy.AllocationFrac[ActClass];
        return new[]
        {
            PowerW.W(WattsTotal.W() * Fraction.Of(LegsFrac)),
            PowerW.W(WattsTotal.W() * Fraction.Of(ArmsFrac)),
            PowerW.W(WattsTotal.W() * Fraction.Of(TrunkFrac)),
        };
    }

    /// <summary>Watts the whole body can move at before the given group's own
    /// sustainable line is reached, for an act of the named class. The group's
    /// share of the effort is compared against its line, so the pace a drained
    /// group supports is the pace at which its share stops rising. Locomotion
    /// reads the locomotion allocation; a hand carry reads the hand-carry
    /// allocation, where the legs' walking share under load is 55 and the
    /// arms' grip share is 20.</summary>
    internal static PowerW WattsAtGroupLine(GroupKind Group, PowerW TargetWatts,
        ActClass ActClassUsed = ActClass.Locomotion)
    {
        var (LegsFrac, ArmsFrac, TrunkFrac) = Energy.AllocationFrac[ActClassUsed];
        Fraction ShareFrac = Group switch
        {
            GroupKind.Legs => Fraction.Of(LegsFrac),
            GroupKind.Arms => Fraction.Of(ArmsFrac),
            _ => Fraction.Of(TrunkFrac),
        };
        return PowerW.W(TargetWatts.W() / ShareFrac);
    }

    /// <summary>Fastest speed whose used watts stay at or under the
    /// critical power target — critical power applied as a movement cap
    /// (exhaustion), solved against the named group's line through the named
    /// act class's allocation. 40-iteration bisection.</summary>
    internal static SpeedMps SustainablePaceMps(LoadKg LoadKg, GradePct GradePct,
        EimdPct EimdPct, TerrainFraction TerrainFrac, PowerW LineWatts,
        GroupKind Group = GroupKind.Legs,
        ActClass ActClassUsed = ActClass.Locomotion)
    {
        PowerW WattsAtLine = WattsAtGroupLine(Group, LineWatts,
            ActClassUsed);
        SpeedMps HighMps = SpeedMps.Mps(Fraction.Of(6.0)); // above any pace a person runs (max sprint 4.5 m/s)
        if (Gait.UsedW(LoadKg, HighMps, GradePct, EimdPct, TerrainFrac) <= WattsAtLine)
            return HighMps;
        SpeedMps LowMps = SpeedMps.Zero;
        for (int i = 0; i < 40; i++)
        {
            SpeedMps MidMps = SpeedMps.Mps((LowMps.Mps() + HighMps.Mps()) / Fraction.Of(2.0));
            if (Gait.UsedW(LoadKg, MidMps, GradePct, EimdPct, TerrainFrac) <= WattsAtLine)
                LowMps = MidMps;
            else
                HighMps = MidMps;
        }
        return LowMps;
    }

    /// <summary>The metabolic rate IS the effort. Ladder climbing
    /// uses the published ladder rate (terrain does not apply to a fixed
    /// structure); no displacement uses the rest floor.</summary>
    internal static PowerW EffortW(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, TerrainFraction TerrainFrac, EimdPct EimdPct,
        SpeedMps SpeedVerticalMps = default)
    {
        if (SpeedVerticalMps > SpeedMps.Mps(Fraction.Of(0.05)))
        {
            PowerW LadderWatts = Gait.LadderW(MassKg, LoadKg);
            return LadderWatts < Energy.RestWatts ? Energy.RestWatts : LadderWatts;
        }
        if (SpeedMps <= SpeedMps.Mps(Fraction.Of(1e-6)))
            return Energy.RestWatts;
        PowerW UsedWatts = Gait.CostW(MassKg, LoadKg, SpeedMps, GradePct,
            Fraction.One, EimdPct, TerrainFrac);
        return UsedWatts < Energy.RestWatts ? Energy.RestWatts : UsedWatts;
    }

    /// <summary>The metabolic effort an act bills, from the inputs that drive
    /// it: the two-curve locomotion model for anything moved on foot, the
    /// published ladder rate for a climb, and the combat intensity for a
    /// fight. Internal — the calibration pins reach it through the
    /// instrument tier's InternalsVisibleTo.</summary>
    internal static PowerW EffortWFor(ActKind Act, SimInputs Inp, BodyState State)
    {
        if (Act == ActKind.LadderClimb || Inp.SpeedVerticalMps > SpeedMps.Mps(Fraction.Of(0.05)))
            return Gait.LadderW(Energy.MassKg, Inp.LoadKg);
        if (Act == ActKind.Fight || Inp.Combat)
            return Energy.Vo2maxWatts * Fraction.Of(Energy.CombatIntensityFrac);
        (TerrainFraction TerrainFrac, SpeedMps MaxMps) =
            Energy.Surfaces.TryGetValue(Inp.Surface, out var Surface)
                ? Surface : (TerrainFraction.Fraction(Fraction.One), SpeedMps.Mps(Fraction.Of(6.0)));
        SpeedMps SpeedNowMps = Inp.SpeedMps;
        if (SpeedNowMps > MaxMps) SpeedNowMps = MaxMps;
        PowerW Watts = Gait.CostW(Energy.MassKg, Inp.LoadKg, SpeedNowMps,
            Inp.GradePct, Fraction.One, State.EimdPct, TerrainFrac);
        return Watts < Energy.RestWatts ? Energy.RestWatts : Watts;
    }

    /// <summary>Fuel availability scales the refuel continuously: zero at or
    /// below the starvation floor, rising linearly to the full fed band at
    /// full availability. [D] The measured resynthesis rates are fed-state
    /// band rates and they need eaten carbohydrate — a body in deep deficit
    /// buys back only the share its intake covers, so partial feeding scales
    /// the band down proportionally.</summary>
    internal static RefuelRateFraction FuelFactor(FoodFraction foodFraction)
        => foodFraction > Energy.FuelMinFraction
            ? RefuelRateFraction.Fraction((foodFraction.Fraction() - Energy.FuelMinFraction.Fraction())
                / (Fraction.One - Energy.FuelMinFraction.Fraction()))
            : RefuelRateFraction.Zero;

    // --- the projections, read at the moment of asking; the instrument
    // tier's reads, internal to the assembly — the shell asks Body instead.

    /// <summary>Whether the group that carries an act can still produce the
    /// force it demands. A demand above current strength is refused, except for
    /// acts at or below the floor, which stay available at any strength. The
    /// comparison reads usable strength, so a drained partner can take an act
    /// away that the acting group's own state would still allow.</summary>
    internal bool CanPerformAct(ActKind Act)
    {
        GroupKind Group = Demand.CarryingGroupOf(Act);
        return CanPerformDemandPct(Group, Demand.Of(Act, Group));
    }

    /// <summary>Whether a group can still pay a billed demand: the same gate
    /// <see cref="CanPerformAct"/> runs, over the demand the caller's act
    /// carries. The comparison reads usable strength, so a drained partner
    /// can take an act away that the acting group's own state would still
    /// allow.</summary>
    internal bool CanPerformDemandPct(GroupKind Group, DemandPct DemandPct)
    {
        if (DemandPct <= Energy.StrengthFloorPct) return true;
        Fraction CouplingDiscountFrac = Fraction.One
            - CouplingPenaltyFraction(Group).Fraction();
        Fraction UsableStrengthPct = StrengthPctOf(Group).Percent()
            * CouplingDiscountFrac;
        return DemandPct.Percent() <= UsableStrengthPct;
    }

    /// <summary>The refusal read for the diary: an act is refused for force when
    /// it is above the floor and the acting group cannot pay it.</summary>
    internal bool IsRefusedForForce(ActKind Act)
        => !CanPerformAct(Act);

    /// <summary>The heaviest one-hand carry the arms can still hold: the
    /// reference carry costs 45% of fresh max at 20 kg, so the mass scales with
    /// what the arms have left.</summary>
    internal LoadKg HeaviestOneHandCarryKg =>
        LoadKg.Kg(Fraction.Of(20.0) * StrengthPctOf(GroupKind.Arms).Percent()
            / Demand.PercentFor(DemandKind.OneHandCarry20Kg,
                GroupKind.Arms).Percent());

    /// <summary>The one-line capability report the diary carries: the heaviest
    /// thing the body can still carry, which named acts its strength refuses,
    /// and the body-part lines for the arms and the trunk when either carries
    /// a component at its worst band. The carry figure and the refusals are
    /// readings of strength; the part lines read the group's own felt
    /// components — so a part the shared fuel ceiling holds down is named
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

        foreach (GroupKind Group in new[] { GroupKind.Arms, GroupKind.Back })
        {
            if (AtWorstBand(Group)) Parts.Add(FeltLineOf(Group));
        }
        return string.Join("; ", Parts);
    }

    /// <summary>Whether the group's felt read has a component sitting in its
    /// table's worst band — the capability line's trigger for naming the
    /// part. The old single-band read named the part only from its bottom
    /// band; the three components name it when any of the three bottoms
    /// out.</summary>
    private bool AtWorstBand(GroupKind Group)
    {
        FeltAnswer Felt = DescribeFeltOf(Group);
        return WorstOf(Felt.Breath, MuscleGroup.BreathBands.Length - 1)
            || WorstOf(Felt.Muscle, MuscleGroup.MuscleBands.Length - 1)
            || WorstOf(Felt.Sore, MuscleGroup.SoreBands.Length - 1);

        static bool WorstOf(FeltComponent Component, int LastBand)
            => Component.Word is not null && Component.Band == LastBand;
    }

    /// <summary>The group's felt read, structured: its three components —
    /// the wind off the group's tank, the muscle off its strength, the sore
    /// off the body's damage for the legs and zero for the arms and trunk,
    /// which have no damage condition.</summary>
    internal FeltAnswer DescribeFeltOf(GroupKind Group) => Group == GroupKind.Legs
        ? Legs.DescribeFelt(EimdPct)
        : GroupFor(Group).DescribeFelt(EimdPct.Zero);

    /// <summary>The group's supra-line drain record, the wind channel's
    /// input: the group's share of the last tick's effort above its own
    /// line, in watts, positive part.</summary>
    internal PowerW AboveLimitDrainWattsOf(GroupKind Group)
        => GroupFor(Group).AboveLimitDrainWatts;

    /// <summary>The group's composed felt line: its felt read rendered as
    /// the hiker's words through the phrase bank's composition, in the
    /// part's own voice. The seed is the state's own numbers — the drain
    /// rate, the strength, the damage — so the same state always speaks
    /// the same words and the same band on finer states draws a different
    /// phrase. The legs' line is the diary's felt column; the grip's and
    /// back's are the body-part lines.</summary>
    internal string FeltLineOf(GroupKind Group)
    {
        MuscleGroup G = GroupFor(Group);
        EimdPct DamagePct = Group == GroupKind.Legs ? EimdPct : EimdPct.Zero;
        int Seed = FeltProse.SeedOf(G.AboveLimitDrainWatts,
            G.ReservePct, G.StrengthPct, DamagePct);
        return FeltProse.Line(DescribeFeltOf(Group), FeltPartOf(Group), Seed);
    }

    private static FeltPart FeltPartOf(GroupKind Group) => Group switch
    {
        GroupKind.Arms => FeltPart.Grip,
        GroupKind.Back => FeltPart.Back,
        _ => FeltPart.Legs,
    };

    /// <summary>How full one group's tank can be: the fuel store's own
    /// percent, carried one-for-one into tank percent, with the legs' damage
    /// multiplier cutting the legs' ceiling. A fully-fueled body reaches its
    /// full tank: the W′ anchors — the 819 W line, the 13 kJ tank — were
    /// calibrated from exhaustion measurements of fully-fueled systems, so
    /// full fuel is the state the tank's own full was measured at, and the
    /// mapping scales down one-for-one as the store depletes. The mapping is
    /// a design choice in that shape [D]; depleted fuel capping the refill
    /// is its real consequence, not a separate clamp. Arms and trunk do not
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

    /// <summary>Effective critical power in watts for the whole body: the
    /// fresh anchor modulated by glycogen (quadratic, endpoint -15% [V]),
    /// muscle damage (-0.4 per point of eimd [D]), and the circadian rhythm
    /// [D]. This is the legs' line, since the whole-body rate comes from
    /// leg-dominant work.</summary>
    internal PowerW CriticalPowerWatts(HourOfDay HourOfDay)
    {
        Fraction GlycogenDeficitFrac = Fraction.One
            - GlycogenStorePct.Percent() / Fraction.Of(100.0);
        Fraction ChoFrac = Fraction.One
            - Fraction.Of(Energy.CpChoLossFrac)
            * GlycogenDeficitFrac
            * GlycogenDeficitFrac;
        Fraction EimdFrac = Fraction.One
            - Fraction.Of(0.4) * EimdPct.Percent() / Fraction.Of(100.0);
        return PowerW.W(Energy.CriticalPowerFreshWatts.W() * ChoFrac * EimdFrac
            * BodyRhythm.Factor(HourOfDay));
    }

    /// <summary>The line one group drains against right now: its base
    /// rate, modulated by glycogen and the circadian rhythm, and scaled by
    /// the group's strength. Only the legs' line carries the damage factor.</summary>
    internal PowerW GroupLimitWattsNow(GroupKind Group,
        HourOfDay HourOfDay)
    {
        Fraction GlycogenDeficitFrac = Fraction.One
            - GlycogenStorePct.Percent() / Fraction.Of(100.0);
        PowerW BaseWatts = Group == GroupKind.Legs
            ? CriticalPowerWatts(HourOfDay)
            : Energy.GroupLimitWatts[Group]
                * BodyRhythm.Factor(HourOfDay)
                * (Fraction.One - Fraction.Of(Energy.CpChoLossFrac)
                    * GlycogenDeficitFrac
                    * GlycogenDeficitFrac);
        return PowerW.W(BaseWatts.W() * StrengthPctOf(Group).Percent()
            / Energy.StrengthFreshPct.Percent());
    }

    /// <summary>The rate a group can still be asked for, given what its tank
    /// has in it. Coupling does not move the group's line — the critical power
    /// is unchanged — but it does cut how much of that line the group can
    /// reach, because the body withdraws drive earlier. This is the figure the
    /// pace cap and act refusal are solved against.</summary>
    internal PowerW WattsAtReserve(GroupKind Group,
        HourOfDay HourOfDay)
        => PowerW.W(GroupLimitWattsNow(Group, HourOfDay).W()
            * UsableReservePct(Group).Percent() / Fraction.Of(100.0));

    /// <summary>The fastest pace a one-hand carry can be credited at, given
    /// the body's state: the minimum of the three solves the act's bearing
    /// groups run on, each through the hand-carry allocation. The legs'
    /// walking share under load — their 55 share of the carry's locomotion
    /// watts — is solved against the legs' usable line, the same figure every
    /// pace cap solves against, so the credited pace falls with the legs'
    /// tank and strength together; this is the solve that binds a failing
    /// body's carry. The arms' grip line — the can's hold, priced through
    /// strength and not through the arms' watts tank — is solved against the
    /// arms' own sustainable line through their 20 share; it binds fast carry
    /// paces with a tired grip and leaves a fresh body's carry uncapped. The
    /// trunk's 25 share — the postural hold, priced the same way through
    /// strength — is solved against the trunk's line; it sits far under that
    /// line at walking paces and does not bind in practice, but it stays in
    /// the minimum so the allocation's third bearing group is honored.
    /// [D]</summary>
    internal SpeedMps CarryPaceCapMps(LoadKg LoadKg,
        GradePct GradePct, TerrainFraction TerrainFrac, HourOfDay HourOfDay)
    {
        // The terrain multiplier travels as the dimensionless number the
        // locomotion cost multiplies its movement term by.
        SpeedMps LegsCapMps = SustainablePaceMps(LoadKg, GradePct, EimdPct,
            TerrainFrac,
            WattsAtReserve(GroupKind.Legs, HourOfDay),
            GroupKind.Legs, ActClass.HandCarry);
        SpeedMps ArmCapMps = SustainablePaceMps(LoadKg, GradePct, EimdPct,
            TerrainFrac,
            GroupLimitWattsNow(GroupKind.Arms, HourOfDay),
            GroupKind.Arms, ActClass.HandCarry);
        SpeedMps TrunkCapMps = SustainablePaceMps(LoadKg, GradePct, EimdPct,
            TerrainFrac,
            GroupLimitWattsNow(GroupKind.Back, HourOfDay),
            GroupKind.Back, ActClass.HandCarry);
        SpeedMps CapMps = LegsCapMps < ArmCapMps ? LegsCapMps : ArmCapMps;
        return TrunkCapMps < CapMps ? TrunkCapMps : CapMps;
    }

    // --- persistence and copying

    public BodyState Clone()
    {
        var Copy = new BodyState();
        Copy.Legs.CopyFrom(Legs);
        Copy.Arms.CopyFrom(Arms);
        Copy.Back.CopyFrom(Back);
        Copy.GlycogenStorePct = GlycogenStorePct;
        Copy.EimdPct = EimdPct;
        return Copy;
    }

    /// <summary>The fuel store's percent, read and written through the
    /// store object — the one figure a caller that thinks in the glycogen
    /// percent wants. Persistence keeps the same key.</summary>
    internal GlycogenPct GlycogenStorePct
    {
        get => Glycogen.StorePct;
        set => Glycogen.StorePct = value;
    }
    internal EimdPct EimdPct { get; set; } = EimdPct.Zero;

    /// <summary>World-frozen persistence: the exact state values. A percent
    /// is stored as its own figure and read back through its own factory;
    /// a save written before the typed values carries that same figure as a
    /// plain number and reads the same way.</summary>
    public System.Collections.Generic.Dictionary<string, object> ToDictionary()
    {
        var Saved = new System.Collections.Generic.Dictionary<string, object>
        {
            ["GlycogenStorePct"] = GlycogenStorePct.Percent(),
            ["EimdPct"] = EimdPct.Percent(),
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
            foreach (StrengthPool Pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Middle, StrengthPool.Slow,
            })
                Saved["StrengthDeficit" + Group.Kind + Pool + "Pct"] =
                    Group.StrengthPoolPct(Pool).Points();
            Saved["Exhausted" + Group.Kind] = Group.Exhausted;
            Saved["PaceCapHeld" + Group.Kind] = Group.PaceCapHeld;
        }
        return Saved;
    }

    /// <summary>Restore exactly what was saved — nothing recovers.</summary>
    public static BodyState FromDictionary(
        System.Collections.Generic.Dictionary<string, object> d)
    {
        var Restored = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(FractionOf(d["GlycogenStorePct"])),
            EimdPct = EimdPct.Pct(FractionOf(d["EimdPct"])),
        };
        foreach (MuscleGroup Group in Restored.Groups)
        {
            Group.ReservePct = ReserveTankPct.Pct(
                FractionOf(d["Reserve" + Group.Kind + "Pct"]));
            Group.RefillFastPct = ReserveTankPct.Pct(
                FractionOf(d["ReserveRefillFast" + Group.Kind + "Pct"]));
            Group.RefillSlowPct = ReserveTankPct.Pct(
                FractionOf(d["ReserveRefillSlow" + Group.Kind + "Pct"]));
            foreach (StrengthPool Pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Middle, StrengthPool.Slow,
            })
                Group.WriteStrengthPoolPct(Pool, PctPoints.Points(
                    FractionOf(d["StrengthDeficit" + Group.Kind + Pool + "Pct"])));
            Group.Exhausted = System.Convert.ToBoolean(d["Exhausted" + Group.Kind]);
            Group.PaceCapHeld = System.Convert.ToBoolean(d["PaceCapHeld" + Group.Kind]);
            Group.SetCoupling(
                System.Convert.ToBoolean(d["CouplingArmed" + Group.Kind]),
                WorldMinutes.Minutes(FractionOf(
                    d["CouplingTimer" + Group.Kind + "Min"])));
        }
        return Restored;
    }

    /// <summary>The figure a saved numeric entry holds: a percent's or a
    /// duration's own typed number in a save the typed model wrote, and that
    /// same figure as a plain number in a save written before it.</summary>
    private static Fraction FractionOf(object Saved) => Saved is Fraction Typed
        ? Typed
        : Fraction.Of(System.Convert.ToDouble(Saved));
}
