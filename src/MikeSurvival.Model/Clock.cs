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
    /// the world runs on). Awake, game time equals real time, so every
    /// literature rate constant lands on its published anchor automatically.</summary>
    public const double FactorSleepDilation = 20.0;

    /// <summary>The in-world hour [0, 24).</summary>
    public double HoursOfDay { get; set; } = 6.0;

    public WorldClock()
    {
    }

    public WorldClock(double hoursOfDay)
    {
        HoursOfDay = hoursOfDay;
    }

    /// <summary>
    /// Advance by real seconds. Returns game hours elapsed. Awake: 1 game
    /// hour per real hour. Asleep: 20x dilation. The clock never advances
    /// on its own — no advancement, no recovery.
    /// </summary>
    public double Advance(double secAdvance, bool sleeping = false)
    {
        double factorDilation = sleeping ? FactorSleepDilation : 1.0;
        double hoursElapsed = secAdvance * factorDilation / 3600.0;
        HoursOfDay = (HoursOfDay + hoursElapsed) % 24.0;
        return hoursElapsed;
    }
}
