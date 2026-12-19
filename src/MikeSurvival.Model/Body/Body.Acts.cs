using System;

namespace MikeSurvival.Model;

public sealed partial class Body
{
    // --- performing acts

    /// <summary>Standing at rest, awake or asleep. Drains nothing: glycogen
    /// refuels and strength pools recover.</summary>
    public PerformResult Perform(Stand act, SimContext ctx,
        WorldHours elapsedWorldHours)
        => RunTick(BuildInputs(act, ctx), elapsedWorldHours);

    /// <summary>Eating a balanced mixed meal (50/30/20 carb/fat/protein): lands
    /// in the stomach and digests over the following hours. Advances no world time.</summary>
    public PerformResult Perform(Eat act)
    {
        if (act.FoodKcal <= EnergyKcal.Zero)
            return new PerformResult(Performed: true, "", SpeedMps.Zero, null);
        if (_state.FoodOnBoardKcal + act.FoodKcal > NutritionStore.StomachCapacityKcal)
            return PerformResult.Refused("stomach is too full to eat more right now");
        _state.Nutrition.AddMixedMeal(act.FoodKcal);
        _state.RecomputeDynamicMass();
        return new PerformResult(Performed: true, "", SpeedMps.Zero, null);
    }

    /// <summary>Eating a macro-specified meal with optional moisture and sodium.
    /// Advances no world time.</summary>
    public PerformResult Perform(EatMeal act)
    {
        EnergyKcal carb = act.CarbKcal > EnergyKcal.Zero ? act.CarbKcal : EnergyKcal.Zero;
        EnergyKcal fat = act.FatKcal > EnergyKcal.Zero ? act.FatKcal : EnergyKcal.Zero;
        EnergyKcal prot = act.ProteinKcal > EnergyKcal.Zero ? act.ProteinKcal : EnergyKcal.Zero;
        VolumeL water = act.WaterL > VolumeL.Zero ? act.WaterL : VolumeL.Zero;
        MassKg sodium = act.SodiumMassKg > MassKg.Zero ? act.SodiumMassKg : MassKg.Zero;
        EnergyKcal total = carb + fat + prot;
        if (total > EnergyKcal.Zero
            && _state.FoodOnBoardKcal + total > NutritionStore.StomachCapacityKcal)
            return PerformResult.Refused("stomach is too full to eat more right now");
        if (water > VolumeL.Zero
            && _state.Hydration.GutWaterL + water > HydrationState.MaxGutWaterL)
            return PerformResult.Refused("stomach is too full to take in more fluid right now");

        _state.Nutrition.AddMacros(carb, fat, prot);
        if (water > VolumeL.Zero || sodium > MassKg.Zero)
            _state.Hydration.TryDrink(water, sodium, out _);
        _state.RecomputeDynamicMass();
        return new PerformResult(Performed: true, "", SpeedMps.Zero, null);
    }

    /// <summary>Drinking water (optionally with dissolved sodium). Refused if
    /// stomach fluid capacity would overflow. Advances no world time.</summary>
    public PerformResult Perform(Drink act)
    {
        if (!_state.Hydration.TryDrink(act.WaterL, act.SodiumMassKg, out string reason))
            return PerformResult.Refused(reason);
        _state.RecomputeDynamicMass();
        return new PerformResult(Performed: true, "", SpeedMps.Zero, null);
    }

    /// <summary>Walking with optional pack load and grade. Shares identical
    /// locomotion physics with <see cref="March"/>.</summary>
    public PerformResult Perform(Walk act, SimContext ctx,
        WorldHours elapsedWorldHours)
        => RefusalFor(act) is { } refusal ? refusal
            : RunTick(BuildInputs(act, ctx), elapsedWorldHours);

    /// <summary>Loaded march: named alias for walking with a heavy pack (&gt;= 10 kg),
    /// sharing identical locomotion and force-demand physics with <see cref="Walk"/>.</summary>
    public PerformResult Perform(March act, SimContext ctx,
        WorldHours elapsedWorldHours)
        => RefusalFor(act) is { } refusal ? refusal
            : RunTick(BuildInputs(act, ctx), elapsedWorldHours);

    /// <summary>One-hand carry: moving combines walk on legs with carry on arms;
    /// standing (pace &lt;= 0) is a sustained isometric grip hold on the arms.</summary>
    public PerformResult Perform(HandCarry act, SimContext ctx,
        WorldHours elapsedWorldHours)
        => RefusalFor(act) is { } refusal ? refusal
            : RunTick(BuildInputs(act, ctx), elapsedWorldHours);

    /// <summary>Instantaneous supra-critical-power impulse on the legs' anaerobic
    /// reserve. Advances no world time.
    /// Refused while asleep, exhausted, out of fuel, or if the impulse would cross
    /// the exhaustion floor.</summary>
    public PerformResult Perform(Jump act, SimContext ctx)
    {
        if (ctx.Sleeping)
            return PerformResult.Refused("cannot jump while asleep");
        if (_state.ExhaustedOf(GroupKind.Legs))
            return PerformResult.Refused("refused — the legs are exhausted");
        if (_state.IsOutOfFuel)
            return PerformResult.Refused("no — out of fuel");
        if (_state.UsableReservePct(GroupKind.Legs) - Energy.JumpDrainPct
            <= Energy.ExhaustionEntryPct)
            return PerformResult.Refused(FormattableString.Invariant(
                $"no — the jump would leave your legs too empty to keep going: it would take them past the {Energy.ExhaustionEntryPct.Percent():0}% empty mark"));

        _state.ReserveLegsPct -= Energy.JumpDrainPct;
        _state.Legs.RefillFastPct = ReserveTankPct.Zero;
        _state.Legs.RefillSlowPct = ReserveTankPct.Zero;
        return new PerformResult(true, "", SpeedMps.Zero, null);
    }

    // --- initiation force gate

    private PerformResult? RefusalFor(Walk act)
        => RefusalForLocomotion(ActKind.Walk, act.AskedPaceMps, act.GradePct, act.PackKg);

    private PerformResult? RefusalFor(March act)
        => RefusalForLocomotion(ActKind.LoadedMarch, act.AskedPaceMps, act.GradePct, act.PackKg);

    private PerformResult? RefusalForLocomotion(
        ActKind kind, SpeedMps askedPaceMps, GradePct gradePct, LoadKg packKg)
    {
        if (askedPaceMps > MovingEpsilonMps)
        {
            PerformResult? legRefusal = RawStrengthGate(
                GroupKind.Legs,
                Demand.RawPercentFor(kind, GroupKind.Legs, gradePct, packKg),
                kind);
            if (legRefusal is not null) return legRefusal;
        }
        if (packKg > LoadKg.Zero)
        {
            PerformResult? backRefusal = RawStrengthGate(
                GroupKind.Back,
                Demand.RawPercentFor(kind, GroupKind.Back, gradePct, packKg),
                ActKind.PackCarry);
            if (backRefusal is not null) return backRefusal;
        }
        return null;
    }

    private PerformResult? RefusalFor(HandCarry act)
    {
        // Unified one-hand carry initiation gate shared across standing holds, walking
        // carries, and CanPerformAct(OneHandCarry): 20 kg = 45% MVC, 26 kg = 100% MVC,
        // without the 12% locomotion floor bypass so 0% arms refuses any > 0 kg load.
        if (act.CarriedKg > LoadKg.Zero)
        {
            Fraction coldGrip = _state.Thermal.ColdGripMultiplier();
            Fraction rawArmDemand = Demand.RawPercentFor(
                ActKind.OneHandCarry, GroupKind.Arms, act.GradePct, act.CarriedKg);
            if (!_state.CanPerformRawDemandPct(GroupKind.Arms, rawArmDemand, coldGrip, bypassFloor: true))
                return PerformResult.Refused(ForceRefusalMessage(rawArmDemand, ActKind.OneHandCarry));
        }

        if (act.AskedPaceMps > MovingEpsilonMps)
        {
            LoadKg totalLoad = LoadKg.Kg(act.CarriedKg.Kg() + act.PackKg.Kg());
            PerformResult? legRefusal = RawStrengthGate(
                GroupKind.Legs,
                Demand.RawPercentFor(ActKind.Walk, GroupKind.Legs, act.GradePct, totalLoad),
                ActKind.Walk);
            if (legRefusal is not null) return legRefusal;
        }
        if (act.PackKg > LoadKg.Zero)
        {
            PerformResult? backRefusal = RawStrengthGate(
                GroupKind.Back,
                Demand.RawPercentFor(ActKind.PackCarry, GroupKind.Back, act.GradePct, act.PackKg),
                ActKind.PackCarry);
            if (backRefusal is not null) return backRefusal;
        }
        return null;
    }

    private PerformResult? RawStrengthGate(GroupKind group, Fraction rawDemandPct, ActKind kind)
        => _state.CanPerformRawDemandPct(group, rawDemandPct) ? null
            : PerformResult.Refused(ForceRefusalMessage(rawDemandPct, kind));

    private static string ForceRefusalMessage(Fraction rawDemandPct, ActKind kind)
        => rawDemandPct > Fraction.Of(100.0)
            ? $"too heavy right now: {NameOf(kind)}"
            : $"too fatigued right now: {NameOf(kind)}";

    private static string NameOf(ActKind kind)
    {
        if (kind == ActKind.PackCarry) return "pack carry";
        if (kind == ActKind.Walk) return "walk";
        if (kind == ActKind.OneHandCarry) return "one-hand carry";
        foreach (var (candidate, name) in BodyFeltTables.ReportedActs)
            if (candidate == kind) return name;
        return kind.ToString().ToLowerInvariant();
    }

    internal string RefusalReason(Walk act)
        => RefusalFor(act) is { } refusal ? refusal.RefusalReason : "";
    internal string RefusalReason(March act)
        => RefusalFor(act) is { } refusal ? refusal.RefusalReason : "";
    internal string RefusalReason(HandCarry act)
        => RefusalFor(act) is { } refusal ? refusal.RefusalReason : "";

    // --- act lowering

    private static SimInputs FromContext(SimContext ctx) => new()
    {
        SurfaceName = ctx.SurfaceName,
        FoodFrac = ctx.FoodFraction,
        AmbientHydration = ctx.AmbientHydration,
        Environment = ctx.Environment,
        Sleeping = ctx.Sleeping,
        HourOfDay = ctx.HourOfDay,
        OverrideTerrainMultiplier = ctx.OverrideTerrainMultiplier,
        OverrideTerrainIncludesLoadSinkage = ctx.OverrideTerrainIncludesLoadSinkage,
        OverrideMaxSpeedMps = ctx.OverrideMaxSpeedMps,
        DemandPerGroupPct = (DemandPct.Zero, DemandPct.Zero, DemandPct.Zero),
    };

    private static SimInputs BuildInputs(Stand act, SimContext ctx) => FromContext(ctx);

    private static SimInputs BuildInputs(Walk act, SimContext ctx)
        => BuildLocomotionInputs(ActKind.Walk, act.AskedPaceMps, act.GradePct, act.PackKg, ctx);

    private static SimInputs BuildInputs(March act, SimContext ctx)
        => BuildLocomotionInputs(ActKind.LoadedMarch, act.AskedPaceMps, act.GradePct, act.PackKg, ctx);

    private static SimInputs BuildLocomotionInputs(ActKind kind, SpeedMps askedPaceMps,
        GradePct gradePct, LoadKg packKg, SimContext ctx)
    {
        SimInputs inputs = FromContext(ctx);
        inputs.SpeedMps = askedPaceMps;
        inputs.GradePct = gradePct;
        inputs.LoadKg = packKg;
        bool moving = askedPaceMps > MovingEpsilonMps;
        inputs.DemandPerGroupPct = (
            moving ? Demand.Drain(kind, GroupKind.Legs, gradePct, packKg) : DemandPct.Zero,
            DemandPct.Zero,
            moving || packKg > LoadKg.Zero
                ? Demand.Drain(kind, GroupKind.Back, gradePct, packKg)
                : DemandPct.Zero);
        return inputs;
    }

    private static SimInputs BuildInputs(HandCarry act, SimContext ctx)
    {
        SimInputs inputs = FromContext(ctx);
        inputs.SpeedMps = act.AskedPaceMps;
        inputs.GradePct = act.GradePct;
        LoadKg totalLoad = LoadKg.Kg(act.CarriedKg.Kg() + act.PackKg.Kg());
        inputs.LoadKg = totalLoad;
        inputs.HandCarryKg = act.CarriedKg;
        bool movingCarry = act.AskedPaceMps > MovingEpsilonMps;
        inputs.DemandPerGroupPct = (
            movingCarry
                ? Demand.Drain(ActKind.Walk, GroupKind.Legs, act.GradePct, totalLoad)
                : DemandPct.Zero,
            // Standing motionless hold is a sustained isometric grip (full level);
            // moving carry models alternating hands / brief pauses via AlternatingHandDutyFrac.
            movingCarry
                ? Demand.Drain(ActKind.OneHandCarry, GroupKind.Arms, act.GradePct, act.CarriedKg)
                : Demand.Of(ActKind.OneHandCarry, GroupKind.Arms, act.GradePct, act.CarriedKg),
            act.PackKg > LoadKg.Zero
                ? Demand.Drain(ActKind.PackCarry, GroupKind.Back, act.GradePct, act.PackKg)
                : DemandPct.Zero);
        return inputs;
    }

    private PerformResult RunTick(SimInputs inputs, WorldHours elapsedWorldHours)
    {
        Snapshot snap = TakeStep(inputs, elapsedWorldHours);
        return new PerformResult(true, "", snap.SpeedMps, snap);
    }
}
