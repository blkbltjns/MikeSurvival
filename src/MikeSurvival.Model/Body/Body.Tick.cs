namespace MikeSurvival.Model;

public sealed partial class Body
{
    private static readonly PowerW RestingMetabolicExerciseCapWatts = PowerW.W(Fraction.Of(30.0));
    private static readonly PowerW RefuelShiveringCutoffWatts = PowerW.W(Fraction.Of(30.0));

    private readonly record struct TickMetabolicContext(
        StomachAbsorption Absorbed,
        PowerW ActiveExerciseWatts,
        PowerW EffortWatts,
        PowerW ActualShiveringWatts,
        bool IsMetabolicallyResting,
        bool StandingOnlyCarry,
        bool AmbientFed,
        RateScaleFraction AmbientFuelScale,
        PowerW BaseMetabolicWatts,
        MassG ExogenousCarbUsedG,
        MassG ExogenousCarbForPlasmaFeedG,
        MassG RawPlasmaFeedG,
        MassG RawPlasmaPostG,
        EnergyKcal FeedBurnMuscleKcal,
        EnergyKcal PostBurnMuscleKcal);

    // --- tick orchestration pipeline

    /// <summary>Integrates all body subsystems over <paramref name="elapsedWorldHours"/>
    /// in fixed physiological order.</summary>
    internal Snapshot TakeStep(SimInputs inputs, WorldHours elapsedWorldHours)
    {
        _state.LastElevationAslMeters = inputs.Environment.ElevationAslMeters;
        _state.LastStationPressureKpa = inputs.Environment.StationPressureKpa;

        foreach (MuscleGroup group in _state.Groups)
            group.WriteAboveLimitDrainWatts(PowerW.Zero);

        bool movingInput = !inputs.Sleeping && inputs.SpeedMps > MovingEpsilonMps;
        bool onHandCarry = !inputs.Sleeping && inputs.HandCarryKg > CarryEpsilonKg;
        ActClass actClassUsed = onHandCarry ? ActClass.HandCarry : ActClass.Locomotion;

        HourOfDay phase = inputs.HourOfDay ?? BodyRhythm.NeutralHour;
        // Ambient-fed mode runs whenever FoodFrac exceeds the 5% starvation floor
        // (scaling continuously via BodyState.FuelFactor); real-food mode sets FoodFrac = 0.
        RateScaleFraction ambientFuelScale = BodyState.FuelFactor(inputs.FoodFrac);
        bool ambientFed = ambientFuelScale > RateScaleFraction.Zero;

        var (creditedSpeedMps, effortWatts, criticalPowerNowWatts,
            drainedBy, wattsPerGroup, refilledInSplit) =
            StepMovementAndEnergyDrain(inputs, elapsedWorldHours, onHandCarry, actClassUsed);

        // Pre-absorb stomach macros BEFORE thermoregulation and glycogen burn so
        // digestion heat (TEF) and exogenous carbs are exact for the tick.
        StomachAbsorption absorbed = _state.Nutrition.AbsorbStomach(
            effortWatts, _state.EffectiveVo2maxWatts, elapsedWorldHours);
        EnergyKcal absorbedTotalKcal = absorbed.CarbKcal + absorbed.FatKcal + absorbed.ProteinKcal;
        PowerW digestionHeatEstimateWatts = NutritionStore.ThermicEffectWattsFor(
            absorbedTotalKcal, elapsedWorldHours);

        // Run thermoregulation BEFORE glycogen/nutrition billing so every subsystem
        // (thermal, glycogen, nutrition, cardio) shares the exact substep-averaged
        // shivering power — guaranteeing first-law energy parity at any tick size.
        PowerW basalNowWatts = _state.Nutrition.BasalWatts(inputs.Sleeping);
        PowerW nonShiveringMetWatts = (effortWatts > PowerW.Zero ? effortWatts : basalNowWatts)
            + digestionHeatEstimateWatts;
        PowerW signedExternalWorkW = SignedExternalMechanicalWatts(
            _state.BodyMassKg + inputs.LoadKg, creditedSpeedMps, inputs.GradePct);

        ThermalStepResult thermalResult = _state.Thermal.Step(
            nonShiveringMetWatts,
            signedExternalWorkW,
            effortWatts,
            _state.IsOutOfFuel,
            _state.BodyMassKg,
            creditedSpeedMps,
            inputs.Sleeping,
            inputs.Environment,
            _state.Clothing,
            _state.Hydration.SweatSuppressionMultiplier(),
            inputs.HourOfDay,
            elapsedWorldHours,
            basalCoreWatts: basalNowWatts);

        PowerW actualShiveringWatts = thermalResult.ShiveringWatts;
        MassG exogenousCarbG = MassG.FromClamped(
            absorbed.CarbKcal.Kcal() / Energy.CarbKcalPerG);

        // Combined metabolic burn (activity + substep-averaged shivering), split at
        // stomach emptying emptyH so exogenous carbs are never smeared past emptying.
        // For motionless standing carries (including pace-capped-to-zero movement), bill only
        // net supra-basal load/grip watts so tiny held items produce no 0 -> 120 W burn cliff.
        bool actuallyMoving = !inputs.Sleeping && creditedSpeedMps > MovingEpsilonMps;
        bool standingOnlyCarry = !actuallyMoving && onHandCarry;
        PowerW activeExerciseWatts = standingOnlyCarry
            ? PowerW.Max(PowerW.Zero, effortWatts - basalNowWatts)
            : effortWatts;
        PowerW activeBurnWatts = activeExerciseWatts + actualShiveringWatts;
        MassG rawPlasmaFeedG = MassG.Zero;
        MassG rawPlasmaPostG = MassG.Zero;
        MassG exoForPlasmaFeedG = MassG.Zero;
        MassG exogenousCarbUsedG = MassG.Zero;
        EnergyKcal feedBurnMuscleKcal = EnergyKcal.Zero;
        EnergyKcal postBurnMuscleKcal = EnergyKcal.Zero;
        if (activeBurnWatts > PowerW.Zero && elapsedWorldHours > WorldHours.Zero)
        {
            WorldHours emptyH = WorldHours.Hours(
                absorbed.AbsorbedDurationHours.Hours().LimitTo(Fraction.Zero, elapsedWorldHours.Hours()));
            WorldHours postH = WorldHours.Hours((elapsedWorldHours.Hours() - emptyH.Hours()).Max(Fraction.Zero));
            if (emptyH > WorldHours.Zero)
            {
                GlycogenBurnResult feedBurn = _state.Glycogen.Burn(activeBurnWatts,
                    _state.EffectiveVo2maxWatts, emptyH, exogenousCarbG);
                rawPlasmaFeedG = feedBurn.RawPlasmaDemandG;
                exoForPlasmaFeedG = feedBurn.ExogenousForPlasmaG;
                exogenousCarbUsedG = feedBurn.ExogenousCarbUsedG;
                feedBurnMuscleKcal = feedBurn.MuscleBurnedKcal;
            }
            if (postH > WorldHours.Zero)
            {
                GlycogenBurnResult postBurn = _state.Glycogen.Burn(activeBurnWatts,
                    _state.EffectiveVo2maxWatts, postH, MassG.Zero);
                rawPlasmaPostG = postBurn.RawPlasmaDemandG;
                postBurnMuscleKcal = postBurn.MuscleBurnedKcal;
            }
        }

        StepMuscleDamage(inputs, creditedSpeedMps, elapsedWorldHours,
            creditedSpeedMps > MovingEpsilonMps && !inputs.Sleeping);

        PowerW baseMetabolicWatts = effortWatts > PowerW.Zero
            ? effortWatts + actualShiveringWatts
            : basalNowWatts + actualShiveringWatts;

        bool isMetabolicallyResting = !actuallyMoving && activeExerciseWatts < RestingMetabolicExerciseCapWatts;
        var metabolicContext = new TickMetabolicContext(
            absorbed,
            activeExerciseWatts,
            effortWatts,
            actualShiveringWatts,
            isMetabolicallyResting,
            standingOnlyCarry,
            ambientFed,
            ambientFuelScale,
            baseMetabolicWatts,
            exogenousCarbUsedG,
            exoForPlasmaFeedG,
            rawPlasmaFeedG,
            rawPlasmaPostG,
            feedBurnMuscleKcal,
            postBurnMuscleKcal);
        var (slowRecoveryGate, nutritionResult) = StepDigestionAndRefuel(
            inputs, in metabolicContext, elapsedWorldHours);

        bool actuallyActive = !inputs.Sleeping && (actuallyMoving || onHandCarry);
        // Zero movement leg demand if sleeping or if movement was pace-capped to zero;
        // preserve explicit synthetic DemandPct probes when awake and movingInput is false.
        bool allowDemand = !inputs.Sleeping && (!movingInput || actuallyActive);
        StepStrength(inputs, effortWatts, creditedSpeedMps, actClassUsed,
            movingInput, actuallyMoving, allowDemand, onHandCarry, slowRecoveryGate, elapsedWorldHours);

        GroupTriple<ReserveTankPct> reservePerGroupPct = refilledInSplit
            ? EaseReservesToCeiling(elapsedWorldHours)
            : StepReserveRefill(inputs.Sleeping, drainedBy, wattsPerGroup, phase, elapsedWorldHours);

        // Run cross-limb coupling AFTER reserve refill/easing so post-rest ticks decay
        // coupling timers immediately (step-size invariant across 1 s, 60 s, and 600 s).
        foreach (MuscleGroup group in _state.Groups)
            group.StepCoupling(elapsedWorldHours);

        PowerW actualTotalMetW = baseMetabolicWatts + nutritionResult.ThermicEffectWatts;

        _state.Hydration.Step(
            thermalResult.SweatLossL,
            thermalResult.RespiratoryWaterLossL,
            thermalResult.InsensibleWaterLossL,
            nutritionResult.MetabolicWaterL,
            inputs.AmbientHydration,
            elapsedWorldHours,
            _state.Nutrition.LeanMassKg,
            _state.Nutrition.FatMassKg);

        _state.RecomputeDynamicMass();

        _state.Cardio.Step(
            actualTotalMetW,
            _state.Nutrition.BasalWatts(false),
            _state.FreshVo2maxWatts,
            inputs.Sleeping,
            _state.Thermal.CoreTempC,
            _state.Hydration.DehydrationPct,
            _state.Hydration.PlasmaSodiumMmolL,
            _state.ReserveLegsPct,
            _state.CeilingPct(GroupKind.Legs),
            _state.WalkedSinceSleepHours,
            elapsedWorldHours,
            _state.Thermal.SkinTempC,
            inputs.Environment.ElevationAslMeters,
            inputs.Environment.StationPressureKpa);

        Fraction reserveSumPct = reservePerGroupPct.Legs.Percent()
            + reservePerGroupPct.Arms.Percent()
            + reservePerGroupPct.Back.Percent();
        ReserveTankPct reserveMeanPct =
            ReserveTankPct.Pct(reserveSumPct / Fraction.Of(3.0));
        bool anyDrained = drainedBy.Legs || drainedBy.Arms || drainedBy.Back;

        return new Snapshot
        {
            ReservePct = reserveMeanPct,
            GlycogenStorePct = _state.GlycogenStorePct,
            MuscleDamagePct = _state.MuscleDamagePct,
            CeilingPct = _state.CeilingPct(GroupKind.Legs),
            EffortWatts = effortWatts,
            CriticalPowerWatts = criticalPowerNowWatts,
            SpeedMps = creditedSpeedMps,
            Drained = anyDrained,
            DrainedByArray = drainedBy.ToArray(),
            Exhausted = _state.Exhausted,
            ReservePerGroupPct = reservePerGroupPct.ToArray(),
        };
    }

    /// <summary>Signed external gravitational mechanical work rate (W): positive uphill
    /// (energy leaving the body as potential energy), negative downhill (eccentric braking
    /// work dissipated as muscle heat).</summary>
    private static PowerW SignedExternalMechanicalWatts(
        MassKg totalMassKg, SpeedMps speedMps, GradePct gradePct)
    {
        if (speedMps <= SpeedMps.Zero) return PowerW.Zero;
        Fraction gradeFrac = gradePct.Fraction();
        Fraction sinTheta = gradeFrac / (Fraction.One + gradeFrac * gradeFrac).Sqrt();
        Fraction vVertMps = speedMps.Mps() * sinTheta;
        return PowerW.W(totalMassKg.Kg() * AccelerationMps2.StandardGravity.Mps2() * vVertMps);
    }

    private void StepMuscleDamage(SimInputs inputs, SpeedMps paceMps,
        WorldHours elapsedWorldHours, bool activeMovement)
    {
        if (elapsedWorldHours <= WorldHours.Zero) return;
        Fraction decay = Fraction.One / Energy.MuscleDamageTauHours.Hours();
        Fraction cur = _state.MuscleDamagePct.Percent();
        Fraction r0 = Fraction.Zero;
        if (activeMovement && inputs.GradePct < GradePct.Pct(0.0))
        {
            Fraction loadRatio = inputs.LoadKg / _state.BodyMassKg;
            r0 = Energy.DownhillDamageRateCoeff * (Fraction.One + Fraction.Of(0.5) * loadRatio)
                * paceMps.Mps()
                * inputs.GradePct.Abs().Percent();
        }
        // Exact analytical solution for dE/dt = r0*(1 - E/200) - decay*E = r0 - (decay + r0/200)*E.
        Fraction effectiveDecay = decay + r0 / Fraction.Of(200.0);
        Fraction exp = (-(effectiveDecay * elapsedWorldHours.Hours())).Exp();
        Fraction next = (cur * exp + (r0 / effectiveDecay) * (Fraction.One - exp))
            .LimitTo(Fraction.Zero, Fraction.Of(100.0));
        _state.MuscleDamagePct = MuscleDamagePct.Pct(next);
    }

    private (RateScaleFraction SlowRecoveryGate, NutritionStepResult NutritionResult)
        StepDigestionAndRefuel(SimInputs inputs, in TickMetabolicContext met, WorldHours elapsedWorldHours)
    {
        if (inputs.Sleeping)
        {
            Fraction remainingHours = _state.WalkedSinceSleepHours.Hours()
                - Fraction.Of(2.0) * elapsedWorldHours.Hours();
            _state.WalkedSinceSleepHours = remainingHours > Fraction.Zero
                ? WorldHours.Hours(remainingHours)
                : WorldHours.Zero;
        }

        EnergyKcal feedRefillKcal = EnergyKcal.Zero;
        EnergyKcal postRefillKcal = EnergyKcal.Zero;
        EnergyKcal carbFundedMuscleRefillKcal = EnergyKcal.Zero;
        MassG muscleProteinToGlucoseUsedG = MassG.Zero;
        bool canRefuelMuscle = (inputs.Sleeping || met.IsMetabolicallyResting)
            && met.ActualShiveringWatts < RefuelShiveringCutoffWatts;

        if (met.AmbientFed)
        {
            if (canRefuelMuscle)
            {
                GlycogenPct beforeRefuel = _state.GlycogenStorePct;
                _state.Glycogen.Refuel(inputs.Sleeping, met.IsMetabolicallyResting,
                    met.AmbientFuelScale, elapsedWorldHours);
                Fraction gainPct = (_state.GlycogenStorePct.Percent() - beforeRefuel.Percent())
                    .Max(Fraction.Zero);
                carbFundedMuscleRefillKcal = EnergyKcal.Kcal(
                    gainPct / Fraction.Of(100.0)
                    * Energy.GlycogenStoreMassG.Grams()
                    * Energy.CarbKcalPerG);
                feedRefillKcal = carbFundedMuscleRefillKcal;
            }
        }
        else if (canRefuelMuscle)
        {
            // Real-food mode: dietary carb refuels muscle glycogen over AbsorbedDurationHours,
            // dietary protein gluconeogenesis restores up to 75%, and fasted Cori/GNG (~0.7%/h
            // up to 35%; Casey 2000) prevents permanent out-of-fuel lockout.
            EnergyKcal remAbsCarbKcal = EnergyKcal.Kcal(
                (met.Absorbed.CarbKcal.Kcal() - met.ExogenousCarbUsedG.Grams() * Energy.CarbKcalPerG)
                    .Max(Fraction.Zero));
            var (feedK, postK, carbFundedKcal, proteinToGlucoseG) = _state.Glycogen.RefuelFromAvailableCarbs(
                inputs.Sleeping, met.IsMetabolicallyResting,
                remAbsCarbKcal,
                fastedCoriAllowed: true,
                met.Absorbed.AbsorbedDurationHours,
                elapsedWorldHours,
                met.Absorbed.ProteinKcal);
            feedRefillKcal = feedK;
            postRefillKcal = postK;
            carbFundedMuscleRefillKcal = carbFundedKcal;
            muscleProteinToGlucoseUsedG = proteinToGlucoseG;
        }

        var glycogenFlux = new GlycogenTickFlux(
            FeedMuscleNetChangeKcal: feedRefillKcal - met.FeedBurnMuscleKcal,
            PostMuscleNetChangeKcal: postRefillKcal - met.PostBurnMuscleKcal,
            CarbFundedMuscleRefillKcal: carbFundedMuscleRefillKcal,
            ExogenousCarbUsedInBurnG: met.ExogenousCarbUsedG,
            ExogenousCarbForPlasmaFeedG: met.ExogenousCarbForPlasmaFeedG,
            RawPlasmaFeedG: met.RawPlasmaFeedG,
            RawPlasmaPostG: met.RawPlasmaPostG,
            MuscleProteinToGlucoseUsedG: muscleProteinToGlucoseUsedG);

        // Only moderate-to-hard exertion (> 35% VO2max) blocks net liver glycogen refill;
        // light walking (<= 35% VO2max) caps liver refill at 4.0 g/h vs 10.0 g/h at rest.
        bool activelyExercising = !met.IsMetabolicallyResting && !inputs.Sleeping
            && met.EffortWatts > _state.EffectiveVo2maxWatts * Fraction.Of(0.35);
        bool lightWalking = !met.IsMetabolicallyResting && !inputs.Sleeping && !activelyExercising;
        // When activeBurnWatts excludes basal brain glucose (resting shivering or net standing carry),
        // add basal brain glucose explicitly in the liver ODE.
        bool addBasalBrainToPlasma =
            (met.ActiveExerciseWatts <= PowerW.Zero && met.ActualShiveringWatts > PowerW.Zero)
            || met.StandingOnlyCarry;

        NutritionStepResult nutritionResult = _state.Nutrition.StepBalance(
            met.Absorbed,
            met.BaseMetabolicWatts,
            glycogenFlux,
            activelyExercising,
            met.AmbientFed,
            elapsedWorldHours,
            addBasalBrainToPlasma,
            lightWalking);

        // Continuous energy availability for structural slow-pool (42 h) repair:
        // never drops to 0.0 just because the stomach emptied overnight (floored at 0.35).
        EnergyKcal absTot = met.Absorbed.CarbKcal + met.Absorbed.ProteinKcal + met.Absorbed.FatKcal;
        Fraction slowGate = met.AmbientFed
            ? Fraction.Of(0.35) + Fraction.Of(0.65) * met.AmbientFuelScale.Fraction()
            : (absTot > EnergyKcal.Zero || _state.Nutrition.FoodOnBoardKcal > EnergyKcal.Zero)
                ? Fraction.One
                : (Fraction.Of(0.35)
                    + Fraction.Of(0.50) * _state.GlycogenStorePct.Fraction()
                    + Fraction.Of(0.15) * _state.Nutrition.LiverGlycogenPct.Fraction())
                    .LimitTo(Fraction.Of(0.35), Fraction.One);
        return (RateScaleFraction.Fraction(slowGate), nutritionResult);
    }

    private void StepStrength(SimInputs inputs, PowerW effortWatts,
        SpeedMps creditedSpeedMps, ActClass actClassUsed, bool movingInput,
        bool actuallyWalking, bool allowDemand, bool onHandCarry,
        RateScaleFraction slowRecoveryGate, WorldHours elapsedWorldHours)
    {
        DemandPct demandAskedPct = allowDemand ? inputs.DemandPct : DemandPct.Zero;
        GroupTriple<PowerW>? wattsPerGroupNow = null;
        GroupKind carryingGroup = actClassUsed == ActClass.HandCarry
            ? GroupKind.Arms
            : GroupKind.Legs;
        // Smooth transition across actual credited speed in [0, 0.20] m/s — eliminates sharp
        // cliffs between standing holds / slow crawls and walking leg demand or daily drift.
        Fraction moveBlend = (creditedSpeedMps.Mps() / Fraction.Of(0.20)).Limit01();

        foreach (GroupKind group in BodyState.AllGroups)
        {
            DemandPct groupDemandPct;
            Fraction isometricFrac = Fraction.Zero;
            if (onHandCarry && inputs.DemandPerGroupPct is { } carryPerGroup)
            {
                if (group == GroupKind.Legs)
                {
                    groupDemandPct = DemandPct.Pct(carryPerGroup.Legs.Percent() * moveBlend);
                }
                else if (group == GroupKind.Arms)
                {
                    Fraction isoArm = Demand.Of(
                        ActKind.OneHandCarry, GroupKind.Arms, inputs.GradePct, inputs.HandCarryKg).Percent();
                    Fraction moveArm = carryPerGroup.Arms > DemandPct.Zero
                        ? carryPerGroup.Arms.Percent()
                        : isoArm * Energy.AlternatingHandDutyFrac;
                    groupDemandPct = DemandPct.Pct(
                        isoArm * (Fraction.One - moveBlend) + moveArm * moveBlend);
                    isometricFrac = Fraction.One - moveBlend;
                }
                else
                {
                    groupDemandPct = carryPerGroup.Back;
                }
            }
            else if (!allowDemand)
            {
                // Sleeping zeroes all active demands; awake pace-capped-to-zero movement zeroes
                // leg/arm demand while preserving standing pack load on the back.
                groupDemandPct = (!inputs.Sleeping && group == GroupKind.Back && inputs.LoadKg > LoadKg.Zero
                    && inputs.DemandPerGroupPct is { } cappedPerGroup)
                    ? cappedPerGroup.Back
                    : DemandPct.Zero;
            }
            else if (inputs.DemandPerGroupPct is { } perGroup)
            {
                groupDemandPct = group switch
                {
                    GroupKind.Legs => movingInput
                        ? DemandPct.Pct(perGroup.Legs.Percent() * moveBlend)
                        : perGroup.Legs,
                    GroupKind.Arms => perGroup.Arms,
                    _ => perGroup.Back,
                };
            }
            else if (demandAskedPct <= DemandPct.Zero)
            {
                groupDemandPct = DemandPct.Zero;
            }
            else if (effortWatts > PowerW.Zero)
            {
                wattsPerGroupNow ??= BodyState.SplitWattsTriple(effortWatts, actClassUsed, inputs.HandCarryKg);
                groupDemandPct = demandAskedPct
                    * (wattsPerGroupNow.Value[group] / effortWatts);
            }
            else
            {
                groupDemandPct = group == carryingGroup ? demandAskedPct : DemandPct.Zero;
            }
            PctPerHour minRatePerHour = (group == GroupKind.Legs && actuallyWalking)
                ? Energy.DayStrengthLossPctPerHour * moveBlend
                : PctPerHour.Zero;
            _state.GroupFor(group).StepStrength(groupDemandPct, elapsedWorldHours,
                slowRecoveryGate, minRatePerHour, isometricFrac);
        }
    }

    /// <summary>Eases every anaerobic reserve down toward its post-burn ceiling from
    /// its current reserve level (drop capped at &lt;= 0.1%/s across the tick).</summary>
    private GroupTriple<ReserveTankPct> EaseReservesToCeiling(WorldHours elapsedWorldHours)
    {
        Fraction maxDrop = Fraction.Of(0.1) * elapsedWorldHours.Hours() * Fraction.Of(3600.0);
        ReserveTankPct Ease(MuscleGroup group)
        {
            ReserveTankPct ceilingNowPct = _state.CeilingPct(group.Kind);
            if (group.ReservePct > ceilingNowPct)
            {
                group.RefillFastPct = ReserveTankPct.Zero;
                group.RefillSlowPct = ReserveTankPct.Zero;
                Fraction nextPct = (group.ReservePct.Percent() - maxDrop)
                    .Max(ceilingNowPct.Percent());
                group.ReservePct = ReserveTankPct.FromFinite(nextPct);
            }
            return group.ReservePct;
        }
        return new GroupTriple<ReserveTankPct>(
            Ease(_state.Legs),
            Ease(_state.Arms),
            Ease(_state.Back));
    }

    private GroupTriple<ReserveTankPct> StepReserveRefill(bool sleeping, GroupTriple<bool> drainedBy,
        GroupTriple<PowerW> wattsPerGroup, HourOfDay phase, WorldHours elapsedWorldHours,
        bool easeExcessToCeiling = true)
    {
        ReserveTankPct Refill(MuscleGroup group, bool drained, PowerW usedW)
        {
            ReserveTankPct ceilingNowPct = _state.CeilingPct(group.Kind);
            PowerW limitW = PowerW.Max(PowerW.W(Fraction.One), _state.GroupLimitWattsNow(group.Kind, phase));
            // Sub-critical-power recovery margin (Skiba 2012) with 1e-6 deadband at the limit
            // so finite-precision pace bisection never causes on-off oscillation near 2%.
            Fraction rawMargin = (limitW - usedW) / limitW;
            Fraction margin = rawMargin <= Fraction.Of(1e-6) ? Fraction.Zero : rawMargin.Limit01();
            group.StepReserve(ceilingNowPct, sleeping, drained, margin, elapsedWorldHours,
                easeExcessToCeiling);
            return group.ReservePct;
        }
        return new GroupTriple<ReserveTankPct>(
            Refill(_state.Legs, drainedBy.Legs, wattsPerGroup.Legs),
            Refill(_state.Arms, drainedBy.Arms, wattsPerGroup.Arms),
            Refill(_state.Back, drainedBy.Back, wattsPerGroup.Back));
    }

    /// <summary>Predicts how long until the body crosses its next internal
    /// threshold (out-of-fuel floor or any group's exhaustion floor) at the
    /// given effort, phase, altitude, and shivering load.</summary>
    internal WorldSeconds NextThresholdInSeconds(
        PowerW effortWatts,
        bool carrying,
        HourOfDay phase,
        LoadKg handCarryKg = default,
        Meter? elevationAslMeters = null,
        PowerW shiveringWatts = default)
    {
        WorldSeconds smallest = WorldSeconds.PositiveInfinity;
        WorldSeconds margin = WorldSeconds.Seconds(1e-5);
        Meter elevAsl = elevationAslMeters ?? _state.LastElevationAslMeters;
        PowerW totalBurnW = PowerW.Max(PowerW.Zero, effortWatts)
            + PowerW.Max(PowerW.Zero, shiveringWatts);
        bool outOfFuel = _state.IsOutOfFuel;
        if (!outOfFuel && totalBurnW > PowerW.Zero)
        {
            PctPerHour burnRate = _state.Glycogen.BurnPerHour(
                totalBurnW, _state.EffectiveVo2maxWattsAt(elevAsl));
            if (burnRate > PctPerHour.Zero)
            {
                GlycogenPct floorPct = _state.Nutrition.LiverGlycogenMassG <= Energy.LowLiverFloorMassG
                    ? Energy.LowFuelAlertGlycogenPct : Energy.OutOfFuelFloorPct;
                GlycogenPct gap = _state.GlycogenStorePct - floorPct;
                if (gap > GlycogenPct.Zero)
                    smallest = WorldSeconds.Min(smallest,
                        (gap / burnRate).ToWorldSeconds() + margin);
            }
        }

        ActClass actClass = carrying ? ActClass.HandCarry : ActClass.Locomotion;
        GroupTriple<PowerW> watts = BodyState.SplitWattsTriple(effortWatts, actClass, handCarryKg);
        foreach (MuscleGroup group in _state.Groups)
        {
            if (group.Exhausted) continue;
            PowerW limit = _state.GroupLimitWattsNow(group.Kind, phase, elevAsl);
            PowerW surplus = watts[group.Kind] - limit;
            if (surplus <= PowerW.Zero) continue;
            PctPerHour rate = group.ReserveDrainPerHour(surplus);
            if (rate <= PctPerHour.Zero) continue;
            ReserveTankPct gap = group.ReservePct - Energy.ExhaustionEntryPct;
            if (gap <= ReserveTankPct.Zero) continue;
            smallest = WorldSeconds.Min(smallest,
                (gap / rate).ToWorldSeconds() + margin);
        }
        return smallest;
    }
}
