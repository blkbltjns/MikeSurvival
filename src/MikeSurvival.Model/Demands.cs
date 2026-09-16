namespace MikeSurvival.Model;

/// <summary>What each act asks of each group: the design table read per
/// group, the act-to-class and act-to-demand-kind routing, the per-cycle
/// billing, and the group an act's demand is checked against. The table
/// itself and the ground threshold it reads stay on the <see cref="Energy"/>
/// constants surface.</summary>
internal static class Demand
{
    /// <summary>The force demand of a named act on one group, as a percent of
    /// fresh max.</summary>
    internal static DemandPct PercentFor(DemandKind Kind,
        GroupKind Group = GroupKind.Legs)
    {
        var (LegsPct, ArmsPct, BackPct) = Energy.DemandTablePct[Kind];
        return Group switch
        {
            GroupKind.Legs => LegsPct,
            GroupKind.Arms => ArmsPct,
            _ => BackPct,
        };
    }

    /// <summary>Whether an act's demand is a per-cycle peak, which bills at
    /// <see cref="Energy.GaitCycleFrac"/> of itself, or a sustained load, which bills
    /// its level outright. An act qualifies only when the table's figure is the
    /// peak of one cycle the act repeats: a carry is a step under load, so the
    /// step is what is billed. A march or a load carried on the back is the same
    /// load held for hours, not one cycle of it, and bills in full — otherwise
    /// four hours of marching with a pack would bill less than the floor and
    /// cost the legs and the trunk nothing at all.</summary>
    internal static bool IsGait(ActKind Act) => Act switch
    {
        ActKind.LoadedMarch => false,
        ActKind.LoadedCarriage => false,
        ActKind.Strike => false,
        _ => true,
    };

    /// <summary>The demand the loss law actually bills for an act: the table's
    /// value for a sustained hold, and the cycle fraction of it for a
    /// gait-class cycle.</summary>
    internal static DemandPct Billed(ActKind Act, GroupKind Group,
        GradePct GradePct = default)
        => MikeSurvival.Model.DemandPct.Pct(Of(Act, Group, GradePct).Percent()
            * Fraction.Of(IsGait(Act) ? Energy.GaitCycleFrac : 1.0));

    /// <summary>Which act class an act's metabolic watts split by.</summary>
    internal static ActClass ClassOf(ActKind Act) => Act switch
    {
        ActKind.Walk => ActClass.Locomotion,
        ActKind.Run => ActClass.Locomotion,
        ActKind.LoadedMarch => ActClass.Locomotion,
        ActKind.LadderClimb => ActClass.Locomotion,
        ActKind.PushCart => ActClass.Hauling,
        ActKind.LoadedCarriage => ActClass.Hauling,
        ActKind.OneHandCarry => ActClass.HandCarry,
        ActKind.FarmersCarry => ActClass.HandCarry,
        ActKind.Strike => ActClass.Combat,
        _ => ActClass.Combat,
    };

    /// <summary>The design's demand kind behind an act, per group. The strike is
    /// three rows in the design's table — legs 50, trunk 50, arms 60 — because a
    /// strike recruits the whole kinetic chain, so it is answered per group
    /// rather than by one row.</summary>
    internal static DemandKind KindFor(ActKind Act, GroupKind Group,
        bool SteepGround = false)
        => Act switch
        {
            ActKind.Walk => SteepGround
                ? DemandKind.SteepGrade15Pct : DemandKind.LevelWalk,
            ActKind.Run => DemandKind.SteepGrade15Pct,
            ActKind.LoadedMarch => DemandKind.LoadedMarch25Kg,
            ActKind.LadderClimb => DemandKind.LadderUp,
            ActKind.PushCart => DemandKind.PushCart23Kg,
            ActKind.OneHandCarry => DemandKind.OneHandCarry20Kg,
            ActKind.FarmersCarry => DemandKind.FarmersCarry25Kg,
            ActKind.LoadedCarriage => DemandKind.LoadedCarriage,
            ActKind.Strike => Group switch
            {
                GroupKind.Arms => DemandKind.CombatStrikeArms,
                GroupKind.Back => DemandKind.CombatStrike,
                _ => DemandKind.CombatStrike,
            },
            _ => Group switch
            {
                GroupKind.Arms => DemandKind.CombatStrikeArms,
                _ => DemandKind.CombatStrike,
            },
        };

    /// <summary>The force an act demands of one group. The gradient is an input
    /// because walking is one act whatever the ground under it, and climbing is
    /// not flat strolling: past <see cref="Energy.SteepGroundPct"/> a walk bills the
    /// steep-ground row instead of the level one, uphill or down.</summary>
    internal static DemandPct Of(ActKind Act, GroupKind Group,
        GradePct GradePct = default)
        => PercentFor(
            KindFor(Act, Group,
                GradePct.Abs() >= Energy.SteepGroundPct),
            Group);

    /// <summary>The group an act's demand is checked against: the one that
    /// carries it. A strike is checked on the arms, a cart on the arms, a
    /// carried load on the trunk, and everything moved on foot on the legs.</summary>
    internal static GroupKind CarryingGroupOf(ActKind Act) => Act switch
    {
        ActKind.PushCart => GroupKind.Arms,
        ActKind.OneHandCarry => GroupKind.Arms,
        ActKind.FarmersCarry => GroupKind.Arms,
        ActKind.LoadedCarriage => GroupKind.Back,
        ActKind.Strike => GroupKind.Arms,
        _ => GroupKind.Legs,
    };
}
