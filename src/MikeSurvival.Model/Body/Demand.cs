using System;

namespace MikeSurvival.Model;

/// <summary>Force-demand routing per act and muscle group over
/// <see cref="Energy.DemandTablePct"/>, including continuous load/grade
/// walking demands and alternating hand-carry duty scaling.</summary>
internal static class Demand
{
    /// <summary>The reference force demand of a named act on one group, as a
    /// percent of fresh maximal voluntary contraction (MVC).</summary>
    internal static DemandPct PercentFor(DemandKind kind,
        GroupKind group = GroupKind.Legs)
    {
        var (legsPct, armsPct, backPct) = Energy.DemandTablePct[kind];
        return group switch
        {
            GroupKind.Legs => legsPct,
            GroupKind.Arms => armsPct,
            _ => backPct,
        };
    }

    /// <summary>Whether an act's demand is an alternating one-hand carry
    /// drained at <see cref="Energy.AlternatingHandDutyFrac"/> of peak, or a
    /// sustained / concentric load drained at its full level.</summary>
    internal static bool IsAlternatingHandCarry(ActKind act) => act == ActKind.OneHandCarry;

    /// <summary>The effective force demand the strength-loss law drains for an
    /// act: continuous across load and grade for walking/marching, sustained
    /// full-level for holds, pulling, farmer's carry, and combat.</summary>
    internal static DemandPct Drain(ActKind act, GroupKind group,
        GradePct gradePct = default, LoadKg? carriedLoadKg = null)
        => DemandPct.Pct(
            Of(act, group, gradePct, carriedLoadKg).Percent()
            * (IsAlternatingHandCarry(act) ? Energy.AlternatingHandDutyFrac : Fraction.One));

    private static DemandKind KindFor(ActKind act, GroupKind group)
        => act switch
        {
            ActKind.PullCart => DemandKind.PullCart23Kg,
            ActKind.OneHandCarry => DemandKind.OneHandCarry20Kg,
            ActKind.FarmersCarry => DemandKind.FarmersCarry25Kg,
            ActKind.PackCarry => DemandKind.LoadedCarriage,
            ActKind.Fight => group == GroupKind.Arms ? DemandKind.FightArms : DemandKind.Fight,
            _ => throw new ArgumentOutOfRangeException(nameof(act), act,
                "Unexpected act kind in force-demand lookup."),
        };

    /// <summary>Unclamped force demand as a percent of fresh MVC (may exceed
    /// 100% for impossible loads so force-refusal gates reject arbitrary heavy
    /// masses). Passing <paramref name="carriedLoadKg"/> = null queries the
    /// act's reference mass; passing an explicit mass (including 0 kg) evaluates
    /// that exact load. Walking combines load (Blacker 2010, Machado 2024) and
    /// grade (Franz &amp; Kram 2012) continuously in quadrature.</summary>
    internal static Fraction RawPercentFor(ActKind act, GroupKind group,
        GradePct gradePct = default, LoadKg? carriedLoadKg = null)
    {
        if (act == ActKind.Walk || act == ActKind.LoadedMarch)
        {
            Fraction kg = carriedLoadKg.HasValue
                ? carriedLoadKg.Value.Kg().Max(Fraction.Zero)
                : (act == ActKind.LoadedMarch ? Fraction.Of(25.0) : Fraction.Zero);
            if (group == GroupKind.Back)
                return PackBackDemandPct(kg, gradePct);
            if (group == GroupKind.Legs)
            {
                Fraction levelPct = PercentFor(DemandKind.LevelWalk, GroupKind.Legs).Percent();
                Fraction march25Pct = PercentFor(DemandKind.LoadedMarch25Kg, GroupKind.Legs).Percent();
                Fraction loadAdd = (kg / Fraction.Of(25.0)) * (march25Pct - levelPct)
                    + HeavyOverloadPenaltyPct(kg, Fraction.Of(40.0), Fraction.Of(35.0), Fraction.Of(55.0));
                Fraction gradeAbs = gradePct.Abs().Percent();
                Fraction gradeAdd = ((gradeAbs / Fraction.Of(15.0)) * Fraction.Of(11.0))
                    .Min(Fraction.Of(15.0));
                // Quadrature combination matches published anchors (25 kg flat = 20%, Blacker 2010;
                // 15% unloaded grade = 16%, Franz & Kram 2012) without unphysical steep-load blowups.
                return levelPct + (loadAdd * loadAdd + gradeAdd * gradeAdd).Sqrt();
            }
            return Fraction.Zero;
        }
        if (act == ActKind.OneHandCarry && group == GroupKind.Arms)
        {
            if (!carriedLoadKg.HasValue)
                return PercentFor(DemandKind.OneHandCarry20Kg, GroupKind.Arms).Percent();
            Fraction kg = carriedLoadKg.Value.Kg().Max(Fraction.Zero);
            if (kg <= Fraction.Zero) return Fraction.Zero;
            Fraction ref20 = PercentFor(DemandKind.OneHandCarry20Kg, GroupKind.Arms).Percent();
            if (kg <= Fraction.Of(20.0))
                return ref20 * (kg / Fraction.Of(20.0));
            // Ramp steeply above 20 kg so fresh 100% MVC refusal matches FreshOneHandCarryMaxKg (26 kg).
            Fraction spanKg = (Energy.FreshOneHandCarryMaxKg.Kg() - Fraction.Of(20.0)).Max(Fraction.One);
            return ref20 + (Fraction.Of(100.0) - ref20) * ((kg - Fraction.Of(20.0)) / spanKg);
        }
        if (act == ActKind.PackCarry && group == GroupKind.Back)
        {
            Fraction kg = carriedLoadKg.HasValue
                ? carriedLoadKg.Value.Kg().Max(Fraction.Zero)
                : Fraction.Of(25.0);
            return PackBackDemandPct(kg, gradePct);
        }
        if (act == ActKind.LadderClimb)
        {
            Fraction kg = carriedLoadKg.HasValue
                ? carriedLoadKg.Value.Kg().Max(Fraction.Zero)
                : Fraction.Zero;
            Fraction overload = HeavyOverloadPenaltyPct(kg, Fraction.Of(30.0), Fraction.Of(25.0), Fraction.Of(60.0));
            if (group == GroupKind.Back)
            {
                if (kg <= Fraction.Zero) return Fraction.Zero;
                return PercentFor(DemandKind.LoadedCarriage, GroupKind.Back).Percent()
                    * (kg / Fraction.Of(25.0)) + overload;
            }
            Fraction basePct = PercentFor(DemandKind.LadderUp, group).Percent();
            return basePct * (Fraction.One + kg / Fraction.Of(40.0)) + overload;
        }
        return PercentFor(KindFor(act, group), group).Percent();
    }

    private static Fraction HeavyOverloadPenaltyPct(
        Fraction kg, Fraction thresholdKg, Fraction spanKg, Fraction scalePct)
    {
        if (kg <= thresholdKg) return Fraction.Zero;
        Fraction excessRatio = (kg - thresholdKg) / spanKg;
        return scalePct * excessRatio * excessRatio;
    }

    private static Fraction PackBackDemandPct(Fraction kg, GradePct gradePct)
    {
        if (kg <= Fraction.Zero) return Fraction.Zero;
        Fraction slopeFactor = Fraction.One + Fraction.Of(0.015) * gradePct.Abs().Percent();
        Fraction backPct = PercentFor(DemandKind.LoadedCarriage, GroupKind.Back).Percent()
            * (kg / Fraction.Of(25.0)) * slopeFactor;
        // Nonlinear spinal/postural overload above 40 kg so impossible loads refuse around ~75 kg.
        return backPct + HeavyOverloadPenaltyPct(kg, Fraction.Of(40.0), Fraction.Of(35.0), Fraction.Of(55.0));
    }

    internal static DemandPct Of(ActKind act, GroupKind group,
        GradePct gradePct = default, LoadKg? carriedLoadKg = null)
    {
        Fraction raw = RawPercentFor(act, group, gradePct, carriedLoadKg);
        return DemandPct.Pct(raw.LimitTo(Fraction.Zero, Fraction.Of(100.0)));
    }

    /// <summary>The primary muscle group an act's demand is checked against.</summary>
    internal static GroupKind CarryingGroupOf(ActKind act) => act switch
    {
        ActKind.PullCart => GroupKind.Arms,
        ActKind.OneHandCarry => GroupKind.Arms,
        ActKind.FarmersCarry => GroupKind.Arms,
        ActKind.PackCarry => GroupKind.Back,
        ActKind.Fight => GroupKind.Arms,
        _ => GroupKind.Legs,
    };
}
