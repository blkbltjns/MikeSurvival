using System;

namespace MikeSurvival.Model.Tests;

/// <summary>Shared stepping loops and survival-mode <see cref="SimContext"/>
/// builders for body physiology tests.</summary>
internal static class BodyTestHelpers
{
    private static readonly WorldHours OneMinute = WorldHours.Hours(1.0 / 60.0);
    private static readonly WorldHours OneSecond = WorldHours.Hours(1.0 / 3600.0);

    internal static SimContext SurvivalContext(
        EnvironmentState? environment = null,
        bool sleeping = false,
        double hourOfDay = 12.0,
        string surfaceName = "grass") => new()
    {
        FoodFraction = FoodFraction.Fraction(0.0),
        AmbientHydration = false,
        Environment = environment ?? EnvironmentState.TemperateDefault,
        Sleeping = sleeping,
        SurfaceName = surfaceName,
        HourOfDay = HourOfDay.Hours(hourOfDay % 24.0),
    };

    internal static void StepMinutes(Body body, Stand act, SimContext ctx, int minutes)
    {
        for (int m = 0; m < minutes; m++)
            body.Perform(act, ctx, OneMinute);
    }

    internal static void StepMinutes(Body body, Walk act, SimContext ctx, int minutes, bool requirePerformed = false)
    {
        for (int m = 0; m < minutes; m++)
        {
            PerformResult result = body.Perform(act, ctx, OneMinute);
            if (requirePerformed) Assert.True(result.Performed, result.RefusalReason);
        }
    }

    internal static void StepMinutes(Body body, March act, SimContext ctx, int minutes, bool requirePerformed = false)
    {
        for (int m = 0; m < minutes; m++)
        {
            PerformResult result = body.Perform(act, ctx, OneMinute);
            if (requirePerformed) Assert.True(result.Performed, result.RefusalReason);
        }
    }

    internal static void StepMinutesWithClock(
        Body body, Stand act, Func<double, SimContext> contextForHour, double startHour, int minutes)
    {
        for (int m = 0; m < minutes; m++)
            body.Perform(act, contextForHour(startHour + m / 60.0), OneMinute);
    }

    internal static void StepMinutesWithClock(
        Body body, Walk act, Func<double, SimContext> contextForHour, double startHour, int minutes,
        bool requirePerformed = false)
    {
        for (int m = 0; m < minutes; m++)
        {
            PerformResult result = body.Perform(act, contextForHour(startHour + m / 60.0), OneMinute);
            if (requirePerformed) Assert.True(result.Performed, result.RefusalReason);
        }
    }

    internal static void StepMinutesWithClock(
        Body body, March act, Func<double, SimContext> contextForHour, double startHour, int minutes,
        bool requirePerformed = false)
    {
        for (int m = 0; m < minutes; m++)
        {
            PerformResult result = body.Perform(act, contextForHour(startHour + m / 60.0), OneMinute);
            if (requirePerformed) Assert.True(result.Performed, result.RefusalReason);
        }
    }

    internal static void StepSeconds(Body body, Stand act, SimContext ctx, int seconds)
    {
        for (int s = 0; s < seconds; s++)
            body.Perform(act, ctx, OneSecond);
    }

    internal static void StepSeconds(Body body, Walk act, SimContext ctx, int seconds)
    {
        for (int s = 0; s < seconds; s++)
            body.Perform(act, ctx, OneSecond);
    }

    internal static void StepSeconds(Body body, HandCarry act, SimContext ctx, int seconds)
    {
        for (int s = 0; s < seconds; s++)
            body.Perform(act, ctx, OneSecond);
    }
}
