namespace MikeSurvival.BodyBench;

/// <summary>The muscle group a set command names. Kept as the bench's own
/// names — legs, arms, trunk — so the parser never has to spell the enum.</summary>
public enum BenchGroup
{
    Legs,
    Arms,
    Back,
}

/// <summary>What a sleep command means: a duration, or the stretch to a named
/// clock hour.</summary>
public abstract record SleepSpec
{
    /// <summary>Sleep this many hours.</summary>
    public sealed record ForHours(double Hours) : SleepSpec;

    /// <summary>Sleep until the world clock reads this hour.</summary>
    public sealed record UntilHour(double HourOfDay) : SleepSpec;
}

/// <summary>What a can command asks: the march, the carry, or the jump.</summary>
public abstract record CouldQuery
{
    /// <summary>Whether the legs can still march at this pace.</summary>
    public sealed record MarchAtKmh(double Kmh) : CouldQuery;

    /// <summary>The heaviest one-hand carry the arms can still hold.</summary>
    public sealed record Carry : CouldQuery;

    /// <summary>Whether a jump is available, and what refuses it.</summary>
    public sealed record Jump : CouldQuery;
}

/// <summary>What an export command writes.</summary>
public enum ExportKind
{
    Timeline,
    Diary,
}

/// <summary>The typed commands the parser produces and the executor runs. One
/// record per verb; the parser owns the text, the executor owns the effects.</summary>
public abstract record SimCommand
{
    // --- drive

    /// <summary>Stand: pace to zero.</summary>
    public sealed record Stand : SimCommand;

    /// <summary>Walk at a pace, in km/h; the moving act becomes the plain walk.</summary>
    public sealed record Walk(double Kmh) : SimCommand;

    /// <summary>March at a pace, in km/h; the moving act becomes the loaded march.</summary>
    public sealed record March(double Kmh) : SimCommand;

    /// <summary>Set the pace without changing the moving act.</summary>
    public sealed record Pace(double Kmh) : SimCommand;

    /// <summary>Put a pack on (0 drops it).</summary>
    public sealed record Pack(double Kg) : SimCommand;

    /// <summary>Pick the one-hand can up or put it down.</summary>
    public sealed record Carry(bool On) : SimCommand;

    /// <summary>Set the grade, in percent, positive uphill.</summary>
    public sealed record Grade(double Pct) : SimCommand;

    /// <summary>Set the ground's surface by name.</summary>
    public sealed record Terrain(string Name) : SimCommand;

    /// <summary>Get on or off the ladder.</summary>
    public sealed record Ladder(bool On) : SimCommand;

    /// <summary>Start or stop fighting.</summary>
    public sealed record Fight(bool On) : SimCommand;

    /// <summary>Jump: a supra-critical-power impulse off the legs' tank.</summary>
    public sealed record Jump : SimCommand;

    /// <summary>Sleep a stretch or until a clock hour.</summary>
    public sealed record Sleep(SleepSpec Spec) : SimCommand;

    /// <summary>Wake from sleep.</summary>
    public sealed record Wake : SimCommand;

    /// <summary>Feeding. A fraction sets continuous fuel availability
    /// (0–1); no fraction means fully fed; the starve verb is Fed(false).</summary>
    public sealed record Fed(bool On, double? Frac = null) : SimCommand;

    /// <summary>Move the clock's hour only — state untouched.</summary>
    public sealed record Clock(double HourOfDay) : SimCommand;

    /// <summary>Fast-forward a duration of world time.</summary>
    public sealed record FastForward(double Hours) : SimCommand;

    /// <summary>Advance n ticks (default 1).</summary>
    public sealed record StepTicks(int Count) : SimCommand;

    /// <summary>Advance in real time, paced outside the engine.</summary>
    public sealed record Play(double Multiplier) : SimCommand;

    /// <summary>Stop playing.</summary>
    public sealed record Stop : SimCommand;

    /// <summary>Set the tick: 1 world-clock second or 1 world-clock minute.</summary>
    public sealed record Tick(int Seconds) : SimCommand;

    // --- perturb

    /// <summary>Set one group's tank, or all three.</summary>
    public sealed record SetReserve(BenchGroup? Group, double Pct) : SimCommand;

    /// <summary>Set the fuel store.</summary>
    public sealed record SetGlycogen(double Pct) : SimCommand;

    /// <summary>Set muscle damage (0 heals).</summary>
    public sealed record SetEimd(double Pct) : SimCommand;

    /// <summary>Set a group's strength.</summary>
    public sealed record SetStrength(BenchGroup Group, double Pct) : SimCommand;

    /// <summary>Fresh body, 06:00, totals zeroed.</summary>
    public sealed record Reset : SimCommand;

    /// <summary>Record diary text; no model effect.</summary>
    public sealed record Note(string Text) : SimCommand;

    // --- inspect

    /// <summary>The one-screen dump.</summary>
    public sealed record State : SimCommand;

    /// <summary>Ask the model what the body can still do.</summary>
    public sealed record Could(CouldQuery Query) : SimCommand;

    /// <summary>Timeline-format rows while advancing (interval in world-clock
    /// minutes); off ends it.</summary>
    public sealed record Watch(bool On, double IntervalHours) : SimCommand;

    /// <summary>The last n events.</summary>
    public sealed record Log(int? Count) : SimCommand;

    /// <summary>Write the session's rows as an artifact.</summary>
    public sealed record Export(ExportKind Kind, string Name) : SimCommand;

    // --- snapshots, forks, compare

    /// <summary>Snapshot the session under a name.</summary>
    public sealed record Snap(string Name) : SimCommand;

    /// <summary>Restore a snapshot into the active session.</summary>
    public sealed record LoadSnap(string Name) : SimCommand;

    /// <summary>List the snapshots.</summary>
    public sealed record Snaps : SimCommand;

    /// <summary>Clone a snapshot into a new session; the clone becomes active.</summary>
    public sealed record Fork(string SnapName, string? AsSession) : SimCommand;

    /// <summary>List the sessions.</summary>
    public sealed record Sessions : SimCommand;

    /// <summary>Make a session active.</summary>
    public sealed record Use(string Name) : SimCommand;

    /// <summary>Drop a session.</summary>
    public sealed record Drop(string Name) : SimCommand;

    /// <summary>Two sessions side by side on the shared 15-minute grid.</summary>
    public sealed record Compare(string A, string B) : SimCommand;

    /// <summary>Two scripts from one snapshot, fresh sessions, one delta print.</summary>
    public sealed record AbCompare(string ScriptA, string ScriptB, string SnapName) : SimCommand;

    // --- scenarios

    /// <summary>Run a curated script or a path.</summary>
    public sealed record Run(string NameOrPath) : SimCommand;

    /// <summary>Save the session's command history as a script.</summary>
    public sealed record Save(string Name) : SimCommand;

    // --- meta

    /// <summary>Grouped verbs, one line each; a verb's detail on request.</summary>
    public sealed record Help(string? Verb) : SimCommand;

    /// <summary>The command history.</summary>
    public sealed record Hist : SimCommand;

    /// <summary>Run the last command again.</summary>
    public sealed record Again : SimCommand;

    /// <summary>Leave the bench.</summary>
    public sealed record Quit : SimCommand;
}
