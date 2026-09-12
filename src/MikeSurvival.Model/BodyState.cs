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
/// capability report) read the state at the moment of asking and store
/// nothing.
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
    internal MuscleGroup Trunk { get; }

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
        Trunk = new MuscleGroup(GroupKind.Trunk);
        Groups = new System.Collections.ObjectModel.ReadOnlyCollection<MuscleGroup>(
            new[] { Legs, Arms, Trunk });
    }

    /// <summary>The group object a group kind names.</summary>
    internal MuscleGroup GroupFor(GroupKind Group) => Group switch
    {
        GroupKind.Arms => Arms,
        GroupKind.Trunk => Trunk,
        _ => Legs,
    };

    /// <summary>The three groups, for iteration. Enum.GetValues has no
    /// generic overload on the netstandard2.1 surface.</summary>
    public static readonly GroupKind[] AllGroups =
    {
        GroupKind.Legs,
        GroupKind.Arms,
        GroupKind.Trunk,
    };

    // --- per-group reads and construct-time writes, through the groups

    internal ReservePct ReservePctOf(GroupKind Group) => GroupFor(Group).ReservePct;
    internal void ReservePctOf(GroupKind Group, ReservePct ValuePct)
        => GroupFor(Group).ReservePct = ValuePct;
    internal ReservePct ReserveRefillFastPctOf(GroupKind Group)
        => GroupFor(Group).RefillFastPct;
    internal void ReserveRefillFastPctOf(GroupKind Group, ReservePct ValuePct)
        => GroupFor(Group).RefillFastPct = ValuePct;
    internal ReservePct ReserveRefillSlowPctOf(GroupKind Group)
        => GroupFor(Group).RefillSlowPct;
    internal void ReserveRefillSlowPctOf(GroupKind Group, ReservePct ValuePct)
        => GroupFor(Group).RefillSlowPct = ValuePct;

    internal ReservePct ReserveLegsPct
    {
        get => Legs.ReservePct;
        set => Legs.ReservePct = value;
    }
    internal ReservePct ReserveArmsPct
    {
        get => Arms.ReservePct;
        set => Arms.ReservePct = value;
    }
    internal ReservePct ReserveTrunkPct
    {
        get => Trunk.ReservePct;
        set => Trunk.ReservePct = value;
    }

    internal ReservePct ReserveRefillFastLegsPct
    {
        get => Legs.RefillFastPct;
        set => Legs.RefillFastPct = value;
    }
    internal ReservePct ReserveRefillSlowLegsPct
    {
        get => Legs.RefillSlowPct;
        set => Legs.RefillSlowPct = value;
    }
    internal ReservePct ReserveRefillFastArmsPct
    {
        get => Arms.RefillFastPct;
        set => Arms.RefillFastPct = value;
    }
    internal ReservePct ReserveRefillSlowArmsPct
    {
        get => Arms.RefillSlowPct;
        set => Arms.RefillSlowPct = value;
    }
    internal ReservePct ReserveRefillFastTrunkPct
    {
        get => Trunk.RefillFastPct;
        set => Trunk.RefillFastPct = value;
    }
    internal ReservePct ReserveRefillSlowTrunkPct
    {
        get => Trunk.RefillSlowPct;
        set => Trunk.RefillSlowPct = value;
    }

    /// <summary>The three tanks as one figure: their mean. Writing it sets all
    /// three, which is what a caller that thinks in one reserve wants.</summary>
    internal ReservePct ReservePct
    {
        get => ReservePct.FromRaw((Legs.ReservePct.Value + Arms.ReservePct.Value
            + Trunk.ReservePct.Value) / GroupCount);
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
    internal bool ExhaustedTrunk
    {
        get => Trunk.Exhausted;
        set => Trunk.Exhausted = value;
    }
    internal bool Exhausted
    {
        get => Legs.Exhausted || Arms.Exhausted || Trunk.Exhausted;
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
    internal void SetReserveAllPct(ReservePct ValuePct)
    {
        foreach (MuscleGroup Group in Groups) Group.ReservePct = ValuePct;
    }
    // --- strength, per group: three recovery pools each

    /// <summary>The deficit in one pool, in points.</summary>
    internal DosePct StrengthPoolPctOf(GroupKind Group, StrengthPool Pool)
        => GroupFor(Group).StrengthPoolPct(Pool);

    /// <summary>The deficit in one pool, in points.</summary>
    internal void StrengthPoolPctOf(GroupKind Group, StrengthPool Pool,
        DosePct ValuePct)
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

    internal StrengthPct StrengthLegsPct
    {
        get => Legs.StrengthPct;
        set => Legs.SetStrengthPct(value);
    }
    internal StrengthPct StrengthArmsPct
    {
        get => Arms.StrengthPct;
        set => Arms.SetStrengthPct(value);
    }
    internal StrengthPct StrengthTrunkPct
    {
        get => Trunk.StrengthPct;
        set => Trunk.SetStrengthPct(value);
    }

    // --- cross-group coupling

    internal bool CouplingArmedOf(GroupKind Group) => GroupFor(Group).CouplingArmed;
    internal WorldMinutes CouplingTimerMinOf(GroupKind Group)
        => GroupFor(Group).CouplingTimerMin;

    internal bool IsDrainedSource(GroupKind Group) => GroupFor(Group).IsDrained;

    /// <summary>How much this group's usable reserve is cut by the others being
    /// drained: 38% for the first, scaled by the drained group's mass, half
    /// again for each further drained group, capped at 60%. The group's own
    /// drain does not penalise itself.</summary>
    internal CapacityFrac CouplingPenaltyFrac(GroupKind Group)
    {
        double PenaltyFrac = 0.0;
        bool First = true;
        foreach (GroupKind Other in BodyState.AllGroups)
        {
            if (Other == Group) continue;
            bool Active = GroupFor(Other).IsDrained
                || (GroupFor(Other).CouplingArmed
                    && GroupFor(Other).CouplingTimerMin.Value > 0.0);
            if (!Active) continue;
            double ThisPenaltyFrac = Energy.CouplingPenaltyFrac.Value
                * Energy.CouplingMassFrac[Other];
            PenaltyFrac += First ? ThisPenaltyFrac
                : Energy.CouplingAdditionalFrac * ThisPenaltyFrac;
            First = false;
        }
        return CapacityFrac.FromRaw(PenaltyFrac > Energy.CouplingPenaltyMaxFrac.Value
            ? Energy.CouplingPenaltyMaxFrac.Value : PenaltyFrac);
    }
    /// <summary>Sets a group's coupling: whether its penalty is armed, and how
    /// much of the 15-min countdown is left.</summary>
    internal void SetCoupling(GroupKind Group, bool Armed, WorldMinutes RemainingMin)
        => GroupFor(Group).SetCoupling(Armed, RemainingMin);

    /// <summary>What the group's tank can actually be used for right now: the
    /// tank less the coupling penalty. The tank itself is not touched.</summary>
    internal ReservePct UsableReservePct(GroupKind Group)
        => ReservePct.FromRaw(GroupFor(Group).ReservePct.Value
            * (1.0 - CouplingPenaltyFrac(Group).Value));

    // --- the projections, read at the moment of asking; the instrument
    // tier's reads, internal to the assembly — the shell asks Body instead.

    /// <summary>Whether the group that carries an act can still produce the
    /// force it demands. A demand above current strength is refused, except for
    /// acts at or below the floor, which stay available at any strength. The
    /// comparison reads usable strength, so a drained partner can take an act
    /// away that the acting group's own state would still allow.</summary>
    internal bool CanPerformAct(ActKind Act)
    {
        GroupKind Group = Energy.LeadGroupFor(Act);
        DemandPct Demand = Energy.DemandOf(Act, Group);
        if (Demand.Value <= Energy.StrengthFloorPct.Value) return true;
        double UsableStrengthPct = StrengthPctOf(Group).Value
            * (1.0 - CouplingPenaltyFrac(Group).Value);
        return Demand.Value <= UsableStrengthPct;
    }

    /// <summary>The refusal read for the diary: an act is refused for force when
    /// it is above the floor and the acting group cannot pay it.</summary>
    internal bool IsRefusedForForce(ActKind Act)
        => !CanPerformAct(Act);

    /// <summary>The heaviest one-hand carry the arms can still hold: the
    /// reference carry costs 45% of fresh max at 20 kg, so the mass scales with
    /// what the arms have left.</summary>
    internal LoadKg HeaviestOneHandCarryKg =>
        LoadKg.FromRaw(StrengthPctOf(GroupKind.Arms).Value * 20.0
            / Energy.DemandPctFor(ActClass.HandCarry, DemandKind.OneHandCarry20Kg,
                GroupKind.Arms).Value);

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
        Parts.Add($"heaviest one-hand carry "
            + $"{HeaviestOneHandCarryKg.Value:0} kg");

        var Refused = new System.Collections.Generic.List<string>();
        foreach (var (Act, Name) in Energy.ReportedActs)
        {
            if (IsRefusedForForce(Act)) Refused.Add(Name);
        }
        Parts.Add(Refused.Count == 0
            ? "every reported act available"
            : "refused for force: " + string.Join(", ", Refused));

        foreach (GroupKind Group in new[] { GroupKind.Arms, GroupKind.Trunk })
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
        return WorstOf(Felt.Wind, MuscleGroup.WindBands.Length - 1)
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
    internal PowerW SupraLineDrainWattsOf(GroupKind Group)
        => GroupFor(Group).SupraLineDrainWatts;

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
        int Seed = FeltProse.SeedOf(G.SupraLineDrainWatts,
            G.ReservePct, G.StrengthPct, DamagePct);
        return FeltProse.Line(DescribeFeltOf(Group), FeltPartOf(Group), Seed);
    }

    private static FeltPart FeltPartOf(GroupKind Group) => Group switch
    {
        GroupKind.Arms => FeltPart.Grip,
        GroupKind.Trunk => FeltPart.Back,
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
    internal ReservePct CeilingPct(GroupKind Group)
    {
        double DamageMultiplierFrac = Group == GroupKind.Legs
            ? 1.0 - 0.5 * EimdPct.Value / 100.0
            : 1.0;
        double CeilingNowPct = GlycogenStorePct.Value * DamageMultiplierFrac;
        if (CeilingNowPct > 100.0) CeilingNowPct = 100.0;
        if (CeilingNowPct < Energy.BonkFloorPct.Value) CeilingNowPct = Energy.BonkFloorPct.Value;
        return ReservePct.FromRaw(CeilingNowPct);
    }

    /// <summary>Effective critical power in watts for the whole body: the
    /// fresh anchor modulated by glycogen (quadratic, endpoint -15% [V]),
    /// muscle damage (-0.4 per point of eimd [D]), and the circadian rhythm
    /// [D]. This is the legs' line, since the whole-body rate comes from
    /// leg-dominant work.</summary>
    internal PowerW CriticalPowerWatts(TodHours TodHours)
    {
        double ChoFrac = 1.0 - Energy.CpChoLossFrac
            * (1.0 - GlycogenStorePct.Value / 100.0)
            * (1.0 - GlycogenStorePct.Value / 100.0);
        double EimdFrac = 1.0 - 0.4 * EimdPct.Value / 100.0;
        return PowerW.FromRaw(Energy.CriticalPowerFreshWatts.Value * ChoFrac * EimdFrac * Energy.Circadian(TodHours));
    }

    /// <summary>The line one group drains against right now: its base
    /// rate, modulated by glycogen and the circadian rhythm, and scaled by
    /// the group's strength. Only the legs' line carries the damage factor.</summary>
    internal PowerW GroupLineWattsNow(GroupKind Group,
        TodHours TodHours)
    {
        double BaseWatts = Group == GroupKind.Legs
            ? CriticalPowerWatts(TodHours).Value
            : Energy.GroupLineWatts[Group].Value
                * Energy.Circadian(TodHours)
                * (1.0 - Energy.CpChoLossFrac
                    * (1.0 - GlycogenStorePct.Value / 100.0)
                    * (1.0 - GlycogenStorePct.Value / 100.0));
        return PowerW.FromRaw(BaseWatts * StrengthPctOf(Group).Value / Energy.StrengthFreshPct.Value);
    }

    /// <summary>The rate a group can still be asked for, given what its tank
    /// has in it. Coupling does not move the group's line — the critical power
    /// is unchanged — but it does cut how much of that line the group can
    /// reach, because the body withdraws drive earlier. This is the figure the
    /// pace cap and act refusal are solved against.</summary>
    internal PowerW WattsAtReserve(GroupKind Group,
        TodHours TodHours)
        => PowerW.FromRaw(GroupLineWattsNow(Group, TodHours).Value
            * UsableReservePct(Group).Value / 100.0);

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
        GradePct GradePct, TerrainFrac TerrainFrac, TodHours TodHours)
    {
        SpeedMps LegsCapMps = Energy.SpeedSustainableMps(LoadKg, GradePct, EimdPct,
            TerrainFrac.Value, WattsAtReserve(GroupKind.Legs, TodHours),
            GroupKind.Legs, ActClass.HandCarry);
        SpeedMps GripCapMps = Energy.SpeedSustainableMps(LoadKg, GradePct, EimdPct,
            TerrainFrac.Value, GroupLineWattsNow(GroupKind.Arms, TodHours),
            GroupKind.Arms, ActClass.HandCarry);
        SpeedMps TrunkCapMps = Energy.SpeedSustainableMps(LoadKg, GradePct, EimdPct,
            TerrainFrac.Value, GroupLineWattsNow(GroupKind.Trunk, TodHours),
            GroupKind.Trunk, ActClass.HandCarry);
        SpeedMps CapMps = LegsCapMps < GripCapMps ? LegsCapMps : GripCapMps;
        return TrunkCapMps < CapMps ? TrunkCapMps : CapMps;
    }

    // --- persistence and copying

    public BodyState Clone()
    {
        var Copy = new BodyState();
        Copy.Legs.CopyFrom(Legs);
        Copy.Arms.CopyFrom(Arms);
        Copy.Trunk.CopyFrom(Trunk);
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

    /// <summary>World-frozen persistence: the exact state values.</summary>
    public System.Collections.Generic.Dictionary<string, object> ToDictionary()
    {
        var Saved = new System.Collections.Generic.Dictionary<string, object>
        {
            ["GlycogenStorePct"] = GlycogenStorePct.Value,
            ["EimdPct"] = EimdPct.Value,
        };
        foreach (MuscleGroup Group in Groups)
        {
            Saved["Reserve" + Group.Kind + "Pct"] = Group.ReservePct.Value;
            Saved["ReserveRefillFast" + Group.Kind + "Pct"] = Group.RefillFastPct.Value;
            Saved["ReserveRefillSlow" + Group.Kind + "Pct"] = Group.RefillSlowPct.Value;
            Saved["Strength" + Group.Kind + "Pct"] = Group.StrengthPct.Value;
            Saved["CouplingArmed" + Group.Kind] = Group.CouplingArmed;
            Saved["CouplingTimer" + Group.Kind + "Min"] = Group.CouplingTimerMin.Value;
            foreach (StrengthPool Pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
            })
                Saved["Strength" + Group.Kind + Pool + "Pct"] =
                    Group.StrengthPoolPct(Pool).Value;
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
            GlycogenStorePct = GlycogenPct.Pct(System.Convert.ToDouble(d["GlycogenStorePct"])),
            EimdPct = EimdPct.Pct(System.Convert.ToDouble(d["EimdPct"])),
        };
        foreach (MuscleGroup Group in Restored.Groups)
        {
            Group.ReservePct =
                ReservePct.Pct(System.Convert.ToDouble(d["Reserve" + Group.Kind + "Pct"]));
            Group.RefillFastPct =
                ReservePct.Pct(System.Convert.ToDouble(d["ReserveRefillFast" + Group.Kind + "Pct"]));
            Group.RefillSlowPct =
                ReservePct.Pct(System.Convert.ToDouble(d["ReserveRefillSlow" + Group.Kind + "Pct"]));
            foreach (StrengthPool Pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
            })
                Group.WriteStrengthPoolPct(Pool,
                    DosePct.Pct(System.Convert.ToDouble(d["Strength" + Group.Kind + Pool + "Pct"])));
            Group.Exhausted = System.Convert.ToBoolean(d["Exhausted" + Group.Kind]);
            Group.PaceCapHeld = System.Convert.ToBoolean(d["PaceCapHeld" + Group.Kind]);
            Group.SetCoupling(
                System.Convert.ToBoolean(d["CouplingArmed" + Group.Kind]),
                WorldMinutes.FromRaw(System.Convert.ToDouble(d["CouplingTimer" + Group.Kind + "Min"])));
        }
        return Restored;
    }
}
