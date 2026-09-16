using EventField;
using System.Diagnostics;
using System.Text;

// The visual demo: the engine's day, drawn live. Every frame is a pure
// read of the event field — the state itself only moves at events, and
// the counters at the bottom show how lopsided that is: thousands of
// frames, a dozen events.
//
// The two strips show the render-set idea:
//   WORLD TRUTH — everything, simulated always (the bear walks out of
//   view exactly as it walks in view).
//   CAMERA — the render set: only what is in view exists here. The bear
//   appears on entering sight and vanishes on leaving it; the ground
//   where it approaches stays blank.
//
// The renderer works in cell indices: every quantity reaches the screen
// through a named door (Meter.Cell, Fraction.Cells) that maps it to a
// cell count, so no frame math ever touches a raw value.

const int Width = 100;              // characters per strip
const double FullCellMeters = 100;  // world-truth strip: 100 m per cell
const double ZoomCellMeters = 5;    // camera strip: 5 m per cell
const double MetersTotal = 10_000;  // the route
const double ZoomMeters = 500;      // the camera window

double minutesPerSecond = 2.0;      // sim minutes per wall second
bool paused = false;
bool quit = false;

// The day: 3 km flat forest, 2 km rock at 12%, 5 km flat forest.
var map = new Map([
    new Stretch(Meter.Create(3_000), SlopePct.Pct(0), Surface.Forest),
    new Stretch(Meter.Create(2_000), SlopePct.Pct(12), Surface.Rock),
    new Stretch(Meter.Create(5_000), SlopePct.Pct(0), Surface.Forest),
]);

var world = new World
{
    Map = map,
    SightRadiusMeters = Meter.Create(150),
    LeaveRadiusMeters = Meter.Create(2_000),
    BearCachePosition = Meter.Create(7_500),
    BearSpeed = SpeedMps.Mps(1.0),
    LateArrivalAt = Hour.Create(8.7),
    LateArrivalWhat = "a wolf howls in the distance (the act landed 7 min late)",
};

world.Brain.Enqueue(new WalkAct(Meter.Create(6_000)));
world.Brain.Enqueue(new RestAct(FatiguePct.Pct(20), DurationHours.Hours(3)));
world.Brain.Enqueue(new SleepAct(DurationHours.Hours(8), HungerRating.Rating(8)));
world.Brain.Enqueue(new WalkAct(Meter.Create(4_000)));

world.Begin(Hour.Create(7), WorldState.Start(Hour.Create(7)), BodyState.Fresh, Meter.Zero);

// ---------- reads into frame shapes ----------

string ClockText(Hour t) => t.ToTimeSpan().ToString(@"hh\:mm");

char GroundChar(Meter at)
{
    Meter acc = Meter.Zero;
    foreach (var s in map.Stretches)
    {
        acc += s.LengthMeters;
        if (at < acc)
            return s.Surface == Surface.Rock ? '^' : '.';
    }
    return '.';
}

/// <summary>One strip of ground, drawn in cells. When renderSetOnly, the
/// bear is drawn only while it is in sight — the camera shows blank
/// ground where the truth strip shows it approaching.</summary>
string Strip(int survivorCell, int bearCell, int sightCells,
    double metersPerCell, bool renderSetOnly, bool zoom)
{
    var sb = new StringBuilder(Width);
    for (int i = 0; i < Width; i++)
    {
        char c = GroundChar(Meter.Create((i + 0.5) * metersPerCell));
        if (Math.Abs(i - survivorCell) <= sightCells) c = zoom ? ':' : '\u00b7';
        if (i == bearCell && (!renderSetOnly || world.BearInSight)) c = 'B';
        if (i == survivorCell) c = '@';
        sb.Append(c);
    }
    return sb.ToString();
}

string Ruler(int tickEveryCells)
{
    var sb = new StringBuilder(Width);
    for (int i = 0; i < Width; i++)
        sb.Append(i == Width - 1 ? '|' : i % tickEveryCells == 0 ? '+' : '-');
    return sb.ToString();
}

string Bar(string label, Fraction fraction)
{
    const int cells = 30;
    int fill = fraction.Cells(cells);
    return $"{label} [{new string('#', fill)}{new string('.', cells - fill)}] {(fraction * Fraction.Of(100.0)),5:0.0}%";
}

var logTail = new List<string>();

string ViewLine()
{
    int survivor = world.ReadTotalWalkedAt(world.CacheClock).Cell(ZoomCellMeters);
    int bear = world.ReadBearPositionAt(world.CacheClock).Cell(ZoomCellMeters);
    return world.BearInSight
        ? $"IN VIEW: bear at {world.ReadBearPositionAt(world.CacheClock):0} m"
        : $"out of view: bear {(bear > survivor ? "ahead" : "behind")} at {Math.Abs(bear - survivor) * ZoomCellMeters:0} m";
}

// ---------- run ----------

if (Console.IsOutputRedirected)
{
    // Trace mode: no cursor dances; one read per five sim minutes.
    for (double hours = 7.0; hours <= 21.5; hours += 5.0 / 60)
    {
        Hour now = Hour.Create(hours);
        world.AdvanceTo(now);
        Console.WriteLine(
            $"[{ClockText(now)}] {world.ReadTotalWalkedAt(now),7:0} m" +
            $" | fuel {world.ReadFuelAt(now):0.0}% fatigue {world.ReadFatigueAt(now):0.0}%" +
            $" hunger {world.ReadHungerAt(now):0.0}" +
            $" | events {world.EventsProcessed,2} | {ViewLine()}");
    }
    foreach (var l in world.Log)
        Console.WriteLine(l);
    Console.WriteLine($"frames were reads; the state moved only at {world.EventsProcessed} events");
    return;
}

Console.CursorVisible = false;
Console.Clear();

var sw = Stopwatch.StartNew();
long lastMs = sw.ElapsedMilliseconds;
int frames = 0;
double simSeconds = 0;   // sim time since 07:00, in seconds
Hour t = Hour.Create(7);

while (!quit)
{
    // ---- wall clock: the sim advances; the state never moves by hand ----
    long nowMs = sw.ElapsedMilliseconds;
    double wallDt = Math.Min((nowMs - lastMs) / 1000.0, 0.25);
    lastMs = nowMs;

    while (Console.KeyAvailable)
    {
        switch (Console.ReadKey(true).Key)
        {
            case ConsoleKey.Spacebar: paused = !paused; break;
            case ConsoleKey.O: minutesPerSecond = Math.Max(0.25, minutesPerSecond / 2); break;
            case ConsoleKey.P: minutesPerSecond = Math.Min(30, minutesPerSecond * 2); break;
            case ConsoleKey.Q: quit = true; break;
        }
    }

    if (!paused)
    {
        simSeconds += wallDt * minutesPerSecond * 60;
        t = Hour.Create(Math.Min(7.0 + simSeconds / 3600.0, 23.99));
        world.AdvanceTo(t);
        frames++;
    }

    // ---- the frame: pure reads, drawn ----
    var (nextDelta, nextWhat) = world.NextEvent();

    int survivorFull = world.ReadTotalWalkedAt(t).Cell(FullCellMeters);
    int bearFull = world.ReadBearPositionAt(t).Cell(FullCellMeters);
    int sightFull = world.SightRadiusMeters.Cell(FullCellMeters);

    // The camera window: 100 cells at 5 m, centered on the survivor.
    int zoomLeftMeters = Math.Clamp(survivorFull * (int)FullCellMeters - (int)ZoomMeters / 2,
        0, (int)MetersTotal - (int)ZoomMeters);
    int survivorZoom = world.ReadTotalWalkedAt(t).Cell(ZoomCellMeters) - zoomLeftMeters / (int)ZoomCellMeters;
    int bearZoom = world.ReadBearPositionAt(t).Cell(ZoomCellMeters) - zoomLeftMeters / (int)ZoomCellMeters;
    int sightZoom = world.SightRadiusMeters.Cell(ZoomCellMeters);
    bool bearAhead = bearZoom > survivorZoom;
    double viewGapMeters = Math.Abs(bearZoom - survivorZoom) * ZoomCellMeters;

    logTail.Clear();
    logTail.AddRange(world.Log.Skip(Math.Max(0, world.Log.Count - 4)));
    while (logTail.Count < 4)
        logTail.Add("");

    var screen = new (string Text, ConsoleColor Color)[]
    {
        ("EVENT FIELD — the state only moves at events; every frame is a read", ConsoleColor.Gray),
        (paused
            ? $"clock {ClockText(t)}  |  PAUSED"
            : world.Mode == Mode.Sleeping
                ? $"clock {ClockText(t)}  |  SLEEPING — the night holds no events; one formula, one jump"
                : $"clock {ClockText(t)}  |  {world.DescribeCurrentAct()}  |  speed {world.PieceSpeed:0.00} m/s",
            ConsoleColor.White),
        ("", ConsoleColor.Gray),
        ("WORLD TRUTH — everything, simulated always", ConsoleColor.DarkGray),
        (Strip(survivorFull, bearFull, sightFull, FullCellMeters, renderSetOnly: false, zoom: false),
            ConsoleColor.DarkGray),
        (Ruler(10), ConsoleColor.DarkGray),
        ("0 km" + new string(' ', Width - 9) + "10 km", ConsoleColor.DarkGray),
        ("", ConsoleColor.Gray),
        ("CAMERA — the render set: only what is in view exists here", ConsoleColor.Gray),
        (Strip(survivorZoom, bearZoom, sightZoom, ZoomCellMeters, renderSetOnly: true, zoom: true),
            ConsoleColor.White),
        (Ruler(50), ConsoleColor.DarkGray),
        ("", ConsoleColor.Gray),
        (Bar("fuel   ", world.ReadFuelAt(t) / FuelPct.Pct(100.0)), ConsoleColor.Green),
        (world.BearInSight
            ? $"IN VIEW: bear at {world.ReadBearPositionAt(t):0} m"
            : "IN VIEW: (no bear)", ConsoleColor.Cyan),
        (Bar("fatigue", world.ReadFatigueAt(t) / FatiguePct.Pct(100.0)), ConsoleColor.Yellow),
        (world.BearInSight
            ? "out of view: (nothing)"
            : $"out of view: bear {(bearAhead ? "ahead" : "behind")} at {viewGapMeters:0} m",
            ConsoleColor.DarkCyan),
        (Bar("hunger ", world.ReadHungerAt(t) / HungerRating.Rating(10.0)), ConsoleColor.Red),
        ($"next event: {(nextDelta.IsFinite ? $"{ClockText(world.CacheClock + nextDelta)} — {nextWhat}" : "none queued")}",
            ConsoleColor.DarkGray),
        ("", ConsoleColor.Gray),
        ("EVENTS — the only times the state moves", ConsoleColor.Gray),
        (logTail[0], logTail[0].Contains("sight") ? ConsoleColor.Yellow : ConsoleColor.Gray),
        (logTail[1], logTail[1].Contains("sight") ? ConsoleColor.Yellow : ConsoleColor.Gray),
        (logTail[2], logTail[2].Contains("sight") ? ConsoleColor.Yellow : ConsoleColor.Gray),
        (logTail[3], logTail[3].Contains("sight") ? ConsoleColor.Yellow : ConsoleColor.Gray),
        ($"frames read {frames} | events {world.EventsProcessed} | {minutesPerSecond:0.##} sim-min/s | [space] pause  [o/p] speed  [q] quit",
            ConsoleColor.Gray),
    };

    for (int i = 0; i < screen.Length; i++)
    {
        Console.SetCursorPosition(0, i);
        Console.ForegroundColor = screen[i].Color;
        Console.Write(screen[i].Text.PadRight(Width + 10));
    }
    Console.ResetColor();

    // Sleep, drawn before the jump: the banner above says the night holds
    // no events — eight hours are one formula and one step.
    if (!paused && world.Mode == Mode.Sleeping)
    {
        Thread.Sleep(1500);
        var (wake, _) = world.NextEvent();
        if (wake.IsFinite)
            world.AdvanceTo(world.CacheClock + wake);
    }

    if (world.ReadTotalWalkedAt(t) >= Meter.Create(MetersTotal - 1))
    {
        Console.SetCursorPosition(0, screen.Length);
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine($"\nTOWN — arrived {ClockText(world.CacheClock)}, " +
            $"fuel {world.ReadFuelAt(world.CacheClock):0.0}% — " +
            $"{frames} frames were pure reads; the state moved at {world.EventsProcessed} events");
        Console.ResetColor();
        break;
    }

    Thread.Sleep(16);
}

Console.CursorVisible = true;
