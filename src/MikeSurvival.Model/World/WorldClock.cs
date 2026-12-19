namespace MikeSurvival.Model;

/// <summary>
/// The world clock: 1:1 with real time (design/energy-system-design.md). Nothing
/// recovers while logged out; state is saved and restored exactly, and the
/// clock only moves while the world is running.
/// </summary>
public sealed class WorldClock
{
    /// <summary>[D] Sleep runs the clock 20x faster while the character
    /// sleeps. Awake, world time equals real time. A pure ratio with no unit
    /// of its own; callers reach it through <see cref="RealSecondsFor"/>.</summary>
    internal static readonly Fraction SleepTimeMultiplier = Fraction.Of(20.0);

    private HourOfDay _hourOfDay;

    /// <summary>The initial in-world hour [0, 24) when the clock was created.</summary>
    public HourOfDay StartHourOfDay { get; }

    /// <summary>The in-world hour [0, 24); values wrap cleanly modulo 24.</summary>
    public HourOfDay HourOfDay
    {
        get => _hourOfDay;
        set => _hourOfDay = NormalizeHourOfDay(value);
    }

    public WorldClock(HourOfDay startHourOfDay)
    {
        HourOfDay normalized = NormalizeHourOfDay(startHourOfDay);
        StartHourOfDay = normalized;
        _hourOfDay = normalized;
    }

    /// <summary>
    /// Advance by real seconds. Returns world-clock hours elapsed: one world
    /// hour per real hour awake, 20x that while sleeping. The clock never
    /// advances on its own.
    /// </summary>
    public WorldHours Advance(Second realSeconds, bool sleeping = false)
    {
        Fraction multiplier = sleeping ? SleepTimeMultiplier : Fraction.One;
        WorldHours elapsedHours = WorldSeconds.Seconds(realSeconds.Seconds() * multiplier).ToHours();
        _hourOfDay = _hourOfDay.HoursLater(elapsedHours);
        return elapsedHours;
    }

    /// <summary>The real seconds a stretch of world time runs on: the same
    /// stretch undivided awake, divided by the sleep multiplier while sleeping.
    /// Awake, a world-clock minute is a real minute; sleeping, it is three real
    /// seconds.</summary>
    public static Second RealSecondsFor(WorldSeconds worldSeconds, bool sleeping)
        => Second.Seconds(worldSeconds.Seconds()
            / (sleeping ? SleepTimeMultiplier : Fraction.One));

    private static HourOfDay NormalizeHourOfDay(HourOfDay hourOfDay)
        => hourOfDay.HoursLater(WorldHours.Zero);
}
