namespace MikeSurvival.Model;

public sealed partial class Body
{
    // --- movement phase resolution and anaerobic reserve splitting

    private (SpeedMps CreditedSpeedMps, PowerW EffortWatts, PowerW CriticalPowerNowWatts,
        GroupTriple<bool> DrainedBy, GroupTriple<PowerW> WattsPerGroup, bool RefilledInSplit)
        StepMovementAndEnergyDrain(SimInputs inputs, WorldHours elapsedWorldHours,
            bool onHandCarry, ActClass actClassUsed)
    {
        PowerW effortWatts = PowerW.Zero;
        PowerW criticalPowerNowWatts = PowerW.Zero;
        SpeedMps creditedSpeedMps = SpeedMps.Zero;
        GroupTriple<bool> drainedBy = default;
        var zeroGroups = new GroupTriple<PowerW>(PowerW.Zero, PowerW.Zero, PowerW.Zero);

        if (inputs.Sleeping)
            return (creditedSpeedMps, effortWatts, criticalPowerNowWatts, drainedBy, zeroGroups, false);

        HourOfDay phase = inputs.HourOfDay ?? BodyRhythm.NeutralHour;
        bool standingOnly = inputs.SpeedMps <= MovingEpsilonMps;
        if (standingOnly)
        {
            if (!onHandCarry)
                return (creditedSpeedMps, effortWatts, criticalPowerNowWatts, drainedBy, zeroGroups, false);

            PowerW basalAwakeW = _state.Nutrition.BasalWatts(false);
            effortWatts = Gait.StandingCarryWatts(
                _state.BodyMassKg, inputs.LoadKg, inputs.HandCarryKg, basalAwakeW);
            if (effortWatts < basalAwakeW) effortWatts = basalAwakeW;
            criticalPowerNowWatts = _state.CriticalPowerWatts(phase);
            GroupTriple<PowerW> standGroups = BodyState.SplitWattsTriple(
                effortWatts, ActClass.HandCarry, inputs.HandCarryKg);
            if (elapsedWorldHours > WorldHours.Zero)
            {
                foreach (MuscleGroup group in _state.Groups)
                {
                    PowerW groupWatts = standGroups[group.Kind];
                    PowerW groupLimitWatts = _state.GroupLimitWattsNow(group.Kind, phase);
                    PowerW surplusWatts = groupWatts - groupLimitWatts;
                    if (surplusWatts <= PowerW.Zero) continue;
                    group.ApplyReserveDrain(surplusWatts, elapsedWorldHours);
                    drainedBy = drainedBy.With(group.Kind, true);
                }
            }
            return (creditedSpeedMps, effortWatts, criticalPowerNowWatts, drainedBy, standGroups, false);
        }

        (TerrainMultiplier terrainMultiplier, SpeedMps maxSpeedMps) =
            BodyState.LookupSurface(inputs.SurfaceName);
        if (inputs.OverrideTerrainMultiplier is { } overrideTerrain)
            terrainMultiplier = overrideTerrain;

        criticalPowerNowWatts = _state.CriticalPowerWatts(phase);
        if (elapsedWorldHours <= WorldHours.Zero)
        {
            var (singleSpeed, singleEffort, singleGroups) = ResolveMovementPhase(
                inputs, terrainMultiplier, maxSpeedMps, phase, onHandCarry, actClassUsed);
            return (singleSpeed, singleEffort, criticalPowerNowWatts, drainedBy, singleGroups, false);
        }

        // Split the movement step at any mid-tick anaerobic exhaustion instant so direct
        // Body.Perform calls conserve reserve energy, refill non-draining groups cleanly in
        // post-exhaustion phases, and match 1 s vs 600 s ticks.
        Fraction totalHours = elapsedWorldHours.Hours();
        WorldHours remHours = elapsedWorldHours;
        Fraction weightedSpeed = Fraction.Zero;
        Fraction weightedEffort = Fraction.Zero;
        WorldHours walkedSubHours = WorldHours.Zero;
        Fraction weightedGroupLegsW = Fraction.Zero;
        Fraction weightedGroupArmsW = Fraction.Zero;
        Fraction weightedGroupBackW = Fraction.Zero;
        Fraction weightedSurplusLegsW = Fraction.Zero;
        Fraction weightedSurplusArmsW = Fraction.Zero;
        Fraction weightedSurplusBackW = Fraction.Zero;
        int phasesExecuted = 0;

        for (int phaseIdx = 0; phaseIdx < 8 && remHours > WorldHours.Zero; phaseIdx++)
        {
            phasesExecuted++;
            var (phaseSpeed, phaseEffort, phaseGroups) = ResolveMovementPhase(
                inputs, terrainMultiplier, maxSpeedMps, phase, onHandCarry, actClassUsed);

            WorldHours subHours = remHours;
            bool splitForExhaustion = false;
            if (phaseIdx < 7)
            {
                foreach (MuscleGroup group in _state.Groups)
                {
                    if (group.Exhausted) continue;
                    PowerW surplusW = phaseGroups[group.Kind] - _state.GroupLimitWattsNow(group.Kind, phase);
                    if (surplusW <= PowerW.Zero) continue;
                    PctPerHour ratePctPerH = group.ReserveDrainPerHour(surplusW);
                    ReserveTankPct gap = group.ReservePct - Energy.ExhaustionEntryPct;
                    if (ratePctPerH > PctPerHour.Zero && gap > ReserveTankPct.Zero)
                    {
                        WorldHours exhH = gap / ratePctPerH;
                        if (exhH < subHours)
                        {
                            subHours = exhH;
                            splitForExhaustion = true;
                        }
                    }
                }
            }

            Fraction dtH = subHours.Hours();
            GroupTriple<bool> phaseDrained = default;
            foreach (MuscleGroup group in _state.Groups)
            {
                PowerW surplusW = phaseGroups[group.Kind] - _state.GroupLimitWattsNow(group.Kind, phase);
                if (surplusW <= PowerW.Zero) continue;
                group.ApplyReserveDrain(surplusW, subHours);
                // Prevent 1-ULP IEEE-754 undershoot from stalling exhaustion across extra iterations.
                if (splitForExhaustion && !group.Exhausted
                    && (group.ReservePct.Percent() - Energy.ExhaustionEntryPct.Percent()) <= Fraction.Of(1e-7))
                    group.ReservePct = Energy.ExhaustionEntryPct;
                drainedBy = drainedBy.With(group.Kind, true);
                phaseDrained = phaseDrained.With(group.Kind, true);
                Fraction surplusEnergy = surplusW.W() * dtH;
                switch (group.Kind)
                {
                    case GroupKind.Arms: weightedSurplusArmsW += surplusEnergy; break;
                    case GroupKind.Back: weightedSurplusBackW += surplusEnergy; break;
                    default: weightedSurplusLegsW += surplusEnergy; break;
                }
            }
            // Refill non-draining groups within each sub-phase so secondary groups (e.g., Back)
            // recover properly after primary exhaustion instead of staying locked for the tick.
            // Defer excess-above-ceiling easing to the post-burn EaseReservesToCeiling pass in TakeStep.
            StepReserveRefill(inputs.Sleeping, phaseDrained, phaseGroups, phase, subHours,
                easeExcessToCeiling: false);

            if (phaseSpeed > MovingEpsilonMps)
                walkedSubHours += subHours;
            weightedSpeed += phaseSpeed.Mps() * dtH;
            weightedEffort += phaseEffort.W() * dtH;
            weightedGroupLegsW += phaseGroups.Legs.W() * dtH;
            weightedGroupArmsW += phaseGroups.Arms.W() * dtH;
            weightedGroupBackW += phaseGroups.Back.W() * dtH;
            remHours = WorldHours.Hours((remHours.Hours() - dtH).Max(Fraction.Zero));
        }

        _state.Legs.WriteAboveLimitDrainWatts(PowerW.W(weightedSurplusLegsW / totalHours));
        _state.Arms.WriteAboveLimitDrainWatts(PowerW.W(weightedSurplusArmsW / totalHours));
        _state.Back.WriteAboveLimitDrainWatts(PowerW.W(weightedSurplusBackW / totalHours));

        creditedSpeedMps = SpeedMps.Mps(weightedSpeed / totalHours);
        effortWatts = PowerW.W(weightedEffort / totalHours);
        var wattsPerGroup = new GroupTriple<PowerW>(
            PowerW.W(weightedGroupLegsW / totalHours),
            PowerW.W(weightedGroupArmsW / totalHours),
            PowerW.W(weightedGroupBackW / totalHours));

        if (walkedSubHours > WorldHours.Zero)
            _state.WalkedSinceSleepHours += walkedSubHours;

        return (creditedSpeedMps, effortWatts, criticalPowerNowWatts,
            drainedBy, wattsPerGroup, phasesExecuted > 0);
    }

    /// <summary>Read-only estimate of capped pace and effort for a movement activity
    /// on the given terrain/stretch, used by World to project boundaries without
    /// rubber-banding.</summary>
    internal (SpeedMps CappedPaceMps, PowerW EffortWatts) EstimateLocomotion(
        SpeedMps askedPaceMps, GradePct gradePct, LoadKg packKg, LoadKg handCarryKg,
        string surfaceName, HourOfDay phase,
        TerrainMultiplier? overrideTerrainMultiplier = null,
        SpeedMps? overrideMaxSpeedMps = null,
        EnvironmentState? environment = null,
        bool overrideTerrainIncludesLoadSinkage = false)
    {
        if (askedPaceMps <= MovingEpsilonMps)
        {
            if (handCarryKg <= CarryEpsilonKg)
                return (SpeedMps.Zero, PowerW.Zero);
            LoadKg totalLoad = LoadKg.Kg(packKg.Kg() + handCarryKg.Kg());
            PowerW minAwakeW = _state.Nutrition.BasalWatts(false);
            PowerW standW = Gait.StandingCarryWatts(
                _state.BodyMassKg, totalLoad, handCarryKg, minAwakeW);
            return (SpeedMps.Zero, standW < minAwakeW ? minAwakeW : standW);
        }
        (TerrainMultiplier terrainMultiplier, SpeedMps maxSpeedMps) =
            BodyState.LookupSurface(surfaceName);
        if (overrideTerrainMultiplier is { } overrideTerrain)
            terrainMultiplier = overrideTerrain;
        bool onHandCarry = handCarryKg > CarryEpsilonKg;
        var probe = new SimInputs
        {
            SpeedMps = askedPaceMps,
            GradePct = gradePct,
            LoadKg = LoadKg.Kg(packKg.Kg() + handCarryKg.Kg()),
            HandCarryKg = handCarryKg,
            SurfaceName = surfaceName,
            HourOfDay = phase,
            Environment = environment ?? EnvironmentState.TemperateDefault,
            OverrideTerrainMultiplier = overrideTerrainMultiplier,
            OverrideTerrainIncludesLoadSinkage = overrideTerrainIncludesLoadSinkage,
            OverrideMaxSpeedMps = overrideMaxSpeedMps,
        };
        var (pace, effort, _) = ResolveMovementPhase(probe, terrainMultiplier, maxSpeedMps,
            phase, onHandCarry, onHandCarry ? ActClass.HandCarry : ActClass.Locomotion,
            elevationAslMeters: environment?.ElevationAslMeters);
        return (pace, effort);
    }

    private (SpeedMps PaceMps, PowerW EffortWatts, GroupTriple<PowerW> WattsPerGroup)
        ResolveMovementPhase(SimInputs inputs, TerrainMultiplier terrainMultiplier,
            SpeedMps maxSpeedMps, HourOfDay phase, bool onHandCarry, ActClass actClassUsed,
            Meter? elevationAslMeters = null)
    {
        Meter elevAsl = elevationAslMeters ?? _state.LastElevationAslMeters;
        SpeedMps paceMps = inputs.SpeedMps;
        if (inputs.OverrideMaxSpeedMps.HasValue)
        {
            SpeedMps overrideMaxMps = SpeedMps.Max(SpeedMps.Zero, inputs.OverrideMaxSpeedMps.Value);
            if (maxSpeedMps > overrideMaxMps)
                maxSpeedMps = overrideMaxMps;
        }
        if (paceMps > maxSpeedMps) paceMps = maxSpeedMps;

        // Apply all continuous speed scalers BEFORE intersecting with power caps so
        // min(scaledPace, powerCaps) stays continuous, monotonic, and never double-penalizes.
        if (_state.GlycogenStorePct < Energy.LowGlycogenTaperStartPct)
        {
            Fraction span = Energy.LowGlycogenTaperStartPct.Percent()
                - Energy.OutOfFuelFloorPct.Percent();
            Fraction t = ((_state.GlycogenStorePct.Percent()
                - Energy.OutOfFuelFloorPct.Percent()) / span).Limit01();
            Fraction scale = Energy.OutOfFuelPaceFrac
                + (Fraction.One - Energy.OutOfFuelPaceFrac) * t;
            paceMps *= scale;
        }
        Fraction strengthScale = _state.StrengthPaceScale();
        if (strengthScale < Fraction.One)
            paceMps *= strengthScale;
        Fraction vitalPaceScale = _state.Thermal.ThermalPerformanceMultiplier()
            * _state.Hydration.HydrationPerformanceMultiplier();
        if (vitalPaceScale < Fraction.One)
            paceMps *= vitalPaceScale;

        // Smooth aerobic fuel-ceiling ramp across 35% -> 20% muscle glycogen and smoothly
        // across 40% -> 25% muscle glycogen when liver is depleted (10 g -> 5 g).
        Fraction glycPct = _state.GlycogenStorePct.Percent();
        Fraction liverG = _state.Nutrition.LiverGlycogenMassG.Grams();
        Fraction muscleFuelT = ((glycPct - Energy.OutOfFuelFloorPct.Percent())
            / Energy.MuscleFuelTaperSpanPct.Points()).Limit01();
        Fraction liverWeight = ((Energy.LowLiverUpperGlycogenPct.Percent() - glycPct)
            / Energy.LowLiverGlycogenSpanPct.Points()).Limit01();
        Fraction rawLiverT = ((liverG - Energy.LowLiverFloorMassG.Grams())
            / Energy.LowLiverSpanMassG.Grams()).Limit01();
        Fraction liverFuelT = Fraction.One - liverWeight * (Fraction.One - rawLiverT);
        Fraction fuelT = muscleFuelT.Min(liverFuelT);
        PowerW effectiveVo2maxW = _state.EffectiveVo2maxWattsAt(elevAsl);
        PowerW peakBurstW = effectiveVo2maxW * Energy.PeakBurstVo2Ratio;
        PowerW fuelCapW = fuelT < Fraction.One
            ? effectiveVo2maxW * (Energy.FuelDepletedCeilingFrac + Energy.FuelCeilingSpanRatio * fuelT)
            : peakBurstW;
        PowerW wholeBodyCapW = PowerW.Min(fuelCapW, peakBurstW);

        bool terrainIncludesLoadSinkage = inputs.OverrideTerrainIncludesLoadSinkage;
        if (paceMps > MovingEpsilonMps)
        {
            PowerW gripW = onHandCarry ? Gait.HandGripWatts(inputs.HandCarryKg) : PowerW.Zero;
            PowerW locomotionBudgetW = wholeBodyCapW - gripW;
            SpeedMps capMps = locomotionBudgetW > PowerW.Zero
                ? BodyState.PaceForWholeBodyWatts(
                    _state.BodyMassKg, inputs.LoadKg, inputs.GradePct, _state.MuscleDamagePct,
                    terrainMultiplier, locomotionBudgetW, terrainIncludesLoadSinkage)
                : SpeedMps.Zero;
            if (paceMps > capMps) paceMps = capMps;

            // Intersect sustainable power cap across ALL exhausted groups (subtracting
            // HandGripWatts so total effort never overshoots critical power on hand carries).
            ActClass moveClass = onHandCarry ? ActClass.HandCarry : ActClass.Locomotion;
            foreach (MuscleGroup group in _state.Groups)
            {
                if (!group.Exhausted) continue;
                PowerW groupWholeBudgetW = BodyState.WattsAtGroupLimit(
                    group.Kind, _state.GroupLimitWattsNow(group.Kind, phase, elevAsl),
                    moveClass, inputs.HandCarryKg) - gripW;
                SpeedMps sustainableMps = groupWholeBudgetW > PowerW.Zero
                    ? BodyState.PaceForWholeBodyWatts(
                        _state.BodyMassKg, inputs.LoadKg, inputs.GradePct, _state.MuscleDamagePct,
                        terrainMultiplier, groupWholeBudgetW, terrainIncludesLoadSinkage)
                    : SpeedMps.Zero;
                if (paceMps > sustainableMps) paceMps = sustainableMps;
            }
            if (onHandCarry)
            {
                // Blend carry pace cap smoothly across small hand loads [0, 3 kg] so holding
                // a 0.2 kg item does not abruptly clamp running speed.
                SpeedMps rawCarryMps = _state.CarryPaceCapMps(inputs.LoadKg,
                    inputs.GradePct, terrainMultiplier, phase, inputs.HandCarryKg,
                    terrainIncludesLoadSinkage, elevAsl);
                Fraction carryBlend = (inputs.HandCarryKg.Kg() / Fraction.Of(3.0)).Limit01();
                SpeedMps carryMps = SpeedMps.Mps(
                    maxSpeedMps.Mps() * (Fraction.One - carryBlend)
                    + rawCarryMps.Mps() * carryBlend);
                if (paceMps > carryMps) paceMps = carryMps;
            }
        }

        if (paceMps <= MovingEpsilonMps)
        {
            if (!onHandCarry)
                return (SpeedMps.Zero, PowerW.Zero, new GroupTriple<PowerW>(PowerW.Zero, PowerW.Zero, PowerW.Zero));

            PowerW basalAwakeW = _state.Nutrition.BasalWatts(false);
            PowerW standEffortW = Gait.StandingCarryWatts(
                _state.BodyMassKg, inputs.LoadKg, inputs.HandCarryKg, basalAwakeW);
            if (standEffortW < basalAwakeW) standEffortW = basalAwakeW;
            GroupTriple<PowerW> standGroups = BodyState.SplitWattsTriple(
                standEffortW, ActClass.HandCarry, inputs.HandCarryKg);
            return (SpeedMps.Zero, standEffortW, standGroups);
        }

        PowerW effortW = Gait.CostWatts(
            _state.BodyMassKg, inputs.LoadKg, paceMps, inputs.GradePct,
            Fraction.One, _state.MuscleDamagePct, terrainMultiplier,
            terrainIncludesLoadSinkage: terrainIncludesLoadSinkage);
        if (onHandCarry)
            effortW += Gait.HandGripWatts(inputs.HandCarryKg);

        PowerW restFloorW = _state.Nutrition.BasalWatts(false);
        if (effortW < restFloorW)
            effortW = restFloorW;

        GroupTriple<PowerW> groupW = BodyState.SplitWattsTriple(effortW, actClassUsed, inputs.HandCarryKg);
        return (paceMps, effortW, groupW);
    }
}
