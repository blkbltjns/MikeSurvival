namespace MikeSurvival.Model;

/// <summary>
/// The world clock: 1:1 with real time, world-frozen persistence.
///
/// Body-wide rule (design/body-design.md): one world clock at 1:1 real time;
/// every body-model integrator runs on it. Nothing recovers while logged out
/// — state is saved and restored exactly, and the clock only moves while the
/// world is running.
/// </summary>
public sealed class WorldClock
{
    /// <summary>[D] Sleep runs the clock 20x faster (the character sleeps;
    /// the world runs on). Awake, world time equals real time, so every
    /// literature rate constant lands on its published anchor automatically.
    /// A pure ratio with no unit of its own; callers reach it through
    /// <see cref="RealSecondsFor"/>.</summary>
    internal const double FactorSleepDilation = 20.0;

    /// <summary>The in-world hour [0, 24).</summary>
    public HourOfDay HourOfDay { get; set; } = HourOfDay.Hours(6.0);

    public WorldClock(HourOfDay DayHour)
    {
        HourOfDay = DayHour;
    }

    /// <summary>
    /// Advance by real seconds. Returns world-clock hours elapsed. Awake: 1 world-clock
    /// hour per real hour. Asleep: 20x dilation. The clock never advances
    /// on its own — no advancement, no recovery.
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
