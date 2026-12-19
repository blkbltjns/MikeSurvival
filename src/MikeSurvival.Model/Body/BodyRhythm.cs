namespace MikeSurvival.Model;

/// <summary>Daily circadian performance multiplier: a symmetric cosine about
/// <see cref="Energy.CircadianPeakHour"/> with amplitude
/// <see cref="Energy.CircadianAmplitudeFrac"/>.</summary>
internal static class BodyRhythm
{
    /// <summary>Circadian neutral phase (cosine = 0, multiplier = 1.0), 6 hours
    /// before <see cref="Energy.CircadianPeakHour"/>.</summary>
    internal static readonly HourOfDay NeutralHour =
        Energy.CircadianPeakHour.HoursLater(-WorldHours.Hours(6.0));

    internal static Fraction CosineAt(HourOfDay dayHour)
    {
        Fraction phaseRadians = Fraction.Of(2.0) * Fraction.Pi
            * (dayHour.Hours() - Energy.CircadianPeakHour.Hours())
            / Fraction.Of(24.0);
        return phaseRadians.Cos();
    }

    internal static Fraction Factor(HourOfDay dayHour)
        => Fraction.One + Energy.CircadianAmplitudeFrac * CosineAt(dayHour);
}
