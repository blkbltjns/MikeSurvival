using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MikeSurvival.Model;

/// <summary>Value triple indexed by <see cref="GroupKind"/> (Legs, Arms, Back).</summary>
internal readonly struct GroupTriple<T>
{
    public T Legs { get; }
    public T Arms { get; }
    public T Back { get; }

    public GroupTriple(T legs, T arms, T back)
    {
        Legs = legs;
        Arms = arms;
        Back = back;
    }

    public T this[GroupKind kind] => kind switch
    {
        GroupKind.Arms => Arms,
        GroupKind.Back => Back,
        _ => Legs,
    };

    public GroupTriple<T> With(GroupKind kind, T value) => kind switch
    {
        GroupKind.Arms => new GroupTriple<T>(Legs, value, Back),
        GroupKind.Back => new GroupTriple<T>(Legs, Arms, value),
        _ => new GroupTriple<T>(value, Arms, Back),
    };

    public T[] ToArray() => new[] { Legs, Arms, Back };
}

/// <summary>The body's state, persisted per character and integrating on the
/// world clock. Holds the three muscle groups, the shared fuel store
/// (<see cref="GlycogenStore"/>), muscle damage, whole-body aggregates, and
/// vital subsystems; the clone and the save restore exactly at load.
/// The tick's cross-group orchestration runs on <see cref="Body"/>, which
/// steps one BodyState; the projections (per-group refill caps, sustainable
/// critical power, group limits, usable reserve, act refusal, capability report)
/// and cross-group solves read the state at the moment of asking and store nothing.
///
/// Every read and write on the state is internal, reachable by tests and harness
/// through InternalsVisibleTo. The shell's public API is <see cref="Body"/>.
/// The persisted dictionary and its restore stay public: a save is data.</summary>
internal sealed partial class BodyState
{
    private const int GroupCount = 3;

    /// <summary>The body's groups, each owning its per-group state and intra-group transitions.</summary>
    internal MuscleGroup Legs { get; }
    internal MuscleGroup Arms { get; }
    internal MuscleGroup Back { get; }

    /// <summary>The shared muscle glycogen fuel store.</summary>
    internal GlycogenStore Glycogen { get; } = new();

    /// <summary>Macro-aware stomach digestion, liver glycogen, fat, and lean mass.</summary>
    internal NutritionStore Nutrition { get; } = new();

    /// <summary>Current clothing insulation, wind/water resistance, and wetness.</summary>
    public ClothingState Clothing { get; } = new();

    /// <summary>Two-node core and skin thermoregulation state.</summary>
    internal ThermalState Thermal { get; } = new();

    /// <summary>Total body water, exchangeable sodium, and stomach fluid state.</summary>
    internal HydrationState Hydration { get; } = new();

    /// <summary>Heart rate, breathing rate, and tunnel vision state.</summary>
    internal CardioState Cardio { get; } = new();

    /// <summary>The three muscle groups, for iteration.</summary>
    internal IReadOnlyList<MuscleGroup> Groups { get; }

    public BodyState()
    {
        Legs = new MuscleGroup(GroupKind.Legs);
        Arms = new MuscleGroup(GroupKind.Arms);
        Back = new MuscleGroup(GroupKind.Back);
        Groups = new ReadOnlyCollection<MuscleGroup>(new[] { Legs, Arms, Back });
    }

    /// <summary>The group object named by <paramref name="group"/>.</summary>
    internal MuscleGroup GroupFor(GroupKind group) => group switch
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
    /// generic overload on netstandard2.1, so this list is explicit.</summary>
    public static readonly GroupKind[] AllGroups =
    {
        GroupKind.Legs,
        GroupKind.Arms,
        GroupKind.Back,
    };

    // --- whole-body persisted aggregates

    /// <summary>Current body mass (defaults to the 80 kg reference). Dynamic
    /// state so dehydration and multi-day mass loss scale locomotion and
    /// metabolism without mutating static constants.</summary>
    internal MassKg BodyMassKg { get; set; } = Energy.ReferenceBodyMassKg;

    /// <summary>Muscle glycogen store percent, backed by <see cref="Glycogen"/>.</summary>
    internal GlycogenPct GlycogenStorePct
    {
        get => Glycogen.StorePct;
        set => Glycogen.StorePct = value;
    }

    /// <summary>Downhill eccentric muscle damage severity in [0%, 100%].</summary>
    internal MuscleDamagePct MuscleDamagePct { get; set; } = MuscleDamagePct.Zero;

    /// <summary>Walked hours since the last sleep, zeroed by sleep and read by
    /// the legs' day-band felt table.</summary>
    internal WorldHours WalkedSinceSleepHours { get; set; } = WorldHours.Zero;

    /// <summary>Food energy eaten and not yet digested, in kilocalories on board.
    /// Backed by the macro-aware stomach compartments in <see cref="Nutrition"/>.</summary>
    internal EnergyKcal FoodOnBoardKcal
    {
        get => Nutrition.FoodOnBoardKcal;
        set => Nutrition.SetFoodOnBoardMixed(value);
    }

    /// <summary>Most recent ambient elevation above sea level (defaults to sea level 0 m).</summary>
    internal Meter LastElevationAslMeters { get; set; } = Meter.Zero;

    /// <summary>Most recent ambient barometric station pressure (defaults to 101.325 kPa).</summary>
    internal PressureKpa LastStationPressureKpa { get; set; } = EnvironmentState.StandardSeaLevelPressureKpa;

    // --- per-group reads and writes, through the groups

    internal ReserveTankPct ReservePctOf(GroupKind group) => GroupFor(group).ReservePct;
    internal void SetReservePct(GroupKind group, ReserveTankPct valuePct)
        => GroupFor(group).ReservePct = valuePct;
    internal ReserveTankPct ReserveRefillFastPctOf(GroupKind group)
        => GroupFor(group).RefillFastPct;
    internal ReserveTankPct ReserveRefillSlowPctOf(GroupKind group)
        => GroupFor(group).RefillSlowPct;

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

    /// <summary>Mean anaerobic reserve across all three groups. Writing sets all three.</summary>
    internal ReserveTankPct ReservePct
    {
        get
        {
            Fraction sumPct = Legs.ReservePct.Percent() + Arms.ReservePct.Percent()
                + Back.ReservePct.Percent();
            return ReserveTankPct.Pct(sumPct / Fraction.Of(GroupCount));
        }
        set
        {
            for (int i = 0; i < GroupCount; i++) Groups[i].ReservePct = value;
        }
    }

    // --- per-group exhaustion

    internal bool ExhaustedOf(GroupKind group) => GroupFor(group).Exhausted;

    internal bool Exhausted => Legs.Exhausted || Arms.Exhausted || Back.Exhausted;

    // --- strength, per group: three recovery pools each

    /// <summary>The deficit in one recovery pool, in percentage points.</summary>
    internal PctPoints StrengthPoolPctOf(GroupKind group, StrengthPool pool)
        => GroupFor(group).StrengthPoolPct(pool);

    /// <summary>Current group strength: fresh maximum minus the sum of its three deficit pools.</summary>
    internal StrengthPct StrengthPctOf(GroupKind group)
        => GroupFor(group).StrengthPct;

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

    internal bool CouplingArmedOf(GroupKind group) => GroupFor(group).CouplingArmed;
    internal WorldMinutes CouplingTimerMinOf(GroupKind group)
        => GroupFor(group).CouplingTimerMin;

    /// <summary>How much this group's usable anaerobic reserve is cut by the others
    /// being drained: largest active penalty first, half again for each further
    /// drained group (enum-order independent), capped at 60%.</summary>
    internal CapacityFraction CouplingPenaltyFraction(GroupKind group)
    {
        Fraction first = Fraction.Zero;
        Fraction second = Fraction.Zero;
        Fraction basePen = Energy.CouplingPenaltyFraction.Fraction();
        foreach (GroupKind other in AllGroups)
        {
            if (other == group) continue;
            bool active = GroupFor(other).IsCouplingDrained
                || (GroupFor(other).CouplingArmed
                    && GroupFor(other).CouplingTimerMin > WorldMinutes.Zero);
            if (!active) continue;
            Fraction pen = basePen * Energy.CouplingMassFrac[other];
            if (pen >= first) { second = first; first = pen; }
            else if (pen > second) { second = pen; }
        }
        Fraction total = first + Energy.CouplingAdditionalFrac * second;
        Fraction maxPen = Energy.CouplingPenaltyMaxFrac.Fraction();
        return CapacityFraction.Fraction(total.Min(maxPen));
    }

    /// <summary>Sets a group's coupling penalty state and remaining countdown.</summary>
    internal void SetCoupling(GroupKind group, bool armed, WorldMinutes remainingMin)
        => GroupFor(group).SetCoupling(armed, remainingMin);

    /// <summary>Usable anaerobic reserve for <paramref name="group"/> after cross-group
    /// coupling penalty (does not mutate the stored reserve).</summary>
    internal ReserveTankPct UsableReservePct(GroupKind group)
    {
        Fraction couplingDiscountFrac = Fraction.One
            - CouplingPenaltyFraction(group).Fraction();
        return ReserveTankPct.Pct(GroupFor(group).ReservePct.Percent()
            * couplingDiscountFrac);
    }

    // --- projections

    /// <summary>Whether all bearing groups for a named act can meet its reference
    /// force demand (consistent with <see cref="Body"/> initiation refusals,
    /// including cold-hands dexterity on one-hand carries).</summary>
    internal bool CanPerformAct(ActKind act)
    {
        return act switch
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
                Demand.CarryingGroupOf(act),
                Demand.RawPercentFor(act, Demand.CarryingGroupOf(act))),
        };
    }

    /// <summary>Whether a group can meet an unclamped force demand percent (may
    /// exceed 100% for impossible loads, never throwing), scaled by optional
    /// effective strength factor (e.g., cold-hands dexterity).</summary>
    internal bool CanPerformRawDemandPct(GroupKind group, Fraction rawDemandPct,
        Fraction? strengthScale = null, bool bypassFloor = false)
    {
        if (!bypassFloor && rawDemandPct <= Energy.StrengthFloorPct.Percent()) return true;
        Fraction scale = strengthScale ?? Fraction.One;
        return rawDemandPct <= StrengthPctOf(group).Percent() * scale;
    }

    /// <summary>Heaviest one-hand carry the arms can still hold: exact inverse
    /// of <see cref="Demand.RawPercentFor"/> for <see cref="ActKind.OneHandCarry"/>
    /// against effective arm strength (StrengthPct * ColdGripMultiplier), guaranteeing
    /// zero discrepancy between CapabilityReport, CanPerformAct, and Perform refusal.</summary>
    internal LoadKg HeaviestOneHandCarryKg
    {
        get
        {
            Fraction effPct = StrengthPctOf(GroupKind.Arms).Percent()
                * Thermal.ColdGripMultiplier();
            if (effPct <= Fraction.Zero) return LoadKg.Zero;
            Fraction ref20Pct = Demand.PercentFor(DemandKind.OneHandCarry20Kg, GroupKind.Arms)
                .Percent();
            Fraction maxKg = Energy.FreshOneHandCarryMaxKg.Kg();
            Fraction carryKg = effPct <= ref20Pct
                ? Fraction.Of(20.0) * (effPct / ref20Pct)
                : Fraction.Of(20.0) + (maxKg - Fraction.Of(20.0))
                    * ((effPct - ref20Pct) / (Fraction.Of(100.0) - ref20Pct));
            return LoadKg.Kg(carryKg.Max(Fraction.Zero));
        }
    }

    /// <summary>One-line capability summary: heaviest one-hand carry, refused named
    /// acts, and breath-free upper-body callouts when arms or back hit their worst band.</summary>
    internal string CapabilityReport()
    {
        var parts = new List<string>
        {
            FormattableString.Invariant(
                $"you can still carry {HeaviestOneHandCarryKg.Kg():0} kg in one hand"),
        };

        var refused = new List<string>();
        foreach (var (act, name) in BodyFeltTables.ReportedActs)
        {
            if (!CanPerformAct(act)) refused.Add(name);
        }
        parts.Add(refused.Count == 0
            ? "you can still do everything on the list"
            : "too fatigued right now: " + string.Join(", ", refused));

        foreach (GroupKind group in UpperBodyGroups)
        {
            FeltAnswer felt = DescribeCappedFeltOf(group);
            if (AtWorstBand(felt))
                parts.Add(FeltProse.Line(felt, FeltPartOf(group), includeBreath: false));
        }
        return string.Join("; ", parts);
    }

    /// <summary>Renders a group's deterministic felt line with breath intensity capped
    /// against actual lagged respiratory rate.</summary>
    internal string CappedFeltLineOf(GroupKind group, bool includeBreath = true)
    {
        FeltAnswer felt = DescribeCappedFeltOf(group);
        return FeltProse.Line(felt, FeltPartOf(group), includeBreath);
    }

    private static bool AtWorstBand(FeltAnswer felt)
        => felt.Muscle.Word is not null
            && felt.Muscle.Band == BodyFeltTables.MuscleBands.Length - 1;

    private FeltAnswer DescribeCappedFeltOf(GroupKind group)
    {
        FeltAnswer raw = DescribeFeltOf(group);
        BreathingRatePerMin breathRate = Cardio.BreathingRateBreathsPerMin;
        int maxBreathBand = breathRate < BreathingRatePerMin.BreathsPerMin(36.0) ? 1
            : breathRate < BreathingRatePerMin.BreathsPerMin(45.0) ? 2
            : breathRate < BreathingRatePerMin.BreathsPerMin(51.0) ? 3
            : 4;
        if (raw.Breath.Band > maxBreathBand)
        {
            BreathBand capped = BodyFeltTables.BreathBands[maxBreathBand];
            raw = raw with { Breath = new FeltComponent(capped.Word, maxBreathBand) };
        }
        return raw;
    }

    /// <summary>Structured felt readout for <paramref name="group"/>: breath from reserve,
    /// muscle from strength (and for legs, fuel reserve and walked hours since sleep),
    /// and soreness from downhill muscle damage (legs only).</summary>
    internal FeltAnswer DescribeFeltOf(GroupKind group)
    {
        if (group != GroupKind.Legs)
            return GroupFor(group).DescribeFelt(
                MuscleDamagePct.Zero, GlycogenPct.Pct(100.0), WorldHours.Zero);
        return Legs.DescribeFelt(MuscleDamagePct, GlycogenStorePct, WalkedSinceSleepHours);
    }

    private static FeltPart FeltPartOf(GroupKind group) => group switch
    {
        GroupKind.Arms => FeltPart.Grip,
        GroupKind.Back => FeltPart.Back,
        _ => FeltPart.Legs,
    };

    /// <summary>Maximum anaerobic reserve level <paramref name="group"/> can refill to:
    /// scales one-for-one with muscle glycogen percent, with downhill muscle damage
    /// cutting the legs' ceiling (arms and back do not carry downhill damage).</summary>
    internal ReserveTankPct CeilingPct(GroupKind group)
    {
        Fraction damageMultiplierFrac = group == GroupKind.Legs
            ? Fraction.One - Fraction.Of(0.5) * MuscleDamagePct.Fraction()
            : Fraction.One;
        Fraction ceilingNowPct = GlycogenStorePct.Percent() * damageMultiplierFrac;
        if (ceilingNowPct > Fraction.Of(100.0))
            ceilingNowPct = Fraction.Of(100.0);
        if (ceilingNowPct < Energy.OutOfFuelFloorPct.Percent())
            ceilingNowPct = Energy.OutOfFuelFloorPct.Percent();
        return ReserveTankPct.Pct(ceilingNowPct);
    }

    /// <summary>[V] Elevation threshold (m ASL) above which acute high-altitude low-oxygen air
    /// reduces VO2max and critical power (~6.5% per 1,000 m; Fulco et al. 1998; Wehrlin &amp; Hallén 2006).</summary>
    internal static readonly Meter HypoxiaThresholdAslMeters = Meter.Create(1500.0);
    /// <summary>[V] Fractional aerobic capacity loss per 1,000 m above 1,500 m ASL: 0.065.</summary>
    internal static readonly Fraction HypoxiaLossFracPerKm = Fraction.Of(0.065);

    /// <summary>Acute high-altitude low-oxygen (hypobaric hypoxia) multiplier on VO2max and
    /// critical power (1.0 at or below 1,500 m ASL; ~0.94 at 2,400 m; ~0.82 at 4,200 m).</summary>
    internal static Fraction HypoxiaAerobicMultiplierFor(Meter elevationAslMeters)
    {
        if (elevationAslMeters <= HypoxiaThresholdAslMeters)
            return Fraction.One;
        Fraction excessKm = (elevationAslMeters.Meters() - HypoxiaThresholdAslMeters.Meters())
            / Fraction.Of(1000.0);
        return (Fraction.One - HypoxiaLossFracPerKm * excessKm)
            .LimitTo(Fraction.Of(0.45), Fraction.One);
    }

    private Fraction VitalPerformanceMultiplier()
        => Thermal.ThermalPerformanceMultiplier()
            * Hydration.HydrationPerformanceMultiplier();

    private Fraction GlycogenCriticalPowerMultiplier()
    {
        Fraction glycogenDeficitFrac = Fraction.One
            - GlycogenStorePct.Percent() / Fraction.Of(100.0);
        return Fraction.One
            - Energy.CriticalPowerGlycogenLossFrac
            * glycogenDeficitFrac
            * glycogenDeficitFrac;
    }

    private Fraction LeanAerobicScale()
        => (Nutrition.LeanMassKg / NutritionStore.BaselineLeanMassKg)
            .LimitTo(Fraction.Of(0.50), Fraction.Of(1.15));

    /// <summary>Fresh aerobic ceiling scaled to current lean muscle mass.</summary>
    internal PowerW FreshVo2maxWatts => Energy.Vo2maxWatts * LeanAerobicScale();

    /// <summary>Effective aerobic ceiling (VO2max watts) modulated by lean mass,
    /// thermal strain, hydration, and acute high-altitude low-oxygen air.</summary>
    internal PowerW EffectiveVo2maxWatts =>
        EffectiveVo2maxWattsAt(LastElevationAslMeters);

    /// <summary>Effective aerobic ceiling (VO2max watts) evaluated at an explicit
    /// elevation above sea level without mutating <see cref="LastElevationAslMeters"/>.</summary>
    internal PowerW EffectiveVo2maxWattsAt(Meter elevationAslMeters) =>
        FreshVo2maxWatts * VitalPerformanceMultiplier() * HypoxiaAerobicMultiplierFor(elevationAslMeters);

    /// <summary>Effective sustainable power limit (critical power) in watts for the whole body:
    /// fresh anchor modulated by lean mass, glycogen (quadratic, endpoint -15% [V]),
    /// downhill muscle damage (-0.4 per point [D]), thermal strain [V], hydration [V],
    /// high-altitude low-oxygen air [V], and circadian rhythm [D].</summary>
    internal PowerW CriticalPowerWatts(HourOfDay hourOfDay, Meter? elevationAslMeters = null)
    {
        Fraction damageFactor = Fraction.One
            - Fraction.Of(0.4) * MuscleDamagePct.Percent() / Fraction.Of(100.0);
        return PowerW.W(Energy.CriticalPowerFreshWatts.W() * LeanAerobicScale()
            * GlycogenCriticalPowerMultiplier() * damageFactor * VitalPerformanceMultiplier()
            * HypoxiaAerobicMultiplierFor(elevationAslMeters ?? LastElevationAslMeters)
            * BodyRhythm.Factor(hourOfDay));
    }

    /// <summary>Current sustainable power limit for <paramref name="group"/>:
    /// 0.85 * whole-body critical power for legs, modulated by lean mass, glycogen,
    /// vitals, altitude, circadian rhythm, and group strength.</summary>
    internal PowerW GroupLimitWattsNow(GroupKind group,
        HourOfDay hourOfDay, Meter? elevationAslMeters = null)
    {
        PowerW baseWatts = group == GroupKind.Legs
            ? PowerW.W(CriticalPowerWatts(hourOfDay, elevationAslMeters).W()
                * Energy.AllocationFrac[ActClass.Locomotion].Legs)
            : Energy.GroupLimitWatts[group]
                * LeanAerobicScale()
                * BodyRhythm.Factor(hourOfDay)
                * VitalPerformanceMultiplier()
                * HypoxiaAerobicMultiplierFor(elevationAslMeters ?? LastElevationAslMeters)
                * GlycogenCriticalPowerMultiplier();
        return PowerW.W(baseWatts.W() * StrengthPctOf(group).Percent()
            / Energy.StrengthFreshPct.Percent());
    }

    /// <summary>Unified out-of-fuel predicate: muscle glycogen at or below the 20%
    /// floor, or exhausted liver (&lt;= 5 g) with low muscle glycogen (&lt; 30%).</summary>
    internal bool IsOutOfFuel =>
        Glycogen.IsAtMuscleFloor
        || (Nutrition.LiverGlycogenMassG <= Energy.LowLiverFloorMassG
            && GlycogenStorePct < Energy.LowFuelAlertGlycogenPct);

    /// <summary>Recomputes dynamic body mass from fat, lean tissue, total body
    /// water delta, glycogen + bound water delta (1 g glycogen + 3 g bound H2O = 4x),
    /// and stomach fluid + dry macro mass.</summary>
    internal void RecomputeDynamicMass()
    {
        Fraction waterDeltaKg = Hydration.TotalBodyWaterL.Liters()
            - Hydration.NormalBodyWaterLiters.Liters();
        Fraction muscleGlycDeltaG = (GlycogenStorePct.Fraction() - Fraction.One)
            * Energy.GlycogenStoreMassG.Grams();
        Fraction liverGlycDeltaG = Nutrition.LiverGlycogenMassG.Grams()
            - NutritionStore.LiverGlycogenMaxMassG.Grams();
        Fraction glycMassDeltaKg = (muscleGlycDeltaG + liverGlycDeltaG)
            * Fraction.Of(4.0) / Fraction.Of(1000.0);
        Fraction stomachDryMassKg = Nutrition.StomachCarbKcal.Kcal() / Fraction.Of(4000.0)
            + Nutrition.StomachFatKcal.Kcal() / Fraction.Of(9000.0)
            + Nutrition.StomachProteinKcal.Kcal() / Fraction.Of(4000.0);
        Fraction gutMassKg = Hydration.GutWaterL.Liters() + stomachDryMassKg;
        Fraction totalKg = (Nutrition.FatMassKg.Kg() + Nutrition.LeanMassKg.Kg()
            + waterDeltaKg + glycMassDeltaKg + gutMassKg).Max(Fraction.Of(40.0));
        BodyMassKg = MassKg.Kg(totalKg);
    }

    /// <summary>Evaluates clinical threat status and plain-English warning using
    /// unified threshold constants from <see cref="ThermalState"/>,
    /// <see cref="HydrationState"/>, and <see cref="NutritionStore"/>.</summary>
    internal (VitalStatus Status, string Warning) EvaluateVitals()
    {
        TempC core = Thermal.CoreTempC;
        PctPoints dehy = Hydration.DehydrationPct;
        ConcentrationMmolL na = Hydration.PlasmaSodiumMmolL;
        MassKg lean = Nutrition.LeanMassKg;

        if (core <= ThermalState.SevereHypothermiaC)
            return (VitalStatus.Collapsed, "severe hypothermia — core temperature critically low");
        if (core >= ThermalState.HeatStrokeC)
            return (VitalStatus.Collapsed, "heatstroke — core temperature dangerously high");
        if (dehy >= HydrationState.CollapsedDehydrationPct)
            return (VitalStatus.Collapsed, "severe dehydration collapse");
        if (na <= HydrationState.CollapsedLowSodiumMmolL)
            return (VitalStatus.Collapsed, "severe hyponatremia — dangerously low blood sodium");
        if (na >= HydrationState.CollapsedHighSodiumMmolL)
            return (VitalStatus.Collapsed, "severe hypernatremia — dangerously high blood sodium");
        if (lean <= NutritionStore.CollapsedLeanMassKg)
            return (VitalStatus.Collapsed, "starvation collapse — critical lean tissue loss");

        if (core <= ThermalState.ModerateHypothermiaC)
            return (VitalStatus.Critical, "moderate hypothermia");
        if (core >= ThermalState.CriticalHeatC)
            return (VitalStatus.Critical, "severe heat strain");
        if (dehy >= HydrationState.CriticalDehydrationPct)
            return (VitalStatus.Critical, "severe dehydration");
        if (na <= HydrationState.CriticalLowSodiumMmolL)
            return (VitalStatus.Critical, "hyponatremia");
        if (na >= HydrationState.CriticalHighSodiumMmolL)
            return (VitalStatus.Critical, "hypernatremia");
        if (lean <= NutritionStore.CriticalLeanMassKg)
            return (VitalStatus.Critical, "severe starvation — major muscle wasting");

        if (core <= ThermalState.MildHypothermiaC)
            return (VitalStatus.Strained, "mild hypothermia");
        if (core >= ThermalState.StrainedHeatC)
            return (VitalStatus.Strained, "heat strain");
        if (dehy >= HydrationState.StrainedDehydrationPct)
            return (VitalStatus.Strained, "dehydrated");
        if (na <= HydrationState.StrainedLowSodiumMmolL)
            return (VitalStatus.Strained, "low blood sodium");
        if (na >= HydrationState.StrainedHighSodiumMmolL)
            return (VitalStatus.Strained, "high blood sodium");
        if (lean <= NutritionStore.StrainedLeanMassKg)
            return (VitalStatus.Strained, "malnourished — losing muscle mass");

        return (VitalStatus.Normal, "");
    }
}
