namespace MikeSurvival.Model;

/// <summary>The day's own wave: the multiplier the body's performance rides,
/// a symmetric cosine about the peak hour. Both coefficients — the amplitude
/// and the peak hour — stay on the <see cref="Energy"/> constants
/// surface.</summary>
internal static class BodyRhythm
{
    /// <summary>Performance rhythm: symmetric cosine about the 17:00 peak,
    /// ±5%. [D]</summary>
    internal static Fraction Factor(HourOfDay DayHour)
    {
        Fraction PhaseRadians = Fraction.Of(2.0 * System.Math.PI)
            * (DayHour.HoursLater(WorldHours.Zero) - Energy.CircadianPeakHours).Hours()
            / Fraction.Of(24.0);
        return Fraction.One + Fraction.Of(Energy.CircadianAmplitudeFrac) * PhaseRadians.Cos();
    }
}
