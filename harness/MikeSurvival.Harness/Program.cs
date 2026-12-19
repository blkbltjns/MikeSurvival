using MikeSurvival.Harness;

// Renders golden-day diaries, vitals logs, short-timescale logs, and 15-minute
// march timelines in observable terms; the check command merges a multi-judge
// verdict panel into one pass-or-fail result per day.

const string ArtifactsDirPath = "artifacts/plausibility";
const string TimelineDirPath = "artifacts/timeline";
const string OutputContract = """
Output contract — return ONLY a JSON array, no prose before or after:
[
  {"day": "<day title>", "plausible": true, "implausibleElements": [],
   "notes": "<one paragraph; 'none' if nothing implausible>"}
]

""";

if (args.Length == 0)
{
    const string header = """
# Field Logs — Plausibility Review

These are day logs from a survival-simulation character. For each day, judge
as a physiologist: could a human do this day — at these weights, on this
food, at these paces, with this recovery? Point out anything implausible
(too fast, too far, too strong, too recovered, too little food, impossible
efforts) and say why it seems implausible.

The "Legs" column is what the person said they could do at the
end of each hour.

""" + OutputContract;
    Directory.CreateDirectory(ArtifactsDirPath);
    string diariesPath = Path.Combine(ArtifactsDirPath, "diaries.md");
    File.WriteAllText(diariesPath, header + Environment.NewLine + FieldDiaryScenarios.RenderAll());
    Console.WriteLine($"Diaries written to {diariesPath}");
    return 0;
}

if (args.Length > 1)
    return UsageError($"Unexpected extra argument(s): {string.Join(" ", args[1..])}");

switch (args[0])
{
    case "short":
    {
        const string shortHeader = """
# Short-Timescale Physiology Logs — Plausibility Review

These are second-by-second and minute-by-minute logs from a survival-simulation
character (80 kg baseline healthy adult, VO2max 42 mL/kg/min) testing acute
exertion, uphill snow load carriage, heart-rate and breathing-rate kinetics
(including 1-minute heart-rate recovery (HRR60) and post-exercise oxygen debt
(EPOC) recovery), anaerobic reserve (W') exhaustion pacing, and acute cold-wet
shivering onset. Judge each log as a physiologist.

""" + OutputContract;
        Directory.CreateDirectory(ArtifactsDirPath);
        string shortPath = Path.Combine(ArtifactsDirPath, "short-diaries.md");
        File.WriteAllText(shortPath, shortHeader + Environment.NewLine + ShortTimescaleScenarios.RenderAll());
        Console.WriteLine($"Short-timescale diaries written to {shortPath}");
        return 0;
    }
    case "vitals":
    {
        const string vitalsHeader = """
# Vitals Field Logs — Plausibility Review

These are day logs from a survival-simulation character testing heat and
dehydration, cold wet exposure with shivering and rewarming, and a two-day
fast on water and electrolytes. For each scenario, judge as a physiologist:
are the heart rate, breathing rate, core temperature, sweat/shivering,
hydration/sodium, body mass loss, pacing, and felt symptoms physiologically
plausible?

""" + OutputContract;
        Directory.CreateDirectory(ArtifactsDirPath);
        string vitalsPath = Path.Combine(ArtifactsDirPath, "vitals-diaries.md");
        File.WriteAllText(vitalsPath, vitalsHeader + Environment.NewLine + VitalsScenarios.RenderAll());
        Console.WriteLine($"Vitals diaries written to {vitalsPath}");
        return 0;
    }
    case "timeline":
    {
        Directory.CreateDirectory(TimelineDirPath);
        string timelinePath = Path.Combine(TimelineDirPath, "march-days.md");
        File.WriteAllText(timelinePath, MarchTimelineReport.Render());
        Console.WriteLine($"Timeline written to {timelinePath}");
        return 0;
    }
    case "check":
        return VerdictPanelChecker.Run(ArtifactsDirPath);
    default:
        return UsageError($"Unknown command or option '{args[0]}'.");
}

static int UsageError(string message)
{
    Console.Error.WriteLine(message);
    Console.Error.WriteLine("Usage:");
    Console.Error.WriteLine("  MikeSurvival.Harness           Generate field diaries");
    Console.Error.WriteLine("  MikeSurvival.Harness vitals    Generate vitals diaries");
    Console.Error.WriteLine("  MikeSurvival.Harness short     Generate short-timescale physiology logs");
    Console.Error.WriteLine("  MikeSurvival.Harness timeline  Generate 15-minute march timeline");
    Console.Error.WriteLine("  MikeSurvival.Harness check     Merge multi-judge verdict files");
    return 2;
}
