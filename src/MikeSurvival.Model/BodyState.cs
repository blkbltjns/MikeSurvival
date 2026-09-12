namespace MikeSurvival.Model;

/// <summary>The body's state, persisted per character and integrating on the
/// world clock. Holds the three muscle groups — each owning its own tank, its
/// own refill pools, its own strength pools and its own flags — the shared
/// fuel store (<see cref="GlycogenStore"/>, its own subsystem object) and the
/// damage, the whole-body aggregates, the coupling
/// penalty and the usable reserve it cuts, the clone, and the save. Restores
/// exactly at load (world-frozen persistence). The tick's cross-group
/// orchestration runs on <see cref="Body"/>,
/// which steps one BodyState.</summary>
public sealed class BodyState
{
    private const int GroupCount = 3;

    /// <summary>The body's groups, each first-class: it owns its per-group
    /// state and the intra-group transitions over it.</summary>
    public MuscleGroup Legs { get; }
    public MuscleGroup Arms { get; }
    public MuscleGroup Trunk { get; }

    /// <summary>The shared fuel store: its own subsystem object, whole-body
    /// by nature. It owns the store percent and the burn and refuel
    /// transitions; the body calls them in the tick's fixed order.</summary>
    public GlycogenStore Glycogen { get; } = new();

    /// <summary>The three groups, for iteration.</summary>
    public System.Collections.Generic.IReadOnlyList<MuscleGroup> Groups { get; }

    public BodyState()
    {
        Legs = new MuscleGroup(GroupKind.Legs);
        Arms = new MuscleGroup(GroupKind.Arms);
        Trunk = new MuscleGroup(GroupKind.Trunk);
        Groups = new System.Collections.ObjectModel.ReadOnlyCollection<MuscleGroup>(
            new[] { Legs, Arms, Trunk });
    }

    /// <summary>The group object a group kind names.</summary>
    public MuscleGroup GroupFor(GroupKind Group) => Group switch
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

    public ReservePct ReservePctOf(GroupKind Group) => GroupFor(Group).ReservePct;
    public void ReservePctOf(GroupKind Group, ReservePct ValuePct)
        => GroupFor(Group).ReservePct = ValuePct;
    public ReservePct ReserveRefillFastPctOf(GroupKind Group)
        => GroupFor(Group).RefillFastPct;
    public void ReserveRefillFastPctOf(GroupKind Group, ReservePct ValuePct)
        => GroupFor(Group).RefillFastPct = ValuePct;
    public ReservePct ReserveRefillSlowPctOf(GroupKind Group)
        => GroupFor(Group).RefillSlowPct;
    public void ReserveRefillSlowPctOf(GroupKind Group, ReservePct ValuePct)
        => GroupFor(Group).RefillSlowPct = ValuePct;

    public ReservePct ReserveLegsPct
    {
        get => Legs.ReservePct;
        set => Legs.ReservePct = value;
    }
    public ReservePct ReserveArmsPct
    {
        get => Arms.ReservePct;
        set => Arms.ReservePct = value;
    }
    public ReservePct ReserveTrunkPct
    {
        get => Trunk.ReservePct;
        set => Trunk.ReservePct = value;
    }

    public ReservePct ReserveRefillFastLegsPct
    {
        get => Legs.RefillFastPct;
        set => Legs.RefillFastPct = value;
    }
    public ReservePct ReserveRefillSlowLegsPct
    {
        get => Legs.RefillSlowPct;
        set => Legs.RefillSlowPct = value;
    }
    public ReservePct ReserveRefillFastArmsPct
    {
        get => Arms.RefillFastPct;
        set => Arms.RefillFastPct = value;
    }
    public ReservePct ReserveRefillSlowArmsPct
    {
        get => Arms.RefillSlowPct;
        set => Arms.RefillSlowPct = value;
    }
    public ReservePct ReserveRefillFastTrunkPct
    {
        get => Trunk.RefillFastPct;
        set => Trunk.RefillFastPct = value;
    }
    public ReservePct ReserveRefillSlowTrunkPct
    {
        get => Trunk.RefillSlowPct;
        set => Trunk.RefillSlowPct = value;
    }

    /// <summary>The three tanks as one figure: their mean. Writing it sets all
    /// three, which is what a caller that thinks in one reserve wants.</summary>
    public ReservePct ReservePct
    {
        get => ReservePct.FromRaw((Legs.ReservePct.Value + Arms.ReservePct.Value
            + Trunk.ReservePct.Value) / GroupCount);
        set
        {
            for (int i = 0; i < GroupCount; i++) Groups[i].ReservePct = value;
        }
    }

    // --- per-group exhaustion

    public bool ExhaustedOf(GroupKind Group) => GroupFor(Group).Exhausted;
    public void SetExhausted(GroupKind Group, bool Value)
        => GroupFor(Group).Exhausted = Value;

    public bool ExhaustedLegs
    {
        get => Legs.Exhausted;
        set => Legs.Exhausted = value;
    }
    public bool ExhaustedArms
    {
        get => Arms.Exhausted;
        set => Arms.Exhausted = value;
    }
    public bool ExhaustedTrunk
    {
        get => Trunk.Exhausted;
        set => Trunk.Exhausted = value;
    }
    public bool Exhausted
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
    public bool PaceCapHeldOf(GroupKind Group) => GroupFor(Group).PaceCapHeld;

    /// <summary>Clears every group's held pace cap. The body's rest does that;
    /// a caller that stops the effort does too.</summary>
    public void ClearPaceCapHeld()
    {
        foreach (MuscleGroup Group in Groups) Group.PaceCapHeld = false;
    }

    /// <summary>Sets every tank to the same figure. One value for three tanks,
    /// for callers that think in a single reserve.</summary>
    public void SetReserveAllPct(ReservePct ValuePct)
    {
        foreach (MuscleGroup Group in Groups) Group.ReservePct = ValuePct;
    }
    // --- strength, per group: three recovery pools each

    /// <summary>The deficit in one pool, in points.</summary>
    public DosePct StrengthPoolPctOf(GroupKind Group, StrengthPool Pool)
        => GroupFor(Group).StrengthPoolPct(Pool);

    /// <summary>The deficit in one pool, in points.</summary>
    public void StrengthPoolPctOf(GroupKind Group, StrengthPool Pool,
        DosePct ValuePct)
        => GroupFor(Group).WriteStrengthPoolPct(Pool, ValuePct);

    /// <summary>What the group can do right now: fresh max less the sum of its
    /// three pools.</summary>
    public StrengthPct StrengthPctOf(GroupKind Group)
        => GroupFor(Group).StrengthPct;

    /// <summary>Puts the group at a given strength by writing the whole deficit
    /// into the mid pool, leaving the other two alone. Used to construct a
    /// state, not to integrate one.</summary>
    public void StrengthPctOf(GroupKind Group, StrengthPct ValuePct)
        => GroupFor(Group).SetStrengthPct(ValuePct);

    public StrengthPct StrengthLegsPct
    {
        get => Legs.StrengthPct;
        set => Legs.SetStrengthPct(value);
    }
    public StrengthPct StrengthArmsPct
    {
        get => Arms.StrengthPct;
        set => Arms.SetStrengthPct(value);
    }
    public StrengthPct StrengthTrunkPct
    {
        get => Trunk.StrengthPct;
        set => Trunk.SetStrengthPct(value);
    }

    // --- cross-group coupling

    public bool CouplingArmedOf(GroupKind Group) => GroupFor(Group).CouplingArmed;
    public WorldMinutes CouplingTimerMinOf(GroupKind Group)
        => GroupFor(Group).CouplingTimerMin;

    public bool IsDrainedSource(GroupKind Group) => GroupFor(Group).IsDrained;

    /// <summary>How much this group's usable reserve is cut by the others being
    /// drained: 38% for the first, scaled by the drained group's mass, half
    /// again for each further drained group, capped at 60%. The group's own
    /// drain does not penalise itself.</summary>
    public CapacityFrac CouplingPenaltyFrac(GroupKind Group)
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
    public void SetCoupling(GroupKind Group, bool Armed, WorldMinutes RemainingMin)
        => GroupFor(Group).SetCoupling(Armed, RemainingMin);

    /// <summary>What the group's tank can actually be used for right now: the
    /// tank less the coupling penalty. The tank itself is not touched.</summary>
    public ReservePct UsableReservePct(GroupKind Group)
        => ReservePct.FromRaw(GroupFor(Group).ReservePct.Value
            * (1.0 - CouplingPenaltyFrac(Group).Value));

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
    public GlycogenPct GlycogenStorePct
    {
        get => Glycogen.StorePct;
        set => Glycogen.StorePct = value;
    }
    public EimdPct EimdPct { get; set; } = EimdPct.Zero;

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
