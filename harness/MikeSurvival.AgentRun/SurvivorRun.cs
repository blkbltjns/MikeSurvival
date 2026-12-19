using System.Text;
using System.Text.Json;
using MikeSurvival.Model;

namespace MikeSurvival.AgentRun;

/// <summary>One driven trek: the world over the golden route, the driver
/// asked every two world hours for a plan of half-hour steps, the body's
/// refusals enforced, and everything the survivor lived through written
/// into the diary the judges read.</summary>
public sealed class SurvivorRun
{
    public const double DefaultWaterLiters = 3.0;
    private const double BaseKitMassKg = 7.0;
    private static readonly double MaxSingleDrinkLiters =
        HydrationState.MaxGutWaterL.Liters().ToDisplayDouble();

    private readonly World _world;
    private readonly Llm _llm;
    private readonly bool _carryPack;
    private EnergyKcal _rationsKcal;
    private VolumeL _waterLiters;
    private readonly StringBuilder _diary = new();
    private readonly StringBuilder _blocks = new();

    /// <summary>Moving hours inside the decision block currently being written.</summary>
    private double _blockMovedHours;

    public SurvivorRun(
        Route route,
        double rationsKcal,
        Llm llm,
        bool carryPack = true,
        double startingWaterLiters = DefaultWaterLiters)
    {
        if (!double.IsFinite(rationsKcal) || rationsKcal < 0.0)
            throw new ArgumentOutOfRangeException(nameof(rationsKcal), "Starting rations must be finite and non-negative.");
        if (!double.IsFinite(startingWaterLiters) || startingWaterLiters < 0.0)
            throw new ArgumentOutOfRangeException(nameof(startingWaterLiters), "Starting water must be finite and non-negative.");

        _world = new World(route);
        // Eating and drinking are explicit acts here: the world provides no
        // ambient food or water, so rations and carried water are the only supplies.
        _world.FoodFraction = FoodFraction.Fraction(0.0);
        _world.AmbientHydration = false;
        _rationsKcal = EnergyKcal.Kcal(Fraction.Of(rationsKcal));
        _waterLiters = VolumeL.L(startingWaterLiters);
        _carryPack = carryPack;
        _llm = llm;
    }

    public async Task RunAsync()
    {
        double routeMiles = Program.MilesOf(_world.Route.TotalMeters);
        _diary.AppendLine(FormattableString.Invariant($"# The {routeMiles:0.##}-mile walk"));
        _diary.AppendLine();
        string packModeSuffix = _carryPack ? "." : " (unloaded walk).";
        _diary.AppendLine(FormattableString.Invariant(
            $"A survivor with dwindling food and water makes for the far end of the route. Decisions every {Program.DecisionHours:0.#} hours, half-hour steps inside them. Rations: {_rationsKcal.Kcal():0} kcal and water: {_waterLiters.Liters():0.0} L at the start{packModeSuffix}"));
        _diary.AppendLine();

        WorldSeconds horizonSeconds = WorldSeconds.Seconds(4.0 * 24.0 * 3600.0);
        WorldSeconds decisionIntervalSeconds = WorldSeconds.Seconds(Program.DecisionHours * 3600.0);
        WorldSeconds nextDecisionSeconds = WorldSeconds.Zero;
        // The finish line allows a small margin inside the route's exact end
        // so display rounding never forces an extra block for a few meters.
        double totalRouteMeters = Program.Num(_world.Route.TotalMeters.Meters());
        Meter finishLineMeters = Meter.Create(
            Math.Max(0.0, totalRouteMeters - Math.Min(100.0, totalRouteMeters * 0.01)));

        while (_world.State.ElapsedSeconds < horizonSeconds
               && _world.State.PositionMeters < finishLineMeters)
        {
            AdvanceTo(nextDecisionSeconds);
            if (_world.State.PositionMeters >= finishLineMeters)
                break;
            string plan = await DecideAsync();
            ExecutePlan(plan, finishLineMeters);
            nextDecisionSeconds = WorldSeconds.Max(
                nextDecisionSeconds + decisionIntervalSeconds,
                _world.State.ElapsedSeconds);
        }

        _diary.AppendLine();
        _diary.AppendLine("---");
        _diary.AppendLine();
        _diary.AppendLine("## The half-hour blocks");
        _diary.AppendLine();
        _diary.Append(_blocks);
    }

    /// <summary>Advances the world in up to 1-minute steps until the target
    /// world time, flushing any final sub-minute remainder cleanly.</summary>
    private void AdvanceTo(WorldSeconds targetSeconds)
    {
        WorldSeconds epsilon = WorldSeconds.Seconds(1e-4);
        while (_world.State.ElapsedSeconds + epsilon < targetSeconds)
        {
            WorldSeconds pendingTarget = targetSeconds - (_world.State.ElapsedSeconds + _world.State.PendingSeconds);
            if (pendingTarget > epsilon)
            {
                WorldSeconds step = WorldSeconds.Min(WorldSeconds.Seconds(60.0), pendingTarget);
                _world.Advance(WorldClock.RealSecondsFor(step, _world.CurrentActivity.Sleeping));
            }
            if (_world.State.ElapsedSeconds + epsilon < targetSeconds
                && _world.State.ElapsedSeconds + _world.State.PendingSeconds + epsilon >= targetSeconds
                && _world.State.PendingSeconds > WorldSeconds.Zero)
            {
                _world.SetIntent(_world.CurrentActivity);
                break;
            }
        }
    }

    /// <summary>Advances a walk step in up to 1-minute increments, stopping
    /// immediately at <paramref name="finishLineMeters"/> and counting only
    /// ticks where the survivor actually moved.</summary>
    private void AdvanceWalkBy(double minutes, Meter finishLineMeters)
    {
        WorldSeconds targetSeconds = WorldSeconds.Seconds(
            Program.Num(_world.State.ElapsedSeconds.Seconds()) + minutes * 60.0);
        WorldSeconds epsilon = WorldSeconds.Seconds(1e-4);

        while (_world.State.ElapsedSeconds + epsilon < targetSeconds
               && _world.State.PositionMeters < finishLineMeters)
        {
            double prevSeconds = Program.Num(_world.State.ElapsedSeconds.Seconds());
            double prevMeters = Program.Num(_world.State.PositionMeters.Meters());
            WorldSeconds remaining = targetSeconds - (_world.State.ElapsedSeconds + _world.State.PendingSeconds);
            if (remaining > epsilon)
            {
                WorldSeconds step = WorldSeconds.Min(WorldSeconds.Seconds(60.0), remaining);
                _world.Advance(WorldClock.RealSecondsFor(step, sleeping: false));
            }
            if (_world.State.ElapsedSeconds + epsilon < targetSeconds
                && _world.State.ElapsedSeconds + _world.State.PendingSeconds + epsilon >= targetSeconds
                && _world.State.PendingSeconds > WorldSeconds.Zero)
            {
                _world.SetIntent(_world.CurrentActivity);
            }

            double dtSeconds = Program.Num(_world.State.ElapsedSeconds.Seconds()) - prevSeconds;
            double movedMeters = Program.Num(_world.State.PositionMeters.Meters()) - prevMeters;
            bool actuallyMoved = movedMeters > 1e-6
                || (_world.CurrentActivity is Locomotion && _world.CreditedSpeedMps > SpeedMps.Zero);
            if (dtSeconds > 0.0 && actuallyMoved)
                _blockMovedHours += dtSeconds / 3600.0;
        }

        if (_world.State.PositionMeters >= finishLineMeters)
            _world.SetIntent(new Idling(LoadKg.Zero));
    }

    /// <summary>Asks the driver for the next decision block and returns its JSON
    /// text.</summary>
    private async Task<string> DecideAsync()
    {
        string observation = BuildObservationPrompt();
        return await _llm.CompleteAsync(DriverSystemPrompt(), observation);
    }

    /// <summary>Carries out the driver's plan: half-hour steps of walking,
    /// resting, eating, drinking, and sleeping within the block's time budget,
    /// each advanced on the world's own clock with body refusals enforced.</summary>
    private void ExecutePlan(string planJson, Meter finishLineMeters)
    {
        double startSeconds = Program.Num(_world.State.ElapsedSeconds.Seconds());
        double startMeters = Program.Num(_world.State.PositionMeters.Meters());
        BodyStatus statusBefore = _world.Body.GetStatus();
        _blocks.AppendLine(FormattableString.Invariant(
            $"### decision at {_world.HourOfDay.ToClockText()}, day {1 + (int)(startSeconds / 86400.0)}"));
        _blocks.AppendLine($"- legs before: {statusBefore.LegsFelt}");
        _blocks.AppendLine($"- hydration before: {statusBefore.HydrationFelt ?? "hydrated"}");
        double fullStoreKcal = Energy.GlycogenStoreMassG.Grams().ToDisplayDouble()
            * Energy.CarbKcalPerG.ToDisplayDouble();
        string digestingPart = _world.Body.State.FoodOnBoardKcal > EnergyKcal.Zero
            ? FormattableString.Invariant($", digesting {_world.Body.State.FoodOnBoardKcal.Kcal():0} kcal on board")
            : "";
        string hungerPart = statusBefore.Hunger is { } hunger ? $", hunger: {hunger}" : "";
        _blocks.AppendLine(FormattableString.Invariant(
            $"- muscle glycogen: {_world.Body.State.GlycogenStorePct.Percent():0}% of a full store — the legs' fast fuel; body fat covers the slower share (a full store is about {fullStoreKcal:0} kcal){digestingPart}, leg strength {_world.Body.State.StrengthPctOf(GroupKind.Legs).Percent():0}% of fresh{hungerPart}"));
        _blocks.AppendLine(FormattableString.Invariant(
            $"- rations: {_rationsKcal.Kcal():0} kcal; water left: {_waterLiters.Liters():0.00} L"));

        double remainingMinutes = Program.DecisionHours * 60.0;
        try
        {
            using var doc = JsonDocument.Parse(Program.ExtractJson(planJson, "{}"));
            foreach (JsonElement step in doc.RootElement.GetProperty("steps").EnumerateArray())
            {
                if (_world.State.PositionMeters >= finishLineMeters)
                    break;

                string act = (step.GetProperty("act").GetString() ?? "rest").Trim().ToLowerInvariant();
                string note = step.TryGetProperty("note", out var noteElement)
                    && noteElement.ValueKind == JsonValueKind.String
                    ? noteElement.GetString() ?? ""
                    : "";

                if (act == "sleep")
                {
                    double wakeHour = ReadValidatedDouble(step, "wakeHour", 6.0, 0.0, 24.0);
                    AppendNote(note);
                    _world.SetIntent(new SleepingUntil(HourOfDay.Hours(wakeHour), LoadKg.Zero));
                    AdvanceThroughSleep();
                    FinishBlock(startMeters, startSeconds);
                    return;
                }

                double requestedMinutes = ReadValidatedDouble(step, "minutes",
                    Program.StepMinutes, 0.0, 1440.0);
                if (remainingMinutes <= 0.01 && requestedMinutes > 0.0)
                    break;
                double stepMinutes = Math.Min(requestedMinutes, remainingMinutes);
                double beforeStepSeconds = Program.Num(_world.State.ElapsedSeconds.Seconds());

                switch (act)
                {
                    case "walk":
                    {
                        double paceKmh = ReadValidatedDouble(step, "paceKmh", 4.0, 0.0, 20.0);
                        if (stepMinutes > 0.0)
                        {
                            _world.SetIntent(new Locomotion(
                                SpeedMps.Mps(Fraction.Of(paceKmh / 3.6)),
                                direction: 1,
                                LoadKg.Zero,
                                PackNow()));
                            AdvanceWalkBy(stepMinutes, finishLineMeters);
                        }
                        AppendNote(note);
                        break;
                    }
                    case "eat":
                    {
                        double requestedKcal = ReadValidatedDouble(step, "kcal", 0.0, 0.0, 10000.0);
                        double eatenKcal = Math.Min(requestedKcal, Program.Num(_rationsKcal.Kcal()));
                        if (eatenKcal > 0.0)
                        {
                            var meal = EnergyKcal.Kcal(Fraction.Of(eatenKcal));
                            PerformResult eatResult = _world.Body.Perform(new Eat(meal));
                            if (eatResult.Performed)
                            {
                                _rationsKcal = EnergyKcal.Max(EnergyKcal.Zero, _rationsKcal - meal);
                                _blocks.AppendLine(FormattableString.Invariant(
                                    $"- {_world.HourOfDay.ToClockText()} ate {eatenKcal:0} kcal"));
                            }
                            else
                            {
                                _blocks.AppendLine(FormattableString.Invariant(
                                    $"- {_world.HourOfDay.ToClockText()} could not eat: {eatResult.RefusalReason}"));
                            }
                        }
                        else if (requestedKcal > 0.0)
                        {
                            _blocks.AppendLine(FormattableString.Invariant(
                                $"- {_world.HourOfDay.ToClockText()} could not eat: no rations left"));
                        }
                        if (stepMinutes > 0.0)
                        {
                            _world.SetIntent(new Idling(LoadKg.Zero));
                            AdvanceBy(stepMinutes);
                        }
                        AppendNote(note);
                        break;
                    }
                    case "drink":
                    {
                        double requestedLiters = ReadValidatedDouble(step, "liters",
                            0.5, 0.0, MaxSingleDrinkLiters);
                        double drinkLiters = Math.Min(requestedLiters, Program.Num(_waterLiters.Liters()));
                        if (drinkLiters > 0.0)
                        {
                            var drinkVolume = VolumeL.L(drinkLiters);
                            PerformResult drinkResult = _world.Body.Perform(new Drink(drinkVolume));
                            if (drinkResult.Performed)
                            {
                                _waterLiters = VolumeL.Max(VolumeL.Zero, _waterLiters - drinkVolume);
                                _blocks.AppendLine(FormattableString.Invariant(
                                    $"- {_world.HourOfDay.ToClockText()} drank {drinkLiters:0.00} L"));
                            }
                            else
                            {
                                _blocks.AppendLine(FormattableString.Invariant(
                                    $"- {_world.HourOfDay.ToClockText()} could not drink: {drinkResult.RefusalReason}"));
                            }
                        }
                        else if (requestedLiters > 0.0)
                        {
                            _blocks.AppendLine(FormattableString.Invariant(
                                $"- {_world.HourOfDay.ToClockText()} could not drink: no water left"));
                        }
                        if (stepMinutes > 0.0)
                        {
                            _world.SetIntent(new Idling(LoadKg.Zero));
                            AdvanceBy(stepMinutes);
                        }
                        AppendNote(note);
                        break;
                    }
                    default:
                    {
                        if (stepMinutes > 0.0)
                        {
                            _world.SetIntent(new Idling(LoadKg.Zero));
                            AdvanceBy(stepMinutes);
                        }
                        AppendNote(note);
                        break;
                    }
                }

                double elapsedStepMinutes =
                    (Program.Num(_world.State.ElapsedSeconds.Seconds()) - beforeStepSeconds) / 60.0;
                remainingMinutes = Math.Max(0.0, remainingMinutes - elapsedStepMinutes);
            }

            if (_world.State.PositionMeters < finishLineMeters && remainingMinutes > 0.01)
            {
                _world.SetIntent(new Idling(LoadKg.Zero));
                AdvanceBy(remainingMinutes);
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            _blocks.AppendLine($"- (unreadable plan — stood instead: {error.Message})");
            if (_world.State.PositionMeters < finishLineMeters && remainingMinutes > 0.01)
            {
                _world.SetIntent(new Idling(LoadKg.Zero));
                AdvanceBy(remainingMinutes);
            }
        }

        FinishBlock(startMeters, startSeconds);
    }

    private static double ReadValidatedDouble(
        JsonElement step, string propertyName, double defaultValue, double min, double max)
    {
        double value = step.TryGetProperty(propertyName, out var prop)
            ? prop.GetDouble()
            : defaultValue;
        if (!double.IsFinite(value) || value < min || value > max)
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Step '{propertyName}' value {value} is outside [{min}, {max}]."));
        return value;
    }

    /// <summary>The driver's own words for a step, into the diary.</summary>
    private void AppendNote(string note)
    {
        if (!string.IsNullOrWhiteSpace(note))
            _blocks.AppendLine($"- note: {note.Trim()}");
    }

    /// <summary>Closes a decision block in the diary: distance covered,
    /// terrain underfoot, felt state, and any refusal the body made.</summary>
    private void FinishBlock(double startMeters, double startSeconds)
    {
        double miles = (Program.Num(_world.State.PositionMeters.Meters())
            - startMeters) / Program.MetersPerMile;
        double hours = (Program.Num(_world.State.ElapsedSeconds.Seconds())
            - startSeconds) / 3600.0;
        double stoppedHours = Math.Max(0.0, hours - _blockMovedHours);
        Stretch crossed = _world.Route.StretchAt(_world.State.PositionMeters);
        BodyStatus status = _world.Body.GetStatus();
        string hydrationSuffix = status.HydrationFelt is { } hydration
            ? $"; hydration: {hydration}"
            : "";
        _blocks.AppendLine(FormattableString.Invariant(
            $"- by {_world.HourOfDay.ToClockText()}: {miles:0.0} miles in {hours:0.0} h ({_blockMovedHours:0.0} h moving, {stoppedHours:0.0} h stopped), now on {crossed.SurfaceName} at {crossed.GradePct.Percent():+0;-0;0}% — legs: {status.LegsFelt}{hydrationSuffix}"));
        _blockMovedHours = 0.0;
        if (_world.RefusalReason.Length > 0)
            _blocks.AppendLine($"- the body refused: {_world.RefusalReason}");
        if (!string.IsNullOrWhiteSpace(status.VitalWarning))
            _blocks.AppendLine($"- warning: {status.VitalWarning}");
        _blocks.AppendLine();
    }

    /// <summary>The pack the survivor walks with: rations (dry food at 4 kcal/g),
    /// remaining drinking water (1 kg/L), and base kit (shelter layer, sleep bag,
    /// tools [D] at 7 kg). Lightens dynamically as food and water are consumed.</summary>
    private LoadKg PackNow() => !_carryPack
        ? LoadKg.Zero
        : LoadKg.Kg(
            Program.Num(_rationsKcal.Kcal()) / 4000.0
            + Program.Num(_waterLiters.Liters())
            + BaseKitMassKg);

    /// <summary>Advances the world by the given minutes in up to 1-minute steps.</summary>
    private void AdvanceBy(double minutes)
    {
        WorldSeconds targetSeconds = WorldSeconds.Seconds(
            Program.Num(_world.State.ElapsedSeconds.Seconds()) + minutes * 60.0);
        AdvanceTo(targetSeconds);
    }

    /// <summary>Advances until sleep ends: real seconds in, the world's sleep
    /// time multiplier stretches them, and the activity ends on its wake hour.</summary>
    private void AdvanceThroughSleep()
    {
        while (_world.CurrentActivity is SleepingUntil)
            _world.Advance(Second.Seconds(Fraction.Of(30.0)));
    }

    /// <summary>Builds the driver's felt observation prompt: clock, distance,
    /// rations, remaining water, felt body status, and ground ahead — exposing
    /// no internal numeric glycogen or strength percentages.</summary>
    internal string BuildObservationPrompt()
    {
        BodyStatus status = _world.Body.GetStatus();
        double positionMiles = Program.MilesOf(_world.State.PositionMeters);
        double routeMiles = Program.MilesOf(_world.Route.TotalMeters);
        int day = 1 + (int)(Program.Num(_world.State.ElapsedSeconds.Seconds()) / 86400.0);
        Stretch here = _world.Route.StretchAt(_world.State.PositionMeters);
        int hereIndex = _world.Route.Locate(_world.State.PositionMeters).StretchIndex;
        string ahead = hereIndex + 1 < _world.Route.Stretches.Count
            ? FormattableString.Invariant(
                $"next: {_world.Route.Stretches[hereIndex + 1].SurfaceName} {_world.Route.Stretches[hereIndex + 1].GradePct.Percent():+0;-0;0}%")
            : "no stretch after this one";
        string refusal = _world.RefusalReason.Length > 0
            ? "- your last attempt was refused: " + _world.RefusalReason
            : "";
        string packLine = _carryPack
            ? FormattableString.Invariant(
                $"Pack weight: {PackNow().Kg():0.#} kg (rations, water, and {BaseKitMassKg:0} kg base kit; lightens as you consume food and water).")
            : "Pack weight: 0 kg (unloaded).";

        return FormattableString.Invariant($$"""
            You are the survivor. Your goal: reach the {{routeMiles:0.##}}-mile
            finish line of this route. Your food and water are limited and there
            is no resupply.

            Time: day {{day}}, {{_world.HourOfDay.ToClockText()}}.
            Position: {{positionMiles:0.0}} of {{routeMiles:0.##}} miles.
            Rations left: {{_rationsKcal.Kcal():0}} kcal.
            Water left: {{_waterLiters.Liters():0.00}} L.
            {{packLine}}
            Ground now: {{here.SurfaceName}} at {{here.GradePct.Percent():+0;-0;0}}%.
            {{ahead}}
            Your body:
            - legs: {{status.LegsFelt}}
            - arms: {{status.ArmsFelt}}
            - back: {{status.BackFelt}}
            - hunger: {{status.Hunger ?? "not hungry — food is in you or recently was"}}
            - hydration: {{status.HydrationFelt ?? "hydrated — not thirsty"}}
            - flags: {{status.Flags}}
            - out of fuel: {{(status.OutOfFuel ? "yes" : "no")}}
            {{refusal}}

            Plan the next {{Program.DecisionHours:0.#}} hours as half-hour steps.
            Answer with JSON only, exactly this shape:
            {"steps": [{"minutes": 30, "act": "walk", "paceKmh": 4.5},
                       {"minutes": 30, "act": "rest"},
                       {"minutes": 30, "act": "eat", "kcal": 300},
                       {"minutes": 30, "act": "drink", "liters": 0.5},
                       {"minutes": 30, "act": "sleep", "wakeHour": 6.0}]}
            Acts: walk (paceKmh 2 to 6), rest, eat (kcal, at most what your
            rations allow), drink (liters 0.1 to 1.2, at most what your water
            and stomach allow), sleep (ends the day; wakeHour 4 to 8). Sleeping is the only
            way your body recovers much — night passes without decisions. Eating
            puts food in your stomach; it digests into your legs' fuel over the
            following hours, faster asleep. Drinking keeps hydration and pace up
            as you sweat. Make four steps unless you sleep. Each step may carry
            a short "note" — a few words on why you chose it (the ground, the
            hour, your legs, your stomach, your thirst) — and your notes go in
            your diary.
            """);
    }

    private static string DriverSystemPrompt()
        => "You are a survivor in a wilderness simulation. You think in " +
           "plain terms — distance, food, water, how your legs feel, the hour — " +
           "and you answer with JSON only, no prose outside it. You would " +
           "rather arrive than be comfortable, but a body that breaks " +
           "arrives never: pace yourself, eat and drink when you must, sleep at night.";

    public string DiaryText() => _diary.ToString();

    /// <summary>The run's own one-line total: miles covered, world hours
    /// spent, rations and water left.</summary>
    public string SummaryLine()
    {
        double coveredMiles = Program.MilesOf(_world.State.PositionMeters);
        double routeMiles = Program.MilesOf(_world.Route.TotalMeters);
        double worldHoursSpent = Program.Num(_world.State.ElapsedSeconds.Seconds()) / 3600.0;
        return FormattableString.Invariant(
            $"Covered {coveredMiles:0.0} of {routeMiles:0.##} miles in {worldHoursSpent:0.0} world hours; rations left {_rationsKcal.Kcal():0} kcal; water left {_waterLiters.Liters():0.00} L.");
    }
}
