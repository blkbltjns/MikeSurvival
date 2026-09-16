using EventField;

// The prototype: a scripted brain's acts ride the calendar; frames read.
// The bear is a visibility prop (a cursor with a sight radius), not an
// actor — its only jobs are to enter the render set and to receive a
// late act.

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
};

// The scripted brain: walk, rest, sleep, walk to town.
world.Brain.Enqueue(new WalkAct(Meter.Create(6_000)));
world.Brain.Enqueue(new RestAct(FatiguePct.Pct(20), DurationHours.Hours(3)));
world.Brain.Enqueue(new SleepAct(DurationHours.Hours(8), HungerRating.Rating(8)));
world.Brain.Enqueue(new WalkAct(Meter.Create(4_000)));

// A late act: scheduled for 08:30, lands 08:42 — the world does not wait.
world.LateArrivalAt = Hour.Create(8.7);
world.LateArrivalWhat = "a wolf howls in the distance (the act landed 7 min late)";

world.Begin(Hour.Create(7), WorldState.Start(Hour.Create(7)), BodyState.Fresh, Meter.Zero);

Console.WriteLine("EVENT FIELD PROTOTYPE");
Console.WriteLine("map: 3 km flat forest, 2 km rock at 12%, 5 km flat forest — town at 10 km");
Console.WriteLine("brain: walk 6 km -> rest (fatigue 20%, cap 3 h) -> sleep 8 h (wake if hunger 8) -> walk 4 km to town");
Console.WriteLine("bear: starts 7.5 km ahead, walks toward the survivor at 1 m/s, sight radius 150 m");
Console.WriteLine("frames: the camera reads every 15 minutes of world time; events print in brackets");
Console.WriteLine();

Hour t = Hour.Create(7);
Hour end = Hour.Create(21.5);
int logIndex = 0;
while (t <= end)
{
    world.AdvanceTo(t);
    while (logIndex < world.Log.Count)
        Console.WriteLine(world.Log[logIndex++]);
    Console.WriteLine(world.ReadCameraAt(t));
    t += DurationHours.Hours(0.25);
}

while (logIndex < world.Log.Count)
    Console.WriteLine(world.Log[logIndex++]);

Console.WriteLine();
Console.WriteLine($"events processed: {world.EventsProcessed} — between them, every line above was one formula read, not one simulation step");
