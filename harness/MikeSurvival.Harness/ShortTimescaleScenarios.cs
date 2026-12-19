using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>
/// High-resolution (seconds-to-minutes) physiological plausibility scenarios
/// exercising heart-rate rise and 1-minute heart-rate recovery (HRR60),
/// breathing-rate onset and post-exercise oxygen debt (EPOC) recovery,
/// anaerobic reserve (W') exhaustion and sustainable power limit (critical power, CP)
/// pacing, uphill snow load carriage, and acute cold-wet shivering onset.
/// </summary>
public static class ShortTimescaleScenarios
{
    public static string RenderAll()
    {
        var sb = new StringBuilder();
        RenderUphillSnowPackAndRecovery(sb);
        RenderSprintExhaustionAndRecovery(sb);
        RenderColdWetOnset(sb);
        return sb.ToString();
    }

    private static void RenderUphillSnowPackAndRecovery(StringBuilder sb)
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(1.35);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.55);
        var snowEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-4.0),
            WindSpeedMps = SpeedMps.Mps(2.0),
            RelativeHumidityFrac = Fraction.Of(0.75),
        };
        var ctx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
            Environment = snowEnv,
            SurfaceName = "snow",
            HourOfDay = HourOfDay.Hours(11.0),
        };

        sb.AppendLine("# Day 1 — Uphill Snow Climb with 25 kg Pack and Standing Recovery (12 min)");
        sb.AppendLine();
        sb.AppendLine("A baseline healthy 80 kg adult (VO2max 42 mL/kg/min) wearing winter trail");
        sb.AppendLine("layers in -4 °C calm snow attempts to walk up an +8% soft-snow slope");
        sb.AppendLine("(15 cm sinkage) carrying a 25 kg backpack at 3.6 km/h (1.0 m/s) for 4 minutes,");
        sb.AppendLine("then stops to stand and recover for 8 minutes. Sampled every 30–120 seconds.");
        sb.AppendLine();
        OpenShortTable(sb);

        WriteShortRow(sb, 0, "standing at base (25 kg pack)", 0.0, body);
        int[] sampleSeconds = [30, 60, 120, 180, 240, 270, 300, 360, 420, 540, 720];
        var march = new March(SpeedMps.Mps(1.0), GradePct.Pct(8.0), LoadKg.Kg(25.0));

        RunExerciseAndRecovery(
            sb,
            body,
            ctx,
            sampleSeconds,
            exerciseDurationSeconds: 240,
            performExercise: (stepCtx, dt) => body.Perform(march, stepCtx, dt),
            exerciseLabel: "climbing +8% snow, 25 kg pack (asked 3.6 km/h)",
            recoveryNoun: "climb");
        sb.AppendLine();
    }

    private static void RenderSprintExhaustionAndRecovery(StringBuilder sb)
    {
        var body = new Body();
        var mildEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(18.0),
            WindSpeedMps = SpeedMps.Mps(0.5),
            RelativeHumidityFrac = Fraction.Of(0.50),
        };
        var ctx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
            Environment = mildEnv,
            SurfaceName = "road",
            HourOfDay = HourOfDay.Hours(12.0),
        };

        sb.AppendLine("# Day 2 — All-Out Flat Run to Exhaustion and Post-Sprint Recovery (10 min)");
        sb.AppendLine();
        sb.AppendLine("A baseline healthy 80 kg adult (VO2max 42 mL/kg/min) runs hard on flat");
        sb.AppendLine("road at 16.2 km/h (4.5 m/s) unloaded for 2 minutes until forced to slow");
        sb.AppendLine("to their sustainable pace, then stops and stands still for 8 minutes.");
        sb.AppendLine("Sampled every 30–120 seconds to inspect heart rate, 1-minute heart-rate");
        sb.AppendLine("recovery (HRR60), and breathing recovery.");
        sb.AppendLine();
        OpenShortTable(sb);

        WriteShortRow(sb, 0, "standing at start (unloaded)", 0.0, body);
        int[] sampleSeconds = [30, 60, 90, 120, 150, 180, 240, 300, 420, 600];
        var sprint = new Walk(SpeedMps.Mps(4.5), GradePct.Pct(0.0), LoadKg.Zero);

        RunExerciseAndRecovery(
            sb,
            body,
            ctx,
            sampleSeconds,
            exerciseDurationSeconds: 120,
            performExercise: (stepCtx, dt) => body.Perform(sprint, stepCtx, dt),
            exerciseLabel: "hard flat run (asked 16.2 km/h)",
            recoveryNoun: "run");
        sb.AppendLine();
    }

    private static void RunExerciseAndRecovery(
        StringBuilder sb,
        Body body,
        SimContext ctx,
        int[] sampleSeconds,
        int exerciseDurationSeconds,
        Func<SimContext, WorldHours, PerformResult> performExercise,
        string exerciseLabel,
        string recoveryNoun)
    {
        WorldHours oneSecond = WorldHours.Hours(1.0 / 3600.0);
        int elapsedSeconds = 0;

        foreach (int targetSeconds in sampleSeconds)
        {
            double lastPaceKmh = 0.0;
            while (elapsedSeconds < targetSeconds)
            {
                bool exercising = elapsedSeconds < exerciseDurationSeconds;
                PerformResult result = exercising
                    ? performExercise(ctx, oneSecond)
                    : body.Perform(new Stand(), ctx, oneSecond);
                if (exercising && !result.Performed)
                    result = body.Perform(new Stand(), ctx, oneSecond);
                lastPaceKmh = result.CreditedPaceMps.Mps().ToDisplayDouble() * 3.6;
                elapsedSeconds++;
            }

            string activityLabel = targetSeconds <= exerciseDurationSeconds
                ? exerciseLabel
                : FormattableString.Invariant(
                    $"standing recovery (+{targetSeconds - exerciseDurationSeconds} s post-{recoveryNoun})");
            WriteShortRow(sb, targetSeconds, activityLabel,
                targetSeconds <= exerciseDurationSeconds ? lastPaceKmh : 0.0, body);
        }
    }

    private static void RenderColdWetOnset(StringBuilder sb)
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.95);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.25);
        body.State.Clothing.WaterproofFrac = Fraction.Of(0.15);
        body.State.Clothing.WetnessFrac = Fraction.One;

        var galeEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(0.0),
            WindSpeedMps = SpeedMps.Mps(10.0),
            RelativeHumidityFrac = Fraction.Of(0.85),
            PrecipitationFrac = Fraction.Of(0.75),
        };
        var ctx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
            Environment = galeEnv,
            SurfaceName = "dirt",
            HourOfDay = HourOfDay.Hours(12.0),
        };

        sb.AppendLine("# Day 3 — Acute Cold Wet Gale Exposure and Shivering Onset (30 min)");
        sb.AppendLine();
        sb.AppendLine("A baseline healthy 80 kg adult wearing soaked trail clothes (0.95 clo dry,");
        sb.AppendLine("100% wet) stands still in a 0 °C, 10 m/s wind and sleet storm for 30 minutes.");
        sb.AppendLine("Sampled over minutes 0–30 to inspect skin cooling, core drop, shivering onset,");
        sb.AppendLine("and cardiorespiratory response.");
        sb.AppendLine();
        OpenShortTable(sb);

        WriteShortRow(sb, 0, "entered 0 °C wet gale (soaked)", 0.0, body);
        int[] sampleSeconds = [120, 300, 600, 900, 1200, 1800];
        int elapsedSeconds = 0;
        WorldHours fiveSeconds = WorldHours.Hours(5.0 / 3600.0);
        foreach (int targetSeconds in sampleSeconds)
        {
            while (elapsedSeconds < targetSeconds)
            {
                body.Perform(new Stand(), ctx, fiveSeconds);
                elapsedSeconds += 5;
            }
            WriteShortRow(sb, targetSeconds,
                FormattableString.Invariant($"standing soaked in 0 °C 10 m/s gale ({targetSeconds / 60} min)"),
                0.0, body);
        }
        sb.AppendLine();
    }

    private static void OpenShortTable(StringBuilder sb)
    {
        sb.AppendLine("| Time | Activity | Pace | Heart Rate | Breathing | Core / Skin | Shiver | Felt Status |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
    }

    private static void WriteShortRow(
        StringBuilder sb,
        int elapsedSeconds,
        string activity,
        double paceKmh,
        Body body)
    {
        BodyStatus status = body.GetStatus();
        double heartRateBpm = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double breathingRateBreathsPerMin = body.State.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble();
        double coreTempC = body.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double skinTempC = body.State.Thermal.SkinTempC.Celsius().ToDisplayDouble();
        double shiveringWatts = body.State.Thermal.LastShiveringWatts.W().ToDisplayDouble();

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(status.CardioFelt))
            notes.Add(status.CardioFelt);
        if (!string.IsNullOrWhiteSpace(status.ThermalFelt))
            notes.Add(status.ThermalFelt);
        FeltAnswer legsFelt = body.State.DescribeFeltOf(GroupKind.Legs);
        bool legsNotable = body.State.IsOutOfFuel
            || body.State.ExhaustedOf(GroupKind.Legs)
            || legsFelt.Muscle.Band > 0
            || legsFelt.Breath.Band > 0
            || legsFelt.Sore.Band > 0;
        if (legsNotable && !string.IsNullOrWhiteSpace(status.LegsFelt))
            notes.Add(status.LegsFelt);
        if (notes.Count == 0)
            notes.Add("comfortable / steady");

        string paceText = paceKmh > 0.05
            ? FormattableString.Invariant($"{paceKmh:0.0} km/h")
            : "0.0 km/h";
        string timeText = FormattableString.Invariant($"{elapsedSeconds / 60:00}:{elapsedSeconds % 60:00}");
        sb.AppendLine(FormattableString.Invariant(
            $"| {timeText} | {activity} | {paceText} | {heartRateBpm:0} bpm | {breathingRateBreathsPerMin:0}/min | {coreTempC:0.0} / {skinTempC:0.0} °C | {shiveringWatts:0} W | {string.Join("; ", notes)} |"));
    }
}
