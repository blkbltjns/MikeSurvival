namespace MikeSurvival.Model;

/// <summary>The day's performance multiplier: a symmetric cosine about the
/// peak hour. Its amplitude and peak hour sit on the <see cref="Energy"/>
/// constants surface.</summary>
internal static class BodyRhythm
{
    internal static Fraction CosineAt(HourOfDay DayHour)
    {
        Fraction PhaseRadians = Fraction.Of(2.0 * System.Math.PI)
            * (DayHour.Hours() - Energy.CircadianPeakHour.Hours())
            / Fraction.Of(24.0);
        return PhaseRadians.Cos();
    }

    internal static Fraction Factor(HourOfDay DayHour)
        => Fraction.One + Fraction.Of(Energy.CircadianAmplitudeFrac)
            * CosineAt(DayHour.HoursLater(WorldHours.Zero));
}
