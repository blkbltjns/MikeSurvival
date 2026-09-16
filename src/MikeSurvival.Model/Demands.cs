namespace MikeSurvival.Model;

/// <summary>What each act asks of each group: the act-to-class and
/// act-to-demand-kind routing over the design table, the per-cycle drain,
/// and the group an act's demand is checked against. The table itself and
/// the ground threshold it reads sit on the <see cref="Energy"/> constants
/// surface.</summary>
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

    /// <summary>Whether an act's demand is a per-cycle peak, drained at
    /// <see cref="Energy.GaitCycleFrac"/> of itself, or a sustained load
    /// drained at its full level.</summary>
    internal static bool IsDrainedPerCycle(ActKind Act) => Act switch
    {
        ActKind.LoadedMarch => false,
        ActKind.PackCarry => false,
        ActKind.Fight => false,
        _ => true,
    };

    /// <summary>The demand the loss law actually drains for an act: the table's
    /// value for a sustained hold, and the cycle fraction of it for a
    /// gait-class cycle.</summary>
    internal static DemandPct Drain(ActKind Act, GroupKind Group,
        GradePct GradePct = default)
        => MikeSurvival.Model.DemandPct.Pct(Of(Act, Group, GradePct).Percent()
            * Fraction.Of(IsDrainedPerCycle(Act) ? Energy.GaitCycleFrac : 1.0));

    /// <summary>Which act class an act's metabolic watts split by.</summary>
    internal static ActClass ClassOf(ActKind Act) => Act switch
    {
        ActKind.Walk => ActClass.Locomotion,
        ActKind.LoadedMarch => ActClass.Locomotion,
        ActKind.LadderClimb => ActClass.Locomotion,
        ActKind.PullCart => ActClass.Pulling,
        ActKind.PackCarry => ActClass.Pulling,
        ActKind.OneHandCarry => ActClass.HandCarry,
        ActKind.FarmersCarry => ActClass.HandCarry,
        ActKind.Fight => ActClass.Fight,
        _ => ActClass.Fight,
    };

    /// <summary>The demand kind an act maps to, per group. A strike answers
    /// per group — one row for legs and back, one for arms — rather than
    /// by a single row.</summary>
    internal static DemandKind KindFor(ActKind Act, GroupKind Group,
        bool SteepGround = false)
        => Act switch
        {
            ActKind.Walk => SteepGround
                ? DemandKind.SteepGrade15Pct : DemandKind.LevelWalk,
            ActKind.LoadedMarch => DemandKind.LoadedMarch25Kg,
            ActKind.LadderClimb => DemandKind.LadderUp,
            ActKind.PullCart => DemandKind.PullCart23Kg,
            ActKind.OneHandCarry => DemandKind.OneHandCarry20Kg,
            ActKind.FarmersCarry => DemandKind.FarmersCarry25Kg,
            ActKind.PackCarry => DemandKind.LoadedCarriage,
            ActKind.Fight => Group switch
            {
                GroupKind.Arms => DemandKind.FightArms,
                GroupKind.Back => DemandKind.Fight,
                _ => DemandKind.Fight,
            },
            _ => Group switch
            {
                GroupKind.Arms => DemandKind.FightArms,
                _ => DemandKind.Fight,
            },
        };

    /// <summary>The force an act demands of one group, with the grade as an
    /// input: past <see cref="Energy.SteepGroundPct"/> a walk reads the
    /// steep-ground row instead of the level one, uphill or down.</summary>
    internal static DemandPct Of(ActKind Act, GroupKind Group,
        GradePct GradePct = default)
        => PercentFor(
            KindFor(Act, Group,
                GradePct.Abs() >= Energy.SteepGroundPct),
            Group);

    /// <summary>The group an act's demand is checked against: the one that
    /// carries it.</summary>
    internal static GroupKind CarryingGroupOf(ActKind Act) => Act switch
    {
        ActKind.PullCart => GroupKind.Arms,
        ActKind.OneHandCarry => GroupKind.Arms,
        ActKind.FarmersCarry => GroupKind.Arms,
        ActKind.PackCarry => GroupKind.Back,
        ActKind.Fight => GroupKind.Arms,
        _ => GroupKind.Legs,
    };
}
