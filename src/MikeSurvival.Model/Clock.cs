namespace MikeSurvival.Model;

/// <summary>
/// The world clock: 1:1 with real time (design/body-design.md). Nothing
/// recovers while logged out; state is saved and restored exactly, and the
/// clock only moves while the world is running.
/// </summary>
public sealed class WorldClock
{
    /// <summary>[D] Sleep runs the clock 20x faster while the character
    /// sleeps. Awake, world time equals real time. A pure ratio with no unit
    /// of its own; callers reach it through <see cref="RealSecondsFor"/>.</summary>
    internal const double FactorSleepDilation = 20.0;

    /// <summary>The in-world hour [0, 24).</summary>
    public HourOfDay HourOfDay { get; set; } = HourOfDay.Hours(6.0);

    public WorldClock(HourOfDay DayHour)
    {
        HourOfDay = DayHour;
    }

    /// <summary>
    /// Advance by real seconds. Returns world-clock hours elapsed: one world
    /// hour per real hour awake, 20x that asleep. The clock never advances on
    /// its own.
    /// </summary>
    public WorldHours Advance(Second realSeconds, bool sleeping = false)
    {
        Fraction FactorDilation = Fraction.Of(sleeping ? FactorSleepDilation : 1.0);
        WorldHours ElapsedHours = WorldHours.Hours(
            realSeconds.Seconds() * FactorDilation / Fraction.Of(3600.0));
        HourOfDay = HourOfDay.HoursLater(ElapsedHours);
        return ElapsedHours;
    }

    /// <summary>The real seconds a stretch of world time runs on: the same
    /// stretch undivided awake, divided by the sleep dilation asleep. Awake,
    /// a world-clock minute is a real minute; asleep, it is three real
    /// seconds.</summary>
    public static Second RealSecondsFor(WorldSeconds worldSeconds, bool asleep)
        => Second.Seconds(worldSeconds.Seconds()
            / Fraction.Of(asleep ? FactorSleepDilation : 1.0));
}
