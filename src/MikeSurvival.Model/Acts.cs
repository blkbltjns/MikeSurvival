namespace MikeSurvival.Model;

/// <summary>What kind of act is being billed. The class decides how an act's
/// metabolic watts are split across the three groups.</summary>
public enum ActClass
{
    Locomotion,
    Hauling,
    HandCarry,
    Combat,
}

/// <summary>The named acts the design table gives force demands for.</summary>
public enum DemandKind
{
    LevelWalk,
    LoadedMarch25Kg,
    SteepGrade15Pct,
    LadderUp,
    PushCart23Kg,
    OneHandCarry20Kg,
    FarmersCarry25Kg,
    LoadedCarriage,
    MultiDayFieldWork,
    CombatStrike,
    CombatStrikeArms,
}

/// <summary>The real acts the body performs, each wired to what it costs: the class
/// its metabolic watts split by, the force it demands from each group, and the
/// metabolic effort it bills.</summary>
public enum ActKind
{
    Walk,
    Run,
    LoadedMarch,
    LadderClimb,
    PushCart,
    OneHandCarry,
    FarmersCarry,
    LoadedCarriage,
    Strike,
}
