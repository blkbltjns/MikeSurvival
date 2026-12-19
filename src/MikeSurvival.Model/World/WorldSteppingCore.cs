using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Bounded FIFO world event log shared by <see cref="World"/> and <see cref="TerrainWorld"/>.</summary>
internal sealed class WorldEventLog
{
    internal const int EventLogLimit = 400;

    private readonly List<WorldEvent> _events = new();

    public IReadOnlyList<WorldEvent> Events => _events;

    public void Record(WorldSeconds atSeconds, string what)
    {
        _events.Add(new WorldEvent(atSeconds, what));
        while (_events.Count > EventLogLimit)
            _events.RemoveAt(0);
    }
}

/// <summary>
/// Edge-triggered vital threshold tracker for fuel exhaustion, muscle-group reserve exhaustion/recovery,
/// hypothermia, hyperthermia, dehydration, low/high blood sodium, and thermal sleep wake-interrupts.
/// </summary>
internal sealed class VitalThresholdTracker
{
    [Flags]
    private enum ClinicalAlertFlags
    {
        None = 0,
        OutOfFuel = 1 << 0,
        LegsExhausted = 1 << 1,
        ArmsExhausted = 1 << 2,
        BackExhausted = 1 << 3,
        Hypothermic = 1 << 4,
        Overheated = 1 << 5,
        Dehydrated = 1 << 6,
        LowSodium = 1 << 7,
        HighSodium = 1 << 8,
    }

    private ClinicalAlertFlags _activeAlerts;

    public VitalThresholdTracker(BodyState initialState)
    {
        if (initialState is null)
            throw new ArgumentNullException(nameof(initialState));

        _activeAlerts = EvaluateAlertFlags(initialState);
    }

    /// <summary>
    /// Evaluates vital edge transitions and thermal wake-interrupts at <paramref name="atSeconds"/>,
    /// appending events to <paramref name="log"/> and returning the wake reason when a sleeping
    /// survivor must wake up (otherwise <c>null</c>).
    /// </summary>
    public string? CheckAndRecord(
        BodyState body,
        bool isSleeping,
        WorldSeconds atSeconds,
        WorldEventLog log)
    {
        ClinicalAlertFlags next = EvaluateAlertFlags(body);
        ClinicalAlertFlags prev = _activeAlerts;

        if (Entered(prev, next, ClinicalAlertFlags.OutOfFuel))
            log.Record(atSeconds, "the fuel store runs out — the pace drops to a slow walk");

        RecordExhaustionEdge(prev, next, ClinicalAlertFlags.LegsExhausted, "legs", atSeconds, log);
        RecordExhaustionEdge(prev, next, ClinicalAlertFlags.ArmsExhausted, "arms", atSeconds, log);
        RecordExhaustionEdge(prev, next, ClinicalAlertFlags.BackExhausted, "back", atSeconds, log);

        if (Entered(prev, next, ClinicalAlertFlags.Hypothermic))
            log.Record(atSeconds, FormattableString.Invariant(
                $"core temperature drops below {ThermalState.MildHypothermiaC.Celsius():0.0} °C — hypothermia setting in"));

        if (Entered(prev, next, ClinicalAlertFlags.Overheated))
            log.Record(atSeconds, FormattableString.Invariant(
                $"core temperature climbs past {ThermalState.StrainedHeatC.Celsius():0.0} °C — overheating"));

        if (Entered(prev, next, ClinicalAlertFlags.Dehydrated))
            log.Record(atSeconds, FormattableString.Invariant(
                $"fluid deficit reaches {HydrationState.StrainedDehydrationPct.Points():0}% of body weight — dehydrated"));

        if (Entered(prev, next, ClinicalAlertFlags.LowSodium))
            log.Record(atSeconds, FormattableString.Invariant(
                $"blood sodium drops below {HydrationState.StrainedLowSodiumMmolL.MmolPerL():0} mmol/L — low-salt imbalance"));

        if (Entered(prev, next, ClinicalAlertFlags.HighSodium))
            log.Record(atSeconds, FormattableString.Invariant(
                $"blood sodium climbs past {HydrationState.StrainedHighSodiumMmolL.MmolPerL():0} mmol/L — high-salt strain"));

        _activeAlerts = next;

        if (!isSleeping)
            return null;

        // [D] Vigorous shivering (>= 80 W) or unsafe core temperature wakes a sleeping survivor.
        string? wakeReason = body.Thermal.LastShiveringWatts >= ThermalState.WakeShiveringInterruptWatts
            ? "woke up shivering hard from the cold"
            : body.Thermal.CoreTempC <= ThermalState.WakeColdInterruptC
                ? "woke up dangerously cold"
                : body.Thermal.CoreTempC >= ThermalState.WakeHeatInterruptC
                    ? "woke up overheated and drenched in sweat"
                    : null;
        if (wakeReason is not null)
            log.Record(atSeconds, wakeReason);
        return wakeReason;
    }

    private static ClinicalAlertFlags EvaluateAlertFlags(BodyState state)
    {
        ClinicalAlertFlags flags = ClinicalAlertFlags.None;
        if (state.IsOutOfFuel) flags |= ClinicalAlertFlags.OutOfFuel;
        if (state.Legs.Exhausted) flags |= ClinicalAlertFlags.LegsExhausted;
        if (state.Arms.Exhausted) flags |= ClinicalAlertFlags.ArmsExhausted;
        if (state.Back.Exhausted) flags |= ClinicalAlertFlags.BackExhausted;
        if (state.Thermal.CoreTempC <= ThermalState.MildHypothermiaC) flags |= ClinicalAlertFlags.Hypothermic;
        if (state.Thermal.CoreTempC >= ThermalState.StrainedHeatC) flags |= ClinicalAlertFlags.Overheated;
        if (state.Hydration.DehydrationPct >= HydrationState.StrainedDehydrationPct) flags |= ClinicalAlertFlags.Dehydrated;
        if (state.Hydration.PlasmaSodiumMmolL <= HydrationState.StrainedLowSodiumMmolL) flags |= ClinicalAlertFlags.LowSodium;
        if (state.Hydration.PlasmaSodiumMmolL >= HydrationState.StrainedHighSodiumMmolL) flags |= ClinicalAlertFlags.HighSodium;
        return flags;
    }

    private static bool Entered(ClinicalAlertFlags prev, ClinicalAlertFlags next, ClinicalAlertFlags flag)
        => (next & flag) != 0 && (prev & flag) == 0;

    private static void RecordExhaustionEdge(
        ClinicalAlertFlags prev,
        ClinicalAlertFlags next,
        ClinicalAlertFlags flag,
        string part,
        WorldSeconds atSeconds,
        WorldEventLog log)
    {
        bool was = (prev & flag) != 0;
        bool now = (next & flag) != 0;
        if (now && !was)
            log.Record(atSeconds, $"the {part} reserve reaches the empty mark — the pace is held to what the reserve supports");
        else if (!now && was)
            log.Record(atSeconds, $"the {part} reserve climbs off the empty mark — the pace lifts");
    }
}

/// <summary>Shared activity execution, refusal evaluation, and open-rate estimation for <see cref="World"/> and <see cref="TerrainWorld"/>.</summary>
internal static class WorldActivityExecutor
{
    private static PerformResult PerformAct(
        Body body,
        bool sleeping,
        bool moves,
        SpeedMps askedPaceMps,
        LoadKg handCarryKg,
        LoadKg packKg,
        GradePct gradePct,
        SimContext ctx,
        WorldHours hours)
    {
        bool carrying = !sleeping && handCarryKg > LoadKg.Zero;
        bool moving = !sleeping && moves && askedPaceMps > SpeedMps.Zero;
        if (moving)
            return carrying
                ? body.Perform(new HandCarry(askedPaceMps, gradePct, handCarryKg, packKg), ctx, hours)
                : packKg >= Energy.LoadedMarchThresholdKg
                    ? body.Perform(new March(askedPaceMps, gradePct, packKg), ctx, hours)
                    : body.Perform(new Walk(askedPaceMps, gradePct, packKg), ctx, hours);
        return carrying
            ? body.Perform(new HandCarry(SpeedMps.Zero, gradePct, handCarryKg, packKg), ctx, hours)
            : body.Perform(new Stand(), ctx, hours);
    }

    public static PerformResult PerformOrStand(
        Body body,
        bool sleeping,
        bool moves,
        SpeedMps askedPaceMps,
        LoadKg handCarryKg,
        LoadKg packKg,
        GradePct gradePct,
        SimContext ctx,
        WorldHours hours,
        out string refusalReason)
    {
        PerformResult result = PerformAct(
            body, sleeping, moves, moves ? askedPaceMps : SpeedMps.Zero, handCarryKg, packKg, gradePct, ctx, hours);
        if (result.Performed)
        {
            refusalReason = "";
            return result;
        }
        refusalReason = result.RefusalReason;
        return body.Perform(new Stand(), ctx, hours);
    }

    public static string CurrentRefusalReason(
        Body body,
        bool sleeping,
        bool moves,
        SpeedMps askedPaceMps,
        LoadKg handCarryKg,
        LoadKg packKg,
        GradePct gradePct)
    {
        if (sleeping)
            return "";
        bool carrying = handCarryKg > LoadKg.Zero;
        bool moving = moves && askedPaceMps > SpeedMps.Zero;
        if (moving)
            return carrying
                ? body.RefusalReason(new HandCarry(askedPaceMps, gradePct, handCarryKg, packKg))
                : packKg >= Energy.LoadedMarchThresholdKg
                    ? body.RefusalReason(new March(askedPaceMps, gradePct, packKg))
                    : body.RefusalReason(new Walk(askedPaceMps, gradePct, packKg));
        return carrying
            ? body.RefusalReason(new HandCarry(SpeedMps.Zero, gradePct, handCarryKg, packKg))
            : "";
    }

    public static void EstimateOpenRates(
        Body body,
        bool sleeping,
        bool moves,
        SpeedMps askedPaceMps,
        LoadKg handCarryKg,
        LoadKg packKg,
        GradePct gradePct,
        string surfaceName,
        HourOfDay settledHourOfDay,
        EnvironmentState environment,
        TerrainMultiplier? terrainOverride,
        SpeedMps? maxSpeedOverride,
        bool overrideTerrainIncludesLoadSinkage,
        out string refusalReason,
        out SpeedMps creditedSpeedMps,
        out PowerW effortWatts,
        out bool rateCarrying)
    {
        SpeedMps effectiveAskedPaceMps = moves ? askedPaceMps : SpeedMps.Zero;
        refusalReason = CurrentRefusalReason(
            body, sleeping, moves, effectiveAskedPaceMps, handCarryKg, packKg, gradePct);
        bool refused = !string.IsNullOrEmpty(refusalReason);
        rateCarrying = !sleeping && !refused && handCarryKg > LoadKg.Zero;
        (creditedSpeedMps, effortWatts) =
            sleeping || refused || (!moves && handCarryKg <= LoadKg.Zero)
                ? (SpeedMps.Zero, PowerW.Zero)
                : body.EstimateLocomotion(
                    effectiveAskedPaceMps, gradePct, packKg, handCarryKg, surfaceName,
                    settledHourOfDay, terrainOverride, maxSpeedOverride, environment,
                    overrideTerrainIncludesLoadSinkage);
    }
}

/// <summary>Shared fixed-grid stepping, pending-time commit, and sleep-dilation rescaling helpers.</summary>
internal static class WorldStepClock
{
    public static readonly WorldSeconds MinStepSeconds = WorldSeconds.Seconds(1e-4);
    private static readonly WorldSeconds GridSnapEpsilonSeconds = WorldSeconds.Seconds(1e-6);
    private const int MaxZeroProgressIterations = 64;

    public static HourOfDay HourOfDayAt(WorldClock clock, WorldSeconds pendingAfterSeconds)
        => clock.HourOfDay.HoursLater(-pendingAfterSeconds.ToHours());

    public static WorldSeconds RescalePendingOnSleepChange(
        WorldClock clock,
        WorldSeconds pendingSeconds,
        bool wasSleeping,
        bool nowSleeping,
        out HourOfDay syncedHourOfDay)
    {
        if (wasSleeping && !nowSleeping && pendingSeconds > WorldSeconds.Zero)
        {
            WorldSeconds undilated = WorldSeconds.Seconds(
                pendingSeconds.Seconds() / WorldClock.SleepTimeMultiplier);
            WorldSeconds excess = pendingSeconds - undilated;
            clock.HourOfDay = clock.HourOfDay.HoursLater(-excess.ToHours());
            syncedHourOfDay = clock.HourOfDay;
            return undilated;
        }
        if (!wasSleeping && nowSleeping && pendingSeconds > WorldSeconds.Zero)
        {
            WorldSeconds dilated = WorldSeconds.Seconds(
                pendingSeconds.Seconds() * WorldClock.SleepTimeMultiplier);
            WorldSeconds added = dilated - pendingSeconds;
            clock.HourOfDay = clock.HourOfDay.HoursLater(added.ToHours());
            syncedHourOfDay = clock.HourOfDay;
            return dilated;
        }
        syncedHourOfDay = clock.HourOfDay;
        return pendingSeconds;
    }

    /// <summary>
    /// Computes the next fixed-grid step span from <paramref name="elapsedSeconds"/> on a grid of
    /// <paramref name="stepLengthSeconds"/>, shortened only to land cleanly on <paramref name="toEventSeconds"/>.
    /// Snaps floating-point grid boundary dust (&lt;= 0.000001 s) without shrinking to pending frame time or
    /// inflating genuine sub-MinStep event spans.
    /// </summary>
    public static WorldSeconds ComputeNextStepSpan(
        WorldSeconds elapsedSeconds,
        WorldSeconds stepLengthSeconds,
        WorldSeconds toEventSeconds)
    {
        WorldSeconds rem = elapsedSeconds.Remainder(stepLengthSeconds);
        WorldSeconds toGrid = (rem <= GridSnapEpsilonSeconds || (stepLengthSeconds - rem) <= GridSnapEpsilonSeconds)
            ? stepLengthSeconds
            : stepLengthSeconds - rem;
        if (toEventSeconds <= WorldSeconds.Zero)
            return toGrid;
        return toEventSeconds < toGrid ? toEventSeconds : toGrid;
    }

    public static void AdvanceGridSteps(
        WorldSeconds stepLengthSeconds,
        Func<WorldSeconds> getElapsedSeconds,
        Func<WorldSeconds> getPendingSeconds,
        Func<WorldSeconds> timeToNextEvent,
        Func<bool> onEventDue,
        Action<WorldSeconds> executeStep)
    {
        WorldSeconds lastElapsed = getElapsedSeconds();
        int zeroProgressIterations = 0;

        while (true)
        {
            WorldSeconds toEvent = timeToNextEvent();
            if (toEvent <= WorldSeconds.Zero)
            {
                if (onEventDue())
                {
                    if (++zeroProgressIterations > MaxZeroProgressIterations)
                        throw new InvalidOperationException(
                            "World fixed-grid stepping loop exceeded zero-progress transition limit.");
                    continue;
                }
                toEvent = MinStepSeconds;
            }

            WorldSeconds want = ComputeNextStepSpan(getElapsedSeconds(), stepLengthSeconds, toEvent);
            WorldSeconds pending = getPendingSeconds();
            if (want <= WorldSeconds.Zero || pending < want)
                break;

            executeStep(want);
            onEventDue();

            WorldSeconds nowElapsed = getElapsedSeconds();
            if (nowElapsed > lastElapsed)
            {
                lastElapsed = nowElapsed;
                zeroProgressIterations = 0;
            }
            else if (++zeroProgressIterations > MaxZeroProgressIterations)
            {
                throw new InvalidOperationException(
                    "World fixed-grid stepping loop made no time progress.");
            }
        }
    }

    public static bool AdvancePendingTime(
        Func<WorldSeconds> getElapsedSeconds,
        Func<WorldSeconds> getPendingSeconds,
        Func<WorldSeconds> timeToNextEvent,
        Func<bool> onEventDue,
        Func<WorldSeconds, bool> tryExecuteStep)
    {
        WorldSeconds lastElapsed = getElapsedSeconds();
        int zeroProgressIterations = 0;

        while (true)
        {
            WorldSeconds pending = getPendingSeconds();
            if (pending <= WorldSeconds.Zero)
                break;

            WorldSeconds toEvent = timeToNextEvent();
            if (toEvent <= WorldSeconds.Zero)
            {
                if (onEventDue())
                {
                    if (++zeroProgressIterations > MaxZeroProgressIterations)
                        throw new InvalidOperationException(
                            "World pending-time stepping loop exceeded zero-progress transition limit.");
                    continue;
                }
                toEvent = MinStepSeconds;
            }

            WorldSeconds want = toEvent < pending ? toEvent : pending;
            if (want <= WorldSeconds.Zero)
                break;

            if (!tryExecuteStep(want))
                return false;
            onEventDue();

            WorldSeconds nowElapsed = getElapsedSeconds();
            if (nowElapsed > lastElapsed)
            {
                lastElapsed = nowElapsed;
                zeroProgressIterations = 0;
            }
            else if (++zeroProgressIterations > MaxZeroProgressIterations)
            {
                throw new InvalidOperationException(
                    "World pending-time stepping loop made no time progress.");
            }
        }
        return true;
    }
}
