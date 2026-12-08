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

    /// <summary>Whether an act's demand is an intermittent hand-switching carry
    /// drained at <see cref="Energy.GaitCycleFrac"/> of peak, or a sustained /
    /// concentric load drained at its full level.</summary>
    internal static bool IsDrainedPerCycle(ActKind Act) => Act switch
    {
        ActKind.OneHandCarry => true,
        _ => false,
    };

    /// <summary>The effective demand the strength loss law drains for an act:
    /// continuous across load and grade for walking/marching, sustained full-level
    /// for ladders, pulling, farmer's carry, and fighting.</summary>
    internal static DemandPct Drain(ActKind Act, GroupKind Group,
        GradePct GradePct = default, LoadKg? PackKg = null)
        => DemandPct.Pct(
            Of(Act, Group, GradePct, PackKg).Percent()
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

    /// <summary>The force an act demands of one group, with the grade and
    /// the carried pack as inputs. A walk's legs demand scales with the
    /// pack: zero load sits on the level-walk row, the 25 kg pack sits on
    /// the loaded-march row, and the weights between take the straight
    /// line between them — the two ends are the published measurements
    /// (unloaded walking costs no measurable strength; 25 kg for 2 h at
    /// 6.5 km/h costs about 20% of knee-extensor force — Blacker 2010,
    /// Aviat Space Environ Med 81:745-753; Machado et al. 2024, Hum Mov
    /// 25(2):36-52, the systematic review whose five studies those
    /// endpoints come from). The grade then climbs from the load-scaled
    /// level demand toward the steep-ground row, in proportion to the
    /// grade's own steepness: leg effort rises continuously with grade
    /// (Franz & Kram 2012, the steep row's own anchor), so there is no
    /// flat-to-steep threshold — an 8% climb charges part-way up the same
    /// line a 15% one tops out on. Uphill and down charge the same blend;
    /// the descent's own extra cost is the damage law's, not this one's.</summary>
    /// <summary>Unclamped force demand as a percent of fresh max (may exceed 100%
    /// for impossible loads so force-refusal gates reject arbitrary heavy masses).
    /// Passing <paramref name="PackKg"/> = null queries the act's reference mass;
    /// passing an explicit mass (including 0 kg) evaluates that exact load.</summary>
    internal static Fraction RawPercentFor(ActKind Act, GroupKind Group,
        GradePct GradePct = default, LoadKg? PackKg = null)
    {
        if (Act == ActKind.Walk || Act == ActKind.LoadedMarch)
        {
            Fraction kg = PackKg.HasValue
                ? PackKg.Value.Kg().Max(Fraction.Zero)
                : (Act == ActKind.LoadedMarch ? Fraction.Of(25.0) : Fraction.Zero);
            if (Group == GroupKind.Back)
            {
                if (kg <= Fraction.Zero) return Fraction.Zero;
                Fraction gradeAbs = GradePct.Abs().Percent();
                Fraction slopeFactor = Fraction.One + Fraction.Of(0.015) * gradeAbs;
                Fraction backPct = PercentFor(DemandKind.LoadedCarriage, GroupKind.Back).Percent()
                    * (kg / Fraction.Of(25.0)) * slopeFactor;
                // Nonlinear spinal/postural overload above 40 kg so impossible loads refuse around ~75 kg.
                if (kg > Fraction.Of(40.0))
                    backPct += Fraction.Of(55.0)
                        * ((kg - Fraction.Of(40.0)) / Fraction.Of(35.0)).Pow(Fraction.Of(2.0));
                return backPct;
            }
            if (Group == GroupKind.Legs)
            {
                Fraction levelPct = PercentFor(DemandKind.LevelWalk, GroupKind.Legs).Percent();
                Fraction march25Pct = PercentFor(DemandKind.LoadedMarch25Kg, GroupKind.Legs).Percent();
                Fraction loadAdd = (kg / Fraction.Of(25.0)) * (march25Pct - levelPct);
                if (kg > Fraction.Of(40.0))
                    loadAdd += Fraction.Of(55.0)
                        * ((kg - Fraction.Of(40.0)) / Fraction.Of(35.0)).Pow(Fraction.Of(2.0));
                Fraction gradeAbs = GradePct.Abs().Percent();
                Fraction gradeAdd = ((gradeAbs / Fraction.Of(15.0)) * Fraction.Of(11.0))
                    .Min(Fraction.Of(15.0));
                // Combine load and grade in quadrature so each matches its published anchor
                // (25 kg flat = 20%, Blacker 2010; 15% unloaded = 16%, Franz & Kram 2012)
                // without triggering unphysical 50%/h superlinear explosions on steep loaded climbs.
                return levelPct + (loadAdd * loadAdd + gradeAdd * gradeAdd).Sqrt();
            }
            return Fraction.Zero;
        }
        if (Act == ActKind.OneHandCarry && Group == GroupKind.Arms)
        {
            if (!PackKg.HasValue)
                return PercentFor(DemandKind.OneHandCarry20Kg, GroupKind.Arms).Percent();
            Fraction kg = PackKg.Value.Kg().Max(Fraction.Zero);
            if (kg <= Fraction.Zero) return Fraction.Zero;
            Fraction ref20 = PercentFor(DemandKind.OneHandCarry20Kg, GroupKind.Arms).Percent();
            if (kg <= Fraction.Of(20.0))
                return ref20 * (kg / Fraction.Of(20.0));
            // Ramp steeply above 20 kg so fresh 100% MVC refusal matches FreshOneHandCarryMaxKg (26 kg).
            Fraction spanKg = (Energy.FreshOneHandCarryMaxKg.Kg() - Fraction.Of(20.0)).Max(Fraction.One);
            return ref20 + (Fraction.Of(100.0) - ref20) * ((kg - Fraction.Of(20.0)) / spanKg);
        }
        if (Act == ActKind.PackCarry && Group == GroupKind.Back)
        {
            Fraction gradeAbs = GradePct.Abs().Percent();
            Fraction slopeFactor = Fraction.One + Fraction.Of(0.015) * gradeAbs;
            Fraction kg = PackKg.HasValue
                ? PackKg.Value.Kg().Max(Fraction.Zero)
                : Fraction.Of(25.0);
            if (kg <= Fraction.Zero) return Fraction.Zero;
            Fraction pct = PercentFor(DemandKind.LoadedCarriage, GroupKind.Back).Percent()
                * (kg / Fraction.Of(25.0)) * slopeFactor;
            if (kg > Fraction.Of(40.0))
                pct += Fraction.Of(55.0)
                    * ((kg - Fraction.Of(40.0)) / Fraction.Of(35.0)).Pow(Fraction.Of(2.0));
            return pct;
        }
        if (Act == ActKind.LadderClimb)
        {
            Fraction kg = PackKg.HasValue
                ? PackKg.Value.Kg().Max(Fraction.Zero)
                : Fraction.Zero;
            if (Group == GroupKind.Back)
            {
                if (kg <= Fraction.Zero) return Fraction.Zero;
                Fraction backPct = PercentFor(DemandKind.LoadedCarriage, GroupKind.Back).Percent()
                    * (kg / Fraction.Of(25.0));
                if (kg > Fraction.Of(30.0))
                    backPct += Fraction.Of(60.0)
                        * ((kg - Fraction.Of(30.0)) / Fraction.Of(25.0)).Pow(Fraction.Of(2.0));
                return backPct;
            }
            Fraction basePct = PercentFor(DemandKind.LadderUp, Group).Percent();
            Fraction climbPct = basePct * (Fraction.One + kg / Fraction.Of(40.0));
            if (kg > Fraction.Of(30.0))
                climbPct += Fraction.Of(60.0)
                    * ((kg - Fraction.Of(30.0)) / Fraction.Of(25.0)).Pow(Fraction.Of(2.0));
            return climbPct;
        }
        return PercentFor(KindFor(Act, Group), Group).Percent();
    }

    internal static DemandPct Of(ActKind Act, GroupKind Group,
        GradePct GradePct = default, LoadKg? PackKg = null)
    {
        Fraction raw = RawPercentFor(Act, Group, GradePct, PackKg);
        return DemandPct.Pct(raw.LimitTo(Fraction.Zero, Fraction.Of(100.0)));
    }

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
