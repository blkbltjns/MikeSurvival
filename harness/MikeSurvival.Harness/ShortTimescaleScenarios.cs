using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>
/// High-resolution (seconds-to-minutes) physiological plausibility scenarios
/// exercising heart-rate rise and HRR60 recovery, breathing-rate onset and EPOC
/// recovery, W' exhaustion and CP pacing, uphill snow load carriage, and acute
/// cold-wet shivering onset.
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
        body.State.Clothing.DryInsulationClo = Fraction.Of(1.35);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.55);
        var snowEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-4.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(2.0)),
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
        int[] sampleSecs = [30, 60, 120, 180, 240, 270, 300, 360, 420, 540, 720];
        int elapsed = 0;
        var march = new March(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(8.0),
            LoadKg.From(Kilogram.Create(25.0)));

        foreach (int target in sampleSecs)
        {
            double lastPaceKmh = 0.0;
            while (elapsed < target)
            {
                bool climbing = elapsed < 240;
                var res = climbing
                    ? body.Perform(march, ctx, WorldHours.Hours(1.0 / 3600.0))
                    : body.Perform(new Stand(), ctx, WorldHours.Hours(1.0 / 3600.0));
                lastPaceKmh = res.CreditedPaceMps.Mps().ToDisplayDouble() * 3.6;
                elapsed++;
            }
            string act = target <= 240
                ? "climbing +8% snow, 25 kg pack (asked 3.6 km/h)"
                : $"standing recovery (+{target - 240} s post-climb)";
            WriteShortRow(sb, target, act, target <= 240 ? lastPaceKmh : 0.0, body);
        }
        sb.AppendLine();
    }

    private static void RenderSprintExhaustionAndRecovery(StringBuilder sb)
    {
        var body = new Body();
        var mildEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(18.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(0.5)),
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
        sb.AppendLine("Sampled every 30–120 seconds to inspect heart rate, HRR60, and breathing.");
        sb.AppendLine();
        OpenShortTable(sb);

        WriteShortRow(sb, 0, "standing at start (unloaded)", 0.0, body);
        int[] sampleSecs = [30, 60, 90, 120, 150, 180, 240, 300, 420, 600];
        int elapsed = 0;
        var sprint = new Walk(SpeedMps.Mps(Fraction.Of(4.5)), GradePct.Pct(0.0), LoadKg.Zero);

        foreach (int target in sampleSecs)
        {
            double lastPaceKmh = 0.0;
            while (elapsed < target)
            {
                bool running = elapsed < 120;
                var res = running
                    ? body.Perform(sprint, ctx, WorldHours.Hours(1.0 / 3600.0))
                    : body.Perform(new Stand(), ctx, WorldHours.Hours(1.0 / 3600.0));
                lastPaceKmh = res.CreditedPaceMps.Mps().ToDisplayDouble() * 3.6;
                elapsed++;
            }
            string act = target <= 120
                ? "hard flat run (asked 16.2 km/h)"
                : $"standing recovery (+{target - 120} s post-run)";
            WriteShortRow(sb, target, act, target <= 120 ? lastPaceKmh : 0.0, body);
        }
        sb.AppendLine();
    }

    private static void RenderColdWetOnset(StringBuilder sb)
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = Fraction.Of(0.95);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.25);
        body.State.Clothing.WaterproofFrac = Fraction.Of(0.15);
        body.State.Clothing.WetnessFrac = Fraction.One;

        var galeEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(0.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(10.0)),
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
        int[] sampleSecs = [120, 300, 600, 900, 1200, 1800];
        int elapsed = 0;
        foreach (int target in sampleSecs)
        {
            while (elapsed < target)
            {
                body.Perform(new Stand(), ctx, WorldHours.Hours(5.0 / 3600.0));
                elapsed += 5;
            }
            WriteShortRow(sb, target, $"standing soaked in 0 °C 10 m/s gale ({target / 60} min)", 0.0, body);
        }
        sb.AppendLine();
    }

    private static void OpenShortTable(StringBuilder sb)
    {
        sb.AppendLine("| Time | Activity | Pace | HR | Breath | Core / Skin | Shiver | Felt Status |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
    }

    private static void WriteShortRow(StringBuilder sb, int sec, string activity,
        double paceKmh, Body body)
    {
        BodyStatus status = body.GetStatus();
        double hr = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double br = body.State.Cardio.BreathingRateBpm.PerMin().ToDisplayDouble();
        double core = body.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double skin = body.State.Thermal.SkinTempC.Celsius().ToDisplayDouble();
        double shiverW = body.State.Thermal.LastShiveringWatts.W().ToDisplayDouble();

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(status.CardioFelt)) notes.Add(status.CardioFelt);
        if (!string.IsNullOrWhiteSpace(status.ThermalFelt)) notes.Add(status.ThermalFelt);
        if (!string.IsNullOrWhiteSpace(status.LegsFelt) && !status.LegsFelt.Contains("fresh"))
            notes.Add(status.LegsFelt);
        if (notes.Count == 0) notes.Add("comfortable / steady");

        string paceStr = paceKmh > 0.05 ? $"{paceKmh:0.0} km/h" : "0.0 km/h";
        string timeStr = $"{sec / 60:00}:{sec % 60:00}";
        sb.AppendLine($"| {timeStr} | {activity} | {paceStr} | {hr:0} bpm | {br:0}/min | {core:0.0} / {skin:0.0} °C | {shiverW:0} W | {string.Join("; ", notes)} |");
    }
}
